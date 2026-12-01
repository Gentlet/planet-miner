using System;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;

public class ResearchSelectionTests : EcsWorldTestFixture
{
    private Entity _registry;
    private SystemHandle _selection;
    private EndCommandEntityCommandBufferSystem _endCommand;

    public override void SetUp()
    {
        base.SetUp();
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        PrepareProductFluidDefinitions();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        _registry = ResearchConfigInitializationSystem.Initialize(_entityManager);
        _selection = _world.GetOrCreateSystem<ResearchSelectionCommandSystem>();
        _endCommand = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SelectionWithoutBuildings_IsPublishedAtEndCommandAndResultIsConsumedOnce(bool legacyWithoutNotice)
    {
        if (legacyWithoutNotice)
        {
            _entityManager.RemoveComponent<ResearchCycleResetResult>(_registry);
        }
        Entity request = Submit(14000001);
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(_entityManager, request, out _));
        Simulation.UpdateAndComplete(_selection);

        Assert.AreEqual(0, ActiveResearch());
        Assert.IsTrue(_entityManager.HasComponent<ResearchSelectionRequest>(request));
        Assert.IsFalse(_entityManager.HasComponent<ResearchSelectionResult>(request));
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(_entityManager, request, out _));
        Simulation.Playback(_endCommand);

