# 청크, 광물/유체원과 바닥

## 청크 수명

1. `InitialChunkLoadBootstrapSystem`은 시작 대기 해제 뒤 원점 주변 설정 범위를 요청한다. `CameraChunkLoadController`는 입력과 카메라 반영 뒤 시야 및 주변 1청크의 미생성 좌표를 기본 한도 안에서 기존 큐에 추가한다.
2. `ChunkLoadCommandSystem`은 `GeneratedChunkTracker.Map`(완료)과 `Pending`(접수, 완료 인계 대기)으로 중복을 거른다. `GeneratedChunkReadyElement`를 생성 소비자에게 전달한다.
3. `ResourceGenerationCommandSystem` / `ResourceGenerationUtility`가 시드/후보 청크/품목 또는 유체 ID에서 결정론적으로 패치를 계산한다. 대상 청크 안의 셀만 사용한다. `HashSeed`는 기본 품목의 기존 번호, `HashFluidSeed`는 유체 ID 일련번호에서 1을 뺀 값을 사용한다. `TileId`는 광물의 품목 번호 또는 유체 ID다. 후보 청크 안에서 광물이 겹치면 설정 순서상 먼저 점유한 셀이 우선한다. [콘텐츠 인덱스](../Architecture/Startup.md#콘텐츠-식별)는 이 순서에 관여하지 않는다. 팩 광물과 팩 유체원은 영구 키에서 계산한 PackSeed로 후보를 정하며 기본 설정 뒤에 키 순으로 붙는다. 같은 후보 청크에서 충돌할 때 앞선 행이 우선한다. 좌표 변환은 `ChunkUtility`의 floor division을 따른다.
   - [외부 바이옴](../LocalMods.md#바이옴과-자원-분포)의 광물/유체원 규칙은 셀별로 적용한다. 초기화 시 규칙이 있는 자원만 바이옴 순서의 가중치 구간을 만든다. 생성 시 후보별로 동일한 첫 난수를 뽑고 최대 가중치 안에서 기존 반경과 셀별 RNG를 재현한다. 가중치가 0이거나 추첨값이 가중치를 넘으면 점유 전에 해당 셀을 제외한다. 규칙이 없는 월드에는 추가 난수나 바이옴 조회가 없다.
   - 바닥 메시와 자원 규칙은 `FloorBiomeSampler.SampleCornerRegion`으로 같은 네 꼭짓점의 영역을 읽는다. 네 꼭짓점 모두 같은 바이옴이면 그 셀의 규칙도 같다. 혼합 셀에서는 기존 전이 추첨 결과가 꼭짓점 중 하나와 일치하면 그대로 쓴다. 일치하지 않으면 셀 해시로 네 꼭짓점 중 하나를 고른다. 저장한 자원은 복원할 때 다시 추첨하지 않는다.
4. EndCommand가 실제 자원과 `GeneratedChunkCompletedElement`를 함께 공개한다. 빈 청크도 완료한다. Synchronization은 자원 구성이나 위치가 바뀌면 인덱스를 재구축한다. 다음 Command가 완료 알림을 받아 Tracker에 기록한다.

초기 청크의 한 변은 1~3청크다. 설정값 0은 기본값 3으로 해석하고 음수/상한 초과는 거부한다. `ChunkUtility`는 전체 셀 범위가 int로 표현되는 청크만 허용한다. 자원 패치 중심/좌표/거리 제곱은 long으로 계산한다.

## 호수와 물가

- [수원 프리팹](../../Assets/Resources/Prefabs/Resource/WaterSpring.prefab)은 베이킹할 때 [표시용 이웃 마스크](../../Assets/Scripts/Components/Resources/ResourceComponents.cs)와 꼭짓점 변위까지 포함한 렌더링 범위를 준비한다. `SelectResourceTileJob`은 `WaterShoreNeighbors`가 있는 렌더러에 같은 유체의 8방향 이웃을 기록한다. 4×4와 연결형 47칸 모두 이 마스크를 사용하며 타일 번호는 각 형식의 규칙으로 선택한다.
- [물가 셰이더](../../Assets/Settings/WaterShore.shader)는 공유 꼭짓점을 같은 방향으로 옮기고 셀 안에서 물결을 표현한다. [아틀라스 생성 시 물가 채색](../../Tools/TableBuilder/README.md#자원-아틀라스)은 원본의 `WaterShore` 라벨로 따로 선택한다. 취수와 건물 점유의 기준은 계속 `FluidSourceElement`다.

## 원본과 표시

- 자원 행은 품목 ID 또는 액체 유체 ID를 사용한다. 참조와 반경 0~5칸은 테이블과 `WorldGenerationConfigLoader`가 검사한다. 가중치나 채움 확률 0은 신규 생성 필수 프리팹 요구에서 제외되지만, 저장에 남은 자원의 복원에는 프리팹 등록이 필요하다.
- 광물과 유체원은 자원 프리팹과 `ResourceNode`로 생성한다. 재고 있는 광물만 채굴 자격에 기여한다. 유체원 위치/종류의 공개 계약은 `FluidSourceElement`, 같은 Command에서 일반 건설 충돌을 막는 입력은 `FluidSourcePendingElement`다. 취수기는 공개 유체 ID와 설정을 대조한다.
- `ResourceTilePresentationSystem`은 `ResourceSpatialIndexFence`를 따라 같은 `TileId`의 이웃을 읽고 `ResourceTileSelector`로 아틀라스 칸을 고른다. 월드 최초 준비 시 렌더러와 연결 목록을 쓰던 작업이 완료된 뒤 프리팹을 조회한다. 준비가 실패하면 부분 등록한 머티리얼과 선택 표를 해제하고 다음 갱신에서 다시 준비한다. 이전 타일 선택이 있고 관련 Writer가 완료된 상태에서 자원의 구성, 위치, 종류, 렌더러 연결과 시드 변경이 감지되지 않으면 기존 선택을 유지한다. 자원 타일 머티리얼 선택은 이 시스템이 소유하며 저장에 넣지 않는다. [아틀라스 원본과 생성](../../Tools/TableBuilder/README.md#자원-아틀라스)
- `FloorBiomeSampler`가 시드와 좌표로 바이옴을 정한다. `FloorChunkRenderController`는 완료 청크 중 시야+여유 범위에 메시를 만들고 범위 밖 표시 객체를 회수한다. 셀 네 꼭짓점의 영역을 섞는 셰이더를 사용한다. 표시 회수 뒤에도 시뮬레이션 청크와 완료 이력이 남는다.
- 완료 알림이 Tracker에 아직 반영되지 않은 저장은 실제 완료 좌표를 합쳐 처리한다. [게임 저장](SaveLoad.md)
