# 월드 생성·청크 수명주기·자원 컴포넌트

[전체 색인](README.md)

최초 조사 2026-10-03, 2026-10-06 도메인 분리의 자원 생성·채굴·삭제 경계를 현재 소스와 대조했다. 테스트 코드는 별도로 표시하며 이번 문서 감사에서 컴파일·테스트·Play Mode는 실행하지 않았다. 공간 인덱스와 Fence는 전체 색인의 공간 인덱스 문서에서 다룬다.

현재 연결은 `월드 설정 게시 → 초기 청크 요청 → Pending/Ready → EndCommand 자원 생성/완료 알림 → 다음 Command 완료 확정`이다. 생성된 자원은 `Synchronization 인덱스 등록 → 다음 Preparation의 채굴 대상/자격 준비 → BuildingDecision의 실행 판단 → BuildingExecution의 매장량 변경 → EndBuilding의 고갈 엔티티 삭제`를 거친다. 바닥 설정은 제품 바닥 렌더러와 진단용 미리보기가 읽는다.

## ResourceGenerationSettings

- **목적·필드:** `WorldSeed`는 자원 배치와 바닥 선택의 공통 시드, `InitialChunkSize`는 최초 요청할 청크 사각형 한 변의 길이다. 지원 크기는 1~3이고 기존 0→3 입력 해석을 유지한다. 기본값/최댓값은 GameConstants를 사용한다. 생성자의 기존 0 이하→기본값 처리는 유지하지만 JSON/공개 게시의 원시 음수와 사전 등록된 음수·상한 초과 값은 공통 검사에서 거절한다.
- **부착·생성:** `WorldGenerationConfigLoadSystem`이 Resources의 월드 JSON을 검증해 같은 엔티티에 자원과 바닥 설정·버퍼를 게시한다. 공개 게시도 엔티티 생성 전에 공통 수치 검사를 실행한다. 기존 설정은 자원/바닥 형태와 수치에 이어 전이/바이옴 변형 구간을 검사하며 실패하면 보충/중복 게시 없이 원본을 보존하고 Fatal로 거부한다. 자원 전용 등록은 제품의 전체 준비로 인정하지 않는다.
- **Reader·처리:** `InitialChunkLoadBootstrapSystem`은 크기를 읽어 초기 요청을 넣는다. `ResourceGenerationCommandSystem`은 Command에서 시드와 같은 엔티티의 자원 설정을 읽는다. `PrefabDatabaseInitializationSystem`은 자원 설정 엔티티의 유일성과 필수 프리팹을 검증한다. `FloorChunkRenderController`와 `V2FloorBiomePreview`는 시드를 바닥 계산에 전달한다.
- **유체원 설정:** 자원 버퍼의 `fluidId` 행도 광맥과 같은 패치 계산과 프리팹 생성을 사용한다. 광맥과 건물 점유를 제외한 뒤 자원 노드와 취수용 `FluidSourceElement`를 EndCommand에 함께 공개한다. `FluidSourcePendingElement`는 같은 Command에서 일반 건설 충돌을 막는 임시 셀이다. [공개·저장 계약](../../Specifications/FluidLogistics.md#취수-위치와-공급)
- **생명주기:** 자동 로더는 성공·실패와 기존 Fatal 뒤 비활성화한다. 파일/파싱/검증 실패는 로그·해당 설정 미게시·즉시 SimulationFatalError이며 자동 재시도하지 않는다. 게시 실패는 이번 호출의 미완성 엔티티만 회수한다. 설정은 World 종료 때 정리한다.
- **결합 계약:** 자동 로더는 자원과 바닥을 함께 검증하지만 공개 `PublishConfig(EntityManager, in WorldGenerationConfigData)`는 `config.Floor == null`인 자원 전용 게시도 허용한다. 파싱/Resources 조회는 WorldSeed/InitialChunkSize/Resources/Floor를 담은 결과 값을 반환하고 실패 시 전체 결과를 default로 둔다. 공개 함수 자체는 기존 싱글톤을 거부하지 않는다. 따라서 자동 초기화의 1회 게시와 공개 함수의 호출 가능 범위를 구분한다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/WorldGenerationConfigComponents.cs), [자동 로더](../../../Assets/Scripts/Systems/Initialization/WorldGenerationConfigLoadSystem.cs), [검증·게시](../../../Assets/Scripts/Config/WorldGenerationConfigLoader.cs), [초기 요청](../../../Assets/Scripts/Systems/Initialization/InitialChunkLoadBootstrapSystem.cs).

