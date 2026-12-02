# 연구 설정과 상태 계약

현재 보관과 인계의 수량 원본 및 공개 경계는 [아이템 수량 보관 계약](../../Specifications/ItemInventory.md)을 따른다. 아래 실물 참조 기반 실행 기록은 해당 버전의 검증 범위다.


게임 규칙은 [연구건물 명세](../../Specifications/ResearchBuilding.md)를 따른다. 이 문서는 현재 ECS 소유권/입력 검증/게시 경계를 설명한다.

## 현재 구현 경계

불러오기에서는 공개 전 World에서 선택/진척/완료와 시설 주기 및 회수 슬롯을 복원하고, 기존 완료 보상 유틸리티로 해금과 보너스를 구성한다. 연구 고정 입력 슬롯은 Preparation과 복원이 같은 슬롯 구성 함수를 사용한다. [저장 명세](../../Specifications/GameSaveAndStartup.md)

`ResearchConfigInitializationSystem`은 Initialization에서 Building/Item/Recipe 설정 뒤 한 번 실행한다. 관리형 Resources/JSON/그래프 검증을 마친 뒤 Registry/정의/빈 전역 상태를 즉시 게시한다. 실행 중 설정 교체/재로드는 지원하지 않는다. 시스템을 제거해도 데이터는 남고 World가 버퍼를 해제한다. 프레임마다 관리형 정의를 복사하거나 로더를 조회하지 않는다.

선택/변경은 Command/EndCommand, 작업/입고 자격은 Preparation, 공급 반영 실행 결정은 Building Decision, 선소비/전력 진행은 BuildingExecution, 전역 기여/완료/보상은 StateApply/EndBuilding이 담당한다. 회수 대기 재료는 연구건물의 슬롯 수량으로 유지하며 드론 인계 성공 시 실제 반출량을 차감한다. 건물 배치와 레시피 변경의 요청 처리에서 잠금을 검사하고 기존/신규 건물에 완료 보너스를 적용한다. 연구 트리와 상세, 연구건물 로컬 상태 UI의 Editor Play 범위는 C2-08/09 기록을 따른다. [연구와 작업 표시 명세](../../Specifications/ResearchAndTaskPresentation.md)

## 원본과 소유자

