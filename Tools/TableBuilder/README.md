# PlanetMiner TableBuilder

설정 원본은 `Tables/`의 XML이다. 건물 정의와 자재 외에 아이템, 시작 아이템, 제작 레시피, 연구, 드론, 유체와 월드 생성을 해당 이름의 XML에서 편집한다. ID는 구분 번호 3자리와 정의 번호 5자리로 구성하고 정의 번호는 `00001`부터 사용한다.

| 구분 | 데이터 | 첫 ID |
| --- | --- | --- |
| 110 | 건물 정의 | `11000001` |
| 120 | 아이템 정의 | `12000001` |
| 130 | 제작 레시피 | `13000001` |
| 140 | 연구 | `14000001` |
| 150 | 바닥 바이옴 | `15000001` |
| 160 | 유체 정의 | `16000001` |

자재 행은 `buildingId + itemId`로 연결한다. 시작 지급품, 레시피와 연구 재료는 `itemId`를 사용한다. 월드 자원 행은 `itemId` 또는 액체 `fluidId`를 참조한다. Unity는 같은 World의 `ItemRegistry`에 게시한 ID를 기존 품목 인덱스로 해석한다. 연구와 바이옴 ID는 Unity에서도 정수로 저장한다. 기존 번호는 행 순서나 표시 이름이 바뀌어도 유지한다.

.NET 8 SDK가 설치된 환경에서 프로젝트 루트의 `.\Tools\TableBuilder\build-tables.bat`를 실행하면 설정 JSON 9개를 생성한다. `--check`를 붙이면 파일을 쓰지 않고 원본과 생성 JSON의 일치 여부를 확인한다. 실행이 끝나면 `[OK]` 또는 `[FAILED]`와 결과를 표시한다. 탐색기에서 더블클릭하면 결과를 확인한 뒤 키를 눌러 창을 닫을 수 있다. 아래 `dotnet` 명령은 `Tools/TableBuilder/`에서 실행한다.

```powershell
dotnet run --project ./TableBuilder.csproj -- --all ./Tables '../../Assets/Resources/Config'
```

`--all`은 건물 관련 두 파일과 `ItemConfig.json`, `StartingItemConfig.json`, `CrafterRecipeConfig.json`, `ResearchConfig.json`, `DroneConfig.json`, `FluidConfig.json`, `WorldGenerationConfig.json`을 생성한다. 각 XML 스키마, 값 범위, 중복 및 설정 간 참조를 검사한 뒤 Unity 로더가 사용하는 JSON 구조로 출력한다. 품목별 MaxStack으로 시작 지급품과 제작 재료의 필요 슬롯 수를 계산한다. 한 주기의 주산출물과 각 부산물은 각각 한 출력 슬롯의 MaxStack 안에 들어가야 한다. 주 시설의 일반 품목은 일반 슬롯을 쓰고 드론은 전용 슬롯과 남은 일반 슬롯을 쓴다. 제작 재료는 제작기 입력 슬롯 한도를 충족해야 한다. 바닥 Sprite 리소스와 ECS 레지스트리 참조는 Unity 초기화에서 확인한다.

건물 정의 / 건설 자재 두 파일을 생성할 때는 기존 인자 형식을 사용한다.

```powershell
dotnet run --project ./TableBuilder.csproj -- ./Tables/BuildingDefinitions.xml '../../Assets/Resources/Config/BuildingDefinitions.json'
```

도구는 첫 인자로 받은 XML과 같은 폴더의 `BuildingConstructionMaterials.xml`, `ItemConfig.xml`, `ResearchConfig.xml`, `FluidConfig.xml`을 읽는다. XSD로 필드 형식을 검사하고 건물 / 아이템 / 연구 / 유체 ID의 구분, 중복, 참조를 확인한다. 각 건물의 `requiredResearchId`와 해당 연구의 `BuildingUnlock` 보상을 양방향으로 대조한다. 기능 간 의존성, 저장 한도와 시작 건물 지정의 유일성도 검사한다.

검증을 마치면 두 번째 인자로 지정한 `BuildingDefinitions.json`에 `buildingDefinitions`를, 같은 출력 폴더의 `BuildingConstructionMaterials.json`에 `buildingConstructionMaterials`를 생성한다. 건물 파일명을 `MyBuildings.json`으로 지정하면 자재 파일명은 `MyBuildings.BuildingConstructionMaterials.json`이다. `BuildingConstructionMaterials.json`과 `.BuildingConstructionMaterials.json`으로 끝나는 이름은 자재 출력용이다.

건물 전용 명령으로 `BuildingDefinitions.json`을 생성하거나 확인할 때, 출력 폴더에 유체 JSON이 이미 있거나 아이템과 제작 레시피 JSON이 함께 있으면 취수기가 참조하는 모든 ID가 그 폴더의 `FluidConfig.json`에 액체로 등록되어 있어야 한다. 누락 또는 잘못된 유체 종류가 있으면 파일을 쓰기 전에 중단하며 `--all`로 관련 설정을 함께 생성해야 한다. 건물/자재만 별도 폴더에 내보내거나 사용자 지정 이름으로 미리보기를 만들 때는 이 출력 폴더 검사를 적용하지 않는다.

