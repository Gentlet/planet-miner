# 청크, 광물/유체원과 바닥

## 청크 수명

1. `InitialChunkLoadBootstrapSystem`은 시작 대기 해제 뒤 원점 주변 설정 범위를 요청한다. `CameraChunkLoadController`는 입력과 카메라 반영 뒤 시야 및 주변 1청크의 미생성 좌표를 기본 한도 안에서 기존 큐에 추가한다.
2. `ChunkLoadCommandSystem`은 `GeneratedChunkTracker.Map`(완료)과 `Pending`(접수, 완료 인계 대기)으로 중복을 거른다. `GeneratedChunkReadyElement`를 생성 소비자에게 전달한다.
3. `ResourceGenerationCommandSystem` / `ResourceGenerationUtility`가 시드/후보 청크/품목 또는 유체 ID에서 결정론적으로 패치를 계산한다. 대상 청크 안의 셀만 사용한다. `HashSeed`는 기본 품목의 기존 번호, `HashFluidSeed`는 유체 ID 일련번호에서 1을 뺀 값을 사용한다. `TileId`는 광물의 품목 번호 또는 유체 ID다. 후보 청크 안에서 광물이 겹치면 설정 순서상 먼저 점유한 셀이 우선한다. [콘텐츠 인덱스](../Architecture/Startup.md#콘텐츠-식별)는 이 순서에 관여하지 않는다. 팩 광물과 팩 유체원은 영구 키에서 계산한 PackSeed로 후보를 정하며 기본 설정 뒤에 키 순으로 붙는다. 같은 후보 청크에서 충돌할 때 앞선 행이 우선한다. 좌표 변환은 `ChunkUtility`의 floor division을 따른다.
   - [외부 바이옴](../LocalMods.md#바이옴과-자원-분포)의 광물/유체원 규칙은 셀별로 적용한다. 초기화 시 규칙이 있는 자원만 바이옴 순서의 가중치 구간을 만든다. 생성 시 후보별로 동일한 첫 난수를 뽑고 최대 가중치 안에서 기존 반경과 셀별 RNG를 재현한다. 가중치가 0이거나 추첨값이 가중치를 넘으면 점유 전에 해당 셀을 제외한다. 규칙이 없는 월드에는 추가 난수나 바이옴 조회가 없다.
   - 바닥 메시와 자원 규칙은 `FloorBiomeSampler.SampleCornerRegion`으로 같은 네 꼭짓점의 [바이옴 영역](#바이옴-영역)을 읽는다. 네 꼭짓점 모두 같은 바이옴이면 그 셀의 규칙도 같다. 혼합 셀에서는 전이 추첨 결과가 꼭짓점 중 하나와 일치하면 그대로 쓴다. 일치하지 않으면 셀 해시로 네 꼭짓점 중 하나를 고른다. 저장한 자원은 복원할 때 다시 추첨하지 않는다.
4. EndCommand가 실제 자원과 `GeneratedChunkCompletedElement`를 함께 공개한다. 빈 청크도 완료한다. Synchronization은 자원 구성이나 위치가 바뀌면 인덱스를 재구축한다. 다음 Command가 완료 알림을 받아 Tracker에 기록한다.

초기 청크의 한 변은 1~3청크다. 설정값 0은 기본값 3으로 해석하고 음수/상한 초과는 거부한다. `ChunkUtility`는 전체 셀 범위가 int로 표현되는 청크만 허용한다. 자원 패치의 중심/월드 좌표/반경 제곱은 long으로 계산한다.

## 바이옴 영역

- 새 게임은 월드 생성 버전 2(Natural)를 사용한다. `BiomeRegionSizeInChunks`는 중심점의 기준 간격이다. `FloorBiomeSampler`는 시드로 각 중심점을 기준 간격의 축별 30% 이내에서 옮긴다. 좌표를 섞을 때 y 성분의 비트를 회전해 원점 반대편에 같은 바이옴이 반복되는 현상을 줄인다.
- 큰 굴곡과 중간 굴곡을 합친 흐름과 잔결은 따로 감쇠한다. 두 변위를 65%와 35%로 섞어 이동 길이를 설정 진폭의 95% 이내로 제한하고 좌표축을 회전한다. 같은 위치는 청크를 불러온 순서와 무관하게 같은 영역을 얻는다.
- 변형된 위치의 주변 3×3에서 가장 가까운 중심점이 영역을 정한다. 같은 거리이면 영역 좌표의 y, x 오름차순으로 고른다. 바이옴은 영역별로 등록 가중치에 따라 선택한다. 변형된 좌표에서 가장 가까운 두 중심점의 수직 이등분선까지 거리를 셀 단위로 계산해 바닥 혼합과 전이 추첨에 쓴다.
- [복원한 생성 버전](SaveLoad.md#콘텐츠-호환-경계)에 따라 1(Grid)은 변형된 사각 격자와 기존 광물 해시를 유지한다. 2는 중심점 방식으로 바이옴을 정하고 광물 후보의 두 청크 좌표, 월드 시드, 품목 번호(팩은 영구 키 기반 시드)를 함께 섞어 종류별로 추첨한다. 완료 청크의 표시와 미방문 청크의 자원 규칙 모두 복원한 버전을 따른다.

## 호수와 물가

- 생성 버전 2에서 `ResourceGenerationUtility`는 [월드 생성 표](../../Tools/TableBuilder/README.md#원본-편집-기준)의 `isLake`가 참인 기본 유체원만 호수로 만든다. 기존의 가중치/반경/중심 추첨 후 패치 시드로 방향과 장축, 휘어짐, 양 끝의 폭을 정한다. 외곽은 설정의 최대 반경 안으로 제한한다. 광물, 외부 팩 유체원, 원형 샘과 버전 1의 모든 패치는 원형 방식으로 생성한다.
- 대상 청크 바깥 한 줄까지 같은 후보를 계산한다. 바이옴 가중치를 적용한 뒤 광물 우선과 유체원 선점 순서를 반영해 같은 유체의 2×2 영역에 속하는 호수 후보만 남긴다. 바깥 한 줄은 판정에만 사용한다. `ResourceGenerationCommandSystem`이 대상 청크에서 주 시설과 이미 있는 건물을 제외하므로 최종 점유는 후보와 다를 수 있다. 저장한 수원은 그대로 복원한다.
- [수원 프리팹](../../Assets/Resources/Prefabs/Resource/WaterSpring.prefab)은 베이킹할 때 [표시용 이웃 마스크](../../Assets/Scripts/Components/Resources/ResourceComponents.cs)와 꼭짓점 변위까지 포함한 렌더링 범위를 준비한다. `SelectResourceTileJob`은 `WaterShoreNeighbors`가 있는 렌더러에 같은 유체의 8방향 이웃을 기록한다. 4×4와 연결형 47칸 모두 이 마스크를 사용하며 타일 번호는 각 형식의 규칙으로 선택한다.
- [물가 셰이더](../../Assets/Settings/WaterShore.shader)는 공유 꼭짓점을 같은 방향으로 옮기고 셀 안에서 물결을 표현한다. [아틀라스 생성 시 물가 채색](../../Tools/TableBuilder/README.md#자원-아틀라스)은 원본의 `WaterShore` 라벨로 따로 선택한다. 취수와 건물 점유의 기준은 계속 `FluidSourceElement`다.

## 원본과 표시

- 자원 행은 품목 ID 또는 액체 유체 ID를 사용한다. 참조와 반경 0~5칸은 테이블과 `WorldGenerationConfigLoader`가 검사한다. 가중치나 채움 확률 0은 신규 생성 필수 프리팹 요구에서 제외되지만, 저장에 남은 자원의 복원에는 프리팹 등록이 필요하다.
- 광물과 유체원은 자원 프리팹과 `ResourceNode`로 생성한다. 재고 있는 광물만 채굴 자격에 기여한다. 유체원 위치/종류의 공개 계약은 `FluidSourceElement`, 같은 Command에서 일반 건설 충돌을 막는 입력은 `FluidSourcePendingElement`다. 취수기는 공개 유체 ID와 설정을 대조한다.
- `ResourceTilePresentationSystem`은 `ResourceSpatialIndexFence`를 따라 같은 `TileId`의 이웃을 읽고 `ResourceTileSelector`로 아틀라스 칸을 고른다. 월드 최초 준비 시 렌더러와 연결 목록을 쓰던 작업이 완료된 뒤 프리팹을 조회한다. 준비가 실패하면 부분 등록한 머티리얼과 선택 표를 해제하고 다음 갱신에서 다시 준비한다. 이전 타일 선택이 있고 관련 Writer가 완료된 상태에서 자원의 구성, 위치, 종류, 렌더러 연결과 시드 변경이 감지되지 않으면 기존 선택을 유지한다. 자원 타일 머티리얼 선택은 이 시스템이 소유하며 저장에 넣지 않는다. [아틀라스 원본과 생성](../../Tools/TableBuilder/README.md#자원-아틀라스)
- `FloorBiomeSampler`가 시드와 좌표로 바이옴을 정한다. `FloorChunkRenderController`는 완료 청크 중 시야+여유 범위에 메시를 만들고 범위 밖 표시 객체를 회수한다. 표시 회수 뒤에도 시뮬레이션 청크와 완료 이력이 남는다.
  - `FloorChunkMeshBuilder`는 샘플러가 계산한 꼭짓점별 거리를 한 셀까지로 제한하고 메시 색상 RGBA에 좌하/우하/우상/좌상 순으로 담는다. 인접 청크는 공유 변 양끝의 바이옴과 거리 값이 같다.
  - [바닥 셰이더](../../Assets/Settings/FloorBiome.shader)는 혼합 셀에서 네 꼭짓점의 거리와 월드 좌표에 고정한 노이즈로 바이옴 비율을 조절한다. 셀 변에서는 공유하는 두 꼭짓점만 기여한다. 바닥 무늬와 혼합 비율은 표시 전용이며 자원 배치와 저장 데이터에 쓰지 않는다.
  - `FloorBiomeTextures`는 [기본 바이옴 호환 번호](../../Assets/Scripts/Config/ContentCatalog.cs)로 초원/모래/붉은 흙의 첫 레이어를 찾는다. [바닥 머티리얼](../../Assets/Settings/FloorChunk.mat)에 연결된 그림에서 시드와 위치로 구역별 시작점과 좌우 방향을 선택해 기존 변형과 섞는다. 외부 바이옴은 등록한 변형만 사용한다.
- 완료 알림이 Tracker에 아직 반영되지 않은 저장은 실제 완료 좌표를 합쳐 처리한다. [게임 저장](SaveLoad.md)
