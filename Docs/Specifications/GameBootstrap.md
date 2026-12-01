# 주 시설과 초기 지급 부트스트랩

## 확정 범위

Task 9.22의 1A/2A/3A를 적용한다. 주 시설은 (0,0)/Tier 1/Up에 한 번 생성하며 footprint는 BuildingConfig 원본을 사용한다. 다른 건물/공사 현장과 겹치면 자동 위치 탐색/삭제 없이 중단한다. 일반 건물의 기존 자원 위 배치 규칙을 유지하며 자원 노드는 보존한다.

World의 정상 부트스트랩 기록이 있으면 그 주 시설을 재사용하고 재지급하지 않는다. 기록 대상의 BuildingId는 시작 정책이 선택한 주 시설 1티어 정의의 ID와 일치해야 한다. 기록 없는 기존 MainFacility는 위치와 관계없이 보존한 채 Fatal로 중단한다. 기록/요청 중복과 소실되거나 일치하지 않는 기록 대상도 실패다. 저장 게임을 추정해 복원하거나 기존 재고를 지급 실적으로 계산하지 않는다.

전체 품목의 프리팹/MaxStack/슬롯 수용량을 먼저 검사한다. 부족하면 새 주 시설이나 시작 아이템을 생성하지 않으며 부분 지급/초과분 바닥 방출은 하지 않는다. 시작 정의는 읽기 전용으로 보존한다. 실제 엔진 오류까지 현재 틱 전체 rollback을 보장하는 계약은 아니다.

## 시작 아이템 설정

`StartingItemConfigInitializationSystem`은 시작 지급 정의를 한 번 게시한다. TableBuilder의 `StartingItemConfig.xml`은 `ItemConfig.xml`에 등록된 아이템 ID(구분 120)를 검증해 제품 JSON을 생성한다. 기본 Resources 입력은 등록된 양수 `itemId`를 사용한다. 직접 JSON 파싱은 기존 `itemType`의 정식 이름도 허용하며 앞뒤 공백과 대소문자를 무시한다. 숫자 enum과 별칭은 거부한다.

최상위에 `items` 배열이 있어야 한다. 빈 배열은 의도적으로 허용한다. 각 항목의 `quantity`는 양수 Int32 정수 토큰이며 0, 소수, 문자열과 중복 품목은 거부한다. 제품 초기화는 게시된 아이템 설정을 기준으로 ID를 확인하고, 프리팹 DB 조회와 아이템 생성은 실제 부트스트랩이 담당한다.

전체 설정을 검증한 뒤 `StartingItemConfig` 태그와 `StartingItemConfigElement` 버퍼를 같은 엔티티에 게시한다. 유효한 기존 singleton은 보존하고, 명시적인 게시 API는 기존 구성을 덮어쓰지 않는다. 초기화 실패는 공통 `SimulationFatalError`로 기록하며 이번 게시 호출이 만들다 실패한 엔티티만 회수한다. 게시한 정의는 World 수명 동안 읽기 전용이다.

[설정 파서](../../Assets/Scripts/Config/StartingItemConfigLoader.cs) / [초기화](../../Assets/Scripts/Systems/Initialization/StartingItemConfigInitializationSystem.cs)

## 소유자와 공개 순서

| 시점 | 소유자와 책임 |
| --- | --- |
| 제품 시작 대기 | [게임 저장과 시작 진입](GameSaveAndStartup.md)의 `GameSessionStartPending`이 있는 동안 초기 청크/주 시설·지급 요청을 접수하지 않고 GameSimulationGroup도 실행하지 않는다. 초기 설정과 SubScene 프리팹 DB 준비는 계속한다. |
| Initialization 마지막 | GameBootstrapInitializationSystem이 필수 설정/4종 DB Ready/드론 설정을 기다린 뒤 GameBootstrapRequest를 한 번 접수한다. 준비 지연은 다음 Initialization에서 기다리고 기존 Fatal 뒤에는 접수하지 않는다. |
| 접수 순번 | BuildingPlacementRequestUtility.ReserveSpawnStamp가 기존 World 접수번호/현재 Tick으로 불변 PlacementStamp를 발급한다. 별도 초기화 번호 원본은 없다. 공개 전 재진입은 기존 요청을 보존하고 번호를 추가 소비하지 않는다. |
| Building StateApply | GameBootstrapApplySystem의 단일 Burst Job이 EndCommand 이후 현재 건물/현장과 기존 수명주기가 같은 EndBuilding에 기록할 직접 Spawn 요청을 확인한다. 새 주 시설의 전체 슬롯 계획은 Job 수명의 임시 Native 자료다. |
| 같은 EndBuilding | 주 시설 구성과 슬롯별 초기 수량, GameBootstrapState와 요청 소비를 같은 ECB에 기록한다. |
| Drone와 Synchronization | EndBuilding에 공개된 주 시설과 드론 수량은 기존 정거장 망과 수요 기반 자동 출고 입력이 된다. 최종 ECS 원본에서 기존 건물/아이템/전력 연결/정거장 공간 인덱스를 재구축한다. |
| 다음 Power 이후 | 새 주 시설의 전력 참여는 기존 다음 틱 규칙이다. 부트스트랩이 망/공급/충전량을 직접 작성하지 않는다. |

