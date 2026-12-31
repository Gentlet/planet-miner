# 제품 시작과 런타임 생성

## 콘텐츠 식별

- [TableBuilder의 정의와 참조](../../Tools/TableBuilder/README.md#콘텐츠-키)가 영구 키와 기존 숫자 ID를 연결한다. 예를 들어 `base:item/iron_ore`의 호환 ID는 `12000001`이다. 표시명, 텍스처 경로, 번역, 설치 폴더 이름은 영구 키에 들어가지 않는다. 외부 팩은 키가 같아도 선언이나 참조 이미지가 달라지면 [저장 호환에 쓰는 팩 지문](../Systems/SaveLoad.md#콘텐츠-호환-경계)이 달라질 수 있다.
- `ContentCatalogInitializationSystem`이 각 World의 `InitializationSystemGroup`에서 OrderFirst로 실행된다. `ContentCatalogLoader`가 기본 팩의 생성 매핑과 정의를 일대일로 대조하고 ID 참조와 기존 품목 번호를 검사한다. 사전 등록된 품목의 ID와 종류도 비교한다. 성공 시 시스템이 소유하는 불변 `Catalog`를 한 번 공개한다. 오류 시 표를 게시하지 않고 공통 Fatal을 기록한다. 사전 등록 상태는 제거하지 않는다. 각 Config Init의 구조/게임 규칙 검사와 프리팹 Ready 검사는 별도로 유지한다.
- `ContentCatalog.Resolve`와 `ResolveId`의 반환값은 이 World에서 키를 ordinal 순서로 정렬한 1부터 시작하는 인덱스다. 0은 실제 콘텐츠에 할당하지 않는다. 이 순서로 XML 행, 연구 해금 순서, 자원 배치 우선순위나 ECS 버퍼를 재배열하지 않는다. 팩이 달라지면 같은 인덱스의 의미가 바뀔 수 있다.
- 레시피/연구/월드 설정 및 [복원](../Systems/SaveLoad.md#슬롯과-호환)은 현재 World의 `ItemConfigInitSystem.ReadRegisteredItemIds`를 거쳐 기존 품목 버퍼를 읽는다. UI도 기존 숫자 ID와 레지스트리를 사용한다. 틱/Job/ECB는 영구 키를 해석하지 않는다. 저장 경계에서만 팩 번호를 영구 키로 변환한다. 게시자가 있는 World는 표 공개 전 품목 ID 조회를 거부한다. 게시자가 없는 격리 World의 개별 등록 API는 기존 품목 버퍼를 직접 사용한다.
- [선택한 팩](../LocalMods.md)은 각 World의 OrderFirst에서 한 번 읽는다. `ModSelection`은 로컬 `Mods` 바로 아래의 폴더를 읽고 비활성 폴더를 제외한다. `PackManifest`가 명시한 버전 의존성과 순환을 검사한다. 기본 표와 모든 외부 정의를 수집한 후 참조를 해석한다. `LocalContentLoader`가 기본 선언 순서 뒤에 영구 키의 ordinal 순서로 팩 정의를 붙이고 기존 파서에 전달한다. `ContentPackSet`은 건물/품목/레시피/연구/유체/바이옴/[목표](../Systems/ModGoals.md) 번호를 종류별 상단에서 내림차순으로 배정한다. 기본 번호와 충돌하면 공개를 거부한다. 이 번호는 호환 ID나 Catalog 인덱스와 별개다.
- 목표 전용 팩을 포함해 활성 팩이 하나라도 있으면 사전 등록한 레시피 또는 연구와 함께 사용할 수 없다. 충돌하면 초기화가 Fatal로 중단된다. `RecipeInitSystem`과 `ResearchConfigInitializationSystem`은 OrderFirst에서 검증한 동일 데이터를 각자 기존 등록 경계에서 게시한다. 공정 화면은 게시된 ECS 버퍼와 같은 World의 키/명칭을 함께 읽는다. [표시 언어](../Systems/ModLocalization.md)를 적용하기 전에 전체 원문과 참조 이미지의 지문을 결정한다. 실행 중 파일이 바뀌어도 현재 World는 바뀌지 않는다.
- 타이틀 [미리보기](../UI/WorldPanels.md#모드-선택과-전환)는 별도 후보가 준비되면 지정 시드의 자원과 새 게임의 예상 순서를 읽은 뒤 후보를 해제한다. 선택 파일과 기본 World는 그대로 둔다. 일반 모드 적용은 새 후보를 준비한 뒤 선택 정보, 언어와 설치된 팩의 지문을 다시 확인한다. 현재 슬롯과 다른 조합으로도 적용할 수 있다. **저장에 맞추기** 요청을 유지한 채 적용하면 후보 공개 전에 선택 슬롯의 [저장 팩 구성](../Systems/SaveLoad.md#슬롯과-호환)까지 다시 확인한다. 이어하기는 선택 슬롯과 설치 팩을 검사하고 새 후보로 월드를 복원한다.

- [외부 유체](../LocalMods.md#유체와-설비)는 `FluidConfigInitializationSystem`이 기본 정의 뒤에 영구 키 순서로 한 번 게시한다. 외부 유체와 사전 등록 FluidConfig 조합은 거부한다. 유체원은 기본 액체의 원형을 쓰며 `source.texture`로 연결 아틀라스를 별도 지정할 수 있다. 아이콘과 자원 이미지는 해당 World의 `PackVisuals`가 관리한다.

- [외부 바이옴](../LocalMods.md#바이옴과-자원-분포)의 변형은 기본 바이옴 뒤와 기존 코너 타일 앞에 삽입한다. `PackVisuals`는 바닥 PNG를 World 수명으로 보관한다. 외부 광맥/유체원/바이옴과 사전 등록 월드 생성 설정은 함께 허용하지 않는다.

### 외부 품목과 건물

- 기본 프리팹 Inspector의 `BuiltInItemEnum`은 0~9의 직렬화 번호만 고정한다. 시뮬레이션은 `ItemIndex`로 `ItemRegistry`를 읽는다. None은 0, 기본 품목은 1~9, 외부 품목은 영구 키 순서대로 10부터 배정한다. `ItemMask`는 실제 선택의 마지막 64개 단위까지 확장하는 값 복사본이며 등록 시 팩 전체 상한과 마스크 용량을 검사한다. 운반 자격에 쓰는 여러 슬롯 수량은 long으로 합산하고 반환 시 int 상한을 적용한다.
- `BuildingConfigInitSystem`은 `WorldGenerationConfigLoadSystem` 뒤에 실행한다. [채굴 대상](../LocalMods.md#채굴-대상-지정)이 지정된 건물은 현재 품목 인덱스로 마스크를 구성하고, 신규 게시와 사전 등록 검증 모두 `ItemRegistry`에 등록된 품목인지, 최종 자원 설정에 비유체 광물로 등록됐는지 확인한다. 대상이 누락되면 초기화에 실패한다. 제한이 없는 건물만 있을 때는 이 검사에 자원 설정이 필요하지 않다.
- `LocalContentLoader`가 품목/광맥과 건물/자재를 해석한 뒤 제작처와 연구의 양방향 참조를 검사한다. `ItemConfigInitSystem`, `BuildingConfigInitSystem`, `WorldGenerationConfigLoadSystem`이 검증된 데이터를 기존 설정 버퍼에 함께 게시한다. 품목/유체/건물은 각 도메인의 사전 등록과 외부 추가가 겹치면 Fatal로 중단된다. 외부 광맥/유체원/바이옴은 사전 등록 월드 생성 설정과 함께 쓸 수 없다. 팩에 해당 도메인 추가가 없으면 등록된 품목 스택, 유체 상한과 상태, 건물 정의와 재료를 검증하고 그 설정으로 제작/연구와 목표를 해석한다. 초기화 중 읽은 복사본은 후보 검증에만 쓴다. 카탈로그 뒤에 품목 표가 등록돼도 외부 건설 자재, 제작 재료와 촉매, 연구 재료는 각 게시 시점에 같은 행당 한 스택 상한을 확인한다. 정의 소유자의 팩 키를 기준으로 검사하므로 기본 품목을 쓰는 외부 정의에도 적용된다.
- `PackVisuals`가 World별로 소유하는 외부 이미지는 기본 프리팹의 머티리얼을 변경하지 않는다. 원형 DB 검사가 끝난 후 `PrefabDatabaseInitializationSystem`에서 필요한 단일 렌더러 원형만 복제하고, 모든 외부 매핑을 준비한 다음 버퍼에 추가한다. 기본 매핑을 지우지 않는다. 실패 시 준비 표식을 게시하지 않는다. 실물의 품목/건물은 생성 시 요청한 정의를 쓴다. 활성 World의 UI는 같은 이미지를 읽으며, 후보 폐기와 World 종료 시 복제 머티리얼과 이미지를 정리한다.

[품목 운반 설정](../LocalMods.md#품목-운반-설정)은 표 변환과 런타임 게시에서 `BuildingFeatureRules`로 검사한다. `AttachConfiguredFeatures`는 완공/직접 생성/복원 시 설정에서 차단 태그와 벨트 출구를 한 번 구성한다. 태그는 저장하지 않는다.

## 장면과 게시

- 빌드 진입은 `Assets/Scenes/V2 Test Scene.unity`다. `ProjectSettings/EditorBuildSettings.asset`과 Windows 빌드 프로필을 함께 확인한다. 메인 장면은 `Assets/Scenes/V2 Test Scene/sub.unity`를 로드한다. Editor Play Mode Start Scene은 Editor별 설정이다.
- `Tools/TableBuilder/Tables`의 XML을 빌드한 `Assets/Resources/Config` JSON을 Initialization의 각 Config Init이 읽는다. `ItemRegistry`의 품목 ID/인덱스가 건물/레시피/연구/월드/시작 품목의 연결 원본이다. 유체 ID는 `FluidDefinitionElement`에서 해석한다. 설정은 검증 뒤 한 번 게시하며 World 수명 동안 유지한다.
- TableBuilder와 `BuildingConfigLoader`는 [BuildingFeatureRules](../../Assets/Scripts/Config/BuildingFeatureRules.cs)로 작업 수, 작업 전력, 드론 충전과 벨트 조합을 검사한다. 제작/연구 입력 칸은 창고, 드론 정거장, 연료함과 공유할 수 없다. 원본 형식, 수치와 자원 참조 검사는 각 로더가 맡는다. 오류 사유와 함께 표시되는 위치 정보는 검증 경로에 따라 다르다. 팩 전용 제약은 `PackBuildings`에서 추가로 검사한다.
- `BuildingConfigInitSystem`은 `ItemConfigInitSystem` 뒤에 건물 정의와 건설 재료를 한 번 게시한다. 사전 등록된 설정이 있으면 기존 버퍼를 검증해 유지한다. 기본 JSON, 외부 팩, 사전 등록 모두 분배기와 합류기를 1×1 단독 기능으로 제한한다. [입고와 라우팅](../Systems/ItemLogistics.md)
- 설정별 필수 버퍼/중복/참조 오류는 게시 전에 검증한다. 중복/무효로 사전 등록된 원본은 보존하고 공통 Fatal을 기록한다. 재시도나 기본 설정 교체를 전제로 삼지 않는다. 수정 지점은 `Assets/Scripts/Systems/Initialization`과 `Assets/Scripts/Config`다.
- Baker는 프리팹 참조와 정적 식별/표시 데이터를 제공한다. Runtime Spawn이 위치, 소유권, 상태와 역할별 구성을 초기화한다. 건물/아이템/자원/드론 DB는 각각 하나이며 `PrefabDatabaseInitializationSystem`이 실제 로드된 DB와 필수 엔트리를 검증해 `PrefabDatabaseReady`를 게시한다. Ready와 설정 준비는 별도다. [게임 틱](Simulation.md)
- 검증한 프리팹 DB는 World 수명 동안 불변이다. 런타임 건물/아이템의 DB나 항목이 누락되면 해당 공개 경계에서 Fatal을 게시한다. 대체 프리팹은 없으며 원본과 요청은 각 소비 경로의 실패 규칙을 따른다.

## 생성과 주 시설

- 런타임 생성은 `RuntimePrefabLifecycleUtility.Instantiate`가 루트에 `PendingPrefabSceneDetach`를 기록한다. EndCommand/EndBuilding/EndSimulation의 공통 종료 시스템이 Playback 뒤 생존 루트와 LinkedEntityGroup을 수집해 SubScene 장면 소유 컴포넌트와 표식을 제거한다. 직접 배치/원본 프리팹은 기존 장면 수명을 유지한다. 파괴된 자식은 건너뛴다.
- 메뉴 보류가 끝나면 `InitialChunkLoadBootstrapSystem`과 `GameBootstrapInitializationSystem`이 새 게임 요청을 한 번 준비한다. `GameBootstrapApplySystem`은 (0,0)/Up에서 점유/같은 경계에 생성 예정인 주 시설/시작 품목 전체의 수용량을 검사한다. 주 시설과 지급, `GameBootstrapState`의 완료 기록은 같은 EndBuilding에 공개한다.
- 기존 유효 기록은 정합성을 확인한 뒤 재사용하고 재지급하지 않는다. 기록 없는 기존 주 시설, 잘못된 기록, 충돌/용량 실패는 원본과 자원을 보존하고 Fatal을 기록한다. 새 주 시설의 Power 참가는 다음 틱, 드론 출고는 EndBuilding 뒤 기존 수요/정거장 경로를 따른다.
- 시작 품목은 `StartingItemConfig`가 양수량과 유효 ID를 게시한다. 명시적 빈 목록도 유효하다. 주 시설은 드론 전용 슬롯을 갖춰야 한다. 일반 품목은 일반 슬롯에, 드론 품목은 전용 슬롯에만 넣는다. 드론 전용 슬롯이 부족하면 일반 슬롯이 남아 있어도 시작 품목을 지급하지 않고 Fatal을 기록한다.
- 불러오기는 별도 후보 World에서 복원/검증 후 공개하며 복원 ECB 뒤에도 같은 런타임 장면 분리 유틸리티를 사용한다. [게임 저장](../Systems/SaveLoad.md)
