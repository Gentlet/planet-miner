using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 직접 생성, 현장 완공, 저장 복원이 완공 건물 초기화를 공유하게 한다.
/// 입력·출력: BuildingId로 설정과 프리팹을 찾고, 설정된 기능으로 런타임 구성을 초기화한다.
/// 이용: 직접 생성, 완공과 저장 복원이 호출한다. 설정이나 프리팹이 누락되면 오류를 기록하고 Null을 반환한다.
/// 수명·가시화: 반환 Entity는 지연 생성 참조다. 시뮬레이션 생성은 종료 ECB, 복원은 공개 전 World의 전용 ECB에서 실체화한다.
/// 요청/현장/자재 소비와 실패 보존 정책은 호출자가 소유한다.
/// </summary>
public static class BuildingLifecycleUtility
{
    internal static Entity CreateConstructionSite(ref EntityCommandBuffer ecb, int2 origin, in BuildingConfigElement config,
        DirectionEnum direction, in ConstructionSite state, in PlacementStamp stamp, in PlannedBuildingSettings settings)
    {
        Entity site = ecb.CreateEntity();
        RuntimeEntityDebugNames.SetConstructionSite(ecb, site, config.DisplayName);
        ecb.AddComponent(site, new BuildingFootprint(config.Footprint));
        ecb.AddComponent(site, new GridPosition(origin));
        if (config.UsesDirection)
        {
            ecb.AddComponent(site, new Direction(direction));
        }
        ecb.AddComponent(site, state);
        ecb.AddComponent(site, stamp);
        ecb.AddComponent(site, LocalTransform.FromPosition(origin.x, origin.y, 0f));
        if (settings.HasValues)
        {
            ecb.AddComponent(site, settings);
        }
        return site;
    }

    // 한 청크 또는 부트스트랩 호출에서만 정의와 프리팹 버퍼를 재사용한다.
    // 실제 버퍼는 필요한 시점에 읽고 구조 변경이나 다음 Job으로 넘기지 않는다.
    internal struct SpawnRegistryReadContext
    {
        private readonly Entity _configEntity;
        private readonly Entity _prefabDatabase;
        private readonly BufferLookup<BuildingConfigElement> _configs;
        private readonly BufferLookup<BuildingPrefabElement> _prefabs;
        private readonly ComponentLookup<PostTransformMatrix> _postTransforms;
        private RegistryBufferReadCache<BuildingConfigElement> _configRead;
        private RegistryBufferReadCache<BuildingPrefabElement> _prefabRead;

        internal SpawnRegistryReadContext(Entity configEntity, in BufferLookup<BuildingConfigElement> configs,
            Entity prefabDatabase, in BufferLookup<BuildingPrefabElement> prefabs,
            in ComponentLookup<PostTransformMatrix> postTransforms) : this()
        {
            _configEntity = configEntity;
            _configs = configs;
            _prefabDatabase = prefabDatabase;
            _prefabs = prefabs;
            _postTransforms = postTransforms;
        }

        // ID 0은 미지정 요청이다. 지정한 정의의 누락만 Fatal로 기록한다.
        internal bool TryResolveConfig(ref EntityCommandBuffer ecb, int buildingId, out BuildingConfigElement config)
        {
            config = default;
            if (buildingId == 0) return false;
            if (_configEntity != Entity.Null && _configRead.TryRead(_configs, _configEntity, out var definitions) &&
                BuildingConfigLookupUtility.TryGetConfig(definitions, buildingId, out config))
            {
                return true;
            }
            RejectMissingDefinition(ref ecb, buildingId, (FixedString32Bytes)"configuration");
            return false;
        }

        internal bool TryResolvePrefab(int buildingId, out Entity prefab, out PrefabVisual visual)
        {
            prefab = Entity.Null;
            visual = default;
            if (_prefabDatabase == Entity.Null || !_prefabRead.TryRead(_prefabs, _prefabDatabase, out var prefabs) ||
                !PrefabLookupUtility.TryGetBuildingPrefab(prefabs, buildingId, out prefab, out visual.TextureHeightToWidth))
            {
                return false;
            }

            visual.FitFootprint = !_postTransforms.TryGetComponent(prefab, out var authored);
            visual.AuthoredPostTransform = authored.Value;
            return true;
        }
    }

