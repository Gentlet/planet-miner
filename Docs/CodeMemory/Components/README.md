# ECS 컴포넌트 색인

이 문서는 컴포넌트를 출발점으로 Planet Miner의 현재 데이터 흐름을 따라가기 위한 지도다. 각 하위 문서에서 **목적 → 부착 엔티티 → 생성과 초기화 → 읽고 쓰는 시스템 → 처리와 반영 시점 → 소비와 종료**를 확인할 수 있다. 함께 유지하는 데이터 관계와 조건도 해당 컴포넌트에 기록했다.

최초 조사는 **2026-10-03**, 조사 시작 커밋은 `0998016624ee15ee035beb8dc306d68990a69bb0`이다. **2026-10-06 건물·드론 도메인 분리와 후보/공개 대기 예약 분리까지**의 정의와 경로로 갱신했다. **프로젝트 ECS 컴포넌트/버퍼 요소 103개를 9개 하위 문서에 정리**했으며 당시 드론은 23개다. 이후 정거장/생성/보관/활동/설정/요청/계획/운반 확보/이동 타입을 추가해 현재 드론 문서는 ECS 컴포넌트/버퍼 요소 70개를 다룬다. 현장 내부의 새 월드 생성·방출은 금지하고 완공은 현재 월드 실물과 활성 Destroy만 조회한다. 실제 경로/이동/관측/도착과 최소 비상 귀환은 [이동 명세](../../Specifications/DroneMovement.md)에 연결했다. 자동 픽업은 [픽업 명세](../../Specifications/DronePickup.md)에 연결했고 자동 납품/완료량은 [납품 명세](../../Specifications/DroneDelivery.md)에 연결했다. 정상 귀환/정거장 전환과 수요 기반 출고는 [귀환/출고 명세](../../Specifications/DroneReturnAndDispatch.md)를 따르며 실제 충전은 [충전 계약](../../Specifications/DroneCharging.md)을 따르며 연구의 진행/보상/속도 보너스 Writer는 [연구 계약](Research.md)에 연결되어 있다. 소스와 실행 검증을 구분한다.

드론 관리 1~4단계의 작업·예약·인계·Direct 재배정·현장 외부 방출·완공 차단과 5단계 선별 통합 회귀를 연결했다. 기존 142사례와 신규 4사례는 이전 구조의 별도 실행이다. 현재 구조에서 수행한 컴파일·선택 EditMode·제한된 Play Mode 검증은 과거 실행과 합산하지 않는다. Task 9.3은 [Identity/정거장 보관](../../Specifications/DroneIdentityAndStationStorage.md)과 [공통 초기화](../../Specifications/DroneCapacityInitializationPlan.md)를 구현했다. 실제 경로/이동/관측/도착과 최소 비상 귀환은 [이동 명세](../../Specifications/DroneMovement.md)에 연결했다. 자동 픽업은 [픽업 명세](../../Specifications/DronePickup.md)에 연결했고 자동 납품/완료량은 [납품 명세](../../Specifications/DroneDelivery.md)에 연결했다. 정상 귀환/정거장 전환과 수요 기반 출고는 [귀환/출고 명세](../../Specifications/DroneReturnAndDispatch.md)를 따르며 실제 충전은 [충전 계약](../../Specifications/DroneCharging.md)을 따르며 연구의 진행/보상/속도 보너스 Writer는 [연구 계약](Research.md)에 연결되어 있다. 세부 계약은 [명세](../../Specifications/ConstructionAndDroneSupply.md)와 [드론 컴포넌트 계약](DroneLogistics.md)을 따른다.

## 읽는 방법

