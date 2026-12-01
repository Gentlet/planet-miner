# 정거장 철거와 드론 재배치 계약

게임 저장은 목적지 슬롯 예약, 고정 멤버의 진행, 정박 소유권과 아직 소비하지 않은 요청/수납 결과를 함께 보존한다. [저장 명세](GameSaveAndStartup.md)

## 확정 정책

Task 9.19의 사용자 확정 1A/2A/3A/4A를 적용한다. 일반 건물의 [철거 계약](DroneDemolition.md), [정거장 역할/보관](DroneIdentityAndStationStorage.md), [이동](DroneMovement.md), [충전](DroneCharging.md)의 기존 실물 소유자를 재사용한다.

| 정책 | 동작 |
| --- | --- |
| 1A 준비 분리 | PreparingStationDemolition으로 먼저 준비한다. 새 드론 입고/정박/신규 배차를 차단하지만 기존 충전과 작업의 안전한 이탈은 허용한다. 모든 대상의 실제 목적지 수납을 확인한 뒤 일반 재고 회수와 환급 드론 집결로 넘어간다. |
| 2A 전량 도착 공간 | 드론 한 기당 전용 슬롯의 수량 하나를 전원분 확보한다. 한 슬롯은 현재 재고와 다른 예약을 포함해 스택 최대치까지 여러 이관 멤버와 입고를 받을 수 있다. 일부만 가능하면 출고하지 않고 원본 상태를 유지한다. 정박은 수납 예약과 독립적이다. |
| 3A 기존 작업 보존 | 작업/화물이 있는 정박 드론을 강제 취소하거나 비우지 않는다. 기존 충전/작업 재개/이탈을 기다리고 빈 화물/무배정/충전 준비가 된 기체만 이관한다. |
| 4A 취소 | 기존 철거 확인이 EndSimulation에 공개되기 전까지 취소한다. 아직 출고되지 않은 재고분의 예약을 해제하고 원본 운영을 복구한다. 출고한 수행자는 안전한 수납까지 정산하며 완료된 이동/에너지/역할 전환을 rollback하지 않는다. |

대상은 역할/보관/예약 구성이 완성된 DroneStation이다. 주 시설은 계속 철거를 거부하지만 대체 수납처로 사용할 수 있다. 목적지는 같은 네트워크를 먼저 선택하고 실제 경로가 가까운 곳을 우선하며 부족하면 다른 네트워크를 사용한다. 수납 수량에서 완충 수행자를 출고해 비행/Dock/충전/Store를 수행한다. 이전부터 정박한 드론은 현재 수행자로 이동한다.

## 준비와 실제 중단

BuildingDemolitionCommandSystem은 기존 DemolishBuildingRequest와 BuildingDemolition 생성 요청을 사용한다. 정거장은 EndCommand에 PreparingStationDemolition만 게시하고 일반 건물의 PendingBuildingDemolition은 아직 붙이지 않는다. Task Execution은 root 생성과 같은 ECB에서 준비 상태의 Task를 연결한다. 중복 요청은 기존 root를 반환하고 배치 진행을 초기화하지 않는다.

Disabled 정거장도 일반 철거와 같은 범위로 요청을 승인한다. 실제 정거장 동작의 활성 자격은 유지하므로 비활성 중에는 이전을 보류하고 활성 복구 뒤 재개한다. 비활성 중 취소한 준비는 다음 EndCommand에 해제한다.

준비 상태는 기존 망 참가/충전을 유지한다. 일반 귀환/충전 계획에서는 새 정박을 받지 않는 정거장으로 보이고, 이미 정박한 작업 드론의 충전과 기존 작업 Activate만 허용한다. 새로운 보관 드론 활성화, 새 Dock, 일반 Store 전환은 막는다. 기존 정박의 무작업 Store도 보류하여 전원 배치 입력의 역할/출발 위치가 계획 뒤 바뀌지 않게 한다.