    internal readonly struct SpawnPlacement
    {
        public readonly int2 Position;
        public readonly DirectionEnum Direction;
        public readonly PlacementStamp Stamp;
        public readonly bool RotateVisualHalfTurn;

        public SpawnPlacement(int2 position, DirectionEnum direction, PlacementStamp stamp, bool rotateVisualHalfTurn = false)
        {
            Position = position;
            Direction = direction;
            Stamp = stamp;
            RotateVisualHalfTurn = rotateVisualHalfTurn;
        }
    }

    internal struct PrefabVisual
    {
        public float TextureHeightToWidth;
        public bool FitFootprint;
        public float4x4 AuthoredPostTransform;
    }

    // 직접 생성과 현장 완공은 승인 크기를 대조한다. 주 시설은 검증한 정의의 크기를 그대로 쓴다.
    internal static Entity SpawnBuilding(ref EntityCommandBuffer ecb, ref SpawnRegistryReadContext registry,
        in BuildingConfigElement config, in SpawnPlacement placement, int2 expectedFootprint = default)
    {
        int2 size = config.Footprint;
        if (size.x <= 0 || size.y <= 0)
        {
            SimulationFailureUtility.Record(ref ecb, "[BuildingLifecycleUtility] Invalid configured building footprint. Spawn rejected.");
            return Entity.Null;
        }
        if (!math.all(expectedFootprint == int2.zero) && !math.all(expectedFootprint == size))
        {
            UnityEngine.Debug.LogError("[BuildingLifecycleUtility] Requested footprint differs from BuildingConfig. Spawn rejected.");
            return Entity.Null;
        }
        if (config.UsesDirection && (uint)placement.Direction >= (uint)DirectionEnum.Count)
        {
            UnityEngine.Debug.LogError("[BuildingLifecycleUtility] Directional building has no valid direction. Spawn rejected.");
            return Entity.Null;
        }

        if (!registry.TryResolvePrefab(config.BuildingId, out var prefab, out var visual))
        {
            return RejectMissingDefinition(ref ecb, config.BuildingId, (FixedString32Bytes)"prefab");
        }
        return InstantiateConfiguredBuilding(ref ecb, config, placement, prefab, visual);
    }

    // 복원은 저장 데이터와 프리팹을 직접 검증한 뒤 같은 건물 초기화만 공유한다.
    internal static Entity InstantiateConfiguredBuilding(ref EntityCommandBuffer ecb, in BuildingConfigElement config,
        in SpawnPlacement placement, Entity prefab, in PrefabVisual visual)
    {
        Entity building = RuntimePrefabLifecycleUtility.Instantiate(ref ecb, prefab);
        RuntimeEntityDebugNames.SetBuilding(ecb, building, config.DisplayName);
        ecb.AddComponent(building, new BuildingIdentity(config.BuildingId));
        ecb.AddComponent(building, new BuildingFootprint(config.Footprint));
        ecb.AddComponent(building, new GridPosition(placement.Position));
        DirectionEnum simulationDirection = config.UsesDirection ? placement.Direction : DirectionEnum.Up;
        if (config.UsesDirection)
        {
            ecb.AddComponent(building, new Direction(simulationDirection));
        }
        ecb.AddComponent(building, placement.Stamp);

        // 지하파이프의 시뮬레이션 방향은 끝점 쌍이 결정한다. 배치 방향은 메시를 회전할 때만 사용한다.
        DirectionEnum visualDirection = config.Underground.Kind == UndergroundTransportKind.Pipe
            ? placement.Direction : simulationDirection;
        var transform = LocalTransform.FromPosition(placement.Position.x, placement.Position.y, 0f);
        RecordVisualTransform(ref ecb, building, transform, config.Footprint, visualDirection, visual,
            BuildingFootprintUtility.GetVisualOverlapPerSide(config), placement.RotateVisualHalfTurn);
        AttachConfiguredFeatures(ref ecb, building, config, simulationDirection);
        return building;
    }

