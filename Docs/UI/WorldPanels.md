# 건물 정보, 영역 운반과 작업 표시

## 선택과 요청

- 정보 선택은 가까운 활성 비보관 드론 → 취소되지 않은 현장 → 완공 건물 순이다. 현장 소멸 시 위치/BuildingId/PlacementStamp가 전부 맞는 완공 건물만 이어서 선택한다. 주 시설 정보 조회를 허용한다.
- 완공 제작기의 해금 레시피 선택/해제 및 일반 저장 필터를 기존 Command 요청으로 적용한다. 현장 예정 설정은 조회한다. 승인 철거 후 레시피 선택 UI와 이미 접수된 요청의 Command 자격 검사를 유지한다.
- 일반 보관과 제작/연구/발전 입력은 영역별 반입/반출, 채굴/제작 출력은 반출 대상으로 지원한다. 자동 상대는 기존 창고/주 시설/정거장이다. 드론 아이템의 명시 정거장 반입은 전용 칸, 다른 품목 및 일반 출고는 해당 일반 칸을 쓴다. 원래 예약이 정산된 복구 화물은 기존 공통 보관 경로다.
- 연구의 명시 운반은 자동 불필요 재료 회수와 목적/작업 키가 다르다. 수동 반입도 현재 연구, 2주기, 회수 대기 제한을 따른다. 단발 목표는 중복 요청으로 합산하지 않는다. [드론 작업](../Drones/Tasks.md)

## 결과와 화면 갱신

- `WorldUiRequestOwner`가 UI 요청을 표시하고 `WorldUiRequestResultConsumptionSystem`이 Presentation에서 같은 World/세션/전체 요청 ID의 자기 공개 결과만 소비한다. Mono 비활성, 선택/World 교체와 원본 요청 수명은 분리한다. Relay의 등록 대기는 해당 UI 수명에서 정리하며 이전 World 결과가 새 화면을 수정하지 않는다.
- `BuildingInfoController`, `ResearchPanelController`, `TaskOverviewController`, `WorldTaskVisualView`는 `PeriodicWorldView`의 인스턴스별 비배율 0.2초 LateUpdate를 공유한다. 비활성 중에는 멈추고 OnEnable/명시적 Refresh를 유지한다. HUD는 지정한 패널 설정과 각 UIDocument의 차단 수명을 사용한다. [입력](WorldInput.md)
- 연구 트리는 각 선행 관계의 최대 깊이로 배치한다. 조회, 표시 루트 전환, 실제 시작을 구분한다. 상세 계획량은 필요 주기 수 × 1주기 요구량이며 실제 누적 소비량이 아니다. 새 `ResearchCycleResetResult` revision만 잠깐 표시하고 과거 초기화 이유를 진행도 0으로 추정하지 않는다.
- 작업 UI는 root, 실제 진행, 확보량과 연결 수행자를 읽는다. 공사 예정 프리팹/윤곽, 철거 X, 회수 표식은 읽기 전용 Mesh/Line이다. 실제 Entity나 점유/예약/상태를 만들지 않는다. 지하 쌍 철거는 한 작업의 표시를 양 끝에 놓는다.
- 전력 상세는 [전력 계약](../Systems/Power.md)의 EndPower 확정값을, 드론 상세/정거장 표시는 [정거장 계약](../Drones/Stations.md)의 활동/배터리/화물/수납/정박/충전 역할을 읽는다.
