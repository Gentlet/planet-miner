# PlanetMiner 세션 A / 결함 10건 수정과 재검증

[최초 재현과 심각도](Findings.md) / [수정 전 검증](Verification.md) / [수정 후 실행 기록](FixRuns.md)

기준은 `Gentlet/planetminer-quality-audit` 브랜치의 `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`이다. 아래 판단은 이 워크스페이스의 미커밋 수정본에 해당한다. [기존 검수 요약](README.md)과 기존 문서는 당시 기준으로 보존했다. 이후 직접 수정 요청에 따라 아래 결함에 필요한 게임 코드와 회귀 테스트만 바꿨다. 테스트 이름과 코드 위치는 수정본 기준이다.

**검증 결과**  전체 EditMode 1,669건과 저장 장면 Play 두 실행을 통과했다. 최초 검수 도구는 별도 28건 중 26건 통과, 2건 실패다. 무충전 목적지의 이관 대기와 잘못된 예약의 캡처 거부는 [실행 기록](FixRuns.md)에서 실패한 전제와 후속 검사를 분리했다. 배포 Player와 실제 사용자 파일은 검증하지 않았다.

## 심각도와 적용 범위

|순위|번호|심각도|발생 조건과 사용자 영향|수정 후의 기준|
|---:|---|---|---|---|
|1|A01|P1|복사 중 Shift 해제, 드래그 직후 이동으로 의도 밖의 철거 요청|누른 순간의 용도와 실제 놓은 위치를 적용|
|2|A02|P1|같은 설정을 붙여넣으면 이미 소비한 재료와 제작 진행 손실|같은 설정은 승인만 하고 재고와 주기를 유지|
|3|A03|P2|재지정한 마우스 버튼이 고정 월드 동작도 실행|재지정 기능 우선, 초기화 후 기존 조작 복귀|
|4|A04|P2|예정 레시피를 가진 제작기가 완공된 틱에 저장 거부|대기 중인 완공 요청만 저장, 첫 Command에서 적용|
|5|A05|P2|제외된 벨트 물품의 이동만으로 범위 확인 반복|실행할 대상과 위험만 재확인|
|6|A06|P2|충전과 일반 보관 기능이 다른 정거장에서 이관 정체|전용 슬롯과 충전 가능 경로로 계획, 부적격 예약 반환|
|7|A07|P2|다른 망에 드론을 이관한 뒤 원본 재고 회수 정체|해당 정거장의 반출과 환급 화물에 한해 망을 넘어 수납처 탐색|
|8|A08|P2|유체 설비나 배관망 기록이 빠진 슬롯에서 잔량 소실|설비와 망 기록을 대조해 불완전한 후보 거부|
|9|A09|P2|진단이 꺼져 있으면 잘못된 예약이 복원을 통과|캡처와 복원 필수 검사에 예약 및 결과의 소유권 포함|
|10|A10|P3|의미 검증에서 거부한 같은 파일로 이어하기 반복 가능|거부된 파일 식별값만 제한, 바뀐 파일은 다시 검증|

P1은 정상 조작에서 의도하지 않은 철거나 비용 손실이 일어날 수 있는 경우다. P2는 설정이나 상태에 의존하는 진행/무결성 문제다. P3는 재시도 안내 문제다. 같은 등급 안에서는 최초 보고서 번호 순이다. A08/A09의 손상 사례는 합성 데이터로 검증했다. 정상 사용 중 손상 빈도를 측정한 결과로 해석할 수 없다.

## P1

### A01 / 월드 입력의 의도와 범위

