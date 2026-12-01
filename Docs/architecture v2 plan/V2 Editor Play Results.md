# V2 Editor Play 통합 검증 결과

2026-11-04 / `architecture-v2` / `04e11391d6fd0e200e796c296feb5cdaca7b61a3`

사용자 확정 1A에 따라 Unity `6000.4.11f1`의 Editor Play에서 [V2 Test Scene](../../Assets/Scenes/V2%20Test%20Scene.unity)을 저장 상태 그대로 시작했다. 자동 로드 [SubScene](../../Assets/Scenes/V2%20Test%20Scene/sub.unity)과 새 Default ECS World를 사용했다. [시작 전 Editor 상태](../../Logs/Codex/Task10C2/preflight.json) / [Play 진입](../../Logs/Codex/Task10C2/play-start.json)

Unity CLI `1.0.0-beta.16`에서 실제 Game View에 Input System 키보드/마우스 이벤트를 보내고, 화면 캡처와 읽기 전용 ECS 조회를 남겼다. 드롭다운으로 막힌 연구 재료 반입/제작기 레시피는 기존 제품 요청 API를 사용해 후단만 별도로 확인했다. 사용자 직접 조작, Windows Player, 새 EditMode 실행은 이번 결과에 포함하지 않는다. Game View 포커스가 풀린 구간에는 합성 입력이 중단됐으며, 접수 여부는 입력 기록과 ECS로 대조했다.

## C2-01~C2-10 1차 판정

**통과 2 / 실패 1 / 미수행 7.** 미수행은 확인된 하위 흐름이 있어도 필수 조건 일부의 근거가 부족한 항목이다.