건물의 식별 및 프리팹 연결에는 `buildingId`를 사용한다. `Features`에는 `BeltTransport`, `BeltRouting`, `Mining`, `Crafting`, `Research`, `ItemStorage`, `PowerGrid`, `WorkPower`, `PowerGeneration`, `DroneStation`, `DroneCharging`, `Placement` 중 필요한 기능을 기록한다. 속도, 슬롯과 전력은 해당 기능에 기록한다. 주 시설은 `Placement mode="BootstrapOnly"`로 지정하며 하나만 등록한다.

연료식 발전은 `PowerGeneration` 아래 `FuelStorage slots="…" beltOutput="…"`로 정의한다. `Fuel itemId="…" energyPerItem="…"` 행을 하나 이상 사용한다. 목록 순서와 독립적으로 연료함의 낮은 슬롯 번호부터 소비한다. `ItemStorage`도 선언한 경우 보관 용량과 필터를 분리한다. 벨트는 허용 연료를 연료함에 먼저 넣으며 연료함이 가득 차면 일반 창고를 검사한다. 드론은 요청에 명시된 영역으로 입출고한다. 채굴기에도 일반 보관 기능을 둘 수 있다. 벨트로 출고할 때 채굴 생산품을 먼저 내보내며 생산품이 비면 보관품을 내보낸다.

`CrafterRecipeConfig.xml`의 각 `Recipe`에 `buildingId`로 제작 건물 하나를 지정한다. 이 건물의 `Features`에는 `Crafting`이 필요하다. 건물 전용 출력도 같은 디렉터리의 기존 `CrafterRecipeConfig.json`과 이 참조를 대조한다. 제작처를 함께 옮길 때는 `--all`로 두 테이블을 갱신한다.

건물과 연구의 해금 관계를 함께 편집한 경우 `--all`로 건물 정의와 `ResearchConfig.json`을 함께 갱신한다.

유체의 선택적 `textureResourcePath`는 `Sprites/Fluid/Water`처럼 확장자를 생략한다. 경로를 생략하거나 비우면 레시피 화면에 유체명이 표시된다. 지정한 텍스처는 에디터의 테이블 이미지 검사와 Player 빌드 검사에서 확인한다.

유체 종류와 `maxStack`, 망 최대 범위는 `FluidConfig.xml`에서 편집한다. 건물의 `FluidStorage`, `FluidPump`, `WaterIntake`는 설비의 역할과 한도를 정한다. 제작기의 방향별 합계 이송률은 `Crafting`의 `fluidInputPerSecond`와 `fluidOutputPerSecond`에 둔다. 두 속성의 기본값은 각각 4단위/초다. 제작의 `FluidIngredients`와 `FluidOutputs`는 `fluidId`를 참조한다. 제작기 한 주기의 유체 생산량은 생산품별 한 스택에 들어가야 한다.

`WorldGenerationConfig.xml`의 `Resource` 행에 `atlasResourcePath`를 지정한다. 예를 들어 석탄은 `Sprites/Resource/Atlases/Coal`을 사용한다. 에디터의 테이블 텍스처 적용은 광물과 유체원 프리팹의 머티리얼에 아틀라스와 중앙 칸 UV를 저장한다.

`Resource`는 `itemId` 또는 등록된 액체 `fluidId` 중 하나를 참조한다. 두 종류 모두 `weight`, `minPatchRadius`, `maxPatchRadius`, `cellFillChance`로 청크별 패치를 생성한다. 유한 매장량 범위는 `itemId` 행에 둔다. `weight` 또는 `cellFillChance`가 `0`인 자원은 새로 생성되지 않는다. 유체원은 저장에서 좌표와 유체 ID를 복원한다.

자원 행의 생성 확률 또는 칸 채움 확률이 0이고 자원 프리팹이 등록되지 않았다면 테이블 적용과 빌드 검사는 아틀라스만 확인한다. 프리팹을 등록한 자원은 비활성이어도 머티리얼 연결을 적용한다. 저장에 남아 있는 자원을 복원할 때는 해당 프리팹 등록이 필요하다.

검증 실패 시 기존 JSON을 보존한다. 출력 교체에 실패하면 해당 실행에서 먼저 교체한 파일의 복구를 시도한다. 복구에도 실패하면 기존 파일의 백업 경로를 오류로 안내한다. 검증 또는 파일 처리 실패는 종료 코드 1, 명령 인자 사용법 오류는 종료 코드 2를 반환한다.

명령 끝에 `--check`를 붙이면 출력 파일을 쓰지 않고 XML과 산출물의 일치 여부를 검사한다. `--all ... --check`는 설정 JSON 9개를 검사한다. 건물 전용 명령은 건물 정의 / 건설 자재 JSON 두 개와 해당되는 유체 설정을 검사한다.

건물 파일의 회귀 검증은 `pwsh -File ./Tests/Verify-TableBuilder.ps1`, 전체 설정의 회귀 검증은 `pwsh -File ./Tests/Verify-GameConfigs.ps1`로 실행한다. 임시 XML과 JSON을 사용해 잘못된 입력과 출력 교체 실패를 검사한다.

