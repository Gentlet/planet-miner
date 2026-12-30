# 재현된 문제와 경계 조건

[요약](README.md) / [검증 기록](Verification.md) / [구조와 위험](Coverage.md) / [시스템 원장](Systems.md)

P1은 정상 조작으로 의도하지 않은 철거를 요청하거나 이미 지불한 자원을 잃는 경우다. P2는 특정 설정/조합에서 진행을 막거나 반복 시도, 잘못된 상태 복원 위험이 있는 경우다. P3는 회복이 쉽고 주로 안내에 영향을 주는 경우다. 심각도는 노출 가능성을 포함한 검수 판단이다. 재현에 필요한 합성 상태와 정책 판단을 별도로 표시했다. 모든 코드 경로는 별도 표기가 없으면 `Assets/Scripts/` 아래이며 테스트 이름 앞의 실행명은 `TestResults/SessionA/<실행명>.xml`이다. 테스트의 실패는 해당 단언이 깨졌다는 뜻이다.

## A01 / P1 / 복사 입력이 철거로 바뀌고 놓은 뒤 이동한 칸까지 철거 요청에 포함됨

- **영향**  Shift를 일찍 놓거나 버튼을 놓자마자 포인터를 옮기면 복사할 건물 또는 범위 밖 건물에 철거 요청을 보낼 수 있다. 일반 우클릭은 별도 범위 확인창을 거치지 않는다.
- **재현 1**  `edge1 / SecondaryPressKeepsItsOriginalPurpose`. 편집 가능한 창고 위에서 Shift를 누른 상태로 우클릭 Press와 Shift Up을 같은 InputSystem.Update에 공급하고 다음 갱신에서 우클릭을 놓았다. release 분기에서 Press와 Shift Up을 처리한 직후 modifier는 false, 창고를 대상으로 한 BuildingDemolition 1건이었다. held에서는 설정 복사 표시와 요청 0건, plain에서는 1건이었다.
- **재현 2**  `release1 / ReleasePositionEndsDemolition`. 서로 다른 두 칸에 창고를 두고 첫 칸에서 우클릭을 눌렀다. 그 자리에서 놓고 두 번째 칸으로 이동했다. 두 이벤트 사이에 갱신을 넣으면 첫 칸만 1건, 같이 처리하면 2건이었다. 요청 종류, 첫 건물 포함과 수량을 검사했다. 두 경우 모두 실제 InputAction과 가상 장치로 프레임 처리까지 실행했다. 물리 장치의 발생 빈도, 후속 작업 승인/해체는 미확인이다.
- **원인**  `Input/WorldInputController.cs:371-414,459-535`는 이벤트 차단 정보와 프레임 버튼 전이를 조합하지만 `WorldConstructionInput.cs:85-86`은 최종 modifier, `WorldInputFrame.cs:18-25`는 한 시점의 좌표를 제공한다. `Input/WorldConstructionController.cs:294-310,328,405-418,574-580`에서 복사 분기를 지나 일반 제스처로 분류하거나 끝점을 바꾼다. `Input/BuildingToolWorld.cs:430-463`이 요청을 만든다. `Docs/UI/WorldInput.md:21-23`의 놓은 시점과 Shift 복사 의미가 유실된다.
- **권장**  Press마다 modifier/포인터/차단 여부를 보관하고 Release 이벤트의 끝점을 당시 카메라 변환에 맞춰 사용한다. Release 뒤 새 Press, UI 진입/포커스 상실, 같은 갱신의 다중 클릭을 순서대로 검증한다. 취소된 제스처를 일반 철거로 재해석하지 않는다.

## A02 / P1 / 같은 레시피 붙여넣기로 선소비한 제작 주기 소실

