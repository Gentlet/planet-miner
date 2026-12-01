# 월드 입력과 카메라

## 범위와 확정 동작

키보드/마우스 입력을 카메라와 후속 월드 요청 컨트롤러에 연결한다. WASD/방향키 이동, Shift 2배 가속, 마우스 아래 월드 위치를 유지하는 휠 줌을 사용한다. 이동 속도는 8, 직교 크기는 시작 장면의 5와 범위 2~20을 기본으로 하고 카메라 위치는 제한하지 않는다. 수치는 CameraMovementController의 Inspector에서 조절한다. 휠은 Input System의 Uniform 값을 사용하며 Windows native 모드에서만 120 단위를 변환한다.

일반 UI 위에서는 월드 포인터 입력/휠을 차단하고 키보드 이동을 허용한다. 텍스트 필드에 포커스가 있거나 모달이 보이면 카메라를 포함한 월드 입력을 모두 차단한다. UI에서 시작한 누름은 월드로 이동해도 접수하지 않으며, 월드에서 시작한 누름이 UI/화면 밖으로 나가면 Cancelled를 한 번 전달하고 새 Press 전까지 재개하지 않는다. 포커스 상실/컨트롤러 비활성화/World 종료 또는 기본 World 교체에도 같은 취소 경계를 적용한다. World 부재 중 발생한 누름도 새 World로 인계하지 않는다. InputSystem.onEvent에서 실제 버튼/포인터 이벤트의 차단 이력을 보존하고 UI 위 휠 기여분을 제외하므로 같은 입력 갱신 안의 이동이나 UI 닫힘으로 차단이 사라지지 않는다.

배치/철거/복사/현장 취소와 최소 선택 바/미리보기는 [월드 건설 입력](WorldConstructionInput.md)에 연결했다. 정보 선택/설정/영역별 아이템 요청은 [정보 UI 계약](BuildingInfoAndItemOperations.md)의 컨트롤러에 연결한다. 연구/전체 작업 조회 패널도 같은 입력 차단 수명을 사용한다. [카메라 주변 청크 요청](CameraChunkLoading.md)은 입력 반영 뒤 현재 시야를 관찰하며 실제 카메라/UI 조작 확인은 별도다. 입력 기반/자동 테스트를 실제 화면 검증의 완료로 해석하지 않는다.

## 실행 중 설정 적용

기본값은 이동8/가속2배/휠1단계당 직교 크기1/줌2~20을 유지한다. 현재 줌과 위치는 카메라 상태이며 설정 스냅샷에 게임 상태를 복제하지 않는다. 기존 Inspector 필드/메인 장면 값은 그대로 사용한다.

