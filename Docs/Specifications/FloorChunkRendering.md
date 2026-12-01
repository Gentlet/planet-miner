# 청크 바닥 렌더링

V2 메인 장면의 Main Camera가 바닥 텍스처를 청크 메시 위에 표시한다. `V2FloorBiomePreview`는 Inspector에서 켤 수 있는 진단 표시로 유지하며 기본은 비활성이다.

`FloorChunkRenderController`는 입력 반영 뒤 LateUpdate에서 카메라 시야와 사방 1청크 여유를 계산한다. 기존 `CameraChunkLoadUtility`의 셀 중심/음수 좌표/완전 청크 범위를 사용하고, `GeneratedChunkTracker.Map`에 확정된 청크만 선택한다. `Map`의 Writer와 Native 집합 해제는 `ChunkLoadCommandSystem`이 맡는다. 카메라와 바닥은 같은 메인 스레드에서 읽으며 생성 완료 이력이나 점유 상태를 게시하지 않는다. 완료는 기존 EndCommand의 자원 생성/완료 알림 뒤 다음 Command에서 확정된다.

표시가 필요한 청크는 시야 중심 거리, Y, X 순으로 프레임당 `GameConstants.MaxFloorChunkBuildsPerFrame`(4)개까지 만든다. 범위나 완료 수가 바뀔 때만 후보를 다시 모으고, 시야가 넓을 때는 사각형과 완료 집합 중 더 작은 쪽을 순회한다. 후보는 화면에 아직 표시하지 않은 좌표만 담는 렌더 자료다. 초기 로드나 카메라 요청 상한과 바닥 메시 상한은 각각 적용한다.

청크당 객체 하나와 메시 하나를 만든다. `FloorChunkMeshBuilder`는 16×16셀을 그릴 때 17×17개의 월드 꼭짓점에서 `FloorBiomeSampler.SampleRegionBiome`을 읽는다. 각 셀은 사각형 하나다. UV0은 셀 좌표이고 UV1/UV2는 왼쪽 아래/오른쪽 아래/오른쪽 위/왼쪽 위의 텍스처 변형 시작 인덱스와 개수다. 사각형을 구성하는 두 삼각형은 같은 네 꼭짓점 정보를 읽는다.

`FloorBiome.shader`는 셀 좌표로 네 꼭짓점의 양선형 가중치를 계산해 같은 바이옴의 값을 합한다. 가중치의 4제곱과 작은 월드 좌표 노이즈를 적용하고 정규화해 좁은 경계에만 두 무늬가 섞이게 한다. 세 종류와 네 종류가 만나는 셀도 이 계산을 사용한다. 대각선 배치의 중앙은 Table에서 먼저 오는 바이옴이 연결되며, 이 보정은 셀의 네 변에서 0이다. 공유하는 변은 두 끝점과 월드 좌표가 같으므로 양쪽 청크가 같은 바이옴 비율과 텍스처를 그린다.

제품 설정은 잔디 `15000001`에 `GroundGrass` 계열, 모래 `15000002`에 `GroundDirt` 계열, 붉은 흙 `15000004`에 `GroundTransition01`~`03`을 연결한다. 검은흙 `15000003`은 생성 목록에서 제외했고 `GroundBlack` 원본은 보관한다. `FloorBiomeTextures`는 등록된 변형 9장을 공통 128×128 RGBA 텍스처 배열로 변환한다. 셰이더는 각 월드 영역의 변형을 Table 가중치와 시드로 고르고 이웃 영역과 만나는 곳에서 변형을 섞는다. 깊이와 정렬은 건물/자원/작업 표시 뒤에 둔다. 기존 `floor.cornerTiles`와 셀 단위 전이 데이터의 로드 계약은 유지한다. 제품 바닥은 바이옴별 변형만 사용하고, `V2FloorBiomePreview`의 진단 색상은 기존 셀 단위 전이 선택을 사용한다.

범위를 벗어나면 해당 바닥 객체와 메시를 해제한다. 재진입 시 같은 설정과 좌표에서 다시 구성한다. 공유 머티리얼과 텍스처 배열/변형 구간 텍스처는 World 수명 동안 재사용한다. World 교체/종료 또는 컨트롤러 비활성화 시 메시를 먼저 해제한 뒤 공유 리소스를 정리한다. Sprite 원본과 직렬화한 머티리얼 에셋은 빌려 사용한다.

설정 로더는 누락 Sprite로 설정 게시를 실패 처리한다. 표시 준비에서 머티리얼, 텍스처 형식 또는 바이옴 Sprite를 사용할 수 없으면 해당 World의 바닥 표시 오류를 한 번 기록하고 소유한 리소스를 정리한다. World 교체나 컨트롤러 재활성화가 표시 준비를 다시 시작한다.

검증은 통제한 카메라/World에서 구성된 메시, 렌더 수명 및 생성 완료 상태 소비를 확인한다. 저장 장면 연결과 초기 자동 검증은 [Task 문서](../architecture%20v2%20plan/V2%20Transition%20History.md)에 기록한다. 꼭짓점 경계 타일 도입 전 C2-10 Editor Play에서 화면비 변경, 청크 경계와 건물·자원 정렬, 시야 복귀 시 바닥 재표시를 확인했다. [당시 C2 실행 기록](../architecture%20v2%20plan/V2%20Editor%20Play%20Results.md)

Sprite 기반 렌더러에 네 바이옴을 추가했을 때의 검증은 EditMode 28/28건과 TableBuilder의 JSON 생성물 9개 일치였다. [이전 렌더러 EditMode 결과](../../Logs/Codex/FourFloorBiomes/OriginalFinal.json)

검은흙을 제외하기 전 공통 마스크 렌더러는 Unity 6000.6.8f1에서 관련 EditMode 28/28건을 통과했다. 렌더링 테스트는 당시 네 바이옴의 배열 구간, 음수 청크 공유 변의 바이옴, 재진입 시 메시 데이터, World 교체 시 공유 리소스 해제를 확인했다. [EditMode 결과](../../Logs/Codex/FloorBoundaryMask/verified-editmode.json)

같은 네 바이옴 구성의 V2 새 게임 시드 1을 Direct3D12 Play Mode에서 확인했다. 모래/검은흙 경계와 잔디/모래/검은흙 교차부를 관찰했다. 모래/검은흙 경계의 청크 두 개는 공유 변의 16셀에서 꼭짓점 데이터가 일치했다. 카메라가 시야를 벗어나 표시가 해제된 뒤 복귀하면 두 메시가 다시 생성됐고 전후 카메라 PNG가 일치했다. 콘솔 오류와 바닥 셰이더 진단은 없었다. [Game View](../../Logs/Codex/FloorBoundaryMask/after-game-view.png) / [청크 재진입 기록](../../Logs/Codex/FloorBoundaryMask/seam-after-reentry.txt)

현재 세 바이옴 구성은 TableBuilder 생성물 9개 일치와 관련 EditMode 27/27건으로 확인했다. V2 새 게임 시드 1의 Play Mode에서는 잔디/모래/붉은 흙 교차부를 촬영했고, 게시된 바이옴 3개와 바닥 배열 9장에 검은흙이 포함되지 않는 것을 확인했다. [EditMode 결과](../../Logs/Codex/DisableBlackFloorBiome/editmode-ready.json) / [Play Mode 화면](../../Logs/Codex/DisableBlackFloorBiome/three-biomes.png) / [Play Mode 기록](../../Logs/Codex/DisableBlackFloorBiome/play-result.txt)