| 타입/필드 | 부착 위치 | 현재 Writer / 후속 소비자 |
| --- | --- | --- |
| `ResearchRegistry` | World 단일 설정 엔티티 | 초기화가 1회 생성. 별도 UI 전역 상태 없음 |
| `ResearchDefinitionElement` | Registry 버퍼 | 초기화만 게시. 정수 연구 ID/표시 이름/설명/양수 주기 수치와 같은 엔티티의 연속 범위 |
| `ResearchPrerequisiteElement` | Registry 버퍼 | 읽기 전용 연구 ID 참조. 선택 소유자가 모든 선행 완료를 검사할 입력 |
| `ResearchIngredientElement` | Registry 버퍼 | 읽기 전용 1주기 품목/수량. 실물/보관 관계와 구분 |
| `ResearchRewardElement` | Registry 버퍼 | 읽기 전용 완료 보상 원본. BuildingUnlock/RecipeUnlock/StatModifier의 대상 필드를 구분 |
| `ResearchInitialRecipeUnlockElement` | Registry 버퍼 | 초기 레시피 ID의 유일한 설정 원본 |
| `ResearchState.ActiveResearchId` | Registry 컴포넌트 | 선택 Command는 EndCommand에 공개하고 최소 완료 Apply는 EndBuilding에 비운다 |
| `ResearchProgressElement` | Registry 버퍼 | 새 Registry는 0/미완료이며 유효한 사전 등록 진척도는 보존. ResearchProgressApplySystem이 double 기여/완료/보상을 EndBuilding에 공개 |
| `ResearchCycleState` | 개별 연구건물 | 공통 생성은 빈 주기. Execution이 선소비/시간 진행, 선택은 EndCommand/전역 완료는 EndBuilding에 초기화 |
| `ResearchInputConfigured` | 연구건물 enableable gate | 최초 Preparation이 고정 슬롯을 구성한 뒤 enable. 빈 재료 정의도 준비 완료와 구분 |
| `ResearchWorkPreparation` | 연구건물 enableable 준비 | Preparation이 현재 정의/속도/신규 착수/진행 자격을 작성. 기존 PowerDemand 작성자가 읽음 |
| `ResearchDecision` | 연구건물 enableable 실행 결정 | Building Decision이 확정 공급을 읽어 실제 착수/진행/허용 전력 시간을 작성. Execution이 그대로 사용 |
| `ResearchInputLimitElement` | 연구건물 버퍼 | Preparation의 현재 품목별 최대 2주기 한도. 회수 대기/무선택 시 비워 입고 차단 |
| `ResearchRecoveryElement` | 연구건물 버퍼 | StorageSlotElement 슬롯의 회수 가능 품목·수량. 준비는 분류하고 픽업 성공량을 재고와 함께 차감 |
| `ResearchContributionElement` | 연구건물 버퍼 | Execution이 틱당 최대 한 완료를 기록. Apply가 집계하고 EndBuilding에 비워 중복 반영 방지 |
| `ResearchSelectionRequest` | 요청 엔티티 | Submit이 ID/접수 순번을 게시. Command가 읽고 EndCommand에 컴포넌트 제거 |
| `ResearchSelectionResult` | 같은 요청 엔티티 | Command가 개별 결과를 EndCommand에 공개. 외부 TryConsumeResult가 한 번 소비하고 엔티티 제거 |
| `ResearchSelectionRequestSequence` | World 단일 엔티티 | 접수 API만 양수 순번 증가. 연구 순서/연구 대기열과 구분 |
| `BuildingConfigElement.IsUnlocked / RequiredResearch` | 기존 건물 설정 | 초기 해금/필요 연구 원본 재사용. 연구 초기화/완료 Apply가 보상 BuildingId에 해당하는 행만 해금 |
| `RecipeConfigElement.IsUnlocked` | 기존 RecipeRegistry 버퍼 | 연구 초기화가 초기 목록/완료 원본으로 구성하고 완료 Apply가 해금. Command는 잠긴 변경을 기존 주기/재료 보존으로 거부하고 Preparation도 작업 자격을 차단 |
| `ResearchStatBonuses` | BuildingConfig 엔티티 | 건물 초기화는 0을 준비하고 연구 초기화가 완료 원본으로 재구성. 완료 Apply만 속도 보너스 합계를 EndBuilding에 누적. 소비자는 기본 속도를 보존하고 최종 속도를 계산 |

초기 레시피 목록과 완료 연구의 보상이 레시피 해금/성능 보상의 근거다. 정의를 완료 상태로 덮어쓰거나 별도 UI/건물별 전역 완료 목록을 만들지 않는다. 완료 Apply는 미완료에서 완료로 전환할 때만 보너스를 더한다. 초기화 재진입은 완료 원본에서 합계를 새로 구성하여 중복 누적하지 않는다.

## 완료 효과와 속도 소비

- 완료 진척도/활성 해제/주기 초기화/건물과 레시피 해금/전역 보너스는 하나의 EndBuilding ECB에서 공개한다. 건물 해금은 초기화가 검증한 BuildingId별 RequiredResearch와 보상의 양방향 관계를 사용한다. 다른 BuildingId의 연구 잠금은 유지한다.
- RecipeConfigElement의 정의 필드는 읽기 전용이고 IsUnlocked만 별도 수명 상태다. 새 선택의 잠금 검사는 슬롯/필터/진행도/재료를 변경하기 전에 수행한다. 레시피 0의 선택 해제는 그대로 허용한다. 신규 제작기는 기존처럼 레시피 미선택으로 생성한다.
- Miner/Crafter Execution은 기본 상태 속도와 전역 보너스로 진행량을 계산한다. Research Preparation은 Config 기본 속도에 보너스를 반영해 이번 틱 준비에 전달한다. Belt Decision은 기존 BeltInfo.Speed의 기본 속도와 현재 보너스로 이동 계획을 계산한다. 지하벨트 Decision은 별도 UndergroundBeltSpeed를 읽고 터널 내부에는 칸 이동 상한을 적용하지 않는다. 두 끝의 표면 이동은 일반 벨트의 한 틱 간격 상한을 지킨다. 벨트 원본/공간 인덱스의 속도를 반복 덮어쓰거나 건물마다 보너스 캐시를 두지 않는다.
- 작업 중 진행도는 유지하고 다음 틱 계산부터 새 속도를 사용한다. 전력 수요 Writer와 정격 소비/할당 확정 소비는 변경하지 않는다. 설정 게시 전에 전체 양수 보너스 합계로 각 역할의 속도가 유한한지 검증한다. 일반 BeltTransport만 최종 float 속도가 7.5를 초과하면 설정을 거부한다. 지하벨트의 전용 보너스는 터널 진행에 전부 적용하고, 입구/출구의 표면 이동만 실행에 사용할 이동량을 계산할 때 7.5칸/초까지 적용한다.
- GameSimulation 준비 gate는 BuildingConfig의 ResearchStatBonuses 준비도 확인한다. 개별 시스템의 RequireForUpdate도 같은 상태의 존재를 요구한다. 격리 테스트는 이 준비 상태와 허용할 레시피를 명시적으로 구성한다.