- **조건과 결과**  `edge1 / PaidBatchSurvivesUnchangedSettings`. 제작기에 레시피 13000001과 철광석 1개를 주고 전력과 해금을 준비했다. 실제 Preparation/Decision/Execution과 Apply를 구동한 뒤 입력 0, 활성 주기, 진행도 약 0.1을 확인했다. 같은 건물에서 TryCapture한 설정을 Submit하고 제작 Command와 EndCommand를 실행하자 선택 ID는 같지만 주기가 중단되고 진행도 0, 재고 0, 생산품 슬롯 0이었다. 붙여넣지 않은 대조군은 유지됐다. 복사/전송 API에서 시작한 시험이다.
- **원인**  `Systems/Buildings/Execution/CrafterExecutionSystem.cs:140-163`에서 재료를 먼저 소비한다. `Input/WorldConstructionController.cs:771-820` → `Input/BuildingToolWorld.cs:287-291` / `Common/BuildingSettingsUtility.cs:145-163` 경로는 같은 ID도 제출한다. `Systems/Command/CrafterRecipeCommandSystem.cs:167-215`는 유체 비우기와 달리 진행 초기화에 ID 변경 조건을 걸지 않는다. 이미 사용한 양은 남은 입력을 옮기는 처리로 회수되지 않는다.
- **반론과 결정**  `Assets/Editor/Tests/Phase5RecipeChangePipelineTests.cs:138-165`는 같은 ID 직접 재적용의 입고 보류를 요구한다. `Input/BuildingInfoSettingsView.cs:561-568`의 동일값 차단, `Docs/Systems/Production.md:25`의 실제 변경 설명, 설정만 복사한다는 UI 계약을 고려해 붙여넣기에서 발생하는 손실을 결함으로 판정했다. 모든 동일 ID 명령을 무시하면 기존 계약이 바뀐다.
- **권장**  붙여넣기 의도를 구분하고 Command에서 앞선 명령 적용 후 같은 값이면 성공으로 정산하되 주기/슬롯을 유지한다. 직접 재설정이 필요한지, 재료 폐기 경고를 둘지 결정한다. 연속 상이한 설정, 진행 중 유체, 철거 경합도 검증한다.

## A03 / P2 / 이동 키 재지정과 고정 우클릭이 함께 실행됨

- **재현과 영향**  `edge1 / SecondaryPressKeepsItsOriginalPurpose("rebind")`. Player/Move의 D를 `<Mouse>/rightButton`으로 TryApplySettings에 적용하면 성공한다. 창고 위에서 누르고 0.25초 진행 후 놓으면 카메라 X가 2 이동하고 철거 요청도 1건 나온다. 사용자 설정 파일에 저장하지 않았다. 화면에서 직접 바인딩을 완료하는 과정은 정적 추적했다.
- **원인**  `Input/WorldInputSettingsView.cs:617-643,777-783`의 캡처와 `Input/WorldInputBindingUtility.cs:10-18,71-77`의 편집 가능한 동작 중심 충돌 검사에서 고정 월드 버튼이 보호되지 않는다. A01의 정상 우클릭 경로가 병행된다. `Docs/UI/WorldInput.md:15`는 마우스 재지정을 허용하고 반대 이동 키 중복을 다룬다. 고정 버튼과 충돌 금지는 명시되어 있지 않아 안전성 개선으로 분류했다.
- **권장**  고정 버튼을 공용 충돌 검사에 넣고 적용/불러오기 모두 같은 규칙을 사용한다. 의도적인 중복을 허용할 경우 위험 동작 우선순위를 명시하고 기존 설정 복구 경로를 둔다.

## A04 / P2 / 예정 레시피를 가진 건물이 완공되는 틱의 저장 거부