| ID | 판정 | 화면/ECS에서 확인한 결과 | 남은 확인 |
| --- | --- | --- | --- |
| C2-01 | 통과 | 저장 장면에서 DB Ready 1 / Fatal 0 / 부트스트랩 기록 1. 원점 주 시설 1개에 철/구리/철봉/구리봉 각 30개와 드론 10개를 확인했다. 주 시설이 전력망과 정거장 대표에 참가했고, 초기 자원 23개와 바닥/건물이 표시됐다. 마지막 관측에도 같은 주 시설 1개와 부트스트랩 기록 1개였다. [시작 화면](../../Assets/Logs/Codex/Task10C2/C2-01-start.png) / [시작 ECS](../../Logs/Codex/Task10C2/C2-01-start.json) / [마지막 ECS](../../Logs/Codex/Task10C2/C2-final-world.json) | |
| C2-02 | 통과 | 카메라 이동/줌, 숫자키 선택과 Esc 해제를 확인했다. R 후 벨트 3개를 드래그 배치했고, Ctrl+C로 3개를 복사해 묶음 배치를 접수했다. Delete 드래그는 범위 작업을 접수했다. 벨트 모드에서 실제 연구 UI 위 클릭은 월드 배치를 생성하지 않았다. [이동/줌](../../Logs/Codex/Task10C2/C2-02-03-build-a-input.txt) / [회전/드래그](../../Logs/Codex/Task10C2/C2-02-drag-rotate-input.txt) / [복사/범위](../../Logs/Codex/Task10C2/C2-02-copy-delete-input.txt) / [UI 차단 ECS](../../Logs/Codex/Task10C2/C2-02-click-real-ui-ecs.json) | 실제 키보드/마우스의 조작감과 창 전환 복귀는 사용자 직접 확인 목록에 분리했다. 이 행의 Delete 확인 범위는 요청 접수까지다. |
| C2-03 | 미수행 | 전신주/연구건물의 현장 생성과 완공, 주 시설과 같은 전력망 참가 및 수요 경합 시 공급률 약 0.67을 확인했다. 석탄 발전 연구 완료 후 실제로 발전기를 완공했다. 벨트가 석탄을 공급했고 연구 중 발전기 잔여 연료 에너지가 530.43 → 459.82 → 425.59로 감소했다. [공급 ECS](../../Logs/Codex/Task10C2/C2-03-08-coal-progress.json) / [건설 화면](../../Assets/Logs/Codex/Task10C2/C2-03-generator-build.png) / [완공 ECS](../../Logs/Codex/Task10C2/C2-02-drag-rotate-ecs.json) / [연료 관측 1](../../Logs/Codex/Task10C2/C2-10-pan-east-ecs.json) / [연료 관측 2](../../Logs/Codex/Task10C2/C2-10-pan-west-ecs.json) / [연료 관측 3](../../Logs/Codex/Task10C2/C2-10-pan-return-ecs.json) | 전신주 제거 시 망 분리와 재연결. 시도한 범위 입력에서는 전신주 제거가 접수되지 않았다. |
| C2-04 | 미수행 | 철광석 채굴 → 벨트 → 제작기 → 벨트 → 창고 흐름에서 광맥 잔량 감소와 창고의 철 입고를 확인했다. 제작기 레시피 1은 기존 요청 API를 사용했다. [생산 ECS](../../Logs/Codex/Task10C2/C2-04-05-08-first-production.json) / [생산 라인 화면](../../Assets/Logs/Codex/Task10C2/C2-02-05-drag-build.png) / [후속 생산 ECS](../../Logs/Codex/Task10C2/C2-03-08-coal-progress.json) | 레시피/필터 UI 변경, 분배/합류의 경합과 연결 변경 뒤 수량/소유권 대조. |
| C2-05 | 미수행 | 건설과 운반 수요로 출고했고 활성 드론의 실제 이동/적재 및 배터리 감소를 확인했다. 예를 들어 `Entity(384:9)`는 적재 1개로 이동하며 88.28 → 85.95로 감소했고, `Entity(382:1)`는 주 시설 정박 중 79.09 → 80.02로 충전됐다. 드론 물류 재료 운반 종료 후 활성 드론 0 / 주 시설 수납 10개였다. [건설/드론 화면](../../Assets/Logs/Codex/Task10C2/C2-03-generator-build.png) / [이동/충전 타임라인](../../Logs/Codex/Task10C2/C2-05-drone-timeline.txt) / [수납 ECS](../../Logs/Codex/Task10C2/C2-10-pan-return-ecs.json) | 동일 수행자의 연속 재배차, 네트워크 경계, 충전 전력 중단/복구. |
| C2-06 | 미수행 | 정보 UI에서 기본 철광석 반입 요청을 접수해 대기 작업이 생긴 뒤 취소를 눌렀다. 이후 해당 작업이 사라졌다. 복사 직후 범위 명령은 접수됐으나 실물/예약 정산의 근거까지 수집하지 못했다. [대기 작업 ECS](../../Logs/Codex/Task10C2/C2-07-dropdown-confirm-ecs.json) / [취소 입력](../../Logs/Codex/Task10C2/C2-03-04-iron-line-input.txt) / [이후 ECS](../../Logs/Codex/Task10C2/C2-03-04-iron-line-ecs.json) | 공사/유효 운반의 미수집·적재 취소, 목적지 소실, 바닥 회수, 일반 철거/환급과 정거장 전원 이관. |
| C2-07 | 실패 | 연구건물 정보의 품목 드롭다운에 실제 포인터 이벤트가 도착했으나 선택 목록이 열리지 않았다. 반입 버튼은 기본 철광석 입력 요청을 만들었다. 같은 Play의 Console에 UIElements 오류 4건이 추가됐다. [실패 화면](../../Assets/Logs/Codex/Task10C2/C2-07-dropdown-confirm.png) / [포인터 이벤트](../../Logs/Codex/Task10C2/C2-07-pointer-events.txt) / [요청 ECS](../../Logs/Codex/Task10C2/C2-07-dropdown-confirm-ecs.json) / [Console](../../Logs/Codex/Task10C2/C2-final-console-errors.json) | 10B.3에서 품목 선택 실패를 재현/수정한 뒤 영역별 반입/반출, 생산품 반입 거부, 연구 입력 반출, 설정, 정거장 수동 조작, 결과 표시와 완공 선택 전환을 실제 클릭으로 재확인한다. |
| C2-08 | 미수행 | 연구 패널에서 선행 조건/상세를 조회하고 시작을 클릭했다. 재료는 기존 반입 요청 API로 공급했다. 실제 전력/재료로 연구 4종이 100에 도달했다. 석탄 발전기를 완공했고 드론 정거장 배치 모드가 해금됐다. [조회 화면](../../Assets/Logs/Codex/Task10C2/C2-08-view-root.png) / [진행 화면](../../Assets/Logs/Codex/Task10C2/C2-10-pan-return.png) / [완료 ECS](../../Logs/Codex/Task10C2/C2-final-world.json) / [정거장 선택 입력](../../Logs/Codex/Task10C2/C2-02-ui-guard-input.txt) | 연구 변경 전후 진척 보존/잉여 회수, 해금 레시피의 실제 적용. 현재 [제품 설정](../../Assets/Resources/Config/ResearchConfig.json)의 보상은 건물/레시피 해금으로 구성돼 속도 보상을 이 저장 장면의 기본 흐름에서 실행하지 못했다. |
| C2-09 | 미수행 | 석탄 발전기 현장의 파란 고스트/윤곽과 작업 드론을 캡처했다. ECS에서 같은 좌표의 현장이 완공 건물로 바뀌었다. [현장 화면](../../Assets/Logs/Codex/Task10C2/C2-03-generator-build.png) / [현장 ECS](../../Logs/Codex/Task10C2/C2-03-generator-build-ecs.json) / [완공 화면](../../Assets/Logs/Codex/Task10C2/C2-02-drag-rotate.png) / [완공 ECS](../../Logs/Codex/Task10C2/C2-02-drag-rotate-ecs.json) | 고스트와 완공 메시의 회전/크기/정렬 대조, 철거 대기 연구 문구, 작업/드론 상태 전환과 종료/취소 뒤 표시 회수. |
| C2-10 | 미수행 | 줌과 실제 카메라 이동으로 `(61.67, 24.76)` / `(-63.68, -29.83)` 부근을 지나 원점 부근으로 복귀했다. 완료 청크 맵은 30 → 62 → 96 → 99였다. 원점 바닥 오브젝트가 먼 위치에서 사라지고 복귀 시 다시 표시됐다. [양수 화면](../../Assets/Logs/Codex/Task10C2/C2-10-pan-east.png) / [음수 화면](../../Assets/Logs/Codex/Task10C2/C2-10-pan-west.png) / [복귀 화면](../../Assets/Logs/Codex/Task10C2/C2-10-pan-return.png) / [복귀 ECS](../../Logs/Codex/Task10C2/C2-10-pan-return-ecs.json) | 화면비 변경, 같은 경로 반복 시 요청/자원 중복 비교, 확대 상태의 타일 경계 및 건물/자원 정렬. 복귀 중 3개가 더 생성됐으므로 전체 경로 재방문의 중복 없음으로 판정하지 않았다. |

## 2차 실행과 당시 판정

같은 커밋의 저장 V2 Test Scene을 새 Default ECS World에서 다시 실행했다. Game View 입력과 기존 제품의 배치/운반/설정 요청 API를 사용하고, 화면과 ECS 원본을 읽었다. API는 게임 플레이의 요청 접수 경계에서 호출했다. 2차의 UI 입력, API 호출, 읽기 전용 관측은 각 원본에 표시한다. [시작 장면](../../Logs/Codex/Task10C2/R2-preflight.json) / [Play 시작](../../Logs/Codex/Task10C2/R2-play-start.json)

