# TableBuilder 사용법

원본은 이 폴더의 [Tables](Tables) XML과 XSD다. Unity는 생성한 [설정 JSON](../../Assets/Resources/Config)을 초기화에서 읽는다. XML과 대응 산출물을 함께 관리한다.

건물 기능 조합은 [BuildingFeatureRules.cs](../../Assets/Scripts/Config/BuildingFeatureRules.cs)를 프로젝트에 링크해 Unity 로더와 같은 기준으로 검사한다. TableBuilder는 XML 구조를 검사하고, 슬롯 수와 참조는 TableBuilder와 Unity 로더가 각각 검사한다.

## 전체 생성과 확인

저장소 루트에서 .NET 8 SDK가 있는 Windows 환경으로 실행한다.

```powershell
./Tools/TableBuilder/build-tables.bat
./Tools/TableBuilder/build-tables.bat --check
```

`--check`는 원본과 JSON 10개(기존 설정 9개와 ContentCatalog.json)의 일치 여부를 검사한다. 스크립트의 성공/실패와 종료 코드를 확인한다. `Tools/TableBuilder`에서 직접 실행하려면 다음을 사용한다.

```powershell
dotnet run --project ./TableBuilder.csproj -- --all ./Tables '../../Assets/Resources/Config'
```

건물 정의/자재만 내보내는 도구 호출은 `dotnet run --project ./TableBuilder.csproj -- ./Tables/BuildingDefinitions.xml '../../Assets/Resources/Config/BuildingDefinitions.json'`이다. 사용자 지정 파일명에는 대응하는 `.BuildingConstructionMaterials.json`을 만든다. 레시피 제작처/연구 해금/취수기/유체를 함께 바꾸는 경우 `--all`로 연결된 설정을 함께 갱신한다.

## 콘텐츠 키

[로컬 팩](../../Docs/LocalMods.md)은 게임 실행 시 별도로 읽는다. 외부 레시피와 연구를 추가할 때는 XML 수정이나 TableBuilder 실행이 필요 없다.

