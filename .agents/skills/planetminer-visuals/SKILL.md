---
name: planetminer-visuals
description: Planet Miner의 건물/아이템 이미지 교체, HUD와 메뉴 외형 수정, 실제 Unity Game View 화면 비교에 사용한다. Table 이미지 경로를 적용하고, 요청된 Play Mode에서 전후 화면을 확인한다.
---

# Planet Miner 그래픽/UI 작업

현재 체크아웃의 [AGENTS.md](../../../AGENTS.md)와 실제 소스/에셋 연결을 먼저 확인한다. 작업 범위는 요청에 따라 화면 검토, 시안 제작, 프로젝트 반영으로 정한다. 새 래스터 시안이 필요하면 ImageGen을 사용하고, 포함할 대상과 참고할 스타일을 구체적으로 적는다. 전후 화면 비교가 포함된 작업에서는 파일이나 Table을 수정하기 전에 기준 화면을 캡처한다.

## 건물과 아이템 이미지

1. 변경할 건물/아이템의 Table ID, 원본 XML 행, 연결된 프리팹과 현재 텍스처를 확인한다. 창고와 철광석 아이템의 재현 절차는 [화면 검수 시나리오](references/review-scenarios.md)를 읽는다.
2. 새 이미지로 연결을 바꾸는 경우 `Assets/Resources/Sprites`에 PNG를 배치하고 TableBuilder의 `BuildingDefinitions.xml` 또는 `ItemConfig.xml`에서 해당 행의 `textureResourcePath`를 수정한다. `Sprites/Building/StorageCargo`처럼 `Assets/Resources` 기준 경로를 사용하고 확장자는 생략한다. 같은 PNG 경로에서 그림을 갱신하는 작업은 기존 `.meta`를 보존하고 그 이미지를 공유하는 대상을 먼저 확인한다.
3. Unity Edit Mode에서 프로젝트 루트를 기준으로 [Sync-TableTextures.ps1](../../../Tools/Sync-TableTextures.ps1)을 한 번 실행한다.

   ```powershell
   .\Tools\Sync-TableTextures.ps1
   ```

   프로젝트의 `Tools/TableBuilder/` 이외 위치에서 생성기를 실행할 때는 `-TableBuilderRoot`를 지정한다. 경로 규칙은 [TableBuilder 사용법](../../../Tools/TableBuilder/README.md)을 따른다. 명령은 생성 JSON을 갱신하고 임포트한 뒤 변경된 머티리얼을 저장한다. 종료 상태와 저장 건수, 오류에 포함된 행 ID와 경로를 확인한다. 이미 생성한 JSON만 적용할 때는 Unity의 `Tools > Planet Miner > Apply Table Textures`를 사용한다.
4. 행 ID, 프리팹과 메시, 셀 점유, 방향, 기존 셰이더 설정을 유지한다. Build Validator가 연결 불일치를 보고하면 해당 Table 경로와 머티리얼을 확인하고 위 명령으로 다시 적용한다. 연결이 끊기거나 시간 초과가 발생하면 [AGENTS.md](../../../AGENTS.md)의 순서에 따라 기존 작업 상태를 확인하고 중복 제출을 방지한다.

## HUD와 메뉴

기존 UI Toolkit 화면, HUD 패널 설정과 구성 코드를 사용한다. UI 외형을 수정하면서 버튼의 동작, 선택/비활성 상태 의미, UI와 월드 사이의 입력 차단 계약을 유지한다. 대상의 포인터나 휠 차단을 확인해야 할 때는 [월드 입력과 카메라 명세](../../../Docs/Specifications/WorldInputAndCamera.md)를 읽는다. 요청된 화면과 상태를 기준으로 레이아웃과 스타일을 조정한다.

## 실제 화면 확인

Play Mode 검증이 요청에 포함된 경우 Unity CLI로 프로젝트 경로와 현재 Edit/Play 상태를 확인한다. `V2 Test Scene`에서 변경 전후의 장면, 실제 Game View 해상도, 카메라 위치와 줌, 대상 상태를 맞춘다. 캡처 명령의 출력 크기는 실제 Game View 해상도와 같은 값으로 지정한다. Game View를 PNG로 캡처한 뒤 이미지 도구로 직접 열어 가독성, 잘림, 위치, 셀 경계와 실제 표시 이미지를 비교한다. 깨진 부분이 있으면 범위 안에서 보정하고 새로 캡처한다.

검수용 변경과 적용할 결과를 기록한다. 테스트용 Table과 머티리얼을 사용했다면 원래 경로와 참조를 복원하고 확인한다. 결과에는 변경한 파일, 실제로 연 캡처 경로, 확인한 화면/조작, 막힌 검증을 구분해 적는다. Editor 연결이 되지 않으면 검증할 수 있는 파일과 Table 연결을 확인하고 실제 게임 화면은 미확인으로 보고한다.