**2차까지 통과 7(C2-01/02/03/05/06/09/10) / 실패 2(C2-04/07) / 미수행 1(C2-08의 속도 보상).** C2-01/02/07은 1차 판정을 사용한다. 이 표의 판정은 1차와 2차의 관측을 근거로 한다. C2-08의 최신 판정은 아래 3차 실행에 기록했다.

| ID | 2차 당시 판정 | 2차에서 확인한 결과와 근거 |
| --- | --- | --- |
| C2-03 | 통과 | 실제 Delete 범위로 전신주 `(-4,-2)`를 철거하자 외곽 전력망이 분리되고 채굴기/제작기의 공급률이 0이 됐다. 같은 셀에 전신주를 다시 배치하자 주 시설과 같은 망에 연결되고 공급률이 약 1로 회복됐다. 1차의 실제 석탄 발전/연료 소비와 함께 확인했다. [분리 ECS](../../Logs/Codex/Task10C2/R2-power-bridge-demolition-ecs.json) / [복구 ECS](../../Logs/Codex/Task10C2/R2-power-bridge-reconnect-ecs.json) |
| C2-04 | 실패 | 석탄을 두 갈래로 분배했다. 출력 벨트를 돌려 합류 입력 양쪽에 실물이 대기하게 했고, 방향 복구 뒤 두 실물이 같은 ID로 창고에 들어갔다. 제작기 레시피 3에서 철봉 2개가 실제 입고됐다. 그러나 창고 필터를 AllowAll에서 석탄 Blacklist로 바꾸자 기존 석탄 38개가 올바른 Owner로 유지된 상태를 불변식 검사가 위반으로 보고 Play를 일시정지했다. 필터/레시피 변경은 제품 설정 요청 API로 실행했다. 품목 선택 UI 실패는 C2-07을 따른다. [분배/합류 화면](../../Assets/Logs/Codex/Task10C2/R2-routing-blocked.png) / [실물 타임라인](../../Logs/Codex/Task10C2/R2-routing-timeline.txt) / [레시피/생산 ECS](../../Logs/Codex/Task10C2/R2-return-first-ecs.json) / [필터 적용 ECS](../../Logs/Codex/Task10C2/R2-filter-after.json) / [불변식 보고](../../Logs/InvariantErrors/invariant_error_20261104_163647_8db74101d73e4c6688caff4c060a85e8_38.txt) |
| C2-05 | 통과 | 범위 밖 `(60,25)` 현장은 드론 0인 상태에서 미배정으로 남았다. 전신주 철거로 정거장 공급률이 0일 때 `Entity(389:9)`가 정박 후 배터리 약 32.76으로 충전 대기했다. 전력 복구 뒤 같은 드론이 충전되어 배터리 100으로 수납됐다. 연속 수요에서는 `Entity(386:9)`가 재수납 없이 작업 `Entity(725:1)`에서 `Entity(728:1)`로 재배차됐다. 연속 배치 후 양수 잔량으로 정거장 경로가 없는 드론 2기는 기존 귀환 계약의 활성 대기(`WaitingForStation`) 상태도 확인했다. [범위 밖 ECS](../../Logs/Codex/Task10C2/R2-east-ghost-ecs.json) / [무전력 ECS](../../Logs/Codex/Task10C2/R2-station-power-cut-ecs.json) / [전력 복구/충전 타임라인](../../Logs/Codex/Task10C2/R2-station-timeline.txt) / [연속 재배차](../../Logs/Codex/Task10C2/R2-reassignment-timeline.txt) / [귀환 계약](../Specifications/DroneReturnAndDispatch.md) |
| C2-06 | 통과 | 범위 밖 공사 현장을 우클릭으로 취소했다. 유효 운반은 미수집과 적재 3개 시점에 각각 취소했고, 적재품 3개는 같은 ID로 주 시설에 복귀했다. 적재 중 목적지 창고 철거에서도 화물 3개가 주 시설에 복귀했고, 바닥에 떨어진 철 환급 2개를 단일 범위 요청으로 회수했다. 종료 작업 3개의 운반 예약 잔류는 0이었다. 정거장 `(0,10)`의 보관 드론 `Entity(389:9)`가 `(6,10)`에 수납된 다음 원래 정거장이 철거됐다. 운반 취소/목적지 철거/환급 회수는 제품 요청 API, 현장 취소/정거장 철거는 실제 입력으로 실행했다. [현장 취소 화면](../../Assets/Logs/Codex/Task10C2/R2-east-cancel.png) / [미수집/적재 취소](../../Logs/Codex/Task10C2/R2-transport-cancel-timeline.txt) / [목적지 소실/환급](../../Logs/Codex/Task10C2/R2-destination-loss-timeline.txt) / [정거장 이관](../../Logs/Codex/Task10C2/R2-station-timeline.txt) / [예약 확인](../../Logs/Codex/Task10C2/R2-final-check.json) |
| C2-08 | 미수행 | 소재 가공 도중 물류 분배로 전환했다. 전환 직전 마지막 관측은 20이었고 전환이 확정된 뒤 소재 가공 30이 남았다. 소재 가공을 다시 시작해 30에서 재개했다. 드론 물류를 선택하자 기존 연구건물의 철 1개/구리 2개에 자동 회수 작업이 생겼고 주 시설 재고가 그 수만큼 증가했다. 레시피 3을 적용해 실제 철봉을 생산했다. 제품 JSON에는 속도 보상이 없어 이 실행에서 해당 경로를 검증하지 못했다. [전환 ECS](../../Logs/Codex/Task10C2/R2-study-switch-away-ecs.json) / [복귀 ECS](../../Logs/Codex/Task10C2/R2-study-resume-ecs.json) / [잉여 회수](../../Logs/Codex/Task10C2/R2-research-recovery-timeline.txt) / [철봉 생산 ECS](../../Logs/Codex/Task10C2/R2-return-first-ecs.json) / [제품 연구 설정](../../Assets/Resources/Config/ResearchConfig.json) |
| C2-09 | 통과 | Right 벨트의 예정 메시와 완공 메시를 같은 셀에서 대조했다. 위치 XY, 기본 회전/크기가 같고 고스트는 표시 깊이만 다르다. 완공 후 표식이 회수됐다. 기본 그래픽을 유지하고 방향에 따른 footprint를 별도 표식으로 그리는 기존 표시 계약을 적용했다. 연구건물 철거 대기 중 붉은 X와 `철거 대기 / 연구 중단` 문구가 표시됐고 대상 삭제 뒤 모두 사라졌다. 실제 작업 목록의 진행 행과 완료 뒤 빈 목록, 드론 선택 상세의 상태/배터리도 확인했다. [고스트/완공 측정](../../Logs/Codex/Task10C2/R2-ghost-comparison-timeline.txt) / [철거 대기 화면](../../Assets/Logs/Codex/Task10C2/R2-research-demolition-label.png) / [표시 회수 타임라인](../../Logs/Codex/Task10C2/R2-research-demolition-timeline.txt) / [진행 작업 화면](../../Assets/Logs/Codex/Task10C2/R2-task-list-active.png) / [종료 작업 화면](../../Assets/Logs/Codex/Task10C2/R2-task-list-settled.png) / [드론 상세](../../Assets/Logs/Codex/Task10C2/R2-drone-detail-exact.png) / [표시 계약](../Specifications/ResearchAndTaskPresentation.md) |
| C2-10 | 통과 | 가로 1920×1080에서 세로 1080×1920으로 바꾸어 바닥 표시를 확인하고 원래 가로형으로 복원했다. 같은 양수/음수 왕복 경로의 1회차와 2회차 모두 완료 청크 좌표 98개, Pending 0, 종류별 자원 수가 일치했다. 마지막 자원 134개에서 중복 셀 0이었다. 양·음 청크 경계와 벨트 정렬을 확대 화면에서 확인하고, 별도 확대 화면에서 철광석 3곳의 스프라이트와 바닥 정렬을 ECS 셀/렌더 위치와 대조했다. 시야 이탈/복귀 때 바닥 회수/재표시는 1차에서 확인했다. [세로형 ECS](../../Logs/Codex/Task10C2/R2-portrait-world-ecs.json) / [왕복 1 ECS](../../Logs/Codex/Task10C2/R2-return-first-ecs.json) / [왕복 2 ECS](../../Logs/Codex/Task10C2/R2-repeat-loop-ecs.json) / [양수 경계 확대](../../Assets/Logs/Codex/Task10C2/R2-chunk-boundary-close.png) / [음수 경계 확대](../../Assets/Logs/Codex/Task10C2/R2-negative-boundary-close.png) / [철광석 확대](../../Assets/Logs/Codex/Task10C2/R2-resource-alignment-close.png) / [철광석 셀/렌더 위치](../../Logs/Codex/Task10C2/R2-resource-alignment-candidates.json) |