Unity 프로젝트는 초기화 시 `Assets/Resources/Config/`의 생성 JSON을 읽고 건물 ID로 건설 자재를 연결한다. `Tools/TableBuilder/`의 원본 XML/XSD, 생성기, 회귀 스크립트와 `Assets/Resources/Config/`의 생성 JSON을 같은 Git 저장소에 기록한다.

지하벨트는 건물 정의의 `UndergroundBelt`에 `maximumGap`(두 끝 사이의 칸 수)과 `speed`(칸/초)를 지정한다. 지하파이프는 `UndergroundPipe.maximumGap`과 같은 건물의 `FluidStorage.capacity`(칸당 용량)를 사용한다. 지하벨트 연구 효과를 등록할 때의 보상 키는 `UndergroundBeltSpeed`다. 초기 연구 테이블은 이 보상을 지급하지 않는다. 두 끝은 함께 철거되므로 끝 하나의 품목별 건설비는 두 배 환급량이 32비트 정수에 들어가는 범위에서 지정한다.

## 건물과 아이템 텍스처 교체

`BuildingDefinitions.xml` 또는 `ItemConfig.xml`의 `textureResourcePath`에 `Assets/Resources/Sprites` 아래 에셋을 `Assets/Resources` 기준 경로로 작성한다. `Sprites/Building/Storage`처럼 슬래시를 사용하고 확장자는 생략한다. `planet miner` 프로젝트를 Unity Edit Mode로 열고 PowerShell 7에서 프로젝트 루트 기준 아래 명령을 실행한다.

```powershell
./Tools/Sync-TableTextures.ps1
```

이 명령은 `--all`로 설정 JSON을 생성하고 Unity의 동기 임포트 및 머티리얼 저장 확인이 끝난 뒤 저장 건수를 출력한다. 기본 생성기는 프로젝트의 `Tools/TableBuilder/`에 있다. 다른 위치의 생성기를 사용할 때는 `-TableBuilderRoot`로 지정한다. Unity CLI 경로가 기본값과 다르면 `-UnityCliPath`로 지정한다. JSON을 먼저 생성한 작업은 Unity의 `Tools > Planet Miner > Apply Table Textures`에서 직접 적용할 수 있다.

Editor 도구는 저장된 V2 SubScene의 프리팹 등록을 건물·아이템·월드 생성 JSON과 대조하고, 광물 및 유체원 아틀라스와 중앙 칸 UV를 포함한 머티리얼 연결을 검증한 뒤 변경분을 저장한다. 유체 대표 이미지 경로도 검사한다. 프리팹의 메시와 셰이더는 기존 연결을 사용한다.

코너 외형이 준비된 건물은 `BuildingDefinitions.xml`에 `cornerTextureResourcePath`를 추가할 수 있다. 예를 들어 벨트는 `Sprites/Building/belt_corner`를 사용한다. V2 SubScene의 `BuildingPrefabDatabaseAuthoring`에서 해당 건물 항목에 기본 렌더러와 별개의 코너 머티리얼 및 시계 방향 코너 메시를 지정한다. 텍스처 적용은 Table 경로를 코너 머티리얼에 저장한다. 경로를 비우거나 없애면 해당 머티리얼의 텍스처 참조를 비우고 프리팹 베이킹에서 코너 등록을 해제한다.

여러 건물 ID가 같은 프리팹을 공유하면 코너 머티리얼, 회전 메시 및 Table의 코너 경로를 일치시킨다. 같은 프리팹에는 코너 렌더 조합을 한 번 등록한다.

대상 머티리얼에 미저장 편집이 있거나 변경할 파일을 쓰기용으로 열 수 없으면 적용 전에 중단한다. 편집을 저장하거나 되돌리고 파일 잠금을 해제한 뒤 다시 실행한다. 저장한 머티리얼은 다시 읽어 이미지 참조를 확인한다. 저장 확인에 실패하면 해당 파일과 앞서 확인된 저장 건수를 표시하고 중단한다. 파일 잠금 등을 해결한 뒤 같은 메뉴를 실행하면 이미 반영된 머티리얼을 건너뛰고 남은 변경을 적용한다.

자동 적용 중 응답이 끊기거나 시간 초과가 발생하면 [프로젝트의 Unity CLI 사용 규칙](../../AGENTS.md)에 따라 Editor에서 기존 작업의 완료 또는 오류와 결과를 확인한다. 중복 실행이 발생하지 않는 경우에만 다시 제출하고, 확인할 수 없으면 적용 상태를 미확인으로 남긴다.

Player 빌드는 생성 JSON을 Unity에서 읽은 상태와 저장된 머티리얼의 텍스처 참조를 빌드 시작 전에 검사한다. 머티리얼의 텍스처 참조가 다르면 행 ID, 머티리얼, 기대 및 실제 이미지 경로를 기록하고 빌드를 중단한다. 그 밖의 입력 오류는 원인을 보고한다. XML과 생성 JSON의 일치는 TableBuilder `--check`에서 확인한다.
