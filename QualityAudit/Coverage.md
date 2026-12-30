# 실행 경로와 검수 공백

[요약](README.md) / [개별 판정](Findings.md) / [실행별 근거](Verification.md) / [전체 시스템](Systems.md) / [실제 테스트](Cases.md)

## 범위 산정

`Assets/Scripts` 417개 C# 파일에서 구체 시스템/그룹/ECB 134개를 수집했다. `SessionAAuditTests.RecordDefaultWorldOrder`가 Game World에 기본 시스템을 넣고 각 루트 그룹을 정렬해 프로젝트 어셈블리의 자식들을 재귀 순회했다. 131개가 관측됐다. 실제 베이킹용 3개는 런타임 목록에서 제외된다. `probe2`와 `probe3` 관측 파일의 SHA-256이 같다. 등록 부모와 관측된 형제의 OrderFirst/기본/OrderLast 순서, 양쪽이 관측된 before/after 79건에서 차이 0건이었다. 패키지의 SceneSystemGroup/EntitiesGraphicsSystem을 향한 네 참조는 비교 대상 밖이다. 그룹이 비활성화되거나 쿼리가 비면 해당 프레임의 본문이 실행되지 않을 수 있다.

[시스템 원장](Systems.md)의 순번이 아래 표의 키다. 순서 제약이 없는 형제의 상대 순서는 이번 관측값이다. J/F/E와 R/W는 검토 후보를 찾는 정규식 지표다. 조건부 분기/별도 Job/유틸리티 내부 접근, 부분 클래스와 간접 호출 전체에 대한 정적 증명은 없다. 소스 전체 명세화와 직접 호출 추적의 깊이를 구분했다. 원장에 나타나지 않는 MonoBehaviour, UI, 저장과 구성도 표에 넣었다. 코드 위치는 `Assets/Scripts` 기준이다.