- 기존 프레임은 여러 버튼 전이에 마지막 좌표와 Shift 상태만 제공했다. [WorldInputController](../Assets/Scripts/Input/WorldInputController.cs)의 `OnInputEvent`에서 버튼별 전이와 당시 화면 좌표를 보관하고 [WorldConstructionPointerFilter](../Assets/Scripts/Input/WorldConstructionPointerFilter.cs)의 `IsModifierAtPress`로 누른 순간의 키/마우스 상태를 읽는다. 기존 순서대로 카메라가 움직인 다음 월드 좌표로 변환한다. 변환에 실패하면 직전까지 접수한 제스처를 취소한다.
- [WorldInputFrame](../Assets/Scripts/Input/WorldInputFrame.cs)과 [WorldConstructionController](../Assets/Scripts/Input/WorldConstructionController.cs)의 `ProcessPointer`가 여러 전이를 순서대로 처리한다. 마지막 해제 뒤의 움직임은 미리보기에만 반영한다. [선택](../Assets/Scripts/Input/WorldInteractionController.cs)과 [자원 표시](../Assets/Scripts/Input/BuildingToolbarView.Hud.cs)도 좌클릭한 칸을 쓴다. UI에 진입하기 전에 끝낸 클릭은 전달한다. UI 위에서 시작하거나 누른 채 UI로 진입한 제스처는 차단한다. 두 버튼이 겹쳐 취소되면 진행 중인 도구의 취소가 우선한다.
- [WorldInputPipelineTests](../Assets/Editor/Tests/WorldInputPipelineTests.cs)에서 가상 장치와 실제 InputSystem으로 Shift 해제, 같은 갱신의 누름/놓음/다시 누름, A에서 B까지 드래그하고 C로 이동, UI 진입 전후, 양쪽 버튼이 겹친 취소를 검사한다. `input02`에서 확인한 해제 뒤 UI 이동 누락은 `input03`에서 통과했다. 실제 장치의 이벤트 간격과 다중 마우스는 측정하지 않았다.

### A02 / 같은 설정을 붙여넣을 때의 선소비

- [BuildingSettingsUtility.Submit](../Assets/Scripts/Common/BuildingSettingsUtility.cs)이 [요청 출처](../Assets/Scripts/Components/Production/Crafting/CrafterRequests.cs)를 구분한다. [CrafterRecipeCommandSystem](../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs)은 선택 가능 여부와 입력 구성을 먼저 검사하고 앞선 명령이 반영된 선택값과 비교한다. 같은 설정이면 UI 성공만 EndCommand에 공개하고 진행률, 잔여 작업량, 이미 소비한 주기, 입력과 부산물 버퍼를 건드리지 않는다.
- [Phase5RecipeChangePipelineTests](../Assets/Editor/Tests/Phase5RecipeChangePipelineTests.cs)의 `PastingCurrentRecipePreservesPaidCycleAndWaitingInputs`는 철광석을 실제로 소비하고 다음 입력을 한 개 넣은 상태에서 복사/제출한다. 직접 명령의 같은 ID 재적용은 입력을 재구성하며 입고를 한 틱 보류한다. 다른 레시피로 변경할 때의 기존 주기 중단 정책은 유지했다.

## P2

### A03 / 고정 클릭과 재지정의 중복 실행

- [WorldInputBindingUtility](../Assets/Scripts/Input/WorldInputBindingUtility.cs)와 [WorldInputController.TryApplySettings](../Assets/Scripts/Input/WorldInputController.cs)가 정상 적용한 바인딩에서 왼쪽 버튼과 합성 `press`, 오른쪽 버튼을 식별한다. 같은 버튼의 월드 선택/배치/붙여넣기 또는 도구 해제/복사/철거를 막는다. 재지정한 키를 해제하거나 초기화하면 고정 동작이 돌아온다. [WorldInputSettingsView](../Assets/Scripts/Input/WorldInputSettingsView.cs)가 해당 영향을 툴팁과 캡처 상태로 알린다.
- 기존 프로필을 거절하면 다른 키 설정까지 불러오지 못할 수 있어 사용자 지정 기능에 우선권을 줬다. 조작 설정을 저장하지 않고 이동과 우클릭, 회전과 우클릭, 합성 마우스와 UI 차단, 설정 초기화를 검사했다. 여러 사용자 지정 기능끼리의 중복 정책은 유지했다.

