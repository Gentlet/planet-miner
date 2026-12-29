using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>EndBuilding에서 서로 다른 유체망 사이의 새 빈 관을 어느 공급자가 먼저 차지하는지 확인한다.</summary>
public sealed class FluidSupplyOrderTests
{
    private const int Water = 16000001;
    private const int Brine = 16000003;
    private const int Wash = 13000020;
    private World _world;
    private EntityManager _manager;
    private Entity _config;
    private Entity _supplier;
    private Entity _competitor;
    private Entity _outlet;
    private Entity _inlet;
    private Entity _other;
    private Entity _bypass;
    private FluidNetworkWorldState State => _manager.GetComponentObject<FluidNetworkWorldState>(_config);

    [SetUp]
    public void SetUp()
    {
        _world = new World(nameof(FluidSupplyOrderTests));
        _manager = _world.EntityManager;
        _config = _manager.CreateEntity(typeof(FluidConfig));
        _manager.SetComponentData(_config, new FluidConfig { MaximumNetworkSpan = 64 });
    }

    [TearDown]
    public void TearDown() => _world.Dispose();

    [TestCase(FluidBuildingRole.WaterIntake, false)]
    [TestCase(FluidBuildingRole.Pump, false)]
    [TestCase(FluidBuildingRole.Pump, true)]
    [TestCase(FluidBuildingRole.Crafter, false)]
    public void PendingEndpointCannotClaimBridgeAndCancellationKeepsOrder(FluidBuildingRole role, bool atInlet)
    {
        SetUpContest(role, false);
        Entity pending = atInlet ? _inlet : _outlet;
        _manager.AddComponent<PendingBuildingDemolition>(pending);
        Entity bridge = Pipe(1, 0);
        Publish();

        Assert.IsFalse(FluidTransferEndpointUtility.TryGetConnectedNetwork(_manager, State, pending, out _));
        Assert.IsTrue(State.ConnectionsByBuilding[_supplier].Exists(c => c.Storage == pending));
        Assert.AreEqual(10ul, State.ConnectionOrders[(_supplier, _outlet)]);
        Assert.AreSame(Network(_other), Network(bridge));
        Assert.AreEqual(1, Network(_outlet).Amount);
        Assert.AreEqual(1, Network(_other).Amount);

        _manager.RemoveComponent<PendingBuildingDemolition>(pending);
        _manager.DestroyEntity(bridge);
        bridge = Pipe(1, 0);
        Publish();
        Assert.IsTrue(FluidTransferEndpointUtility.TryGetConnectedNetwork(_manager, State, pending, out _));
        Assert.AreSame(Network(_outlet), Network(bridge));
        Assert.AreEqual(10ul, State.ConnectionOrders[(_supplier, _outlet)]);
    }

    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public void OnlySegmentsWithinTheSpanCanSupplyANewBridge(bool inlet, bool removeLastPipe)
    {
        SetUpContest(FluidBuildingRole.Pump, false);
        Entity tail = Entity.Null;
        for (int i = 1; i <= 64; i++)
        {
            tail = inlet ? Pipe(0, -2 - i) : Pipe(-i, 0);
        }
        Publish();
        Entity endpoint = inlet ? _inlet : _outlet;
        Assert.IsTrue(Network(endpoint).ExceedsSpan);
        Assert.IsFalse(FluidTransferEndpointUtility.TryGetConnectedNetwork(_manager, State, endpoint, out _));

        // 소속을 정하기 전의 입구가 64칸으로 줄어들면 이번 경합에서부터 공급할 수 있다.
        if (removeLastPipe)
        {
            _manager.DestroyEntity(tail);
        }
        Entity bridge = Pipe(1, 0);
        Publish();
        Assert.AreEqual(!removeLastPipe, Network(endpoint).ExceedsSpan);
        Assert.AreSame(Network(removeLastPipe ? _outlet : _other), Network(bridge));
        Assert.AreEqual(10ul, State.ConnectionOrders[(_supplier, _outlet)]);
    }

