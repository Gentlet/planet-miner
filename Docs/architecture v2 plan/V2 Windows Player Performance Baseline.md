# V2 Windows Player 기준 성능

기준 소스는 `architecture-v2`의 `8d7896008616dfbe6d19c9925a6929a1e4047c77`이다. Unity 6000.6.8f1의 Windows 프로필과 저장된 V2 Test Scene을 별도 프로젝트 복사본에서 빌드했다. 두 Player의 Mono 런타임과 Burst x64 네이티브 DLL을 확인했다. 측정 PC는 Windows 11 25H2 (26200.9974), Ryzen 7 5800X, GeForce RTX 3070이다. 측정 스크립트로 아래 부하를 같은 조건에서 다시 만들 수 있다.

| 단계 | 목표 활성 드론 | 초기 실물 | 부하 구성 단위 |
| --- | ---: | ---: | ---: |
| 1 | 100 | 3,000 | 10 |
| 2 | 250 | 7,000 | 25 |
| 3 | 500 | 10,000 | 50 |

구성 단위마다 드론 10기와 두 정거장, 철 운반 출발/도착 창고, 석탄 발전기와 전신주 2개, 광석 창고에서 제작기와 생산품 창고로 이어지는 벨트 4개를 배치한다. 각 단위의 원점은 48셀 간격이며 정거장 활동 범위는 단위 사이에서 서로 닿지 않는다. 청크 요청, 직접 완공 요청, 아이템 생성 요청, 드론 출고 및 운반 요청을 기존 시스템에서 처리한다. 각 단위에서 드론 한 기의 초기 배터리를 8로 지정해 충전 수요를 유도한다. 초기 실물 수는 주 시설의 시작 지급을 포함한 `ItemIdentity` / `ItemOwnership` 엔티티를 출고 전에 센다. 출고와 연료 소비에 따라 측정 중 실물 수가 달라진다.

게임의 시간 간격은 1/60초로 고정하고 실제 프레임 경과 시간은 벽시계로 잰다. 해상도는 창 모드 1920×1080, Direct3D 11이며 카메라 위치는 (54, 39), 직교 크기는 14다. VSync와 프레임 제한을 끈다. 제품 시작과 작업 활성화 뒤 워밍업 60프레임을 거치고 측정 240프레임을 기록한다. 시작과 종료의 실제 활성 드론, 배정/이동/정박/충전 상태, 실물 수, 납품과 제작 실적, Unity 및 OS 프로세스 메모리를 기록한다.

Development ON은 `WorldInvariantValidationSystem`의 기본 검사 간격 1프레임을 사용한다. OFF는 같은 Development 바이너리에서 해당 인스턴스의 `Enabled`만 변경한다. Release는 현재 시스템의 `OnCreate`가 정한 비활성값을 사용한다. 기준 실행은 Unity ProfilerRecorder와 벽시계를 사용하며, CPU 타임라인 파일 기록은 별도 Development 실행에서 수행한다. 한 실행의 프레임 시간 통계는 ms, 관리 할당은 bytes/frame, 메모리는 MiB로 환산한다. 상위 그룹과 하위 시스템, 스레드 간 Job 시간은 겹칠 수 있다.

최적화 전후의 일치 표본과 변경 효과는 [Task 10C.4 결과](V2%20Windows%20Player%20Optimization%20Results.md)에 기록했다.

## 기준 결과

2026-11-16에 9개 조건을 3회씩 실행했다. 각 열은 반복별 프레임 중앙값과 P95를 구한 뒤 그 값들의 중앙값을 표시한다. 표본은 조건당 720프레임이다. Development ON/OFF 차이는 같은 빌드의 결과 차이다. [기준 집계](../../Logs/Codex/Task10C3/final-summary.json) / [Windows 빌드 결과](../../Logs/Codex/Task10C3/final-build-evidence.json)

| 활성 드론 / 초기 실물 | Development ON 중앙값 / P95 (ms) | Development OFF 중앙값 / P95 (ms) | Release 중앙값 / P95 (ms) | ON − OFF 중앙값 / P95 차이 (ms) |
| --- | ---: | ---: | ---: | ---: |
| 100 / 3,000 | 11.77 / 18.20 | 7.97 / 14.03 | 7.50 / 13.43 | +3.80 / +4.17 |
| 250 / 7,000 | 39.29 / 53.77 | 30.41 / 42.14 | 29.54 / 41.76 | +8.88 / +11.63 |
| 500 / 10,000 | 249.48 / 270.93 | 235.33 / 261.06 | 233.86 / 254.44 | +14.15 / +9.87 |