        Assert.AreEqual(14000001, ActiveResearch());
        Assert.IsFalse(_entityManager.HasComponent<ResearchSelectionRequest>(request));
        AssertResult(request, 14000001, ResearchSelectionStatusEnum.Selected);
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(_entityManager, request, out _));
        using var buildings = _entityManager.CreateEntityQuery(typeof(BuildingIdentity));
        Assert.AreEqual(0, buildings.CalculateEntityCount());
    }

    [TestCase(0, ResearchSelectionStatusEnum.RejectedUnknownResearch)]
    [TestCase(14099999, ResearchSelectionStatusEnum.RejectedUnknownResearch)]
    [TestCase(14000003, ResearchSelectionStatusEnum.RejectedPrerequisites)]
    [TestCase(14000001, ResearchSelectionStatusEnum.RejectedCompleted)]
    public void RejectedSelection_PreservesPreviousSelectionAndLocalCycle(int researchId, ResearchSelectionStatusEnum status)
    {
        SetActive(14000002);
        SetProgress(14000002, 20f, false);
        if (status == ResearchSelectionStatusEnum.RejectedCompleted)
        {
            SetProgress(14000001, 100f, true);
        }
        Entity building = CreateCycle(14000002, 2f);
        Entity request = Submit(researchId);
        RunCommand();

        Assert.AreEqual(14000002, ActiveResearch());
        AssertCycle(building, 14000002, 2f);
        Assert.AreEqual(20f, GetProgress(14000002).Progress);
        AssertResult(request, researchId, status);
    }

    [Test]
    public void Change_ResetsEnabledAndDisabledCyclesButPreservesProgressAndStoredItems()
    {
        SetActive(14000001);
        SetProgress(14000001, 30f, false);
        SetProgress(14000002, 20f, false);
        Entity active = CreateCycle(14000001, 2f);
        Entity disabled = CreateCycle(14000001, 3f, true);
        Entity item = _entityManager.CreateEntity(typeof(ItemIdentity));
        _entityManager.SetComponentData(item, new ItemIdentity(ItemTypeEnum.Iron));
        _entityManager.AddBuffer<StorageSlotElement>(active).Add(new StorageSlotElement(ItemTypeEnum.Iron, 1));
        Entity request = Submit(14000002);
        Simulation.UpdateAndComplete(_selection);
        AssertCycle(active, 14000001, 2f);
        AssertCycle(disabled, 14000001, 3f);
        Assert.AreEqual(14000001, ActiveResearch());
        Simulation.Playback(_endCommand);

        Assert.AreEqual(14000002, ActiveResearch());
        AssertCycle(active, 0, 0f);
        AssertCycle(disabled, 0, 0f);
        Assert.AreEqual(30f, GetProgress(14000001).Progress);
        Assert.AreEqual(20f, GetProgress(14000002).Progress);
        Assert.AreEqual(1, _entityManager.GetBuffer<StorageSlotElement>(active, true)[0].Quantity);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, active), 0);
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(1, items.CalculateEntityCount());
        AssertResult(request, 14000002, ResearchSelectionStatusEnum.Selected);
    }

    [Test]
    public void RepeatedCurrentSelection_PreservesLocalCycles()
    {
        SetActive(14000001);
        Entity active = CreateCycle(14000001, 2f);
        Entity disabled = CreateCycle(14000001, 3f, true);
        Entity first = Submit(14000001);
        Entity second = Submit(14000001);
        RunCommand();

        AssertCycle(active, 14000001, 2f);
        AssertCycle(disabled, 14000001, 3f);
        AssertResult(first, 14000001, ResearchSelectionStatusEnum.AlreadySelected);
        AssertResult(second, 14000001, ResearchSelectionStatusEnum.AlreadySelected);
        Assert.AreEqual(0u, _entityManager.GetComponentData<ResearchCycleResetResult>(_registry).Revision);
    }

    [Test]
    public void ReceptionOrder_AfterArchetypeChanges_ReturnToOriginalStillResetsCycle()
    {
        SetActive(14000001);
        Entity building = CreateCycle(14000001, 2f);
        Entity first = Submit(14000002);
        Entity second = Submit(14000001);
        _entityManager.AddComponent<GridPosition>(first);
        var group = _world.GetOrCreateSystemManaged<CommandGroup>();
        group.AddSystemToUpdateList(_selection);
        group.AddSystemToUpdateList(_endCommand);
        group.SortSystems();
        group.Update();

        Assert.AreEqual(14000001, ActiveResearch());
        AssertCycle(building, 0, 0f);
        AssertResult(first, 14000002, ResearchSelectionStatusEnum.Selected);
        AssertResult(second, 14000001, ResearchSelectionStatusEnum.Selected);
        var reset = _entityManager.GetComponentData<ResearchCycleResetResult>(_registry);
        Assert.AreEqual(1u, reset.Revision);
        Assert.AreEqual(ResearchCycleResetReasonEnum.SelectionChanged, reset.Reason);
    }

    [TestCase(14099999, ResearchSelectionStatusEnum.RejectedUnknownResearch)]
    [TestCase(14000003, ResearchSelectionStatusEnum.RejectedPrerequisites)]
    public void InvalidLaterRequest_DoesNotRevertEarlierValidSelection(int rejectedId, ResearchSelectionStatusEnum rejectedStatus)
    {
        SetActive(14000001);
        Entity building = CreateCycle(14000001, 2f);
        Entity first = Submit(14000002);
        Entity second = Submit(rejectedId);
        RunCommand();

        Assert.AreEqual(14000002, ActiveResearch());
        AssertCycle(building, 0, 0f);
        AssertResult(first, 14000002, ResearchSelectionStatusEnum.Selected);
        AssertResult(second, rejectedId, rejectedStatus);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SelectionRequiresEveryPrerequisite(bool allCompleted)
    {
        SetProgress(14000001, 100f, true);
        if (allCompleted)
        {
            SetProgress(14000002, 100f, true);
        }
        Entity request = Submit(14000004);
        RunCommand();

        Assert.AreEqual(allCompleted ? 14000004 : 0, ActiveResearch());
        AssertResult(request, 14000004, allCompleted
            ? ResearchSelectionStatusEnum.Selected : ResearchSelectionStatusEnum.RejectedPrerequisites);
        Assert.IsTrue(GetProgress(14000001).IsCompleted);
    }

    [Test]
    public void PendingRequest_WaitsForResearchRegistryThenUsesItsDefinitions()
    {
        using var inputWorld = new World("PendingResearchSelection");
        var manager = inputWorld.EntityManager;
        Entity request = ResearchSelectionRequestUtility.Submit(manager, 14000001);
        var selection = inputWorld.GetOrCreateSystem<ResearchSelectionCommandSystem>();
        var end = inputWorld.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        var group = inputWorld.GetOrCreateSystemManaged<CommandGroup>();
        group.AddSystemToUpdateList(selection);
        group.AddSystemToUpdateList(end);
        group.SortSystems();
        group.Update();
        Assert.IsTrue(manager.HasComponent<ResearchSelectionRequest>(request));
        Assert.IsFalse(manager.HasComponent<ResearchSelectionResult>(request));

        inputWorld.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        inputWorld.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        inputWorld.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        inputWorld.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        Entity registry = ResearchConfigInitializationSystem.Initialize(manager);
        group.Update();
        Assert.AreEqual(14000001, manager.GetComponentData<ResearchState>(registry).ActiveResearchId);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(manager, request, out var result));
        Assert.AreEqual(ResearchSelectionStatusEnum.Selected, result.Status);
    }

    [TestCase(0UL)]
    [TestCase(ulong.MaxValue)]
    public void InvalidReceiptSequence_RejectsBeforeCreatingRequest(ulong next)
    {
        Entity sequence = _entityManager.CreateEntity(typeof(ResearchSelectionRequestSequence));
        _entityManager.SetComponentData(sequence, new ResearchSelectionRequestSequence { NextValue = next });
        Assert.Throws<InvalidOperationException>(() => Submit(14000001));
        using var requests = _entityManager.CreateEntityQuery(typeof(ResearchSelectionRequest));
        Assert.AreEqual(0, requests.CalculateEntityCount());
        Assert.AreEqual(next, _entityManager.GetComponentData<ResearchSelectionRequestSequence>(sequence).NextValue);
    }

    private Entity Submit(int researchId)
    {
        return ResearchSelectionRequestUtility.Submit(_entityManager, researchId);
    }

    private void RunCommand()
    {
        Simulation.UpdateAndComplete(_selection);
        Simulation.Playback(_endCommand);
    }

    private int ActiveResearch()
    {
        return _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId;
    }

    private void SetActive(int researchId)
    {
        _entityManager.SetComponentData(_registry, new ResearchState { ActiveResearchId = researchId });
    }

    private Entity CreateCycle(int researchId, float elapsed, bool disabled = false)
    {
        Entity building = _entityManager.CreateEntity(typeof(ResearchCycleState), typeof(BuildingIdentity));
        TestEntityFactory.SetBuildingIdentity(_entityManager, building, TestBuildingIds.ResearchBuilding);
        _entityManager.SetComponentData(building, new ResearchCycleState { ResearchId = researchId, ElapsedTime = elapsed });
        if (disabled)
        {
            _entityManager.AddComponent<Disabled>(building);
        }
        return building;
    }

    private void AssertCycle(Entity building, int researchId, float elapsed)
    {
        var cycle = _entityManager.GetComponentData<ResearchCycleState>(building);
        Assert.AreEqual(researchId, cycle.ResearchId);
        Assert.AreEqual(elapsed, cycle.ElapsedTime);
    }

    private ResearchProgressElement GetProgress(int researchId)
    {
        foreach (var entry in _entityManager.GetBuffer<ResearchProgressElement>(_registry, true))
        {
            if (entry.ResearchId == researchId)
            {
                return entry;
            }
        }
        throw new AssertionException("Missing progress ID: " + researchId);
    }

    private void SetProgress(int researchId, float value, bool completed)
    {
        var progress = _entityManager.GetBuffer<ResearchProgressElement>(_registry);
        for (int i = 0; i < progress.Length; i++)
        {
            var entry = progress[i];
            if (entry.ResearchId != researchId)
            {
                continue;
            }
            entry.Progress = value;
            entry.IsCompleted = completed;
            progress[i] = entry;
            return;
        }
        throw new AssertionException("Missing progress ID: " + researchId);
    }

    private void AssertResult(Entity request, int requestedId, ResearchSelectionStatusEnum expected)
    {
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(_entityManager, request, out var result));
        Assert.AreEqual(expected, result.Status);
        Assert.AreEqual(requestedId, result.RequestedResearchId);
    }
}
