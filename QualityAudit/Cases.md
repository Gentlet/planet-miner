# 실제 실행 내역

원본은 TestResults/SessionA 아래에 있다. 각 실행명에 .xml 또는 .log를 붙인다. 시간은 XML의 초 단위 duration이다. 경고 열은 해당 Editor 종료 로그에 기록된 수이며 살아 있는 객체의 누적량은 알 수 없다. –는 로그에 해당 표기가 없다는 뜻이다.

|실행|통과|실패|기타|초|Preview|Persistent 또는 스택 합계|
|---|---:|---:|---:|---:|---:|---:|
|baseline|1606|0|0|123.409|2|24|
|noScene|6|0|0|0.466|–|–|
|saveOnly|2|0|0|3.062|2|–|
|modOnly|12|0|0|6.528|2|24|
|probe1|3|5|0|24.463|2|–|
|probe2|4|4|0|6.622|2|–|
|probe3/probe3|4|4|0|4.981|2|–|
|edge1|4|6|0|4.552|2|–|
|release1|2|1|0|3.392|2|–|
|flow1|1|1|0|22.337|2|–|
|flow2/flow2|1|1|0|21.827|2|–|
|slot1/slot1|2|1|0|2.106|2|–|
|slot2/slot2|3|0|0|2.075|2|–|
|cargo1/cargo1|2|0|0|6.044|2|–|
|scene1|–|–|–|–|2|–|
|scene2|–|–|–|–|2|8|

## 중복을 뺀 추가 시험

|실행|케이스|판정|첫 실패 메시지|
|---|---|---|---|
|probe3/probe3|DroneStationDemolitionTests.SessionARelocationDestination(True,True)|Passed||
|probe3/probe3|DroneStationDemolitionTests.SessionARelocationDestination(False,True)|Failed|Unsettled after 90 ticks. Stage WaitingForActivation, departure False, reserved 1, docked 0|
|probe3/probe3|DroneStationDemolitionTests.SessionARelocationDestination(True,False)|Failed|Unsettled after 90 ticks. Stage Charging, departure True, reserved 1, docked 1|
|probe3/probe3|SessionAAuditTests.CompletedTickAndRepeatedRestoresPreserveStockAndGeneratedChunks|Passed||
|probe3/probe3|SessionAAuditTests.InvalidStationClaimCannotDependOnDebugValidator|Failed|Invalid station claim passed restore with diagnostics=False|
|probe3/probe3|SessionAAuditTests.PackStationsAllowIndependentFeatures|Passed||
|probe3/probe3|SessionAAuditTests.RecordDefaultWorldOrder|Passed||
|probe3/probe3|SessionAAuditTests.SessionARejectMissingFluidRecord|Failed|Accepted incomplete fluid section. Source 1.25, restored 0|
|edge1|DroneStationDemolitionTests.SessionACrossNetwork(False)|Passed||
|edge1|DroneStationDemolitionTests.SessionACrossNetwork(True)|Failed|Source still present, iron 1, destination drone 1|
|edge1|SessionAEdgeTests.CaptureOnCopiedCrafterCompletion|Failed|Completion recipe 0, next 13000001, immediate capture failed System.InvalidOperationException: 설정 변경이 적용된 뒤 저장할 수 있습니다.|
|edge1|SessionAEdgeTests.PaidBatchSurvivesUnchangedSettings(False)|Passed||
|edge1|SessionAEdgeTests.PaidBatchSurvivesUnchangedSettings(True)|Failed|Paid progress 0.100000001490116 -> 0, input 0, product slots 0|
|edge1|SessionAEdgeTests.SecondaryPressKeepsItsOriginalPurpose("held")|Passed||
|edge1|SessionAEdgeTests.SecondaryPressKeepsItsOriginalPurpose("release")|Failed|Gesture release, modifier False, moved 0, status 건물을 선택하세요|
|edge1|SessionAEdgeTests.SecondaryPressKeepsItsOriginalPurpose("rebind")|Failed|Gesture rebind, modifier False, moved 2, status 건물을 선택하세요|
|edge1|SessionAEdgeTests.SecondaryPressKeepsItsOriginalPurpose("plain")|Passed||
|edge1|SessionAEdgeTests.SemanticFailureInvalidatesContinue|Failed|Continue still enabled after 저장 파일의 순번이 유효하지 않습니다.|
|release1|SessionAReleaseTests.DisposeCandidatesWhileLoading|Passed||
|release1|SessionAReleaseTests.ReleasePositionEndsDemolition(False)|Passed||
|release1|SessionAReleaseTests.ReleasePositionEndsDemolition(True)|Failed|Release at original position included remote building|
|flow2/flow2|SessionAFlowTests.MovingBeltContentsKeepTheSameRemovalRisk|Failed|Same removal targets and stock flags, but cell crossing required a second confirmation|
|flow2/flow2|SessionAFlowTests.TransportTrace|Passed||
|slot2/slot2|SessionASlotTests.ConcurrentSessionsMustReconfirmChangedIdentity|Passed||
|slot2/slot2|SessionASlotTests.TruncatedPrimaryCannotSilentlyOverwriteOrLoadTemporary|Passed||
|slot2/slot2|SessionASlotTests.WriterLockFailureLeavesPrimaryAndAllowsRetry|Passed||
|cargo1/cargo1|SessionACargoTests.RestoreThenCancel|Passed||
|cargo1/cargo1|SessionACargoTests.RestoreThenComplete|Passed||