### 2차 오류와 복구

창고 `(319:47)`에서 석탄 38개의 실물/Owner가 보존됐고 신규 입고 조건은 석탄을 거부하도록 변경됐다. 이 상태는 필터 변경 시 기존 보관 실물을 보존하는 계약에 부합한다. `WorldInvariantValidationSystem`은 기존 보관품에도 새 필터를 적용해 프레임 43,818에 `StorageInvariant` 보고 38건을 생성하고 `Debug.Break()`로 Play를 멈췄다. 2차 Console에 새 Error 로그는 0건이었으며 불변식 보고는 파일로 별도 집계했다. 같은 제품 설정 요청으로 테스트 필터를 AllowAll로 되돌리고 Play를 재개했다. 마지막 읽기 시 Play 진행 중, ECS Fatal 0, 저장 장면 dirty false였다. Task 10B.3의 필터/검증 계약 이슈로 연결한다. [필터 계약](../Specifications/WorldConstructionInput.md) / [Pause 상태](../../Logs/Codex/Task10C2/R2-stalled-status.json) / [Console 원본](../../Logs/Codex/Task10C2/R2-console-final.json) / [복구 요청](../../Logs/Codex/Task10C2/R2-recover-invariant-pause.json) / [최종 ECS](../../Logs/Codex/Task10C2/R2-final-check.json)

## 3차 실행 / C2-08 연구 속도 보상

**3차까지 통과 8(C2-08의 속도는 검증용 설정) / 실패 2(C2-04/07) / 미수행 0**이다. C2-08의 시작/전환/진척 보존/잉여 회수/해금은 1·2차 제품 설정의 실행을 사용하고, 속도 보상은 아래 별도 입력을 사용한 Editor Play를 근거로 한다.

