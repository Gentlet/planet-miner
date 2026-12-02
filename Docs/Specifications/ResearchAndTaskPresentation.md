# 연구/전체 작업/월드 작업 표시

## 확정 UI 정책

- 연구 트리는 설정 좌표를 추가하지 않고 전체 선행 관계의 부모 최대 깊이+1로 자동 배치한다. 공통 자식은 한 번, 같은 깊이의 순서는 정의 순서다. 그래프 일부만 조회해도 트리 밖 선행 조건을 완료로 취급하지 않는다.
- 트리 루트/상세 조회 노드/실제 활성 연구를 분리한다. 루트 변경은 표시 범위를 바꾸고 노드 클릭은 상세만 바꾼다. 시작 버튼만 ResearchSelectionRequestUtility.Submit을 호출한다. 잠긴/완료 노드도 조회한다. 노드 조회 중 배치/스크롤은 보존한다.
- 활성 연구와 연구건물에는 1주기 재료를 표시한다. 상세에는 ceil(RequiredProgress/ProgressPerCycle)×주기 재료의 처음부터 완료 기준 계획 총량을 함께 표시한다. 실제 누적 소비량/남은 재료로 표현하지 않는다.
- 공사는 청색 반투명 예정 건물의 읽기 전용 프리팹 그래픽과 회전 footprint 윤곽, 철거는 붉은 X, 회수는 노란 별도 표식을 사용한다. 지하 설비의 철거 작업 하나는 입구와 출구에 각각 붉은 X를 표시한다. 모드 종료와 표시 수명을 연결하지 않는다.
- 상세 드론은 기존 정보 패널에서 배터리/활동/작업/목표/적재/충전/귀환을 조회한다. 정거장은 수납/정박/충전/대기를 구분한다. 모든 드론 위의 상시 바/경로 표시는 추가하지 않는다.
- 전체 작업 목록은 원본 root/목표량/실적/확보/연결 수행자를 조회하고 실제 대상 선택만 제공한다. 취소는 기존 현장/건물 흐름을 유지하며 우선순위/일시 중단/재개/연구 큐/자동 다음 연구를 추가하지 않는다.

## 원본과 공개 경계

ResearchPanelController와 TaskOverviewController는 관리형 UI 조회/선택 문맥만 소유한다. ResearchState/Progress와 작업/예약/이동/배터리는 기존 소유자만 변경한다. 새 연구 선택 결과도 WorldUiRequestOwner로 등록하며 Presentation의 기존 단일 소비자가 EndCommand 공개 뒤 결과 값을 같은 World/세션/요청 ID에 전달한다. UI가 사라져도 자기 공개 결과는 정리하고 다른 요청/미공개 결과는 보존한다.

ResearchCycleResetResult는 Registry의 마지막 전체 초기화 표시 결과다. 새 Config 게시가 기본값을 만들고 선택 Command는 EndCommand, 전역 완료 Apply는 EndBuilding에 Revision/Reason을 기록한다. 같은 연구 재선택은 새 결과를 만들지 않으며 A→B→A처럼 실제 변경을 거쳐 돌아온 선택은 초기화 결과를 남긴다. 한 틱 두 경계에서 초기화하면 마지막 공개 사유를 관찰한다. 이 값은 연구 진행/선택의 원본이 아니고 UI가 게임 로직에 되먹임하지 않는다.

표시 결과가 없는 기존 유효 사전 등록 Registry도 연구 게임 진행을 유지한다. 이 경우 초기화 사유 알림만 없다. 정보 패널은 선택 직후 과거 결과를 재생하지 않고 관찰 이후의 새 revision만 2.5초 표시한다. 진행도0이나 빈 주기만 보고 완료/변경 사유를 추정하지 않는다.

## 표시 객체 수명

BuildingInfoController/ResearchPanelController/TaskOverviewController/WorldTaskVisualView는 PeriodicWorldView의 상속 LateUpdate에서 인스턴스별 비배율 0.2초 주기로 Refresh한다. timeScale은 갱신 주기에 영향을 주지 않는다. 비활성 중에는 갱신하지 않고, 기존 OnEnable의 명시적 Refresh와 직접 Refresh 호출은 다음 주기 시각을 초기화하지 않는다. 연구 조회/루트 변경은 등록된 요청 대기를 보존하며 World 교체/비활성은 WorldUiRequestFeedbackRelay의 등록과 대기를 해제한다.

WorldTaskVisualView는 최종 원본을 읽고 Mesh/Line GameObject만 생성한다. Collider/Authoring/실물 Entity/공간 인덱스/예약/요청을 만들지 않는다. 원본 Mesh/Material을 수정하지 않고 표시용 재질만 소유한다. 프리팹의 렌더 Mesh와 상대 변환은 World 수명의 시각 자료로 재사용한다. 그래픽이 없는 유효 프리팹은 현장 윤곽만 표시하며 게임 생성에 대체 프리팹을 제공하지 않는다.

