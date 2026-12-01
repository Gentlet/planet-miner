# V2 도메인 검증 이력

각 결과는 당시의 소스, 데이터 구조와 실행 환경에 한정한다. 현재 동작은 해당 도메인 명세를 따른다.

## 드론 통합 검증

### 범위와 기준

사용자 확정 1A/2A를 적용한다. 최대 활성 드론 10/50/100기와 초기 실물 200/1,000/2,000개에서 각각 2,000틱, 고정 간격 0.1초로 실행한다. 정합성/정상 정산을 통과 조건으로 사용하고 시간/메모리는 기록한다. 고정 FPS/틱 시간/메모리 한도나 최적화 성과를 선언하지 않는다.

`DroneFullPipelineTests`와 `FullGameSimulationTestRig`는 `TestSimulationDriver.CreateFullPipeline`을 통해 제품 어셈블리의 실제 GameSimulationGroup 하위 시스템을 UpdateInGroup 관계로 동적으로 선택하고 Unity의 기본 등록/정렬을 사용한다. 2026-11-01 실행 당시에는 94개 시스템으로 Command/EndCommand/Preparation/Power/EndPower/Building/EndBuilding/Drone/EndSimulation/Synchronization을 실행했다. 현재 개수는 해당 실행의 SystemCount로 확인하며 테스트 대역 시스템은 포함하지 않는다.

설정/최소 프리팹 DB와 초기 실물은 통제된 fixture 입력이다. 실제 설정 파일 로드/Baker/장면/시작 지급/UI 검증이 아니다. 공통 Spawn/Placement/Task 요청 API 이후 경로/관측/도착/배정/공급 결과/충전량/완료량을 직접 설정하지 않는다. 등록된 GameSimulation의 공사/이동/인계/연료/생산/수납 시스템이 실제 결과를 작성한다. 기존 `DroneLifecycleIntegrationTests` 6개는 경로/행동 입력을 제공하는 경계 회귀로 유지하고 새 전체 흐름 증거와 구분한다.

### 기능 사례

| 사례 | 실제 경계와 관측 |
| --- | --- |
| 도착 자재와 운반 중 취소 | 실제 1차 납품 3개와 2차 수집 화물 3개가 있는 현장을 취소한다. 도착 실물은 반환되고 같은 적재 Entity는 새 현장으로 인계된다. 새 현장 완공 소비 6개를 전체 Iron 수량에서 반영한다. |
| 최종 납품/완공 전 취소 | EndSimulation에 마지막 납품이 공개된 뒤 다음 Command가 취소하여 Building 완공보다 우선한다. 반환한 같은 Entity를 명시 바닥 회수 요청으로 실제 보관한다. |
| 마지막 저장 공간 경쟁 | 95/100인 단일 슬롯에 두 드론이 일반 반입을 요청한다. 100을 초과하지 않으며 실제 일반 반출 10개가 만든 공간으로 반입 12개가 완료된다. 실물 총량은 일정하다. |
| 적재 중 일반 건물 철거 | 실제 수집 화물을 가진 상태에서 목적지를 철거 요청한다. 화물은 다른 보관처로 정산하고 실제 드론 확인 이후 건물 삭제/환급을 관측한다. 비용 환급 3개는 정상 생성으로 별도 계산한다. |
| 정거장 철거 | 실제 전력/이동/정박/충전/수납으로 같은 드론 Entity를 다른 정거장에 옮긴 뒤 원본 정거장을 제거한다. |
| 제작/벨트/드론 연결 | 제작기가 초기 Ore 8개를 실제 소비하여 Iron 8개를 생성하고 벨트를 거쳐 창고에 입고한다. 자동 드론 운반으로 목적지 보관까지 검증한다. |
| 전력 중단/복구 | 실제 미완충 정박 뒤 발전기를 비활성화한다. 공급 0에서 정박/배터리를 보존하고 발전기 복구 이후 실제 충전과 같은 Entity 수납을 확인한다. |
| 동일 품목의 중복 건설 요구 | 유효한 Iron 요구 행 3개/5개를 그대로 현장에 게시하고 실제 예약/납품/완공으로 8개를 소비한다. 개별 행의 음수/상한과 품목별 예약 합계를 함께 검사한다. |

### 공개 상태 검증

`WorldInvariantValidationSystem`을 매 틱 실행하여 최종 Commit 이후 소유권/보관/정박/공간 인덱스와 미소비 요청의 위반 수를 확인한다. 추가 테스트 관측은 수행자 배정 역참조, 일반 운반 목표/완료/확보량과 개별 및 미공개 확보 합계, 현장 개별/미공개 공급 예약 합계, 도착 슬롯의 재배치 소유자, 공개 정거장 대표의 생존을 확인한다. 같은 현장/품목의 여러 요구 행은 예약량을 합산한 뒤 개별/미공개 공급 예약 합계와 한 번 대조하고 각 행의 음수/상한은 별도로 유지한다. PublicationQueued는 해당 EndSimulation 이후 공개된 개별 예약과 중복 합산하지 않는다.

부하 정산 후 최초 드론 Entity 전원이 보관되고 상위 작업/하위 배정/운반 및 현장 예약이 남지 않는지 확인한다. 정상 제작/건설 소비/철거 환급/석탄 연료 소비는 아이템 유실과 구분한다. 시간이나 할당 메모리 수치만으로 논리적 누수 여부를 판정하지 않는다.

### 부하와 측정 조건