- **재현과 영향**  `edge1 / CaptureOnCopiedCrafterCompletion`. 베이크된 World에서 예정 레시피를 가진 공사 현장을 준비하고 자재 납품 수량을 직접 충족시켰다. 완공 틱 전 TickCompleted에 캡처를 걸면 선택 ID 0에서 “설정 변경이 적용된 뒤 저장할 수 있습니다.” 예외가 난다. 다음 틱 ID 13000001에서 캡처 성공. 실제 마지막 배달이나 메뉴를 통한 디스크 실패를 유도하지 않았다. 메뉴 소스상 저장 후 복귀가 중단되고 기존 슬롯은 유지된다. 완공 뒤에 처음 저장을 요청하면 다음 Command를 통과할 수 있다.
- **원인**  `Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs:286-291`이 자동 설정 요청을 EndBuilding에서 공개한다. `Phases/GameSimulationGroup.cs:67-68`의 완료 콜백은 다음 Command 전에 실행되고 `Saving/GameWorldCapture.cs:347-363`이 보류 요청을 거부한다. `Input/GameSessionStartView.cs:840-887,958-966`의 저장/실패 처리와 만난다. 유실 방지용 거부 자체는 합리적이다. StopCapture가 다시 일시정지하고 사용자가 저장을 다시 요청하면 다음 완료 틱을 진행하는 경로가 있다.
- **권장**  자동 예약 설정을 별도로 보존하거나 재시도 가능 상태와 이유를 표시한다. 보류 검사를 제거하거나 일시정지 중 묵시적으로 틱을 더 돌리면 설정 소실 또는 시간 진행이 생긴다. 연속 완공, 저장 후 종료와 취소를 함께 시험한다.

## A05 / P2 / 제외된 벨트 물품의 이동으로 범위 확인 반복

- **재현과 영향**  `flow2/flow2 / MovingBeltContentsKeepTheSameRemovalRisk`. (50,50)과 (51,50)에 우향 벨트, 진행도 0.1/0.95/0.5의 물품 세 개를 놓고 범위 확인 대기 중 0.05초 틱을 실행했다. 제외 물품 하나가 다음 셀로 이동했고 양쪽 벨트와 재고 위험 플래그는 같았다. 첫 확인에서 요청 0건, 즉시 재확인하면 2건이었다. 물류가 계속 움직이면 반복될 수 있다. 영구 교착은 입증되지 않았다.
- **원인**  `Input/BuildingToolWorld.cs:570-603,685-687`이 제외 대상도 좌표와 함께 담는다. `Input/WorldConstructionController.cs:647-675`가 전체 목록의 좌표까지 비교해 `Input/BuildingToolbarView.Hud.cs:219-245`의 확인 흐름으로 돌린다. `Docs/UI/WorldInput.md:21`의 구성 변경 범위가 모호하다.
- **권장**  요청할 엔티티/작업과 실제 위험의 비교를 제외 안내 갱신과 분리한다. 재고 유무 전환, 유체, 지하 쌍, 같은 칸의 새 엔티티, 회수 가능 전환은 계속 재확인한다.

## A06 / P2 / 허용된 정거장 조합에서 이관 예약이 풀리지 않음

