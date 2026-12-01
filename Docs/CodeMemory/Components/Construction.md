# 배치와 공사 컴포넌트

현재 보관과 인계의 수량 원본 및 공개 경계는 [아이템 수량 보관 계약](../../Specifications/ItemInventory.md)을 따른다. 아래 실물 참조 기반 실행 기록은 해당 버전의 검증 범위다.



완공은 활성 삭제 요청을 제외한 최신 월드 아이템 위치로 이번 틱 전용 점유 셀 집합을 만들고 현장의 회전 footprint를 검사한다. 배타 끝 좌표가 int 범위를 넘는 끝 셀도 포함한다. 실제 자재 충족과 장애물 판정은 ConstructionCompletionUtility를 사용한다. 같은 EndBuilding에 주 시설을 생성할 부트스트랩도 이 판정을 읽어 실제 완공 후보의 중복을 차단한다. 현장 Flags 변경과 완공/자재/현장 삭제는 기존 ConstructionLifecycleApplySystem만 소유하며 미충족/바닥 차단/비활성/취소 현장을 새로 금지하지 않는다.

[전체 색인](README.md) · [건물 공통 컴포넌트](Buildings.md)

2026-10-08 배치 접수 순서·요청 간 중재와 2026-10-06 건물·드론 도메인 분리 이후의 현재 소스를 설명한다. 배치 후보의 설정 스냅샷과 현장 PlannedBuildingSettings도 포함한다. 확정 규칙은 [건설·드론 공급 명세](../../Specifications/ConstructionAndDroneSupply.md)를 따른다.

DroneLifecycle 행동 정산·공통 Ownership 인계·Direct 재배정은 유지한다. 방출 목표는 현장 밖만 허용하고 현장 내부의 새 월드 Spawn도 앞단/최종 Apply에서 거부한다. Construction은 ItemIdentity와 GridPosition이 있는 월드 실물을 읽고 활성 Destroy를 제외해 차단을 설정·해제한다. 예정 월드 위치 결과 버퍼는 제거했으며 실제 수행부/경로/관측 Writer는 [이동 계약](../../Specifications/DroneMovement.md)에 연결되어 있다.

```text
BuildingPlacementRequest + PlacementRequestCandidateElement
  → Command: 배치 검증 → EndCommand: 현장 생성·요청 삭제
CancelConstructionRequest
  → Command: 현장 취소 → EndCommand: 실물 반환·현장/요청 삭제
남은 현장
  → BuildingStateApply 마지막: 완공 판단 → EndBuilding: 성공한 건물 생성·현장/자재 삭제
  → Synchronization: 건물/아이템 공간 상태 등록
```

취소는 Command에서 EndCommand 반환/삭제를 확정한다. Construction은 BuildingStateApply 마지막에서 현재 월드 실물·활성 Destroy와 지난 틱 도착 자재를 조회한다. 건물 종료 후 드론이 실행되므로 이번 틱 드론 납품·방해물 회수는 다음 틱 완공에 반영된다. ConstructionSiteWorldItemUtility는 현재 활성·비취소 현장의 회전 footprint 내부 새 생성/방출을 공통으로 거부한다. 같은 틱 취소/철거와 재배치는 기존 인덱스 점유로 거부한다.

ConstructionSite.Progress와 도착 비율 기획은 제거했다. Progress 제거·취소 Command 이동은 당시 근거다. 현재 공급/회수 작업과 신호 인계/완공 차단, 실제 드론 수행부가 연결되어 있다. 자동 수집/납품과 실행 근거의 범위는 각각의 드론 명세를 따른다.

드론 인계는 EndBuilding에서 확정된 건물 결과를 입력으로 Decision 자격 검사와 Execution 실물/수량/공간 계획을 만든다. Drone StateApply는 계획의 실물을 현재 원본으로 재검사해 수령·도착량·예약을 반영한다. 같은 틱 건물 입고품·건물 출고 공간은 사용할 수 있으나 드론 처리 중 새 수집품·새 공간은 계획에 더하지 않는다. 새 작업·배정·경로는 EndSimulation에 공개하여 다음 틱부터 사용한다.

## BuildingPlacementRequest

