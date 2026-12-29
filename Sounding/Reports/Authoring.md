# Sounding 외부 모드 제작 보고서

기준은 Planet Miner `8df579a3`의 [공개 작성 규칙](../../Docs/LocalMods.md), [예제 5종 / 보관 007](../Archive.md), [기본 영구 키](../../Assets/Resources/Config/ContentCatalog.json), 게임 소스와 EditMode 테스트다. 아래는 **정적 확인**을 기본으로 하며 마지막 절에서 격리 실행 결과를 구분한다. 테스트 이름은 재현 대상을 찾기 위한 근거이며 실행 성적은 별도 검증 보고서에서 다룬다. 개선 순위는 이 확장팩의 제작 비용과 플레이 중 막힐 위험을 기준으로 정했다. 본편 변경이나 확정 기획은 포함하지 않는다.

## 심층 측선에서 시험한 설계

[배포 데이터](../Mod/sounding/manifest.json)의 외부 정의 93개는 품목 26개, 유체 4개, 건물 16개, 레시피 32개, 연구 13개, 바이옴 2개다. 정의 수로는 활성 한도의 약 18%다. 다른 팩을 더 넣을 때는 남은 정의 수 외에도 연구 슬롯과 이미지 총량이 제한이 된다. 광맥 3종과 유체원 1종은 기존 정의의 하위 필드다.

| 의도 | 현재 가능한 설계 | 남는 한계 |
| --- | --- | --- |
| 탐사대가 세 곳에 지상 관측망을 완성한다 | `sounding:research/array`가 `sounding:building/beacon`을 연다. 한 동의 건설비로 심부 탐침 6개, 지상 수신기 6개, 기준 자이로 3개를 받는다. 관측소 자체에 송전과 무연료 발전을 조합해 원격 산업기지로 활용한다. | 건물 수, 삼각형 배치, 동일 전력망 연결을 승리 조건으로 판정하거나 실제 지하 신호를 생성할 수 없다. 세 동 연결은 자율 목표다. |
| 지역마다 다른 공급선을 짠다 | 청색 단층대는 청명석과 줄무늬 이판암, 호박 퇴적대는 지중 호박의 가중치가 높다. 신규 광물이 멀면 기본 제작기의 `sift_quartz`, `sift_shale`, `sift_amber`가 돌/석탄으로 소량을 얻는다. 공명수는 취수와 건식 추출탑의 두 경로가 있다. | 새 팩에서 기본 바이옴 행을 직접 수정하거나 첫 화면에 특정 광맥을 보장할 수 없다. 대체 경로도 기본 자원과 전력을 요구한다. |
| 네 유체가 교차하는 대형 설비를 운영한다 | 교정대는 젤과 분극 기체를 별도 망으로 함께 받는다. 고체에서 유체를 만드는 레시피 4개, 유체를 받아 고체를 만드는 레시피 12개로 분리했다. 습식 식각대도 웨이퍼/전지용 공명수와 기판용 분극 기체 배관을 분리해 배치한다. | 배관을 영구히 한 유체 전용으로 잠글 수 없다. 건식 추출탑을 공명수에서 결합 젤로 바꿀 때 기존 외부 망의 잔량까지 자동으로 비워 주지 않는다. 설비별 전담 공정이 안전하다. |
| 부하가 큰 최종 공정에서 물류를 강제한다 | `calibrator`의 유일한 레시피 `gyro`는 감지기 보유, 자이로 출력 2개 미만, 망 공급률 80% 이상일 때 착수한다. 관측소 한 동에도 3개가 들어가므로 같은 교정대를 계속 쓰려면 출고해야 한다. | 감지기 1개 확인은 일반 재료 검사와 기능이 겹친다. 출력 수량과 전력 하한이 추가 제약이다. 외부 창고 재고, 유체량, 전체 공장 부하를 직접 읽는 조건은 없다. |
| 바닥 자재를 정리한다 | `collector`는 주변의 지정 8종을 회수한다. 철/구리와 세 신광물 및 그 1차 가공품을 가까운 순서로 모은다. | 바닥에 원하는 품목을 꾸준히 발생시키는 팩 동작이 없다. 드론이 이미 회수를 선점해도 기다려야 한다. 필수 수급선에서 제외했다. |
| 기존 공장에 생산품을 돌려준다 | `die_rod`가 층판을 써서 기본 철 막대를, `field_drones`가 내압 프레임/검출 코일/판독 기판으로 기본 드론을 생산한다. 신규 축열 탄봉은 전용 축열 터빈의 연료다. | 기본 발전소 연료 목록을 확장하거나 기본 레시피를 교체할 수 없다. 기존 역량을 살리려면 신규 설비와 새 레시피로 역할을 분리해야 한다. |