- `WorldInputController.GetSettings()`는 `CameraMovementSettings` 값과 키 override 배열의 복사본을 반환한다. 호출자나 조회 스냅샷을 수정해도 적용 중인 입력은 바뀌지 않는다.
- `GetRebindableBindings()`는 현재 Player/Move의 Keyboard&Mouse composite 버튼과 Player/Sprint, Construction 맵의 건설 단축키 버튼/Copy composite 부분의 binding ID/동작/기본 경로/유효 경로를 제공한다. 동작 이름/슬롯 순서 대신 원본 Input Actions의 안정된 ID로 키를 지정한다. 현재 월드 클릭/휠의 포인터 수집과 UI 차단은 기존 경로를 유지한다. 건설 선택 바는 변경된 유효 바인딩 라벨을 SettingsRevision으로 갱신한다. Mouse로 재바인딩한 건설 동작/조합에는 실제 Mouse 기여분의 UI 시작 이력과 해제까지의 차단을 적용하며, 대체 순수 Keyboard 조합은 일반 UI 위에서도 유지한다. Held modifier는 Button의 같은 양수 값 유지 중 performed가 재발행되지 않아도 현재 유효한 대체 버튼을 반영한다. 수행 콜백 관찰은 소유 Action 맵 교체/비활성화 때 해제한다. 합성 Mouse press와 물리 leftButton의 상태 공유는 이력 조회에서 정규화하고, Mouse 이벤트 없이 UI가 포인터를 덮은 프레임도 Held 버튼의 해제 대기 상태에 반영한다.
- `WorldInputSettings`는 전체 설정의 전달 데이터이며 `BindingOverrides`에 없는 키는 기본 바인딩을 사용한다. null 경로는 기본 키, 빈 경로는 해당 키 해제다. Keyboard/Mouse 단일 버튼만 지원하며 Gamepad/임의 composite 재작성은 이번 범위가 아니다. 서로 다른 바인딩의 같은 키 사용을 임의로 다시 배정하지 않는다.
- `TryApplySettings(snapshot, out error)`는 수치/ID 중복/대상 바인딩/버튼 경로를 검증하고 새 비공개 Action 복제본을 준비한 뒤 교체한다. 잘못된 사용자 설정은 정상 거부로 반환하며 기존 수치/키/진행 중 포인터 입력을 보존한다. 원본 Input Actions와 다른 컨트롤러를 변경하지 않는다.
- 정상 적용은 진행 중 포인터 입력을 취소하고 모든 버튼 해제 후 새 Press부터 받는다. 같은 입력 갱신에서 적용 전에 눌렀다 뗀 클릭도 다음 ProcessFrame의 기존 차단 이력 scratch로 폐기한다. 공유 `WorldInputEventScope` 소유권은 바꾸지 않는다. 값은 다음 프레임 이동/휠 계산부터 사용하고 줌 범위가 좁아지면 현재 직교 크기를 즉시 새 범위로 제한한다. 카메라 위치는 유지한다.
- 컴포넌트 비활성 중이나 OnEnable 준비 전에도 설정을 적용할 수 있으며 키는 비활성/재활성화에 보존한다. 준비 여부의 `IsReady` 스냅샷으로 후보의 활성화 필요성을 판단한다. 준비 전에는 검증용 Action을 활성화하지 않고 정리해 키 프로필만 보관하며 카메라 수치는 즉시 적용한다. 이후 OnEnable이 단일 소유 복제본을 만든다. CameraMovementController의 수치만 바꿀 경우에는 해당 `GetSettings/TryApplySettings`를 사용할 수 있다.
- 후보의 Enable은 Input System 공개 동기 콜백을 실행할 수 있다. 실제 인계 전에 현재 준비 상태와 기존 소유 Action의 동일성을 다시 확인하고, 콜백에서 수명이 종료/교체됐으면 후보를 해제하고 정상 거부한다. 그 요청의 카메라/키 값은 반영하지 않으며 외부 콜백의 취소/비활성화를 되돌리지 않는다. 이후 비활성 대상에 설정을 다시 적용하거나 재활성화할 수 있다.
- 설정 화면/파일 저장/프로세스 재시작 복원은 후속이다. `[Serializable]` 전달 데이터와 조회/적용 API만 제공하며 사용자 파일/원본 설정 에셋을 저장하거나 덮어쓰지 않는다. UI/저장 계층은 현재 스냅샷을 편집해 전체 설정을 전달하고 실패 사유를 표시할 수 있다.

```csharp
WorldInputSettings settings = input.GetSettings();
settings.Camera.MoveSpeed = 8f;
// 키 편집은 GetRebindableBindings()의 BindingId와 새 버튼 경로로 BindingOverrides를 구성한다.
if (!input.TryApplySettings(settings, out string error))
{
    // 설정 화면에서 error를 표시한다. 기존 입력은 그대로 유지된다.
}
```

## 구성과 수명