- 초기 실물 수는 드론 N개, 석탄 N개, 나머지 Iron 화물의 합으로 정확히 200/1,000/2,000개다. 드론은 초기 보관 아이템에서 실제 자동 출고하며 최대 활성 수가 10/50/100에 도달해야 한다.
- 전반 1,000틱에는 두 창고 사이에 완료한 화물을 실제 새 반입 요청으로 반복 운반한다. 후반 1,000틱에는 새 요청 없이 마지막 흐름/귀환/충전/수납/참조 정산을 기다린다.
- 부하용 통제 설정은 정거장 footprint 1/일반 슬롯 N+전용 5이며 화물 양 끝에서 1셀 거리의 충전소를 둔다. 이것은 자원이 주어진 반복 실행을 검증할 입력이며 제품 설정이나 배터리/이동 규칙을 변경하지 않는다. 기능 사례는 기존 fixture의 종류별 footprint/저장 수용량을 사용한다.
- 최대 배터리 100, 이동 속도 4, 거리 소비 1, 충전 속도 10/전력 5와 적재량 3은 현재 DroneConfig 초기화를 사용한다. 주 시설의 통제 발전량은 0, 석탄 발전기는 N/20 올림 개수와 정격 100으로 구성해 실제 연료 소비를 강제한다.
- 매 틱 제품 실행/Job 완료/기존 runtime 불변식 검사를 포함한 벽시계 시간을 측정한다. 추가 test assertion과 보고 파일 I/O는 이 틱 시간 밖이다. 중앙값/P95/최댓값을 기록한다. 이는 렌더 프레임 시간이나 Player 성능이 아니다.
- EditMode coroutine은 매 틱 `yield return null`로 Editor에 제어를 돌려 Temp 할당의 프레임 수명을 유지한다. Play Mode는 실행하지 않는다. 30분 timeout은 실행 중단을 감지하는 운영 제한이며 2A의 시간/메모리 성능 합격선을 추가하지 않는다.
- 보고 JSON의 `PeakActiveDrones`는 틱 종료 후 관측한 활성 수의 최댓값이고 `CompletedWaves`는 대상 창고에 전체 화물이 도착한 횟수다. 각 반복의 root 삭제 시점과 같다는 뜻은 아니다. 마지막 drain 이후 작업/배정/예약 제거와 최초 드론 전원 수납은 별도로 확인한다.
- GC 관리 메모리와 Unity 전체 Editor 할당량의 실행 전후를 기록한다. 다른 Editor 작업/컴파일 캐시/GC가 포함될 수 있으므로 Native 누수량이나 Release 메모리 예산으로 해석하지 않는다. 위반 검사 간격은 1이다. 후속 Windows Player 프레임 측정과 검사 ON/OFF 비교는 [Task 10C.3 기준 결과](../architecture%20v2%20plan/V2%20Windows%20Player%20Performance%20Baseline.md)에 기록한다.

### 실행 근거 (2026-11-01)

아래 실행 수치는 최종 수납 assertion 보완 전 버전의 기록이다. 보완한 `AssertSettled`는 드론 품목/저장 소유권/정거장 보관 역할과 소유자 버퍼의 동일 드론 Entity를 직접 확인한다. 이번 보완은 사용자 요청으로 컴파일/테스트/추가 검수를 생략했으며, 기존 66/66을 보완 후 버전의 새 통과 결과로 간주하지 않는다.

Unity 6000.4.11f1의 C# 컴파일은 completed/failed false/errors 없음/compilationFailed false이며 runtime/Editor DLL의 최신성을 확인했다. 신규 기능 8개와 세 규모 부하 3개가 모두 통과했다. 기존 관련 선택 EditMode는 `DroneLifecycleIntegrationTests` 6개/`Phase7EndToEndConstructionPipelineTests` 5개/`DroneChargingTests` 19개/`DroneStationDemolitionTests` 25개로 55/55다. 최종 유효 사례는 중복 실행을 합산하지 않은 66개이며 실패/생략/불확정은 0이다.

| 최대 활성 드론 | 초기 실물 | 틱 | 화물 도착 반복 | 석탄 소비 | 중앙값 ms | P95 ms | 최댓값 ms |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 10 | 200 | 2,000 | 3 | 3 | 9.4830 | 20.9974 | 114.5203 |
| 50 | 1,000 | 2,000 | 3 | 12 | 63.1276 | 84.6881 | 2,878.1999 |
| 100 | 2,000 | 2,000 | 3 | 25 | 183.9049 | 237.3128 | 19,398.7275 |

| 최대 활성 드론 | GC 관리 메모리 전/후 MiB | Unity 전체 Editor 할당 전/후 MiB |
| --- | --- | --- |
| 10 | 1,334.0 / 1,377.5 | 685.0 / 682.1 |
| 50 | 1,382.5 / 1,454.6 | 685.1 / 682.2 |
| 100 | 1,377.5 / 1,454.4 | 685.4 / 683.5 |

측정 PC는 AMD Ryzen 7 5800X/논리 프로세서 16개/RAM 32,693 MB/Windows 11 (10.0.26200)이다. 각 규모는 동일한 시뮬레이션 구성의 별도 Editor 실행 기록이며 Editor/GC/캐시 상태 차이를 포함한다. 시간/메모리 수치에는 합격선을 적용하지 않았고 동일 조건의 성능 개선 전후 비교나 제품 프레임 성능으로 해석하지 않는다.

10/50 측정 뒤 정리한 중괄호/식별자/측정 설명은 해당 항목을 정규화한 Roslyn AST에서 Rig와 부하 본문의 동등성을 확인했다. 현장 품목별 예약 합산 수정은 공사 현장이 없는 부하 구성에서는 경유하지 않는다. 기능 8개와 관련 55개를 확인하고 최종 식별자 정리 뒤 중복 요구/적재 비행 철거 2개를 다시 통과했으며 100 드론 부하는 최종 소스로 재실행했다. [제어 흐름 동등성 기록](../../Logs/Task920/load-control-equivalence.json)과 [실행 요약](../../Logs/Task920/final-load-summary.json)을 보존한다.

이전 동기식 100 드론 실행의 NUnit 기본 timeout과 두 차례 coroutine 실행의 Pipeline 명령 목록 HTTP 응답 오류 로그 중단은 통과로 취급하지 않는다. 서버 재시작 뒤 100 드론 2,000틱을 1/1 통과했고 원본 실패 기록도 `Logs/Task920/`에 보존한다. 검수 중 확인한 중복 품목 요구의 관측 오류는 실제 3+5 건설 사례의 수정 전 실패/수정 후 통과로 확인했다. 게임 runtime 규칙/Writer를 변경하거나 실패 로그를 무시하도록 설정하지 않았다.