기준 커밋의 추적 파일을 복사한 별도 프로젝트에서 같은 저장 V2 Test Scene과 자동 로드 SubScene을 Unity 6000.4.11f1 Editor Play(batchmode)로 실행했다. 복사본의 JSON에만 벨트 기본 속도 6.0, 네 종류의 속도 25%를 보상하는 검증 연구와 진행 측정용 연구를 넣었다. 두 연구의 재료를 빈 목록으로 두어 속도 관측 중 재료 대기를 제거했다. 벨트는 제품 기본값 7.5가 이미 설정 검증의 상한이라 검증용 기본값을 따로 두었다. 원본의 연구/건물 설정 해시는 실행 전후 일치했다. [검증용 설정](../../Logs/Codex/Task10C2/R3-snapshot.json) / [원본 해시 대조](../../Logs/Codex/Task10C2/R3-original-config-verified.json) / [장면과 Editor 모드](../../Logs/Codex/Task10C2/R3-scene.json) / [Play 시작](../../Logs/Codex/Task10C2/R3-play-start.json)

제품의 배치/레시피/연구 선택 요청으로 채굴기, 제작기, 연구건물, 벨트와 전력망을 준비했다. 보상 연구는 실제 연구 주기를 완료했고 프레임 11,734에 완료 진척 10과 네 보너스 0.25를 읽었다. 같은 생산 라인과 측정 연구에서 보상 완료 전후 각 20초 구간의 실제 ECS 진행도 증가량을 비교했다. 채굴/제작/연구는 공급이 반영된 틱 시간으로, 벨트는 같은 실물이 같은 셀 안에서 이동한 틱 시간으로 정규화했다. 표는 양쪽 유효 표본의 중앙값이다. [설정 로드 및 배치 요청](../../Logs/Codex/Task10C2/R3-place.json) / [완료/게시 시점](../../Logs/Codex/Task10C2/R3-speed-events.txt) / [프레임 원본](../../Logs/Codex/Task10C2/R3-speed-frames.csv) / [표본/계산 결과](../../Logs/Codex/Task10C2/R3-speed-summary.json)

| 소비 경로 | 보상 전 → 후 | 전 / 후 표본 |
| --- | --- | --- |
| 채굴 진행도/공급 시간 | 0.100 → 0.125 | 2,913 / 2,863 |
| 제작 진행도/공급 시간 | 1.00 → 1.25 | 1,023 / 387 |
| 벨트 실물 이동(칸/초) | 6.00 → 7.50 | 200 / 86 |
| 연구 주기 진행/공급 시간 | 1.00 → 1.25 | 2,913 / 2,861 |

기존 채굴/제작/벨트 기본 속도는 유지됐다. 마지막 관측은 DB Ready 1 / ECS Fatal 0이었다. 이번 실행에서 추가 Console Error 0건 / 경고 20건 / 불변식 보고 0건이었다. 3차 증거는 Play 프레임과 ECS/Console이며 화면 및 사용자 직접 조작 증거는 1·2차 기록에서 구분한다. [최종 ECS](../../Logs/Codex/Task10C2/R3-observe.json) / [Console 기준](../../Logs/Codex/Task10C2/R3-console-before.json) / [Console 최종](../../Logs/Codex/Task10C2/R3-console-final.json)

## 1차 오류와 검증 경계

- 같은 Pipeline 로그 세션의 Play 전 커서 98 이후 `Could not find rootVisualContainer...` 오류가 4건 추가됐다(seq 119~122). 스택의 `UIElementsRuntimeUtilityNative.UpdatePanels`와 별도로 드롭다운 포인터 도달/목록 미표시를 확인했다. 오류의 근본 원인은 이번 검증에서 확정하지 않았다. 이전 Sprite/설정 검증 오류 7건은 이번 실행 오류 집계에서 분리했다. [기준 Console](../../Logs/Codex/Task10C2/console-before.json) / [최종 오류](../../Logs/Codex/Task10C2/C2-final-console-errors.json)
- 추가 경고 21건은 런타임 `OnUpdate` Lookup 생성 18건과 PanelSettings 테마 미지정 3건이었다. Lookup 경고는 Task 10C.3 측정 때 확인할 대상으로 연결한다. 마지막 관측은 Play 프레임 93,786 / ECS Fatal 0 / Pending 청크 0이었다. [경고](../../Logs/Codex/Task10C2/C2-final-console-warnings.json) / [최종 Console 상태](../../Logs/Codex/Task10C2/C2-final-console-status.json) / [최종 ECS](../../Logs/Codex/Task10C2/C2-final-world.json)
- 화면과 관측 원본은 이 작업 공간의 Git 제외 경로에 보존했다. 문서의 판정/수치는 원본이 없는 작업 공간에서도 읽을 수 있다.

## 창고 필터와 HUD 수정 후 재검증

V2 Test Scene과 제품 기본 Config를 복사한 검증 프로젝트에서 수정본을 실행했다. 화면 입력은 Unity Input System에 합성 포인터 이벤트를 보냈고, 준비 건설은 기존 제품 배치 요청을 사용했다. 새 Play의 Console 오류 0 / 경고 17 / 검사 위반 0을 확인했다. C# 컴파일과 런타임/테스트 어셈블리 최신성, 선택 EditMode 70/70도 확인했다. 테스트는 창고/제작기 검증, 기존 재고 보존, 패널 루트 팝업과 닫기 누름 차단, 건설/정보/연구 뷰를 포함한다. [Play 요약](../../Logs/Codex/Task10C2/C2Fix-play-summary.json) / [EditMode 결과](../../Logs/Codex/Task10C2/C2Fix-tests-final.json)