### A04 / 완공 틱 저장과 명령 처리 순서

- [ConstructionLifecycleApplySystem](../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs)이 EndBuilding에 게시하는 자동 요청에 출처를 표시한다. [GameWorldCapture](../Assets/Scripts/Saving/GameWorldCapture.cs)의 `CaptureCompletionRecipes`는 대상, 중복, 미선택 상태, 건물과 레시피 자격을 검사한다. 아직 적용하지 않은 일반 설정/연구 요청의 저장 거부는 유지한다.
- [GameWorldBinarySnapshot](../Assets/Scripts/Saving/GameWorldBinarySnapshot.cs)과 [GameWorldBinaryLayout](../Assets/Scripts/Saving/GameWorldBinaryLayout.cs)은 대기 중인 완공 레시피 또는 A07의 정거장 철거/반출 출처를 보존할 때 PMSV 18을 쓴다. 헤더에 팩 존재 여부를, 4번 Drones 섹션의 작업 사유에 정거장 출처를 기록한다. 완공 레시피 전용인 8번 섹션에 건물 저장 ID/레시피 콘텐츠 키를 담는다. 정거장 출처만 있으면 8번 섹션의 레시피 수는 0이다. 두 조건이 모두 없으면 기존 15/16/17을 유지한다. **이전 버전 게임은 18 슬롯을 열 수 없다.** 배포 시 호환성 안내가 필요하다.
- [GameWorldRestore](../Assets/Scripts/Saving/GameWorldRestore.cs)와 [GameConstructionSave](../Assets/Scripts/Saving/GameConstructionSave.cs)는 드론 및 철거 표식의 ECB 재생 뒤 대상 자격을 다시 검사해 첫 Command에 전달한다. 복원 중 틱을 추가로 진행하지 않는다. `RequestOrder`는 완공 예정값부터 적용한다. 같은 틱에 사용자가 변경하거나 해제하면 그 선택이 남는다. 다른 요청끼리의 조회 순서는 보존한다.
- [ContentSaveCompatibilityTests](../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs), [PackBehaviorTests](../Assets/Editor/Tests/PackBehaviorTests.cs), [제작 명령 시험](../Assets/Editor/Tests/Phase5RecipeChangePipelineTests.cs)에서 동시 완공 두 건, 첫 Command와 입고 보류 해제, 잘못된 대상과 중복, 팩 키, UI 요청 아키타입 생성 순서를 검사했다. `input02`의 선택 및 해제 역전 두 건은 `input03`에서 통과했다.

### A05 / 범위 작업 재확인

- [WorldConstructionController.RangeRequestsUnchanged](../Assets/Scripts/Input/WorldConstructionController.cs)가 기존 확인 목록과 새 목록 양쪽에서 제외 안내 행을 건너뛰고 실행 대상의 Entity와 작업, 위치/크기, 재고/유체 위험, 지하 짝 여부를 대조한다. 제외 대상의 이동 때문에 동일한 철거를 다시 승인받지 않는다.
- [ConstructionToolTests](../Assets/Editor/Tests/ConstructionToolTests.cs)의 `RangeConfirmationIgnoresExcludedBeltMotionButRechecksRecoverableItems`에서 벨트 위 제외 물품이 움직이는 경우와 실제 회수 대상으로 전환되는 경우를 구분했다. 확인 시 재고 유무 및 유체 유무를 대조하며 개별 스택의 수량까지 비교하지 않는다.

### A06 / 이관과 충전이 가능한 정거장

