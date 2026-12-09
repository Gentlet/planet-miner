# TableBuilder 사용법

원본은 이 폴더의 [Tables](Tables) XML과 XSD다. Unity는 생성한 [설정 JSON](../../Assets/Resources/Config)을 초기화에서 읽는다. XML과 대응 산출물을 함께 관리한다.

## 전체 생성과 확인

저장소 루트에서 .NET 8 SDK가 있는 Windows 환경으로 실행한다.

```powershell
./Tools/TableBuilder/build-tables.bat
./Tools/TableBuilder/build-tables.bat --check
```

`--check`는 원본과 JSON 9개의 일치 여부를 검사한다. 스크립트의 성공/실패와 종료 코드를 확인한다. `Tools/TableBuilder`에서 직접 실행하려면 다음을 사용한다.

```powershell
dotnet run --project ./TableBuilder.csproj -- --all ./Tables '../../Assets/Resources/Config'
```

건물 정의/자재만 내보내는 도구 호출은 `dotnet run --project ./TableBuilder.csproj -- ./Tables/BuildingDefinitions.xml '../../Assets/Resources/Config/BuildingDefinitions.json'`이다. 사용자 지정 파일명에는 대응하는 `.BuildingConstructionMaterials.json`을 만든다. 레시피 제작처/연구 해금/취수기/유체를 함께 바꾸는 경우 `--all`로 연결된 설정을 함께 갱신한다.

## 원본 편집 기준

- ID는 구분 3자리 + 일련번호 5자리다. 110 건물, 120 아이템, 130 레시피, 140 연구, 150 바이옴, 160 유체. 기존 ID는 이름/순서와 독립적이다. 자재 행은 `buildingId + itemId`로 연결한다.
- `Features`가 설비 능력을 소유한다. 건물 표시/프리팹/재료는 BuildingId로 연결한다. `BootstrapOnly`는 주 시설 하나다. 레시피 제작에는 Crafting 건물, 연구 해금에는 정의의 요구 연구와 보상의 양방향 연결이 필요하다.
- 품목별 MaxStack을 기준으로 시작 지급품/제작 재료의 슬롯 수와 각 산출량을 검증한다. 연료/정거장/제작/유체/지하 기능의 값과 제한은 [도메인 계약](../../Docs/README.md)에서 찾는다.
- 소스와 스키마/참조 검사를 먼저 끝낸다. 검증 실패는 기존 JSON을 보존한다. 교체 실패는 먼저 교체한 파일의 복구를 시도하고 실패 시 백업 경로를 알린다. 실패 코드는 1, 인자 오류는 2다. 도구 회귀는 `Tests/Verify-TableBuilder.ps1`와 `Tests/Verify-GameConfigs.ps1`이다.

## 텍스처 적용

건물/아이템 `textureResourcePath`와 자원/유체원 `atlasResourcePath`는 `Assets/Resources` 기준으로 슬래시를 쓰고 확장자는 생략한다. 유체 대표 텍스처는 선택적이다. 리소스와 실제 프리팹을 대조한 뒤 대상 프로젝트를 Edit Mode로 열고 PowerShell 7에서 저장소 루트로 실행한다.

```powershell
./Tools/Sync-TableTextures.ps1
```

스크립트는 전체 생성 뒤 Unity 동기 임포트와 머티리얼 적용/저장을 확인한다. 기존 생성 JSON만 다시 적용할 때는 Unity 메뉴 `Tools > Planet Miner > Apply Table Textures`를 사용한다. 광물과 유체원은 아틀라스 중앙 칸 UV를 기본으로 저장한다. Player 빌드 검사는 저장된 참조를 읽어 검증한다. [시작 시스템](../../Docs/Architecture/Startup.md)

- 벨트의 `cornerTextureResourcePath`에는 V2 SubScene의 별도 코너 머티리얼과 시계 방향 코너 메시가 필요하다. 경로를 비우면 텍스처를 지우고 다음 베이킹에서 코너 등록도 빠진다. 같은 프리팹을 쓰는 건물 ID는 코너 경로/머티리얼/메시를 일치시킨다.

### 자원 아틀라스

`ResourceTileAtlasPostprocessor`는 `Assets/Resources/Sprites/Resource` 아래 `Tiles/<자원>`을 읽어 `Atlases/<자원>.png`를 만든다. 160×160 `Surface.png`가 있으면 우선 사용해 연결형 47칸(1024×1024)을 만들고, 없으면 Center/Edge/Corner의 4×4 아틀라스(672×672)를 만든다. 입력 누락/크기 오류나 원본 폴더 제거 시 마지막 결과를 보존하며 정상 교체에도 기존 `.meta` GUID를 유지한다. [표시 동작](../../Docs/Systems/World.md#원본과-표시)
