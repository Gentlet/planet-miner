# 월드 건설 입력과 미리보기

## 범위와 조작

`WorldInputController`가 카메라/UI 차단 뒤 발행한 `WorldInputFrame`을 `WorldConstructionController`가 소비한다. 컨트롤러는 선택 모드/제스처/복사 스냅샷만 소유한다. 배치/현장 취소/철거/회수와 설정 변경의 실물/점유/승인/접수 순서는 기존 ECS 소유자가 유지한다. 메인 V2 장면의 Main Camera에 입력/건설 컨트롤러와 `BuildingToolbarView`, `BuildingToolPreview`를 연결한다.

- 선택 바는 BuildingConfig 버퍼 순서로 해금된 건물을 표시한다. 클릭과 슬롯 키는 행의 BuildingId를 전달한다. MainFacility/ConstructionSite/None은 제외한다. 표시 순서의 첫 열 개에 논리 슬롯1~9/0을 연결하며 클릭과 키는 같은 선택 함수를 사용한다. 같은 건물 재선택은 해제다. 목록은 입력 프레임의 키 매핑 전에 갱신하고 키 override 변경은 표시 라벨에도 반영한다.
- 좌클릭/드래그는 회전 footprint 간격의 가로 또는 세로 한 줄이다. 큰 변위 축을 선택하고 동률이면 X축을 선택한다. 누름 시작부터 해제까지 미리보기만 바꾸고, 유효한 해제 한 번에 전체 후보를 StrictAllOrNothing 요청 하나로 접수한다. 취소된 제스처는 접수하지 않는다. 같은 입력 갱신의 Released/Pressed/Held 조합은 이전 드래그를 먼저 해제 접수한 뒤 마지막 Held를 새 드래그로 유지한다. 한 갱신 안의 빠른 Press/Release도 한 번 접수한다. 기존 Partial API는 다른 호출자를 위해 유지한다.
- R은 벨트와 회전 가능한 유체 설비의 방향을 시계 방향으로 90도 돌린다. 다른 건물은 기본 방향(Up)으로 배치한다. 복사 묶음은 상대 위치와 회전 가능한 건물 방향을 돌린다. 일반 파이프 배치가 서로 다른 유체망을 만나면 같은 키로 자동과 유체 종류를 순환해 해당 배치 구간의 첫 연결 유체를 선택한다. 첫 연결 유체 선택은 한 번의 배치 시도에 적용되며 접수, 거부, 취소로 시도가 끝나면 초기화한다. 툴바는 회전 또는 유체 선택이 가능한 동안 해당 키의 동작을 표시한다. Ctrl+C 뒤 inclusive 사각형을 드래그해 완공 건물과 활성/비취소 공사 현장을 복사한다. 회전 footprint의 일부라도 사각형과 겹치면 전체 건물을 선택한다. 선택 사각형의 좌하단 셀을 로컬 pivot으로 사용하므로 offset은 음수일 수 있다. 새 누름 셀이 world anchor다. 복사 묶음은 누른 뒤 다른 셀에서 해제해도 이 anchor를 유지한다. 회전 제한 건물의 방향을 고정한 채 묶음 위치를 돌리면 후보끼리 겹칠 수 있으며 기존 충돌 검증에서 거부한다. 현재 제품의 건물 footprint는 모두 정사각형이다.
- 복사본은 BuildingId / 기본 footprint / 회전 지원과 배치 방향 / 상대 위치 / 선택 설정을 담는다. 선택 범위의 점유 판정에는 원본 방향을 사용한다. 공사 중이거나 아직 첫 연결을 기다리는 파이프의 유체 선택은 새 배치에 전달한다. 공사 자재/진행/소유품/전력/드론/건물 Entity를 옮기지 않는다. 철거 중/정거장 철거 준비 중/Disabled/Prefab/MainFacility는 제외한다.
- Shift+우클릭은 설정만 복사하고 Shift+좌클릭은 같은 종류의 완공 건물에 붙여넣는다. 활성 현장은 설정 복사 원본/새 배치 스냅샷으로 사용할 수 있지만 현장 자체의 설정을 수정하는 요청은 추가하지 않는다. Crafter의 선택 레시피와 일반 Storage의 필터만 지원한다. 특수 제작/연구/발전 필터는 포함하지 않는다. 빈 제작 레시피도 명시적인 선택 해제로 복사한다.
- 일반 우클릭은 활성 모드를 먼저 해제한다. 모드가 없으면 우클릭 드래그로 배치와 같은 축 선택을 적용한 가로 또는 세로 한 줄을 미리 본다. 버튼을 뗄 때 줄이 회전 footprint에 닿는 건물을 한 번씩 접수한다. 공사 현장에는 CancelConstructionRequest, 완공 건물에는 기존 드론 철거 생성 요청을 보낸다. 드래그 없는 우클릭은 한 칸을 대상으로 한다. 모드 해제에 사용했거나 취소된 누름을 유지해도 새 철거 제스처로 이어지지 않는다.
- Delete 뒤 사각형 범위 드래그는 겹치는 건물을 한 번씩 취소/철거 요청하고 기존 단발 SubmitRecoveryRange로 일반 바닥 실물을 회수 요청한다. 실제 벨트 위 아이템은 회수 대상에서 제외한다. 주 시설은 두 철거 조작에서 모두 제외한다. 드론 확인/정거장 재배치/현장 취소의 기존 공개 경계를 유지한다. 건설 입력이 만든 드론 요청에 WorldUiRequestOwner를 부착한다. WorldUiRequestResultConsumptionSystem은 Simulation 뒤 Presentation에서 공개된 자기 결과만 기존 TryConsumeResult로 소비한다. UI 비활성/기본 World 교체에도 소유 표식은 해당 World에 남으며 미공개 요청이나 다른 외부 결과는 삭제하지 않는다.
- Esc는 도구를 해제한다. UI/화면 밖 이탈/포커스 상실/설정 교체의 Cancelled는 진행 중 드래그를 버린다. World 교체/컨트롤러 비활성화에는 선택/복사본도 정리한다. 컨트롤러만 비활성화해 선택 바가 남아 있어도 선택/범위 모드 진입과 이미 발행 중인 입력 콜백은 거부한다. 비활성 정리를 위한 CancelTool은 계속 허용한다. 후보 수 상한은 Inspector의 Maximum Candidates 기본1024이며 초과 요청은 잘라 접수하지 않는다.

