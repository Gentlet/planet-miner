# V2 Windows Player 최적화 전후 비교

[10C.3 Windows Player 기준 측정](V2%20Windows%20Player%20Performance%20Baseline.md)의 우선순위에 따라 드론 이동 판단과 Job 대기부터 개선한다. 주 지표는 500기 Release 프레임 P95이며, 100기와 250기의 프레임 변화 및 관련 이동/귀환/충전 회귀를 함께 확인한다. 개발용 정합성 검사 개선은 별도 후보로 추적한다.

## 드론 경로 판단

`PlanViaSource`는 완성된 후보가 있을 때 충전 정거장 또는 수집점까지 누적 거리가 그 후보의 전체 거리 이상이면 남은 경로 계산을 생략한다. 경유 후보가 이기려면 기존 후보보다 짧아야 하며, 누적 거리에는 음수 구간이 없다. 직행/경유의 에너지 계산, 도착점 충전 의미와 동률의 기존 선택 순서를 유지한다.

정상/비상 귀환의 최종 정거장은 같은 망 후보에서 먼저 결정한다. 같은 망의 유효 정거장을 찾지 못하면 다른 망을 비교한다. 각 후보의 경로 계산에는 현재 확인 가능한 정거장 전체를 사용한다. `PrepareMovementJob`의 작업량을 줄여 Task Decision의 기존 완료 경계에서 기다리는 시간을 낮추는 변경이다. [비행 계약](../Specifications/DroneMovement.md) / [경로 계획 원본](../../Assets/Scripts/Common/DroneFlightPlanningUtility.cs)

이동 판단만 변경한 중간 Windows Player의 500기 Release 프레임 P95는 69.46ms였다. Development 검사 OFF의 별도 타임라인에서 Task Decision은 평균 38.16ms, 그 안의 Job 완료 대기는 0.14ms였다. 기존 타임라인은 각각 154.09ms와 112.38ms였다. 대기를 줄인 뒤에도 Task Decision이 가장 큰 구간으로 남아 후보 탐색을 별도 단계로 진행했다. [중간 Release 표본](../../Logs/Codex/Task10C4/Flight/Runs/pilot-500-default-1.json) / [중간 타임라인 집계](../../Logs/Codex/Task10C4/Flight/timeline-summary.json)

## 드론 작업 후보의 경로 요청 조회

