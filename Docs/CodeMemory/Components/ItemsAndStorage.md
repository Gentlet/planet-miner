# 아이템과 보관 컴포넌트

[전체 색인](README.md) / [아이템 수량 보관 계약](../../Specifications/ItemInventory.md)

## ItemIdentity

바닥과 벨트의 아이템 엔티티가 보유하는 품목이다. ItemAuthoring이 품목을 베이킹하고 ItemLifecycleUtility가 월드 아이템 생성 시 사용한다. 입고 및 월드 회수의 성공으로 수량을 원본에 더하고 해당 실물을 삭제한다. ItemSpatialSyncSystem은 실제 격자의 살아 있는 실물을 인덱싱한다.

## ItemRegistry

품목 설정 보유 엔티티를 식별한다. `ItemConfigElement` 버퍼가 품목별 MaxStack의 원본이다. 해당 설정으로 입고 한도와 제작/연구 전용 슬롯 수를 계산한다.

## ItemConfigElement

`ItemType`과 양수 `MaxStack`을 설정한다. 슬롯 수는 건물의 `Storage.SlotCount`에서 가져온다.

## StartingItemConfig

초기 지급 정의를 소유하는 설정 엔티티의 식별자다.

## StartingItemConfigElement

품목과 지급량이다. 부트스트랩의 슬롯 계획이 필요한 공간을 모두 확인한 뒤 슬롯 수량을 초기화한다.

## SpawnItemRequest

World 목적지는 위치에 월드 실물을 만든다. Storage/Product는 지정 슬롯의 자격과 잔량을 확인하고 수량 하나를 기록한다. 요청은 EndBuilding에 소비된다.

## DestroyItemRequest

월드 실물의 삭제 예정 태그다. 벨트 입고는 슬롯 반영 성공 즉시 태그를 활성화하고 ItemLifecycleApplySystem이 EndBuilding에 삭제한다. 드론 회수는 성공 즉시 태그를 활성화해 중복 회수를 차단하고 EndSimulation에 삭제를 기록한다.

## Storage

창고·주 시설·정거장·제작기·연구소·석탄 발전기의 슬롯 개수다. 일반 보관·연료 건물은 양수 슬롯을 사용한다. 제작기는 레시피 미선택 또는 재료가 없는 레시피일 때, 연구소는 입력을 처음 구성하기 전 또는 전체 연구 재료 목록이 비었을 때 0슬롯을 허용한다. 이때 전용 입력 레이아웃과 허용 목록이 비어 있어야 한다. 개발용 월드 검증기가 이 조건과 보관 버퍼 길이를 검사한다.

## StorageSlotElement

건물의 실제 보관 수량이다. 인덱스가 슬롯 번호이며 버퍼 길이는 `Storage.SlotCount`와 같다. 빈 슬롯은 기본값이며 한 슬롯에 같은 품목만 쌓인다. 보관품의 필터·전용 슬롯·개수 제한은 입고 경계에서 확인한다. 출력은 낮은 슬롯 번호부터 선택한다.

## StorageFilter

입고 가능 품목을 결정한다. 일반 창고의 필터 변경은 이미 보관 중인 재고를 출고할 수 없게 하지 않는다.

## BuildingInputSlotElement

제작과 연구의 빈 입력 슬롯에도 적용되는 지정 품목이다. 인덱스는 `StorageSlotElement`와 대응한다.

## BuildingItemInputDecision

벨트 끝 실물에 붙는 enableable 판정이다. Decision에서 목적지를, Reservation에서 슬롯을 확정한다. StateApply는 승인된 슬롯에 수량을 반영한 뒤 요청을 비활성화한다.

## BuildingItemOutputDecision

생산품 버퍼가 있는 건물의 출고 판단은 ProductItemOutputDecisionSystem이 단독으로 작성한다. 채굴기에 별도 보관 구간이 있으면 생산품이 비었을 때 보관품을 선택한다. 제작기의 재료 버퍼는 이 경로에서 소비하지 않는다. 두 출처 모두 기존 벨트 예약과 EndBuilding 인계를 따르며 건물당 한 틱에 한 건을 요청한다.

건물의 출발 영역·슬롯·품목과 목적 벨트를 담는 enableable 판정이다. 대상 경합의 승자는 StateApply가 수량을 차감하고 월드 실물 하나를 생성한다. EndBuilding이 실물을 공개한다.