기본 건설 키는 Input Actions의 Construction 맵에 정의한다. Rotate/RangeDemolish/Cancel/SettingsModifier/Copy/SelectSlot1~10은 기존 GetRebindableBindings/TryApplySettings에 포함한다. UI 라벨도 유효 바인딩에서 읽는다. Mouse 버튼으로 재바인딩한 동작/조합은 실제 Mouse 기여분에 일반 UI/화면 밖/제스처 취소 차단을 적용한다. 상태를 공유하는 합성 <Mouse>/press는 leftButton과 같은 물리 버튼 이력으로 판정한다. UI에서 시작한 누름의 이력은 UI가 닫히거나 포인터가 이동해도 해당 프레임에 유지하고, 일반 UI 위의 순수 Keyboard 조합은 허용한다. 눌림 edge는 수행 시점의 기여분을 사용하지만 Held SettingsModifier는 현재 유효한 대체 버튼을 읽는다. Mouse를 유지한 채 Keyboard Shift를 겹쳐도 설정 복사가 철거로 바뀌지 않는다. Mouse 이벤트 없이 UI가 현재 포인터를 덮는 경우에도 매 입력 프레임의 Held 상태를 차단 이력에 반영하며, UI가 사라져도 해제 전에는 재개하지 않는다. 수행 콜백의 장치 기여분과 포인터 이벤트 차단 이력은 WorldInputController 소유 WorldConstructionPointerFilter가 관찰하며 Action 교체/비활성화 때 연결과 참조를 정리한다. 하드코딩된 Keyboard 조회나 별도 입력 소유자를 추가하지 않는다. 설정 화면/파일 저장은 후속 범위다.

## 승인/설정의 소유권과 공개

전력 오버레이는 메인 카메라의 `WorldPowerOverlayView`가 소유한다. 건설 도구가 활성 상태면 현재 배치 후보를 표시하고, 도구가 해제되면 선택된 완공 전력 건물을 표시한다. 전신주의 공급 범위는 반투명 사각형이며 다른 전신주와의 연결 범위는 별도 점선 윤곽이다. 배치 후보 연결은 점선, 선택 건물의 공개 연결은 실선으로 표시한다. 발전기와 소비 건물 후보는 기존 전신주의 공급 범위와 회전한 footprint의 교차 칸을 표시한다.

