# 화면 검수 시나리오

## 창고와 철광석 아이템

2026-11-23에 저장된 `V2 Test Scene`에서 시작해 Editor Game View 전후와 Windows Development Player 화면을 확인한 사례다. 창고와 아이템의 게임 ID를 유지하면서 Table의 이미지 연결만 교체했다. 아래 표의 원본 경로는 현재 Table에서 같은 절차를 다시 실행할 때의 시작값이다.

| 대상 | 고정할 값 | 원본 경로 | 교체 확인에 사용한 경로 |
| --- | --- | --- | --- |
| 창고 | `BuildingId 11000004`, `DirectionEnum.Up` | `Sprites/Building/StorageCargo` | `Sprites/Building/belt` |
| 철광석 아이템 | `ItemId 12000001`, `ItemTypeEnum.Iron_Ore` | `Sprites/Item/Iron_Ore Item` | `Sprites/Item/Coal Item` |

1. `V2 Test Scene`에서 Play Mode에 들어가 시작 화면의 새 게임 흐름으로 초기화한다. `GameBootstrapState`와 주 시설이 준비되면 다음 단계로 간다. 각 비교 캡처는 같은 새 게임 조건에서 시작한다.
2. 같은 화면을 재현할 때는 주 시설의 `GridPosition`을 기준으로 창고를 `+(4, 0)`, 철광석 월드 아이템을 `+(5, 0)`에 놓는다. Camera의 Z를 유지하고 X/Y를 주 시설 원점에 `(3.25, 0.5)`를 더한 위치로 맞춘 뒤 `orthographicSize`를 `3.5`로 설정한다. 아래는 준비가 끝난 테스트 Play World에서 Unity CLI의 `script eval --file`로 사용할 수 있는 샘플이다.

   ```csharp
   using System;
   using Unity.Entities;
   using Unity.Mathematics;
   using UnityEngine;

   var world = World.DefaultGameObjectInjectionWorld;
   if (world == null)
       throw new InvalidOperationException("Wait for the new-game World.");

   var manager = world.EntityManager;
   int2 origin;
   using (var bootstrap = manager.CreateEntityQuery(ComponentType.ReadOnly<GameBootstrapState>()))
   {
       if (bootstrap.CalculateEntityCount() != 1)
           throw new InvalidOperationException("Wait for game bootstrap.");
       var main = bootstrap.GetSingleton<GameBootstrapState>().MainFacility;
       origin = manager.GetComponentData<GridPosition>(main).Value;
   }

   var camera = Camera.main;
   if (camera == null)
       throw new InvalidOperationException("The V2 main camera is unavailable.");

   var storage = manager.CreateEntity(typeof(SpawnBuildingRequest));
   manager.SetComponentData(storage, new SpawnBuildingRequest(11000004, origin + new int2(4, 0)));
   var ore = manager.CreateEntity(typeof(SpawnItemRequest));
   manager.SetComponentData(ore, new SpawnItemRequest(ItemTypeEnum.Iron_Ore, origin + new int2(5, 0)));

   camera.transform.position = new Vector3(origin.x + 3.25f, origin.y + 0.5f, camera.transform.position.z);
   camera.orthographicSize = 3.5f;
   return "Storage and iron ore requested.";
   ```

3. Game View의 실제 해상도를 1920×1080으로 설정한다. 요청이 처리되고 두 대상이 보이는 프레임에서 같은 크기로 캡처한다. 아래 명령의 `--width`와 `--height`는 PNG 출력 크기이며, Game View 해상도는 캡처 전에 확인한다. `$unityCli`와 `$projectPath`는 [AGENTS.md](../../../../AGENTS.md)에 따라 확인한 Unity CLI와 대상 프로젝트의 절대 경로를 사용한다. 실행마다 새 캡처 폴더를 만들고 앞뒤 PNG를 같은 폴더에 저장한다.

   ```powershell
   $captureDirectory = Join-Path $projectPath ("Logs/Codex/VisualReview/" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
   New-Item -ItemType Directory -Path $captureDirectory | Out-Null
   & $unityCli command capture game_view --source screen --width 1920 --height 1080 --output-path (Join-Path $captureDirectory 'before.png') --project-path $projectPath --format json
   ```

4. Play Mode를 종료하고 Table 경로를 바꾼 뒤 [적용 도구](../../../../Tools/Sync-TableTextures.ps1)를 실행한다. 같은 Play 상태를 재현해 `after.png`를 캡처한다. 두 PNG를 직접 열어 창고와 아이템의 그림, 위치와 크기, 주변 오브젝트와의 겹침을 비교한다.
5. 임시 교체 시나리오였다면 Play Mode 종료 후 원본 Table과 머티리얼 연결을 복원한다. 실제 Player 확인이 요청되면 패키징된 빌드를 실행해 같은 대상을 캡처하고, Editor Play와 Player 결과를 각각 남긴다. 이전 실행의 검증용 Windows Development Player에서는 1280×720 화면을 확인했다.

이전 캡처는 이 PC의 `Logs/Codex/TableTextureVisual/`에 보관되어 있다. 새 작업에서는 그 캡처의 비교 조건을 참고하고, 현재 빌드/에셋을 다시 캡처한다.

## 건설 선택 바의 외형 수정

HUD 검수에 사용하는 기본 상태다. 새 게임을 시작해 건설 선택 바의 기본 상태와 버튼 선택 상태를 같은 해상도로 캡처한다. [HUD 패널 설정](<../../../../Assets/UI Toolkit/V2HudPanelSettings.asset>)의 기준 해상도를 확인하고, 글자 잘림, 버튼 간격, 선택 표시를 비교한다. 입력 검수도 요청됐다면 UI 위 클릭/휠이 월드에 전달되는지 별도로 확인해 결과를 적는다.