5단계의 신규 수명주기 통합 4사례는 정상/방어 fixture를 사용했다. 앞선 실행 기록과 합산하지 않는다. 현재 이동/경로/관측 Producer의 검증은 [이동 명세](../../Specifications/DroneMovement.md#검증과-한계)에 별도로 기록한다.

1. 이름을 알고 있으면 아래 전체 색인에서 타입을 선택한다. 각 링크가 그 타입의 독립 설명으로 이동한다.
2. 이름을 모르면 도메인 목록이나 엔티티별 진입점을 사용한다.
3. 처리 경계는 다음 단계 설명과 함께 읽는다. 같은 그룹의 시스템 이름을 나열한 것만으로 실행 순서가 보장되지는 않는다.
4. 코드 확인은 각 항목의 소스 링크를 사용한다. 문서 이후 코드가 변경되면 현재 소스를 우선한다.

## 문서 구성

Task 9.1에서 확정한 귀환/충전/수납/재배차 정책과 Lifecycle Owner/전이표는 [드론 Lifecycle 명세](../../Specifications/DroneLifecycle.md)를 따른다. 당시 계약 확정만으로 새로운 ECS 타입이나 실제 수행부가 추가된 것은 아니었다. 현재 수행자의 이동/관측/도착은 [이동 명세](../../Specifications/DroneMovement.md), 실제 충전은 [충전 계약](../../Specifications/DroneCharging.md)에 연결되어 있다.

2026-10-12 Task 8.1의 전력 ECS 계약을 별도 문서로 연결했고, 2026-10-15 Task 8.6~8.7과 Power 페이즈 분리에 맞춰 갱신했다. 위 103개/9개 문서는 이전 조사 기록이며 현재 전체 소스 수를 새로 집계한 수치가 아니다.

| 하위 문서 | 타입 수 | 설명 범위 |
| --- | ---: | --- |
| [연구 설정과 상태](Research.md) | 19 | 정의/선택/진척도/주기/준비/실행/입고/회수/기여/완료 보상과 전역 속도 보너스/해금 공개 경계 |
| [공통 좌표와 공간 인덱스](CommonAndSpatial.md) | 10 | GridPosition/Direction, 공간 조회 맵과 Job 의존성 |
| [건물과 건물 설정](Buildings.md) | 12 | 건물 식별·크기·배치 순번, 설정, 직접 생성과 철거 요청 |
| [전력 설정과 상태 계약](PowerGrid.md) | 14 | 통합 능력 설정, 망 생성/병합/분리·빈 망/기존 참조 정리·공개 인덱스/Fence·프레임 결정; 공급·석탄 전환/배정 소비·생산 반영; 연구 작업/정박 충전 수요 연결 |
| [배치와 공사](Construction.md) | 5 | 배치 묶음, 현장, 자재 요구 데이터, 현장 취소·완공 |
| [드론 작업 관리 계약](DroneLogistics.md) | 본문 참조 | 작업/배정/예약/공통 적재량, 실물 인계/재배정, 정거장/Identity/요청/일반 운반, 경로/이동/관측/배터리/도착 |
| [아이템과 저장](ItemsAndStorage.md) | 13 | 아이템·소유권·요청, 보관·입출고·입력 슬롯, 현장 내부 World Spawn 거부 |
| [벨트와 분배 및 합류](BeltsAndRouting.md) | 6 | 벨트 속도·실제 이동·프레임 계획, 라우팅 상태·전달 결정 |
| [채굴과 제작](Production.md) | 14 | 작업 상태·결정, 레시피 설정, 결과와 출력 대기 실물 |
| [월드와 청크 및 자원](WorldAndResources.md) | 12 | 월드·바닥 설정, 청크 요청·생성 기록, 자원 노드 |
| [프리팹과 시뮬레이션 시작 상태](Prefabs.md) | 10 | 프리팹 DB, 준비 태그, 중단 오류, 드론 프리팹 정의 |

## 엔티티에서 찾아가기

| 엔티티 범주 | 대표 부착 데이터와 진입점 |
| --- | --- |
| 월드 아이템 | [ItemIdentity](ItemsAndStorage.md#itemidentity), [GridPosition](CommonAndSpatial.md#gridposition), 아이템 자체의 [이동 상태](BeltsAndRouting.md#beltmovementstate)와 [입고 결정](ItemsAndStorage.md#buildingiteminputdecision) |
| 완공 건물 | [BuildingType](Buildings.md#buildingtype), [BuildingFootprint](Buildings.md#buildingfootprint), [PlacementStamp](Buildings.md#placementstamp), GridPosition/Direction과 타입별 저장·생산·라우팅 데이터 |
| 공사 현장 | [ConstructionSite](Construction.md#constructionsite), [ConstructionMaterialRequirementElement](Construction.md#constructionmaterialrequirementelement), 건물 공통 위치·크기·방향 |
| 드론 작업/배정/수행자 | [DroneLogisticsTask](DroneLogistics.md#dronelogisticstask), [DroneTaskAssignment](DroneLogistics.md#dronetaskassignment), [DroneWorker](DroneLogistics.md#droneworker), [DroneWorkerAssignment](DroneLogistics.md#droneworkerassignment), [DroneCargoState](DroneLogistics.md#dronecargostate), [DroneBatteryState](DroneLogistics.md#dronebatterystate) |
| 드론 정거장/정박/보관 | [DroneStation](DroneLogistics.md#dronestation), [DroneStationStorage](DroneLogistics.md#dronestationstorage), [DockedDroneElement](DroneLogistics.md#dockeddroneelement), [DroneDocked](DroneLogistics.md#dronedocked), [DroneActivityState](DroneLogistics.md#droneactivitystate) |
| 건물의 저장품과 생산품 목록 | 건물에 붙는 [StorageSlotElement](ItemsAndStorage.md#storageslotelement)와 [ProductSlotElement](Production.md#productslotelement). 각 슬롯의 수량이 실제 재고다. |
| 일회성 요청 엔티티 | [SpawnBuildingRequest](Buildings.md#spawnbuildingrequest), [DemolishBuildingRequest](Buildings.md#demolishbuildingrequest), [SpawnItemRequest](ItemsAndStorage.md#spawnitemrequest), [BuildingPlacementRequest](Construction.md#buildingplacementrequest), 공사·레시피 요청 |
| 자원 노드 | [ResourceNode](WorldAndResources.md#resourcenode), GridPosition. 현재 매장량은 설정/프리팹 DB와 분리된다. |
| 설정·프리팹·공간 조회 싱글톤 | [ItemRegistry](ItemsAndStorage.md#itemregistry), [RecipeRegistry](Production.md#reciperegistry), [BuildingConfig](Buildings.md#buildingconfig), [월드 설정](WorldAndResources.md#resourcegenerationsettings), [프리팹 DB](Prefabs.md), [공간 인덱스](CommonAndSpatial.md#공간-인덱스의-공통-처리) |

대표 조합을 보여 주는 표이며 모든 엔티티의 전체 archetype 목록은 아니다. 타입별 부착 조건과 생성 경로는 하위 문서에 명시한다.

### 드론 타입 빠른 조회

| 타입 | 역할 | 정의 |
| --- | --- | --- |
| [DroneBatteryState](DroneLogistics.md#dronebatterystate) | 배터리 현재량 | [DroneBatteryState.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneBatteryState.cs) |
| [DroneStation](DroneLogistics.md#dronestation) | 역할 마커 | [DroneStationComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneStationComponents.cs) |
| [DroneStationStorage](DroneLogistics.md#dronestationstorage) | 전용 슬롯 구간 | [보관/활동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationStorageComponents.cs) |
| [DockedDroneElement](DroneLogistics.md#dockeddroneelement) | 활성 정박 역참조 버퍼 | [보관/활동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationStorageComponents.cs) |
| [DroneDocked](DroneLogistics.md#dronedocked) | 수행자 정박 원본 | [보관/활동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationStorageComponents.cs) |
| [DroneActivityState](DroneLogistics.md#droneactivitystate) | 수행자 자체 활동 | [보관/활동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationStorageComponents.cs) |
| [DroneBatteryConfig](DroneLogistics.md#dronebatteryconfig) | 읽기 전용 최대 배터리 | [보관/활동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationStorageComponents.cs) |
| [DroneStationRequest](DroneLogistics.md#dronestationrequest) | 접수 순서 요청 | [요청 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationRequests.cs) |
| [DroneTaskRequest / Decision / Execution / Result](DroneLogistics.md#dronetaskrequest--dronetaskrequestdecision--dronetaskrequestexecution--dronetaskrequestresult) | 작업 생성/진행 중 취소/일반 바닥 단일 및 일회 범위 회수와 외부 결과 | [요청 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskRequests.cs) |
| [DroneTaskGenerationBlockElement / DecisionElement](DroneLogistics.md#dronetaskgenerationblockelement--dronetaskgenerationdecisionelement) | 사용자 자동 생성 차단 원본/이번 틱 의도 | [제어 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskRequests.cs) |
| [DroneStationDecision](DroneLogistics.md#dronestationdecision) | 자격/슬롯 승인 | [요청 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationRequests.cs) |
| [DroneStationResult](DroneLogistics.md#dronestationresult) | 자동/외부 호출자별 소비 결과 | [요청 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationRequests.cs) |
| [DroneAutomaticStationRequest](DroneLogistics.md#droneautomaticstationrequest) | 자동 정거장 결과 소비와 수요 기반 출고 중재 입력 | [표식 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneAutomaticStationRequest.cs) |
| [DroneReturnReservationElement](DroneLogistics.md#dronereturnreservationelement) | 이번 틱 귀환 차단 scratch | [버퍼 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneReturnReservationElement.cs) |
| [DroneStationRequestSequence](DroneLogistics.md#dronestationrequestsequence) | World 접수 순번 | [요청 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneStationRequests.cs) |
| [DroneStationNetworkDecision](DroneLogistics.md#dronestationnetworkdecision) | 이번 틱 연결 판단 | [DroneStationComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneStationComponents.cs) |
| [DroneStationNetwork](DroneLogistics.md#dronestationnetwork) | 공개 연결 | [DroneStationComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneStationComponents.cs) |
| [DroneStationSpatialIndex](DroneLogistics.md#dronestationspatialindex) | 파생 범위 조회 | [DroneStationSpatialIndex.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneStationSpatialIndex.cs) |
| [DroneStationSpatialIndexFence](DroneLogistics.md#dronestationspatialindexfence) | 공유 자료 의존성 | [DroneStationSpatialIndex.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneStationSpatialIndex.cs) |

[DroneLogisticsTask](DroneLogistics.md#dronelogisticstask)는 Execution이, [DroneTaskAssignment](DroneLogistics.md#dronetaskassignment)는 Publish가 생성 명령을 기록하며 EndSimulation에 실체화하며 다음 틱부터 사용한다. [DroneWorker](DroneLogistics.md#droneworker)는 수행자 표시이고 [DroneCapacityState](DroneLogistics.md#dronecapacitystate)는 World 공통 적재량이다. 정거장 Lifecycle은 슬롯 수량으로 수납/재고 출고를 관리하고 정박 해제는 현재 수행자를 사용한다. 실제 이동/충전은 각각 Movement/Charging Execution이 소유하며 연구 속도 보너스의 Writer/소비 경계는 [연구 계약](Research.md)을 따른다.

## 실행 단계와 데이터가 확정되는 시점

Initialization은 설정을 게시하고 프리팹 DB를 검증한다. [GameSimulationGroup](../../../Assets/Scripts/Phases/GameSimulationGroup.cs)은 틱 시작에 PrefabDatabaseReady와 SimulationFatalError를 검사한다. Power 실패는 EndPower에서 공통 Fatal의 StopScope=RemainingDomains로 같은 틱 Building/Drone을 차단한다. 중간 EndBuilding에서 Fatal이 확정되면 기존대로 현재 틱을 완주하고 다음 틱부터 차단한다.

```mermaid
flowchart LR
    C["Command · EndCommand"] --> P["Preparation · 작업 의도/수요"]
    P --> PW["PowerSimulation<br/>Decision → Reservation → Execution → StateApply · EndPower"]
    PW --> B["BuildingSimulation<br/>Decision → Reservation → Execution → StateApply · 완공"]
    B --> EB["EndBuilding"]
    EB --> D["DroneSimulation<br/>Decision → Reservation → Execution → StateApply"]
    D --> ES["SimulationCommit · EndSimulation"]
    ES --> S["Synchronization"]
```

| 경계 | 컴포넌트를 읽을 때 구분할 현재 동작 |
| --- | --- |
| Command 종료 | EndCommand는 자원·현장 생성·취소 반환·요청 소비 등을 확정한다. 공간 인덱스 등록 시점과 다르다. |
| Preparation | 이번 틱 전력과 독립적으로 채굴/제작 가능 여부와 요청 수요를 준비한다. 실패 신호·공급 결과를 초기화한다. |
| Power 종료 | 선택/망/가용량·예산·최종 검사·석탄 전환/배정 소비·공급 게시를 끝내고 EndPower에서 망/연료 실물을 확정한다. 전환 공간은 이번 틱 입고에 쓰며 새 입고는 다음 틱 연료다. |
| 건물 내부 | Decision 후보 뒤 저장 슬롯/벨트 목적지를 중재한다. Execution은 벨트 진행·채굴/제작 진행·재료 선소비·결과를 반영하고 StateApply는 일반 입출고·Ownership·생성과 삭제를 처리한다. 같은 틱 입고 재료로 재차 생산 판단하지 않는다. |
| 완공 | Construction은 BuildingStateApply OrderLast로 현재 Owner/GridPosition·활성 Destroy와 지난 틱 도착량을 검사한다. 이번 틱 드론 납품·회수는 다음 틱에 판정한다. |
| 건물 종료 | EndBuilding은 건물·아이템 생성/삭제·반환/환급·렌더 변경을 확정한다. 모든 결과는 같은 틱 드론 입력으로 보이되 기존 공급원·품목 제한을 지킨다. 새 건물의 자체 동작은 다음 틱부터다. |
| 드론 계획 | Decision은 후보·의도·자격을 작성한다. Reservation은 후보를 읽어 공개 대기 기록에 선택/현장 예약을 보관한다. Execution OrderFirst는 건물 종료 상태의 실물·수량·슬롯 계획을 모두 준비한다. |
| 드론 반영 | Lifecycle은 접수 순서로 계획 현재 원본을 검사하고 공통 Ownership API의 성공분을 배정·도착량/예약에 정산한다. 드론 처리 중 새 수집품·새 공간은 계획에 더하지 않는다. Publish는 OrderLast로 최종 검사·롤백·공개 기록을 한다. |
| 최종 확정 | EndSimulation은 작업·경로·배정·개별 예약·인계 결과를 공개하고 요청/계획·종료 엔티티를 제거한다. 새 작업·배정·경로는 다음 틱부터 쓴다. |
| Synchronization | 원본 ECS 상태로 공간 인덱스를 재구축한다. WorldInvariantValidationSystem은 마지막이다. 중간 ECB 재생만으로 맵이 갱신되지는 않는다. |

각 그룹은 한 번 실행한다. 같은 부모 그룹의 도메인 순서와 각 그룹 내부 UpdateBefore/After·OrderLast를 구분하고 Job/Fence 의존성을 유지한다. 근거: [건물 그룹](../../../Assets/Scripts/Phases/Buildings/BuildingSimulationGroup.cs), [드론 그룹](../../../Assets/Scripts/Phases/Drones/DroneSimulationGroup.cs), [완공](../../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs), [드론 인계](../../../Assets/Scripts/Systems/Drones/StateApply/DroneTaskLifecycleApplySystem.cs).
## 생명주기 표기

- **일반 컴포넌트:** 엔티티 상태/설정/참조를 유지한다. 이름이 Decision이어도 enableable이 아닐 수 있다.
- **enableable:** 부착 여부와 활성 여부가 별개다. 처리 후 비활성화하는 타입과 다음 Decision에서 덮어쓰는 타입을 각 항목에서 구분한다.
- **버퍼 요소:** 버퍼가 붙은 엔티티가 목록을 소유한다. 버퍼 Clear, 요소 제거, 버퍼 참조 대상 엔티티 파괴는 서로 다른 동작이다.
- **요청:** 별도 요청 엔티티를 삭제하는 경로와 기존 엔티티에서 요청 컴포넌트를 비활성화하는 경로가 있다. 준비 대기로 유지하는 조건도 별도다.
- **정의만 존재 또는 생성 경로 없음:** 현재 `Assets/Scripts`에서 확인한 연결 상태다. 테스트의 직접 구성은 제품 런타임 Producer가 구현되어 있다는 증거로 사용하지 않았다.

`IRequestComponent`/`IEnableableRequest`/`IFenceComponent` 인터페이스 자체와 enum·일반 struct는 총 103개에 세지 않았다. 해당 인터페이스를 구현한 실제 요청·Fence struct는 `IComponentData`의 간접 구현이므로 포함한다. Unity 제공 `LocalTransform`/`Prefab`/`DisableRendering` 등은 연결 설명에 포함하고 독립 조사 타입에서는 제외했다. MonoBehaviour/Authoring은 ECS 생성 출처나 Reader일 때만 설명한다.

## 전체 컴포넌트 색인

종류의 **상태**는 일반 IComponentData, **활성 상태**는 IEnableableComponent 구현, **버퍼**는 IBufferElementData를 뜻한다. 활성 상태에는 IEnableableRequest의 간접 구현도 포함했다.

### 전력 계약 (Task 8.1~8.7)

Preparation/Power 분리와 전신주/참가자 연결·망 수명주기·석탄 전환/배정 소비·Miner/Crafter 공급 반영을 연결했다. Unity 컴파일과 이번 준비/결정 분리·공통 Fatal·Job 의존성 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다. Play Mode·베이킹·Player 빌드·성능은 미수행이다. 연구/충전의 실제 Producer와 Play Mode·Player 빌드·성능은 이번 검증 범위에 포함하지 않는다.

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [PowerPole](PowerGrid.md#상태프레임-계약) | 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerGenerator](PowerGrid.md#상태프레임-계약) | 활성 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerConsumer](PowerGrid.md#상태프레임-계약) | 활성 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerGrid](PowerGrid.md#상태프레임-계약) | 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerGridConnection](PowerGrid.md#상태프레임-계약) | 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [FuelEnergyState](PowerGrid.md#상태프레임-계약) | 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerDemand](PowerGrid.md#상태프레임-계약) | 활성 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerSupplyResult](PowerGrid.md#상태프레임-계약) | 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerGeneratorSupplyPlan](PowerGrid.md#상태프레임-계약) | 활성 상태 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerSupplyReservation](PowerGrid.md#상태프레임-계약) | 예약 계획 | [PowerComponents.cs](../../../Assets/Scripts/Components/Power/PowerComponents.cs) |
| [PowerGridTopologyDecision](PowerGrid.md#상태프레임-계약) | 상태 | [PowerGridTopologyDecision.cs](../../../Assets/Scripts/Components/Power/PowerGridTopologyDecision.cs) |
| [PowerGridConnectionDecision](PowerGrid.md#상태프레임-계약) | 결정 | [PowerGridConnectionDecision.cs](../../../Assets/Scripts/Components/Power/PowerGridConnectionDecision.cs) |
| [PowerGridConnectionIndex](PowerGrid.md#상태프레임-계약) | 상태 | [PowerGridConnectionIndex.cs](../../../Assets/Scripts/Components/Power/PowerGridConnectionIndex.cs) |
| [PowerGridConnectionIndexFence](PowerGrid.md#상태프레임-계약) | 상태 | [PowerGridConnectionIndex.cs](../../../Assets/Scripts/Components/Power/PowerGridConnectionIndex.cs) |

### 공통 좌표와 공간 인덱스

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [BeltSpatialIndex](CommonAndSpatial.md#beltspatialindex) | 상태 | [BeltSpatialIndex.cs](../../../Assets/Scripts/Components/Belts/BeltSpatialIndex.cs) |
| [BeltSpatialIndexFence](CommonAndSpatial.md#beltspatialindexfence) | 상태 | [BeltSpatialIndex.cs](../../../Assets/Scripts/Components/Belts/BeltSpatialIndex.cs) |
| [BuildingSpatialIndex](CommonAndSpatial.md#buildingspatialindex) | 상태 | [BuildingSpatialIndex.cs](../../../Assets/Scripts/Components/Buildings/BuildingSpatialIndex.cs) |
| [BuildingSpatialIndexFence](CommonAndSpatial.md#buildingspatialindexfence) | 상태 | [BuildingSpatialIndex.cs](../../../Assets/Scripts/Components/Buildings/BuildingSpatialIndex.cs) |
| [Direction](CommonAndSpatial.md#direction) | 상태 | [GridComponents.cs](../../../Assets/Scripts/Components/Common/GridComponents.cs) |
| [GridPosition](CommonAndSpatial.md#gridposition) | 상태 | [GridComponents.cs](../../../Assets/Scripts/Components/Common/GridComponents.cs) |
| [ItemSpatialIndex](CommonAndSpatial.md#itemspatialindex) | 상태 | [ItemSpatialIndex.cs](../../../Assets/Scripts/Components/Items/ItemSpatialIndex.cs) |
| [ItemSpatialIndexFence](CommonAndSpatial.md#itemspatialindexfence) | 상태 | [ItemSpatialIndex.cs](../../../Assets/Scripts/Components/Items/ItemSpatialIndex.cs) |
| [ResourceSpatialIndex](CommonAndSpatial.md#resourcespatialindex) | 상태 | [ResourceSpatialIndex.cs](../../../Assets/Scripts/Components/Resources/ResourceSpatialIndex.cs) |
| [ResourceSpatialIndexFence](CommonAndSpatial.md#resourcespatialindexfence) | 상태 | [ResourceSpatialIndex.cs](../../../Assets/Scripts/Components/Resources/ResourceSpatialIndex.cs) |

### 건물과 건물 설정

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [BuildingConfig](Buildings.md#buildingconfig) | 상태 | [BuildingConfigComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingConfigComponents.cs) |
| [BuildingConfigElement](Buildings.md#buildingconfigelement) | 버퍼 | [BuildingConfigComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingConfigComponents.cs) |
| [BuildingConstructionMaterialElement](Buildings.md#buildingconstructionmaterialelement) | 버퍼 | [BuildingConfigComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingConfigComponents.cs) |
| [BuildingFootprint](Buildings.md#buildingfootprint) | 상태 | [BuildingComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingComponents.cs) |
| [BuildingRuntimeConfig](Buildings.md#buildingruntimeconfig) | 상태 | [BuildingRuntimeConfigComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingRuntimeConfigComponents.cs) |
| [BuildingRuntimeConfigElement](Buildings.md#buildingruntimeconfigelement) | 버퍼 | [BuildingRuntimeConfigComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingRuntimeConfigComponents.cs) |
| [BuildingType](Buildings.md#buildingtype) | 상태 | [BuildingComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingComponents.cs) |
| [DemolishBuildingRequest](Buildings.md#demolishbuildingrequest) | 상태 | [BuildingRequests.cs](../../../Assets/Scripts/Components/Buildings/BuildingRequests.cs) |
| [IndestructibleBuilding](Buildings.md#indestructiblebuilding) | 상태 | [BuildingComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingComponents.cs) |
| [PendingBuildingDemolition](Buildings.md#pendingbuildingdemolition) | 승인 중단/root 연결 | [BuildingComponents.cs](../../../Assets/Scripts/Components/Buildings/BuildingComponents.cs) |
| [PlacementStamp](Buildings.md#placementstamp) | 상태 | [PlacementStamp.cs](../../../Assets/Scripts/Components/Buildings/PlacementStamp.cs) |
| [GameBootstrapRequest](Buildings.md#gamebootstraprequest) | 초기 생성/지급 요청 | [GameBootstrapComponents.cs](../../../Assets/Scripts/Components/Buildings/GameBootstrapComponents.cs) |
| [GameBootstrapState](Buildings.md#gamebootstrapstate) | World 부트스트랩 공개 기록 | [GameBootstrapComponents.cs](../../../Assets/Scripts/Components/Buildings/GameBootstrapComponents.cs) |
| [SpawnBuildingRequest](Buildings.md#spawnbuildingrequest) | 상태 | [BuildingRequests.cs](../../../Assets/Scripts/Components/Buildings/BuildingRequests.cs) |

### 배치와 공사

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [BuildingPlacementRequest](Construction.md#buildingplacementrequest) | 상태 | [BuildingPlacementRequests.cs](../../../Assets/Scripts/Components/Construction/BuildingPlacementRequests.cs) |
| [BuildingPlacementReceiptSequence](Construction.md#buildingplacementreceiptsequence) | 상태 | [BuildingPlacementRequests.cs](../../../Assets/Scripts/Components/Construction/BuildingPlacementRequests.cs) |
| [CancelConstructionRequest](Construction.md#cancelconstructionrequest) | 상태 | [ConstructionRequests.cs](../../../Assets/Scripts/Components/Construction/ConstructionRequests.cs) |
| [ConstructionMaterialRequirementElement](Construction.md#constructionmaterialrequirementelement) | 버퍼 | [ConstructionComponents.cs](../../../Assets/Scripts/Components/Construction/ConstructionComponents.cs) |
| [ConstructionSite](Construction.md#constructionsite) | 상태 | [ConstructionComponents.cs](../../../Assets/Scripts/Components/Construction/ConstructionComponents.cs) |
| [PlacementRequestCandidateElement](Construction.md#placementrequestcandidateelement) | 버퍼 | [BuildingPlacementRequests.cs](../../../Assets/Scripts/Components/Construction/BuildingPlacementRequests.cs) |

### 드론 작업 관리 계약

일반 운반의 요청/계획과 부분 footprint 필터는 [작업 계획 명세](../../Specifications/DroneTaskPlanning.md)를 따른다. 실제 경로/이동은 [이동 명세](../../Specifications/DroneMovement.md), 자동 픽업/납품과 실제 완료량은 [픽업](../../Specifications/DronePickup.md)/[납품 명세](../../Specifications/DroneDelivery.md)에 연결했다.


작업·후보·현장 예약·배정 경로와 실제 수행부·행동 인계의 미구현 범위를 각 항목에서 구분한다.

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [DroneLogisticsTask](DroneLogistics.md#dronelogisticstask) | 상태 | [DroneTaskComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskComponents.cs) |
| [DroneTaskSequence](DroneLogistics.md#dronetasksequence) | 상태 | [DroneTaskSequence.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskSequence.cs) |
| [DroneRecoveryPending](DroneLogistics.md#dronerecoverypending) | 표시 | [DroneRecoveryPending.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneRecoveryPending.cs) |
| [DroneTaskCandidateDecisionElement](DroneLogistics.md#dronetaskcandidatedecisionelement) | 한 틱 순수 배정 후보 버퍼 | [DroneTaskCandidateDecisionElement.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskCandidateDecisionElement.cs) |
| [DroneTaskPendingPublicationElement](DroneLogistics.md#dronetaskpendingpublicationelement) | 선택·공개 대기 예약 버퍼 | [DroneTaskPendingPublicationElement.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskPendingPublicationElement.cs) |
| [DroneRouteDecisionElement](DroneLogistics.md#droneroutedecisionelement) | 결정 버퍼 | [DroneRouteDecisionElement.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneRouteDecisionElement.cs) |
| [DroneTaskCreationDecisionElement](DroneLogistics.md#dronetaskcreationdecisionelement) | 결정 버퍼 | [DroneTaskCreationDecisionElement.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskCreationDecisionElement.cs) |
| [DroneTaskInvalidationDecisionElement](DroneLogistics.md#dronetaskinvalidationdecisionelement) | 무효화 결정 버퍼 | [DroneTaskInvalidationDecisionElement.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskInvalidationDecisionElement.cs) |
| [DroneTaskAssignment](DroneLogistics.md#dronetaskassignment) | 상태 | [DroneTaskComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTaskComponents.cs) |
| [ConstructionSupplyReservation](DroneLogistics.md#constructionsupplyreservation) | 상태 | [ConstructionSupplyReservation.cs](../../../Assets/Scripts/Components/Construction/ConstructionSupplyReservation.cs) |
| [DroneWorker](DroneLogistics.md#droneworker) | 수행자 표시 | [DroneWorkerComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneWorkerComponents.cs) |
| [DroneCapacityState](DroneLogistics.md#dronecapacitystate) | 공통 적재량 상태 | [DroneCapacityState.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneCapacityState.cs) |
| [DroneAutomaticActionRequest](DroneLogistics.md#droneautomaticactionrequest) | 자동 픽업/납품 요청/결과의 수명 소유 표식 | [정의](../../../Assets/Scripts/Components/DroneLogistics/DroneAutomaticActionRequest.cs) |
| [DroneMovementConfig](DroneLogistics.md#dronemovementconfig) | 이동 속도/거리 소비 설정 | [이동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneMovementComponents.cs) |
| [DroneMovementState](DroneLogistics.md#dronemovementstate) | 충전 경유/비상 귀환 목적지 | [이동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneMovementComponents.cs) |
| [DroneMovementDecision](DroneLogistics.md#dronemovementdecision) | 이번 틱 이동 판단 | [이동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneMovementComponents.cs) |
| [DroneMovementResult](DroneLogistics.md#dronemovementresult) | 실제 도착/중단 결과 | [이동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneMovementComponents.cs) |
| [DroneRouteEvaluationDecision](DroneLogistics.md#dronerouteevaluationdecision) | 이번 틱 내부 경로 평가 | [이동 정의](../../../Assets/Scripts/Components/DroneLogistics/DroneMovementComponents.cs) |
| [DroneWorkerObservation](DroneLogistics.md#droneworkerobservation) | 관측 상태 | [DroneWorkerComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneWorkerComponents.cs) |
| [DroneWorkerAssignment](DroneLogistics.md#droneworkerassignment) | 상태 | [DroneWorkerComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneWorkerComponents.cs) |
| [DroneCargoState](DroneLogistics.md#dronecargostate) | 상태 | [DroneWorkerComponents.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneWorkerComponents.cs) |
| [DroneRouteEvaluationRequest](DroneLogistics.md#dronerouteevaluationrequest) | 요청 | [DroneRouteContracts.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneRouteContracts.cs) |
| [DroneRouteEvaluationResult](DroneLogistics.md#dronerouteevaluationresult) | 결과 | [DroneRouteContracts.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneRouteContracts.cs) |
| [DroneActionReadyRequest](DroneLogistics.md#droneactionreadyrequest) | 요청 | [DroneActionContracts.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneActionContracts.cs) |
| [DroneItemTransferDecision](DroneLogistics.md#droneitemtransferdecision) | 판단·수량 계획 | [DroneItemTransferDecisions.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneItemTransferDecisions.cs) |
| [DroneItemTransferItemDecisionElement](DroneLogistics.md#droneitemtransferitemdecisionelement) | 실물 ID 계획 버퍼 | [DroneItemTransferDecisions.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneItemTransferDecisions.cs) |
| [DroneItemTransferSlotDecisionElement](DroneLogistics.md#droneitemtransferslotdecisionelement) | 기존 슬롯 계획 버퍼 | [DroneItemTransferDecisions.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneItemTransferDecisions.cs) |
| [DroneActionReceiptSequence](DroneLogistics.md#droneactionreceiptsequence) | 접수 순번 상태 | [DroneActionReceiptSequence.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneActionReceiptSequence.cs) |
| [DroneItemTransferResult](DroneLogistics.md#droneitemtransferresult) | 결과 | [DroneActionContracts.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneActionContracts.cs) |
| [DroneTransportRequirement / DroneTransportPlanDecisionElement](DroneLogistics.md#dronetransportrequirement--dronetransportplandecisionelement) | 일회성 요구 / 판단 버퍼 | [DroneTransportPlanning.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTransportPlanning.cs) |
| [DroneTransportProgress / DroneTransportReservation / DroneTransportPendingReservationElement](DroneLogistics.md#dronetransportprogress--dronetransportreservation--dronetransportpendingreservationelement) | 작업별 완료/확보량 / 개별 확보 기록 / 미인계 승인 버퍼 | [DroneTransportPlanning.cs](../../../Assets/Scripts/Components/DroneLogistics/DroneTransportPlanning.cs) |

### 아이템과 저장

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [BuildingInputSlotElement](ItemsAndStorage.md#buildinginputslotelement) | 버퍼 | [BuildingInputSlotElement.cs](../../../Assets/Scripts/Components/Storage/BuildingInputSlotElement.cs) |
| [BuildingItemInputDecision](ItemsAndStorage.md#buildingiteminputdecision) | 활성 상태 | [BuildingItemDecisions.cs](../../../Assets/Scripts/Components/Storage/BuildingItemDecisions.cs) |
| [BuildingItemOutputDecision](ItemsAndStorage.md#buildingitemoutputdecision) | 활성 상태 | [BuildingItemDecisions.cs](../../../Assets/Scripts/Components/Storage/BuildingItemDecisions.cs) |
| [DestroyItemRequest](ItemsAndStorage.md#destroyitemrequest) | 활성 상태 | [ItemRequests.cs](../../../Assets/Scripts/Components/Items/ItemRequests.cs) |
| [ItemConfigElement](ItemsAndStorage.md#itemconfigelement) | 버퍼 | [ItemConfigComponents.cs](../../../Assets/Scripts/Components/Items/ItemConfigComponents.cs) |
| [ItemIdentity](ItemsAndStorage.md#itemidentity) | 상태 | [ItemComponents.cs](../../../Assets/Scripts/Components/Items/ItemComponents.cs) |
| [ItemRegistry](ItemsAndStorage.md#itemregistry) | 상태 | [ItemConfigComponents.cs](../../../Assets/Scripts/Components/Items/ItemConfigComponents.cs) |
| [StartingItemConfig](ItemsAndStorage.md#startingitemconfig) | 설정 원본 태그 | [StartingItemConfigComponents.cs](../../../Assets/Scripts/Components/Items/StartingItemConfigComponents.cs) |
| [StartingItemConfigElement](ItemsAndStorage.md#startingitemconfigelement) | 초기 지급 정의 버퍼 | [StartingItemConfigComponents.cs](../../../Assets/Scripts/Components/Items/StartingItemConfigComponents.cs) |
| [SpawnItemRequest](ItemsAndStorage.md#spawnitemrequest) | 상태 | [ItemRequests.cs](../../../Assets/Scripts/Components/Items/ItemRequests.cs) |
| [Storage](ItemsAndStorage.md#storage) | 상태 | [StorageComponents.cs](../../../Assets/Scripts/Components/Storage/StorageComponents.cs) |
| [StorageFilter](ItemsAndStorage.md#storagefilter) | 상태 | [StorageFilterComponents.cs](../../../Assets/Scripts/Components/Storage/StorageFilterComponents.cs) |
| [StorageSlotElement](ItemsAndStorage.md#storageslotelement) | 버퍼 | [StorageComponents.cs](../../../Assets/Scripts/Components/Storage/StorageComponents.cs) |

### 벨트와 분배 및 합류

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [BeltComponent](BeltsAndRouting.md#beltcomponent) | 상태 | [BeltComponents.cs](../../../Assets/Scripts/Components/Belts/BeltComponents.cs) |
| [BeltMovementDecision](BeltsAndRouting.md#beltmovementdecision) | 상태 | [BeltDecisions.cs](../../../Assets/Scripts/Components/Belts/BeltDecisions.cs) |
| [BeltMovementState](BeltsAndRouting.md#beltmovementstate) | 활성 상태 | [BeltComponents.cs](../../../Assets/Scripts/Components/Belts/BeltComponents.cs) |
| [BuildingCornerRenderVariants](BeltsAndRouting.md#buildingcornerrendervariants) | 표시 상태 | [BuildingCornerRenderVariants.cs](../../../Assets/Scripts/Components/Buildings/BuildingCornerRenderVariants.cs) |
| [MergerRoutingState](BeltsAndRouting.md#mergerroutingstate) | 상태 | [RoutingComponents.cs](../../../Assets/Scripts/Components/Routing/RoutingComponents.cs) |
| [RoutingTransferDecision](BeltsAndRouting.md#routingtransferdecision) | 활성 상태 | [RoutingDecisions.cs](../../../Assets/Scripts/Components/Routing/RoutingDecisions.cs) |
| [SplitterRoutingState](BeltsAndRouting.md#splitterroutingstate) | 상태 | [RoutingComponents.cs](../../../Assets/Scripts/Components/Routing/RoutingComponents.cs) |

### 채굴과 제작

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [ChangeCrafterRecipeRequest](Production.md#changecrafterreciperequest) | 상태 | [CrafterRequests.cs](../../../Assets/Scripts/Components/Production/Crafting/CrafterRequests.cs) |
| [MinerWorkPreparation](Production.md#minerworkpreparation) | 활성 상태 | [MinerWorkPreparation.cs](../../../Assets/Scripts/Components/Production/Mining/MinerWorkPreparation.cs) |
| [CrafterWorkPreparation](Production.md#crafterworkpreparation) | 활성 상태 | [CrafterWorkPreparation.cs](../../../Assets/Scripts/Components/Production/Crafting/CrafterWorkPreparation.cs) |
| [CrafterDecision](Production.md#crafterdecision) | 활성 상태 | [CrafterDecisions.cs](../../../Assets/Scripts/Components/Production/Crafting/CrafterDecisions.cs) |
| [CrafterState](Production.md#crafterstate) | 상태 | [CrafterComponents.cs](../../../Assets/Scripts/Components/Production/Crafting/CrafterComponents.cs) |
| [CrafterStateDecision](Production.md#crafterstatedecision) | 활성 상태 | [CrafterDecisions.cs](../../../Assets/Scripts/Components/Production/Crafting/CrafterDecisions.cs) |
| [MinerDecision](Production.md#minerdecision) | 활성 상태 | [MinerDecisions.cs](../../../Assets/Scripts/Components/Production/Mining/MinerDecisions.cs) |
| [MinerState](Production.md#minerstate) | 상태 | [MinerComponents.cs](../../../Assets/Scripts/Components/Production/Mining/MinerComponents.cs) |
| [ProductSlotElement](Production.md#productslotelement) | 버퍼 | [ProductComponents.cs](../../../Assets/Scripts/Components/Production/ProductComponents.cs) |
| [ProductResult](Production.md#productresult) | 버퍼 | [ProductResults.cs](../../../Assets/Scripts/Components/Production/ProductResults.cs) |
| [RecipeConfigElement](Production.md#recipeconfigelement) | 버퍼 | [RecipeConfigComponents.cs](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs) |
| [RecipeIngredientElement](Production.md#recipeingredientelement) | 버퍼 | [RecipeConfigComponents.cs](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs) |
| [RecipeOutputElement](Production.md#recipeoutputelement) | 버퍼 | [RecipeConfigComponents.cs](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs) |
| [RecipeRegistry](Production.md#reciperegistry) | 상태 | [RecipeConfigComponents.cs](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs) |

### 월드와 청크 및 자원

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [ChunkLoadRequestElement](WorldAndResources.md#chunkloadrequestelement) | 버퍼 | [ChunkRequests.cs](../../../Assets/Scripts/Components/World/ChunkRequests.cs) |
| [ChunkLoadRequestQueue](WorldAndResources.md#chunkloadrequestqueue) | 상태 | [ChunkRequests.cs](../../../Assets/Scripts/Components/World/ChunkRequests.cs) |
| [FloorBiomeElement](WorldAndResources.md#floorbiomeelement) | 버퍼 | [FloorGenerationConfigComponents.cs](../../../Assets/Scripts/Components/World/FloorGenerationConfigComponents.cs) |
| [FloorGenerationSettings](WorldAndResources.md#floorgenerationsettings) | 상태 | [FloorGenerationConfigComponents.cs](../../../Assets/Scripts/Components/World/FloorGenerationConfigComponents.cs) |
| [FloorVariantElement](WorldAndResources.md#floorvariantelement) | 버퍼 | [FloorGenerationConfigComponents.cs](../../../Assets/Scripts/Components/World/FloorGenerationConfigComponents.cs) |
| [GeneratedChunkCompletedElement](WorldAndResources.md#generatedchunkcompletedelement) | 버퍼 | [ChunkLifecycleComponents.cs](../../../Assets/Scripts/Components/World/ChunkLifecycleComponents.cs) |
| [GeneratedChunkReadyElement](WorldAndResources.md#generatedchunkreadyelement) | 버퍼 | [ChunkLifecycleComponents.cs](../../../Assets/Scripts/Components/World/ChunkLifecycleComponents.cs) |
| [GeneratedChunkTracker](WorldAndResources.md#generatedchunktracker) | 상태 | [ChunkLifecycleComponents.cs](../../../Assets/Scripts/Components/World/ChunkLifecycleComponents.cs) |
| [ResourceConfig](WorldAndResources.md#resourceconfig) | 상태 | [ResourceConfigComponents.cs](../../../Assets/Scripts/Components/Resources/ResourceConfigComponents.cs) |
| [ResourceGenerationConfigElement](WorldAndResources.md#resourcegenerationconfigelement) | 버퍼 | [ResourceGenerationConfigComponents.cs](../../../Assets/Scripts/Components/World/ResourceGenerationConfigComponents.cs) |
| [ResourceGenerationSettings](WorldAndResources.md#resourcegenerationsettings) | 상태 | [WorldGenerationConfigComponents.cs](../../../Assets/Scripts/Components/World/WorldGenerationConfigComponents.cs) |
| [ResourceNode](WorldAndResources.md#resourcenode) | 상태 | [ResourceComponents.cs](../../../Assets/Scripts/Components/Resources/ResourceComponents.cs) |

### 프리팹과 시뮬레이션 시작 상태

| 컴포넌트 상세 | 종류 | 정의 파일 |
| --- | --- | --- |
| [BuildingPrefabDatabase](Prefabs.md#buildingprefabdatabase) | 상태 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [BuildingPrefabElement](Prefabs.md#buildingprefabelement) | 버퍼 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [DronePrefab](Prefabs.md#droneprefab) | 상태 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [DronePrefabDatabase](Prefabs.md#droneprefabdatabase) | 상태 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [ItemPrefabDatabase](Prefabs.md#itemprefabdatabase) | 상태 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [ItemPrefabElement](Prefabs.md#itemprefabelement) | 버퍼 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [PrefabDatabaseReady](Prefabs.md#prefabdatabaseready) | 상태 | [PrefabDatabaseReadiness.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseReadiness.cs) |
| [ResourcePrefabDatabase](Prefabs.md#resourceprefabdatabase) | 상태 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [ResourcePrefabElement](Prefabs.md#resourceprefabelement) | 버퍼 | [PrefabDatabaseComponents.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseComponents.cs) |
| [SimulationFatalError](Prefabs.md#simulationfatalerror) | 상태 | [PrefabDatabaseReadiness.cs](../../../Assets/Scripts/Components/Prefabs/PrefabDatabaseReadiness.cs) |

## 확인 범위와 문서 유지

최초 작성은 정적 소스 분석이며, 현재도 타입 선언과 문서 항목·링크를 대조한다. 2026-10-04 운송 제거 변경은 컴파일과 관련 5개 EditMode 클래스 41개를 확인했다.  Play Mode·실제 SubScene 베이킹·시각·성능 검증은 수행하지 않았다.

기존 [AGENTS.md](../../../AGENTS.md)는 프로젝트 공통 계약과 탐색 기준이며, [V2 코드 지도](../../architecture%20v2%20plan/CodeMemory/README.md)는 시스템 중심 탐색 보조다. 이 문서 묶음은 컴포넌트별 상세 진입점이다. 미이식 동작과 레거시 정책 차이는 [구현 작업 목록](../../architecture%20v2%20plan/Architecture%20V2%20Tasks.md)의 해당 Task에서 확인하며 현재 컴포넌트 계약을 과거 구조로 대체하지 않는다.

컴포넌트의 정의·생성 위치·Writer·쿼리·소비 방식이 바뀌면 해당 타입 절과 이 색인의 종류/연결을 함께 갱신한다. 엔티티 삭제와 enable 상태 변경, ECB 반영 전후의 설명을 우선 대조하면 생명주기를 이어서 추적할 수 있다.

| 철거 추가 데이터 | 역할 |
| --- | --- |
| [DroneDemolitionDecisionElement](DroneLogistics.md#dronedemolitiondecisionelement) | 이번 틱 공개 도착 확인 의도 |
| [PreparingStationDemolition](DroneLogistics.md#preparingstationdemolition) | 충전/기존 작업을 보존하는 철거 준비와 이관 실적 |
| [DroneStationRelocation](DroneLogistics.md#dronestationrelocation) | 활성 수행자와 작업의 재배치 멤버 인덱스 연결 |
| [DroneStationReservedSlotElement](DroneLogistics.md#dronestationreservedslotelement) | 목적지 전원분의 영속 도착 공간 |
| [DroneStationRelocationCandidateElement](DroneLogistics.md#dronestationrelocationcandidateelement) | 전원분 배치/재계획의 이번 틱 후보 |
| [DroneStationRelocationIntentElement](DroneLogistics.md#dronestationrelocationintentelement) | 최신 원본에 반영할 단계/종료 의도 |
| [DroneStationRelocationRequest](DroneLogistics.md#dronestationrelocationrequest) | 기존 Station 요청과 자기 결과 소비의 소유 표식 |
| [BuildingDemolitionExecutionRequest](DroneLogistics.md#buildingdemolitionexecutionrequest) | root의 일회성 건물 실행 요청 |
| [BuildingDemolitionAutomaticTaskRequest](DroneLogistics.md#buildingdemolitionautomatictaskrequest) | Command 내부 어댑터 요청 수명 |
| [BuildingDemolitionResult](DroneLogistics.md#buildingdemolitionresult) | 실제 건물 처리 결과 |
