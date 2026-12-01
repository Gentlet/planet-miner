# 아이템 수량 보관 계약

바닥과 벨트의 아이템은 `ItemIdentity`와 실제 격자 위치를 가진다. 입고가 성공하면 실물을 소비하고 슬롯에 수량을 더한다. 벨트 출고, 안전 방출과 현장 취소는 해당 경계에서 실물을 생성한다. 철거 재고는 출발 슬롯에서 드론으로 직접 인계한다.

| 영역 | 수량 원본 | 쓰기 책임 |
| --- | --- | --- |
| 창고/주 시설/정거장/제작/연구/연료 투입 | `StorageSlotElement`의 인덱스별 품목과 수량. 길이는 `Storage.SlotCount`다. 빈 슬롯은 None과 0이다. | 건물 생성과 초기 지급, 레시피 Command 및 연구 Preparation의 슬롯 구성, 연료 소비와 제작/연구 선소비, 건물 Apply의 입출고, 드론 인계와 정거장 Lifecycle. |
| 채굴/제작 출력 | `ProductSlotElement`. 채워진 슬롯만 번호순으로 보관한다. | 건물 Apply가 이번 틱 `ProductResult`를 반영하고 소비한다. 레시피 Command가 이전 입력 스택을 출력 후속 슬롯으로 옮긴다. |
| 공사 현장 | `ConstructionMaterialRequirementElement.DeliveredQuantity` | 드론 Lifecycle이 납품 성공량을 화물에서 차감하고 도착량과 예약을 정산한다. 취소는 도착량만 반환하고 정상 완공은 자재를 소비한다. |
| 드론 화물 | `DroneCargoState`의 한 품목, 수량, 출처, 재방출 시 자동 회수 차단 여부 | 드론 Lifecycle이 수집, 납품, 방출 성공량을 반영한다. 빈 화물은 기본값이고 한도는 `DroneCapacityState`를 읽는다. |
| 연구 회수 | `ResearchRecoveryElement`의 슬롯, 품목, 회수 가능량 | 연구 Preparation이 두 주기분을 낮은 슬롯부터 남기고 초과량을 기록한다. 드론 회수는 실제 슬롯과 회수 가능량을 함께 차감한다. |

입고는 필터, 전용 슬롯, 품목별 MaxStack, 재배치 예약을 확인한다. 활성 정박은 재고 칸을 점유하지 않는다. 창고 벨트 출고와 드론의 동일 자격 픽업은 낮은 적합 슬롯부터 선택한다. 정거장의 벨트 출고는 Drone 품목을 제외한다. 생산품은 슬롯 0을 우선한다.

## 페이즈와 경합

