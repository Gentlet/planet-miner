# 드론 작업 생성/취소 요청

2026-10-24 Task 9.4. 현재 공급/회수 관리와 EndSimulation 공개를 재사용한다. 수동 숫자 우선순위와 일시 중단/재개는 기획에서 제외하며 진행 중 취소 정산은 [취소/실패 계약](DroneTaskCancellation.md)을 따른다.

## 지원 범위와 입력

- `DroneTaskRequestUtility.SubmitCreate`는 공급/회수/일반 보관 운반과 연구 자동 회수 재접수의 호환 경로다. 영역을 지정하는 운반은 `SubmitTransport`로 접수하며 일반 보관 및 제작기/발전기/연구 입력의 반입과 반출, Miner/Crafter 생산품 반출을 지원한다. 수량은 양수 일회성 목표이고 자동 상대는 기존 창고류로 제한한다. 공급은 현재 미충족 요구를 확인한다. 일반 월드 회수는 활성 삭제 예정이 아닌 실물의 품목, 위치와 회수 사유를 확인하고 벨트가 있는 셀은 제외한다. 철거 연계 벨트 선회수는 철거 계약을 따른다. [영역별 운반](BuildingInfoAndItemOperations.md) / [일반 월드 회수](DroneWorldItemRecovery.md) / [철거 선회수](DroneDemolition.md#승인과-재고-회수)
- BuildingDemolition은 일반 완공 건물/ItemType=None/Quantity=0의 철거를 [철거 계약](DroneDemolition.md)으로 지원한다. 일반 바닥의 단일/일회 범위 요청은 [월드 회수 계약](DroneWorldItemRecovery.md)을 따른다. SubmitRecoveryRange는 접수 시 선택한 실물마다 기존 Create 핸들을 반환하며 이후 유입품을 자동 추가하지 않는다. 일반 반입과 반출의 요청/계획은 [작업 계획 명세](DroneTaskPlanning.md)를 따르며 실제 운반은 픽업/납품 계약을 따른다. 지원하지 않는 Kind/Operation은 Unsupported, 대상/요구/회수 자격이 맞지 않으면 Rejected로 소비한다. 미지원 요청을 빈 작업이나 성공 결과로 남기지 않는다.
- `SubmitCancel`은 Open root와 비종료 배정이 남은 Closed root를 대상으로 한다. 종류/대상/품목/일반 운반 수량 변경은 취소 후 새 생성 요청이며 공급 작업 취소는 공사 현장 취소와 다르다. 현장/요구량/아이템/배터리/화물 원본을 취소 요청이 변경하지 않는다. 철거는 확인 공개 전 취소 시 다음 Command가 건물 중단을 해제하며 ExecutionConfirmed 이후에는 거부한다.
- 외부 접수는 시뮬레이션 전 메인 스레드다. 건물 Command의 기존 입력 어댑터도 같은 접수 API를 사용하고 자기 결과만 소비한다. 요청용 World Sequence는 실제 작업 CreationSequence와 독립이며 0/소진을 접수 전에 거부한다. 실제 새 작업을 기록할 때만 기존 Execution 소유자가 CreationSequence를 사용한다.

## 접수 순서와 중복

같은 틱의 요청은 Sequence 순서로 판단한다. 같은 키의 기존 유효 작업이 있거나 앞선 생성 요청이 새 작업을 기록하면 Existing으로 같은 작업 Entity를 반환한다. 외부 생성 요청을 먼저 실행하고 자동 생성 의도와 같은 로컬 기록으로 중복을 막는다. 자동 작업의 적재품/PlacementStamp/CreationSequence 선택 규칙은 변경하지 않는다.

취소 후 같은 키의 생성 요청이 오면 재생성을 허용한다. 반대로 기존 작업 생성 조회 뒤 취소가 오면 먼저 Existing 결과를 반환하고 그 작업을 취소한다. 결과는 각 명령의 처리 결과이며 결과의 Task가 이후 명령에서도 계속 살아 있다는 보장이 아니다. 취소된 같은 Task Entity를 다시 취소/변경하면 Rejected다. 새 작업은 새 Entity/CreationSequence를 받는다.

## 취소와 자동 생성 차단

취소는 기존 요청/Sequence/제어/결과를 재사용하며 Open root와 실행 중인 배정이 남은 Closed root를 지원한다. Decision 승인 뒤 같은 틱의 미수행 이동/픽업/납품과 새 배정을 막고, Reservation이 남은 예약을 반환하며 Lifecycle이 빈 배정 종료 또는 화물 보존 Retargeting을 적용한다. 결과/차단/종료 삭제는 EndSimulation에 공개한다. 자세한 우선순위와 참조 수명은 [취소/실패 계약](DroneTaskCancellation.md)을 따른다.

승인된 취소는 동일 키 자동 생성 차단을 기록한다. 공급 키는 `(현장 Entity, ItemType)`, 회수 키는 실물 Entity, 일반 운반 키는 종류/대상/품목/영역/목적이다. 입력/생산품 및 연구 자동 회수/명시 반출을 구분하며 비운반 종류에서는 영역/목적을 정규화한다. 유효한 명시적 생성의 Execution 기록 성공으로 해제하며 거부 요청은 차단을 바꾸지 않는다. 소멸한 대상의 차단은 다음 Lifecycle에서 회수하고 Entity Version이 다른 새 대상에 승계하지 않는다.

## Writer와 공개 경계

WorldItemRecovery의 성공한 명시 Create/Existing은 같은 root에 HasExplicitRecoveryIntent를 보존한다. 새 root는 Execution의 생성 ECB에, 공개된 기존 root는 Lifecycle의 내부 원본에만 병합한다. 최초 자동 사유가 끝나도 유효한 일반 바닥 회수를 유지하지만, 거부 요청은 의도를 추가하지 않으며 명시 root 취소/생성 차단 계약은 우선한다. 외부 결과 공개는 계속 EndSimulation이다. 상세는 [월드 회수 계약](DroneWorldItemRecovery.md)을 따른다.

| 자료 | Writer / 소비자 / 수명 |
| --- | --- |
| DroneTaskRequest / DroneTaskRequestSequence | Submit의 불변 입력/접수 순번. 요청은 EndSimulation에 제거하고 순번은 World 동안 유지한다. |
| DroneTaskRequestDecision | DroneTaskDecisionSystem만 자격/기존 Task/앞선 생성 요청/회수 이유를 작성한다. 원본 작업을 변경하지 않으며 EndSimulation에 소비한다. |
| DroneTaskGenerationDecisionElement | Decision만 후보 singleton에 매 틱 Clear/재작성한다. 이번 틱 생성/후보/재배정 대상 판단의 제어 의도이며 영속 차단과 구분한다. |
| DroneTaskRequestExecution | Execution만 CreationRecorded를 작성한다. 생성/기존 결과의 ECB 기록 완료이며 실제 공개 완료가 아니다. Lifecycle이 차단 해제에 소비한다. |
| DroneTaskGenerationBlockElement | 같은 singleton의 영속 사용자 제어 원본. GetOrCreateCandidates가 빈 버퍼를 구성하고 Lifecycle만 EndSimulation에 게시/해제/회수한다. |
| DroneTaskRequestResult | 생성/기존/일반 거부는 Execution, 취소 결과는 Lifecycle이 요청 Entity에 EndSimulation 기록한다. 외부 TryConsumeResult가 공개된 결과를 한 번 읽고 Entity를 삭제한다. |

Decision은 요청을 순서대로 판단한 제어 의도로 취소 예정 root를 이번 틱 신규 후보/적재품 재배정 대상에서 제외한다. Reservation의 수량 원본을 직접 변경하지 않는다. 기존 DroneTaskExecutionSystem이 공통 생성 helper와 한 작업 순번을 사용하고, 새 작업 Entity를 참조하는 Created/Existing 결과는 반드시 생성과 같은 ECB 안에 기록하여 deferred Entity를 remap한다. deferred Entity를 다른 ECB나 ECS scratch에 공개하지 않는다.

Lifecycle은 취소로 차단한 행동 결과와 배정 종료를 적용한 뒤 승인 요청으로 root를 닫고 차단을 기록한다. root 삭제는 마지막 종료 root 참조 정리에서 기록하며 남은 화물/배정/확보량을 보존한다. 성공한 요청 Sequence 순서로 차단 원본을 갱신한다. 입력 요청이 남아 있는 동안 TryConsumeResult는 실패한다. 요청/판단/Execution 기록 제거와 결과 추가는 같은 EndSimulation이며 새 작업은 다음 틱 Decision부터 사용한다.

요청 처리는 기존 Task Decision/Execution/Lifecycle의 메인 스레드 경로에 통합했다. 기존 root의 중복은 Decision이 검사하며 중간 Reservation이 root를 변경하지 않으므로 Execution에서 같은 원본을 재조회하지 않는다. Execution의 로컬 keys 목록은 아직 공개되지 않은 같은 ECB의 새 생성 중복을 막고, recorded 목록은 명시 생성 요청을 지연 생성한 작업 Entity에 연결한다. 임시 NativeList는 각 호출에서 해제하고 별도 그룹/공유 NativeContainer/Fence를 추가하지 않는다. Task 9.3의 정거장 Job 체인과 결과 수명도 유지한다.

## API 예

```csharp
Entity request = DroneTaskRequestUtility.SubmitCreate(manager,
    DroneLogisticsTaskKindEnum.ConstructionSupply, site, ItemTypeEnum.Iron);
// EndSimulation 공개 뒤 외부가 소비한다.
if (RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, request, out var result))
{
    // Created/Existing일 때 result.Task가 이 요청에 대응하는 작업이다.
}
Entity cancel = DroneTaskRequestUtility.SubmitCancel(manager, task);
```

## 검증

2026-10-24 당시 유휴 취소 구현의 관련 선택 EditMode 155/155(실패/생략/불확정 0): DroneTaskRequestTests 18, DroneTaskSchedulingTests 39, DroneRetargetingTests 17, DroneItemTransferTests 33, DroneLifecycleIntegrationTests 6, DroneStationLifecycleTests 18, DroneConfigurationTests 24. 요청 자체의 생성/중복 remap/순번, EndSimulation 전 원본 보존, 취소/재생성/동일 틱 순서, 기존/늦은 Busy 참조, 제한된 회수, 거부/미지원/차단 수명을 확인한다. 취소의 후보 제외는 별도 단계 관측으로, 전체 요청 흐름은 GameSimulationGroup과 실제 Drone/Commit 그룹 정렬로 검사한다.

당시 구현의 최종 Unity 컴파일은 completed/failed false/errors 없음/compilationFailed false이고 Editor ready/비컴파일/비리로드를 확인했다. Decision/Execution-StateApply/컴포넌트/guard/경계의 독립 5개 역할 v1 검수에서 동작 결함 지적은 없었다. P3 두 건(취소와 기존 Task 분기의 미사용 판단 필드 쓰기, Execution의 반복 기존-root 조회)을 정리하고 컴포넌트/guard/경계의 v2 집중 재검수를 완료했다. 같은 ECB의 deferred 중복 검사는 유지한다. 보완 후 관련 7개 클래스 155/155도 다시 통과했다.

이 수치는 이번 변경의 선택 실행이며 과거 340/340, 119/119와 합산하지 않는다. 실제 이동/충전/입력 UI/Play Mode/Player 빌드/성능은 검증하지 않는다.

2026-10-30 진행 중 취소 확장 후의 현재 검증은 [취소/실패 계약](DroneTaskCancellation.md#검증)을 따른다. 관련 선택 12개 fixture 253/253이며 과거 유휴 취소의 Busy 기대를 현재 정책으로 해석하지 않는다.
