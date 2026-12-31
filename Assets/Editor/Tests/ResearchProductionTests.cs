using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

public class ResearchProductionTests : EcsWorldTestFixture
{
    private Entity _registry;
    private SystemHandle _prepare;
    private SystemHandle _execute;
    private SystemHandle _decide;
    private SystemHandle _apply;
    private SystemHandle _items;
    private EndBuildingEntityCommandBufferSystem _end;

    public override void SetUp()
    {
        base.SetUp();
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        PrepareProductFluidDefinitions();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        CreateGameplayPrefabDatabases();
        var json = JObject.Parse(Resources.Load<TextAsset>(ResearchConfigLoader.DefaultResourcePath).text);
        foreach (var research in json["researches"])
        {
            research["cycleDuration"] = 0.2;
            research["requiredProgress"] = 20;
        }
        foreach (var ingredient in json["researches"][0]["ingredients"])
        {
            ingredient["amount"] = 2;
        }
        _registry = ResearchConfigInitializationSystem.Initialize(_entityManager, json.ToString());
        _prepare = _world.GetOrCreateSystem<ResearchWorkPreparationSystem>();
        _execute = _world.GetOrCreateSystem<ResearchExecutionSystem>();
        _decide = _world.GetOrCreateSystem<ResearchDecisionSystem>();
        _apply = _world.GetOrCreateSystem<ResearchProgressApplySystem>();
        _items = _world.GetOrCreateSystem<ItemLifecycleApplySystem>();
        _end = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    [Test]
    public void NoPowerDoesNotConsume_AndMissingBundleIsNeverPartiallyConsumed()
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        Store(building, ItemIndex.Iron, 2);
        Store(building, ItemIndex.Copper, 1);
        Prepare();
        Grant(building, 1f);
        Execute();
        Assert.AreEqual(3, Stored(building));
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Iron));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Copper));
        Store(building, ItemIndex.Copper, 1);
        Prepare();
        Grant(building, 0f);
        Execute();
        Assert.AreEqual(4, Stored(building));
        Assert.AreEqual(0, Cycle(building).ResearchId);
        Assert.AreEqual(0d, Progress().Progress);
    }

    [Test]
    public void LowSpeedResearchAccumulatesSmallPowerShare()
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        StoreBundle(building, 2);
        Tick(building, 1f);
        var cycle = Cycle(building);
        Assert.AreEqual(14000001, cycle.ResearchId);
        cycle.ElapsedTime = 0.125d;
        _entityManager.SetComponentData(building, cycle);
        Prepare();
        var preparation = _entityManager.GetComponentData<ResearchWorkPreparation>(building);
        preparation.Speed = 0.001f;
        _entityManager.SetComponentData(building, preparation);
        Grant(building, 0.001f);
        Simulation.SetDeltaTime(1f / 240f);
        Simulation.UpdateAndComplete(_decide);
        Simulation.UpdateAndComplete(_execute);
        Commit();
        Assert.Greater(Cycle(building).ElapsedTime, 0.125d);
        Assert.Less(Cycle(building).ElapsedTime, 0.12500001d);
        Assert.AreEqual(0, Stored(building));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NearCompletionRequiresTheFullRemainingPowerBudget(bool almostEnough)
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        StoreBundle(building, 2);
        Tick(building, 1f);
        var cycle = Cycle(building);
        cycle.ElapsedTime = math.asfloat(math.asint(0.2f) - 1);
        _entityManager.SetComponentData(building, cycle);
        const float delta = 1f / 16f;
        float exactShare = (float)(0.2f - cycle.ElapsedTime) / delta;
        float share = almostEnough ? math.asfloat(math.asint(exactShare) - 1) : 0.001f / 8000f;
        for (int i = 0; i < 2; i++)
        {
            Prepare();
            Grant(building, share);
            Simulation.SetDeltaTime(delta);
            Simulation.UpdateAndComplete(_decide);
            Simulation.UpdateAndComplete(_execute);
            Commit();
            if (i == 0)
            {
                Assert.AreEqual(cycle.ElapsedTime + delta * share, Cycle(building).ElapsedTime);
                Assert.AreEqual(0d, Progress().Progress);
            }
        }
        Assert.AreEqual(10d, Progress().Progress);
        Assert.AreEqual(0, Cycle(building).ResearchId);
    }

    [Test]
    public void ExistingCyclePausesAtZeroPowerAndUsesFractionalSupply()
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        StoreBundle(building, 2);
        Tick(building, 1f);
        Assert.AreEqual(0.1f, Cycle(building).ElapsedTime, 0.00001f);
        Assert.AreEqual(0, Stored(building));
        Tick(building, 0f);
        Assert.AreEqual(0.1f, Cycle(building).ElapsedTime, 0.00001f);
        Tick(building, 0.5f);
        Assert.AreEqual(0.15f, Cycle(building).ElapsedTime, 0.00001f);
        Assert.AreEqual(0d, Progress().Progress);
        Tick(building, 1f);
        Assert.AreEqual(10d, Progress().Progress);
        Assert.AreEqual(0, Cycle(building).ResearchId);
        Assert.AreEqual(0f, Cycle(building).ElapsedTime);
    }

    [Test]
    public void ParallelCompletions_PublishOnceAtEndBuildingAndResetDisabledCycle()
    {
        Entity first = Spawn(int2.zero);
        Entity second = Spawn(new int2(5, 0));
        Entity disabled = Spawn(new int2(10, 0));
        Select(14000001);
        StoreBundle(first, 2);
        StoreBundle(second, 2);
        _entityManager.SetComponentData(disabled, new ResearchCycleState { ResearchId = 14000001, ElapsedTime = 0.15f });
        _entityManager.AddComponent<Disabled>(disabled);
        Prepare();
        Grant(first, 1f);
        Grant(second, 1f);
        Execute();
        Commit();
        Prepare();
        Grant(first, 1f);
        Grant(second, 1f);
        Execute();
        Simulation.UpdateAndComplete(_apply);
        Assert.AreEqual(0d, Progress().Progress);
        Assert.IsFalse(Progress().IsCompleted);
        Assert.AreNotEqual(0, Selected());
        Assert.AreEqual(0.15f, Cycle(disabled).ElapsedTime);
        Simulation.UpdateAndComplete(_items);
        Simulation.Playback(_end);
        Assert.AreEqual(20d, Progress().Progress);
        Assert.IsTrue(Progress().IsCompleted);
        Assert.AreEqual(0, Selected());
        Assert.AreEqual(0, Cycle(disabled).ResearchId);
        var notice = _entityManager.GetComponentData<ResearchCycleResetResult>(_registry);
        Assert.AreEqual(ResearchCycleResetReasonEnum.ResearchCompleted, notice.Reason);
        Assert.AreEqual(0, _entityManager.GetBuffer<ResearchContributionElement>(first).Length);
        Commit();
        Assert.AreEqual(20d, Progress().Progress);
        Assert.AreEqual(notice.Revision, _entityManager.GetComponentData<ResearchCycleResetResult>(_registry).Revision);
        using var itemQuery = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, itemQuery.CalculateEntityCount());
        using var configs = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(_entityManager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity(), true),
            TestBuildingIds.Splitter, out var splitter));
        Assert.IsTrue(splitter.IsUnlocked);
    }

    [Test]
    public void HighSpeedCompletesOnlyOneCyclePerTickAndDiscardsRemainder()
    {
        using (var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
        {
            var configs = _entityManager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
            for (int i = 0; i < configs.Length; i++)
            {
                var config = configs[i];
                if (config.BuildingId == TestBuildingIds.ResearchBuilding)
                {
                    config.Research.Speed = 100f;
                    configs[i] = config;
                }
            }
        }
        Entity building = Spawn(int2.zero);
        Select(14000001);
        StoreBundle(building, 4);
        Tick(building, 1f);
        Assert.AreEqual(10d, Progress().Progress);
        Assert.AreEqual(4, Stored(building));
        Assert.AreEqual(0, Cycle(building).ResearchId);
        Assert.AreEqual(0f, Cycle(building).ElapsedTime);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PendingDemolition_ReportsResearchStoppedInsteadOfNoPower(bool cycleInProgress)
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        StoreBundle(building, 2);
        if (cycleInProgress)
        {
            Tick(building, 1f);
            StoreBundle(building, 2);
        }
        Prepare();
        Grant(building, 0f);
        var beforeApproval = new System.Text.StringBuilder();
        ResearchStatusTextUtility.Append(_entityManager, building, beforeApproval);
        StringAssert.Contains("전력 없음", beforeApproval.ToString());
        Grant(building, 1f);
        var originalCycle = Cycle(building);

        Entity request = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, building);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingDemolitionCommandSystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(building));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<PowerSupplyResetPreparationSystem>());
        Prepare();
        Execute();
        Assert.AreEqual(-1, _entityManager.GetComponentData<ResearchWorkPreparation>(building).DefinitionIndex);
        Assert.AreEqual(0f, _entityManager.GetComponentData<PowerSupplyResult>(building).SupplyRatio);
        Assert.AreEqual(0, _entityManager.GetBuffer<ResearchRecoveryElement>(building).Length);
        Assert.AreEqual(4, Stored(building));
        Assert.AreEqual(originalCycle.ResearchId, Cycle(building).ResearchId);
        Assert.AreEqual(originalCycle.ElapsedTime, Cycle(building).ElapsedTime);

        var stopped = new System.Text.StringBuilder();
        ResearchStatusTextUtility.Append(_entityManager, building, stopped);
        StringAssert.Contains("철거 대기 / 연구 중단", stopped.ToString());
        StringAssert.DoesNotContain("전력 없음", stopped.ToString());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DemolitionAndCompletionInSameEndBuilding_DeletesVictimAndPublishesCompletion(bool disabled)
    {
        Entity victim = Spawn(int2.zero);
        Entity survivor = Spawn(new int2(5, 0));
        Select(14000001);
        var progress = _entityManager.GetBuffer<ResearchProgressElement>(_registry);
        var previous = progress[0];
        previous.Progress = 10d;
        progress[0] = previous;
        StoreBundle(survivor, 2);
        Tick(survivor, 1f);

        Entity request = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, victim);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingDemolitionCommandSystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());
        ConfirmedBuildingDemolitionTestSystem.ConfirmApproved(_entityManager, prepareRefundCrew: true);
        if (disabled)
        {
            _entityManager.AddComponent<Disabled>(victim);
        }
        Prepare();
        Grant(survivor, 1f);
        Execute();

        var group = _world.GetOrCreateSystemManaged<BuildingStateApplyGroup>();
        group.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingLifecycleApplySystem>());
        group.AddSystemToUpdateList(_items);
        group.AddSystemToUpdateList(_apply);
        group.SortSystems();
        group.Update();
        Assert.IsTrue(_entityManager.Exists(victim));
        Assert.AreEqual(10d, Progress().Progress);
        Simulation.Playback(_end);
        Assert.IsFalse(_entityManager.Exists(victim));
        Assert.IsTrue(_entityManager.Exists(survivor));
        Assert.IsTrue(Progress().IsCompleted);
        Assert.AreEqual(20d, Progress().Progress);
        Assert.AreEqual(0, Selected());
        Assert.AreEqual(0, Cycle(survivor).ResearchId);
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void ChangeKeepsUnwantedAndExcessItemsOwnedAndBlocksAdmissionAndStart()
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        StoreBundle(building, 4);
        Select(14000002);
        Prepare();
        var recovery = _entityManager.GetBuffer<ResearchRecoveryElement>(building, true);
        int recoverable = 0;
        foreach (var row in recovery) recoverable += row.Quantity;
        Assert.AreEqual(4, recoverable);
        Assert.AreEqual(4, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Iron));
        Assert.AreEqual(4, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Copper));
        var work = _entityManager.GetComponentData<ResearchWorkPreparation>(building);
        Assert.IsFalse(work.CanStartCycle);
        Assert.AreEqual(0, _entityManager.GetBuffer<ResearchInputLimitElement>(building).Length);
        Grant(building, 1f);
        Execute();
        Assert.AreEqual(8, Stored(building));

        // 새 선택이 다시 필요로 하는 미인계 보관품은 현재 2주기 한도 안에서 그대로 사용한다.
        Select(14000001);
        Prepare();
        Assert.AreEqual(0, _entityManager.GetBuffer<ResearchRecoveryElement>(building).Length);
        Assert.IsTrue(_entityManager.GetComponentData<ResearchWorkPreparation>(building).CanStartCycle);
    }

    [Test]
    public void InputReservationCountsEarlierApprovalsAgainstExactTwoCycleLimit()
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        Store(building, ItemIndex.Iron, 3);
        Prepare();
        Entity first = Incoming(building, ItemIndex.Iron);
        Entity second = Incoming(building, ItemIndex.Iron);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingStorageInputReservationSystem>());
        int approved = (_entityManager.GetComponentData<BuildingItemInputDecision>(first).TargetSlotIndex >= 0 ? 1 : 0) +
            (_entityManager.GetComponentData<BuildingItemInputDecision>(second).TargetSlotIndex >= 0 ? 1 : 0);
        Assert.AreEqual(1, approved);
    }

    [Test]
    public void CompletedBuildingDoesNotReturnBufferedUnconsumedMaterials()
    {
        Entity building = Spawn(int2.zero);
        Select(14000001);
        var progress = _entityManager.GetBuffer<ResearchProgressElement>(_registry);
        var previous = progress[0];
        previous.Progress = 10d;
        progress[0] = previous;
        StoreBundle(building, 4);
        for (int i = 0; i < 2; i++)
        {
            Tick(building, 1f);
        }
        Assert.IsTrue(Progress().IsCompleted);
        Assert.AreEqual(0, Selected());
        Assert.AreEqual(4, Stored(building));
        Prepare();
        Assert.AreEqual(4, Stored(building));
        Assert.AreEqual(0, _entityManager.GetBuffer<ResearchRecoveryElement>(building).Length);
    }

    [Test]
    public void ResearchInputOpensAtFirstPreparationAndKeepsStockOnLaterTicks()
    {
        Select(14000001);
        Entity building = SpawnBeforePreparation(int2.zero);
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        var delivery = new DroneLogisticsTask
        {
            Kind = DroneLogisticsTaskKindEnum.StorageImport,
            Area = DroneTransportAreaEnum.Input,
            ItemType = ItemIndex.Iron
        };

        void CheckInput(int slotCount, int quantity, int space)
        {
            Assert.AreEqual(slotCount > 0, _entityManager.IsComponentEnabled<ResearchInputConfigured>(building));
            Assert.AreEqual(slotCount, _entityManager.GetComponentData<Storage>(building).SlotCount);
            Assert.AreEqual(slotCount, _entityManager.GetBuffer<StorageSlotElement>(building).Length);
            var slots = _entityManager.GetBuffer<BuildingInputSlotElement>(building);
            Assert.AreEqual(slotCount, slots.Length);
            var filter = _entityManager.GetComponentData<StorageFilter>(building);
            Assert.AreEqual(StorageFilterMode.Whitelist, filter.Mode);
            Assert.AreEqual(slotCount > 0, filter.IsItemAllowed(ItemIndex.Iron));
            Assert.IsFalse(filter.IsItemAllowed(ItemIndex.Iron_Ore));
            foreach (var slot in slots)
            {
                Assert.IsTrue(filter.IsItemAllowed(slot.ItemType));
            }
            Assert.AreEqual(quantity, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Iron));
            Assert.AreEqual(space, DroneTransportEndpointUtility.DestinationSpace(
                _entityManager, delivery, building, registry.GetSingletonEntity(), 10));
        }

        CheckInput(0, 0, 0);
        Prepare();
        int count = _entityManager.GetBuffer<BuildingInputSlotElement>(building).Length;
        Assert.Greater(count, 0);
        CheckInput(count, 0, 4);
        Store(building, ItemIndex.Iron, 1);
        Prepare();
        CheckInput(count, 1, 3);
    }

    private Entity Spawn(int2 position)
    {
        Entity building = SpawnBeforePreparation(position);
        Prepare();
        return building;
    }

    private Entity SpawnBeforePreparation(int2 position)
    {
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, new SpawnBuildingRequest(TestBuildingIds.ResearchBuilding, position));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingLifecycleApplySystem>());
        Simulation.Playback(_end);
        using var query = _entityManager.CreateEntityQuery(typeof(ResearchCycleState), typeof(GridPosition));
        using var entities = query.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in entities)
        {
            if (_entityManager.GetComponentData<GridPosition>(entity).Value.Equals(position))
            {
                return entity;
            }
        }
        throw new AssertionException("Research spawn failed.");
    }

    private void Select(int id)
    {
        ResearchSelectionRequestUtility.Submit(_entityManager, id);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ResearchSelectionCommandSystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());
    }

    private void Prepare()
    {
        Simulation.UpdateAndComplete(_prepare);
    }

    private void Grant(Entity building, float ratio)
    {
        _entityManager.SetComponentData(building, new PowerDemand { RequestedEnergy = 2f });
        _entityManager.SetComponentEnabled<PowerDemand>(building, true);
        _entityManager.SetComponentData(building, new PowerSupplyResult { SupplyRatio = ratio, AllocatedEnergy = ratio * 2f });
    }

    private void Tick(Entity building, float ratio)
    {
        Prepare();
        Grant(building, ratio);
        Execute();
        Commit();
    }

    private void Commit()
    {
        Simulation.UpdateAndComplete(_items);
        Simulation.UpdateAndComplete(_apply);
        Simulation.Playback(_end);
    }

    private void Execute()
    {
        Simulation.SetDeltaTime(0.1f);
        Simulation.UpdateAndComplete(_decide);
        Simulation.UpdateAndComplete(_execute);
    }

    private Entity[] Store(Entity building, ItemIndex type, int count)
    {
        int slot = -1;
        var slots = _entityManager.GetBuffer<BuildingInputSlotElement>(building, true);
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].ItemType == type)
            {
                slot = i;
                break;
            }
        }
        Assert.GreaterOrEqual(slot, 0);
        var entities = new Entity[count];
        for (int i = 0; i < count; i++)
        {
            Entities.CreateStoredItem(building, type, slot);
        }
        return entities;
    }

    private void StoreBundle(Entity building, int amount)
    {
        Store(building, ItemIndex.Iron, amount);
        Store(building, ItemIndex.Copper, amount);
    }

    private Entity Incoming(Entity building, ItemIndex type)
    {
        Entity item = Entities.CreateBeltItem(new int2(-1, 0), DirectionEnum.Right, 1f, itemType: type);
        _entityManager.SetComponentData(item, new BuildingItemInputDecision(building, true, -1));
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item, true);
        return item;
    }

    private int Stored(Entity building) => InventoryTestUtility.Count(_entityManager, building);
    private ResearchCycleState Cycle(Entity building) => _entityManager.GetComponentData<ResearchCycleState>(building);
    private int Selected() => _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId;
    private ResearchProgressElement Progress() => _entityManager.GetBuffer<ResearchProgressElement>(_registry, true)[0];
}