- [이관 공통 판정](../Assets/Scripts/Common/DroneStationRelocationUtility.cs)의 `ChargingStations`를 [Decision](../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs)과 [Reservation](../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs)이 공유한다. 일반 화물 보관이 없어도 드론 전용 슬롯과 충전 설비가 있으면 수납 후보가 된다. 충전 준비 버퍼나 전력 결과가 없으면 충전 경유지와 신규 이관 목적지에서 제외한다. 전력 공급률이 일시적으로 0이어도 설비는 그대로다.
- 최초 이관은 전원분의 실제 수납 공간과 경로가 확보될 때까지 원본을 보존한다. 잘못된 목적지는 기존 예약을 반환하고 재계획한다. 기존 정박 기체가 충전할 수 없다면 양수인 실제 잔량으로 현재 경로가 성립할 때 출발한다. 완전 방전된 정박 기체는 유지한다. 이미 비행 중인 기체의 비상 귀환과 구분한다.
- [정거장 망 Decision](../Assets/Scripts/Systems/Drones/Decision/DroneStationNetworkDecisionSystem.cs)이 매 틱 기록한 `ChargingUnavailable`을 [일반 비행](../Assets/Scripts/Systems/Drones/Decision/DroneFlightDecisionSystem.cs), [자동 정박](../Assets/Scripts/Systems/Drones/Decision/DroneStationAutomationDecisionSystem.cs), [자동화 공통 판정](../Assets/Scripts/Common/DroneStationAutomationUtility.cs)이 읽는다. 망 활동 범위와 일반 화물의 보관 자격은 독립적이다. 이 값은 저장하지 않고 현재 설비로 재계산한다.
- [이관 회귀 시험](../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs)과 [예제 팩 시험](../Assets/Editor/Tests/PackBehaviorTests.cs)은 일반 보관 없는 충전소, 가까운 무충전 정거장, 일시 정전, 충전소 추가/취소, 중간 정박 중 설비 상실, 예약 후 중계소 비활성, 정상 귀환과 기존 정박을 검사한다. `roles01`, `race01`, `divert02`의 추가 실패를 각각 `roles02`, `race02`, `divert03`에서 재검사했다.
- **한계** 충전 가능한 곳이 전혀 없을 때 드론을 무상 충전하거나 임의로 수납하지 않는다. 과거 저장에서 잔량 0인 기체가 충전 기능이 없는 곳에 이미 정박해 있다면 기능 복구 전까지 계속 대기할 수 있다. 자동 복구를 위해 강제로 출고하거나 충전해 주는 정책은 도입하지 않았다.

### A07 / 다른 망으로 이관한 뒤의 잔여 재고