### 유지할 한계

배터리가 양수여도 사용 가능한 정거장까지 도달할 수 없으면 현재 계약대로 대기할 수 있다. 초기 단일 충전소 배치에서는 운반 완료 잔량 7.47이 귀환 거리 11보다 작아 대기했으며, 이를 전력 소비 실패로 오인하지 않는다. 정상 종료 부하는 도달 가능한 충전소를 갖춘 입력에서 검증한다. 양수 배터리의 비상 귀환 정책을 임의로 확장하지 않는다.

실제 저장 장면/SubScene/Baker/시작 지급/자동 시작/입력/UI/Play Mode/Player/전체 Burst AOT/Release 성능을 검증하지 않았다. 이후 저장 장면의 제품 동작은 [Task 10C.2 Editor Play 결과](../architecture%20v2%20plan/V2%20Editor%20Play%20Results.md)에, Windows Player 대표 부하의 Profiler 기준은 [Task 10C.3 측정 기록](../architecture%20v2%20plan/V2%20Windows%20Player%20Performance%20Baseline.md)에 기록했다.

## 전력망 검증

### Task 8.1 검증 근거와 한계

2026-10-12 Unity Editor 재컴파일은 completed/failed false/errors 없음, 리로드 종료와 runtime/editor DLL 최신성을 확인했다. 선택 EditMode는 Phase8PowerContractTests 26/26, Phase3BuildingRuntimeConfigTests 1/1, Phase7BuildingAuthoringPrefabTests 24/24, PrefabDatabaseInitializationTests 19/19로 총 70/70 통과했다.

이는 설정/게시/초기화 실패·Tier 분리·순수 범위와 기존 준비 관문의 검증이다. 위 실제 틱 실행·연료 전환·생산/충전·설치/철거 사례, Play Mode·베이킹·Player 빌드·성능은 실행하지 않았다. 각 후속 Task가 실제 GameSimulationGroup/ECB 경계에서 검증한다.

2026-10-12 후속 사용자 지시로 독립 ECS 타입 4개와 전력 프레임 Tick 필드를 제거하여 현재 계약은 10개다. 기존 시간 정책·프레임 초기화·보관 버퍼 재검사·일시 집계/정산으로 역할을 정리했다. 이번 정의 정리는 Editor 컴파일만 확인했으며 위 70사례는 최초 구현 검증 기록으로 유지한다. 실제 초기화/정산 Writer는 여전히 후속이다.

### 폐기한 Task 8.1~8.2 재구현의 과거 검증

2026-10-13 재구현 당시 Editor 컴파일과 선택 EditMode Phase8PowerTopologyTests 5/5, Phase8PowerContractTests 26/26, Phase7BuildingLifecycleTests 11/11로 42/42를 확인했다. 이후 소유권 통합·Lookup 정리는 CLI의 STATUS_PIPELINE_LOAD_PENDING으로 새 컴파일/선택 테스트를 시작하지 못했다.

사용자 요청으로 해당 재구현 코드·전용 테스트를 다시 롤백했다. 위 성공 결과는 폐기한 구현의 과거 기록이며 현재 기본 정의나 다음 재구현의 실행 증거로 사용하지 않는다. 실제 망 제거/분리·공급·연료/생산/충전, Play Mode·베이킹·Player 빌드·성능은 후속이다.

롤백에서는 추가 파일 8개 제거와 수정 C# 5개의 136a44f74 대비 Git 정규화 해시 일치, 기존 전력 전용 그룹 삭제 유지, git diff --check 통과를 확인했다. 롤백 이후 재컴파일도 STATUS_PIPELINE_LOAD_PENDING으로 시작되지 못했다.

### 2026-10-13 새 구현의 검증 상태

현재 Unity 참조와 Entities 소스 생성기를 사용한 Temp/PowerGridValidation의 별도 런타임/Editor C# 빌드는 각각 오류 0·경고 0으로 통과했다. Unity Editor 컴파일/리로드·Burst 실행·테스트 실행 성공을 뜻하지 않는다. CLI 재컴파일은 Pipeline 연결 오류로 시작하지 못했으며 선택 EditMode도 미실행이다.

새 Phase8PowerTopologyTests 5사례는 기존 GameSimulationGroup/건물 하위 그룹과 ECB 경계의 직접 Spawn·현장 완공→다음 틱 참여·중복 생성 방지, 기존 망 유지와 병합 공개, 다른 Tier의 OR/공급 범위 중첩 분리, 무효 참조 Fatal과 이전 결정 초기화, 공유 인덱스 Reader/재할당/빈 맵 수명을 다룬다. 기존 설정 테스트는 실제 망 생성/병합 경계를 다루지 않아 이 핵심 흐름 검증을 추가했다.

같은 날 연결 복구 후 Unity 컴파일 상태 up_to_date/failed false/errors 없음/compilationFailed false와 Editor ready·비컴파일·비리로드·Play stopped, runtime/Editor DLL 최신성을 확인했다. 선택 EditMode는 Phase8PowerTopologyTests 5/5, Phase8PowerContractTests 26/26, Phase7BuildingLifecycleTests 11/11, Phase7ConstructionCompletionTests 8/8로 이번 실행 총 50/50, 실패·생략·불확정 0이다. 위 최초 연결 실패와 미실행 상태를 해소했으며 Task 8.2 완료를 기록한다. 폐기한 구현의 과거 수치와 합산하지 않는다. Play Mode·베이킹·Player 빌드·성능·실제 공급/연료/생산/충전과 망 제거/분리는 이 검증 범위에 포함하지 않는다.

### 명명·페이즈 책임 분리 검증 (2026-10-13)