## ResourceGenerationConfigElement

- **목적·필드:** 품목 `ResourceType` 또는 액체 `FluidId`, 패치 확률 `Weight`, 반경 범위, 셀 채움 확률과 아틀라스 경로를 담는다. 품목 행에는 셀별 매장량 범위가 있으며 현재 매장량은 `ResourceNode.Amount`가 소유한다.
- **부착·생성:** `WorldGenerationConfigLoader.PublishConfig`가 `ResourceGenerationSettings` 엔티티에 버퍼를 추가하고 검증된 목록 순서로 채운다. 반경은 0≤min≤max≤GameConstants.MaxResourcePatchRadius(현재 5), 품목 행의 매장량은 1≤min≤max<int.MaxValue이고, 유체원은 매장량 없이 등록된 액체 ID를 사용한다. TableBuilder와 Unity의 JSON·공개 게시·사전 등록은 같은 반경 상한을 적용한다. JSON의 반경/매장량 정수 토큰은 int 표현 범위도 검사하며 자동 경로의 종류/중복/바닥 검증은 유지한다.
- **Reader·처리:** Initialization의 `PrefabDatabaseInitializationSystem`이 활성 광물과 유체원 행에 필요한 자원 프리팹을 검사한다. 활성 자원이 없으면 등록된 자원 프리팹 DB의 빈 버퍼를 허용한다. Command의 `ResourceGenerationCommandSystem`은 `ResourceGenerationUtility.TryResolvePrefabs`로 활성 자원 프리팹을 먼저 전부 해결하고 `GenerateChunkResources`에 버퍼를 전달한다.
- **생성 계산:** `IsValidConfig`를 통과한 활성 항목을 대상으로 시드·후보 청크·품목 또는 유체 ID에서 난수를 만든다. 지원 반경/매장량을 벗어난 직접 생성 입력은 기록 전에 예외로 거절한다. 이웃 청크의 광맥도 같은 RNG 순서로 계산하며 중심·셀·거리 제곱은 long을 사용한다. 표현 가능한 목표 청크 내부인지 검사한 뒤에만 int 셀로 변환한다. 품목 후보는 후보 청크와 행의 순회 순서로 `occupied`에 등록한다. 유체원은 전체 품목 후보를 처리한 뒤 후보 순회 순서로 빈 셀을 차지한다. 이는 지도 표시 정밀도나 큰 맵 성능의 보장이 아니다.
- **생명주기·경계:** 설정 자체는 소비하거나 Clear하지 않는다. 생성기는 설정/프리팹이 준비되지 않으면 Ready를 유지한다. 자원 인스턴스의 생성은 EndCommand ECB로 확정한다. 설정 버퍼는 ECS가 소유하며 게시 후 변경·삭제하는 제품 코드 경로는 없다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/ResourceGenerationConfigComponents.cs), [설정 검증·게시](../../../Assets/Scripts/Config/WorldGenerationConfigLoader.cs), [Command 소비자](../../../Assets/Scripts/Systems/Command/ResourceGenerationCommandSystem.cs), [광맥 계산](../../../Assets/Scripts/Chunks/ResourceGenerationUtility.cs), [프리팹 검증](../../../Assets/Scripts/Systems/Initialization/PrefabDatabaseInitializationSystem.cs).

## FloorGenerationSettings