- [DroneTaskNetworkUtility](../Assets/Scripts/Common/DroneTaskNetworkUtility.cs)의 `TaskCandidatesByNetwork.Add`는 정거장의 원본 이관이 정산된 뒤 다른 망의 수행자도 해당 철거의 하위 반출 작업을 맡게 한다. 작업 종류는 `StorageExport`이고 목적은 `DemolitionRecovery`다. 새 수집에는 현재 철거의 소유자 일치와 기존 원본 검사가 필요하다. 작업자와 수납 드론의 배정 후보가 이 판정을 공유한다. 일반 운송과 벨트 회수에는 이 예외가 없다.
- [DroneTaskDecisionSystem](../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs)의 진행 표시와 `BuildRetargetCandidates`가 같은 작업 범위를 고려한다. 이미 실은 철거 화물은 현재 망에서 수납처를 먼저 찾는다. 원래 창고를 잃고 적합한 수납처가 없으면 정거장 반출에 한해 다른 망의 실제 창고도 탐색한다. 경로/예약과 성공량 정산은 기존 시스템을 거친다. 철거 취소 후에는 새 수집이 중지되고 이미 실은 화물은 계속 정산한다.
- [DroneStationDemolitionTests](../Assets/Editor/Tests/DroneStationDemolitionTests.cs)에서 활성/수납 기체, 수집 전후 취소, 일반 운송의 예외 차단과 재배정 경합을 검사한다. `divert04`에서 가까운 충전소로만 귀환할 수 있을 때 160틱 뒤 대체 창고의 철이 0이었다. 앞서 통과한 필터 변경 사례만으로는 이 조건을 입증하지 못했다.
- `divert07/results.xml`에서 철거를 취소한 뒤 입고가 다시 열린 원본으로 철 1개가 돌아왔고, 원본 필터가 입고를 거부하면 다른 망의 창고에 1개가 들어갔다. 처음 추가한 실험의 일률적인 대체 창고 기대를 기각했다. 최종 회귀 시험은 두 경우의 입고처를 각각 고정하고 매 틱 철의 합계와 마지막 배정 해제 및 예약 반환을 대조한다.
- [DroneStationWorldTests](../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs)에서 실제 베이크된 V2의 34칸/35칸 경계로 연결/분리 망을 구분했다. 두 기의 예약, 수납 직후 미정산 결과, 철 적재 직후 필터 변경 또는 창고 비활성 상태에서 격리 슬롯을 읽어 후보 월드를 활성화했다. 원본과 복원본에서 모두 드론 2기, 철 1개와 환급 5개, 잔여 예약 0을 확인하는 시험이다. EditMode에서 월드를 직접 진행한 근거다.
- `orphan01`에서 별도 기체가 먼저 철거를 끝내면 원본이 사라져 배정된 화물의 출처도 소실됐다. [작업 생성](../Assets/Scripts/Common/DroneTaskCreationUtility.cs)에서 철거 작업과 하위 반출 작업에 [회수 사유](../Assets/Scripts/Components/DroneLogistics/DroneTaskComponents.cs) `StationDemolition`을 기록한다. 건물이나 상위 작업부터 삭제되어도 하위 화물의 출처가 남는다. [저장 구조](../Assets/Scripts/Saving/GameDroneSaveSchema.cs)와 [작업 검사](../Assets/Scripts/Saving/GameDroneSaveValidation.cs)가 사유의 종류와 살아 있는 참조를 확인한다.
- [이전 형식 복원](../Assets/Scripts/Saving/GameWorldRestore.cs)은 원본 정거장이 살아 있거나 이관 명부에 같은 삭제 참조가 남을 때 출처를 복구한다. **옛 파일에 건물도 이관 기록도 없으면 일반 철거와 구별할 근거가 없다.** 이때는 임의로 다른 망의 권한을 부여하지 않아 기존 정체가 남을 수 있다.
- `fallback01`의 두 사례에서 실제로 160틱 후 창고 도착량이 0이었다. 현 망에서 경로 평가가 끝나고 잔량 부족만 남으면 다른 망의 직행 경로를 탐색한다. 미평가 상태에서는 기다린다. 대체 창고가 필요한 환급품에도 같은 규칙을 쓴다. `fallback02`에서 두 사례가 통과했다. 후보 집합은 Decision 호출당 최대 한 번, 필터/수량/경로는 배정별로 검사한다. 대량 동시 재배정 시 기체 수와 창고 수의 곱에 비례하는 경로 검사는 남는다.
- `fallback03`에서 철 5개의 환급에 필요한 2기 중 한 기만 현장에 도착한 것을 확인했다. 새 시험에 두 기를 근처에 배치해 총 4기로 진행했다. `fallback04`는 원본만 삭제된 18, 동일 이관 명부가 남은 15, 원본과 상위 작업이 모두 삭제된 18을 각각 저장/복원했다. 주 시설의 반출 철 1개, 다른 창고의 환급 철 5개와 기체 4기를 원본과 복원본에서 대조했다. 이전 형식은 현 테스트의 정상 스냅샷에서 새 사유를 제거하고 기존 형식으로 기록해 만들었다.