| 타입 | 단독 Writer와 소비 계약 |
| --- | --- |
| WorldInputController | Main Camera에 부착한다. 직렬화한 InputSystem_Actions를 복제하고 Keyboard&Mouse 바인딩의 Player/Move와 Player/Sprint 및 Construction 맵을 활성화한다. Construction 수행 관찰은 소유 맵 교체/비활성화와 함께 연결/해제한다. 버튼/휠은 Mouse 이벤트에서 읽고, 휠은 UI 밖의 기여분만 합산한다. OnEnable/OnDisable에서 InputSystem.onEvent를 구독/해제하고 OnDisable은 복제본만 비활성화/해제한다. 원본/다른 컨트롤러의 입력을 끄지 않는다. 기본 World 참조는 입력 수명 구분용 식별자이며 ECS 원본 사본이 아니다. |
| WorldInputEventScope | 활성 입력 컨트롤러들이 공유하는 InputSettings 복제본의 게시/복원 소유자다. 첫 소유자가 원래 인스턴스/값을 보존한 채 복제본의 이벤트 병합만 비활성화하고 마지막 Dispose가 원래 인스턴스를 복원/복제본을 해제한다. 원본 설정 에셋을 수정하지 않는다. 메인 스레드의 입력 수명 동안 설정 인스턴스 교체는 이 소유자만 담당하며 다른 설정 Writer는 이 계약과 조정해야 한다. |
| CameraMovementController | WorldInputController의 호출로 카메라 Transform/orthographicSize만 변경한다. 시뮬레이션 위치나 GridPosition을 변경하지 않는다. |
| CameraChunkLoadController | 입력 LateUpdate 뒤 실행 순서100에서 시야와 기본1청크 여유를 관찰해 기존 큐에 신규 요청만 추가한다. 프레임 상한은 GameConstants.MaxCameraChunkRequestsPerFrame이며 생성/완료/언로드 상태를 소유하지 않는다. |
| WorldInputUiBlocker | 각 런타임 UIDocument에 함께 부착하고 WorldInputController 참조를 지정한다. OnEnable/OnDisable에서 자신을 등록/해제한다. 매 프레임 검색한 별도 UI 원본을 만들지 않고 해당 Document의 현재 트리/포커스를 읽는다. |
| WorldInputFrame / WorldPointerGesture | 컨트롤러가 단독으로 작성하는 프레임 입력과 접수된 버튼 수명이다. ECS State/Request/Result가 아니며 재고/작업/선택 상태를 소유하지 않는다. |
| WorldPointerUtility | 카메라 광선과 z=0 XY 평면의 교점을 구하고 정수 중심 셀로 변환한다. 셀 경계는 floor(x+0.5), floor(y+0.5)이며 표현 범위를 벗어난 좌표는 거부한다. |

Unity 6000.6.8f1의 Input System 1.20.1은 현재 설정이 정확히 HideAndDontSave이면 다른 설정으로 교체할 때 파괴한다. WorldInputEventScope는 임시 원본의 NotEditable만 setter 호출 동안 해제하고 finally에서 복원해 동일 인스턴스를 마지막 소유자까지 보존한다. 복원 setter가 이미 파괴한 복제본은 추가 해제에서 건너뛴다. 격리 입력 테스트는 테스트별 Input Actions 복제본을 소유/정리한다. 워크트리에서 Play 진입/종료 2회와 전체 EditMode 1081/1081을 검증한 뒤 원본에 반영했고, 원본의 관련 185/185에는 WorldInputPipelineTests 18건을 포함한다. [워크트리 전체 결과](../../Logs/Codex/Unity668Promotion/WorktreeEvidence/Unity-6000.6.8f1-all-editmode-fixed-results.json) / [원본 관련 결과](../../Logs/Codex/Unity668Promotion/OriginalVerification.json)

## 전달 시점과 후속 소비

WorldInputController의 LateUpdate는 입력 읽기 → UI 판정 → 이동/줌 → 최종 카메라의 월드/격자 좌표 계산 → CurrentFrame/FrameReady 전달 순서다. 생성된 프레임은 다음 LateUpdate나 취소로 대체한다. 구독자는 OnEnable에서 FrameReady를 연결하고 OnDisable에서 해제한다. 프레임 번호를 입력 접수 순번이나 ECS 틱 번호로 사용하지 않는다.