- **목적·필드:** 바이옴 영역 크기, 셀 단위 전이 폭과 선택 편향, 경계 노이즈의 스케일·진폭, 전이용 변형 수, 선택적 경계 바이옴 쌍의 꼭짓점 타일 구간을 가진 `IComponentData`다. `ResourceGenerationSettings.WorldSeed`를 공유한다.
- **부착·생성:** 자동 월드 설정 로드의 바닥 검증 성공 후 같은 엔티티에 `FloorBiomeElement`·`FloorVariantElement`와 게시한다. 양수 int 영역, 0~영역의 전이 폭, 양수 유한 노이즈 스케일/편향 지수, 0 이상 유한 진폭을 유지한다. JSON·공개 게시·사전 등록이 int 월드 셀 전체에서 노이즈/영역 좌표 변환과 이웃 좌표 연산이 안전한지도 검사한다. 진폭 0이면 사용하지 않는 노이즈 좌표 검사는 생략한다. 필요한 바이옴/변형/Sprite가 없으면 자동 게시 전체가 실패한다.
- **Reader / 처리:** `FloorChunkMeshBuilder`는 청크마다 17×17개의 공통 월드 꼭짓점에서 바이옴을 샘플링한다. 제품 셰이더는 셀의 네 꼭짓점에서 계산한 가중치로 해당 바이옴의 무늬를 섞는다. `V2FloorBiomePreview`는 `FloorBiomeSampler.SelectFloor`의 셀 단위 전이를 사용한다. 두 경로에서 영역 좌표에 같은 경계 노이즈를 적용한다.
- **생명주기:** 게시 후 변경·소비·전용 제거 경로는 없다. 미리보기는 미리보기 객체가 이미 있으면 다시 만들지 않으므로 설정 변경을 매 프레임 다시 표시하는 구조가 아니다. 설정 자체는 World 수명 동안 보관되고 ECS가 정리한다.
- **결합 계약·현재 범위:** `TransitionVariantCount`는 `FloorVariantElement` 맨 앞 구간의 길이다. 사전 등록에서는 전이 폭이 양수이면 개수도 양수여야 하며 전이 폭 0/개수 0을 허용한다. 꼭짓점 타일이 설정된 경우 전이/바이옴 변형의 구간 끝은 `CornerTiles.VariantStart` 이하여야 한다. [청크 바닥 렌더링](../../Specifications/FloorChunkRendering.md)에서 표시 자원의 수명을 설명한다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/FloorGenerationConfigComponents.cs), [검증·게시](../../../Assets/Scripts/Config/WorldGenerationConfigLoader.cs), [순수 계산](../../../Assets/Scripts/Chunks/FloorBiomeSampler.cs), [제품 표시](../../../Assets/Scripts/Chunks/FloorChunkRenderController.cs), [진단 표시](../../../Assets/Scripts/Debug/V2FloorBiomePreview.cs).

## FloorBiomeElement

- **목적·필드:** 바이옴 ID(`int`, 구분 150), 선택 가중치, `FloorVariantElement` 안의 시작 위치·개수를 가진 `IBufferElementData`다. ID는 설정 식별용이며 현재 샘플러는 버퍼 인덱스로 바이옴을 선택한다.
- **부착·생성:** `WorldGenerationConfigLoader`가 ID의 구분/중복, 양수 유한 가중치와 바이옴별 변형을 검증한다. `PublishConfig`가 월드 설정 엔티티에 버퍼를 붙이고 JSON 순서로 기록한다.
- **Reader·처리:** 샘플러는 시드/영역 좌표와 누적 `SelectionWeight`로 바이옴을 선택한다. 제품 바닥은 그 영역의 바이옴으로 꼭짓점 조합을 만들고, 셀 단위 전이는 경계 확률로 이웃 영역을 선택할 수 있다.
- **결합 계약:** `VariantStart`/`VariantCount`는 같은 엔티티의 변형 버퍼에서 연속 구간을 가리킨다. 사전 등록 검증은 시작 0 이상/개수 양수와 `long`으로 계산한 구간 끝이 가중 변형의 범위 안인지 확인한다. 가중 변형의 상한은 꼭짓점 경계 구간이 있으면 그 시작 위치이고, 그 외에는 전체 버퍼 길이다.
- **생명주기·현재 범위:** 초기화가 게시한 버퍼는 바닥 선택의 읽기 전용 입력이며 World 종료 때 ECS가 정리한다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/FloorGenerationConfigComponents.cs), [버퍼 구성](../../../Assets/Scripts/Config/WorldGenerationConfigLoader.cs), [선택·구간 조회](../../../Assets/Scripts/Chunks/FloorBiomeSampler.cs), [미리보기](../../../Assets/Scripts/Debug/V2FloorBiomePreview.cs).

## FloorVariantElement

