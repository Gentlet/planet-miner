# 드론 비행, 도착과 실물 인계

## 경로와 이동

- `DroneWorkerObservationPreparationSystem`은 지난 이동/배터리/역할을 관측으로 제공한다. `DroneFlightDecisionSystem`이 이번 틱 경로 판단을 준비하고 `DroneTaskExecutionSystem`이 외부 결과를 EndSimulation에 기록한다. 내부 현재 결정과 공개 경로 결과는 구분한다.
- Direct는 현재 위치 → 목표, ViaSource는 현재 위치 → 수집 → 납품이다. 현재 충전과 비행 잔량으로 첫 구간, 충전 후 최대값으로 후속 구간을 평가한다. 경유 충전은 정박 가능 여부를 보며 수납 슬롯과 독립적이다. 실제 거리를 비교한다.
- 건설 공급 경로는 납품 지점에서 가장 가까운 정박 가능 정거장까지의 복귀 에너지를 남겨야 한다. 경로 거리 값은 납품까지다. 양수이나 에너지 부족이면 가능한 다른 후보/충전을 찾는다. 적재 상태에서 모든 목표가 에너지 대기일 때 화물을 유지한다.
- `DroneMovementExecutionSystem`은 위치/격자/표시/거리 소비/활동과 도착/중단 결과를 쓴다. 비행 보정과 미반영 이동을 보존한다. 가용 배터리 0은 신규 배차/픽업/적재품 재배정과 새 방출 목표 선택을 막는다. 다음 틱에 비상 귀환을 판단하고, 귀환 중에는 화물을 유지한 채 설정 속도로 유효한 정거장에 접근한다.
- `DroneMovementApplySystem`은 Lifecycle 뒤 같은 배정/revision/action의 도착만 EndSimulation에 기록한다. 자동 픽업/납품/방출은 공개 도착을 다음 Decision에서 접수한다. 경로 대기, 충전 계획, 공개 도착을 구분한다.

## 실물과 성공량

1. `DroneActionRequestDecisionSystem`은 공개 도착에서 자동 요청을 발급하고 자기 결과만 읽는다. 자동 요청은 기존 행동 우선순위로 정렬해 같은 Decision에서 일괄 생성한다. 행동은 `DroneActionRequestUtility`의 World 접수 순서다.
2. `DroneItemTransferDecisionSystem`은 행동 자격을 기록한다. `DroneItemTransferExecutionSystem`은 DroneExecution 처음에 EndBuilding 재고, 화물, 목적지 공간으로 계획을 만든다. 출발 예산은 정거장 재고 출고와 공유하며 도착 예산은 별도다.
3. `DroneTaskLifecycleApplySystem`은 대상/Entity Version/Destroy/슬롯 품목과 수량을 재검사하고 **성공량만** 화물/도착량/예약/진행/행동 번호에 반영한다. 월드 회수 실물 삭제와 행동 결과는 EndSimulation에 게시한다.

- 픽업/납품은 공개된 `AwaitingCollection`/`AwaitingDelivery`와 실제 `LocalTransform` 위치를 확인한다. 이동 중인 배정은 외부 요청을 받아도 인계할 수 없다.
- 0개 픽업은 배정을 취소하고 수행자 연결과 확보를 정리한다. 부분 픽업은 미수집분만 반환한다. 공사 공급/월드 회수의 부분 납품은 예약을 정산하고 잔여 화물을 재배정한다.
- 일반 운반은 아직 받을 수 있는 품목의 공간만 부족하고 가용 배터리가 양수일 때 화물/확보량을 유지한다. 품목/필터/슬롯 역할로 수령할 수 없으면 실패로 정산한다. 공개 도착의 납품과 안전 방출은 배터리 0에서도 가능하다.
- 실제 중단은 미사용 확보만 반환한다. 빈 수행자는 배정을 취소하고, 적재 수행자는 배정/최초 작업 순서/화물 출처를 유지한 채 `Retargeting`으로 전환한다. [작업 취소](Tasks.md#취소와-종료)

## 안전 방출

- 공급 화물은 필요한 현장 → 보관처 순서로, 회수 화물은 보관처만 평가한다. 평가를 마친 뒤 도달 가능한 목적지가 없을 때 방출을 검토한다. 경로 미평가/에너지 대기는 화물을 유지한다. 철거 회수품과 환급품은 방출하지 않고 철거 준비 정거장을 제외한 대체 창고를 기다린다.
- 활동 영역 합집합과 활성/비취소 현장의 점유 footprint **외부**에 유효 셀을 고른다. 방향이 없는 현장의 점유는 설정 크기를 따른다. 현재 셀이 막혀 있다면 Direct/`IsDropPositionSearch`와 Reachable/HasDropPosition을 검사하는 기존 평가를 사용한다. 동률은 x/y이며, 결과가 없거나 도달 불가면 적재 대기다.
- 최종 Drop은 선택 위치 == 요청 위치 == 관측 셀이며 여전히 현장 외부일 때만 실물을 만든다. 계획 뒤 새 현장이 막으면 Retargeting으로 되돌리고 화물은 유지한다. 월드 아이템 스폰도 판단과 최종 적용에서 현장 내부를 거절한다.
- 생성 실물의 `DroneRecoveryPending`을 다음 Task Decision이 제한된 회수 입력으로 읽는다. 보관처가 만석이면 실물/표식/작업을 보존하고, 성공한 픽업은 EndSimulation에 실물을 소비한다. 취소한 회수 화물의 재방출은 새 실물에도 자동 생성 차단을 승계한다.