이벤트 병합이 켜져 있으면 InputSystem.onEvent보다 앞에서 FastMouse의 중간 위치가 사라질 수 있다. WorldInputEventScope는 활성 소유자가 있는 동안 병합을 비활성화해 UI 진입/이탈을 수집 경계까지 보존한다. 이 설정은 공유 Input System에 적용되며 컨트롤러마다 독립 설정인 것처럼 취급하지 않는다. 버튼 해제 전까지의 거부와 다음 LateUpdate까지의 이력은 수명을 분리한다. 휠은 UI 밖의 이벤트 값만 누적하고 최종 포인터도 UI 밖일 때 한 번 소비한다. 같은 갱신에서 UI로 들어왔다면 누적 휠도 버려 일반 UI 위에서는 휠 줌을 차단한다.

한 입력 갱신에 해제와 재누름이 함께 들어오면 Pressed/Released가 모두 포함될 수 있으며 Held는 최종 버튼 상태다. 최종 Held인 제스처는 다음 프레임에도 유지하고 이후 차단 시 Cancelled를 한 번 전달한다.

HasWorldPosition이 true일 때만 WorldPosition/GridCell을 월드 입력에 사용한다. Cancelled는 좌표가 없어도 진행 중인 입력을 끝내기 위해 소비한다. Released를 클릭 성공으로 해석하거나 UI에서 시작한 누름을 재구성하지 않는다. 기본 World가 없거나 이미 종료됐으면 월드 좌표/버튼 접수를 차단하되 카메라 자체는 UI 규칙에 따라 움직일 수 있다.

후속 컨트롤러는 원본을 직접 바꾸지 않고 기존 배치/취소/설정 등의 요청 API에 연결한다. LateUpdate에서 요청을 제출하면 그 이후의 시뮬레이션 실행이 소비하며 이미 지난 Command에 소급 적용하지 않는다. 실제 건설 모드/선택 상태/명령 매핑은 입력 기반에 중복 저장하지 않는다.

## UI 연결 계약

월드 포인터 차단 영역에는 `blocking-ui`를 붙인다. 모달의 표시 영역에는 `modal-ui`를 붙인다. 보이는 모달은 포인터 위치와 무관하게 모든 월드 입력을 차단한다. display:none/visibility:hidden인 요소나 그 하위 요소는 차단하지 않는다. 조상 overflow clipping과 패널 경계를 적용한 실제 노출 영역으로 판정하며 완전히 잘린 모달은 차단하지 않는다. 비활성화한 버튼/패널도 보이는 차단 영역이면 뒤의 월드 클릭을 허용하지 않는다.

TextInputBaseField의 공통 USS 클래스로 문자열/숫자 필드와 그 내부 포커스를 함께 판별한다. 등록한 Document의 자손인 포커스만 읽는다. 새 UIDocument를 추가할 때 WorldInputUiBlocker와 입력 컨트롤러 참조도 함께 구성한다.

V2 장면은 건설 선택 바/정보 패널/연구·작업 뷰에 [공용 HUD 설정](../../Assets/UI%20Toolkit/V2HudPanelSettings.asset)을 연결한다. 에셋은 기본 런타임 테마를 상속하는 [V2 HUD 테마](../../Assets/UI%20Toolkit/UnityThemes/V2HudTheme.tss)와 1920×1080 기준 배율을 소유한다. 각 뷰는 자기 UIDocument와 콜백 수명을 관리하고, 같은 패널의 표시 순서는 문서의 sortingOrder를 사용한다.

화면 공간의 기본 드롭다운은 Unity가 패널 루트에 표시한다. WorldInputUiBlocker는 문서의 일반 차단 영역에 더해 패널 루트에 붙은 GenericDropdownMenu의 보이는 영역을 읽는다. 선택과 닫기 클릭의 포인터/휠 차단만 추가하며 키보드 전체 차단은 모달/텍스트 포커스 규칙을 따른다. 팝업을 닫은 누름도 기존 이벤트 차단 이력이 버튼 해제까지 유지한다.

