# 수정본 전체 범위와 교차 검수

[주요 결과](README.md) / [검증 기록](Evidence.md) / [기존 시스템 범위표](../Coverage.md)

## 고정 범위

- 작업 위치는 `<저장소 루트>`, 브랜치는 `Gentlet/planetminer-quality-audit`, 기준은 `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`다. 미커밋 수정본의 게임 코드 38개와 테스트 9개 전체를 기준 커밋과 비교했다. 합계 +2,727 / -221줄이며 테스트는 +1,723 / -0줄이다. 검수자는 파일을 바꾸지 않았고 대표가 새 검수 도구와 보고서만 별도로 만들었다.
- [수정본 지문 47개](../../TestResults/SessionARepairs/full03/input.txt)의 SHA-256은 `fca178d7abef557725993e7c30b873016b2e3e07a5cf18f3878166a87a3238d2`다. [입력 599개](../../TestResults/SessionARecheck/scope.txt)의 SHA-256은 `38f1a20f2b1a494d789282d2ab472d89aad2a204eab29d3cdee61b7b37019ca0`다. Assets/Scripts C# 417개, Assets/Editor C# 105개와 시험용 스타일 1개, Docs 27개, 지침/장면/패키지/설정 등 49개를 고정했다. 599개는 내용 일치 확인 범위다. 독립 재검수는 47개 변경분과 등록 경로, 직접 생산자와 소비자를 중심으로 진행했다.
- 추가로 확인한 입력 액션 `Assets/InputSystem_Actions.inputactions`의 Git 지문은 `ac2705d64254379bf40ca090fd615667f96c2a92`다. Unity Input System 패키지 `com.unity.inputsystem@2436e68c60c4`의 `InputSystem/Runtime/Controls/InputControlPath.cs`와 `InputSystem/Runtime/Devices/Mouse.cs`는 각각 `4e75a559bfd1206a9c44ec5ab69492c7683871a1`과 `7cbfd52515ea98122fa01c97ec316110de5ce2b5`다. 패키지 해석은 현재 설치본의 정적 근거다.
- 표의 식별값은 Git blob 앞 10자다. 줄은 수정본의 변경 위치이며 인접 구간을 묶었다. 삭제만 있는 구간은 남은 코드의 경계다. 번호는 [이번 보고서](README.md)의 우선순위 번호를 가리킨다. 각 행은 해당 판단과 검증의 연결을 보여 준다. 코드 커버리지 비율을 측정하지 않았다.

## 게임 코드 38개