Task Decision 시작에 기존 경로 요청의 관측/배정과 결과 유효성을 검사한다. 현재 요청을 수행자/출발/도착/배정과 버전/방출 검색 기준으로 한 번 색인하며, 키가 같으면 기존 쿼리 순서에서 처음 만난 유효한 요청을 사용한다. 후보가 경로 요청을 찾을 때 이 키를 사용한다. 같은 틱에 생성 의도를 작성한 키에는 아직 공개된 엔티티가 없음을 표시해 중복 접수를 막는다. 임시 자료의 수명은 같은 Decision 호출에 한정하며, 유지/삭제 의도와 Execution의 EndSimulation 공개를 사용한다. [경로 요청 계약](../CodeMemory/Components/DroneLogistics.md#dronerouteevaluationrequest) / [작업 결정 원본](../../Assets/Scripts/Systems/Drones/Decision/DroneTaskDecisionSystem.cs)

## 비교 조건

Unity 6000.6.8f1로 저장 V2 Test Scene의 Windows Development 검사 ON/OFF와 Release를 준비한다. Development는 검사 간격 1프레임이며 Release는 현재 코드의 기본 비활성 상태를 사용한다. 10C.3의 Player 계측 코드, 독립 정거장 네트워크 배치, 100/250/500기 및 초기 실물 3,000/7,000/10,000개, 시뮬레이션 1/60초, 1920×1080 Direct3D 11, 워밍업 60프레임 및 표본 240프레임을 사용한다.

수정 전 소스는 `8d7896008616dfbe6d19c9925a6929a1e4047c77`이다. 10C.3의 원본 표본에 보관된 수정 전 Release Player의 500기 재실행을 더했다. 500기 Release 자원 노드 115개였던 원본 1회 대신 시작/종료 모두 103개인 재실행을 사용한다. 모든 조건의 Windows 빌드 모드, 장면, 해상도, 시뮬레이션 시간, 검사 설정과 시작/종료 작업량이 같은 표본을 비교한다. [수정 전 500기 재실행](../../Logs/Codex/Task10C3/Runs/c4-before-500-default-1.json) / [비교 스크립트](../../Tools/Codex/Task10C4/compare-player-runs.py)

복제된 Library로 빌드한 시험 Player는 누락된 씬 스크립트 참조와 프리팹 DB 준비 실패로 시작 단계에서 종료됐다. 최종 성능 측정에는 씬을 새로 임포트한 복사본의 Player를 사용했다. 장면, SubScene, Windows 프로필, 설정과 계측 코드 등 16개 입력의 해시를 대조했다. [제외한 실행](../../Logs/Codex/Task10C4/Final/Runs/package-check-500-default-1.json) / [입력 해시](../../Logs/Codex/Task10C4/benchmark-input-hashes.json)

## 최종 Windows Player 결과

9개 조건을 각각 3회씩 실행했다. P95는 각 반복에서 계산한 값의 중앙값이며, 단위는 ms다. 비교에 사용한 양쪽 표본은 활성 및 배정/이동 드론 수, 실물, 건물, 벨트, 자원, 납품과 제작 수가 시작과 종료에서 각각 일치했다. [일치한 전후 원본 목록과 집계](../../Logs/Codex/Task10C4/Measured/comparison.json) / [수정 후 원본 집계](../../Logs/Codex/Task10C4/Measured/after-summary.json)

| 활성 드론 / 초기 실물 | Development ON P95 | Development OFF P95 | Release P95 | Release P95 감소율 |
| --- | ---: | ---: | ---: | ---: |
| 100 / 3,000 | 18.20 → 16.85 | 14.03 → 13.30 | 13.43 → 12.62 | 6.02% |
| 250 / 7,000 | 53.77 → 43.90 | 42.14 → 34.49 | 41.76 → 33.67 | 19.37% |
| 500 / 10,000 | 270.93 → 82.38 | 261.06 → 72.51 | 254.44 → 70.00 | 72.49% |

500기 Release P95는 전 세 반복의 253.63~264.94ms에서 수정 후 68.53~71.19ms로 줄었다. 100기 Release P95는 전 13.09~13.66ms와 후 12.06~13.92ms로 일부 겹쳤고 대표값은 낮아졌다. 250기의 세 반복은 전 41.30~42.94ms에서 후 33.47~33.91ms로 줄었다. 500기 Release 종료 시점의 Windows 작업 집합 중앙값은 736.82→530.79MiB, 프로세스 전용 메모리는 955.37→949.44MiB였다. 이 수치는 종료 시점 표본이다.

| 500기 Development OFF 타임라인 (평균 ms/frame) | 수정 전 | 이동 판단 단계 | 최종 |
| --- | ---: | ---: | ---: |
| DroneTaskDecisionSystem 전체 | 154.09 | 38.16 | 37.18 |
| 그 안의 WaitForJobGroupID | 112.38 | 0.14 | 0.12 |
| PrepareMovementJob 워커 CPU 합계 | 1,179.55 | 40.38 | 36.26 |
| EvaluateFlightRoutesJob 워커 CPU 합계 | 36.24 | 7.18 | 6.60 |

각 타임라인은 237프레임이다. 워커 CPU 합계는 병렬 Job 스레드의 실행 시간을 더한 값이다. 후보 경로 조회 단계 전후의 Task Decision 차이는 약 0.98ms/frame이었고, 이동 판단 단계의 단일 Release P95는 최종 3회 표본의 편차 범위 안에 있었다. 큰 프레임 개선은 이동 판단 단계에서 확인됐다. 최종 타임라인에서도 Task Decision이 남은 주 구간이다. 후보 망 검사나 작업 조회에 대한 추가 최적화는 해당 구간의 개별 계측 근거를 사용한다. [수정 전 타임라인](../../Logs/Codex/Task10C3/final-timeline-summary.json) / [최종 ON/OFF 타임라인](../../Logs/Codex/Task10C4/Measured/timeline-summary.json)

두 Windows 빌드에서 C#과 Burst x64 AOT가 성공했다. 배치 빌드는 그래픽 디바이스 미사용 경고를 한 건씩 기록했고, 측정 Player는 Direct3D 11로 실행됐다. 수집 구간의 Player 오류는 0건이며, Development 검사 ON에서 정합성 위반도 0건이었다. 측정 시작과 종료에 정박/충전 중인 드론은 0기였다. 해당 동작은 관련 EditMode로 확인했다. [빌드 증거](../../Logs/Codex/Task10C4/Measured/build-evidence.json)

## 관련 회귀

최종 C# 및 테스트 어셈블리의 최신성을 확인했다. 관련 EditMode는 232/232 통과, 실패/생략/불확정 0건이었다. 이동 27, 귀환 18, 충전 19, 작업 계획 20, 배정 53, 정거장 철거 27, 재배정 18, 작업 요청 31, 취소 17, 실제 제품 그룹의 전력 중단/정거장 철거 2건을 실행했다. 새 사례는 수집 전 충전이 더 짧을 때의 경유 위치와 배터리 소비 및 배정 유지, 같은 출발과 도착을 공유하는 반입/반출의 경로 요청 단일 공개와 다음 틱 유지를 확인한다. [EditMode 원본](../../Logs/Codex/Task10C4/measured-editmode-final.json)