    // 생성과 승인된 벨트 방향 변경은 격자 원점을 그대로 두고 같은 표시 변환을 기록한다.
    internal static void RecordVisualTransform(ref EntityCommandBuffer ecb, Entity building, LocalTransform transform,
        int2 footprint, DirectionEnum visualDirection, in PrefabVisual visual, float overlapPerSide = 0f,
        bool rotateVisualHalfTurn = false)
    {
        transform.Rotation = visualDirection.ToWorldRotation();
        ecb.SetComponent(building, transform);
        bool nonSquareTexture = visual.TextureHeightToWidth > 0f && visual.TextureHeightToWidth != 1f;
        bool needsFit = visual.FitFootprint && (overlapPerSide > 0f || math.any(footprint > 1) || nonSquareTexture);
        if (!needsFit && !rotateVisualHalfTurn)
        {
            return;
        }

        float4x4 postTransform = visual.FitFootprint ? float4x4.identity : visual.AuthoredPostTransform;
        if (needsFit)
        {
            postTransform = BuildingFootprintUtility.GetVisualPostTransform(
                footprint, visualDirection, visual.TextureHeightToWidth, overlapPerSide);
        }
        if (rotateVisualHalfTurn)
        {
            postTransform = BuildingFootprintUtility.RotateVisualHalfTurn(postTransform);
        }
        ecb.AddComponent(building, new PostTransformMatrix { Value = postTransform });
    }

    private static Entity RejectMissingDefinition(ref EntityCommandBuffer ecb, int buildingId, FixedString32Bytes definitionName)
    {
        FixedString128Bytes message = "[BuildingLifecycleUtility] Missing ";
        message.Append(definitionName);
        message.Append((FixedString128Bytes)" for building ID ");
        message.Append(buildingId);
        message.Append((FixedString128Bytes)". Spawn rejected.");
        SimulationFailureUtility.Record(ref ecb, message);
        return Entity.Null;
    }