|관측 순번 / 영역|주요 Writer → Reader / 이번에 대조한 내용|실행 근거와 남은 공백|
|---|---|---|
|Baking / Authoring|프리팹과 SubScene 데이터 → 초기화/런타임 인스턴스, 장면 소유권 분리|Phase1/7 Authoring, RuntimePrefabLifetime, 실제 V2 로드. 전 플랫폼 재베이크, 에셋별 수동 외관 미검증|
|1–14 / 시작과 콘텐츠|ContentCatalog → 아이템/건물/레시피/연구/월드/프리팹 DB → 부트스트랩. 팩 키/외부 설정 경계|ContentCatalog, LocalContent, Pack 계열, GameBootstrap, ModSelection, A06. 임시 팩/슬롯 교체는 ModSelectionTests 86-99,226-282에서 실행. 실제 설치본과 외부 프로세스 경합 미검증|
|15–25 / 실행 게이트와 Command|세션 게이트/Ready/오류/필수 설정 → 요청 소비 → EndCommand. 설정 재적용, 중복 청크, 설치/취소/철거 순서|Phase4/5/7, A02/A04, 동일 청크 32회. 복수 플레이어 입력/네트워크 동기화 가정 없음|
|26–35 / 준비|공급 초기화, 연구/충전/채굴/펌프/제작 작업과 관측, 수집 후보 → 건물 수요|ResearchProduction, DroneCharging, Phase4/5, FluidLogistics. 수천 종류의 혼합 팩 부하 미검증|
|36–47 / 전력|연결/공급 결정 → 망 유지권과 예산 → 실제 공급/망 적용 → EndPower|Phase8PowerContract 8, Topology 59. 단절/합류 대규모 동적 반복과 최악 시간 미측정|
|48–67 / 건물 후보와 경합|생산품/재고 출고, 합류/분기, 저장/유체/도착 예약, 벨트/지하 이동 계획|Phase6BeltDestinationReservation 47, UndergroundTransport 13, FluidLogistics 26. 모든 막힌 순환망의 진행성은 미증명|
|68–88 / 건물 실행과 정산|광물/제작/연구/실물/건물/공사 Apply → EndBuilding에서 구조 게시와 유체망 정산|Phase5CrafterExecution 16, ResearchFullPipeline 5, Phase7ConstructionCancel 3, A02/A04/A05/A08. 다중 완공/설정/취소/자동 저장 동시 조합은 일부|
|89–104 / 드론 계획과 예약|망/비행/작업/이관/행동/이송/자동화 → 작업자/예약/귀환/정거장 자격|DroneTaskScheduling 62, StationDemolition 33, A06/A07. 팩 정거장 실 배치부터 대체 경유와 취소까지 연속 플레이 미검증|
|105–117 / 드론 실행과 공개|운송/이동/이관/충전/작업 실행 → 망/수명/이동/배정/정거장 반영|DroneItemTransfer 54, Cancellation 17, Retargeting 21, Return 47, 추가 운송 2회, cargo1 운반 중 저장/복원 후 완공과 취소. 장시간 비행 중 메뉴 저장과 강제 종료 미검증|
|118–127 / Commit과 동기화|EndSimulation Playback → 여섯 인덱스와 Fence → 불변식 → 완료 콜백|SpatialIndexRefactor 12, DroneFullPipeline 12, A09와 실제 Play. 모든 별칭의 동시 접근과 비진단 Player 미검증|
|128–131 / 표현 및 UI|배관/자원 타일/요청 결과/모서리 갱신, 카메라와 HUD의 월드 읽기|ResourceTilePresentation 21, FloorChunkRendering 7, SimulationOverview 19, CameraChunkLoading 14. 셰이더, 배율, 화면 밖, GPU 비용 미측정|
|별도 입력/메뉴|Input System → 차단/프레임 → 건설/정보/메뉴 → ECS 요청. 등록/해제 및 World 교체|WorldInputPipeline 23, ConstructionTool 23, BuildingInfoInteraction 19, A01/A03/A05/A10, scene2. 물리 클릭/포커스 전환과 실제 프로필 미사용|
|별도 저장/복원|완료 틱 원본 → 스냅샷 → 컨테이너/슬롯 → 후보 검증 → 활성 교체|ContentCompatibility 3, ContentSaveCompatibility 2, GameSessionStartView 8, A04/A08–10, slot2, cargo1, scene2. 디스크 고갈/전원 손실/다른 프로세스의 실제 동시 쓰기 미실행|

## 소유권, 동기화와 수명

- `Phases/GameSimulationGroup.cs:24-68`에서 초기 설정/세션 보류/중단 오류가 그룹 전체를 막는다. Command, Preparation, Power, Building, Drone, Commit, Synchronization 순이다. Power의 `EndPowerEntityCommandBufferSystem.cs:10-22`은 검증 소유자의 Job 완료 후 실패 범위를 RemainingDomains로 게시한다. `FatalGuardedSimulationGroup`이 Building과 Drone을 막을 수 있다. 그룹이 호출한 완료 이벤트만 보고 저장 성공을 가정하면 안 된다. `Input/GameSessionStartView.cs:849-872`도 Fatal을 확인한다.
- `Systems/Buildings/Decision/BeltMovementDecisionSystem.cs:83-85`는 벨트/건물/아이템 맵에 Reader를 등록하고 Execution 60-61은 벨트/건물에 등록한다. `GroundCollectionPreparationSystem.cs:28-46`은 두 맵의 읽기 의존성과 ECS Dependency를 결합하고 임시 보호 목록을 scan 후 해제한다. 금번 조사에서 이 구간의 선행 Writer 누락은 발견되지 않았다.
- `Systems/Synchronization/BuildingSpatialSyncSystem.cs:51,63-136,175`은 재사용 가능 여부를 먼저 검사하고, 빈 맵 Clear도 게시한다. 확장 시 기존 접근을 완료하고 Clear와 ECS 의존성을 Populate 전에 합친다. Item/Belt/Resource/DroneStation/PowerGridConnection 동기화 소유자도 OnDestroy의 Fence 완료와 맵 해제를 확인했다. `ChunkLoadCommandSystem.cs:33-43`은 완료/대기 집합을 해제한다. Job 예약 완료와 실제 읽을 수 있는 시점은 구분해야 한다. `GameWorldCapture.cs:11-15`는 추적 Job을 완료하고 원본을 복사한다.
- `Systems/Items/StateApply/ItemLifecycleApplySystem.cs:109`은 삭제 Job을 ECB 생산자로 등록한다. `DroneStationNetworkDecisionSystem.cs:30-51`은 단일 망 Job 뒤 TempJob 리스트 3개의 Dispose 핸들을 합치고 생산자를 등록한다. `Common/RuntimePrefabEntityCommandBufferSystem.cs:14-18`은 Playback 뒤 인스턴스의 장면 귀속을 분리한다. `EndBuildingEntityCommandBufferSystem.cs:21-25`에서 이어서 유체 연결을 정산한다. 맵은 동기화 단계까지 이전 상태일 수 있다.
- `Docs/Architecture/Simulation.md:15-28`과 `EcsData.md:5-18`을 기준으로 새 완공은 같은 틱 Drone에 공개하며 건물 자체 작업은 다음 틱으로 넘긴다. 드론 마지막 배달로 같은 틱에 완공을 다시 실행하지 않는다. A04의 보류 명령을 해결하려고 Command를 재진입시키면 이 계약을 깬다. A06은 선택과 실행 자격의 불일치이며 맵을 더 일찍 공개해도 충전 기능은 생기지 않는다.

