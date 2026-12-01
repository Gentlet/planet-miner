# PlanetMiner Architecture V2 - Implementation Tasks & Roadmap

> 현재 소스 대조 (2026-10-24): 현재 실행은 Command/EndCommand → Preparation → Power/EndPower → Building/EndBuilding → Drone → SimulationCommit/EndSimulation → Synchronization이다. 본문은 현재 구현 설명과 당시 완료/검증 기록을 구분한다. 개발 Phase 번호는 런타임 그룹 번호가 아니며, 현재 동작은 [AGENTS.md](../../AGENTS.md), 소스의 Writer/실행 순서와 [컴포넌트 계약](../CodeMemory/Components/README.md)을 기준으로 판단한다. 이번 전체 대조는 문서 정적 점검이며 새 Unity 실행 검증이 아니다.

> 이 문서는 초기 `Architecture V2 Plan_0.2.md`를 설계 배경으로 참고하는 구현 체크리스트다. 과거 계획/레거시 기능보다 이후 확정한 사용자 정책과 현재 소스를 우선한다.
> 
> **핵심 원칙**: 
> - 글로벌 네임스페이스 및 `V2` 접두사 배제 규칙 준수
> - 현재 런타임 순서(`Command → Preparation → Power → Building → Drone → Commit → Synchronization`)와 각 도메인의 Decision/Reservation/Execution/StateApply 책임 준수
> - 시뮬레이션 코어의 Unmanaged/Burst 호환 데이터 설계
> - `Consume-on-Apply` 수명주기 및 명확한 상태 소유권(State Owner) 확립

---

## 📊 전체 마일스톤 개요

```text
[Phase 0] Skeleton (실행 그룹 / 4종 프리팹 DB 준비 계약 구현)
   ↓
[Phase 1] Grid + Item (코어 / 아이템 프리팹 연결 구현)
   ↓
[Phase 2] Belt
   ↓
[Phase 3] Storage (코어 / 기본 건물 설정 로딩 구현)
   ↓
[Phase 4] Mining ───★ 코어·월드 로딩·광맥 생성·자원 스폰·바이옴 코드 구현 / 실제 바닥 렌더링은 10B.6
   ↓
[Phase 5] Crafter
   ↓
[Phase 6] Splitter / Merger
   ↓
[Phase 7] Construction Core (실제 드론 운반·철거 연결은 Phase 9)
   ↓
[Phase 8] Power Grid
   ↓
[Phase 9] Drone System ─── 정거장/생성/Identity/수용량/경로/이동/픽업/납품/귀환/충전 구현 / 시작 초기화와 추가 작업 유형 후속
   ↓
[Phase 10] 10A Research → 10B Input / UI / Presentation → 10C Integration / Performance
```

---

## 후속 Task 운영 기준

- 이 문서의 Phase 0~10은 개발 마일스톤이다. 현재 Command/Preparation/Power/Building/Drone/Commit/Synchronization 런타임 그룹과 구분한다.
- 기존 완료 Task의 체크와 당시 검증 기록은 보존하되 현재 설명은 최신 소스에 맞춘다. Phase 0~7의 기존 코어·설정/월드 연결 및 Phase 8 완료와 Phase 9~10의 미구현/부분 구현은 별도로 추적한다. 기존 코어의 완료 기록이 새 후속 Task의 완료를 뜻하지 않는다.
- `[x]`는 완료 범위의 기록, `[ ]`는 해당 Task의 남은 범위가 있다는 뜻이다. 각 `현재 진행`에 적힌 대조 날짜와 코드 확인·부분 구현·자료/계약 기반·실행 미확인을 함께 읽는다. 초기 문서 대조에서는 새로 컴파일·테스트·Play Mode·Profiler를 실행하지 않았다. 후속 Task의 새 컴파일/선택 EditMode는 해당 완료·검증 절에 별도로 기록하며 기존 성공 건수와 현재 전체 프로젝트 통과 수로 합산하지 않는다.
- 각 Task는 **선행 조건 / 구현 범위·상태 소유자 / 후속 연결 / 검증 / 완료 기준**을 기록한다. 작업 번호보다 명시된 의존성을 우선한다.
- Task는 구현·검증 단위다. Task마다 새 시스템이나 상태 소유자를 만들지 않으며 기존 V2 컴포넌트·소유권 경계·공간 인덱스를 재사용한다. 아래의 소유자 표현은 책임을 나타내며 새 클래스명을 확정하는 것은 아니다.
- 각 Task에서 정상·실패 경로와 관련 불변식을 함께 검증한다. 마지막 통합 Task는 도메인 간 상호작용과 부하를 검증하며, 최초의 오류 처리 검증 단계로 사용하지 않는다.
- 그룹 순서와 ECB 재생 시점을 검증하는 테스트는 실제 `GameSimulationGroup` 실행을 사용한다. 테스트 편의를 위한 추가 Playback으로 실제 프레임 경계를 바꾸지 않는다.
- 승인된 예약 정책에서 함께 성공해야 하는 상태 변경은 하나의 원자적 작업으로 유지한다. 획득과 해제·완료·복구를 나누되 반쪽 예약을 성공 상태로 게시하지 않는다. 이 원칙을 이유로 현재 제공하지 않는 실물 선점이나 목적지 영속 예약을 새로 만들지 않는다.
- C#·에셋 변경 시 관련 컴파일과 범위에 맞는 검증을 수행한다. 컴파일/EditMode, 실제 플레이·입력·시각 결과, 성능 측정의 증거를 구분한다. 수동 작동 검증은 사용자가 수행하며, 별도 요청 없이 Play Mode 검증을 자동 실행하지 않는다.

### 현재 진행 상태