시스템/파일을 PowerGridTopologyReservationSystem으로 바꾸고 기존 meta GUID를 유지했다. 준비에서 정상 망 변경의 ECB 기록을 제거하여 BuildingStateApply의 PowerGridTopologyApplySystem으로 옮겼다. Reservation Job과 Apply Job은 각 단계의 ECS 의존성을 따르고 Apply 기록 핸들만 EndBuilding Producer에 등록한다. 기존 같은 틱 계획·EndBuilding 공개·다음 틱 신규 참여 계약은 유지한다.

분리 후 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false, Editor ready·비컴파일·비리로드·Play stopped와 runtime/Editor DLL 최신성을 확인했다. 이번 선택 EditMode는 전력 토폴로지 6/6·공통 건물 생성 11/11·공사 완공 8/8로 25/25, 실패·생략·불확정 0이다. 전력 설정 26사례는 이번 변경의 대상이 아니어서 재실행하지 않았다. 앞선 50사례와 합산하지 않는다.

기존 병합 사례에 Reservation만 실행하고 ECB를 재생해도 망 변경이 없는지, Apply 기록도 Playback 전에는 공개되지 않는지 검사를 추가했다. 준비 후 공개 연결이 바뀌는 단계 사이의 실패는 기존 사례가 다루지 않아 망 생성/삭제/덮어쓰기 없이 Fatal로 중단하는 회귀 1사례를 추가했다. Play Mode·베이킹·Player 빌드·성능·실제 공급/연료/생산/충전과 제거/분리는 미수행이다.

### Task 8.3 검증 (2026-10-13)

1A·2A·3A와 빈 망/런타임 참조 정리를 구현했다. 기존 토폴로지 6사례에 7사례를 추가하여 실제 DemolishBuildingRequest의 Command/EndCommand/EndBuilding 경계에서 끝/다리/이전 대표 제거, 마지막/중복 제거·같은 셀 재설치, Disabled 해제/재활성화, 동시 분리·병합의 유지권 우선, 일반/Disabled 참가자 참조 정리, 입력 실패 시 기존 상태 보존을 검사한다. 일반 소비자 참조 입력은 fixture가 직접 준비하며 제품 등록/공급 전신주 검색을 구현한 것은 아니다.

Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드/Play stopped와 runtime/Editor DLL 최신성을 확인했다. 관련 선택 EditMode는 Phase8PowerTopologyTests 13/13, Phase7BuildingDemolishTests 19/19로 이번 실행 32/32, 실패·생략·불확정 0이다. 과거 25/50사례와 합산하지 않는다. Play Mode·베이킹·Player 빌드·성능과 공급/연료/생산/충전은 미검증이다. 현재 매 틱 전체 쌍 비교의 IJob 구조를 유지하며 병렬화/변경 감지 최적화는 별도 개선이다.

후속 사용자 지시로 PowerGridConnectionSnapshot과 CollectConnections를 제거했다. Apply Job에는 참가자 Entity 목록과 읽기 전용 PowerGridConnection/PowerPole ComponentLookup을 전달하여 현재 값을 조회한다. Disabled 포함/Prefab 제외, 변경분만 기록, 자기 참조 보존·무효 선택 해제, 같은 ECB와 의존성 등록 계약은 유지한다. 연결 값/분류 배열의 매 틱 복사를 제거했으며 성능 향상을 측정한 것은 아니다. 변경 후 Unity 컴파일 완료와 동일한 선택 EditMode 13/13·19/19(32/32, 실패·생략·불확정 0)를 확인했다. 이전 실행과 합산하지 않는다.

### Task 8.4 구현·검증 (2026-10-13)

확정한 1A·2A·3A·4A를 적용했다. 기존 토폴로지 테스트의 GameSimulationGroup·Reservation·Apply·EndBuilding·Synchronization fixture에 공급 선택 Writer를 연결하고, 기존 13사례가 다루지 않는 일반 참가자의 공급 선택 통합 흐름 8사례를 추가했다. 다섯 실제 생성/완공 경로의 1×1·2×2·3×3·회전 비정사각형/경계/범위 밖, 중첩 범위의 전체 셀 최소 거리/설치 동률, 새 전신주의 다음 틱 참여와 기존 유효 선택 변경, 비활성 상태의 선택 제외/재활성화, 실제 철거의 같은 틱 재연결/최종 단절과 준비 후 범위 변경 실패의 보존을 확인했다.

Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드/Play stopped와 runtime/Editor DLL 최신성을 확인했다. 선택 EditMode는 Phase8PowerTopologyTests 21/21, Phase7BuildingLifecycleTests 11/11, Phase7ConstructionCompletionTests 8/8, Phase7BuildingDemolishTests 19/19로 이번 59/59, 실패·생략·불확정 0이다. 과거 실행 수치를 합산하지 않는다. Play Mode·베이킹·Player 빌드·성능과 실제 전력 배분/발전/연료/생산/충전은 미검증이다.

### 공급 선택 Decision 이관·검증 (2026-10-14)

공급 선택은 수량/슬롯 선점이나 경합 중재 없이 전신주 대상을 판단하므로 PowerGridConnectionDecisionSystem으로 이름/파일을 변경하고 BuildingDecisionGroup으로 이관했다. meta GUID를 보존하고 테스트/Apply/문서 참조를 갱신했다. 토폴로지 Lookup과 준비 완료 검사를 제거하고 선택에 필요한 전신주의 필수 구성/설정만 독립 검증한다. 망 준비·유지권과 공개 망 유효성은 기존 Reservation/Apply가 계속 소유한다.

기존 중첩/재선택 테스트를 실제 Decision → Reservation 순서로 실행하고 새 전신주의 토폴로지가 Null인 상태에서도 선택이 완료되는지 확인했다. 기존 토폴로지 실패 보존 사례에는 실제 선택 참가자를 추가하여 선택 준비가 완료되어도 Apply가 후속 토폴로지 실패 시 기존 연결을 보존하는지 검사했다. 토폴로지 선행 검증을 제거하면서 전신주 GridPosition 누락이 Job Lookup 예외로 이어질 수 있어, Decision 자체가 입력을 거부하고 기존 연결을 보존하는 회귀 1사례를 추가했다.