UI Toolkit의 공개 `IResolvedStyle`은 계산된 조상 clip 경계를 제공하지 않는다. `WorldInputUiBlocker`는 비공개 `worldClip` getter를 캐시된 delegate로 읽으며 `Input/link.xml`이 Player의 스트리핑에서 getter를 보존한다. Unity 버전을 변경할 때 이 API 연결과 clipping 통합 사례를 다시 확인한다. 이 경로의 EditMode 검증과 Player/IL2CPP 검증은 각각의 기록을 따른다.

## 검증

### 2026-11-02 실행 중 설정 구조와 최종 확인

`architecture-v2`의 실행 중 설정 API와 입력 수명 보완은 Unity 6000.4.11f1에서 C# 컴파일 `completed / failed:false / errors:[] / compilationFailed:false`와 runtime/Editor DLL 최신성을 확인했다. 관련 EditMode `WorldInputPipelineTests`는 **12/12 통과**, 실패/생략/불확정은 0이다. 이전 6/6 및 Play Mode 기록과 합산하지 않는다.

이번 자동 검증은 실제 가상 Keyboard/Mouse와 카메라/입력 컨트롤러로 재바인딩/수치 적용, 잘못된 설정의 기존 상태 보존, 스냅샷 분리, 비활성 중 적용/재활성화, 두 컨트롤러의 독립성, 같은 입력 갱신의 이전 클릭 폐기와 후속 Press, ActionEnabled 동기 콜백 뒤 후보 정리를 확인했다. 제어된 Mono lifecycle 호출은 Player Awake 순서나 물리적 누수 실행 증거로 확대하지 않는다. 마지막 XML 주석 보완은 실행 동작을 바꾸지 않았으며 별도 컴파일을 확인했다.

사용자는 V2 Test Scene에서 WASD/방향키/Shift/휠 줌과 창 전환 후 복귀를 직접 조작했고 문제없다고 확인했다. 이 결과는 **명시된 조작 항목에 대한 사용자 보고에 따른 수동 확인**이며 AI가 새 Play Mode 검증을 실행했다는 뜻은 아니다. 재활성화 후 기존 마우스 Primary 누름의 재접수 방지는 자동 EditMode에서 확인했으며, 컴포넌트 재활성화에 관한 사용자 수동 확인은 미확인이다. 설정 화면/파일 저장/Player/IL2CPP/전체 EditMode/성능은 이번 확인 범위에 포함하지 않는다.

원본 근거는 [최종 컴파일 결과](../../Logs/Codex/Task10B1Settings/compile-final-status.json), [입력 통합 테스트 결과](../../Logs/Codex/Task10B1Settings/input-v3-result.json), [Task 진행 상태와 완료 기록](../architecture%20v2%20plan/V2%20Transition%20History.md)을 따른다. 이번 문서 위치/검증 기록 정리는 실행 코드/장면/Input Actions를 바꾸지 않으며 새 Unity 검증을 수행하지 않는다.

### 기존 검증 구성과 과거 기록

WorldInputPipelineTests는 공식 InputTestFixture의 격리 입력 런타임, 가상 Mouse/Keyboard, 카메라, 독립 ECS World와 등록된 UIDocument/Editor UI 트리를 사용한다. EditMode에서는 런타임 콜백을 Reflection으로 직접 호출하고 Unity SendMessage를 사용하지 않는다. 마우스 기준 줌과 최종 격자 전달, World 종료/즉시 교체/World 부재 중 누름/포커스 상실의 단일 취소, 대각선 가속/줌 한계, 입력 Action 및 공유 설정의 마지막 소유자 복원, 같은 입력 갱신의 UI 시작/진입 후 이탈/닫힘과 휠 차단, 텍스트 포커스/숨긴 모달을 검증한다. 이는 실제 Game View/Player 입력이나 시각 검증을 대신하지 않는다.

건설 도구를 검사하는 입력 테스트는 건물 설정을 게시하기 전에 아이템과 유체 설정을 초기화한다. 건물 정보 테스트에서 직접 시작한 `WorldInputController`는 공통 TearDown에서 종료해 다음 테스트가 시작되기 전에 공유 입력 설정을 복원한다.

