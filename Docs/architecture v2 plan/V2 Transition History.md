# V2 전환 이력

## 전환 완료 기준

2026-11-21에 V2 전환 작업표를 93/93 완료로 기록했다. 완료는 당시 작업별 승인 범위와 지정된 검증을 충족한 상태다. C2-07~10은 저장된 V2 장면에서 합성 입력, 화면과 ECS를 확인한 기존 Editor Play 결과를 완료 근거로 채택했다. 사용자 직접 조작, Player 실행과 성능은 각각의 실제 기록을 따른다.

초기 설계, 전체 작업별 진행표와 이식 대조 원본은 정리 전 Git 커밋 `5a748c1`의 `Architecture V2 Plan_0.2.md`, `Architecture V2 Tasks.md`, `V2 Porting Evidence and Acceptance.md`에서 찾을 수 있다. 현행 실행 경계는 [AGENTS.md](../../AGENTS.md), 타입별 책임은 [컴포넌트 색인](../CodeMemory/Components/README.md), 이후 남은 아이디어는 [기능 후보](../../.agents/FactoryFeatureCandidates.md)를 따른다.

## 이식 범위와 후속 항목

- 전환 당시 유지하기로 한 기능은 C2 시나리오 및 각 도메인 명세에 연결했다. 전역 입력 설정 UI, 파일 저장과 재시작 복원은 [월드 입력 명세](../Specifications/WorldInputAndCamera.md)의 후속이다. 실행 중 입력 설정 API는 구현했다.
- 카메라가 요청해 생성한 청크는 보관한다. [청크 로딩](../Specifications/CameraChunkLoading.md)의 시뮬레이션 청크 언로드는 별도 정책이며, 시야 밖 [바닥 렌더 자원 해제](../Specifications/FloorChunkRendering.md)는 구현한 표시 동작이다.
- 일반 T형 벨트의 직접 합류 경합, 수동 숫자 드론 우선순위와 일시 중단/재개, 벨트 위 아이템의 일반 바닥 회수, 주 시설 철거는 당시 이식 범위에서 제외했다. 각 정책은 [건설과 공급](../Specifications/ConstructionAndDroneSupply.md), [드론 요청](../Specifications/DroneTaskRequests.md), [바닥 회수](../Specifications/DroneWorldItemRecovery.md), [철거](../Specifications/DroneDemolition.md)를 따른다.

## 저장 장면에서 확인한 시나리오

회차별 결과와 범위는 [V2 Editor Play 결과](V2%20Editor%20Play%20Results.md)에 있다. C2-04와 C2-07의 후속 재검증, C2-08 속도 보상의 검증용 설정 실행은 각 회차 기록을 따른다.

| 시나리오 | 확인 대상 |
| --- | --- |
| C2-01 | 새 게임, V2 SubScene DB, 주 시설, 초기 지급, 자원과 전력·정거장 참가 |
| C2-02 | 카메라, UI 차단, 건설 모드, 선택·회전·복사·범위 명령 |
| C2-03 | 공사 자재 운송과 완공, 전력망 분리·복원, 석탄 발전과 연료 |
| C2-04 | 채굴, 제작, 벨트, 창고, 분배·합류와 아이템 정산 |
| C2-05 | 드론 출고·운반·귀환·정박·충전·수납 및 재배차 |
| C2-06 | 공사·운반 취소, 일회 범위 회수, 일반·정거장 철거 및 환급 |
| C2-07 | 건물 정보의 영역별 운반 요청과 건물·정거장 UI |
| C2-08 | 연구 선택·진척·회수·해금 및 속도 보상 |
| C2-09 | 공사·철거·드론 작업 상태 표시와 표시 종료 |
| C2-10 | 카메라 이동, 청크 요청·재방문, 바닥 정렬과 표시 수명 |

## 이전 실행 기록의 범위

- F-037(2026-09-29)의 18/18, 관련 59개, 19/19는 선택 EditMode의 서로 다른 실행이다. 마지막 19개는 개별 시스템 15개와 제작/물류 통합 4개다. 원본은 Git 추적에서 제외된 로컬 `Logs/Codex/`의 `F037-building-input-slots-verification.json`, `F037-stage2-input-verification.json`, `F037-stage3-integration-verification.json`에 보관한다.
- 2026-09-27 월드 생성 35/35는 설정 9건, 청크 수명 6건, 자원 생성 7건, 자원 Authoring 및 스폰 13건으로 구성한 선택 EditMode 기록이다. F-037과 월드 생성 기록은 실제 저장 장면 베이킹 또는 Play Mode 결과와 구분한다.
- 저장 장면의 카메라 청크 및 바닥 연결은 각각 [카메라 청크 명세](../Specifications/CameraChunkLoading.md), [바닥 명세](../Specifications/FloorChunkRendering.md)와 C2-10을 따른다. 전역 입력 설정 API 검증은 [월드 입력 명세](../Specifications/WorldInputAndCamera.md)에 연결한다.
- 드론 통합, 전력망, 정거장과 초기 지급의 이전 구조에 대한 검증은 [도메인 검증 이력](../Development/V2DomainVerificationHistory.md)에 있다. Windows Player의 [성능 기준](V2%20Windows%20Player%20Performance%20Baseline.md)과 [최적화 전후](V2%20Windows%20Player%20Optimization%20Results.md)는 각 기록의 빌드·워크로드 범위를 따른다.