- **C2-04 재현 통과.** 창고 필터 UI에서 석탄 입고를 금지했다. 필터 적용 뒤 재고 13개는 1,576프레임 뒤에도 동일한 ID/슬롯/Owner를 유지했다. 신규 석탄 3개는 벨트에 머물렀고 전체 허용으로 복구하자 같은 실물이 창고에 들어갔다. Play 일시정지와 불변식 보고는 없었다. 2차의 실제 분배·합류/제작 증거와 합쳐 C2-04를 통과로 판단한다. [필터 적용 화면](../../Assets/Logs/Codex/Task10C2/C2Fix-stock-filtered.png) / [대기 실물](../../Logs/Codex/Task10C2/C2Fix-stock-after-wait.json) / [허용 복구 ECS](../../Logs/Codex/Task10C2/C2Fix-stock-admission-restored-ecs.json)
- **C2-07 품목 팝업 실패 재현 통과.** 건설 바/정보/연구·작업 문서 3개가 같은 패널과 테마를 사용했다. 연구·작업 뷰를 비활성/활성화할 때 문서 수는 3→2→3으로 바뀌고 패널은 유지됐다. 정보 패널에서 구리를 선택해 주 시설 일반 보관 반입 요청을 만들었다. 팝업을 닫는 첫 클릭은 선택을 유지했고, 같은 위치의 다음 클릭은 월드 선택을 해제했다. 품목 실패와 입력 차단의 재검증 범위이며 C2-07의 정거장 수동 조작, 영역별 운반, 레시피, 완공 시 선택 전환 등 전체 흐름은 별도 확인이 남는다. [품목 팝업 화면](../../Assets/Logs/Codex/Task10C2/C2Fix-item-menu-open.png) / [구리 요청 ECS](../../Logs/Codex/Task10C2/C2Fix-item-selected-ecs.json) / [닫기 입력](../../Logs/Codex/Task10C2/C2Fix-dismiss-click-input.txt) / [공유 수명](../../Logs/Codex/Task10C2/C2Fix-hud-lifetime.json)

## C2-04/C2-07 후속 Editor Play

같은 수정본의 저장 V2 Test Scene과 제품 기본 Config를 검증용 복사본에서 실행했다. 준비용 건물/재료에는 기존 제품 요청을 사용했다. 포커스와 준비 상태를 잃은 첫 실행은 제외하고 새 Play의 결과를 기록했다. 위치 선택, 드롭다운, 수량 변경, 적용 및 운반 버튼은 Unity Input System 합성 포인터로 조작했다. 정거장 출고 버튼은 같은 방식으로 누르고, 정박/수납은 자동 정거장 요청이 켜진 상태에서 역할 전환 프레임에 같은 UI 버튼으로 `NavigationSubmitEvent`를 보냈다. [재시작](../../Logs/Codex/Task10C2/C2Full-restart-play.json) / [결과 요약](../../Logs/Codex/Task10C2/C2Full-summary.json)

| 항목 | 관측 결과 |
| --- | --- |
| C2-04 창고 입고 필터 | 철을 차단해도 기존 철 1개의 ID/슬롯/Owner가 유지됐다. 벨트에서 대기한 철 4개는 전체 허용 후 같은 ID로 창고에 입고됐다. Play 정지/불변식 위반은 0이었다. [차단 ECS](../../Logs/Codex/Task10C2/C2Full-blocked-iron.json) / [허용 ECS](../../Logs/Codex/Task10C2/C2Full-admitted-iron.json) |
| C2-07 일반 보관/수량 | 건물 정보에서 수량 레이블을 드래그해 2로 바꿨다. 새 창고 일반 보관에 구리 2개를 반입하고 같은 영역에서 2개를 반출했다. 반출 작업은 납품 2/2에서 닫혔고 두 접수 결과는 `Create: Created`였다. [반입 ECS](../../Logs/Codex/Task10C2/C2Full-general-import-ecs.json) / [반출 ECS](../../Logs/Codex/Task10C2/C2Full-general-export-ecs.json) |
| C2-07 입력/생산품/설정 | 제작기 레시피 1을 적용하고 Product를 선택하자 반입 버튼은 비활성화되고 반출 버튼은 활성화됐다. 반출한 철 1개가 같은 ID로 창고에 들어갔다. 이후 레시피 3을 적용하고 Input 철 2개를 반입해 철봉을 생산했다. 연구건물 Input은 철 2개가 반입된 뒤 구리 대기로 진척 0인 상태에서 미소비 철 2개를 반출해 납품 2/2를 확인했다. 입고 필터 변경은 C2-04의 실제 클릭으로 확인했다. [생산품 화면](../../Assets/Logs/Codex/Task10C2/C2Full-product-draft.png) / [실물과 작업 타임라인](../../Logs/Codex/Task10C2/C2Full-timeline.txt) / [입력 운반 타임라인](../../Logs/Codex/Task10C2/C2Full-timeline-input.txt) / [레시피/제작 입력 ECS](../../Logs/Codex/Task10C2/C2Full-crafter-input-ecs.json) / [연구 입력 반출 ECS](../../Logs/Codex/Task10C2/C2Full-research-export-ecs.json) |
| C2-07 선택 전환 | 창고 현장 `Entity(443:3)`을 클릭해 선택했다. 완공 뒤 새 클릭 없이 완공 창고 `Entity(448:5)`가 선택되고 정보 화면도 전환됐다. [선택 타임라인](../../Logs/Codex/Task10C2/C2Full-timeline.txt) / [완공 후 화면](../../Assets/Logs/Codex/Task10C2/C2Full-site-selection.png) |
| C2-07 정거장 수동 조작/결과 | 기본 연구로 해금한 정거장을 실제로 완공했다. 출고/정박/수납 결과 `Activate: Applied` / `Dock: Applied` / `Store: Applied`와 동일 드론 ID의 보관→활성→정박→동일 정거장 수납을 확인했다. 한 프레임에 정박을 두 번 제출하자 정박은 한 번만 적용되고 중복 결과 `Dock: Duplicate`가 UI에 표시됐다. [수동 전환](../../Logs/Codex/Task10C2/C2Full-station-success-timeline.txt) / [중복 결과](../../Logs/Codex/Task10C2/C2Full-station-manual-timeline.txt) / [수납 결과 화면](../../Assets/Logs/Codex/Task10C2/C2Full-station-success.png) |