- Power가 계획 전체를 검증한 뒤 석탄과 연료 에너지를 갱신한다. EndPower에서 비운 슬롯은 같은 틱 벨트 입고에 사용한다.
- 건물 생산 판단은 이번 틱 벨트 입고보다 앞선다. 물리적 입출고와 생산 결과를 EndBuilding에서 확정한다. 직접 Storage/Product 요청은 건물 입출고와 생산 반영 뒤 지정 슬롯 한도 안에서 수량 하나를 더한다.
- DroneExecution이 픽업/출고의 출발 수량과 납품 공간의 상한을 준비한다. 픽업과 정거장 재고 출고는 출발 예산을 공유한다. 납품 도착 예산은 별개다. 접수 순서대로 실제 성공량만 차감하고, 드론 도메인 안에서 새로 생긴 재고나 공간으로 상한을 늘리지 않는다.
- 공사 취소는 EndCommand에 도착 수량을 반환한다. 최종 납품으로 충족된 현장은 다음 틱에 완공을 검사한다. 월드 방해물은 생존 실물의 위치와 삭제 예정 여부로 판단한다.
- 건물 철거는 원본 재고를 회수하고 건설비 전량을 운반할 드론이 도착한 뒤 확정한다. EndBuilding이 확보한 환급 수량은 같은 틱에 실제 드론 화물로 인계한다. [철거 반환/환급 계약](DroneDemolition.md#반환환급실패)을 따른다.
- 취소된 월드 회수 화물은 재배정 중에도 자동 회수 차단을 보유한다. 방출 시 생성한 Entity를 키로 차단을 게시하며, 유효한 명시 회수 요청이 이를 해제한다.

## 정거장 전환과 재배치

`ActivateStored` 요청은 정거장과 출발 슬롯을 받는다. 슬롯의 Drone 하나를 차감하고 완충 수행자와 결과를 EndSimulation에 공개한다. `Store`는 완충/무배정/빈 화물 자격과 슬롯을 확인한 뒤 수행자 삭제, 재고 증가, 결과를 함께 공개한다. 정박 해제는 현재 수행자가 이어서 비행한다.

정거장 철거 작업의 `DroneStationRelocationMemberElement`는 출발 슬롯 또는 정박 수행자, 목적지, 슬롯, 상태와 미소비 요청을 기록한다. 예약 키는 작업과 멤버 인덱스다. 도착 공간과 경로를 전원분 확보한 뒤 출고하며, 경유 충전은 출발 스택과 도착 수납 예약에 의존하지 않는다. 출고 전 취소는 재고와 원본 정거장을 보존하고 도착 예약을 반환한다. 출고한 수행자는 안전한 수납까지 추적한다. 수행자가 삭제된 뒤에도 멤버가 수납 결과와 예약을 정산한다.

## 검증 기록

이 절은 수량 보관 이관과 이전 철거 반환 정책의 당시 실행 기록이다. 새 회수·환급 흐름의 검증과 구분한다.

Unity 6000.6.8f1에서 선택 EditMode의 건물/정거장/연구/연료/드론 인계/부트스트랩 186건과 귀환/충전 37건을 통과했다. 통합 Fixture의 11개 사례 중 마지막 남은 2개는 수량 기준 fixture로 수정 후 개별 재실행했다.

V2 Test Scene에서 시작 재고 130개와 월드 아이템 0개, 철광석 3개의 벨트 입고와 철 3개의 제작/벨트/드론 운반, 정보 UI의 ActivateStored 요청, 정거장 철거와 드론 12기 보존을 확인했다. 철거 뒤 도착 슬롯 예약과 정합성 위반은 0이었다. [Play 부트스트랩](../../Logs/Codex/InventoryQuantity/PlayBootstrap.json) / [Play 철거 정산](../../Logs/Codex/InventoryQuantity/PlayStationDemolition.json)

운반 부하 10/50/100기에서 각 2,000틱 동안 운반을 세 차례 완료했다. 중앙값은 2.91/4.68/6.92 ms다. 50기 동일 규모의 이전 Editor 기록은 52.85 ms였으며, 해당 수치는 전체 배치의 틱 측정이다.

철거 실패 처리 보완 전 Windows Release에서 드론 500기와 초기 재고 10,000개 조건으로 전후 각 3회 측정했다. 프레임 중앙값은 32.88ms에서 24.81ms, P95는 50.81ms에서 32.29ms로 줄었다. 구조 변경 횟수는 미계측이다. [Player 측정](../../Logs/Codex/InventoryQuantityPlayer/fixed-comparison.json)

재고 반환 프리팹을 없앤 회귀 사례는 수정 전 실패 결과가 누락되어 실패했다. 수정 후에는 건물과 재고가 보존되고 Fatal과 실패 결과 게시, 실행 요청 제거를 확인했다. 철거 EditMode 27건과 저장 입출고 EditMode 4건이 통과했다. [수정 전](../../Logs/Codex/InventoryQuantityPlayer/demolition-before.xml) / [철거](../../Logs/Codex/InventoryQuantityPlayer/issues-fixed-DroneDemolitionTests.xml) / [저장 입출고](../../Logs/Codex/InventoryQuantityPlayer/issues-fixed-Phase3StorageOwnershipTests.xml)