## 재료 준비/전력/기여 경계

- 공통 생성은 Storage0/빈 품목 슬롯/허용 목록/보관/회수/기여 버퍼와 비활성 준비 gate를 부착한다. 최초 Preparation은 전체 정의의 품목별 최대 2주기분을 ItemConfig.MaxStack으로 나눈 고정 슬롯을 구성한다. 슬롯 총합120 이내와 연구 속도 유한 양수는 설정 게시에서 확인한다. 선택이 바뀌어도 고정 입력 슬롯 배치를 유지한다.
- StorageFilter는 고정 슬롯이 보관할 수 있는 전체 연구 품목을 나타낸다. 현재 실제 입고 권위는 ResearchInputLimitElement이며 Reservation이 기존 보관량과 같은 틱 앞선 승인량을 합산해 정확한 2주기 한도를 검사한다. 회수 대기/무선택은 빈 한도로 입고를 차단한다. 일반 벨트 출고 쿼리는 연구건물을 제외한다.
- 준비는 전력 공급을 읽지 않고 재료 묶음/로컬 주기 자격을 만든다. 회수 대기분이 있으면 새 주기 착수/입고는 막고 유효한 기존 주기는 보존한다. 기존 BuildingPowerDemandPreparationSystem만 해당 BuildingId의 정격 소비량으로 수요/enable을 작성한다.
- Building Decision은 공급률과 `AllocatedEnergy`로 제한한 시간 및 실행 자격을 작성한다. Execution은 그 결정과 준비 속도를 사용하고, 신규 착수의 전체 재료를 확인한 뒤 `StorageSlotElement`에서 필요한 수량을 차감한다. 무전력에서는 신규 재료를 소비하지 않고 진행 시간을 보존한다. 틱당 한 주기만 완료하며 초과 시간이나 미사용 배정 전력을 이월하거나 환급하지 않는다.
- 완료 결과는 정의 ID/회당 진척도다. Apply의 단일 Burst Job이 현재 선택의 기여를 double로 합산하고 진척도/완료/선택 해제/Disabled 포함 주기 정리/결과 소비를 같은 EndBuilding에 공개한다. 같은 경계의 철거 대상에도 정리를 기록하므로 BuildingLifecycleApply보다 먼저 실행/ECB 등록하여 삭제 전 적용을 보장한다. 초과 진척도는 보존하며 같은 완료 전환에서 해금/성능 보상도 한 번 공개한다. 같은 틱 병렬 작업의 이미 소비한 재료를 되돌리거나 남은 진척도를 예약하지 않는다. 완료 후 미소비 보관품은 그대로 둔다.

## 건물 내부 자동 회수

