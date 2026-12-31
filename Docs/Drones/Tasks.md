# 드론 작업 접수, 후보와 확보

## 작업과 배정

- `DroneTaskRequestUtility`는 World 접수 Sequence를 발급한다. CreationSequence는 실제 작업 생성 순번이다. 공급, 월드 실물 회수, 일반 반입/반출, 철거의 입력을 구분한다. 공급 키는 현장/품목, 회수는 Entity, 운반은 방향/대상/품목/영역/목적이다. 명시 접수는 시뮬레이션 전, 기존 Command 어댑터는 같은 API로 접수한다. 미지원 종류/연산은 Unsupported, 자격 불일치는 Rejected다.
- 유효한 같은 키는 Existing을 반환하며 같은 배치의 최초 생성 기록을 공유한다. 외부 생성과 자동 생성도 중복을 중재한다. 취소 뒤 다른 접수에서 같은 키를 다시 생성할 수 있다. 먼저 반환된 Task 결과가 후속 요청 뒤 계속 생존한다는 보장은 없다.
- WorldItemRecovery의 명시 Create/Existing은 `HasExplicitRecoveryIntent`를 보존한다. 새 root는 Execution, 기존 root에 병합하는 Writer는 Lifecycle이다. 최초 사유를 보존하고, 일반 회수 자격이 유효하면 자동 사유 종료 뒤에도 이어간다. `SubmitRecoveryRange`는 현재 실물만 한 번 골라 요청하며 벨트 위 일반 회수와 이후 유입품은 제외한다.
- `DroneTaskDecisionSystem`은 작업 생성/무효화/경로 의도와 후보를 낸다. 출발/도착은 이번 틱 정거장 망과 실제 footprint 부분 겹침을 사용한다. 일반 운반은 한 번 요청한 양수 요구를 계획하며 중복 접수를 수량에 더하지 않는다. 실제 집어서 옮기는 양은 요구량/용량/재고/공간에 제한된다.
- 건설 재료를 가져오거나 회수품/초과품을 맡기는 일반 보관처는 Storage/MainFacility/DroneStation이다. 적재 초과품은 필요량이 있는 다른 현장을 먼저 확인한다. 공급은 현장 필요량을 예약하고 출발지 재고를 선점하지 않는다. 실제 수집량으로 현장 예약을 줄이고 납품/대상 변경에 맞춰 정산한다.
- `DroneTaskReservationSystem`은 수행자당 하나를 선택한다. 적재품 재배정은 최초 `OriginalTaskCreationSequence`가 앞선 것부터다. 새 공급 대표는 현장 Stamp → 생성 순번, 회수/일반 운반 대표는 생성 순번으로 고르고 두 대표는 생성 순번으로 비교한다. [철거](Demolition.md)의 전원 집결은 비공급 우선권과 실제 전량 확보를 따른다.