모든 실행에서 표본 시작과 종료의 활성 드론이 목표 수와 일치했다. Player 로그 수집 구간의 오류와 경고는 각각 0건이었다. 수집을 마친 뒤 Player 종료 로그에는 27회 모두 `GarbageCollector disposing of ComputeBuffer` 경고가 기록됐다. Development ON 9회에서 정합성 위반은 0건이었다. 두 빌드에서 C#과 Burst AOT를 확인했다. Release의 배치 빌드는 그래픽 디바이스를 찾지 못했다는 경고 1건을 기록했고, 실행한 Player는 모두 RTX 3070에서 Direct3D 11로 구동됐다.

| 활성 드론 | 건물 (벨트 포함) | 표본 실물 수 | 배정 드론 수 | 표본 중 납품 증가량 | 표본 중 생산품 창고 증가량 |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | 141 (40) | 2,880 | 90 | 270 | 30 |
| 250 | 351 (100) | 6,700 | 225 | 675 | 75 |
| 500 | 701 (200) | 9,400 | 450 | 1,350 | 150 |

자원 노드는 66 / 84 / 103개가 일반 표본이다. 500기 Release 첫 반복만 115개였다. 자원 수는 각 실행의 표본 시작과 종료에서 같았다. 표의 실물 수와 배정 수 역시 각 실행의 시작과 종료에서 확인한 수치다.

| 활성 드론 | Development ON / OFF 검사 비용 (ms/frame) | Development ON / OFF 관리 할당 (KiB/frame) | Release 종료 시 Unity 할당 / 작업 집합 / 프로세스 전용 (MiB) |
| ---: | ---: | ---: | ---: |
| 100 | 3.79 / 0.00 | 571.9 / 419.5 | 568.5 / 741.8 / 938.1 |
| 250 | 8.88 / 0.00 | 743.5 / 423.4 | 579.0 / 741.5 / 943.5 |
| 500 | 10.40 / 0.00 | 1,121.5 / 457.3 | 597.2 / 752.5 / 957.0 |

검사 비용과 관리 할당은 실행별 표본 평균의 중앙값이다. 메모리는 각 반복의 종료 시점 값에서 중앙값을 구했다. Release의 `GC Allocated In Frame` 카운터 표본은 제공되지 않았으며 Unity 할당량, 관리 힙과 Windows 메모리는 각 실행 JSON에 기록돼 있다.

## 500기 CPU 타임라인과 병목 우선순위

Development ON/OFF에서 각각 237개의 완전한 프레임을 읽었다. 타임라인의 구간별 수치는 프레임당 평균 ms다. 워커 Job 수치는 여러 워커의 CPU 실행 시간 합계다. [타임라인 집계](../../Logs/Codex/Task10C3/final-timeline-summary.json) / [ON 원본](../../Logs/Codex/Task10C3/Runs/trace-500-on-1.raw) / [OFF 원본](../../Logs/Codex/Task10C3/Runs/trace-500-off-1.raw)

