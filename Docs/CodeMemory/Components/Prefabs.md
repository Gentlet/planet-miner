# 프리팹 DB·시뮬레이션 준비 상태 컴포넌트

[전체 색인](README.md)

최초 조사 2026-10-03, 2026-10-06 도메인 분리의 실행 게이트와 ECB 경계를 현재 소스와 대조했다. 이번 문서 감사에서 베이킹·SubScene 실행·컴파일·테스트·Play Mode를 실행하지 않았다. Baker의 존재와 실제 장면의 베이킹 결과는 구분한다.

건물·아이템·자원 DB는 각각 별도 엔티티의 태그와 매핑 버퍼이며, Task 9.3.1의 드론 DB는 별도 엔티티의 태그와 단일 DronePrefab 참조다. `PrefabDatabaseInitializationSystem`은 SubScene 로딩 뒤 DB를 검증하고 성공하면 `PrefabDatabaseReady`, 실패하면 `SimulationFatalError`를 게시한다. 기존 Fatal 뒤에는 비활성화한다. `GameSimulationGroup`은 틱 시작에 DB Ready와 건물·아이템·레시피·자원/바닥 설정의 게시 데이터가 준비되고 Fatal이 없으면 도메인 그룹을 진행한다. DB Ready는 설정 준비를 포함하지 않는다. 검증 후 DB는 불변이며 런타임 소비자는 재작성하지 않는다.

## BuildingPrefabDatabase