## 구조와 성능 후보

아래는 별도 표시가 없으면 정적 위험이다. P2는 큰 월드에서 우선 계측, P3는 정리 후보를 뜻한다. 각 후보의 영향을 분리하려면 같은 시드/배치/요청 추적에서 변경 전후 상태를 대조해야 한다. 관측한 ECS 시간으로 개별 시스템 병목을 확정하지 않았다.

|후보 / 위치|발생 조건과 영향|확인 방법 / 개선 방향과 주의|
|---|---|---|
|R1 P2 / `PowerGridTopologyReservationSystem.cs:20-52,99-175`, `PowerGridConnectionDecisionSystem.cs:131-152`, `DroneStationNetworkDecisionSystem.cs:30-50,105-122`|전신주 P개와 정거장 S개의 쌍 탐색, 대상 B개에 대해 전신주 순회. 전신주 1,000개면 쌍 검사만 499,500회다. 정거장 연결 성분은 단일 Job이다.|고정/한 개 삭제/절반 분리로 나눠 Job과 동기 대기를 측정한다. 공간 후보와 변경 버전을 검토하되 대표/동률/분리 후 기존 망 소유권과 그 틱의 공급 기준을 보존한다.|
|R2 P2 / `Systems/Buildings/StateApply/FluidNetworkPublication.cs:56-132`|설정이 있으면 매 EndBuilding에 건물 목록, 면과 지하 인덱스 사전, 연결과 배열을 준비하고 나서 MatchesTopology를 검사한다. 불변 배관도 관리 할당과 순회 비용이 있다.|빈 망/고정 장거리/매 틱 한 면 복구로 GC.Alloc과 메인 스레드 시간을 분리한다. 구조와 잔량 갱신을 분리하고 캐시를 World별로 소유한다. 선호 유체/비활성/지하 쌍/연결 복구 무효화를 보존한다.|
|R3 P2 / `Systems/Presentation/ResourceTilePresentationSystem.cs:72-117`, `MinerExecutionSystem.cs:124-131`|ResourceNode 수량 쓰기나 MaterialMeshInfo 구성 순서 변경, 의존성 미완료 시 전체 자원 선택 Job이 다시 예약될 수 있다.|광맥 모양을 고정하고 채굴 수량만 바꾸거나 다른 렌더러를 추가해 실행 개수를 측정한다. 자원 외관과 이웃 연결 변경 범위를 분리한다. 고갈/재생성/시드/링크 변화는 갱신한다.|
|R4 P3 / `Camera/CameraChunkLoadController.cs:76-139`|시야가 64청크를 넘으면 완료 빠른 검사를 건너뛴다. 모두 완료된 경우 제출 수가 증가하지 않아 LateUpdate마다 후보를 소진하고 집합을 비울 수 있다.|고정된 8×8과 9×8 완료 영역을 비교한다. 실제 줌과 해상도에서 노출 여부 확인 후 범위/생성 버전 캐시 또는 탐색 예산을 둔다. 월드 교체와 대기 취소를 무효화 조건에 넣는다.|
|R5 P3 / `PowerGridConnectionSyncSystem.cs:20-62`, `Input/WorldPowerOverlayView.cs:202`|Persistent 맵을 매번 재작성하나 게임 코드에서 검색한 직접 Reader가 없다. 오버레이는 원본을 읽고 SpatialIndexRefactorTests와 Phase8PowerTopologyTests는 맵 계약에 의존한다.|빈 공장과 대규모 전력망에서 비용 계측 후 공개 확장 계약/외부 접근을 확인한다. 유지 시 변경 감지, 폐기 시 문서/테스트와 함께 결정한다. 이번 검수에서 삭제하지 않았다.|
|R6 P3 / `Systems/Initialization/BuildingConfigLoadSystem.cs:11-23,34`|LoadSystem은 게시를 기다렸다 자신을 끈다. 같은 파일의 InitSystem이 실제 게시자다. 새 개발자가 변경 위치나 책임을 오인할 수 있다.|관측 순번 9/10과 외부 순서 참조를 대조하고 호환 진입점이 필요하면 명칭/이유를 명시한다. 런타임 비용은 작다.|
|R7 P2 / `Input/GameSessionStartView.cs:470-557,644-669,840-887,1173-1175,1312`|슬롯 상태, 읽기 가능, 덮어쓰기 자격, 팩 불일치, 비동기 준비와 화면 전환을 여러 함수가 나눠 갱신한다. A10처럼 파일이 읽혀도 복원에는 실패할 수 있다.|결과/식별/재시도 사유에서 버튼 상태를 계산하고 상태 전이표로 검사한다. 단순 전달 함수를 늘리면 상태 변경 추적 비용만 커진다. 기존 화면/세션 수명은 유지한다.|
|R8 P2 / `DroneTaskDecisionSystem.cs:991-1206`, `DroneSchedulingUtility.cs:107-121`, A06/A07|작업 생성, 회수 종류, 망 접근과 이관 자격이 여러 작은 도우미/대형 결정 시스템에 흩어진다. 각 함수가 비슷한 적격성을 다르게 해석할 수 있다.|일반 수납/전용 수납/충전/회수별 자격과 거부 이유를 하나의 표로 검증하고 같은 의미만 공유한다. 예약 후 실제 상태 재검증은 유지한다.|
|R9 P3 / `ResourceGenerationCommandSystem.cs:37-103`, `Validation/WorldInvariantValidationSystem.cs:929-970`|구성 누락/잘못된 Transform/미해결 프리팹은 조용히 반환할 수 있고 불변식 파일 기록 실패는 Debug.WriteLine에만 남는다. 초기 준비 대기와 반복 실패를 구별하기 어렵다.|준비 후 고장 주입과 격리 로그 쓰기 실패로 확인한다. 원인별 최초 진단과 누적 수를 남기고 매 틱 로깅은 피한다. 정상 로더가 차단하는 구성도 있어 실제 무한 대기 미확인이다.|
|R10 P3 / `Saving/GameWorldCapture.cs:11-69`, `GameSaveSlot.cs:107-164`|원본 동기 완료와 임시 배열/사전 복사는 완료 틱에서 하고 슬롯 작업은 전역 세마포어로 직렬화한다. 큰 월드에서 저장 클릭 후 한 프레임 긴 정지가 가능하다.|월드 규모별로 Capture와 압축/디스크 시간을 분리한다. 라이브 버퍼를 작업 스레드로 넘기지 않는다. slot2의 경합 성공은 지연 예산의 증거가 아니다.|