|파일|Git 지문|변경량|위치|검수 결과와 남은 조건|
|---|---|---|---|---|
|[Assets/Scripts/Common/BuildingSettingsUtility.cs](../../Assets/Scripts/Common/BuildingSettingsUtility.cs#L161)|3e6179a274|+2 / -1|161–162|설정 제출자가 BuildingSettings 출처를 기록한다. 1번에서 0도 정상 명령으로 처리된다.|
|[Assets/Scripts/Common/DroneDemolitionStorageUtility.cs](../../Assets/Scripts/Common/DroneDemolitionStorageUtility.cs#L34)|dc3aa584c8|+119 / -0|34–152|자격, 예약량/슬롯/소유자 대조. claims01의 음수, 상한, 일반칸, 멤버, 중복을 거절했다.|
|[Assets/Scripts/Common/DroneDemolitionUtility.cs](../../Assets/Scripts/Common/DroneDemolitionUtility.cs#L337)|5f607e5cff|+2 / -1|337–338|철거 재계획의 정박 가능 판단에 현재 망을 전달한다. 3번의 출고 전 검사는 별개다.|
|[Assets/Scripts/Common/DroneFlightPlanningUtility.cs](../../Assets/Scripts/Common/DroneFlightPlanningUtility.cs#L318)|1ca211a44b|+1 / -1|318|충전량 인수의 double 전달. 에너지 비용과 비행 선택을 추적했다. 모든 실수 한계값을 열거하지 않았다.|
|[Assets/Scripts/Common/DroneStationAutomationUtility.cs](../../Assets/Scripts/Common/DroneStationAutomationUtility.cs#L262)|0b84382661|+3 / -3|262, 271–272|망별 수납처 탐색과 정박 자격. 4번의 최초 배정은 수행자 망만 탐색한다.|
|[Assets/Scripts/Common/DroneStationRelocationUtility.cs](../../Assets/Scripts/Common/DroneStationRelocationUtility.cs#L7)|2e494369a5|+20 / -1|7–17, 116–124|정거장 쿼리 공용화와 철거 출처 보존. 목적지/경유지 재검사는 3번이다.|
|[Assets/Scripts/Common/DroneTaskCreationUtility.cs](../../Assets/Scripts/Common/DroneTaskCreationUtility.cs#L28)|3717eddbcd|+3 / -3|28–40|최상위 철거/반출 생성 시 출처를 기록한다. 일반 화물로의 망 예외 확장은 확인되지 않았다.|
|[Assets/Scripts/Common/DroneTaskNetworkUtility.cs](../../Assets/Scripts/Common/DroneTaskNetworkUtility.cs#L31)|ec68f084eb|+22 / -3|31, 131–138, 220–234|작업 대상 접근 예외와 수납처 후보 합집합. 첫 배정과 재배정 차이는 4번이다.|
|[Assets/Scripts/Components/DroneLogistics/DroneStationComponents.cs](../../Assets/Scripts/Components/DroneLogistics/DroneStationComponents.cs#L17)|c6947e98ea|+2 / -0|17–18|충전 설비 없음은 현재 망의 결정값이다. 전력 부족과의 구분을 점검했다.|
|[Assets/Scripts/Components/DroneLogistics/DroneTaskComponents.cs](../../Assets/Scripts/Components/DroneLogistics/DroneTaskComponents.cs#L38)|bc8433696f|+6 / -3|38–41, 52, 85–86|철거 출처와 Count 범위를 저장 검증까지 추적했다. 삭제된 원본은 이관 명부와 함께 대조한다.|
|[Assets/Scripts/Components/Production/Crafting/CrafterRequests.cs](../../Assets/Scripts/Components/Production/Crafting/CrafterRequests.cs#L3)|bf1e3b5217|+13 / -2|3–29|사용자 직접 변경/붙여넣기/완공 요청 출처의 Writer와 Reader를 확인했다.|
|[Assets/Scripts/Input/BuildingToolbarView.Hud.cs](../../Assets/Scripts/Input/BuildingToolbarView.Hud.cs#L558)|8c8fc08bfa|+3 / -3|558–561|자원 선택도 마지막 누름을 읽는다. 고정 조작 안내를 만드는 다른 partial은 9번이다.|
|[Assets/Scripts/Input/GameSessionStartView.cs](../../Assets/Scripts/Input/GameSessionStartView.cs#L39)|285aaf24ab|+17 / -2|39, 275, 429–435, 515, 551–569|거부된 슬롯 식별값의 설정/해제와 새 파일 대조. 확인창 표시는 11번이다.|
|[Assets/Scripts/Input/WorldConstructionController.cs](../../Assets/Scripts/Input/WorldConstructionController.cs#L264)|3ba0a33528|+68 / -22|264–275, 295–327, 340–342, 353–362, 676–711|전이 순서, 취소, 확인 직전 재조회. 1/10번과 range01의 재확인 대조를 보라.|
|[Assets/Scripts/Input/WorldConstructionPointerFilter.cs](../../Assets/Scripts/Input/WorldConstructionPointerFilter.cs#L194)|e1c31ac6dc|+31 / -0|194–224|누른 순간의 보조 키와 차단 이력. 양 버튼 겹침 취소와 Shift 해제를 대조했다.|
|[Assets/Scripts/Input/WorldInputBindingUtility.cs](../../Assets/Scripts/Input/WorldInputBindingUtility.cs#L10)|6b3efcd15d|+7 / -0|10–16|물리 버튼 판단과 허용 경로의 차이는 2번이다. 표준 좌/우클릭은 억제된다.|
|[Assets/Scripts/Input/WorldInputController.cs](../../Assets/Scripts/Input/WorldInputController.cs#L28)|4da76425d5|+83 / -6|28–36, 147–149, 321–332, 424–478, 574–580, 607–616|설정 교체, 이벤트 수집, 카메라 이동 후 좌표 변환과 배열 정리. 1/2/9/10번의 생산자다.|
|[Assets/Scripts/Input/WorldInputFrame.cs](../../Assets/Scripts/Input/WorldInputFrame.cs#L15)|c2a7eca10c|+50 / -0|15–34, 46–57, 67–88|전이 목록과 마지막 PrimaryPress의 표현 차이. 10번에서 앞선 미소비 클릭을 잃는다.|
|[Assets/Scripts/Input/WorldInputSettingsView.cs](../../Assets/Scripts/Input/WorldInputSettingsView.cs#L614)|57699ff678|+13 / -2|614, 657–667, 740|설정 화면 캡처와 충돌 안내. 직접 생성 프로필과 기본 UI에서 생성한 경로를 구분했다.|
|[Assets/Scripts/Input/WorldInteractionController.cs](../../Assets/Scripts/Input/WorldInteractionController.cs#L46)|8bfdba9ae0|+8 / -4|46–63|선택 전달과 소비 표시. 10번의 입력 순서에 따라 선택 결과가 다르다.|
|[Assets/Scripts/Saving/GameConstructionSave.cs](../../Assets/Scripts/Saving/GameConstructionSave.cs#L4)|250be59878|+43 / -0|4, 56–97|완공 요청의 자격과 복원. 유체를 나중에 적용하는 시차는 8번이다.|
|[Assets/Scripts/Saving/GameDroneSaveSchema.cs](../../Assets/Scripts/Saving/GameDroneSaveSchema.cs#L157)|468d8da013|+17 / -1|157–176|작업 종류/반출 사유 조합과 바닥 회수의 열거형 상한. 구버전 출처 복구 범위를 대조했다.|
|[Assets/Scripts/Saving/GameDroneSaveValidation.cs](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L13)|7547aa8fb7|+130 / -4|13–16, 104–208, 327, 336–358|슬롯과 요청의 소유권, 성공/실패 결과 검사. 6번의 삭제 참조와 재고 모순을 수용한다.|
|[Assets/Scripts/Saving/GameFluidSave.cs](../../Assets/Scripts/Saving/GameFluidSave.cs#L68)|8ad4af4ba1|+57 / -9|68, 96–99, 127–177, 216, 277–291, 315–318, 355–360|유체 설비 수/중복/누락과 망 구성원 검사. 물리적 연결 성분 검사는 7번이다.|
|[Assets/Scripts/Saving/GameWorldBinaryLayout.cs](../../Assets/Scripts/Saving/GameWorldBinaryLayout.cs#L42)|be7fd1060c|+9 / -0|42–50|대상 ID와 콘텐츠 키 직렬화. 완공 전용 섹션의 읽기/쓰기 대칭성을 대조했다.|
|[Assets/Scripts/Saving/GameWorldBinarySnapshot.cs](../../Assets/Scripts/Saving/GameWorldBinarySnapshot.cs#L11)|b02539ea27|+45 / -10|11–17, 28–49, 59–62, 79–80, 92–103, 114–134|15/16/17 유지와 조건부 18 선택, 팩 여부/섹션 표식. 구 플레이어의 18 지원은 없다.|
|[Assets/Scripts/Saving/GameWorldCapture.cs](../../Assets/Scripts/Saving/GameWorldCapture.cs#L63)|d092019a67|+29 / -2|63, 348–374, 386–391|완료 틱의 미처리 자동 요청만 저장한다. 직접 설정과 연구 미처리 차단은 유지한다.|
|[Assets/Scripts/Saving/GameWorldRestore.cs](../../Assets/Scripts/Saving/GameWorldRestore.cs#L76)|bab517e7ac|+34 / -0|76–78, 97–127|드론 ECB 재생, 출처 복구, 완공 요청, 유체, 검증, 동기화 순서를 확인했다. 6–8번 참조.|
|[Assets/Scripts/Saving/GameWorldSnapshot.cs](../../Assets/Scripts/Saving/GameWorldSnapshot.cs#L13)|46e6ba465a|+7 / -0|13, 146–151|새 스냅샷 필드와 기본 목록의 독립성, 저장 ID 결합을 확인했다.|
|[Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs](../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs#L6)|2e1a701a2b|+30 / -13|6–8, 95–98, 167–178, 194, 204, 214, 225–247|완공 우선과 동일 설정 보존. 명시 해제는 유지해야 하며 1번은 복사 시점의 문제다.|
|[Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs](../../Assets/Scripts/Systems/Construction/StateApply/ConstructionLifecycleApplySystem.cs#L290)|e37a82d5f0|+2 / -1|290–291|EndBuilding 자동 요청 기록과 다음 Command 공개. 틱 사이 UI 판독은 1번이다.|
|[Assets/Scripts/Systems/Drones/Decision/DroneFlightDecisionSystem.cs](../../Assets/Scripts/Systems/Drones/Decision/DroneFlightDecisionSystem.cs#L183)|d7600ec51f|+2 / -2|183–192|충전 설비가 없는 정거장 후보 제외가 수납에도 영향을 준다. 5번 참조.|
|[Assets/Scripts/Systems/Drones/Decision/DroneStationAutomationDecisionSystem.cs](../../Assets/Scripts/Systems/Drones/Decision/DroneStationAutomationDecisionSystem.cs#L349)|645f9892bf|+24 / -16|349–350, 360–386|원격 귀환이 선행할 때 현위치 수납을 거른다. 5번의 완충 대조를 확인했다.|
|[Assets/Scripts/Systems/Drones/Decision/DroneStationNetworkDecisionSystem.cs](../../Assets/Scripts/Systems/Drones/Decision/DroneStationNetworkDecisionSystem.cs#L18)|796d578cdc|+7 / -1|18, 28–29, 43, 74, 134–135|충전 설비의 유무를 계산하는 망 Decision과 직접 소비자. 정전과 미설치의 결과가 다르다.|
|[Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L14)|30c55e5059|+39 / -21|14–23, 80–94, 120, 173–176, 240–244, 253–266, 291–295, 305–309|부분 충전 기체의 실제 경로 검사와 출고 분기. 3번은 혼합 이관의 일부에만 검사가 적용된다.|
|[Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L802)|57a143ab2f|+34 / -11|802, 811–812, 822–830, 843, 859–871, 924, 998, 1107–1108, 1158, 1199, 1210–1216, 1229|최초 배정, 적재 후 재배정, 공간 대기, 환급. 4번 및 정전 대조를 확인했다.|
|[Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs](../../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs#L20)|537a0e4990|+17 / -5|20, 34, 85, 181–194, 254, 430|경로 평가/기존 예약 복구와 멤버별 슬롯 처리. 3번은 실물이 이미 출고된 뒤의 보존이다.|
|[Assets/Scripts/Validation/WorldInvariantValidationSystem.cs](../../Assets/Scripts/Validation/WorldInvariantValidationSystem.cs#L486)|9c11d3da72|+5 / -68|486–490, 602–607, 632|개발 진단과 저장의 공용 슬롯 검사. 진단을 꺼도 필수 검사가 실행되며 6번 공백은 남는다.|

## 기존 시험 파일 9개

|파일|Git 지문|변경량|위치|검수 결과와 남은 조건|
|---|---|---|---|---|
|[Assets/Editor/Tests/ConstructionToolTests.cs](../../Assets/Editor/Tests/ConstructionToolTests.cs#L319)|4d23c92b4d|+41 / -0|319–359|범위 내 제외 벨트와 회수 전환. 교체/보호/유체 변화는 range01로 보강했다.|
|[Assets/Editor/Tests/ContentSaveCompatibilityTests.cs](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L3)|03f91b2c1c|+246 / -0|3–258|완공 예약, 유체 행, 전용칸 훼손과 정상 복원. 결과 상태/연결 성분은 6–8번의 별도 검사 대상이다.|
|[Assets/Editor/Tests/DroneStationDemolitionTests.cs](../../Assets/Editor/Tests/DroneStationDemolitionTests.cs#L114)|410125b551|+438 / -0|114–192, 759–1117|반출/환급/취소와 동시 재배정. 처음 집기 전의 망 차이는 4번이다.|
|[Assets/Editor/Tests/DroneStationRelocationReplanTests.cs](../../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs#L1)|710cc24aba|+513 / -0|1–216, 293–596|이관 명부, 결과 경계, 우회와 취소. 경유지 폐쇄/실패 결과 모순은 3/6번이다.|
|[Assets/Editor/Tests/ModSelectionTests.cs](../../Assets/Editor/Tests/ModSelectionTests.cs#L330)|4ca07081de|+44 / -0|330–373|불량 파일의 이어하기 차단과 교체. 덮어쓰기 확인 문구는 11번이다.|
|[Assets/Editor/Tests/PackBehaviorTests.cs](../../Assets/Editor/Tests/PackBehaviorTests.cs#L49)|1dd3d1d153|+128 / -0|49–142, 564–597|격리 팩 키와 충전 설비 유무. 사용자의 실제 모드는 로드하지 않았다.|
|[Assets/Editor/Tests/Phase5RecipeChangePipelineTests.cs](../../Assets/Editor/Tests/Phase5RecipeChangePipelineTests.cs#L138)|5fd6026e69|+67 / -0|138–204|실제 재료 선소비, 동일 ID 보존과 명령 순서. 1번은 그보다 앞선 복사 단계다.|
|[Assets/Editor/Tests/UndergroundTransportTests.cs](../../Assets/Editor/Tests/UndergroundTransportTests.cs#L446)|89c6534eeb|+35 / -0|446–480|비활성 지하 끝점과 잔량 1.25 보존. 구성원 교환은 별도 restore03에서 확인했다.|
|[Assets/Editor/Tests/WorldInputPipelineTests.cs](../../Assets/Editor/Tests/WorldInputPipelineTests.cs#L1326)|a908025313|+211 / -0|1326–1536|가상 장치와 클릭 순서/재지정. 일반 선택이 섞인 경우와 HUD/프로필 경로를 보강했다.|

## 기존 결함별 판정

|이전 번호|유지된 동작 / 새로 확인한 반례|별도 실행 묶음|
|---|---|---|
|A01|좌표, 누른 시점의 보조 키, 취소와 UI 차단은 기존 시험을 통과했다. 한 갱신에 선택과 붙여넣기를 섞은 순서와 완공 직후 판독이 남았다.|gesture01 / completion04 / 장면 3회|
|A02|같은 선택값의 설정은 선소비를 보존했다. 설정 원본을 0으로 복사하면 다른 명령으로 처리된다.|completion04 / 장면 3회|
|A03|표준 바인딩의 동시 철거는 차단됐다. 다른 경로 표기, HUD 문구와 일반 패널 위의 마우스 이동이 남았다.|binding01 / profileworld01 / toolbar01|
|A04|완공 명령의 저장과 우선순위는 정상 대조를 통과했다. 복사 판독과 유체 목록 간 모순은 별개다.|completion04 / 장면 3회|
|A05|실행 대상이 유지될 때 한 번, 같은 위치의 Entity 교체/보호 전환/유체 유무 변화는 다시 승인한 뒤에만 요청했다.|range01|
|A06|충전소가 유지되면 이관 완료. 출고 직전 단절과 현위치 비충전 수납에서 문제가 남았다.|relay01 / liverelay04 / home01 / network02|
|A07|수행자 망에 수납처가 있으면 완료. 최초 배정과 적재 후 재배정의 후보가 다르다.|network02 / retarget01|
|A08|[기존 시험](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L189)이 설비 행 누락/중복과 망/구성원 누락을 검출했다. 집합이 같은 잘못된 연결은 통과했다.|restore03|
|A09|직접 소유자와 슬롯 대조는 유효했다. 이미 죽은 기체의 실패 결과와 성공 재고 하한은 미검출이다.|claims01 / restore03|
|A10|거부한 파일 재시도 차단과 파일 교체 인식은 동작했다. 덮어쓰기 대상 안내는 거절 사유를 반영하지 않았다.|overwrite01|

## 단계, 소유권과 비용

[실행 순서](../../Docs/Architecture/Simulation.md)와 [데이터 계약](../../Docs/Architecture/EcsData.md), [기존 시스템 목록](../Coverage.md)을 출발점으로 변경 클래스의 그룹/쿼리/직접 호출자를 다시 확인했다. 등록 수 또는 그룹 순서를 바꾸는 변경은 없었다. 전체 실행의 113개 시스템 표기는 부하 시험이 보고한 집합이다.

- 월드 입력은 복제한 액션과 마우스 전이를 소유한다. UI 차단 이력을 읽고 카메라를 이동한 후 월드 좌표로 변환한다. [WorldInputController](../../Assets/Scripts/Input/WorldInputController.cs#L449)는 단일 전이의 빠른 경로를 두고 이력이 필요한 프레임에는 배열을 만든다. `finally`의 임시 목록 정리와 프레임 참조의 수명을 구분했다. 단일 전이도 최종 위치나 보조 키가 다르면 배열을 만들 수 있다. 이 할당만으로 누수를 판단할 수 없다. 참조가 외부로 전달된 배열을 무조건 재사용하면 이전 프레임이 바뀔 수 있다.
- 완공은 EndBuilding에 자동 요청을 낸다. 현재 제작기 설정과 미처리 요청은 같은 값이 아니다. [제작기 명령](../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs#L95)의 임시 순서 목록으로 자동 요청을 앞세우고 직접 명령이 뒤따른다. 같은 틱의 입력 보류/요청 소비는 EndCommand다. 정상 실행에서의 ECB와 별도의 즉시 재생 시험 경로를 구분했다. 다음 틱 판단 시점을 앞당겨 1번을 해결하면 생산/입고 순서까지 바뀔 수 있다.
- [정거장 망](../../Assets/Scripts/Systems/Drones/Decision/DroneStationNetworkDecisionSystem.cs#L33)은 초기화 Job 뒤 목록 작성과 망 결정을 연결한다. 작업 완료 핸들을 ECB 생산자로 등록하고 세 TempJob 목록의 해제 의존성을 결합한다. [이관 예약](../../Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs#L29)도 Job에 전달한 정거장 배열의 해제를 핸들 뒤로 연결한다. [이관 Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs#L36)과 [작업 Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L76)의 동기 완료는 직접 읽기 전의 경계다. 공개 시점이나 읽기 소유권을 그대로 둔 채 완료 호출만 제거하는 변경은 권하지 않는다. 새 Job 경합 또는 사용 후 해제를 확정할 증거는 얻지 못했다. 가능한 모든 스레드 순서를 검사한 것은 아니다.
- 수납의 실물/예약/기체 전환은 EndSimulation에서 게시되고, 이관 멤버가 결과를 읽어 다음 진행을 결정한다. 단순히 취소 시 멤버를 버리면 3번의 예약 소유자가 사라진다. [필수 검사](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L104)는 개발 진단과 슬롯 검사기를 공유한다. [수납 성공 확인](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L194)에서 [예약 배열](../../Assets/Scripts/Common/DroneStationRelocationUtility.cs#L85)을 다시 선형 탐색한다. 한 목적지에 미정산 성공 S개와 잔여 예약 R개가 몰리면 최대 S×R행을 읽을 수 있다. 저장/복원에서 목적지별 예약 키를 한 번 구성해 검사하는 안은 먼저 밀집 수납 사례의 실제 비용을 측정한 뒤 판단한다.
- 최초 반출과 적재 후 재배정의 수납처 필터가 달라 4번과 공간 표시가 어긋난다. 허용 망, 슬롯 자격, 경로 평가 상태를 하나의 판정으로 모으되 최초 배정과 이미 집은 화물의 책임 차이를 구분한다. 망 합집합을 한 번 수집해도 다수의 화물이 동시에 목적지를 잃으면 후보 창고와 기체 조합만큼 경로 검사가 늘 수 있다. 부하 100기 시험으로 그 최악 조건을 입증하지 않았다.
- [후보 복원](../../Assets/Scripts/Saving/GameWorldRestore.cs#L70)은 드론 ECB Playback 뒤 완공 요청을 확인하고 유체, 필수 드론 검사, 동기화, 모든 Job 완료를 거친다. 새 필드와 임시 인덱스를 분리한 구조는 유지됐다. 검증 분리가 실제로 문제를 숨기는 부분은 6–8번에서 구체화했다. 검사 코드의 길이나 함수 개수만으로 제거를 권하지 않는다. 새 미사용 코드나 불필요한 방어문으로 확정할 증거는 없었다.

## 독립 검수와 이견

- `C1`에서 설계를 모르는 UI 검수자, 저장/복원, 드론 Decision 담당이 따로 읽었다. `C2`는 Command/Execution, Apply/Commit, Synchronization/Component 검수로 생산자와 소비자의 경계를 다시 읽었다. `C3`에서 추가 테스트와 방어 조건, 경계, 코드 품질을 별도로 점검했다. `C4`는 입력 순서 및 망 예외에 반례를 시도했다. `C5`에서 외부 개발자 관점으로 재지정과 범위 승인을 다시 검토하고 반복 검증 절차를 검수했다. `C6`에서는 추가로 재현한 프로필/툴바 증거에 반론을 요청했다. `C7`에서는 문서 계약, 외부 개발자, 저장/복원 세 검수자가 주장과 실제 실행 근거를 반박했다. 철거 집결 인원과 반출 배정을 구별하고, 잘못된 수납 결과에서 예약이 다시 생기는 틱을 추가 측정했다. Unity 실행과 최종 판정은 대표가 맡았다.
- 처음에는 입력 처리가 정상이라는 의견도 있었다. 완공 복사는 실제 장면에서 공급한 철광석이 사라지고 한 틱 지연 대조에서 보존돼 1번을 채택했다. 같은 갱신의 혼합 선택은 이전 버전도 보장하지 않아 신규 회귀라는 해석을 제외했다. 2번은 실제 제거까지 확인했지만 일반 설정 캡처가 만들지 않는 경로다. 3번은 취소가 예약을 새로 만든다는 해석을 배제했다. 4번의 최초 반출은 여러 망에 걸친 접근 범위를 별도 판단할 필요가 있다. 거부된 파일의 덮어쓰기는 취소 후 파일 바이트가 같아 무단 저장으로 분류하지 않았다.
- UI 독립 검수와 반론에는 GPT-6 Luna / high, 가독성 대체 검수에는 GPT-6.1 Terra / high, 반복 절차에는 GPT-6.2 Sol / medium을 지정했다. 현재 폴더에 `.codex/agents`와 `.claude/agents`의 역할 파일이 없었고 Serena 도구도 제공되지 않았다. [검수 절차](../../Docs/Development/CodeReviewWorkflow.md)의 역할별 질문을 나눈 독립 에이전트가 `rg`와 원문으로 대조했다. 전용 TOML/Claude 프로필을 그대로 실행하는 절차는 미완료다. 검수자의 무지적 결론을 무결성 보증으로 사용하지 않았다.

## 보존한 문서와 수정본의 차이

- [저장 형식 8, 14, 16–17, 27행](../../Docs/Systems/SaveLoad.md#L8)과 [팁 117행](../../Docs/LocalMods.md#L117)은 기본 15, 팩 16/17을 설명한다. 미처리 완공 요청 또는 정거장 철거 출처가 있으면 형식 18을 쓴다. [실제 선택과 헤더](../../Assets/Scripts/Saving/GameWorldBinarySnapshot.cs#L28) 및 [종전 수정 설명](../Fixes.md)을 함께 참고한다. 구 실행 파일은 형식 18을 열 수 없다.
- [저장 검증 설명 45행](../../Docs/Systems/SaveLoad.md#L45)의 기존 사례만 읽으면 파일 전체의 검증 범위를 과소평가할 수 있다. [추가된 완공 시험](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L103)은 [후보 활성화](../../Assets/Editor/Tests/TestSupport/BakedV2WorldTestUtility.cs#L77)와 복원 후 첫 명령, 다음 틱의 보류 해제까지 확인한다. 메뉴 흐름은 별도의 장면 시험이다.
- [철거 19행](../../Docs/Drones/Demolition.md#L19)의 망 예외 설명은 실제로 확장된 철거 자식 및 적재 화물 재배정 조건과 최초 배정의 차이를 다루지 않는다. [월드 입력 15, 21–25행](../../Docs/UI/WorldInput.md#L15)도 재지정이 고정 클릭에 우선하는 규칙과 전이별 소비 범위를 빠뜨린다. 9번의 실제 안내는 문서 갱신만으로 해결되지 않는다.
- 기존 문서를 고치지 않았다. 사용자 결정이 필요한 항목은 [주요 결과](README.md)에서 분리했다.