1. **드론 이동 판단과 Job 완료 대기.** 검사 OFF에서도 `DroneTaskDecisionSystem`은 평균 154.09ms이며 그 안의 `WaitForJobGroupID`가 112.38ms다. ON에서는 각각 153.50ms와 110.62ms다. 두 캡처의 워커 CPU 시간은 `PrepareMovementJob`이 1,168.26 / 1,179.55ms, `EvaluateFlightRoutesJob`이 35.61 / 36.24ms(ON/OFF)였다. 코드에서 Flight Decision이 두 Job을 예약한 뒤 Task Decision이 의존성을 완료한다. 다음 작업은 이 경계에서 이동 판단의 호출 비용과 대기 흐름을 우선 확인한다. [Flight Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneFlightDecisionSystem.cs#L51) / [Task Decision](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L59)
2. **드론 작업 후보 탐색.** 검사 OFF에서 Task Decision 구간과 기록한 대기 구간의 차이는 약 41.71ms다. 코드에는 유휴 수행자별 작업 및 같은 망의 창고 후보를 다시 찾는 경로가 있다. 약 41.71ms는 기록된 대기 이외의 전체 비용이며, 각 후보 루프의 기여 시간은 아직 개별 계측하지 않았다. [후보 탐색](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs#L174)
3. **개발용 정합성 검사.** ON의 검사기 마커는 별도 타임라인에서 10.62ms이고, 그 안에서 관측된 Job 대기는 0.017ms다. 기준 실행에서 500기마다 검사 ON이 OFF보다 평균 관리 할당량을 약 664KiB/frame 늘렸다. 개발 측정의 별도 우선순위로 두고 검사 본문과 할당을 먼저 확인한다. [검사 본문](../../Assets/Scripts/Validation/WorldInvariantValidationSystem.cs#L89)
4. **예약/적용, ECB 및 공간 인덱스.** 검사 OFF 기준 실행에서 드론 Reservation과 StateApply 그룹은 평균 1.47ms / 0.31ms다. 단일 Burst 운반 수량 예약 Job의 별도 타임라인 워커 합계는 약 0.009ms/frame이다. 아래 ECB 및 공간 인덱스 비용과 함께 드론 Decision 뒤로 우선순위를 둔다.

| 500기 메인 스레드 마커 | Development ON (ms/frame) | Development OFF (ms/frame) |
| --- | ---: | ---: |
| SimulationPreparationGroup | 0.0721 | 0.0685 |
| PowerSimulationGroup | 0.3659 | 0.3586 |
| EndCommand | 0.0021 | 0.0017 |
| EndPower | 0.2309 | 0.2305 |
| EndBuilding | 0.0179 | 0.0227 |
| EndSimulation | 0.1207 | 0.0604 |

Preparation에서 `WaitForJobGroupID` 하위 표본은 관측되지 않았다. Power의 기록된 Job 대기는 EndPower에 집중됐고 ON/OFF 각각 0.2265 / 0.2267ms였다. ECB 표에는 하위 대기와 실제 재생을 포함한 시스템 구간 전체가 들어간다.

| 500기 공간 인덱스 | OFF 시스템 구간 (ms/frame) | OFF Populate 워커 CPU 합계 (ms/frame) |
| --- | ---: | ---: |
| Building | 0.0106 | 0.2068 |
| Item | 0.0083 | 0.0729 |
| PowerGridConnection | 0.0094 | 0.0238 |
| Belt | 0.0077 | 0.0155 |
| DroneStation | 0.0108 | 0.0108 |
| Resource | 0.0129 | 0.0063 |

OFF에서 일반 Clear Job 표본 합계는 0.0170ms/frame이며 Item의 전용 Clear Job은 0.0182ms/frame이다. Item은 이동에 따라 원본이 바뀌는 인덱스로 구분했다. 각각의 Populate 합계와 시스템 구간은 같은 화면 프레임 지연으로 합산할 수 없다.

## 재현

원본 프로젝트 경로와 설치된 Unity 6000.6.8f1의 `Unity.exe` 경로를 아래 빌드 스크립트에 전달한다. `EvidencePath`는 새 실행용 절대 경로를 지정한다. 실행마다 같은 이름의 결과 파일을 덮어쓰지 않도록 출력 경로 또는 접두사를 바꾼다.

1. [Build-PlayerBenchmark.ps1](../../Tools/Codex/Task10C3/Build-PlayerBenchmark.ps1)에 `-ProjectPath`, `-EvidencePath`, `-EditorPath`를 전달한다. 이 스크립트는 별도 프로젝트 복사본과 두 Windows 바이너리를 만든다.
2. [Run-PlayerBenchmark.ps1](../../Tools/Codex/Task10C3/Run-PlayerBenchmark.ps1)에 같은 `-EvidencePath`를 전달한다. 기본값은 세 규모와 Development ON/OFF 및 Release를 각각 3회 실행한다. 가장 큰 부하의 원본 타임라인은 `-Drones 500 -Mode on,off -Repetitions 1 -Trace -RunPrefix trace`로 별도 실행한다.
3. [summarize.py](../../Tools/Codex/Task10C3/summarize.py)에 실행 폴더 `Runs`와 결과 JSON 경로 및 `--require-full-matrix`를 전달한다. 이번 기준 결과에 사용한 접두사는 `--prefix baseline-final`이다. CPU 타임라인은 `unity run`으로 빌드 복사본의 `ExportProfilerTimeline.Export`를 호출해 CSV로 내보낸 뒤 [summarize-timeline.py](../../Tools/Codex/Task10C3/summarize-timeline.py)로 집계한다. Unity의 [Profiler 파일 기록](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Profiling.Profiler-logFile.html) 및 [타임라인 조회](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Profiling.RawFrameDataView.html) API를 사용한다.

## 측정 범위

카메라와 48셀 간격의 독립 정거장 네트워크를 고정한 조건이다. 실물 대부분은 창고에서 출발하며 실제 운반과 벨트 공급, 제작에 따라 분포가 바뀐다. 활성 수와 정박/충전 상태는 표본 구간의 양쪽 경계에서 관측했다. 정거장 충전 자체의 처리량에는 별도 표본이 필요하다.

초기 32셀 간격에서 250기의 작업 활성화를 기다리다 실행을 중단했다. 이 간격은 각 정거장의 경계를 청크 한 변씩 넓히는 현재 계약에 따라 구역 사이 활동 범위를 겹치게 한다. 최종 측정은 48셀 간격과 명시 출고로 부하를 준비한다. 초기 100기 확인과 빌드가 동시에 실행된 500기 확인은 준비 검증에만 사용했다.