드론 아이템의 새 입고/출고/수집은 막는다. 준비 전에 이미 수집한 기존 운송은 원래 작업의 화물을 먼저 전달할 수 있다. 실제 cargo/StoreCargo 배정과 철거 root보다 앞선 생성 순번으로 이 예외를 증명하며, 최초 root가 아직 공개되지 않은 준비 첫 틱에는 이미 공개된 운송만 해당한다. 이 입고가 남아 있으면 전원 배치를 확정하지 않는다. 아직 수집하지 않은 운송은 확보량/빈 배정을 기존 무효화 경로로 반환하여 새 입고를 만들지 않는다. 일반 아이템은 새 입출고를 차단하고 이관 완료 이후 철거에 연결된 반출만 허용한다. 기존에 적재된 철거 화물은 사용할 수 있는 창고로 재배정한다.

## 원본과 Writer

EndSimulation에 수납 결과, 재고 증가, 해당 멤버의 예약 해제와 수행자 삭제가 함께 공개된다. 다음 Decision이 고정 멤버의 수납 결과를 소비하고, Relocation Apply가 완료량을 정산한다. 미출고 재고에는 개별 수행자 Entity가 없고, 출고 후부터 수행자가 멤버에 연결된다. [공통 수량 계약](ItemInventory.md)


| 자료 | 소유자/수명 |
| --- | --- |
| PreparingStationDemolition | Command 생성/취소, Task Execution의 Task 연결. Reservation은 Started/TotalCount, Relocation Apply는 실제 수납 확인의 CompletedCount를 쓴다. 준비 취소는 다음 EndCommand, 실제 삭제는 EndBuilding이다. |
| DroneStationRelocation | 전원 예약 성공 후 Actor가 Task와 MemberIndex로 이관 멤버를 가리킨다. 목적지·슬롯은 Reservation, 실제 출발 여부는 Execution, 단계·요청·종료는 Apply가 멤버에 기록한다. |
| DroneStationReservedSlotElement | 공통 정거장 생성이 빈 버퍼를 부착한다. Relocation Reservation이 전원분을 함께 확보하고 같은 틱 후속 경합에 공개한다. 이관 멤버의 행 하나는 드론 한 개분이다. Relocation Apply는 미출고 취소 등 잔여 예약을 반환하고, 뒤이은 Station Lifecycle Apply는 실제 Store의 예약을 재고와 함께 EndSimulation에 해제한다. |
| DroneStationRelocationCandidateElement | 공통 후보 singleton의 이번 틱 scratch. Decision만 초기화/작성하며 Reservation만 중재한다. 원본 정거장/root, 개체, 재계획 여부와 기존 생성 순번을 전달한다. |
| DroneStationRelocationIntentElement | 같은 singleton의 단계 전이 scratch. Decision 작성/Apply 소비. 과거 전체 Actor 상태를 저장하지 않아 Reservation의 새 목적지와 Execution의 HasDeparted를 덮지 않는다. |
| DroneStationRelocationRequest | 기존 Station 요청 Entity의 소유 표식. Relocation Decision만 접수하고 자기 결과만 소비한다. 일반 자동 요청 결과와 섞지 않는다. |

새 ECS 컴포넌트/버퍼 요소는 여섯 개이며 기존 드론 계약 64개에 추가해 70개다. 같은 역할의 별도 아이템 Owner/정박 관계/배터리/위치/공유 Native 인덱스는 만들지 않는다.

## 단계와 공개