- 건물/품목/레시피/연구/바이옴/유체의 정의 행에 `key`를 한 번 선언한다. 형식은 `패키지:종류/이름`이다. 패키지와 이름은 소문자 ASCII 영문으로 시작하고 이후 소문자 영문, 숫자, 밑줄만 허용한다. `base`는 기본 팩 전용이다. 종류는 `building`, `item`, `recipe`, `research`, `biome`, `fluid` 중 하나다. 중복 키/숫자 ID, 다른 종류의 참조와 미등록 참조를 거부한다.
- 예를 들어 품목에 `key="base:item/iron_ore" itemId="12000001"`을 선언하면 레시피 재료에 `itemId="base:item/iron_ore"` 또는 `itemId="12000001"`을 쓸 수 있다. 레시피와 연구의 참조 필드는 정의 수집 후 기존 숫자로 해석한다. 나머지 참조는 기존 숫자 형식을 유지한다.
- `--all`은 XML 9개에서 기존 설정 JSON과 [ContentCatalog.json](../../Assets/Resources/Config/ContentCatalog.json)을 함께 생성한다. 생성 파일을 따로 편집하지 않는다. 매핑 변경에는 전체 생성을 사용한다. 기본 이름으로 건물만 출력할 때 같은 폴더에 기존 매핑이 있으면 관련 정의의 추가/삭제/재할당을 차단한다. 별도 이름의 건물 미리보기는 매핑을 배포하지 않는다.
- 스키마 15의 42개 기본 바인딩(건물 17, 품목 9, 레시피 7, 연구 4, 바이옴 3, 유체 2)은 `ContentCatalog.ValidateLegacyBindings`에서 ID/키/품목 종류로 만든 검증값을 확인한다. 바이옴 `15000003`은 결번이다. 발급한 ID를 재사용하지 않는다. 이후 추가한 정의의 삭제/재할당은 같은 폴더의 기존 매핑과 대조한다. 새 출력 폴더에서는 추가 정의의 과거 이력을 알 수 없다. [런타임 공개](../../Docs/Architecture/Startup.md#콘텐츠-식별)

## 원본 편집 기준

- ID는 구분 3자리 + 일련번호 5자리다. 110 건물, 120 아이템, 130 레시피, 140 연구, 150 바이옴, 160 유체. 기존 ID는 이름/순서와 독립적이다. 자재 행은 `buildingId + itemId`로 연결한다.
- `Features`가 설비 능력을 소유한다. 건물 표시/프리팹/재료는 BuildingId로 연결한다. `BootstrapOnly`는 주 시설 하나다. 레시피 제작에는 Crafting 건물, 연구 해금에는 정의의 요구 연구와 보상의 양방향 연결이 필요하다.
- `BeltRouting`의 `Split`과 `Merge`는 너비와 높이가 각각 1이어야 한다. `Features`에는 `BeltRouting`만 둔다. 창고나 연료 보관함을 함께 두면 입고와 라우팅이 같은 벨트 끝의 실물을 각각 선택할 수 있다.
- 품목별 MaxStack을 기준으로 시작 지급품/제작 재료의 슬롯 수와 각 산출량을 검증한다. 한 레시피의 주산출물과 부산물에서 같은 품목을 두 번 지정하면 거부한다. 영구 키와 숫자 ID가 같은 품목을 가리키는 경우도 포함한다. 연료/정거장/제작/유체/지하 기능의 값과 제한은 [도메인 계약](../../Docs/README.md)에서 찾는다.
- [월드 생성 표](Tables/WorldGenerationConfig.xml)의 유체원에는 `isLake`를 반드시 지정하고 광물에는 생략한다. `true`는 최소 반경 3칸 이상과 채움 확률 1이 필요하다. 원형 샘은 `false`로 지정한다. [생성 버전과 호수 판정](../../Docs/Systems/World.md#호수와-물가)
- 소스와 스키마/참조 검사를 먼저 끝낸다. 검증 실패는 기존 JSON을 보존한다. 교체 실패는 먼저 교체한 파일의 복구를 시도하고 실패 시 백업 경로를 알린다. 실패 코드는 1, 인자 오류는 2다. 도구 회귀는 `Tests/Verify-TableBuilder.ps1`와 `Tests/Verify-GameConfigs.ps1`이다.

채굴기를 철광석과 구리 광석으로 제한하려면 `<Mining speed="5"><Targets><Target itemId="12000001"/><Target itemId="12000002"/></Targets></Mining>`을 쓴다. `Targets`를 생략하면 모든 광종을 허용한다. 목록에는 [월드 생성 표](Tables/WorldGenerationConfig.xml)에 등록된 광맥 품목 ID를 중복 없이 하나 이상 지정한다. 대상이 있으면 건물 단독 생성도 월드 생성 표를 읽는다. 런타임용 건물 표를 단독으로 생성할 때 출력 폴더의 `WorldGenerationConfig.json`이 없거나 현재 표와 다르면 생성을 중단한다. 이때는 `--all`로 함께 갱신한다.

`Features` 안에 선택 요소 `<ItemIO><Input belt="true" drone="false"/><Output belt="false" drone="true"/></ItemIO>`를 넣으면 벨트 입고와 일반 드론 출고만 허용한다. 두 방향과 네 속성은 모두 필수다. 생략하면 생성 JSON에도 키를 쓰지 않는다. [지원하는 재고와 제약](../../Docs/LocalMods.md#품목-운반-설정)

## 텍스처 적용

건물/아이템 `textureResourcePath`와 자원/유체원 `atlasResourcePath`는 `Assets/Resources` 기준으로 슬래시를 쓰고 확장자는 생략한다. 유체 대표 텍스처는 선택적이다. 리소스와 실제 프리팹을 대조한 뒤 대상 프로젝트를 Edit Mode로 열고 PowerShell 7에서 저장소 루트로 실행한다.

```powershell
./Tools/Sync-TableTextures.ps1
```

스크립트는 전체 생성 뒤 Unity 동기 임포트와 머티리얼 적용/저장을 확인한다. 기존 생성 JSON만 다시 적용할 때는 Unity 메뉴 `Tools > Planet Miner > Apply Table Textures`를 사용한다. 광물과 유체원은 아틀라스 중앙 칸 UV를 기본으로 저장한다. Player 빌드 검사는 저장된 참조를 읽어 검증한다. [시작 시스템](../../Docs/Architecture/Startup.md)

- 벨트의 `cornerTextureResourcePath`에는 V2 SubScene의 별도 코너 머티리얼과 시계 방향 코너 메시가 필요하다. 경로를 비우면 텍스처를 지우고 다음 베이킹에서 코너 등록도 빠진다. 같은 프리팹을 쓰는 건물 ID는 코너 경로/머티리얼/메시를 일치시킨다.

### 자원 아틀라스

`ResourceTileAtlasPostprocessor`는 `Assets/Resources/Sprites/Resource` 아래 `Tiles/<자원>`을 읽어 `Atlases/<자원>.png`를 만든다. 160×160 `Surface.png`가 있으면 우선 사용해 연결형 47칸(1024×1024)을 만들고, 없으면 Center/Edge/Corner의 4×4 아틀라스(672×672)를 만든다. 입력 누락/크기 오류나 원본 폴더 제거 시 마지막 결과를 보존하며 정상 교체에도 기존 `.meta` GUID를 유지한다. [표시 동작](../../Docs/Systems/World.md#원본과-표시)

일반 연결형은 표면의 RGB를 유지하고 노출된 가장자리의 투명도를 조절한다. 젖은 흙과 얕은 물을 채색하려면 원본 `Surface.png`에 Unity 에셋 라벨 `WaterShore`를 지정하고 원본을 다시 임포트한다. 기본 [수면 원본](../../Assets/Resources/Sprites/Resource/Tiles/WaterSpring/Surface.png)에 이 라벨이 있다. [런타임 물가](../../Docs/Systems/World.md#호수와-물가)의 꼭짓점 변형은 렌더러가 결정하며 두 아틀라스 형식 모두 지원한다.