2026-10-27 검증은 `C:\Projects\unity\PlanetMiner\worktrees\task-10b1-input-camera`, `feature/task-10b1-input-camera`, 기준 커밋 `5d9a6db`의 미커밋 입력 변경에서 수행했다. Unity 6000.4.11f1 컴파일은 up_to_date/failed:false/errors 없음/compilationFailed:false와 최신 runtime/Editor DLL로 확인했다. 선택 EditMode WorldInputPipelineTests는 6/6 통과, 실패/생략/불확정 0이다. 초기 2/6 결과와 분리하며 공식 입력 런타임/viewport fixture를 보완하고 재누름 수명/클리핑 회귀를 같은 통합 사례로 확인했다.

저장된 V2 메인 장면을 preview scene으로 다시 읽어 Main Camera의 컨트롤러 각 1개, 기존 InputSystem_Actions 참조, 위치 (0,0,-10), 직교 크기 5, 이동 8/가속 2/줌 2~20과 기존 바닥 미리보기/SubScene 각 1개를 확인했다. 원시 실행 근거와 검수 요약은 작업본의 `Logs/Codex/Task10B1/`에 보존한다. 기존 검증 래퍼의 null TestFilter 오검출은 명시적 빈 배열로 우회했다. 선택 테스트는 변경된 Pipeline 명령 `test run`/`test status`를 사용했으며 운영 도구 코드는 변경하지 않았다.

같은 날 사용자의 명시적 요청으로 지정 작업본의 GUI Editor에서 V2 메인 장면을 실제 Play Mode로 실행했다. 프레임 진행과 MonoBehaviour LateUpdate를 확인하고, Input System 가상 Keyboard의 지속 입력으로 일반 이동 약 8/Shift 가속 약 16 단위/초 및 WASD/방향키 대각선 정규화를 측정했다. Game View의 마우스 클릭/휠 조작으로 UI 밖 클릭 전달, 일반 UI 클릭/휠 차단, 줌 5→4와 최소 2/최대 20을 확인했다. 줌 전후 커서 아래 월드 좌표 오차는 약 0.00000044였다.

실행 중에만 만든 UIDocument에 실제 WorldInputUiBlocker를 등록해 텍스트 포커스/보이는 모달에서 이동/가속/휠이 차단됨을 확인했다. 텍스트 포커스와 모달을 해제한 뒤 일반 UI 위에서 키보드 이동이 약 8 단위/초로 유지되는 사례는 가상 Keyboard/Mouse 입력을 실제 Play 루프에 공급해 측정했다. 이는 제품 UI 화면이나 사람이 물리 키를 지속해서 누른 검증과 구분한다. 임시 UI/관측 콜백/가상 장치는 제거했고, Play Mode 종료 후 장면 dirty:false, 카메라 위치 (0,0,-10)/직교 크기 5와 원래 입력 설정 복원을 확인했다. 실행 증거는 `Logs/Codex/Task10B1/PlayMode/report.json`에 기록한다.

Play 시작 전부터 있던 DroneStationLifecycleReservationSystem.OnCreate의 Burst BC1028과 시작 시 공통 Power/Drone 시스템의 Lookup 할당 경고 7건은 별도로 보존했다. 입력 사례 실행 후 콘솔 커서 9 이후 새 항목은 없었으며 프로젝트 전체 무오류 판정으로 확대하지 않는다. Player/IL2CPP 빌드/전체 EditMode는 미수행이다. 입력 감도/사용감, 포커스 복귀와 재활성화의 잔류 입력에 대한 사용자 최종 확인은 별도다. 제품 UI 화면과 실제 배치/철거 등 요청 연결은 후속 Task 범위이며 이 실행 결과로 미검증 범위를 완료 처리하지 않는다.

