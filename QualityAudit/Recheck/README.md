# 세션 A / 결함 10건 수정본 독립 재검수

**판정은 수정 후 재검증 권고다.** 실제 저장 장면 Play에서 완공 직후 설정 복사로 이미 재료를 쓴 제작 주기가 사라졌다. 드론은 경유지 단절과 분리된 망의 수납처 배치에 따라 철거나 이관이 멈췄다. 프로젝트의 기존 테스트와 이번 독립 반례는 검사 조건이 다르다.

- 검수 대상은 `<저장소 루트>`의 `Gentlet/planetminer-quality-audit`, 기준 커밋 `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`에서 수정된 게임 코드 38개와 기존 테스트 파일 9개다. 검수 중 해당 47개, 설정, 에셋, 기존 문서와 기대값을 변경하지 않았다.
- [수정 전의 10건](../Findings.md) / [직전 수정 보고](../Fixes.md) / [이번 파일별 검수 범위](Scope.md) / [실행 기록과 재현 절차](Evidence.md)
- 전체 EditMode는 **4회 모두 1,669건 전부 통과**했다. 추가 EditMode는 **74건 중 44건 통과, 30건 실패**했다. 같은 원인을 여러 조건으로 검증했다. 실패 중 27건은 아래 11개 항목에, 3건은 판단 보류 조건 두 가지에 해당한다.
- 저장된 `V2 Test Scene`의 유효 Play 3회에서 메뉴 메서드 직접 호출과 저장/복원은 모두 통과했다. 같은 장면의 별도 복사 판정은 완공 직후 2회 실패, 다음 Command 이후 1회 통과했다. 배포 Player, 실물 마우스와 실제 사용자 파일은 검증하지 않았다.
- 아래 신규성은 현재 실행과 기준 커밋 소스 비교로 판단했다. 별도 checkout이나 기준 커밋의 실행은 하지 않았다. P1은 정상 입력으로 발생하는 선소비 손실, P2는 조건부 진행/무결성 문제, P3는 조작과 안내 또는 검증의 일관성 문제다. 4번과 10번은 관측한 불일치가 어떤 정책을 따라야 하는지 별도 판단이 필요하다.

|우선순위|현상|수정과의 관계|가장 강한 증거|
|---|---|---|---|
|1 / P1|완공 직후 레시피 0을 복사해 이미 재료를 쓴 제작 주기가 취소됨|기존 판독 공백에 같은 입력 갱신 내 복사/붙여넣기 경로 추가|저장 장면 Play 반복, 전체 시스템 EditMode|
|2 / P2|이동에 할당한 우클릭으로 벨트 세 개가 철거됨|비표준 설정 경로에서 기존 중복 동작이 남음|메모리 프로필 / 전체 시스템 180틱|
|3 / P2|경유지 폐쇄 후 출고되어 취소해도 도착 예약 1기분 유지|혼합 기체의 새 진입 조건, 일부 기존 경로도 해당|격리 팩 / 2,400틱 / 저장 전후 및 경로 복구|
|4 / P2|이관 후 원래 망에만 창고가 남으면 최초 반출 정체|기존 미해소 조건|기본 건물 전체 시스템 EditMode|
|5 / P2|완충 기체가 바로 아래 빈 전용 칸을 지나 타 정거장으로 이동|충전 설비가 없는 팩 정거장의 새 회귀|격리 팩의 수동 출고 및 부분 그룹 대조|
|6 / P2|수납 결과와 기체 생존/재고가 모순되어도 복원|기존 검증 누락이 남음|논리 오류를 넣은 파일, 복원 후 480틱|
|7 / P2|연결되지 않은 배관으로 유체가 분배됨|기존 검증 누락이 남음|망 구성원만 맞바꾼 파일|
|8 / P2|완공 후 첫 레시피 명령을 기다리는 제작기의 모순된 유체가 첫 명령에서 삭제|새 형식 18의 검증 누락|유체 1을 넣은 파일|
|9 / P3|마우스 재지정 후에도 툴바가 비활성 조작을 안내함|고정 동작 억제에 따른 표시 회귀|실제 HUD 문자열 / 회전과 도구 상태|
|10 / P3|일반 선택 뒤 같은 갱신의 붙여넣기가 앞선 선택도 소비|기존 복합 입력 처리의 잔존 한계|가상 입력 / 실제 상호작용 컨트롤러|
|11 / P3|복원이 거부된 파일을 덮어쓰기 화면이 이어하기 가능으로 표시|거부 이력 표시 누락|격리 슬롯 / 메뉴 버튼 / 취소 후 바이트 대조|