- **종류·부착 대상·목적:** 일반 `IComponentData`. 별도 요청 헤더에 `Flags`(묶음 정책), `RequestTick`(Stamp 기본 Tick), `ReceiptSequence`(실제 접수 순서)를 담는다. `IRequestComponent`나 enableable 타입으로 선언되어 있지는 않다.
- **생성:** 플레이어 입력은 사전 확인 후 `BuildingPlacementRequestUtility.Submit`에 헤더와 후보 묶음을 전달한다. Submit은 World 접수번호를 발급해 요청·후보를 같은 엔티티에 만든다. WorldConstructionController의 해제 제스처와 기존 테스트 Producer가 같은 Submit API를 사용한다. 제품 입력/미리보기/설정 범위는 [월드 건설 입력](../../Specifications/WorldConstructionInput.md)을 따른다. 헤더만 있는 엔티티는 Command의 처리 대상이 아니다.
- **읽기·승인:** Command의 `BuildingPlacementCommandSystem`이 Building/Resource/Item 공간 인덱스의 마지막 Writer 완료를 기다린 뒤 현재 맵을 읽는다. 유틸리티는 크기, 건물/현장 점유, Miner 하부 자원, 해금, 바닥 아이템을 검사한다. StrictAllOrNothing은 후보 하나라도 실패하면 묶음의 유효 후보도 취소하며, AllowPartialPlacement는 유효 후보만 남긴다.
- **처리 범위:** 묶음 내부 `claimedCells`와 Command 전체의 `approvedCells`는 별도 임시 데이터다. Validation은 앞 요청의 최종 승인 셀을 읽고 Command가 묶음 정책 확정 뒤 승인 후보만 공유한다. Strict 실패는 선점을 남기거나 앞 승인 셀을 해제하지 않는다. 기존 벨트 방향 변경도 앞 요청 최종 승인 우선이며, Partial은 뒤 요청의 다른 유효 후보만 승인한다. 두 목록은 공간 맵을 변경하거나 ECS 원본을 대체하지 않는다. 바닥 아이템은 차단하지 않고 AwaitingItemClearance를 설정한다.
- **순서·반영:** ReceiptSequence 오름차순과 요청 내부 후보 순서로 승인한다. 번호 0/중복은 오류 기록 후 요청 전체를 거부·소비하며 Query/Entity 순서로 보완하지 않는다. 현장·요구 버퍼·Stamp/벨트 방향과 요청 삭제는 EndCommand ECB에 기록한다. 후보 Tick→헤더 Tick→공통 CurrentTick으로 설치 시점을 고르되 승인 순서를 바꾸지 않는다. F-041에서 접수번호도 현장 Stamp로 복사하며 Order는 원래 후보 인덱스다.
- **수명:** 처리가 시작된 요청은 빈 후보/성공/실패에 관계없이 EndCommand에 삭제된다. 필수 Fence·인덱스가 없거나 맵이 생성되지 않은 경우 시스템이 진행하지 않으므로 그때 요청은 남는다. 재사용·비활성화 과정은 없다.
- **근거:** [정의](../../../Assets/Scripts/Components/Construction/BuildingPlacementRequests.cs), [소비·생성](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs), [묶음 검증](../../../Assets/Scripts/Common/BuildingPlacementValidationUtility.cs), [테스트 생성](../../../Assets/Editor/Tests/Phase7PlacementCommandTests.cs).

## BuildingPlacementReceiptSequence

- **종류·부착 대상·목적:** `IComponentData`. 기존 World 단일 엔티티의 `NextValue`와 `CurrentTick`이 배치·직접 생성의 순서 원본이다. 개별 설치 표식이나 공간 점유는 저장하지 않는다.
- **생성·쓰기:** 기존 Utility가 NextValue=1/CurrentTick=1로 준비한다. Submit은 요청/후보 준비 성공 뒤 번호를 증가시키며 외부 ReceiptSequence 입력은 덮어쓴다. SubmitSpawn은 생략한 표식만 같은 Tick/번호로 발급한다. 원시 생략 Spawn은 처리 묶음마다 번호 하나를 발급해 실제 접수 순서를 추정하지 않는다. 배치 Command만 기존 정상 처리 종료에서 CurrentTick을 전진한다. 번호 0/ulong.MaxValue 또는 Tick 0 상태는 발급 전에 거부한다.
- **읽기·수명:** 기존 Utility의 Submit/SubmitSpawn/원시 Spawn 준비가 다음 번호를 읽고 쓴다. Command는 요청의 번호로 승인하고 공통 CurrentTick을 읽고 전진한다. 후속 물류·드론은 현장/건물 Stamp만 읽으며 요청 엔티티나 발급 상태를 참조하지 않는다. 원본은 World 종료까지 유지한다.
- **근거:** [정의](../../../Assets/Scripts/Components/Construction/BuildingPlacementRequests.cs), [접수 API](../../../Assets/Scripts/Common/BuildingPlacementRequestUtility.cs).