표에서 생략한 키 앞부분은 `sounding:building/` 또는 `sounding:recipe/`다. 팩의 연구 13개가 건물 16개와 공정 32개를 해금한다. [작성 도구](../Tools/author.py)는 정의를 만들 때 연구의 보상 목록까지 채운다. 영구 키가 바뀌면 저장 호환성이 깨지므로 릴리스 이후에는 같은 버전의 파일을 임의로 재생성하지 않는다.

## 한 팩을 완성하는 데 실제로 필요한 것

파일 경로는 저장소 루트 기준이다. 아래에서 `Config/`, `Input/`, `Systems/`, `Chunks/`, `Saving/`, `Common/`, `Components/`는 [Assets/Scripts / 보관 008](../Archive.md) 아래를 가리킨다. 테스트는 [Assets/Editor/Tests / 보관 009](../Archive.md)에 있다.

| 작업 | 사용할 형식과 주의점 | 확인한 구현 |
| --- | --- | --- |
| 설치 단위 만들기 | `Mods/<폴더>/manifest.json`과 참조 PNG를 같은 폴더에 둔다. 압축 파일을 자동으로 풀지 않는다. `Mods` 바로 아래의 설명서 전용 폴더나 백업 폴더도 팩으로 취급한다. 이중 중첩이면 바깥 폴더에서 manifest를 찾지 못한다. 루트, 팩 폴더, manifest와 이미지의 링크 검사를 통과해야 한다. | `Config/ModSource.cs`의 `Local`, `Read`, `Config/LocalContentLoader.cs`의 `CheckPath` |
| 작성 시작 | UTF-8, 최대 256 KiB, 읽기 깊이 12, 중복 속성 거부. `format`은 정수 1, 팩 ID는 소문자 시작 영문 소문자/숫자/밑줄 1~48자, 예약어 `base` 제외. 버전은 1~6자리 정수 세 덩어리. 모드 이름과 설명은 120/500바이트. 유체 또는 바이옴 필드 없이 품목만 넣을 때도 `recipes`와 `researches`는 빈 배열로 함께 둔다. | `PackManifest`, `PackFields.RequireFields`, `ContentPackSet.ValidateIdentity` |
| 정의 연결 | 키는 `sounding:item/...`처럼 종류를 포함해 최대 160자. 영구 키 이름도 소문자로 시작한다. 새 정의는 활성 전체 512개, 팩 64개 한도다. 기본 행 뒤에 키 순서로 붙는다. 숫자 ID와 UI 행 번호는 저장용 식별자가 아니다. 외부 의존성은 버전까지 명시할 수 있고 선언한 순환 의존성은 거부한다. | `Config/ContentCatalog.cs`의 `ContentDefinition`, `ContentPackSet`, `LocalContentLoader.Discover/CollectRows/Merge` |
| 고체 추가 | `items`에 기본 품목 `template`, 양의 정수 `maxStack`, `displayName`을 지정한다. 한글 이름은 글자 수 대신 UTF-8 125바이트를 검사한다. 광맥은 철광석/구리 광석/석탄/돌 원형 중 하나와 `deposit`이 필요하다. 매장량은 셀별 1~2,147,483,646이고 최소 ≤ 최대다. 드론 원형만 빌려서는 새 드론이 생기지 않는다. | `LocalContentLoader.BuildItem/BuildDeposit`, `Components/Items/ItemComponents.cs` |
| 유체 추가 | `fluids`의 `phase`는 `Liquid` 또는 `Gas`이다. 액체만 기본 유체원 템플릿으로 `source`를 추가할 수 있다. 매장량 필드를 쓰지 않는다. 취수기의 키는 실제 원천이 등록된 액체여야 하며, 건설 원점의 유체 ID가 맞아야 한다. | `LocalContentLoader.BuildFluid/Liquid`, `Common/BuildingPlacementValidationUtility.cs` |
| 가공법 추가 | `building`에 제작 기능을 가진 기본/팩 건물을 지정한다. 고체/유체 중 하나 이상을 받고 하나 이상을 낸다. 고체 재료는 품목별 1행, 산출은 한 품목, 각 수량은 1~한 스택이다. 유체는 방향별 최대 7종, 수량 0.001~1,000,000, 산출 한 종류당 한 스택 이하다. `craftTime`은 0.01~60초다. `conditions`, 레시피 이름, 임의 이벤트를 추가할 수 없다. | `LocalContentLoader.BuildRecipeRow/Material/FluidAmounts`, `Config/RecipeConfigLoader.cs` |
| 연구로 연결 | `prerequisites`에 기본/팩 연구를 쓰고 주기별 고체 재료와 진척도를 정한다. 설명은 509바이트 이하, 한 주기 0.01~60초, 진척값 0.001~1,000,000이다. 새 연구는 하나 이상 해금하고 새 레시피는 정확히 한 연구에서 해금한다. 팩 건물은 기본 해금이며 잠그려면 `requiredResearch`와 팩 연구 `unlocks`를 양방향으로 연결한다. 기본 연구를 건물의 직접 보상자로 쓸 수 없다. | `LocalContentLoader.BuildResearchRow/MergeProduction`, `Config/PackBuildings.cs`의 `Append`, `ResearchConfigLoader.ValidatePrerequisites` |

