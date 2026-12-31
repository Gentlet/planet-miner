using System;
using System.Collections;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class PackFluidPortTests
{
    private const string Brine = "saltworks:fluid/brine";
    private const string Chlorine = "saltworks:fluid/chlorine";
    private const string Water = "base:fluid/water";
    private string _root;
    private string _mods;
    private string _manifest;
    private JObject _pack;
    private JArray Ports => (JArray)_pack["buildings"][1]["fluidPorts"];

    [SetUp]
    public void SetUp()
    {
        _root = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "..", "Temp",
            "PackFluidPorts-" + Guid.NewGuid().ToString("N")));
        _mods = Path.Combine(_root, "Mods");
        var folder = Directory.CreateDirectory(Path.Combine(_mods, "factory")).FullName;
        foreach (string file in Directory.GetFiles("Examples/Mods/saltworks"))
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        _manifest = Path.Combine(folder, "manifest.json");
        _pack = JObject.Parse(File.ReadAllText(_manifest));
        var processor = _pack["buildings"][1];
        processor["footprint"] = new JArray(3, 2);
        processor["fluidPorts"] = new JArray
        {
            Port(0, 0, "West", "Input", Brine),
            Port(2, 1, "East", "Output", Chlorine),
            Port(1, 1, "North", "Output", Water)
        };
        ((JArray)_pack["recipes"][1]["fluidOutputs"]).Add(new JObject { ["fluid"] = Water, ["amount"] = 1 });
    }

    [TearDown]
    public void Clean() => Directory.Delete(_root, true);

    private static JObject Port(int x, int y, string side, string direction, string fluid) => new JObject
    {
        ["cell"] = new JArray(x, y), ["side"] = side, ["direction"] = direction, ["fluid"] = fluid
    };

    [TestCase("[0].cell[0]", -1)]
    [TestCase("[0].cell[1]", 2)]
    [TestCase("[0].cell[0]", 0.5)]
    [TestCase("[0].side", "East")]
    [TestCase("[0].side", "north")]
    [TestCase("[0].direction", "Both")]
    [TestCase("[0].direction", "Output")]
    [TestCase("[1].fluid", Water)]
    [TestCase("[1].fluid", "saltworks:fluid/missing")]
    [TestCase("[0].fluid", "base:item/iron")]
    public void RejectsInvalidFacesReferencesAndUnroutableRecipe(string path, object value)
    {
        Ports.SelectToken(path, true).Replace(JToken.FromObject(value));
        AssertInvalid();
    }

    [Test]
    public void RejectsEmptyAndDuplicatePorts()
    {
        Ports.Add(Port(0, 0, "West", "Output", Chlorine));
        AssertInvalid();
        Ports.Clear();
        AssertInvalid();
    }

    [Test]
    public void StorageCannotAcquireCrafterPorts()
    {
        _pack["buildings"][2]["fluidPorts"] = new JArray(Port(0, 0, "West", "Input", Brine));
        AssertInvalid();
    }

    [TestCase("Input", Brine)]
    [TestCase("Output", Water)]
    public void IntakeCanOnlyExposeItsProducedFluid(string direction, string fluid)
    {
        _pack["buildings"][0]["fluidPorts"] = new JArray(Port(0, 0, "North", direction, fluid));
        AssertInvalid();
    }

    [TestCase("Input", "North", Brine)]
    [TestCase("Output", "East", Brine)]
    [TestCase("Output", "North", Water)]
    public void PumpCannotRedefineItsAxisOrConvertFluids(string direction, string side, string fluid)
    {
        _pack["buildings"][3]["fluidPorts"] = new JArray(
            Port(0, 0, "South", "Input", Brine), Port(0, 0, side, direction, fluid));
        AssertInvalid();
    }

    private void AssertInvalid()
    {
        File.WriteAllText(_manifest, _pack.ToString());
        var error = Assert.Throws<InvalidDataException>(() =>
            LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
        StringAssert.Contains("manifest.json", error.Message);
        StringAssert.Contains("fluidPorts", error.Message);
    }

    [TestCase(DirectionEnum.Up, 0, 1, DirectionEnum.Up)]
    [TestCase(DirectionEnum.Right, 1, 2, DirectionEnum.Right)]
    [TestCase(DirectionEnum.Down, 2, 0, DirectionEnum.Down)]
    [TestCase(DirectionEnum.Left, 0, 0, DirectionEnum.Left)]
    public void RotatesAroundLowerLeftOfEffectiveFootprint(DirectionEnum direction, int x, int y, DirectionEnum face)
    {
        var port = new BuildingFluidPort(new int2(0, 1), DirectionEnum.Up, FluidInventoryMode.Output, 16000001);
        var origin = new int2(-13, 7);
        var world = port.WorldFace(origin, new int2(3, 2), direction);
        Assert.AreEqual(origin + new int2(x, y), world.Cell);
        Assert.AreEqual(face, world.Face);
    }

    [UnityTest]
    public IEnumerator RotatedCrafterKeepsTwoProductsOutOfTheInputAndRestoresOrders()
    {
        using var world = CreateWorld("Rotated fluid ports");
        yield return Initialize(world);
        var manager = world.EntityManager;
        int brine = Resolve(world, Brine, ContentKindEnum.Fluid);
        int chlorine = Resolve(world, Chlorine, ContentKindEnum.Fluid);
        int water = Resolve(world, Water, ContentKindEnum.Fluid);
        var origin = new int2(6, -4);
        var inlet = new int2(6, -1);
        var south = new int2(7, -5);
        var east = new int2(8, -3);
        var blank = new int2(5, -3);
        foreach (var cell in new[] { inlet, south, east, blank })
            SpawnBuilding(manager, Building(world, "pipe"), cell, DirectionEnum.Up);
        var machine = PlaceRefinery(world, origin, DirectionEnum.Right);
        var state = Networks(manager);
        Assert.AreEqual(3, state.ConnectionsByBuilding[machine].Count);
        Assert.AreEqual(0, manager.GetComponentData<FluidPipeState>(At<FluidPipeState>(manager, blank)).ConnectedFaces);
        var input = Network(manager, inlet);
        var gas = Network(manager, south);
        var liquid = Network(manager, east);
        var order = state.ConnectionOrders[(machine, At<FluidPipeState>(manager, inlet))];

        Fill(input, brine, 2);
        TickUntil(world, () => input.Amount == 0);
        Assert.AreEqual(2d, Stored(manager, machine, brine, FluidInventoryMode.Input));
        Assert.IsFalse(manager.GetComponentData<CrafterState>(machine).IsCraftingActive);
        TickUntil(world, () => manager.GetBuffer<ProductSlotElement>(machine).Length > 0);
        Assert.AreEqual(1d, Stored(manager, machine, chlorine, FluidInventoryMode.Output));
        Assert.AreEqual(1d, Stored(manager, machine, water, FluidInventoryMode.Output));
        Assert.AreEqual(0, input.Amount + gas.Amount + liquid.Amount);
        Tick(world, 1f / 16f);
        AssertSeparated(input, gas, liquid, chlorine, water, 0.125);
        Assert.AreEqual(0d, Network(manager, blank).Amount);
        var text = new StringBuilder();
        BuildingFluidPortText.Append(text, manager, machine, state);
        StringAssert.Contains("입력 포트  염수 / (6, -2) 북쪽 / 빈 망", text.ToString());
        StringAssert.Contains("출력 포트  염소 / (7, -4) 남쪽 / 연결됨", text.ToString());
        AssertWorldIsValid(world);

        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        yield return VerifyRestoredWorld(world, read.Snapshot, _mods, restored =>
        {
            var current = restored.EntityManager;
            var building = At<BuildingFluidPorts>(current, origin);
            Assert.AreEqual(DirectionEnum.Right, current.GetComponentData<Direction>(building).dir);
            var restoredState = Networks(current);
            Assert.AreEqual(order, restoredState.ConnectionOrders[(building, At<FluidPipeState>(current, inlet))]);
            var source = Network(current, inlet);
            var first = Network(current, south);
            var second = Network(current, east);
            Tick(restored, 1f / 16f);
            AssertSeparated(source, first, second, chlorine, water, 0.25);

            // 잘못된 유체의 망에는 입력 포트로 출력하거나 출력 포트로 입력할 수 없다.
            Fill(source, water, 1);
            Fill(first, brine, 2);
            Fill(second, 0, 0);
            Tick(restored, 1f / 16f);
            Assert.AreEqual(1d, source.Amount);
            Assert.AreEqual(2d, first.Amount);
            Assert.AreEqual(0d, Stored(current, building, brine, FluidInventoryMode.Input));
            Assert.AreEqual(water, second.FluidId);
            Assert.AreEqual(0.25, second.Amount);
            text.Clear();
            BuildingFluidPortText.Append(text, current, building, restoredState);
            StringAssert.Contains("유체 불일치", text.ToString());

            Fill(source, 0, 0);
            Fill(first, 0, 0);
            Fill(second, 0, 0);
            Tick(restored, 1f / 16f);
            AssertSeparated(source, first, second, chlorine, water, 0.125);
        });
    }

    [UnityTest]
    public IEnumerator TwoFacesOfOneTankKeepSeparatePermissionsAndOneConnectionOrder()
    {
        Ports[1] = Port(0, 1, "West", "Output", Chlorine);
        using var world = CreateWorld("Two faces on one tank");
        yield return Initialize(world);
        var manager = world.EntityManager;
        var cell = new int2(6, -3);
        SpawnBuilding(manager, Building(world, "tank"), cell, DirectionEnum.Up);
        var machine = PlaceRefinery(world, new int2(8, -3), DirectionEnum.Up);
        var state = Networks(manager);
        var connections = state.ConnectionsByBuilding[machine];
        Assert.AreEqual(2, connections.Count);
        Assert.AreEqual(connections[0].Order, connections[1].Order);
        Assert.AreEqual(1, state.ConnectionOrders.Count);
        var tank = ReadFluidNetwork(manager, At<FluidBuilding>(manager, cell));
        int brine = Resolve(world, Brine, ContentKindEnum.Fluid);
        int chlorine = Resolve(world, Chlorine, ContentKindEnum.Fluid);
        Fill(tank, brine, 2);
        TickUntil(world, () => tank.FluidId == chlorine);
        Assert.AreEqual(0d, Stored(manager, machine, brine, FluidInventoryMode.Input));
        Assert.AreEqual(1d, Stored(manager, machine, Resolve(world, Water, ContentKindEnum.Fluid), FluidInventoryMode.Output));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator RotatedPumpIgnoresWrongFluidBeforeDemandAndMovesBrineOnly()
    {
        _pack["buildings"][3]["fluidPorts"] = new JArray(
            Port(0, 0, "South", "Input", Brine), Port(0, 0, "North", "Output", Brine));
        using var world = CreateWorld("Filtered pump");
        yield return Initialize(world);
        var manager = world.EntityManager;
        var cell = new int2(6, -3);
        var offset = new int2(1, 0);
        SpawnBuilding(manager, Building(world, "pipe"), cell - offset, DirectionEnum.Up);
        SpawnBuilding(manager, Building(world, "pipe"), cell + offset, DirectionEnum.Up);
        SpawnBuilding(manager, Building(world, "pump"), cell, DirectionEnum.Right);
        Tick(world);
        var pump = At<FluidPumpWorkPreparation>(manager, cell);
        var source = Network(manager, cell - offset);
        var target = Network(manager, cell + offset);
        Fill(source, Resolve(world, Water, ContentKindEnum.Fluid), 3);
        Tick(world, 1f / 16f);
        Assert.IsFalse(manager.GetComponentData<FluidPumpWorkPreparation>(pump).CanTransfer);
        Assert.IsTrue(manager.IsComponentEnabled<PowerDemand>(pump));
        Assert.IsFalse(manager.IsComponentEnabled<PowerConsumer>(pump));
        Assert.AreEqual(0f, manager.GetComponentData<PowerDemand>(pump).RequestedEnergy);
        Assert.AreEqual(3d, source.Amount);
        Assert.AreEqual(0d, target.Amount);
        int brine = Resolve(world, Brine, ContentKindEnum.Fluid);
        Fill(source, brine, 3);
        Tick(world, 1f / 16f);
        Assert.IsTrue(manager.GetComponentData<FluidPumpWorkPreparation>(pump).CanTransfer);
        Assert.IsTrue(manager.IsComponentEnabled<PowerDemand>(pump));
        Assert.IsTrue(manager.IsComponentEnabled<PowerConsumer>(pump));
        Assert.AreEqual(10f / 16f, manager.GetComponentData<PowerDemand>(pump).RequestedEnergy);
        Assert.AreEqual(1.5d, source.Amount);
        Assert.AreEqual(1.5d, target.Amount);
        Assert.AreEqual(brine, target.FluidId);
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator IntakePublishesOnlyItsRotatedOutputAndLeavesOppositePipeEmpty()
    {
        _pack["buildings"][0]["fluidPorts"] = new JArray(Port(0, 0, "North", "Output", Brine));
        using var world = CreateWorld("Rotated intake");
        yield return Initialize(world);
        var manager = world.EntityManager;
        int brine = Resolve(world, Brine, ContentKindEnum.Fluid);
        var offset = new int2(1, 0);
        using var query = manager.CreateEntityQuery(typeof(FluidSourceElement));
        var sources = query.GetSingletonBuffer<FluidSourceElement>(true);
        int index = 0;
        for (; index < sources.Length; index++)
        {
            var source = sources[index];
            if (source.FluidId == brine && math.cmax(math.abs(source.Cell)) > 9 &&
                !FluidSourceElement.TryGetFluidId(sources, source.Cell + offset, out _) &&
                !FluidSourceElement.TryGetFluidId(sources, source.Cell - offset, out _)) break;
        }
        Assert.Less(index, sources.Length);
        var cell = sources[index].Cell;
        SpawnBuilding(manager, Building(world, "pipe"), cell + offset, DirectionEnum.Up);
        SpawnBuilding(manager, Building(world, "pipe"), cell - offset, DirectionEnum.Up);
        SpawnBuilding(manager, Building(world, "intake"), cell, DirectionEnum.Right);
        Tick(world);
        var intake = At<BuildingFluidPorts>(manager, cell);
        Assert.AreEqual(1, Networks(manager).ConnectionsByBuilding[intake].Count);
        var outlet = Network(manager, cell + offset);
        TickUntil(world, () => outlet.Amount > 0);
        Assert.AreEqual(brine, outlet.FluidId);
        Assert.AreEqual(0d, Network(manager, cell - offset).Amount);
        AssertWorldIsValid(world);
    }

    private static void AssertSeparated(FluidNetwork input, FluidNetwork first, FluidNetwork second,
        int firstId, int secondId, double amount)
    {
        Assert.AreEqual(0d, input.Amount);
        Assert.AreEqual(firstId, first.FluidId);
        Assert.AreEqual(secondId, second.FluidId);
        Assert.AreEqual(amount, first.Amount);
        Assert.AreEqual(amount, second.Amount);
    }

    private static void Fill(FluidNetwork network, int fluidId, double amount)
    {
        network.FluidId = fluidId;
        network.Amount = amount;
    }

    private static FluidNetwork Network(EntityManager manager, int2 cell) =>
        ReadFluidNetwork(manager, At<FluidPipeState>(manager, cell));

    private static FluidNetworkWorldState Networks(EntityManager manager)
    {
        using var config = manager.CreateEntityQuery(typeof(FluidConfig));
        return manager.GetComponentObject<FluidNetworkWorldState>(config.GetSingletonEntity());
    }

    private static double Stored(EntityManager manager, Entity building, int fluidId, FluidInventoryMode mode) =>
        FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(building, true), fluidId, mode);

    private static int Resolve(World world, string key, ContentKindEnum kind)
    {
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        int legacy = catalog.Catalog[catalog.Catalog.Resolve(kind, key, "Port test")].LegacyId;
        return legacy != 0 ? legacy : catalog.Packs.Resolve(key, kind);
    }

    private static int Building(World world, string name) =>
        Resolve(world, "saltworks:building/" + name, ContentKindEnum.Building);

    private static Entity PlaceRefinery(World world, int2 cell, DirectionEnum direction)
    {
        var manager = world.EntityManager;
        SpawnBuilding(manager, Building(world, "refinery"), cell, direction);
        Tick(world);
        var machine = At<BuildingFluidPorts>(manager, cell);
        int recipe = Resolve(world, "saltworks:recipe/evaporate", ContentKindEnum.Recipe);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(machine, recipe));
        Tick(world);
        Tick(world);
        return machine;
    }

    private IEnumerator Initialize(World world)
    {
        File.WriteAllText(_manifest, _pack.ToString());
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.ResearchBuilding, cell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var lab = At<BuildingIdentity>(manager, cell);
        var slots = manager.GetBuffer<BuildingInputSlotElement>(lab);
        int index = 0;
        while (index < slots.Length && slots[index].ItemType != ItemIndex.Iron) index++;
        InventoryTestUtility.Add(manager, lab, ItemIndex.Iron, index);
        int research = Resolve(world, "saltworks:research/salt", ContentKindEnum.Research);
        ResearchSelectionRequestUtility.Submit(manager, research);
        TickUntil(world, () =>
        {
            using var query = manager.CreateEntityQuery(typeof(ResearchProgressElement));
            foreach (var progress in query.GetSingletonBuffer<ResearchProgressElement>(true))
                if (progress.ResearchId == research) return progress.IsCompleted;
            return false;
        });
    }
}
