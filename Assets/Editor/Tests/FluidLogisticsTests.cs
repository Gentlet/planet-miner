using System.Collections.Generic;
using System.Collections;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class FluidLogisticsTests
{
    private const int TestWaterId = 16000001;
    private const int TestSteamId = 16000002;
    private const int TestAlternateLiquidId = 16000003;

    private static void RegisterAlternateLiquid(EntityManager manager)
    {
        using var config = manager.CreateEntityQuery(typeof(FluidConfig), typeof(FluidDefinitionElement));
        config.GetSingletonBuffer<FluidDefinitionElement>().Add(new FluidDefinitionElement
        {
            FluidId = TestAlternateLiquidId, Phase = FluidPhase.Liquid, MaxStack = 100, DisplayName = "Alternate liquid"
        });
    }

    private static void SetTestFluidSources(EntityManager manager, params int2[] cells)
    {
        using var sources = manager.CreateEntityQuery(typeof(FluidSourceElement));
        var buffer = sources.GetSingletonBuffer<FluidSourceElement>();
        buffer.Clear();
        foreach (int2 cell in cells)
            buffer.Add(new FluidSourceElement { Cell = cell, FluidId = TestWaterId });
    }

    private static void UpdateFluidTransferPhases(World world)
    {
        world.GetExistingSystemManaged<FluidTransferDecisionSystem>().Update();
        world.GetExistingSystemManaged<FluidTransferReservationSystem>().Update();
        world.GetExistingSystemManaged<FluidTransferExecutionSystem>().Update();
        world.GetExistingSystemManaged<FluidTransportApplySystem>().Update();
    }

    [UnityTest]
    public IEnumerator FluidPipeUsesBakedV4MaterialsAndConnectionRotations()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 9);
        SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        Tick(world, 0.2f);
        var pipe = At<FluidPipeState>(manager, cell);
        Assert.IsTrue(manager.HasComponent<FluidPipeRenderVariants>(pipe));
        var meshes = manager.GetSharedComponent<RenderMeshArray>(pipe);
        var cases = new (string Sprite, int Degrees)[]
        {
            ("Straight", 0), ("Straight", 0), ("Straight", 90), ("Elbow", 0),
            ("Straight", 0), ("Straight", 0), ("Elbow", 90), ("Tee", 90),
            ("Straight", 90), ("Elbow", 270), ("Straight", 90), ("Tee", 0),
            ("Elbow", 180), ("Tee", 270), ("Tee", 180), ("Cross", 0)
        };
        for (byte faces = 0; faces < cases.Length; faces++)
        {
            manager.SetComponentData(pipe, new FluidPipeState { ConnectedFaces = faces });
            world.GetOrCreateSystem<FluidPipePresentationSystem>().Update(world.Unmanaged);
            var chosen = manager.GetComponentData<MaterialMeshInfo>(pipe);
            var texture = meshes.GetMaterial(chosen).GetTexture("_BaseMap");
            Assert.AreEqual("FluidPipe" + cases[faces].Sprite, texture.name, $"mask {faces}");
            Assert.AreEqual(1254, texture.width, $"mask {faces}");
            var expectedMesh = cases[faces].Degrees == 0 ? "Quad" : "FluidPipeClockwise" + cases[faces].Degrees;
            Assert.AreEqual(expectedMesh, meshes.GetMesh(chosen).name, $"mask {faces}");
        }
    }

    [UnityTest]
    public IEnumerator FluidTransferUsesOnlyDecisionStockAndFreeSpace()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var intakeCell = new int2(4, 5);
        var waterCell = new int2(5, 5);
        var crafterCell = new int2(6, 5);
        var steamCell = new int2(8, 5);
        SetTestFluidSources(manager, intakeCell, new int2(5, 4));
        SpawnBuilding(manager, 11000015, intakeCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, waterCell, DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.Crafter, crafterCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, steamCell, DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, new int2(6, 3), DirectionEnum.Up);
        Tick(world, 0.2f);

        Entity intake = At<WaterIntakeState>(manager, intakeCell);
        Entity crafter = At<CrafterState>(manager, crafterCell);
        Entity waterPipe = At<FluidPipeState>(manager, waterCell);
        Entity steamPipe = At<FluidPipeState>(manager, steamCell);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(crafter, 13000006));
        Tick(world, 0.2f);
        var crafting = manager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(13000006, crafting.SelectedRecipeId);
        crafting.IsCraftingActive = true;
        crafting.Progress = 1;
        manager.SetComponentData(crafter, crafting);
        manager.SetComponentData(intake, new WaterIntakeState { ElapsedSeconds = 0.95 });

        using var configuration = manager.CreateEntityQuery(typeof(FluidConfig));
        var state = manager.GetComponentObject<FluidNetworkWorldState>(configuration.GetSingletonEntity());
        double Stored(Entity building, int fluid, FluidInventoryMode mode) =>
            FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(building, true), fluid, mode);

        Tick(world, 0.2f);
        Assert.AreEqual(6, Stored(intake, TestWaterId, FluidInventoryMode.Output));
        Assert.AreEqual(2, Stored(crafter, TestSteamId, FluidInventoryMode.Output));
        Assert.AreEqual(0, state.Topology.NetworkByBuilding[waterPipe].Amount);
        Assert.AreEqual(0, state.Topology.NetworkByBuilding[steamPipe].Amount);

        Tick(world, 0.2f);
        Assert.Greater(state.Topology.NetworkByBuilding[waterPipe].Amount, 0);
        Assert.Greater(state.Topology.NetworkByBuilding[steamPipe].Amount, 0);
        Assert.AreEqual(0, Stored(crafter, TestWaterId, FluidInventoryMode.Input));
        Tick(world, 0.2f);
        Assert.Greater(Stored(crafter, TestWaterId, FluidInventoryMode.Input), 0);

        // 기존 공간 0.25만 확보한다. 착수 뒤 새로 생긴 2와 망 출고로 생긴 0.25는 다음 틱의 입고 예산이다.
        var inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Input, 99.75);
        var water = state.Topology.NetworkByBuilding[waterPipe];
        water.Amount = 2;
        double intakeBefore = Stored(intake, TestWaterId, FluidInventoryMode.Output);
        Tick(world, 0.2f);
        Assert.IsTrue(manager.GetComponentData<CrafterState>(crafter).IsCraftingActive);
        Assert.AreEqual(98, Stored(crafter, TestWaterId, FluidInventoryMode.Input));
        Assert.AreEqual(1.75, water.Amount);
        Assert.AreEqual(intakeBefore, Stored(intake, TestWaterId, FluidInventoryMode.Output));
        Tick(world, 0.2f);
        Assert.That(Stored(intake, TestWaterId, FluidInventoryMode.Output), Is.EqualTo(intakeBefore - 0.25).Within(1e-9));
        Assert.That(Stored(crafter, TestWaterId, FluidInventoryMode.Input), Is.EqualTo(98.4).Within(1e-6));

        inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Input, 0);
        FluidInventoryUtility.SetAmount(ref inventory, TestSteamId, FluidInventoryMode.Output, 0.5);
        var steam = state.Topology.NetworkByBuilding[steamPipe];
        steam.Amount = 0.25;
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(crafter, 13000006));
        Tick(world, 0.2f);
        Assert.IsTrue(manager.HasComponent<CrafterRecipeInputHold>(crafter));
        Assert.AreEqual(0, Stored(crafter, TestWaterId, FluidInventoryMode.Input));
        Assert.Greater(steam.Amount, 0.25, "The input hold must leave already stored output eligible for transfer.");
        Tick(world, 0.2f);
        Assert.IsFalse(manager.HasComponent<CrafterRecipeInputHold>(crafter));
        Assert.Greater(Stored(crafter, TestWaterId, FluidInventoryMode.Input), 0);
    }

    [UnityTest]
    public IEnumerator WaterIntakeUsesDecisionSpaceBeforeTransfer()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var intakeCell = new int2(4, 5);
        var pipeCell = new int2(5, 5);
        SetTestFluidSources(manager, intakeCell);
        SpawnBuilding(manager, 11000015, intakeCell, DirectionEnum.Up);
        Tick(world, 0.2f);

        Entity intake = At<WaterIntakeState>(manager, intakeCell);
        double Output() => FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(intake, true),
            TestWaterId, FluidInventoryMode.Output);
        manager.SetComponentData(intake, new WaterIntakeState { ElapsedSeconds = 0.95 });
        Tick(world, 0.2f);
        Assert.AreEqual(6, Output(), "An intake can produce before a pipe is connected.");

        SpawnBuilding(manager, 11000012, pipeCell, DirectionEnum.Up);
        Tick(world, 0.2f);
        var inventory = manager.GetBuffer<FluidInventoryElement>(intake);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Output, 7);
        manager.SetComponentData(intake, new WaterIntakeState { ElapsedSeconds = 0.95 });
        Tick(world, 0.2f);
        Assert.That(Output(), Is.EqualTo(5.8).Within(1e-6));
        Assert.AreEqual(0.95, manager.GetComponentData<WaterIntakeState>(intake).ElapsedSeconds);
        Tick(world, 0.2f);
        Assert.That(Output(), Is.EqualTo(11).Within(1e-6));
        Assert.AreEqual(0, manager.GetComponentData<WaterIntakeState>(intake).ElapsedSeconds);
    }

    [UnityTest]
    public IEnumerator InputOnlyRecipeAcceptsTheLastFractionOfItsSingleStack() => CheckInputTopUp(1d);

    [UnityTest]
    public IEnumerator InputOnlyRecipeCompletesJustBelowAStack() =>
        CheckInputTopUp(FluidQuantityMath.AdjacentAmount(1d, -1));

    private static IEnumerator CheckInputTopUp(double required)
    {
        using var world = CreateWorld("Input-only fluid top-up");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var machineCell = new int2(8, 5);
        var pipeCell = new int2(7, 5);
        SpawnBuilding(manager, TestBuildingIds.Crafter, machineCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, pipeCell, DirectionEnum.Up);
        Tick(world);
        var machine = At<CrafterState>(manager, machineCell);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(machine, 13000006));
        Tick(world);
        Tick(world);

        using var config = manager.CreateEntityQuery(typeof(FluidConfig));
        var owner = config.GetSingletonEntity();
        var definitions = manager.GetBuffer<FluidDefinitionElement>(owner);
        for (int i = 0; i < definitions.Length; i++)
        {
            var fluid = definitions[i];
            if (fluid.FluidId != TestWaterId) continue;
            fluid.MaxStack = 1;
            definitions[i] = fluid;
        }
        using var registry = manager.CreateEntityQuery(typeof(RecipeRegistry));
        var recipes = manager.GetBuffer<RecipeConfigElement>(registry.GetSingletonEntity());
        int index = 0;
        while (recipes[index].Id != 13000006) index++;
        var recipe = recipes[index];
        recipe.FluidIngredients.Clear();
        recipe.FluidIngredients.Add(new FluidRecipeAmount { FluidId = TestWaterId, Amount = required });
        recipe.FluidOutputs.Clear();
        recipes[index] = recipe;

        var pipe = At<FluidPipeState>(manager, pipeCell);
        var network = ReadFluidNetwork(manager, pipe);
        network.FluidId = TestWaterId;
        network.Amount = 0.1;
        world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + 0.1, 0.1f));
        UpdateFluidTransferPhases(world);
        double Input() => FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(machine, true),
            TestWaterId, FluidInventoryMode.Input);
        Assert.AreEqual(0.1d, Input());
        Assert.AreEqual(0d, network.Amount);
        if (required < 1d)
        {
            var inventory = manager.GetBuffer<FluidInventoryElement>(machine);
            FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Input,
                FluidQuantityMath.AdjacentAmount(required, -1));
        }
        network.Amount = 4;
        network.FluidId = TestWaterId;
        double total = network.Amount + Input();
        for (int i = 0; i < 5; i++) UpdateFluidTransferPhases(world);
        Assert.That(Input(), Is.InRange(required, 1d));
        Assert.That(network.Amount + Input(), Is.InRange(total - 1e-12, total));
        Assert.IsTrue(FluidInventoryUtility.HasIngredients(manager.GetBuffer<FluidInventoryElement>(machine, true),
            recipe.FluidIngredients));
    }

    [UnityTest]
    public IEnumerator CrafterSharesFluidDirectionRatesAndUsesRecipeAmountsAndStacks()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var crafterCell = new int2(8, 5);
        var waterCell = new int2(7, 5);
        var steamCell = new int2(10, 5);
        var upperCell = new int2(8, 7);
        var lowerCell = new int2(9, 4);
        SpawnBuilding(manager, TestBuildingIds.Crafter, crafterCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000014, new int2(5, 5), DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, new int2(6, 3), DirectionEnum.Up);
        foreach (int2 cell in new[] { waterCell, waterCell + new int2(0, 1), steamCell, upperCell, lowerCell })
        {
            SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        }
        Tick(world, 0.2f);
        Entity crafter = At<CrafterState>(manager, crafterCell);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(crafter, 13000006));
        Tick(world, 0.2f);
        Assert.AreEqual(13000006, manager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Tick(world, 0.2f);

        using var owner = manager.CreateEntityQuery(typeof(FluidConfig));
        Entity fluidConfig = owner.GetSingletonEntity();
        var topology = manager.GetComponentObject<FluidNetworkWorldState>(fluidConfig).Topology;
        FluidNetwork NetworkAt(int2 cell) => topology.NetworkByBuilding[At<FluidPipeState>(manager, cell)];
        var water = NetworkAt(waterCell);
        water.FluidId = TestWaterId;
        water.Amount = 1;
        var steam = NetworkAt(steamCell);
        steam.FluidId = TestSteamId;
        steam.Amount = 1;
        var inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Output, 3);
        FluidInventoryUtility.SetAmount(ref inventory, TestSteamId, FluidInventoryMode.Output, 3);

        using var registry = manager.CreateEntityQuery(typeof(RecipeRegistry));
        var recipes = manager.GetBuffer<RecipeConfigElement>(registry.GetSingletonEntity());
        int recipeIndex = 0;
        while (recipes[recipeIndex].Id != 13000006)
        {
            recipeIndex++;
        }
        var recipe = recipes[recipeIndex];
        recipe.FluidIngredients.Add(new FluidRecipeAmount { FluidId = TestSteamId, Amount = 2 });
        recipe.FluidOutputs.Add(new FluidRecipeAmount { FluidId = TestWaterId, Amount = 2 });
        recipes[recipeIndex] = recipe;

        world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + 0.1, 0.1f));
        double Amount(int fluidId, FluidInventoryMode mode) =>
            FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(crafter, true), fluidId, mode);
        UpdateFluidTransferPhases(world);

        Assert.That(Amount(TestWaterId, FluidInventoryMode.Input), Is.EqualTo(0.2).Within(0.000001));
        Assert.That(Amount(TestSteamId, FluidInventoryMode.Input), Is.EqualTo(0.2).Within(0.000001));
        Assert.That(Amount(TestWaterId, FluidInventoryMode.Output), Is.EqualTo(2.6).Within(0.000001));
        Assert.That(Amount(TestSteamId, FluidInventoryMode.Output), Is.EqualTo(3).Within(0.000001));
        Assert.That(NetworkAt(upperCell).Amount, Is.EqualTo(0.2).Within(0.000001));
        Assert.That(NetworkAt(lowerCell).Amount, Is.EqualTo(0.2).Within(0.000001));
        Assert.AreEqual(TestWaterId, NetworkAt(upperCell).FluidId);

        inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Input, 2);
        FluidInventoryUtility.SetAmount(ref inventory, TestSteamId, FluidInventoryMode.Input, 2);
        UpdateFluidTransferPhases(world);
        Assert.That(Amount(TestWaterId, FluidInventoryMode.Output) + Amount(TestSteamId, FluidInventoryMode.Output),
            Is.EqualTo(5.2).Within(0.000001));
        Assert.Less(Amount(TestSteamId, FluidInventoryMode.Output), 3);

        inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Input, 1.9);
        double previousOutput = Amount(TestWaterId, FluidInventoryMode.Output);
        UpdateFluidTransferPhases(world);
        Assert.That(Amount(TestWaterId, FluidInventoryMode.Input), Is.EqualTo(2).Within(0.000001));
        Assert.AreEqual(previousOutput, Amount(TestWaterId, FluidInventoryMode.Output));

        recipe.FluidIngredients.Clear();
        recipe.FluidIngredients.Add(new FluidRecipeAmount { FluidId = TestWaterId, Amount = 0.1 });
        recipes = manager.GetBuffer<RecipeConfigElement>(registry.GetSingletonEntity());
        recipes[recipeIndex] = recipe;
        inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Input, 0);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Output, 0);
        foreach (int2 cell in new[] { upperCell, lowerCell })
        {
            var network = NetworkAt(cell);
            network.Amount = 0;
            network.FluidId = 0;
        }
        water.Amount = 64;
        UpdateFluidTransferPhases(world);
        Assert.That(Amount(TestWaterId, FluidInventoryMode.Input), Is.LessThan(0.1));
        UpdateFluidTransferPhases(world);
        double inputAfterTopUp = Amount(TestWaterId, FluidInventoryMode.Input);
        Assert.AreEqual(0.1, inputAfterTopUp);
        Assert.That(water.Amount + inputAfterTopUp, Is.EqualTo(64).Within(1e-12));
        inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Output, 0.2);
        double waterBeforeOutput = water.Amount;
        UpdateFluidTransferPhases(world);
        Assert.Greater(water.Amount, waterBeforeOutput, "A rounding remainder must allow the connected network to receive output.");

        // 틱 후반의 재입고를 막아 제작 시작 시 실제로 소비한 양을 확인한다.
        var transport = world.GetExistingSystemManaged<FluidTransportApplySystem>();
        transport.Enabled = false;
        Tick(world, 0.2f);
        transport.Enabled = true;
        Assert.IsTrue(manager.GetComponentData<CrafterState>(crafter).IsCraftingActive);
        Assert.AreEqual(0, Amount(TestWaterId, FluidInventoryMode.Input));

        recipe.FluidIngredients.Clear();
        recipe.FluidIngredients.Add(new FluidRecipeAmount { FluidId = TestWaterId, Amount = 101 });
        recipe.FluidOutputs.Clear();
        recipe.FluidOutputs.Add(new FluidRecipeAmount { FluidId = TestSteamId, Amount = 2 });
        recipes = manager.GetBuffer<RecipeConfigElement>(registry.GetSingletonEntity());
        recipes[recipeIndex] = recipe;
        inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, TestWaterId, FluidInventoryMode.Input, 199.8);
        FluidInventoryUtility.SetAmount(ref inventory, TestSteamId, FluidInventoryMode.Output, 99);
        var definitions = manager.GetBuffer<FluidDefinitionElement>(fluidConfig, true);
        Assert.IsFalse(FluidInventoryUtility.CanApplyOutputs(inventory, recipe.FluidOutputs, definitions));
        FluidInventoryUtility.SetAmount(ref inventory, TestSteamId, FluidInventoryMode.Output, 98);
        Assert.IsTrue(FluidInventoryUtility.CanApplyOutputs(inventory, recipe.FluidOutputs, definitions));
        UpdateFluidTransferPhases(world);
        Assert.That(Amount(TestWaterId, FluidInventoryMode.Input), Is.EqualTo(200).Within(0.000001));
    }

    [UnityTest]
    public IEnumerator FluidTankPublishesEveryOuterFaceAndOneSharedCapacity()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var origin = new int2(10, 12);
        SpawnBuilding(manager, 11000014, origin, DirectionEnum.Right);
        foreach (int2 cell in new[] { new int2(10, 14), new int2(11, 14), new int2(12, 12), new int2(12, 13),
                     new int2(10, 11), new int2(11, 11), new int2(9, 12), new int2(9, 13) })
        {
            SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        }
        Tick(world, 0.2f);

        using var owner = manager.CreateEntityQuery(typeof(FluidConfig));
        var state = manager.GetComponentObject<FluidNetworkWorldState>(owner.GetSingletonEntity());
        Entity tank = At<FluidBuilding>(manager, origin);
        int tankIndex = state.Members.FindIndex(member => member.Building == tank);
        Assert.GreaterOrEqual(tankIndex, 0);
        Assert.AreEqual(8, state.Connections.FindAll(edge => edge.First == tankIndex || edge.Second == tankIndex).Count);
        Assert.AreEqual(80, state.Topology.NetworkByBuilding[tank].Capacity);
    }

    private struct IgnoreMinerals : ResourceGenerationUtility.IMineralOutput
    {
        public void Record(int configIndex, int2 cell, in ResourceNode node) { }
    }

    private static void ConfigureFullSpringPatches(DynamicBuffer<ResourceGenerationConfigElement> resources)
    {
        for (int i = 0; i < resources.Length; i++)
        {
            // 반경 1인 샘이 광맥에 전부 가려지지 않도록 새 청크에는 수원만 생성한다.
            var config = resources[i];
            config.Weight = config.IsFluidSource ? 1f : 0f;
            if (config.IsFluidSource)
            {
                config.IsLake = false;
                config.MinPatchRadius = 1;
                config.MaxPatchRadius = 1;
                config.CellFillChance = 1f;
            }
            resources[i] = config;
        }
    }

    private static List<int2> SpringCells(EntityManager manager, int2 chunk)
    {
        using var generation = manager.CreateEntityQuery(typeof(ResourceGenerationSettings), typeof(ResourceGenerationConfigElement));
        var resources = generation.GetSingletonBuffer<ResourceGenerationConfigElement>();
        ConfigureFullSpringPatches(resources);
        uint seed = generation.GetSingleton<ResourceGenerationSettings>().WorldSeed;
        using var occupied = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var sources = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        ResourceGenerationUtility.SampleChunkResources(chunk, seed, resources, new IgnoreMinerals(), occupied, sources, default);
        var cells = new List<int2>();
        foreach (var source in sources)
        {
            if (ResourceGenerationUtility.TryClaimFluidSource(source.Cell, int2.zero, occupied))
                cells.Add(source.Cell);
        }
        return cells;
    }

    [UnityTest]
    public IEnumerator NewSpringsAvoidActiveAndInactiveFootprintsButKeepTheOtherCandidates()
    {
        using var world = CreateWorld("Spring occupancy");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var chunk = new int2(3, 0);
        var cells = SpringCells(manager, chunk);
        Assert.GreaterOrEqual(cells.Count, 3);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, cells[0], DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, cells[1], DirectionEnum.Up);
        Tick(world);
        manager.SetEnabled(At<BuildingIdentity>(manager, cells[1]), false);
        Tick(world);
        using var requests = manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue));
        manager.GetBuffer<ChunkLoadRequestElement>(requests.GetSingletonEntity()).Add(new ChunkLoadRequestElement(chunk));
        var candidate = new PlacementRequestCandidateElement(TestBuildingIds.PowerPole, new int2(1), cells[2]);
        var request = BuildingPlacementRequestUtility.Submit(manager,
            new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
        ulong token = WorldUiRequestFeedbackRelay.Register(world, _ => { });
        try
        {
            WorldUiRequestFeedbackRelay.Track(manager, token, request);
            world.GetExistingSystem<ChunkLoadCommandSystem>().Update(world.Unmanaged);
            world.GetExistingSystem<ResourceGenerationCommandSystem>().Update(world.Unmanaged);
            world.GetExistingSystem<BuildingPlacementCommandSystem>().Update(world.Unmanaged);
            manager.CompleteAllTrackedJobs();
            Assert.IsFalse(manager.HasComponent<WorldUiBuildingCommandResult>(request));
            using var nodes = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
            using var positions = nodes.ToComponentDataArray<GridPosition>(Allocator.Temp);
            foreach (var position in positions) Assert.AreNotEqual(cells[2], position.Value);
            using var before = manager.CreateEntityQuery(typeof(FluidSourceElement));
            foreach (var existing in before.GetSingletonBuffer<FluidSourceElement>(true))
                Assert.AreNotEqual(cells[2], existing.Cell);
            world.GetExistingSystemManaged<EndCommandEntityCommandBufferSystem>().Update();
            manager.CompleteAllTrackedJobs();
            var result = manager.GetComponentData<WorldUiBuildingCommandResult>(request);
            Assert.AreEqual(0, result.AcceptedCount);
            Assert.AreEqual(PlacementValidationCode.ReservedForFluidIntake, result.Rejection);
        }
        finally
        {
            WorldUiRequestFeedbackRelay.Unregister(token);
        }
        using var sources = manager.CreateEntityQuery(typeof(FluidSourceElement));
        var generated = new HashSet<int2>();
        foreach (var source in sources.GetSingletonBuffer<FluidSourceElement>(true))
        {
            if (!ChunkUtility.ToChunkPosition(source.Cell).Equals(chunk)) continue;
            Assert.IsTrue(generated.Add(source.Cell));
            var node = At<ResourceNode>(manager, source.Cell);
            Assert.AreNotEqual(Entity.Null, node);
            Assert.AreEqual(source.FluidId, manager.GetComponentData<ResourceNode>(node).FluidId);
        }
        Assert.IsFalse(generated.Contains(cells[0]), "활성 설비의 자리");
        Assert.IsFalse(generated.Contains(cells[1]), "비활성 설비의 자리");
        CollectionAssert.AreEquivalent(cells.GetRange(2, cells.Count - 2), generated);
    }

    [UnityTest]
    public IEnumerator FluidProductionUsesBakedSceneAndResumesAfterDemolitionCancellation()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        // 수량 검증용 생산 라인은 주 시설과 기존 전신주 범위 안의 고정 위치를 사용한다.
        var intakeCell = new int2(4, 5);
        var waterPipeCell = new int2(5, 5);
        var steamCrafterCell = new int2(6, 5);
        var steamPipeCell = new int2(8, 5);
        var ironCrafterCell = new int2(9, 5);
        using var sources = manager.CreateEntityQuery(typeof(FluidSourceElement));
        Assert.IsFalse(sources.GetSingletonBuffer<FluidSourceElement>(true).IsEmpty);
        SetTestFluidSources(manager, intakeCell, new int2(4, 4));
        RegisterAlternateLiquid(manager);
        var initialSources = sources.GetSingletonBuffer<FluidSourceElement>();
        initialSources[1] = new FluidSourceElement
        {
            Cell = new int2(4, 4), FluidId = TestAlternateLiquidId
        };

        using var generation = manager.CreateEntityQuery(typeof(ResourceGenerationSettings), typeof(ResourceGenerationConfigElement));
        ConfigureFullSpringPatches(generation.GetSingletonBuffer<ResourceGenerationConfigElement>());
        using var chunkRequests = manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue));
        int2[] distantChunks = { new(-4, -1), new(3, 0), new(3, 1) };
        var requests = manager.GetBuffer<ChunkLoadRequestElement>(chunkRequests.GetSingletonEntity());
        foreach (int2 chunk in distantChunks)
            requests.Add(new ChunkLoadRequestElement(chunk));
        requests.Add(new ChunkLoadRequestElement(distantChunks[0]));
        Tick(world, 0.2f);

        var sourcesPerChunk = new Dictionary<int2, int>();
        foreach (int2 chunk in distantChunks)
        {
            sourcesPerChunk.Add(chunk, 0);
        }
        var visitedCells = new HashSet<int2>();
        using var index = manager.CreateEntityQuery(typeof(ResourceSpatialIndex));
        var graphics = world.GetExistingSystemManaged<EntitiesGraphicsSystem>();
        bool canResolveMaterials = graphics != null && EntitiesGraphicsSystem.EntitiesGraphicsEnabled;
        if (canResolveMaterials)
        {
            world.GetExistingSystemManaged<ResourceTilePresentationSystem>().Update();
            manager.CompleteAllTrackedJobs();
        }
        var waterAtlas = UnityEngine.Resources.Load<UnityEngine.Texture2D>("Sprites/Resource/Atlases/WaterSpring");
        Assert.IsNotNull(waterAtlas);
        Assert.AreEqual(ResourceTileAtlasLayout.ConnectedAtlasSize, waterAtlas.width);
        var waterTileScale = ResourceTileAtlasLayout.GetTileUv(0, usesConnectedAtlas: true).size;
        var published = sources.GetSingletonBuffer<FluidSourceElement>(true);
        var resourceMap = index.GetSingleton<ResourceSpatialIndex>().Map;
        int northwestCount = 0;
        for (int i = 2; i < published.Length; i++)
        {
            Assert.AreEqual(TestWaterId, published[i].FluidId);
            int2 cell = published[i].Cell;
            Assert.IsTrue(visitedCells.Add(cell));
            int2 chunk = ChunkUtility.ToChunkPosition(cell);
            Assert.IsTrue(sourcesPerChunk.ContainsKey(chunk));
            sourcesPerChunk[chunk]++;
            Assert.IsTrue(resourceMap.TryGetValue(cell, out Entity entity));
            Assert.AreEqual(TestWaterId, manager.GetComponentData<ResourceNode>(entity).FluidId);
            Assert.IsTrue(manager.HasComponent<MaterialMeshInfo>(entity));
            Assert.IsTrue(manager.HasComponent<WaterShoreNeighbors>(entity));
            Assert.IsTrue(math.all(manager.GetComponentData<RenderBounds>(entity).Value.Extents.xy >= 0.75f));
            if (canResolveMaterials)
            {
                // 실제 Burst 작업에서도 북서쪽 비트(128)가 음수로 변환되지 않아야 한다.
                float mask = manager.GetComponentData<WaterShoreNeighbors>(entity).Value;
                bool northwest = resourceMap.TryGetValue(cell + new int2(-1, 1), out var other) &&
                    manager.GetComponentData<ResourceNode>(other).FluidId == TestWaterId;
                Assert.That(mask, Is.InRange(0f, 255f));
                Assert.AreEqual(northwest, mask >= 128f, $"수원 마스크 {cell}");
                if (northwest) northwestCount++;
            }
            var selection = manager.GetComponentData<MaterialMeshInfo>(entity);
            var material = canResolveMaterials && selection.Material >= 0
                ? graphics.GetMaterial(selection.MaterialID)
                : manager.GetSharedComponent<RenderMeshArray>(entity).GetMaterial(selection);
            Assert.IsNotNull(material, $"Water has no material at {cell}.");
            Assert.AreEqual("Planet Miner/Water Shore", material.shader.name);
            Assert.AreSame(waterAtlas, material.GetTexture("_BaseMap"), $"Wrong water atlas at {cell}.");
            Assert.AreEqual(waterTileScale, material.GetTextureScale("_BaseMap"), $"Wrong water tile size at {cell}.");
        }
        if (canResolveMaterials) Assert.Greater(northwestCount, 0);
        foreach (int count in sourcesPerChunk.Values)
        {
            Assert.Greater(count, 1, "포화 수원 패치는 청크 한 칸 제한을 사용하지 않는다.");
        }

        SpawnBuilding(manager, 11000015, intakeCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, waterPipeCell, DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.Crafter, steamCrafterCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, steamPipeCell, DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.Crafter, ironCrafterCell, DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, new int2(6, 3), DirectionEnum.Up);
        Tick(world, 0.2f);

        Entity steamCrafter = At<CrafterState>(manager, steamCrafterCell);
        Entity ironCrafter = At<CrafterState>(manager, ironCrafterCell);
        Assert.AreNotEqual(Entity.Null, steamCrafter);
        Assert.AreNotEqual(Entity.Null, ironCrafter);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(steamCrafter, 13000006));
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(ironCrafter, 13000007));
        Tick(world, 0.2f);
        Assert.AreEqual(13000006, manager.GetComponentData<CrafterState>(steamCrafter).SelectedRecipeId);
        Assert.AreEqual(13000007, manager.GetComponentData<CrafterState>(ironCrafter).SelectedRecipeId);
        var ironInventory = manager.GetBuffer<StorageSlotElement>(ironCrafter);
        ironInventory[0] = new StorageSlotElement(ItemIndex.Iron, 8);
        TickUntil(world, () => manager.GetBuffer<ProductSlotElement>(ironCrafter).Length > 0);
        Assert.AreEqual(ItemIndex.Iron_Stick, manager.GetBuffer<ProductSlotElement>(ironCrafter)[0].ItemType);

        var siteCell = new int2(6, 8);
        var waitingPipeCell = new int2(4, 8);
        SpawnBuilding(manager, 11000012, waitingPipeCell, DirectionEnum.Up);
        Tick(world, 0.2f);
        Entity waitingPipe = At<FluidPipeState>(manager, waitingPipeCell);
        manager.SetComponentData(waitingPipe, new FluidPipeState { PendingFluidId = TestSteamId });
        var candidate = new PlacementRequestCandidateElement(11000012, new int2(1), siteCell)
        {
            Settings = new PlannedBuildingSettings
            {
                InitialPipeFluidId = TestSteamId
            }
        };
        BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
        Tick(world, 0.2f);
        Assert.AreNotEqual(Entity.Null, At<ConstructionSite>(manager, siteCell));

        Entity intake = At<FluidBuilding>(manager, intakeCell);
        Entity waterPipe = At<FluidPipeState>(manager, waterPipeCell);
        using var fluidConfig = manager.CreateEntityQuery(typeof(FluidConfig));
        var fluidState = manager.GetComponentObject<FluidNetworkWorldState>(fluidConfig.GetSingletonEntity());
        ulong connectionOrder = fluidState.ConnectionOrders[(intake, waterPipe)];
        DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.BuildingDemolition, intake, ItemIndex.None);
        TickUntil(world, () => manager.HasComponent<PendingBuildingDemolition>(intake) &&
            manager.GetComponentData<PendingBuildingDemolition>(intake).Task != Entity.Null);
        Assert.AreEqual(connectionOrder, fluidState.ConnectionOrders[(intake, waterPipe)]);
        var intakeInventory = manager.GetBuffer<FluidInventoryElement>(intake);
        FluidInventoryUtility.SetAmount(ref intakeInventory, TestWaterId, FluidInventoryMode.Output, 6);
        var waterNetwork = fluidState.Topology.NetworkByBuilding[waterPipe];
        waterNetwork.Amount = 0;
        waterNetwork.FluidId = 0;
        UpdateFluidTransferPhases(world);
        Assert.AreEqual(0, waterNetwork.Amount);

        Entity site = At<ConstructionSite>(manager, siteCell);
        var settings = manager.GetComponentData<PlannedBuildingSettings>(site);
        Assert.AreEqual(TestSteamId, settings.InitialPipeFluidId);
        Assert.AreEqual(TestSteamId, manager.GetComponentData<FluidPipeState>(waitingPipe).PendingFluidId);

        Entity demolition = manager.GetComponentData<PendingBuildingDemolition>(intake).Task;
        DroneTaskRequestUtility.SubmitCancel(manager, demolition);
        TickUntil(world, () => !manager.HasComponent<PendingBuildingDemolition>(intake));
        Assert.IsTrue(manager.Exists(intake));
        Assert.AreEqual(connectionOrder, fluidState.ConnectionsByBuilding[intake][0].Order);
        Assert.Greater(fluidState.Topology.NetworkByBuilding[waterPipe].Amount, 0,
            "Water should flow on the tick the cancellation is published.");
    }

    [UnityTest]
    public IEnumerator FluidPumpTransfersOnlyItsAllocatedPowerShare()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var intakeCell = new int2(5, 4);
        var inputCell = new int2(6, 4);
        var pumpCell = new int2(7, 4);
        var outputCell = new int2(8, 4);
        SetTestFluidSources(manager, intakeCell, new int2(5, 5));
        SpawnBuilding(manager, 11000015, intakeCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, inputCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000013, pumpCell, DirectionEnum.Right);
        SpawnBuilding(manager, 11000012, outputCell, DirectionEnum.Up);
        Tick(world, 0.2f);
        using var owner = manager.CreateEntityQuery(typeof(FluidConfig));
        var state = manager.GetComponentObject<FluidNetworkWorldState>(owner.GetSingletonEntity());
        Entity pump = At<FluidPumpWorkPreparation>(manager, pumpCell);
        Assert.AreEqual(DirectionEnum.Right, manager.GetComponentData<Direction>(pump).dir);
        Entity input = At<FluidPipeState>(manager, inputCell);
        Entity output = At<FluidPipeState>(manager, outputCell);
        TickUntil(world, () => state.Topology.NetworkByBuilding[input].Amount >= 2);
        Assert.AreNotSame(state.Topology.NetworkByBuilding[input], state.Topology.NetworkByBuilding[output]);
        Assert.AreEqual(0, state.Topology.NetworkByBuilding[output].Amount);

        // 같은 이송 시스템에 이미 확정된 반전력을 게시한다. 발전망 계산의 자체 검증과 분리한다.
        manager.SetComponentData(pump, new PowerDemand { RequestedEnergy = 0.5f });
        manager.SetComponentEnabled<PowerDemand>(pump, true);
        manager.SetComponentData(pump, new PowerSupplyResult { SupplyRatio = 0.5f, AllocatedEnergy = 0.25f });
        UpdateFluidTransferPhases(world);
        Assert.That(state.Topology.NetworkByBuilding[output].Amount, Is.EqualTo(0.6).Within(0.000001));
        Assert.That(state.Topology.NetworkByBuilding[input].Amount, Is.EqualTo(1.4).Within(0.000001));

        // 정산 전 재고가 같다면 승인된 양쪽 값을 그대로 반영해야 한다. 증가량만 다시 한도로 쓰면 정상 이송이 막힌다.
        var inputNetwork = state.Topology.NetworkByBuilding[input];
        var outputNetwork = state.Topology.NetworkByBuilding[output];
        double initialAmount = System.Math.Pow(2, 77);
        double transfer = System.Math.Pow(2, 24);
        inputNetwork.Amount = inputNetwork.Capacity = initialAmount;
        outputNetwork.Amount = 9.8e-10;
        outputNetwork.Capacity = 2 * transfer;
        var pumpConfig = manager.GetComponentData<FluidBuilding>(pump);
        pumpConfig.Config.MaximumTransferPerSecond = transfer * 16;
        manager.SetComponentData(pump, pumpConfig);
        world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + 0.0625, 0.0625f));
        manager.SetComponentData(pump, new PowerDemand { RequestedEnergy = 0.3125f });
        manager.SetComponentData(pump, new PowerSupplyResult { SupplyRatio = 1, AllocatedEnergy = 0.3125f });
        UpdateFluidTransferPhases(world);
        Assert.AreEqual(initialAmount - transfer, inputNetwork.Amount);
        Assert.AreEqual(transfer, outputNetwork.Amount);
    }

    [UnityTest]
    public IEnumerator PendingFluidStorageStopsOnlyTransfersThroughItsOwnConnections()
    {
        using var world = CreateWorld("Fluid logistics");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var inletCell = new int2(7, 4);
        var sidePipeCell = new int2(6, 4);
        var pumpCell = new int2(7, 6);
        var outletCell = new int2(7, 7);
        SpawnBuilding(manager, 11000012, sidePipeCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000014, inletCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000013, pumpCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000014, outletCell, DirectionEnum.Up);
        Tick(world, 0.2f);

        Entity inlet = At<FluidBuilding>(manager, inletCell);
        Entity outlet = At<FluidBuilding>(manager, outletCell);
        Entity pump = At<FluidPumpWorkPreparation>(manager, pumpCell);
        Entity sidePipe = At<FluidBuilding>(manager, sidePipeCell);
        using var owner = manager.CreateEntityQuery(typeof(FluidConfig));
        var state = manager.GetComponentObject<FluidNetworkWorldState>(owner.GetSingletonEntity());
        var source = state.Topology.NetworkByBuilding[inlet];
        var target = state.Topology.NetworkByBuilding[outlet];
        Assert.AreSame(source, state.Topology.NetworkByBuilding[sidePipe]);
        Assert.AreNotSame(source, target);
        source.FluidId = TestWaterId;
        source.Amount = 4;
        world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + 0.0625, 0.0625f));
        manager.SetComponentData(pump, new PowerDemand { RequestedEnergy = 1 });
        manager.SetComponentEnabled<PowerDemand>(pump, true);
        manager.SetComponentData(pump, new PowerSupplyResult { SupplyRatio = 1, AllocatedEnergy = 1 });
        var preparation = world.GetExistingSystemManaged<FluidPumpWorkPreparationSystem>();

        foreach (Entity pending in new[] { outlet, inlet })
        {
            manager.AddComponent<PendingBuildingDemolition>(pending);
            preparation.Update();
            UpdateFluidTransferPhases(world);
            Assert.IsFalse(manager.GetComponentData<FluidPumpWorkPreparation>(pump).CanTransfer);
            Assert.AreEqual(4, source.Amount);
            Assert.AreEqual(0, target.Amount);
            manager.RemoveComponent<PendingBuildingDemolition>(pending);
        }

        // 승인 취소 후 기존 접속으로 다시 이송한다. 같은 망의 다른 구성원은 이 펌프의 접속이 아니다.
        manager.AddComponent<PendingBuildingDemolition>(sidePipe);
        preparation.Update();
        UpdateFluidTransferPhases(world);
        double expected = manager.GetComponentData<FluidBuilding>(pump).Config.MaximumTransferPerSecond * 0.0625;
        Assert.IsTrue(manager.GetComponentData<FluidPumpWorkPreparation>(pump).CanTransfer);
        Assert.AreEqual(4 - expected, source.Amount);
        Assert.AreEqual(expected, target.Amount);
    }

    [Test]
    public void PipeBatchWaitsForSelectedFluidAndPublishesConnectedFaces()
    {
        using var world = new World(nameof(PipeBatchWaitsForSelectedFluidAndPublishesConnectedFaces));
        var manager = world.EntityManager;
        var config = manager.CreateEntity(typeof(FluidConfig));
        manager.SetComponentData(config, new FluidConfig { MaximumNetworkSpan = 64 });
        using var configQuery = manager.CreateEntityQuery(typeof(FluidConfig));

        Entity CreatePipe(int x, int preferredFluid = 0)
        {
            var pipe = manager.CreateEntity(typeof(FluidBuilding), typeof(GridPosition), typeof(Direction),
                typeof(BuildingFootprint), typeof(PlacementStamp), typeof(FluidPipeState));
            manager.SetComponentData(pipe, new FluidBuilding
            {
                Config = new BuildingFluidConfig { Role = FluidBuildingRole.Pipe, NetworkCapacity = 2 }
            });
            manager.SetComponentData(pipe, new GridPosition { Value = new int2(x, 0) });
            manager.SetComponentData(pipe, new BuildingFootprint { Size = new int2(1) });
            manager.SetComponentData(pipe, new FluidPipeState { PendingFluidId = preferredFluid });
            return pipe;
        }

        var waterPipe = CreatePipe(0);
        var steamPipe = CreatePipe(3);
        FluidNetworkPublication.Publish(manager, configQuery);
        var state = manager.GetComponentObject<FluidNetworkWorldState>(config);
        FluidNetwork Network(Entity pipe) => state.Topology.NetworkByBuilding[pipe];
        Network(waterPipe).FluidId = TestWaterId;
        Network(waterPipe).Amount = 1;
        Network(steamPipe).FluidId = TestSteamId;
        Network(steamPipe).Amount = 1;

        var candidates = new List<PlacementRequestCandidateElement>
        {
            new(11000012, new int2(1), new int2(1, 0)),
            new(11000012, new int2(1), new int2(2, 0))
        };
        var options = new SortedSet<int>();
        BuildingToolWorld.ReadAdjacentPipeFluids(manager, candidates, options);
        CollectionAssert.AreEqual(new[] { TestWaterId, TestSteamId }, options);

        Network(steamPipe).FluidId = 0;
        Network(steamPipe).Amount = 0;
        var first = CreatePipe(1, TestSteamId);
        var second = CreatePipe(2, TestSteamId);
        FluidNetworkPublication.Publish(manager, configQuery);
        foreach (var pipe in new[] { first, second })
        {
            Assert.AreEqual(0, Network(pipe).Amount);
            Assert.AreEqual(TestSteamId, manager.GetComponentData<FluidPipeState>(pipe).PendingFluidId);
            Assert.AreEqual(0, manager.GetComponentData<FluidPipeState>(pipe).ConnectedFaces);
        }

        Network(steamPipe).FluidId = TestSteamId;
        Network(steamPipe).Amount = 1;
        FluidNetworkPublication.Publish(manager, configQuery);
        Assert.AreSame(Network(steamPipe), Network(first));
        Assert.AreSame(Network(first), Network(second));
        Assert.AreNotSame(Network(waterPipe), Network(first));
        Assert.AreEqual(1, Network(first).Amount);
        Assert.AreEqual(0, manager.GetComponentData<FluidPipeState>(first).PendingFluidId);
        Assert.AreEqual(0, manager.GetComponentData<FluidPipeState>(second).PendingFluidId);
        Assert.AreEqual(2, manager.GetComponentData<FluidPipeState>(first).ConnectedFaces);
        Assert.AreEqual(10, manager.GetComponentData<FluidPipeState>(second).ConnectedFaces);
        Assert.AreEqual(0, manager.GetComponentData<FluidPipeState>(waterPipe).ConnectedFaces);

        Network(waterPipe).FluidId = 0;
        Network(waterPipe).Amount = 0;
        FluidNetworkPublication.Publish(manager, configQuery);
        Assert.AreSame(Network(waterPipe), Network(first));
        Assert.AreEqual(10, manager.GetComponentData<FluidPipeState>(first).ConnectedFaces);
    }

    [Test]
    public void FluidTopologyUsesConnectedSupplyOrderAndDiscardsOnlyRemovedCapacity()
    {
        var waterPipe = StorageMember(1, 0, 32);
        var tank = StorageMember(2, 3, 64);
        var steamPipe = StorageMember(3, 3, 2);
        var firstBridge = StorageMember(4, 1, 2);
        var secondBridge = StorageMember(5, 2, 2);
        var water = new FluidNetwork { FluidId = TestWaterId, Amount = 48, Capacity = 96, FirstConnectionOrder = 1 };
        water.Members.Add(waterPipe);
        water.Members.Add(tank);
        var steam = new FluidNetwork { FluidId = TestSteamId, Amount = 2, Capacity = 2, FirstConnectionOrder = 2 };
        steam.Members.Add(steamPipe);
        var members = new[] { waterPipe, firstBridge, secondBridge, steamPipe };
        var links = new[]
        {
            new FluidStorageConnection(0, 1, new int2(0, 0), DirectionEnum.Right),
            new FluidStorageConnection(1, 2, new int2(1, 0), DirectionEnum.Right),
            new FluidStorageConnection(2, 3, new int2(2, 0), DirectionEnum.Right)
        };
        var supplies = new Dictionary<(Entity Member, int FluidId), ulong>
        {
            [(waterPipe.Building, TestWaterId)] = 20,
            [(steamPipe.Building, TestSteamId)] = 10
        };
        ulong order = 20;
        var drained = FluidNetworkTopology.Rebuild(members, links, new[] { water, steam }, supplies, 64, ref order);
        Assert.AreEqual(16, drained.NetworkByBuilding[waterPipe.Building].Amount);
        Assert.AreSame(drained.NetworkByBuilding[steamPipe.Building], drained.NetworkByBuilding[firstBridge.Building]);
        Assert.AreEqual(1, drained.BlockedConnections.Count);
        Assert.AreEqual(0, drained.BlockedConnections[0].First);

        var depleted = drained.NetworkByBuilding[steamPipe.Building];
        depleted.Amount = 0;
        depleted.FluidId = 0;
        var recovered = FluidNetworkTopology.Rebuild(members, links, drained.Networks, supplies, 64, ref order);
        Assert.AreEqual(0, recovered.BlockedConnections.Count);
        Assert.AreEqual(1, recovered.Networks.Count);
        Assert.AreEqual(16, recovered.Networks[0].Amount);
    }

    [Test]
    public void FluidNetworkSplitDoesNotPublishUnrepresentableShares()
    {
        const double tankCapacity = 1152921504606846976d;
        var pipe = StorageMember(1, 0, 2);
        var demolished = StorageMember(2, 1, 2);
        var tank = new FluidStorageMember(new Entity { Index = 3, Version = 1 }, new int2(2, 0), new int2(2), tankCapacity);
        var oldNetwork = new FluidNetwork
        {
            Amount = tankCapacity, Capacity = tankCapacity + 4, FluidId = TestWaterId, FirstConnectionOrder = 1
        };
        oldNetwork.Members.AddRange(new[] { pipe, demolished, tank });

        var supplies = new Dictionary<(Entity Member, int FluidId), ulong>();
        ulong order = 1;
        var split = FluidNetworkTopology.Rebuild(new[] { pipe, tank }, System.Array.Empty<FluidStorageConnection>(),
            new[] { oldNetwork }, supplies, 64, ref order);
        Assert.AreEqual(2, split.Networks.Count);
        Assert.AreEqual(0, split.NetworkByBuilding[pipe.Building].Amount);
        Assert.AreEqual(0, split.NetworkByBuilding[pipe.Building].FluidId);
        Assert.AreEqual(tankCapacity, split.NetworkByBuilding[tank.Building].Amount);
    }

    [Test]
    public void FluidNetworkSplitKeepsSmallMemberWithinItsCapacity()
    {
        const double tankCapacity = 18014398509481988d;
        var tank = StorageMember(1, 0, tankCapacity);
        var pipe = StorageMember(2, 1, 2);
        var oldNetwork = new FluidNetwork
        {
            Amount = tankCapacity, Capacity = tankCapacity + 2, FluidId = TestWaterId, FirstConnectionOrder = 1
        };
        oldNetwork.Members.AddRange(new[] { tank, pipe });
        var supplies = new Dictionary<(Entity Member, int FluidId), ulong>();
        ulong order = 1;
        var link = new FluidStorageConnection(0, 1, tank.Origin, DirectionEnum.Right);
        var unchanged = FluidNetworkTopology.Rebuild(new[] { tank, pipe }, new[] { link },
            new[] { oldNetwork }, supplies, 64, ref order);
        Assert.AreEqual(tankCapacity, unchanged.Networks[0].Amount);

        var split = FluidNetworkTopology.Rebuild(new[] { pipe }, System.Array.Empty<FluidStorageConnection>(),
            new[] { oldNetwork }, supplies, 64, ref order);
        Assert.AreEqual(2, split.NetworkByBuilding[pipe.Building].Amount);
    }

    [TestCase(1, 0d)]
    [TestCase(2, 256d)]
    public void FluidNetworkMergePublishesRepresentableStockAfterCollectingRoundoff(int pipeCount, double expectedGain)
    {
        const double tankCapacity = 1152921504606846976d;
        var first = new FluidNetwork { Amount = tankCapacity, Capacity = tankCapacity, FluidId = TestWaterId, FirstConnectionOrder = 1 };
        var previous = new List<FluidNetwork> { first };
        var members = new List<FluidStorageMember> { StorageMember(1, 0, tankCapacity) };
        first.Members.Add(members[0]);
        var links = new List<FluidStorageConnection>();
        for (int i = 1; i <= pipeCount; i++)
        {
            var member = StorageMember(i + 1, i, 192);
            var pipeNetwork = new FluidNetwork { Amount = 192, Capacity = 192, FluidId = TestWaterId, FirstConnectionOrder = (ulong)i + 1 };
            pipeNetwork.Members.Add(member);
            previous.Add(pipeNetwork);
            members.Add(member);
            links.Add(new FluidStorageConnection(i - 1, i, members[i - 1].Origin, DirectionEnum.Right));
        }
        var supplies = new Dictionary<(Entity Member, int FluidId), ulong>();
        ulong order = (ulong)previous.Count;
        var merged = FluidNetworkTopology.Rebuild(members, links, previous, supplies, 64, ref order);
        Assert.AreEqual(1, merged.Networks.Count);
        Assert.AreEqual(expectedGain, merged.Networks[0].Amount - tankCapacity);
        Assert.AreEqual(expectedGain, merged.Networks[0].Capacity - tankCapacity);
    }

    [Test]
    public void FluidNetworkKeepsSupplyPriorityThroughConnectedMemberWithZeroShare()
    {
        const double tankCapacity = 1152921504606846976d;
        var waterPipe = StorageMember(1, 2, 2);
        var tank = new FluidStorageMember(new Entity { Index = 2, Version = 1 }, int2.zero, new int2(2), tankCapacity);
        var bridge = StorageMember(3, 3, 2);
        var steamPipe = StorageMember(4, 4, 2);
        var water = new FluidNetwork
        {
            Amount = tankCapacity, Capacity = tankCapacity + 2, FluidId = TestWaterId, FirstConnectionOrder = 1
        };
        water.Members.AddRange(new[] { waterPipe, tank });
        var steam = new FluidNetwork { Amount = 2, Capacity = 2, FluidId = TestSteamId, FirstConnectionOrder = 2 };
        steam.Members.Add(steamPipe);
        var links = new[]
        {
            new FluidStorageConnection(0, 1, waterPipe.Origin, DirectionEnum.Left),
            new FluidStorageConnection(0, 2, waterPipe.Origin, DirectionEnum.Right),
            new FluidStorageConnection(2, 3, bridge.Origin, DirectionEnum.Right)
        };
        var supplies = new Dictionary<(Entity Member, int FluidId), ulong>
        {
            [(waterPipe.Building, TestWaterId)] = 10,
            [(steamPipe.Building, TestSteamId)] = 20
        };
        ulong order = 20;
        var connected = FluidNetworkTopology.Rebuild(new[] { waterPipe, tank, bridge, steamPipe }, links,
            new[] { water, steam }, supplies, 64, ref order);
        Assert.AreSame(connected.NetworkByBuilding[tank.Building], connected.NetworkByBuilding[bridge.Building]);
        Assert.AreEqual(TestWaterId, connected.NetworkByBuilding[bridge.Building].FluidId);
        Assert.AreEqual(TestSteamId, connected.NetworkByBuilding[steamPipe.Building].FluidId);
    }

    [Test]
    public void FluidTransferSharesSupplyAndDoesNotReusePumpArrivals()
    {
        var source = new FluidTransferBalance { FluidId = TestWaterId, Amount = 6, RemainingSend = 6 };
        var consumer = new FluidTransferBalance { FluidId = TestWaterId, RemainingReceive = 8 };
        var middle = new FluidTransferBalance { RemainingReceive = 8 };
        var remote = new FluidTransferBalance { RemainingReceive = 8 };
        var balances = new List<FluidTransferBalance> { source, consumer, middle, remote };
        var requests = new List<FluidTransferRequest>
        {
            new FluidTransferRequest { Source = source, Target = consumer, RemainingLimit = 4, ConnectionOrder = 1 },
            new FluidTransferRequest { Source = source, Target = middle, RemainingLimit = 6, ConnectionOrder = 2 },
            new FluidTransferRequest { Source = middle, Target = remote, RemainingLimit = 6, ConnectionOrder = 3 }
        };
        FluidTransferAllocation.Allocate(requests, balances);
        Assert.AreEqual(3, consumer.Received);
        Assert.AreEqual(3, middle.Received);
        Assert.AreEqual(0, remote.Received);
    }

    private static FluidStorageMember StorageMember(int entityIndex, int x, double capacity)
    {
        return new FluidStorageMember(new Entity { Index = entityIndex, Version = 1 }, new int2(x, 0), new int2(1), capacity);
    }

    [TestCase(1.5)]
    [TestCase(0.25)]
    public void IndependentFluidSupplyContinuesWhenANearlyFullNetworkCannotRepresentItsSharedAmount(double independentStock)
    {
        double space = System.Math.Pow(2, -52);
        var shared = new FluidTransferBalance { EndpointIndex = 0, FluidId = TestWaterId, Amount = 2 - space, RemainingReceive = space };
        var independent = new FluidTransferBalance { EndpointIndex = 1, RemainingReceive = 2 };
        var balances = new List<FluidTransferBalance> { shared, independent };
        var requests = new List<FluidTransferRequest>();
        for (int i = 0; i < 3; i++)
        {
            double stock = i < 2 ? 1.5 : independentStock;
            var source = new FluidTransferBalance
            {
                EndpointIndex = balances.Count, FluidId = TestWaterId, Amount = stock, RemainingSend = stock
            };
            balances.Add(source);
            requests.Add(new FluidTransferRequest
            {
                Source = source, Target = i < 2 ? shared : independent,
                RemainingLimit = 0.25, ConnectionOrder = (ulong)i + 1
            });
        }
        // 같은 제작기의 다른 출력은 저장소와 유체가 달라도 출고율을 공유한다.
        var direction = new FluidTransferBudget { Remaining = 1 };
        requests[0].DirectionBudget = direction;
        var otherOutput = new FluidTransferBalance { EndpointIndex = 5, FluidId = TestSteamId, Amount = 1.5, RemainingSend = 1.5 };
        var otherTank = new FluidTransferBalance { EndpointIndex = 6, RemainingReceive = 2 };
        balances.Add(otherOutput);
        balances.Add(otherTank);
        requests.Add(new FluidTransferRequest
        {
            Source = otherOutput, Target = otherTank, RemainingLimit = 0.25, DirectionBudget = direction, ConnectionOrder = 4
        });
        var approved = new List<FluidTransferReservationElement>();
        FluidTransferAllocation.Allocate(requests, balances, approved);

        Assert.AreEqual(2 - space, shared.Amount);
        Assert.AreEqual(1.5, requests[0].Source.Amount);
        Assert.AreEqual(1.5, requests[1].Source.Amount);
        Assert.AreEqual(1.5, otherOutput.Amount);
        Assert.AreEqual(0, otherTank.Amount);
        Assert.AreEqual(1, direction.Remaining);
        Assert.AreEqual(0.25, independent.Amount);
        Assert.AreEqual(independentStock - 0.25, requests[2].Source.Amount);
        Assert.AreEqual(1, approved.Count);
        Assert.AreEqual(independentStock, approved[0].SourceBefore);
        Assert.AreEqual(independentStock - 0.25, approved[0].SourceAfter);
        Assert.AreEqual(0, approved[0].TargetBefore);
        Assert.AreEqual(0.25, approved[0].TargetAfter);
    }

    [Test]
    public void FluidEqualSharesKeepDrainedNetworkNonnegative()
    {
        var source = new FluidTransferBalance { FluidId = TestWaterId, Amount = 1.2, RemainingSend = 1.2 };
        var balances = new List<FluidTransferBalance> { source };
        var requests = new List<FluidTransferRequest>();
        for (int i = 0; i < 10; i++)
        {
            var target = new FluidTransferBalance { FluidId = TestWaterId, RemainingReceive = 0.2 };
            balances.Add(target);
            requests.Add(new FluidTransferRequest { Source = source, Target = target, ConnectionOrder = (ulong)i, RemainingLimit = 0.2 });
        }
        FluidTransferAllocation.Allocate(requests, balances);
        Assert.That(source.Amount, Is.GreaterThanOrEqualTo(0).And.LessThan(0.0000000001));
    }

    [TestCase(1e30, 0)]
    [TestCase(6, 1e30)]
    public void FluidTransferWaitsWhenOnlyOneBalanceCanRepresentTheTransfer(double sourceAmount, double targetAmount)
    {
        var source = new FluidTransferBalance { FluidId = TestWaterId, Amount = sourceAmount, RemainingSend = sourceAmount };
        var target = new FluidTransferBalance { Amount = targetAmount, RemainingReceive = 1e20 };
        var request = new FluidTransferRequest { Source = source, Target = target, RemainingLimit = 1.2 };
        FluidTransferAllocation.Allocate(new List<FluidTransferRequest> { request }, new List<FluidTransferBalance> { source, target });
        Assert.AreEqual(sourceAmount, source.Amount);
        Assert.AreEqual(targetAmount, target.Amount);
        Assert.AreEqual(0, source.Sent);
        Assert.AreEqual(0, target.Received);
        Assert.AreEqual(0, target.FluidId);
    }

    [Test]
    public void LargeFluidBalancesTransferOnlyTheQuantityBothSidesCanRepresent()
    {
        const double largeAmount = 1152921504606846976d; // 2^60
        var source = new FluidTransferBalance { FluidId = TestWaterId, Amount = largeAmount, RemainingSend = largeAmount };
        var target = new FluidTransferBalance { Amount = largeAmount, RemainingReceive = 1024 };
        var budget = new FluidTransferBudget { Remaining = 300 };
        var request = new FluidTransferRequest { Source = source, Target = target, RemainingLimit = 300, DirectionBudget = budget };
        FluidTransferAllocation.Allocate(new List<FluidTransferRequest> { request }, new List<FluidTransferBalance> { source, target });
        Assert.AreEqual(256, largeAmount - source.Amount);
        Assert.AreEqual(256, target.Amount - largeAmount);
        Assert.AreEqual(44, budget.Remaining);
    }

    [Test]
    public void LargeTransferCannotHideNewFluidInTheRoundedSum()
    {
        const long largeAmount = 1152921504606846976L; // 2^60
        var source = new FluidTransferBalance { FluidId = TestWaterId, Amount = largeAmount, RemainingSend = largeAmount };
        var target = new FluidTransferBalance { Amount = 129, RemainingReceive = 2d * largeAmount };
        var request = new FluidTransferRequest { Source = source, Target = target, RemainingLimit = largeAmount };
        FluidTransferAllocation.Allocate(new List<FluidTransferRequest> { request }, new List<FluidTransferBalance> { source, target });
        // 정수로 더해 합계의 double 반올림에 가려지는 차이를 드러낸다.
        Assert.AreEqual(largeAmount + 129, (long)source.Amount + (long)target.Amount);
    }

    [Test]
    public void FluidNetworkSpanAllowsSixtyFourCellsAndBlocksSixtyFive()
    {
        var members = new List<FluidStorageMember>();
        var links = new List<FluidStorageConnection>();
        for (int x = 0; x < 64; x++)
        {
            members.Add(StorageMember(x + 1, x, 2));
            if (x > 0) links.Add(new FluidStorageConnection(x - 1, x, new int2(x - 1, 0), DirectionEnum.Right));
        }
        ulong order = 0;
        var supplies = new Dictionary<(Entity Member, int FluidId), ulong>();
        var accepted = FluidNetworkTopology.Rebuild(members, links, new List<FluidNetwork>(), supplies, 64, ref order);
        Assert.IsFalse(accepted.Networks[0].ExceedsSpan);
        members.Add(StorageMember(65, 64, 2));
        links.Add(new FluidStorageConnection(63, 64, new int2(63, 0), DirectionEnum.Right));
        var blocked = FluidNetworkTopology.Rebuild(members, links, accepted.Networks, supplies, 64, ref order);
        Assert.IsTrue(blocked.Networks[0].ExceedsSpan);
    }
}