- **목적·필드:** Sprite의 Resources 경로(`FixedString128Bytes`)와 선택 가중치를 가진 `IBufferElementData`다. Sprite 객체 자체나 엔티티 참조를 보관하지 않는다.
- **부착·생성:** 월드 설정 검증에서 경로의 공백·UTF-8 길이와 `Resources.Load<Sprite>` 성공을 확인한다. 가중 변형의 가중치는 양수 유한이어야 한다. `PublishConfig`가 전이용 변형, 바이옴별 변형, 꼭짓점 경계 타일 순서로 게시한다.
- **Reader·처리:** `FloorBiomeSampler.SelectFloor`는 선택 구간의 가중치로 구간 내 로컬 `VariantIndex`를 결정한다. `GetVariant`는 이 선택 결과와 바이옴/변형 버퍼로 항목을 조회한다. 전이 변형은 버퍼 시작, 일반 변형은 선택된 바이옴의 시작 오프셋을 기준으로 읽는다.
- **현재 사용 범위:** `FloorBiomeTextures`는 제품 바닥의 바이옴별 Sprite로 공유 텍스처 배열을 만들고 누적 가중치를 셰이더에 전달한다. 미리보기는 셀 단위 선택 인덱스와 전이 여부로 진단 색상/밝기를 정한다.
- **생명주기·결합:** 항목은 요청처럼 소비하지 않는다. 런타임 Writer·삭제 경로는 없고 ECS가 버퍼를 정리한다. `TransitionVariantCount`와 바이옴의 시작/개수는 이 버퍼의 배치를 함께 설명하는 필드다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/FloorGenerationConfigComponents.cs), [Sprite 확인·배열 구성](../../../Assets/Scripts/Config/WorldGenerationConfigLoader.cs), [선택·조회](../../../Assets/Scripts/Chunks/FloorBiomeSampler.cs), [미리보기 사용 범위](../../../Assets/Scripts/Debug/V2FloorBiomePreview.cs).

## 자원 표시 아틀라스

Unity Editor는 `Assets/Resources/Sprites/Resource/Tiles/`의 직속 하위 폴더에서 자원별 원본을 읽고 `Atlases/<폴더명>.png`에 기록한다. 스크립트 로드 뒤 전체 원본 폴더를 확인하며, 원본의 임포트/이동/삭제 뒤 영향을 받은 폴더를 갱신한다. [아틀라스 생성 코드](../../../Assets/Editor/ResourceTileAtlasPostprocessor.cs) / [생성 위치](../../../Assets/Resources/Sprites/Resource/Atlases)

| 행 (위에서부터) | 열 (왼쪽부터) |
| --- | --- |
| 중앙 | `center-1`, `center-2`, `center-3`, `center-4` |
| 직선 경계 | `N`, `E`, `S`, `W` |
| 안쪽 모서리 | `NE`, `SE`, `SW`, `NW` |
| 바깥쪽 모서리 | `NE`, `SE`, `SW`, `NW` |

`N`은 월드 `+Y`이며 방향명은 광맥에서 열린 면이나 모서리를 가리킨다. 각 칸은 160×160 RGBA 원본과 가장자리 픽셀을 늘린 사방 4px 여백으로 구성된다. 위에서부터 0 기반인 `(row, column)`에 대해 PNG에서 원본은 `(168 × column + 4, 168 × row + 4)`에서 시작한다. Unity 텍스처의 왼쪽 아래 기준으로는 `y = 168 × (3 - row) + 4`다. 아틀라스 한 장의 크기는 672×672다.

자원 폴더에 160×160 `Surface.png`이 있으면 연속 표면 형식을 사용한다. 이때 기존 Center/Edge/Corner 원본의 변경은 아틀라스에 반영되지 않는다. 생성기는 `Surface.png`의 양 끝 색을 이어 붙이고 변과 대각선의 연결에 맞춰 알파를 새로 계산한다. 47개 연결 형태는 120×120 타일과 사방 4px 여백으로 1024×1024 아틀라스에 저장하며, 사방과 대각선이 모두 연결된 칸을 첫 슬롯에 둔다. 수원은 이 형식으로 만든다. [수원 표면 원본](../../../Assets/Resources/Sprites/Resource/Tiles/WaterSpring/Surface.png)

생성기는 필요한 원본을 모두 읽은 후 결과를 교체한다. 파일이 누락되거나 타일 크기가 다르면 오류를 표시하고 마지막 정상 아틀라스를 보존한다. 원본 폴더를 제거하거나 이름을 바꿔도 참조 중일 수 있는 이전 아틀라스는 보존하며, 이름을 바꾼 폴더는 새 이름으로 생성한다. 생성한 PNG 바이트가 기존 파일과 같으면 교체를 생략한다. PNG를 교체해도 기존 `.meta`의 GUID를 유지한다.