## PlacementRequestCandidateElement

- **종류·부착 대상·목적:** `IBufferElementData`. 배치 요청 엔티티에서 후보별 `BuildingId`, 방향 적용 전 `FootprintSize`, 좌하단 `OriginPosition`, `Direction`, 개별 `RequestTick`을 보관한다. 요청 하나에 후보 여러 개를 담을 수 있다.
- **생성:** `WorldConstructionController`가 배치 제스처를 마칠 때 `BuildingPlacementRequestUtility.Submit`에 헤더와 후보 묶음을 함께 전달하며 테스트도 같은 API를 사용한다. 후보 자체는 현장 또는 건물에 부착하는 버퍼가 아니다. 이 연결은 실제 화면 조작 검증 완료를 뜻하지 않는다. [입력 Producer](../../../Assets/Scripts/Input/WorldConstructionController.cs).
- **읽기:** Command는 이 버퍼를 임시 `PlacementCandidate` 배열로 변환한다. 미리보기와 Command는 ID의 설정 행에서 역할과 티어를 얻으며 미등록 ID는 거절한다. 크기는 Config에서 읽어 미리보기/사전 검사에 사용한 스냅샷이며 Config와 다르면 InvalidFootprint로 거절한다. 개별 크기 덮어쓰기는 지원하지 않는다. 이 변환에는 Tick이 포함되지 않으며, 승인 이후 원본 후보의 RequestTick을 읽어 Stamp를 정한다. 기본 크기의 유효성 및 방향 회전은 배치 검증 유틸리티가 처리한다.
- **후보 순서:** 버퍼의 앞선 유효 후보가 해당 묶음의 점유 셀을 선점한다. 승인 현장의 Stamp.Order는 후보의 원래 인덱스다. 개별 Tick이 양수이면 요청 헤더/시스템 Tick보다 우선하지만 후보 처리 순서를 Tick으로 정렬하지는 않는다.
- **소비·결과:** 새 현장을 만드는 유효 후보는 `ConstructionSite`, 위치와 점유 구성, 품목별 `ConstructionMaterialRequirementElement` 버퍼로 변환된다. 기존 벨트와 요청의 BuildingId 및 원점이 같고 회전 footprint에 다른 점유가 없으면 방향만 바꾼다. 다른 ID가 점유한 셀의 배치는 거절한다. 후보 버퍼는 요청 엔티티와 함께 EndCommand에 제거된다.
- **근거:** [정의·변환 연산자](../../../Assets/Scripts/Components/Construction/BuildingPlacementRequests.cs), [후보 해석·Stamp 발급](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs), [순차 검증](../../../Assets/Scripts/Common/BuildingPlacementValidationUtility.cs), [테스트 후보](../../../Assets/Editor/Tests/Phase7PlacementCommandTests.cs).

## ConstructionSite

불러오기에서는 공개 전 World에서 승인된 현장 설정과 위치, 요구량/실제 납품량/예약 합계를 구성한다. 개별 배정의 예약 잔량과 미인계 확보 기록을 함께 복원하고 합계를 대조한다. [저장 명세](../../Specifications/GameSaveAndStartup.md)

