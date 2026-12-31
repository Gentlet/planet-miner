using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class PackFluidTests
{
    private const string Brine = "saltworks:fluid/brine";
    private const string Gas = "saltworks:fluid/chlorine";
    private string _root;
    private string _mods;
    private string _folder;
    private string _manifest;

    [SetUp]
    public void InstallSample()
    {
        _root = PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath();
        _mods = Path.Combine(_root, "Mods");
        _folder = Directory.CreateDirectory(Path.Combine(_mods, "example")).FullName;
        _manifest = Path.Combine(_folder, "manifest.json");
        foreach (string file in Directory.GetFiles("Examples/Mods/saltworks"))
        {
            File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));
        }
    }

    [TearDown]
    public void Clean() => Directory.Delete(_root, true);

    private WorldContent Load() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods);

    [TestCase("phase", "liquid")]
    [TestCase("maxStack", 0)]
    [TestCase("maxStack", "3")]
    [TestCase("displayName", "<b>소금물")]
    [TestCase("texture", "../brine.png")]
    [TestCase("id", "base:fluid/water")]
    [TestCase("id", "saltworks:item/brine")]
    [TestCase("unknown", 4)]
    public void RejectsInvalidFluidBeforePublication(string field, object badValue)
    {
        var data = JObject.Parse(File.ReadAllText(_manifest));
        data["fluids"][0][field] = JToken.FromObject(badValue);
        File.WriteAllText(_manifest, data.ToString());
        var error = Assert.Throws<InvalidDataException>(() => Load());
        StringAssert.Contains("manifest.json", error.Message);
        StringAssert.Contains("fluids", error.Message);
    }

    [Test]
    public void FluidOnlyPackUsesStableKeysAndTextureFingerprint()
    {
        var data = JObject.Parse(File.ReadAllText(_manifest));
        var pack = new JObject
        {
            ["id"] = "saltworks", ["version"] = "1.0.0", ["format"] = 1,
            ["fluids"] = data["fluids"].DeepClone()
        };
        File.WriteAllText(_manifest, pack.ToString());
        var first = Load();
        int brine = first.Packs.Resolve(Brine, ContentKindEnum.Fluid);
        Assert.AreEqual(2, first.Fluids.Count);
        Assert.Throws<InvalidDataException>(() => first.Packs.Resolve(Brine, ContentKindEnum.Item));
        File.Copy(Path.Combine(_folder, "chlorine.png"), Path.Combine(_folder, "brine.png"), true);
        var second = Load();
        Assert.AreEqual(brine, second.Packs.Resolve(Brine, ContentKindEnum.Fluid));
        StringAssert.Contains("내용", ContentPackSet.Incompatibility(first.Packs, second.Packs));
        var entries = (JArray)pack["fluids"];
        entries.Add(entries[0].DeepClone());
        File.WriteAllText(_manifest, pack.ToString());
        StringAssert.Contains("Duplicate key", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CannotReplacePreRegisteredFluidConfig(bool afterCatalog)
    {
        using var world = new World("Conflicting registry");
        var catalog = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        if (afterCatalog) catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Entity entity = FluidConfigLoader.LoadAndPublish(world.EntityManager);
        LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("사전 등록 유체"));
        if (afterCatalog) world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        else catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(world.EntityManager));
        Assert.AreEqual(2, world.EntityManager.GetBuffer<FluidDefinitionElement>(entity).Length);
        Assert.IsFalse(world.EntityManager.HasBuffer<FluidTransferCandidateElement>(entity));
    }

    [Test]
    public void EveryFluidFieldUsesKeysAcrossRenumbering()
    {
        var first = Load().Packs;
        int id = first.Resolve(Brine, ContentKindEnum.Fluid);
        var saved = new SavedFluidWorld { ConnectionSequence = 1 };
        saved.FluidSources.Add(new FluidSourceElement { FluidId = id, Cell = new int2(1, 2) });
        saved.Buildings.Add(new SavedFluidBuilding
        {
            Id = "building", InitialPipeFluidId = id,
            Inventory = new List<FluidInventoryElement>
            {
                new() { FluidId = id, Mode = FluidInventoryMode.Input, Amount = 1.5 }
            }
        });
        saved.PipeSites.Add(new SavedFluidPipeSite { Id = "site", InitialPipeFluidId = id });
        saved.Networks.Add(new SavedFluidNetwork
        {
            FluidId = id, Amount = 2, Order = 1,
            Members = new List<SavedFluidNetworkMember> { new() { BuildingId = "pipe", Capacity = 2 } }
        });
        var snapshot = new GameWorldSnapshot { Fluids = saved };
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        {
            GameFluidSave.Transfer(new GameSnapshotArchive(writer) { Packs = first }, ref snapshot);
        }
        Assert.AreEqual(5, Encoding.UTF8.GetString(stream.ToArray()).Split(new[] { Brine }, StringSplitOptions.None).Length - 1);
        var second = new ContentPackSet(first.Packs, first.Keys.Append("saltworks:fluid/aaa"));
        int remapped = second.Resolve(Brine, ContentKindEnum.Fluid);
        Assert.AreNotEqual(id, remapped);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        var restored = new GameWorldSnapshot();
        GameFluidSave.Transfer(new GameSnapshotArchive(reader) { Packs = second }, ref restored);
        Assert.AreEqual(remapped, restored.Fluids.FluidSources.Single().FluidId);
        Assert.AreEqual(remapped, restored.Fluids.Buildings.Single().InitialPipeFluidId);
        Assert.AreEqual(remapped, restored.Fluids.Buildings.Single().Inventory.Single().FluidId);
        Assert.AreEqual(remapped, restored.Fluids.PipeSites.Single().InitialPipeFluidId);
        Assert.AreEqual(remapped, restored.Fluids.Networks.Single().FluidId);
    }

    [UnityTest]
    public IEnumerator RegistersBothPhasesAndPreservesPipeIdentityThroughSlot()
    {
        using var source = CreateWorld("Mod fluid source");
        var content = source.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.NotNull(content.Packs, content.FailureReason);
        int brine = content.Packs.Resolve(Brine, ContentKindEnum.Fluid);
        int gas = content.Packs.Resolve(Gas, ContentKindEnum.Fluid);
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        Assert.IsTrue(FluidConfigLoader.TryGetDefinition(manager, 16000001, out var water));
        Assert.AreEqual("물", water.DisplayName.ToString());
        Assert.IsTrue(FluidConfigLoader.TryGetDefinition(manager, brine, out var liquid));
        Assert.AreEqual(FluidPhase.Liquid, liquid.Phase);
        Assert.AreEqual(200, liquid.MaxStack);
        Assert.IsTrue(FluidConfigLoader.TryGetDefinition(manager, gas, out var vapor));
        Assert.AreEqual(FluidPhase.Gas, vapor.Phase);
        var previous = World.DefaultGameObjectInjectionWorld;
        try
        {
            World.DefaultGameObjectInjectionWorld = source;
            var ui = new BuildingInfoItemCatalog();
            Assert.AreEqual("brine.png", ui.GetFluidTexture(brine).name);
            Assert.AreEqual("chlorine.png", ui.GetFluidTexture(gas).name);
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = previous;
        }

        var cell = new int2(5, 1);
        SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        Tick(source);
        Tick(source);
        var pipe = At<FluidPipeState>(manager, cell);
        manager.SetComponentData(pipe, new FluidPipeState { PendingFluidId = gas });
        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        Assert.AreEqual(17, read.SchemaVersion);
        Assert.IsTrue(read.Snapshot.Fluids.Buildings.Any(b => b.InitialPipeFluidId == gas));
        yield return VerifyRestoredWorld(source, read.Snapshot, _mods, restored =>
        {
            Tick(restored);
            var current = restored.EntityManager;
            var restoredPipe = At<FluidPipeState>(current, cell);
            Assert.AreEqual(gas, current.GetComponentData<FluidPipeState>(restoredPipe).PendingFluidId);
        });

        string file = Path.Combine(_root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        byte[] bytes = File.ReadAllBytes(file);
        File.Copy(Path.Combine(_folder, "chlorine.png"), Path.Combine(_folder, "brine.png"), true);
        snapshot.Packs = Load().Packs;
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteConfirmedAsync(snapshot).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file));
        AssertWorldIsValid(source);
    }

    [TestCase("recipes[1].fluidIngredients[0].fluid", "base:item/iron")]
    [TestCase("recipes[1].fluidOutputs[0].amount", 101)]
    [TestCase("recipes[0].fluidIngredients[0].amount", 0)]
    [TestCase("buildings[0].features.waterIntake.fluid", Gas)]
    [TestCase("fluids[0].source.template", "base:fluid/steam")]
    [TestCase("buildings[2].features.fluidStorage.capacity", -1)]
    [TestCase("buildings[3].features.fluidPump.maximumTransferPerSecond", 0)]
    [TestCase("buildings[4].texture", "brine.png")]
    public void RejectsInvalidFluidRecipeOrFacility(string path, object value)
    {
        var data = JObject.Parse(File.ReadAllText(_manifest));
        if (path == "buildings[4].texture") data["buildings"][4]["texture"] = (string)value;
        else data.SelectToken(path, true).Replace(JToken.FromObject(value));
        File.WriteAllText(_manifest, data.ToString());
        StringAssert.Contains("manifest.json", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [Test]
    public void RejectsDuplicateFluidsAndEmptyConversions()
    {
        var data = JObject.Parse(File.ReadAllText(_manifest));
        var recipe = (JObject)data["recipes"][1];
        var amounts = (JArray)recipe["fluidIngredients"];
        amounts.Add(amounts[0].DeepClone());
        File.WriteAllText(_manifest, data.ToString());
        StringAssert.Contains("중복 유체", Assert.Throws<InvalidDataException>(() => Load()).Message);
        amounts.Clear();
        File.WriteAllText(_manifest, data.ToString());
        StringAssert.Contains("재료 누락", Assert.Throws<InvalidDataException>(() => Load()).Message);
        recipe["ingredients"] = new JArray(new JObject { ["item"] = "base:item/iron", ["amount"] = 1 });
        recipe.Remove("output");
        recipe.Remove("fluidOutputs");
        File.WriteAllText(_manifest, data.ToString());
        StringAssert.Contains("산출물 누락", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [UnityTest]
    public IEnumerator FluidChainPublishesOnlyAfterCraftingAndRestoresNetworks()
    {
        using var world = CreateWorld("Saltworks factory");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        int Fluid(string key) => catalog.Packs.Resolve(key, ContentKindEnum.Fluid);
        int Building(string name) => catalog.Packs.Resolve("saltworks:building/" + name, ContentKindEnum.Building);
        int Recipe(string name) => catalog.Packs.Resolve("saltworks:recipe/" + name, ContentKindEnum.Recipe);
        int research = catalog.Packs.Resolve("saltworks:research/salt", ContentKindEnum.Research);
        var salt = catalog.Packs.ResolveItem(catalog.Packs.Resolve("saltworks:item/salt", ContentKindEnum.Item));
        int brine = Fluid(Brine);
        int chlorine = Fluid(Gas);
        var labCell = new int2(5, 1);
        var machineCell = new int2(5, -3);
        var pipeCell = new int2(7, -3);
        var processorCell = new int2(8, -3);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000010, labCell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000003, machineCell, DirectionEnum.Up);
        SpawnBuilding(manager, Building("pipe"), pipeCell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        UnlockSaltProcessing(world, labCell, research);
        SpawnBuilding(manager, Building("refinery"), processorCell, DirectionEnum.Up);
        Tick(world);
        var crafter = At<CrafterState>(manager, machineCell);
        var processor = At<CrafterState>(manager, processorCell);
        var pipe = At<FluidPipeState>(manager, pipeCell);
        void Select(Entity building, int id) => manager.SetComponentData(
            manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(building, id));
        Select(crafter, Recipe("brine"));
        Select(processor, Recipe("evaporate"));
        Tick(world);
        Tick(world);
        Supply(manager, crafter, ItemIndex.Stone);
        var inventory = manager.GetBuffer<FluidInventoryElement>(crafter);
        FluidInventoryUtility.SetAmount(ref inventory, 16000001, FluidInventoryMode.Input, 2);
        TickUntil(world, () => manager.GetBuffer<ProductSlotElement>(processor).Length > 0);
        Assert.AreEqual(salt, manager.GetBuffer<ProductSlotElement>(processor)[0].ItemType);
        Assert.AreEqual(1, manager.GetBuffer<ProductSlotElement>(processor)[0].Quantity);
        Assert.AreEqual(1d, FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(processor), chlorine, FluidInventoryMode.Output));
        var network = ReadFluidNetwork(manager, pipe);
        Assert.AreEqual(8, manager.GetComponentData<FluidBuilding>(pipe).Config.NetworkCapacity);
        TickUntil(world, () => network.Amount > 0);
        Assert.AreEqual(chlorine, network.FluidId);
        Assert.AreEqual(0d, FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(processor), brine, FluidInventoryMode.Input));
        AssertWorldIsValid(world);

        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.IsTrue(saved.Snapshot.Fluids.Networks.Any(n => n.FluidId == chlorine && n.Amount == network.Amount));
        yield return VerifyRestoredWorld(world, saved.Snapshot, _mods, restored =>
        {
            var current = restored.EntityManager;
            var loaded = ReadFluidNetwork(current, At<FluidPipeState>(current, pipeCell));
            Assert.AreEqual(chlorine, loaded.FluidId);
            Assert.AreEqual(network.Amount, loaded.Amount);
            Tick(restored);
        });
    }

    private static void UnlockSaltProcessing(World world, int2 labCell, int research)
    {
        var manager = world.EntityManager;
        var lab = At<BuildingIdentity>(manager, labCell);
        Supply(manager, lab, ItemIndex.Iron);
        ResearchSelectionRequestUtility.Submit(manager, research);
        TickUntil(world, () =>
        {
            using var query = manager.CreateEntityQuery(typeof(ResearchProgressElement));
            foreach (var progress in query.GetSingletonBuffer<ResearchProgressElement>(true))
            {
                if (progress.ResearchId == research) return progress.IsCompleted;
            }
            return false;
        });
    }

    private static double OutputAfter(double current, double perCycle, double capacity, double cycles = 1d)
    {
        var row = new FluidInventoryElement { Mode = FluidInventoryMode.Output, Amount = current };
        return FluidInventoryUtility.ProductionTotal(row, perCycle, capacity, cycles).Amount;
    }

    [Test]
    public void SingleCycleRoundingCannotHideExcessOrFillAFullTank()
    {
        Assert.AreEqual(0.3d, OutputAfter(0.1d, 0.2d, 0.3d));
        double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(0.3d) + 1);
        Assert.Greater(OutputAfter(0.1d, next - 0.1d + 1e-16d, 0.3d), 0.3d);
        Assert.Greater(OutputAfter(0.3d, next - 0.3d, 0.3d), 0.3d);
        Assert.AreEqual(0.001d.ToString("0.000"), BuildingInfoSlot.FormatAmount(0.001d));
        Assert.AreNotEqual("0", BuildingInfoSlot.FormatAmount(0.00001d));
    }

    private GameWorldSnapshot SaveFluidWorld(World world, int expectedSchema = 17)
    {
        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(world.EntityManager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        Assert.AreEqual(expectedSchema, saved.SchemaVersion);
        return saved.Snapshot;
    }

    [TestCase(0.01d, 100, 0d)]
    [TestCase(0.001d, 1000, 0d)]
    [TestCase(0.003d, 333, 0.001d)]
    [TestCase(0.01d, 41, 0.5900000000000001d)]
    [TestCase(0.01d, 1, 0.99000000000000066d)]
    public void RepeatedOutputFillsOneStack(double amount, int cycles, double initial)
    {
        using var world = new World("Repeated fluid production");
        var manager = world.EntityManager;
        var registry = manager.CreateEntity();
        var building = manager.CreateEntity();
        var definitions = manager.AddBuffer<FluidDefinitionElement>(registry);
        const int fluid = 16000001;
        definitions.Add(new FluidDefinitionElement { FluidId = fluid, MaxStack = 1 });
        var inventory = manager.AddBuffer<FluidInventoryElement>(building);
        definitions = manager.GetBuffer<FluidDefinitionElement>(registry, true);
        var outputs = new Unity.Collections.FixedList128Bytes<FluidRecipeAmount>();
        outputs.Add(new FluidRecipeAmount { FluidId = fluid, Amount = amount });
        FluidInventoryUtility.SetAmount(ref inventory, fluid, FluidInventoryMode.Output, initial);
        for (int cycle = 1; cycle <= cycles; cycle++)
        {
            Assert.IsTrue(FluidInventoryUtility.TryCalculateOutputs(inventory, outputs, definitions, out var result),
                $"산출 {cycle}/{cycles}");
            FluidInventoryUtility.SetAmount(ref inventory, result[0]);
        }
        Assert.AreEqual(1d, FluidInventoryUtility.GetAmount(inventory, fluid, FluidInventoryMode.Output));
        Assert.IsFalse(FluidInventoryUtility.CanApplyOutputs(inventory, outputs, definitions));
    }

    [TestCase(0.005d, 0.01d, 1.005d, 100)]
    [TestCase(0.0029000000000000002d, 0.001d, 0.0109d, 8)]
    [TestCase(0.010000000000000002d, 0.001d, 0.014d, 4)]
    [TestCase(0.0d, 0.001d, 100.0d, 100000)]
    public void SingleAndGroupedCyclesReachCapacityAfterPartialDrain(
        double remaining, double perCycle, double capacity, int cycles)
    {
        var row = new FluidInventoryElement { Mode = FluidInventoryMode.Output, Amount = remaining };
        double grouped = OutputAfter(remaining, perCycle, capacity, cycles);
        for (int i = 0; i < cycles; i++)
        {
            row = FluidInventoryUtility.ProductionTotal(row, perCycle, capacity);
            if (row.Amount > capacity) Assert.Fail($"용량 초과 주기 {i + 1}");
        }
        Assert.AreEqual(capacity, grouped);
        Assert.AreEqual(grouped, row.Amount);
        Assert.AreEqual(0d, row.ProductionRoundoff);
        Assert.Greater(OutputAfter(remaining + 1e-6, perCycle, capacity, cycles), capacity);
    }

    [Test]
    public void RepeatedAdditionInAnOldSlotCanReachTheLastCycleButRealShortageBlocksIt()
    {
        const double capacity = 100d;
        const double perCycle = 0.01d;
        double stored = 0;
        for (int cycle = 0; cycle < 9999; cycle++) stored += perCycle;
        Assert.Greater(stored + perCycle, capacity);
        Assert.AreEqual(capacity, OutputAfter(stored, perCycle, capacity));
        Assert.Greater(OutputAfter(stored + 1e-8d, perCycle, capacity), capacity);
    }

    [Test]
    public void TransferBeforeApplyingIntakeCannotPushOutputOverCapacity()
    {
        const double capacity = 4.535999999999999d;
        double before = 0.756d;
        double after = FluidQuantityMath.AdjacentAmount(before, -1);
        double determined = OutputAfter(before, 0.378d, capacity, 10d);
        double committed = OutputAfter(after, 0.378d, capacity, 10d);
        Assert.LessOrEqual(determined, capacity);
        Assert.LessOrEqual(committed, determined);
    }

    [UnityTest]
    public IEnumerator IntakeCompletesOneHundredSmallCycles()
    {
        var data = JObject.Parse(File.ReadAllText(_manifest));
        var intake = data["buildings"][0]["features"]["waterIntake"];
        intake["cycleSeconds"] = 0.1;
        intake["amountPerCycle"] = 0.01;
        intake["outputCapacity"] = 1;
        File.WriteAllText(_manifest, data.ToString());
        using var world = CreateWorld("Repeated fractional intake");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        int brine = catalog.Packs.Resolve(Brine, ContentKindEnum.Fluid);
        var cell = FindSource(manager, brine);
        SpawnBuilding(manager, catalog.Packs.Resolve("saltworks:building/intake", ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        var building = At<WaterIntakeState>(manager, cell);
        for (int i = 0; i < 3; i++) Tick(world, 0.1f);
        var accumulated = FluidInventoryUtility.ReadOutput(manager.GetBuffer<FluidInventoryElement>(building, true), brine);
        Assert.AreNotEqual(0d, accumulated.ProductionRoundoff);
        var copy = GameWorldCapture.Capture(manager);
        var captured = copy.Fluids.Buildings.SelectMany(b => b.Inventory)
            .Single(row => row.FluidId == brine && row.Mode == FluidInventoryMode.Output);
        Assert.AreEqual(accumulated.Amount, captured.Amount);
        Assert.AreEqual(0d, captured.ProductionRoundoff);
        Assert.AreEqual(accumulated.ProductionRoundoff, FluidInventoryUtility.ReadOutput(
            manager.GetBuffer<FluidInventoryElement>(building, true), brine).ProductionRoundoff);
        for (int i = 3; i < 100; i++) Tick(world, 0.1f);
        double Output() => FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(building, true),
            brine, FluidInventoryMode.Output);
        Assert.AreEqual(1d, Output());
        Tick(world, 0.1f);
        Assert.AreEqual(1d, Output());

        // 이전 저장에서 이미 99주기분의 덧셈 오차가 쌓인 잔량도 디스크에서 그대로 읽는다.
        const double previousAmount = 0.99000000000000066d;
        var inventory = manager.GetBuffer<FluidInventoryElement>(building);
        FluidInventoryUtility.SetAmount(ref inventory, brine, FluidInventoryMode.Output, previousAmount);
        yield return VerifyRestoredWorld(world, SaveFluidWorld(world), _mods, restored =>
        {
            var current = restored.EntityManager;
            var intakeEntity = At<WaterIntakeState>(current, cell);
            double RestoredAmount() => FluidInventoryUtility.GetAmount(current.GetBuffer<FluidInventoryElement>(intakeEntity, true),
                brine, FluidInventoryMode.Output);
            Assert.AreEqual(previousAmount, RestoredAmount());
            Tick(restored, 0.1f);
            Assert.AreEqual(1d, RestoredAmount());
        });
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator FractionalIntakeFillsTheLastCycleWithoutUsingExtraSpace()
    {
        var data = JObject.Parse(File.ReadAllText(_manifest));
        var intake = data["buildings"][0]["features"]["waterIntake"];
        intake["cycleSeconds"] = 0.1;
        intake["amountPerCycle"] = 0.01;
        intake["outputCapacity"] = 0.03;
        data["fluids"][0]["source"]["weight"] = 1;
        data["fluids"][0]["source"]["cellFillChance"] = 1;
        File.WriteAllText(_manifest, data.ToString());
        using var world = CreateWorld("Fractional intake");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        int brine = catalog.Packs.Resolve(Brine, ContentKindEnum.Fluid);
        var cell = FindSource(manager, brine);
        SpawnBuilding(manager, catalog.Packs.Resolve("saltworks:building/intake", ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        var building = At<WaterIntakeState>(manager, cell);
        double Output() => FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(building, true),
            brine, FluidInventoryMode.Output);
        for (int i = 1; i <= 4; i++)
        {
            Tick(world, 0.1f);
            Assert.AreEqual(Math.Min(3, i) * 0.01d, Output(), $"주기 {i}");
        }
        yield return VerifyRestoredWorld(world, SaveFluidWorld(world), _mods, restored =>
        {
            var current = restored.EntityManager;
            var intakeEntity = At<WaterIntakeState>(current, cell);
            double RestoredAmount() => FluidInventoryUtility.GetAmount(current.GetBuffer<FluidInventoryElement>(intakeEntity, true),
                brine, FluidInventoryMode.Output);
            Assert.AreEqual(0.03d, RestoredAmount());
            Tick(restored, 0.1f);
            Assert.AreEqual(0.03d, RestoredAmount());
        });
        var inventory = manager.GetBuffer<FluidInventoryElement>(building);
        FluidInventoryUtility.SetAmount(ref inventory, brine, FluidInventoryMode.Output, 0.020001);
        Tick(world, 0.1f);
        Assert.AreEqual(0.020001, Output());
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator FractionalMixedOutputFillsAStackOnceUnderAProductionRule()
    {
        var data = JObject.Parse(File.ReadAllText(_manifest));
        data["fluids"][1]["maxStack"] = 1;
        data["recipes"][1]["fluidOutputs"][0]["amount"] = 0.2;
        data["buildings"][1]["behavior"] = JObject.Parse(
            "{when:[{type:'outputBelow',item:'saltworks:item/salt',amount:1}],actions:[{type:'produce'}]}");
        File.WriteAllText(_manifest, data.ToString());
        using var world = CreateWorld("Conditional fluid production");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var labCell = new int2(5, 1);
        var cell = new int2(5, -3);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000010, labCell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        UnlockSaltProcessing(world, labCell, catalog.Packs.Resolve("saltworks:research/salt", ContentKindEnum.Research));
        SpawnBuilding(manager, catalog.Packs.Resolve("saltworks:building/refinery", ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        var building = At<CrafterState>(manager, cell);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(
            building, catalog.Packs.Resolve("saltworks:recipe/evaporate", ContentKindEnum.Recipe)));
        Tick(world);
        Tick(world);
        int brine = catalog.Packs.Resolve(Brine, ContentKindEnum.Fluid);
        int gas = catalog.Packs.Resolve(Gas, ContentKindEnum.Fluid);
        var inventory = manager.GetBuffer<FluidInventoryElement>(building);
        FluidInventoryUtility.SetAmount(ref inventory, brine, FluidInventoryMode.Input, 4);
        FluidInventoryUtility.SetAmount(ref inventory, gas, FluidInventoryMode.Output, 0.8);
        TickUntil(world, () => manager.GetComponentData<CrafterState>(building).Progress >= 0.25);
        var before = manager.GetComponentData<CrafterState>(building);
        Assert.IsTrue(before.IsCraftingActive);
        var saved = SaveFluidWorld(world);
        float progress = saved.Buildings.Single(row => row.Origin[0] == cell.x && row.Origin[1] == cell.y)
            .Production.Crafting.Progress;
        Assert.That(progress, Is.GreaterThan(0f).And.LessThan(1f));
        Assert.That((double)progress, Is.EqualTo(before.Progress).Within(1e-7d));
        yield return VerifyRestoredWorld(world, saved, _mods, restored =>
        {
            var current = restored.EntityManager;
            var machine = At<CrafterState>(current, cell);
            var loaded = current.GetComponentData<CrafterState>(machine);
            Assert.IsTrue(loaded.IsCraftingActive);
            Assert.AreEqual((double)progress, loaded.Progress);
            Tick(restored, 0.1f);
            var resumed = current.GetComponentData<CrafterState>(machine);
            Assert.IsTrue(resumed.IsCraftingActive);
            Assert.Greater(resumed.Progress, loaded.Progress);
            double Stored(int id, FluidInventoryMode mode) =>
                FluidInventoryUtility.GetAmount(current.GetBuffer<FluidInventoryElement>(machine, true), id, mode);
            Assert.AreEqual(2d, Stored(brine, FluidInventoryMode.Input));
            for (int i = 0; i < 24; i++) Tick(restored, 0.1f);
            Assert.AreEqual(1d, Stored(gas, FluidInventoryMode.Output));
            Assert.AreEqual(2d, Stored(brine, FluidInventoryMode.Input));
            Assert.AreEqual(1, current.GetBuffer<ProductSlotElement>(machine)[0].Quantity);
            Assert.IsFalse(current.GetComponentData<CrafterState>(machine).IsCraftingActive);
        });
        AssertWorldIsValid(world);
    }

    private JObject AddCatalyticProcess()
    {
        var pack = JObject.Parse(File.ReadAllText("Examples/Mods/saltworks/manifest.json"));
        var recipe = pack["recipes"][1];
        recipe["displayName"] = "결정 핵 환류";
        recipe["ingredients"] = JArray.Parse("[{item:'base:item/iron',amount:1}]");
        recipe["catalysts"] = JArray.Parse("[{item:'base:item/copper',amount:1}]");
        recipe["byproducts"] = JArray.Parse("[{item:'base:item/stone',amount:2}]");
        recipe["when"] = JArray.Parse("[{type:'storedAtLeast',fluid:'saltworks:fluid/brine',amount:3}," +
            "{type:'storedAtLeast',item:'base:item/iron',amount:1},{type:'outputBelow',fluid:'saltworks:fluid/chlorine',amount:100}," +
            "{type:'powerAtLeast',ratio:0.75}]");
        return pack;
    }

    [TestCase("catalysts[0].item", "base:item/iron", "촉매")]
    [TestCase("byproducts[0].item", "saltworks:item/salt", "부산물")]
    [TestCase("byproducts[0].amount", 51, "50")]
    [TestCase("when[0].fluid", "base:fluid/water", "해당 방향")]
    [TestCase("when[1].type", "missing", "지원하지 않는")]
    [TestCase("when[3].ratio", 1.1, "0.001")]
    [TestCase("displayName", "<b>오류</b>", "일반 텍스트")]
    public void RejectsInvalidProcessBeforePublication(string path, object value, string expected)
    {
        var data = AddCatalyticProcess();
        data["recipes"][1].SelectToken(path).Replace(JToken.FromObject(value));
        File.WriteAllText(_manifest, data.ToString());
        string error = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains("manifest.json", error);
        StringAssert.Contains("saltworks:recipe/evaporate", error);
        StringAssert.Contains(expected, error);
    }

    [Test]
    public void EmptyByproductsKeepTheExplicitOutputPolicyOfASingleSolidOutput()
    {
        var data = AddCatalyticProcess();
        var recipe = data["recipes"][1];
        recipe["byproducts"] = new JArray();
        foreach (bool? requested in new bool?[] { null, false, true })
        {
            if (requested.HasValue) recipe["waitForOutputs"] = requested.Value;
            File.WriteAllText(_manifest, data.ToString());
            var recipes = Load().Recipes;
            int id = recipes.Names.Single(pair => pair.Value == "결정 핵 환류").Key;
            var parsed = recipes.Recipes.Single(row => row.Id == id);
            Assert.AreEqual(1, parsed.OutputCount);
            Assert.AreEqual(requested ?? false, parsed.WaitForOutputs);
        }
    }

    [Test]
    public void NeitherCatalystsAloneNorByproductsWithoutAPrimaryOutputCanRun()
    {
        var data = AddCatalyticProcess();
        var row = (JObject)data["recipes"][1];
        row.Remove("output");
        File.WriteAllText(_manifest, data.ToString());
        StringAssert.Contains("주산출물", Assert.Throws<InvalidDataException>(() => Load()).Message);
        row.Remove("ingredients");
        row.Remove("fluidIngredients");
        File.WriteAllText(_manifest, data.ToString());
        StringAssert.Contains("재료 누락", Assert.Throws<InvalidDataException>(() => Load()).Message);
        data = AddCatalyticProcess();
        data["recipes"][1]["waitForOutputs"] = false;
        File.WriteAllText(_manifest, data.ToString());
        StringAssert.Contains("출력 대기", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    private IEnumerator PrepareCatalyticRefinery(World world, int2 cell)
    {
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.NotNull(content.Packs, content.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var lab = new int2(5, 1);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000010, lab, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        UnlockSaltProcessing(world, lab, content.Packs.Resolve("saltworks:research/salt", ContentKindEnum.Research));
        SpawnBuilding(manager, content.Packs.Resolve("saltworks:building/refinery", ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        var machine = At<CrafterState>(manager, cell);
        int recipe = content.Packs.Resolve("saltworks:recipe/evaporate", ContentKindEnum.Recipe);
        Assert.AreEqual("결정 핵 환류", content.Recipes.Names[recipe]);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(machine, recipe));
        Tick(world);
        Tick(world);
        Assert.AreEqual(2, manager.GetComponentData<ProductOutputCursor>(machine).SlotCount);
    }

    [UnityTest]
    public IEnumerator RestoredHighestSlotWrapsWithoutOverflowAndCanBeSavedAgain()
    {
        File.WriteAllText(_manifest, AddCatalyticProcess().ToString());
        using var world = CreateWorld("Sparse product slot");
        var cell = new int2(5, -3);
        yield return PrepareCatalyticRefinery(world, cell);
        var manager = world.EntityManager;
        var machine = At<CrafterState>(manager, cell);
        var outlet = cell + new int2(0, -1);
        SpawnBuilding(manager, TestBuildingIds.Belt, outlet, DirectionEnum.Down);
        Tick(world);
        manager.GetBuffer<ProductSlotElement>(machine).Add(new ProductSlotElement(int.MaxValue, ItemIndex.Stone, 1));
        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
        var disk = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, disk.Status);
        Assert.AreEqual(17, disk.SchemaVersion);
        yield return VerifyRestoredWorld(world, disk.Snapshot, _mods, restored =>
        {
            slot.ConfirmRestored(disk);
            var current = restored.EntityManager;
            var producer = At<CrafterState>(current, cell);
            Tick(restored);
            Assert.IsTrue(current.GetBuffer<ProductSlotElement>(producer).IsEmpty);
            Assert.AreEqual(ItemIndex.Stone, current.GetComponentData<ItemIdentity>(At<ItemIdentity>(current, outlet)).Type);
            Assert.AreEqual(0, current.GetComponentData<ProductOutputCursor>(producer).NextSlot);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(current)).GetAwaiter().GetResult());
            var written = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, written.Status);
            Assert.AreEqual(17, written.SchemaVersion);
        });
    }

    [UnityTest]
    public IEnumerator BeltResumesAtTheByproductAcrossSaveEvenIfTheBufferWasEmpty([Values(false, true)] bool empty)
    {
        File.WriteAllText(_manifest, AddCatalyticProcess().ToString());
        using var world = CreateWorld("Refinery output");
        var cell = new int2(5, -3);
        yield return PrepareCatalyticRefinery(world, cell);
        var manager = world.EntityManager;
        var machine = At<CrafterState>(manager, cell);
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        var salt = content.Packs.ResolveItem(content.Packs.Resolve("saltworks:item/salt", ContentKindEnum.Item));
        var outlet = cell + new int2(0, -1);
        SpawnBuilding(manager, TestBuildingIds.Belt, outlet, DirectionEnum.Down);
        Tick(world);
        var products = manager.GetBuffer<ProductSlotElement>(machine);
        products.Add(new ProductSlotElement(0, salt, empty ? 1 : 2));
        if (!empty) products.Add(new ProductSlotElement(1, ItemIndex.Stone, 2));
        Tick(world);
        Assert.AreEqual(1, manager.GetComponentData<ProductOutputCursor>(machine).NextSlot);
        Assert.AreEqual(empty, manager.GetBuffer<ProductSlotElement>(machine).IsEmpty);
        Assert.AreEqual(salt, manager.GetComponentData<ItemIdentity>(At<ItemIdentity>(manager, outlet)).Type);
        var disk = SaveFluidWorld(world, 20);

        void CheckNextShipment(World running)
        {
            var current = running.EntityManager;
            var producer = At<CrafterState>(current, cell);
            Assert.AreEqual(1, current.GetComponentData<ProductOutputCursor>(producer).NextSlot);
            if (empty)
            {
                var refill = current.GetBuffer<ProductSlotElement>(producer);
                refill.Add(new ProductSlotElement(0, salt, 1));
                refill.Add(new ProductSlotElement(1, ItemIndex.Stone, 2));
            }
            TickUntil(running, () => current.GetComponentData<ProductOutputCursor>(producer).NextSlot == 0);
            var remaining = current.GetBuffer<ProductSlotElement>(producer);
            Assert.AreEqual(2, remaining.Length);
            Assert.AreEqual(1, remaining[0].Quantity);
            Assert.AreEqual(1, remaining[1].Quantity);
        }

        yield return VerifyRestoredWorld(world, disk, _mods, CheckNextShipment);
        CheckNextShipment(world);
    }

    [UnityTest]
    public IEnumerator BlockedByproductStopsTheWholeBatchAndCatalystSurvivesRestoreAndRecipeRelease()
    {
        File.WriteAllText(_manifest, AddCatalyticProcess().ToString());
        using var world = CreateWorld("Catalytic separation");
        var cell = new int2(5, -3);
        yield return PrepareCatalyticRefinery(world, cell);
        var manager = world.EntityManager;
        var machine = At<CrafterState>(manager, cell);
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        int brine = content.Packs.Resolve(Brine, ContentKindEnum.Fluid);
        int gas = content.Packs.Resolve(Gas, ContentKindEnum.Fluid);
        void SetInput(double value)
        {
            var inventory = manager.GetBuffer<FluidInventoryElement>(machine);
            FluidInventoryUtility.SetAmount(ref inventory, brine, FluidInventoryMode.Input, value);
        }
        Supply(manager, machine, ItemIndex.Iron);
        SetInput(3);
        Tick(world);
        Assert.IsFalse(manager.GetComponentData<CrafterState>(machine).IsCraftingActive, "촉매 없음");
        Supply(manager, machine, ItemIndex.Copper);
        SetInput(2);
        Tick(world);
        Assert.IsFalse(manager.GetComponentData<CrafterState>(machine).IsCraftingActive, "입력 조건 미충족");
        SetInput(3);
        manager.GetBuffer<ProductSlotElement>(machine).Add(new ProductSlotElement(1, ItemIndex.Stone, 49));
        Tick(world);
        Assert.AreEqual(CrafterStatusEnum.WaitingForOutput, manager.GetComponentData<CrafterState>(machine).Status);
        Assert.AreEqual(0, manager.GetComponentData<PowerDemand>(machine).RequestedEnergy);
        Assert.AreEqual(1, InventorySlotUtility.Count(manager.GetBuffer<StorageSlotElement>(machine), ItemIndex.Iron));
        Assert.AreEqual(3, FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(machine), brine, FluidInventoryMode.Input));
        manager.GetBuffer<ProductSlotElement>(machine).Clear();
        var fluids = manager.GetBuffer<FluidInventoryElement>(machine);
        FluidInventoryUtility.SetAmount(ref fluids, gas, FluidInventoryMode.Output, 99.5);
        Tick(world);
        Assert.AreEqual(CrafterStatusEnum.WaitingForOutput, manager.GetComponentData<CrafterState>(machine).Status);
        fluids = manager.GetBuffer<FluidInventoryElement>(machine);
        FluidInventoryUtility.SetAmount(ref fluids, gas, FluidInventoryMode.Output, 0);
        TickUntil(world, () => manager.GetComponentData<CrafterState>(machine).IsCraftingActive);
        Assert.AreEqual(0, InventorySlotUtility.Count(manager.GetBuffer<StorageSlotElement>(machine), ItemIndex.Iron));
        Assert.AreEqual(1, InventorySlotUtility.Count(manager.GetBuffer<StorageSlotElement>(machine), ItemIndex.Copper));
        var disk = SaveFluidWorld(world);
        yield return VerifyRestoredWorld(world, disk, _mods, restored =>
        {
            var current = restored.EntityManager;
            Entity producer = At<CrafterState>(current, cell);
            TickUntil(restored, () => current.GetBuffer<ProductSlotElement>(producer).Length > 0);
            var products = current.GetBuffer<ProductSlotElement>(producer);
            Assert.AreEqual(2, products.Length);
            Assert.AreEqual(1, products[0].Quantity);
            Assert.AreEqual(ItemIndex.Stone, products[1].ItemType);
            Assert.AreEqual(2, products[1].Quantity);
            var mix = current.GetBuffer<FluidInventoryElement>(producer);
            Assert.AreEqual(1, FluidInventoryUtility.GetAmount(mix, brine, FluidInventoryMode.Input));
            Assert.AreEqual(1, FluidInventoryUtility.GetAmount(mix, gas, FluidInventoryMode.Output));
            Assert.AreEqual(1, InventorySlotUtility.Count(current.GetBuffer<StorageSlotElement>(producer), ItemIndex.Copper));
            current.SetComponentData(current.CreateEntity(typeof(ChangeCrafterRecipeRequest)), new ChangeCrafterRecipeRequest(producer, 0));
            Tick(restored);
            Assert.AreEqual(0, current.GetBuffer<StorageSlotElement>(producer).Length);
            Assert.AreEqual(default(ProductOutputCursor), current.GetComponentData<ProductOutputCursor>(producer));
            var returned = current.GetBuffer<ProductSlotElement>(producer);
            Assert.AreEqual(3, returned.Length);
            Assert.AreEqual(ItemIndex.Copper, returned[2].ItemType);
            Assert.AreEqual(1, returned[2].Quantity);
            AssertWorldIsValid(restored);
        });
    }

    private static int2 FindSource(EntityManager manager, int brine)
    {
        using var sources = manager.CreateEntityQuery(typeof(FluidSourceElement));
        var rows = sources.GetSingletonBuffer<FluidSourceElement>(true);
        int index = 0;
        while (index < rows.Length && rows[index].FluidId != brine) index++;
        Assert.Less(index, rows.Length);
        var cell = rows[index].Cell;
        Assert.AreEqual(brine, manager.GetComponentData<ResourceNode>(At<ResourceNode>(manager, cell)).FluidId);
        return cell;
    }

    [UnityTest]
    public IEnumerator CombinedPacksCreateWorkingIntakeOnExternalSource()
    {
        foreach (var name in new[] { "automation", "foundry", "ironworks", "volcanic" })
        {
            string folder = Directory.CreateDirectory(Path.Combine(_mods, name)).FullName;
            foreach (string file in Directory.GetFiles(Path.Combine("Examples/Mods", name)))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
        }
        using var world = CreateWorld("Local mod set");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        Assert.AreEqual(5, catalog.Packs.Packs.Count);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        int brine = catalog.Packs.Resolve(Brine, ContentKindEnum.Fluid);
        int intake = catalog.Packs.Resolve("saltworks:building/intake", ContentKindEnum.Building);
        var manager = world.EntityManager;
        var cell = FindSource(manager, brine);
        SpawnBuilding(manager, intake, cell, DirectionEnum.Up);
        Tick(world);
        var building = At<FluidBuilding>(manager, cell);
        TickUntil(world, () => FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(building), brine, FluidInventoryMode.Output) > 0);
        AssertWorldIsValid(world);
    }

    private static void Supply(EntityManager manager, Entity target, ItemIndex item)
    {
        var slots = manager.GetBuffer<BuildingInputSlotElement>(target, true);
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].ItemType != item) continue;
            InventoryTestUtility.Add(manager, target, item, i);
            return;
        }
        Assert.Fail("Missing input slot");
    }
}