에디터의 테이블 텍스처 적용은 광물과 유체원 프리팹에 아틀라스와 첫 슬롯 UV를 저장한다. `ResourceTilePresentationSystem`은 Synchronization이 게시한 `ResourceSpatialIndex`와 `ResourceNode`에서 같은 `TileId`의 이웃을 찾는다. 같은 Job이 아틀라스 크기에 맞춰 슬롯을 고르고 자원 엔티티의 머티리얼을 변경한다. Job은 인덱스 Fence에 Reader로 등록한다. 화면 밖 메시 컬링은 Unity 렌더러가 처리하며, World 종료 시 등록한 머티리얼 변형을 해제한다. [자원 표시](../../../Assets/Scripts/Systems/Presentation/ResourceTilePresentationSystem.cs)

16칸 아틀라스에서 중앙 변형은 시드와 위치로 고정된다. 맞은편이 열린 칸은 변 하나, 세 면이 열린 칸은 바깥 모서리 하나, 여러 안쪽 모서리가 열린 칸은 아틀라스 순서의 첫 모서리를 사용한다. 연속 표면은 연결된 변을 모두 반영하고, 양쪽 변이 연결된 모서리에서 대각선의 연결을 확인한다. 청크 추가나 광물 고갈 뒤 공개 데이터에서 다시 계산하며 외형 선택은 저장하지 않는다. [자원 타일 선택](../../../Assets/Scripts/Chunks/ResourceTileSelector.cs)

## 바닥 선택과 진단 표시 계약

- 자원과 바닥은 외부 [WorldGenerationConfig.xml](../../../Tools/TableBuilder/Tables/WorldGenerationConfig.xml)에서 생성한 `WorldGenerationConfig.json`의 `worldSeed`를 공유한다. 제품 경계는 네 꼭짓점의 바이옴과 월드 좌표로 계산한다. 고정 입력의 결과는 청크/카메라 로드 순서에 의존하지 않는다. [청크 바닥 렌더링](../../Specifications/FloorChunkRendering.md)
- 현재 설정의 바이옴 영역은 3청크다. 셀 단위 미리보기는 2청크 전이 폭과 0.5의 가까운 바이옴 선택 편향 지수를 적용한다. 제품 바닥 셰이더는 인접 월드 영역의 바닥 무늬를 섞고, 셀 안의 바이옴 경계에 좁은 혼합 띠를 그린다.
- 제품 렌더러의 Sprite 경로와 변형 가중치는 바이옴별 `floorVariants`를 읽는다. `transitionFloorVariants`의 셀 단위 전이는 진단 미리보기에서 쓰고, `cornerTiles`는 기존 설정을 읽을 수 있도록 로더에서 계속 검증한다.
- `FloorChunkRenderController`는 생성 완료 청크 중 카메라 시야와 여유 범위에 있는 바닥만 구성한다. 범위를 벗어난 객체/메시는 표시 소유자가 정리한다. `V2FloorBiomePreview`는 기본 비활성 상태로 보존하고 끌 때 임시 표시를 해제한다. [표시 수명 계약](../../Specifications/FloorChunkRendering.md)

## ChunkLoadRequestQueue

- **목적·종류:** 청크 좌표 요청 버퍼의 엔티티를 찾는 필드 없는 `IComponentData` 태그다. 청크 하나마다 붙는 태그가 아니며 요청 큐 싱글톤에 부착된다.
- **생성·초기화:** Initialization의 `InitialChunkLoadBootstrapSystem`은 공통 시드/초기 크기 수치 검사를 먼저 실행한다. 무효이면 기존 초기화 Fatal 경로로 차단하고 큐를 만들지 않는다. 유효하면 없을 때 큐 엔티티와 `ChunkLoadRequestElement` 버퍼를 함께 만들며 기존 큐가 있으면 재사용한다.
- **Reader·처리:** 같은 부트스트랩이 초기 N×N 좌표를 추가하고 비활성화한다. `CameraChunkLoadController`는 입력 반영 뒤 현재 시야+기본1청크 여유의 신규 좌표를 거리순으로 프레임당 `GameConstants.MaxCameraChunkRequestsPerFrame`개(현재4)까지 추가한다. Command의 `ChunkLoadCommandSystem`은 태그로 큐를 찾고 좌표 버퍼를 처리한다.
- **생명주기:** 버퍼 내용은 매 Command 소비하지만 태그와 큐 엔티티는 유지된다. 요청마다 생성·삭제하지 않는다. 전용 큐 파괴·청크 언로드 경로는 없고 World 종료 때 ECS가 정리한다.
- **결합 계약:** 기존 큐 엔티티에는 요청 버퍼가 있어야 한다. `GeneratedChunkTracker` 엔티티와 큐 엔티티는 역할과 생성 경로가 별개다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/ChunkRequests.cs), [초기 Producer](../../../Assets/Scripts/Systems/Initialization/InitialChunkLoadBootstrapSystem.cs), [카메라 Producer](../../../Assets/Scripts/Camera/CameraChunkLoadController.cs), [Consumer](../../../Assets/Scripts/Systems/Command/ChunkLoadCommandSystem.cs). 시야/요청 수명은 [카메라 청크 계약](../../Specifications/CameraChunkLoading.md)을 따른다.

