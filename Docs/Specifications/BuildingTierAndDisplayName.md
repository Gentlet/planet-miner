# 건물 티어·표시 이름

2026-10-11 사용자 확정과 현재 구현 계약. 기존 F-022 크기 원본 계약을 종류·티어 단위로 확장한다.

## 정의와 편집

- 배치 식별자는 건물 행의 `11000001`부터 쓰는 구분 110의 정수 `buildingId`다. 행 순서와 표시 이름에 관계없이 명시하고 이미 쓰는 ID를 재할당하지 않는다. 연구와 철거도 같은 ID를 사용한다.
- 건물 정의와 역할별 전력/정거장 설정은 프로젝트의 `Tools/TableBuilder/Tables/`에 있는 [BuildingDefinitions.xml](../../Tools/TableBuilder/Tables/BuildingDefinitions.xml)에 작성한다. [BuildingConstructionMaterials.xml](../../Tools/TableBuilder/Tables/BuildingConstructionMaterials.xml)에는 `buildingId + itemId`당 한 행을 작성한다. 수량은 양수 int다. [TableBuilder](../../Tools/TableBuilder/README.md)가 두 XML과 ID 참조를 검증한 뒤 [BuildingDefinitions.json](../../Assets/Resources/Config/BuildingDefinitions.json)과 [BuildingConstructionMaterials.json](../../Assets/Resources/Config/BuildingConstructionMaterials.json)을 생성한다. 자재 행이 없는 건물의 비용은 빈 목록이다.
- 표시 이름은 설정 소유의 FixedString128Bytes(최대 UTF-8 125바이트)다. 외부 TableBuilder는 공백만 있는 이름, 누락, 용량 초과를 거부하고 중복 이름을 허용한다. 이름을 변경해도 건물 ID는 바뀌지 않는다. 설치 건물별 별칭이나 UI는 이번 범위가 아니다.
- 기존 실제 11종은 전부 tier 1과 현재 종류명을 displayName에 명시했다. 기존 수치와 자재·해금 조건은 유지하고 실제 상위 티어 데이터/신규 프리팹은 추가하지 않았다. 구조는 모든 종류의 티어를 표현하며 우선 창고의 추가 티어 데이터를 후속으로 편집한다.
- BuildingPrefabDatabaseAuthoring.Prefabs는 BuildingId와 Prefab, 선택적 코너 머티리얼과 회전 메시를 등록한다. 현재 SubScene의 건물 프리팹 ID는 제품 테이블과 일치한다. 양수 ID를 정의와 동일하게 등록한다. 서로 다른 ID가 같은 프리팹을 참조할 수 있으며, 이때 [코너 렌더 설정](../CodeMemory/Components/BeltsAndRouting.md#buildingcornerrendervariants)을 공유한다. ResourcesAutoLoad·LoadMode·PopulateFromResources와 건물 DB 전용 자동 채우기 Inspector는 제거했다. Item/Resource의 자동 탐색은 유지한다.
- footprint 원본은 해당 조합의 BuildingConfigElement.Footprint다. 프리팹 목록/DB에 크기·표시 이름을 복제하지 않는다. 동일 조합의 크기는 고정하고 방향 적용 전 크기를 저장한다.

## 초기화와 오류

외부 TableBuilder가 두 XML의 형식, 기능 설정, 시작 시설의 유일성과 자재의 건물 ID 참조를 검증한다. 제품 Config Init은 생성된 두 JSON을 읽고 건물 ID로 자재를 연결해 설정과 비용 버퍼를 한 번 게시한다. 파일 누락 또는 건물 ID 연결 실패는 미게시·Fatal로 처리한다. 코드에서 직접 전달하는 PublishConfig 및 사전 등록 설정은 Unity가 ECS 값 계약을 검사한다. 사전 등록의 호환 런타임 버퍼도 동일한 BuildingId 집합이어야 한다. 직접 게시와 사전 등록도 BootstrapOnly 정의 하나를 요구한다. 구형 buildings 루트와 buildingType / 평면 power를 사용하는 건물 설정 JSON은 거부한다.

PrefabDatabaseInitializationSystem은 Config의 모든 건물 ID에 정확히 하나의 프리팹 등록을 요구한다. 등록 ID는 양수이며 건물 정의와 연결되어야 한다. 단일 DB와 프리팹 생존/Prefab/LocalTransform도 검사한다. 실패는 기존 로그·Ready 미게시·SimulationFatalError·자동 재시도 없음 규칙이다. Config Init 실패는 부분 게시하지 않으며 무효 사전 등록 원본은 보존한다.

## 상태 소유와 전달

1. 배치 Producer는 PlacementRequestCandidateElement.BuildingId와 기본 크기 스냅샷을 Submit으로 접수한다. 미리보기와 Command는 ID로 정의를 찾아 해금, 크기와 배치에 필요한 기능을 검증한다. ID가 0이거나 등록되지 않으면 UnknownBuildingId로 거절한다.
2. EndCommand에서 ConstructionSite에 승인된 TargetBuildingId와 현장 상태를 기록하고 요구 자재를 게시한다.
3. BuildingStateApply 마지막의 완공은 현장 ID로 정의와 프리팹을 찾아 공통 SpawnBuilding으로 만든다. 실패하면 현장/도착 자재를 보존한다. 성공한 새 완공 건물의 BuildingIdentity와 기능별 컴포넌트를 EndBuilding에서 확정한다. 복사 도구는 현장 또는 완공 건물의 ID를 가져간다.
4. 직접 SpawnBuildingRequest도 BuildingId를 전달한다. (0,0) 크기만 생략이며 해당 정의의 크기를 사용한다. ID에 해당하는 정의나 프리팹이 없으면 생성하지 않고 기존 실패 경계를 따른다.
5. 철거 환급은 완공 건물의 BuildingId와 일치하는 비용 행을 사용한다. 철거 승인 뒤 연결된 반출/회수로 보관 및 생산품의 슬롯 수량을 먼저 비운다. EndBuilding에서 확정한 건설비 환급 수량은 같은 틱에 드론 화물로 인계한다. [철거 계약](DroneDemolition.md#반환환급실패)
6. BuildingSpatialSyncSystem은 BuildingInfo에 엔티티와 원점, 방향, 완공 건물의 BuildingId를 기록한다. 크기/방향은 기존 footprint 계산과 Fence를 따른다. 기존 벨트와 요청의 ID와 원점이 일치하고 회전할 공간이 유효할 때 방향을 변경한다.

완공 건물과 공사 현장의 미리보기는 Up(+Y) 기준의 표시 메시를 건물 `Direction`에 맞춰 회전한다. `Apply Table Textures`가 머티리얼에 연결한 `_BaseMap` 텍스처의 높이 / 너비를 건물 DB Baker가 `BuildingPrefabElement`에 저장한다. 자동 표시 변환은 단위 Quad의 로컬 X를 기본 footprint의 너비에 맞추고 Y는 너비에 저장한 비율을 곱한다. 텍스처 비율을 얻을 수 없으면 기본 footprint의 높이를 사용한다. 이미지 크기는 투명 여백을 포함해 계산한다. 회전 후 월드 X 너비가 점유 너비를 초과하면 두 축을 같은 배율로 줄인다. 이렇게 계산한 기본 메시를 점유 중앙에 놓고, 점유 높이를 넘으면 하단을 점유 영역 하단에 맞춘다.

[`BuildingFootprintUtility`](../../Assets/Scripts/Common/BuildingFootprintUtility.cs)의 `VisualOverlapPerSide`는 기본 메시의 각 변에 추가할 월드 칸 수다. 기본값은 변당 `0.2`칸이며 `0`이면 기본 메시 크기를 사용한다. 실제 건물과 공사 미리보기는 건물 설정의 `BeltTransport`로 벨트를 구분한다. 벨트의 겹침 폭은 0이다. 공통 표시 변환은 기본 메시의 위치를 잡은 뒤 가로와 세로에 겹침 폭의 두 배를 더한다. 점유와 벨트 연결은 원래 footprint를 사용한다. 프리팹 루트에 작성된 `PostTransformMatrix`가 있으면 그 행렬을 건물 방향 회전과 합성한다. 저장 복원은 같은 건물 생성 경로를 사용한다. 기존 벨트의 방향 변경은 `Direction`과 표시 변환을 함께 EndCommand에 공개한다.

표시 이름은 건물 ID로 조회하며 건물마다 복제하지 않는다. 해금 상태와 RequiredResearch는 건물 ID별 행이다. SetBuildingUnlocked는 지정한 ID만 갱신하며, 실제 연구 완료의 해금 Writer와 공개 경계는 [연구 계약](../CodeMemory/Components/Research.md)에 연결되어 있다. 티어 변경·기존 건물 승급 Writer는 추가하지 않았다.

## 전력 설정 통합 (2026-10-12 Task 8.1)

전신주 범위·발전량·소비량·석탄 연료는 제품 BuildingDefinitions의 각 BuildingId에 정의한다. 건물의 전력 능력은 해당 정의를 사용하며 다른 티어의 값으로 보충하지 않는다. 전신주의 공급 범위와 연결 범위는 각각 단일 스칼라 셀 반경 range를 사용한다. 조회와 표시는 중심 ± range의 경계를 포함하는 정사각형을 사용한다. 서로 다른 Tier/range의 전신주도 둘 중 한쪽 연결 범위에 상대 중심이 포함되면 연결한다(OR).

연료함은 Features/PowerGeneration/FuelStorage의 slots를 사용한다. 각 허용 연료는 자신의 energyPerItem과 ItemConfig의 MaxStack을 사용한다. 기존 석탄 발전기는 1슬롯이며 석탄 한 개당 에너지는 600이다.

외부 TableBuilder는 전력 기능과 슬롯 규칙을 검증한다. Unity 로더는 features의 값을 BuildingConfigElement.Power에 기능별로 게시한다. 직접 ECS 게시와 사전 등록의 전력 값은 Unity에서 검사하며 무효 입력은 부분 게시하지 않는다. 별도 PowerConfig.json은 이관 후 제거했다. 필수 필드·실행 순서·상태 소유권·실제 사용 정산과 검증 범위는 [전력 명세](PowerGrid.md)를 따른다. 현재 망/연료/생산/충전 Writer와 참가자 생성은 각 실행 계약에 연결되어 있다. 설정 게시와 실제 실행 검증은 서로 다른 근거이며 제품 시작/Play Mode/Player 검증까지 완료한 것으로 확대하지 않는다.

## 후속과 검증

건설 선택 바는 표시 이름과 티어를 보여주고 선택한 건물 ID를 전달한다. 실제 추가 창고 티어 수치/명칭/프리팹과 기존 건물 승급은 후속이다. 연구 진행/완료 해금은 현재 연구 계약에 연결되어 있다. 극단적인 크기의 산술 상한은 이번 구현 범위에 포함하지 않는다. F-025는 기존 V2를 빌드·편집 공통 진입으로 선택하고 세 DB의 실제 베이킹/초기 검증을 확인해 완료했다. F-025의 검증 범위는 실제 베이킹과 초기 검증이다.
