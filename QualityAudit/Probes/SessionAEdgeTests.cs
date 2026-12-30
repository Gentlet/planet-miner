using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionAEdgeTests : EcsWorldTestFixture
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private static object Call(object instance, string name, params object[] args)
    {
        return instance.GetType().GetMethod(name, Hidden).Invoke(instance, args);
    }

    private static T Field<T>(object instance, string name)
    {
        return (T)instance.GetType().GetField(name, Hidden).GetValue(instance);
    }

    [TestCase("held")]
    [TestCase("release")]
    [TestCase("rebind")]
    [TestCase("plain")]
    public void SecondaryPressKeepsItsOriginalPurpose(string gesture)
    {
        var fixture = new WorldInputPipelineTests();
        fixture.SetUp();
        try
        {
            var tools = (WorldConstructionController)Call(fixture, "CreateBuildingTools");
            var mouse = Field<Mouse>(fixture, "_mouse");
            var keyboard = Field<Keyboard>(fixture, "_keyboard");
            var input = Field<WorldInputController>(fixture, "_input");
            var camera = Field<Camera>(fixture, "_camera");
            var manager = Field<World>(fixture, "_world").EntityManager;
            var point = camera.pixelRect.center;
            if (gesture == "rebind")
            {
                var settings = input.GetSettings();
                var move = (WorldInputBindingOverride)Call(fixture, "Override",
                    "Player/Move", "<Keyboard>/d", "<Mouse>/rightButton");
                settings.BindingOverrides = new[] { move };
                Assert.IsTrue(input.TryApplySettings(settings, out string error), error);
            }
            void UpdateInput(float seconds = 0)
            {
                InputSystem.Update();
                Call(input, "ProcessFrame", seconds);
            }
            var up = new MouseState { position = point };
            InputSystem.QueueStateEvent(mouse, up);
            if (gesture == "held" || gesture == "release")
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.LeftShift));
            }
            UpdateInput();
            var cell = input.CurrentFrame.GridCell;
            var storage = manager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition),
                typeof(Direction), typeof(StorageFilter), typeof(EditableStorageFilter));
            TestEntityFactory.SetBuildingIdentity(manager, storage, TestBuildingIds.Storage);
            manager.SetComponentData(storage, new BuildingFootprint(1, 1));
            manager.SetComponentData(storage, new GridPosition(cell));
            manager.SetComponentData(storage, new Direction(DirectionEnum.Up));
            manager.SetComponentData(storage, new StorageFilter(StorageFilterMode.AllowAll));
            var before = camera.transform.position;
            InputSystem.QueueStateEvent(mouse, up.WithButton(MouseButton.Right));
            if (gesture == "release")
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            }
            UpdateInput();
            bool modifier = input.CurrentFrame.Construction.SettingsModifier;
            if (gesture == "rebind")
            {
                UpdateInput(0.25f);
                Assert.Greater(camera.transform.position.x, before.x);
            }
            InputSystem.QueueStateEvent(mouse, new MouseState { position = point });
            UpdateInput();
            using var requests = manager.CreateEntityQuery(typeof(DroneTaskRequest));
            if (requests.CalculateEntityCount() == 1)
            {
                var request = requests.GetSingleton<DroneTaskRequest>();
                Assert.AreEqual(storage, request.Target);
                Assert.AreEqual(DroneLogisticsTaskKindEnum.BuildingDemolition, request.Kind);
            }
            Assert.AreEqual(gesture == "plain" ? 1 : 0, requests.CalculateEntityCount(),
                $"Gesture {gesture}, modifier {modifier}, moved {camera.transform.position.x - before.x}, status {tools.Status}");
            if (gesture == "held")
            {
                Assert.AreEqual("설정을 복사했습니다", tools.Status);
            }
        }
        finally
        {
            fixture.TearDown();
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PaidBatchSurvivesUnchangedSettings(bool paste)
    {
        CreateGameplayPrefabDatabases();
        PrepareProductFluidDefinitions();
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        Entities.AllowAllConfiguredRecipes();
        var crafter = Entities.CreateCrafter(int2.zero, 13000001);
        Entities.PrepareIsolatedPowerSupply(crafter);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        var end = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        var command = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        Simulation.Update(_world.GetOrCreateSystem<CrafterWorkPreparationSystem>());
        Simulation.Update(_world.GetOrCreateSystem<CrafterDecisionSystem>());
        Simulation.Update(_world.GetOrCreateSystem<CrafterExecutionSystem>(), 0.25f);
        end.Update();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterStateApplySystem>());
        end.Update();
        var paid = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.IsTrue(paid.IsCraftingActive);
        Assert.Greater(paid.Progress, 0);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.IsTrue(BuildingToolWorld.TryCapture(_entityManager, crafter, out var copy));
        Assert.AreEqual(13000001, copy.Settings.RecipeId);
        if (paste)
        {
            BuildingSettingsUtility.Submit(_entityManager, crafter, copy.Settings);
        }
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterRecipeCommandSystem>());
        command.Update();
        var after = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(paid.SelectedRecipeId, after.SelectedRecipeId);
        Assert.IsTrue(after.IsCraftingActive && paid.Progress == after.Progress,
            $"Paid progress {paid.Progress} -> {after.Progress}, input {InventoryTestUtility.Count(_entityManager, crafter)}, " +
            $"product slots {_entityManager.GetBuffer<ProductSlotElement>(crafter).Length}");
    }

    [UnityTest]
    public IEnumerator CaptureOnCopiedCrafterCompletion()
    {
        using var world = CreateWorld("Audit completion save");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(50, 50);
        var candidate = new PlacementRequestCandidateElement(TestBuildingIds.Crafter, new int2(2), cell, DirectionEnum.Up)
        {
            Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = 13000001 }
        };
        BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { candidate });
        Tick(world);
        var site = At<ConstructionSite>(manager, cell);
        var materials = manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        for (int i = 0; i < materials.Length; i++)
        {
            var row = materials[i];
            row.DeliveredQuantity = row.RequiredQuantity;
            materials[i] = row;
        }
        var sim = world.GetExistingSystemManaged<GameSimulationGroup>();
        Exception failure = null;
        bool captured = false;
        void Capture(EntityManager current)
        {
            try
            {
                GameWorldCapture.Capture(current);
                captured = true;
            }
            catch (InvalidOperationException error)
            {
                failure = error;
            }
        }
        sim.TickCompleted += Capture;
        try
        {
            Tick(world);
        }
        finally
        {
            sim.TickCompleted -= Capture;
        }
        var crafter = At<CrafterState>(manager, cell);
        int first = manager.GetComponentData<CrafterState>(crafter).SelectedRecipeId;
        Tick(world);
        Assert.AreEqual(13000001, manager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.IsNotNull(GameWorldCapture.Capture(manager));
        Assert.IsTrue(captured, $"Completion recipe {first}, next 13000001, immediate capture failed {failure}");
    }

    [UnityTest]
    public IEnumerator SemanticFailureInvalidatesContinue()
    {
        string root = Directory.CreateDirectory(Path.GetFullPath("TestResults/SessionA/" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using var world = CreateWorld("Invalid placement sequence");
            yield return WaitForPrefabs(world);
            StartSimulation(world);
            var snapshot = GameWorldCapture.Capture(world.EntityManager);
            snapshot.World.PlacementTick = 0;
            var slot = new GameSaveSlot(root);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
            var type = typeof(ModSelectionTests).GetNestedType("SessionMenu", BindingFlags.NonPublic);
            using var host = (IDisposable)Activator.CreateInstance(type, Hidden, null, new object[] { slot, null }, null);
            var title = World.DefaultGameObjectInjectionWorld;
            title.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource);
            Call(host, "CheckSlot");
            var button = type.GetProperty("CanContinue", Hidden);
            Assert.IsTrue((bool)button.GetValue(host));
            Call(host, "Click", "continue-game");
            yield return (IEnumerator)Call(host, "FinishTransition");
            Assert.AreSame(title, World.DefaultGameObjectInjectionWorld);
            Assert.AreEqual(saved.Identity, slot.ReadWorldAsync().GetAwaiter().GetResult().Identity);
            string status = (string)Call(host, "Get", "_startStatusText");
            Assert.IsNotEmpty(status);
            Assert.IsFalse((bool)button.GetValue(host), "Continue still enabled after " + status);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

public partial class DroneStationDemolitionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void SessionACrossNetwork(bool stocked)
    {
        var source = Station(int2.zero, 2);
        var destination = Station(new int2(20, 0), 2);
        AddStationDrone(source);
        if (stocked)
        {
            Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        }
        Entities.CreateStorage(new int2(21, 0), new int2(1), slotCount: 4,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Worker(new float3(21.5f, 0.5f, 0), 100f);
        Demolish(source);
        for (int i = 0; i < 150 && _entityManager.Exists(source); i++)
        {
            Tick(10f);
        }
        bool exists = _entityManager.Exists(source);
        int iron = exists ? InventoryTestUtility.Count(_entityManager, source, ItemIndex.Iron) : 0;
        Assert.IsFalse(exists, $"Source still present, iron {iron}, destination drone " +
            InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
    }
}