- `concurrent01`에서 동시에 창고를 잃은 두 기체가 철/구리를 각자 허용하는 창고에 한 번씩 보관했다. 망 밖 창고와 철거 준비 중인 원본은 사용할 수 없다. [후보 합집합](../Assets/Scripts/Common/DroneTaskNetworkUtility.cs)의 `CollectNetworkUnion`은 망에 속한 창고를 한 번씩만 담고 이 경로에서 창고별 `ItemMask`를 만들지 않는다.
- `cancel01`에서 기체가 다른 망에 진입한 뒤 첫 창고를 잃고 철거를 취소하자, 입고가 다시 열린 원본만 있어도 160틱 뒤 원본의 철이 0개였다. 다른 망에서만 원본을 제외하던 조건을 제거했다. 철거 중 입고 금지는 `AvailableTransportSpace`에서 유지한다. 철거가 취소되어 다음 Command에서 원본을 열면 두 망 모두 같은 자격으로 입고를 검사한다.
- 바닥 회수와 정거장 철거의 출처를 구분하는 검사에서 열거형 개수 값인 `Count`를 회수 사유로 읽던 문제도 발견했다. `cancel01`에서 바닥 아이템과 작업 양쪽으로 재현했으며 두 행 모두 유효 범위를 검사한다. `cancel02`에서 이 두 사례와 다른 망 도착 중 취소 시험이 통과했다.

### A08 / 누락된 유체 기록

- [GameFluidSave](../Assets/Scripts/Saving/GameFluidSave.cs)의 `Capture`, `Restore`, `ValidateNetworkMembers`가 유체 설비 행과 망 구성원을 대조한다. 비활성 설비도 설비 수에 포함한다. 실제 망에 참여하는 배관/탱크와 비활성 지하 끝점의 망 기록은 각각 한 번 필요하다. 잘못된 재고 버퍼, 설비 누락/중복, 빠지거나 중복된 구성원을 거부한 뒤 유효한 후보만 공개한다.
- [유체 저장 시험](../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs)과 [지하 설비 시험](../Assets/Editor/Tests/UndergroundTransportTests.cs)은 1.25 잔량, 빈 망, 전체 유체 기록/건물/구성원/망 누락, 중복과 비활성 지하 끝점을 포함한다. 맵의 독립 유체 원천만 통째로 빠진 경우처럼 서로 대조할 별도 원본이 없는 손상까지 추정 복원하지 않는다.

### A09 / 드론 슬롯과 이관 결과의 무결성

- [GameDroneSaveValidation](../Assets/Scripts/Saving/GameDroneSaveValidation.cs)의 `ValidateStorageClaims`와 `ValidateRelocationRequests`를 저장 캡처와 복원 ECB 재생 뒤, 후보 공개 전에 실행한다. [DroneDemolitionStorageUtility.HasValidReservations](../Assets/Scripts/Common/DroneDemolitionStorageUtility.cs)를 [개발 진단](../Assets/Scripts/Validation/WorldInvariantValidationSystem.cs)과 공유한다. 예약이 없는 버퍼는 건너뛴다.
- 전용/일반/연료 슬롯 범위, 소유 작업/멤버/기체, 품목과 기존 재고, 슬롯별 스택 상한, 운반자별 예약 합계와 배정 잔량을 대조한다. 미정산 요청/결과는 정확히 한 멤버에게 속해야 한다. 출고 성공 직후 새 기체의 이관 연결과 정박 성공 시 실제 정박, 수납 성공 직후 같은 삭제 참조와 슬롯 반환을 구분한다. 진단 설정에 따라 유효성이 바뀌지 않는다.
- [저장 호환성 시험](../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs)은 잘못된 원본의 캡처를 거부한다. 별도로 정상 스냅샷에 손상 행을 넣어 재인코딩하고 진단을 켜거나 끈 두 후보에서 모두 복원을 거부하는지 검사한다. [이관 시험](../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs)은 요청 공유/교환/누락, 다른 작업 참조, 성공 정박을 수납으로 위장한 결과와 정상 출고/수납의 경계도 검사한다.
- `race01`과 `divert02`에서 드러난 요청 연결 누락과 위조 결과도 저장 검증에 포함했다. 기존 파일을 직접 고치거나 손실량을 추측해 복구하지 않는다. 모든 논리적 변조를 검출하는 보장은 없다.

## P3

### A10 / 이어하기 재시도 제한

