# 아이템 실물, 저장 슬롯과 벨트

## 보관 원본

| 위치 | 수량/실물 원본 |
| --- | --- |
| 바닥/표면 벨트 | 별도 Entity의 `ItemIdentity`, `GridPosition`, Owner와 벨트 이동 상태 |
| 건물 입력/저장/연료 | `StorageSlotElement`의 슬롯별 품목과 수량 |
| 생산품 | `ProductSlotElement`, 주생산품 슬롯 0 |
| 드론 화물 / 현장 | `DroneCargoState` / 자재 요구의 `DeliveredQuantity` |

- `Storage.SlotCount`와 품목 `MaxStack`을 별도로 검사한다. 용량 0 이하의 품목은 받을 수 없다. 보관품 출고는 낮은 슬롯부터다. 제작기의 `BuildingInputSlotElement`가 있으면 그 품목의 전용 슬롯만 받는다. 연료/드론 전용 구간은 각 자격을 적용한다.
- `BuildingItemInputDecisionSystem`이 월드 소유이며 활성 `BeltMovementState`인 종단 실물을 선택한다. 정체로 이동량이 0이어도 활성이면 대상이다. `BuildingStorageInputReservationSystem`은 같은 품목의 빈 슬롯을 스택 한도까지 공유해 예약하고 `BuildingItemStorageApplySystem`은 승인된 실물만 소비한다.
- 허용 연료의 벨트 입고는 연료함을 먼저 예약하고, 자리가 없으면 필터에 맞는 일반 슬롯을 찾는다. 연료함 벨트 출고는 해당 테이블의 `beltOutput`을 따른다.
- [운반 설정](../LocalMods.md#품목-운반-설정)에서 벨트 입고를 막으면 `BuildingItemInputDecisionSystem`이 `BeltInputDisabled`를 읽어 후보를 만들지 않는다. 바닥 수집은 같은 슬롯 예약을 계속 쓴다. 벨트 출고를 막으면 출고 결정 컴포넌트를 붙이지 않아 빈 창고 옆 벨트의 진입 방향도 달라질 수 있다. 생산품 버퍼와 결과는 유지한다.
- 건물 생성과 저장 경로 계산은 `BuildingConfigElement.HasInventoryBeltOutput`으로 채굴기, 제작기, 일반 보관 건물, 드론 정거장과 연료함의 출구를 판정한다. 실행 중에는 `BuildingItemOutputDecision`이 붙어 있으면 빈 창고도 출구가 있다. 이 컴포넌트는 이번 틱에 후보가 있을 때만 활성화한다. 연료함의 `beltOutput=false`는 해당 칸의 출고만 막는다. 분배기와 합류기의 연결은 각 라우팅 규칙을 따른다.
- 제작과 연구는 입력 슬롯의 수량을 차감한다. 이때 월드 실물을 삭제하지 않는다.
- 벨트 입고와 바닥 수집은 `BuildingItemStorageApplySystem`, 지하 진입은 `UndergroundBeltApplySystem`이 월드 실물의 `DestroyItemRequest`를 켠다. `ItemLifecycleApplySystem`이 삭제를 기록하고 EndBuilding 재생 시 실물이 사라진다. 드론 회수는 `DroneTaskLifecycleApplySystem`이 재사용을 막기 위해 같은 표식을 켜고 EndSimulation ECB에 직접 삭제를 기록한다. 실제 제거는 EndSimulation 재생 시점이다.
- `StorageItemOutputDecisionSystem`과 `ProductItemOutputDecisionSystem`은 외향 벨트 입구 여유를 검사한다. 채굴기는 생산품 우선, 생산품이 비었을 때 보관품을 선택한다. 출고 실물 생성은 EndBuilding에 확정한다. 공통 스폰은 `ItemLifecycleUtility`를 사용한다.

## 제작기 생산품 순환 출고

- 벨트 출고가 열려 있는 제작기는 `ProductOutputCursor`에 다음 탐색 슬롯을 보관한다. 기본 표와 기존 팩을 포함해 고체 산출이 두 종류 이상인 레시피에 적용한다. 0번은 주산출이고 이후는 부산물 선언 순서다. 유체와 일반 보관품은 이 순서에 들어가지 않는다.
- `ProductItemOutputDecisionSystem`은 다음 번호 이상의 첫 점유 슬롯을 고른다. 없으면 처음으로 돌아간다. 주산출 A 4개와 부산물 B 2개가 있으면 A B A B A A 순서로 한 번에 하나씩 내보낸다. 점유 슬롯이 모두 사라져도 다음 번호는 유지한다.
- 예약을 받은 뒤 `BuildingItemOutputApplyJob`이 재고 하나를 차감하고 벨트 실물 생성 명령을 기록하면 해당 슬롯 다음 번호를 저장한다. 마지막 슬롯 다음은 0이다. 벨트 막힘, 경합 탈락, 차감 실패, 드론 지정 픽업은 순번을 바꾸지 않는다. 실물은 EndBuilding에 공개한다.
- [레시피 변경](Production.md)으로 남은 생산품과 반납 재료는 번호가 낮은 칸부터 비운다. 이때 새 레시피의 순번은 0으로 유지한다. [저장과 복원](SaveLoad.md#콘텐츠-호환-경계)은 점유 버퍼 위치 대신 슬롯 번호를 보존한다.

## 바닥 수집

- `GroundCollectionPreparationSystem`은 기존 ItemSpatialIndex와 BeltSpatialIndex의 Reader다. 열린 드론 회수 작업/배정/회수 요청을 보호하고 비활성 벨트도 제외한다. 재고 조건, 수집 범위, 품목 필터, 저장 여유를 통과한 바닥 실물만 대상 버퍼에 넣는다.
- `GroundCollectionDecisionSystem`은 EndPower에서 확정된 전력을 확인하고 탐색 순서와 요청 수를 정한다. 거리 동률은 셀 y/x, 품목, 실물 순이다. `BuildingStorageInputReservationSystem`은 기존 벨트 입고를 먼저 배정한다.
- `ReserveCollectedItemsJob`은 같은 슬롯별 입고량을 이어받아 수집기 원점 y/x 순서로 경합을 중재한다. 각 수집기의 후보 순서대로 남은 공간과 바닥 실물을 함께 승인한다. 거부된 수량은 같은 틱에 다른 후보로 대체하지 않는다. `BuildingItemStorageApplySystem`만 저장량과 실물 삭제 요청을 갱신하고 삭제는 EndBuilding에 공개된다. 수집 후보와 판단은 저장하지 않으며 다음 틱 다시 만든다. [행동 작성](../LocalMods.md#건물-행동-정의)

## 이동과 경합

- `BeltMovementDecisionSystem`이 현재/다음 셀의 실물 간격, 연결, 수용량과 이동량을 정한다. `BeltMovementExecutionSystem`이 격자/진행도/진입 방향/시각 위치를 반영한다. `BeltMovementState`는 enableable 실제 이동, `BeltMovementDecision`은 틱 계획이다. 플레이어가 바닥에 둔 아이템은 이전 진행도만으로 벨트 이동에 들어가지 않는다.
- `GameConstants.ItemSpacing`은 0.25칸이다. 일반 표면 속도 상한 `(1 - ItemSpacing) / MaxSimulationDeltaTime`은 현재 7.5칸/초다. 같은 틱 최대 이동량이 다음 셀 이후 입구의 최소 간격을 유지하도록 한다.
- `BeltEntryUtility.HasEntrySpace`는 활성 이동 중인 월드 소유 아이템의 기존 공간을 검사한다. `BeltDestinationReservationSystem`은 별도로 출고/라우팅 후보 중 목적지당 한 개를 Stamp 기준으로 승인한다. 일반 벨트끼리의 T형 직접 합류에는 자동 경합 중재와 교착 해소 보장이 없다.
- 분배기와 합류기는 1×1 건물에 `beltRouting`만 지정한다. [건물 설정 검증](../Architecture/Startup.md)에서 다른 기능과의 결합을 거부해 입고와 라우팅이 같은 벨트 끝의 실물을 동시에 승인하지 않도록 한다.
- 분배기 후보는 forward → right → left, 합류기는 back → left → right 순환이다. 실제 전달과 커서는 승인된 `RoutingTransferDecision`을 `RoutingApplySystem`이 사용한 뒤 갱신한다.
- 지하 FIFO와 비활성 출구 간격은 [지하 운송](Underground.md), 드론 목적지 수량과 화물 정산은 [비행과 인계](../Drones/FlightAndTransfer.md)를 따른다.