## 1. 완공 직후 설정 복사가 선소비 주기를 지운다

**재현**  제작기 A의 현장에 레시피 `13000001`을 지정하고, 같은 레시피를 쓰는 B에 철광석 한 개를 공급한다. A가 완공된 프레임에 Shift를 유지하고 A 우클릭 누름/해제, B 좌클릭 누름/해제를 한 입력 갱신에 보낸다. 저장 장면의 가상 입력은 (4,4)에서 (4,0)으로 이동했다. 납품 수량과 B의 광석 한 개를 시험용으로 주입했다. 제작 주기와 진행률은 실제 전력 및 생산 시스템이 만들었다.

**결과**  [장면 기록](../../TestResults/SessionA/clipbefore03/clipboard.txt) 15프레임에 B는 광석을 소비했고 제작 중이었다. 동시에 `Construction=13000001`, `BuildingSettings=0`이 관측됐다. 16프레임에 B의 레시피/진행률/입력 재고/완성품이 모두 0이고 제작이 멈췄다. [반복](../../TestResults/SessionA/clipbefore04/clipboard.txt)에서도 동일했다. [한 틱 늦춘 대조](../../TestResults/SessionA/clipafter01/clipboard.txt)는 `BuildingSettings=13000001`로 진행률이 증가했다. [EditMode](Probes/SessionACCompletion.cs)에서는 자신에게 붙여도 예정 레시피가 풀렸으며 범위 복사도 0을 담았다.