후속 Play에서 C2-04는 통과했다. C2-07은 위 입력 방식으로 기능 확인을 마쳤으며 사용자 직접 조작/시각 확인은 아래 목록으로 구분한다. 최종 ECS Fatal 0 / 불변식 위반 0, 새 Console 오류 0 / 경고 18을 관찰했다. [Console 시작](../../Logs/Codex/Task10C2/C2Full-restart-baseline.json) / [Console 종료](../../Logs/Codex/Task10C2/C2Full-console-final.json)

## Unity MCP 조작과 표시 확인

2026-11-04 같은 수정본과 제품 기본 설정을 가진 복사본의 저장 V2 Test Scene에서 새 Editor Play를 실행했다. 복사본 경로에 고정한 Unity MCP로 키 입력, Input System 포인터 시퀀스, 화면 캡처와 ECS 조회를 실행했다. 실제 창 전환에만 OS 창 활성화를 사용했다. 건물과 재료 준비는 기존 제품 요청을 사용했다. 네 항목의 이번 판정은 **통과 3 / 실패 1(C2-07 수량 표시 대비)**이다. [MCP 대상과 Play 시작](../../Logs/Codex/Task10C2/C2Visual-initialize-mcp.json) / [측정 요약](../../Logs/Codex/Task10C2/C2Visual-summary.json)

| 항목 | 판정 | 이번 확인 |
| --- | --- | --- |
| C2-02 입력/포커스 | 통과 | 건설 모드에서 연구 버튼 클릭 전후의 배치 접수 순번은 10으로 유지됐다. 회전한 벨트 드래그 3개, 3개 복사/묶음 배치와 Delete 범위 접수, 줌 5→10을 확인했다. W를 누른 채 검증 창을 벗어나고 복귀했다. 복귀 뒤 35프레임 동안 카메라 Y=12.5961과 배치 접수 순번 12가 그대로였다. 새 W 입력은 Y=15.2848로 이동시켰다. [UI 차단 MCP 기록](../../Logs/Codex/Task10C2/C2Visual-ui-block-live-mcp.json) / [건설 입력](../../Logs/Codex/Task10C2/C2Visual-construction-input-input.txt) / [포커스 로그](../../Logs/Codex/Task10C2/C2Visual-focus-motion.csv) / [복귀 상태](../../Logs/Codex/Task10C2/C2Visual-focus-return-mcp.json) |
| C2-07 건물 정보 | **실패(표시)** | 가로와 세로 화면에서 품목 목록이 열렸고 캡처한 목록은 화면 안에 들어왔다. 구리/일반 보관/수량 2와 ECS 접수값이 일치했다. 세로 화면에서 첫 바깥 클릭은 팝업만 닫았고 다음 클릭이 월드 선택을 해제했다. 레시피 1 적용/Product 반입 비활성화, Stone 차단, 주 시설 `Activate: Applied`를 확인했다. **수량 값 2는 흰색 `#FFFFFF`이며 필드 배경은 `#F0F0F0`로 대비 약 1.14:1**이다. 반입 버튼도 흰 글자/`#BCBCBC` 배경으로 약 1.90:1이다. 값과 버튼 글자의 표시 개선이 필요하다. [가로 팝업](../../Assets/Logs/Codex/Task10C2/C2Visual-hud-landscape-click.png) / [세로 팝업](../../Assets/Logs/Codex/Task10C2/C2Visual-hud-portrait.png) / [구리 접수](../../Logs/Codex/Task10C2/C2Visual-hud-request-mcp.json) / [닫기 입력](../../Logs/Codex/Task10C2/C2Visual-portrait-dismiss-floor-input.txt) / [실제 스타일과 정거장 결과](../../Logs/Codex/Task10C2/C2Visual-hud-station-style-mcp.json) / [수량/버튼 화면](../../Assets/Logs/Codex/Task10C2/C2Visual-hud-station-style.png) |
| C2-08/09 연구·작업 표시 | 통과 | 소재 가공 완료 100, 물류 분배 진행 40, 철거 대기 상태 문구와 붉은 표식이 각 ECS 상태에 맞았다. 철거 뒤 문구/표식이 사라졌다. Right 벨트 현장과 완공 건물의 같은 셀, 메시 크기와 기본 회전을 비교했고 완공 뒤 공사 표식이 사라졌다. 범위 밖 창고 현장을 우클릭 취소했을 때 현장/표식이 각각 1→0으로 바뀌었다. [연구 완료 화면](../../Assets/Logs/Codex/Task10C2/C2Visual-research-complete.png) / [연구 진행](../../Assets/Logs/Codex/Task10C2/C2Visual-research-progress.png) / [철거 문구](../../Assets/Logs/Codex/Task10C2/C2Visual-research-demolition-recheck-label.png) / [철거 수명](../../Logs/Codex/Task10C2/C2Visual-research-demolition-timeline.txt) / [고스트·완공 비교](../../Logs/Codex/Task10C2/C2Visual-ghost-comparison-timeline.txt) / [취소 전](../../Logs/Codex/Task10C2/C2Visual-far-ghost-mcp.json) / [취소 뒤](../../Logs/Codex/Task10C2/C2Visual-far-cancel-mcp.json) |
| C2-10 바닥 표시 | 통과(표본) | 1920×1080과 1080×1920, 직교 크기 3의 확대에서 확인했다. 양수·음수 청크 경계를 화면에 포함한 이동에서 40연속 프레임씩 캡처했다. 대표 프레임과 중앙 영역의 픽셀 검사에서 바닥이 비거나 깜박이는 띠를 관찰하지 않았다. 양수 쪽 벨트와 세로 화면 철광석의 셀 정렬을 표본 확인했다. 원점 바닥 객체는 먼 위치에서 0, 복귀 뒤 1이었다. [연속 프레임 표본](../../Assets/Logs/Codex/Task10C2/C2Visual-boundary-contact.png) / [80프레임 검사](../../Logs/Codex/Task10C2/C2Visual-boundary-analysis.json) / [세로 철광석](../../Assets/Logs/Codex/Task10C2/C2Visual-portrait-dismiss-floor.png) / [원점 복귀](../../Logs/Codex/Task10C2/C2Visual-origin-return-mcp.json) |