## 운송 관측

nearest rank, 단위 ms. ecsMs는 fixture의 Tick 계측 시간이다. updateIntervalMs는 CSV 작성, 검사, yield 대기를 포함한 Editor 코루틴 반복 시작 간격이다. 간격의 첫 행은 이전 시각이 없어 제외한다.

|실행/항목|표본|중앙|P95|P99|최대|>16.67|>33.33|
|---|---:|---:|---:|---:|---:|---:|---:|
|flow1/ecsMs|2000|5.2257|15.4057|31.1054|68.4286|93|13|
|flow1/updateIntervalMs|1999|9.1168|20.8832|34.8454|71.3945|160|29|
|flow2/ecsMs|2000|4.9554|14.6319|30.0333|61.6125|86|10|
|flow2/updateIntervalMs|1999|8.8505|21.1947|34.5114|63.9599|150|23|

## 기존 EditMode fixture별 통과 수

baseline의 실제 test-case 기준이다. 파라미터 조합을 각각 센다. 라인 커버리지는 측정하지 않았다.

|테스트 클래스|통과|
|---|---:|
|BuildingDefinitionsTests|14|
|BuildingInfoInteractionTests|19|
|CameraChunkLoadingTests|14|
|ConstructionClearanceTests|14|
|ConstructionToolTests|23|
|ContentCatalogTests|9|
|ContentCompatibilityTests|3|
|ContentSaveCompatibilityTests|2|
|DroneCancellationTests|17|
|DroneChargingTests|27|
|DroneConfigurationTests|31|
|DroneConstructionReturnTests|12|
|DroneDeliveryTests|22|
|DroneDemolitionTests|53|
|DroneFullPipelineTests|12|
|DroneItemTransferTests|54|
|DroneLifecycleIntegrationTests|6|
|DroneMovementTests|48|
|DronePrefabAndSpawnTests|6|
|DroneRetargetingTests|21|
|DroneReturnTests|47|
|DroneStationDemolitionTests|33|
|DroneStationLifecycleTests|25|
|DroneStationNetworkTests|11|
|DroneTaskPlanningTests|24|
|DroneTaskRequestTests|31|
|DroneTaskSchedulingTests|62|
|FloorChunkRenderingTests|7|
|FluidLogisticsTests|26|
|GameBootstrapTests|29|
|GameSessionStartViewTests|8|
|GameWorldEntityBrowserTests|1|
|LocalContentTests|23|
|ModSelectionTests|12|
|PackBehaviorTests|23|
|PackBiomeTests|14|
|PackBuildingTests|19|
|PackFluidTests|39|
|PackItemTests|16|
|Phase1ItemAuthoringPrefabTests|4|
|Phase1ItemIntegrationTests|8|
|Phase2BeltExecutionTests|6|
|Phase2BeltIntegrationTests|7|
|Phase3BuildingRuntimeConfigTests|7|
|Phase3ItemConfigTests|6|
|Phase3StorageDecisionTests|9|
|Phase3StorageOwnershipTests|4|
|Phase4ChunkLifecycleTests|9|
|Phase4EndToEndPipelineTests|3|
|Phase4FloorBiomeGenerationTests|3|
|Phase4MinerPipelineTests|7|
|Phase4ResourceAuthoringAndSpawnTests|13|
|Phase4ResourceGenerationTests|7|
|Phase4WorldGenerationConfigTests|25|
|Phase5CrafterExecutionTests|16|
|Phase5CrafterInputPipelineTests|23|
|Phase5CrafterInputSlotTests|18|
|Phase5RecipeChangePipelineTests|6|
|Phase5RecipeConfigTests|22|
|Phase6BeltDestinationReservationTests|47|
|Phase6ConnectionChangeTests|22|
|Phase6EndToEndPipelineTests|3|
|Phase6MergerPipelineTests|5|
|Phase6SplitterPipelineTests|5|
|Phase7BuildingAuthoringPrefabTests|11|
|Phase7BuildingDemolishTests|16|
|Phase7BuildingLifecycleTests|20|
|Phase7ConstructionCancelTests|3|
|Phase7ConstructionCompletionTests|9|
|Phase7EndToEndConstructionPipelineTests|6|
|Phase7ItemCreationDemolitionTests|16|
|Phase7PlacementCommandTests|33|
|Phase8PowerContractTests|8|
|Phase8PowerTopologyTests|59|
|PlanetMinerDockingTests|2|
|PrefabDatabaseInitializationTests|32|
|ResearchConfigurationTests|61|
|ResearchFullPipelineTests|5|
|ResearchProductionTests|14|
|ResearchRewardTests|10|
|ResearchSelectionTests|16|
|ResourceDebugNameTests|1|
|ResourceTilePresentationTests|21|
|RuntimePrefabLifetimeTests|16|
|SimulationOverviewTests|19|
|SpatialIndexRefactorTests|12|
|StartingItemConfigurationTests|38|
|UndergroundTransportTests|13|
|WorldInputPipelineTests|23|