    [Test]
    public void EmptyBypassCannotSuppressPumpBeforeItHasAFluid()
    {
        SetUpContest(FluidBuildingRole.Pump, false);
        Entity bridge = Pipe(1, 0);
        Pipe(1, -1);
        Pipe(1, -2);
        Publish();
        Assert.AreSame(Network(_outlet), Network(bridge));
        Assert.AreSame(Network(_inlet), Network(bridge));
        Assert.AreEqual(2, Network(bridge).Amount);
        Assert.AreEqual(1, Network(_other).Amount);
        Assert.IsFalse(FluidPumpConnectionUtility.TryGetNetworks(_manager, State, _supplier, out _, out _, out _));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExistingPumpBypassOnlySuppressesSupplyUntilItIsActuallyRemoved(bool removed)
    {
        SetUpContest(FluidBuildingRole.Pump, true);
        if (removed)
        {
            _manager.DestroyEntity(_bypass);
        }
        Entity bridge = Pipe(1, 0);
        Publish();
        Assert.AreEqual(!removed, Network(_inlet) == Network(_outlet));
        Assert.AreSame(Network(removed ? _outlet : _other), Network(bridge));
    }

    [Test]
    public void PumpInletWithNoRemainderAfterSplitDoesNotSupplyTheOutlet()
    {
        SetUpContest(FluidBuildingRole.Pump, false);
        Entity middle = Pipe(1, -2);
        Entity end = Pipe(2, -2);
        _manager.SetComponentData(_inlet, new PlacementStamp(1, 1));
        _manager.SetComponentData(middle, new PlacementStamp(2, 1));
        _manager.SetComponentData(end, new PlacementStamp(3, 1));
        Publish();
        Assert.AreEqual(_inlet, Network(_inlet).Members[0].Building);
        Network(_inlet).Amount = double.Epsilon;
        _manager.DestroyEntity(middle);
        Entity bridge = Pipe(1, 0);
        Publish();
        Assert.AreEqual(0d, Network(_inlet).Amount);
        Assert.AreEqual(double.Epsilon, Network(end).Amount);
        Assert.AreSame(Network(_other), Network(bridge));
    }

    [Test]
    public void PendingCrafterInputDoesNotSuppressActiveSameFluidOutput()
    {
        SetUpContest(FluidBuildingRole.Crafter, true);
        _manager.AddComponent<PendingBuildingDemolition>(_inlet);
        Entity bridge = Pipe(1, 0);
        Publish();

        Assert.AreSame(Network(_inlet), Network(_outlet));
        Assert.AreSame(Network(_outlet), Network(bridge));
        Assert.AreEqual(5, Network(_outlet).Amount);
        Assert.AreEqual(1, Network(_other).Amount);
        Assert.AreEqual(1, OutputInventory());
        Assert.AreEqual(11ul, State.ConnectionOrders[(_supplier, _inlet)]);
    }

    [Test]
    public void RemovingCrafterBypassAndAddingBridgeInSamePublicationUsesSplitWaterSegments()
    {
        SetUpContest(FluidBuildingRole.Crafter, true);
        _manager.DestroyEntity(_bypass);
        Entity bridge = Pipe(1, 0);
        Publish();

        Assert.AreNotSame(Network(_inlet), Network(_outlet));
        Assert.AreSame(Network(_outlet), Network(bridge));
        Assert.AreEqual(2, Network(_inlet).Amount, 1e-12);
        Assert.AreEqual(2, Network(_outlet).Amount, 1e-12);
        Assert.AreEqual(1, Network(_other).Amount);
        Assert.AreEqual(1, OutputInventory());
        Assert.AreEqual(10ul, State.ConnectionOrders[(_supplier, _outlet)]);
    }

    [Test]
    public void EmptyReplacementCannotRetroactivelyChangeCompetitionBetweenStoredSegments()
    {
        SetUpContest(FluidBuildingRole.Crafter, true);
        _manager.DestroyEntity(_bypass);
        Entity replacement = Pipe(-1, -1);
        Entity bridge = Pipe(1, 0);
        Publish();

        // 두 수관 모두 비어 있는 상태에서 출구 우선순위를 정한다. 그 후 두 구간이 다시 이어진다.
        Assert.AreSame(Network(_outlet), Network(bridge));
        Assert.AreSame(Network(_outlet), Network(replacement));
        Assert.AreSame(Network(_outlet), Network(_inlet));
        Assert.AreEqual(4, Network(_outlet).Amount, 1e-12);
        Assert.AreEqual(1, Network(_other).Amount);
        Assert.AreEqual(1, OutputInventory());
    }

    [Test]
    public void SameFluidInputAtCapacityKeepsOutputEligibleOnSharedSegment()
    {
        SetUpContest(FluidBuildingRole.Crafter, true);
        _manager.GetBuffer<FluidInventoryElement>(_supplier).Add(new FluidInventoryElement
        {
            FluidId = Water, Mode = FluidInventoryMode.Input, Amount = 1
        });
        Entity bridge = Pipe(1, 0);
        Publish();

        Assert.AreSame(Network(_inlet), Network(_outlet));
        Assert.AreSame(Network(_outlet), Network(bridge));
        Assert.AreEqual(5, Network(_outlet).Amount);
        Assert.AreEqual(1, OutputInventory());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void IntactWaterSegmentStillNeedsCrafterInputEvenWhenBypassAwaitsDemolition(bool pending)
    {
        SetUpContest(FluidBuildingRole.Crafter, true);
        if (pending) _manager.AddComponent<PendingBuildingDemolition>(_bypass);
        Entity bridge = Pipe(1, 0);
        Publish();

        Assert.AreSame(Network(_inlet), Network(_outlet));
        Assert.AreSame(Network(_other), Network(bridge));
        Assert.AreEqual(5, Network(_outlet).Amount);
        Assert.AreEqual(1, OutputInventory());
    }

    private void SetUpContest(FluidBuildingRole role, bool joinPorts)
    {
        // 두 출구는 (0, 0), (2, 0)에 있다. 둘 사이의 한 칸은 다음 공개 때만 설치한다.
        _supplier = Place(role, 0, -1, Water);
        _competitor = Place(FluidBuildingRole.WaterIntake, 2, -1, Brine);
        _outlet = Pipe(0, 0);
        _other = Pipe(2, 0);
        if (role != FluidBuildingRole.WaterIntake) _inlet = Pipe(0, -2);
        if (role == FluidBuildingRole.Crafter) AddWashRecipe();
        if (joinPorts)
        {
            Pipe(-1, 0);
            _bypass = Pipe(-1, -1);
            Pipe(-1, -2);
        }
        Publish();

        var state = State;
        state.ConnectionOrders[(_supplier, _outlet)] = 10;
        state.ConnectionOrders[(_competitor, _other)] = 20;
        state.NextConnectionOrder = 20;
        if (role != FluidBuildingRole.WaterIntake)
        {
            state.ConnectionOrders[(_supplier, _inlet)] = 11;
            Fill(_inlet, Water);
            Assert.AreEqual(joinPorts, Network(_inlet) == Network(_outlet));
        }
        Fill(_outlet, Water);
        Fill(_other, Brine);
    }

    private void AddWashRecipe()
    {
        var ports = new BuildingFluidPorts();
        ports.Entries.Add(new BuildingFluidPort(int2.zero, DirectionEnum.Down, FluidInventoryMode.Input, Water));
        ports.Entries.Add(new BuildingFluidPort(int2.zero, DirectionEnum.Up, FluidInventoryMode.Output, Water));
        _manager.AddComponentData(_supplier, ports);
        _manager.AddComponentData(_supplier, new CrafterState { SelectedRecipeId = Wash });
        _manager.AddBuffer<FluidInventoryElement>(_supplier).Add(new FluidInventoryElement
        {
            FluidId = Water, Mode = FluidInventoryMode.Output, Amount = 1
        });
        var recipe = new RecipeConfigElement { Id = Wash, IsUnlocked = true, CraftTime = 1 };
        recipe.FluidIngredients.Add(new FluidRecipeAmount { FluidId = Water, Amount = 1 });
        recipe.FluidOutputs.Add(new FluidRecipeAmount { FluidId = Water, Amount = 1 });
        Entity registry = _manager.CreateEntity(typeof(RecipeRegistry));
        _manager.AddBuffer<RecipeConfigElement>(registry).Add(recipe);
    }

    private Entity Pipe(int x, int y)
    {
        Entity pipe = Place(FluidBuildingRole.Pipe, x, y, 0);
        _manager.AddComponent<FluidPipeState>(pipe);
        return pipe;
    }

    private Entity Place(FluidBuildingRole role, int x, int y, int producedFluid)
    {
        Entity entity = _manager.CreateEntity(typeof(FluidBuilding), typeof(GridPosition), typeof(Direction),
            typeof(BuildingFootprint), typeof(PlacementStamp));
        _manager.SetComponentData(entity, new GridPosition { Value = new int2(x, y) });
        _manager.SetComponentData(entity, new BuildingFootprint { Size = new int2(1) });
        _manager.SetComponentData(entity, new Direction { dir = DirectionEnum.Up });
        _manager.SetComponentData(entity, new FluidBuilding
        {
            Config = new BuildingFluidConfig
            {
                Role = role, NetworkCapacity = 2, ProducedFluidId = producedFluid,
                MaximumTransferPerSecond = 4, InputPerSecond = 4, OutputPerSecond = 4
            }
        });
        return entity;
    }

    private void Fill(Entity pipe, int fluidId)
    {
        var network = Network(pipe);
        network.FluidId = fluidId;
        network.Amount = network.Members.Count;
    }

    private void Publish()
    {
        using var config = _manager.CreateEntityQuery(typeof(FluidConfig));
        FluidNetworkPublication.Publish(_manager, config);
    }

    private FluidNetwork Network(Entity pipe) => State.Topology.NetworkByBuilding[pipe];

    private double OutputInventory() => FluidInventoryUtility.GetAmount(
        _manager.GetBuffer<FluidInventoryElement>(_supplier, true), Water, FluidInventoryMode.Output);
}