파일 순서로 기본 정의를 덮어쓸 수 없다. [ironworks](../../Examples/Mods/ironworks/manifest.json)처럼 기본 제작기에 새 공정을 붙이는 경우와 [foundry](../../Examples/Mods/foundry/manifest.json)처럼 신규 제작처를 정의하는 경우 모두 새 키가 필요하다. 기존 레시피를 입력값으로 호출하는 기능은 없다. 기존 생산물 키를 다음 공정의 재료로 참조한다. 모든 기본 레시피를 모든 신규 제작기에서 자동으로 쓸 수 있다고 가정하면 안 된다.

## 설비 구성에서 시간이 많이 걸린 부분

[기본 건물 표](../../Assets/Resources/Config/BuildingDefinitions.json)의 중첩 구조를 그대로 복사하면 기본 숫자 ID, 허용되지 않는 필드, 의존 기능이 함께 따라오기 쉽다. `PackBuildings.ReadFeatures`가 입력을 정리하고 `BuildingConfigLoader.DecodeTable/ValidateDefinition`이 조합을 다시 판정한다. `features`를 생략한 경우에만 템플릿 기능 묶음을 물려받는다. 기능을 쓰기 시작하면 필요한 항목을 모두 명시해야 한다.

| 만들려는 설비 | 성립하는 조합과 경계 |
| --- | --- |
| 채굴기 / 제작기 / 연구소 | `mining`, `crafting`, `research` 중 하나와 `workPower`가 필요하다. 제작/연구 입력은 전용 슬롯이므로 `itemStorage`, `droneStation`, 연료 저장 기능과 함께 쓰지 못한다. 추가 보관은 별도 창고로 뺀다. 일반 점유 크기는 축별 1~16칸이다. |
| 회수창고 | `itemStorage`와 `workPower` 두 기능에 `scanGround → [filterItems] → collect`를 선언한다. 반경 1~16, 정렬은 가까운/먼 순서, 목록 1~15종, 틱당 1~120개다. 플레이어의 창고 필터가 따로 적용된다. |
| 발전 / 송전 | `powerGeneration`은 무연료 또는 연료 저장 방식이다. `fuelStorage`에 슬롯 수, 벨트 출력 여부, 중복 없는 품목별 `energyPerItem`을 둔다. 연료 종류는 최대 63개이고 기본 드론은 허용하지 않는다. `powerGrid`의 공급/연결 반경은 0~64칸이다. |
| 물류 / 드론 | `beltRouting.mode`는 `Split` 또는 `Merge`이며 1×1 단독 기능이다. 새 지상 벨트 이동체나 지하 쌍을 정의할 수 없다. 드론망 범위는 0~16청크이고 `droneCharging`은 정거장이 필요하다. 일반/연료/드론 슬롯 합은 120칸 이하다. |
| 유체 설비 | `fluidStorage`는 Pipe 1×1 / Tank 2×2다. Pipe는 파이프 원형 및 기존 연결 이미지가 필수다. 1×1 `fluidPump`에는 별도 작업 전력이 필요하다. 1×1 `waterIntake`는 단독 기능이며 1회 생산량 ≤ 내부 출력 용량이다. 유체 제작은 일반 `crafting`에서 처리하고 방향별 이송률 기본값은 각각 초당 4다. |

