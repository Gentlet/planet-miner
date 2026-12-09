# C# 작성 규칙

수정 구간에 적용한다. 주변 코드는 실제 변경의 필요 범위로 유지한다.

- Allman 중괄호와 4칸 들여쓰기. 타입/메서드/프로퍼티/public ECS 필드/상수는 PascalCase, private 인스턴스 필드는 _camelCase, 지역/매개변수는 camelCase다. JSON DTO와 직렬화 기존 계약은 보존한다.
- 대상/행동/역할과 필요한 단위/수명을 이름에 넣는다. State/Preparation/Decision/Request/Result/Requirement를 구분하며 Try/Can/Is는 실제 결과 의미와 맞춘다.
- 시스템은 `대상 + 역할 + System`, 그룹은 `*Group`, Job은 `*Job`으로 이름을 붙인다. 소속은 등록 속성으로 확인한다. 이름만을 이유로 기존 타입을 일괄 변경하지 않는다. [실행 경계](../Architecture/Simulation.md)
- 상위 메서드는 처리 순서와 소유권이 읽히게 한다. 처리 불가 입력은 조기 반환하고 null/생존/유효성 검사와 행동 조건을 나눈다. 필요한 검증을 변경보다 먼저 한다.
- 핵심 ECS 처리에서 `for`/`switch`/지역 변수를 우선한다. 공통 판정은 기존 Utility를 사용하되 호출자의 단계/실패/반영 책임을 보존한다. 새 병렬 원본/캐시는 소유권을 먼저 정한다.
- 기존 enum 번호/방향 순서/None/종단 Count 계약은 유지한다. 모든 enum에 Count가 있다고 가정하지 않는다. 새 도메인 enum은 기존 `Enum` 접미사를 우선한다.
- 주석은 한국어로 코드의 이유, 필요한 소유자/수명/공개 경계, 또는 확정 기획 문서와 규칙을 설명한다. Task ID/티켓/작업 이력과 문서 전문을 넣지 않는다.
- MonoBehaviour는 Authoring/입력/요청/표시에 집중하고 실제 상태/진행은 ECS가 소유한다. UI 이벤트는 OnEnable/OnDisable에 연결과 해제를 맞춘다. 한 시스템의 partial 선언은 Entities 소스 생성에 사용하며 소스 파일 분리는 사용자 요청 범위를 따른다.
