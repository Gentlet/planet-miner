# 건물 식별·설정·생성·철거 컴포넌트

주 시설의 자동 생성/시작 지급은 [부트스트랩 계약](../../Specifications/GameBootstrap.md)을 따른다. 초기화는 준비 후 요청을 접수한다. Building StateApply가 주 시설 구성, `StorageSlotElement`의 시작 품목과 수량, `GameBootstrapState`를 기록해 같은 EndBuilding에 공개한다.

## GameBootstrapRequest

- **종류/부착 대상:** 초기화가 만드는 독립 일회성 요청 엔티티의 `IRequestComponent`다. 공통 World 접수 순서로 발급한 `PlacementStamp`를 가진다.
- **Writer/소비:** GameBootstrapInitializationSystem이 설정/프리팹 준비 후 한 번 접수한다. 공개 전 재진입은 같은 요청을 유지하며 GameBootstrapApplySystem이 실제 검증/생성/지급 후 EndBuilding에 소비한다.
- **범위:** 새 주 시설은 원점/Tier 1/Up이다. 기록 없는 기존 주 시설/점유/공간 부족은 생성/지급을 거부하고 공통 Fatal로 중단한다. 자원은 건드리지 않는다.

## GameBootstrapState

- **종류/부착 대상:** World 수명의 별도 singleton 엔티티에 붙는 기록이다. `MainFacility`는 새 게임에서 생성하거나 저장에서 복원한 실제 주 시설을 가리킨다.
- **Writer/공개:** 새 게임의 GameBootstrapApplySystem은 주 시설/초기 재고와 같은 EndBuilding에 게시한다. GameWorldRestore는 저장한 시설과 슬롯을 검증하고 시작을 보류한 별도 World에 게시한다. 복원 World 전환 후에는 초기 지급을 재실행하지 않는다. [저장과 시작 진입](../../Specifications/GameSaveAndStartup.md)
- **Reader/수명:** 재진입의 요청 접수/Apply가 기록과 대상을 확인한다. 정상 기록은 재사용하고 지급 수량을 다시 계산해 추가하지 않는다. 설정/실물 재고/지급 진행도와 구분하며 World 종료까지 유지한다.
- **근거:** [선언](../../../Assets/Scripts/Components/Buildings/GameBootstrapComponents.cs), [접수](../../../Assets/Scripts/Systems/Initialization/GameBootstrapInitializationSystem.cs), [적용](../../../Assets/Scripts/Systems/Buildings/StateApply/GameBootstrapApplySystem.cs).

[전체 색인](README.md) · [배치·공사 컴포넌트](Construction.md)

최초 조사 2026-10-03, 2026-10-06 도메인 분리·드론 인계의 직접 계약을 현재 소스와 대조했다. 아래의 처리·순서는 구현된 호출과 쿼리 기준이며, 이번 문서 감사에서 컴파일·테스트·Play Mode는 실행하지 않았다. `BuildingSpatialIndex`와 Fence는 전체 색인의 공간 인덱스 문서에서 다룬다.

2026-10-04 기존 공사 운송의 전용 공급원 등록·자재 수령·운송 예약 처리를 제거하고 현장 취소·완공을 유지했다. 이후 새 드론 계약의 공급원 선택·현장 공급 예약·신호 기반 실물 인계가 연결되었으며 [드론 문서](DroneLogistics.md)를 따른다.

