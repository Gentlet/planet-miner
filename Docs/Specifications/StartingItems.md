# 시작 아이템 설정과 초기 지급 정의

## 범위

시작 품목과 수량은 외부 [StartingItemConfig.xml](../../../TableBuilder/Tables/StartingItemConfig.xml)에서 편집한다. TableBuilder가 검증한 `Assets/Resources/Config/StartingItemConfig.json`을 Unity 초기화가 읽어 ECS 정의로 한 번 게시한다. 실제 아이템/드론 생성, 주 시설 생성, 저장 슬롯 배치와 지급 완료 상태는 [부트스트랩 계약](GameBootstrap.md)의 별도 소유자가 담당한다. 정의 로드는 실물이나 수행자, 지급 요청을 만들지 않는다.

## 입력과 검증

생성 스키마는 `items` 배열의 `itemId`/`quantity`다. 기본값은 Iron/Copper/Iron_Stick/Copper_Stick 각 30개와 Drone 10개를 유지한다. 품목/수량 목록은 일부 품목만 포함할 수 있으며 ItemConfig처럼 전체 품목을 요구하지 않는다.

- 확정 1A에 따라 명시적인 `{"items":[]}`는 초기 지급 없음인 정상 정의다. `items` 누락/null/배열이 아닌 값은 빈 목록으로 대체하지 않는다.
- 생성 품목은 ItemConfig에 등록된 구분 120의 `itemId`를 참조한다. Unity는 이를 기존 `ItemTypeEnum` 인덱스로 해석한다. 직접 전달하는 기존 JSON은 정식 `itemType` 이름을 지원한다.
- 수량은 명시적인 양수 Int32 정수 토큰이어야 한다. 누락/null/0/음수/소수/숫자 문자열/범위 초과를 보정하지 않는다. 지급 없음은 0개 행 대신 빈 배열로 표현한다.
- 같은 품목의 중복 행은 합산하지 않고 거부한다. 전체 목록을 검증하기 전에는 ECS 원본을 만들지 않는다.

## Writer와 게시 수명

`StartingItemConfigLoader`는 Resources 읽기/JSON 파싱/검증/게시를 맡는다. 임시 managed 목록은 초기화 입력이며 별도 영속 원본이나 재고가 아니다. `PublishConfig`는 검증한 `StartingItemConfig` 태그와 같은 엔티티의 `StartingItemConfigElement` 버퍼를 게시한다. 실패 시 그 호출이 만든 미완성 엔티티만 회수한다. 공개 Publish API는 기존 태그가 있으면 입력 평가와 생성 전에 재게시를 거부한다.

`StartingItemConfigInitializationSystem`은 Initialization에서 한 번 실행 후 비활성화된다. 사전 등록 원본이 하나이면 필수 버퍼와 품목/수량/중복을 확인하고 그대로 보존한다. 빈 버퍼도 정상이다. 중복 singleton/무효 사전 등록은 해당 원본을 변경하지 않고 중단한다. 유효한 기존 원본이 있으면 JSON을 다시 읽거나 교체하지 않는다.

파일 누락/읽기/파싱/검증/초기 게시 실패는 기존 `SimulationFailureUtility.RecordInitializationFailure`로 로그와 `SimulationFatalError`를 즉시 게시한다. 부분 게시/기본값 대체/앱 종료/같은 실패 World의 자동 재시도는 추가하지 않는다. 기존 Fatal이 있으면 읽기/게시를 시작하지 않는다.

정의 엔티티와 버퍼는 ECS가 소유하며 World 종료까지 읽기 전용이다. 수량을 지급 진행도처럼 감소시키지 않는다. 후속 부트스트랩은 설정 원본과 지급 완료 상태를 분리하고, 기존 아이템 생성/보관 계약을 사용해야 한다. 정의 게시 자체는 프리팹 DB나 ItemRegistry를 조회하지 않으며, 모든 필수 설정/프리팹/실제 수용량의 준비는 실물 생성 소비자가 확인한다. GameSimulationGroup의 기존 Ready 조건을 확장하지 않고 초기화 실패는 기존 공통 Fatal 검사로 차단한다.

## 검증과 한계

`StartingItemConfigurationTests`는 실제 Resources 정의와 빈 목록, 정식 품목명/수량 경계, 잘못된 입력의 전체 미게시/Fatal/재시도 차단, 사전 등록 검증/보존과 공개 Publish의 재등록 거부를 확인한다. 기본 초기화를 반복해도 실제 아이템/드론/건물이 생기지 않아야 한다.

2026-11-01 Unity C# 컴파일은 completed/failed false/errors 없음/compilationFailed false이며 최신 runtime/Editor DLL을 확인했다. 신규 `StartingItemConfigurationTests` 37/37, 기존 `Phase3ItemConfigTests` 2/2와 `DroneConfigurationTests` 41/41로 관련 선택 EditMode 80/80이 통과했다. 실패/생략/불확정은 0이며 다른 Task의 과거 실행이나 반복 실행을 합산하지 않는다.

초기화/경계/가독성/주석 계약의 독립 검수에서 runtime 코드 지적은 없었다. Task 9.22의 선행 조건에 완료된 충전 Task가 미완료로 남아 있던 문구는 현재 완료 상태로 정리했다. 실제 지급/주 시설/저장 슬롯 부족 처리/Play Mode/Player/제품 시작 흐름의 실행 증거는 아니다.