변경 후 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false, Editor ready·비컴파일·비리로드·Play stopped와 runtime/Editor DLL 최신성을 확인했다. 이번 선택 EditMode는 Phase8PowerTopologyTests 22/22·Phase7BuildingDemolishTests 19/19로 41/41, 실패·생략·불확정 0이다. 이전 59사례 실행과 합산하지 않는다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

### Task 8.5 구현·검증 (2026-10-14)

사용자 확정 1A·2A·3A·4A를 구현하고 공통 생성/완공의 역할·필수 프레임 상태를 연결했다. 기존 fixture에 필요한 경우 새 전력 시스템과 실제 Miner/Crafter Decision·ResourceSpatialSync를 추가하여 같은 GameSimulationGroup/ECB 경계에서 검증했다. 기존 22사례에 없던 공급 핵심/실패 흐름 16사례를 추가했다. 실제 작업 수요·완료 출력 대기·공통 dt 상한·생성 다음 틱 참여, 무발전/무수요/부족/충분, 정격/Tier 동일 가동률과 연료 제한, 기초 우선, 공개 Grid 변경 전의 새 망/병합/분리, 미전환 석탄 제외와 float 예산 한도, 게시 전 연료/대표/수요 변화의 전체 결과 거부, 토폴로지 준비 실패·필수 예약 누락 초기화 보호·비활성/실제 철거를 확인했다.

연구/충전 요청은 fixture가 직접 제공했다. 실제 Producer·실물 연료 전환/차감·생산 진행/실제 사용량·Play Mode 입력/렌더를 실행한 증거가 아니다. 기존 소비 도메인의 진행/선소비 코드를 변경하지 않았다.

Unity CLI 연결은 Pipeline 서버 대기 상태였으며 사용자가 서버를 시작한 뒤 복구했다. 저장소 검증 래퍼의 기존 CompileOnly 모드 선택 오류로 개별 CLI 검증 경로를 사용했다. 최초 Native 맵 using 변수 갱신 컴파일 오류 두 곳은 누적 메서드로 수정하고 이후 runtime/Editor 컴파일을 확인했다. 최종 상태는 completed/failed false/errors 없음/compilationFailed false, ready·비컴파일·비리로드·Play stopped이며 두 DLL의 최신성을 확인했다.

최종 선택 EditMode는 Phase8PowerTopologyTests 38/38, Phase7BuildingLifecycleTests 11/11, Phase7ConstructionCompletionTests 8/8, Phase7BuildingDemolishTests 19/19로 이번 76/76, 실패·생략·불확정 0이다. 중간 36사례 실행이나 이전 41/59사례와 합산하지 않는다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

### Power 페이즈 분리·Task 8.6~8.7 검증 (2026-10-15)

Preparation의 작업 의도/수요 → Power의 선택·망·가용량/배분·석탄 전환/확정 소비·EndPower 공개 → Building/Drone 작업을 연결했다. 원래 시스템 meta GUID를 보존하여 이동했고 일반 아이템 수명주기는 EndBuilding을 유지한다. 소비 이후 정산/PowerUsageResult는 제거했다.

Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드와 최신 runtime/Editor DLL을 확인했다. 관련 선택 EditMode 157/157, 실패·생략·불확정 0이다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

이번 실행은 전력 70(Topology 44·Contract 26), 생산 33(Miner 5·EndToEnd 3·Crafter Execution 6·Input 19), 생성/완공/철거 54(Lifecycle 11·Completion 8·Demolish 19·ItemCreationDemolition 16)다. 실제 GameSimulationGroup/EndPower 경계에서 부분 공급·무전력 재료 보존·조기 완료 잔여분 소비·전환 공간의 같은 틱 입고·새 입고의 다음 틱 발전·철거 반환·전역 손상 시 연료/게시 보존과 같은 틱 Building/Drone 차단을 검사했다. 기존 생산/철거 fixture는 새 그룹 순서와 명시적인 전력 입력으로 갱신했으며 전력 입력 대체 fixture를 실제 Power 통합 증거로 확대하지 않는다. 연구/충전 수요의 fixture 입력은 실제 Producer가 아니다. 과거 실행은 합산하지 않는다.

### 준비/실행 결정 분리·공통 Fatal·Job 연결 검증 (2026-10-15)

Preparation 이름을 유지하고 준비 컴포넌트 두 개와 Building의 실행 결정을 분리했다. 기존 생산 Decision GUID를 보존해 Building으로 복귀시켰다. PowerFrameState 대신 공통 Fatal의 중단 범위와 비공개 검증 scratch를 사용한다. 입력 수집/검증·배분·소비·공개를 Job 의존성으로 연결하고 EndPower에서 완료한다.

이번 준비/결정 분리·공통 Fatal·Job 의존성 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다.

관련 선택 실행은 PowerTopology 47·PowerContract 26, Miner 5·생산 EndToEnd 3·Crafter Execution 6·Input 19, 생성 11·완공 8·철거 19·아이템 생성/철거 16, 공유 자원 생성/채굴 fixture 10으로 총 170사례다. 이전 157/76 등의 실행과 합산하지 않는다.

기존 흐름 안에서 준비 단계가 실행/완료 출력 결정을 덮어쓰지 않는 것을 검사했다. 추가로 중복 연료 참조의 전체 소비 거부, EndBuilding Fatal의 같은 틱 Drone 완주/다음 틱 차단, 활성 전신주 0개에서 미준비 선택을 빈 망으로 오인해 공개 망/참조를 삭제하지 않는 회귀를 확인했다. 기존 Owner 손상·부분 공급·무전력 신규 재료 보존·완료 출력·같은 틱 전환 공간 입고·새 연료 다음 틱 사용과 실제 생성/완공/철거는 유지했다.