## ChunkLoadRequestElement

- **목적·필드:** 청크 좌표 `ChunkCoord` 하나를 전달하는 `IBufferElementData`다. 개별 요청 엔티티가 아니라 `ChunkLoadRequestQueue`의 버퍼 항목이다.
- **생성·초기화:** `InitialChunkLoadBootstrapSystem`이 `InitialChunkSize`를 읽고 `(-size/2, -size/2)`에서 시작하는 N×N 좌표를 한 번 추가한다. 카메라는 기존 큐가 준비된 뒤 현재 시야의 좌표를 추가한다. 좌표는 셀 좌표가 아닌 청크 좌표다.
- **Reader·Writer:** Command의 `ChunkLoadCommandSystem`이 버퍼를 순회한다. 이미 Tracker의 `Map`에 있으면 무시하고 `Pending.Add`가 실패하는 중복도 무시한다. 새 좌표만 Pending과 Ready에 등록한다.
- **소비·재사용:** 요청 버퍼는 순회 후 즉시 `Clear`한다. 생성 준비가 아직 안 된 요청의 재시도 상태는 이 버퍼가 아니라 `GeneratedChunkReadyElement`와 `Pending`으로 인계한다. 버퍼/큐 엔티티 자체는 재사용한다.
- **반영 시점:** 접수와 중복 제거는 Command 메인 스레드에서 직접 이루어진다. 자원 엔티티 생성 완료와 같지 않으며 실제 생성은 후속 ResourceGeneration의 EndCommand ECB에서 확정한다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/ChunkRequests.cs), [초기 좌표 구성](../../../Assets/Scripts/Systems/Initialization/InitialChunkLoadBootstrapSystem.cs), [접수·Clear](../../../Assets/Scripts/Systems/Command/ChunkLoadCommandSystem.cs).

## GeneratedChunkTracker

- **목적·필드:** 생성 반영이 확인된 청크 집합 `Map`과 접수/반영 대기 집합 `Pending`을 가진 `IComponentData`다. 둘 다 `NativeParallelHashSet<int2>`이며 공간 점유 인덱스가 아니다.
- **부착·생성:** `ChunkLoadCommandSystem.OnCreate`가 싱글톤이 없으면 별도 엔티티에 Persistent 할당 집합 2개(초기 용량 256)와 Ready/Completed 버퍼를 만든다. 엔티티가 사전에 있으면 생성·보완하지 않는다.
- **단독 Writer·흐름:** `ChunkLoadCommandSystem`이 Command에서 이전 EndCommand의 Completed를 `Map.Add`·`Pending.Remove`로 확정한다. 이어 신규 요청을 Pending에 추가하고 Ready를 만든다. `ResourceGenerationCommandSystem`은 Tracker 엔티티를 찾아 연결된 버퍼를 사용하며 집합을 직접 변경하지 않는다.
- **카메라 Reader:** `CameraChunkLoadController`는 같은 메인 스레드 LateUpdate에서 Map/Pending과 아직 소비되지 않은 큐를 읽어 제외한다. Native 집합을 Job에 전달하거나 갱신/재할당/해제하지 않는다. 방문/정렬 scratch는 현재 시야의 탐색 전용이며 호출 종료에 비우고 생성 이력을 보관하지 않는다.
- **결합 계약:** Ready가 소비되어도 Pending은 남는다. 같은 EndCommand에서 자원 스폰 뒤에 기록한 Completed가 다음 Command에 도착해야 완료 처리하므로, ECB 기록만 한 청크를 이미 생성된 청크로 취급하지 않는다. 자원이 0개인 정상 생성도 같은 완료 절차를 따른다.
- **생명주기·해제:** 완료 좌표는 유지하며 재요청을 드롭한다. 청크 언로드/재생성용 삭제 경로는 없다. `ChunkLoadCommandSystem.OnDestroy`가 싱글톤에서 두 집합을 찾아 각각 `IsCreated`를 확인하고 Dispose한다. 일반 컴포넌트 데이터와 달리 내부 NativeContainer는 이 명시적 해제 경로를 가진다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/ChunkLifecycleComponents.cs), [소유·생성·Dispose](../../../Assets/Scripts/Systems/Command/ChunkLoadCommandSystem.cs), [완료 기록](../../../Assets/Scripts/Systems/Command/ResourceGenerationCommandSystem.cs).