철거 관측 스크립트의 첫 기록 경로 오류 5건은 제품 Console 오류와 분리했다. 절대 경로로 고쳐 철거 문구와 표식 회수를 다시 수집했다. 최종 제품 Console 오류 0 / ECS Fatal 0 / 불변식 위반 0을 확인했다. [Console 원본](../../Logs/Codex/Task10C2/C2Visual-final-mcp.json)

## C2-07 건물 정보 표시 수정 후 확인

V2 HUD는 [기본 런타임 테마를 상속하는 V2 테마](../../Assets/UI%20Toolkit/UnityThemes/V2HudTheme.tss)를 사용한다. 건물 정보 패널의 밝은 수량 칸, 드롭다운 선택값과 버튼에 어두운 글자색 `#20252C`를 적용했다. 앞선 화면의 흰 글자/밝은 배경 문제를 같은 제품 설정의 V2 Test Scene에서 Unity MCP로 재검증했다. [테마 가져오기](../../Logs/Codex/Task10C2/C2Contrast-theme-install-mcp.json)

| 확인 | 결과 |
| --- | --- |
| 가로 1920×1080 | 수량 2와 반입 버튼 문구를 확인했다. `Copper / GeneralStorage / 2`가 `Entity(393:1)` 운반 요청의 작업으로 공개되고 UI는 `Create: Created`를 표시했다. [가로 화면](../../Assets/Logs/Codex/Task10C2/C2Contrast-landscape.png) / [입력 및 ECS](../../Logs/Codex/Task10C2/C2Contrast-landscape-mcp.json) |
| 세로 1080×1920 | 품목 목록과 수량/버튼 표시를 확인했다. 앞선 가로 작업을 기존 취소 요청 API로 정리하고, 세로 화면의 반입 버튼을 클릭했다. 같은 품목/영역/수량이 새 작업 `Entity(394:1)`으로 접수됐다. [세로 품목 목록](../../Assets/Logs/Codex/Task10C2/C2Contrast-portrait-menu.png) / [세로 화면](../../Assets/Logs/Codex/Task10C2/C2Contrast-portrait-request.png) / [입력 및 ECS](../../Logs/Codex/Task10C2/C2Contrast-portrait-request-mcp.json) |
| 글자색과 버튼 상태 | 두 화면의 실제 적용 색상에서 수량 대비는 1.14:1 → **13.53:1**, 반입 버튼은 1.90:1 → **8.12:1**이었다. 제작기의 Product 반입 버튼은 비활성 상태를 유지했다. [측정 요약](../../Logs/Codex/Task10C2/C2Contrast-summary.json) / [비활성 화면 및 상태](../../Logs/Codex/Task10C2/C2Contrast-disabled-import-mcp.json) |

수정본 Play에서 Console 오류 0 / 경고 15 / 테마 관련 경고 0 / ECS Fatal 0 / 불변식 위반 0을 확인했다. 관련 EditMode는 BuildingInfoInteractionTests 6/6 및 WorldInputPipelineTests 18/18이었다. 앞선 기능 검증과 이번 표시 재검증을 합쳐 **C2-07을 통과**로 갱신했다. C2-01~C2-10의 Editor Play 확인 기록을 합쳐 Task 10C.2를 완료했다. C2-08의 속도 보상은 3차의 별도 검증용 설정을 근거로 한다. [최종 Play 상태](../../Logs/Codex/Task10C2/C2Contrast-play-final-mcp.json) / [EditMode 결과](../../Logs/Codex/Task10C2/C2Contrast-editmode.json)

## 사용자 직접 확인 목록

아래는 이번 MCP 조작 검증을 시작할 때 사용한 목록이다. 조작과 화면 판정은 위에 반영했고, 이동 감도나 글자 크기 선호는 사용자가 체감한 결과를 별도로 기록할 수 있다.

| ID | 직접 조작하거나 눈으로 확인할 부분 |
| --- | --- |
| C2-02 | 실제 키보드/마우스로 이동·줌과 배치/회전/복사/범위 입력을 조작하고, UI 위 클릭과 창 전환 복귀 뒤 원치 않는 배치나 입력 유지가 없는지 확인한다. |
| C2-07 | 실제 마우스/키보드로 품목·영역·수량을 선택한다. 드롭다운의 가독성, 닫기 입력, 레시피/필터와 정거장 버튼 조작감을 확인한다. |
| C2-08/09 | 연구 조회/진행/완료 문구, 철거 대기 중 연구건물 표시, 회전 고스트와 완공 위치·크기, 작업/드론의 선택 및 종료 뒤 표시 회수를 확인한다. |
| C2-10 | Game View 화면비와 줌을 바꿔 양·음 경계를 빠르게 왕복한다. 바닥 경계 틈/깜박임, 건물·자원과의 정렬, 재진입 표시를 확인한다. |

이 목록의 기능/표시 확인 결과는 위 실행 기록에 반영했다. 사용자별 조작감과 글자 크기 선호는 별도로 기록할 수 있다.