근거는 `PackBuildings.Append/Generation`, `Config/BuildingFluidConfigLoader.cs`의 `Decode/IsValid`, `Config/PackBehaviorLoader.cs`의 `Read`다. 건설 메뉴는 `Input/BuildingToolbarContent.cs`의 `GetCategory`에 따라 드론 → 전력 → 생산 → 유체 → 물류 순으로 분류한다. 기능 조합을 바꾸면 메뉴 위치도 바뀔 수 있다.

### 등록을 통과해도 멈출 수 있는 공정

1. **자기 해금**. 공장이 자기 생산물을 건설 자재로 요구하거나 연구가 자기 보상 레시피의 유일한 생산물을 요구하면 최초 한 개를 만들 수 없다. `ResearchConfigLoader.ValidatePrerequisites`는 선행 연구 그래프를 검사한다. 자재/산출/건설/해금의 혼합 순환은 따로 확인해야 한다. 시작 자재, 채굴, 취수, 처음 열린 공정부터 생산 가능한 품목과 해금을 반복해서 늘리고 끝까지 남는 키를 검사한다.
2. **공정 전용 조건**. [automation](../../Examples/Mods/automation/manifest.json)의 `produce`는 건물 전체에 적용한다. `storedAtLeast`에 다른 공정에서만 쓰는 자재를 요구하면 전용 입력 슬롯에 넣을 수 없다. 투입량 3에 `storedBelow 3`이면 두 조건을 동시에 만족할 수 없다. 빈 출력에서 `outputAtLeast 1`로 첫 생산을 요구하는 경우도 막힌다. `storedAtLeast 4`에 투입량 3이면 마지막 한 개가 남을 수 있다. `PackBehaviorLoader.ReadConditions`는 같은 대상의 명시적 중복과 모순을 잡지만 레시피별 도달성까지 검사하지 않는다.
3. **생산과 전력**. 재고 비교는 최대 5개, 전력 하한은 한 번만 쓴다. `Components/Buildings/BuildingBehavior.cs`의 `Matches`가 모든 재고 조건을 요구한다. `CrafterWorkPreparationSystem`은 새 묶음에만 검사하고 `CrafterDecisionSystem`은 배정 뒤 망 공급률을 비교한다. 약속한 묶음의 전력 부족은 진행을 늦추거나 멈추며 재료를 다시 걷지 않는다. 하한에 미달해도 이미 배정된 에너지는 환급되지 않는다. `outputBelow`는 시작 시점의 기준이라 최종 수량의 엄격한 상한으로 쓸 수 없다.
4. **회수 대상**. `GroundCollectionPreparationSystem`은 벨트 셀, 이동 중인 물건, 삭제 요청, 드론 회수 요청/진행/배정 등을 제외한다. 현장 취소와 드론 화물 낙하는 실물을 만들 수 있지만 회수가 선점될 수 있다. 정규 철거 환급은 드론이 직접 운반한다. 수집기의 수입을 분당 생산량에 포함하면 부족해진다. 반경은 건물의 가장 가까운 점유 셀부터 재며 벨트 직결 입고에 공간 우선권이 있다. [물류 계약](../../Docs/Systems/ItemLogistics.md) / [철거 계약](../../Docs/Drones/Demolition.md)
5. **유체망의 반대 방향 유입**. 한 제작기가 A를 받고 B를 내며 A망이 비어 있을 때, 남은 B가 그 망으로 들어갈 수 있다. `Systems/Buildings/Decision/FluidTransferDecisionSystem.cs`의 `PlanCrafterTransfers`는 연결된 빈 망마다 모든 출력을 제안한다. `FluidTransferAllocation.SelectTargetTypes`는 접속 순서와 유체 번호로 정한다. 두 개의 빈 출력망 모두 같은 유체가 먼저 선택될 가능성도 있다. 겉으로 나뉜 배관만으로 포트 역할을 고정할 수 없다. 유체 생산/소비를 별도 설비로 나누거나 입력망을 먼저 채워 유지한다. 유체가 여럿이면 방향별 이송량을 공유한다. [기본 망](../../Assets/Resources/Config/FluidConfig.json)의 최대 폭과 높이는 각각 64칸이다.
6. **연구 시설의 공용 제약**. 모든 기본/활성 팩 연구를 합쳐 각 재료별로 `ceil(2 × 최대 주기 소모량 / 그 품목의 최대 스택)`을 구하고 합계 120칸 이하를 지킨다. 주기별 재료량은 한 스택 이내이면서 1,073,741,823개 이하여야 한다. 위반 여부는 `ResearchConfigLoader.ValidateIngredients/ValidateReferences`에서 나뉘어 판정된다. 다른 팩과 조합할 때 새로 넘을 수 있다. 실제 연구 전환 때는 기존 재료 회수가 끝나야 정상 재개된다. [연구 계약](../../Docs/Systems/Research.md)

