# 카메라, 월드 입력과 건설 도구

## 입력 수명

- 메인 장면 카메라의 `WorldInputController`는 Input Actions 복제본과 프레임을 소유한다. `CameraMovementController`가 WASD/방향키, Shift 가속과 포인터 기준 직교 줌을 반영한 뒤 월드 좌표/버튼을 후속 컨트롤러에 전달한다. 카메라 위치 제한은 없으며 수치 원본은 Inspector다.
- UI Toolkit의 `blocking-ui`는 월드 포인터/휠을, 텍스트 포커스나 보이는 `modal-ui`는 카메라를 포함한 월드 입력 전체를 차단한다. UIDocument는 `WorldInputUiBlocker`를 수명에 맞춰 등록/해제한다.
- UI에서 시작한 누름, 앱 포커스 상실/화면 밖 이탈/World 교체/부재로 취소된 누름은 새 Press까지 시작할 수 없다. 월드 제스처가 UI로 들어가면 Cancelled를 한 번 전달한다. 같은 입력 갱신에서 UI가 닫히거나 포인터가 이동해도 실제 이벤트 이력의 차단을 보존한다.
- `WorldInputEventScope`는 공유 Input System 이벤트 병합 설정의 임시 복제/복원을 소유한다. 1.20.1은 특정 `HideAndDontSave` 원본을 갈아끼울 때 파괴할 수 있어 setter 동안 `NotEditable`만 잠시 내려 원본 참조를 보존한다. 마지막 소유자 해제에서 복원하고 이미 파괴된 복제본은 다시 해제하지 않는다.

## 설정 적용

- `GetSettings` / `GetRebindableBindings` / `TryApplySettings`가 카메라 수치와 Move/Sprint/건설 키의 전체 스냅샷을 조회하고 런타임에 적용한다. 안정된 ID로 Keyboard/Mouse 단일 버튼을 지정한다. null은 기본값, 빈 경로는 해제다. 설정 화면과 파일 저장은 후속 범위다.
- 후보 복제/Enable 이후 소유 Action과 준비 상태를 다시 확인한다. 잘못된 설정은 기존 수치/입력/제스처를 보존한다. 정상 교체는 진행 포인터를 취소하고 버튼 해제 후 새 Press를 받는다. 변경 값은 비활성/재활성화에도 유지한다.
- `WorldConstructionPointerFilter`는 재바인딩한 Mouse 기여분의 수행/누름 이력을 적용한다. 일반 UI 위에서 순수 Keyboard 대체 조합은 허용한다. Held modifier, Mouse 이벤트가 없는 UI 덮임, 합성 Mouse press의 상태 공유도 실제 버튼 수명으로 판정한다. Action 교체/비활성 시 관찰을 해제한다.

## 건설과 선택으로 보내기

- `WorldConstructionController` / `BuildingToolbarView` / `BuildingToolPreview`는 선택/회전/미리보기/복사를 맡고 실제 변경은 [건설 요청](../Systems/Construction.md)으로 보낸다. 활성 도구에서 우클릭은 도구를 해제한다. 도구가 없을 때는 우클릭으로 한 칸, 우클릭 드래그로 사각형을 선택하고 버튼을 놓으면 범위 안의 공사 취소/건물 철거를 요청한다. 툴바의 범위 작업 버튼을 누르고 좌클릭으로 범위를 지정하면 바닥 아이템 일회 회수도 요청한다.
- 좌클릭 드래그는 변위가 큰 축(X 동률)의 한 줄에 점유 크기 간격으로 미리 본다. 단일 배치의 방향 조작은 벨트와 펌프에 적용한다. 지하 설비는 두 끝을 고르면 방향이 정해진다. 방향이 있는 후보만 미리보기에 방향 화살표를 그린다. 직선/복사 배치는 유효한 Release에 `StrictAllOrNothing`으로 한 번 접수한다. 상한 초과/취소는 접수하지 않는다. 같은 입력 갱신에서 Release와 새 Press가 오면 이전 드래그를 먼저 끝낸다.
- 범위 복사는 선택 사각형 좌하단을 기준으로 footprint가 일부라도 닿는 건물을 담는다. 붙여넣기는 새 누름 셀을 고정점으로 쓴다. 묶음 회전은 상대 위치와 벨트/펌프/지하 설비의 방향을 돌린다. 건물/방향/상대 위치와 예정 설정만 담으며 재고/공사 진행은 옮기지 않는다. Shift+우/좌클릭은 레시피 또는 일반 저장 필터만 복사/붙여넣는다.
- 지하 쌍과 파이프 첫 연결 선택은 각 도메인 검증을 공유한다. 선택한 첫 연결 유체는 한 배치 시도가 끝나면 초기화한다. 비활성 건설 컨트롤러는 선택/UI 콜백/범위 모드를 되살리지 않는다.
- 전력/드론 오버레이는 공개 원본과 배치 예상 결과를 구분해 표시한다. 드론 범위는 정거장별 공개 경계를 복사하며 실제 배정/경로를 확정하지 않는다. 건설이 소비하지 않은 입력만 `WorldInteractionController`가 기본 정보 선택에 전달한다. [월드 UI](WorldPanels.md)