- **콘텐츠 검증**  `probe3/probe3 / PackStationsAllowIndependentFeatures`. automation 예제에서 만든 격리 팩으로 전용 슬롯과 충전은 있으나 일반 보관이 없는 정거장, 일반 보관과 전용 슬롯은 있으나 충전이 없는 정거장을 둘 다 로드/생성했다. 컴포넌트 구성과 불변식 검사를 통과했다. `Config/PackBuildings.cs:178-195`, `Config/BuildingConfigLoader.cs:648-676`, `Common/BuildingLifecycleUtility.cs:304-337`.
- **상태 전이 검증**  별도의 `probe3/probe3 / SessionARelocationDestination`은 기존 철거 fixture에서 거리 10의 두 정거장과 원본 수납 드론 1개를 구성해 목적지 기능을 하나씩 제거했다. 전력/망을 제공한 합성 환경에서 최대 90회, 회당 10초를 입력했다. A06과 A07 모두 충전 준비 시간 제한과 가속 fixture 설정이 있어 실제 경과 시간으로 환산할 수 없다. 망 반경은 ±2로 주입하며 기본 건물 간 거리 10이나 20은 본래 망이 겹칠 수 있다. 양쪽 기능이 있으면 수납 1, 예약 0으로 정산됐다. 두 단계 시험이므로 동일 팩으로 장시간 플레이한 증거는 없다.
- **A06a**  일반 보관이 없으면 WaitingForActivation, 미출발, 예약 1, 정박 0이었다. `Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs:375-405,446-471`의 전용 슬롯 기준과 `Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs:113-123,217-219`에서 사용하는 `Common/DroneSchedulingUtility.cs:107-121`의 일반 보관 요구가 다르다.
- **A06b**  충전이 없으면 출발 후 Charging, 예약 1, 정박 1이었다. 같은 Decision 238-249,262-284는 완충을 기다리지만 `Systems/Drones/Preparation/DroneChargingPreparationSystem.cs:41-42`와 `Execution/DroneChargingExecutionSystem.cs:42-43`의 버퍼가 없다. `Common/DroneFlightPlanningUtility.cs:139-145`의 정박 후 충전 가정도 점검 대상이다.
- **영향과 권장**  슬롯 점유와 철거 대기가 계속될 수 있다. 전용 수납/일반 보관/충전 자격을 분리해 계획에서 실제 정산 가능한 목적지만 선택하고 예약 후 기능 상실 시 재계획/반환한다. `Assets/Editor/Tests/DroneStationDemolitionTests.cs:792-805`의 기본 정거장은 두 기능을 갖춰 이 경계를 가린다. 팩 제약을 강화할지, 무충전 수납을 허용할지 결정한다. Decision이 재계획을 제안해도 같은 목적지가 다시 선정될 수 있다. 같은 망/거리 우선(Reservation 408-414)이라 주 시설이 있어도 가까운 모드 건물이 선점할 수 있다. 미출발 상태의 취소는 예약 반환 경로가 있다. 이미 출고해 정박한 A06b는 취소 후에도 정산 대상이고 정박이 유지되면 완충을 기다린다(Decision 201-215,238-249, RelocationApply 30-50). 이 복구 차이는 정적 판단이다. 중간 경유지와 일반 자동 비행까지 같은 증상이 난다는 주장은 미검증이다.

## A07 / P2 정책 확인 / 다른 망으로 드론을 옮긴 뒤 잔여 화물 회수 정체

- **재현과 영향**  `edge1 / SessionACrossNetwork`. 위치 0과 20에 분리된 망을 설정하고 타 망의 작업자와 21의 빈 저장소를 준비했다. 원본 재고가 비면 철거가 끝났다. 철 1개가 있으면 150회 × 10초 후 목적지에 드론 1개가 수납됐지만 원본과 철 1개가 남았다. 실제 망 재구축이나 플레이 시간과 동일하다고 가정하지 않는다.
- **원인**  `Systems/Drones/Decision/DroneTaskDecisionSystem.cs:338-376,485-489,1060-1103,1119-1129,1202-1206`, `Common/DroneTaskNetworkUtility.cs:132-161`, `Common/DroneStationRelocationUtility.cs:103-105`에서 마무리 철거의 망 예외와 하위 StorageExport/DemolitionRecovery의 자격이 갈린다. 실측 화물은 일반 철 재고이며 DemolitionRecovery는 코드 추적 범위다. 실제 망 연결 복구나 ExecutionConfirmed 공개 전 상위 철거 취소는 대안이 될 수 있다. `Docs/Drones/Demolition.md:18-19`는 일반 망 필터 유지와 마무리 예외를 함께 설명한다.
- **권장**  동일 망의 회수 수단이 선행 조건이면 이관 전에 차단 사유/복구 방법을 표시한다. 망 간 회수가 의도라면 해당 철거에 귀속된 자식 작업에만 제한한다. 회수 재배정, 취소 시 예약과 환급 중복을 확인한다. 현 규칙 위반으로 확정하지 않았다.

## A08 / P2 / 유체 섹션 내부 기록이 빠진 유효 형식의 저장을 빈 망으로 복원