    internal static void AttachConfiguredFeatures(ref EntityCommandBuffer ecb, Entity building, in BuildingConfigElement config,
        DirectionEnum direction)
    {
        if (config.Behavior.Action != BuildingActionEnum.None)
        {
            ecb.AddComponent(building, config.Behavior);
            if (config.Behavior.Action == BuildingActionEnum.Collect)
            {
                ecb.AddBuffer<GroundCollectionCandidate>(building);
                ecb.AddComponent<GroundCollectionDecision>(building);
            }
        }
        if (config.Fluid.Role != FluidBuildingRole.None)
        {
            ecb.AddComponent(building, new FluidBuilding { Config = config.Fluid });
            if (config.FluidPorts.Entries.Length > 0)
            {
                ecb.AddComponent(building, config.FluidPorts);
            }
            if (config.Fluid.Role == FluidBuildingRole.Pipe && config.Underground.Kind == UndergroundTransportKind.None)
            {
                ecb.AddComponent<FluidPipeState>(building);
            }
            if (config.Fluid.Role == FluidBuildingRole.Pump)
            {
                ecb.AddComponent<FluidPumpWorkPreparation>(building);
            }
            if (config.Fluid.Role is FluidBuildingRole.WaterIntake or FluidBuildingRole.Crafter)
            {
                ecb.AddBuffer<FluidInventoryElement>(building);
            }
            if (config.Fluid.Role == FluidBuildingRole.WaterIntake)
            {
                ecb.AddComponent<WaterIntakeState>(building);
            }
            if (config.Fluid.Role == FluidBuildingRole.Crafter)
            {
                ecb.AddComponent<FluidProductionResult>(building);
            }
        }
        if (config.BeltTransport.IsPresent)
        {
            float beltSpeed = config.BeltTransport.Speed > 0f ? config.BeltTransport.Speed : 2f;
            ecb.AddComponent(building, new BeltComponent(math.min(beltSpeed, GameConstants.MaxBeltSpeed)));
        }
        if (config.Mining.IsPresent)
        {
            if (config.MiningTargets.IsRestricted)
            {
                ecb.AddComponent(building, config.MiningTargets);
            }
            ecb.AddComponent(building, new MinerState(config.Mining.Speed > 0f ? config.Mining.Speed : 1f));
            ecb.AddComponent<MinerWorkPreparation>(building);
            ecb.SetComponentEnabled<MinerWorkPreparation>(building, false);
            ecb.AddComponent<MinerDecision>(building);
            ecb.SetComponentEnabled<MinerDecision>(building, false);
        }
        if (config.Crafting.IsPresent)
        {
            if (config.HasInventoryBeltOutput)
            {
                ecb.AddComponent<ProductOutputCursor>(building);
            }
            ecb.AddComponent(building, new CrafterState(selectedRecipeId: 0, speed: config.Crafting.Speed > 0f ? config.Crafting.Speed : 1f));
            ecb.AddComponent<CrafterWorkPreparation>(building);
            ecb.SetComponentEnabled<CrafterWorkPreparation>(building, false);
            ecb.AddComponent<CrafterDecision>(building);
            ecb.SetComponentEnabled<CrafterDecision>(building, false);
            ecb.AddComponent(building, new CrafterStateDecision(CrafterStatusEnum.NoRecipe));
            ecb.SetComponentEnabled<CrafterStateDecision>(building, false);
        }
        if (config.Research.IsPresent)
        {
            ecb.AddComponent<ResearchCycleState>(building);
            ecb.AddComponent<ResearchInputConfigured>(building);
            ecb.SetComponentEnabled<ResearchInputConfigured>(building, false);
            ecb.AddComponent<ResearchWorkPreparation>(building);
            ecb.SetComponentEnabled<ResearchWorkPreparation>(building, false);
            ecb.AddComponent<ResearchDecision>(building);
            ecb.SetComponentEnabled<ResearchDecision>(building, false);
            ecb.AddBuffer<ResearchInputLimitElement>(building);
            ecb.AddBuffer<ResearchRecoveryElement>(building);
            ecb.AddBuffer<ResearchContributionElement>(building);
        }
        if (config.Crafting.IsPresent || config.Research.IsPresent)
        {
            AttachInputStorage(ref ecb, building);
        }
        if (config.Mining.IsPresent || config.Crafting.IsPresent)
        {
            ecb.AddBuffer<ProductSlotElement>(building);
            ecb.AddBuffer<ProductResult>(building);
        }
        if (config.ItemIO.IsPresent)
        {
            var supported = config.FeatureRules.SupportedIO;
            if (supported.BeltInput && !config.ItemIO.BeltInput)
                ecb.AddComponent<BeltInputDisabled>(building);
            if (supported.DroneInput && !config.ItemIO.DroneInput)
                ecb.AddComponent<DroneInputDisabled>(building);
            if (supported.DroneOutput && !config.ItemIO.DroneOutput)
                ecb.AddComponent<DroneOutputDisabled>(building);
        }
        if (config.HasInventoryBeltOutput)
        {
            ecb.AddComponent<BuildingItemOutputDecision>(building);
            ecb.SetComponentEnabled<BuildingItemOutputDecision>(building, false);
        }
        if (config.BeltRouting == BeltRoutingMode.Split)
        {
            ecb.AddComponent(building, new SplitterRoutingState(Entity.Null, direction, 0));
            ecb.AddComponent<RoutingTransferDecision>(building);
            ecb.SetComponentEnabled<RoutingTransferDecision>(building, false);
        }
        if (config.BeltRouting == BeltRoutingMode.Merge)
        {
            ecb.AddComponent(building, new MergerRoutingState(Entity.Null, direction, 0));
            ecb.AddComponent<RoutingTransferDecision>(building);
            ecb.SetComponentEnabled<RoutingTransferDecision>(building, false);
        }
        var fuelConfig = config.Power.Generation.FuelStorage;
        int nonFuelSlots = config.ItemStorage.Slots + config.DroneStation.DroneSlots;
        if (config.ItemStorage.IsPresent || config.DroneStation.IsPresent || fuelConfig.IsPresent)
        {
            AttachStorageComponents(ref ecb, building, nonFuelSlots + fuelConfig.Slots);
        }
        if (config.ItemStorage.IsPresent)
        {
            ecb.AddComponent<GeneralItemStorage>(building);
        }
        if (config.ItemStorage.FilterEditable)
        {
            ecb.AddComponent<EditableStorageFilter>(building);
        }

        if (fuelConfig.IsPresent)
        {
            var fuel = new FuelStorageSlots { Start = nonFuelSlots, Count = fuelConfig.Slots, BeltOutput = fuelConfig.BeltOutput };
            foreach (var definition in fuelConfig.Fuels)
            {
                fuel.AllowedItems.Set((int)definition.ItemType, true);
            }
            ecb.AddComponent(building, fuel);
        }
        if (config.DroneStation.IsPresent)
        {
            AttachDroneStationComponents(ref ecb, building);
            ecb.AddComponent(building, new DroneStationStorage { DedicatedSlotCount = config.DroneStation.DroneSlots });
            ecb.AddBuffer<DockedDroneElement>(building);
        }
        if (config.DroneCharging)
        {
            ecb.AddBuffer<DroneChargingPreparationElement>(building);
        }
        if (config.Placement.Indestructible)
        {
            ecb.AddComponent<IndestructibleBuilding>(building);
        }

        if (config.Power.Grid.IsPresent)
        {
            AttachPowerPoleComponents(ref ecb, building);
        }
        else if (config.Power.Generation.IsPresent || config.Power.Work.IsPresent || config.DroneCharging)
        {
            AttachPowerParticipantComponents(ref ecb, building);
        }

        if (config.Power.Generation.IsPresent)
        {
            AttachPowerGeneratorComponents(ref ecb, building, fuelConfig.IsPresent);
        }
        if (config.Power.Work.IsPresent)
        {
            ecb.AddComponent<WorkPowerPreparation>(building);
        }
        if (config.Power.Work.IsPresent || config.DroneCharging)
        {
            AttachPowerConsumerComponents(ref ecb, building);
        }
    }

