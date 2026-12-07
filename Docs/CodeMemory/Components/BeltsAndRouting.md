# 벨트·분배·합류 컴포넌트

[전체 색인](README.md) · [아이템·보관](ItemsAndStorage.md) · 최초 조사 2026-10-03 · 2026-10-06 도메인 분리·드론 인계 계약 대조

2026-10-04 공사 운송 제거에 따른 BeltMovementState Writer 설명을 갱신했다.

벨트 이동과 라우팅 계약은 소스의 생성 경로, 쿼리, Job 본문을 대조했다. 공간 인덱스와 Fence 자체는 전체 색인의 공간 문서에서 다룬다.

직선과 코너에서 아이템은 앞 벨트와 공유하는 경계로 들어와 타일 중심을 거쳐 출구로 간다. 뒤쪽 직진 벨트, 출고 건물, 분배기 또는 이 벨트를 실제 출력으로 선택한 합류기가 있으면 뒤쪽 입구를 사용한다. 측면 유입만 하나 있으면 코너로 연결한다. 연결되지 않은 측면 벨트는 입구가 다시 열릴 때를 위해 경계에서 한 아이템 간격만큼 떨어져 기다린다. 대면한 벨트는 인계하지 않으며 양쪽 선두의 중심 간격을 유지한다. 다음 칸이 비활성 지하 끝이면 방향과 표면 실물은 물리 인덱스에서 읽어 정지 거리를 계산한다. 운송 자격 조회는 계속 해당 끝을 제외한다.

일반 벨트 이동은 아이템의 `BeltMovementState` → BuildingDecision의 `BeltMovementDecision` → BuildingExecution의 진행도·격자·시각 위치 갱신으로 이어진다. Splitter/Merger는 건물의 영속 RoutingState를 읽어 Decision을 만들고 Reservation이 목적지 경합을 정리한 뒤 **BuildingStateApply의 `RoutingApplySystem`**이 실제 전달과 커서 갱신을 한다. 현재 `RoutingTransferDecision` 선언도 이 StateApply 소비 경계를 설명한다.

`BeltDestinationReservationSystem`의 후보는 건물 출고와 Routing 전달이다. 일반 `BeltMovementDecision`은 이 예약을 거치지 않는다. 셀과 벨트 Entity는 Synchronization의 Belt 맵으로 찾고, 방향에 의존하는 입출고·라우팅·이동은 EndCommand 회전이 반영된 해당 Entity의 Direction을 읽는다. 실제 진입 가능 경계 계산에는 건물 점유와 출력 역할을 읽고 Building 맵 Reader를 해당 Fence에 등록한다. 아이템 공간 조회에는 Item 맵과 Fence를 사용하며 실제 이동·출고·Routing 이후의 공간 위치는 다음 Synchronization에서 다시 등록한다. [일반 이동](../../../Assets/Scripts/Systems/Buildings/Decision/BeltMovementDecisionSystem.cs), [Execution](../../../Assets/Scripts/Systems/Buildings/Execution/BeltMovementExecutionSystem.cs), [예약 후보](../../../Assets/Scripts/Systems/Buildings/Reservation/BeltDestinationReservationSystem.cs), [Routing 반영](../../../Assets/Scripts/Systems/Buildings/StateApply/RoutingApplySystem.cs).

2026-10-04 철거가 Command에서 승인되면 EndCommand에 PendingBuildingDemolition이 게시된다. Belt Movement Decision은 현재 철거 벨트 위의 이동을 멈춘다. 다음 벨트가 철거 대기 상태이고 대면하지 않으면 타일 경계와 그 칸에 남은 아이템의 최소 간격을 함께 적용해 전진을 제한한다. 이때 다음 칸이 비어 있으면 경계 직전까지 접근한다. Input Decision도 철거 출발 벨트/목적 건물을 제외하며 출고·Split/Merge는 철거 owner 및 입력/출력 벨트를 제외한다. 공간 인덱스를 조기에 변경하지 않는다. 실제 벨트 아이템 정지와 철거는 기존 EndBuilding, 인덱스 갱신은 Synchronization이다.