배치 예상은 `PowerRangeUtility`의 공급 교차/거리와 전신주 OR 연결 판정을 사용한다. 거리가 같으면 기존 `PlacementStamp.Compare`를 적용한다. 예정 건물의 전력 상태는 현재 완공 전신주 기준이다. 선택 상태의 실제 망과 전신주는 `PowerGridConnection`을 읽는다. 전신주를 선택하면 기존 전신주 간 선과 발전시설의 공개 담당 전신주가 선택과 일치할 때 해당 발전시설의 연결선을 표시한다. 전신주 역할이 있는 주 시설은 기존 연결선을 사용한다. 전신주와 공개 상태는 비배율 0.2초 주기 및 선택 전환에서 읽으며, 배치 위치 변경은 최근 읽기 사본으로 즉시 반영한다. 툴바 상태 줄은 배치 시 예상 연결을, 선택 시 발전기와 소비 건물의 실제 연결 여부 또는 전신주의 공급/연결 범위를 표시한다. 건물 정보창에서 개별 배정 에너지/공급률과 [선택 전신주의 전력망 현황](PowerGrid.md#전력망-현황-표시)을 확인한다.

드론 오버레이는 메인 카메라의 `WorldDroneCoverageView`가 기존 배치 후보를 읽어 표시한다. 전력 오버레이와 월드 메시 그리기를 공유하며, 드론의 공개 활동 영역은 청록색, 새 정거장의 예상 영역은 24%의 주황색 채움과 굵은 주황색 점선으로 표시한다. `DroneStationRangeUtility`로 계산한 새 정거장 영역이 기존 정거장 영역과 한 셀이라도 겹치면 기존 드론망과의 연결을 예상한다. 일반 건물은 회전 footprint와 공개 영역이 겹치는 칸을 강조하며, 묶음에서 유효한 후보의 범위 포함 건수를 툴바에 표시한다. 배치 도구 해제 시 드론 표시를 정리한다.

드론 표시는 비배율 0.2초 주기로 `DroneStationSpatialIndex`의 Writer 완료 후 정거장별 영역을 값으로 복사한다. 배치 위치 변경은 최근 사본으로 반영한다. 영역 사이의 빈 구역과 실제 작업 배정·경로·배터리 상태는 기존 [정거장 범위](DroneStationNetwork.md)와 [드론 작업 후보](DroneTaskPlanning.md)의 계약을 따른다.

`BuildingToolWorld.Preview`는 원본 설정/기존 공간 맵과 Fence를 읽어 기존 배치 검증을 실행한다. 점유/예약/현장을 기록하지 않는다. 색상은 유효 초록/거부 빨강/바닥 실물 청소 필요 노랑이며 방향 화살표와 선택 사각형을 별도로 표시한다. 실제 승인 시 Command가 다시 검증하므로 미리보기는 승인이 아니다. 거부된 후보도 결과 목록에는 남지만 footprint 끝 셀은 long으로 먼저 검사하며 int로 표현할 수 없는 경계선/화살표는 표시하지 않는다. 다음 정상 후보는 다시 표시한다.

`PlacementRequestCandidateElement.BuildingId`는 배치할 정의의 유일한 식별자다. `PlacementRequestCandidateElement.Settings`는 값 타입 `PlannedBuildingSettings`다. 배치 Command가 종류별 설정/등록 품목/해금 레시피를 검사하고 실패 후보를 Strict/Partial의 기존 처리에 포함한다. 거부된 묶음은 뒤 요청의 승인 셀을 차지하지 않는다. MainFacility는 플레이어 배치의 권위 검사에서도 거부하며 공통 직접 Spawn/Bootstrap은 유지한다. 좌표+footprint가 int 범위를 벗어나면 거부한다.

승인된 설정은 같은 EndCommand의 현장에 부착한다. 완공 성공에만 일반 Storage 필터를 새 건물의 같은 EndBuilding에 기록한다. Crafter 레시피는 같은 EndBuilding에 기존 ChangeCrafterRecipeRequest로 공개하여 다음 Command가 처리한다. 새 건물의 생산은 다음 틱이므로 레시피 적용이 그보다 앞선다. 실패한 Spawn은 현장/자재/설정을 보존하고 취소 현장은 설정도 함께 삭제한다.

기존 건물 붙여넣기는 `BuildingSettingsUtility.Submit`을 사용한다. Crafter는 기존 레시피 Command의 재료 반환/전용 슬롯/필터 계약을 따른다. 일반 Storage는 World 접수 순번을 가진 ChangeStorageFilterRequest를 StorageFilterCommandSystem의 단일 Burst Job이 순서대로 처리한다. 유효한 일반 Storage/필터 모드/등록 품목만 허용하고 모든 요청을 EndCommand에 소비한다. 필터 원본은 Command에서 변경하며 기존 재고/Owner/출고를 이동하거나 삭제하지 않는다. 입고와 신규 운반 자격은 변경된 필터를 읽는다.

## 검증 범위

2026-11-26 벨트 회전 제한은 Unity 6000.6.8f1 C# 컴파일과 관련 EditMode 78/78 통과로 확인했다. 합성 건설 입력으로 단일 벨트 회전과 비벨트 고정, 기존에 회전된 일반 건물과 벨트가 섞인 복사 묶음의 회전과 배치 요청 후보를 확인했다. Preview/Command의 비벨트 방향 거부와 저장된 분배기/공사 현장 방향의 복원도 포함한다. [EditMode 결과](../../Logs/Codex/BeltOnlyRotation20261126/editmode.xml)

컴파일/관련 EditMode 테스트와 실제 화면/물리 입력의 사용자 수동 확인을 구분한다. 자동 검증은 제어된 World/프리팹/입력 프레임과 공식 가상 Input System을 사용한다. 저장된 장면 연결은 Editor API로 확인한다. 실제 제품 UI 조작/표시/Play/Player/전체 AOT/성능은 자동 테스트로 대신하지 않는다. 실제 실행 통계와 남은 확인은 Task 문서의 최신 기록을 따른다.

관련 계약: [월드 입력/카메라](WorldInputAndCamera.md), [건설/드론 공급](ConstructionAndDroneSupply.md), [드론 철거](DroneDemolition.md), [정거장 철거](DroneStationDemolition.md), [월드 회수](DroneWorldItemRecovery.md).

### 실제 확인 기록

관련 EditMode62/62와 C# 컴파일을 확인했다. 독립 검수의 입력 해제/새 누름과 Blueprint anchor 두 회귀는 수정 전 실패/수정 후 통과했다. World 결과 소비는 실제 RecordResult/EndSimulation 공개/자기 결과 소비의 제어된 사례로 확인했다.

이후 사용자 지시로 Unity MCP가 실제 V2 Play를 구동했다. UI 포함 화면과 원본 ECS로 선택/회전/직선 배치/Strict 거부/복사 묶음/모드 취소/현장 취소/일반/범위 철거/UI 시작 차단/Shift 설정 요청을 확인했다. 실제 화면에서 발견한 상단 선택 바를 전체 화면 root의 하단 배치로 수정했다. 내장 입력 명령의 즉시 InputSystem.Update 제약은 같은 MCP 스크립트의 다음 정상 프레임 StateEvent 큐잉으로 피했으며 게임 입력 코드를 도구에 맞춰 변경하지 않았다. Source=screen 캡처는 overlay UI를 포함하며 camera 캡처와 구분한다.

물리 장치 인수/OS 창 전환/Player/전체 AOT/성능은 미수행이다. Editor pane 전환은 Application 포커스 상실을 만들지 않으므로 해당 검증으로 보고하지 않는다. 비기본 설정값/범위 회수 자격의 세부 사례는 EditMode 근거다. 실행 원본과 최신 Task 완료 기록은 Logs/Codex/Task10B2 및 Task 문서를 따른다.

커밋 검수의 Mouse 재바인딩 UI 차단/컨트롤러 단독 비활성/한계 좌표 렌더3건을 개선했다. 최신 관련 유효 EditMode65/65 중 수정 후 실제 재실행은 입력15/건설13=28개이며, 변경 없는 배치/완공/취소/레시피37개는 이전 결과를 유지한다. 새 Unity MCP Play의 실제 Mouse/선택 바/모드/방향 대조는 fix-play-sequence-result.txt를 따른다. 임시 키 설정을 복원했고 물리 입력/OS 포커스/Player/성능 증거로 확대하지 않는다.

두 번째 커밋 검수의 합성 press/이벤트 없는 UI 전환을 보완했다. 이벤트와 프레임 상태 관찰은 같은 버튼별 이력 갱신을 사용하고 press 조회는 물리 leftButton으로 정규화한다. 새 두 회귀와 기존 입력을 포함한17개 및 건설13개를 현재 공통 검증 래퍼로 순차 실행해30/30을 확인했다. UI 표시 전환은 정상 Input System 갱신을 거치면서 Mouse 이벤트0건을 직접 확인한다. 컴파일/어셈블리 최신성/실행 필터와 결과 이름도 확인했으며 이전 무관 테스트 결과나 중간 실패를 성공 통계에 포함하지 않는다. 이번 보완은 새 Play/물리 입력/OS/Player/AOT/성능 확인으로 확대하지 않는다.