    private static void AttachDroneStationComponents(ref EntityCommandBuffer ecb, Entity building)
    {
        ecb.AddComponent<DroneStation>(building);
        ecb.AddBuffer<DroneStationReservedSlotElement>(building);
        ecb.AddComponent<DroneStationNetwork>(building);
        ecb.AddComponent<DroneStationNetworkDecision>(building);
        ecb.SetComponentEnabled<DroneStationNetworkDecision>(building, false);
    }

    private static void AttachPowerParticipantComponents(ref EntityCommandBuffer ecb, Entity building)
    {
        ecb.AddComponent<PowerGridConnection>(building);
        ecb.AddComponent<PowerGridConnectionDecision>(building);
        ecb.SetComponentEnabled<PowerGridConnectionDecision>(building, false);
    }

    private static void AttachPowerConsumerComponents(ref EntityCommandBuffer ecb, Entity building)
    {
        ecb.AddComponent<PowerConsumer>(building);
        ecb.SetComponentEnabled<PowerConsumer>(building, false);
        ecb.AddComponent<PowerDemand>(building);
        ecb.SetComponentEnabled<PowerDemand>(building, false);
        ecb.AddComponent<PowerSupplyResult>(building);
        ecb.AddComponent<PowerSupplyReservation>(building);
        ecb.SetComponentEnabled<PowerSupplyReservation>(building, false);
    }

    private static void AttachPowerGeneratorComponents(ref EntityCommandBuffer ecb, Entity building, bool usesFuel)
    {
        ecb.AddComponent<PowerGenerator>(building);
        ecb.SetComponentEnabled<PowerGenerator>(building, false);
        ecb.AddComponent<PowerGeneratorSupplyPlan>(building);
        ecb.SetComponentEnabled<PowerGeneratorSupplyPlan>(building, false);
        if (usesFuel)
        {
            ecb.AddComponent<FuelEnergyState>(building);
            ecb.AddBuffer<PowerFuelSpend>(building);
        }
    }

    private static void AttachPowerPoleComponents(ref EntityCommandBuffer ecb, Entity building)
    {
        ecb.AddComponent<PowerPole>(building);
        ecb.AddComponent<PowerGridTopologyDecision>(building);
        ecb.AddComponent(building, new PowerGridConnection { PowerPole = building, Grid = Entity.Null });
    }

    private static void AttachInputStorage(ref EntityCommandBuffer ecb, Entity building)
    {
        ecb.AddComponent(building, new Storage(0));
        ecb.AddComponent(building, new StorageFilter(StorageFilterMode.Whitelist));
        ecb.AddBuffer<StorageSlotElement>(building);
        ecb.AddBuffer<BuildingInputSlotElement>(building);
    }

    private static void AttachStorageComponents(ref EntityCommandBuffer ecb, Entity building, int storageCapacity)
    {
        ecb.AddComponent(building, new Storage(storageCapacity));
        var slots = ecb.AddBuffer<StorageSlotElement>(building);
        slots.Resize(storageCapacity, Unity.Collections.NativeArrayOptions.ClearMemory);
        ecb.AddComponent(building, new StorageFilter());
    }
}