### 제작 시간 해석

`Systems/Buildings/Decision/CrafterDecisionSystem.cs`에서 틱을 시작할 때 이미 진행도 1에 도달한 묶음만 출력할 수 있다. `Systems/Buildings/Execution/CrafterExecutionSystem.cs`에서 진행도가 1이 된 직후에는 다음 판단을 기다린다. 전력/재료/공간이 충분하고 틱 간격이 일정한 경우 단순 근사는 `(ceil(제작 시간 / 실효 속도 / 틱 간격) + 1) × 틱 간격`이다. 예를 들어 실효 속도 1, 간격 0.1초 가정에서 3초 공정의 연속 주기는 약 3.1초다. 부동소수점 보정, 실제 프레임 간격, 공급 변동, 다른 설비 입고 대기와 수송은 별도다. 배출 대기 틱 전체에 작업 전력을 곱하면 에너지를 과대평가할 수 있다. `BuildingPowerDemandPreparationSystem`은 착수 또는 진행 가능한 제작기만 작업 수요에 넣는다.

## 외형과 월드 생성

- [volcanic](../../Examples/Mods/volcanic/manifest.json)의 `selectionWeight`와 `floorVariants[].weight`는 각각 지역 선택과 바닥 변형 선택의 상대 가중치다. 0.001~1,000,000 범위여도 합산 정밀도 검사에서 탈락할 수 있다. 외부 변형 합계 512장과 장치별 배열 한도가 함께 적용된다. `Chunks/FloorBiomeTextures.cs`는 원본을 128×128의 반복/트라이리니어 텍스처 배열로 복사한다. 타일 가장자리의 명도 차이와 가늘고 강한 무늬를 줄이는 편이 좋다.
- 광맥과 유체원의 `weight`는 0~1의 패치 추첨 기준이다. 바이옴의 `resources`는 기준을 대체하며 빠진 항목은 자원 기본값을 따른다. 동일 후보에서 추첨값을 공유하고 셀별 바이옴, 반경 0~5, `cellFillChance`, 다른 자원의 선점을 함께 처리한다. `Chunks/ResourceGenerationUtility.cs`의 `GenerateChunkResources`가 광물부터 점유하고 `Systems/Command/ResourceGenerationCommandSystem.cs`가 주 시설과 기존 건물 등을 피해서 유체원을 확정한다. 1.0은 시작 위치에서 자원을 보장하지 않는다. 고립된 바이옴의 희귀 자원을 필수 기술의 유일한 입구로 삼으면 위험하다.
- `Config/PackImageReader.cs`는 같은 폴더의 파일명 본체 1~96자(영문/숫자/밑줄/하이픈)와 소문자 `.png`만 허용한다. 1장 최대 4 MiB, 한 변 2,048픽셀, 활성 World 합계 32 MiB/16,777,216픽셀이다. 같은 경로 문자열은 재사용한다. 이름의 대소문자를 통일한다. 헤더 통과 후에도 `Config/PackVisuals.cs`의 `Decode/CreateVisual`에서 실제 디코드와 원형의 단일 렌더러/메시, `_BaseMap`을 검증한다. 기본 재질을 복제하고 외부 텍스처를 Clamp/Bilinear로 적용하며 건물 높이/너비 비율은 이미지에서 다시 읽는다.
- `PackVisuals.Publish`는 같은 PNG를 광맥과 실물 원형에 연결한다. `BuildDeposit`에는 별도 아틀라스가 없고 `ResourceTilePresentationSystem.PrepareMaterials`는 빈 아틀라스 경로를 건너뛴다. 연결 타일 시트를 품목 이미지로 넣으면 시트 전체가 한 장으로 보일 위험이 있다. 유체 아이콘은 `Input/BuildingInfoItemTile.cs`의 `GetFluidTexture`로 노출되며 월드 유체원은 원형 아틀라스를 쓴다. 모양이 같은 유체원끼리는 `BuildingToolbarContent.DescribeWorldResource`가 만드는 '유체원 / 이름'으로 구분한다.