공유 자원 fixture는 현재 지원 반경 상한 2와 명시적인 격리 전력 입력에 맞췄으며 제품의 생성 범위/게임 설정은 바꾸지 않았다. Editor는 Edit Mode인데 일시정지 플래그가 남아 테스트 시작이 지연되어 Editor API로 확인 후 해제했다. Play Mode·베이킹·Player 빌드·성능은 미수행이며 Job 이관을 성능 측정 결과로 해석하지 않는다.

### 검증 소유자와 Job 입력 분리 (2026-10-15)

PowerSimulationGroup의 필드·메모리 관리·완료·오류 게시 코드를 제거했다. PowerValidationInitializationSystem이 OnCreate 생성, Preparation의 Reset 요청, GetDependency/Register 접근 추적, EndPower의 완료/오류 인계, OnDestroy 완료/해제를 소유한다. OnUpdate는 초기화 이후 비활성화하며 저장 자료는 World 수명으로 유지한다. 공통 Fatal 게시자는 EndPower이고 중단 범위·소비/공개 시점은 유지한다.

PowerReadContext를 제거하고 각 Job에 필요한 Lookup을 직접 전달한다. 공유 검증 함수도 필요한 Lookup만 명시적 인자로 받는다. 당시 소비자/발전기 입력 검증을 별도 Job으로 나눴으나 아래 Writer 경계 정리에서 반복 구성 검사와 함께 제거했다. 공통 Lookup 생성기는 없다. 내부 검증 자료의 접근 순서와 ECB Producer/Fence 계약은 유지하며 병렬성/성능을 측정한 결과로 해석하지 않는다.

이번 소유자/Lookup 분리 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

### 검수 지적 보완 (2026-10-15)

예산 검증의 조기 반환이 후속 배분을 허용하던 경로를 호출별 Ready로 차단했다. 선택된 전신주 삭제/토폴로지 컴포넌트 제거를 발전기·소비자 검증 경로에서 각각 확인하는 4사례와 미준비 발전 계획·수요 2사례를 추가했다. 배분 예외 없음, 예약 미게시, 발전 계획·연료·공급·공개 연결 보존을 검사한다. 공급 결과 중복 초기화는 제거했으며 기존 누락 예약 테스트도 Preparation Reset부터 실행한다. 건물 구성 문서의 석탄 전환·생산 전력 반영 범위도 현재 구현에 맞췄다.

이번 보완은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false, Editor ready/비컴파일/비리로드, 최신 runtime/Editor DLL을 확인했다. 선택 EditMode는 Phase8PowerTopologyTests 53/53, Phase8PowerContractTests 26/26, Phase4MinerPipelineTests 5/5, Phase5CrafterExecutionTests 6/6, Phase5CrafterInputPipelineTests 19/19, Phase4EndToEndPipelineTests 3/3으로 총 112/112(실패·생략·불확정 0)이다. 이전 170/170과 별도 실행이며 Play Mode·베이킹·Player 빌드·성능은 미수행이다.

이번 선택 실행은 전력 73(Topology 47·Contract 26), 채굴/제작 33, 생성/완공/철거 54, 공유 자원 fixture 10으로 170사례다. 이전 실행과 합산하지 않는다. 기존 같은 틱 Power 차단·EndBuilding 오류의 다음 틱 차단·확정 소비·부분 공급·무전력 재료 보존·완료 출력·망 병합/분리·미준비 보존과 반복 World 정리 흐름을 유지했다. 소유권 이동/Lookup 필드 대입만 확인하는 별도 테스트는 추가하지 않았다.

## 정거장 보관 검증

2026-10-22 Job 분리 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false와 Burst 활성/동기 컴파일 설정에서 관련 선택 EditMode 119/119(실패/생략/불확정 0)를 확인했다. Lifecycle 18, 생성 6, 작업 배정 39, 실물 인계 33, 재목표 17, 통합 6이다. 서로 다른 요청 archetype의 180건을 처리해 접수 순서/100건 슬롯 한도/버퍼 순서/EndSimulation 전 원본 보존을 확인했다. 기존 왕복 테스트에 서로 다른 RenderMeshArray를 추가해 데이터/관리형 표시가 Playback 전 보존되고 함께 전환되는 경계도 검사했다.

Job 분리 후 실제 SubScene Baker/제품 설정/공통 생성의 같은 Entity 왕복 probe도 다시 통과했다. Decision/Reservation 사이에 UpdateAndComplete를 두지 않고 의존성을 연결한 직접 실행도 통과했으며 전체 게임 그룹 통합 실행과 구분한다. 이 격리 Baker 결과에는 RenderMeshArray가 없으므로 실제 Baker의 관리형 shared component 교체 증거로 해석하지 않는다. 해당 분기는 위 EditMode의 명시적 shared component 입력으로 검증했다. Task93Jobs v1의 Decision/Reservation/StateApply/경계/guard 독립 5개 역할 검수는 고정 소스 해시에서 지적 없이 완료했다. Play Mode/화면 표시/실제 비행/충전/Player 빌드/성능은 미수행이다.

이전 Task 9.3 구현의 Unity 컴파일과 선택 EditMode 340/340(실패/생략/불확정 0)은 아래 별도 실행 기록이다. 초기 실행에서 기존 fixture의 필수 ItemConfig 부재 3건과 Command 이전 설정 부재로 발생한 Fatal 2건을 보완했다. 기존 필터 거부 검사는 현재의 TargetBuilding 초기화 계약과 일치시켰고 새 Coal 회귀 1건의 기대 로그는 기존 전력 역할 오류에 맞췄다. 실패를 숨기거나 아이템/작업 정리 assertion을 제거하지 않았다.