GameBootstrapRequest는 IRequestComponent를 구현한 독립 일회성 요청이며 초기화만 만들고 Apply가 소비한다. GameBootstrapState는 MainFacility Entity를 가진 별도 World 수명 기록이다. 새 게임은 시설/초기 지급과 함께 EndBuilding에 공개한다. 불러오기는 저장한 주 시설과 슬롯을 복원한 뒤 공개 전 World에 이 기록을 구성하고 두 부트스트랩을 비활성화한다. 지급 잔량/설정/재고 원본과 구분한다. 새 게임 초기화의 재진입은 이 기록을 확인하며 수량 비교로 지급 여부를 재추정하지 않는다.

요청/기록/건물/미공개 Spawn/위치가 있는 아이템 후보 목록은 비동기 수집 Job 의존성 뒤에 읽는다. 소비 Job과 종료 ECB producer를 연결하고 임시 목록은 Job 완료 후 해제한다. 프레임 간 별도 공간 캐시나 새로운 인덱스/Fence는 없다.

## 구성과 슬롯

초기 지급은 주 시설의 슬롯에 품목과 수량을 기록해 EndBuilding에 공개한다. 드론 시작 지급도 Drone 수량이다. [수량 원본](ItemInventory.md)


현재 MainFacility 설정의 3×3/일반 50+드론 전용 5슬롯/기초 발전 40/자기 셀 공급/연결 범위 8을 재사용한다. 공통 생성이 파괴 불가/저장/정거장/발전/소비/가상 전신주 역할을 부착하며 별도 시설을 추가하지 않는다. 초기 주 시설을 만드는 데 설정의 건설 자재를 차감하거나 공사 현장을 만들지 않는다.

현재 시작 목록은 일반 4품목 각 30개와 드론 10개다. 일반 품목은 일반 슬롯만 사용하고 드론은 기존 StationStorageUtility의 전용 우선/일반 공유 규칙을 사용한다. 일반 품목의 공간부터 계산해 정의 행 순서 때문에 드론이 일반 슬롯을 먼저 점유하지 않게 한다. 현재 기본 목록은 일반 4슬롯과 드론 전용 1슬롯을 사용한다.

드론 지급분은 전용 슬롯의 Drone 수량이다. 실제 수요가 있으면 정거장 Lifecycle이 재고를 차감해 새 완충 수행자를 생성한다.

## 실패와 실행 근거

초기 접수의 실패는 기존 즉시 초기화 Fatal을 사용한다. Apply의 충돌/보관 부족/무효 기록 등은 기존 EndBuilding Fatal을 기록하며 다음 게임 틱을 차단한다. 현재 틱 전체 rollback이나 같은 실패 World의 자동 재시도/시설 재생성은 없다. 거부 시 기존 건물/현장/자원/재고를 지우지 않는다.

GameBootstrapTests는 실제 GameSimulation 계층과 공통 Init/Spawn/Power/Drone/Commit/Sync를 실행한다. 설정은 현재 BuildingConfig/StartingItemConfig와 드론 설정을 사용하고 프리팹 DB/나머지 월드 전제는 통제된 fixture 입력이다. 테스트가 주 시설이나 지급 실물을 대신 생성하지 않으며 경로/도착/공급/행동 성공 결과를 주입하지 않는다. 충돌 사례의 기존 건물/현장은 정상 기존 API로 준비한다.

이번 보완 전에는 C# 컴파일 오류 없음/최신 runtime 및 Editor DLL과 GameBootstrapTests 23/23 및 기존 관련 선택 111/111을 확인했다. 기존 회귀는 Phase7PlacementCommandTests 24개/Phase7BuildingLifecycleTests 11개/StartingItemConfigurationTests 37개/DroneStationLifecycleTests 20개/DroneChargingTests 19개다. 중복 없는 최종 선택 검증은 134/134이며 실패/생략/불확정 0이다. 같은 11개 회귀의 재실행과 수정 전 실패는 최종 통과 수에 중복 합산하지 않는다. Unity 6000.4.11f1/Pipeline 연결 Editor에서 실행했으며 실제 V2 저장 장면/SubScene/Baker/제품 입력/Play Mode/Player/성능 검증은 포함하지 않는다.

독립 검수에서 공통 생성기가 생성 없이 소비하는 None/ConstructionSite와 명시 footprint 불일치 요청을 Bootstrap이 점유로 오인하는 경계 문제를 보완했다. 기존 직접 Spawn의 거부/소비 계약은 유지하고 실제 유효 Spawn 충돌만 차단한다. 같은 기존 API를 사용하는 회귀 4개가 수정 전 4/4 실패하고 수정 후 모두 통과했다. 보존된 근거는 Logs/Task922/owner-fix-red-result.json과 owner-final-test-summary.json이다.

[이전 초기 지급 검수 이력](../Development/V2DomainVerificationHistory.md#초기-지급-검수)