일반 운반은 `StorageImport` 또는 `StorageExport` 중 목적이 `Explicit`인 작업이다. 요청 승인과 생성에서 지정한 대상의 방향을 검사한다. 후보와 예약은 출발지의 `DroneOutputDisabled`와 목적지의 `DroneInputDisabled`를 확인한다. 같은 품목과 창고라도 목적별로 가용량을 따로 계산한다. 공사 공급/바닥 회수/연구 잔량/철거 회수에는 이 제한을 적용하지 않는다. [설정](../LocalMods.md#품목-운반-설정) / [인계](FlightAndTransfer.md#실물과-성공량)

## 예약의 수명

| 자료 | Writer와 소비 |
| --- | --- |
| `DroneTaskCandidateDecisionElement` | Decision 전용 후보. 매 틱 Clear |
| `DroneTaskPendingPublicationElement` | Reservation이 후보 스냅샷과 Quantity/CommittedQuantity를 소유. Publish는 PublicationQueued 기록 |
| 현장 ReservedQuantity | 유효 개별 예약과 아직 공개되지 않은 CommittedQuantity의 합 |
| 일반 운반 목표/진행 | Task Execution이 원본 목표와 Progress 생성. 실제 납품만 해당 root의 완료량에 반영 |
| 일반 운반 확보 | 선택분만 승인. Reservation이 무효/고아/미인계분을 반환하며 아직 인계되지 않은 확보 근거를 보존 |
| 철거 선회수 슬롯 | Task Reservation은 철거에 연결된 월드 회수와 창고 반출의 목적지에 작업/수행자/품목별 슬롯과 수량을 확보한다. 반출 승인량이 줄면 초과분도 반환한다. |

- `DroneTaskAssignmentPublishSystem`이 최종 실물/경로/적합성으로 다시 확인한다. 최종 양수가 줄면 차이만 반환하고, 0 또는 거부면 전량 반환한다. 배정/유형별 확보/수행자 연결을 함께 EndSimulation에 기록한다. `PublicationQueued`는 기록의 완료이며 Playback이 따로 있다. 미공개 확보 기록은 후속 정산까지 보존한다.
- 철거 선회수의 목적지 경합은 Reservation에서 이미 평가한 후보 안에서 해결한다. 실물 인계 계획보다 먼저 마지막 칸을 확보하면 같은 틱에 도착한 미예약 일반 화물은 대기하거나 재배정될 수 있다. Publish는 본인 몫을 포함해 승인된 각 칸의 여유와 경로를 다시 확인한다. 같은 틱의 픽업으로 비워진 다른 칸으로 옮기지 않는다. 감량이나 실패 시 슬롯과 작업량을 함께 반환하고, 공개한 몫은 납품 또는 중단 때 정산한다.
- [실물 인계](FlightAndTransfer.md#실물과-성공량) 중에는 접수 순서대로 출발 슬롯의 반출 한도와 목적지의 슬롯별 여유, 입력 한도를 공유한다. 성공량만 재고/화물/예약에 반영한 뒤 무효화, 요청 정산, 종료 처리를 진행한다.
- 새 배정은 공개 뒤 사용한다. 공개 실패는 다음 Decision부터 재선택한다. 일반 운반의 양수 승인/기록 대기 동안 Station의 Dock/Store는 Busy다. 미선택 후보가 확보량을 가져가지 않는다. 경로 평가/충전 경유/공간 대기는 실제 무효화와 구분한다.

## 취소와 종료

- `DroneTaskRequestDecisionUtility`의 취소는 Open 또는 비종료 배정이 남은 Closed root를 받는다. 이미 취소 예정/Cancelled, 활성 배정 없는 Closed, 활성 배정 없이 목표를 달성한 일반 운반, 철거 하위 작업은 거부한다. 이미 취소한 root는 화물 복구 revision이 새로 생겨도 재취소하지 않는다. [철거의 추가 조건](Demolition.md)
- 승인한 `CancelAssignment`는 해당 작업의 미수행 이동/픽업/납품/배정과 자동 출고보다 우선한다. 이미 접수한 외부 행동은 Lifecycle에서 Rejected로 게시한다. 미사용량만 반환하고 기존 목표/완료량, 현장과 실제 화물/배터리를 보존한다. 빈 배정은 닫고 적재품은 Retargeting으로 보낸다. 공급 root 취소와 현장 취소는 각각 접수한다. 전체 작업에서 특정 자재 공급을 중단해도 현장과 도착분은 유지된다. 현장 상세의 공급 재개는 해당 현장과 품목의 공개 차단 및 미도착 요구를 다시 확인하고 명시 생성 요청을 접수한다. 차단 해제는 Lifecycle 결과가 공개된 뒤에 표시한다.
- Lifecycle은 Cancelled와 같은 키 자동 생성 차단, 요청 소비/결과를 EndSimulation에 공개한다. 실제 경로/대상 실패 정산에는 사용자 생성 차단을 만들지 않는다. 성공한 명시 생성 기록이 차단을 풀며 대상이 소멸하면 회수한다. 일반 완료는 Decision 의도를 Lifecycle이 최신 수량으로 확인해 Closed로 만들고, 배정/행동/미정산 참조가 끝난 뒤에만 삭제한다.
- `DroneTaskExecutionSystem`은 전달된 생성/경로 의도에 대해 대상 생존/중복/스냅샷을 확인하고 기록한다. Lifecycle은 적용/성공량/참조 종료를 정산한다. 이전 화물 예약이 0으로 정산된 기록 제거와 새 복구 배정은 같은 EndSimulation을 사용한다. [실물 인계](FlightAndTransfer.md)