## BeltComponent

- **종류·부착 대상:** 일반 `IComponentData`, 벨트 건물 엔티티에 붙는다. `Speed`는 초당 타일 진행 거리이며 개별 아이템의 진행도를 보관하지 않는다. 벨트 건물의 `GridPosition`, `Direction`과 함께 쓰인다.
- **생성:** 직접 건물 스폰과 공사 완료가 공유하는 `BuildingLifecycleUtility.AttachConfiguredFeatures`가 `BeltTransport` 설정을 가진 건물에 부착한다. 공통 구성은 속도의 상한을 `GameConstants.MaxBeltSpeed`로 제한한다. 설정 로더는 비유한 값이나 상한을 넘는 설정을 거부한다. 생성은 호출자의 EndBuilding ECB에서 확정된다.
- **Reader:** Synchronization의 `BeltSpatialSyncSystem`이 위치/방향/기본 속도를 `BeltInfo`에 복사한다. `BeltMovementDecisionSystem`은 일반 벨트에는 BeltSpeed를, 지하벨트의 지상 끝에는 UndergroundBeltSpeed를 적용해 이동량을 계산한다. 보너스는 맵이나 개별 벨트에 중복 기록하지 않는다. 출고·라우팅·입고와 이동은 맵에서 찾은 Entity의 현재 Direction을 읽는다. EndCommand에서 바뀐 방향도 같은 틱의 계획과 적용에 쓰인다.
- **처리:** 현재 `ItemSpacing=0.25`, `MaxSimulationDeltaTime=0.1`에서 `MaxBeltSpeed=(1-ItemSpacing)/MaxSimulationDeltaTime=7.5`다. 일반 BeltTransport는 전체 BeltSpeed 연구 보너스를 적용한 최종 속도가 7.5를 초과하면 설정 게시가 실패한다. 지하벨트는 전용 연구 보너스를 더한 속도가 유한한지 게시 전에 검사한다. 터널 안에서는 이 유효 속도로 진행하고, 입구/출구의 표면 실물은 이동할 때 7.5까지 적용한다. 이동 Decision은 제한된 delta time과 최종 속도를 곱한 뒤 앞 아이템 간격/다음 셀 수용량으로 계획을 제한한다.
- **수명·결합:** 벨트와 함께 존속하고 철거 시 건물과 함께 소멸한다. 같은 타입 벨트 덮어쓰기는 배치 Command가 방향을 변경하는 경로이며, 확인한 정상 runtime 경로에 프레임별 Speed 변경은 없다. 공간 맵은 직접 컴포넌트 변경을 즉시 반영하는 구조가 아니다.
- **근거:** [선언](../../../Assets/Scripts/Components/Belts/BeltComponents.cs), [공통 생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [설정 속도 검증](../../../Assets/Scripts/Config/BuildingConfigLoader.cs#L137), [상수](../../../Assets/Scripts/Common/GameConstants.cs), [동기화](../../../Assets/Scripts/Systems/Synchronization/BeltSpatialSyncSystem.cs), [이동 판단](../../../Assets/Scripts/Systems/Buildings/Decision/BeltMovementDecisionSystem.cs), [덮어쓰기](../../../Assets/Scripts/Systems/Command/BuildingPlacementCommandSystem.cs).

## BuildingCornerRenderVariants

`BuildingCornerRenderVariants`는 프리팹 베이킹에서 정한 직선/코너/시계 방향 코너의 공통 렌더 인덱스다. `BuildingPrefabDatabaseAuthoring`은 건물 항목에서 코너 머티리얼과 회전 메시를 받는다. Table의 `cornerTextureResourcePath`로 지정한 텍스처를 코너 머티리얼에 적용하면 베이킹 후처리에서 코너 외형을 등록한다. 경로를 비우고 적용하면 코너 머티리얼의 텍스처를 지우고 기본 외형을 사용한다. 완공 벨트는 인덱스와 렌더 배열을 함께 상속한다. 오른쪽에서 위로 꺾이는 경우에는 UV만 회전한 Quad를 사용한다.

`BeltCornerPresentationSystem`은 Presentation에서 `EntitiesGraphicsSystem`보다 먼저 실행한다. Synchronization이 재구축한 벨트/건물 맵을 이동과 같은 `BeltPathUtility.GetEntryDirection`으로 읽고 두 Fence에 Reader를 등록한다. 벨트의 출구를 기준으로 표시 모양을 선택하고 공통 렌더 인덱스를 `MaterialMeshInfo`에 적용한다. 복원 과정에서 맵을 먼저 재구축하고 복원된 World의 첫 Presentation에서 외형을 다시 고른다. [외형 갱신](../../../Assets/Scripts/Systems/Presentation/BeltCornerPresentationSystem.cs) / [프리팹 베이킹](../../../Assets/Scripts/Authoring/BuildingPrefabDatabaseAuthoring.cs)

지상 파이프는 EndBuilding에서 게시한 접속 면으로 `FluidPipePresentationSystem`이 외형을 선택한다. [유체 물류](../../Specifications/FluidLogistics.md#배관-연결과-유체-종류)

벨트 코너는 스테이징된 변경만 반영한 별도 EditMode 프로젝트에서 등록/해제/재등록, Presentation 실행 순서, 코너 8방향과 직선 예외 4가지, 연결 변경과 아이템 이동 및 크기를 확인했다. 같은 베이킹 World에서 공유 프리팹 등록과 코너 제거 뒤 기본 렌더 복원도 확인했다. Game View의 시각 결과는 미확인이다.


## BeltMovementState

- **종류·부착 대상:** 아이템의 `IComponentData, IEnableableComponent`. `Progress`는 현재 타일 입구 0, 중심 0.5, 출구 1의 영속 진행도다. 활성 상태는 일반 벨트 이동 Job의 처리 대상 여부를 결정한다. `EntryDirection`은 진입 이후 중심에 도달할 때까지 진입한 방향을 유지한다.
- **초기화·활성화:** `ItemLifecycleUtility`는 모든 새 아이템에 미리 붙이고 비활성화한다. World 목적지로 벨트 셀에 스폰했다는 이유만으로 여기서 켜지지는 않는다. Storage Apply의 출고와 Routing Apply의 전달이 Progress=0과 활성 상태를 직접 기록한다.
- **Reader:** 일반 이동, 건물 입고와 Splitter/Merger의 종단 원본 선택은 월드 소유와 활성 이동 상태를 요구한다. 입고 쿼리는 비활성 프레임 결정을 다시 판단하려고 enable 필터를 무시하지만 Job의 `EnabledRefRO<BeltMovementState>`로 실제 이동 활성 여부를 검사한다. Splitter/Merger는 `BeltEntryUtility.FindItemAtBeltEnd`로 활성 이동 실물의 종단 진행도를 비교한다. 정체된 활성 실물도 후보이며 비활성 실물의 잔여 Progress는 자격이 아니다. 목적지 공간 검사도 월드 소유/활성 이동 실물만 점유로 센다. 목적지 경합은 Reservation에서 판단한다.
- **Writer·처리:** Execution의 `BeltMovementExecutionSystem`이 계획을 Progress에 더하고 다음 벨트로 넘어가면 GridPosition, 잔여 진행도와 실제 진입 방향을 갱신한다. 위치는 중심 이전에 진입 방향, 중심 이후에 출구 방향으로 계산한다. StateApply의 출고/Routing과 저장 복원도 공통 위치 계산식을 쓴다. 이동 중에는 실물의 기존 표시 크기를 보존한다. 경로상 아이템 간격은 렌더 영역의 간격과 다르다.
- **비활성과 수명:** 건물 입고에 성공하면 보관 슬롯에 수량을 더하고, EndBuilding에서 원본 벨트 실물과 그 이동 컴포넌트를 삭제한다. 실물이 유지되는 동안 `Progress`는 매 틱 소비되는 Decision과 별도로 남는다. Building Lifecycle은 철거한 벨트 셀에 있는 실물의 이동 비활성화를 EndBuilding ECB에 기록하며 활성 삭제 요청은 건너뛴다. 드론의 일반 바닥 회수는 벨트 위 실물을 제외하고, 드론이 방출한 새 바닥 실물은 벨트 이동이 비활성인 상태로 생성한다.
- **근거:** [선언](../../../Assets/Scripts/Components/Belts/BeltComponents.cs), [초기화](../../../Assets/Scripts/Common/ItemLifecycleUtility.cs), [Execution](../../../Assets/Scripts/Systems/Buildings/Execution/BeltMovementExecutionSystem.cs), [입출고](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingItemStorageApplySystem.cs), [Routing](../../../Assets/Scripts/Systems/Buildings/StateApply/RoutingApplySystem.cs), [철거](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs).

[지하벨트](../../Specifications/UndergroundTransport.md)는 입구 뒤쪽의 직선 연결과 출구의 지하 전용 진입을 사용한다. 지하 운송품은 입구 버퍼가 보관한다.

## BeltMovementDecision

- **종류·부착 대상:** 아이템의 일반 `IComponentData`. enableable이 아니다. `PlannedProgress`는 이번 틱에 더할 이동량이며 도착 목표 진행도나 절대 위치가 아니다. `IsBlocked`는 원하는 이동을 충분히 수행할 수 없는지 나타낸다.
- **생성:** 공통 아이템 스폰이 기본값으로 부착한다. 처리 대상은 같은 아이템의 활성 `BeltMovementState`와 각 Job에 요구되는 위치·소유권 등으로 결정하며 이 Decision 자체를 켜고 끄지 않는다.
- **Writer·Decision:** `BeltMovementDecisionSystem`은 월드 아이템과 현재 벨트를 확인하고 같은 타일 앞 아이템, 다음 타일 가장 가까운 아이템과 개수, 종단 여부로 이동량을 기록한다. 원하는 거리는 기본 벨트 속도에 현재 연구 보너스를 적용한 최종 속도×제한된 delta time이며 간격은 `ItemSpacing`, 경계 오차는 `AlignmentEpsilon`을 쓴다.
- **Consumer·Execution:** `BeltMovementExecutionSystem`은 계획을 읽은 즉시 `PlannedProgress=0`으로 소비하고 실제 상태/좌표/Transform에 반영한다. 월드 소유가 아니거나 현재 벨트가 없어도 계획을 0으로 만든다. `IsBlocked`는 Execution이 초기화하지 않고 다음 Decision이 다시 계산한다.
- **수명·결합:** 아이템 수명 동안 재사용된다. 별도 요청 엔티티 삭제나 ECB가 필요 없는 데이터 변경이다. 일반 벨트 계획은 목적지 예약 후보에 들어가지 않으며 다음 셀을 넘는 전방 간격 정책은 생성 속도 상한과 현재/다음 셀 조회의 조합에 의존한다.
- **근거:** [선언](../../../Assets/Scripts/Components/Belts/BeltDecisions.cs), [초기화](../../../Assets/Scripts/Common/ItemLifecycleUtility.cs), [Decision](../../../Assets/Scripts/Systems/Buildings/Decision/BeltMovementDecisionSystem.cs), [Execution](../../../Assets/Scripts/Systems/Buildings/Execution/BeltMovementExecutionSystem.cs), [예약 범위](../../../Assets/Scripts/Systems/Buildings/Reservation/BeltDestinationReservationSystem.cs).

## SplitterRoutingState

- **종류·부착 대상:** Splitter 건물의 일반 `IComponentData`. `InputBelt`는 기준 입력 벨트, `ForwardDirection`은 기준 전방, `OutputCursor`는 다음 출력 탐색의 시작 포트다. 아이템을 보관하는 버퍼는 아니다.
- **초기화:** 공통 건물 생성은 `InputBelt=Null`, 건물 방향을 초기 ForwardDirection, 커서 0으로 기록한다. 직접 스폰/공사 완료 모두 같은 구성을 EndBuilding에 만든다.
- **Reader·Decision:** `SplitterDecisionSystem`은 기존 입력이 없거나 유효한 인접 유입 벨트가 아니면 후보를 다시 찾는다. 기준 후보는 유입 연결 조건과 `PlacementStamp`의 앞선 설치 순서를 사용한다. 기존 기준과 다른 입력을 선택하면 이번 탐색은 커서 0부터 시작하지만 영속 상태는 이 단계에서 쓰지 않는다.
- **후보 처리:** 입력 벨트 종단의 이동 활성 월드 아이템을 찾고 커서부터 forward→right→left의 세 포트를 순환 탐색한다. 존재·외향 연결·입구 여유가 있는 첫 출력으로 `RoutingTransferDecision`을 켠다. 매 판단 시작에 이전 결정을 초기화·비활성화하므로 비활성 원본/후보 부재도 이전 전달을 남기지 않는다. 포트가 막혔으면 다른 포트를 계속 검사하고 모두 불가하면 결정을 끈다.
- **Writer·수명:** Reservation을 통과한 전달을 StateApply의 `RoutingApplySystem`이 실제 적용할 때 SourceBelt와 방향을 저장하고 실제 출력 포트의 다음 인덱스로 커서를 전진시킨다. 승인되지 않은 틱에는 커서가 진행하지 않는다. 건물에 유지되며 철거 시 소멸한다.
- **근거:** [선언](../../../Assets/Scripts/Components/Routing/RoutingComponents.cs), [생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [Splitter Decision](../../../Assets/Scripts/Systems/Buildings/Decision/SplitterDecisionSystem.cs), [포트 계산](../../../Assets/Scripts/Common/RoutingDirectionUtility.cs), [StateApply Writer](../../../Assets/Scripts/Systems/Buildings/StateApply/RoutingApplySystem.cs).

## MergerRoutingState

- **종류·부착 대상:** Merger 건물의 일반 `IComponentData`. `OutputBelt`는 기준 출력 벨트, `ForwardDirection`은 기준 전방, `InputCursor`는 다음 입력 탐색 시작 포트다. 합류할 실물은 입력 벨트에 있고 Merger 내부에 수납되지 않는다.
- **초기화:** 공통 생성은 `OutputBelt=Null`, 건물 방향을 초기 전방, 커서 0으로 기록한다. 완공 건물 생성 경로가 EndBuilding ECB에서 부착한다.
- **Reader·Decision:** `MergerDecisionSystem`은 기존 출력이 없거나 유효한 인접 외향 벨트가 아니면 설치 순서를 고려하여 새 기준 출력을 찾는다. 출력 입구 여유가 없으면 후보를 만들지 않는다. 기준이 변경된 틱의 입력 탐색은 0번부터 시작한다. 일반 벨트 입구 판단과 저장 복원도 같은 기존 출력 유지/설치 순서 규칙을 사용한다.
- **후보 처리:** 커서부터 back→left→right 세 포트를 순환하며 유입 방향의 벨트와 이동 활성 종단 월드 아이템을 찾는다. 매 판단 시작에 이전 결정을 초기화·비활성화한 뒤 첫 가능한 입력 실물에서 기준 출력으로 `RoutingTransferDecision`을 만든다. 이번 단계는 영속 커서를 쓰지 않는다.
- **Writer·수명:** StateApply `RoutingApplySystem`이 실제 전달할 때 출력 벨트·전방을 저장하고 실제 SourceBelt가 있던 입력 포트의 다음 인덱스로 커서를 갱신한다. 대기/예약 탈락 중에는 현재 커서를 유지하고 건물 삭제 때 소멸한다. 다른 출고/Routing과의 공유 출력 경합은 목적지 예약이 처리한다.
- **근거:** [선언](../../../Assets/Scripts/Components/Routing/RoutingComponents.cs), [생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [Merger Decision](../../../Assets/Scripts/Systems/Buildings/Decision/MergerDecisionSystem.cs), [포트 계산](../../../Assets/Scripts/Common/RoutingDirectionUtility.cs), [Writer](../../../Assets/Scripts/Systems/Buildings/StateApply/RoutingApplySystem.cs), [공유 목적지](../../../Assets/Scripts/Systems/Buildings/Reservation/BeltDestinationReservationSystem.cs).

## RoutingTransferDecision

- **종류·부착 대상:** Splitter/Merger 건물의 `IComponentData, IEnableableComponent`. `Item`, `SourceBelt`, `TargetBelt`가 이번 틱 전달 후보이며 `IRequestComponent`가 아니다. 공통 생성이 비활성 상태로 미리 부착한다.
- **Decision Writer:** `SplitterDecisionSystem`/`MergerDecisionSystem`은 비활성 결정도 재계산하는 쿼리로 해당 Router 상태를 읽는다. 종단 아이템과 연결된 목적지를 선택하면 세 필드를 채워 켜고, 후보가 없으면 비활성화한다. 실물은 이 단계에서 이동하지 않는다.
- **Reservation Writer:** `BeltDestinationReservationSystem`은 활성 Routing과 건물 출고를 목적지 셀로 묶는다. 입구 점유를 다시 검사한 뒤 셀당 최대 한 후보만 활성 상태로 유지한다. F-041의 공통 비교는 표식 유무→Tick→양수 접수번호 유무/번호→Order→발신 건물 좌표 x/y다. Splitter/Merger의 기준 연결도 같은 비교를 인접 벨트에 적용하며 유효한 기존 연결과 성공 시 커서 갱신은 유지한다. Entity 할당 이력이나 방향 탐색 순서를 동률 규칙으로 쓰지 않는다.
- **Consumer·StateApply:** `RoutingApplySystem`은 실물/목적지의 위치와 목적지 방향이 있으면 GridPosition, 존재하는 아이템 Direction, BeltMovementState=0 및 활성 상태, LocalTransform을 직접 바꾼다. Router의 영속 기준 벨트·커서도 실제 포트 기준으로 갱신한다. Owner와 소유 버퍼를 바꾸는 동작은 아니다.
- **소비 및 순서:** 성공 여부와 관계없이 Apply 마지막에 세 참조를 Null로 지우고 비활성화한다. Reservation 탈락은 비활성화만 하며 다음 Decision이 다시 계산한다. Building Lifecycle은 Routing Apply와 건물 보관 Apply 뒤에 실행된다. 라우팅 전달은 기존 실물의 위치와 이동 상태를 갱신한다. 최종 공간 맵은 Synchronization이 갱신한다.
- **근거:** [선언](../../../Assets/Scripts/Components/Routing/RoutingDecisions.cs), [생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [Splitter](../../../Assets/Scripts/Systems/Buildings/Decision/SplitterDecisionSystem.cs), [Merger](../../../Assets/Scripts/Systems/Buildings/Decision/MergerDecisionSystem.cs), [Reservation](../../../Assets/Scripts/Systems/Buildings/Reservation/BeltDestinationReservationSystem.cs), [Apply](../../../Assets/Scripts/Systems/Buildings/StateApply/RoutingApplySystem.cs), [철거 순서](../../../Assets/Scripts/Systems/Buildings/StateApply/BuildingLifecycleApplySystem.cs).
