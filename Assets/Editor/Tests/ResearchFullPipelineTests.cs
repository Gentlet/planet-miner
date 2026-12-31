using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>설정/초기 실물은 통제하고 제품 GameSimulation의 실제 전력/연구/회수/이동/인계를 실행한다. 장면/UI 검증은 아니다.</summary>
public class ResearchFullPipelineTests : EcsWorldTestFixture
{
    private FullGameSimulationTestRig _rig;
    private Entity _registry;

    public override void SetUp()
    {
        base.SetUp();
        _rig = CreateFullGameSimulation(TestBuildingIds.ResearchBuilding);
        _registry = ResearchConfigInitializationSystem.Initialize(_entityManager, @"{
            'initiallyUnlockedRecipeIds':[1],
            'researches':[
                {'researchId':14000001,'displayName':'Iron','description':'','prerequisiteIds':[],
                 'ingredients':[{'itemId':12000005,'amount':1}],'cycleDuration':0.2,'progressPerCycle':10,'requiredProgress':20,'rewards':[]},
                {'researchId':14000002,'displayName':'Copper','description':'','prerequisiteIds':[],
                 'ingredients':[{'itemId':12000006,'amount':1}],'cycleDuration':0.2,'progressPerCycle':10,'requiredProgress':20,'rewards':[]}
            ]}");
        Assert.AreNotEqual(Entity.Null, _registry);
    }