- **종류와 부착:** 현장 엔티티의 일반 `IComponentData`다. 목표 건물의 `TargetBuildingId`와 `Flags`를 보관한다. 역할과 티어는 해당 건물 정의에서 조회한다.
- **생성 및 결합:** 배치 Command는 승인된 ID로 `ConstructionSite`를 만들고 `BuildingFootprint`, `GridPosition`, `Direction`, `PlacementStamp`, `LocalTransform`을 함께 기록한다. 건물 설정 요청값이 있으면 `PlannedBuildingSettings`도 기록한다. 요구량/도착량/예약량은 한 `ConstructionMaterialRequirementElement` 버퍼에 품목별로 보관한다. 바닥 아이템이 있으면 `AwaitingItemClearance`로 시작하며, 새 현장은 EndCommand에 공개된다.
- **Writer와 Reader:** Cancel Job은 반환을 기록한 현장에 `Cancelled`를 설정해 중복 처리를 막는다. Completion Job은 `ItemIdentity`와 `GridPosition`이 있는 실물에서 활성 `DestroyItemRequest`를 제외하고, 회전 footprint에 남은 아이템을 기준으로 `AwaitingItemClearance`를 설정하거나 해제한다. 새 월드 생성/드론 방출의 현장 외부 제한은 각 실행 경계를 따른다.
- **완공 조건:** 취소 현장은 제외한다. 월드 아이템이 footprint에 있으면 차단 플래그를 설정하고 완공을 보류한다. 없으면 플래그를 해제하고 모든 IsSatisfied를 검사한다. 요구 버퍼가 비어 있으면 자재 검사는 통과하며 진행도 조건은 없다. 지난 틱 드론이 마지막 실물을 회수했다면 이번 틱에 완공할 수 있다. 이번 드론 회수는 다음 틱에 판정하며 건물 처리 중 활성 Destroy는 현재 검사에서 제외한다.
- **완공·실패:** 공통 Spawn에 목표 BuildingId / 기본 크기 / PlacementStamp를 전달한다. 해당 ID의 정의와 프리팹으로 새 건물을 만든 경우에만 도착 수량과 현장 삭제를 EndBuilding에 기록한다. 생성 실패 시 현장과 자재를 보존한다.
- **수명:** 취소 시 도착 수량을 현장 위치의 월드 아이템으로 반환하며 반환과 현장 삭제는 EndCommand에서 확정한다. 완공의 자재/현장 삭제는 EndBuilding, 공간 인덱스 반영은 Synchronization이다. 미충족 현장은 남아 다음 틱의 완공 검사를 받는다.
- **근거:** [정의](../../../Assets/Scripts/Components/Construction/ConstructionComponents.cs), [배치](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs), [취소](../../../Assets/Scripts/Systems/Command/ConstructionCancelCommandSystem.cs), [완공](../../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs), [직접 자재 준비와 완공 테스트](../../../Assets/Editor/Tests/Phase7ConstructionCompletionTests.cs).

## ConstructionMaterialRequirementElement

- **종류·부착 대상·목적:** IBufferElementData. 현장에 품목별 RequiredQuantity, DeliveredQuantity, ReservedQuantity 데이터를 보관한다. DeliveredQuantity가 실제 현장 보관 수량이다.
- **생성:** 배치 Command가 준비된 BuildingConstructionMaterialElement에서 요구량을 복사하고 도착/예약량을 0으로 초기화한다. 설정 검증이 같은 건물 ID의 동일 품목 중복 행을 거부하므로 제품 배치가 복사하는 요구량도 품목당 한 행이다. 설정 부재는 배치를 거부하며 Fatal을 기록한다. 정상 설정의 해당 건물 비용이 비어 있으면 빈 요구 버퍼를 허용한다.
- **현재 계산:** RemainingRequired/RemainingToReserve/IsSatisfied/IsFullyReserved 속성은 남아 있다. 실제 완공 Job은 IsSatisfied를 읽는다. 예약량만으로 완공하지 않는다.
- **현재 Writer 경계:** 기존 운송의 등록·수령 Writer는 제거했다. Reservation은 공통 Utility로 일반 예약 해제·확보를, StateApply Publish는 최종 공개 실패 롤백을 처리한다. DroneTaskLifecycleApplySystem은 공통 실물 API의 성공 수량으로 수집 부족분의 예약 해제와 현장 DeliveredQuantity·예약 감소를 처리한다. Decision은 ProjectedRemaining을 읽기 계산하며 이 버퍼를 변경하지 않는다. 합계에는 개별 예약과 공개 대기 기록의 CommittedQuantity가 포함된다. [드론 예약·후보·공개 대기 기록](DroneLogistics.md)를 따른다.
- **테스트·결합:** Phase7 완공/배치 통합 테스트의 일부는 도착량을 직접 준비한다. DroneLifecycleIntegrationTests의 실제 공급→다음 틱 완공 흐름은 외부 수행자·관측·경로 결과·행동 신호를 준비하고 제품 배정/인계 시스템으로 도착량을 반영한다. 직접 준비와 제품 인계 경로를 구분하며, 어느 쪽도 실제 드론 이동·행동 Producer가 자동으로 자재를 운송한다는 증거가 아니다.
- **수명:** 요구 버퍼는 유지하고 현장 삭제 때 함께 제거한다. 완공의 실물 소비는 EndBuilding에서, 취소의 실물 반환은 EndCommand에서 확정된다.
- **근거:** [정의](../../../Assets/Scripts/Components/Construction/ConstructionComponents.cs), [초기 요구량 복사](../../../Assets/Scripts/Common/BuildingConfigLookupUtility.cs), [완공 Reader](../../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs), [직접 준비 사례](../../../Assets/Editor/Tests/Phase7EndToEndConstructionPipelineTests.cs).