예정 건물 그래픽은 공통 생성과 같은 [표시 변환](BuildingTierAndDisplayName.md#상태-소유와-전달)을 사용한다. 자동 표시 변환은 건물 DB의 이미지 비율과 현장의 `Direction`으로 기본 크기 및 위치를 정하고, 일반 건물의 각 변에 공통 겹침 폭을 적용한다. 벨트의 겹침 폭은 건물 정의의 `BeltTransport`를 기준으로 0을 사용한다. 프리팹 루트에 작성된 `PostTransformMatrix`가 있으면 그 행렬을 현장 방향 회전과 합성한다. 표시 깊이는 Z=-0.3이며 프리팹 하위 상대 변환을 보존한다. 방향별 footprint 영역은 별도 Line 윤곽으로 표현한다.

고스트는 카메라 계층을 따라 이동하지 않으며 회전 footprint/원본 위치로 갱신한다. 현장 취소/완공 삭제, 작업 취소/완료/대상 소멸, 회수품 보관 시 해당 표시를 제거한다. World 교체/뷰 비활성화는 표시 객체/소유 재질/시각 자료 참조를 정리한다. UI 콜백/입력 차단도 기존 OnEnable/OnDisable 수명을 따른다.

전체 작업 대상 선택은 월드 클릭의 드론 우선순위와 별개로 지정한 Entity 전체 ID를 검사한다. 수납된 월드 아이템은 선택을 유지하지 않는다. 패널 조회가 작업을 취소하거나 배정/요구량을 변경하지 않는다.

활성 연구가 있는 건물에 PendingBuildingDemolition이 있으면 진행/착수 상태는 공급률보다 우선해 철거 대기/연구 중단으로 표시한다. 승인에 따른 작업 자격/수요 차단을 전력 부족으로 해석하지 않는다. 주기/보관 재료/전력 결과는 읽기만 하며 실제 정지와 취소 후 재개는 기존 Command/Preparation/Execution 소유자를 유지한다.

## 검증 상태

2026-11-03의 실행은 다음 버전으로 구분한다.

- 최초 구현은 관련 EditMode141/141, 이후 guard/명명/상태 분기와 미사용 행 필드 정리본은 영향21/21을 통과했다. 그 다음 동일 의미의 루트 선택 guard 분리에는 컴파일만 확인했다(final-compile.json). 과거 집계를 최신 수정본의 전체 재실행으로 표현하지 않는다.
- 커밋 검수의 고스트 변환/철거 대기 오표시 P2 수정 전 회귀4개가 실패했다. 고스트는 공통 생성과 X 원점3.0/3.5 불일치로2개, 연구는 빈 주기/진행 중 주기의 전력 없음 오표시로2개 실패했다. 원본은 regression-red-tests.json과 research-red-tests.json이다.
- 수정 후 C# 컴파일/런타임 어셈블리 fresh/테스트 어셈블리 fresh_before_test 및 관련 EditMode24/24(UI7/연구생산11/기존 정보UI6, 실패/생략/불확정0)을 확인했다. 위 회귀4개를 포함하며 최초141/이전21과 합산하지 않는다. 원본은 commit-fixes-tests.json이다.
- 고스트 비교는 통제된 단위 Cube 프리팹과 공통 건물 생성/EndBuilding의 루트 변환을 사용한다. 실제 저장 장면의 Baker/시각 결과를 실행한 증거가 아니다. 연구 회귀는 실제 철거 승인/준비/실행과 기존 공급 결과 초기화를 사용하고 전력 입력은 테스트가 통제한다. 테스트 실패 시에도 뷰 종료 처리를 실행한다.

원본은 Logs/Codex/Task10B4/verification-summary.json과 각 sourceRun이며 독립 검수의 버전별 근거도 같은 폴더에서 관리한다. 이 자동 검증과 별도로 저장 V2 장면에서 연구 UI 조작, 고스트/철거 표식과 작업·드론 표시를 확인했다. Task 10B.4 완료는 [C2-08·C2-09 Editor Play 결과](../architecture%20v2%20plan/V2%20Editor%20Play%20Results.md)를 근거로 한다.

후속 함수 재설계의 2026-11-15 [실행 기록](../../Logs/Codex/MethodRefactor/execution-report.md)에서는 네 표시 타입의 상속 LateUpdate를 실제 Play 165프레임에서 확인했다. timeScale=0/0.2초 주기/비활성/재활성/명시적 Refresh를 통과했고 Windows64 Mono2x/Burst 빌드와 native AOT를 확인했다. 이 후속 실행의 범위는 표시 갱신 수명과 Player 빌드다.