## GeneratedChunkReadyElement

- **목적·필드:** `ChunkCoord`를 가진 `IBufferElementData`로, 접수됐지만 자원 생성 명령을 아직 기록하지 않은 청크를 전달한다. Tracker와 같은 엔티티에 부착된다.
- **생성·Writer:** 버퍼는 `ChunkLoadCommandSystem.OnCreate`가 만들고, Command의 신규 요청 접수 시 `Pending.Add`에 성공한 좌표만 추가한다.
- **Reader·처리:** `UpdateAfter(ChunkLoadCommandSystem)`인 `ResourceGenerationCommandSystem`이 같은 Command에서 읽는다. 자원 DB/매핑 버퍼, 설정 버퍼, EndCommand ECB, 활성 자원 프리팹과 Transform이 모두 준비되어야 생성 기록을 시작한다.
- **대기·소비:** 준비 조건이 충족되지 않으면 버퍼를 유지한다. 처리할 모든 청크의 스폰 및 Completed 기록을 마친 뒤 Ready를 즉시 `Clear`한다. 재시도용으로 남은 Ready와 이미 기록한 Pending을 구분한다.
- **반영·수명:** Clear는 메인 스레드의 직접 버퍼 변경이며 자원·Completed 실체화는 EndCommand다. 생성 성공 후 Ready 항목은 사라져도 버퍼와 Tracker 엔티티는 유지된다. ECS 버퍼 자체의 별도 Dispose는 없다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/ChunkLifecycleComponents.cs), [생성·접수](../../../Assets/Scripts/Systems/Command/ChunkLoadCommandSystem.cs), [대기 조건·소비](../../../Assets/Scripts/Systems/Command/ResourceGenerationCommandSystem.cs).

## GeneratedChunkCompletedElement

- **목적·필드:** `ChunkCoord`를 가진 `IBufferElementData`로, 해당 청크의 자원 생성 ECB가 재생된 사실을 다음 Command에 전달한다. Tracker 엔티티의 버퍼다.
- **생성·Writer:** 버퍼는 `ChunkLoadCommandSystem.OnCreate`가 만든다. 항목은 `ResourceGenerationCommandSystem`이 청크별 자원 스폰 명령 뒤에 같은 ECB의 `AppendToBuffer`로 기록한다.
- **반영 시점:** EndCommand 재생 때 항목이 실제 버퍼에 나타난다. 광맥 계산 결과 자원이 없더라도 완료 알림을 기록한다. 호출 직후 Ready Clear와 Completed의 실제 추가는 서로 다른 시점이다.
- **Reader·소비:** 다음 Command의 `ChunkLoadCommandSystem`이 항목별로 완료 Map에 추가하고 Pending에서 제거한다. 모든 완료 알림을 처리하면 즉시 버퍼를 `Clear`한다.
- **수명·결합 계약:** 완료 사실의 장기 보관은 Tracker.Map이 맡고, Completed는 단계 간 전달에만 쓰인다. 버퍼 자체는 재사용하며 항목별 엔티티 삭제나 NativeContainer Dispose는 필요 없다.
- **소스:** [정의](../../../Assets/Scripts/Components/World/ChunkLifecycleComponents.cs), [ECB 기록](../../../Assets/Scripts/Systems/Command/ResourceGenerationCommandSystem.cs), [다음 Command 확정](../../../Assets/Scripts/Systems/Command/ChunkLoadCommandSystem.cs).

## ResourceNode