**원인**  [완공 Apply 286–291행](../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs#L286)은 EndBuilding에서 예정값을 요청으로 공개한다. [복사 265–290행](../../Assets/Scripts/Input/BuildingToolWorld.cs#L265)은 현장일 때 예정값을 읽지만, 완공 후에는 첫 Command 전까지 0인 선택값을 읽는다. [입력 264–274행과 323–345행](../../Assets/Scripts/Input/WorldConstructionController.cs#L264)이 순서대로 두 입력을 처리한다. [레시피 Command 167–192행과 233–245행](../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs#L167)은 0을 명시 해제로 판단한다. 같은 ID 보존 분기에는 도달하지 않는다. 기준 커밋의 입력 처리 294–305행은 우클릭 복사 직후 반환했다. 틱을 나눈 복사에서 0을 읽을 위험은 당시에도 있었다.

**권장**  복사용 판독에서 해당 제작기의 미처리 완공 요청을 구별하거나 그 짧은 구간의 복사를 보류한다. 보류한다면 [이전 클립보드를 그대로 두는 경로](../../Assets/Scripts/Input/WorldConstructionController.cs#L817)를 고려해 같은 갱신의 후속 붙여넣기까지 보류한다. 범위와 단일 복사가 같은 판독을 사용하게 한다. 실제 레시피 선택 공개는 다음 Command로 유지하고 사용자가 직접 선택한 해제 0은 계속 지원한다. 다음 틱 이후 정상 복사와 직접 변경, 다른 레시피로의 전환도 함께 재검증한다.

## 2. 비표준 마우스 경로가 이동과 철거를 함께 실행한다

**재현 조건**  [저장 설정 적용 API](../../Assets/Scripts/Input/WorldInputSettingsPreferences.cs#L60)에 메모리로 만든 이동 D 바인딩을 넘긴다. 경로는 `<Mouse>/<Button>rightButton` 또는 `<Mouse>/<Button>`이다. [설정 화면 786–794행](../../Assets/Scripts/Input/WorldInputSettingsView.cs#L786)의 일반 캡처는 `<Mouse>/rightButton`을 생성한다. 재현에는 직접 생성한 프로필 또는 외부 호출자가 필요하다. 사용자 설정의 존재 또는 실제 노출 빈도는 알 수 없다.

**결과**  [입력 시험](Probes/SessionACBinding.cs)에서 두 경로가 모두 허용돼 창고에 철거 요청이 들어갔다. [구운 프리팹과 전체 시뮬레이션](Probes/SessionACProfileWorld.cs)에서는 (5,2)부터 연속 벨트 3개와 작업자 3기를 준비했다. 같은 화면 위치에서 우클릭을 0.25초 유지하고 놓는다. [두 경로 모두](../../TestResults/SessionARecheck/profileworld01/results.xml) 카메라가 2칸 이동하고 철거 3건이 접수됐다. 첫 틱에는 대상 3개에 철거 표식이 붙었고 180틱 후 세 Entity가 모두 제거됐다. 표준 경로에서는 이동 2칸에 철거 0건이었다. 기본 조작은 이동 없이 클릭한 벨트 1개만 철거했다. 환급품 손실까지 주장하지 않는다.

**원인과 권장**  [경로 수용 128–145행](../../Assets/Scripts/Input/WorldInputBindingUtility.cs#L128)은 결과 레이아웃이 버튼인지 본다. [고정 클릭 판정 10–15행](../../Assets/Scripts/Input/WorldInputBindingUtility.cs#L10)은 경로 문자열을 비교한다. [재지정 억제](../../Assets/Scripts/Input/WorldInputController.cs#L146)가 [전이 처리](../../Assets/Scripts/Input/WorldInputController.cs#L431)를 막지 못해 [영역 철거 요청](../../Assets/Scripts/Input/BuildingToolWorld.cs#L450), [EndCommand 승인](../../Assets/Scripts/Systems/Command/BuildingDemolitionCommandSystem.cs#L126), [EndBuilding 제거](../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs#L66)까지 이어진다. 단일 버튼의 실체를 검증/억제에 공통으로 쓰고 여러 버튼에 대응하는 경로는 거절한다. 유효한 옛 설정을 일괄 초기화하지 않도록 이행 정책을 구분한다. 기본 동작과 사용자 재지정의 동시 실행은 수정 전에도 가능했다.

## 3. 경유지 철거 준비가 승인된 뒤에도 이관 재고가 출고된다

**재현**  [전체 시스템 시험](Probes/SessionACLiveRelay.cs)에서 주 시설의 x를 0으로 잡고, 전원이 연결된 만석 충전 정거장을 94, 충전 설비가 없는 원본을 105에 둔다. 원본에는 재고 1기와 충전량 15인 정박 기체 1기가 있다. 최대 충전은 100, 거리당 소모는 1이다. 두 기의 도착 슬롯을 확보한 뒤 출고 직전에 x=94 정거장의 철거를 요청한다. 준비 승인 뒤 4틱 더 진행하고 x=105 원본의 철거를 취소한다. 저장 없이 계속하거나 취소 직후 형식 18로 저장하고 복원한다.

**결과**  [장기 실행](../../TestResults/SessionARecheck/liverelay04/results.xml) 두 경로 모두 정박 기체는 처음에 대기했지만 재고 1기는 출고됐다. 다른 50기의 이관이 끝난 1,200틱과 2,400틱에도 출고된 기체는 x=105, 충전 100, `Travelling`이고 주 시설에 원본 예약 1개가 남았다. 96에 대체 충전소를 설치한 뒤 2,960틱에는 주 시설 51기와 대체 충전소 1기, 잔여 예약 0개가 됐다. 연결을 유지한 대조군은 두 기 수납을 마쳤다. 실물 소실이나 영구 누수라는 증거는 없다.

**원인**  [철거 준비 승인](../../Assets/Scripts/Systems/Command/BuildingDemolitionCommandSystem.cs#L152)으로 [새 정박이 막히는 시점](../../Assets/Scripts/Common/DroneStationAutomationUtility.cs#L271)은 [철거 실행 확정](../../Assets/Scripts/Systems/Drones/StateApply/DroneTaskLifecycleApplySystem.cs#L113)보다 이르다. [Decision 92–103행](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L92)은 비충전 원본의 부분 충전 정박 기체를 허용한다. 같은 파일 [227–263행](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L227)의 재고 출고 및 충전 가능한 원본의 완충 정박 해제가 286–309행의 경로 재검사를 거치지 않는다. 기준 커밋은 이 혼합 구성을 완충 조건에서 막았다. 일반 충전 원본의 출고 직전 공백은 전부터 있었다.

[출고와 재고 차감](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L246)은 EndSimulation에 공개된다. 이때 이관 명부의 기체 참조는 아직 비어 있다. 다음 [Decision 190–219행](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L190)이 결과를 소비하고 `activatedStock`으로 이미 출고된 멤버를 구별한다. 철거를 취소해도 이 멤버를 미출고 상태로 간주해 종료하지 않는다. [Apply 53–58행](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationRelocationApplySystem.cs#L53)이 명부에 기체를 기록해야 [출고 확정 조건](../../Assets/Scripts/Components/DroneLogistics/DroneStationRelocationContracts.cs#L49)이 참이 된다. [예약 178–195행](../../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs#L178)은 대체 경로가 없고 목적지 설비 자체는 유효할 때 이전 예약을 복구한다.

**권장**  아직 출고하지 않은 묶음은 현재 Decision의 경로와 실제 잔량을 함께 확인한 뒤 출고 의도를 발행한다. 이미 출고된 기체의 예약을 취소만으로 지우면 정산 근거를 잃는다. 출고 전 대기/취소와 출고 후 보존을 분리한다.

## 4. 분리된 망에서 반출 가능한 공간 표시와 최초 배정이 어긋난다

**재현과 영향**  [기본 건물 시험](Probes/SessionACNetwork.cs)에서 주 시설 일반칸을 모두 채우고 35칸 떨어진 정거장에 철 1개와 드론 2기를 넣는다. 빈 창고는 41칸 위치에만 둔다. 철거 요청 후 기체는 모두 주 시설로 옮겨진다. [480틱째](../../TestResults/SessionARecheck/network02/results.xml) 원본 재고 1개, 창고 0개, 주 시설 드론 2기, `AwaitingSpace=false`였다. [화면의 집결 인원](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L1087)은 재고가 0일 때만 채워진다. 그래서 공개된 반출 작업과 `DroneTaskAssignment.Task`를 틱마다 직접 연결해 집계했다. 58틱부터 480틱까지 423틱 동안 열린 반출 작업에 배정이 한 번도 없었다. x=12에 창고를 추가하자 483틱에 첫 배정이 생기고 503틱에 원본 재고가 비었다. 780틱째에는 철거가 끝나 철 1개와 환급 5개가 도착했다. 처음부터 x=12에만 창고를 둔 대조는 61틱에 첫 배정, 81틱에 재고 0, 480틱 이내 철거 완료였다.

**원인**  [후보 134–143행](../../Assets/Scripts/Common/DroneTaskNetworkUtility.cs#L134)은 정거장 철거 하위 작업의 다른 망 접근을 허용한다. [자동 출고 177–217행](../../Assets/Scripts/Common/DroneStationAutomationUtility.cs#L177)과 [유휴 배정 484–517행](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L484)은 수행자 망의 창고를 찾는다. 같은 Decision의 [적재 후 재배정 853–871행](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L853) 및 [공간 표시 1107–1124행](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L1107)은 다른 망도 본다. [건물 정보](../../Assets/Scripts/Input/BuildingInfoController.cs#L362)와 [작업 개요](../../Assets/Scripts/Input/TaskOverviewController.cs#L318)는 어느 쪽에 창고가 필요한지 알려주지 않는다. 기준 커밋도 이 최초 반출을 처리하지 못했을 것으로 판단한다.

**권장 / 결정점**  [기존 시험](../../Assets/Editor/Tests/DroneStationDemolitionTests.cs#L761)은 수행자 망에 자리가 있을 때 망 밖 창고를 사용하지 않는 조건을 검증한다. 수행자 망에 자리가 없을 때 철거 반출의 최초 배정에도 다른 망의 수납처를 허용할지 결정한다. 허용하면 자동 출고와 실제 배정의 수납처 필터, 경로, 슬롯 확보를 함께 맞춘다. 수행자 망으로 제한한다면 표시도 동일한 조건으로 계산해 어느 망에 공간이 필요한지 알려준다. 일반 운송의 망 제한에는 적용하지 않는다.

## 5. 완충 기체가 빈 전용 슬롯에서 다른 정거장으로 날아간다

**재현과 영향**  [격리 팩](Probes/SessionACNetwork.cs)에서 충전 설비 없는 정거장에 보관 드론을 넣고 [건물 상세의 출고 경로](../../Assets/Scripts/Input/BuildingInfoController.cs#L531)와 같은 `ActivateStored` 요청을 보낸다. 작업과 화물은 없고 현지 전용칸은 비어 있다. 다른 수납처가 있으면 첫 이동 후 충전량이 100에서 98로 줄고 드론은 주 시설에 들어갔다. [부분 그룹 대조](Probes/SessionACHome.cs)에서는 원점과 칸 중앙 모두 같은 결과다. 대체처가 없거나 현 정거장도 충전할 수 있으면 현지에 수납했다. 기본 제공 주 시설과 정거장은 둘 다 충전할 수 있어 이 조건과 다르다.

**원인과 권장**  [망 판정 128–135행](../../Assets/Scripts/Systems/Drones/Decision/DroneStationNetworkDecisionSystem.cs#L128)에서 충전 설비 유무를 읽는다. [비행 184–199행과 496–518행](../../Assets/Scripts/Systems/Drones/Decision/DroneFlightDecisionSystem.cs#L184)은 충전 불가를 수납 후보에서도 제외한다. [자동화 312–320행](../../Assets/Scripts/Systems/Drones/Decision/DroneStationAutomationDecisionSystem.cs#L312)이 원격 귀환을 우선해 [같은 파일 348–359행](../../Assets/Scripts/Systems/Drones/Decision/DroneStationAutomationDecisionSystem.cs#L348)의 현지 수납을 건너뛴다. [기존 수납 자격](../../Assets/Scripts/Common/DroneStationEligibility.cs#L235)은 현재 위치의 완충 기체에 충전 설비를 요구하지 않았다. 이미 수납 위치에 있는 완충 기체에 한해 전용칸 여유를 먼저 확인하고, 만석/저충전/다른 작업 우선은 유지한다.

## 6. 수납 결과의 성공 여부와 실물 상태가 모순되어도 복원된다

**발생 조건**  [실제 이관 시험](Probes/SessionACRestore.cs#L49)에서 첫 수납이 관측된 틱에 슬롯 50에는 이미 두 기가 있었고 같은 목적지/슬롯의 `Store / Applied` 결과도 두 건이었다. [기체 삭제](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L227)와 [재고 증가/예약 반환](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L275)이 EndSimulation에 공개됐다. 다음 [Decision의 결과 소비](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L190)와 [Apply의 명부 완료 기록](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationRelocationApplySystem.cs#L30)이 남은 시점이다. 이 스냅샷의 복사본에 아래 모순을 각각 한 가지만 넣어 형식 18로 다시 기록했다.

- 결과 한 건만 `Rejected`로 바꾸면 삭제 참조가 같은 상태로 복원된다. [틱별 기록](../../TestResults/SessionARecheck/restore03/results.xml)에서 복원 직후와 1틱째에는 예약 0건이었다. 2틱째에는 이미 삭제된 기체의 미완료 멤버에 슬롯 50 예약이 새로 생겼다. 480틱째 수납 2기, 실체 0기, 원본 정거장과 명부 1개, 예약 1개가 남았다. [재계획](../../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs#L249)이 실체 없는 후보를 출고 전 재고처럼 평가해 [다시 예약](../../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs#L197)할 수 있다.
- 결과는 성공인 채로 해당 슬롯 수량을 2에서 1로 줄이면 480틱 후 실체 1기, 수납 0기, 원본 재고 0기다. 시험에서 제거한 수량의 부재를 복원 검사가 발견하지 못했다. 게임이 정상 파일에서 기체를 삭제한 증거는 없다.
- 변경하지 않은 파일은 2기 수납, 원본 철거와 예약 반환까지 통과했다. 두 비정상 파일은 개발 진단을 끈 `GameWorldRestore.Apply`와 일반 복원 양쪽에서 수용됐다.

**원인과 권장**  [결과 대조 181–197행](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L181)은 실패에서 참조 일치만 확인한다. 성공에서도 삭제와 슬롯 반환을 보지만 실제 수량은 확인하지 않는다. [후속 결정 190–219행](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L190)이 재시도할 수 있는 실패와 이미 실물이 사라진 상태를 구분해야 한다. 이관 명부와 연결된 결과에 한해 생존 검사를 적용한다. 기체 생성 전인 `ActivateStored` 실패는 별도 취급한다. 수납 성공은 같은 슬롯으로 향하는 미정산 성공 건수를 합산해 실제 재고의 하한과 대조한다. [출고 예산 캡처](../../Assets/Scripts/Systems/Drones/Execution/DroneItemTransferExecutionSystem.cs#L47)와 [실제 출고](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L240)는 이번 틱 수납 전의 재고로 한정된다. 원래 수량을 추측해 생성하지 않는다.

## 7. 망 구성원을 바꾼 파일에서 떨어진 배관으로 유체가 이동한다

**재현과 영향**  [배관 시험](Probes/SessionACRestore.cs)에서 y=50에 x=50, 51의 연결된 두 배관과 x=60의 떨어진 배관을 만든다. 두 망의 유체량은 1.25와 0이다. 형식 15 파일에서 두 번째 배관과 떨어진 배관의 망 구성원 기록만 맞바꾼다. 두 배관의 용량은 같다. 누락과 중복은 없다. [복원 결과](../../TestResults/SessionARecheck/restore03/results.xml)는 0.625와 0.625다. 총량은 그대로지만 물리적으로 연결되지 않은 위치에서 자원을 쓸 수 있게 된다. 수정하지 않은 스냅샷은 1.25와 0을 유지했다.

**원인과 권장**  [구성원 검증 145–175행](../../Assets/Scripts/Saving/GameFluidSave.cs#L145)과 [망 복원 204–244행](../../Assets/Scripts/Saving/GameFluidSave.cs#L204)이 전체 구성원은 대조하지만 연결 집합의 동일성까지 보장하지 않는다. [이전 망의 용량 비율 분배](../../Assets/Scripts/Systems/Buildings/StateApply/FluidNetworkTopology.cs#L107)와 [새 망의 합산](../../Assets/Scripts/Systems/Buildings/StateApply/FluidNetworkTopology.cs#L350) 과정에서 잘못된 이전 소속이 실제 분배로 이어진다. [망 공개](../../Assets/Scripts/Systems/Buildings/StateApply/FluidNetworkPublication.cs#L109) 전에 각 저장 망 내부에서 허용된 면과 지하 연결만으로 구성원끼리 서로 도달 가능한지 검사한다. [서로 다른 유체와 첫 연결 대기](../../Assets/Scripts/Systems/Buildings/StateApply/FluidNetworkTopology.cs#L314), 비활성 지하 쌍, 정상 분리/합병과 구형 이행을 허용해야 한다.

## 8. 완공 후 첫 레시피 명령을 기다리는 제작기에 잘못 들어간 유체를 첫 Command가 지운다

**재현과 영향**  [완공 저장 시험](Probes/SessionACCompletion.cs#L150)에서 레시피 `13000001`의 완공 요청이 저장된 형식 18 파일을 만든다. 해당 제작기의 비어 있는 유체 입력에 `16000001`을 1만큼 추가한다. [복원 직후 1, 첫 틱 이후 0](../../TestResults/SessionARecheck/completion04/results.xml)이다. 정상 파일은 0으로 시작해 0을 유지했다. 6–8번은 모두 내용이 모순되지만 길이와 체크섬이 올바른 시험용 파일에서만 재현했다. 정상 저장으로 이 상태를 만드는 경로는 확인하지 못했다.

**원인과 권장**  [대상 검사 56–69행](../../Assets/Scripts/Saving/GameConstructionSave.cs#L56)은 미선택/미가동과 건물 자격을 확인한다. [복원 78행과 91행](../../Assets/Scripts/Saving/GameWorldRestore.cs#L78)에서 이 검사 후 [유체 행 검사](../../Assets/Scripts/Saving/GameFluidSave.cs#L387)를 통과한 내용이 [주입](../../Assets/Scripts/Saving/GameFluidSave.cs#L319)된다. [첫 명령 174–176행](../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs#L174)은 입력을 초기화한다. 모든 재고가 들어간 뒤 후보 월드를 공개하기 전에 완공 직후 허용할 수 없는 입력이 있는지 검사하고, 캡처도 같은 조건으로 확인한다. [정상 생성](../../Assets/Scripts/Common/BuildingLifecycleUtility.cs#L257)의 빈 재고와 사용자의 직접 레시피 변경에 따른 유체 폐기 정책은 유지한다.

## 9. 재지정한 버튼의 고정 동작이 툴바에 그대로 남는다

**재현과 영향**  [실제 툴바 시험](Probes/SessionACToolbar.cs)에서 벨트 회전을 우클릭 또는 좌클릭으로 지정한다. [상태 레이블과 동작](../../TestResults/SessionARecheck/toolbar01/results.xml)은 각각 `좌클릭 배치 / 드래그 직선 / 우클릭 해제 / 우클릭 회전`, `좌클릭 배치 / 드래그 직선 / 우클릭 해제 / 좌클릭 회전`이다. 두 경우 모두 방향은 Up에서 Right로 바뀌며 고정 클릭은 None이고 도구가 유지됐다. 유휴 상태에서도 철거/설정 복사/붙여넣기 안내가 그대로였다. 기본값, 가운데 버튼, 초기화 대조에서는 정상적으로 우클릭 해제가 됐다. UI 트리의 실제 문자열과 입력을 검사했다. 화면에서 픽셀 노출까지 검사하지 않았다.

**원인과 권장**  [툴바 212–230행](../../Assets/Scripts/Input/BuildingToolbarView.cs#L212)은 변경된 회전 키를 다시 읽지만 [모드 설명 326–351행](../../Assets/Scripts/Input/BuildingToolbarView.cs#L326)은 좌/우클릭 기능을 고정 문구로 덧붙인다. 이번에 [고정 동작 억제](../../Assets/Scripts/Input/WorldInputController.cs#L431)가 추가되면서 안내가 실제 조작과 어긋난다. 툴바에 입력 소유자가 판정한 고정 클릭 가능 여부를 전달하고 비활성 기능을 숨기거나 대체 조작을 알려준다.

## 10. 한 입력 갱신의 선택 뒤 붙여넣기가 앞선 선택도 소비한다

**재현과 영향**  [가상 장치와 실제 컨트롤러 시험](Probes/SessionACGesture.cs)에서 먼저 설정을 복사한다. A에서 일반 좌클릭을 끝내고 B에서 Shift+좌클릭을 같은 `InputSystem.Update`에 보낸다. [네 전이를 읽은 결과](../../TestResults/SessionARecheck/gesture01/results.xml)는 B에 붙여넣기 한 건, 철거 0건, 정보 선택 `Entity.Null`이다. 순서를 뒤집거나 입력 갱신을 둘로 나누면 A가 선택된다. 철거나 자원 손실은 관측하지 않았다.

**원인과 권장**  [입력 프레임 73–87행](../../Assets/Scripts/Input/WorldInputFrame.cs#L73)이 마지막 좌클릭을 제공하고 [건설 컨트롤러 360–367행](../../Assets/Scripts/Input/WorldConstructionController.cs#L360)이 이 누름의 처리 여부를 표시한다. [상호작용 44–63행](../../Assets/Scripts/Input/WorldInteractionController.cs#L44)이 앞선 미소비 클릭을 다시 볼 수 없다. 기준 커밋 역시 마지막 좌표와 키 상태만 제공해 앞선 선택을 보장하지 않았다. 독립 클릭을 각각 처리하는 정책이라면 건설에서 소비하지 않은 마지막 선택을 전달한다. UI 차단, 양 버튼 취소와 범위 드래그는 그대로 존중해야 한다.

## 11. 같은 슬롯을 타이틀에서는 거부하고 덮어쓰기에서는 이어하기 가능으로 표시한다

**재현과 영향**  [메뉴 시험](Probes/SessionACOverwrite.cs)에서 격리된 슬롯에 배치 순번이 0인 스냅샷을 저장한다. 이어하기를 누르면 순번 오류로 타이틀에 남고 재시도가 차단된다. 같은 화면에서 새 게임을 시작해 저장하면 [덮어쓰기 문구](../../TestResults/SessionARecheck/overwrite01/results.xml)에 `슬롯 01 / 이어하기 가능`이 나온다. 기존 저장본을 복원할 수 있다는 잘못된 안내다. 확인 절차는 유지됐다. 세 경우 모두 취소 후 파일 바이트가 같았다. [버튼 시험](../../Assets/Editor/Tests/ModSelectionTests.cs#L576)은 UI Toolkit 클릭을 모의 실행했다. 정상 파일과 정상 파일로 교체한 대조는 올바르게 출력됐다.

**원인과 권장**  [타이틀 430–435행](../../Assets/Scripts/Input/GameSessionStartView.cs#L430)과 달리 [확인창 936–939행](../../Assets/Scripts/Input/GameSessionStartView.cs#L936)은 [슬롯 요약](../../Assets/Scripts/Saving/GameSaveSlot.cs#L43)의 [읽기 성공](../../Assets/Scripts/Saving/GameSaveSlot.cs#L127)을 [이어하기 가능](../../Assets/Scripts/Input/GameSessionStartView.cs#L1313)으로 번역한다. 요약에 동일 파일인지 비교할 값이 없다. 요약 단계에는 저장 시각 등 확인한 사실만 표시하거나 동일 파일임을 확인해 기존 거절 사유를 표시한다. 교체된 파일에 옛 판정을 적용하지 않는다.

## 판단을 보류하거나 기각한 의심

- **일반 UI 위에서 마우스로 카메라 이동**  [이동 키를 표준 우클릭으로 지정한 시험](../../TestResults/SessionARecheck/binding01/results.xml)에서 일반 패널 위에서 누른 경우와 그 상태로 월드에 진입한 경우 모두 0.25초에 두 칸 이동했다. 모달은 이동 0, 일반 패널 위 키보드 D와 월드 우클릭은 각각 2칸이었다. [UI 계약](../../Docs/UI/WorldInput.md#L6)은 일반 패널에서 포인터와 휠을 차단하고 모달에서 카메라도 막는다. [이동 읽기 393–404행](../../Assets/Scripts/Input/WorldInputController.cs#L393)은 재지정한 마우스도 이동 키로 취급한다. 수정 전에도 동일한 읽기였다. 마우스로 지정한 이동까지 일반 패널에서 막을지 미확정으로 두며 두 실패를 위 11건에서 제외했다.
- **전력이 없는 충전소에서 적재 후 재배정 대기**  [부분 그룹 시험](Probes/SessionACRetarget.cs)에서 철 1개를 실은 직후 첫 수납처를 닫고 철거를 취소했다. 원본은 빈 허용 목록으로 반입을 막았다. 같은 망의 x=-18 창고는 충전이 필요하고 다른 망의 x=5 창고는 직행할 수 있다. [전원 없는 경우](../../TestResults/SessionARecheck/retarget01/results.xml) 480틱 동안 충전량 약 8, 적재 1, 정박 전환 한 번이었다. 전력 복구 후 먼 창고에 정상 도착했다. 전력을 처음부터 주면 먼 창고, 충전 설비가 없으면 가까운 창고에 도착했다. [수납처 순서](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L853), [다른 망 후보](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L859), [후보 안의 거리 비교](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L979), [비행 판단](../../Assets/Scripts/Systems/Drones/Decision/DroneFlightDecisionSystem.cs#L301)의 망 우선권을 전력 부족으로 완화할지는 기획 결정이다. 이 한 건은 30개 실패에 포함하고 위 11건에서는 제외했다. 반복 재정박이나 복제 가설은 기각했다.
- **이관 예약이 모두 영구히 남는다는 가설**  [부분 그룹 9개 조건](../../TestResults/SessionARecheck/relay01/results.xml) 중 단절 7개는 조기 출고가 발생했지만 일부는 취소 뒤 정산됐다. 전체 시스템의 경로 복구도 성공했다. 예약은 이미 출고한 실물의 수납 권리를 나타낸다.
- **기존 슬롯 범위 방어가 무효라는 가설**  이전 시험의 잘못된 소유자와 잘못된 칸 번호를 분리했다. [실제 소유자/멤버를 유지한 시험](Probes/SessionACClaims.cs)에서 음수/끝 다음/일반칸/잘못된 멤버/중복 행을 거절했다. 정상과 재계획 대조도 통과했다. 6번은 별도 결과 상태의 모순이다.
- **동일 레시피를 붙이면 항상 초기화된다는 가설**  현재 선택이 공개된 뒤에는 실제 선소비 주기가 유지됐다. 1번에서 0을 읽어 보낸 경우에만 같은 설정이라는 전제가 깨졌다. 같은 Command 안의 철거 접수와 설정 적용은 EndCommand 이전 공개 상태로 판정하므로 별도 회귀로 세지 않았다.
- **대량 할당 경고가 모두 제품 누수라는 가설**  실패한 시험에서 중첩 열거자의 소유권을 명시한 뒤 같은 실패를 다시 관측했다. 대량 경고는 사라졌고 기준 실행에도 보인 종료 경고는 남았다. [로그 대조와 측정 한계](Evidence.md)를 참고한다.

## 적용 순서와 완료 조건

1. 완공 직후의 단일/범위 복사부터 고친다. 동일 프레임의 선소비 주기 보존, 자기 자신에게 적용, 다음 틱 정상 복사, 직접 해제와 기존 설정 변경을 함께 확인한다. 비표준 프로필의 철거도 같은 우선순위로 차단하고 정상 프로필과 설정 초기화를 대조한다.
2. 출고 직전에 실제 경로를 검사하고, 충전 설비가 없는 정거장의 현위치 수납을 회복한다. 출고 전/후 취소, 저장과 불러오기, 경유지 복구, 만석을 각각 재검증한다.
3. 최초 배정의 망 허용 범위와 정전 시 대체 망 우선순위를 결정한다. 작업 대기 표시와 실제 후보가 일치해야 한다.
4. 모순된 파일 세 종류는 후보 공개 전에 거절하는 경로를 추가한다. 변경 전 정상 형식 15/16/17/18과 이관/완공 중인 정상 파일까지 거부하지 않는지 검사한다.
5. 혼합 클릭의 선택 의미, 재지정 안내와 덮어쓰기 문구를 맞춘 후 [전체 검증](Evidence.md)을 반복한다. 정책 비교용 시험은 규칙을 확정한 뒤에만 상시 회귀 시험으로 편입한다.

이번 의뢰는 수정 코드의 독립 검수다. 위 변경안은 적용하지 않았다. 해당 수정본을 배포 가능한 상태로 판정하기에는 1번의 재현과 조건부 회귀가 남아 있다.