## 배포와 저장 호환

모드 목록의 체크 상태, 실제 World의 등록, 슬롯과의 일치를 따로 검사해야 한다.

1. `Config/ModSelection.cs`는 설치 폴더 이름에서 `local:<폴더>`를 만들고 `Mods`의 부모에 있는 `disabled-mods.json`에서 제외할 대상을 읽는다. 처음 보는 폴더는 기본 활성이다. `Input/ModManagerView.cs`의 `AddRow`는 이미지 검사 없이 제목을 읽으므로 목록에 표시되는 단계에서는 텍스처 누락도 가능하다.
2. `Saving/GameLoadWorldPreparation.cs`가 선택한 팩으로 후보 World를 만들고 적용 시 `ValidateCandidate`가 목록과 파일 내용을 다시 확인한다. `ModSelection.MatchSave`는 설치된 모든 후보 중 ID, 버전, 지문이 일치하는 한 개씩을 찾는다. 중복 후보는 수동으로 한 개만 선택한다. 기본 게임 저장에 맞추면 전부 해제된다.
3. `PackImageReader.Fingerprint`는 파싱한 JSON의 공백 없는 직렬화 뒤에 품목 → 건물 → 유체 → 바이옴 바닥 변형 순서로 참조 PNG 바이트의 SHA-256을 줄 단위로 덧붙여 다시 해시한다. 배열/속성 순서, 제목 한 글자, 육안상 같은 PNG 재인코딩까지 호환성에 영향을 줄 수 있다. 참조하지 않은 안내서와 ZIP의 압축 방식은 지문 대상에서 빠진다. 배포판은 ZIP 원본 단위로 보관하는 편이 안전하다.
4. `Saving/GameWorldBinarySnapshot.cs`는 기본 15 / 팩 16 / 외부 유체 또는 바이옴을 포함한 팩 17을 고른다. `ContentPackSet.Incompatibility`가 팩 구성과 키 목록을 검사한다. `Saving/GameSaveSlot.cs`의 `Publish`는 다른 조합으로 정상 저장을 덮어쓰는 요청을 거부한다. 슬롯은 `Saves/slot-01.sav` 하나다. 팩 해제는 해당 저장을 기본 게임으로 변환하지 않는다. 저장을 이어가려면 당시 조합의 원본을 다시 선택한다.

## 문서와 소스의 차이 및 결함 후보