- 준비는 현재 연구에 필요한 2주기분을 낮은 슬롯부터 남기고 초과 수량을 회수 버퍼에 분류한다. 회수 가능 드론/목적지/경로가 없으면 건물 안에서 계속 대기한다. 다음 선택에 다시 필요한 미인계품은 한도 내에서 재사용한다.
- DroneTaskDecision은 건물/품목별 기존 root가 없을 때 회수 수량의 StorageExport를 자동 생성한다. 일반 운반의 목표량/확보/경로/배정/행동/실제 납품 완료량과 EndSimulation 공개를 재사용한다. 취소 차단을 유지하면서 회수 대기분 범위의 새 명시 root는 허용한다. 유효한 기존/같은 틱 선행 root는 이동 중이거나 다른 양수 수량으로 재접수해도 최초 목표량을 보존해 Existing을 반환한다. 현재 회수량 상한은 새 root에만 적용하며 거부로 생성 차단을 해제하지 않는다. 연구 입력의 명시적인 반입/미소비품 반출도 허용한다. 명시 작업은 영역/목적으로 자동 회수 root와 구분하며 현재 연구 품목/2주기 한도/회수 대기 입고 중단을 준수한다. 자동 상대는 기존 일반 창고류만 사용한다. [정보/영역별 운반 계약](../../Specifications/BuildingInfoAndItemOperations.md)을 따른다.
- 일반 IsStorage 자격은 유지한다. 출발 자격, 재고 조회, 자동 출고 수요 및 최종 행동 자격에서 연구 회수 수량을 인정한다. 실제 픽업은 현재 슬롯의 품목/수량과 회수 허용량, 출발 예산을 검증한다. 드론 Lifecycle은 성공량을 재고와 회수 허용량에서 차감해 화물로 옮긴다.
- 회수분이 모두 반출돼도 같은 root의 화물이 이동 중이면 작업을 유지한다. 실제 납품/정산 뒤 회수 필요와 화물이 모두 사라지면 기존 무효화/종료 정리로 닫는다. 선택 변경으로 회수 필요가 사라진 미인계분도 같은 예약 반환/정리 경계를 따른다.

## 선택/변경 요청과 공개

- 외부는 시뮬레이션 실행 전 `ResearchSelectionRequestUtility.Submit`으로 접수한다. ID/Sequence 직접 수정이나 요청 컴포넌트 직접 생성은 지원하지 않는다. 순번 0/소진은 접수 전에 예외로 거부하며 순번을 되감지 않는다. Registry 준비 전 접수한 요청은 선택 시스템의 준비 gate에서 기다린다.
- Command의 단일 Burst Job은 Entity 쿼리/청크 순서 대신 World 접수 순번으로 정렬해 모든 요청을 처리한다. 초기화가 검증한 읽기 전용 정의/선행과 최신 완료 플래그를 읽으며 설정 전체를 재검증하지 않는다. 일시 완료 ID 맵/정렬 목록만 만들고 영속 캐시는 추가하지 않는다.
- 등록되지 않은 ID와 ID 0은 `RejectedUnknownResearch`, 미완료 선행은 `RejectedPrerequisites`, 완료 연구는 `RejectedCompleted`다. 정상 거부는 Fatal이 아니며 이전 유효 선택/로컬 주기를 변경하지 않는다. 별도 선택 해제/중단 기능은 없다.
- 현재 연구와 같은 ID는 `AlreadySelected`이며 무변경이다. 다른 유효 ID는 `Selected`다. 각 결과는 그 요청의 처리 결과이며 최종 활성 상태의 스냅샷이 아니다. 현재 선택은 `ResearchState`에서 읽는다.
- A 연구 중 B→A를 같은 틱에 요청해도 두 변경을 적용한 이력을 보존하여 로컬 주기를 초기화한다. 요청 사이에는 실제 연구 진행이 없으므로 초기화 기록은 배치당 한 번으로 충분하다. B→무효 C는 B를 유지한다. 이는 연구 예약 대기열이 아니며 완료 후 다음 연구를 자동 선택하지 않는다.
- 최종 활성 ID, Disabled를 포함한 모든 연구건물의 빈 로컬 상태, 요청 소비와 개별 결과는 같은 EndCommand에 공개한다. EndCommand 이전에는 기존 공개 상태를 유지하고 이후 같은 틱 Preparation부터 새 선택을 읽는다. 전역 `ResearchProgressElement`와 연구 정의, 보관 슬롯의 품목과 수량은 유지한다. 이미 소비한 재료는 반환하지 않는다.
- 두 비동기 Entity 목록의 준비 → 단일 처리 Job → 목록 해제 의존성을 `state.Dependency`와 EndCommand Producer로 등록한다. 현재 선택/로컬 초기화 원본을 메인 스레드에서 동기화해 미리 쓰지 않는다. 외부 `RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>`는 공개 전 false이며, 공개 후 결과를 반환하면서 엔티티를 제거한다. 소비하지 않은 결과는 World 수명까지 유지된다. [공통 결과 소비](../../../Assets/Scripts/Common/RequestResultUtility.cs).