원본 반영 뒤의 선택 EditMode 확인에서는 처음 5/6 통과했고, RegisteredUi 사례의 첫 UI 차단 assertion이 실패했다. 동일한 원본 UI 프로브에서 10회 Editor update 후에도 runtime panel의 geometry가 NaN/clip이 0임을 확인했다. 공개 PickAll 호출은 geometry와 native hit-test만 준비하고 clip은 0으로 남겼다. 반면 해당 패널의 UpdateForRepaint 1회 호출은 실제 clip을 (0,0,1920,1080)으로 생성하고 기존 ReadState 차단을 true로 만들었다. 원본/Scene/입력 설정은 저장하지 않았고 프로브 정리와 입력 해시 불변을 확인했다. Task 9.5 반영으로 원본 버전이 바뀐 중간 관측은 별도로 구분했으며 최종 Repaint 관측은 aa6aa907 기준이다.

RegisteredUi 테스트는 UI 트리 구성/재구성, 텍스트 입력 추가, 모달 추가 뒤에 실제 Repaint 준비 경계를 명시적으로 실행한다. 테스트는 준비된 요소의 크기, native pick 결과와 실제 clip을 먼저 확인하고 기존 입력 차단/취소/포커스 assertion을 유지한다. 이는 게임 입력 가드나 클리핑 값을 바꾸지 않는다. Unity 6000.4 당시에는 비공개 구현 타입의 공개 UpdateForRepaint 메서드를 Reflection으로 호출했다. Unity 6000.6.8f1에서는 같은 메서드가 protected이므로 현재 fixture는 Public | NonPublic으로 조회한다. 메서드 존재/레이아웃/픽킹/clip과 실제 차단 단언은 유지하며 버전별 API에 의존한다. 근거는 [Unity 6000.4.11f1 Panel의 Repaint 준비](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.4.11f1/Modules/UIElements/Core/Panel.cs#L1346-L1363)와 [VisualElement의 렌더 데이터 기반 clip](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.4.11f1/Modules/UIElements/Core/VisualElement.cs#L1298-L1324)이다. 이 테스트 보완의 최종 실행 결과는 별도로 기록한다.

보완 작업본 `C:\Projects\unity\PlanetMiner\worktrees\task-10b1-ui-fixture` / `feature/task-10b1-ui-fixture` / 기준 aa6aa907의 ui-fixture-v1에서 C# 컴파일 up_to_date/failed:false/errors 없음/compilationFailed:false, Runtime/Editor DLL 최신성과 선택 EditMode 6/6 통과(실패/생략/불확정 0)를 확인했다. 검증 중 입력 891개와 검수 파일 SHA는 불변이며 가드 독립 검수에서 지적이 없었다. 최초 import의 GUID 관련 C# 오류는 APIUpdater 이전 기록으로 보존했고, 갱신된 직렬화 패키지 캐시는 원본과 같은 SHA로 확인했다. 기존 Burst BC1028은 별도 제한으로 유지한다. 이 보완은 테스트/명세 두 파일이며 Runtime/씬/Packages/ProjectSettings를 변경하지 않았다. 보완 작업본의 실행 근거는 `Logs/Codex/Task10B1UiFixture/validate-01/`에 기록하며 원본 적용 후 확인 결과와 구분한다.

## 정보 선택과 영역별 운반 연결

WorldInteractionController는 기존 건설 처리 뒤 소비되지 않은 프레임만 WorldSelectionController에 전달한다. BuildingInfoController/View는 원본 정보와 설정/아이템 작업 요청을 연결한다. 주 시설도 정보 선택 대상이며 건설 선택/복사 제한과 구분한다. 저장된 V2 장면에서 합성 입력과 UI Toolkit 포인터 이벤트로 정보 선택과 패널 조작을 확인했다. 사용자 직접 조작은 별도 확인 항목이다. 실행 범위는 [건물 정보 검증 기록](BuildingInfoAndItemOperations.md#2026-11-24-슬롯레시피필터-및-전력-표시-검증)을 따른다.

연구/전체 작업 버튼은 기존 WorldInputUiBlocker에 등록된 SimulationOverviewView에 연결한다. 노드 조회/작업 대상 선택은 읽기 전용이며 시작 버튼만 연구 선택 요청을 발행한다. [연구/작업 표시 계약](ResearchAndTaskPresentation.md)을 따른다.