- 최상위 Task는 **93개 / 완료 93개 / 미완료 0개**다. 기존 완료 기록 49개에 Task 8.1~8.7과 Task 9.1/9.2/9.3.1/9.3/9.4/9.5/9.6/9.7/9.8/9.9/9.10/9.11/9.12/9.13/9.14/9.15/9.16/9.17/9.18/9.19/9.20/9.21/9.22와 Task 10A.1/10A.2/10A.3/10A.4와 Task 10B.1~10B.6과 Task 10C.1~10C.4의 완료 범위를 반영했다. 일반 운반 중재/종료/통합 선택/배정 공개, 실제 경로/이동/거리 소비/관측/도착/최소 비상 귀환과 자동 픽업/납품/실제 완료량을 구현했다. 정상 귀환 중 재배차/자동 정박/수납/수요 기반 출고도 연결했다. 전력 충전과 다음 틱 재배차/수납도 연결했다. 9.15는 현재 네 종류의 진행 중 취소와 기존 실패 정산을 연결했다. 9.16은 자동 안전 방출/표시 기반 회수를 연결했다. 9.17은 일반 건물의 승인 중단/드론 확인/건물 결과/취소와 반환 회수를 연결했다. 9.18은 일반 바닥의 단일/일회 범위 회수와 벨트 제외를 연결했다. 9.19는 정거장 준비/전원 도착 공간 예약/실제 이관과 최종 철거 확인을 연결했다. 9.20은 통제된 실제 GameSimulation의 공사 취소/완공/공간 경쟁/철거/생산/충전 통합 8개와 10/50/100 드론의 각 2,000틱 정산 검증을 완료했다. 9.21은 시작 아이템 정의의 엄격한 검증/1회 게시와 빈 목록/사전 등록/공통 Fatal 계약을, 9.22는 새 World 주 시설/실물 지급의 단일 부트스트랩을 연결했다. 실제 저장 장면/제품 시작 흐름은 10C.2의 Editor Play에서 확인했다.
- Phase 0~7의 코어/설정/월드 연결과 Phase 8의 전력/석탄/Miner/Crafter 연결은 구현되어 있다. Task 9.1은 상태 전이/Lifecycle Owner의 문서 계약 완료, 9.2는 정거장 망, 9.3.1은 드론 DB/생성 초기화, 9.3은 같은 Entity의 Activate/Dock/Store와 수용량/공통 적재량/최대 배터리 초기화까지 완료했다. 9.10의 실제 이동/경로 평가/지속 관측/도착과 최소 비상 귀환, 9.11의 자동 픽업과 9.12의 정상 자동 납품/실제 완료량도 연결했다. 9.13은 정상 귀환/자동 정거장 전환과 수요 기반 출고까지 연결했다. 9.14는 전력 충전과 다음 틱 재배차/수납을 연결했다. 9.22에서 주 시설/초기지급의 ECS 자동 시작 경로를 구현했다. 10A.1은 연구 정의 검증/게시와 전역/로컬 상태의 데이터 소유권을 준비했다. 10A.2는 연구 선택/변경과 로컬 초기화의 EndCommand 공개를 연결했다. 10A.3은 연구 재료/전력 진행/최소 완료와 내부 자동 회수를 연결했다. 10A.4는 완료 보상/건물과 레시피 해금/네 속도 보너스의 기존 및 신규 건물 적용을 연결했다. 연구/작업 및 정보 UI를 연결했다. 저장 장면의 시작 흐름과 해당 UI 조작은 10C.2에서 확인했다.
- 2026-11-21 사용자가 Task 10B.3~10B.6의 완료 근거로 기존 10C.2 Editor Play 결과를 채택했다. 저장된 V2 Test Scene에서 합성 입력, 화면 캡처, ECS 관측으로 C2-07~C2-10을 검증했다. 사용자별 조작감은 [직접 확인 목록](V2%20Editor%20Play%20Results.md#사용자-직접-확인-목록)에 별도로 기록할 수 있다.
- Task 10C.1의 기능 대응과 근거 대조, 10C.2의 Editor Play 통합 실행, 10C.3의 Windows Player 대표 부하 측정을 완료했다. 10C.4는 드론 이동 판단과 작업 후보 조회의 최적화를 적용하고 Windows Player 전후 비교를 완료했다. [V2 기능 대응 및 실행 증거 대조](V2%20Porting%20Evidence%20and%20Acceptance.md)
- 과거 실행 근거는 범위별 별도 기록이다. 전력 Writer 경계 정리의 174/174, Task 9.2의 99/99, Task 9.3.1의 56/56, Task 9.3 초기 구현의 340/340과 후속 Burst Job 분리의 119/119를 합산하지 않는다. 상세 근거와 한계는 해당 Task/명세 및 아래 변경 이력을 따른다. 2026-10-24 Task 9.4의 컴파일/관련 선택 EditMode 155/155은 이번 구현의 별도 기록이며 문서 전체 대조/전체 제품 실행 증거와 구분한다. 이 과거 기록의 Play Mode/Player/대표 Profiler 검증은 미수행이며 9.20의 통제된 ECS 틱 진단 측정과 구분한다.
- 기존 `DroneLifecycleIntegrationTests` 6개는 수행자/관측/경로 결과/행동 신호를 제공하는 경계 회귀다. 신규 `DroneFullPipelineTests`의 실제 자동 이동/인계/충전/공사 통합과 구분한다. 두 검증 모두 실제 전체 장면 표시/Baker/제품 시작 흐름의 완료 증거는 아니다.
- 다음 제품 연결은 완료된 생성/정거장/전환/[공통 설정 초기화](../Specifications/DroneCapacityInitializationPlan.md)/Task 9.22 ECS 부트스트랩을 재사용한다. 9.10의 관측/경로/이동/도착과 9.11/9.12의 자동 픽업/납품 Producer와 실제 완료량을 재사용한다. 9.13의 정상 귀환/정거장 전환/수요 기반 자동 출고와 9.14의 전력 충전/재배차도 재사용한다. 실제 저장 장면/사용자 시작 흐름은 Task 10C.2의 Editor Play 근거를 따른다. 이미 완료된 공통 적재량/시작 지급 정의 초기화를 미확정 선행으로 되돌리지 않는다.

### 확정 정책과 아직 결정하지 않은 범위

- 플레이어가 지정하는 숫자/수동 드론 작업 우선순위는 기획에서 제외한다. 우선순위 필드/변경 명령/UI를 추가하거나 Task 9.8의 후속 기능으로 다시 열지 않는다. 미사용 `DroneConfig.json.defaultTaskPriority`는 Task 9.4에서 제거했다. 일시 중단/재개 명령도 기획에서 제외한다.
- 자동 선택은 적재품 재배정 우선, 공급 선두 PlacementStamp→CreationSequence, 회수/일반 반입/일반 반출 선두 CreationSequence, 두 선두 간 CreationSequence 비교를 적용한다. 공급원/목적지의 실제 이동거리 규칙과 별개이며 상세 기준은 [건설/드론 명세](../Specifications/ConstructionAndDroneSupply.md#작업-생성과-배정-우선순위)를 따른다.
- Task 9.4는 생성/취소만 지원하고 같은 요청 키의 취소 뒤 자동 재생성을 막으며 유효한 명시적 생성으로 다시 허용한다. 접수 순서로 처리하고 중복은 기존 Task를 반환한다. Task 9.15에서 Open/실행 중인 Closed root의 취소를 허용하며 같은 틱의 미수행 이동/인계보다 우선 정산한다.
- 레거시 검토는 과거 동작의 참고다. 확정된 제외 사항을 다시 선택지로 올리지 않으며, 연구의 벨트 자동 투입/명시적 일회성 드론 반입과 입력 반출/전역 진척 보존 등은 [연구 명세](../Specifications/ResearchBuilding.md)의 확정 계약을 따른다.

### 도메인 착수 시 이식 범위 대조

여기서 **미이식 기능 목록**은 기존 게임 기능 중 현재 V2 코드 또는 Task에 연결되지 않은 기능을 확인하는 목록이다. 새 기능을 추가하거나, 전체 프로젝트 조사를 모든 작업의 선행 조건으로 만드는 절차가 아니다.

- 각 도메인 착수 시 관련 기존 소스·설정·상세 문서만 대조한다. 레거시 문서는 탐색 자료로 사용하고 실제 동작은 원본 코드로 확인한다.
- 누락을 발견하면 `기존 기능 / 확인 근거 / 현재 V2 대응 / 담당 Task / 확인이 필요한 규칙`을 해당 Phase에 기록한다. 구현 필요성이 확인된 범위만 명시적인 하위 Task로 추가한다.
- 아래 담당표는 시작 시설/프리팹 Authoring/설정/월드/자원 기능의 담당 범위를 보여준다. 이미 완료된 기반은 재사용하고 새로 확인한 누락만 해당 미완료 Task에 연결한다. 실제 구현·이식 여부는 해당 Task의 검증으로 확인한다.
- 새 게임 규칙이 필요하거나 기존 규칙이 불명확하면 해당 선택지를 확인한 뒤 구현한다. 범위 대조 자체를 이유로 기존 동작을 변경하지 않는다.
- Task 10C.1의 [최종 대응 및 증거 대조](V2%20Porting%20Evidence%20and%20Acceptance.md)는 위 담당표를 기반으로 현재 소스와 검증 기록, 10C.2 실제 확인 항목을 연결한다.

2026-10-12 레거시 CodeMemory 정리에서 미이식 게임 동작만 아래 관련 Task의 검토 항목으로 보존했다. 현재 원본·소유권·프레임 계약은 AGENTS와 컴포넌트 문서를 우선하고, 연구의 확정 규칙은 연구 명세를 따른다. 레거시 검토 항목은 기존 동작의 확인 자료이며 현재 V2의 지원 기능·정책 확정·구현 승인·실행 성공을 뜻하지 않는다. 상충하는 규칙은 선택지를 확인한 뒤 구현하고 과거 심볼·캐시·예약·partial 시스템을 그대로 복제하지 않는다.

### 기존 기능의 담당 Task와 연결 범위

| 기능 | 구현 담당 Task | 실행·표시 연결 |
| --- | --- | --- |
| 게임 시작 초기화·초기 지급 | Task 9.21 설정 로딩, Task 9.22 주 시설·전력·정거장·초기 지급 구성 | Task 10C.2 실제 시작 흐름 검증 |
| 초기·카메라 주변 청크 로딩 | Task 4.5 초기 영역 설정, Task 4.6 청크 요청·초기 로딩 | Task 10B.5 카메라 기반 로딩 |
| 광맥 생성·자원 스폰 | Task 4.5 설정, Task 4.7 생성, Task 4.8 자원 베이킹·스폰 | Task 10B.5·10C.2 월드 확장·실행 검증 |
| 바닥·바이옴 생성 및 렌더링 | Task 4.9 바닥 설정·바이옴 생성 | Task 10B.6 청크 바닥 렌더링 |
| Authoring·프리팹 DB·렌더 엔티티 생성 | Task 0.6 공통 계약, Task 1.7 아이템, Task 4.8 자원, Task 7.3.1 건물, Task 9.3.1 드론 | 각 생성 소유자의 스폰 경로 및 Task 10C.2 |
| 기본 건물·시작·월드 설정 연결 | Task 3.5 기본 건물, Task 4.5 월드·자원, Task 4.9 바닥, Task 9.21 초기 지급 | 기존 레시피·스택 로더 재사용; 공사·전력·드론·연구 설정은 각 도메인 Task에서 처리 |

위 표는 담당 배정이며 완료 목록이 아니다. 월드·자원 기반은 Phase 4, 실제 건물·드론 생성 연결은 해당 도메인, 입력·바닥 표시는 10B에서 구현한다. 주 시설의 전체 초기화는 전력·드론 기반이 갖춰진 Task 9.22에서 완료한다.

### 기존 구현의 보완 검증

다음 항목은 이전 정적 점검 및 개선 피드백에서 발견된 검증 공백과 아키텍처 불변식 준수 여부를 추적·반영한 기록이다. 완료된 원본 피드백 문서는 정리했으며, 남은 성능 검토는 Task 10C.3~10C.4에서 추적한다. 아래 완료 표시와 실행 수치는 당시 범위이며 현재 구조의 새 실행 결과가 아니다.

- [x] **보완 검증 F1: Crafter의 실제 Group / ECB 순서 검증**
  - 선행 조건: 현재 Crafter·Item lifecycle·StateApply 실행 순서 확인.
  - 구현 범위/상태 소유자: CrafterStateDecision으로 BuildingDecisionGroup과 BuildingStateApplyGroup을 분리한다. 현재 전력 외 작업 자격은 Preparation이 작성하고, ProductResult는 ItemLifecycleApplySystem이 소비하여 EndBuilding에 아이템/소유 버퍼를 공개한다. 아래 테스트 수치는 당시 검증 기록이다.
  - 후속 연결: Phase 6 생산물 출력 통합, Phase 8 전력 기반 제작, Phase 10A 연구의 재료 소비 검증.
  - 검증: 테스트 내부 임의의 추가 ECB 재생 없이 `Phase5CrafterExecutionTests` (Test01~Test08) 전수 통과 확인.
  - 완료 기준: 실제 프레임 경계에서 소유권·요청 수명주기 불변식을 만족하고 관련 회귀 테스트가 통과한다.

- [x] **보완 검증 F2: Crafter 레시피 해제·변경 경계 검증**
  - 선행 조건: 현재 레시피 변경 및 `StorageFilter` 계약 확인.
  - 구현 범위·상태 소유자: `CrafterRecipeCommandSystem`을 구축하여 `CommandGroup`에서 레시피 변경 및 `StorageFilter`를 원자적으로 갱신. 변경 시 잔여 재료의 Byproduct 버퍼(Slot 1+) 이관 및 `WaitingForByproductOutput` 상태 진입을 통해 불일치 재료 입고 원천 차단.
  - 후속 연결: Task 10B.3 제작기 설정 UI.
  - 검증: `Phase5RecipeChangePipelineTests` (Test01~Test02)를 통해 레시피 변경 직후 같은 프레임 입고 차단 및 버퍼 비움 후 복귀 전수 통과 확인.
  - 완료 기준: 확인된 레시피 변경 규칙과 필터 동작이 일치하고 아이템 유실·중복이 없다.

- [x] **보완 검증 F3: DestroyItemRequest 발행 전 Owner Buffer 선제거 계약 및 Invariant 검증 (피드백 6)**
  - 선행 조건: `DestroyItemRequest` 수명주기 및 `StoredItemElement`/`ProductItemElement` 소유권 계약 확인.
  - 구현 범위·상태 소유자: 아이템 파괴를 유발하는 시스템(Crafter, 철거, 연구 등)이 `DestroyItemRequest`를 활성화하기 전 소유 버퍼에서 해당 엔티티를 반드시 선제거(`RemoveAt`)하도록 Producer 책임 확정.
  - 후속 연결: Phase 7 Construction 철거, Phase 9 Drone 화물 소비, Phase 10 Research 소비.
  - 검증: 버퍼 미제거 채 엔티티 파괴 시 `WorldInvariantValidationSystem`이 Fail-Fast로 감출하도록 구현. `Phase1ItemIntegrationTests` (Test11, Test12) 통과.
  - 완료 기준: 댕글링 엔티티 참조 방지 및 버퍼-파괴 수명주기 불변식을 보장한다.

- [x] **보완 검증 F4: Simulation DeltaTime 정책 일원화 및 상한 클램핑 검증 (피드백 7)**
  - 선행 조건: `GameConstants.MaxSimulationDeltaTime` (0.1f) 공통 상수 확인.
  - 구현 범위·상태 소유자: Belt, Crafter에 이어 `MinerExecutionSystem`에도 `math.min(dt, 0.1f)` 클램핑을 일원화 적용하여 프레임 hitch 발생 시 도메인 간 시뮬레이션 시간 왜곡 방지.
  - 후속 연결: Phase 8 Power, Phase 9 Drone 이동/충전 파이프라인.
  - 검증: `Phase4MinerPipelineTests`에 대형 DeltaTime 입력 시 진행도 0.1f 제한 검증(`Test10`) 통과.
  - 완료 기준: 모든 시뮬레이션 시스템이 단일 DeltaTime 정책을 준수한다.

- [x] **보완 검증 F5: MaxStorageSlots 제한 실제 강제 및 Invariant 검증 (피드백 8)**
  - 선행 조건: `GameConstants.MaxStorageSlots = 120` 제약 확인.
  - 구현 범위·상태 소유자: 조용한 clamp로 인한 데이터 오염을 방지하기 위해 `WorldInvariantValidationSystem`에서 `Storage.SlotCount <= 0 || Storage.SlotCount > MaxStorageSlots`를 직접 검사하여 조기 감출(Fail-Fast). Burst 안전망(Reservation 클램프)은 보조 유지.
  - 후속 연결: Phase 3 기본 건물 설정 로딩, Task 7.3 건물 초기화.
  - 검증: `Phase3StorageComponentTests`에 상한 초과(200), 하한 위반(0), 경계값 정상(120) 검증 테스트 3종(`Test04`, `Test05`, `Test06`) 통과.
  - 완료 기준: 저장소 슬롯 경계값 위반이 조기에 탐지되고 메모리 오염을 차단한다.

- [x] **보완 검증 F6: BuildingSpatialIndex 동적 용량 확장 및 전수 인덱싱 검증 (피드백 10)**
  - 선행 조건: `BuildingSpatialIndex` NativeParallelHashMap<int2, BuildingInfo> 구조 확인.
  - 구현 범위·상태 소유자: 기본 용량(1024)을 초과하는 대규모/다중 타일 건물 배치 시 인덱스 동적 용량 확장 알고리즘 개선.
  - 후속 연결: Phase 7 Construction Core 대규모 배치.
  - 검증: `Phase3BuildingSpatialIndexTests`에 3x3 건물 150개(총 1350타일) 생성 시 동적 용량 확장 및 전수 인덱싱 검증(`Test05`) 통과.
  - 완료 기준: 대규모 타일 건물 등록 시 공간 인덱스 용량 부족으로 인한 누락이 없다.

- [x] **보완 검증 F7: SpawnItemRequest의 ItemSpawnDestination 목적지 명시 (피드백 5)**
  - 선행 조건: `SpawnItemRequest`의 `TargetOwner` 버퍼 중복 모호성 확인.
  - 구현 범위·상태 소유자: `ItemSpawnDestination` (World, Storage, Product) enum 정의 및 요청 시 목적지 명시 확정.
  - 후속 연결: Phase 7 공사 자재 스폰, Phase 9 드론 아이템 스폰, Save/Load.
  - 완료 기준: 스폰 요청 대상 버퍼 우선순위 모호성이 제거되고 의도한 버퍼/월드로 정확히 배정된다.

- [x] **보완 검증 F8: Crafter 다중 부산물 처리 통일 및 All-or-Nothing 출력 검증 (피드백 3)**
  - 선행 조건: 현재 RecipeRegistry의 RecipeOutputElement 버퍼와 다중 출력 모델 확인.
  - 구현 범위·상태 소유자: Crafter가 단일 부산물이 아닌 다중 부산물 전체를 순회 처리하도록 계약을 확정하고, 하나의 부산물 슬롯이라도 만석이면 배출을 대기하는 All-or-Nothing 정책 적용.
  - 후속 연결: Phase 6 Splitter/Merger 복합 부산물 물류 처리.
  - 검증: `Phase5CrafterExecutionTests` (`Test07`, `Test08`)를 통해 다중 부산물 슬롯별 배출 및 All-or-Nothing 백프레셔 검증 통과.
  - 완료 기준: 레시피 정의와 런타임 부산물 배출 동작이 완전히 일치한다.

---

## 🧱 [Phase 0] Architecture Skeleton 구축 (기반 뼈대)

- [x] **Task 0.1: 레거시 코드 완전 백업 및 작업 공간 격리**
  - 현재 진행(2026-10-12): **당시 작업 기록 유지**. 현재 프로젝트 루트와 부모의 `Backup Scripts/`는 없으며 다른 백업 위치·Git 복구 경로는 이번 소스 대조에서 확인하지 않았다. 아래 체크를 현재 백업 폴더 존재 보장으로 읽지 않는다.
  - [x] `Assets/Scripts`, `Assets/Editor`, `Assets/UI`를 `Backup Scripts/` 폴더로 이동하여 컴파일 에러 없는 클린 상태 확보
  - [x] 신규 `Assets/Scripts/Phases/` 폴더 구성
- [x] **Task 0.2: 실행 Group 정의 및 전력/건물/드론 도메인 분리**
  - 현재 진행(2026-10-24 소스 대조): **코드 구현 확인**. 초기 전역 6페이즈에서 Preparation/Power를 포함한 현재 도메인 그룹으로 바뀌었으며 이번에는 속성·부모/순서 선언을 확인했다. 새 실행 검증은 하지 않았다.
  - [x] `CommandGroup`과 마지막 `EndCommandEntityCommandBufferSystem`
  - [x] `SimulationPreparationGroup`의 작업 자격/수요 준비
  - [x] `PowerSimulationGroup` 내부 Decision/Reservation/Execution/StateApply와 마지막 `EndPowerEntityCommandBufferSystem`
  - [x] `BuildingSimulationGroup` 내부 Decision/Reservation/Execution/StateApply와 마지막 EndBuilding
  - [x] `DroneSimulationGroup` 내부 Decision/Reservation/Execution/StateApply
  - [x] `SimulationCommitGroup`과 마지막 EndSimulation
  - [x] 최상위 마지막 `SynchronizationGroup`, 내부 마지막 WorldInvariantValidation
- [x] **Task 0.3: 최상위 시뮬레이션 그룹 구축 및 정렬**
  - [x] `GameSimulationGroup`을 Unity의 `SimulationSystemGroup` 내에 등록
  - [x] 현재 그룹 순서는 Command/EndCommand → Preparation → Power/EndPower → Building/EndBuilding → Drone → SimulationCommit/EndSimulation → Synchronization이다. GameSimulationGroup은 DB/필수 설정/Fatal을 틱 시작에 검사하고 Power의 RemainingDomains 오류는 EndPower 뒤 이번 틱 Building/Drone도 차단한다. 그룹 순서와 Job/Fence 완료는 별개다.
- [x] **Task 0.4: Invariant Validation (데이터 무결성 검증) 프레임워크 뼈대 구축**
  - [x] `WorldInvariantValidationSystem` 생성 (Editor/Development 빌드 전용)
  - [x] 데이터 불일치/고아 엔티티 탐지 시 `Logs/InvariantErrors/` 파일 기록 및 `Debug.Break()` 에디터 일시정지 구조 마련 (콘솔 에러 제외)
- [x] **Task 0.5: Transient Command/Event 스탠다드 및 템플릿 정의**
  - [x] `Consume-on-Apply` 가이드라인에 맞춘 1회성 Request 컴포넌트 작성 규칙 수립 (`Architecture V2 Command Event Standard.md`)
  - [x] 하이브리드 Request 모델(`IRequestComponent`, `IEnableableRequest`) 마커 인터페이스 구축 및 ECB 사용 가이드 정리

### 후속 런타임 연결

- [x] **Task 0.6: Authoring·프리팹 데이터베이스 공통 계약 정의**
  - 현재 진행(2026-10-24 소스 대조): **4종 프리팹 DB/공통 시작 검증 구현**. 건물/아이템/자원/드론의 정적 Baker와 런타임 생성 책임을 구분한다. Task 9.3.1의 드론 생성 초기화와 Task 9.3의 명시적 출고/정박/수납도 연결됐으며 자동 이동/귀환/충전/배차 자격 Producer는 후속이다.
  - 선행 조건: 현재 도메인별 실행 그룹/공개 경계와 Item/건물/자원/드론 데이터 계약.
  - 구현 범위·상태 소유자: 장면·SubScene Authoring이 게시할 정의·프리팹 참조·초기 설정, 베이킹된 데이터의 준비 조건, 실제 생성 소유자의 초기화 책임을 정의한다. 개별 도메인의 런타임 상태는 Baker가 중복 소유하지 않는다.
  - 대상별 연결: Task 1.7/4.8/7.3.1/9.3.1의 Baker/프리팹 연결은 완료했으며, 추가 제품 흐름은 기존 생성 소유자를 재사용한다. 이 Task를 이유로 범용 프레임워크를 새로 만들지 않는다.
  - 검증: 타입 식별자·필수 컴포넌트·TransformUsage·중복 컴포넌트 추가와 프리팹 누락 처리의 계약을 대조한다.
  - 완료 기준: 각 도메인이 사용할 베이킹 입력·출력과 스폰 시점의 책임이 명확하며 기존 소유권 경계를 보존한다. (155/155 EditMode 테스트 100% 통과)

---

## 📦 [Phase 1] Grid + Item 도메인 이식

- [x] **Task 1.1: Item Core Unmanaged Component 설계**
  - [x] `ItemIdentity` (아이템 고유 타입 식별, `ItemTypeEnum` 100% 호환 계승)
  - [x] `GridPosition` (공간 2D 좌표 - Blittable struct, 건물/자원/아이템 공통)
  - [x] `ItemOwnership` (단일 원본 소유권 - `Owner == Entity.Null` 월드 아이템, `Owner != Entity.Null` 수납 아이템)
  - [x] World Item과 Stored Item의 상태 구분 정의 (소유권 단일 원본 기반 판별로 불필요한 토글 제거)
- [x] **Task 1.2: Item 상태 제어용 1회성 Request 정의**
  - [x] `SpawnItemRequest` (독립 엔티티 방식 - 모델 A: 월드 및 수납 스폰 통합 지원, `ItemSpawnDestination` 목적지 명시)
  - [x] `DestroyItemRequest` (대상 부착형 - 모델 B: `IEnableableRequest` 소모/파괴 마킹, 소유 버퍼 선제거 계약 확정)
  - [x] `TransferOwnershipRequest` (대상 부착형 - 모델 B: `IEnableableRequest` 순수 소유권 이전 전담)
  - [x] 요청의 Producer/Consumer·소비/공개 단계와 수명을 기록한다. 현재 아이템 선언 경로는 `Components/Items/`다.
- [x] **Task 1.3: Item Ownership State Owner 시스템 구현**
  - [x] `ItemOwnershipApplySystem` (BuildingStateApply): 일반 Transfer 소비 및 Owner 갱신. 드론은 같은 소유자의 TryTransferItem을 재사용하며 Lifecycle이 실제 성공량을 정산한다.
  - [x] `ItemLifecycleApplySystem` (BuildingStateApply): Spawn/Destroy·ProductResult 소비와 EndBuilding 실체화. 프리팹 생성만 사용하고 무DB 아키타입 fallback은 제공하지 않는다.
- [x] **Task 1.4: 도메인별 Spatial Index 기초 구조 연동**
  - [x] 공간 쿼리용 데이터 구조 정의 (NativeParallelMultiHashMap 기반 ItemSpatialIndex Unmanaged 싱글톤)
  - [x] `ItemSpatialSyncSystem` (`SynchronizationGroup`에 배치, ISystem + Burst)
  - [x] World Item 위치 이동 결과를 공간 인덱스에 최종 동기화 (Clear & Rebuild 메커니즘)
- [x] **Task 1.5: Item & Spatial Invariant Validation 작성**
  - [x] World Item은 반드시 유효한 공간 인덱스에 등록되어 있어야 함을 검증 (양방향 정합성)
  - [x] Stored Item의 Owner Entity는 실제로 존재하는 유효 엔티티여야 함을 검증
  - [x] 프레임 종료 시 미소비(Unconsumed) 활성 Request 잔류 감시 안전망 연동
  - [x] `DestroyItemRequest` 활성화 전 소유 버퍼 미제거 시 Invariant Fail-Fast 감출 검증 (`Phase1ItemIntegrationTests` Test11, Test12 Pass)
- [x] **Task 1.6: Phase 1 통합 검증 (Integration Test)**
  - [x] 아이템 생성 → 위치 변경 → 공간 조회 → 소유권 이전 → 파괴 흐름 테스트 통과 (Phase1ItemIntegrationTests 회귀 테스트 포함 전수 통과)

### 후속 런타임 연결

- [x] **Task 1.7: 아이템 Authoring·프리팹 DB 및 렌더 스폰 연결**
  - 선행 조건: Task 0.6 및 기존 Item lifecycle·ownership·spatial 계약.
  - 구현 범위·상태 소유자: ItemAuthoring·아이템 프리팹 DB와 공통 SpawnPrefabItem을 기존 Item Lifecycle에 연결한다. 무DB fallback은 없으며 격리 테스트도 명시적인 DB를 준비한다. 월드·수납 표시 상태는 소유권에서 파생한다.
  - 후속 연결: Task 4.8 자원 스폰, Task 7.3 건물 출력, Task 9.22 초기 지급 및 Task 10C.2 실제 표시 검증.
  - 검증: 월드·수납 스폰, 수납·방출 후 표시 데이터, 프리팹 누락, 중복 컴포넌트와 ECB 재생 후 공간 등록을 검사한다. 시각 결과는 수동 검증으로 구분한다. (161/161 EditMode 테스트 100% 통과)
  - 완료 기준: 유효한 프리팹으로 생성된 아이템이 기존 소유권·요청 수명주기·공간 계약을 만족하고 렌더 데이터가 연결된다.

---

## 🛤️ [Phase 2] Belt (컨베이어 벨트 이동)

- [x] **Task 2.1: Belt 관련 컴포넌트 정의**
  - [x] `BeltComponent` (벨트 건물 엔티티: 속도, 방향은 공통 Direction 재사용)
  - [x] `BeltMovementState`는 아이템의 enableable 영속 Progress를, `BeltMovementDecision`은 틱별 PlannedProgress/IsBlocked를 보관한다.
- [x] **Task 2.2: Belt Decision System 구현**
  - [x] `BeltMovementDecisionSystem` (`BuildingDecisionGroup`에 배치)
  - [x] 아이템이 벨트를 따라 전진 가능한지 판단 (간격, 앞선 아이템 유무)
  - [x] *주의: Request Entity 폭증 방지를 위해 Persistent Component 값 갱신 사용*
- [x] **Task 2.3: Belt Execution System 구현**
  - [x] `BeltMovementExecutionSystem` (`BuildingExecutionGroup`에 배치)
  - [x] 실행 결정에 따라 BeltMovementState.Progress/GridPosition과 표시용 LocalTransform을 갱신한다. 실행은 Burst Job으로 처리한다.
- [x] **Task 2.4: 공간 동기화 및 Invariant 검증**
  - [x] 벨트 상의 아이템 위치 변화가 `SynchronizationGroup`에서 정상 반영되는지 검증
  - [x] 벨트 위 아이템 겹침(충돌) 방지 invariant test 작성

---

## 🏭 [Phase 3] Storage (창고 입출력 및 보관)

- [x] **Task 3.1: Storage 컴포넌트 정의**
  - [x] `Storage` (슬롯 칸수) 및 `StorageFilter` / `FixedBitSet` (필터 분리)
  - [x] `StoredItemElement` (`DynamicBuffer<T>`, SlotIndex 포함)
- [x] **Task 3.2: Storage/Building 입출력 Decision System 구현**
  - [x] **Task 3.2.1: 건물 메타데이터 및 BuildingSpatialIndex 공간 인덱스 인프라 구축**
    - [x] `BuildingTypeEnum`, `BuildingFootprint` 컴포넌트 정의 (다중 타일 2x2, 3x3 등 지원)
    - [x] `BuildingInfo`, `BuildingSpatialIndex`, `BuildingSpatialIndexFence` 구조체 정의 (Resource-Level JobHandle Fence 패턴)
    - [x] `BuildingSpatialSyncSystem` (`SynchronizationGroup`) 구현: 다중 타일 일괄 등록 및 비동기 Clear/Populate 체인
    - [x] `BuildingSpatialIndex` 대규모 다중 타일 건물 수용을 위한 동적 Capacity 확장 및 안전 인덱싱 검증 (`Phase3BuildingSpatialIndexTests` Test05 Pass)
  - [x] **Task 3.2.2: 아이템별 스택 설정 인프라 (ItemConfig) 구축**
    - [x] `ItemRegistry` singleton과 `ItemConfigElement` 버퍼를 Resources 키 `Config/ItemConfig`에서 검증/게시한다.
    - [x] 품목별 MaxStack은 `Assets/Resources/Config/ItemConfig.json`을 따른다. 현재 드론 아이템의 MaxStack은 50이며 활성 정박 수행자의 슬롯 전체 점유와 구분한다.
  - [x] **Task 3.2.3: 입출력 의사결정 컴포넌트 정의 (상태-의사결정 분리)**
    - [x] `BuildingItemInputDecision` (아이템 엔티티 부착, Enableable: TargetBuilding, TargetSlotIndex, CanDeposit)
    - [x] `BuildingItemOutputDecision` (건물 엔티티 부착, Enableable: CanOutput, ItemToOutput, TargetBeltPosition)
  - [x] **Task 3.2.4: BuildingItemInputDecisionSystem 구현 (입고 판단)**
    - [x] `BuildingDecisionGroup`에 배치
    - [x] 벨트 종단(Progress >= 1.0f - Epsilon) 아이템 감지
    - [x] `BuildingSpatialIndex`로 다음 타일의 건물 및 종류 O(1) 식별
    - [x] `StorageFilter` 마스크 및 보관 가능 여부 검사 (중복 슬롯 검사 배제 및 Reservation 단계 위임)
    - [x] 입고 가능 시 `CanDeposit = true`, 불가 시 벨트 끝 대기(`IsBlocked = true`)
  - [x] **Task 3.2.5: Storage/Product 출고 Decision System 구현 (출고 판단)**
    - [x] `BuildingDecisionGroup`에 배치
    - [x] 보관 아이템이 있는 건물(`buffer.Length > 0`) 탐색
    - [x] 건물 둘레의 외향 벨트 탐색 및 벨트 입구(Progress == 0.0f) 간격(`ItemSpacing`) 확보 확인
    - [x] StorageItemOutputDecisionSystem은 첫 출고 가능 실물을 선택하되 정거장의 Drone 아이템은 제외한다. ProductItemOutputDecisionSystem은 Slot 0을 우선하며 없으면 첫 실물을 고른다. 발신자 간 목적지 경합 승인은 Reservation이 담당한다.
  - [x] **Task 3.2.6: Task 3.2 단위 및 파이프라인 검증 테스트 작성**
    - [x] `Phase3StorageDecisionTests.cs` (다중 타일 탐색, 필터링, 슬롯 만석 차단, FIFO 출고 및 벨트 정체 대기 검증)
- [x] **Task 3.3: Storage 소유권 이전 연동**
  - [x] 벨트 아이템 → 창고 적재: `TransferOwnershipRequest` 발행
  - [x] 창고 아이템 → 벨트 방출: World Item 전환 및 소유권 해제
  - [x] `ItemOwnershipApplySystem`에서 트랜잭션 무결성 검증
- [x] **Task 3.4: Storage Buffer Invariant 검증**
  - [x] `ItemOwnership.Owner == StorageEntity` ↔ `Storage DynamicBuffer에 아이템 등록` 양방향 무결성 검증
  - [x] `Storage.SlotCount <= GameConstants.MaxStorageSlots` (120) 경계값 초과 차단 Invariant 검증 (`Phase3StorageComponentTests` Test04~06 Pass)

### 후속 런타임 연결

- [x] **Task 3.5: 기본 건물 런타임 설정 로딩 및 게시**
  - 현재 진행(2026-10-24 소스 대조): **건물 설정 검증/게시 구현** — BuildingConfig의 종류/티어별 정의, 공사 재료 비용, 전력 능력, 정거장 활동 범위/드론 전용 슬롯을 같은 초기화 경계에서 검증/게시한다.
  - 선행 조건: 기존 Belt·Storage·Miner·Crafter 컴포넌트와 백업 `BuildingRuntimeConfig` 스키마 확인.
  - 구현 범위/상태 소유자: `Assets/Resources/Config/BuildingConfig.json`(Resources 키 `Config/BuildingConfig`)의 정적 정의는 로더가 소유하고, 도메인별 생성/실행 소유자가 인스턴스 상태를 구성한다. 공통 드론 적재량/최대 배터리 정의는 DroneConfig를 따른다.
  - 후속 연결: 구현된 건물/공사/전력/정거장 생성 경로가 게시 정의를 재사용한다. 연구 진행/충전/시작 자동 생성의 제품 연결은 해당 후속 Task가 담당한다.
  - 검증: 누락·중복 타입, 잘못된 속도·용량, 로딩 실패 시 부분 데이터 게시, 기존 레시피·스택 설정과의 역할 중복을 검사한다. (167/167 EditMode 테스트 100% 통과)
  - 완료 기준: 검증된 기본 건물 설정의 단일 조회 경로가 있고 인스턴스 생성에 사용할 수 있다.

---

## ⛏️ [Phase 4] Mining (1차 핵심 Vertical Slice 완성)

- [x] **Task 4.1: Resource 및 Miner 컴포넌트 정의**
  - [x] `ResourceNode`는 자원 타입/매장량을 보관하고 좌표는 공통 `GridPosition`을 사용한다.
  - [x] `MinerState`는 채굴 속도/진행도를 보관하며 방향은 공통 `Direction`을 사용한다.
- [x] **Task 4.2: Miner 준비/결정/실행 시스템 구현**
  - [x] MinerWorkPreparationSystem이 자원/출력 공간/미소비 결과를 확인해 작업 자격을 작성하고, MinerDecisionSystem이 준비 자격과 확정 공급으로 실행/완료 가능 여부를 결정한다.
  - [x] MinerExecutionSystem은 확정 공급 한도 내에서 진행하고 완료 시 ProductResult를 기록하며 자원을 차감한다. 고갈 자원 삭제와 생산 아이템 실체화는 EndBuilding이며 기존 Product 출고 경로를 재사용한다.
  - [x] `GameConstants.MaxSimulationDeltaTime` (0.1f) 정책 일원화 및 대형 DeltaTime 입력 클램핑 안전망 검증 (`Phase4MinerPipelineTests` Test10 Pass)
- [x] **Task 4.3: 자원 채굴 → 스폰 → 벨트 → 창고 파이프라인 완성**
  - [x] 자원 생성(Command/EndCommand) → 준비/전력/채굴/생산 아이템 공개(Preparation/Power/Building/EndBuilding) → 벨트 이송/창고 적재(Building) → 최종 공간 동기화로 연결한다.
  - [x] 당시 채굴→벨트→창고 코어 루프 통합 검증을 완료했다. 아래 수치는 당시 범위이며 현재 전체 게임/드론 수행부의 실행 검증으로 확대하지 않는다.
  - [x] 단일 완주 루프, 연속 스트림 흐름, 창고 만석 역류 정체(Backpressure) 3대 시나리오 NUnit 자동화 통합 테스트 및 불변식 0건 검증 완료 (Phase4EndToEndPipelineTests 3종 통과, 총 78/78 테스트 100% 통과)
- [x] **Task 4.4: 1차 핵심 Vertical Slice 완료 판정**
  - [x] 한 화면 안에서 광물 채굴부터 보관까지의 데이터 흐름 추적 가능 여부 확인
  - [x] 아키텍처 V2 Acceptance Criteria 1차 평가

### 후속 월드·자원 연결

Task 4.1~4.4의 코어 검증과 실제 월드 생성 경로를 구분한다. 아래 Task는 테스트에서 미리 만든 자원을 넘어, 설정·청크 요청에서 자원 엔티티가 생성되는 런타임 경로를 담당한다.

- [x] **Task 4.5: 초기 영역·월드 시드·자원 생성 설정 연결**
  - 선행 조건: Task 0.6 및 기존 Resource 데이터 계약, 백업 초기 영역·자원 설정 Authoring 확인.
  - 구현 범위/상태 소유자: `Assets/Resources/Config/WorldGenerationConfig.json`(Resources 키 `Config/WorldGenerationConfig`)의 worldSeed/initialChunkSize/자원 configs/floor를 검증하고 같은 월드 설정 엔티티에 자원/바닥 버퍼를 게시한다. 공통 범위/좌표 검증을 재사용하며 무효 입력은 공통 Fatal/미게시로 처리한다.
  - 후속 연결: Task 4.6에서 초기 청크를 요청하고 Task 4.7에서 자원 배치를 계산한다.
  - 검증: 같은 시드·설정, 잘못된 영역·품목·범위 값, 설정 누락·재초기화와 중복 게시를 검사한다. `Phase4WorldGenerationConfigTests` 6종 단위/통합 테스트 전수 통과 (173/173 EditMode 테스트 100% Pass).
  - 완료 기준: 초기 로딩과 자원 생성이 동일한 검증된 설정을 읽으며 설정 부재를 정상 초기화로 처리하지 않는다.

- [x] **Task 4.6: 청크 요청 수명주기 및 초기 영역 로딩 구현**
  - 현재 진행(2026-10-12): **코드 구현 확인**. 초기 N×N Queue, Pending 중복 방지, EndCommand 생성 뒤의 Completed 알림과 다음 Command의 완료 Map 갱신이 있다. 카메라 주변 Producer는 Task 10B.5에 남는다.
  - 선행 조건: Task 4.5 및 기존 격자·청크 좌표 규칙 확인.
  - 구현 범위·상태 소유자: 청크 로드 요청, 준비·생성 상태의 소유자를 정의하고 초기 영역 요청·중복 병합·요청 소비를 구현한다. 기존 개별 공간 인덱스의 상태를 다시 소유하지 않는다. 초경량 무한 맵 아키텍처에 맞춰 `ChunkUtility`(음수 좌표 FloorDiv 변환), `GeneratedChunkTracker`의 완료/대기 집합 및 `ChunkLoadRequestElement` 요청 큐 버퍼를 구축. `InitialChunkLoadBootstrapSystem`이 설정된 N×N(기본 3×3) 초기 청크 요청을 인큐하고, `ChunkLoadCommandSystem`(`CommandGroup`)이 중복을 O(1)로 제거(Idempotent Drop)하여 신규 청크를 `GeneratedChunkReadyElement`로 인계한다. 미처리 요청은 보존하고, EndCommand의 완료 알림을 다음 Command에서 소비한 뒤에만 완료 집합에 등록한다.
  - 후속 연결: Task 4.7~4.8의 자원 생성·스폰 결과와 생성 완료를 연결하고, Task 10B.5에서 카메라 요청을 추가한다.
  - 검증: 중복 요청, 겹치는 초기 영역, 음수 좌표, 생성 실패·재시도와 이미 생성된 청크 재요청을 검사한다. `Phase4ChunkLifecycleTests` 6종 단위/통합 테스트 전수 통과 (179/179 EditMode 테스트 100% Pass).
  - 완료 기준: 요청과 청크 진행 상태가 일치하고 완료된 청크의 자원이 중복 생성되지 않는 계약이 마련된다.

- [x] **Task 4.7: 시드 기반 광맥 배치 및 자원 생성 요청 구현**
  - 현재 진행(2026-10-12): **코드 구현 확인**. ResourceGenerationCommandSystem이 준비 청크·설정/DB를 읽고 자원 스폰과 완료 알림을 같은 EndCommand ECB에 기록하며 공간 등록은 Synchronization이다. 초기 문서의 EndStateApply 표기는 현재 실행 경계가 아니다.
  - 선행 조건: Task 4.5~4.6 및 기존 광맥 생성 알고리즘 확인.
  - 구현 범위·상태 소유자: `ChunkUtility.IsInsideChunk` 헬퍼 메서드 및 `ResourceGenerationUtility`(시드 기반 결정론적 패치 계산, 청크 경계 처리, 품목 선착순 셀 선점) 구현. `ResourceGenerationCommandSystem`(`CommandGroup`, `[UpdateAfter(typeof(ChunkLoadCommandSystem))]`)을 통해 `GeneratedChunkReadyElement` 버퍼를 읽고 중간 셀별 요청 엔티티 없이 ResourceNode 스폰 및 청크 완료 알림을 EndCommand ECB에 기록한다. 완료 상태는 실제 반영 이후 확정하며 즉시 Playback 우회는 사용하지 않는다.
  - 후속 연결: Task 4.8에서 Authoring/프리팹 베이킹 DB를 연결하여 실제 렌더 프리팹 인스턴스화로 확장.
  - 검증: 동일 시드 100% 재현(Determinism), 청크 로드 순서 무관성(Cross-Chunk Load-Order Invariance), 타일 중복 배제(No Overlap), 설정 부재 안전성(Graceful Early Return), 파이프라인 연계 및 멱등성 검증. `Phase4ResourceGenerationTests` 7종 단위/통합 테스트 전수 통과 (186/186 EditMode 테스트 100% Pass).
  - 완료 기준: 기존 생성 규칙에 맞는 재현 가능한 결정을 수행하고 EndCommand에서 자원 엔티티와 완료 알림을 반영하며 Synchronization에서 공간 인덱스에 등록한다.

- [x] **Task 4.8: 자원 Authoring·프리팹 DB 및 스폰·공간 등록 연결**
  - 현재 진행(2026-10-12): **코드 구현 확인**. 공통 시작 관문이 활성 자원의 필수 DB를 검증하고 게임 시작을 허용한다. 설정/시작 DB 검증 실패는 Fatal이며 자동 복구하지 않는다. 생성기의 준비 전 Ready 요청 보존과 시작 실패 정책은 별개다. 실제 화면·카메라 확장은 10B.5~10B.6에 남는다.
  - 선행 조건: Task 0.6·4.6~4.7 및 기존 ResourceNode·ResourceSpatialIndex·Miner 계약.
  - 구현 범위·상태 소유자: `ResourcePrefabDatabaseAuthoring` 구현으로 인스펙터 수동 목록 및 `Resources/Prefabs/Resource` 폴더 자동 수집(`ResourcesAutoLoad` 및 ContextMenu) 지원, `ResourcePrefabDatabase` 싱글톤 및 `ResourcePrefabElement` 버퍼에 `TransformUsageFlags.Renderable` 프리팹 베이킹. `ResourceGenerationUtility` 및 `ResourceGenerationCommandSystem`에서 프리팹 DB를 조회하여 `ecb.Instantiate(prefab)`를 통해 렌더 컴포넌트 복제 및 `[GridPosition, ResourceNode, LocalTransform]` 초기화 연결. 방안 B 엄격 차단(Strict Fail)을 적용하여 생성기 내부에서는 Ready 미충족 요청을 보존해 일부 광석만 생성하지 않는다. 정상 시작 경로의 필수 DB/프리팹 검증 실패는 공통 Fatal로 차단하므로 이를 초기화 실패의 자동 복구/재시도로 해석하지 않는다. 설정별 프리팹 조회는 업데이트당 한 번 수행한다. `SynchronizationGroup`의 `ResourceSpatialSyncSystem`을 통해 `ResourceSpatialIndex` 자동 등록 및 기존 채굴기(`Miner`) 파이프라인과 직결.
  - 후속 연결: Task 10B.5·10C.2에서 실제 월드 확장과 시각 결과를 확인.
  - 검증: 프리팹 DB 조회, 프리팹 인스턴스화 및 Transform 초기화, 프리팹 누락 시 엄격 차단, DB 부재/빈 버퍼 시 안전 차단, 채굴기 연계 및 매장량 고갈 시 엔티티 파괴 완주 검증. `Phase4ResourceAuthoringAndSpawnTests` 6종 단위/통합 테스트 전수 통과 (192/192 EditMode 테스트 100% Pass).
  - 완료 기준: 설정과 청크 요청으로 생성한 자원이 기존 채굴 파이프라인에 참여하고 실패 시 고아 요청·중복 자원·잘못된 청크 완료 상태가 없다.

- [x] **Task 4.9: 바닥 설정 로딩 및 바이옴 생성 계약 구현**
  - 현재 진행(2026-10-12): **설정·순수 선택 코드 구현 확인**. 단일 worldSeed·바이옴/변형 버퍼와 FloorBiomeSampler가 있고 색상 미리보기만 소비한다. 제품 Sprite 청크 렌더링은 이 Task의 완료 범위가 아니다.
  - 선행 조건: Task 4.5~4.6의 월드·청크 계약, 백업 FloorGenerationConfig·FloorBiomeGeneration 확인.
  - 구현 범위·상태 소유자: 바닥 설정과 기존 바이옴·변형 선택 규칙을 연결하고 렌더러가 조회할 생성 데이터·결과 계약을 마련한다. 바닥 표현이 자원·건물 점유의 원본을 소유하지 않도록 한다.
  - 후속 연결: Task 10B.6에서 청크 메쉬·머티리얼·표시 수명주기를 구현한다.
  - 검증: 동일 설정·좌표의 재현성, 청크 경계, 자원 셀과의 기존 바닥 규칙, 잘못된 설정·시각 변형 참조를 검사한다.
  - 완료 기준: 확인된 바닥 생성 규칙에 따른 결과를 렌더 계층이 사용할 수 있고 월드 시뮬레이션 상태와 책임이 분리된다.
  - 구현: 레거시 바닥 JSON을 `WorldGenerationConfig.json`의 `floor`로 통합하고 단일 `worldSeed`를 사용한다. 설정 전체를 검증한 뒤 월드 설정 엔티티에 바닥 파라미터와 바이옴·변형 버퍼를 게시한다. `FloorBiomeSampler`는 월드 셀별 바이옴·전이·변형 인덱스와 Sprite 경로 조회 계약을 제공하며 점유 상태를 참조하지 않는다. 렌더링은 Task 10B.6 범위다.

---

## ⚙️ [Phase 5] Crafter (제작기 및 레시피)

- [x] **Task 5.1: RecipeRegistry 및 Unmanaged 버퍼 기반 레시피 정의**
  - 현재 진행(2026-10-12): **코드 구현 확인**. RecipeConfigElement·RecipeIngredientElement·RecipeOutputElement 버퍼와 범위 오프셋을 사용한다. RecipeBlob/BlobAsset은 현재 소스에 없으며 Init이 시작 시 한 번 게시한다.
- [x] **Task 5.2: Crafter 재료 수집 및 제작 진행 시스템 구현**
  - 현재 계약(2026-10-24 소스 대조): CrafterWorkPreparationSystem은 전력 외 재료/진행 자격을 준비한다. BuildingDecision의 CrafterDecisionSystem은 준비 자격과 확정 공급으로 실행/완료 출력/상태 후보를 작성하고, Execution은 공급 한도 내에서 선소비/진행을 처리한다.
  - [x] 입력 버퍼 재료 확인 → 소모 처리 → 제작 진행도 누적 → 결과물 출력 (선소비 모델 및 정책 B 만석 대기 완주)
  - [x] `CrafterStateDecision` 컴포넌트 분리 도입: `CrafterDecisionSystem`의 영속 상태 직접 수정 제거 및 `CrafterStateApplySystem`에서 상태 전이 일괄 반영
  - [x] 다중 부산물(Byproducts) 분배 및 All-or-Nothing 출력 공간 검증 (`Phase5CrafterExecutionTests` Test07, Test08 Pass)
  - [x] `ProductResult` 전용 버퍼를 통한 지연 스폰 및 수명주기 정리 (`ItemLifecycleApplySystem` 연결)
- [x] **Task 5.3: 레시피 변경·해제와 미소비 잔여 재료 배출 구현**
  - 현재 진행(2026-10-12): **코드 구현 확인**. 진행 상태를 초기화하고 미소비 Stored 실물을 기존 Product 슬롯 뒤에 배출한다. 품목별 입력 슬롯도 다시 계산하며 기존 입력 슬롯 구분을 보존한다. 이미 선소비한 재료의 환급이나 틱 rollback은 제공하지 않는다.
  - [x] `CrafterRecipeCommandSystem` 구현: `CommandGroup`에서 레시피 변경 및 `StorageFilter` 원자적 동기화 완료
  - [x] 레시피 변경 시 진행 중 제작 상태 초기화(선소비 재료 미환급)와 미소비 잔여 재료의 `ProductItemElement` 배출 이관
  - [x] `WaitingForByproductOutput` 상태 진입 및 출력물 잔류 시 새 레시피 재료 입고 원천 차단 검증 (`Phase5RecipeChangePipelineTests` Test01, Test02 Pass)

---

## 🔀 [Phase 6] Splitter / Merger (분배기 및 합류기)

- [x] **Task 6.1: 라우팅 규칙 및 데이터 계약 정의**
  - 선행 조건: Phase 2 벨트 및 Phase 3 입출력 계약 확인, 기존 Splitter/Merger 라우팅 규칙 대조 완료.
  - 구현 범위·상태 소유자: 기존 유연한 우회 분배(Work-conserving) 동작을 유지하도록 `SplitterRoutingState`, `MergerRoutingState`, 슬림화된 `RoutingTransferDecision(Item, SourceBelt, TargetBelt)`, 범용 `PlacementStamp` 계약 정의. Splitter는 가장 먼저 설치된 입력 벨트를 기준으로 `forward -> right -> left`, Merger는 가장 먼저 설치된 출력 벨트를 기준으로 `back -> left -> right` 순환. 성공한 전달에만 cursor 진행. 아이템 위치·소유권은 기존 Item 계약 유지.
  - 배치 순서 계약: PlacementStamp는 Tick/Order/ReceiptSequence를 현장과 완공 건물까지 보존한다. 공통 비교는 표식 유무 → Tick → 양수 접수번호 유무/번호 → 요청 내부 Order → 좌표 x/y다. Command는 World 접수 순서로 요청을 처리하고 승인 현장에 접수번호와 후보 Order를 승계한다. Entity.Index/Version을 설치 순서 원본으로 사용하지 않는다.
  - 데이터 책임: 영속 라우팅 상태는 BuildingStateApply 소유, BuildingDecisionGroup은 읽기 및 프레임 `RoutingTransferDecision` 산출. `RoutingTransferDecision`은 고빈도 Frame Decision으로 `TargetBeltPosition`, `PortDirection`, `PortIndex`를 배제하고 `(Item, SourceBelt, TargetBelt)`만 소유. 실제 나간 포트 인덱스는 `TargetBelt` 위치와 `ForwardDirection`의 상대 각도로 실시간 역산(`RoutingDirectionUtility.GetSplitterPortIndex`).
  - 연결 변경 및 인계 계약: 아이템은 입력 벨트 종단(`Progress=1.0`)에서 출력 벨트 시작점(`Progress=0.0`)으로 원자적 직결 인계(Direct Hand-off)되므로 분배기 타일 내부 체류/갇힘 상태가 없으며 `SplitterRetainedItemElement` 버퍼는 배제. 선택된 입출력 벨트 소멸 시 남은 후보 중 가장 먼저 설치된 벨트로 기준선을 재선택(Task 6.5).
  - 후속 연결: Task 6.2~6.5에서 경합·이동·연결 변경 구현. `PlacementStamp` 발급과 요청 → 현장 → 건물 전달은 Task 7.2~7.5의 권위 있는 건설 경로에서 연결.
  - 검증: `Phase6RoutingContractTests`에서 4방향 상대 포트 순서, 입출력 벨트 방향 판정, cursor 순환, Frame Decision 활성 상태, 포트 역산 유틸리티, `PlacementStamp`의 Tick/Order 비교 계약 검증 통과. 전체 EditMode 124/124 Pass.
  - 완료 기준: 기존 게임 규칙, 쓰기 책임, 실행 Phase, 후속 소비 경계가 데이터 계약으로 고정되고 Task 6.2~6.5 구현에 필요한 모호성 제거.

- [x] **Task 6.2: 공유 목적지 경합 해결**
  - 선행 조건: Task 6.1.
  - 구현 범위·상태 소유자: `BuildingReservationGroup`에서 실행되는 `BeltDestinationReservationSystem` 구현. 외부 건물 출고(`BuildingItemOutputDecision`)와 분배기/합류기 라우팅(`RoutingTransferDecision`)의 공유 대상 벨트 입구(`Progress = 0.0f`) 진입 경합을 단일 원자적으로 조율.
  - 경합 규칙: (1) 일반 벨트 이동은 기존 `BeltMovement` 파이프라인이 담당하며 이 예약의 후보에 포함하지 않는다. (2) 출고·Routing 선검사와 최종 예약은 `BeltEntryUtility.HasEntrySpace`로 월드 소유권과 활성 `BeltMovementState`를 모두 가진 목적지 점유만 계산한다. 간격은 `GameConstants.ItemSpacing`과 `AlignmentEpsilon`, 수용량은 `MaxItemsPerBeltTile = (int)(1f / ItemSpacing)`의 파생 관계를 사용하고 별도 숫자로 고정하지 않는다. (3) 공간이 있을 때만 동일 목적지의 외부 후보 중 한 틱 최대 한 개를 기존 `PlacementStamp` 비교로 승인한다. F-041의 접수번호 승계와 좌표 동률 비교는 현재 공통 PlacementStamp 계약에 반영되어 있다.
  - 승인·거부 계약: 거절된 후보의 결정을 비활성화하고 건물 출고에는 `CanOutput = false`도 기록한다. 거절 시 원본 아이템·소유 버퍼·라우터 커서를 보존하며, 승인된 결정의 실제 위치·소유권·커서 반영과 소비는 기존 StateApply가 담당한다. 승인 이후 원본 상태가 달라지는 무효 승인 방어는 F-033의 별도 범위다.
  - 지원 범위 (2026-09-30 사용자 확정): 일반 벨트끼리의 T형 직접 합류와 출력 셀로의 추가 측면 직접 진입은 자동 경합 중재·사전 대기·교착 해소 보장 대상에서 제외한다. 합류/분배 중재는 Merger/Splitter의 역할이다. 현재 스냅샷 공간 검사와 외부 후보 중재의 보장을 모든 벨트 이동의 간격 보장으로 확대하지 않는다. 공통 정책은 [AGENTS.md](../../AGENTS.md)의 물류·생산 계약을 따른다.
  - 후속 연결: Splitter·Merger의 구체적인 후보 선택 및 cursor 갱신은 Task 6.3~6.4에서 연결.
  - 당시 검증 기록: `Phase6BeltDestinationReservationTests` 6개 단위 테스트 전수 통과 (빈 벨트 단일 출고 승인, 다중 건물 출고 PlacementStamp 경합, 건물 출고 vs 라우팅 전달 경합, 공간 부족 시 거부, 공간 충분 시 정상 승인, 무요청 시 조기 반환). 전체 EditMode 130/130 Pass. 이는 당시 기록이며 현재 테스트 구성·최신 통과 건수를 뜻하지 않는다.
  - 후속 검증 (2026-09-30): F-029 지원 범위 재정의·F-034 공통 판정 구현에서 Unity 컴파일 및 관련 EditMode 61/61 통과. 예약 46개, Splitter 4개, Merger 4개, Storage Decision 4개, 기존 EndToEnd 3개다. [검증 로그](../../Logs/QualityImprovement/F029-F034/verification-recovered.json)를 따른다. 이번 문서 정리에서는 새 컴파일·테스트를 실행하지 않았다.
  - 완료 기준: 지원하는 외부 진입의 선검사와 최종 공간 판정이 일치하고, 목적지당 한 개 승인·예약 거절 시 원본 보존·승인 후 진행도/소유권/결정 소비가 일관된다. 일반 T형 직접 합류는 지원 범위에서 제외하며 F-033의 무효 승인 방어는 별도 미완료 항목이다.
  - F-030 후속 연결 (2026-09-30): 미조회 전방 간격 문제는 이 예약의 범위를 확장하지 않고 별도 벨트 속도 상한 정책으로 완료했다. 현재 정책은 [AGENTS.md](../../AGENTS.md)의 물류·생산 계약을 따른다. F-029의 일반 T형 직접 합류 제외 정책은 유지한다.

- [x] **Task 6.3: Splitter 분배 구현**
  - 선행 조건: Task 6.1~6.2.
  - 구현 범위·상태 소유자: `SplitterDecisionSystem` (`BuildingDecisionGroup`) 구현으로 입력 벨트 종단 아이템 감지 및 Forward -> Right -> Left 순환 포트 탐색(Work-conserving 우회) 처리. `RoutingApplySystem` (`BuildingStateApplyGroup`) 구현으로 승인된 이동 적용, 대상 벨트 시작점(Progress 0.0f) 인계 및 실제 배출 포트 기준 `OutputCursor` 전진(`AdvanceCursor`). 영속 상태와 의사결정 완벽 분리.
  - 후속 연결: 연결 소멸과 잔류 아이템은 Task 6.5에서 검증한다.
  - 검증: `Phase6SplitterPipelineTests` 5개 단위 테스트 전수 통과 (정상 3방향 라운드로빈 순환, 차단 포트 우회 분배, 전체 차단 시 아이템 보존 및 커서 동결, 차단 해제 시 분배 재개, PlacementStamp 우선순위 기준선 자동 선택). 전체 EditMode 135/135 Pass.
  - 완료 기준: 확인된 분배 순서를 지키며 실패한 이동에서 아이템과 순환 상태가 잘못 전진하지 않는다.

- [x] **Task 6.4: Merger 합류 구현**
  - 선행 조건: Task 6.1~6.2.
  - 구현 범위·상태 소유자: `MergerDecisionSystem` (`BuildingDecisionGroup`) 구현으로 단일 출력 벨트 수용 공간 사전 검사(정체 시 커서 동결 및 대기) 및 Back(0) -> Left(1) -> Right(2) 순환 포트 탐색(Work-conserving 우회) 처리. `RoutingApplySystem` (`BuildingStateApplyGroup`) 확장으로 승인된 합류 이동 적용, 대상 벨트 시작점(Progress 0.0f) 인계 및 실제 유입 포트 기준 `InputCursor` 전진(`AdvanceCursor`). 영속 상태와 의사결정 완벽 분리.
  - 후속 연결: 연결 소멸은 Task 6.5, 복합 경합은 Task 6.6에서 검증한다.
  - 검증: `Phase6MergerPipelineTests` 5개 단위 테스트 전수 통과 (동시 도착 3방향 순환, 비어있는 포트 우회 합류, 출력 정체 시 대기 및 커서 동결, 정체 해제 시 합류 재개, PlacementStamp 기준 출력선 자동 선택). 전체 EditMode 140/140 Pass.
  - 완료 기준: 기존 우선순위·순환 규칙과 일치하고 중복 전달·규칙 위반 대기가 없다.

- [x] **Task 6.5: 연결 변경 및 잔류 아이템 처리**
  - 선행 조건: Task 6.3~6.4.
  - 구현 범위·상태 소유자: V2 직결 인계(Direct Hand-off) 원칙에 따라 라우터 타일 자체 버퍼를 배제하고 연결 벨트 소멸 시 입력 벨트 종단 아이템 안전 보존 확립. `SplitterDecisionSystem` 및 `MergerDecisionSystem`에 기준선(InputBelt/OutputBelt) 소멸 시 `PlacementStamp` 우선순위 자동 재바인딩 및 커서 0 리셋(`startCursor = 0`) 반영. `RoutingApplySystem`에 대상 벨트 및 아이템 소멸 시 결정을 안전하게 드롭하는 Fail-safe 계약 적용.
  - 후속 연결: 실제 철거 요청과의 연결은 Phase 7에서 완료한다.
  - 검증: `Phase6ConnectionChangeTests` 6개 단위 테스트 전수 통과 (Splitter 입력 벨트 파괴 시 기준선 전환 및 커서 리셋, Splitter 전체 입력 소멸 시 대기 및 재연결 시 라우팅 재개, Splitter 출력 포트 소멸 시 우회 분배, Merger 출력 벨트 파괴 시 기준선 전환 및 커서 리셋, Merger 전체 출력 소멸 시 아이템 보존 및 재연결 시 합류 재개, 결정 후 적용 전 벨트/아이템 소멸 시 안전 무효화). 전체 EditMode 146/146 Pass.
  - 완료 기준: 연결 변경으로 아이템 유실·중복·유효하지 않은 포트 참조가 남지 않는다.

- [x] **Task 6.6: 전체 물류 파이프라인 통합 검증**
  - 선행 조건: Task 6.2~6.5 및 생산물 출력에 사용하는 기존 구현의 보완 검증.
  - 당시 통합 구현 기록: 채굴(Miner)·제작(Crafter)·창고(Storage)·벨트(Belt)·분배(Splitter)·합류(Merger)를 실제 최상위 `GameSimulationGroup` 루트 루프(Phase 1~6 전체 하위 그룹)로 결합하여 종합 검증. 별도의 검증용 상태 소유자 생성 없이 순수 V2 데이터 계약만으로 파이프라인 무결성 입증.
  - 후속 연결: 설치·철거 중 물류 변화는 Phase 7의 수명주기 검증에 연결한다.
  - 당시 검증 기록(현재 전체 게임 검증과 구분): `Phase6EndToEndPipelineTests` 4개 통합 테스트 전수 통과 (End-to-End 전체 생산·물류·분배 순환 흐름, Splitter vs Storage 단일 벨트 경합 PlacementStamp 중재, Merger 출력 벨트 정체 시 백프레셔 전파 및 정체 해제 시 자동 복구, 100틱 연속 시뮬레이션 동안 WorldInvariantValidationSystem 0 Violation 유지). 전체 EditMode 150/150 Pass.
  - 완료 기준: 관련 통합 테스트가 통과하고 각 경로의 실행·동기화 계약이 확인된다.

---

## 🏗️ [Phase 7] Construction Core (배치, 건설 현장, 철거)

이 Phase의 완료 범위는 건설 코어다. 기존 코어 테스트는 유효한 자재 도착/철거 실행 결과를 전달하여 검증한다. 실제 드론 운반/철거 요청 경계는 완료된 Task 9.17/9.20을 따르고 제품 사용자 입력은 Task 10B.2에 남긴다. 테스트용 결과 주입을 즉시 건설·즉시 철거 같은 런타임 게임 규칙으로 추가하지 않는다.

- [x] **Task 7.1: 공간 점유·예약의 소유권 계약 정의**
  - 선행 조건: 현재 `BuildingFootprint`, `BuildingSpatialIndex`, `BuildingSpatialSyncSystem`과 Phase 6 연결 계약 확인.
  - 구현 범위/상태 소유자: ConstructionComponents.cs의 현장/자재 요구 데이터와 PlacementComponents.cs의 PlacementFlags/PlacementValidationResult를 구분한다. 같은 종류/티어 벨트의 방향 변경만 허용하며 다른 건물/티어의 점유 중첩은 거절한다. 공간 원본은 GridPosition과 회전 footprint를 따른다.
  - 공간/배치 검증: 공사 현장과 완공 건물은 BuildingSpatialIndex에 함께 등록하고 Synchronization에서 원본 ECS로 재구축한다. BuildingPlacementValidationUtility는 회전/음수 좌표/다중 셀과 묶음 경합을 검사한다. 채굴기는 footprint 내 자원을 요구하고 바닥 월드 아이템은 배치를 막는 대신 회수 대기로 표시한다.
  - 후속 연결: 실제 예약과 현장 생성은 Task 7.2에서 구현한다. 레거시 `ChunkMapSystem`을 전제로 새로 만들지 않는다.
  - 검증: 다중 셀·회전·음수 좌표·동일 프레임 충돌의 예약 및 점유 상태 전이를 대조한다. `Phase7ConstructionContractTests` 8종 단위/통합 테스트 전수 통과 (218/218 EditMode 테스트 100% Pass).
  - 완료 기준: 원본 상태, 수정 권한, 인덱스 반영 시점이 하나의 계약으로 정리된다.

- [x] **Task 7.2: 원자적 배치 예약 및 공사 현장 생성**
  - 2026-10-11 티어·표시 이름 현행 계약: 배치 후보는 TargetType/TargetTier와 해당 Config 크기 스냅샷을 전달한다. Command가 같은 조합의 해금·크기를 검증하고 요구 비용을 현장에 복사한다. ConstructionSite가 목표 종류·티어를 보존하며 EndCommand에 실체화한다. 같은 종류·티어 벨트 방향 변경만 유지하고 다른 티어 위의 배치는 거절한다. 기존 Strict/Partial 및 접수·설치 순서 규칙은 유지한다. [명세](../Specifications/BuildingTierAndDisplayName.md).
  - 선행 조건: Task 7.1, 관련 건물 정의·공사 비용 데이터.
  - 구현 범위·상태 소유자: 여러 후보 footprint를 전부 예약한 뒤 건설 요청을 현장으로 전환한다. 권위 있는 배치 요청에서 `PlacementStamp(Tick, Order, ReceiptSequence)`를 확정하고 현장에 그대로 전달한다. 공간 예약과 현장 상태는 각 소유자가 처리한다.
  - 후속 연결: 플레이어 입력·미리보기·복사는 Task 10B.2에서 연결한다.
  - 검증: 일부 셀 충돌, 잘못된 정의, 중복 요청, 생성 실패 시 모든 임시 예약의 롤백을 검사한다. `Phase7PlacementCommandTests` 8종 단위/통합 테스트 전수 통과 (226/226 EditMode 테스트 100% Pass).
  - 완료 기준: StrictAllOrNothing은 묶음 전체 승인/거절, AllowPartialPlacement는 유효 후보만 승인한다. 승인 후보의 footprint와 현장 구성에 부분 결과/고아 예약이 남지 않으며 같은 틱 경합과 접수 순서 계약을 유지한다.

- [x] **Task 7.3.1: 건물 Authoring·프리팹 DB 및 정의 연결**
  - 2026-10-11 티어·표시 이름 현행 계약: 티어·표시 이름 지원 구조와 건물 자동 탐색 제거는 구현 완료다. BuildingConfig.json은 종류/명시적 양수 tier/displayName/footprint와 각 티어의 독립 스펙을 소유하고, 프리팹 목록은 Type/Tier/Prefab을 명시한다. ResourcesAutoLoad/LoadMode/PopulateFromResources와 전용 자동 채우기 Inspector는 제거했다. Baker는 Renderable 프리팹 참조와 DB 매핑을 게시하며 런타임 BuildingType/Tier/Footprint는 생성 소유자가 붙인다. 기존 11종만 1티어/현재 종류명/기존 수치로 전환했고 실제 상위 티어 데이터·UI·승급·연구 Writer는 후속이다. 초기화/생성의 무DB fallback은 현재 제공 기능이 아니다. [명세](../Specifications/BuildingTierAndDisplayName.md).
  - 선행 조건: Task 0.6·3.5 및 기존 건물 타입·footprint 계약.
  - 초기 구현 기록(현재 계약은 위 후속 참조): 11종 전체 건물(Belt, Miner, Crafter, Storage, PowerPole, Splitter, Merger, CoalGenerator, DroneStation, ResearchBuilding, MainFacility)의 Footprint 규격을 `BuildingConfig.json`에 통합 정의(Belt/Splitter/Merger/PowerPole/Storage: 1x1, Miner/Crafter: 2x2, CoalGenerator/DroneStation/ResearchBuilding/MainFacility: 3x3)하고 `BuildingConfigLoader` 유효성 검증(Footprint 크기 >= 1, MainFacility 용량 50 등) 구현. `BuildingPrefabDatabaseAuthoring` 및 커스텀 인스펙터 에디터(`BuildingPrefabDatabaseAuthoringEditor`)를 구현하여 `PopulateFromResources()`를 통한 원클릭 11종 프리팹 자동 수집 지원. Baker에서 프리팹 원본에 `BuildingType`, `BuildingFootprint`를 동적으로 주입(방안 A)하고 `TransformUsageFlags.Renderable` 적용. `PrefabLookupUtility.TryGetBuildingPrefab` 순수 조회 유틸리티 구현 및 누락 시 Strict Fail(스폰 거부 및 Error 로깅) 정책 확립. 아이템 수명주기(`ItemLifecycleApplySystem`)에도 동일하게 프리팹 DB 활성화 환경에서의 Strict Fail 통일 및 무DB 순수 시뮬레이션 테스트 격리 Fallback 구현.
  - 후속 연결: Task 7.3(공통 건물 생성 경로 구현)에서 `BuildingPrefabDatabase`와 `BuildingConfig`를 연계하여 실제 완공 건물 엔티티 인스턴스화 및 컴포넌트 초기화에 사용.
  - 당시 검증 기록(새 실행 수가 아님): `Phase7BuildingAuthoringPrefabTests` 7개 단위/통합 테스트 전수 통과 (11종 Footprint 로딩 및 유효성, `TryGetFootprint`, Baker 동적 컴포넌트 주입, `TryGetBuildingPrefab` 등록 조회, Strict Fail 거부, Resources 11개 자동 파퓰레이트, 잘못된 Footprint 실패). `Phase1ItemAuthoringPrefabTests` 6/6 Pass, 전체 프로젝트 EditMode 회귀 테스트 234/234 Pass (100%).
  - 완료 기준: 11종 건물 정의와 프리팹 DB가 유효하게 게시되고 건물 생성 소유자가 일관되게 조회할 수 있다.

> 2026-09-30 F-001 현행 소스 대조: 아래 책임 위치를 통합 ConstructionLifecycle Job과 F-005/F-024 계약으로 갱신했다. 기존 검증 수치와 테스트명은 당시 기록이며 이번 새 실행 결과가 아니다.

- [x] **Task 7.3: 공통 건물 생성 경로 구현**
  - 2026-10-11 티어·표시 이름 현행 계약: BuildingStateApply의 BuildingLifecycleApplySystem과 공통 SpawnBuilding은 TargetType/TargetTier로 Config·프리팹을 조회하고 BuildingType.Type/Tier 및 원본 기본 크기·설치 표식을 EndBuilding에 기록한다. 직접 Spawn의 크기 생략만 Config를 사용하고 다른 티어를 대체 선택하지 않는다. 현장 완공도 같은 공통 Spawn을 호출한다. 조회 실패는 기존 Null/중단 진단이며 전체 Playback rollback을 보장하지 않는다. [명세](../Specifications/BuildingTierAndDisplayName.md).
  - 선행 조건: Task 7.1·7.3.1 및 현재 이식된 건물 타입의 데이터 계약.
  - 초기 구현 기록(현재 계약은 위 후속 참조): `SpawnBuildingRequest` 요청 컴포넌트(`IRequestComponent`) 및 Phase 5 `StateApplyGroup`의 `BuildingLifecycleApplySystem` 구현. 베이킹된 프리팹(`PrefabLookupUtility.TryGetBuildingPrefab`)과 `BuildingConfig` 설정 데이터를 연계하여 완공 건물 엔티티 인스턴스화, 공통 컴포넌트(`BuildingType`, `BuildingFootprint`, `GridPosition`, `Direction`, `PlacementStamp`, `LocalTransform`) 및 핵심 6종 건물(`Belt`, `Miner`, `Crafter`, `Storage`, `Splitter`, `Merger`)의 타입별 필수 상태/의사결정/버퍼 컴포넌트 원자적 초기화. 요청 및 현장의 `PlacementStamp`를 건물 엔티티로 승계. 등록 프리팹이 없으면 Null과 중단 진단으로 생성 거부(F-024). 무DB fallback은 제거했으며 테스트도 명시적인 프리팹 DB를 구성한다. 요청 엔티티는 단일 프레임 내 파괴(`Consume-on-Apply`).
  - 현재 연결/후속: Completion은 BuildingLifecycleUtility.SpawnBuilding으로 완공 건물을 직접 구성한다. 공통 생성은 11종의 현재 역할을 연결했으며 전신주/주 시설의 전신주, 석탄 발전기의 저장/연료/발전, 정거장/주 시설의 망/슬롯, 각 전력 참가 역할을 부착한다. 연구 진행/충전 Producer/주 시설 자동 시작은 후속이다.
  - 당시 검증 기록(새 실행 수가 아님): `Phase7BuildingLifecycleTests` 10개 단위/통합 테스트 전수 통과 (Belt/Miner/Crafter/Storage/Splitter/Merger 컴포넌트 및 버퍼 초기화, `BuildingConfig` 속도·용량 반영, 프리팹 인스턴스화, Strict Fail 거부, 회전 Footprint 유효 크기, 무효 타입 거부). 전체 EditMode 테스트 244/244 Pass (100%).
  - 완료 기준: 현재 이식 대상 건물이 일관된 초기 상태로 생성되고 실패 시 잔류 엔티티·점유가 없다.

- [x] **Task 7.4: 공사 자재 요구량·수령 계약 구현**
  - 현재 진행(2026-10-12): **건설 코어·실물 정산 코드 연결 확인**. 현장 요구 버퍼와 Stored 실물에 Drone Lifecycle의 실제 공급 성공분을 반영한다. 과거 공사 운송의 별도 등록/수령 처리는 없고 실제 신호 Producer·자동 운송은 Phase 9의 남은 범위다.
  - 선행 조건: Task 7.2 및 Item 소유권·저장 계약.
  - 초기 구현 기록(아래 수치는 당시 버전이며 현재 수령은 앞의 Drone Lifecycle 계약을 따름): `ConstructionMaterialRequirementElement`에 `ReservedQuantity` 및 순수 계산 프로퍼티(`RemainingRequired`, `RemainingToReserve`, `IsSatisfied`, `IsFullyReserved`)를 추가하여 운송 예약과 실제 도착 자재를 구분하는 순수 데이터 계약 정립. `SupplyConstructionMaterialRequest` 요청 컴포넌트(`IRequestComponent`) 및 Phase 5 `StateApplyGroup`의 `ConstructionLifecycleApplySystem` 내부 `ConstructionMaterialApplyJob` 구현. 현장 유효성, 요구 품목 일치, 잔여량 존재 검증 후 자재 수령(`DeliveredQuantity` 증가, `ReservedQuantity` 차감), 현장 진행도(`Progress`) 갱신, 아이템 소유권의 현장 이전(`ItemOwnership.Stored(TargetSite)`), 렌더링 비활성화(`DisableRendering`), 현장 `StoredItemElement` 버퍼 등록을 처리한다. 수량/진행/버퍼는 Job에서 직접 갱신하고 Owner/렌더 태그와 요청 삭제는 EndStateApply에서 반영한다. 잘못된 품목·초과 전달·무효 현장 시 Strict Rejection(수령 거부, 아이템 소유권 유지, 요청만 소비) 적용. 단일 프레임 내 요청 엔티티 파괴(`Consume-on-Apply`).
  - 후속 연결: 현장 공급 예약/실제 운송 도착/목적지 공간 경합은 완료된 Task 9.6/9.12/9.20을 따른다. 공급원 재고나 목적지 공간의 영속 예약은 추가하지 않는다. 완공 시점의 자재 소비 및 건물 전환은 Task 7.5에서 처리.
  - 당시 검증 기록: `Phase7ConstructionMaterialTests` 8개 단위/통합 테스트 전수 통과 (순수 계산 프로퍼티, 단일 유효 수령 및 소유권 이전/버퍼 등록, 기존 예약 차감, 잘못된 품목 거부, 초과 전달 거부, 무효 현장 거부, 동일 프레임 다중 전달 누적, 묶음 초과 시 한도 내 부분 수령 및 잉여분 거부). 전체 EditMode 테스트 252/252 Pass (100%).
  - 완료 기준: 자재 수량·품목·소유권이 일치하며 수령 성공 여부를 운반 측에 전달할 수 있다.

- [x] **Task 7.5: 공사 완료 및 건물 전환 구현**
  - 현재 진행(2026-10-12): **코드 구현 확인**. BuildingStateApply 마지막에서 실제 도착량·활성 월드 방해물을 검사하고 공통 Spawn 성공 후에만 EndBuilding에 현장/자재 삭제를 기록한다. 이번 드론 틱 마지막 납품/회수는 다음 건물 틱에 완공으로 반영된다.
  - 2026-10-11 티어·표시 이름 현행 계약: BuildingStateApply 마지막의 ConstructionCompletionApplyJob은 ConstructionSite.TargetBuildingType/TargetTier와 기본 크기·PlacementStamp를 공통 Spawn에 전달한다. 성공 후 자재/현장 삭제를 EndBuilding에 기록하고 다음 Synchronization이 같은 조합의 공간 정보를 등록한다. 도착량 부족·바닥 차단·Spawn 거부의 보류/보존 정책을 유지한다. 이번 상위 티어 통합 사례는 자재 도착을 직접 준비한 것으로 실제 드론 운송을 증명하지 않는다. [명세](../Specifications/BuildingTierAndDisplayName.md).
  - 선행 조건: Task 7.3~7.4.
  - 초기 구현 기록(현재 계약은 위 후속 참조): Phase 5 `StateApplyGroup`의 `ConstructionLifecycleApplySystem` 내부 `ConstructionCompletionApplyJob` 구현. 자재 요구량 충족(`requirement.IsSatisfied`) 및 바닥 아이템 청소 플래그(`AwaitingItemClearance`) 해제 확인 시, 공통 Spawn이 non-Null을 반환한 뒤에만 현장 보관 자재 삭제를 ECB에 기록한다. Null이면 같은 틱의 정상 수령을 포함해 현장과 자재를 보존한다. `BuildingLifecycleUtility.SpawnBuilding`을 통해 같은 EndStateApply ECB에 기록하여 완공 건물 엔티티를 생성하고 속성(`TargetBuildingType`, `GridPosition`, `Direction`, `BuildingFootprint`, `PlacementStamp`, `LocalTransform`) 및 타입별 필수 상태/의사결정/버퍼 컴포넌트 100% 승계 주입. 기존 `siteEntity`를 파괴하여 `siteEntity` 소멸과 완공 건물 탄생이 동일 ECB Playback 틱에 발생하도록 함으로써 점유 공백(Spatial Void) 0을 달성.
  - 후속 연결: 드론 예약 상태와의 실제 연동은 완료된 Task 9.20에서 검증했다. 공사 취소 및 미완성 자재 반환은 Task 7.6에서 구현.
  - 당시 검증 기록(새 실행 수가 아님): `Phase7ConstructionCompletionTests` 8개 단위/통합 테스트 전수 통과 (자재 충족 시 현장/자재 소비 및 건물 생성/컴포넌트 초기화, 자재 부족 시 전환 보류, 바닥 청소 플래그 활성 시 완공 보류 및 해제 시 완공, 자재 공급 파이프라인 연계 및 완공 상태 검증, 복수 품목 자재 전수 충족 검사, 요구량 0 즉시 완공, 공간 인덱스 점유 연속성 유지 검증, 무효 목표 타입 차단). 전체 EditMode 테스트 248/248 Pass (100%).
  - 완료 기준: 중복 소비·중복 생성·점유 공백 없이 현장에서 건물로 전환된다.

- [x] **Task 7.6: 공사 취소 및 도착 자재 반환 구현**
  - 현재 진행(2026-10-12): **코드 구현 확인**. ConstructionCancelCommandSystem이 Cancelled를 즉시 기록해 중복 반환을 막고 도착 실물의 Owner/좌표/렌더와 현장 삭제를 EndCommand에 기록한다. 다른 드론의 미도착 적재품은 새로 생성/이전하지 않으며 Drone Lifecycle 재배정에서 보존한다.
  - 선행 조건: Task 7.2·7.4~7.5.
  - 초기 구현 기록(현재 취소는 위 Command/EndCommand 계약을 따르며 다음 Job/체인은 제거됨): Phase 5 `StateApplyGroup`의 `ConstructionLifecycleApplySystem` 내부 `CancelConstructionApplyJob` 구현. 같은 시스템에서 취소→수령→완공 JobHandle을 연결한다. `CancelConstructionRequest`를 소비하여 취소 승인 시 `site.Flags |= ConstructionSiteFlags.Cancelled`를 즉시 마킹하여 동일 프레임 [자재 도착/수령] 및 [완공 전환]을 원천 차단(Cancel Wins 정책). 현장에 이미 보관된 자재(`StoredItemElement`)를 `ItemOwnership.WorldItem`으로 전환하고 `DisableRendering` 제거 및 현장 그리드 좌표로 방출. `ECB.DestroyEntity(TargetSite)`를 통해 현장을 파괴하여 Phase 6 공간 동기화 시 건물 공간 점유를 안전하게 자동 해제. 중복 취소, 기파괴/완공 건물 대상 취소에 대해 요청만 안전하게 소비(Idempotent Drop / Strict Rejection).
  - 후속 연결: 운송 중 취소/화물 복구/남은 드론 예약 해제는 완료된 Task 9.15~9.16/9.20을 따른다.
  - 당시 검증 기록: `Phase7ConstructionCancelTests` 7개 단위/통합 테스트 전수 통과 (빈 현장 즉시 취소 및 파괴, 보관 자재 보유 현장 취소 시 WorldItem 전환 및 DisableRendering 제거/바닥 방출, 완납 현장 취소 시 자재 반환 및 완공 차단, 동일 프레임 자재 공급+취소+완공 경쟁 시 Cancel Wins 및 자재 드론/월드 보존, 동일 프레임 중복 취소 Idempotent Drop, 무효/완공 대상 취소 Strict Rejection, 취소 시 공간 인덱스 해제). 전체 EditMode 테스트 255/255 Pass (100%).
  - 완료 기준: 확인된 취소 우선순위(Cancel Wins)를 지키고 자재·현장·공간 예약이 중복 정리되거나 남지 않는다.

- [x] **Task 7.7: 건물 철거 코어 및 내용물 반환 구현**
  - 현재 진행(2026-10-12): **코어 구현 확인**. Command의 PendingBuildingDemolition 승인·작업 중단, Spawn Admission의 생성 폐기, 기존 실물 반환·종류/티어별 비용 환급을 EndBuilding에 적용한다. 현재 Item Lifecycle/Ownership이 철거 승인 요청을 다시 읽는 과거 계약은 아니다. 드론 철거 확인/결과는 완료된 Task 9.17을 따르고 정거장 재배치는 완료된 Task 9.19 계약을 따른다.
  - 2026-10-11 티어·표시 이름 현행 계약: 철거 환급은 완공 BuildingType.Type/Tier와 일치하는 비용 행만 조회하며 공통 ItemLifecycleUtility로 EndBuilding에 생성한다. 기존 Stored/Product 실물 반환·Indestructible/Destroy 보호는 유지했다. 상위 창고의 Copper 3개만 환급하는 통합 사례와 기존 철거 19/19가 통과했다. 환급 실패 보상/전체 rollback은 별도다. [명세](../Specifications/BuildingTierAndDisplayName.md).
  - 선행 조건: Task 7.3, Item 소유권 경계 및 Phase 6 연결 변경 처리.
  - 초기 구현 기록(현재 계약은 위 후속 참조): `BuildingDemolitionCommandSystem`이 검증·중복 제거한 요청을 `BuildingLifecycleApplySystem`이 소비한다. 기존 Stored/Product 실물을 반환하고 건축 비용을 공통 `ItemLifecycleUtility`로 새로 생성하며 건물/요청 삭제는 EndStateApply에 기록한다. `ItemLifecycleApplySystem`도 같은 승인 요청을 읽어 철거 대상 생산 결과와 Storage/Product Spawn을 거부한다. 선소비 재료·광물의 보상은 없으며 전력/드론 연결은 후속 범위다.
  - 연결/후속: 전력 참여 제외/망 정리는 완료된 Task 8.7 계약을 따른다. 일반 건물의 실제 드론 철거는 완료된 Task 9.17을 따르며 정거장 수행자 재배치는 완료된 Task 9.19를 따른다.
  - 당시 검증 기록(새 실행 수가 아님): `Phase7BuildingDemolishTests` 13개 단위/통합 테스트 전수 통과 (빈 건물 철거, 보관/생산 내용물 월드 방출, 건축 비용 자재 100% 환급 스폰, Indestructible 파괴 거부, 무효/공사현장 대상 거부, 동일 프레임 중복 철거 멱등성, 공간 인덱스 해제, 벨트 철거 시 아이템 정적 보존, 프리팹 DB 아이템 환급 스폰, 프리팹 누락 시 Strict Fail Policy, 동일 틱 이동 아이템 타이밍 무결성 검증, 동일 프레임 물류 적용 후 철거 순서 보장 검증, EndCommandECB 즉시 커밋 검증). 전체 EditMode 테스트 268/268 Pass (100%).
  - 완료 기준: 승인 철거의 중단/반환/환급/삭제는 Command/EndBuilding, 전력 제외/연결 정리는 Power/EndPower, 공간 갱신은 Synchronization에서 처리한다. 드론 수행/재배치는 완료된 Task 9.17/9.19와 연결하며 전체 틱 rollback은 보장하지 않는다.

- [x] **Task 7.8: 건설 코어 수명주기 통합 검증**
  - 현재 진행(2026-10-12): **기존 코어 완료 기록 유지·현재 fixture 정의 확인**. 현재 Phase7EndToEndConstructionPipelineTests는 기본 수명주기·취소·벨트 방향/재배치·티어 창고 흐름을 갖는다. 아래 초기 테스트명/6페이즈/2-Sync Point 기록은 당시 범위이고 이번 새 실행 결과가 아니다. 직접 자재 준비를 실제 드론 운송으로 확대하지 않는다.
  - 2026-10-11 티어·표시 이름 현행 계약: 현재 선택 통합 흐름은 Command→건물 도메인→Synchronization과 EndCommand/EndBuilding을 사용한다. 기존 4사례에 Storage 3티어의 독립 JSON 정의/해금/원형/크기/용량/자재/직접 생성/환급 사례를 추가해 해당 클래스 5/5를 확인했다. 다른 티어 벨트 요청의 방향 변경 방지도 기존 사례에서 검사했다. 전체 111/111은 관련 8클래스의 선택 실행이며 전체 프로젝트/실제 드론 이동·Play Mode 통과 수가 아니다. [명세](../Specifications/BuildingTierAndDisplayName.md).
  - 선행 조건: Task 7.2~7.7.
  - 초기 구현 기록(현재 계약은 위 후속 참조): 6대 Phase(`Command` → `Decision` → `Reservation` → `Execution` → `StateApply` → `Synchronization`) 전체가 결합된 `GameSimulationGroup` 메가 파이프라인 상에서 건설 코어 수명주기(배치 요청 → 현장 실체화 → 자재 공급 → 완공 전환 → 생산/물류 가동 → 철거/환급 및 취소) 전 과정을 유기적으로 통합 검증. 2-Sync Point 아키텍처(`EndCommandEntityCommandBufferSystem`, `EndStateApplyEntityCommandBufferSystem`) 및 StateApply 내 실행 순서(`RoutingApplySystem`, `BuildingItemStorageApplySystem` → `BuildingLifecycleApplySystem`)가 실체화/스폰/철거 트랜잭션과 점유 공백(Spatial Void) 0을 정확히 보장함을 확인.
  - 후속 연결: 실제 드론 운송·자재 배차 및 정거장 연동은 Phase 9, 전력망 연결 및 발전기 가동은 Phase 8에서 검증.
  - 당시 검증 기록(새 실행 수가 아님): `Phase7EndToEndConstructionPipelineTests` 5개 E2E 통합 테스트 전수 통과:
    1. `Test01_HappyPath_FullConstructionLifecycle_ToOperationalLogisticsAndDemolition`: Miner 배치 → 현장 점유 → 자재 공급 → 점유 공백 없는 완공 스폰 → 30틱 연속 시뮬레이션 및 실제 채굴 생산 → 철거 및 채굴물/자재 반환/공간 해제 완전 수명주기 검증.
    2. `Test02_CancelWins_PartialSupply_ToCancellation_RefundsWorldItemsAndReleasesSpatial`: Storage 자재 부분 납입 후 동일 틱 추가 자재+취소 동시 인큐 시 Cancel Wins 우선순위 적용, 기납입 자재 WorldItem 바닥 방출 및 현장 파괴/공간 해제 검증.
    3. `Test03_BeltOverwrite_UpgradeLifecycle_SameBeltRedirectAndDifferentBeltUpgrade`: 동일 벨트 방향 재배치 시 무공사 즉시 Direction 갱신 및 이종 건물 충돌 배치 거부/벨트 보존 검증.
    4. `Test04_ImmediateRepositioning_DemolishAndReconstructOnSameTile`: Storage 철거 후 자재 환급 및 바닥 정돈 직후 동일 타일 신규 Belt 배치, `AwaitingItemClearance` 회피 및 자재 공급 후 Belt 정상 완공 전환 검증.
    5. `Test05_MultiTickContinuousSimulation_StressAndWorldInvariantZeroViolation`: 채굴기-벨트-창고 물류 라인과 공사 현장이 공존하는 복합 환경에서 100틱 연속 시뮬레이션 구동 시 `WorldInvariantValidationSystem` 위반 0건 스트레스 검증.
    - 전체 EditMode 테스트 273/273 Pass (100%).
  - 완료 기준: 현재 Command/EndCommand → Preparation → Power/EndPower → Building/EndBuilding → Drone → SimulationCommit/EndSimulation → Synchronization과 각 ECB 경계에서 건설 코어 수명주기·공간/아이템 정합성을 확인하고 테스트 주입과 실제 수행부의 범위를 구분한다. 이후 구조 변경의 새 실행 증거는 별도로 확인한다.

---

## ⚡ [Phase 8] Power Grid (전력 네트워크)

- [x] **Task 8.1: 전력 설정·컴포넌트·상태 소유권 정의**
  - 완료(2026-10-12, 후속 정리 반영): BuildingConfig에 종류·Tier별 power 객체를 통합하여 기존 Init에서 검증/ECS 게시한다. 전력 컴포넌트 10개·unmanaged 능력 설정·순수 정사각형/OR 범위 유틸리티를 정의하고 [전력 명세](../Specifications/PowerGrid.md)에 소유권·실행 순서·에너지 보존·경계 기대 결과와 후속 검증 담당을 확정했다. 별도 PowerConfig.json/meta는 이관 후 제거했다. 후속 사용자 지시로 전력 전용 시계·연료 참조 버퍼·실제 발전 결과·망 집계의 독립 컴포넌트 4개를 제거했다.
  - 완료 범위·후속: 기존 설정·기본 정의·계약은 유지한다. 2026-10-13 PowerPole/PowerGrid의 StableId 필드와 발급 주석을 제거하고 아래 8.2 코드를 다시 구현했다. 현재 연료/생산 연결과 페이즈·소비 정책은 2026-10-15 Task 8.6~8.7과 전력 명세를 따른다. 연구/충전·주 시설 자동 생성은 후속이다.
  - 레거시 검토: 전력 설정은 전신주 범위·발전기 출력·석탄 에너지·소비 건물을 전체 검증한 뒤 게시했다. 파일 조회 helper와 도메인 검증/게시를 분리하고 현재 설정 실패 계약을 재사용한다. 망 집계와 셀 공급 범위의 소유자·원본/파생 데이터를 구분한다.
  - 선행 조건: 현재 생산·공간·건물 생성 계약과 기존 전력 설정 확인.
  - 구현 범위·상태 소유자: 전신주·발전기·소비자·망 상태를 정의하고 토폴로지, 공급 범위 조회, 외부 공급 데이터의 책임을 구분한다.
  - 사용자 확정 — 실행 순서·프레임 기준(2026-10-15 갱신): Command/EndCommand → Preparation → Power(Decision → Reservation → Execution → StateApply → EndPower) → Building/EndBuilding → Drone/EndSimulation → Synchronization. Preparation은 전력과 독립적인 작업 의도·수요, Power는 선택·망·가용량·예산·연료 소비·공급 게시를 소유한다. 배정량은 이번 틱 소비로 확정하며 PowerUsageResult와 소비 이후 정산은 없다. 망 합계는 임시 집계이며 망/전환 연료 실물은 EndPower에서 확정한다. 새 입고/생성은 다음 틱부터, 승인 철거는 이번 틱부터 반영한다. 모든 도메인은 같은 min(World DeltaTime, GameConstants.MaxSimulationDeltaTime)을 사용하고 별도 시계/Tick 필드를 두지 않는다. 무작업/단절/비활성도 초기화하며 그룹 순서와 Job 의존성을 함께 선언한다.
  - 사용자 확정 — 수요: 실제로 작업 가능한 소비자만 수요를 발생시킨다. 연결된 모든 소비자의 정격 소비량을 항상 합산하던 레거시를 그대로 이식하지 않는다. 정격 능력의 설정 원본, 각 도메인이 작성하는 이번 틱 수요, 전력이 게시하는 공급 결과를 구분한다. 공급률 0 자체를 수요 0의 근거로 사용하지 않는다. 전력을 제외한 작업 조건으로 수요를 준비해야 정전 후 복구할 수 있다.
  - 사용자 확정 — 설정 원본·티어: PowerConfig.json의 전신주·발전기·소비자·석탄 연료 설정을 BuildingConfig.json으로 통합했다. 종류·Tier별 역할의 power 객체를 BuildingConfigElement.Power로 게시하며 다른 정의를 상속/대체하지 않는다. 석탄 에너지·저장 슬롯과 역할별 필수 필드/값은 JSON·공개 게시·사전 등록에서 검증한다. 별도 PowerConfig.json은 제거했다. [건물 설정 명세](../Specifications/BuildingTierAndDisplayName.md), [전력 명세](../Specifications/PowerGrid.md)를 따른다.
  - 설정 실패·게시: 통합한 전력 필드는 BuildingConfig 검증에 포함하고 성공한 전체 정의를 원자적으로 게시한다. 현재 파일/파싱/검증 실패의 로그·미게시·SimulationFatalError·자동 재시도 없음 계약을 재사용한다. 별도 PowerConfig 로더나 독립 설정 원본을 추가하지 않는다. 전력 파생 게시 데이터를 따로 둘 경우의 준비 검사는 통합 원본과 일치해야 한다.
  - 사용자 확정 — 범위: 전신주의 공급 범위와 전신주 간 연결 범위는 각각 단일 스칼라 range로 정의하여 X/Y에 같은 값을 적용한 정사각형으로 조회·표시한다. 기존 supplyRangeX/Y 및 connectionRangeX/Y 구분은 제거했고 공급과 연결의 두 역할은 유지한다. range는 중심 ± range의 경계를 포함하는 셀 반경이다. range 5는 11×11 셀이다. 서로 다른 Tier/range의 전신주도 둘 중 한쪽 연결 범위에 상대 중심이 포함되면 연결한다(OR). 범위 표시 UI 구현은 Task 10B의 후속이다.
  - 사용자 확정 — 작업 자격: MinerWorkPreparation.CanMine과 CrafterWorkPreparation.CanStartCraft/CanAdvance를 읽어 BuildingPowerDemandPreparationSystem이 이번 틱 수요를 준비한다. 실행 결정은 공급 이후 BuildingDecision이 작성한다. Crafter가 진행 완료 후 결과 확정/출력 공간만 기다리는 상태는 수요 0이다. 미완료 Crafter의 출력 공간과 진행 허용 여부는 현재 도메인 결정 계약을 유지한다. 연구는 전력 외 신규 착수 조건 또는 진행할 로컬 주기를 기준으로 수요를 준비한다.
  - 사용자 확정 — 무전력 제작: 공급률 0이면 Crafter의 신규 착수·재료 선소비는 대기하고 이미 착수한 진행도·실물은 보존한다. 완료된 제작물의 결과 확정·출고는 허용하며 기존 출력 공간 검사는 유지한다. 연구는 기존 확정 명세의 무전력 신규 착수 금지와 진행 보존을 따른다.
  - 사용자 확정 — 배정량 확정 소비(2026-10-15 갱신): Power에서 전역 입력/예산을 모두 검증한 뒤 발전기 연료를 전환·차감하고 공급을 한 번 게시한다. 배정받았지만 실행하지 못한 전력과 조기 완료의 잔여분도 소비로 확정한다. 소비 이후 환급·재정산·같은 틱 재배분은 없으며 마지막 연료의 부분 공급과 발전기 예산/소비자 배정 한도를 검사한다. Power 실패는 같은 틱 Building/Drone을 차단하지만 Command rollback은 보장하지 않는다.
  - 사용자 확정 — 충전 수요 준비: 드론 도메인은 EndBuilding 뒤에 실행되지만 공통 공급 계산 전에 충전 후보·배터리 상태로 이번 틱 충전 예산을 준비한다. 이번 틱 새로 귀환한 드론은 다음 틱부터 충전한다. 후속 배차 등으로 실행되지 않은 충전도 Power에서 배정량을 소비로 확정하며 환급/재정산하지 않는다. 실제 충전 Writer는 Task 9.14에서 구현한다.
  - 사용자 확정 — 연료 저장: 석탄 발전기는 종류·Tier별 BuildingConfig.storageCapacity와 기존 Coal MaxStack을 사용한다. 사용자 지정 임시 1슬롯을 실제 JSON에 설정했고 현재 슬롯당 용량은 50이다. 별도 실물 10개 상한은 유지하지 않는다. 실제 공통 생성/완공·일반 입고 연결은 Task 8.6에서 구현했다.
  - 사용자 확정 — 연료 에너지: coalEnergyPerItem은 발전기 종류·Tier별로 석탄 한 개에서 얻는 에너지를 설정한다. CoalGenerator Tier 1의 임시 600을 실제 JSON/게시 데이터에 이관했으며 향후 밸런스 조정에서 변경한다.
  - 현재 구현 연결: 그룹 내부 순서/Writer/초기화/연료 전환/정산/삭제와 Job 의존성은 Task 8.2~8.7에서 연결했다. 전력 검증 scratch는 PowerValidationInitializationSystem이 소유하고 EndPower가 첫 오류/ECB 공개를 담당한다. 별도 전신주/망 번호나 PowerFrameState/PowerReadContext/연결 스냅샷은 없다.
  - 후속 연결: 완료된 망/공급/연료/생산 연결을 재사용해 Task 9.14의 충전과 Task 10A.3의 연구 수요/진행 Producer, Task 9.22의 자동 시작을 연결한다. 기존 확정 규칙을 새 미확정 사항으로 되돌리지 않는다.
  - 검증: 통합 설정의 누락·중복·잘못된 값·종류/Tier 대응과 도메인 간 데이터 읽기·쓰기 계약을 검사한다. 연료 없음→입고, 마지막 연료 소진, 공급 중 설치/철거, 작업 가능/대기 전환, 수요 산정 후 실행 실패, 충전 후보 변경의 틱별 기대 결과와 담당 검증 Task를 기록한다. Task 8.7의 GameSimulationGroup/ECB 경계 검증 기록을 재사용하고 드론·연구 연결은 각 후속 Task에서 확인한다.
  - 완료 기준: 생산 도메인이 전력망 내부 구조를 몰라도 공급 결과를 소비할 수 있는 계약과 실행 순서·프레임 기준·경계 사례의 기대 결과가 확정된다. 연구/충전/자동 시작의 후속 구현과 전체 제품 실행/성능 검증은 별도로 남긴다.
  - 새 검증(2026-10-12): Editor 재컴파일 completed/failed false/errors 없음·ready/비리로드·현재 runtime/editor DLL을 확인했다. 선택 EditMode는 신규 전력 계약 26, 기존 건물 Init 1·정의 24·프리팹 준비 19로 총 70/70 통과했다. 실제 GameSimulationGroup 전력 틱·연료/생산/충전·Play Mode·베이킹·Player 빌드·성능은 미실행이며 각 후속 검증에 남긴다.
  - 후속 제거 검증(2026-10-12): 소비처에 독립적인 FuelEnergyState 이름을 유지하고 전력 전용 시계·연료 참조 버퍼·발전 결과·망 집계 컴포넌트 4개와 남은 프레임 Tick 필드를 제거했다. 프레임 초기화·기존 보관 연료 재검사·일시 집계/정산 계약을 갱신하고 Editor 컴파일을 확인했다. 위 70사례는 초기 Task 8.1 검증 기록이며 이번 정의 정리 후 테스트를 재실행한 수치가 아니다.

- [x] **Task 8.2: 전신주 추가 및 망 생성·병합 구현**
  - 당시 완료 기록(2026-10-13, 이후 Power 분리/연료/생산 연결 전): 롤백 후 공통 전신주 부착·프레임 결정·망 생성/병합·공개 연결 인덱스/Fence를 다시 구현하고 Unity 컴파일 확인과 관련 선택 EditMode를 통과했다. 전력 전용 그룹은 추가하지 않았다. 제거/분리와 공급/연료·생산/충전은 후속이다.
  - 사용자 확정 — 생성 범위: 후속 공통 직접 Spawn/현장 완공은 일반 전신주와 주 시설에 전신주 태그·초기 연결을 부착한다. 발전기/소비자 연결은 8.7, 주 시설 자동 생성은 9.22다.
  - 사용자 확정 — 연결: 종류·Tier의 단일 connection range를 셀 반경 정사각형으로 검사하고 한쪽 범위에 상대 중심이 포함되면 연결한다(OR). 공급 범위 중첩만으로 병합하지 않는다.
  - 사용자 확정 — 식별/순서: 전신주와 망은 Entity로 식별하고 망은 전신주와 별도 Entity로 관리한다. 별도 StableId/번호 발급을 두지 않으며 기존 PlacementStamp.Compare를 사용한다. 기본 정의의 남은 StableId 필드를 제거했다.
  - 사용자 확정 — 병합: 기존 유효한 망 소속 전신주 중 설치 순서가 가장 앞선 전신주의 망 Entity를 유지한다. 새 전신주의 설치 기록이 더 빨라도 기존 망 중에서 유지 대상을 선택한다. 소속 변경과 나머지 망 삭제는 같은 ECB 경계에 공개한다.
  - 사용자 확정 — 같은 틱: 연결 계산 결과는 이번 틱 공급 계획에 사용하고 실제 망 생성/소속 변경은 EndPower에 공개한다. N틱 EndBuilding에 생성된 참가자는 N+1부터 공급에 참여한다. ECB 예약 Entity를 살아 있는 망이나 다른 ECB의 참조로 사용하지 않는다.
  - 현재 소유자/자료(2026-10-15): PowerGridTopologyReservationSystem은 PowerReservation에서 이전 공개 망과 전신주 입력을 읽어 연결/대표/유지 망을 계획한다. PowerGridTopologyApplySystem은 PowerStateApply에서 준비된 계획을 EndPower에 기록한다. 계획 필드는 RepresentativePole·RetainedGrid이며 대조 전용 ExpectedGrid는 제거했다. 별도 준비 맵/Fence나 예약 Entity는 없고 PowerGridConnectionSyncSystem이 공개 연결 인덱스/Fence를 소유한다. 이후 단계는 중간 Writer가 없는 원본을 다시 대조하지 않는다.
  - 선행 조건: Task 8.1.
  - 후속 연결: 제거/분리는 8.3, 일반 건물 공급 연결은 8.4에서 구현한다.
  - 검증 계획: 실제 Spawn/완공·기존 그룹/ECB 경계에서 다음 틱 참여, 독립 망, 연결 다리, 기존 망 유지, 범위 경계/다른 Tier, 공급만 겹치는 경우, 중복 등록/무효 참조와 공유 자료의 접근 의존성을 확인한다.
  - 완료 기준: 연결 규칙에 맞는 망만 병합되며 중복 등록·유효하지 않은 망 참조가 없다. 폐기한 재구현의 과거 성공 결과는 다음 구현의 증거로 사용하지 않는다.
  - 롤백 검증(2026-10-13): 재구현의 추가 파일 8개를 제거하고 수정한 C# 5개가 136a44f74와 Git 정규화 해시로 일치함을 확인했다. 소스 차이는 기존 전력 그룹 삭제 7개만 남았으며 git diff --check는 통과했다. 재컴파일은 CLI의 STATUS_PIPELINE_LOAD_PENDING으로 시작되지 못했고 기존 성공 결과를 롤백 이후 실행 증거로 사용하지 않는다.
  - 새 구현 검증(2026-10-13): 현재 Unity 참조·Entities 소스 생성기로 수행한 별도 런타임/Editor C# 빌드는 각각 오류 0·경고 0이다. 새 통합 5사례는 Spawn/완공→다음 틱 참가·중복 생성 방지, 기존 망 유지/ECB 공개, 다른 Tier의 OR/공급만 겹침, 무효 참조 Fatal/이전 결정 제거, 인덱스 Reader/재할당/빈 맵 수명을 대상으로 한다. 기존 설정 검증으로 이 실제 망 흐름을 다루지 않아 추가했다. Unity CLI 컴파일은 Pipeline 인스턴스 연결 오류로 시작하지 못했으며 새 5사례와 기존 공통 생성/완공 선택 EditMode는 미실행이다. 연결 복구 후 실행 검증을 완료해야 한다.
  - 연결 복구 후 검증(2026-10-13): Unity 재컴파일 상태 up_to_date/failed false/errors 없음/compilationFailed false, Editor ready·컴파일/리로드 없음·Play stopped, runtime/Editor DLL 최신성을 확인했다. 선택 EditMode는 Phase8PowerTopologyTests 5/5, Phase8PowerContractTests 26/26, Phase7BuildingLifecycleTests 11/11, Phase7ConstructionCompletionTests 8/8로 이번 실행 총 50/50이며 실패·생략·불확정은 0이다. 위 미실행 상태와 완료 보류를 해제한다. 과거 폐기한 구현의 성공 수치와 합산하지 않으며 Play Mode·베이킹·Player 빌드·성능과 실제 공급/연료/생산/충전 검증은 미수행이다.
  - 명명/책임 분리 후 검증(2026-10-13): Reservation 시스템/파일 이름과 참조·문서를 갱신하고 망 생성/연결 변경/병합 삭제 기록을 BuildingStateApply의 Apply 시스템으로 이관했다. 기존 meta GUID와 EndBuilding 공개 계약을 유지했다. Unity 컴파일 completed/failed false/errors 없음·ready/비컴파일/비리로드·최신 runtime/Editor DLL을 확인했다. 선택 EditMode는 토폴로지 6/6·공통 생성 11/11·공사 완공 8/8로 이번 25/25, 실패·생략·불확정 0이다. 기존 병합 검증에 Reservation/Apply/Playback 경계 검사를 더하고 준비 후 연결 변경 실패의 회귀 1사례를 추가했다. 앞선 50사례와 합산하지 않으며 전력 설정 테스트·Play Mode·빌드·성능은 이번에 재실행하지 않았다.

- [x] **Task 8.3: 전신주 제거 및 망 분리 구현**
  - 당시 완료 기록(2026-10-13, 이후 Power 분리 전): 기존 Reservation/StateApply에 망 분리 유지권·비활성 해제·빈 망/모든 런타임 참조 정리를 연결하고 기존 철거 요청/Command/EndBuilding 경계로 검증했다. 공급 전신주 검색·발전기/소비자 제품 등록·발전/연료/생산/충전은 후속이다.
  - 사용자 확정 — 1A: 기존 망의 남은 활성 멤버 중 PlacementStamp.Compare가 가장 앞선 전신주의 연결 집합만 기존 망을 유지하고 다른 집합은 새 망을 생성한다. 이전 대표가 없어져도 남은 멤버로 판단한다.
  - 사용자 확정 — 2A: 기존 망별 분리 유지권을 먼저 확정한 뒤 집합별 기존 병합 규칙을 적용한다. 병합으로 남는 기존 망을 다른 집합에 재배정하지 않는다.
  - 사용자 확정 — 3A: Disabled 전신주는 Grid를 Null로 해제하되 자기 전신주 참조·엔티티·설치 기록을 보존한다. 재활성화 시 다시 연결하며 비활성 상태의 과거 소속을 복원하지 않는다.
  - 레거시 검토: 전신주 추가/제거 후 참가자 연결을 정리하고 남은 연결 성분으로 망을 재계산했다. 이전 전체 재구축은 참고 방식이며 제거·재연결의 공개 시점은 Task 8.1의 프레임 계약을 따른다.
  - 선행 조건: Task 8.2.
  - 구현 범위/상태 소유자: PowerReservation이 활성 원본의 연결 집합/유지권을 계획하고 PowerStateApply가 준비 여부를 확인하여 대표별 망 생성/기존 참조 정리/미사용 망 삭제를 EndPower에 기록한다. 마지막 전신주가 사라진 망도 회수하며 준비 실패를 빈 망으로 취급하지 않는다. Prefab은 제외하고 Disabled 참가자 참조는 정리한다. 앞선 Writer가 보장한 원본 전체를 Apply에서 반복 검사하지 않는다.
  - 기존 철거/연결: DemolishBuildingRequest의 승인은 Command/EndCommand, 이번 틱 Power의 참가 제외/망 연결 정리는 EndPower, 실제 건물 반환/삭제는 Building/EndBuilding이다. 공급 전신주 선택/발전기와 소비자 부착/생산 연결은 8.4~8.7에서 완료했고 연구/충전은 해당 후속 Task를 따른다.
  - 검증: 끝 전신주·연결 다리·마지막 전신주 제거, 반복 제거와 재설치를 검사한다.
  - 완료 기준: 분리된 망과 남은 전신주의 소속이 일치하고 사라진 연결이 남지 않는다.
  - 새 검증(2026-10-13): Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·ready/비컴파일/비리로드/Play stopped와 runtime/Editor DLL 최신성을 확인했다. 선택 EditMode는 Phase8PowerTopologyTests 13/13·Phase7BuildingDemolishTests 19/19로 이번 32/32, 실패·생략·불확정 0이다. 기존 토폴로지 6사례에 실제 철거 기반 끝/다리/이전 대표 제거, 마지막/중복 제거·재설치, Disabled 해제/재활성화, 동시 분리·병합 유지권, 기존 일반/Disabled 참조 정리와 입력 실패 보존의 7사례를 추가했다. 일반 소비자 참조 입력은 fixture이며 실제 제품 등록/공급 선택 증거가 아니다. 과거 성공 수치와 합산하지 않는다. Play Mode·베이킹·Player 빌드·성능과 실제 발전/연료/생산/충전은 미수행이다.

- [x] **Task 8.4: 공급 범위 및 건물의 망 연결 구현**
  - 현재 상태(2026-10-24 소스 대조): PowerGridConnectionDecisionSystem은 PowerDecision에서 활성 일반 참가자의 공급 전신주를 선택한다. PowerReservation의 토폴로지와 준비된 선택을 PowerGridTopologyApplySystem이 EndPower에 공개한다. 발전/소비 역할과 연료/생산 연결은 8.5~8.7에서 완료했고 연구/충전 수요 Producer는 후속이다.
  - 사용자 확정 **1A·2A·3A·4A**: 회전된 점유 셀 하나라도 공급 범위에 닿으면 후보이고, 전체 점유 셀↔전신주의 최소 제곱거리와 PlacementStamp.Compare 동률 규칙으로 매 틱 재선택한다. 유효한 기존 연결도 더 가까운 후보로 변경한다. 일반 참가자의 새 선택은 활성 상태에서만 수행하며 비활성 상태는 8.3의 기존 참조 정리만 적용하고 재활성화 시 다시 선택한다.
  - 공통 생성/완공: Miner·Crafter·ResearchBuilding·CoalGenerator·DroneStation에 PowerGridConnection과 비활성 PowerGridConnectionDecision을 부착한다. 전신주/주 시설은 자기 전신주 참조를 유지한다. EndBuilding에서 생성된 참가자/전신주는 다음 틱부터 선택에 참여한다. 발전기/소비자 역할과 연료/생산 수요 구성은 완료했으며 충전과 연구의 실제 수요/진행은 후속이다.
  - 레거시 검토: 이전 코드 지도에는 이미 회전 후 전체 점유 셀을 검사하고 셀↔전신주 중심 거리 제곱 최소인 전신주를 선택하는 동작이 기록되어 있었다. 첫 점유 셀에서 끝내거나 anchor/시각 중심 거리로 선택하지 않았다. 앞선 단일 좌표 문제 피드백과 시점이 다른 기록이므로 현재 V2 버그나 새 실행 근거로 합치지 않는다. 과거 별도 번호를 사용한 동률 규칙은 재사용하지 않으며 후속 동률 처리는 사용자 확정한 기존 PlacementStamp.Compare를 따른다.
  - 선행 조건: Task 8.2~8.3 및 건물 footprint 계약.
  - 구현 범위·상태 소유자: BuildingConfig의 단일 supply range와 원본 GridPosition·Direction·Footprint를 조회한다. 회전 직사각형 전체에서 가장 가까운 점유 셀을 계산하므로 첫 셀/anchor/시각 중심으로 선택하지 않는다. 참가자별 선택 Job은 병렬로 실행하며 전신주 Entity 목록과 읽기 전용 Lookup을 사용한다. 별도 위치/연결 스냅샷·준비 인덱스·Fence는 만들지 않는다. 결정의 활성 상태는 준비 완료이며 활성 Null 선택은 정상 단절이다.
  - 레거시 피드백 이관: 전체 footprint 규칙을 위 1A로 V2에 확정했다. 이번 테스트에서 1×1·2×2·3×3·Left/Right 회전 비정사각형의 생성/완공, anchor가 범위 밖인 경계 연결과 모든 점유 셀이 범위 밖인 단절을 실제 선택/공개 경계로 대조했다. 과거 실행 기록과 합산하지 않는다.
  - 후속 연결: 연결된 참가자의 발전·수요 계산은 Task 8.5에서 구현한다.
  - 검증: Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·ready/비컴파일/비리로드·최신 runtime/Editor DLL을 확인했다. 선택 EditMode는 전력 토폴로지/연결 21/21·공통 생성 11/11·공사 완공 8/8·기존 철거 19/19로 이번 59/59, 실패·생략·불확정 0이다. 기존 13사례에 없던 공급 선택 통합 흐름 8사례를 추가했다. 중첩 범위의 최소 거리/설치 동률·기존 유효 연결 변경·Reservation/Apply/Playback·비활성/재활성·실제 철거 후 재연결/단절·준비 후 범위 변경 실패의 보존을 확인했다. Play Mode·베이킹·Player 빌드·성능과 실제 전력 배분/생산은 미수행이다.
  - 완료 기준 충족: 공급 범위 중첩으로 망을 합치지 않으며 참가자는 선택한 전신주의 이번 틱 망으로 갱신된다. 새 망의 예약 Entity는 동일 ECB 안에서만 사용하고, 준비 누락/최종 검사 실패로 기존 망/참조를 삭제하지 않는다.
  - Decision 이관 후 검증(2026-10-14): 이름/파일/meta GUID와 실제 그룹/참조를 정리하고 토폴로지 Lookup·선행 준비 검사를 제거했다. 선택에 필요한 전신주 구성/설정은 Decision이 독립 검증하며 망 준비 실패 시 공개 차단은 기존 Apply가 소유한다. 기존 통합 사례에서 새 전신주의 토폴로지 준비 전 선택과 후속 토폴로지 실패 보존을 확인하고, 필수 위치 누락의 Decision 입력 실패 회귀 1사례를 추가했다. Unity 컴파일·ready/비컴파일/비리로드·최신 DLL과 선택 EditMode 22/22·기존 철거 19/19로 이번 41/41을 확인했다. 이전 59사례와 합산하지 않으며 Play Mode·베이킹·빌드·성능은 미수행이다.

- [x] **Task 8.5: 발전량·수요 집계 및 공급률 게시 구현**
  - 당시 완료(2026-10-14): BuildingPowerDemandDecisionSystem/PowerSupplyDecisionSystem이 수요·가용량과 초기화를, PowerBudgetReservationSystem이 예산을, PowerSupplyExecutionSystem이 최종 검사·공급 결과 게시를 소유한다. 실제 연료·생산/사용·연구·충전은 후속이다.
  - 당시 8.5 계약 **1A/2A/3A/4A**(석탄 전환 구현 전의 공급 근거): 정격 기준 동일 가동률·연료 한도 고정 후 부족분 분담, 역할/프레임 상태와 실제 Miner/Crafter 수요의 공통 생성 연결, Decision → Reservation → Execution 책임 분리, 기초 발전/이미 전환된 RemainingEnergy만 공급 근거로 사용한다. 미전환 Coal 실물은 8.6까지 세지 않는다.
  - 공통 생성/완공: MainFacility/CoalGenerator에 발전 역할·계획, MainFacility/Miner/Crafter/ResearchBuilding/DroneStation에 소비 역할/수요/예약/공급 결과를 부착한다. 수요/가용량/예약의 enable은 준비 완료이며 정상 0과 미준비를 구분한다. 연구/충전의 실제 수요 Producer와 주 시설 자동 생성은 후속이다.
  - 레거시 검토: 공급률은 min(1, 가용 발전량/최대 수요), 실제 소비는 기초 발전을 먼저 사용하고 부족분만 석탄 발전에 배정했다. 석탄 가능 출력은 남은 에너지와 보관 연료로 제한했다. 수요 0·연료 부족과 실제 발전/소비/공급의 일치를 확인하고 망 집계를 영속 원본으로 중복 보관하지 않는다.
  - 선행 조건: Task 8.4.
  - 구현 범위·상태 소유자: 이번 틱 선택/Topology의 살아 있는 대표로 집계하여 공개 망 Entity가 아직 없거나 이전 망이 병합/분리되기 전에도 올바른 예산을 계산한다. 집계는 Job 내부 임시 double Native 맵이며 개별 에너지 float를 아래로 반올림해 소비자 총 배정이 발전기 예산을 넘지 않게 한다. 공개 Grid·공간/연결 캐시·영속 집계·별도 시계는 쓰지 않는다. 소비자 PowerSupplyReservation은 준비된 공급률/배정량이며 Execution이 이를 공개한다. Reservation은 준비·대표·유한 수치만 확인하고 Execution은 실제 소비할 연료 조건을 확인한다. 지정 Writer 이후의 대표/수요/연결은 재대조하지 않는다.
  - 현재 갱신(2026-10-15): Power 페이즈로 이관하고 배정량을 확정 소비로 변경했다. 보관 Coal 실물도 가용량에 포함하며 8.6에서 전환/차감을, 8.7에서 생산 반영을 연결했다. 역할 enable은 양수 요청/가용량, 계획 enable은 준비 완료이며 PowerUsageResult는 제거했다.
  - 검증: Unity 컴파일 completed/failed false/errors 없음/compilationFailed false와 ready·비컴파일·비리로드·최신 runtime/Editor DLL을 확인했다. 선택 EditMode는 전력 38/38·공통 생성 11/11·완공 8/8·철거 19/19로 이번 76/76, 실패·생략·불확정 0이다. 기존 22사례에 공급 핵심/실패 통합 흐름 16사례를 추가했다. 실제 작업 결정의 수요와 다음 틱 생성 참여·dt 상한·0/부족/충분·정격/Tier/연료 제한 분담·기초 우선·같은 틱 병합/분리·미전환 석탄 제외·예산 총량·연료/대표/수요 손상·초기화 누락 보호·비활성/실제 철거를 검증했다. 연구/충전 수요는 fixture 입력이며 실제 Producer가 아니다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.
  - 당시 완료 기준 충족: 요청 수요 기반 공통 공급 비율과 배정 한도를 유지하고 망 간 예산이 섞이지 않는다. 준비 실패·누락을 정상 0으로 게시하지 않고 기존 공급은 재사용하지 않는다. 배정량은 실제 사용량/발전량이 아니며 같은 틱에 미사용분을 재배분하지 않는다.

- [x] **Task 8.6: 석탄 입고 및 연료 소비 구현**
  - 완료(2026-10-15): CoalGenerator의 설정 슬롯/Coal Whitelist, 보관 실물+잔량의 가용량, 정수 전환·배정 에너지 차감과 EndPower 삭제를 연결했다.
  - 확정 계약: 전환으로 생긴 공간은 이번 틱 입고에 쓰며 새 입고는 다음 틱 발전부터 쓴다. 사용하지 못한 배정도 소비로 확정하고 환급하지 않는다.
  - 검증: 부족·재공급·부분 공급·전환 공간 재사용·새 입고 지연·Owner 손상·철거 반환을 관련 테스트로 확인했다. Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드와 최신 runtime/Editor DLL을 확인했다. 관련 선택 EditMode 157/157, 실패·생략·불확정 0이다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

- [x] **Task 8.7: 생산 및 건설 수명주기 통합**
  - 완료(2026-10-15): Preparation에 작업 준비 컴포넌트/수요를, BuildingDecision에 공급 이후 실행/출력 결정을 두고 Miner/Crafter Execution은 공급률/에너지 한도로 진행한다. 무전력 신규 제작은 재료를 보존하며 진행 중 상태와 완료 출력은 유지한다.
  - 확정 계약: 공급은 Power에서 소비로 확정하며 조기 완료/실행 실패의 미사용분을 재정산하지 않는다. Power 실패는 공통 Fatal의 RemainingDomains로 이번 틱 Building/Drone을 차단한다. 생성/완공·승인 철거의 기존 참여 시점은 유지한다.
  - 검증: 실제 생성→선택/망/배분→연료/생산, 무전력/부분 공급/복구·완료 출력·실물 철거·최종 입력 손상과 같은 틱 Building/Drone 차단을 확인했다. Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드와 최신 runtime/Editor DLL을 확인했다. 관련 선택 EditMode 157/157, 실패·생략·불확정 0이다. Play Mode·베이킹·Player 빌드·성능은 미수행이다. 연구/충전의 실제 Producer는 10A.3/9.14 후속이다.

## 🛸 [Phase 9] Drone System (대형 도메인 이식)

중간 마일스톤은 **9A 기반(9.1~9.3 및 9.3.1) → 9B 계획·예약·배차(9.4~9.9) → 9C 정상 운반·귀환·충전(9.10~9.14) → 9D 취소·복구·통합(9.15~9.20) → 9E 게임 시작 초기화(9.21~9.22)**이다. 9.9까지 배차 확정, 9.14까지 정상 반복 루프, 9.20까지 실패 복구와 건설 연결, 9.22까지 시작 시설과 초기 지급의 실제 구성 경로를 완료한다.

### 9A: 상태 계약과 정거장 기반

현재 V2의 현장 공급/회수 관리·실물 인계·재배정은 기존 소유자가 담당한다. Task 9.1은 [상태 전이·Owner 계약](../Specifications/DroneLifecycle.md)의 확정 완료이며 나머지 체크는 각 실행 기능의 후속 마일스톤으로 읽는다. [현재 드론 계약](../CodeMemory/Components/DroneLogistics.md)의 적재품 우선·현장 설치 순서·공개 대기 예약·행동 접수 순서·건물 종료 기준 계획과 EndSimulation 공개를 유지한다. 레거시 실물 선점/영속 목적지 예약·우선순위·즉시 이동 API를 자동 복원하지 않는다.

- [x] **Task 9.1: 상태 전이표 및 Lifecycle Owner 계약 확정**
  - 완료(2026-10-15): **상태 전이표·Owner 계약 확정** — [드론 Lifecycle 명세](../Specifications/DroneLifecycle.md)에 기존 작업/배정과 후속 수행자 상태를 구분하고 정상·중단·귀환·충전·수납, 이벤트·예약/화물 처리·Writer·공개 경계와 검증 기준을 정리했다. 실제 수행부를 추가한 완료가 아니다.
  - 확정 **1A·2A·3A·4A·5A·6A**: 완충·무배정·무동작·무적재·보관 공간 충족 시 수납, 충전 경유를 포함한 실행 가능 경로의 완충 전 배차, 현재 위치 연속 배차 우선, 같은 네트워크→다른 정거장→활성 대기, 배터리 0의 비상 속도 귀환/화물 보존, 실제 작업 중단 시 이전 예약 해제와 Cancelled/Retargeting 전환을 적용한다. 경로 평가 대기·계획된 충전 경유는 중단으로 취급하지 않는다.
  - 기존 계약 유지: 상위 작업 Open/Closed, 배정 상태·Revision, 실물 원본, 적재품 우선, 공통 적재량·예약·행동 접수 순서와 EndSimulation 공개를 재사용한다. 설명용 `Pending → Reserved → Assigned…`를 하나의 상위 작업 enum으로 합치지 않는다.
  - 선행 조건 대조: 현재 작업·배정·실물 인계·예약 정산·복구와 Item·Construction·Power 계약을 소스로 확인했다. 기존 Lifecycle/Publish의 역할을 보존하고 수행자 Lifecycle·배터리·관측의 후속 단독 Writer 책임을 정의했다.
  - 연결/후속: 정거장/생성/명시적 전환/슬롯 공유/적재량 초기화는 이후 9.2/9.3.1/9.3에서 구현했다. 실제 이동/거리 소비는 9.10, 정상 귀환/정거장 전환은 9.13에서 연결했다. 실제 충전은 9.14, 현재 지원 유형의 중단/복구/통합 검증은 완료된 9.15~9.20을 따른다. 추가 작업 유형은 해당 Producer 후속이다. 충전 수치/분담 등 해당 Task의 미결정 사항과 완료된 설정을 구분한다.
  - 검증: 현재 타입·상태 쓰기·예약/인계 API·기존 테스트 정의와 전이표를 정적으로 대조했다. 허용/금지 전이와 부분 성공·중복/지연 이벤트·무전력/배터리 0·수납 자격의 기대 결과를 작성했다. 코드/에셋 변경과 새 Unity 컴파일·테스트·Play Mode·성능 검증은 없으며 후속 상태표를 실행 성공으로 표시하지 않는다.
  - 완료 기준 충족: 작업 종료·예약 정산·연결 해제·화물 보존·후속 Entity 삭제와 드론 자체 전환의 책임/순서가 명확하다. 다른 Phase 9 Task의 완료 여부는 변경하지 않는다.

- [x] **Task 9.2: 정거장 등록·범위·네트워크 구현**
  - 현재 진행(2026-10-22): **구현·검수·관련 자동 검증 완료** — 공통 생성이 주 시설·정거장 역할과 결정/공개 연결을 부착한다. [정거장 명세](../Specifications/DroneStationNetwork.md)에 단일 Range·정사각형 활동 영역·망 등록/병합/분리/해제·조회 수명과 공개 경계를 정리했다.
  - 확정 1A·2A·3A·4A·5A: BuildingConfig의 종류·티어별 단일 `droneStationRangeInChunks`, 무전력 참가, 한 셀 이상 공유 시 연결, PlacementStamp 대표 Entity 식별, EndBuilding 이후 이번 틱 연결 판단/EndSimulation 공개를 적용한다. 별도 영속 망 ID와 전력망 연결 규칙은 공유하지 않는다.
  - 활동 영역: 회전 footprint의 긴 변 기준 정사각형을 만들고 단일 Range×ChunkSize로 확장한다. 홀수 여백의 남는 1셀은 양의 축에 둔다. 음수 Range는 0이며 포함 경계와 long 합산을 사용한다. 기존 footprint는 바꾸지 않는다. 이전 직사각형 footprint 그대로의 확장 규칙은 이번 확정으로 대체했다.
  - 소유자: DroneStationNetworkDecisionSystem은 같은 틱 연결안, DroneStationNetworkApplySystem은 EndSimulation 공개, DroneStationSpatialSyncSystem은 최종 연결/건물 원본 기반 범위 인덱스와 Fence 수명을 소유한다. 망의 활동 영역은 소속 영역의 합집합이며 외곽 사각형의 빈 공간은 제외한다.
  - 선행 조건 충족: Task 9.1 계약과 공통 건물 생성/공간·설정·전력 구성을 재사용했다. 전력 공급/충전/수용량은 별도 조건이며 정거장 참가에 섞지 않는다.
  - 후속 연결: 드론 생성/Identity 전환/수용량은 Task 9.3.1/9.3에서 연결했다. 작업 망 필터는 9.5, 실제 귀환/정거장 전환은 9.13에서 연결했다. 실제 충전은 9.14, 정거장 철거 재배치는 완료된 Task 9.19를 따른다.
  - 검증: DroneStationNetworkTests 14/14를 포함한 관련 선택 EditMode 99/99(실패·생략·불확정 0), Unity 컴파일 오류 없음·Editor ready/비컴파일/비리로드·관련 DLL 최신성을 확인했다. DroneStationNetworkTests에 EndBuilding 새 연결·공개 지연·무전력·정거장 제거/비활성/철거 승인·회전 정사각형·경계·합집합·종류/티어·음수/큰 정수·맵 용량/비우기와 설정 미게시 검증을 추가했다. 기존 건설 통합 fixture의 옛 그룹/준비·공급 누락(P2)을 보완하고 실패 3건의 재실행 5/5를 확인했다. 격리 공급을 실제 Power 통합 근거로 확대하지 않는다.
  - 완료 기준 충족: 네트워크와 범위 인덱스의 일치·등록/병합/분리/해제를 확인했고 다른 도메인 상태를 소유하지 않는다. 7역할 독립 검수와 P2 보완 경계 재검수를 마쳤다. 전체 EditMode·Play Mode·베이킹·Player 빌드·성능은 미수행이다.

- [x] **Task 9.3.1: 드론 Authoring·프리팹 DB 및 활성 엔티티 생성 연결**
  - 현재 진행(2026-10-22): **구현/관련 검증/독립 검수 완료** — DronePrefabDatabaseAuthoring과 V2 SubScene 참조, 4종 DB 준비 검증, DroneSpawnUtility의 EndSimulation 생성/기존 루트 초기 구성을 연결했다. [생성 명세](../Specifications/DroneCreation.md)를 따른다.
  - 원형/초기 상태: 원형에는 런타임 역할을 베이킹하지 않는다. 생성은 입력 위치·Revision 1/CanAcceptTask=false·빈 배정/화물과 최초 완충 배터리를 기록한다. 최대 배터리는 호출자의 필수 입력이며 기존 개체 값은 역할 초기화로 충전하지 않는다. 회전·scale·PostTransformMatrix를 보존한다.
  - 유지할 경계: API는 Ready 이후 사용하고 공개는 호출자의 EndSimulation ECB다. 같은 Entity에 미재생 초기화를 중복 기록하지 않는 것은 호출자의 중재 계약이다. 명시적 출고/정박/수납의 역할/Owner/버퍼/표시 전환과 수용량/공통 적재량/최대 배터리 설정은 Task 9.3에서 연결했다. 실제 배차 자격/이동/귀환/충전과 게임 시작 지급은 해당 후속 Task가 생성 API를 재사용한다.
  - 검증: Unity 컴파일 오류 없음, 관련 선택 EditMode 56/56(실패·생략·불확정 0). 실제 저장된 V2 SubScene Baker의 드론 DB1·Ready1/Fatal0, 렌더 원형과 생성 드론의 scale/위치/배터리100/배차 불가 상태를 격리 World에서 확인했다. 제품 설정 최대치 로더·실제 비행/화면 표시·Play Mode·Player 빌드·성능은 검증하지 않았다.
  - 완료 근거: 유효 원형 생성과 준비 실패/중복 초기화의 원본 보존을 확인했다. 초기화/생성 반영/컴포넌트/guard/경계 독립 검수 5개 역할에서 확인한 범위의 지적 없음.

- [x] **Task 9.3: 드론 Identity 전환 및 정거장 수용량 구현**
  - 현재 진행(2026-10-22): **구현/검증/독립 검수 완료** — 같은 Entity의 아이템/수행자 역할 전환과 요청 기반 Activate/Dock/Store, 정박 양방향 관계, 전용/일반 슬롯과 벨트 정책을 연결했다. [Identity/보관 명세](../Specifications/DroneIdentityAndStationStorage.md)를 따른다.
  - 초기화: [6A 초기화](../Specifications/DroneCapacityInitializationPlan.md)가 carryingCapacity=3과 maximumBattery=100을 한 번 게시한다. 유효한 기존 singleton은 보존하고 실패/중복/무효는 원본 보존/공통 Fatal/미게시/자동 재시도 없음이다.
  - 확정 정책 구현: BuildingConfig 종류/티어별 전용 5칸과 일반 20/50칸을 분리한다. 드론 아이템은 MaxStack 50, 활성 정박은 한 슬롯 전체를 점유하고 초과 귀환 보관은 일반 구간을 공유한다. 일반 벨트 입출고/FIFO를 유지하며 드론 벨트 입고는 전용 여유만 허용하고 드론 출고는 금지한다. 새 개체는 최초 완충, 기존 배터리는 전환으로 충전하지 않는다.
  - 경계: 병렬 Burst Decision Job은 자격, 단일 Burst Reservation Job은 작업 예약 선택 뒤 Sequence 순서/슬롯 중재, 단일 Burst Apply 데이터 Job은 작업 Publish 기록 뒤 현재 원본을 확인하고 역할/Owner/버퍼/비관리형 표시/결과를 ECB에 기록한다. 데이터 Job 완료 뒤 메인 스레드에서 관리형 RenderMeshArray만 별도 ECB에 기록하며 기존 EndSimulation에 함께 공개한다. 단순 입고는 자동 활성화하지 않는다. 수납은 완충/무배정/Idle/빈 화물/공간을 모두 요구한다.
  - 선행 조건: Task 9.1~9.2·9.3.1 및 Item 소유권·건물 생성 계약.
  - 구현 범위·상태 소유자: 기존 규칙에 필요한 드론 아이템과 활성 드론의 전환, 정거장 보관 상태·수용량 계산을 담당 경계에서 구현한다.
  - 후속 연결: 실제 귀환 선택/도착의 정거장 전환과 수요 기반 출고는 Task 9.13에서 연결했다. 실제 충전은 완료된 Task 9.14를 따른다. 정거장 철거의 준비/전원 실제 정박 공간 확보/재배치는 완료된 Task 9.19를 따르며 기존 충전/작업을 보존한다.
  - 검증: 초기 구현의 Unity 컴파일/선택 EditMode 340/340과 독립 6개 역할/영향 재검수는 별도 기록이다. 후속 Job 분리는 Unity 컴파일 오류 없음, Burst 활성/동기 컴파일의 관련 선택 EditMode 119/119(실패/생략/불확정 0), 실제 저장 SubScene의 제품 설정/공통 생성/같은 Entity 왕복/비관리형 렌더 데이터 probe를 확인했다. 격리 Baker에 없는 RenderMeshArray 분기는 명시적 shared component를 사용하는 EditMode로 확인했다. Job 변경의 독립 5개 역할 검수는 지적 없이 완료했다. 게시 중 예외 회수는 정적 확인이며 Play Mode/실제 비행/충전/Player/성능은 미수행이다. 완료 체크와 Task 집계는 유지한다.
  - 완료 기준: 중복 Identity·고아 소유권 없이 전환되고 실제 보관 상태와 수용량이 일치한다.

### 9B: 작업 계획·예약·배차

- [x] **Task 9.4: 작업 생성/취소 요청 경로 구현**
  - 현재 진행(2026-10-24): **구현/관련 검증 완료** — [작업 요청 명세](../Specifications/DroneTaskRequests.md)에 따라 기존 Task Decision/Execution/Lifecycle에 접수/검증/결과를 연결했다. 자동 생성과 외부 요청은 같은 생성 helper/CreationSequence와 중복 기록을 사용한다.
  - 확정 범위: 공사 자재 공급과 현장 방해물/드론 방출품 회수의 Create/Cancel이다. 종류/대상/품목 변경은 취소 후 재생성한다. 일반 반입/반출/드론 철거/일반 범위 회수 지원은 해당 후속 Task에 남기고 미지원 요청은 명시적으로 거부한다. 수동 우선순위/일시 중단/재개는 제외한다.
  - 취소 정책: 공급은 현장/품목, 회수는 아이템 Entity 단위의 자동 재생성을 막고 유효한 명시적 생성으로 차단을 해제한다. 현장 자체/요구량/실물은 보존한다. 당시 유휴 취소의 Busy 제한은 Task 9.15에서 진행 중 취소/예약 반환으로 확장했다. 거부 요청은 차단 상태를 바꾸지 않는다.
  - 순서/공개: 접수 순서로 처리하고 중복 생성은 같은 Task 결과다. Decision은 이번 틱 제어 의도, Execution은 생성/기존 결과 기록, Lifecycle은 취소 정산과 영속 차단을 소유한다. 진행 중 취소는 완료된 Task 9.15 계약을 따른다. 요청 소비/결과/차단과 새 Task 공개는 EndSimulation이며 deferred Task 결과는 생성과 같은 ECB로 remap한다.
  - 선행 조건: 완료된 Task 9.1/9.2/9.3.1/9.3과 현재 작업/예약/행동 수명 계약.
  - 후속 연결: 추가 유형의 대상 계획은 9.5, 활성 작업 취소와 기존 수행 실패의 정산은 9.15에서 연결했다. 일반 회수 범위/직접 철거는 9.18/9.17에 남긴다. Task 9.4 당시 완료 범위와 후속 완료를 구분한다.
  - 검증: Unity 컴파일 오류 없음 및 관련 선택 EditMode 155/155(실패/생략/불확정 0). 요청 18, 배정 39, 재목표 17, 인계 33, 통합 6, 정거장 Lifecycle 18, 설정 24다. 접수/중복/재생성 차단/늦은 Busy/EndSimulation 경계와 기존 정산을 확인했다. 독립 5개 역할 검수의 P3 2건을 정리하고 컴포넌트/guard/경계 재검수와 관련 155/155 재실행을 완료했다. Play Mode/Player/성능은 미수행이다.
  - 완료 기준: 지원 범위의 명령이 유효 작업 또는 명시적 거부 결과로 한 번 소비되고, 미지원 수행부를 완료로 표시하지 않는다. 진행 중 취소의 현재 성공 기준은 Task 9.15를 따른다.

- [x] **Task 9.5: 공급원/목적지 탐색 및 작업 계획 구현**
  - 현재 진행(2026-10-27): **구현/관련 자동 검증/독립 검수 완료** — [작업 계획 명세](../Specifications/DroneTaskPlanning.md)에 따라 이번 틱 정거장 Decision 대표/범위로 현재 위치 네트워크와 부분 footprint 겹침을 판정한다. 신규 공급/회수와 적재품 재배정에 연결했다.
  - 확정 범위: 일반 StorageImport/StorageExport 요청과 양수 일회성 요구/계획을 추가한다. Storage/MainFacility/DroneStation의 보관품/공간만 지원하며 목표량 중재/정산/자동 선택은 완료된 9.6~9.8에 연결했고 실제 배차/운반/성공량 자동 누적은 9.9~9.12에 남긴다. 생산기 입력/생산품/연료/연구 공급은 포함하지 않는다.
  - 수량/중복: 계획량은 목표량/공통 적재량/현재 재고/도착 공간의 최솟값이다. 부족분은 대기하며 목표량을 줄이지 않는다. (종류, 대상 Entity, 품목) 중복은 기존 작업을 반환하고 수량을 합산하지 않는다. 변경은 취소 정산 후 새 요청이다.
  - 네트워크: 드론 현재 셀과 같은 망의 출발/도착만 허용한다. 건물/현장은 회전 footprint 한 셀 이상 겹침, 월드 아이템은 해당 셀이다. 큰 건물이 여러 망에 걸쳐도 망을 연결하지 않는다. 범위 밖 작업은 대기하고 망 변화만으로 진행 중 배정을 취소하지 않는다.
  - 경로 담당 조정: 실제 경로 평가 Producer와 이동/배터리/충전 경유는 6A에 따라 9.10으로 명확히 이관한다. 여기서는 기존 ViaSource/Direct 요청/평가 대기/거리 동률 PlacementStamp를 재사용하며 미평가를 성공으로 만들지 않는다.
  - 선행 조건: 완료된 Task 9.2/9.4와 저장/공사 수령 계약.
  - 소유자/경계: Task Decision은 순수 후보/별도 일반 운반 계획만 작성한다. NetworkDecision의 ActivityBounds는 기존 정거장 Job이 대표와 함께 매 틱 작성한다. 최초 요구/작업/요청 결과는 기존 Execution/Lifecycle과 EndSimulation에 공개한다. 계획은 다음 Decision에서 Clear하며 실물/용량/예약을 선점하지 않는다.
  - 후속 연결: 9.6~9.8에서 일반 운반 목표량/종료/통합 선택을 완료했고 9.9에서 일반 운반 배정 공개를 완료했다. 9.11~9.12가 실제 수집/납품과 성공량/잔량을 연결한다. 9.15는 활성 취소/실제 중단 정산을 맡는다. 기존 공급/회수 자동 순서는 유지한다.
  - 검증: 새로운 요청/중복/계획 전용 경계/공간 변화/부분 회전 footprint/현재 위치와 망 내부 빈 공간/이번 틱 연결 결과를 관련 EditMode로 검사한다. 경로 결과는 fixture 입력이며 실제 비행/충전 증거가 아니다. Unity 컴파일 오류 없음과 최신 어셈블리, 관련 선택 EditMode 135/135(실패/생략/불확정 0)을 확인했다. 독립 6역할 검수의 P2 1건/P3 1건을 수정하고 영향 범위 Decision/guard/경계 재검수에서 해소를 확인했다.
  - 완료 기준: 지원 범위의 유효 계획을 게시하고 계획만으로 실물/예약을 변경하지 않는다. 일반 운반 실물 처리와 실제 경로 Producer의 미구현은 후속 범위로 구분한다.

- [x] **Task 9.6: 현재 예약 경계 검토 및 추가 운송 계약 연결**
  - 현재 진행(2026-10-28): **구현/관련 선택 검증 완료** — [일반 운반 확보/정산 명세](../Specifications/DroneTransportReservations.md)의 확정 1A/2A/3A/4A에 따라 작업 내 수량 중재와 후속 정산 API를 연결했다. 기존 현장 공급 예약/공급 및 회수 Publish를 유지한다.
  - 확정 범위: 최초 목표량/실제 보관 완료량/미공개 및 진행 중 확보량을 구분한다. 여러 드론의 계획을 목표 잔량 안에서 나누어 승인하며 반입/반출의 실적을 공유하지 않는다. 공급원 재고/목적지 공간의 영속 예약은 추가하지 않는다.
  - 선행 조건: 완료된 Task 9.5 및 기존 목적지 수령/용량 계약.
  - 구현 범위/상태 소유자: 기존 Execution이 Progress를 root와 같은 EndSimulation에 생성한다. DroneTaskReservationSystem은 단일 Burst Job으로 미인계 승인 반환/작업 내 목표량 확보를 처리한다. 별도 Pending 기록을 Decision이 지우지 않으며 반환 예정량을 계획에 반영한다. 공통 utility가 인계/부분 반환/실제 보관 성공분 정산 계약을 제공한다.
  - 후속 연결: 완료된 9.7은 종료/무효화 정산, 9.8은 작업 간 자동 선택과 미선택 승인 비점유를 담당한다. 완료된 9.9는 배정/확보 기록 인계와 EndSimulation 공개를 담당한다. 9.11~9.12는 실제 수집/납품 신호와 성공량을 연결한다. 진행 중 취소/중단은 9.15다. 9.6의 당시 검증을 실제 배차/납품의 완료로 해석하지 않는다.
  - 검증: 기존 계획 fixture의 다중 수행자 3+2 확보/반복 반환/인계/부분 수집 반환/부분 보관 실적 귀속을 확장했다. 실물 보관은 기존 ItemOwnership API를 사용하며 실제 배차/납품 소유자는 대역으로 호출한다. C# 컴파일과 최신 어셈블리, 관련 선택 EditMode 142/142(실패/생략/불확정 0)을 확인했다. 독립 5역할 검수에서 실행 결함 지적은 없었고 코드 주석/시스템 지도/잔량 설명 P3 세 원인을 정리했다. 기존 정거장 OnCreate의 Burst BC1028을 검증 중 확인해 같은 RO/RW 구성의 QueryBuilder로 초기 쿼리만 수정했다. Player/Burst AOT 전체 성공으로 확대하지 않는다.
  - 완료 기준: 작업별 완료량+확보량이 목표량을 넘지 않고 미인계/실패/미수집분을 반환한다. 계획/승인만으로 배정/실물/완료량을 만들지 않는다.

- [x] **Task 9.7: 예약 완료/해제/무효화 구현**
  - 현재 진행(2026-10-28): **구현/관련 검증 완료** — 확정 1A/2A에 따라 일반 운반 목표 달성을 다음 Decision 의도로 전달하고 기존 Lifecycle이 최신 값으로 종료/삭제를 적용한다. [확보/정산 명세](../Specifications/DroneTransportReservations.md#종료와-무효화)를 따른다.
  - 확정 범위: 완료량==목표량/확보량0의 종료, 무효/고아 인계분 반환, 미인계 승인과 인계분을 구분한 유휴 취소 Busy, 미소비 행동 참조/미정산 확보량의 삭제 보류다. 정상 대기/계획된 충전 경유는 확보량을 유지한다.
  - 선행 조건: 완료된 Task 9.6 및 Task 9.1의 전이 계약.
  - 구현 범위/상태 소유자: Decision이 CompleteTransportTask/기존 InvalidateAssignment 의도를 작성한다. 단일 Burst Reservation Job은 반환할 확보량만 정산하고 원본 배정/화물을 변경하지 않는다. Lifecycle은 최신 상태/배정 revision을 확인해 Closed/Cancelled/Retargeting과 참조 정리/EndSimulation 삭제를 적용한다. 기존 현장 예약과 실제 성공량 정산 소유자는 유지한다.
  - 후속 연결: 일반 운반 배정/확보 기록 부착은 9.9에서 완료했고 수집/납품 Producer와 성공량 Writer는 9.11~9.12, 진행 중 취소는 9.15에서 연결했고 현재 이동 실패 결과를 재사용한다. 실제 자동 안전 방출/표시 기반 회수는 9.16에서 연결했다. 추가 직접 작업은 해당 Producer 후속이다. 새 재고/목적지 공간 영속 예약은 추가하지 않는다. 작업 간 자동 선택은 완료된 9.8이 담당한다.
  - 검증: 기존 계획 fixture에 다음 Decision 종료/미소비 결과 삭제 보류/인계분 무효화/대기 유지/고아 반환/대상 소멸과 화물 보존을 추가했다. 후속 배차/납품은 대역으로 호출하며 자동 비행/실제 도착 증거가 아니다. C# 컴파일 오류 없음/최신 어셈블리/Editor ready와 관련 선택 EditMode 147/147(실패/생략/불확정 0)을 확인했다. Decision/Reservation/StateApply/컴포넌트/guard/경계 6역할 독립 검수에서 지적은 없었다. 초기 검증 뒤 커밋 전 검수의 P2/P3를 보완했다. 재배정 다음 틱의 상태/revision 유지 검사를 기존 대상 소멸 테스트에 추가해 수정 전 실패를 재현하고 수정 후 선택 2/2를 확인했다. 정산된 기록은 재배정과 같은 EndSimulation에 분리하고 동일 호출의 Task 검증을 재사용한다. 수정 후 최신 관련 선택 147/147과 C# 컴파일/어셈블리 최신성을 확인하고 StateApply/guard/컴포넌트/경계 집중 재검수와 추가 가독성/주석 검수에서 해소를 확인했다. 상세 실행은 보완 명세에 기록한다. Pipeline HTTP 연결 로그는 게임/테스트 결과와 구분한다.
  - 완료 기준: 확보 효과를 한 번만 반환하고 완료량/화물을 보존하며 미정산 참조를 먼저 삭제하지 않는다. 부분 완료/정상 대기를 종료나 실제 작업 중단으로 오인하지 않는다.

- [x] **Task 9.8: 작업 후보 구성 및 자동 선택 순서 적용**
  - 현재 진행(2026-10-28): **구현/관련 자동 검증 완료** — [통합 Reservation](../../Assets/Scripts/Systems/Drones/Reservation/DroneTaskReservationSystem.cs)이 기존 공급/회수와 9.5의 일반 운반 계획을 함께 선택한다. 현장 예약과 일반 운반 확보를 같은 시스템이 소유하며 별도 영속 선택 자료는 추가하지 않는다.
  - 확정 1A: 적재품 재배정을 최초 OriginalTaskCreationSequence 순서로 신규 수집보다 먼저 선택한다. 신규 공급 선두는 PlacementStamp→CreationSequence, 회수/반입/반출 선두는 CreationSequence이며 두 선두를 CreationSequence로 비교한다. 실행 불가능한 후보나 남은 목표량 0인 후보는 건너뛴다. 수동 우선순위/유형별 고정 등급/일시 중단/재개는 추가하지 않는다.
  - 수량/수명: 수행자당 하나를 선택한다. 일반 운반의 반환 예정량/로컬 잔량으로 선택하고 선택분만 단일 Burst Job에 전달한다. Job은 무효/고아/이전 미인계 확보량을 반환한 뒤 새 선택분만 승인한다. 미선택 대안은 새 확보량을 만들지 않아 다른 드론의 같은 틱 선택을 막지 않는다. 공급원 재고/목적지 공간의 영속 예약은 없다.
  - 선행 조건: 완료된 Task 9.5~9.7을 재사용한다.
  - 입력/후속 경계: 이번 틱 네트워크/부분 footprint와 기존 CanAcceptTask/평가 완료 경로를 소비하며 입력이 없으면 대기한다. 수행자 claim/일반 운반 배정 공개는 완료된 9.9가 담당하며 실제 경로 평가/배터리/지속 관측 Producer는 확정된 9.10 담당이다. 후속 Producer를 이 Task의 누락으로 다시 열지 않는다.
  - 검증: 기존 혼합 선택 사례를 회수/반입/반출과 미도달 후보로 확장하고 미선택 대안의 잔량 보존/동일 틱 다른 드론 선택/목표량 소진 후 다른 작업 선택/취소 후 후보 갱신을 검사한다. 관련 선택 EditMode 151/151(실패/생략/불확정 0)과 C# 컴파일/최신 runtime 및 Editor 어셈블리를 확인했다. Reservation/컴포넌트/guard/경계/가독성/주석 독립 검수에서 확인한 범위의 필수 수정 지적은 없다. 실제 이동/도착/일반 운반 자동 배차의 증거는 아니다.
  - 완료 기준: 별도 준비 API 없이 최신 유효 입력으로 통합 후보를 선택하고 수행자 중복/미선택 목표량 선점을 남기지 않는다.

- [x] **Task 9.9: 배차 확정 및 작업/드론 할당 구현**
  - 현재 진행(2026-10-28): **구현/관련 자동 검증 완료** — 기존 [Assignment Publish](../../Assets/Scripts/Systems/Drones/StateApply/DroneTaskAssignmentPublishSystem.cs)에 일반 반입/반출 승인의 최종 검사/확보 인계/배정 공개를 연결했다. 별도 claim 원본/공급원 재고/목적지 공간 영속 예약은 추가하지 않는다.
  - 확정 1A: 승인 상한/현재 적재량/재고/공간 안의 양수 수량은 감량 배차하고 차액을 즉시 반환한다. 0 또는 대상/수행자/관측/경로 자격 실패이면 전량 반환하고 배정/수행자 연결을 만들지 않는다. 최초 목표량/완료량은 유지한다.
  - 확정 2A: 최종 공개 실패 뒤 같은 틱 재선택/재배분은 하지 않고 다음 Decision에서 다시 선택한다. 앞선 9.8의 Reservation 내 대체 선택은 유지한다.
  - 소유자/경계: 최종 검사 뒤 Take로 승인 원본을 비우고 배정/DroneTransportReservation/수행자 연결을 같은 EndSimulation ECB에 기록한다. PublicationQueued는 ECB 기록 완료이며 반복 공개와 Playback 전 정거장 전환을 막는다. 현장 공급/회수와 적재 재배정의 기존 공개 경계는 유지한다.
  - 선행 조건: 완료된 9.3/9.7/9.8의 전환/정산/통합 선택을 재사용한다. 실제 CanAcceptTask/경로/배터리/관측 Producer는 확정된 9.10, 실제 수집/납품은 9.11~9.12, 진행 중 취소는 9.15 담당이다.
  - 검증: 일반 반입/반출 3+2 배정과 다음 틱 확보량 유지, 공개 전 원본 보존/반복 Publish, 공간 감소 감량/0 및 대상 무효의 전량 반환/다음 틱 재선택, 수납 Busy를 관련 기존 fixture로 검사한다. C# 컴파일 오류 없음/최신 runtime 및 Editor DLL/Editor ready와 관련 선택 EditMode 161/161(실패/생략/불확정 0)을 확인했다. 배정 반영/컴포넌트/guard/경계/가독성/주석 독립 검수에서 코드의 필수 수정 지적은 없었으며 최초 행동의 일반 운반 설명 누락 P3를 보완했다. 경로 결과/늦은 공간 및 대상 변화는 명시적인 입력이며 실제 이동/도착 Producer 검증이 아니다.
  - 완료 기준: 같은 승인을 이중 인계/공개하지 않고 실패/감량 차액을 남기지 않는다. 배정/확보 기록/수행자 연결은 부분 공개되지 않는다.

### 9C: 정상 운반·귀환·충전

- [x] **Task 9.10: 이동/도착 판정 및 배터리 소비 구현**
  - 현재 진행(2026-10-29): **완료** — [이동 명세](../Specifications/DroneMovement.md)에 확정 1A/2A/3A/4A와 원본/Writer/공개 경계를 정리했다. 실제 경로 평가/이동/거리 소비/관측/도착과 최소 비상 귀환을 기존 작업 관리에 연결했다.
  - 확정 정책: XY 직선 자유 비행, 회전 footprint 중심 도착, 비행 중 활동 영역 밖 통과 허용이다. 기존 부분 footprint/후보 망 필터/안전 방출 자격은 유지한다. 속도4/비상0.5/최대100/거리당소비1을 명시적으로 검증/게시한다.
  - 경로/수명: 정거장 경유 거리/구간 에너지를 평가하고 수집 전 충전 필요도 비교한다. 에너지 대기는 안전 방출 근거가 아니다. 이번 경로 판단은 내부 입력으로 읽고 유지되는 공개 결과만 Task Execution이 EndSimulation에 게시한다.
  - 이동/소유자: Observation Preparation은 마지막 확정 위치/배터리/수행자 상태를 다음 Decision 전에 준비한다. Movement Execution은 실제 거리의 위치/격자/렌더/배터리/활동/결과만 쓴다. Movement Apply는 기존 Lifecycle 뒤 같은 배정/revision/action의 도착 상태만 EndSimulation에 기록한다.
  - 실패/귀환: 실제 이동 중단을 기존 무효화/예약/Lifecycle에 연결해 같은 실패를 확인하기 전 지우지 않는다. 배터리0의 최소 비상 귀환/대기와 화물 보존을 제공한다. 양수 배터리의 중단은 정상 귀환을 강제하지 않고 다음 작업/재배정 우선권을 유지한다.
  - 후속: 자동 픽업은 9.11에 연결했고 자동 납품/실제 완료량은 9.12에 연결했다. 정상 귀환/정박/수납과 수요 기반 출고는 9.13에서 연결했다. 실제 전력 충전은 9.14, 현재 네 종류의 사용자 취소/기존 실패 정산은 9.15에서 연결했다. 실제 자동 안전 방출/표시 기반 회수는 완료된 9.16을 따른다. 추가 직접 작업은 해당 Producer 후속이다. 경유 정거장 도착만으로 충전/수납 성공을 만들지 않는다.
  - 검증: 실제 경로 Producer를 사용하는 회전 중심/큰DeltaTime/도착 경계/정지 관측/충전 전 경유와 우회 거리/활동 영역 밖 비행/에너지 대기와 다른 가능 작업/중단 정산과 화물 보존/비상 귀환 및 정거장 없음/안전 방출 셀을 검사했다. C# 컴파일 오류 없음/최신 runtime 및 Editor DLL/Editor ready와 관련 선택 EditMode 215/215(실패/생략/불확정 0)를 확인했다. 충전 경유 표식/슬롯 대기 회귀 2건과 도착 후 배터리0/미확정 도착 구분 2건을 포함한다. 독립 검수 지적 수정/영향 재검수를 수행했고 Native 스케줄링 크래시 1회와 완화 조치/미확정 원인은 이동 명세에 기록했다. Play Mode/Player/성능은 미검증이다.
  - 완료 기준: 이동량/소비/도착 결과가 일치하고 실패를 정상 완료로 처리하지 않는다. 충전 대기나 비상 이동에서 화물을 폐기하지 않는다.

- [x] **Task 9.11: 픽업 및 화물 소유권 이전 구현**
  - 현재 진행(2026-10-29): **완료** — [픽업 계약](../Specifications/DronePickup.md)에 확정 1A/기존 5A/6A와 Producer/Consumer/공개 경계를 정리했다.
  - 확정 정책: 수집 도착이 EndSimulation에 공개된 다음 틱 별도 타이머 없이 한 번 픽업한다. 공사 공급/월드 회수/일반 반입/일반 반출을 지원한다. 신규 수집에 배터리 0을 허용하지 않는다.
  - 구현: Pickup Decision의 Burst Job은 의도만 만들고 기존 Submit이 요청을 접수한다. 자신이 만든 결과만 다음 Decision에 소비하며 외부 요청과 중복/결과 수명을 구분한다. 공통 수집 검사는 공개 도착과 실제 위치/관측/버전을 요구한다.
  - 실물/확보량: 기존 Execution이 실물 ID/수량 상한을 준비하고 Lifecycle이 공통 Ownership API의 실제 성공분만 반영한다. 일반 운반은 TryReduce로 미수집분을 반환하고 최초 목표량/완료량을 바꾸지 않는다. 0개면 취소/연결 해제, 양수면 실제 수량으로 납품 이동한다.
  - 범위 연결: 자동 납품/완료량은 Task 9.12에 연결했다. 현재 일반 운반 납품은 9.12의 실제 보관 성공량 정산과 함께 연결했다. 정상 귀환/충전/사용자 진행 중 취소/추가 복구는 기존 후속 Task다.
  - 선행 조건: 완료된 Task 9.6~9.7/9.9~9.10과 Item 소유권 계약을 재사용한다.
  - 검증: 실제 경로/이동/도착과 자동 신호/실물 인계의 다음 틱 경계, 모든 수집 유형, 부분/0개/배터리0, 도착 뒤 목표 이동, 외부 요청의 중복/결과 소유를 관련 fixture에서 검사한다. C# 컴파일 오류 없음/최신 runtime 및 Editor DLL/Editor ready와 관련 선택 EditMode 173/173(실패/생략/불확정 0)을 확인했다. 실제 두 수행자의 일반 운반 픽업 경합과 실제 벨트 Writer의 목표 이동을 포함한다. 독립 검수의 낡은 문서 설명/테스트 증거 보완을 반영하고 영향 재검수했다. 최종 콘솔 오류0/경고344이며 Play Mode/Player/성능은 미수행이다.
  - 완료 기준: 실제 성공량으로만 화물/확보량이 바뀌며 요청/결과가 중복 인계나 영구 참조를 만들지 않는다.

- [x] **Task 9.12: 전달 및 정상 작업 완료 구현**
  - 현재 진행(2026-10-30): **완료** — [납품 계약](../Specifications/DroneDelivery.md)에 확정 1A/2A와 실제 성공량/수명/공개 경계를 정리했다.
  - 확정 정책: 도착이 EndSimulation에 공개된 다음 틱 타이머 없이 납품한다. 공개 도착/실제 목적지를 만족하면 0 배터리 인계만 허용하고 잔여 화물은 기존 중단 정산/보존/비상 귀환으로 연결한다.
  - 구현: 픽업/납품은 같은 자동 요청 수행부/결과 표식을 사용한다. 정상 납품의 공개 상태/현재 위치/관측/버전을 공통 검사하고, 기존 Transfer Execution의 준비된 실물/공간 안에서 Lifecycle의 실제 성공량만 정산한다.
  - 일반 운반: StoreCargo의 임시 차단을 납품 정산과 함께 해제했다. 실제 보관량만 해당 확보 기록의 Task 완료량에 반영한다. 양수 배터리의 공간 부족은 화물/확보량을 유지하며 대기하고 수령 거부/목적지 소멸/0 배터리의 잔여 화물은 실제 중단으로 정산한다. 최초 목표량과 다른 작업의 완료량은 유지한다.
  - 종료/후속: 목표량 도달/확보량0은 다음 Task Decision이 종료하고 참조 정리 뒤 기존 EndSimulation에 삭제한다. 마지막 납품/바닥 회수의 완공은 다음 건물 틱이다. 정상 귀환/정거장 전환과 수요 기반 출고는 9.13에서 연결했다. 실제 충전은 9.14, 현재 유형의 사용자 취소/실패 정산은 9.15에서 연결했다. 자동 안전 방출/표시 기반 회수는 완료된 9.16을 따른다. 추가 직접 작업은 해당 Producer 후속이다.
  - 선행 조건: 완료된 9.7/9.10/9.11과 기존 공통 Ownership/수량 정산 API를 재사용한다.
  - 검증: 실제 경로/픽업/도착/납품과 부분 대기/재개, 두 수행자의 공간 경합, 0 배터리의 전량/부분/0 수령, 작업별 실적 분리, 목적지 소멸/재배정과 수령 거부, 직접 요청의 실제 도착 자격을 검사한다. C# 컴파일 오류 없음/최신 runtime 및 Editor DLL/Editor ready와 관련 선택 EditMode 184/184(실패/생략/불확정0)를 확인했다. 독립 검수의 문서/색인/공통 계산 보완과 국소 영향 재검수를 완료했다. 콘솔 오류0/경고368이며 Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 완료 기준: 수령 성공한 수량만 완료되고 화물/진행 중 확보량/완료량이 일치한다. 요청/결과 중복과 기존 공개 경계를 유지한다.

- [x] **Task 9.13: 귀환 목적지 선택 및 정거장 보관 구현**
  - 현재 진행(2026-10-30): **구현/검증 완료** — [귀환/출고 계약](../Specifications/DroneReturnAndDispatch.md)의 확정 1A/2A를 적용한다. 기존 최소 비상 귀환/이동/도착과 Activate/Dock/Store API를 재사용하며 기존 StoreCargo는 운반 화물 보관으로 구분한다.
  - 확정 1A: 정상 귀환 중에도 현재 위치에서 실행 가능한 다음 작업이 선택되면 귀환을 중단하고 재배차한다. 적재품이 있으면 기존 적재품 재배정을 우선하며 배터리 0의 비상 귀환과 기존 배정의 계획된 충전 경유를 신규 작업으로 바꾸지 않는다.
  - 확정 2A: 남은 실행 가능 작업 수요에 따른 보관 드론의 자동 Activate를 포함한다. 단순 입고는 활성화 근거가 아니며 같은 Entity/EndSimulation 공개 뒤 다음 틱의 기존 배차 절차를 사용한다.
  - 기존 귀환 규칙: 같은 네트워크의 수용 가능한 가까운 정거장→다른 정거장→활성 대기를 적용한다. 실제 경로 거리와 PlacementStamp 동률 비교, 만석/소멸/도달 불가 재선택과 화물 보존을 유지한다.
  - 선행 조건: 완료된 Task 9.1/9.2/9.3/9.9/9.10의 계약/정거장/역할/배정/이동과 9.11/9.12의 실제 픽업/납품 완료를 재사용한다.
  - 소유자/공개: 귀환/자동 요청 판단은 Decision, 작업 및 정거장 경합은 기존 Reservation, 위치/거리 소비는 Movement Execution, 정박/수납/출고와 Identity/Owner/양방향 보관 관계는 기존 Station Lifecycle이 소유한다. 역할과 요청 결과는 EndSimulation에 공개한다.
  - 수납 자격: 완충/활성 배정 없음/진행 행동 없음/빈 화물/공간 조건을 모두 요구한다. 실제 도착/정박/충전 성공/수납을 구분하며 미완충 드론을 임의 충전하거나 숨기지 않는다.
  - 후속 연결: 실제 Power 기반 충전과 배터리 증가량 정산은 Task 9.14에 연결했고 정거장 철거의 전체 재배치는 완료된 Task 9.19에 연결했다.
  - 초기 구현 검증: 정상 귀환 중 재배차, 정거장 만석/소멸/대체 후보/후보 없음, 자동 정박/수납과 공간 경합, 수요 없는 보관과 수요 기반 출고의 공개/중복 방지를 검사한다. C# 컴파일 completed/failed false/errors 없음/compilationFailed false, 최신 runtime/Editor DLL과 Editor ready/Play stopped를 확인했다. 관련 선택 EditMode 9개 fixture 197/197(실패/생략/불확정 0)이 통과했다. 현재 Unity 콘솔 오류 0/경고 502이며 Pipeline의 과거 오류 누적과 구분한다. Play Mode/Player/성능/실제 전력 충전은 미수행이다.
  - 독립 검수: 자동 출고 직후 재수납 방지와 fixture MaxStack 50/명명/guard/주석 보완을 반영하고 국소 재검수를 완료했다. 정박 수행자 이동 우려는 두 이동 Job의 WithNone<DroneDocked> 제외 조건을 근거로 경계/Apply/guard 검수에서 기각했다.
  - 후속 검수 보완(2026-10-30): 정박 중 목적지 무효화로 보존된 Retargeting 배정은 반복 무효화 의도에도 실행 가능한 재개 경로를 판단하도록 수정했다. 철거 대기/비활성 목적지의 회귀 2개를 추가해 정박 해제/재배정/다음 틱 revision/화물 소유권/실제 납품을 확인했다. 수정 전 2/2 실패를 재현한 뒤 보완 버전의 컴파일 오류 없음/최신 runtime 및 Editor DLL/Editor ready와 관련 선택 EditMode 199/199(귀환 15개 포함, 실패/생략/불확정 0)을 확인했다. 콘솔 오류 0/경고 518이며 Play Mode/Player/성능/실제 충전은 미수행이다.
  - 완료 기준: 중복 보관/용량 초과/초과 출고 없이 재배차/귀환/대기/전환이 확정 규칙과 일치한다.

- [x] **Task 9.14: 전력 기반 충전 및 재배차 상태 구현**
  - 현재 진행(2026-10-30): **구현/검증 완료** — [충전 계약](../Specifications/DroneCharging.md)의 확정 1A/2A/3A를 적용했다. 기존 Power/이동/정거장/재배차/수납 경계를 재사용한다.
  - 설정: DroneChargingConfig가 초당 배터리 10 증가/드론당 최대 전력 5를 게시한다. 명시적 finite 양수/중복 검증, 기존 유효 상태 보존, 공통 Fatal/부분 게시 금지를 적용한다.
  - 준비/수요: 전용/일반 슬롯의 유효한 활성 정박 드론 모두를 대상으로 부족분과 dt 상한 안에서 준비하며 기존 BuildingPowerDemandPreparationSystem만 합산 수요/enable을 작성한다. 새 정박은 다음 Preparation부터 참여한다.
  - 전력/실행: 기존 Power가 배정 에너지를 확정 소비한다. Charging Execution이 Movement 뒤 정박 배터리/활동을 갱신하며 동일 공급 비율/AllocatedEnergy/부족분/최대 배터리 한도를 지킨다. 미사용 배정 환급/재배분은 없다.
  - 재배차/수납: 이번 틱 충전은 다음 틱 Decision부터 반영한다. 완충 전 실행 가능한 배차와 기존 경유 재개를 허용하고, 완충/무배정/무동작/빈 화물/공간의 엄격한 수납 자격은 유지한다. 명시 Dock의 정박 관계도 충전 중 재출고 자격으로 인정한다.
  - 초기 구현 검증: C# 컴파일 completed/failed false/errors 없음/compilationFailed false, 최신 runtime/Editor DLL/Editor ready/Play stopped와 관련 선택 EditMode 8개 fixture 177/177(실패/생략/불확정 0)을 확인했다. 명시 Dock 재출고 회귀 2개는 수정 전 실패/수정 후 통과했다. 콘솔에는 의도된 설정/실패 경로의 기대 오류 로그를 포함해 오류 70/경고 818 기록이 남으며 현재 컴파일 실패는 없다. Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 독립 검수: 설정 게시/충전 준비/에너지 실행/공개 경계와 가독성/주석 계약을 검수하고, 명시 Dock 자격과 반올림/Writer 설명 보완을 반영했다.
  - 수치 경계 보완(2026-10-30): 지속 부분 공급의 완충 정체를 막도록 이미 충전된 표현 단위 미만 잔량을 기존 DroneBatteryState.FractionalCharge로 보존한다. 환급/재배분/epsilon 완충은 없으며 현재 배정과 기존 잔량으로 확보한 가용값만 게시한다. 실제 지속 제작 부하/실용 저속 회귀 2개는 수정 전 실패/수정 후 통과했고, 잔량 수명/입력 검증과 에너지 한도를 포함한 관련 선택 EditMode 183/183 및 컴파일 오류 없음/최신 어셈블리를 확인했다. 현재 콘솔 오류 기록 70/경고 1121은 기대 실패 로그 등을 포함하며 Play Mode/Player/성능은 미수행이다. 극단 설정과 외부 기존 잔량의 무제한 double 정밀도는 보장하지 않는다.
  - 후속 연결: 제품 충전 표시는 Task 10B.4, 자동 방출 행동 Producer는 완료된 Task 9.16을 따르며, 정거장 철거 재배치는 완료된 Task 9.19에 연결했다.
  - 완료 기준: 실제 운반/귀환/충전/완충 전 재배차/재충전/수납 흐름에서 배터리/전력/소유권 한도를 유지한다.

- [x] **Task 9.15: 취소·실패 전이 및 할당·예약 정리 구현**
  - 현재 진행(2026-10-30): **현재 지원 유형 구현 완료** — [취소/실패 계약](../Specifications/DroneTaskCancellation.md)의 1A/2A/3A를 기존 요청/Decision/Reservation/Lifecycle에 연결했다. Open root와 비종료 배정이 남은 Closed 회수 root를 취소한다. 이미 종료한 작업/일반 운반 완료 목표의 늦은 취소는 거부한다.
  - 범위/우선순위: ConstructionSupply/WorldItemRecovery/StorageImport/StorageExport를 지원한다. 승인된 CancelAssignment는 같은 틱의 새 배정/이동/자동 및 이미 접수된 외부 인계보다 우선한다. 이미 확정한 실물/완료량/소비 배터리는 되돌리지 않는다. 추가 작업 유형은 각 실제 Producer 구현 시 연결한다.
  - 소유자/공개: Reservation이 현장 예약/일반 운반 확보량을 반환하고 Lifecycle이 revision을 확인해 빈 수행자는 Cancelled/연결 해제, 적재품은 기존 배정/실물을 보존한 Retargeting으로 전환한다. 일반 종료 Closed와 명시 취소 Cancelled를 구분해 같은 root의 지연 재취소를 거부한다. 결과/요청 소비/자동 생성 차단과 마지막 참조 정리 뒤 root 삭제는 EndSimulation에 공개한다. Cancelled는 화물 복구 완료를 뜻하지 않는다.
  - 화물/실패: 유효한 원래 일반 보관처를 복구 대상으로 다시 선택할 수 있으나 취소된 목표 완료량에는 귀속하지 않는다. 기존 InvalidGoal/EnergyUnavailable 및 인계 실패/부분 성공의 정산을 재사용한다. 단순 경로 평가/계획된 충전/기존 공간 대기는 무효화하지 않는다. 새 타임아웃/범용 실패 신고 API/진단용 원본 상태는 추가하지 않는다.
  - 선행 조건: Task 9.1/9.7 및 완료된 Task 9.9~9.14의 경로/이동/인계/귀환/충전 결과를 재사용한다.
  - 후속 연결: 실제 자동 안전 방출/표시 기반 회수는 완료된 Task 9.16을 따르며 추가 직접 작업은 해당 유형 Task, 공사 취소 통합은 완료된 Task 9.20의 통합 검증 명세를 따른다.
  - 검증: Unity C# 컴파일 오류 없음/최신 runtime 및 Editor DLL과 관련 선택 EditMode 12개 fixture 253/253(실패/생략/불확정 0). 새 취소 17개 사례는 배차 전/이동 중/픽업 직전/픽업 후/납품 직전/정박 중, Closed 회수 root, 완료와 취소/생성 순서, 외부 지연 행동과 과거 revision, 취소와 무관한 생성의 null root 구분을 검사한다. 적재 취소의 다음 틱/복구 revision 후 재취소와 새 생성으로 해제한 차단 유지 2개 회귀도 포함한다. Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 완료 기준: 현재 네 종류의 취소/실패 정리가 한 번 적용되고 화물/완료량을 보존하며, 복구가 필요한 상태를 완료로 오인하지 않는다.

- [x] **Task 9.16: 운반 화물 회수·복원 구현**
  - 현재 진행(2026-10-31): **현재 지원 유형 구현 완료** — [화물 복구 계약](../Specifications/DroneCargoRecovery.md)의 1A로 자동 안전 방출과 기존 표시 기반 회수를 연결했다. 재배정/안전 셀 탐색/실제 이동/공통 Ownership 정산을 재사용한다.
  - 확정 범위: 현재 공급/회수/일반 반입/반출의 적재품을 처리한다. 공개된 DropCargo 도착에서는 배터리 0이어도 추가 이동 없이 방출하지만, 0 배터리를 사유로 새 방출 목표나 이동을 시작하지 않는다. 정상 일반 운반의 공간 부족 대기는 유지한다.
  - 준비/공개: 기존 자동 행동의 병렬 Burst Job과 접수 순번/중복 방지/자기 결과 소비를 확장한다. 도착 공개 다음 Decision부터 요청하고 최종 Lifecycle이 목표/요청/관측 셀과 현장 외부/현재 Owner를 검사한다. 같은 Entity의 실물은 공통 API가 직접 반영하고 렌더/회수 표시/요청 결과와 종료 삭제는 기존 EndSimulation 경계를 따른다.
  - 복구/실패: 새 현장이 막으면 화물을 보존한 Retargeting으로 외부 셀을 다시 찾는다. 평가 대기/외부 셀 None/Unreachable은 적재 대기다. 기존 예약 반환/취소 우선/과거 revision 거부와 취소된 목표의 완료량 미귀속을 유지한다.
  - 회수 범위: 성공 방출품에만 DroneRecoveryPending을 남기고 기존 한정 회수가 다음 Task Decision의 입력으로 사용한다. 공간이 없으면 보존하고 공간 복구 후 회수한다. 동일 키 사용자 취소 차단은 임의 해제하지 않는다.
  - 선행 조건: 완료된 Task 9.10~9.15와 Item 저장/월드 복원 계약.
  - 후속 연결: 일반 바닥/사용자 일회 범위 회수는 완료된 Task 9.18을 따르며 추가 직접 작업/정거장 철거 복구는 해당 Producer, 공사 취소 통합은 완료된 Task 9.20의 통합 검증 명세를 따른다.
  - 검증: Unity C# 컴파일 오류 없음 및 관련 선택 EditMode 12개 fixture 262/262(실패/생략/불확정 0). 신규 9개는 실제 마지막 이동으로 0 배터리 도착/공개 다음 틱 방출, 표시 회수 중복 방지와 공간 복구, 자동/외부 방출과 취소 경합, 회전 현장에 막힌 방출 목표의 실제 외부 셀 탐색/이동, 새 0 배터리 방출 금지, 외부 중복/지연 요청을 검사한다. 최초 자동 방출 2회귀는 수정 전 화물 3개가 남아 실패했다. Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 완료 기준: 현재 네 종류의 화물 복구를 실제 행동 신호까지 연결하고 화물 유실/복제/중복 목표 실적 없이 보존/재시도한다.

- [x] **Task 9.17: 드론 철거 작업 및 건설 코어 연결**
  - 현재 진행(2026-10-31): **일반 건물 구현 완료** — [철거 계약](../Specifications/DroneDemolition.md)의 1A/2A/3A/4A/5A를 적용했다. 주 시설/정거장/공사 현장/보호 대상은 제외한다.
  - 입력/승인: 기존 DemolishBuildingRequest와 BuildingDemolition Task 요청을 Command가 검증하고 EndCommand부터 중단한다. 레거시 입력은 기존 World 순번 API로 변환하고 자기 결과만 소비한다. 승인 Pending의 Task 연결은 root 생성과 같은 EndSimulation에 공개한다.
  - 판단/배정: 빈 수행자의 현재 네트워크/회전 footprint 일부 겹침/DirectToBuilding 실제 경로를 사용한다. 비공급 선두 생성 순번 규칙을 확장하며 같은 건물은 수행자 하나만 선택한다. 보관 드론의 잔여 수요 기반 자동 출고도 연결했다.
  - 확인/결과: 공개 도착에서 추가 시간/에너지 없이 확인하며 0 배터리 도착도 허용한다. Lifecycle은 root ExecutionConfirmed/건물 실행 요청을 EndSimulation에 기록하고 수행자는 완료/연결 해제한다. 다음 Building/EndBuilding만 반환/환급/삭제 및 Completed/Failed 결과를 게시하며 결과를 받은 root만 닫는다.
  - 취소/보류: 확인 공개 전 같은 틱 취소가 우선한다. 다음 Command는 취소된 기존 연결만 해제해 재가동하며 명시 재생성의 새 root 연결은 유지한다. 확인 공개 뒤 취소는 거부하고 실제 결과를 기다린다. 드론/경로가 없으면 중단 상태로 기다리며 이미 소비/정산된 값은 rollback하지 않는다.
  - 반환/회수: 기존 내용물 Entity/활성 Destroy 제외/종류와 티어별 건축비100%/선소비 추가 보상 없음/공통 Fatal 정책을 유지한다. 실제 반환/환급 및 철거 벨트 정지 실물은 BuildingDemolition 출처 표시로 한정 회수에 연결한다. 환급 실패는 성공 결과로 표시하지 않는다.
  - 선행 조건: 완료된 Task 7.7 및 Task 9.4~9.16의 요청/배정/이동/취소/회수 소유자를 재사용한다.
  - 후속 연결: 정거장 특수 처리는 완료된 Task 9.19, 공사 취소 통합은 완료된 Task 9.20을 따르며 제품 입력은 Task 10B.2에 남긴다. 일반/일회 범위 회수는 완료된 Task 9.18을 따른다.
  - 검증: Unity C# 컴파일 오류 없음/최신 runtime 및 Editor DLL과 선택 EditMode 18개 fixture 393/393(실패/생략/불확정 0). 신규 실제 드론 통합26개는 이동/0배터리 도착/확인과 다음 건물 삭제/취소/중복/보호/재생성/소실/환급 회수/자동 출고/실패/잘못된 형태 입력과 순번0/소진/마지막 번호/혼합 중복을 검사한다. 기존 코어 fixture는 이미 공개된 확인을 Editor 전용 입력으로 제공하고 실제 드론 수행 증거와 구분한다. Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 완료 기준: 유효한 드론 확인이 공개되어야 건물 소유자가 실제 처리하고 작업 결과/취소/반환 회수가 일치한다.

- [x] **Task 9.18: 월드 아이템 회수 작업 구현**
  - 현재 진행(2026-10-31): **일반 바닥/일회 범위 구현 완료** — [월드 회수 계약](../Specifications/DroneWorldItemRecovery.md)의 1A/2A를 적용했다. 현장 방해물/안전 방출/완료된9.17의 철거 반환과 환급 회수를 유지하고 표시 없는 바닥 전체는 자동 모집하지 않는다.
  - 단일/범위 입력: 기존 SubmitCreate는 일반 바닥의 UserRequested 사유를 지원한다. SubmitRecoveryRange는 시뮬레이션 전 접수 시 양 끝 셀 포함/역방향 좌표를 정규화해 현재 실물 Entity를 한 번 선택하고 기존 Create 핸들을 반환한다. 같은 셀의 여러 실물을 포함하고 이후 유입품은 추가하지 않는다.
  - 벨트/정합성: 사용자 일반 회수는 존재하는 벨트 위 실물을 정지/막힘/Disabled와 무관하게 제외한다. 현재 ECS를 조회하므로 신설/철거가 이전 공간 인덱스에 늦게 반영되는 문제를 피한다. 소유권 전환/소실/새 벨트 입력은 기존 작업과 배정 무효화로 정리한다.
  - 접수/공개: 승인된 명시 회수는 같은 root의 HasExplicitRecoveryIntent로 보존해 현장 취소 뒤에도 일반 바닥 회수를 유지한다. 새 root는 생성 ECB에, 기존 root는 Lifecycle의 내부 원본에만 성공한 요청을 병합한다. 자동 단독 현장 정리는 기존 수명을 유지한다. 범위 접수는 발급 가능량을 먼저 확인해 소진에 의한 부분 접수를 막는다. 실물별 개별 승인/거부/중복/취소와 같은 ECB의 deferred root remap 및 EndSimulation 공개를 재사용한다. 일반 바닥 작업은 자동 재생성 표시/새 ECS 타입/영속 영역/소유권 Writer를 추가하지 않는다.
  - 실제 운반: 같은 네트워크/실제 경로/픽업/보관과 수행자 간 실물 중재를 재사용한다. 범위 밖/보관 공간 부족은 기존 대기 후 재평가하며 실제 성공분만 같은 실물 Entity로 옮긴다. 이미 적재한 화물은 기존 복구 계약을 따른다.
  - 선행 조건: 완료된 Task 9.5~9.17 및 월드 아이템 소유권/공간 조회 계약.
  - 후속 연결: 실제 사용자 입력은 Task 10B.2, 작업 표시/UI는 Task 10B.4, 정거장 철거는 완료된 Task 9.19를 따르며 공사 취소 통합과 통제된 반복 부하 검증은 완료된 Task 9.20을 따른다.
  - 최초 구현 검증: Unity C# 컴파일 오류 없음과 관련 선택 EditMode 11개 fixture 274/274(실패/생략/불확정0). 기존 요청 fixture의 신규9사례는 일회 범위/중복/경계/벨트/소유권/소멸/접수 소진/취소 재요청을, 기존 이동/납품 fixture의 신규2사례는 실제 경로/이동/픽업/보관과 네트워크/공간 대기/새 벨트를 검사한다. 최초 요청 fixture의 2실패는 보관 입력으로 현장을 만들어 별도 공급 작업이 발생한 것이며 일반 보관 입력으로 수정 후27/27을 확인했다. 제품 실행/Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 검수 보완: 명시 회수의 현장 취소 수명 회귀 2개는 수정 전 실제 Command/EndCommand 뒤 root가 삭제되어 2/2 실패했다. 신규/기존 자동 root의 의도 병합 후 같은 생성 순번으로 실제 픽업/보관까지 이어지는 2개, 자동 단독 종료 1개, 거부 요청의 의도 미병합 1개, 생성/취소 순서와 이전 root 재활성화 방지 2개를 기존 fixture에 추가했다. 보완 버전은 Unity C# 컴파일 오류 없음/최신 runtime 및 Editor DLL과 관련 선택 EditMode 12개 fixture 286/286(실패/생략/불확정0)을 확인했다. Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 완료 기준: 선택한 유효 바닥 실물만 한 번 회수되고 소유권/대상 변경 후 오래된 작업/배정이 남지 않는다. 사용자 입력과 시각 표시는 후속 범위로 구분한다.

- [x] **Task 9.19: 정거장 철거 및 보관 드론 재배치 구현**
  - 현재 진행(2026-10-31): **구현 완료** — [정거장 철거 계약](../Specifications/DroneStationDemolition.md)의 1A/2A/3A/4A를 적용했다. 주 시설 철거는 금지하고 역할/보관/예약 구성이 유효한 DroneStation만 준비 상태로 승인한다.
  - 준비: PreparingStationDemolition은 새 드론 유입/배차를 차단하고 기존 충전/작업의 안전한 진행을 보존한다. 준비 전에 이미 수집한 드론 운송은 실제 cargo/배정/생성 순번으로 증명해 먼저 마무리하며 전원 배치 확정을 기다린다. 미수집분은 기존 확보 반환/빈 배정 정리로 새 입고를 만들지 않는다. Disabled 정거장도 요청은 승인하되 실제 이전은 활성 복구까지 보류하며 비활성 중 취소할 수 있다.
  - 전원 공간: 보관 스택이 아닌 활성 정박 슬롯을 기체당 하나 확보한다. 단일 Burst Job이 현재 실물/정박/영속 예약에서 전원 슬롯 매칭과 경로를 확인한 뒤 함께 예약한다. 같은 망/가까운 경로 우선과 다른 망 fallback을 적용하며 일부만 가능하면 기존 상태를 유지한다. 충전 경로를 막는 매칭은 대안 완전 배치를 탐색하고 초기/최종 충전 경로 검사는 출고 자격이 준비된 초기 코호트의 후속 출고가 비울 원본 점유만 계산상 제외한다. 최종 목적지 슬롯은 현재 실제로 비어 있어야 하며 실제 Dock의 슬롯 재검사는 유지한다. 일반 입고/정박/운반/스폰/경로 조회가 예약 공간을 제외한다.
  - 실제 이관: 같은 Entity의 기존 Activate/비행/Dock/전력 충전/Store를 사용하고 월드 아이템으로 방출하지 않는다. 실제 출발 관측으로 취소 범위를 구분하며, 수납 결과가 공개된 뒤에만 완료 수/예약을 정산한다. 이미 안전하게 이관된 개체의 정상 작업은 완료 실적을 되돌리지 않는다. 정박 Station이 소실되면 기존 Station Lifecycle이 정박을 EndSimulation에 해제하고 다음 전용 Decision이 비행 단계 복귀를 준비한다. 위치/배터리는 유지한다.
  - 확인/취소: 전원 수납 실적과 원본 보관/정박/들어오는 예약/미정산 재배치 참조가 모두 정리된 실제 수행자 도착에서만 확인한다. 그 EndSimulation에 Pending/실행 요청을 기록하고 다음 EndBuilding이 반환/환급/삭제한다. 확인 전 취소는 원본 운영을 복구하고 미출발 예약을 해제하며, 출발한 개체는 안전 수납까지 정산한다. 목적지 무효화는 재계획/원본 철거 보류이며 일반 작업의 망 제한은 유지한다.
  - 선행 조건: 완료된 Task 7.7 및 9.2~9.18의 전환/이동/충전/철거/취소 소유자를 재사용한다.
  - 후속 연결: 사용자 표시/피드백은 Task 10B.3~10B.4, 건설 취소 포함 통제된 전체 조합/부하는 완료된 Task 9.20을 따른다.
  - 검증: Unity C# 컴파일 오류 없음과 관련 선택 EditMode 17개 fixture 370/370(실패/생략/불확정 0). 신규 정거장 철거 25사례는 전원 공간/동일 Entity 실제 수납/충전/출발 전후 취소/바쁜 개체/목적지 소실/예약 입고 차단/같은 망 우선/전원 매칭/반복/기존 수집 입고/미수집 차단/취소 후 원본 귀환/Disabled 미출발 정리/일반 망 필터/경유 정거장 준비/비활성 정거장 접수와 활성 복구 및 취소를 확인한다. 기존 수집 드론 화물 입고 전 배치 확정 1사례와 비활성 정거장 접수 3사례는 수정 전 실패를 재현했다. 새 fixture의 전력/네트워크는 입력이며 기존 Charging fixture의 실제 Power 검증과 구분한다. Play Mode/Player/성능/전체 Burst AOT는 미수행이다.
  - 추가 회귀: 충전 공간을 보존하는 대안 배치/정박 목적지 소실 복구/비행 중 목적지 소실 후 원본 충전 경유 3사례를 추가했다. 수정 전 3/3 실패와 수정 후 3/3 통과를 확인했다. 원본이 자기 코호트로 가득 찬 최대 거리의 단일/공유 스택 2사례도 수정 전 실패/수정 후 실제 충전과 이관 완료를 확인했다. 기존 완전 매칭 입력은 도달성 차이를 유지하는 비행 중 재계획으로 보완했다. 완료 여부/집계는 유지한다.
  - 완료 기준: 재배치할 수 없는 개체가 남으면 원본 정거장을 제거하지 않고, 실제 수납 성공 후에만 기존 철거 확인/건물 결과로 연결한다. 동일 Entity/에너지/소유권/예약 수명을 보존한다.

- [x] **Task 9.20: 건설 운반 포함 전체 흐름/경합/부하 검증**
  - 현재 진행(2026-11-01): **완료** — [통합 검증 명세](../Specifications/DroneIntegrationValidation.md)와 신규 `DroneFullPipelineTests`/`FullGameSimulationTestRig`/`DronePublishedInvariantAssertions`를 추가했다. 제품 어셈블리의 실제 GameSimulation 하위 94개 시스템을 기본 등록/정렬하여 Power/Building/Drone/Commit/Synchronization까지 실행한다.
  - 확정 정책: 1A는 최대 활성 드론 10/50/100개와 초기 실물 아이템 200/1,000/2,000개를 각각 2,000틱/dt 0.1로 실행한다. 2A는 실물/예약/배정/망의 정상 정산을 필수로 검사하고 틱 시간/메모리는 진단값으로 기록한다. FPS/틱 시간/메모리 성능 합격선은 추가하지 않는다.
  - 구현 범위/상태 소유자: 설정/최소 프리팹 DB/초기 실물만 통제 입력으로 준비한다. 이후 실제 요청/경로/이동/인계/연료/생산/충전/수납과 공개 경계를 사용하며 관측/도착/성공량/공급 결과를 주입하지 않는다. runtime 규칙이나 Writer는 변경하지 않았다.
  - 기능 검증: 도착 자재와 적재품이 있는 공사 취소/새 현장 재배정, 마지막 납품과 다음 Building 완공 전 취소/실제 바닥 회수, 마지막 저장 공간 경쟁/실제 반출로 재개, 적재 비행 중 목적지 철거, 전력 충전을 거친 정거장 재배치/철거, 제작/벨트/드론 연결, 정박 중 전력 중단/복구, 중복 품목 요구 행 3+5의 실제 공급/완공 8개 사례를 검사한다.
  - 검증: Unity C# 컴파일 오류 없음/최신 runtime 및 Editor DLL과 신규 기능 8/8/부하 3/3/기존 관련 선택 55/55를 확인했다. 중복 실행을 제외한 최종 유효 사례는 66/66(실패/생략/불확정 0)이다. 부하별 실측 최대 활성 수 10/50/100과 2,000틱 종료의 전원 수납/잔여 참조 정산을 확인했다. 이전 timeout/Pipeline 오류 중단과 수정 전 관측 회귀 실패는 별도 보존한다.
  - 관측 계약: 최종 Commit 뒤 기존 runtime 불변식과 수행자/배정 역참조, 일반 운반/현장 품목별 개별 및 미공개 예약 합계, 도착 슬롯/정거장 대표를 검사한다. 부하 종료 뒤 최초 드론 전원 수납과 작업/배정/운반 및 현장 예약 제거를 확인한다. 정상 제작/건설 소비/철거 환급/석탄 소비를 유실과 구분한다.
  - 선행 조건: 완료된 Task 9.1~9.19와 Phase 7~8 코어를 재사용한다. 기존 `DroneLifecycleIntegrationTests` 6개는 결과를 제공하는 경계 회귀로 유지하며 새 전체 흐름 사례와 구분한다.
  - 후속 연결: 시작 지급 구현은 9.21/9.22에서 연결했다. 실제 장면/Baker/시작/UI와 제품 통합 실행은 10C.2, 대표 Profiler 기준은 10C.3/10C.4에 연결한다. 이후 추가된 종료 수납 검사와 기존 66개 실행의 버전 차이는 [통합 검증 명세](../Specifications/DroneIntegrationValidation.md)에 기록했다.
  - 완료 기준: 8개 기능 사례와 세 규모의 2,000틱 정산/불변식이 통과하고 부하 조건/측정값/미검증 범위가 명세에 기록된다.

### 9E: 게임 시작 초기화

- [x] **Task 9.21: 시작 아이템 설정 로딩 및 초기 지급 계약 구현**
  - 현재 진행(2026-11-01): **완료** — [시작 아이템 계약](../Specifications/StartingItems.md)에 따라 StartingItemConfigInitializationSystem/StartingItemConfigLoader와 정의 태그/버퍼를 추가했다. 실제 아이템/드론/건물이나 지급 요청을 생성하지 않는다.
  - 확정 정책: 1A의 명시적 items 빈 배열은 정상적인 지급 없음이다. 현재 Iron/Copper/Iron_Stick/Copper_Stick 각 30개와 Drone 10개, items/itemType/quantity 스키마를 유지한다. 작성한 행은 정식 품목/명시적 양수 Int32 정수여야 하며 중복/None/숫자 품목명/소수/문자열 수량/범위 초과를 보정하지 않는다.
  - 구현 범위/상태 소유자: Initialization만 StartingItemConfig 태그와 같은 엔티티의 StartingItemConfigElement 원본을 한 번 게시하고 World 수명 동안 읽기 전용으로 유지한다. 별도 재고/지급 진행도/실물 Spawn을 만들지 않는다. 공개 Publish는 재게시를 거부하며 유효한 사전 등록은 검증 후 보존한다.
  - 실패/선행 계약: 파일/파싱/검증/초기 게시 실패는 전체 미게시/공통 Fatal/자동 재시도 없음이다. 무효/중복 사전 등록 원본은 보존한다. enum과 기존 설정 수명/실패 계약을 재사용하며 프리팹/ItemRegistry/실제 슬롯 준비는 후속 지급 소비자가 확인한다. GameSimulation의 기존 Ready 조건은 확장하지 않았다.
  - 후속 연결: 완료된 Task 9.22의 부트스트랩이 기존 공통 생성/보관 경계로 실제 아이템과 드론 아이템을 지급하고 지급 완료 상태를 별도로 소유한다. 용량 부족/시작 위치/전력/드론 활성화 정책은 이번 정의 로더에 포함하지 않는다.
  - 검증: Unity C# 컴파일 오류 없음/최신 runtime 및 Editor DLL과 신규 37/37/기존 아이템 설정 2/2/기존 드론 설정 41/41로 관련 선택 EditMode 80/80을 확인했다. 실패/생략/불확정 0. 기본 Resources/빈 목록/엄격 입력/사전 등록/재게시 거부/실패 뒤 재시도 차단/실물 미생성을 검사했다. 실제 지급/Play Mode/Player/시작 장면 검증은 미수행이다.
  - 완료 기준: 초기 지급 정의가 유효한 상태로 한 번 게시되고 설정 로딩만으로 중복 지급이 발생하지 않는다.

- [x] **Task 9.22: 주 시설·초기 전력·정거장·시작 아이템 부트스트랩 구현**
  - 현재 진행(2026-11-01): **완료** — [부트스트랩 계약](../Specifications/GameBootstrap.md)과 최종 실행을 확인했다.
  - 확정 정책: 1A는 (0,0)/Tier 1/Up 고정 주 시설, 다른 건물/공사현장 충돌 시 Fatal, 자원 노드 보존이다. 2A는 정상 World 부트스트랩 기록 재사용/재지급 없음, 기록 없는 기존 시설 보존/Fatal이다. 3A는 전체 수용량을 선검사하고 부족 시 새 시설/부분 지급/초과분 바닥 방출 없이 Fatal이다.
  - Initialization/접수: 필수 설정/Prefab DB Ready/드론 설정을 기다린다. 공통 BuildingPlacementRequestUtility World 순번으로 요청을 한 번 기록한다. 요청 재진입은 기존 항목과 접수번호를 유지한다.
  - StateApply/공개: BuildingLifecycleApplySystem 다음의 GameBootstrapApplySystem 단일 Burst Job이 현존 건물/공사 현장/같은 EndBuilding 직접 Spawn 요청과 수용량을 검사한다. 기존 BuildingLifecycleUtility/ItemLifecycleUtility로 주 시설/보관 실물/Owner/버퍼/부트스트랩 완료 기록/요청 삭제를 한 EndBuilding에 기록한다. 실제 전력망/충전/드론 활성화는 기존 소유자와 다음 틱 경계를 재사용한다.
  - 초기 지급: 완료된 Task 9.21 정의인 일반 4품목 각 30개와 드론 10개를 사용한다. 일반 50슬롯/드론 전용 5슬롯에서 일반 품목 공간을 먼저 계획하고 드론 전용 슬롯을 우선 배치한다. CommonMain의 기초 발전/가상 전신주/Storage/Indestructible 구성을 재사용하며 시설 건설 비용은 차감하지 않는다.
  - 검증: 커밋 전 P2/P3 보완 후 C# 컴파일과 신규 부트스트랩 27/27/기존 완공 8/8/바닥 정리 13/13/건설 전체 흐름 5/5/건물 수명 11/11/배치 24/24로 최신 선택 EditMode 88/88을 확인했다. 실패/생략/불확정 0. 같은 EndBuilding에 실제 주 시설을 완공할 현장도 공유 판정으로 검사하며 미충족/실제 바닥 차단 현장은 기존 대기를 유지한다. 새 중복 완공 회귀는 수정 전 주 시설 2개로 실패/수정 후 1개로 통과했고 IRequestComponent도 적용했다. 이전 134/134는 별도 실행 기록이며 이번 합계에 더하지 않는다. 저장 장면/SubScene/Baker/제품 입력/Play Mode/Player/Profiler는 미검증이다.
  - 완료 기준: 제품 런타임 초기화 경로에서 주 시설/초기 전력·정거장/지급품을 World당 한 번 구성하고 재진입이 지급을 복제하지 않는다.

---

## 🔬 [Phase 10] Research / Input·UI·Presentation / Integration·Performance

10A·10B·10C를 각각 독립된 완료 단위로 추적한다. 최소한의 상태 관찰 화면은 앞 단계에서 연결할 수 있다. 설정·Authoring·월드 생성·부트스트랩은 담당표의 Task에서 구현하고, 10B에서는 입력·표시를 연결한다. UI가 추가 상태 소유자가 되지 않도록 한다.

### 10A: Research

확정 게임 규칙은 [연구건물 명세](../Specifications/ResearchBuilding.md)를 재사용한다. 하나의 전역 활성 연구, 병렬 로컬 주기/2주기 재료 보관/원자적 선소비, 변경/완료의 로컬 초기화와 소비 재료 비반환, 전역 진척도 보존/보상 1회/UI 외 권위 해금 검증을 별도 레거시 명세로 중복하지 않는다. 이전 연구의 기본 속도/건축 비용/전력은 현재 종류/티어 Config와 해당 도메인에 연결한다. 최초 성능 보상 네 키와 유한 양수 보너스는 확정했으며 실제 소비자는 완료된 10A.4에 연결했다. UI는 10B.4에서 선행 DAG/정의 순서 자동 배치로 연결했다. 연구 UI 조작과 표시는 C2-08·C2-09 Editor Play에서 확인했다.

- [x] **Task 10A.1: 연구 설정·선행 관계·해금·보상 데이터 정의**
  - 현재 진행(2026-11-01): **설정/선행/해금/보상 데이터 검증과 1회 게시 완료** — ResearchConfigInitializationSystem이 Building/Item/Recipe 설정 뒤 정의를 검증하고 Registry/빈 전역 상태를 게시한다. 공통 건물 생성은 빈 ResearchCycleState를 기존 EndBuilding에 부착한다.
  - 남은 작업: 이번 데이터 범위는 없다. 실제 선택/진행/완료는 후속 Task 범위다.
  - 선행 조건: 현재 연구 4개와 BuildingConfig.RequiredResearch/레시피 ID/품목 참조의 양방향 검증을 완료했다.
  - 구현 범위/상태 소유자: 읽기 전용 연구 정의/선행/재료/보상/초기 레시피와 전역 ResearchState/ResearchProgress, 개별 ResearchCycleState를 구분한다. 초기 건물 해금은 BuildingConfig를 재사용하고 연구 JSON의 중복 목록은 제거/거부한다. 네 속도 키와 유한 양수 보너스만 정의하며 실제 해금/속도 적용 Writer는 추가하지 않는다. [연구 데이터 계약](../CodeMemory/Components/Research.md)을 따른다.
  - 후속 연결: 선택·진행·완료는 Task 10A.2~10A.4에서 구현한다.
  - 검증: 최신 연구 EditMode 58/58이 통과했다. 기존 공통 생성 Lifecycle 11/11와 Bootstrap 27/27은 해당 생성부를 변경하지 않아 앞선 실행 근거를 유지한다. ID/선행/순환/참조/재료/보상/사전 등록/공개 API/EndBuilding 로컬 부착을 검사했다. 앞선 사전 등록 완료/활성 모순 수정에 더해, 티어별 독립 연구 조건과 비활성 완료 연구의 선행 상태에 대한 커밋 검수 지적도 회귀로 재현 후 수정했다. 유효한 초과 진척도/완료 선행 상태와 잘못된 참조 거부를 보존한다. 컴파일 오류 없음/어셈블리 최신성과 독립 검수/수정부 검수를 수행했으며 Play/Player/실제 연구 진행 검증은 별도다.
  - 완료 기준: 유효한 설정만 공개되고 실패한 로딩이 부분 상태를 게시하지 않는다.

- [x] **Task 10A.2: 연구 선택/변경 및 전역 상태 구현**
  - 현재 진행(2026-11-01): **선택/변경 요청과 전역 Writer 완료** — ResearchSelectionRequestUtility가 World 접수 순번을 부여하고 ResearchSelectionCommandSystem의 단일 Burst Job이 모든 요청을 접수 순서로 판단한다. 최종 활성 ID/Disabled 포함 로컬 초기화/개별 결과/요청 소비는 같은 EndCommand에 공개한다.
  - 남은 작업: 이번 선택/변경 범위는 없다. 실제 주기 진행/완료 보상/UI는 후속 범위다.
  - 선행 조건: Task 10A.1.
  - 구현 범위/상태 소유자: 선택 Command만 활성 ID와 선택 변경에 따른 로컬 초기화를 기록한다. 전역 진척도/완료/아이템은 읽거나 보존한다. 무효 선택은 앞선 유효 선택을 되돌리지 않고 동일 ID는 무변경이다. A→B→A도 실제 변경 이력으로 주기를 초기화하며 대기열/자동 다음 연구/선택 해제는 추가하지 않는다. [연구 계약](../CodeMemory/Components/Research.md)을 따른다.
  - 후속 연결: 실제 주기 진행은 Task 10A.3, UI 입력은 Task 10B.4에서 연결한다.
  - 검증: 최신 Unity C# 컴파일 오류 없음/런타임 및 Editor DLL 최신성/Editor ready와 연구 선택 EditMode 15/15/기존 연구 설정 58/58(실패/생략/불확정0), 독립6역할 검수를 확인했다. EndCommand 공개 전후/실제 그룹의 Producer 완료/순번과 archetype 변경/A→B→A/반복/무효 요청/모든 선행/Disabled 주기/진척도 및 보관 실물 보존/결과 1회 소비/준비 전 대기를 검사했다. 로컬 주기와 완료/진척도는 통제된 입력이며 실제 진행/전력/완료 보상/제품 UI 증거로 확대하지 않는다.
  - 완료 기준: 연구 원본이 중복되지 않고 확인된 선택·변경 규칙과 요청 수명주기를 만족한다.

- [x] **Task 10A.3: 연구 재료 소비/로컬 진행/전역 진척도 반영**
  - 현재 진행(2026-11-01): **연구 재료/전력 진행과 최소 완료/내부 회수 연결 완료** — 고정 품목 슬롯/현재 2주기 입고 한도와 회수 분류/전력 외 자격을 준비하고 기존 수요 Writer에 연결한다. 공급 반영 Decision 뒤 Execution이 원자적 선소비/틱당 한 주기 진행을 처리하며 Apply가 기여 합산/최소 완료를 EndBuilding에 공개한다.
  - 남은 작업: 이번 범위는 없다. 실제 해금/성능 보상과 UI는 후속이다.
  - 선행 조건: Task 10A.2와 Item 입고·소비 경계 및 관련 보완 검증. Task 8.5~8.7의 전력 기반은 완료됐으며 연구 전용 수요/진행 연결이 남아 있다.
  - 구현 범위/상태 소유자: 준비/실행 결정을 분리하고 기존 Power의 배정 소비/공급을 사용한다. Stored 참조 제거/Destroy 활성화는 Execution, 실물 삭제는 ItemLifecycle/EndBuilding이다. 전역 진척도는 double로 병렬 float 기여 합계를 보존한다. 최소 완료/활성 해제/전체 주기 초기화는 EndBuilding, 실제 해금/보상은 후속이다. 불필요/초과 재료는 연구건물 소유로 회수 대기하며 모두 반출될 때까지 신규 입고/새 주기를 막는다. 기존 운반/실물 인계/EndSimulation 정산을 재사용하고 일반 공급원/납품 대상은 확대하지 않는다.
  - 후속 연결: 최소 완료를 재사용하여 해금/성능 보상/보상 1회 적용을 Task 10A.4에서 연결한다.
  - 검증: Unity C# 컴파일 오류 없음/최신 DLL과 관련 고유 EditMode 245개 통과를 확인했다. 연구 필터90/기존 인계40/계획14/요청30/귀환15/전력26/저장 Decision7/Ownership4/철거19의 서로 다른 사례이며 반복 실행을 더하지 않는다. 실제 GameSimulation의 연구 전력/석탄/벨트/픽업/납품/회수 root 종료와 취소/재생성을 포함한다. 순서 계약 P2/이동 중 중복 접수 P2 및 P3 표현3건을 수정하고 필요한 범위만 재검수했다. 마지막 요청 수정 뒤 통합5/요청30/계획14를 재실행했고 변경 없는 나머지 실행 근거는 유지했다. Play/Player/AOT/성능은 별도다.
  - 완료 기준: 재료·전력·주기 결과가 일치하고 전역 진척도가 중복 반영되지 않는다.

- [x] **Task 10A.4: 연구 완료·해금·보상 및 생산·건설 연동**
  - 현재 진행(2026-11-02): **완료** — 완료/해금/전역 속도 보너스를 같은 EndBuilding에 공개하고 실제 배치/레시피 선택 및 속도 소비자를 연결했다. 1A 정격 소비 전력 유지, 2A 전체 누적 벨트 속도 7.5 초과 설정 거부를 적용한다. 기본 속도/진행도/실물/기존 회수 계약을 유지한다.
  - 남은 작업: 이번 범위 없음. 제품 UI와 실제 저장 장면/사용자 시작 흐름은 10B/10C에서 검증한다.
  - 선행 조건: Task 10A.3 및 건설·제작의 권위 있는 요청 검증 경로.
  - 구현 범위·상태 소유자: 전역 연구 소유자가 완료·보상을 한 번 적용하고 건설·레시피·속도 소비자가 공개 데이터를 읽도록 연결한다.
  - 후속 연결: 해금 상태 표시와 입력 제어는 Task 10B.2~10B.4에서 연결한다.
  - 검증: 최신 Unity 컴파일 오류 없음과 관련 고유 EditMode 215/215(실패/생략/불확정0)을 확인했다. Research100/100에는 병렬/Disabled 완료와 같은 EndBuilding 공개, 보상 중복/사전 등록 복원, 잠긴 실제 요청과 기존 상태 보존, 기존/신규 속도 소비/정격 전력 유지, 전체 보너스 상한과 실제 float7.5 경계가 포함된다. 제작52/벨트8/채굴5/배치24/전력26 및 실제 제작-벨트-드론 운반1 사례도 통과했다. 그룹 중복은 고유 집계에서 제외하며 상세 버전/범위는 아래 완료 기록을 따른다.
  - 완료 기준: 해금이 실제 요청 처리에서 강제되고 완료·보상·진행 정리가 일관된다.

### 10B: Input / UI / Presentation

각 Task 착수 시 기존 화면·사용자 흐름을 대조하고 독립적으로 검증할 수 있는 하위 작업으로 나눈다. 입력·렌더 검증은 관련 컴파일/EditMode 결과와 별도로 기록한다.

- [x] **Task 10B.1: 카메라·월드 입력·UI 입력 차단 연결**
  - 현재 진행(2026-11-02): **완료 / 기본값 1A 유지와 실행 중 설정 구조 연결** — [월드 입력/카메라 명세](../Specifications/WorldInputAndCamera.md)의 WorldInputController/CameraMovementController가 입력 Action 복제본, 마우스 기준 줌과 카메라 반영 후 좌표/버튼 전달을 소유한다. WorldInputUiBlocker는 일반 UI의 포인터/휠과 텍스트 포커스/모달의 전체 입력을 구분한다. 지정 작업본의 컴파일과 관련 EditMode 6/6, 저장 메인 장면의 연결을 확인했다. 사용자 요청에 따른 GUI Editor Play Mode에서 이동 8/Shift 가속 16, 대각선 정규화, 줌 기준점/2~20 한계, 일반 UI/텍스트 포커스/모달 차단을 확인했다. 지속 키 입력 및 일반 UI 위 동시 입력의 가상 장치 공급과 Game View 마우스 조작을 구분해 기록했다.
  - 남은 작업: 이번 범위 없음. 현재 기본값은 1A로 확정했다. GetSettings/GetRebindableBindings/TryApplySettings로 Move/Sprint 키와 카메라 수치를 실행 중 변경하는 구조를 구현하고 관련 EditMode 12/12을 확인했다. 실패 시 기존 상태 보존/비활성 중 적용/재활성화 유지/두 실제 컨트롤러 독립성을 검증했다. 독립 검수와 수정부 재검수를 완료했다. 사용자는 현재 V2 Test Scene에서 WASD/방향키/Shift/휠 및 창 전환 후 복귀를 직접 조작해 문제없음을 확인했다. 설정 화면/파일 저장은 후속이며 Player/IL2CPP/전체 EditMode도 별도 범위다. 기존 드론 Burst 오류/공통 경고는 별도 기록했다. 배치/철거/설정/연구/청크 요청은 아래 후속 Task 범위이며 이 입력 기반이 제품 명령의 구현 완료를 뜻하지 않는다. 독립 검수/실행 범위와 한계는 명세 및 작업본의 검수 기록을 따른다.
  - 레거시 검토: 기본/건설 모드 전환은 건물 선택과 배치 입력을 함께 전환하고 UI 위 입력은 배치·철거·선택으로 통과시키지 않았다. 카메라는 이동·줌·가속과 자신이 활성화한 입력만 해제했다. OnEnable/OnDisable 콜백, blocking-ui, World·카메라 유효성 검사를 재사용한다.
  - 선행 조건: 현재 장면·입력 계층과 V2 월드 좌표·상태 조회 계약.
  - 구현 범위·상태 소유자: 카메라와 포인터 좌표 변환, 월드 입력 전달, UI 위 입력 차단을 연결한다. 시뮬레이션 상태는 ECS가 소유한다.
  - 후속 연결: 건설·설정·연구 명령은 Task 10B.2~10B.4, 카메라 기반 청크 요청은 Task 10B.5에서 연결한다.
  - 검증: 좌표 변환과 입력 수명은 관련 EditMode로 확인했다. 요청된 카메라/입력/UI 차단의 Editor Play Mode 결과는 명세와 작업본의 `Logs/Codex/Task10B1/PlayMode/`에 보존하며 사용자 최종 사용감 확인과 구분한다.
  - 완료 기준: 합의된 입력 흐름이 올바른 명령으로 전달되고 UI 조작이 월드 명령과 중복되지 않는다.

- [x] **Task 10B.2: 건설·복사·취소·철거 입력 및 미리보기 연결**
  - 현재 진행(2026-11-02): **완료 / 최신 수정 관련 EditMode30통과 / 기존 제품 흐름의 Unity MCP Play 입력/화면 대조 확인** — WorldConstructionController가 입력 프레임을 기존 배치/현장 취소/드론 철거/단발 바닥 회수에 연결한다. 최소 UI Toolkit 선택 바와 footprint/방향/범위 프리뷰를 V2 메인 장면에 연결했다. 현재 실행 통계는 아래 최신 기록을 따른다.
  - 남은 작업: 이 Task의 구현/검증 범위는 완료했다. 정보/연구/작업 UI는 후속 Task로 유지하며 물리 키보드/OS 창 전환/Player는 이번 Unity MCP 검증과 구분한다.
  - 레거시 검토: 좌클릭/드래그 배치, 우클릭 철거·취소, Delete 뒤 inclusive 범위 철거·회수·현장 중복 없는 취소, R 묶음 회전, Ctrl+C 범위 복사, Shift+우/좌클릭 설정 복사/완공 건물 붙여넣기였다. 같은 건물 버튼 재선택은 해제로 처리한다. 사용자 수동 숫자 드론 작업 우선순위는 기획에서 제외하며 입력/UI에 추가하지 않는다. 복사는 선택 사각형 좌하단 로컬 pivot과 현재 world anchor를 구분하고 설정은 같은 종류의 요청으로 붙여넣었다. 현재 종류/티어·Strict/Partial 계약을 우선하며 과거 전역 예약/즉시 공간 갱신을 복제하지 않는다.
  - 선행 조건: Task 10B.1, Phase 7, Task 9.17~9.20 및 연구 해금 계약.
  - 구현 범위·상태 소유자: ① 배치·회전·미리보기 ② 복사·묶음 배치 ③ 공사 취소 ④ 범위 철거·회수의 하위 흐름을 나눠 기존 요청 경로에 연결한다. 프리뷰는 점유 원본을 소유하지 않는다.
  - 유지할 기존 규칙: 잠겨서 숨긴 건물 버튼을 제외하고 현재 화면 표시 순서에 숫자 단축키를 연속 배정한다. 1~9는 첫 번째~아홉 번째 버튼, 0은 열 번째 버튼이며 표시 목록이 바뀌는 같은 프레임에 매핑도 갱신한다. 마우스 클릭과 숫자 입력은 같은 건물 선택 동작을 사용한다. 예를 들어 벨트·채굴기·제작기만 보이면 1·2·3으로 선택한다. 기존 표시·해금 조회와 선택 경로를 재사용하며 이 규칙의 보존을 V2 UI 구현 완료로 해석하지 않는다.
  - 확정 정책: 1A/2A/3A/4A/5B/6A/7B. 해제 시 회전 footprint 간격의 축 정렬 직선/Strict 묶음 접수, 부분 footprint 겹침의 전체 건물 복사/범위 처리, 새 자재/진행의 순수 배치, Crafter 레시피/일반 Storage 필터 스냅샷과 같은 종류 설정 붙여넣기, 일반 우클릭의 모드 해제 우선, MainFacility 선택/복사/권위 플레이어 배치 제외를 적용한다. 기존 Partial/Bootstrap/직접 Spawn과 드론 확인/EndCommand/EndBuilding/EndSimulation 경계를 유지한다. 상세는 [월드 건설 입력](../Specifications/WorldConstructionInput.md)을 따른다.
  - 후속 연결: 건물 정보/설정 화면은 Task 10B.3, 연구/작업 진행 표시는 Task 10B.4에서 완료한다.
  - 검증: 각 하위 흐름의 요청 값·해금·중복 입력과 표시 순서·단축키 대응, 해금 변경 후 즉시 갱신, 클릭·키보드의 같은 선택 결과를 검사한다. 실제 입력/미리보기는 최신 사용자 지시에 따라 Unity MCP로 직접 Play를 구동하고 UI 포함 화면/원본 ECS를 대조했다. 물리 장치/OS 창 전환은 별도다.
  - 완료 기준: 모든 하위 흐름의 완료 증거가 있고 표시와 실제 예약·공사·철거 결과가 일치한다.

- [x] **Task 10B.3: 건물 정보/설정/아이템 작업 UI 연결**
  - 현재 상태(2026-11-21): **완료 / C2-07 Editor Play 통과**. WorldInteractionController의 단일 입력 전달, 활성 드론→현장→건물 선택, 완공 선택 이관, 원본 정보/전력 조회와 레시피/필터 요청, 영역별 운반/취소와 정거장 수동 요청을 연결한다. 실제 이동/충전 Producer는 기존 구현을 재사용한다. [Unity MCP 표시 재검증](V2%20Editor%20Play%20Results.md)
  - 확정 정책: 기존 선택 1A/설정 2A/작업 관리 4A/정거장 5A와 추가 영역별 작업 1A/자동 상대 2A를 적용한다. 연구 입력도 명시 반입/미소비품 반출을 허용하고 생산품은 반출만 허용한다. 입력/생산품 및 자동 연구 회수/명시 반출은 별도 root다.
  - 소유자/경계: UI는 원본 조회와 요청만 수행한다. 기존 단일 Burst 목표량 중재와 공통 실물 인계를 확장하며 EndBuilding 이후 현재 입력 한도/EndSimulation 공개를 유지한다. 연구 2주기/현재 품목/회수 대기 입고 중단은 보존한다. 상세는 [정보/영역별 운반 계약](../Specifications/BuildingInfoAndItemOperations.md)을 따른다.
  - 선행 조건: 완료된 Storage/Crafter/Power/정거장 및 9.5~9.15 운반/취소, 10B.1/10B.2 입력 기반을 재사용한다. 잠긴 레시피는 UI 목록과 권위 Command에서 제외한다.
  - 전체 구현 v3 자동 검증(2026-11-03): C# 컴파일/런타임·테스트 어셈블리 fresh와 관련 EditMode178/178(실패/생략/불확정0)을 확인했다. Planning18/ItemTransfer43/정보UI6/ResearchFull5/Request31/StationLifecycle21/Construction13/WorldInput17/ResearchProduction9/Return15이다. 이동 중 회수 Existing/같은 틱 비운반 메타데이터의 중복 생성/운반 목표 무효화 뒤 드론 화물 재배정의 슬롯 인계 회귀를 재현하고 수정 후 통과했다. 중간 fixture 실패/EditorBusy/결과파일 저장 오류를 성공 통계에 합산하지 않는다. 최종 원본은 Logs/Codex/Task10B3/final-v3-tests.json이다.
  - 커밋 검수 P2 수정 검증(2026-11-03): 일반 운반 상대의 영역 자격을 최단 경로 비교 전에 적용했다. 가까운 부적격 정거장과 먼 유효 창고를 함께 둔 드론 품목 반입/반출 회귀 2건은 수정 전 배정 없음으로 실패했고 수정 후 먼 창고 배정/수량/다음 틱 revision 유지로 통과했다. 이번 수정본은 최신 C# 및 테스트 어셈블리 fresh, 관련 EditMode87/87(Planning20/Scheduling52/Return15, 실패/생략/불확정0)이다. 원본은 Logs/Codex/Task10B3/closest-peer-tests.json이며 이전 v3의178개와 합산하거나 전체 재실행으로 표시하지 않는다. 기존 건설 공급/바닥 회수 및 적재 재배정 규칙은 유지한다.
  - 검수/제품 확인: 이전 독립 검수의 버전별 근거는 Logs/Codex/Task10B3의 Packet/manifest를 따른다. 저장 V2 장면에서 공용 HUD 설정을 사용한 품목 팝업/구리 반입 접수와 닫기 입력을 확인했다. 창고 필터 변경 뒤 기존 석탄의 Owner/슬롯 보존과 신규 입고 차단/복구를 확인했다. 기존 실패와 수정 후 근거는 [C2 실행 기록](V2%20Editor%20Play%20Results.md)에 연결한다.
  - 연결: 연구/전체 작업/상세 드론 표시는 10B.4를 따른다.
  - 완료 기준: 대상/표시/명령이 일치하며 UI에 중복 게임 상태/콜백/미소비 결과가 남지 않고 각 하위 흐름의 Editor Play 조작 증거가 있다.

- [x] **Task 10B.4: 연구 UI 및 작업/드론 상태 표시 연결**
  - 현재 상태(2026-11-21): **완료 / C2-08·C2-09 Editor Play 통과**. 기존 연구/작업/관측/이동/충전/정박/보관 원본을 읽는 연구 패널, 조회용 전체 작업 목록, 월드 공사/철거/회수 표시와 기존 정보 패널의 연구/드론/정거장 상세를 연결했다.
  - 확정 1A/2A/3A/4A/5A/6A: DAG 자동 배치/조회와 시작 분리/주기와 계획 총재료 구분/청색 공사 고스트 및 구분 표식/선택 드론과 정거장 상세/조회·대상 선택만의 작업 목록이다. 취소는 기존 흐름을 유지한다. 상세는 [연구/작업 표시 계약](../Specifications/ResearchAndTaskPresentation.md)을 따른다.
  - 소유자/공개: UI는 원본 조회와 기존 선택 요청만 담당한다. 새 Registry 초기화 표시 결과는 Command/EndCommand와 완료 Apply/EndBuilding이 게시하고, UI는 선택 이후 새 revision만 잠깐 표시한다. 표시 결과 없는 기존 유효 Registry의 게임 진행은 보존한다. WorldUi 소비자는 자기 연구 선택 결과도 단일 소비한다. 고스트/표식은 Mesh/Line만 소유하고 ECS 실물/점유/예약에 참여하지 않는다.
  - 선행 조건: 완료된 10A 코어 및 9.9~9.14의 실제 이동/충전 Producer를 재사용한다. 10B.3의 입력 라우터/선택/정보 패널/결과 소유 수명을 확장하며 UI 완료를 기존 Producer 미구현으로 되돌리지 않는다.
  - 자동 검증(2026-11-03): 최초 구현의 C# 컴파일/런타임/테스트 어셈블리 fresh, 관련 EditMode141/141(UI6/연구선택16/연구생산9/연구전체흐름5/기존정보UI6/연구설정59/보상10/건설13/월드입력17)을 확인했다. 독립 검수의 guard/명명/상태 문구 분기 정리와 미사용 행 필드 제거 후 컴파일 및 영향받는 UI6/기존 정보UI6/연구생산9의21/21을 재확인했다. 이후 동일 동작의 루트 선택 guard 분리만 추가하고 최종 컴파일/런타임 어셈블리 fresh를 확인했다(final-compile.json). 마지막 서식 정리 후 테스트는 반복하지 않았다. 각 테스트 실행의 실패/생략/불확정은0이며 전체141 재실행이나 중복 합산으로 표현하지 않는다. 원본은 Logs/Codex/Task10B4/verification-summary.json, 해당 sourceRun과 review-fixes-tests.json이다. 독립 검수와 수정 재검수의 버전별 근거는 같은 로그 폴더 Packet/manifest를 따른다.
  - 커밋 검수 P2 수정 검증(2026-11-03): 고스트 Mesh의 footprint 정규화를 제거해 공통 생성의 셀 원점/기본 회전/크기와 맞췄다. 회전 footprint 윤곽은 유지한다. 연구는 활성 연구의 철거 대기를 공급률보다 우선해 표시하며 게임 상태/주기/재료는 변경하지 않는다. 수정 전 고스트 Up/Right의 공통 생성 대비 반 셀 오차2개와 빈 주기/진행 중 연구의 철거 원인 오표시2개가 실패했고 수정 후 통과했다. 최신 C# 컴파일/런타임 및 테스트 어셈블리 fresh, 관련 EditMode24/24(UI7/연구생산11/정보UI6, 실패/생략/불확정0)를 확인했다. 최초141/이전21과 합산하거나 전체 재실행으로 표현하지 않는다. 원본은 Logs/Codex/Task10B4/commit-fixes-tests.json이며 실패 재현은 regression-red-tests.json/research-red-tests.json이다. 통제된 ECS 프리팹/공통 생성 및 철거 승인/준비/실행 비교이며 실제 장면/Baker/Play 시각 증거는 아니다.
  - 장면/제품 확인: 저장된 V2 main scene에 ResearchPanelController/TaskOverviewController/SimulationOverviewView/WorldTaskVisualView를 연결하고 dirty false를 확인했다. C2-09에서 고스트/완공 메시 일치, 철거 대기 연구 문구와 표식의 회수, 작업 목록과 드론 상세를 확인했다. C2-08은 실제 연구 전환/진척 보존/잉여 회수와 별도 검증용 설정의 속도 보상을 확인했다. [C2 실행 기록](V2%20Editor%20Play%20Results.md)
  - 연결: 대표 부하 측정은 Task 10C.3을 따른다.
  - 완료 기준: 각 하위 표시가 원본 수명을 따르고 고아 표시/중복 콜백/미소비 결과가 없으며 Editor Play 조작과 화면 증거가 있다.

- [x] **Task 10B.5: 카메라 주변 청크 로딩 연결**
  - 현재 상태(2026-11-21): **완료 / C2-10 Editor Play 통과**. CameraChunkLoadController가 입력 반영 뒤 현재 시야의 신규 청크 요청을 기존 큐에 추가한다. 저장 V2 메인 장면의 Main Camera 연결/여유1/dirty false를 확인했다.
  - 확정 1A/2A: 보이는 전체 청크+사방1청크 여유, 이동/줌/화면비 변화 반영, 중심 거리순 신규 요청을 프레임당 최대 N개로 제한한다. N은 GameConstants.MaxCameraChunkRequestsPerFrame이며 초깃값4다. 기존 원점 초기3×3/생성 수명은 유지한다. 상세는 [카메라 청크 계약](../Specifications/CameraChunkLoading.md)을 따른다.
  - 소유자/공개: 카메라는 Queue/Map/Pending을 읽고 기존 요청 버퍼에만 추가한다. Queue/Tracker 생성과 Map/Pending/Ready/Completed 처리는 기존 Initialization/Command 소유자가 유지한다. 자원과 완료 알림은 EndCommand, 완료 Map은 다음 Command에 확정한다. 순회 scratch는 매 호출 정리하며 생성 이력/점유를 복제하지 않는다.
  - 입력/범위: 원점 중심 셀의 반열린 경계와 기존 완전 청크 좌표 범위를 사용한다. 미접수 이전 시야 후보나 이동 경로 전체를 요청하지 않으며 이미 접수한 요청은 기존 파이프라인이 끝까지 처리한다. 생성 완료 청크의 언로드/재생성은 추가하지 않는다.
  - 자동 검증: C# 컴파일/런타임 및 테스트 어셈블리 fresh, 관련 EditMode37/37(CameraChunkLoading10/ChunkLifecycle4/ResourceGeneration6/WorldInput17, 실패/생략/불확정0)을 확인했다. 초기 요청/대기/EndCommand 직후/완료 Map의 중복 방지와 실제 자원 수 보존, 프레임 요청 상한/거리순, 빠른 이동/재방문, 줌/화면비, 음수/정확한 경계, 미준비/Fatal/World 교체/큰 시야를 검사했다. 원본은 Logs/Codex/Task10B5/initial-tests.json이다. 독립 검수의 버전별 Packet/manifest도 같은 폴더를 따른다.
  - 독립 검수 수정 검증: 화면 중심이 청크 등거리 경계에 있을 때 첫 요청부터 Y/X 동률 순서를 유지하도록 시작점을 수정했다. X/Y/양축 경계 회귀3개는 수정 전 실패했고 수정 후 통과했다. Queue 초기화/소비자 소유권 및 여유 적용 전 경계의 주석도 갱신했다. 최신 C# 컴파일/런타임 및 테스트 어셈블리 fresh, 관련 EditMode40/40(CameraChunkLoading13/ChunkLifecycle4/ResourceGeneration6/WorldInput17, 실패/생략/불확정0)을 확인했다. 원본은 Logs/Codex/Task10B5/tie-red-tests.json과 review-fixes-tests.json이며 최초37과 합산하지 않는다.
  - 제품 확인: 위 EditMode는 통제된 Camera/viewport/독립 World를 사용했다. 별도 C2-10에서는 저장 장면에서 양수/음수 방향 청크 확장과 가로/세로 화면비를 확인했다. 같은 경로 왕복 두 번에서 완료 좌표 98개, Pending 0, 자원 수가 일치했다. [C2 실행 기록](V2%20Editor%20Play%20Results.md)
  - 선행 조건: 완료된 Task 4.6~4.8/10B.1을 재사용한다. 바닥/바이옴 표시는 10B.6, 대표 부하 측정은 10C.3을 따른다.
  - 완료 기준: 카메라 이동/줌/화면비에 따라 필요한 청크/자원이 준비되고 재방문 시 중복 생성/불필요한 요청 잔류가 없음을 Editor Play 카메라 조작으로 확인한다.
- [x] **Task 10B.6: 청크 바닥/바이옴 렌더링 연결**
  - 현재 상태(2026-11-21): **완료 / C2-10 Editor Play 통과**. V2 메인 카메라에 제품 바닥 렌더러/URP Unlit 머티리얼을 연결하고 진단 미리보기는 기본 비활성으로 저장했다.
  - 표시 계약: 완료 Map 중 시야와 사방 1청크 여유에서 가까운 순서로 최대 4개를 프레임마다 구성한다. 범위 밖 바닥 객체/메시를 해제하고 재진입 시 기존 시드/좌표로 재구성한다. [청크 바닥 렌더링](../Specifications/FloorChunkRendering.md)
  - 소유자/수명: 제품 렌더러는 표시 객체/메시와 World별 공유 머티리얼을 소유한다. 기존 Command가 완료 Map과 생성 상태를 관리하며 건물/자원/점유와 시뮬레이션 청크 수명은 기존 소유자를 따른다.
  - 선행 연결: Task 4.6/4.9와 Task 10B.1/10B.5의 청크 완료/샘플러/시야를 재사용한다.
  - 자동 검증: C# 컴파일 완료/런타임 및 테스트 어셈블리 최신, 관련 EditMode 24/24(FloorChunkRenderingTests 4/Phase4FloorBiomeGenerationTests 3/Phase4ChunkLifecycleTests 4/CameraChunkLoadingTests 13, 실패/생략/불확정 0). 통제된 Camera/World에서 메시 데이터/표시 수명을 확인했다. 최초 집계 실패 2건은 DontSave 객체를 포함하도록 테스트 조회를 수정한 후 통과했다. 독립 검수의 주석/문서/테스트 가드 수정 뒤 같은 선택 24개를 다시 통과했다. 최종 원본은 Logs/Codex/Task10B6/v2-ready-tests.json과 final-scene-state.json이다.
  - 제품/완료 확인: C2-10에서 원점 바닥 표시 회수/재생성과 화면비 변경을 확인했다. 청크 경계의 틈·깜박임과 건물/자원 정렬은 확대 화면에서 표본 확인했다. 렌더링 부하 측정은 Task 10C.3을 따른다. [C2 실행 기록](V2%20Editor%20Play%20Results.md)

### 10C: Integration / Performance

- [x] **Task 10C.1: 이식 대응 목록 및 기능별 완료 증거 대조**
  - 현재 진행(2026-11-04): **대조 완료**. 기준 `04e1139`에서 Phase 0~8의 기존 대응과 Phase 9~10B의 구현/검증 기록을 [기능 대응표](V2%20Porting%20Evidence%20and%20Acceptance.md)에 연결했다.
  - 판정: 담당 Task의 완료 범위, 구현 후 실제 실행 확인 대기, 미구현 후속 확장을 구분했다. 대조한 유지 범위에서 담당 없는 구현 누락을 확인하지 못했다. 설정 화면/파일 저장/복원과 시뮬레이션 청크 언로드는 기존 후속 범위로 기록했다. 기존 승인 제외의 근거도 연결했다.
  - 검증: 현재 원본/저장 장면 및 기존 EditMode/격리 Baker/일부 Play/사용자 직접 조작 기록을 대조했다. 9.20의 이후 수납 검사 보완은 당시 통과 범위와 구분했다.
  - 후속 연결: 10B.3~10B.6의 화면과 전체 시작/건설/물류/전력/드론/연구 흐름을 C2-01~C2-10에 배정했다. 실행 결과는 10C.2를 따른다.

- [x] **Task 10C.2: 실제 실행 환경의 전체 흐름 검증**
  - 현재 진행(2026-11-04): **저장 V2 Test Scene Editor Play 검증 완료**. C2-01~C2-10 실행 기록을 합쳤으며 C2-04 창고 필터와 C2-07 수량/버튼 표시 실패를 수정 후 재확인했다. C2-07은 가로/세로에서 가독성과 구리 2개 요청이 통과했다. C2-08의 속도 보상은 별도 검증용 설정의 근거다. [C2 실행 기록](V2%20Editor%20Play%20Results.md)
  - 실행 범위: [C2 체크리스트](V2%20Porting%20Evidence%20and%20Acceptance.md#c2-체크리스트)의 C2-01~C2-10. 새 World 시작부터 건설/생산/전력/드론 정상·예외/연구를 실제 장면에서 확인한다. C2-07의 정보 UI, C2-08/09의 연구/작업 표시, C2-10의 카메라 청크/바닥은 10B.3~10B.6의 개별 확인에도 귀속한다.
  - 선행 조건: 10C.1 대조 범위를 기준으로 V2 메인 장면/자동 SubScene/제품 설정과 9.22 자동 시작 경로를 사용한다. 확인 중 드러난 구현 누락은 해당 도메인 Task로 이관한다.
  - 증거: 기준 커밋/장면/환경/입력 방식, 관찰한 UI/ECS 결과와 오류를 기록한다. 사용자 직접 조작, MCP 합성 입력의 Play, 자동 테스트와 Player 결과를 구분하고 각 항목을 통과/실패/미수행으로 표시한다.
  - 완료 기준: 체크리스트의 필수 항목이 실제 실행에서 기대 결과를 충족해야 한다. 실패/미수행은 통과와 구분하고, 범위 예외는 사용자 합의와 근거를 기록한다. 대표 부하 측정과 확인된 병목의 전후 비교는 10C.3/10C.4에서 다룬다.

- [x] **Task 10C.3: 대표 부하 시나리오 및 Profiler 기준 측정**
  - 현재 진행(2026-11-16): **Windows Player 기준 측정 완료**. Unity 6000.6.8f1의 V2 Test Scene에서 100/250/500기와 초기 실물 3,000/7,000/10,000개를 측정했다. Development ON/OFF와 Release 각각 3회씩 총 27회이며, 500기 Development의 CPU 타임라인도 두 개 확보했다. [측정 조건 및 원본](V2%20Windows%20Player%20Performance%20Baseline.md)
  - 확인한 조건: 활성 드론이 시작과 종료의 목표 수와 일치했고 각 표본에서 운반과 제작이 진행됐다. 같은 Development 빌드에서 기본 1프레임 검사와 비활성 상태를 비교했다. Release는 현재 코드의 기본 비활성 상태에서 실행했다.
  - 결과: Release 프레임 P95는 13.43/41.76/254.44ms다. 500기에서 Development ON/OFF 프레임 중앙값 차이는 14.15ms이며, 검사기 마커는 ON에서 평균 10.40ms/frame이었다. 드론 Decision/Job 대기가 최우선 병목이고, 검사 비용은 개발용 검증 개선에 귀속한다.
  - 후속 연결: Preparation/Power Job 대기, 네 ECB 경계, 공간 인덱스와 Reservation/Apply의 세부 비용은 [측정 기록](V2%20Windows%20Player%20Performance%20Baseline.md)에 근거를 포함한다. Task 10C.4는 병목 우선순위에 따라 수정하고 같은 조건으로 다시 측정한다.
  - 검증 범위: Player 오류 0건, Development 검사 ON의 정합성 위반 0건. 9.20의 통제된 Editor ECS 틱 기록은 별도 근거로 유지한다.

- [x] **Task 10C.4: 측정된 병목별 최적화 및 전후 비교**
  - 현재 진행(2026-11-16): **드론 병목 최적화 및 Windows Player 전후 비교 완료**. 10C.3의 부하/측정 조건을 사용했다. 500기 Release P95는 254.44→70.00ms로 72.49% 감소했다. 100기와 250기 Release 대표 P95는 13.43→12.62ms, 41.76→33.67ms였다. [최적화 전후 결과](V2%20Windows%20Player%20Optimization%20Results.md)
  - 드론 이동 판단 및 Job 대기: 완성 후보를 이길 수 없는 경유 계산을 건너뛰고 도달 가능한 같은 망 귀환점을 우선 평가한다. 직행/충전/동률 규칙과 의존성 완료 경계를 유지한다. 500기 Development OFF 타임라인의 Task Decision 내부 Job 대기는 112.38→0.12ms/frame이었다.
  - 드론 작업 후보 탐색: 이동 판단만 수정한 타임라인에서 Task Decision이 38.16ms/frame으로 남아 별도 단계로 진행했다. 유효한 경로 요청과 생성 의도를 같은 호출 내 키로 조회한다. 처음 유효한 경로, 경로 순번과 EndSimulation 공개를 유지했다. 최종 Task Decision은 37.18ms/frame이었다.
  - 검증: 동일한 작업량으로 Windows Development 검사 ON/OFF 및 Release 각 3회, 합계 27회 비교와 500기 타임라인을 완료했다. C#과 Windows Burst x64 AOT를 확인했고 관련 EditMode 232/232가 통과했다. [구조/검증 범위](V2%20Windows%20Player%20Optimization%20Results.md)
  - 잔여 후보: 개발용 정합성 검사와 추가 작업 후보 탐색은 후속 계측 대상으로 남긴다. 공간 인덱스/ECB 최적화 후보와 단계별 우선순위는 10C.3 기록을 따른다.

## 구현 변경 이력 / 당시 검증 기록

아래 집계/수치/후속 표현은 각 기록 시점의 범위다. 현재 완료 상태와 남은 작업은 위 Task 본문을 따르며 과거 실행을 합산하거나 새 구조의 검증으로 소급하지 않는다.

### 2026-10-15 준비/실행 결정 분리·공통 Fatal·Job 의존성 정리

Preparation 이름과 기존 실행 경계를 유지한다. MinerWorkPreparation/CrafterWorkPreparation은 전력 외 자격을, BuildingDecision의 기존 결정은 공급 이후 실행/완료 출력·상태 후보를 소유한다. PowerFrameState를 제거하고 공통 Fatal의 NextTick/RemainingDomains로 중단 범위를 표현했다. 전력 입력 수집/검증·배분·소비·게시는 Job 체인으로 연결하며 EndPower에서 완료한다. 이미 확정한 소비/연료/생산 정책과 Task 93개·완료 56개 집계는 유지한다.

이번 준비/결정 분리·공통 Fatal·Job 의존성 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

### 2026-10-15 검증 자료 소유자/Job 입력 정리

PowerSimulationGroup을 단계 구성으로 제한하고 검증 자료의 수명/접근 추적을 PowerValidationInitializationSystem으로 분리했다. EndPower가 완료된 첫 오류를 인계받아 공통 Fatal을 게시한다. PowerReadContext는 제거하고 소비자/발전기 입력 Job 및 기타 검증 Job에 필요한 Lookup만 직접 전달한다. 기존 중단 범위·확정 소비·공개 경계와 Task 완료 집계는 유지한다.

이번 소유자/Lookup 분리 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

### 2026-10-15 Writer/페이즈 경계 기반 반복 검사 제거

설정의 전체 유효성 검사는 게시 전, 필수 구성은 공통 생성이 보장한다. Preparation/Decision의 역할·선택 전체 검증과 Reservation/Execution/Apply의 반복 구성·위치/범위·수요/망 대조를 제거했다. 예산의 준비·대표·유한 값, 실제 소비할 연료·잔량/수량/실물, 단계별 Ready 차단을 유지한다. 대조 전용 계획 필드 4개와 사용처 없는 검증 Job 파일을 제거했다. Task 집계는 바꾸지 않는다.

Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 174/174(실패·생략·불확정 0)을 확인했다. 대상은 전력 51+26, Miner 5, EndToEnd 3, Crafter Execution 6·Input 19, Building Lifecycle 11·Completion 8·Demolish 19·ItemCreationDemolition 16, ResourceAuthoringAndSpawn 10이다. 이전 170/170·112/112과 별도 실행이며 Play Mode·베이킹·Player 빌드·성능은 미수행이다. 상세 Writer 표와 테스트 정리는 [전력 명세](../Specifications/PowerGrid.md#writer와-검사-경계-2026-10-15)를 따른다.

### 2026-10-15 Task 9.1 상태 전이표·Lifecycle Owner 계약 확정

사용자 확정 1A·2A·3A·4A·5A·6A를 [드론 Lifecycle 명세](../Specifications/DroneLifecycle.md)에 반영했다. 현재 작업/배정과 후속 수행자 상태를 나누고 정상·실패·귀환·충전·수납·추가 작업의 전이, 이벤트·버전·예약/화물 정산·Writer·공개 경계·검증 기준을 정의했다. Task 9.1만 계약 완료로 변경했으며 전체 Task 93개, 완료 57개, 미완료 36개다. 앞선 완료 56개 기록은 당시 전력 변경 시점의 집계다.

현재 코드·기존 테스트 정의와의 정적 대조 및 문서 링크/집계 검사를 수행했다. 코드·에셋·설정은 변경하지 않았고 Unity 컴파일·테스트·Play Mode·베이킹·Player 빌드·성능 검증은 실행하지 않았다. 정거장·수행자 생성·이동·배터리·충전과 새 실패 이벤트의 실제 Writer/Reader 연결은 해당 후속 Task의 미완료 범위다. 슬롯 수·충전 수치/분담·적재량 초기화 정책은 이번 계약 확정에 포함하지 않는다.

### 2026-10-22 Task 9.2 정거장 등록·정사각형 범위·드론 네트워크

사용자 확정 1A·2A·3A·4A·5A와 단일 Range·정사각형 A안을 구현했다. 자세한 설정/Writer/공개/Fence 계약과 검수·실행 근거는 [정거장 명세](../Specifications/DroneStationNetwork.md)를 따른다. 이번 변경의 최종 Unity 컴파일은 오류 없고 관련 선택 EditMode는 99/99다. 첫 기존 건설 통합 실행의 3개 실패는 옛 fixture 그룹/준비·공급 구성으로 확인해 보완했으며 최종 5/5와 경계 재검수로 해소했다. 실제 Power 통합·드론 이동/충전·수용량/재배치·전체 실행/성능은 후속이다.

Task 9.2만 새로 완료 처리했다. 최상위 Task는 93개, 완료 58개, 미완료 35개이며 부분 구현 12개·계약/진단 기반 2개·문서 대조 일부 1개·나머지 20개다. 이전 57개/36개 등의 기록은 해당 시점 집계다.

### 2026-10-22 Task 9.3.1 드론 DB/생성 초기화

사용자 지시에 따라 Task 9.3의 Identity 전환/수용량 구현은 진행하지 않고 Task 9.3.1만 완료했다. Authoring/V2 SubScene 참조/4종 DB 준비 검증과 EndSimulation 생성 초기화 API, 배터리 최초 상태를 연결했다. 관련 명세/컴포넌트 계약/주석과 후속 선행 조건을 갱신했다. 실제 설정 최대치 로더/출고/수납/이동/충전은 후속이다.

Unity 컴파일 오류 없음, 관련 선택 EditMode 56/56(실패/생략/불확정 0), 실제 저장 SubScene의 격리 Baker probe에서 드론 DB1/Ready1/Fatal0과 생성 원형/초기 상태를 확인했다. 독립 검수 5개 역할에서 지적은 없었다. 검증 범위/한계는 [생성 명세](../Specifications/DroneCreation.md)를 따른다. 최상위 Task는 93개, 완료 59개, 미완료 34개이며 부분 구현 12개/계약/진단 기반 2개/문서 대조 일부 1개/나머지 19개다. 앞선 집계는 해당 시점 기록으로 유지한다.

### 2026-10-22 Task 9.3 Identity/정거장 보관

확정 정책에 따라 같은 Entity의 Activate/Dock/Store, 전용 5슬롯과 일반 공간 공유, 벨트 드론 입고/출고 제한 및 일반 FIFO, 공통 적재량/최대 배터리 초기화를 구현했다. EndSimulation 공개와 기존 작업/예약 소유자를 유지한다. 독립 6개 역할 검수와 초기화/guard/경계 집중 재검수 지적을 해소했다. 자세한 Writer/가시성/검증 근거는 [Identity/보관 명세](../Specifications/DroneIdentityAndStationStorage.md)를 따른다.

최종 컴파일 오류 없음, 관련 선택 EditMode 340/340, 실제 저장 SubScene의 격리 Baker/제품 생성/동일 Entity 전환을 확인했다. 실제 귀환 목적지 선택/이동/충전/Player/성능은 후속이다. Task 9.3만 새로 완료 처리하여 총93개/완료60개/미완료33개다. 미완료 분류는 부분 구현12개/계약 및 진단 기반2개/문서 대조 일부1개/나머지18개이며 앞선 집계는 해당 시점 기록으로 보존한다.

### 2026-10-24 Task 문서 전체 소스/정책 대조

Phase 0~10의 최상위 93개 Task, 하위 작업과 보완 검증 기록을 읽고 현재 HEAD 5e8671f의 관련 소스/확정 명세와 대조했다. Preparation/Power와 네 공개 경계, 현재 State/Decision 필드와 Writer, 배치 접수 순번/부분 승인, 건설의 제거된 초기 구현, 전력 EndPower 공개, 완료된 드론 생성/정거장/전환/용량 초기화를 본문에 반영했다. 수동 숫자 드론 작업 우선순위는 기획 제외로 정리했고 UI 요구에서도 제거했다. Task 9.4의 미승인 권장안은 결정 필요 사항으로 유지했다.

Task 9.3 초기 구현의 340/340과 후속 Job 분리의 119/119는 서로 다른 당시 실행 기록이다. 후속 Job 분리는 병렬 Burst Decision, 단일 Burst Reservation, 데이터 Job/관리형 표시 기록 분리와 EndSimulation 공개를 검증했다. 상세 범위/격리 Baker의 RenderMeshArray 한계/5개 역할 검수는 [Identity/정거장 보관 명세](../Specifications/DroneIdentityAndStationStorage.md#검증-상태)를 따른다.

이번 변경은 Task 문서만 수정한 정적 대조다. 관련 소스/기존 테스트 정의를 확인했지만 모든 코드/과거 실행 로그를 재감사하거나 Unity 컴파일/테스트/Play Mode/Player/성능 검증을 재실행하지 않았다. 완료 체크는 총93개/완료60개/미완료33개로 보존했다. 현재 설명과 과거 구현/검증을 분리하고 링크/Task ID/집계/변경 범위를 검사했다.

### 2026-10-24 Task 9.4 생성/유휴 취소 요청

확정 정책으로 현재 공급/제한된 회수의 Create/Cancel, 명시적 결과, 접수 순서와 중복 작업 반환, 자동 재생성 차단/해제를 구현했다. 수동 우선순위/일시 중단/재개는 제외했고 진행 중 취소는 Busy로 거부하여 Task 9.15에 남겼다. 기존 작업/예약/실물 소유자와 EndSimulation을 재사용했다.

Unity 컴파일과 관련 선택 EditMode 155/155은 이번 구현의 별도 기록이다. 과거 340/340과 119/119에 합산하지 않는다. 상세 Writer/제어 원본/Busy/ECB 결과 계약과 검증 한계는 [작업 요청 명세](../Specifications/DroneTaskRequests.md)를 따른다. Task 9.4만 완료하여 총93개/완료61개/미완료32개다. 남은 분류는 부분 구현11개/계약 및 진단 기반2개/문서 대조 일부1개/나머지18개이며 앞선 집계는 당시 기록으로 보존한다.


### 2026-10-27 Task 9.5 일반 운반 계획과 네트워크 필터

확정한 1A/2A/3A/4A/수정 5A/6A/7A로 일반 반입/반출의 양수 일회성 요청/요구/계획, 현재 위치 네트워크와 회전 footprint 일부 겹침, 이번 틱 정거장 대표/범위 소비를 구현했다. 일반 운반은 기존 공급/회수 배정 후보와 분리하며 실제 중재/배차/인계는 9.6~9.12, 실제 경로 평가 Producer와 에너지/충전 경유는 9.10에 남긴다. 망 변화만으로 기존 운송을 취소하지 않는다.

해당 작업본의 Unity 컴파일 오류 없음과 최신 runtime/Editor DLL, 관련 선택 EditMode의 최신 고유 사례 135/135(실패/생략/불확정 0)을 확인했다. 초기 Decision/Execution/StateApply/컴포넌트/guard/경계 6역할 검수의 망 밖 안전 방출 목표 허용 P2는 기존 fixture 확장으로 1건 실패를 재현한 후 수정했다. 색인 표 P3도 정리하고 Decision/guard/경계 v2 재검수에서 해소와 추가 지적 없음을 확인했다. 실제 비행/충전/Play Mode/Player/성능은 미수행이다. 상세 범위와 후속 책임은 [작업 계획 명세](../Specifications/DroneTaskPlanning.md)를 따른다.

Task 9.5만 완료하여 총93개/완료62개/미완료31개다. 남은 분류는 부분 구현10개/계약 및 진단 기반2개/문서 대조 일부1개/나머지18개이며 이전 집계와 검증은 당시 기록으로 보존한다.


### 2026-10-27 Task 9.5 추가 Play Mode 검증

사용자 요청으로 창이 있는 Unity Editor의 V2 Test Scene/Default World에서 제품 생성/공통 작업 요청/실제 게임 그룹의 일반 운반 계획과 중복/목표량/재고 보존, 정거장 비활성/복구, 유휴 취소를 확인했다. 프레임 18,972→62,186과 World 시간 199.562→669.311초의 진행을 확인했으며 실행/종료 오류와 Fatal은 0건이다. Lookup 생성 위치에 대한 기존 경로의 성능 권고 경고 7건을 기록했다.

관측 자격/경로 결과는 명시적 검증 입력이며, 일부 footprint는 실제 망과 일시 geometry 프로브의 판정 확인이다. 실제 자동 비행/경로 계산/충전/입력 UI/Player/성능 검증으로 확대하지 않는다. Play 종료 후 장면/카메라 원상 복원을 확인했고 게임 소스/장면 에셋은 수정하지 않았다. 상세 범위는 [작업 계획 명세](../Specifications/DroneTaskPlanning.md)의 추가 Play Mode 절을 따른다. EditMode 135/135와 별도 기록하며 Task 완료 체크/집계는 총93개/완료62개/미완료31개로 유지한다.

### 2026-10-28 Task 9.6 일반 운반 목표량 중재/정산 계약

확정 1A/2A/3A/4A로 작업 내 다중 드론 수량 중재, 미인계 반환/재계획, 단일 소유 확보 기록 인계/부분 반환/실제 보관 성공량 정산 API를 구현했다. 일반 운반 완료량은 픽업에서 증가하지 않고 한 작업에만 귀속한다. 기존 현장 예약/공급 및 회수 Publish와 EndSimulation 경계를 유지하며 재고/공간 영속 예약은 추가하지 않았다. 자동 선택/실제 배차/실제 수집과 납품/활성 취소는 후속 Task에 남긴다.

C# 컴파일/Editor 준비/최신 어셈블리와 관련 선택 EditMode 142/142(실패/생략/불확정 0)을 확인했다. 독립 5역할 검수의 P3 세 원인을 수정했다. 기존 정거장 OnCreate의 Burst BC1028도 같은 RO/RW 구성의 QueryBuilder로 수정했다. 전체 Burst AOT/Player/Play Mode/성능 성공을 주장하지 않는다. 상세 Writer/소비/검증 대역의 범위는 [일반 운반 확보 명세](../Specifications/DroneTransportReservations.md)를 따른다.

Task 9.6만 새로 완료 처리하여 총93개/완료63개/미완료30개다. 남은 분류는 부분 구현9개/계약 및 진단 기반2개/문서 대조 일부1개/나머지18개이며 이전 집계와 실행 기록은 당시 범위로 보존한다.
### 2026-10-28 Task 9.7 일반 운반 종료/해제/무효화

확정 1A/2A로 목표 달성의 다음 Decision 완료 의도, Lifecycle 최신 재검사/Closed 및 참조 정리 뒤 EndSimulation 삭제를 연결했다. 무효/고아 인계 확보량은 기존 미인계 승인과 함께 Reservation이 반환하며, 완료량/화물은 보존한다. 반환 예정량을 같은 틱 계획에 반영하고 미인계 승인은 취소 Busy에서 제외했다. 실제 배차/납품/중단 Producer는 후속 Task에 남긴다.

C# 컴파일 오류 없음/최신 runtime 및 Editor 어셈블리/Editor ready와 관련 선택 EditMode 147/147(실패/생략/불확정 0)을 확인했다. 6역할 독립 검수에서 지적은 없었다. 테스트의 배차/납품은 후속 소비자 대역이며 자동 비행/도착/Play Mode/Player/성능 증거가 아니다. Pipeline의 HTTP 요청 연결 종료 오류 2건은 별도로 기록했다.

Task 9.7만 완료해 총93개/완료64개/미완료29개다. 남은 분류는 부분 구현8개/계약 및 진단 기반2개/문서 대조 일부1개/나머지18개이며 과거 집계와 검증은 당시 기록으로 보존한다.
### 2026-10-28 Task 9.7 커밋 전 검수 보완

재배정 공개 뒤 정산된 과거 운반 확보 기록이 닫힌 원래 root로 새 이동을 다시 무효화하는 P2와 동일 호출의 Task 검증 중복 P3를 수정했다. 기존 적재 대상 소멸 테스트를 대체 경로 평가/공개/다음 틱까지 확장해 수정 전 2사례 중 1건 실패를 재현했다. 새 배정과 같은 EndSimulation에 0 기록만 제거하고 동일 Task 검증을 지역 값으로 재사용한다. 양수 확보량의 정산과 Lifecycle 최신 검사는 유지한다.

수정 후 집중 회귀 2/2, 최신 관련 선택 EditMode 147/147(실패/생략/불확정 0), C# 재컴파일 오류 없음과 어셈블리 최신성을 확인했다. StateApply/guard/컴포넌트/경계 집중 검수에서 두 지적 해소를 확인하고, 추가 가독성/주석 독립 검수에서도 지적이 없었다. 콘솔 오류 0건/기존 경고 213건을 보존한다. 이전 실행과 합산하지 않으며 실제 자동 배차/비행/납품/Play Mode/Player/성능 증거로 확대하지 않는다. 완료 체크/집계는 총93개/완료64개/미완료29개로 유지한다.

### 2026-11-01 Task 10A.1 연구 정의/상태 데이터 완료

확정한 1A/2A/3A로 건물 초기 해금/필요 연구는 기존 BuildingConfig를 재사용하고, ResearchConfig의 중복 초기 건물 목록을 제거/거부한다. 초기 레시피/정의/선행/재료/보상은 전체 검증 뒤 World 단일 Registry에 한 번 게시한다. 전역 선택/진척도와 개별 연구건물 로컬 주기 원본을 구분하고 기존 공통 생성의 EndBuilding에 빈 로컬 상태를 부착한다. 네 성능 키/유한 양수 보너스는 정의/검증만 지원하며 임시 연구 4개를 유지한다.

독립 Initialization/Component/Guard/Boundary/Readability/Comment 검수에서 사전 등록 상태의 완료/활성 모순 누락 1건을 수용했다. 수정 전 네 사례가 기존 Registry를 잘못 승인하는 것을 재현했고, 완료 임계값 동치/활성 미완료/모든 선행 완료를 검사하여 원본 보존/Fatal로 수정했다. 유효한 초과 진척도와 완료 선행이 있는 활성 연구는 보존한다. 해당 수정의 집중 재검수에서 추가 지적이 없었다. 설정 검증은 Luna/xhigh, 가독성은 GPT-6.1 Terra/xhigh, 경계 통합은 GPT-6.1 Sol/xhigh의 해당 역할로 수행했다.

최종 C# 컴파일 오류 없음/런타임 및 Editor DLL 최신성/Editor ready와 관련 연구 52/52, 이번 작업의 공통 Lifecycle 11/11와 Bootstrap 27/27 통과를 확인했다. 서로 다른 세 클래스 90사례이며 수정 전 4실패와 반복 실행한 연구 46사례를 통과 집계에 더하지 않는다. 마지막 수정은 사전 등록 검증/회귀만 변경했으므로 공통 생성이 바뀌지 않은 Lifecycle/Bootstrap 실행 근거를 유지했다. 결과와 frozen manifest/수정 전 재현은 `Logs/Codex/Task10A1/`에 보존한다. 기존 검증 래퍼의 CompileOnly 선택/구형 테스트 명령 제한은 개별 최신 CLI 경로로 우회했으며 도구 파일은 수정하지 않았다.

Task 10A.1만 완료해 총93개/완료80개/미완료13개다. 실제 연구 선택/진행/전력/완료 보상은 10A.2~10A.4, UI는 10B.4에 남긴다. Play Mode/Player/전체 Burst AOT/성능은 실행하지 않았으며 실제 연구 작동 증거로 확대하지 않는다. Unity Editor는 종료하지 않았다.

### 2026-11-01 Task 10A.1 커밋 검수 보완

티어별 독립 RequiredResearch를 같은 종류의 충돌로 거부하던 검사를 제거했다. 종류와 해당 연구 ID에 맞는 행이 있는지 확인하고 모든 행의 역방향 참조 검사는 유지한다. 다른 연구를 쓰는 두 티어/같은 연구를 쓰는 두 티어는 게시하고, 연구 정의 누락/해금 보상 누락인 티어는 거부하는 회귀를 추가했다. 제품 JSON의 임시 4연구/1티어 수치는 변경하지 않았다.

활성 ID가 없더라도 완료된 각 연구의 모든 선행 완료를 검사한다. 활성 연구와 완료 원본은 동일한 선행 검사 함수를 사용하며, 모순 상태를 보정하지 않고 원본 보존/Fatal로 처리한다. coal_power 완료/material_processing 미완료의 거부와 선행까지 완료된 비활성 원본 보존을 검사한다. 실제 연구 선택/진행/완료 Writer와 새 보상 상태는 추가하지 않았다.

수정 전 확장된 연구 테스트 58사례에서 56통과/위 두 회귀 2실패를 확인했고, 수정 후 Unity C# 컴파일 오류 없음과 최신 관련 EditMode 58/58(실패/생략/불확정0), Editor ready/비컴파일/비리로드를 확인했다. 수정 전 실패와 앞선 52사례 통과를 새 통계에 합산하지 않는다. 실행 근거/고정 버전은 `Logs/Codex/Task10A1/CommitReviewFix/`에 보존한다. 기존 공통 생성/Bootstrap 코드는 그대로이므로 앞선 11/11 및 27/27 실행 기록은 재실행한 것으로 보고하지 않는다. 완료 체크와 집계93/80/13은 유지하며 Play/Player/AOT/성능은 수행하지 않는다.

### 2026-11-01 Task 10A.2 연구 선택/변경 및 전역 상태 완료

확정1A로 연구 선택 요청을 World 접수 순서대로 모두 처리한다. 접수 API가 순번을 부여하고 Command의 단일 Burst Job이 등록 ID/미완료/모든 선행 완료를 확인한다. 정상 거부는 이전 유효 선택을 보존하고 동일 연구 재선택은 무변경이다. A→B→A는 실제 변경 이력을 유지하여 건물별 주기를 초기화한다. 연구 예약 대기열/자동 다음 연구/선택 해제나 중단 기능은 추가하지 않았다.

최종 활성 ID/Disabled 포함 모든 로컬 주기 초기화/요청 소비/개별 결과는 같은 EndCommand에 공개한다. 전역 ID별 진척도/완료/정의와 아이템/Owner는 변경하지 않는다. 요청 사이에 연구를 진행하지 않으므로 초기화 기록은 배치당 한 번이며 이후 같은 틱 Preparation부터 최종 선택을 사용한다. 공개 전 결과 소비는 대기하고 외부 TryConsumeResult가 공개된 결과를 한 번 반환하면서 엔티티를 제거한다. 두 비동기 목록의 준비/처리/해제를 의존성 및 ECB Producer에 연결했다.

최신 C# 컴파일 오류 없음/런타임 및 테스트 DLL 최신성/Editor ready를 확인했다. 실제 접수 API/Command Job/EndCommand를 사용하는 선택 EditMode15/15와 기존 연구 설정58/58을 실행해 총73개의 서로 다른 사례가 통과했다. 실패/생략/불확정은0이며 이전 Task의 반복 실행 건수를 더하지 않았다. Command/Component/Guard/Boundary/Readability/Comment 독립 검수에서 추가 지적이 없었고 고정10개 파일의 해시는 검수 전후 일치했다. 가독성 역할은 GPT-6.1 Terra/xhigh, 경계는 GPT-6.1 Sol/xhigh, 나머지는 Luna/xhigh 설정으로 호출했다. 상세 버전/실행 원본은 `Logs/Codex/Task10A2/`에 보존한다.

Task 10A.2만 새로 완료해 총93개/완료81개/미완료12개다. 주기/진척도/완료 상태와 보관 실물은 통제된 테스트 입력이므로 실제 연구 재료 선소비/전력/주기 진행/완료 보상/제품 UI 증거가 아니다. 실제 진행은10A.3, 완료/보상은10A.4, UI는10B.4에 남긴다. Play/Player/전체 AOT/성능은 실행하지 않았고 Unity Editor는 종료하지 않았다. 커밋은 수행하지 않았다.

### 2026-11-01 Task 10A.3 연구 재료/전력 진행과 내부 회수 완료

사용자 확정1A/3A/4A와 수정된 내부 회수 정책을 구현했다. 연구 재료는 벨트로만 입고하고 현재 품목별2주기 한도를 기존 Reservation의 같은 틱 승인량까지 적용한다. 전체 정의의 품목별 최대량을 물리 고정 슬롯으로 구성해 선택 변경으로 Stored 슬롯을 이동하지 않는다. 준비/공급 반영 결정/원자적 선소비와 틱당 최대 한 주기 실행/기여 결과/전역 double 합계를 분리한다. 최소 완료/활성 해제/Disabled 포함 전체 주기 정리/결과 소비는 같은 EndBuilding에 공개하고 초과 진척도를 보존한다. 실제 해금/성능 보상/보상 1회 적용은10A.4에 남긴다.

불필요/초과 실물은 건물 안에서 소유권을 유지하며 회수 대기로 분류한다. 모두 반출될 때까지 신규 입고/새 주기 착수를 막고, 이미 진행 중인 유효 주기와 전력0의 시간/재료는 보존한다. 연구건물에 일반 저장소/납품 대상/공사 공급원 자격을 주지 않고 기존 StorageExport의 연구 출발 부분집합만 확장한다. 실제 자동 출고/경로/이동/픽업/납품/수량 확보/EndSimulation 정산을 재사용하며 유용 재료를 수동 반출하지 않는다. 신규 목표는 회수 대기량 안에서만 허용하고 취소/명시 재생성을 보존한다. 기존 유효/같은 틱 선행 root는 이동 중 재고0이나 다른 양수 수량 재접수에도 Existing/최초 목표량을 유지한다.

독립 검수는 두 초기 검수 묶음과 추가 Command 검수, 수정부 집중 재검수로 나눠 해당되는13역할을 수행했으며 동시 실행은 최대6개였다. Phase/초기화/컴포넌트/불변식/guard/가독성/주석과 직접 소비자를 확인했다. P2 두 건 중 Boundary의 동일 EndBuilding 철거 삭제와 완료 정리 순서는 ResearchProgressApply의 명시적 UpdateBefore로 고정했다. 추가 회귀2변형은 수정 전 기본 정렬에서도 통과해 red재현은 아니며 수정 후 공개 동작 회귀다. 다른 P2인 이동 중 기존 회수 root 재접수의 Rejected 문제는 실제 픽업 뒤 기대Existing/실제Rejected로 실패를 재현하고 신규 생성 수량 상한을 기존/선행 root 검색 뒤로 옮겨 수정했다. 가독성의 필터 명명/존재 guard 분리/새 guard 중괄호 P3 세 건도 동작을 유지해 정리했다. 필요한 수정부 재검수에서 추가 지적이 없었다.

최종 C# 컴파일은 completed/failedfalse/errors없음/compilationFailedfalse이며 관련 고유 EditMode245개가 통과했다. 연구90/인계40/계획14/요청30/귀환15/전력26/저장 Decision7/저장 Ownership4/철거19의 중복 없는 사례다. 마지막 기능 수정 뒤 실제 연구 통합5/요청30/계획14를 재실행했고, 다른 변경 없는 역할의 동작 검증은 이전 같은 작업 버전 근거를 유지했다. 중복 실행/이전 실패/fixture 조정 실패를 통과 수치에 합산하지 않는다. 고정32파일과 버전별 원본/재현/검수근거는 `Logs/Codex/Task10A3/`에 보존한다.

통합 입력의 설정/프리팹/초기 실물은 통제돼 있고 제품 GameSimulation의 실제 연구/Power/연료/벨트/드론 인계를 실행한다. 저장 장면/Baker/제품 UI/Play/Player/전체 AOT/성능 검증은 아니다. 최종 Editor 조회는 컴파일/리로드 중이 아니며 Play가 일시정지된 상태였다. 이 작업에서 Play 전환/종료를 실행하지 않았고 현재 상태를 유지했다. Task10A.3만 완료해 총93개/완료82개/미완료11개이며 커밋은 하지 않았다.

### 2026-11-02 Task 10A.4 완료 보상/해금/속도 소비 완료

사용자 확정1A는 속도 보상에도 정격 소비 전력/이미 배정된 소비를 유지하고, 2A는 가능한 전체 양수 보너스를 합친 벨트 최종 속도가7.5를 넘는 설정을 게시 전에 거부한다. 임시 연구4개의 제품 보상 데이터는 변경하지 않았고 지원 키 MiningSpeed/CraftingSpeed/BeltSpeed/ResearchSpeed는 테스트용 설정으로 검증했다.

완료 Apply는 미완료에서 완료로 바뀐 때만 진척도/해금/전역 보너스/활성 해제/전체 주기 정리를 같은 EndBuilding에 기록한다. BuildingConfig의 기본 속도는 보존하고 ResearchStatBonuses를 별도로 둔다. RecipeConfigElement.IsUnlocked는 초기 목록/완료 원본과 완료 전환에서 게시하며 명령의 잠긴 선택은 기존 진행도/재료/필터를 변경하지 않는다. 배치의 기존 권위 검사는 해금 상태를 계속 읽는다. 다른 티어의 RequiredResearch는 유지하고 직접 Spawn/부트스트랩/공사 완료의 기존 경로는 변경하지 않았다.

Miner/Crafter Execution, Research Preparation, Belt Decision은 기존 기본 속도와 현재 전역 합계로 계산한다. 진행 중 주기의 진행도/재료와 기존 완료량/출력/전력 한도는 보존하고 다음 틱부터 새 속도를 쓴다. 기존/신규 건물을 다시 패치하거나 벨트 공간 인덱스에 보너스를 중복 저장하지 않는다. 유효한 사전 등록 완료 상태는 진척도를 보존하며 효과를0부터 재구성하여 중복 누적하지 않는다.

독립 검수는 Initialization/Command/Execution/Boundary/Readability/Comment/Component/Guard8역할을 최대6개씩 나눠 수행했다. 관련 Preparation/Decision 소비 경계는 Execution/Boundary에서 함께 확인했고 예약/공간 인덱스 Writer와 Fence는 변경하지 않았다. 새 helper Allman 블록, 최대 가능 속도의 명명, 새 Registry와 사전 등록 진행도/실제 연구 수요/벨트 최종 속도/해금 Writer 설명을 정리했다. 실행 결함 없는 설명 지적은 P3로 분류해 수정했고 전체 코드를 불필요하게 재검수하지 않고 수정 경계만 v2로 재확인했다.

추가 경계P2는 base5에 float0.1+0.2+0.2 보상을 더했을 때 double 중간값7.500000037이지만 실제 float속도7.5인 정상 설정을 거부하던 문제다. 수정 전 실제 게시 회귀3건 중1건 실패를 확인했고, double 유한/float범위 검사를 유지한 뒤 상한 비교만 실제 float속도와 일치시켰다. epsilon/clamp를 추가하지 않았다. 수정 후 Research100/100에서 경계 허용/실제 초과 거부가 함께 통과했다.

최신 컴파일은 completed/failedfalse/errors없음/compilationFailedfalse이며 runtime/Editor DLL 최신성을 확인했다. 관련 그룹은 Research100/100, 제작52/52, 벨트8/8, 채굴5/5, 배치24/24, 전력26/26, 실제 제작/벨트/드론 운반1/1이며 중복을 제외한 고유215/215(실패/생략/불확정0)이다. 마지막 로더 경계 수정 이후 연구100을 재실행하고 변경되지 않은 다른 경로의 같은 동작 근거는 유지했다. 이전 Task 통계와 합산하지 않는다. 실행 중 전체 드론 필터에 포함됐던 장시간10/50/100대 부하 묶음은 범위 과다로 취소 확인했고 통과 집계/성능 근거에서 제외했다. 직접 관련된 실제 운반1사례를 별도로 실행했다.

설정/초기 실물/일부 완료 기여와 공급은 통제된 테스트 입력이다. 실제 전체 GameSimulation의 석탄 전력/연구/보상/잠긴 배치 거부와 해금 후 승인/다음 틱 속도 및 고정 정격 수요를 별도로 확인했고 실제 제작/벨트/운반도 실행했다. 저장 장면/Baker/UI/Play/Player/전체AOT/성능 인수 검증은 아니다. 콘솔에는 부정 설정 테스트 등의 기존/기대 로그가 남으므로 콘솔 오류0을 주장하지 않는다. 최종 Editor는 비컴파일/비리로드의 Play일시정지 상태였고 Play 전환이나 Editor 종료를 실행하지 않았다.

Task10A.4만 새로 완료해 총93개/완료83개/미완료10개다. UI는10B.2~10B.4, 실제 저장 장면/제품 시작 및 인수 검증은10C에 남긴다. 기존 Git 제외 문서/테스트/도구/로그 정책을 유지했으며 커밋/푸시는 하지 않았다. 원본 결과와 버전 고정 근거는 Logs/Codex/Task10A4에 보존한다.
### 2026-11-02 Task 10B.1 실행 중 설정 구조와 입력 경계 보완

사용자1A로 기존 이동8/가속2배/휠감도1/직교크기2~20과 저장 장면 시작크기5를 유지한다. 향후 설정 화면에서 키/값을 바꿀 수 있도록 CameraMovementSettings/WorldInputSettings와 안정된 binding ID 기반 키 override, 현재 스냅샷/바인딩 설명 조회/검증 후 적용 API를 연결했다. 원본 Input Actions와 저장된 메인 장면은 변경하지 않았으며 실제 설정 UI/파일 저장/재시작 복원/후속 명령 단축키는 후속이다.

전체 스냅샷은 수치와 배열 복사본으로 검증하고 컨트롤러의 비공개 Action 복제본만 준비한다. 잘못된 값은 현재 설정/입력을 보존해 정상 거부한다. 준비 전/비활성 대상은 키 프로필을 기억하고 수치를 반영하며 OnEnable이 단일 소유 Action을 만든다. 정상 적용은 입력을 취소하고 적용 이전 클릭 전이를 현재 처리의 차단 이력으로 폐기한다. 후보 Enable의 공개 동기 콜백이 입력 수명/기존 소유자를 바꾸면 인계하지 않고 후보를 정리하며 외부 비활성화는 되돌리지 않는다. 원본 에셋/다른 컨트롤러와 공유 InputSettings 수명은 유지한다.

독립 검수는 Initialization/Boundary/Guard/Readability/Comment5역할을 사용하고 실제 변경 경계만 재검수했다. 설정 직전 press+release 재접수와 준비 전 활성 대상의 조기 소유는 기존 통합2사례를 보완해 수정 전11개 중2개 실패로 확인했다. 후보 Enable 콜백 중 실제 비활성화 인계는 추가 집중1사례의 수정 전1개 실패로 확인했다. 제어된 Mono lifecycle 콜백/실제 Input System ActionEnabled를 사용했으며 Player Awake 순서/물리적 누수 실행으로 확대하지 않는다. guard 분리와 설명 범위도 정리했다.

수정 후 WorldInputPipelineTests12/12 통과(실패/생략/불확정0)와 Unity 컴파일 오류 없음을 확인했다. 기존6사례의 UI 차단/취소/좌표/카메라 검증에 실행 중 키와 실제 수치 적용, 실패 보존, 스냅샷 분리, 비활성 적용/재활성화 유지, 두 실제 컨트롤러 독립성, 동기 콜백 뒤 후보 정리를 추가했다. 마지막 XML 주석 보완은 동작을 바꾸지 않으며 별도 컴파일을 확인한다. 과거6/6 및 Play Mode 기록과 합산하지 않는다.

새 검증은 EditMode의 공식 가상 입력과 카메라/UI/컨트롤러 코드 실행이다. 실제 설정 화면/파일 저장/Player/IL2CPP/전체 EditMode/성능/사용자 조작감 검증은 아니다. 이번 작업에서 Play Mode를 시작하지 않았고 Editor를 종료하지 않는다. 사용자는 V2 Test Scene에서 실제 WASD/방향키/Shift/휠과 창 전환 후 복귀를 직접 확인했고 문제없다고 응답했다. 이는 사용자 수동 확인이며 AI가 새 Play 검증을 실행했다는 뜻은 아니다. Task10B.1만 새로 완료해 현재 총93개/완료84개/미완료9개다. 커밋/푸시는 하지 않았다. 원본 실행/검수 근거는 Logs/Codex/Task10B1Settings에 보존한다.
### 2026-11-02 건설 입력/미리보기 자동 검증과 수동 확인 대기

확정1A/2A/3A/4A/5B/6A/7B로 Task10B.2의 선택 바/직선 Strict 배치/부분 footprint 복사/회전/현장 취소/범위 철거와 단발 회수/설정 복사/붙여넣기를 연결했다. 신규 Construction Input Actions와 기존 설정 API를 사용하며 원래2개 맵의 Action/binding ID 변경은0이다. V2 메인 장면의 Main Camera에 도구/미리보기/선택 바를 Editor API로 추가하고 장면 저장을 확인했다. 다른 장면/SubScene은 변경하지 않았다.

초기 검증 단계에서 C# 컴파일 오류 없음과 관련 EditMode59/59(실패/생략/불확정0)를 확인했다. ConstructionToolTests9, WorldInputPipelineTests13, 기존 Placement24/Completion8/Cancel3/RecipeChange2다. 초기 범위 테스트의 불완전한 벨트 fixture를 공통 Spawn으로 수정했고 가상 키보드에서 숫자 슬롯0으로 실패한 문제는 실제 Keyboard 컨트롤 경로1~9/0으로 고쳐 입력13/13을 재확인했다. 이전 실패/중간 성공은 해당 단계59개에 합산하지 않는다. 마지막 UI 라벨/블록 형식 변경 이후 컴파일을 확인했으며 해당 변경은 기존 배치/완공/취소/레시피 실행을 변경하지 않아 이미 통과한 관련 결과를 유지한다.

초기 독립 검수는 Command/Apply/Boundary/Readability/Comment/Documentation6역할로 수행했다. 경계 P2 세 건(같은 갱신 해제/새 누름, UI 결과 소비 누락, Blueprint 눌림 anchor)과 guard 분리/수명 주석을 수정했다. Command의 현장 붙여넣기 질문은 기존 완공 건물 설정 요청 범위로 명확히 했으며 현장 설정 변경 Writer를 추가하지 않았다. 입력 두 회귀는 수정 전11개 중9통과/2실패를 실제 재현했고 수정 후 새 결과 수명 회귀를 포함한 ConstructionToolTests12/12를 확인했다. 자기 결과 소비는 UI 비활성/기본 World 교체 후에도 해당 World가 공개된 자기 결과만 정리하고 미공개 요청/다른 외부 결과를 보존한다. 관련 최신 유효 결과는12+13+24+8+3+2=62/62다. 이전59개/실패/중간 실행은 새 통계에 누적하지 않는다. 직접 수정된 입력/결과 수명/가독성/주석/문서를 재검수했다. 이후 사용자가 직접 검증하고 Computer Use보다 Unity MCP 입력/화면 기능을 사용하도록 지시하여 실제 Play 검증을 추가했다. 자동 입력은 공식 가상 장치와 제어된 프레임/World이며 실제 제품 UI/물리 입력/Play/Player/전체 AOT/성능의 증거가 아니다. 이 문단의 대기 집계는 Play 확인 전 단계였다. 아래 최종 기록에서 Task10B.2만 새로 완료했다. 원본 근거는 Logs/Codex/Task10B2에 보존한다. 커밋/푸시와 Editor 종료는 수행하지 않는다.

### 2026-11-02 Task 10B.2 실제 Play 확인과 완료 반영

사용자 지시에 따라 Unity MCP의 프로젝트 명령 연결로 실제 V2 Test Scene/저장된 Baker/Bootstrap/제품 GameSimulation을 실행했다. UI 포함 capture game_view(source=screen)로 실제 표시와 원본 ECS를 대조했다. 처음 실제 화면에서 선택 바가 상단에 붙는 문제를 확인했고 UIDocument 루트를 전체 화면으로 stretch하여 하단 배치를 수정했다. 수정 뒤 C# 컴파일 오류 없음과 실제 root1920x1080/bar y986 height82(상단 좌표계)를 확인했다. 기존 입력/완공 등 검증에 영향을 주지 않는 UI 스타일/주석 변경이므로 유효한 관련 EditMode62/62를 유지하며 같은 테스트를 반복하지 않았다.

실제 Play에서 버튼 클릭/숫자 슬롯 선택 및 재선택 해제, R 방향, 드래그 해제 전 미접수와 해제 후3개 생성/완공, Ctrl+C3개 복사/회전/눌림 anchor 배치, 우클릭 모드 해제 후 일반 철거, Delete 범위 철거, UI에서 시작한 드래그의 월드 배치 차단, 기존 점유를 가로지르는 Strict 전체 거부, Shift 설정 복사/완공 Storage 붙여넣기를 확인했다. 실제 현장은 입력만18프레임 순서로 접수해 생성1/모드 해제 후 유지1/두 번째 우클릭 후0, 같은 위치 완공0을 확인했다. UI 요청 결과 소유 표식은 처리 후0/Fatal0이었다. 비기본 필터/레시피 전달과 범위 바닥 회수의 대상 선택은 앞선 EditMode의 별도 근거다.

Pipeline 내장 simulate_key/pointer는 InputSystem.Update를 즉시 호출하여 LateUpdate 입력의 프레임 경계를 건너뛰는 제약이 있었다. 버튼 클릭에는 내장 pointer를 사용했고 제스처/키는 같은 Unity MCP의 script eval_file에서 키/마우스 StateEvent를 다음 정상 입력 갱신에 큐잉했다. 컨트롤러 메서드 직접 호출/가짜 관측/실물 주입/설정 패치 없이 실제 PlayerLoop를 거쳤다. 이는 MCP 합성 입력의 실제 Play 검증이며 물리 키보드/마우스 사용자 인수/OS 창 전환/Player 빌드/전체 AOT/성능을 뜻하지 않는다. Editor pane 전환은 Application.isFocused=true를 유지해 포커스 상실 사례를 실행하지 못했으며 기존 EditMode 포커스 취소 근거와 구분한다. 콘솔 누적 버퍼의 이전 컴파일/음수 테스트/Pipeline 오류는 삭제하지 않았고 최신 콘솔 groundTruth 오류0/기존 경고19 및 컴파일 실패false를 확인했다.

Task10B.2만 새로 완료하여 총93/완료85/미완료8이다. 코드/문서 독립 검수와 수용 수정 근거는 Logs/Codex/Task10B2의 버전별 packet/manifest/결과를 따른다. 최종 Play 증거는 play-mcp-actions.json, play-site-cancel-sequence.txt와 Assets/Logs/Codex/Task10B2의 UI 포함 PNG다. 문서/테스트/도구/로그의 기존 Git 제외 정책과 architecture-v2 브랜치를 유지한다. 커밋/푸시/Editor 종료는 하지 않았고 Play 화면을 유지한다.

### 2026-11-02 Task 10B.2 커밋 검수 P2 세 건 개선

Mouse 재바인딩 건설 Action의 UI 우회는 WorldConstructionPointerFilter가 실제 수행 조합의 Mouse 기여분과 포인터 이벤트 차단 이력을 관찰하도록 수정했다. 전체 UI 차단/화면 밖/World 수명/설정 교체와 해제까지의 Mouse 거부를 유지하며, 순수 Keyboard 대체 조합은 일반 UI 위에서도 허용한다. Input Actions 관찰은 소유 맵 교체/비활성화 때 해제하고 관련 참조도 정리한다. 컨트롤러 단독 비활성 중 선택/범위/이미 발행 중인 프레임 콜백을 거부하여 살아 있는 선택 바가 상태를 다시 만들지 못한다. 거부된 footprint의 끝 셀은 int 덧셈 전에 long으로 검사하고 표현 불가능한 윤곽/화살표는 숨긴다. 실제 배치 거부 경계는 유지한다.

이 개선 단계에서 C# 컴파일 오류 없음과 관련 EditMode28/28(입력15/건설13, 실패/생략/불확정0)을 확인했다. 새 회귀3개는 UI 중클릭 재바인딩/동일 갱신의 UI 닫힘과 이동 이력/Mouse modifier와 Keyboard 대체 조합, 실제 활성 Clickable 콜백 확인 뒤 컨트롤러 단독 비활성/재활성, 한계 좌표 거부 미리보기 숨김과 정상 위치 복귀/요청 미제출을 검사한다. UI 재활성 후 생성되는 트리를 다시 준비하고 NavigationSubmit 대신 실제 Clickable 콜백을 호출해 테스트 전제를 확인했다. 앞선 불완전한 fixture의 실패/중간 성공을 최종 통계에 합산하지 않는다. 수정 전 세 결함의 새 실행 재현은 수행하지 않았으며 검수의 정적 근거와 수정 후 회귀를 구분한다. 변경 없는 배치24/완공8/취소3/레시피2의 유효한 이전 결과를 유지해 당시 관련 유효 묶음은65/65다.

Unity MCP 실제 Play의 정상 입력 갱신에 원시 Mouse 이벤트를 큐잉해 Storage Up이 UI 중클릭/월드로 이동한 Held에서 유지되고, 해제 후 새 월드 누름에서 Right가 됨을 확인했다. 컨트롤러만 끈 상태의 실제 선택 바 클릭은 Mode None/Preview0을 유지하고 재활성화에도 선택이 복원되지 않았다. 초기 보조 Play 시도 중 DefaultWorld가 사라진 관측은 검증으로 채택하지 않았고, 깨끗한 Play 재진입 뒤 World가 계속 존재하는28프레임 시퀀스 결과를 사용했다. 임시 키 설정은 복원했다. int 경계 렌더의 증거는 제어된 EditMode며 물리 장치/OS 창 전환/Player/AOT/성능은 새로 검증하지 않았다.

Task 완료/집계93/85/8과 기존 Git 제외 정책은 유지한다. 실행 원본은 Logs/Codex/Task10B2/fix- 접두 파일과 fix-play-sequence-result.txt를 따른다. 커밋/푸시/Editor 종료는 하지 않는다. 수정부 독립 검수는 별도 고정 manifest/packet을 기준으로 수행한다.

추가 수정부 검수에서 발견한 Held SettingsModifier의 대체 버튼 중첩도 보완했다. UI에서 시작한 중클릭에 재바인딩된 SettingsModifier를 누른 채 Keyboard Shift를 새로 누르면 Button의 값1이 유지되어 performed가 재발행되지 않는다. 이 때문에 마지막 수행 장치만 보던 판정을 누름 edge와 분리하여 Held에는 현재 유효한 버튼을 사용한다. 추가 회귀에서 수정 전 입력15개 중14통과/1실패(Expected Modifier true/actual false)를 확인했고 수정 후15/15와 설정 복사/철거 요청0/Keyboard 해제 후 Mouse 차단 유지까지 확인했다. 이 Held 보완 단계의 입력 결과는 fix-held-green-result.json, 컴파일은 fix-held-green-compile-status.json이다. 건설13개는 변경 없는 렌더/활성 경계의 유효한 앞선 결과를 유지하므로 수정 관련28/28/전체 관련유효65/65 집계는 변하지 않는다. 맵 참조 정리 시 복합 입력 scratch도 비우며 문서의 활성 맵 표와 끝 좌표 주석을 정정했다.

이 마지막 Held 중첩의 새 실행 근거는 EditMode이며 앞선 MCP Play의 UI 중클릭/단독 비활성 시퀀스는 이 중첩 조건의 증거가 아니다. 수정부 경계/가독성/주석/문서 검수를 고정 버전에서 마쳤고 실행 결함 지적은 남지 않았다. 문서 구성 표의 Construction 맵과 연산 순서 주석도 현재 소스에 맞췄다.

### Task 10B.2 추가 P2 두 건 개선

지원하는 합성 <Mouse>/press가 leftButton과 상태만 공유하고 Control 참조는 다르므로, 차단 이력 조회에서 물리 leftButton으로 정규화했다. Mouse 이벤트 없는 UI 표시 변화는 BeginFrame의 현재 버튼 상태도 기존 버튼별 이력 갱신에 전달해 해제까지 suppression을 유지한다. Keyboard 대체 입력/새 월드 누름은 유지하고 새 점유/예약/실물 Writer는 추가하지 않았다. 새 회귀2개는 실제 press 바인딩의 UI 닫힘/이동 동일 갱신, Mouse 이벤트0건의 UI 표시/숨김과 정상 Dynamic 입력 갱신, Copy/SettingsModifier 차단, Keyboard 대체와 해제 후 재접수를 확인한다.

초기 수정 전 재현 실행은17개 중15통과/2실패였다. 이후 무이벤트 UI fixture는 Editor Repaint 뒤에도 실제 Player와 같은 정상 InputSystem.Update를 거치고 실제 포인터가 UI에 덮였는지 및 Mouse 이벤트0건인지 확인하도록 보강했다. 이 보강 뒤의 수정 전 재실행은 하지 않아 최초 실패 기록을 최종 fixture의 동일 조건 red 증거로 확대하지 않는다. 최종 현재 코드에서 컴파일/런타임 및 Editor 어셈블리 최신성을 확인했고 입력17/17과 건설13/13, 총30/30(실패/생략/불확정0)을 통과했다. 새 동작이 바뀌지 않은 나머지 테스트는 이번 실행으로 합산하지 않는다.

동일 Editor에서 다른 작업의 드론1개 결과가 공유 상태 파일을 덮은 응답은 이번 결과에서 제외했다. 이어 활성 Controller 없이 scopeOwners1/ownedSettings 없음/이벤트 병합 방지false가 남은 Editor 상태를 읽어 확인했고, 프로세스 종료나 게임 코드 fallback 없이 표준 스크립트 도메인 리로드로 소유자0을 확인했다. UI fixture의 정상 입력 갱신 전제도 보강했다. 컴파일 중으로 사전 검증이 중단된 실행과 중간 실패도 최종 통계에 포함하지 않는다. 현재 공통 래퍼의 배타 실행/필터별 결과 파일인 Logs/Codex/Task10B2/recheck2-final-verified-v2.json이 최종30개 근거다. 공통 래퍼/다른 작업의 TestSupport/AGENTS 외부 변경은 보존하며 이번 수정 대상에 포함하지 않았다.

두 번째 보완 이후 새 Play/물리 장치/OS 포커스/Player/AOT/성능은 실행하지 않았다. 기존 Play 기록은 해당 이전 버전 근거다. Task 완료/집계93/85/8을 유지하고, 커밋/푸시/Editor 종료는 하지 않는다. 수정부 코드/문서의 독립 검수는 별도 고정 manifest와 결과를 따른다.