    [Test]
    public void ActualCoalPower_AdvancesResearchAndConsumesOnlyWholeBundles()
    {
        SeedTransportWithoutMainFacilityGeneration();
        Entity generator = _rig.Spawn(TestBuildingIds.CoalGenerator, new int2(-6, 0));
        _rig.Generators.Add(generator);
        Entities.CreateStoredItem(generator, ItemIndex.Coal, 0);
        Entity building = _rig.Spawn(TestBuildingIds.ResearchBuilding, new int2(8, 4));
        Assert.IsFalse(_entityManager.IsComponentEnabled<ResearchInputConfigured>(building));
        Assert.AreEqual(0, _entityManager.GetBuffer<StorageSlotElement>(building).Length);
        _rig.Tick();
        Assert.IsTrue(_entityManager.IsComponentEnabled<ResearchInputConfigured>(building));
        Assert.AreEqual(2, _entityManager.GetBuffer<StorageSlotElement>(building).Length);
        Assert.IsTrue(_entityManager.IsComponentEnabled<PowerDemand>(building));
        Assert.IsFalse(_entityManager.IsComponentEnabled<PowerConsumer>(building));
        Assert.AreEqual(0f, _entityManager.GetComponentData<PowerDemand>(building).RequestedEnergy);
        Store(building, ItemIndex.Iron, 2);
        _rig.Tick();
        Assert.AreEqual(2, _rig.StoredQuantity(building, ItemIndex.Iron));
        double energyBefore = _rig.AvailableFuelEnergy();
        ResearchSelectionRequestUtility.Submit(_entityManager, 14000001);
        _rig.Tick();
        Assert.IsTrue(_entityManager.IsComponentEnabled<PowerDemand>(building));
        Assert.IsTrue(_entityManager.IsComponentEnabled<PowerConsumer>(building));
        Assert.AreEqual(2f, _entityManager.GetComponentData<PowerDemand>(building).RequestedEnergy);
        for (int i = 1; i < 12 && !Progress(0).IsCompleted; i++)
        {
            _rig.Tick();
        }
        Assert.IsTrue(Progress(0).IsCompleted);
        Assert.AreEqual(20d, Progress(0).Progress);
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId);
        Assert.Less(_rig.AvailableFuelEnergy(), energyBefore);
        Assert.AreEqual(0, _rig.StoredQuantity(building, ItemIndex.Iron));
        Assert.AreEqual(0, _rig.ItemCount(ItemIndex.Iron));
    }

    [Test]
    public void NoDrone_UnwantedMaterialStaysInResearchAndBlocksNewCycle()
    {
        _rig.SeedTransport(0, 0);
        Entity building = _rig.Spawn(TestBuildingIds.ResearchBuilding, new int2(8, 4));
        _rig.Tick();
        Store(building, ItemIndex.Iron, 2);
        Store(building, ItemIndex.Copper, 1);
        ResearchSelectionRequestUtility.Submit(_entityManager, 14000002);
        for (int i = 0; i < 15; i++)
        {
            _rig.Tick();
        }
        Assert.AreEqual(2, _rig.StoredQuantity(building, ItemIndex.Iron));
        Assert.AreEqual(1, _rig.StoredQuantity(building, ItemIndex.Copper));
        int recoverable = 0;
        foreach (var row in _entityManager.GetBuffer<ResearchRecoveryElement>(building, true)) recoverable += row.Quantity;
        Assert.AreEqual(2, recoverable);
        Assert.IsFalse(_entityManager.GetComponentData<ResearchWorkPreparation>(building).CanStartCycle);
        foreach (var item in _entityManager.GetBuffer<StorageSlotElement>(building, true))
        {
            Assert.Greater(InventoryTestUtility.Count(_entityManager, building), 0);
        }
        Assert.AreEqual(0d, Progress(1).Progress);
    }

    [Test]
    public void CancelledResearchRecovery_CanBeExplicitlyRecreatedWithoutExportingUsefulStock()
    {
        _rig.SeedTransport(0, 0);
        Entity building = _rig.Spawn(TestBuildingIds.ResearchBuilding, new int2(8, 4));
        _rig.Tick();
        Store(building, ItemIndex.Iron, 2);
        Store(building, ItemIndex.Copper, 1);
        ResearchSelectionRequestUtility.Submit(_entityManager, 14000002);
        _rig.Tick();
        using var query = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var tasks = query.ToEntityArray(Allocator.Temp);
        Entity original = Entity.Null;
        foreach (Entity task in tasks)
        {
            var value = _entityManager.GetComponentData<DroneLogisticsTask>(task);
            if (value.Kind == DroneLogisticsTaskKindEnum.StorageExport && value.Target == building)
            {
                original = task;
            }
        }
        Assert.AreNotEqual(Entity.Null, original);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, original);
        _rig.Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var cancelled));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, cancelled.Status);
        Entity excessive = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            building, ItemIndex.Iron, 3);
        Entity recreate = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            building, ItemIndex.Iron, 2);
        Entity duplicate = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            building, ItemIndex.Iron, 5);
        Entity useful = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            building, ItemIndex.Copper, 1);
        _rig.Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, excessive, out var excessiveResult));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, excessiveResult.Status);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, recreate, out var created));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, created.Status);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, duplicate, out var duplicated));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, duplicated.Status);
        Assert.AreEqual(created.Task, duplicated.Task);
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneTransportRequirement>(created.Task).Quantity);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, useful, out var rejected));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, rejected.Status);
        Assert.AreEqual(2, _rig.StoredQuantity(building, ItemIndex.Iron));
        Assert.AreEqual(1, _rig.StoredQuantity(building, ItemIndex.Copper));
    }

    [Test]
    public void AutomaticRecovery_UsesActualDronePickupWhileUsefulMaterialStays()
    {
        _rig.SeedTransport(1, 2);
        Entity building = _rig.Spawn(TestBuildingIds.ResearchBuilding, new int2(8, 4));
        _rig.Tick();
        Store(building, ItemIndex.Iron, 2);
        Store(building, ItemIndex.Copper, 1);
        ResearchSelectionRequestUtility.Submit(_entityManager, 14000002);
        _rig.Tick();
        Assert.AreEqual(2, _rig.StoredQuantity(building, ItemIndex.Iron));
        Assert.AreEqual(1, _rig.StoredQuantity(building, ItemIndex.Copper));
        for (int i = 0; i < 350 && _rig.StoredQuantity(building, ItemIndex.Iron) > 0; i++)
        {
            _rig.Tick();
        }
        Assert.AreEqual(0, _rig.StoredQuantity(building, ItemIndex.Iron));
        Assert.AreEqual(2, _rig.ItemCount(ItemIndex.Iron));
        Entity duplicate = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            building, ItemIndex.Iron, 2);
        _rig.Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, duplicate, out var existing));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, existing.Status);
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneTransportRequirement>(existing.Task).Quantity);
        for (int i = 0; i < 100; i++)
        {
            _rig.Tick();
        }
        int delivered = 0;
        using var storages = _entityManager.CreateEntityQuery(typeof(Storage), typeof(StorageSlotElement));
        using var owners = storages.ToEntityArray(Allocator.Temp);
        foreach (Entity owner in owners)
        {
            if (DroneSchedulingUtility.IsStorage(_entityManager, owner))
            {
                delivered += _rig.StoredQuantity(owner, ItemIndex.Iron);
            }
        }
        Assert.AreEqual(2, delivered);
        Assert.AreEqual(0, _entityManager.GetBuffer<ResearchRecoveryElement>(building).Length);
        using var taskQuery = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var tasks = taskQuery.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp);
        foreach (var task in tasks)
        {
            Assert.IsFalse(task.Kind == DroneLogisticsTaskKindEnum.StorageExport && task.Target == building &&
                task.State == DroneLogisticsTaskStateEnum.Open);
        }
    }

    [Test]
    public void ActualBeltAdmission_StopsAtTwoCyclesAndDoesNotOutputStoredMaterials()
    {
        SeedTransportWithoutMainFacilityGeneration();
        Entity building = _rig.Spawn(TestBuildingIds.ResearchBuilding, new int2(8, 4));
        _rig.Spawn(TestBuildingIds.Belt, new int2(7, 4), DirectionEnum.Right);
        _rig.Spawn(TestBuildingIds.Belt, new int2(11, 4), DirectionEnum.Right);
        ResearchSelectionRequestUtility.Submit(_entityManager, 14000001);
        _rig.Tick();
        for (int i = 0; i < 3; i++)
        {
            Entity item = Entities.CreateBeltItem(new int2(7, 4), DirectionEnum.Right, 1f, itemType: ItemIndex.Iron);
            _entityManager.AddComponent<DestroyItemRequest>(item);
            _entityManager.SetComponentEnabled<DestroyItemRequest>(item, false);
            _rig.Tick();
        }
        Assert.AreEqual(2, _rig.StoredQuantity(building, ItemIndex.Iron));
        _rig.Tick();
        Assert.AreEqual(2, _rig.StoredQuantity(building, ItemIndex.Iron));
        Assert.AreEqual(3, _rig.ItemCount(ItemIndex.Iron));
        Assert.AreEqual(0d, Progress(0).Progress);
        Assert.IsTrue(_entityManager.GetComponentData<ResearchWorkPreparation>(building).CanStartCycle);
    }

    private void SeedTransportWithoutMainFacilityGeneration()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var definitions = _entityManager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
        for (int i = 0; i < definitions.Length; i++)
        {
            var definition = definitions[i];
            if (definition.BuildingId != TestBuildingIds.MainFacility)
                continue;
            definition.Power.Generation = default;
            definitions[i] = definition;
            break;
        }

        _rig.SeedTransport(0, 0);
        Assert.IsFalse(_entityManager.HasComponent<PowerGenerator>(_rig.MainStation));
    }

    private void Store(Entity building, ItemIndex type, int quantity)
    {
        var slots = _entityManager.GetBuffer<BuildingInputSlotElement>(building, true);
        int slot = -1;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].ItemType == type)
            {
                slot = i;
                break;
            }
        }
        Assert.GreaterOrEqual(slot, 0);
        for (int i = 0; i < quantity; i++)
        {
            Entities.CreateStoredItem(building, type, slot);
        }
    }

    private ResearchProgressElement Progress(int index) => _entityManager.GetBuffer<ResearchProgressElement>(_registry, true)[index];
}
