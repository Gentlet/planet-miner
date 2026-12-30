# PlanetMiner 세션 A / 독립 재검수 결함 11건 수정

2026-12-26 / `Gentlet/planetminer-quality-audit` / HEAD 및 로컬 main `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`

작업 폴더는 `<저장소 루트>`다. [직전 독립 검수의 번호](../Recheck/README.md#1-완공-직후-설정-복사가-선소비-주기를-지운다)를 유지한다. 이 보고서는 앞서 수정한 10건 위에 더한 변경만 설명한다. [기존 감사](../README.md)와 [이전 원본 시험](../Recheck/Evidence.md)은 당시 버전의 기록으로 보존했다.

## 판정

**직전 검수의 P1 1건, P2 7건, P3 3건을 수정했다.** 독립 검수에서 추가로 찾은 이관 준비와 명부 불일치, 미처리 요청의 조기 출고, 충전 단계의 모순과 실패한 정박의 저장 거부도 3번과 6번에서 수정했다. 마지막 외부 검수에서 6번과 관련해 잘못된 요청 둘이 이관 예약 하나를 쓰면 드론이 52기에서 51기로 줄어드는 조건을 재현했다. 이 경로와 소유자 없는 철거 표식, 이관 기체의 잔류 화물도 차단했다. 최종 정적 검수와 실행 범위에서 추가로 차단할 회귀는 발견하지 못했다. 원문 시험 6건의 실패, 재발한 파일 접근 오류, Editor 종료 진단은 아래와 [검증 원장](Verification.md)에 남겼다.

|검증|결과|해석|
|---|---|---|
|코드 변경 범위|[rev15 변경 37파일](../../TestResults/SessionAResolution/rev15/delta.txt) / [직전 수정본 대비 패치](../../TestResults/SessionAResolution/rev15/changes.patch)|런타임 27파일, 시험 9파일에 42개 사례 추가, 공용 시험 도우미 1파일 변경. 기존 단언 삭제나 기대 변경 없음. HEAD 대비 누적 57파일|
|전체 EditMode|[1차](../../TestResults/SessionAResolution/full08/results.xml), [반복](../../TestResults/SessionAResolution/full09/results.xml) 각각 1,711/1,711|기존 1,669건의 이름과 결과를 중복도까지 보존. 사용자 설정 / 설치 모드로 시험하지 않음|
|이번 독립 회귀 시험|[이번에 만든 시험](../../TestResults/SessionAResolution/edge21/results.xml) 124/124. 앞선 두 회차는 각각 123/124|데이터 변조와 정상 대조, 저장 전후, 경합, 입력, 망 후보 비용을 별도로 검증|
|직전 독립 시험 원문|[62건](../../TestResults/SessionAResolution/probes07/results.xml)과 [12건](../../TestResults/SessionAResolution/fixtures06/results.xml) 합계 **44/74 → 68/74**|기존 실패 24건이 통과로 바뀜. 기존 통과에서 실패로 바뀐 시험 0건. **실패 6건**의 판정은 아래에 따로 기록|
|저장 장면 Play|[완공 직후](../../TestResults/SessionAResolution/clipbefore08/clipboard.txt), [같은 조건 반복](../../TestResults/SessionAResolution/clipbefore09/clipboard.txt), [첫 명령 이후](../../TestResults/SessionAResolution/clipafter04/clipboard.txt) 통과|실제 장면과 ECS, 모의 입력 / 메뉴 호출. 각 실행에서 일시정지 저장, 타이틀, 이어하기, 복원 후 120틱 확인|
|Player|미실행|제품 저장, 설치 모드, 사용자 설정과 분리된 Player 경로를 보장할 수 없었다. 물리 입력 / 화면 조작 / 프레임 성능도 미검증|

[대상 실행](../../TestResults/SessionAResolution/focus11/editor.log#L301)에서 런타임과 시험 어셈블리의 C# 컴파일이 성공했고 영향 범위 407건이 모두 통과했다. [실행 원장과 검수 판정](Verification.md)에는 중간 실패, 검수 역할, 버전별 증거, 계측 경계, 문서 보완점과 재검증 방법이 있다. [599개 소스/테스트/문서 지문](../../TestResults/SessionAResolution/rev15/input.txt)의 SHA-256은 `d87f487f19e73d60cf508f30c125b71a9b46c42067c134311e037bff67779d21`다. 모든 줄 번호는 이 버전을 가리킨다.

## 1 / P1 / 완공 직후 복사로 선소비 제작이 취소됨

**발생과 영향**  제작기 B가 광석을 이미 쓴 상태에서 같은 레시피를 지정한 A가 완공된 상황이다. 첫 Command 전에 Shift+우클릭으로 A를 복사하고 같은 입력 갱신에서 B에 Shift+좌클릭하면 0이 명시 해제로 접수됐다. [이전 장면 기록](../../TestResults/SessionA/clipbefore03/clipboard.txt)에서 완성품 없이 진행 중 주기가 사라졌다.

**수정**  [완공 Apply](../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs#L275)가 EndBuilding에서 게시한 `Source=Construction` 요청 중 같은 Entity의 예정값만 [설정 판독](../../Assets/Scripts/Input/BuildingToolWorld.cs#L232)이 읽는다. 선택이 아직 0일 때 [단일 대상](../../Assets/Scripts/Input/BuildingToolWorld.cs#L312)과 [범위 복사](../../Assets/Scripts/Input/BuildingToolWorld.cs#L397)가 이를 사용한다. 범위당 한 번만 조회한다. 실제 선택은 [다음 Command](../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs#L167)가 공개한다. 미처리 사용자 요청은 복사하지 않는다.

[입력 처리](../../Assets/Scripts/Input/WorldConstructionController.cs#L287)에서 [복사 실패](../../Assets/Scripts/Input/WorldConstructionController.cs#L842) 직후 같은 묶음의 붙여넣기도 보류한다. 같은 묶음에서 다시 복사에 성공하거나 다음 갱신으로 넘어가면 붙여넣기를 허용한다. 실패로 이전 복사본 자체를 지우지 않는다.

**검증**  [직접 복사 / 명시 해제](../../Assets/Editor/Tests/ConstructionToolTests.cs#L120), [원래 재현기](../Recheck/Probes/SessionACCompletion.cs), 위의 장면 세 실행에서 `13000001`이 유지되고 선소비한 B의 진행률이 증가했다. [빈 칸 대조](Probes/S11PaidCopy.cs)는 0이 든 복사본을 준비한 뒤 빈 칸 복사와 B 붙여넣기를 묶었다. 요청 0건에 진행률이 0.1에서 0.2로 늘었고 다음 입력에서 별도로 붙인 명시 해제는 실제로 주기를 종료했다. 직접 레시피를 변경할 때의 비용 규칙은 유지했다.

## 2 / P2 / 이동 바인딩이 철거까지 실행함

**발생과 영향**  외부에서 만든 프로필로 D 이동을 `<Mouse>/<Button>` 또는 `<Mouse>/<Button>rightButton`에 할당한다. 기존 검사는 버튼 종류만 보고 허용했고 고정 클릭 억제는 이름만 비교했다. [이전 시험](../../TestResults/SessionARecheck/profileworld01/results.xml)에서 0.25초 동안 두 칸 이동하면서 연속 벨트 3개를 철거했다.

**수정**  [바인딩 검증](../../Assets/Scripts/Input/WorldInputBindingUtility.cs#L132)에서 마우스는 개별 버튼 이름과 왼쪽 버튼의 `press` 별칭, 키보드는 레이아웃에 정의된 실제 키만 받는다. [입력 억제](../../Assets/Scripts/Input/WorldInputController.cs#L147)와 [설정 충돌 검사](../../Assets/Scripts/Input/WorldInputSettingsView.cs#L629)가 물리적으로 같은 왼쪽 클릭을 구분하지 않는다.

**검증과 주의**  [프로필 시험](../Recheck/Probes/SessionACProfileWorld.cs)에서 두 비표준 경로는 적용 단계에서 거절되어 벨트 동작까지 진행하지 않았다. 표준 우클릭 이동은 두 칸 / 철거 0건 / 180틱 후 벨트 3개 보존이다. 기본 우클릭은 이동 0 / 철거 1건이다. [입력 회귀 시험](../../Assets/Editor/Tests/WorldInputPipelineTests.cs#L1510)에서 거절 후 적용 중인 유효 설정과 카메라를 유지하고 별칭 간 반대 방향 충돌도 표시한다. 일반 설정 화면은 표준 경로를 만든다. 비표준 외부 프로필은 전체 적용이 거절될 수 있다. 디스크의 프로필을 자동으로 고치거나 초기화하지 않았다.

## 3 / P2 / 유일한 경유지 폐쇄 후 이관이 시작됨

**발생과 영향**  주 시설 x=0, 만석 충전소 x=94, 충전 설비 없는 원본 x=105에 재고 1기와 잔량 15인 정박 기체 1기를 둔다. 두 자리 예약 뒤 유일한 충전소의 철거 준비를 승인한다. 예약 시 판단한 도달 가능성만 신뢰하면 재고 기체가 먼저 출고되고 원본 철거를 취소해도 그 예약이 남는다.

**수정**  [이관 Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L111)이 모든 대기 멤버의 예약, 위치, 가용 충전량과 현재 경로를 다시 검사한다. [저장 기체](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L249)는 실제 생성 위치와 완충값을 사용한다. [공동 재계획](../../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs#L142)으로 슬롯을 교환하면 다음 Decision에서 사용한다. 신청 전 경로 자격을 함께 확인하고 각 전환은 기존 Lifecycle이 승인한다. 이미 출고된 기체의 수납 권리까지 취소하지 않는다.

**검증**  [예약 후 단절 / 교환 / 출고 직후 취소](../../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs#L185), [격리 팩](../../Assets/Editor/Tests/PackBehaviorTests.cs#L107), [2,400틱 추적](Probes/S11RelayTrace.cs)에서 출고 차단 직후 원본 재고 1기와 정박이 유지됐다. 취소 뒤 저장 없이 진행한 경우와 형식 18 복원 후 진행한 경우 모두 원래 이관 예약은 해소됐다. 별도 작업의 출고는 아래의 원문 실패 판정에서 구별한다. 외부에서 오래된 행동 요청을 직접 제출해 특정 기체만 Busy가 되는 상황까지 모든 전환이 동시에 성공한다는 보장은 없다.

**미처리 요청을 복원한 경우**  [저장 계약](../../Docs/Systems/SaveLoad.md#L39)은 미소비 이관 요청도 보존한다. 정상 게임 시스템은 대개 같은 틱에 요청을 결과로 바꾼다. 완료 틱에 아직 결과가 없는 내부 출고 요청을 자연스럽게 만드는 경로는 확인하지 못했다. 시험에서 이 중간 상태를 구성해 파일에 보관했다. [첫 복원 시험](../../TestResults/SessionAResolution/pending01/results.xml)은 원본 취소와 경유지 철거 두 조건에서 재고 기체, 정박 기체, 양쪽 모두가 첫 틱에 출고되는 여섯 실패를 재현했다.

[정거장 전환 Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneStationLifecycleDecisionSystem.cs#L47)은 기존 자격 검사를 통과한 `ActivateStored` 또는 `Activate`가 이미 이관 명부에 연결돼 있으면 `Busy`를 돌려준다. 기존 자격을 통과하지 못한 요청의 거절 사유는 유지한다. 새 요청은 [같은 틱의 후속 Apply](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationRelocationApplySystem.cs#L55)부터 명부에 연결되므로 이 검사에 걸리지 않는다. [최종 Apply](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L201)는 EndSimulation에 결과를 공개한다. 다음 이관 Decision이 결과를 소비하고 취소를 처리한다. 유지되는 작업은 그 다음 판단부터 현재 충전량과 경로를 다시 본다. 정상적인 미처리 요청을 복원했을 때도 출발이 두 틱 늦어질 수 있다.

[복원 시험](Probes/S11Pending.cs#L233)에서 정상 경로는 3틱째 두 기체가 함께 출발했다. 단절 시 5틱간 출발하지 않았고 취소 시 2틱째 기존 이관 예약이 0이었다. 이후 정박 해제는 이관 연결이 없는 일반 자동 요청임을 확인했다. [실제 경유지](Probes/S11Pending.cs#L120)에 비행한 뒤 미처리 재출발 요청을 넣으면 [수정 전](../../TestResults/SessionAResolution/pending05/results.xml)에는 잔량 5에서 1틱째 출발했다. [최종 실행](../../TestResults/SessionAResolution/edge21/results.xml)은 원래 경유지 대조와 같은 96틱째 완충 100에서 출발했다. 상시 시험은 [출발과 취소](../../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs#L231), [정전 후 재출발](../../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs#L379)을 별도로 확인한다.

## 4 / P2 / 다른 망에만 빈 창고가 있을 때 반출 정체

**발생과 영향**  주 시설의 일반칸을 채우고 x=35 정거장에 철 1개와 드론 2기, x=41에만 빈 창고를 둔다. 두 기 이관 후 화면은 공간 부족을 표시하지 않지만 [기존 실행](../../TestResults/SessionARecheck/network02/results.xml)에서 423틱 동안 열린 작업에 첫 배정이 없었다. 진행률 판독과 최초 배정에서 찾는 창고 범위가 달랐다.

**수정**  [접근 자격](../../Assets/Scripts/Common/DroneStationRelocationUtility.cs#L126)이 정거장 철거와 그 원본이 소유한 반출에 한해 타망을 허용한다. [자동 출고](../../Assets/Scripts/Common/DroneStationAutomationUtility.cs#L177), [최초 배정](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L477), [예약 우선순위](../../Assets/Scripts/Systems/Drones/Reservation/DroneTaskReservationSystem.cs#L372)에 같은 원칙을 적용했다. 철거가 취소되거나 원본이 삭제된 뒤에도 이미 실은 회수품은 [납품처를 다시 찾는다](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L865). [망별 후보](../../Assets/Scripts/Common/DroneTaskNetworkUtility.cs#L231)는 범위가 겹쳐도 한 창고를 한 번만 포함하고 빈 결과도 해당 호출에서 재사용한다.

**선택한 규칙**  실제 도달할 수 있다고 평가된 후보 중 수행자 망을 우선한다. 현지의 유일한 새 후보가 아직 평가 중이라면 이미 갈 수 있는 다른 망에 먼저 납품할 수 있다. 이 규칙으로 매 틱 필터가 바뀌어 새 후보가 생겨도 정거장 철거 화물을 계속 처리한다. 이번 틱에 요청만 만든 경로는 쓰지 않는다. 일반 운송의 망 제한과 정전 시 현지 충전 대기는 유지한다.

**검증**  [두 창고 위치 대조](../Recheck/Probes/SessionACNetwork.cs#L75) 모두 61틱에 첫 배정, 81틱에 원본 재고 0, 480틱 이내 철거와 철 6개 입고를 확인했다. [최초 수집 필터 교대](Probes/S11Integrity.cs#L112)는 95틱에 현지 입고를 시작했다. [적재 후 최초 목적지 폐쇄와 매 틱 필터 교대](Probes/S11Retarget.cs)에서는 고정 대조와 동일하게 현지 6틱 / 다른 망 16틱에 철 1개를 보존하며 납품했다. 후보 조회 비용과 한계는 [실행 원장](Verification.md)에 정리했다.

## 5 / P2 / 현위치 수납보다 원격 귀환이 먼저 실행됨

**발생과 영향**  충전 설비가 없는 팩 정거장에서 완충 기체를 수동 출고한다. 작업과 화물이 없고 현재 전용칸이 비어도 다른 충전소가 있으면 기체가 떠나 충전량이 100에서 98로 떨어졌다.

**수정과 검증**  [자동화 Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneStationAutomationDecisionSystem.cs#L337)이 현위치의 수납 자격과 공간을 원격 귀환보다 먼저 확인한다. [귀환 예약](../../Assets/Scripts/Systems/Drones/Reservation/DroneReturnReservationSystem.cs#L95)은 요청이 있는 동안 출발을 보류한다. [격리 팩의 수동 출고와 만석 시험](../../Assets/Editor/Tests/PackBehaviorTests.cs#L191), [원점/중앙, 대체처 유무와 충전 가능 여부](../Recheck/Probes/SessionACHome.cs)로 대조했다. 빈 칸은 현지에 수납하고 만석이면 원격 귀환한다. 저충전 기체를 무료로 충전하거나 진행 중인 작업을 끊는 경로는 추가하지 않았다.

## 6 / P2 / 이관 결과와 기체, 정박, 슬롯이 모순된 저장 승인

**발생과 영향**  같은 전용칸에 두 기가 수납된 직후 다음 Decision 전의 저장을 만든다. 삭제 기체의 수납 결과 하나만 실패로 바꾸거나 수납량을 2에서 1로 바꿔도 기존 검사는 참조 형식만 맞으면 통과했다. [이전 복원](../../TestResults/SessionARecheck/restore03/results.xml)에서 없는 기체에 예약이 다시 생기거나 수량 부족을 발견하지 못했다. 아래 6~8번의 모순 파일은 길이와 체크섬이 유효하도록 시험용 데이터로 만들었다. 정상 플레이에서 저절로 발생한 손실이 확인된 것은 아니다.

**수정**  [캡처와 복원 공통 검사](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L160)가 [실제 전환과 재고 변경](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L203), [다음 Decision의 결과 소비](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L212)를 구분한다. [기체에서 명부로의 역참조](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L55)도 확인한다. 형식 번호와 저장 필드는 변경하지 않았다.

|저장 경계|수정한 조건|실행 대조|
|---|---|---|
|출발 전 / 대기 요청|정박 기체는 출발 표시가 없고 원본 슬롯은 -1이어야 한다. 보관 기체는 실제 원본의 전용칸 수량을 멤버별로 합산한다. 처리할 수 없는 비활성 대기 요청은 거절한다.|[출고 시험](Probes/S11Departures.cs)에서 일반칸, 범위 밖, 수량 중복, 비활성 요청 거부. 정상 대기는 480틱 내 철거 완료와 잔여 예약 0|
|출고 직후|성공한 출고는 원본 재고에서 이미 빠졌다. 결과가 가리키는 새 기체와 멤버가 일치해야 한다. 실패라면 새 기체가 없어야 하고 재고가 남아야 한다.|[정상 출고 직후 복원](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L158) 통과. 성공을 실패로 바꾼 파일은 거부|
|정박과 재출발|[전환 판정](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L301)에서 결과, 실제 정박과 단계가 일치해야 한다. 비활성 경유지는 기존 정박을 유지한다. 삭제된 경유지는 같은 EndSimulation의 정박 해제를 허용한다.|[성공/실패/취소](Probes/S11Receipts.cs#L144)에서 정상 복원 후 360틱 동안 매 틱 `GameDroneSaveValidation.Validate`를 통과했다. 변조된 정박/활성화와 출발 표시를 거절했다. [경유지 소실 대조](Probes/S11DockLoss.cs#L25)는 부분 그룹에서 `ValidateRelocationRequests`를 직접 호출했다. 이 대조에서는 파일 복원을 실행하지 않았다.|
|수납 직후|성공은 삭제된 동일 기체, 도착지/전용칸, 예약 반환, 칸별 성공량 이상의 재고가 필요하다. 실패는 기존 수행자가 살아 있어야 한다.|[수납과 정박 회귀 시험](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L197)과 [원래 변조 시험](../Recheck/Probes/SessionACRestore.cs#L33)에서 정상 수납 2기 허용 / 모순 거절|

추가로 찾은 [대기 요청과 취소 오류](../../TestResults/SessionAResolution/edge11/results.xml)에서 비활성 요청은 480틱 뒤에도 예약 2개가 남았다. 정박 중인 멤버의 출발 표시 또는 슬롯 번호 한 필드가 어긋나면 취소가 승인되어도 주 시설로 이동했다. 수정 후 모순은 후보 공개 전에 거절하고, 정상 취소는 원본 1기 / 주 시설 0기를 유지했다.

**추가 독립 검수에서 발견한 같은 계열의 오류**  [준비 진행과 결과 소비](../../TestResults/SessionAResolution/preparation01/results.xml)에서 `CompletedCount` 한 필드를 0에서 1로 바꾸면 다음 정산이 3/2가 됐다. 총원만 늘리면 2/3, 한 기의 원본을 바꾸면 1/2로 480틱까지 철거가 멈췄다. `Started`만 거짓으로 바꾸면 [Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L58)이 새 빈 계획과 기존 수납 완료를 동시에 제안한다. [Reservation](../../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs#L199)이 명부를 비운 직후 [Apply](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationRelocationApplySystem.cs#L28)가 이전 인덱스로 읽어 [범위 예외](../../TestResults/SessionAResolution/preparation01/editor.log)가 났다. Editor에서 오류 이후 틱도 진행됐다. 영구 실행 중단으로 판정하지 않았다.

[준비 표식과 명부](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L454), [철거 작업에서 원본으로의 연결](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L562)과 실행 확정 요청을 대조한다. 출고 전 고정된 인원과 실제 행 수, 이미 정산한 완료 수와 종료 행 수가 일치해야 한다. 종료/취소 작업은 다음 Command에 준비 표식을 제거한다. [정상 취소](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L578)에서는 미출고 두 행이 종료돼도 완료 수는 0이 맞는다. [출고 신청 전, 수납 직후, 정산 직후 대조](Probes/S11Preparation.cs)와 [비활성, 출고 뒤 취소, 취소 후 재신청, 실행 확정, 형식 15](Probes/S11PreparationOwner.cs)에서 이를 구별했다. [원본 표식/실행 확정 오류](../../TestResults/SessionAResolution/owner02/results.xml) 중 승인까지만 관찰한 경우에는 이후 교착까지 주장하지 않는다.

[원본 한 칸의 수량만 1→2로 바꾸거나 유휴 정박만 있는 원본에서 시작 여부만 바꾼 경우](../../TestResults/SessionAResolution/origin04/results.xml)에도 480틱째 미출고 1기 또는 미등록 정박 1기가 남았다. [원본 검사](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L524)는 명부 확정 후 신규 입고가 막힌 원본에서만 칸별 미출고 수량이 정확히 일치하는지 확인한다. 정박 중인 기체에는 이관 소유자가 있어야 한다. 이전에 취소한 작업 소속으로 재충전하러 돌아온 기체도 허용한다. [거절 시험과 정상 대조](Probes/S11StationOrigin.cs)에서 두 오류를 차단하고 정상 도킹과 재충전을 보존했다. 도착지에는 다른 재고가 섞일 수 있어 검증하는 수량은 하한이다. 전체 저장 내용의 임의 변경을 모두 판별하는 검사는 아니다.

**출발 확정과 실패한 정박**  출고된 재고 기체와 실제 이동한 정박 기체는 [출발 확정](../../Assets/Scripts/Components/DroneLogistics/DroneStationRelocationContracts.cs#L49)으로 본다. [충전 단계](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L236)와 [미처리 또는 성공한 정박](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L312)에 이를 요구한다. [출발하지 않은 기체](Probes/S11Pending.cs#L156)를 충전 중으로 바꾸거나 정박 성공으로 표시한 세 조건은 캡처와 형식 18 복원에서 모두 거절했다. 이미 정박에 실패하고 실제로도 정박하지 않은 비행 단계의 기체는 재시도할 수 있다. 이 구별이 빠진 중간본의 [거부 회귀](../../TestResults/SessionAResolution/precision01/results.xml)를 재현한 뒤 고쳤다. 극단 좌표의 정박 자체가 계속 실패하는 문제는 [남은 판단](#남은-판단과-권장-순서)에 기록했다.

### 추가 독립 검수로 확인한 이관 소유권

원문 6번의 P2는 최초 재검수 당시 분류다. 이후 일반 요청에 다른 작업의 참조가 남는 경우에는 실제 수량 손실까지 재현해 영향도를 별도로 높였다. 아래 입력은 격리한 파일의 내부 상태를 바꾸거나 요청 API를 직접 호출해 만들었다. 정상 UI가 이런 입력을 생성하는 경로는 확인하지 못했다.

- **P1 영향 / 같은 예약으로 두 번 수납**  [원래 요청 시험](../../TestResults/SessionAResolution/class01/results.xml)의 `StoreWithAnotherTasksReservation(2)`에서 한도 50인 칸에 49기, 도착 예정 1기, 일반 드론 2기를 준비했다. 두 일반 수납 요청에 이관 표식 없이 같은 작업과 멤버 번호를 넣었다. [예약 계산](../../Assets/Scripts/Common/DroneStationLifecycleUtility.cs#L108)은 이미 확보한 칸을 쓰는 것으로 판단해 두 건 모두 승인했다. [기체 제거와 수납](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L277)은 기체 둘을 지웠으나 한 칸에 한 기만 더 담았다. 직접 요청과 형식 18 복원 뒤 모두 52→51기였다. 요청 하나만 잘못되면 총수는 보존되지만 원래 예약이 사라졌다.
- **P2 / 출고 뒤 저장 불가**  이관 표식이 없는 일반/자동 출고에 작업 참조만 있으면 [새 기체에 이관 링크](../../Assets/Scripts/Systems/Drones/StateApply/DroneStationLifecycleApplySystem.cs#L256)가 붙었다. [형식 15 복원](Probes/S11Classification.cs#L17) 뒤 첫 틱의 재캡처와 직접 입력 뒤 재캡처가 모두 실패했다. 자동/이관 표식을 동시에 넣은 요청과 결과도 소유자가 둘인 채 승인됐다. 후자에서 실제로 두 번 정산한 증거는 없다.
- **수정과 재검증**  [실행 자격](../../Assets/Scripts/Common/DroneStationEligibility.cs#L122)은 작업 참조와 이관 표식의 일치를 요구한다. [Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneStationLifecycleDecisionSystem.cs#L47)은 자동/이관 표식의 중복을 거절한다. [일반 요청](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L160)과 [명부 소유 요청/결과](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L259)는 캡처와 복원에서도 검사한다. [동시 수납](Probes/S11Classification.cs#L39)은 직접 요청의 거절 0/1/2건 모두 52기와 원래 예약 1건을 유지했다. 작업이 없는 정상 요청은 멤버 번호가 0이어도 처리한다. [상시 경합](../../Assets/Editor/Tests/DroneStationLifecycleTests.cs#L198)과 [정상 출고 대조](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L608)를 추가했다.
- **P2 / 철거 작업이 없는 표식**  [주 시설/정거장](../../TestResults/SessionAResolution/markers01/results.xml)에서 준비/실행/두 표식에 빈 작업을 넣으면 첫 출고가 차단되고 120틱까지 표식이 남았다. [저장 검사](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L454)에서 정거장의 철거 가능 여부, 준비와 실행의 소유자, 명부와 현재 작업 상태를 확인한다. [빈 참조](Probes/S11OrphanMarkers.cs)와 [삭제된 작업을 가리키는 참조](Probes/S11EndedOwner.cs)는 구분한다. 후자는 [다음 Command](../../Assets/Scripts/Systems/Command/BuildingDemolitionCommandSystem.cs#L176)가 정리한다. [상시 시험](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L638)은 일반 정거장의 준비와 실행을 각각 검사한다.
- **P2 / 이관 중 일반 화물 잔류**  [정상 출고 또는 정박 성공](../../TestResults/SessionAResolution/cargo01/results.xml) 후 기체 한 대에 철 1개와 공급 출처를 넣거나 수량 없이 출처만 남기면 240틱 동안 수납이 111회 또는 115회 거절되고 예약 1건이 남았다. [명부 확정 조건](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L84)대로 [이관 기체의 일반 배정, 화물, 출처](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L49)를 차단했다. [정상 대조](Probes/S11RelocationCargo.cs)는 출고/정박 뒤 21/13틱에 수납을 마쳤다. [별도 운송과 이관](Probes/S11Assignment.cs)은 일반 기체 하나와 이관 기체 두 대의 동시 복원을 허용한다. 배정과 기체 양쪽의 참조를 함께 이관 기체로 바꾸면 거절했다. [상시 시험](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L657)에도 화물/출처와 중복 소유를 남겼다.

[동일 파일로 재실행한 24건](../../TestResults/SessionAResolution/owners15/results.xml)은 수정 전 8건 통과에서 수정 후 24건 통과로 바뀌었다. 공개 단계나 저장 형식을 바꾸지 않았다. 이후 예약 계산을 변경할 때는 기체를 제거하기 전 보장한 수납량이 실제 입고량과 같은지 확인해야 한다.

## 7 / P2 / 떨어진 배관 사이에서 유체가 재분배됨

**발생과 영향**  y=50의 x=50, 51에 이어진 배관과 x=60의 떨어진 배관을 만든다. 형식 15의 두 번째와 세 번째 구성원 기록만 교체한다. 전체 구성원 수와 용량이 맞아도 망의 연결이 틀려 기존 복원은 1.25와 0을 0.625씩 나눴다.

**수정과 검증**  [캡처와 복원](../../Assets/Scripts/Saving/GameFluidSave.cs#L180)이 [실제 망 공개와 같은 연결면/지하 쌍 계산](../../Assets/Scripts/Systems/Buildings/StateApply/FluidNetworkPublication.cs#L91)을 사용한다. 한 망 안에서만 도달 가능성을 확인한다. 다른 망을 경유한 연결, 갈라진 구성원, 분리된 지하 쌍과 비어 있지 않은 첫 연결 대기를 거절한다. [지상/지하/거리 변경 시험](../../Assets/Editor/Tests/UndergroundTransportTests.cs#L447)과 [원래 변조 시험](../Recheck/Probes/SessionACRestore.cs#L146)에서 잘못된 소속을 거절하고 정상량을 유지했다.

**호환성 한계**  과거 지하 거리 한도는 저장되지 않는다. 복원 전 소속 확인에서만 활성 쌍의 바깥면이 이전 한도에서 연결됐을 가능성을 허용한다. 실제 망 공개는 현재 한도로 분리한다. 한도 축소와 복귀 시 16 → 12+2+2 → 16을 확인했다. 해당 터널이 과거에도 한도를 초과했는지는 현행 저장만으로 구분할 수 없다.

## 8 / P2 / 첫 레시피 적용 시 잘못 복원된 유체 소실

**발생과 영향**  형식 18에서 완공 요청만 대기 중인 제작기에 유체 `16000001`을 1만큼 넣었다. [기존 재현](../../TestResults/SessionARecheck/completion04/results.xml)에서 유체 복원 전에 검사를 마쳐 첫 Command가 이 양을 0으로 지웠다.

**수정과 검증**  [복원 순서](../../Assets/Scripts/Saving/GameWorldRestore.cs#L89)를 조정해 유체 재고를 먼저 주입하고, [미선택 완공 상태](../../Assets/Scripts/Saving/GameConstructionSave.cs#L56)에서 유체 행이 비어 있어야 한다는 조건을 캡처와 복원에 같이 적용했다. [정상 완공](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L41)은 그대로 진행한다. [거절 시험](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L275)에서 모순이 있으면 캡처는 `InvalidOperationException`, 복원은 `InvalidDataException`으로 중단한다. 사용자가 직접 레시피를 변경할 때의 자원 규칙은 유지한다.

## 9 / P3 / 재지정한 버튼에 사용할 수 없는 고정 조작 안내

**발생과 영향**  우클릭이나 좌클릭을 회전 등에 재지정하면 고정 조작은 차단되지만 툴바는 여전히 철거, 해제, 배치, 복사 또는 붙여넣기를 안내했다.

**수정과 검증**  [입력 컨트롤러](../../Assets/Scripts/Input/WorldInputController.cs#L147)가 고정 좌우 클릭을 쓸 수 있는지 공개한다. [대기 안내](../../Assets/Scripts/Input/BuildingToolbarView.cs#L292), [도구 모드](../../Assets/Scripts/Input/BuildingToolbarView.cs#L338), [범위와 자원 HUD](../../Assets/Scripts/Input/BuildingToolbarView.Hud.cs#L535)가 같은 상태와 설정 변경을 반영한다. [재지정/기본/가운데/초기화 비교](../Recheck/Probes/SessionACToolbar.cs)에서 우클릭 회전은 도구를 유지하며 위에서 오른쪽으로 회전했다. 비활성 고정 조작은 안내에서 빠지고 초기화하면 복귀했다. 문자 내용과 동작을 확인했다. 해상도별 실제 픽셀 배치는 확인하지 않았다.

## 10 / P3 / 붙여넣기가 앞선 독립 선택까지 소비

**발생과 영향**  A를 일반 좌클릭하고 B에 Shift+좌클릭을 같은 입력 갱신에 보낼 때 마지막 클릭만 사용해 B에 설정은 적용됐지만 A의 선택이 사라졌다.

**수정과 검증**  [입력 프레임](../../Assets/Scripts/Input/WorldInputFrame.cs#L97)에서 마지막 독립 누름을 찾고 [건설 도구](../../Assets/Scripts/Input/WorldConstructionController.cs#L227)가 해당 시점의 도구 모드와 드래그 소비를 확인한다. [상호작용](../../Assets/Scripts/Input/WorldInteractionController.cs#L59)과 자원 표시는 같은 누름을 사용한다. [혼합 클릭](../Recheck/Probes/SessionACGesture.cs), [양 버튼 순서](Probes/S11Pointer.cs), [선택과 자원 표시](../../Assets/Editor/Tests/WorldInputPipelineTests.cs#L1613)에서 일반 선택 뒤 붙여넣기, 역순, 분리, 반복, UI 취소와 범위 드래그를 확인했다. 같은 갱신 안에 양 버튼이 겹치면 누른 순서와 관계없이 해당 누름을 선택에서 제외한다. 별도의 우클릭 철거 자체를 취소하는 규칙은 추가하지 않았다. 이전 갱신에서 이미 전달된 선택을 나중에 되돌리지 않는다.

[추가 판정 시험](../../TestResults/SessionAResolution/selection01/results.xml)에서 실제 `LastSelectionPressIndex`는 좌우 버튼 전이와 보조 키 조합 257,424개 모두 순방향 판정과 일치했다. [가상 마우스 대조](Diagnostics/SelectionButtonTrace.cs#L73)에서 B 클릭을 끝내고 UI 위로 이동만 하면 B가 선택됐다. 같은 입력 갱신 중 UI에서 좌버튼을 다시 누르면 앞선 B 클릭도 [버튼별 차단](../../Assets/Scripts/Input/WorldInputController.cs#L581)에 걸려 원래 선택 A가 유지됐다. 다음 갱신의 클릭은 B를 선택했다. 이 규칙은 기준 커밋과 직전 검수본에도 있었고 [입력 이력 보존](../../Docs/UI/WorldInput.md#L8)의 범위를 더 좁힐지는 별도 판단이다.

## 11 / P3 / 복원 실패 파일이 덮어쓰기 창에서는 이어하기 가능으로 표시

**발생과 영향**  배치 순번을 0으로 만든 파일은 내용을 읽을 수 있지만 월드 복원이 거부된다. 같은 메뉴에서 새 게임을 시작해 저장하면 확인창이 그 파일을 복원 가능한 것으로 표시했다.

**수정**  [파일 요약](../../Assets/Scripts/Saving/GameSaveSlot.cs#L43)은 스냅샷 본문을 붙잡지 않고 식별값을 전달한다. [거부 기록](../../Assets/Scripts/Input/GameSessionStartView.cs#L557)과 [확인창](../../Assets/Scripts/Input/GameSessionStartView.cs#L1314)은 같은 파일에만 같은 실패를 표시한다. [쓰기 직전 비교](../../Assets/Scripts/Saving/GameSaveSlot.cs#L139)는 사용자가 동의한 대상을 우선하므로 B에 동의한 뒤 과거 신뢰 파일 A가 돌아와도 다시 묻는다. 해당 뷰의 연결을 정리할 때 이력을 비운다.

**검증과 주의**  [실제 메뉴 컨트롤](../../Assets/Editor/Tests/ModSelectionTests.cs#L375), [A/B 거절 뒤 A 재등장](Probes/S11RejectionHistory.cs), [동의 대상 교체](Probes/S11Integrity.cs#L82), [읽기 및 쓰기 경합](Probes/S11SlotAccess.cs)에서 취소 또는 잠금 실패 후 기존 바이트를 대조했다. 정상 파일로 바뀌면 거부 경고가 따라가지 않는다. 이전에 거부하지 않은 파일을 모두 미리 복원해 보는 검사는 아니다. 잠금 규약을 무시하고 파일을 마지막 비교와 교체 사이에 바꾸는 외부 프로세스는 통제하지 않는다.

[파일 교체 진단](Verification.md#파일-교체-오류와-확인창-검증)에서 별도의 접근 실패를 확인했다. rev15의 독립 시험 세 회차는 123/124, 123/124, 124/124다. 앞선 두 번은 두 번째 시험 파일을 만드는 도중 실패했다. 제품의 직접 쓰기 512회는 성공했으나 제품의 중간 단계를 사용하고 파일 교체를 직접 관찰한 진단은 497회 중 2회 실패했다. 기존 본문은 보존됐다. 원래 실패의 세부 예외 코드는 알 수 없고 제품의 교체 실패 위험은 남아 있다.

[별도 일시정지 대조](../../TestResults/SessionAResolution/menu02/results.xml)에서는 [두 파일을 따로 준비](Diagnostics/RejectedOverwriteMenu.cs)해 대상 전환, 취소, 쓰기 잠금과 읽기 잠금 4건이 통과했다. 대상이 바뀌면 새 동의를 받으며 접근에 실패하면 원래 파일과 일시정지를 유지하고 화면에 오류를 남겼다.

## 원래 독립 시험의 실패 6건

[원문 62건 결과](../../TestResults/SessionAResolution/probes07/results.xml)는 56건 통과, 6건 실패이고 Unity CLI 종료 코드는 8이다. 원래 파일과 기대값을 그대로 보존했다. 나머지 [12건](../../TestResults/SessionAResolution/fixtures06/results.xml)은 통과했다.

|시험|실패 이유와 대표 판정|
|---|---|
|`SessionACLiveRelay.RelayDemolition`, `RelayDemolitionWithSave`|2,400틱까지 원본 재고가 1기여야 한다는 단언에서 0기를 읽었다. [별도 추적](../../TestResults/SessionAResolution/edge21/results.xml)에서 단절 직후 재고 1기, 취소한 이관 예약 0을 확인했다. 629틱 출고는 남은 경유지의 철거 수요이며 이관이 아니었다. 631틱에 같은 작업에 실제 배정됐다. 매 틱 52기를 보존했고 마지막 주 시설 51기, 원본 정박 1기, [주 시설의 잔여 슬롯 예약](Probes/S11RelayTrace.cs#L161) 0건이었다. 재고 감소를 취소 실패로 해석한 가설은 기각했다.|
|`SessionACCompletion.UnownedFluidAtCompletion`|기존 관찰기는 복원 후 유체량을 읽으려 한다. 이제 복원 중 완공 상태 불일치로 중단돼 해당 단언에 도달하지 않는다. 8번의 별도 거절 시험이 거절 지점과 정상 대조를 검증한다.|
|`SessionACBinding.PressOnPanel`, `DragOutOfPanel`|마우스에 배정한 카메라 이동은 일반 UI 위에서도 0.25초에 두 칸 이동한다. 모달에서는 0칸이다. [기존 입력 계약](../../Docs/UI/WorldInput.md#L6)과 앞선 검수에서 확정하지 않은 정책이다. 고정 철거가 함께 발생하는 2번과 구분했다.|
|`SessionACRetarget("unpowered")`|같은 망의 충전 경유를 기다려 480틱 후 화물 1개가 남았다. 전력 복구 후 납품했다. 반복 정박이나 분실은 관측되지 않았다. 현지 충전 대기 대신 다른 망 직행을 허용할지는 별도 정책이다.|

## 남은 판단과 권장 순서

1. 변경을 반영할 때 먼저 완공 복사 / 출고 전 모든 기체의 경로 확인 / 복원 거절을 함께 확인한다. 사용자 파일을 일괄 수정하거나 모순을 자동으로 보정하는 처리는 넣지 않았다.
2. 일반 UI 위 재지정 이동과 무전력 경유지 우선순위는 기존 정책을 유지했다. 다른 동작을 원하면 위 세 시험의 기대와 함께 규칙부터 확정할 필요가 있다. 외부 입력 프로필의 비표준 경로를 받아들여야 한다면 개별 버튼으로 모호함 없이 변환할 수 있는 경로만 이행하는 것이 안전하다.
3. **별도 기존 문제 후보 / P2**  [부분 그룹 시험](Probes/S11Precision.cs#L11)에서 1칸 정거장의 원본 x=8,388,610과 목적지 x=8,388,609의 [부동소수점 중심](../../Assets/Scripts/Common/DroneTargetPointUtility.cs#L22)이 모두 8,388,610이 됐다. [실제 이동](../../Assets/Scripts/Systems/Drones/Execution/DroneStationRelocationExecutionSystem.cs#L29)이 없어 출발 확정이 되지 않았고, [정박 판정](../../Assets/Scripts/Common/DroneStationEligibility.cs#L261)에서는 목적지 격자 밖으로 처리했다. [최종 재현](../../TestResults/SessionAResolution/edge21/results.xml)에서도 14틱 중 4회 `Dock/Busy`였다. 매 틱 드론 저장 검사는 이제 통과한다. x=10과 9 대조군은 수납했다. 이 시험은 슬롯 왕복이 아니다. 중심 계산과 정박 격자 판정은 기준 커밋에서도 같은 방식이었다. 기준 커밋의 실행 여부와 무기한 정체는 미확인이다. 이동과 건물 전체의 좌표 표현은 이번 수정 범위에서 유지했다. 별도 개선 시 예약, 비행, 도착, 정박이 모두 같은 건물 칸 안에서 표현 가능한 좌표를 쓰는지 먼저 확인할 필요가 있다.
4. **별도 신뢰성 위험 / P2**  파일 접근이 실패하면 기존 저장은 보존되더라도 새 진행을 잃을 수 있다. [교체 진단](Verification.md#파일-교체-오류와-확인창-검증)을 근거로 실패 지점과 예외 코드를 먼저 기록하고, 같은 대상의 저장 재시도 정책은 접근 오류와 사용자 동의 범위를 함께 검토한다.
5. 멀리 떨어진 대규모 공장의 전체 프레임 비용, 물리 입력, Player의 실제 저장 경합은 전용 데이터 루트와 설정 격리가 보장되는 환경에서 별도로 확인할 항목이다. 이번 작업에서는 커밋, 병합, 푸시, 게시, 워크스페이스 삭제를 하지 않았다.