- **목적·종류:** 건물 프리팹 DB를 식별하는 필드 없는 `IComponentData` 태그다. 완공 건물 인스턴스마다 부착하는 태그가 아니라 매핑 버퍼를 보관하는 DB 엔티티에 부착된다.
- **부착·생성:** `BuildingPrefabDatabaseAuthoring.BuildingPrefabDatabaseBaker`가 Authoring 엔티티(`TransformUsageFlags.None`)에 태그와 `BuildingPrefabElement` 버퍼를 함께 추가한다. Inspector 목록에서 BuildingId와 Prefab, 선택적 코너 머티리얼과 회전 메시를 등록한다. [코너 외형](BeltsAndRouting.md#buildingcornerrendervariants) 입력은 베이킹 전용 버퍼로 후처리에 전달한다. 건물 Resources 자동 탐색과 목록 채우기 버튼은 제거했다.
- **Reader·단계:** Initialization 마지막의 `PrefabDatabaseInitializationSystem`이 이 태그 엔티티와 매핑 버퍼 엔티티가 각각 정확히 하나이며 같은 엔티티인지 확인한다. 건물 스폰을 수행하는 StateApply 두 시스템은 태그 대신 `BuildingPrefabElement` 버퍼 쿼리로 DB를 찾는다.
- **처리·실패:** 초기 검증에서 설정 ID의 누락 / 중복 / 미정의 등록과 참조 프리팹을 검사한다. 실패하면 Fatal을 직접 게시하고 검증 시스템을 비활성화한다. 태그 존재만으로 게임 시뮬레이션이 허용되지는 않는다.
- **생명주기·경계:** 스폰 때 태그를 소비·비활성화하지 않는다. 제품 코드에 DB 재로드·제거 경로는 없고 검증 이후 World 수명 동안 유지하는 계약이다. 버퍼 및 엔티티 메모리는 ECS가 관리한다.
- **소스:** [정의](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs), [Baker](../../../Assets/Scripts/Authoring/BuildingPrefabDatabaseAuthoring.cs), [초기 검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs), [직접 스폰 DB 쿼리](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs), [완공 DB 쿼리](../../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs).

## BuildingPrefabElement

- **목적·필드:** `BuildingId`, `Prefab`, `TextureHeightToWidth`를 담는 `IBufferElementData`다. 내부 버퍼 용량 힌트는 16이다. 같은 건물 ID의 인스턴스는 저장된 프리팹 참조와 이미지 비율을 공유한다.
- **부착·초기화:** Building DB Baker가 DB 엔티티에 버퍼를 만들고 각 GameObject 프리팹의 Renderable 엔티티 참조와 `_BaseMap` 텍스처 높이 / 너비를 등록한다. 텍스처 비율을 얻을 수 없는 프리팹은 0을 기록한다. 점유 크기는 생성된 BuildingDefinitions.json의 footprint를 읽는다.
- **Reader·검증:** Initialization은 Config의 각 BuildingId에 프리팹이 하나씩 등록됐는지 검사한다. 미정의 ID와 누락/중복 등록을 거절한다. 프리팹은 생존하며 `Prefab`과 `LocalTransform`을 가져야 한다. 스폰과 공사 표시는 BuildingId로 정확히 일치하는 프리팹을 조회한다. StateApply의 `BuildingLifecycleApplySystem` 및 `ConstructionLifecycleApplySystem`은 읽기 전용 BufferLookup을 `BuildingLifecycleUtility.SpawnBuilding`에 전달한다.
- **처리·ECB:** 공통 스폰 유틸리티가 매핑을 찾아 프리팹 Instantiate와 위치·방향·타입별 런타임 구성을 EndBuilding ECB에 기록한다. DB/매핑 누락이면 Fatal을 기록하고 `Entity.Null`을 반환한다. 대체 프리팹이나 빈 엔티티를 생성하지 않는다.
- **필드 결합·생명주기:** 건물 생성 / 저장 복원 / 벨트 방향 변경 / 공사 표시가 프리팹과 함께 비율을 읽는다. 실제 BuildingFootprint의 원본은 BuildingConfigElement.Footprint다. 매핑 버퍼는 조회 후 유지하며 런타임 Writer·Clear·별도 Dispose는 없다.
- **소스:** [정의](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs), [Baker](../../../Assets/Scripts/Authoring/BuildingPrefabDatabaseAuthoring.cs), [검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs), [조회](../../../Assets/Scripts/Common/PrefabLookupUtility.cs), [실제 스폰·크기 선택](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs).

## ItemPrefabDatabase

- **목적과 종류:** 아이템 프리팹 매핑 엔티티를 찾는 필드 없는 `IComponentData` 태그다. 런타임 실물의 품목은 `ItemIdentity`가, 보관 수량은 각 슬롯과 화물의 수량 컴포넌트가 보관한다.
- **부착·생성:** `ItemPrefabDatabaseAuthoring.ItemPrefabDatabaseBaker`가 Authoring 엔티티에 태그와 `ItemPrefabElement` 버퍼를 함께 만든다. Inspector 목록 또는 `Resources/Prefabs/Item` 자동 탐색을 사용한다. Inspector 목록 채우기와 자동 베이킹은 같은 품목 이름 해석 함수를 사용한다.
- **Reader와 단계:** Initialization의 `PrefabDatabaseInitializationSystem`이 DB와 버퍼의 유일성 및 동일 엔티티 부착을 검사한다. 직접 월드 생성, 벨트 출고, 공사 취소 반환과 드론 화물 방출이 이 DB의 원형을 사용한다.
- **수량 처리:** 생산 결과는 `ProductSlotElement`에 합산한다. 직접 보관/생산품 슬롯 요청도 슬롯 수량을 바꾼다. 건물 철거는 확정 환급 수량을 게시하고 드론이 그 수량을 화물로 인계한다.
- **생명주기·경계:** 매 스폰 후 태그를 유지한다. 검증 이후 불변 DB 계약이며 제품 코드의 재게시·전용 파괴·변경 Writer는 없다. DB가 없어도 대체 아이템을 만드는 경로는 없다.
- **소스:** [정의](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) / [Baker](../../../Assets/Scripts/Authoring/ItemPrefabDatabaseAuthoring.cs) / [검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs) / [직접 생성과 생산 수량 반영](../../../Assets/Scripts/Systems/Items/StateApply/ItemLifecycleApplySystem.cs) / [철거 환급 계약](../../Specifications/DroneDemolition.md#반환환급실패)

## ItemPrefabElement

- **목적·필드:** `ItemTypeEnum Type`과 `Entity Prefab`의 매핑을 가진 `IBufferElementData`다. 내부 버퍼 용량 힌트는 16이고 Item DB 엔티티에 부착된다.
- **생성·초기화:** Item DB Baker가 Inspector/Resources 목록에서 None과 null GameObject를 제외하고 Dynamic 엔티티 참조를 기록한다. 제품 런타임에서는 이를 다시 채우지 않는다.
- **Reader·검증:** 초기 검증은 None·미정의 enum·중복을 거부하고 None을 제외한 모든 아이템 종류를 요구한다. 프리팹의 생존·`Prefab`·`LocalTransform`뿐 아니라 `ItemIdentity` 존재와 품목 일치도 확인한다.
- **처리와 공개:** 실제 실물 생성이 필요한 호출자가 `PrefabLookupUtility`로 해당 품목의 원형을 찾는다. `ItemLifecycleUtility.SpawnPrefabItem`은 품목, 격자와 초기 표시 위치, 삭제/이동/입고 초기 상태를 호출자의 ECB에 기록한다. 공사 취소 반환은 EndCommand, 직접 월드 생성과 벨트 출고는 EndBuilding, 드론 화물 방출은 EndSimulation에 공개된다.
- **실패와 수명:** 원형이 없을 때의 요청 소비, 오류 게시와 원본 보존은 각 생성 경로가 결정한다. 공사 취소 반환은 필요한 원형을 모두 확인한 뒤 기록한다. 검증된 DB 버퍼는 다음 생성에 재사용되며 World가 해제한다.
- **소스:** [공통 초기화](../../../Assets/Scripts/Common/ItemLifecycleUtility.cs) / [벨트 출고](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingItemStorageApplySystem.cs) / [취소 반환](../../../Assets/Scripts/Systems/Command/ConstructionCancelCommandSystem.cs) / [화물 방출](../../../Assets/Scripts/Systems/Drones/StateApply/DroneTaskLifecycleApplySystem.cs)

## ResourcePrefabDatabase

- **목적·종류:** 월드 자원 노드 프리팹 DB를 식별하는 필드 없는 `IComponentData` 태그다. 자원 인스턴스의 잔량을 가진 `ResourceNode`와 별도 엔티티에 부착된다.
- **생성·초기화:** `ResourcePrefabDatabaseAuthoring.ResourcePrefabDatabaseBaker`가 Authoring 엔티티에 태그와 `ResourcePrefabElement` 버퍼를 추가한다. 광물은 Inspector 목록 또는 `Resources/Prefabs/Resource` 자동 탐색에서 가져온다. 유체원은 Inspector 목록에 `FluidId`로 등록하며 두 모드가 이 등록을 공유한다.
- **Reader·단계:** Initialization의 DB 검증이 유일성·버퍼 부착을 확인한다. Command의 `ResourceGenerationCommandSystem`은 이 태그를 업데이트 필수 조건으로 요구하고 싱글톤 엔티티에서 매핑 버퍼를 가져온다.
- **처리·대기:** DB가 준비되어야 Ready 청크의 자원 생성 기록이 가능하다. 초기 검증에 실패하면 GameSimulationGroup 전체가 시작되지 않는다. 생성 시스템 자체도 DB 버퍼가 없거나 필수 프리팹을 해결하지 못하면 Ready를 유지하고 반환한다.
- **생명주기:** 청크가 생성되거나 자원이 고갈되어도 DB 태그·엔티티는 유지한다. 제품 코드에 런타임 DB 변경·제거 경로는 없고 검증 이후 World 수명 동안 유지하는 계약이다.
- **소스:** [정의](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs), [Baker](../../../Assets/Scripts/Authoring/ResourcePrefabDatabaseAuthoring.cs), [초기 검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs), [생성 시스템](../../../Assets/Scripts/Systems/Command/ResourceGenerationCommandSystem.cs).

## ResourcePrefabElement

- **목적·필드:** 광물의 `ResourceType` 또는 유체원의 `FluidId`에서 프리팹을 찾는 `IBufferElementData`다. Resource DB 엔티티의 버퍼이며 내부 용량 힌트는 8이다.
- **생성·초기화:** Resource DB Baker가 품목 또는 유체 ID와 Renderable 프리팹 엔티티를 등록한다. 생성과 표시는 같은 `TileId`로 프리팹을 조회하고 자원 인스턴스를 만들 때 매장량과 셀 좌표를 설정한다.
- **Reader·검증:** 초기 검증은 유효한 광물 품목 또는 유체 ID의 고유 등록과 프리팹의 생존, `Prefab`·`LocalTransform`을 확인한다. 활성 `ResourceGenerationConfigElement`의 광물과 유체원 프리팹을 요구하며 활성 자원이 없으면 빈 버퍼를 허용한다.
- **처리·ECB:** Command에서 `ResourceGenerationUtility.TryResolvePrefabs`가 활성 설정 전체의 프리팹을 임시 배열에 한 번 해결한다. 필요한 하나라도 없으면 생성 기록 없이 반환한다. 이후 셀별 Instantiate·`GridPosition`·`ResourceNode`·Transform 기록이 EndCommand에 재생된다.
- **생명주기·결합:** 매핑은 읽기만 하고 Clear하지 않는다. 임시 resolved 배열은 호출자/유틸리티가 Dispose하고 ECS 버퍼는 계속 유지한다. 현재 생성 시스템의 추가 사전 검사는 엔티티 생존과 Transform이며, 전체 DB 계약은 Initialization 검증 및 이후 불변 조건에 의존한다.
- **소스:** [정의](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs), [Baker](../../../Assets/Scripts/Authoring/ResourcePrefabDatabaseAuthoring.cs), [검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs), [프리팹 해결·생성](../../../Assets/Scripts/Chunks/ResourceGenerationUtility.cs), [Command 경계](../../../Assets/Scripts/Systems/Command/ResourceGenerationCommandSystem.cs).

## 베이킹과 런타임 구성

DB 홀더는 `TransformUsageFlags.None`을 사용한다. 별도 월드 엔티티로 이동하는 아이템과 드론 원형은 `Dynamic`, 건물과 자원 원형은 `Renderable`을 사용한다. 벨트는 건물 원형에 포함한다. Baker가 정적 데이터와 원형 참조를 제공하고, 생성 호출자는 소유권·좌표·진행 상태와 소비될 요청을 자신의 공개 경계에서 구성한다.

## DronePrefabDatabase

- **목적·생성:** DronePrefabDatabaseAuthoring의 Baker가 DronePrefab과 같은 별도 Entity에 게시하는 태그다. 원형은 Dynamic 참조다.
- **읽기/수명:** 공통 초기화가 드론 DB까지 포함해 4종 DB의 준비를 검증한다. Ready 이후 DroneSpawnUtility가 읽으며 DB/원형은 World 수명 동안 불변이다. 자체 NativeContainer/Dispose는 없다.
- **현재 연결:** V2 SubScene의 Drone Prefab Database가 기존 Drone.prefab을 참조한다. 작업 배차/수납 전환/실제 비행의 Producer는 현재 [드론 계약](DroneLogistics.md)에 연결되어 있다. 이 DB 참조 확인만으로 장면의 실행 검증을 대신하지 않는다.

## DronePrefab

- **목적·생성:** 단일 표시 원형 Entity 참조다. Baker는 런타임 수행자/배터리/소유권을 원형에 부착하지 않는다.
- **검증과 소비:** 준비 시 유일성, 원형 생존과 활성 상태, `Prefab`과 `LocalTransform`, 런타임 구성 부재를 검사한다. 생성 유틸리티는 원형을 사용해 위치, 관측, 빈 화물과 배정, 초기 배터리를 호출자 ECB에 기록한다.
- **경계:** 정거장 Lifecycle이 `Store`에서 활성 수행자를 삭제하고 전용 슬롯 수량을 늘린다. `ActivateStored`는 수량을 차감하고 새 수행자를 생성한다. 두 전환은 EndSimulation에 공개한다. 정박 해제는 현재 엔티티를 계속 사용한다. 시작 드론 지급은 [부트스트랩 계약](../../Specifications/GameBootstrap.md)의 슬롯 수량으로 공개한다.
- **근거:** [Authoring](../../../Assets/Scripts/Authoring/DronePrefabDatabaseAuthoring.cs) / [검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs) / [생성과 역할 전환](#드론-생성과-역할-전환) / [정거장 전환 코드](../../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs)

## 드론 생성과 역할 전환

드론 DB는 태그와 원형 참조를 같은 엔티티에 하나씩 둔다. 준비 검증은 살아 있는 `Prefab`과 `LocalTransform`을 요구하며, 비활성 원형이나 이미 드론 수행자·화물·배터리·아이템 정체성이 붙은 원형을 거절한다. `DroneSpawnUtility`는 Ready, 원형, 유효한 위치와 가용/최대 배터리를 확인한 뒤 ECB 기록을 시작한다. 사전 검증에 실패하면 오류를 반환하고 부분 구성을 기록하지 않는다.

새 수행자 루트에는 월드 위치를 내림한 `GridPosition`, 원형의 회전·스케일·`PostTransformMatrix`를 반영한 표시 변환, 빈 배정·화물, 관측 Revision 1과 `CanAcceptTask = false`, 초기 이동 상태를 부착한다. 기존 루트를 초기화하는 API는 살아 있는 활성 루트와 변환 및 중복 구성 부재를 확인하고, 유효한 기존 배터리 상태를 보존한다. 같은 미재생 ECB에서는 호출자가 한 번만 구성을 기록하도록 중재한다.

제품 수납 드론 출고는 정거장 Lifecycle이 `RecordInitialState`를 사용해 EndSimulation에 공개한다. 저장 복원은 별도 후보 World에서 `TrySpawnActiveDrone`으로 새 활성 수행자를 만든다. 기존 루트 검증 API는 현재 Editor 회귀에서 사용한다. 실제 이동·정박·수납과 충전은 각 실행 계약을 따른다.

[생성 코드](../../../Assets/Scripts/Common/DroneSpawnUtility.cs) / [준비 검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs) / [정거장 전환](../../Specifications/DroneIdentityAndStationStorage.md)

## PrefabDatabaseReady

- **목적·종류:** 프리팹 초기 검증을 통과했다는 사실을 나타내는 필드 없는 `IComponentData` 태그다. DB마다 붙이지 않고 별도 준비 상태 엔티티에 부착한다.
- **생성·초기화:** `PrefabDatabaseInitializationSystem`이 Initialization 마지막에 요청된 SubScene들의 성공 로딩을 확인하고 건물·아이템·자원·드론 DB 검증을 전부 통과하면 `EntityManager.CreateEntity`로 즉시 만든다. 이후 검증 시스템은 비활성화한다.
- **Reader·처리:** `GameSimulationGroup.OnUpdate`가 DB Ready와 각 필수 설정 엔티티/버퍼, Fatal을 함께 검사한다. DB Ready 또는 설정 준비가 없거나 Fatal이 있으면 Command·BuildingSimulation·DroneSimulation·SimulationCommit·Synchronization 전체를 실행하지 않는다.
- **대기·실패:** SubScene이 아직 로딩 중이면 Ready를 만들지 않고 다음 Initialization에서 다시 확인한다. 로딩 실패 또는 DB 검증 실패는 Fatal 게시와 시스템 비활성화로 끝나며 자동 재시도하지 않는다.
- **생명주기·경계:** Ready 자체를 소비하거나 제거하는 제품 경로는 없다. 검증 후 DB를 매 틱 재검사하는 표식이 아니므로 이후 불변 DB 계약이 연결된다. World 종료 때 일반 ECS 엔티티로 정리된다.
- **소스:** [정의](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseReadiness.cs), [게시·로딩 대기](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs), [실행 게이트](../../../Assets/Scripts/Phases/GameSimulationGroup.cs).

## SimulationFatalError

Message와 SimulationFailureStopScope(NextTick/RemainingDomains)를 공유한다. 초기화 실패는 기존 즉시 게시, 일반 실행 실패는 기존 ECB 게시를 유지한다. Power는 내부 Job 검증 결과를 EndPower에서 완료한 후 같은 공통 오류로 게시하며 별도 PowerFrameState는 없다.

- **목적·필드:** 복구 없이 게임 시뮬레이션 실행을 막는 `IComponentData` 진단 기록이다. `Message`는 `FixedString128Bytes`이며 오류마다 별도 엔티티에 기록될 수 있다.
- **생성 경로 1:** 건물·아이템·레시피·월드 설정 Init과 프리팹 초기화는 `SimulationFailureUtility.RecordInitializationFailure`로 상세 로그와 짧은 진단 메시지의 오류 엔티티를 즉시 게시한다. 실패 뒤 자동 초기화는 비활성화하며 재시도하지 않는다.
- **생성 경로 2:** 배치의 설정 부재는 EndCommand, 직접 생성/완공의 설정 또는 프리팹 누락과 환급 실패는 EndBuilding에 `SimulationFailureUtility.Record`로 오류 생성을 기록한다. 초기화의 즉시 공개와 실행 중 ECB 공개를 구분한다.
- **Reader·반영 시점:** `GameSimulationGroup`은 매 그룹 진입 때 Fatal 쿼리가 비었는지 확인한다. 기본 StopScope=NextTick 오류는 EndBuilding에서 확정되어도 현재 틱 드론·Commit·Synchronization을 수행하고 다음 틱부터 차단한다. Power는 EndPower에서 RemainingDomains로 게시하며 Building/Drone은 공통 중단 범위를 확인해 같은 틱 실행을 건너뛴다. 현재 틱 전체의 롤백이나 이미 기록한 구조 변경 취소는 제공하지 않는다.
- **생명주기·현재 범위:** 오류를 소비·Clear·삭제해 자동 복구시키는 제품 경로는 없다. Ready가 남아 있어도 Fatal이 실행을 막는다. 새 World에서는 초기 검증부터 다시 수행하며, 원인이 남으면 다시 실패한다. 일반 ECS 데이터이므로 자체 Dispose는 없다.
- **소스:** [정의](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseReadiness.cs), [초기 실패](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs), [ECB 오류 기록](../../../Assets/Scripts/Common/SimulationFailureUtility.cs), [실행 게이트](../../../Assets/Scripts/Phases/GameSimulationGroup.cs), [건물 스폰](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [아이템 스폰](../../../Assets/Scripts/Systems/Items/StateApply/ItemLifecycleApplySystem.cs), [환급](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs).