저장된 실제 V2 SubScene 루트들을 설치된 Entities Baker로 격리 World에 베이킹하고 제품 설정/공통 건물/아이템 생성과 요청 시스템을 실행했다. Ready1/Fatal0, 정거장 총25/전용5, 공통 적재량3, 동일 Entity의 Item→Worker→Item, 활성/아이템 MaterialMeshInfo 교체, 활성 scale0.5, 최종 Owner/숨김/배터리100을 확인했다. 최대 배터리는 제품 DroneConfig 로더의 실제 입력이다. probe는 내부 BakingUtility reflection을 사용하는 검증 도구이며 제품 코드에 추가하지 않는다.

독립 6개 역할의 v1 검수에서 일반 Storage의 기존 공개/사전 등록 용량 검증 누락과 보관 타입의 JSON 정수 형식 검사를 보완했다. Coal 용량은 기존 전력 역할 검사가 이미 거부하므로 중복 검사 없이 재사용한다. 게시 중 예외는 이번 호출이 만든 Entity만 회수하도록 보완했으며 실제 게시 예외를 주입해 재현하지는 않았다. 기존 상태 보존/잘못된 입력은 회귀로, 예외 회수는 정적 재검수로 구분한다.

정거장 필수 버퍼 누락은 이를 제거하는 정상 제품 Writer가 확인되지 않은 내부 불변식 위반이다. 정상 경로의 P2 회귀로 분류하지 않고 P3 진단/방어 보완으로 Command 거부와 BuildingType 기준 누락 진단을 추가했다. 누락 진단 분기는 정적으로 확인했다. 추가 P3인 Disabled 정거장 소유권 진단 오보는 구성/등록/역방향 쿼리의 비활성 포함 범위를 맞추고 실제 Dock→Disabled→최종 Synchronization/validator에서 무위반을 실행 확인했다. v1의 독립 6개 역할, v2의 초기화/guard/경계, v3의 guard/경계 집중 재검수를 완료했고 해당 지적을 해소했다. Play Mode/화면 표시/실제 비행/충전/Player 빌드/성능 검증은 포함하지 않는다.

이전 구현의 선택 묶음은 다음 18개 클래스다. 이번 Job 변경의 119개와 합산하지 않는다.

| 테스트 | 통과 수 |
| --- | ---: |
| DroneConfigurationTests / DroneStationLifecycleTests | 24 / 17 |
| Phase3StorageDecisionTests / Phase3StorageOwnershipTests | 7 / 4 |
| DronePrefabAndSpawnTests / PrefabDatabaseInitializationTests / DroneStationNetworkTests | 6 / 27 / 14 |
| Phase3BuildingRuntimeConfigTests | 5 |
| Phase7BuildingLifecycleTests / Phase7BuildingAuthoringPrefabTests / Phase7PlacementCommandTests / Phase7EndToEndConstructionPipelineTests | 11 / 24 / 24 / 5 |
| DroneItemTransferTests / DroneTaskSchedulingTests / DroneRetargetingTests / DroneLifecycleIntegrationTests | 33 / 39 / 17 / 6 |
| Phase8PowerContractTests / Phase8PowerTopologyTests | 26 / 51 |

## 정거장 철거 검증

DroneStationDemolitionTests는 실제 Command/EndCommand, Building/EndBuilding, Drone의 기존 경로/이동/역할/충전/수납과 EndSimulation을 실행한다. 네트워크와 배정 전력은 fixture 입력이며, 실제 Power 통합은 기존 DroneChargingTests로 구분한다. Play Mode/Player/성능/전체 Burst AOT의 증거로 확대하지 않는다.

전원분 슬롯 부족과 복구, 정박 중 충전, 실제 Entity 보존/수납 뒤 철거, 출발 전후 취소, 바쁜 개체/화물 보존, 목적지 소실, 예약 공간의 벨트/Ownership/다른 Dock 차단, 같은 망 우선, 전원 매칭, 반복 요청, 이미 수집한 운송/미수집 차단, 취소 후 목적지 소실의 원본 귀환, Disabled 미출발 예약 정리와 일반 운반의 망 제한을 검사한다. 이미 수집한 드론 화물의 도착 전에 배치를 확정하는 사례는 보완 전 실제 실패를 재현했다.

최종 선택 검증은 Unity C# 컴파일 오류 없음/최신 runtime 및 Editor DLL, 관련 EditMode 17개 fixture 370/370(실패/생략/불확정 0)다. 새 정거장 fixture 25사례는 명시적인 네트워크/전력 입력과 실제 소유 단계 실행을 구분한다. 이미 정박한 재배치 Actor는 경유 정거장이 철거 준비를 시작해도 기존 작업으로서 이탈할 수 있다.

Disabled 정거장의 일반/레거시 요청 승인과 활성 복구 후 같은 Entity 이전, 비활성 중 취소 정리를 추가로 확인했다. 이 세 사례는 수정 전 요청 거부로 3/3 실패했고 수정 후 3/3 통과했다.

