# 이전 문서와 실행 기록 찾기

현행 규칙은 [문서 안내](../README.md)에서 찾는다. 아래 기록은 당시 소스, 장면, 테스트, 실행 환경에 적용된다.

## 기준 커밋

`009f87b0`은 문서 재구성 직전의 Git 스냅샷이다. 원본 설명, 결정의 경위, 로컬 증거 파일 경로는 그대로 열 수 있다.

```powershell
git ls-tree -r --name-only 009f87b0 -- Docs .agents
git show '009f87b0:AGENTS.md'
git show '009f87b0:Docs/Specifications/DroneTransportReservations.md'
```

| 찾는 기록 | `009f87b0`의 원본 경로 |
| --- | --- |
| 전환 범위와 완료 기준, C2 시나리오 | `Docs/architecture v2 plan/V2 Transition History.md` |
| 장면에서 수행한 Editor Play 회차 | `Docs/architecture v2 plan/V2 Editor Play Results.md` |
| Windows Player 500기 성능과 최적화 전후 | `Docs/architecture v2 plan/V2 Windows Player Performance Baseline.md` / `V2 Windows Player Optimization Results.md` |
| 전력/드론/시작 지급 통합 검증의 상세 범위 | `Docs/Development/V2DomainVerificationHistory.md` |
| Unity 6.6 리임포트 및 1081건 실행 당시 근거 | `AGENTS.md`의 핵심 데이터 / 월드 입력 절 |
| 저장 UI/Player와 예전 스키마의 검증 | `Docs/Specifications/GameSaveAndStartup.md` |
| 구성요소별 최초 계약, 당시 요구와 증거 링크 | `Docs/CodeMemory/Components` 및 `Docs/Specifications` |
| 기존 작업 문서에서 새 페이지 찾기 | [이전 경로 표](PreviousPaths.md) |

V2 계획/전체 진행표의 정리 전 원본은 `5a748c1e`의 `Docs/architecture v2 plan`에서 확인한다. 저장/복원 전용 테스트 제거는 `22ebb78c`, 유체원의 자원 노드 통합은 `b2f2af85` 변경을 확인한다.

원본 문서의 `Logs/…`는 Git에서 제외한 당시 로컬 증거 경로다. 검증용 워크스페이스와 원본 main의 로그 위치가 다를 수 있다. 파일이 현재 존재하는지와 당시 수행한 검증의 판정은 각각 확인한다.