1. DroneDecision에서 현재 수납 슬롯의 Drone 수량과 활성 정박 드론의 전원 자격을 확인한다. 기존 작업/화물/미완료 입고/충전이 남으면 원본을 유지한다.
2. 단일 Burst Reservation Job이 전용 슬롯의 MaxStack에서 현재 재고와 다른 예약을 뺀 수량을 읽는다. 재계획을 먼저 처리하고 신규 배치는 기존 생성 순번을 따른다. 도달 조건을 공유하는 슬롯의 여유를 정거장 단위로 합산한다. 정거장이 가득 차면 이미 배정된 드론의 대체 경로를 탐색한다. 전원 매칭 뒤 개별 전용 슬롯에 수량을 배정하고 예약과 Started를 함께 적용한다. 충전 경유의 경로 자격은 수납 예약에 따라 변하지 않는다.
3. Actor의 예약 구성은 EndSimulation에 공개되어 다음 틱부터 사용한다. Decision이 기존 Station 요청 API로 Activate/Dock/Store를 접수하며 그 실물 전환/표시는 기존 Station Lifecycle만 기록한다.
4. 재배치 Actor의 DroneMovementDecision은 전용 Decision만 작성하고 일반 Flight Decision은 해당 Actor를 제외한다. 실제 위치/격자/렌더/거리 에너지는 기존 Movement Execution이 쓴다. 도착은 다음 Decision에서 관측하고 기존 정박/충전/수납을 수행한다. 이동 뒤 별도 Execution Job은 실제 위치 변화로 HasDeparted만 기록한다.
5. Store가 성공한 틱의 EndSimulation에 재고 증가와 해당 예약 반환을 함께 공개한다. 다음 Decision이 수납 결과를 소비하고 Relocation Apply가 원본의 완료 수와 멤버 종료를 정산한다. 이전 결과와 취소 정산은 새 수납을 기록하는 Station Lifecycle Apply보다 먼저 실행한다.
6. 철거 확인은 전원 완료 수, 원본에 남은 드론 아이템/정박, 미정산 재배치 참조(Disabled 포함), 원본으로 향한 예약이 모두 정리되어야 가능하다. 일반 재고를 먼저 회수한 뒤 환급에 필요한 모든 수행자의 공개 도착과 운반 자격을 확인한다.
7. 확인과 같은 EndSimulation에 PendingBuildingDemolition/ExecutionConfirmed/실행 요청을 기록한다. 다음 EndBuilding에서 정거장 삭제와 건설비 환급 수량을 확정한다. 드론 단계가 같은 틱에 환급을 화물로 옮긴다.

다른 망으로 이관된 드론도 원본 정거장의 마무리 철거를 수행할 수 있도록 PreparingStationDemolition이 있는 BuildingDemolition root에만 대상 망 간 접근을 허용한다. 수행자의 현재 네트워크 자격은 유지하며 일반 반입/반출/공급/회수의 대상 망 제한을 확장하지 않는다.

## 공간 소비자와 실패/취소

일반 슬롯 예산은 각 단계의 임시 자료다. 철거 화물은 같은 버퍼에 운반자와 품목별 확보 수량을 기록한다. 벨트 입고 중재, 일반 운반의 후보/슬롯 계획/최종 인계, 명시 Storage Spawn Admission, 일반 Store와 최종 수납처 조회는 재고와 예약을 뺀 수량을 사용한다. 이관 Actor의 Store는 해당 멤버가 확보한 수량 한 개를 사용한다. Dock과 충전 경유는 보관 예약에 의존하지 않는다.

목적지가 사라지거나 사용할 수 없으면 미완료 Actor를 재계획하고 원본 철거를 보류한다. 현재 에너지가 부족하면 기존 충전 경유/안전 귀환 규칙을 사용하며 임의 충전/순간 이동/새 Entity를 만들지 않는다. 이미 출발한 취소 Actor는 대체 목적지가 없을 때 운영을 복구한 원본도 수납처로 사용할 수 있다.

재배치 Actor는 준비 중인 자기 원점에 슬롯 없이 정박해 충전할 수 있다. 출고된 멤버의 첫 구간은 현재 위치와 가용 배터리로, 충전 경유 이후는 최대 배터리로 평가한다. 최종 목적지는 전용 슬롯의 수납 여유 수량을 전원분 확보해야 한다. 정박은 기존 Lifecycle이, 재고 증가는 실제 Store가 검증한다. 준비 중인 정거장은 기존 이관 기체의 원점 충전만 허용하며, 새 목적지 후보에서는 제외한다.