## CancelConstructionRequest

- **종류·부착 대상·목적:** 일반 IComponentData이자 IRequestComponent. 별도 요청 엔티티의 TargetSite로 진행 중 현장 취소를 요청한다. 완공 건물 철거 요청과 구분한다.
- **생성:** `BuildingToolWorld.RequestTarget`이 취소 대상 현장을 선택하면 `CancelConstructionRequest`를 별도 엔티티에 생성하며 테스트도 같은 요청 컴포넌트를 사용한다. Consumer는 Command의 ConstructionCancelCommandSystem이다. 소비 시스템 실행 전에 실체화된 요청은 현재 Command에서 처리하며 이후 생성된 요청은 다음 Command에서 대상 유효성을 재검증한다. 이 연결은 실제 화면 조작 검증 완료를 뜻하지 않는다. [입력 Producer](../../../Assets/Scripts/Input/BuildingToolWorld.cs).
- **처리 순서:** 단일 워커 Job이 요청 삭제를 먼저 기록한다. 대상이 없거나 이미 취소됐으면 요청만 소비한다. 유효한 현장은 반환 기록에 성공한 뒤 `Cancelled`를 설정하고 현장 삭제를 기록한다. 현장 삭제는 EndCommand에 공개된다.
- **도착 수량 반환:** 품목별 양수 `DeliveredQuantity`를 모아 반환에 필요한 원형을 모두 검증한다. 성공하면 현장 셀에 회수 표시가 붙은 새 월드 아이템을 생성한다. 반환을 준비하지 못하면 요청만 소비하고 현장과 기존 도착 수량을 유지한다. 미도착 요구량은 반환하지 않는다.
- **반영·종료:** 반환과 현장·요청 삭제는 EndCommand에서 확정되고 Synchronization이 공간 인덱스를 갱신한다. 취소 시스템과 배치 시스템 사이에 조기 인덱스 갱신이나 중간 ECB 재생을 넣지 않는다. 같은 틱의 재배치는 기존 점유로 거부하며 갱신 이후 새 요청부터 변경된 점유를 검증한다. 요청은 재사용하지 않으며 거부된 배치는 자동 재시도하지 않는다.
- **기존 운송 제거와 드론 연결:** 기존 공사 운송의 Close Job과 운송 기록은 제거했다. 현장 취소로 대상이 사라지면 DroneTaskDecisionSystem이 무효화 의도를 작성하고 DroneTaskReservationSystem이 남은 개별 예약을 0으로 정산한다. 현장과 요구 버퍼가 남아 있는 경우에만 현장 합계를 해제한다. DroneTaskLifecycleApplySystem은 빈 적재 배정의 종료 상태·수행자 연결을 정리하며, 해당 배정의 적재품이 남으면 배정과 수행자 연결을 유지한 채 Retargeting으로 전환한다.
- **근거:** [정의](../../../Assets/Scripts/Components/Construction/ConstructionRequests.cs), [취소 Command/Job](../../../Assets/Scripts/Systems/Command/ConstructionCancelCommandSystem.cs), [취소 회귀](../../../Assets/Editor/Tests/Phase7ConstructionCancelTests.cs), [실제 그룹의 취소·재배치](../../../Assets/Editor/Tests/Phase7EndToEndConstructionPipelineTests.cs).

## 복사 설정의 전달

PlacementRequestCandidateElement.Settings는 PlannedBuildingSettings 값 스냅샷이다. Command가 종류/해금 레시피/등록 품목 필터를 검증하고 승인 현장에 같은 EndCommand로 부착한다. Strict 거부는 후속 요청의 승인 셀을 점유하지 않는다. MainFacility는 플레이어 배치에서 거부하며 직접 Spawn/Bootstrap은 유지한다.

완공 성공의 Storage 필터는 새 건물의 같은 EndBuilding에 기록하고 Crafter 레시피는 같은 EndBuilding의 ChangeCrafterRecipeRequest로 전달하여 다음 Command가 생산 전에 적용한다. 실물/소유권/진행도를 복사하지 않으며 Spawn 실패는 현장/자재/설정을 보존한다. 취소 시 현장과 함께 설정도 제거한다.
