# 정거장 네트워크, 역할과 충전

## 망과 귀환

- 정거장 활동 영역은 점유 footprint의 긴 변으로 만든 정사각형을 `RangeInChunks × ChunkSize`만큼 양쪽으로 늘린 범위다. 별도 방향이 없는 정거장은 설정 크기를 쓴다. 홀수 여백은 양의 축에 한 칸 더 둔다. 음수 범위는 0이고 좌표 합산은 long이다. 공유 셀이 있는 범위가 전이적으로 연결되며 영역은 범위 합집합이다.
- 주 시설/정거장은 전력과 수납 여유가 없어도 망에 참가한다. 비활성/실제 철거 대상은 제외하고 철거 준비 상태의 기존 망은 유지한다. 대표 Entity는 `PlacementStamp` 순서다. `DroneStationNetworkDecisionSystem`이 작성한 이번 틱 연결은 드론 작업이 바로 읽고 `DroneStationNetworkApplySystem`은 EndSimulation에 연결을 공개한다. 공개 공간 맵은 Synchronization에서 갱신한다.
- 다음 작업은 정상 귀환보다 우선한다. 양수의 정상 귀환 수행자도 실행 가능한 신규 작업을 받을 수 있다. 비상 귀환/기존 배정 충전 경유는 이 대상에서 제외한다. 같은 망을 먼저 보고 거리가 짧은 정거장, 동률은 Stamp, 후보가 없으면 다른 망을 본다.
- 귀환 목적지는 일반 보관 슬롯 예약이 아니다. 수납처가 만석이면 다른 곳을 찾고 배터리가 부족하면 수납 공간과 독립적으로 정박/충전처를 찾는다. 일반 귀환 중 전력을 다 쓰면 화물을 유지하며 다음 틱 비상 접근한다. 유효 정거장이 없으면 활성 상태로 대기한다.

## 역할 전환

| 동작 | EndSimulation에 공개하는 원본 |
| --- | --- |
| `ActivateStored` | 드론 전용 재고 1개 감소, 새 완충 Entity. 초기 CanAcceptTask=false |
| `Activate` | 기존 정박의 양방향 연결 해제, 같은 Entity 재사용 |
| `Dock` | 공개 도착한 수행자의 정박 연결/버퍼. 화물/배정/배터리는 유지 |
| `Store` | 완충/빈 화물/None 출처/무배정/행동 없음/슬롯 여유 검사 후 재고 증가와 수행자 삭제 |

- 정박은 보관 슬롯을 쓰지 않는다. 총 슬롯은 일반 → 드론 전용 → 연료 순이다. 귀환 수납과 벨트 드론 입고는 전용 공간을 쓰고 벨트 드론 출고는 막는다. 용량은 테이블 슬롯 수/품목 스택 한도를 사용한다.
- `DroneStationAutomationDecisionSystem`은 실제 도착과 실행 가능한 수요를 접수한다. 작업 우선권이나 미소비 정거장 요청이 있는 수행자는 자동 전환을 보류한다. 새 경로 요청의 출발/도착에 해당하는 작업도 출고를 보류한다. 경로/에너지 대기 또는 배터리 0인 정박 수행자는 화물과 정박을 유지한다.
- `DroneReturnReservationSystem`은 실제 작업이 우선할 때 귀환을 막는다. `DroneStationActivationReservationSystem`은 정박 기체와 보관 재고가 공유하는 잔여 수요에서 진행 중 확보와 이번 승인분을 뺀다. 철거 공간 부족도 출고를 차단한다. 재고 입고나 출고 요청만으로 작업 배정/실적이 생기지 않는다.
- `DroneStationLifecycleReservationSystem`이 접수 순서, 수행자당 한 전환과 슬롯을 중재한다. 출고로 생길 공간은 같은 예약에서 재사용하지 않는다. `DroneStationLifecycleApplySystem`이 작업 배정 Publish 뒤 실제 보관/정박/결과를 기록한다. 공간 부족/Busy는 보존과 재판단 경로다.

## 실제 충전

- 새로 정박한 수행자는 다음 Preparation에 참가한다. `DroneChargingPreparationSystem`이 배터리 부족량과 틱당 충전 한도로 요청을 준비하면 기존 전력 수요 Writer가 충전 요청을 합산한다. `DroneChargingExecutionSystem`은 확정 공급으로 이동 처리 뒤 배터리/활동을 갱신한다. [전력](../Systems/Power.md)
- 필요한 비행 구간을 수행할 수 있으면 충전/충전 대기 중에도 자동 Activate를 준비한다. EndSimulation에 정박 해제가 공개된 다음 틱부터 기존 작업을 재개하거나 새 작업을 배정받는다. 외부 명시 요청의 Idle 자격은 유지한다. 매 작업마다 수납/재출고하거나 일률적으로 왕복 에너지를 요구하지 않는다. 건설 공급의 복귀 여유는 [비행 계약](FlightAndTransfer.md#경로와-이동)을 따른다.
- 완충을 포함한 새 배터리 값은 다음 Decision부터 배차/경유 재개/Store 판단에 쓴다. float 아래 충전량은 `FractionalCharge`로 보존한다. 이동/전환은 잔량을 보존하고 미사용 배정은 환급/재배분하지 않는다.