정박 뒤 Station Entity가 소실되면 기존 Station Lifecycle의 Burst Job이 재배치 Actor의 정박 관계와 충전 이동/활동 상태를 EndSimulation에 해제한다. 요청이 없는 틱에도 이 정리는 실행한다. 위치/배터리는 보존하고, Relocation Decision은 공개된 정박 해제를 본 뒤 Charging에서 Travelling으로 전이해 새 목적지 비행을 재개한다. Decision이나 Relocation Apply가 DroneDocked 원본을 직접 제거하지 않는다.

미출고 멤버는 재고를 보존하고 예약을 반환한다. 재고에서 출고한 수행자는 첫 이동 전 취소가 들어와도 멤버와 도착 예약을 이어가며 안전 수납 후 정산한다. 기존 정박 수행자는 실제 출발을 기준으로 한다. 다른 철거 작업의 완료량에 합산하지 않는다.

## 이전 실물 보관 구조의 검증 기록

DroneStationDemolitionTests는 실제 Command/EndCommand, Building/EndBuilding, Drone의 기존 경로/이동/역할/충전/수납과 EndSimulation을 실행한다. 네트워크와 배정 전력은 fixture 입력이며, 실제 Power 통합은 기존 DroneChargingTests로 구분한다. Play Mode/Player/성능/전체 Burst AOT의 증거로 확대하지 않는다.

전원분 슬롯 부족과 복구, 정박 중 충전, 실제 Entity 보존/수납 뒤 철거, 출발 전후 취소, 바쁜 개체/화물 보존, 목적지 소실, 예약 공간의 벨트/Ownership/다른 Dock 차단, 같은 망 우선, 전원 매칭, 반복 요청, 이미 수집한 운송/미수집 차단, 취소 후 목적지 소실의 원본 귀환, Disabled 미출발 예약 정리와 일반 운반의 망 제한을 검사한다. 이미 수집한 드론 화물의 도착 전에 배치를 확정하는 사례는 보완 전 실제 실패를 재현했다.

최종 선택 검증은 Unity C# 컴파일 오류 없음/최신 runtime 및 Editor DLL, 관련 EditMode 17개 fixture 370/370(실패/생략/불확정 0)다. 새 정거장 fixture 25사례는 명시적인 네트워크/전력 입력과 실제 소유 단계 실행을 구분한다. 이미 정박한 재배치 Actor는 경유 정거장이 철거 준비를 시작해도 기존 작업으로서 이탈할 수 있다.

Disabled 정거장의 일반/레거시 요청 승인과 활성 복구 후 같은 Entity 이전, 비활성 중 취소 정리를 추가로 확인했다. 이 세 사례는 수정 전 요청 거부로 3/3 실패했고 수정 후 3/3 통과했다.

충전 경로를 보존하는 대안 완전 배치, 정박 목적지 소실 후 위치/배터리를 보존한 복구와 대체 수납, 비행 중 목적지 소실 뒤 준비 중 원본을 경유하는 충전의 회귀 3사례를 추가했다. 수정 전 3/3 실패, 수정 후 3/3 통과했고 위 관련 선택 검증에 포함한다. 전체 조합/반복 부하의 범위와 실행 근거는 [통합 검증 명세](DroneIntegrationValidation.md)를 따른다. 이 EditMode 측정을 실제 제품 장면/Player/Profiler 성능 승인으로 해석하지 않는다.

원본 슬롯이 자기 코호트로 가득 찬 최대 비행거리 경계의 단일/공유 스택 2사례를 추가했다. 수정 전 두 사례 모두 초기 배치가 거부됐고 수정 후 실제 원본 충전/동일 Entity 수납/철거까지 통과했다. 초기 예약은 원본 실물과 예약 버퍼를 변경하지 않는 것도 확인했다. 새 정책으로 도달성 차이가 없어진 기존 완전 매칭 입력은 서로 다른 위치의 비행 중 재계획으로 바꾸어 증가 경로 필요 조건을 유지했다. 마지막 테스트 입력 변경 뒤 정거장 fixture 25/25를 재실행했고, 변경 없는 생산 코드에서 통과한 다른 16개 fixture 345건과 구분해 위 370건으로 기록한다.