- **목적과 필드:** 바닥 자원 엔티티에 `GridPosition`, `LocalTransform`과 함께 부착된다. 광물은 품목 `ResourceType`과 잔량 `Amount`를 갖고 유체원은 `FluidId`와 잔량 0을 갖는다. `TileId`는 프리팹 조회와 타일 선택에 쓰는 공통 키다.
- **생성·초기화:** `ResourceGenerationUtility`가 광물/유체원 프리팹을 공통 방식으로 Instantiate하고 셀 좌표, Transform, 노드 값을 EndCommand ECB에 기록한다. 저장 복원도 같은 노드 생성 코드를 사용한다. 취수기 배치와 생산은 함께 공개한 `FluidSourceElement`를 읽는다.
- **Reader/단계:** Synchronization의 `ResourceSpatialSyncSystem`이 `ResourceNode + GridPosition`을 인덱스에 등록한다. 다음 Preparation의 `MinerWorkPreparationSystem`이 회전된 채굴기 영역을 순회해 `Amount > 0`인 첫 자원을 대상으로 고른다. BuildingDecision의 `MinerDecisionSystem`은 이 준비 결과와 전력 공급을 읽어 실행을 판단하며 자원 탐색을 반복하지 않는다. 개발용 `WorldInvariantValidationSystem`은 Synchronization 마지막에 자원과 공간 인덱스의 대응을 검증한다.
- **Writer 및 처리:** Execution의 `MinerExecutionSystem`은 단일 워커 Job에서 대상 존재, 양수 잔량과 생산 대기 상태를 재검사한다. 채굴 완료 시 슬롯 0의 수량 1을 `ProductResult`에 기록하고 유한 모드이면 `Amount`를 1 감소시킨다. StateApply의 `ProductResultApplyJob`이 생산품 슬롯에 수량을 합산하고 EndBuilding 뒤 드론이 이를 읽을 수 있다. 월드 실물은 별도 생성/출고 경계에서 만든다.
- **종료·ECB:** 유한 모드에서 0 이하가 되면 같은 Job이 EndBuilding ECB에 `DestroyEntity`를 기록한다. 잔량 변경은 BuildingExecution에 먼저 반영되고 엔티티 삭제는 건물 그룹 종료의 EndBuilding, 인덱스 제거는 최종 EndSimulation 뒤 Synchronization이다. 무한 모드도 최초 대상의 `Amount > 0` 조건을 우회하지 않는다.
- **소스:** [정의](../../../Assets/Scripts/Components/Resources/ResourceComponents.cs), [생성](../../../Assets/Scripts/Chunks/ResourceGenerationUtility.cs), [대상 선택](../../../Assets/Scripts/Systems/Buildings/Preparation/MinerWorkPreparationSystem.cs), [차감·삭제](../../../Assets/Scripts/Systems/Buildings/Execution/MinerExecutionSystem.cs), [동기화](../../../Assets/Scripts/Systems/Synchronization/ResourceSpatialSyncSystem.cs), [개발용 검증](../../../Assets/Scripts/Validation/WorldInvariantValidationSystem.cs).

## ResourceConfig

- **목적·필드:** `IsResourceInfinite`를 가진 `IComponentData`로, 채굴 완료 때 매장량을 차감할지를 정하는 선택적 전역 설정이다.
- **부착·생성 여부:** 현재 `Assets/Scripts`에는 이를 생성하는 Init/Baker/설정 로더가 없다. `MinerExecutionSystem`은 싱글톤이 있으면 읽고 없으면 유한 모드(`false`)로 실행한다. 월드 자원 생성 JSON이 이 값을 게시하지 않는다.
- **확인된 테스트 경로:** `Phase4MinerPipelineTests.Test05_InfiniteResourceMode_DoesNotDecrementAmount`가 별도 설정 엔티티를 직접 생성하여 `true`를 부착한다. 이는 테스트 구성 경로를 확인한 것이며 이번 작업에서 해당 테스트를 실행한 결과는 아니다.
- **Reader·처리:** Execution의 `MinerExecutionSystem.OnUpdate`가 bool을 읽어 `MinerExecutionJob`에 전달한다. `true`이면 채굴 생산은 진행하되 잔량 차감·고갈 삭제를 생략한다. Decision과 Execution의 양수 잔량 조건은 그대로 남는다.
- **생명주기·현재 범위:** 제품 코드의 Writer·변경 API·제거 경로는 없다. 생성된 경우 일반 ECS 설정 엔티티로 남으며 World 종료 시 정리된다. 자체 NativeContainer나 Dispose 책임은 없다.
- **소스:** [정의](../../../Assets/Scripts/Components/Resources/ResourceConfigComponents.cs), [실제 Reader와 기본값](../../../Assets/Scripts/Systems/Buildings/Execution/MinerExecutionSystem.cs), [테스트 생성 경로](../../../Assets/Editor/Tests/Phase4MinerPipelineTests.cs).