| 구분 | 관찰과 최소 재현 조건 | 제작자가 취할 조치 |
| --- | --- | --- |
| 문구 모호 | [염수 예제](../../Examples/Mods/saltworks/manifest.json)를 설명하는 '두 설비에 전력을 공급'은 취수기까지 포함하는 것으로 읽힐 수 있다. 예제의 취수기는 `waterIntake` 단독이고 `PackBuildings.Append`는 취수기에 작업 전력을 추가하면 거부한다. `WaterIntakeProductionDecisionSystem`에도 전력 검사가 없다. | 제작기/처리기와 펌프에는 전력을 연결한다. 취수기는 맞는 원천과 출력 공간을 확인한다. |
| 문서 축약 | [유체 계약](../../Docs/Systems/Fluids.md)의 '제작기 내부 용량은 유체별 MaxStack'은 입력 전체에 적용되지 않는다. 입력 전용으로 한 스택 10에 11을 요구하면 `FluidInventoryUtility.InputCapacity`는 20을 돌려준다. 같은 유체를 입출력하면 `PlanCrafterTransfers`가 입력을 요구량까지로 제한한다. | 출력은 한 스택, 입력은 공정별 실제 계산식으로 검토한다. |
| 문서 보완 | [작성 규칙](../../Docs/LocalMods.md)은 타 팩 참조를 허용한다. `PackManifest.ValidateDependencies`는 선언된 의존성을, `LocalContentLoader.Reference`는 전체 카탈로그를 별개로 검사한다. 명시하지 않은 다른 팩의 키도 함께 활성화되어 있으면 해석될 수 있다. | 타 팩 참조는 버전 의존성을 명시한다. 외부 팩 레시피를 중복 해금하면 실패하므로 보상 소유자를 한 곳으로 정한다. |
| 오류 위치 누락 재현 | 정의 배열의 중간 행에서 `id`를 지우면 `LocalContentLoader.CollectRows`가 필드 검증보다 먼저 `RequireString(row["id"])`를 호출한다. 누락이면 `PackFields.RequireString`이 경로 대신 `id`만 반환하고 상위 예외에 파일명만 붙는다. 수십 행에서 어느 항목인지 찾기 어렵다. | 제작 도구에서 행 번호를 먼저 검사한다. 게임에서는 `row.Path`와 누락 필드를 같이 보고하는 회귀 테스트가 필요하다. |
| 진단 제약 | `BuildingConfigLoader.DecodeTable`의 기능 충돌 오류는 변환된 건물 번호를 사용한다. `LocalContentLoader.CollectBuildingTemplates`가 일부 오류에 모든 팩 경로를 붙여도 해당 영구 키는 생략될 수 있다. | 제작 시 건물 단위로 기능 조합을 검사하고 번호보다 영구 키/필드 경로를 남긴다. |
| 플레이 정지 위험 | 출력이 남고 입력 배관이 빈 상태에서 다른 유체가 유입되는 사례와 빈 출력에 `outputAtLeast`를 요구하는 사례는 위의 정적 분석에 따른 예측이다. 명세상 동작 가능한 규칙이며 엔진 결함으로 확정할 실행 근거는 없다. | 본편을 수정하지 않고 설비 분리, 작업 전 완충, 착수 조건 단순화로 대처한다. |

연구 보상과 현재 적용 레시피는 `ResearchPanelController.ReadRecipeName`과 `BuildingInfoController.Inventory.cs`의 `ReadRecipeName`이 주 품목 또는 첫 유체로 표시한다. 선택 타일은 `BuildingInfoSettingsView.RecipeDisplayName`이 동명 결과에 재료를 병기한다. 같은 산출물의 대체 공법을 안내할 때는 제작처와 투입물도 함께 쓴다.

## 제안 우선순위

| 순위 | 제안과 활용 사례 | 완료 여부를 확인할 예 |
| --- | --- | --- |
| 1 | 공식 오프라인 검사기와 편집기용 JSON Schema. 본체 검증과 같은 규칙으로 설치 전 여러 팩의 키, 기능 조합, 재고/연구 슬롯, PNG 예산과 숨은 의존성을 확인한다. | 잘못된 `features`와 누락 `id`를 넣으면 파일/행/영구 키/필드와 조치가 나오고 PNG를 포함한 압축 해제 구조까지 검사한다. |
| 1 | 진행 가능성 검사. 필수 기술의 재료와 건설비까지 포함한 그래프 및 시드별 탐색 범위를 보여준다. | 자기 해금, 유일한 광맥의 가중치 0, 제작기 미지원 재료 조건, 초기 산출 요구를 별도 경고한다. |
| 1 | 배포판별 저장 프로필 및 호환성 차이 보기. 한 슬롯에서 서로 다른 확장팩을 번갈아 시험하기 어렵다. | 기존 슬롯을 옮기지 않고 다른 팩 조합으로 새 슬롯을 만든다. PNG만 변경된 경우 파일을 특정한다. 실제 호환 정책을 완화하는 작업에는 별도 마이그레이션 검증이 필요하다. |
| 2 | 유체 포트의 방향/허용 유체를 선언하고 화면에 표시한다. 다단계 용액 분리와 기체 부산물 자동화에 필요하다. | A망이 소진되어도 B가 역류하지 않고 빈 두 망에 두 산출물이 분리된다. |
| 2 | 고체 부산물, 개별 레시피 조건과 이름, 비소모 촉매, 유체 재고 조건을 추가한다. | 같은 설비의 두 공정에서 서로 다른 착수 조건을 적용하고 두 출력 중 하나가 가득 차면 전체 묶음을 일관되게 대기시킨다. |
| 2 | 광맥 연결 아틀라스/유체원 이미지와 아이콘을 분리하고 16/32픽셀 및 점유 크기 미리보기를 제공한다. | 동일 물 원형의 두 원천이 지도에서 구별되고 광맥이 이웃 셀과 이어진다. |
| 3 | 제작자가 선언하는 건설/납품 목표와 진행 표시, 현지화, 공정 검색을 지원한다. | 최종 시설 완공 수와 전력 가동 조건을 저장 후에도 추적하고 연구 해금과 구분해 표시한다. |