## M1 / P2 조사 필요 / Editor 종료 경고

`baseline.log:78124,78153-78332`의 preview scene 미종료 2개와 10개 할당 스택 묶음 합계 24건을 따로 집계했다. 22건은 Entities의 `SerializeUtility.BeginDeserializeWorld:983 → AsyncLoadSceneOperation.UpdateAsync:318` 경로다. 나머지는 ECB 구조 변경과 시작 게이트 생성(78225, 78261 부근)이다. `modOnly.log:810,826`은 preview 2/Persistent 24, `scene2.log:685,701`은 2/8이었다. 단순 설정 noScene은 두 문구 모두 없었다. 후보 초기화를 1~4회씩 진행하다 폐기하는 16회 시험은 이전 기본 World를 유지했고 `release1.log:608`에는 preview 2가 남았다. 같은 실행에서 별도 Persistent 수량 문구는 없었다. 경고의 유무만으로 해제량을 비교할 수 없다.

`Saving/GameLoadWorldPreparation.cs:43-46,137-140`은 실패/폐기 때 World를 해제한다. `Library/PackageCache/com.unity.entities@148c4b280981`의 `SceneSectionStreamingSystem.cs:206-215`는 진행 작업 Dispose를 호출한다. `AsyncLoadSceneOperation.cs:318-332`에서 데이터를 할당한 뒤 WaitingForUnityObjectReferencesLoad에 들어갈 수 있는데 91-111의 FreeJob 예약 조건에 이 상태가 빠진다. 그 순간 폐기했다는 기록은 없다. 게임의 맵 누수, 패키지 단독 원인, 장시간 Player 증가율은 모두 미확인이다.