- [GameSessionStartView](../Assets/Scripts/Input/GameSessionStartView.cs)의 `AdvancePreparedWorld`와 `SetSlotDetails`가 복원 중 데이터 검증에서 거절한 슬롯 식별값과 사유를 해당 화면의 수명 안에 보존한다. 팩 불일치와 다른 초기화 실패는 기존 경로로 처리한다. 같은 파일을 다시 조회하거나 모드를 다시 적용해도 이어하기는 제한되며 새 파일은 다시 검사한다.
- [ModSelectionTests](../Assets/Editor/Tests/ModSelectionTests.cs)의 `InvalidWorldData_BlocksOnlyTheRejectedFileAndNeverTrustsItForOverwrite`가 잘못된 배치 순번, 기존 월드와 파일 바이트, 덮어쓰기 확인 필요, 정상 교체 파일의 이어하기를 검사한다. 메모리에서만 상태를 보관하며 사용자 설정과 슬롯을 수정하지 않는다.

## 기존 문서를 읽을 때 함께 볼 변경점

이전 문서와 검수 보고서는 보존했다. 아래 내용은 이번 변경본을 기준으로 읽을 때의 보충 사항이다.

|기존 설명의 위치|수정본에서 추가로 확인할 내용|
|---|---|
|[월드 입력](../Docs/UI/WorldInput.md) 6–8, 15–17, 21–22행|누를 때의 용도와 놓을 때의 좌표를 따로 보존한다. 마우스 버튼을 재지정하면 같은 버튼에 연결된 기본 월드 조작은 적용되지 않는다. 범위 확인 시 실행 제외 항목만 바뀐 것은 승인 대상을 바꾸지 않는다.|
|[생산](../Docs/Systems/Production.md) 21–26행|같은 설정을 붙여넣는 경우를 실제 레시피 변경과 구분한다. 완공 레시피는 다음 Command에서 일반 사용자 선택보다 먼저 처리한다.|
|[정거장](../Docs/Drones/Stations.md) 6–8, 17, 19–20행 / [철거](../Docs/Drones/Demolition.md) 15–19행|망 참여, 전용 슬롯과 충전 설비를 따로 검사한다. 완충 수납 계약은 유지한다. 철거의 다른 망 접근은 정거장에 귀속된 재고 회수와 환급 화물 정산까지 포함한다.|
|[슬롯과 형식](../Docs/Systems/SaveLoad.md) 5–9, 14–17, 27행|PMSV 18의 두 선택 조건과 기존 형식 호환은 A04/A07에 적었다. 기존 PMGZ 컨테이너와 파일 교체 방식은 유지한다. 의미 검증에서 거절된 슬롯은 파일 식별값으로 다시 구별한다.|
|[캡처와 복원](../Docs/Systems/SaveLoad.md) 30–46행|완공 레시피만 별도 요청으로 복구한다. 유체 기록과 드론 예약을 후보 공개 전 대조한다. 추가 EditMode 시험은 후보 활성화와 첫 틱까지 일부 경로를 실행한다. 메뉴의 실제 저장 흐름은 별도 장면 Play 결과로 판정한다.|

## 릴리스 전 검토 사항

1. PMSV 18을 쓴 슬롯을 이전 게임으로 되돌리는 경로는 제공하지 않는다. 구형 실행 파일을 함께 지원해야 하는 배포라면 버전별 슬롯 분리 또는 이전본 보관 정책을 정해야 한다. 실제 사용자 슬롯은 변환하지 않았다.
2. 충전 기능을 잃은 정박지에 잔량 0인 기체가 있거나, 옛 저장에서 정거장 출처를 확인할 원본과 명부가 모두 사라진 경우의 특별 구제 정책은 도입하지 않았다. 충전 조건이나 일반 작업의 망 제한을 임의로 무시하면 다른 작업의 진행 규칙이 달라진다.
3. 실제 장치, 설치 모드 조합, 배포용 Player 성능은 별도 검증 범위다. 검수 당시의 구조/성능 후보와 문서의 다른 차이는 [기존 결함 보고서](Findings.md)의 범위로 남긴다.