충전 경로를 보존하는 대안 완전 배치, 정박 목적지 소실 후 위치/배터리를 보존한 복구와 대체 수납, 비행 중 목적지 소실 뒤 준비 중 원본을 경유하는 충전의 회귀 3사례를 추가했다. 수정 전 3/3 실패, 수정 후 3/3 통과했고 위 관련 선택 검증에 포함한다. 전체 조합/반복 부하의 범위와 실행 근거는 [드론 통합 검증 이력](#드론-통합-검증)를 따른다. 이 EditMode 측정을 실제 제품 장면/Player/Profiler 성능 승인으로 해석하지 않는다.

원본 슬롯이 자기 코호트로 가득 찬 최대 비행거리 경계의 단일/공유 스택 2사례를 추가했다. 수정 전 두 사례 모두 초기 배치가 거부됐고 수정 후 실제 원본 충전/동일 Entity 수납/철거까지 통과했다. 초기 예약은 원본 실물과 예약 버퍼를 변경하지 않는 것도 확인했다. 새 정책으로 도달성 차이가 없어진 기존 완전 매칭 입력은 서로 다른 위치의 비행 중 재계획으로 바꾸어 증가 경로 필요 조건을 유지했다. 마지막 테스트 입력 변경 뒤 정거장 fixture 25/25를 재실행했고, 변경 없는 생산 코드에서 통과한 다른 16개 fixture 345건과 구분해 위 370건으로 기록한다.

## 초기 지급 검수

부트스트랩은 같은 EndBuilding의 직접 Spawn뿐 아니라 정상 완공할 다른 MainFacility도 중복 입력으로 검사한다. ConstructionCompletionUtility가 완공 소유자와 실제 도착 자재 충족/활성 삭제 예정 실물을 제외한 월드 좌표 수집/바닥 차단 판정을 공유한다. 취소/비활성/자재 미충족/바닥 차단 현장은 실제 완공 후보가 아니므로 위치가 원점 밖이면 기존 대기를 유지한다. 활성 Destroy 실물은 기존 완공 규칙대로 바닥 차단에서 제외한다. 부트스트랩은 살아 있고 삭제 예정이 아닌 월드 아이템의 위치를 Job 수명 안에서 읽는다.

MainFacility의 정상적인 빈 건축 자재 설정과 원점 밖 배치 요청을 같은 틱에 실행한 회귀는 수정 전 주 시설 2개로 실패했다. 수정 후 부트스트랩은 시설/지급/완료 기록을 만들지 않고 Fatal을 기록하며, 기존 완공 소유자가 만들 한 주 시설은 보존한다. 보완 후 부트스트랩 27/27, 기존 완공 8/8/바닥 정리 13/13/건설 전체 흐름 5/5/건물 수명 11/11/배치 24/24로 최신 선택 EditMode 88/88을 확인했다. 실패/생략/불확정은 0이다. 관련 회귀의 낡은 철거 fixture 1개는 현재 필요한 실행 확인을 기존 테스트 지원 도구로 제공하도록 보완했으며 실제 드론 수행 증거와 구분한다. 이후 아이템 후보/충돌 검사 이름만 명확히 정리했으며 동작 변경 없는 이름 정리에는 컴파일을 다시 확인하고 테스트를 반복 합산하지 않는다. 위 134/134는 이번 보완 전의 별도 실행 기록이다.

## 드론 생성 검증

새 DronePrefabAndSpawnTests는 기존 테스트에 없던 드론 원형 생성→EndSimulation 공개·초기 상태, 기존 루트/배터리 보존과 중복 초기화 거부, 실패 시 원본 아이템 보존을 검증한다. 공통 PrefabDatabaseInitializationTests에는 드론 DB 누락·중복·무효 원형의 시작 차단을 추가했다. 그 외 기존 테스트의 의미나 assertion을 완화하지 않았다.

Task 9.3.1 당시 Unity 컴파일 오류 없음과 선택 EditMode 56/56(실패/생략/불확정 0)을 확인했다: DronePrefabAndSpawnTests 6, PrefabDatabaseInitializationTests 26, Phase1ItemAuthoringPrefabTests 4, DroneLifecycleIntegrationTests 6, DroneStationNetworkTests 14. 후속 9.3의 검증과 합산하지 않는다.

저장된 V2 SubScene 루트들을 현재 Entities의 실제 Baker로 격리 World에 베이킹했다. 현재 제품 설정 초기화와 4종 DB 검증 뒤 Ready 1/Fatal 0, 드론 DB 1을 확인했다. 실제 베이킹 원형의 MaterialMeshInfo와 생성 드론의 렌더 데이터, scale 0.5, 입력 위치, 배터리 100, CanAcceptTask=false도 확인했다. 배터리 100은 이 probe의 명시적 입력이며 제품 DroneConfig 로더 실행 증거가 아니다.

베이킹 probe는 설치된 Entities 패키지의 내부 BakingUtility를 reflection으로 호출한 검증 도구이며 제품 코드에 추가하지 않았다. 초기 두 eval은 검증 스크립트의 시스템 생성 API 해석 오류로 실행되지 않았고, public World.GetOrCreateSystem(Type)로 바꾼 최종 probe가 성공했다. 프로젝트 C# 컴파일 오류와 구분한다.

초기화/생성 반영/컴포넌트 계약/guard/공개 경계의 독립 읽기 전용 검수 5개 역할에서 확인한 범위의 지적은 없었다. 최종 주석과 문서도 생성 초기 Writer를 반영했다. Play Mode/실제 비행/표시/Player 빌드/성능은 이번 검증에 포함하지 않는다.

활성 역할은 이동 State/Decision/Result도 같은 생성 ECB에서 초기화한다. 최초 CanAcceptTask=false를 유지하며 다음 Observation Preparation이 마지막 확정 위치/배터리로 실제 자격을 준비한다. 이동 계약은 [DroneMovement](../Specifications/DroneMovement.md)를 따른다.

## 시작 아이템 설정 검증

`StartingItemConfigurationTests`는 실제 Resources 정의와 빈 목록, 정식 품목명/수량 경계, 잘못된 입력의 전체 미게시/Fatal/재시도 차단, 사전 등록 검증/보존과 공개 Publish의 재등록 거부를 확인한다. 기본 초기화를 반복해도 실제 아이템/드론/건물이 생기지 않아야 한다.

2026-11-01 Unity C# 컴파일은 completed/failed false/errors 없음/compilationFailed false이며 최신 runtime/Editor DLL을 확인했다. 신규 `StartingItemConfigurationTests` 37/37, 기존 `Phase3ItemConfigTests` 2/2와 `DroneConfigurationTests` 41/41로 관련 선택 EditMode 80/80이 통과했다. 실패/생략/불확정은 0이며 다른 Task의 과거 실행이나 반복 실행을 합산하지 않는다.

초기화/경계/가독성/주석 계약의 독립 검수에서 runtime 코드 지적은 없었다. Task 9.22의 선행 조건에 완료된 충전 Task가 미완료로 남아 있던 문구는 현재 완료 상태로 정리했다. 실제 지급/주 시설/저장 슬롯 부족 처리/Play Mode/Player/제품 시작 흐름의 실행 증거는 아니다.