2026-10-11 티어·표시 이름 후속: 정의의 식별/조회 키는 명시적 양수 BuildingId다. 역할은 건물별 배치·생성 규칙에 쓰고 티어는 역할 메타데이터로 보존한다. 표시 이름은 설정에서만 보관한다. JSON/공개 게시/사전 등록은 무효 또는 중복 ID, 빈 표시 이름, 비양수 크기, 정의 없는 건축 비용과 잘못된 기능 조합을 거절한다. 자동 Init은 기존 Fatal 정책이고 사전 등록 원본은 보존한다. 표시 이름은 중복 허용/125 UTF-8 bytes 이하이며 공개 조회로 제공한다. 티어·표시 이름 도입 당시에는 기존 11종을 1티어로 등록했다. 현재 제품 건물 정의는 15종이다. 초기화 호환 버퍼는 BuildingId 집합으로 대조한다. 해금된 종류/티어의 최소 선택 표시는 [월드 건설 입력](../../Specifications/WorldConstructionInput.md)에 연결했고 정보 UI는 BuildingId로 표시 이름을 읽는다. 설치 건물과 공사 미리보기는 베이크한 이미지 비율을 유지하며 회전 후 기본 메시를 점유 너비에 맞춘다. 공통 표시 변환은 기본 메시 위치를 잡은 뒤 일반 건물의 각 변에 BuildingFootprintUtility.VisualOverlapPerSide를 더한다. BeltTransport가 있는 건물의 겹침 폭은 0이다. 하단 정렬과 원형 자체의 변환은 [표시 계약](../../Specifications/BuildingTierAndDisplayName.md#상태-소유와-전달)을 따른다. 기존 건물 승급은 후속이며 연구 진행/완료 해금은 [연구 계약](Research.md)에 연결되어 있다. [현재 명세](../../Specifications/BuildingTierAndDisplayName.md).

건물의 공통 데이터는 `BuildingIdentity + BuildingFootprint + GridPosition + Direction + PlacementStamp`다. 배치 Command가 만드는 엔티티는 공사 현장이고, 완공 시에는 `ConstructionLifecycleApplySystem`이 공통 생성 유틸리티로 별도의 완공 건물 엔티티를 만든다. `SpawnBuildingRequest`도 같은 유틸리티를 호출한다. 현장은 EndCommand, 완공 건물의 생성·철거는 EndBuilding에서 실체화되고, 그 후 Synchronization에서 공간 인덱스에 반영된다.

현재 제품 건물의 기능 조합으로 생성되는 구성은 다음과 같다. 기능은 BuildingDefinitions의 Features가 결정한다. 아래 구성이 해당 기능의 전체 게임 흐름이나 자동 생성 Producer까지 존재한다는 의미는 아니다.

| 기존 건물 | 공통 데이터 외에 기능 설정으로 부착되는 주요 데이터 |
| --- | --- |
| Belt | `BeltComponent` |
| Miner | `MinerState`, 비활성 `MinerDecision`, 생산품/생산 결과 버퍼, 비활성 출고 결정, 초기 미연결 `PowerGridConnection`·비활성 `PowerGridConnectionDecision` |
| Crafter | `CrafterState`, 비활성 제작/상태 결정, 0슬롯 `Storage`, 빈 Whitelist, 전용 입력 슬롯/보관품/생산품/생산 결과 버퍼, 비활성 출고 결정, 초기 미연결 `PowerGridConnection`·비활성 `PowerGridConnectionDecision` |
| Storage | `Storage`, `StorageSlotElement`, `StorageFilter`, 비활성 출고 결정 |
| DroneStation | 위 저장 구성과 초기 미연결 `PowerGridConnection`·비활성 `PowerGridConnectionDecision` |
| MainFacility | 위 저장 구성과 `IndestructibleBuilding`, `PowerPole`·`PowerGridTopologyDecision`·자기 전신주/미연결 망의 `PowerGridConnection` |
| Splitter, Merger | 해당 Routing 상태, 비활성 `RoutingTransferDecision` |
| PowerPole | `PowerPole`·`PowerGridTopologyDecision`·자기 전신주/미연결 망의 `PowerGridConnection` |
| CoalGenerator | 초기 미연결 `PowerGridConnection`·비활성 `PowerGridConnectionDecision`, 아래 발전 구성과 초기 0 `FuelEnergyState`, FuelStorageSlots와 StorageSlotElement의 독립 연료 구간. 기존 행은 석탄 1슬롯이며 다른 행에는 복수 연료를 지정할 수 있음 |
| ResearchBuilding | 빈 주기/준비 gate/Storage0와 고정 품목 슬롯/현재 입고 한도/회수/기여 버퍼, 초기 미연결 전력 구성. 준비/전력 진행/완료/내부 회수와 전역 보상은 [연구 계약](Research.md)을 따름 |
| ConstructionSite | 완공 생성 함수의 대상에서 제외. 배치 Command가 현장 구성 생성 |

근거: [BuildingLifecycleUtility](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [BuildingPlacementCommandSystem](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs), [ConstructionLifecycleApplySystem](../../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs).

2026-10-15 Power/Preparation 분리 계약: 공통 생성/완공은 비활성 발전/소비 역할과 준비 계획·초기 공급을 부착한다. 연료식 발전은 설정 기반 연료 구간과 연료 잔량 0을 가진다. Preparation의 작업 의도와 Power의 공급/확정 소비를 Miner/Crafter가 읽어 진행/선소비를 제한한다. PowerUsageResult는 제거했다. 현재 연구 작업/정박 충전 준비도 같은 수요 작성자에 연결되며 [연구 계약](Research.md)과 [충전 계약](../../Specifications/DroneCharging.md)을 따른다. 모든 직접 생성/완공은 같은 공통 함수를 사용한다.

## BuildingIdentity

- 완공 건물의 BuildingId를 보관한다. 티어와 표시 이름은 ID로 설정을 조회한다. 공사 현장은 ConstructionSite에 목표 ID를 기록한다.
- 직접 생성/완공/복원은 같은 공통 초기화로 실제 기능 컴포넌트를 부착한다. 일반 보관과 플레이어 필터 편집은 GeneralItemStorage / EditableStorageFilter가 자격을 표현한다.
- Synchronization은 건물과 공사 현장을 함께 점유 인덱스에 등록한다. 배치 판단은 인덱스로 점유를 찾고 실제 벨트와 공사 현장 컴포넌트를 확인한다.
- 저장의 buildingTypeId 필드는 기존 BuildingId를 기록한다. 복원 World에서 실물을 먼저 생성한 뒤 드론 작업의 대상 자격과 연결을 확인한다.

## BuildingFootprint

- **종류·부착 대상·목적:** 일반 `IComponentData`. 현장·완공 건물에 붙는 `Size: int2`는 방향 적용 전 기본 폭·높이다. `GridPosition`은 회전 후 점유 사각형의 좌하단 기준점으로 사용한다.
- **생성:** 크기 원본은 BuildingConfigElement.Footprint이며 종류·티어 조합별로 고정한다. 배치 Command는 Config와 일치하는 후보의 양수 크기만 승인하여 그대로 저장한다. 공사 완료는 현장의 Size를 전달하고 공통 Spawn은 Config와 일치하는지 확인한 뒤 같은 기본 크기를 기록한다. 직접 생성의 int2.zero만 생략이며 Config를 사용한다. 다른 입력은 불일치/무효 시 거절한다. DB 크기와 타입 기본 크기 fallback은 없다.
- **읽기·계산:** `BuildingFootprintUtility.GetEffectiveSize`가 각 축 최소 1 및 Left/Right에서 폭·높이 교환을 처리한다. Decision의 채굴기는 이 영역의 자원을 찾고, Storage/Product 출고 Decision은 회전된 크기로 출구를 계산한다. Synchronization의 건물 공간 등록도 같은 계산으로 점유 셀을 등록한다.
- **단계 경계:** 현장 생성은 EndCommand, 완공 건물 생성은 EndBuilding에 반영된다. 이후 매 Synchronization에서 점유 크기를 다시 읽는다. 저장된 크기에 미리 방향 회전을 적용하지 않는다.
- **수명·결합:** 생성 이후 크기를 갱신하는 런타임 시스템은 현재 없다. 엔티티 삭제 시 함께 제거된다. 배치 후보의 크기 검증, 현장의 기본 크기, 완공으로 전달되는 크기, 각 Reader의 한 번 회전이 연결되어 있다.
- **근거:** [정의](../../../Assets/Scripts/Components/Buildings/BuildingComponents.cs), [크기 계산](../../../Assets/Scripts/Common/BuildingFootprintUtility.cs), [공통 생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [채굴](../../../Assets/Scripts/Systems/Buildings/Preparation/MinerWorkPreparationSystem.cs), [보관품 출고](../../../Assets/Scripts/Systems/Buildings/Decision/StorageItemOutputDecisionSystem.cs), [생산품 출고](../../../Assets/Scripts/Systems/Buildings/Decision/ProductItemOutputDecisionSystem.cs), [공간 등록](../../../Assets/Scripts/Systems/Synchronization/BuildingSpatialSyncSystem.cs).

## IndestructibleBuilding

- **종류·부착 대상·목적:** 필드 없는 일반 `IComponentData` 태그. 부착된 건물을 철거 요청의 승인 대상에서 제외한다.
- **생성:** 공통 생성이 Placement의 indestructible 값에 따라 구성해 동일한 건물 생성 경계에 게시한다.
- **읽기:** Command의 `BuildingDemolitionCommandSystem`이 태그 존재를 조회한다. 유효 타입이어도 이 태그가 있으면 요청 삭제를 EndCommand에 기록한다.
- **처리 경계:** MainFacility 타입은 태그와 별도로 명시적으로 거부한다. StateApply의 철거 Job은 Command에서 끝난 정책 검증을 다시 수행하지 않으므로, 승인 이후 대상·철거 조건을 유지하는 요청 계약이 적용된다.
- **수명:** enableable이 아니며 켜고 끄는 상태도 아니다. 런타임 부착 해제 시스템은 없고, 대상 엔티티 또는 World 수명까지 유지된다. 게임 내 철거 요청이 아닌 모든 외부 삭제를 방지하는 장치는 아니다.
- **근거:** [정의](../../../Assets/Scripts/Components/Buildings/BuildingComponents.cs), [MainFacility 구성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [Command 검증](../../../Assets/Scripts/Systems/Command/BuildingDemolitionCommandSystem.cs), [StateApply 소비](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs).

## PlacementStamp

- **종류·부착 대상·목적:** 일반 `IComponentData`. 현장·완공 건물의 `Tick: ulong`, `ReceiptSequence: ulong`, `Order: uint`는 불변 설치 기록이다. `CompareTo`/`IsEarlierThan`은 Tick→양수 접수번호 우선/번호→Order를 비교한다. `Compare`는 표식 유무와 마지막 좌표 x/y도 함께 비교한다.
- **생성:** 배치 Command는 후보 `RequestTick > 0`, 요청 헤더 `RequestTick > 0`, 기존 `BuildingPlacementReceiptSequence.CurrentTick` 순으로 Tick을 선택한다. 요청의 접수번호와 원래 후보 인덱스를 함께 저장해 같은 Tick의 앞 접수 묶음 전체를 우선한다. 공통 Tick은 1로 시작하며 Command가 기존 정상 처리 종료에서 전진한다. 실제 접수 순서와 명시 Tick은 서로 다른 의미다.
- **전달:** 현장 완공은 존재하는 전체 Stamp를 그대로 전달하고, 없으면 기존 default를 전달한다. 직접 스폰은 `SubmitSpawn`이 생략 표식만 공통 Tick/번호로 발급한다. 원시 요청의 생략값은 Apply 준비 묶음에 같은 번호를 발급하고 좌표로 동률을 푼다. 명시 0/0도 `HasPlacementStamp`로 생략과 구별해 보존한다. 동일 벨트 방향 변경은 Stamp를 바꾸지 않는다.
- **읽기:** BuildingDecision의 Splitter/Merger는 인접 벨트 후보의 Stamp를 읽는다. BuildingReservation의 `BeltDestinationReservationSystem`은 출고·라우팅 후보의 출처 Stamp로 목적지 경합 우선순위를 정한다. 드론의 `DroneSchedulingUtility`도 공급 현장 우선순위와 경로 거리 동률의 현장/보관처 비교에 Stamp를 사용한다. 드론 작업 생성 순번·적재품의 최초 순서는 별도 데이터다.
- **비교 경계:** 목적지 예약·라우터 기준 연결·드론은 같은 `PlacementStamp.Compare`를 사용한다. 표식이 있는 후보가 우선하고 같은 Tick에서 양수 접수번호가 0인 명시 기록보다 우선한다. 최종 동률과 모두 미부착은 좌표 x, 이어 y가 작은 쪽이다. 좌표까지 같으면 동순위이며 Entity/방향/Query 순서로 보완하지 않는다. 정상 비중첩 설치의 같은 좌표 중복은 이 비교가 해결하는 문제가 아니다. 생성 후 Stamp를 변경하는 런타임 Writer는 없다.
- **수명·근거:** 건물/현장 삭제까지 유지된다. [정의](../../../Assets/Scripts/Components/Buildings/PlacementStamp.cs), [발급](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs), [완공 승계](../../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs), [Splitter](../../../Assets/Scripts/Systems/Buildings/Decision/SplitterDecisionSystem.cs), [Merger](../../../Assets/Scripts/Systems/Buildings/Decision/MergerDecisionSystem.cs), [목적지 예약과 동률 비교](../../../Assets/Scripts/Systems/Buildings/Reservation/BeltDestinationReservationSystem.cs), [드론 순서·거리 동률 비교](../../../Assets/Scripts/Common/DroneSchedulingUtility.cs).

## BuildingConfig

- **종류·부착 대상·목적:** 필드 없는 일반 `IComponentData`. 건물 인스턴스가 아니라 건물 통합 설정 엔티티를 식별하는 싱글톤 태그다.
- **생성:** `BuildingConfigInitSystem`은 첫 Initialization 업데이트에서 같은 World의 `ItemRegistry` 게시 뒤 실행한다. Resources의 BuildingDefinitions/BuildingConstructionMaterials JSON을 건물 ID로 연결하고 등록된 품목 ID를 기존 품목 인덱스로 해석한 뒤 `BuildingConfigLoader.PublishValidatedConfig`로 즉시 게시한다. 로드/해석/참조 실패는 설정 미게시·로그·즉시 SimulationFatalError로 처리한다. 사전 등록도 필수 버퍼, 건물 정의와 시작 시설 계약을 확인한다. 같은 파일의 `BuildingConfigLoadSystem`은 태그를 기다린 뒤 비활성화한다.
- **결합:** 한 엔티티에 `BuildingConfigElement`, `BuildingConstructionMaterialElement`, 호환 태그 `BuildingRuntimeConfig`와 `BuildingRuntimeConfigElement`가 함께 붙는다. `PublishConfig` 자체는 기존 싱글톤 중복 검사를 하지 않으며, 자동 초기화 진입점이 기존 태그를 검사한다.
- **읽기:** Command 배치는 이 엔티티에서 해금·자재 버퍼를 얻는다. StateApply의 건물 직접 생성/철거와 공사 완료는 태그와 설정 버퍼를 가진 싱글톤 엔티티를 얻어 스펙·환급 자재를 조회한다.
- **수명·처리 경계:** ECB 없이 초기 게시하고 World 종료까지 보존한다. GameSimulationGroup은 이 태그와 스펙/자재 버퍼를 포함한 필수 설정의 준비를 검사한다. 배치·직접 생성·완공은 무설정 fallback을 사용하지 않는다. 공통 Spawn은 대상 종류 설정 누락도 거부하고 호출자의 ECB에 Fatal을 기록한다. 완공은 생성 거부 시 현장·자재를 보존한다. 직접 게시와 사전 등록은 BootstrapOnly 정의 하나를 요구한다. 격리 테스트는 필요한 설정 버퍼를 직접 구성한다.
- **근거:** [정의](../../../Assets/Scripts/Components/Buildings/BuildingConfigComponents.cs), [초기화 두 시스템](../../../Assets/Scripts/Systems/Initialization/BuildingConfigLoadSystem.cs), [게시 함수](../../../Assets/Scripts/Config/BuildingConfigLoader.cs), [배치](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs), [건물 수명주기](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs).

## BuildingConfigElement

- **종류·부착 대상·목적:** `IBufferElementData`. 통합 설정 엔티티에 정의의 BuildingId, Tier, DisplayName, 해금/연구 상태, 방향 적용 전 Footprint와 기능별 설정를 보관한다.
- **생성:** 외부 TableBuilder가 생성한 JSON을 `BuildingConfigLoader`가 해석하여 `PublishValidatedConfig`에서 버퍼에 복사한다. 초기 게시 시 호환 런타임 버퍼에도 Speed/StorageCapacity를 복사한다. 외부 빌더는 크기에 명시적 양수 두 축을 요구한다. 직접 ECS 게시와 사전 등록도 비양수 크기를 거절한다. 생성자도 int2.zero를 1×1로 보충하지 않는다. 제품 Init 실패는 기존 Fatal 정책이다.
- **읽기:** Command의 배치 검증은 Footprint와 IsUnlocked를 같은 스냅샷에서 조회한다. StateApply의 공통 건물 생성은 선언된 기능과 Footprint를 읽어 필요한 컴포넌트를 초기화한다. 연구 작업 준비는 설치된 건물의 BuildingId로 연구 속도를 조회한다.
- **쓰기·현재 연결:** `RequiredResearch`는 정수 연구 ID이며 0은 필요 연구 없음이다. 연구 초기화는 완료 원본과 검증된 보상의 BuildingId가 지정한 행을 해금하고 ResearchProgressApplySystem은 완료 전환의 IsUnlocked를 EndBuilding에 기록한다. 공개 `BuildingConfigLookupUtility.SetBuildingUnlocked`도 지정한 BuildingId의 플래그를 변경할 수 있으나 제품 소스에 이 API 호출자는 없다.
- **조회·수명 경계:** 배치와 현장 완공은 BuildingId로 조회한다. 배치에서 0 또는 미등록 ID는 UnknownBuildingId이며 공통 Spawn의 설정 누락은 Fatal과 Null이다. 다른 티어/기본 스펙으로 보충하지 않는다. 버퍼는 소비·Clear되지 않고 설정 엔티티와 함께 유지된다.
- **근거:** [정의](../../../Assets/Scripts/Components/Buildings/BuildingConfigComponents.cs), [로드·게시](../../../Assets/Scripts/Config/BuildingConfigLoader.cs), [조회·해금 변경 API](../../../Assets/Scripts/Common/BuildingConfigLookupUtility.cs), [배치 검증](../../../Assets/Scripts/Common/BuildingPlacementValidationUtility.cs), [생성 시 스펙 사용](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs).

Task 9.2는 DroneStation.RangeInChunks를 주 시설·정거장의 종류·티어별 범위 원본으로 추가했다. JSON의 features.droneStation.rangeInChunks를 로드하며 음수는 0으로 사용한다. DroneStationNetworkDecisionSystem과 DroneStationSpatialSyncSystem이 원본 위치·방향·footprint와 함께 읽는다. [정거장 명세](../../Specifications/DroneStationNetwork.md)를 따른다.

Task 9.3의 DroneStation.DroneSlots는 종류/티어별 드론 전용 슬롯 원본이다. 현재 주 시설/정거장은 명시적 5칸이며 다른 종류는 0이다. 일반, 드론 전용, 연료 구간의 합계가 MaxStorageSlots 이하여야 한다. 공통 생성은 Storage.SlotCount에 합계, DroneStationStorage에 전용 수, FuelStorageSlots에 연료 구간을 부착한다. 호환 BuildingRuntimeConfigElement의 StorageCapacity는 기존 일반 설정값을 유지한다. [Identity/보관 명세](../../Specifications/DroneIdentityAndStationStorage.md)를 따른다.

## BuildingConstructionMaterialElement

- **종류·부착 대상·목적:** `IBufferElementData`. 통합 설정 엔티티에서 `(BuildingId, ItemType, Quantity)`로 건물 ID별 건축 비용을 정의한다. 현장별 Delivered/Reserved 상태와 구별되는 원본 요구량이다.
- **생성:** 외부 빌더가 건물/품목 ID 참조와 `(buildingId, itemId)` 중복을 검사한다. Unity 로더는 건물 ID를 비용 버퍼에 보존하고 `PublishValidatedConfig`로 초기화 시 게시한다. 직접 ECS 게시와 사전 등록은 변환된 `(BuildingId, ItemType)` 중복을 거부한다. 서로 다른 BuildingId의 같은 품목과 빈 자재 목록은 허용한다. 무효 사전 등록은 원본을 보존한 채 기존 초기화 Fatal로 차단한다. 건물 인스턴스마다 붙이지 않는다.
- **배치에서 읽기:** Command는 설정 버퍼를 임시 NativeArray로 복사하고, 승인된 현장마다 `PopulateRequirements`로 해당 건물의 행을 `ConstructionMaterialRequirementElement`로 만든다. 새 현장의 도착량·예약량은 0이며 EndCommand에 현장과 함께 생성된다.
- **철거에서 읽기:** StateApply의 `DemolishBuildingApplyJob`은 철거 대상 BuildingId와 일치하는 행만 조회하고 Quantity만큼 신규 월드 아이템을 환급 생성한다. 기존 Stored/Product 실물 반환과 별도의 처리다. 환급 프리팹이 없으면 해당 환급 생성은 생략하고 중단 오류를 기록하며 철거 명령 자체는 계속 기록한다.
- **수명·결합:** 설정 버퍼를 소비하거나 차감하지 않는다. 현장의 요구량은 배치 때 복사된 상태이고 철거 환급은 철거 시점 설정을 조회한다. 설정 엔티티/World 수명 동안 유지되며, 품목별 프리팹 DB와 결합해 환급 실물을 만든다.
- **근거:** [정의](../../../Assets/Scripts/Components/Buildings/BuildingConfigComponents.cs), [게시](../../../Assets/Scripts/Config/BuildingConfigLoader.cs), [요구량 복사](../../../Assets/Scripts/Common/BuildingConfigLookupUtility.cs), [배치](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs), [철거 환급](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs).

## BuildingRuntimeConfig

- **종류·부착 대상·목적:** 필드 없는 일반 `IComponentData`. 통합 설정 엔티티에 함께 붙는 호환용 런타임 설정 식별 태그다.
- **생성:** `BuildingConfigLoader.PublishValidatedConfig`가 BuildingConfig 및 세 버퍼와 같은 엔티티에 직접 생성한다. 별도 런타임 설정 엔티티를 자동으로 만들지 않는다.
- **현재 처리:** `Assets/Scripts`의 현재 시스템은 이 태그를 쿼리해서 스펙을 소비하지 않는다. 건물 생성은 `BuildingConfig + BuildingConfigElement`를 조회한다. 따라서 생성되는 호환 데이터이지만 현재 게임 시스템의 스펙 조회 진입점은 아니다.
- **쓰기·수명:** 초기 부착 이후 값을 쓸 필드가 없고 제거·재생성·Clear 과정도 없다. 일반 설정 엔티티와 World 수명을 따른다.
- **결합·근거:** `BuildingRuntimeConfigElement`가 같은 엔티티에 있어야 호환 버퍼를 읽을 수 있다. [정의](../../../Assets/Scripts/Components/Buildings/BuildingRuntimeConfigComponents.cs), [게시 경로](../../../Assets/Scripts/Config/BuildingConfigLoader.cs), [실제 생성 소비자의 쿼리](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs).

## BuildingRuntimeConfigElement

- **종류·부착 대상·목적:** `IBufferElementData`, `InternalBufferCapacity(8)`. 통합 설정 엔티티에서 BuildingId별 Speed/StorageCapacity의 호환 표현을 보관한다. 용량 8은 전체 행 개수 상한이 아니다.
- **생성:** 통합 설정을 게시할 때 `BuildingConfigElement`마다 BuildingId/Speed/StorageCapacity를 복사하여 버퍼에 추가한다. Footprint·해금·건축 비용 필드는 포함하지 않는다.
- **현재 읽기:** 현재 `Assets/Scripts` 시스템에는 이 버퍼를 읽는 소비 경로가 없다. 설정 테스트는 게시된 호환 버퍼를 직접 조회한다.
- **쓰기·동기화:** 초기 복사 이후 두 설정 버퍼를 계속 동기화하는 시스템은 없다. 현재 공통 건물 생성의 원본은 BuildingConfigElement다.
- **수명·근거:** 일회성 결과 버퍼가 아니므로 Clear·소비되지 않고 설정 엔티티/World 수명을 따른다. [정의](../../../Assets/Scripts/Components/Buildings/BuildingRuntimeConfigComponents.cs), [복사 게시](../../../Assets/Scripts/Config/BuildingConfigLoader.cs), [설정 테스트 소스](../../../Assets/Editor/Tests/Phase3BuildingRuntimeConfigTests.cs).

## SpawnBuildingRequest

- **종류·부착 대상·목적:** 일반 `IComponentData`이자 `IRequestComponent`. 별도 일회성 요청의 BuildingId/Position/Direction/FootprintSize/Stamp/HasPlacementStamp가 직접 생성을 전달한다. HasPlacementStamp는 명시적 0/0과 생성자에서 생략한 표식을 구별한다. 배치 타당성 검사나 공사 비용 납부를 수행하는 요청은 아니다.
- **생성 경로:** `BuildingPlacementRequestUtility.SubmitSpawn`이 생략 표식만 공통 Tick/접수번호로 준비한다. 실제 런타임 게임플레이 Producer는 후속이며 현재 호출은 테스트에서 확인된다. 원시 요청은 Apply의 Job/Lookup 준비 전에 생략 표식을 처리 묶음 단위로 발급하며 실제 접수 순서를 추정하지 않는다. 공사 완료는 요청을 발행하지 않고 공통 SpawnBuilding에 현장의 기존 표식을 바로 전달한다.
- **소비·순서:** StateApply의 `BuildingLifecycleApplySystem`이 철거 Job 및 벨트 아이템 정리 Job 뒤에 Spawn Job을 연결한다. 공통 생성 함수가 프리팹 인스턴스화와 공통/타입별 구성을 같은 EndBuilding ECB에 기록한다. 시스템은 Routing/Storage Apply 이후이며 Construction Lifecycle은 같은 건물 StateApply의 OrderLast다. 건물 생성/삭제 결과는 EndBuilding 뒤 같은 틱 드론에 보인다.
- **실패·소비:** ID 0 요청은 Null을 반환한다. 그 외 미등록 ID, 설정/프리팹 누락과 무효 설정 크기는 SimulationFatalError를 기록한 뒤 Null을 반환한다. 명시 요청 크기가 Config와 다르면 오류 로그 후 Null이며 설정을 덮어쓰지 않는다. Spawn Job은 반환 성공 여부에 관계없이 요청 삭제를 기록하므로 이 요청 자체는 자동 재시도하지 않는다. 완공 호출자의 현장/자재 보존 계약은 유지한다.
- **수명·반영:** 새 건물과 요청 삭제는 EndBuilding에 반영되고 다음 Synchronization이 공간을 등록한다. 요청이 소비되기 전까지는 일반 컴포넌트이며 enable/disable로 재사용하지 않는다. 입력 Stamp와 기본 Footprint는 공통 생성의 선택 규칙에 따라 전달된다.
- **근거:** [정의](../../../Assets/Scripts/Components/Buildings/BuildingRequests.cs), [Spawn 소비](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs), [공통 생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [공사 완료 직접 호출](../../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs), [테스트 생성 사례](../../../Assets/Editor/Tests/Phase7BuildingLifecycleTests.cs).

## DemolishBuildingRequest

별도 요청 Entity의 TargetBuilding으로 철거를 요청하는 기존 IRequestComponent다. 이름과 현장 취소 요청의 분리는 유지한다. Command는 일반 완공 건물/보호/이동 형태를 검증하고 EndCommand에 승인 중단을 게시하며 모든 레거시 요청을 삭제한다. 같은 World Task 접수 API로 철거 root 생성을 요청하고 자동 어댑터의 결과만 소비한다. 제품 입력은 BuildingToolWorld에서 DroneTaskRequestUtility.SubmitBuildingDemolition으로 현행 요청을 직접 접수한다. [철거 계약](../../Specifications/DroneDemolition.md).

## PendingBuildingDemolition

일반 건물의 승인 중단과 Task root 연결이다. Command만 EndCommand에 부착/취소 해제를 기록하고 Task Execution만 root 생성과 같은 EndSimulation ECB에서 Task 필드를 연결한다. 최초 Task는 Null이다. 기존 입고/생산/출고/벨트/전력/드론 물류 판단이 중단을 읽는다.

건물 Lifecycle은 연결 root의 BuildingDemolitionExecutionRequest가 공개되어야 실제 반환/환급/삭제와 root 결과를 EndBuilding에 기록한다. 확인 전 Cancelled/Closed/소실 root의 중단은 다음 Command가 해제하며 새 root로 바뀐 연결에는 이전 취소를 적용하지 않는다. 실제 제거 전 공간 인덱스를 조기에 비우지 않는다. 승인/확인/건물 결과와 취소 경계는 [철거 계약](../../Specifications/DroneDemolition.md)을 따른다.