## JSON과 검증

- 입력: 외부 [ResearchConfig.xml](../../../Tools/TableBuilder/Tables/ResearchConfig.xml)에서 생성한 `Assets/Resources/Config/ResearchConfig.json`. 루트의 `initiallyUnlockedRecipeIds`와 `researches`, 각 연구의 `prerequisiteIds`/`ingredients`/`rewards`는 명시적 배열이다. 빈 배열은 표현 가능하며 생략/null과 구분한다.
- 현재 임시 연구 4개/정의 순서를 보존한다. UI는 부모 DAG의 최대 깊이와 같은 깊이의 정의 순서로 자동 배치하며 좌표를 설정 입력으로 추가하지 않는다.
- JSON의 `researchId`와 `prerequisiteIds`는 구분 140의 정수다. Unity는 정의/선행/진행/선택 요청/건물 해금/UI에 같은 `int` ID를 사용하며 선택 없음과 빈 로컬 주기는 0으로 표현한다. 표시 이름/설명은 각각 `FixedString128Bytes`/`FixedString512Bytes` 한도다. 전체 ID는 유일하고 선행은 존재/비자기/비중복/비순환이어야 한다. 위상 검사는 호출 스택 깊이에 의존하지 않는다.
- 주기 시간/회당 진척도/필요 진척도는 유한 양수다. 재료는 설정된 실제 품목/중복 없는 양수 Int32 수량이며 2주기 수량도 Int32에 들어가야 한다. 문자열/소수 토큰을 정수로 보정하지 않는다.
- 건물 보상은 양수 `buildingId`를 사용하며 BuildingConfig의 정확한 ID와 해당 행의 RequiredResearch를 대조한다. 각 BuildingId의 RequiredResearch는 독립적이다. RequiredResearch가 0이 아닌 모든 ID 행에는 해당 연구 정의와 동일 ID 해금 보상이 있어야 한다. 초기 건물 해금의 중복 목록 `initiallyUnlockedBuildings`는 거부한다.
- 초기/보상 레시피 ID는 양수이며 현재 RecipeRegistry에 있어야 한다. 초기 목록 내 중복과 한 연구 안의 동일 해금 보상은 거부한다.
- 성능 보상 형식은 `{ "type": "StatModifier", "statKey": "MiningSpeed", "bonus": 0.10 }`이다. 키는 MiningSpeed/CraftingSpeed/BeltSpeed/ResearchSpeed/UndergroundBeltSpeed를 허용하며 유한 양수 보너스만 허용한다. 현재 연구 4개에는 성능 보상을 추가하지 않는다.
- 보상 종류와 다른 대상 payload, 미지원 종류/키/품목, 누락 참조, 공개 API 입력의 잘못된 버퍼 범위/고아 행을 거부한다. Item/Recipe/Building 설정 소유자의 전체 검증을 다시 수행하지 않고 연구가 참조하는 식별자를 확인한다.
- 전체 품목별 최대 2주기분의 고정 슬롯 합계가 MaxStorageSlots를 넘으면 게시 전에 거부한다. Registry/빌딩별 한도 차이를 조용히 줄이지 않는다.

## 게시/실패 수명

공개 `PublishConfig`는 기존 Registry가 있으면 입력 처리 전 거부한다. 관리형 파싱 결과는 호출자가 변경할 수 있으므로 공개 게시 경계에서도 전체 정의/참조를 검사한다. 검증 실패 전에는 구조를 변경하지 않으며 게시 도중 예외는 이번 호출이 만든 미완성 엔티티만 제거한다.

초기화는 유효한 사전 등록 Registry/전역 진행을 검증 후 그대로 보존한다. 중복 Registry/필수 버퍼 누락/무효 원본은 보존하고 공통 `SimulationFatalError`를 즉시 기록한다. 파일 누락/파싱/검증 실패도 같은 경로이며 부분 게시/기본값 대체/자동 재시도는 없다. Fatal은 기존 GameSimulation 시작 gate가 처리한다.