권장 검증은 동일 SubScene을 준비 전/참조 대기/Ready/활성 전환 후 각각 폐기하고 World별 작업 상태와 완료 후 할당 생존량을 반복 측정하는 것이다. Editor 종료 전 경고와 실행 중 증가량을 분리한다. 사용자 Jobs 설정 변경이나 패키지 패치는 하지 않았다.

## 반박과 기각

- **수집기 회전으로 범위가 어긋난다** / `Config/PackBehaviorLoader.cs:24-29`의 기능 조합, `BuildingConfigComponents.cs:40-43`의 방향 대상, `BuildingLifecycleUtility.cs:149-160`과 `GroundCollectionPreparationSystem.cs:115-131`을 다시 연결했다. 해당 조합에서 회전 전제가 성립하지 않아 기각했다.
- **기본 World 순서가 무효다** / 축소한 드론 fixture의 UpdateBefore 경고는 `DroneStationDemolitionTests.cs:36-69`에서 BuildingPowerDemandPreparationSystem을 포함하지 않아 발생한다. 기본 등록에서는 29가 35보다 앞선다. 축소 시험으로 전력 도메인까지 검증했다고 볼 수 없다.
- **같은 ID 명령은 모두 오류다** / 직접 재적용의 입고 보류는 기존 명시적 테스트가 요구한다. A02는 복사 UX와 선결제 손실로 제한했다.
- **모든 저장이 잘못된다 / 실패 후 기존 슬롯이 소실된다** / 실제 scene2, 반복 복원과 slot2는 정상이다. A04는 보존을 위한 거절, A08/A09는 의도적으로 잘못 만든 의미 상태, A10은 재시도 UI다.
- **재확인이 영구 불가하거나 모든 타 망 철거가 막힌다** / A05의 두 번째 확인과 A07의 빈 대조군은 성공했다. A06의 상태 전이와 팩 로딩은 별도 시험이다. 무한 정체나 실제 기본 콘텐츠 결함으로 합치지 않았다.
- **Editor 종료 경고 때문에 일반 플레이에서 24개씩 샌다** / 스택은 할당 위치만 알려 주며 실행별 수량도 다르다. M1으로 남겼다.