### 후속 회귀 검증에 재사용할 예제

| 분야 | 이 버전에서 읽은 기존 테스트 사례 |
| --- | --- |
| 발견/비활성/저장 | `ModSelectionTests.SelectionMatchesExactSaveAndMismatchPreservesDraft`, `LocalContentTests.ExampleUnlocksProducesAndRestoresWithoutReplacingIncompatibleWorldOrSlot` |
| 건설/공정/회수 | `PackBuildingTests.ResearchBuildProduceAndRestoreCustomRenderer`, `PackBehaviorTests.ProductionChecksStockAndPowerBeforeStartingAndFinishesThePaidBatch`, `PackBehaviorTests.TwoCollectorsProtectBeltAndDroneTargetsAndCannotDuplicateStock` |
| 유체와 자원 | `PackFluidTests.CombinedPacksCreateWorkingIntakeOnExternalSource`, `PackBiomeTests.MineralAndFluidRestrictionsUseEachWorldCellIncludingChunkEdges` |

위 사례는 검증 범위를 선정하는 참고 자료다. 예제 팩을 읽는 테스트와 배포할 팩 자체의 검증 결과는 구별해야 한다.

## 격리 실행에서 확인한 진단과 대응

배포본을 격리한 사본에서 한 가지씩 바꿨다. [잘못된 팩 진단 / 보관 010](../Archive.md)과 [전력 경계 로그 / 보관 011](../Archive.md)를 남겼다.

| 우선순위 | 관측한 문제 | 영향과 제안 |
| --- | --- | --- |
| 1 | 공급 40에 교정대 36, 프레스 14를 연결했다. 0.1초 틱에서는 망 비율이 0.799999952로 게시돼 착수하지 않았다. 1/16초 틱에서는 같은 명목 부하에서 0.8로 착수했다. | 경계에 맞춘 공장이 틱 길이에 따라 다르게 작동한다. 작성 표에는 0.8을 유지했으며 운영은 81% 이상을 권한다. 본편 검토 시 전력 수치의 정밀도와 임계 비교 계약을 먼저 정하고 명목 비율, 게시값, 표시값을 함께 비교하는 회귀 시험을 추가한다. 에너지 배분량을 임의로 늘리는 해결책은 피한다. |
| 1 | 레시피 16번째 행의 id를 빼면 파일명 다음에 `id / 문자열 필요`만 나온다. 선행 연구를 순환시키면 순환 사실만 영문으로 나온다. | 행 위치와 실제 선행 경로를 표시한다. 키가 없는 경우에도 배열 인덱스는 확인할 수 있다. |
| 2 | 잘못된 행동, 레시피 조건, 취수기 전력은 대상 키/필드가 포함된 오류로 거부됐다. 탐침 PNG 누락도 파일명이 표시됐다. | 규칙이 동작한다. 작성 도구로 동일 검사를 미리 실행하고 취수기 오류의 경우 허용 조합과 예제 링크를 함께 주면 반복 실행 횟수를 줄일 수 있다. |

전력의 경우 `PowerSupplyDecisionSystem`과 소비자의 요청 에너지가 틱 간격을 곱한 float로 만들어지고 `PowerBudgetReservationSystem.CollectBudgets`에서 합산된다. `PrepareConsumerReservations`가 계산한 비율은 float로 게시되고 `CrafterDecisionSystem`이 이를 하한과 비교한다. 실행에서 관측한 값과 맞는 경로다. 판정 기준을 어떻게 바꿀지는 본편 설계 판단이다.