사전 등록 진척도는 유한 비음수이며 완료 플래그가 `Progress >= RequiredProgress`와 일치해야 한다. 활성 연구는 등록된 미완료 연구이고 모든 선행이 완료되어야 한다. 완료된 각 연구도 모든 선행이 완료되어야 하며 활성 ID가 비어 있어도 이를 검사한다. 모순 상태를 자동 완료/해제/보정하지 않고 원본 보존/Fatal로 처리한다. 유한한 초과 진척도는 유효한 완료 원본으로 보존한다.

## 검증 범위

`ResearchConfigurationTests`는 실제 Resources 설정의 게시/사전 등록 수명, 잘못된 ID/선행/참조/재료/보상, 공개 API와 같은 EndBuilding의 로컬 상태 부착을 검사한다. `ResearchSelectionTests`는 실제 접수 API/Command Job/EndCommand를 사용하여 공개 전후, 순번/반복/거부/선행 자격, A→B→A, 비활성 주기 초기화, 전역 진척도/보관 실물 보존과 결과 소비를 검사한다. 로컬 주기/완료/진척도는 통제된 입력이며 실제 연구 진행/전력/완료/UI/Play Mode/Player 검증과 구분한다. 최종 실행 통계는 Task 문서의 해당 작업 기록에 남긴다.

`ResearchProductionTests`는 통제된 공급 결과로 전체 묶음 소비/무전력/부분 공급/틱당 한 주기/동시 기여/비활성 주기 정리/정확한 입고 한도를 확인한다. `ResearchFullPipelineTests`는 제품 GameSimulation 계층의 실제 석탄 전력/연구 진행과 완료/벨트 입고/자동 출고/드론 이동 및 픽업/납품/회수 root 정리와 취소 후 명시 재생성을 실행한다. 설정/프리팹/초기 실물은 테스트 입력이며 저장 장면/Baker/제품 UI/Play/Player 증거가 아니다.

## 연구 표시 연결

활성 연구가 있고 철거 승인으로 PendingBuildingDemolition이 있는 동안은 준비 자격/수요가 차단되므로 UI 상태도 공급률보다 우선해 철거 대기/연구 중단으로 표시한다. 빈 주기와 진행 보존 중인 주기에 같은 규칙을 적용하며 전력 부족으로 표현하지 않는다. 이 조회는 주기/실물/공급 결과를 변경하지 않는다. ResearchProductionTests는 실제 철거 승인 Command/EndCommand와 공급 결과 초기화/연구 준비/실행을 거쳐 두 상태의 주기/재료 보존과 표시를 확인한다.

[연구/작업 표시 계약](../../Specifications/ResearchAndTaskPresentation.md)을 따른다. ResearchCycleResetResult는 새 Registry에 초기화되는 표시 전용 마지막 결과이며 선택 Command와 완료 Apply가 각 종료 경계에서 revision/사유를 갱신한다. 같은 연구 재선택은 갱신하지 않고 A→B→A의 실제 변경은 갱신한다. UI가 이미 지난 결과를 선택 진입 때 재생하지 않으며, 값이 없는 기존 유효 Registry는 게임 진행을 유지하고 초기화 사유 표시만 생략한다. 전역 선택은 기존 ResearchSelectionRequest/EndCommand 결과 경로이고 WorldUi 결과 소비자는 UI 소유 선택 결과만 한 번 소비한다. 상세 조회와 루트 변경은 연구 원본을 변경하지 않는다.

## 호출 안의 읽기 재사용

Research Preparation/Execution은 chunk마다 읽기 전용 Registry 버퍼를 처음 필요한 위치에서 취득해 공유한다. 엔티티별 활성/완료/재료/회수 판단과 enabled mask는 유지한다. Preparation은 기존 품목별 보관 수량 맵에 최대 보관량을 함께 담아 같은 품목의 요구량을 반복 검색하지 않는다. 실제 회수와 Execution의 재료 선소비는 슬롯 수량과 각자의 허용 조건을 확인한다.