- **재현과 영향**  `probe3/probe3 / SessionARejectMissingFluidRecord`. 배관 11000012에 유체 16000001을 1.25만큼 넣고 캡처한 후 스냅샷의 Fluids를 null로 만들어 정상 Writer로 재인코딩했다. 격리 슬롯 읽기와 후보 활성화가 성공하고 양은 0이었다. 정상 기록 대조군은 3회 복원 뒤에도 1.25였다. 무작위 파일 손상, 바이너리 섹션 절단, 정상 Writer가 자발적으로 데이터를 누락하는 상황은 재현하지 않았다.
- **원인**  `Saving/GameWorldBinarySnapshot.cs:46,60-66,90,168-181`, `Saving/GameWorldRestore.cs:61,88`과 `Saving/GameFluidSave.cs:58-62,76-134,162-208,240-278`에서 기록 자체가 없을 때 구성원과 양의 대조를 건너뛰고 구조에서 빈 망을 만들 수 있다. 체크섬은 인코딩 전 의미 누락을 잡지 못한다.
- **권장**  기록이 필요한 유체 설비가 있는지 캡처/후보 단계에서 교차 검사한다. `Docs/Systems/SaveLoad.md:34`의 잔량 보존 범위, 적법한 빈 World, 지원 스키마 15/16/17과 빈 망, 외부 영구 키의 호환 정책을 먼저 확인한다. 정상 플레이 손실률로 해석하지 않는다.

## A09 / P2 / 잘못된 이관 슬롯 예약 거부가 진단 시스템 활성 여부에 의존

- **재현과 영향**  `probe3/probe3 / InvalidStationClaimCannotDependOnDebugValidator`. 주 시설에 작업 참조가 비고 SlotIndex가 int.MaxValue인 예약 한 건을 주입했다. 캡처/격리 슬롯 쓰기/읽기 성공. 동일 데이터를 새 후보 두 개에 넣자 진단 활성 시 InvalidDataException과 위반 기록, 비활성 시 RestoreSnapshot 통과였다. 잘못된 점유/참조가 살아남을 가능성이 있다. 두 번째 후보의 실제 활성화, 이후 재정산과 배포 Player 증상은 미확인이다.
- **원인**  `Saving/GameDroneBinaryLayout.cs:314-321`이 필드를 보존하지만 `Saving/GameDroneSaveValidation.cs:9-15,102-140`의 검사만으로는 부족하다. `Validation/WorldInvariantValidationSystem.cs:81-90,599-629,665-693`은 Debug.isDebugBuild에 의존한다. `Saving/GameLoadWorldPreparation.cs:124-134`는 위반 수를 사용한다. `Docs/Systems/SaveLoad.md:39-40`의 예약/멤버 연결 검사 보장이 빌드에 따라 달라질 수 있다.
- **권장**  슬롯 범위/수량/멤버와 작업의 역참조/누계 검사를 후보 활성화 전 필수 경로로 옮긴다. 진단과 판정 함수를 공유하고 정상 임시 정박 -1과 삭제 참조 표현을 구분한다.

## A10 / P3 / 의미 검증에 실패한 슬롯의 이어하기가 계속 활성

- **재현과 영향**  `edge1 / SemanticFailureInvalidatesContinue`. PlacementTick을 0으로 한 재인코딩 슬롯이 읽기와 팩 검사를 통과한다. 기존 메뉴 fixture에서 이어하기를 실행하면 “저장 파일의 순번이 유효하지 않습니다.”로 거부하지만 버튼이 계속 활성 상태다. 기존 World와 슬롯 식별은 유지됐다. 같은 파일을 반복 로드할 수 있고 데이터 덮어쓰기는 관측되지 않았다.
- **원인**  `Saving/GameWorldRestore.cs:36-40`의 의미 오류가 `Input/GameSessionStartView.cs:470-480,541-557,644-669,1173-1175,1312`에서 팩 불일치와 구분된다. 545-557의 주석대로 개별 World 오류는 슬롯 제한을 갱신하지 않는다. 사용성 개선 제안이다.
- **권장**  결정적인 내용 오류와 일시적 초기화 실패를 구분한다. 전자는 해당 슬롯 식별값에만 제한하고 새 파일/다시 조회 시 복구한다. 재시도를 의도한다면 버튼과 안내에 명시한다. 덮어쓰기 가능 여부와 분리한다.
