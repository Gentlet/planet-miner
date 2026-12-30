using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACCompletion
{
    private const int Recipe = 13000001;

    private static Entity Complete(World world, int2 cell, Action deliver = null)
    {
        var em = world.EntityManager;
        BuildingPlacementRequestUtility.Submit(em, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { new PlacementRequestCandidateElement(TestBuildingIds.Crafter, new int2(2), cell, DirectionEnum.Up)
            {
                Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = Recipe }
            } });
        Tick(world);
        var site = At<ConstructionSite>(em, cell);
        var materials = em.GetBuffer<ConstructionMaterialRequirementElement>(site);
        for (int i = 0; i < materials.Length; ++i)
        {
            var entry = materials[i];
            entry.DeliveredQuantity = entry.RequiredQuantity;
            materials[i] = entry;
        }
        Assert.IsTrue(BuildingToolWorld.TryCapture(em, site, out var fromSite));
        Assert.AreEqual(Recipe, fromSite.Settings.RecipeId);
        deliver?.Invoke();
        Tick(world, .15f);
        var entity = At<CrafterState>(em, cell);
        Assert.AreEqual(0, em.GetComponentData<CrafterState>(entity).SelectedRecipeId);
        Assert.AreEqual(Recipe, GameWorldCapture.Capture(em).CompletionRecipes.Single().RecipeId);
        return entity;
    }

    [UnityTest]
    public IEnumerator PasteAfterCommand() => Copy(false, false);

    [UnityTest]
    public IEnumerator PasteBeforeCommand() => Copy(true, false);

    [UnityTest]
    public IEnumerator PaidCycleAfterCommand() => Copy(false, true);

    [UnityTest]
    public IEnumerator PaidCycleBeforeCommand() => Copy(true, true);

    private static IEnumerator Copy(bool before, bool paid)
    {
        using var world = CreateWorld("Recipe clipboard");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var targetCell = em.GetComponentData<GridPosition>(main).Value + new int2(4, 0);
        var cell = paid ? targetCell + new int2(0, 4) : new int2(50, 50);
        Entity target = Entity.Null;
        if (paid)
        {
            SpawnBuilding(em, TestBuildingIds.PowerPole, targetCell + new int2(0, -1), DirectionEnum.Up);
            SpawnBuilding(em, TestBuildingIds.Crafter, targetCell, DirectionEnum.Up);
            Tick(world);
            target = At<CrafterState>(em, targetCell);
            BuildingSettingsUtility.Submit(em, target, new PlannedBuildingSettings { HasRecipe = true, RecipeId = Recipe });
            Tick(world);
            Assert.AreEqual(Recipe, em.GetComponentData<CrafterState>(target).SelectedRecipeId);
        }
        var pending = Complete(world, cell, () =>
        {
            if (paid) InventoryTestUtility.Add(em, target, ItemIndex.Iron_Ore, 0);
        });
        if (!paid) target = pending;
        if (!before) Tick(world);
        var initial = em.GetComponentData<CrafterState>(target);
        TestContext.WriteLine($"Before input selected={initial.SelectedRecipeId}, active={initial.IsCraftingActive}, progress={initial.Progress}");
        if (paid)
        {
            Assert.IsTrue(initial.IsCraftingActive, $"Not started, {initial.Status}");
            Assert.Greater(initial.Progress, 0);
            Assert.AreEqual(0, InventoryTestUtility.Count(em, target));
        }
        Assert.IsTrue(BuildingToolWorld.TryCapture(em, pending, out var direct));
        var blueprint = BuildingToolWorld.Copy(em, cell, cell);
        int captured = direct.Settings.RecipeId;
        int blueprintId = blueprint.Single().Candidate.Settings.RecipeId;
        var inputs = new WorldInputPipelineTests();
        inputs.SetUp();
        try
        {
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            T Get<T>(string name) => (T)typeof(WorldInputPipelineTests).GetField(name, hidden).GetValue(inputs);
            void Send(string name, params object[] args) =>
                typeof(WorldInputPipelineTests).GetMethod(name, hidden).Invoke(inputs, args);
            World.DefaultGameObjectInjectionWorld = world;
            var camera = Get<Camera>("_camera");
            camera.transform.position = new Vector3(cell.x + .5f, cell.y + (paid ? -1.5f : .5f), -10f);
            var tools = camera.gameObject.AddComponent<WorldConstructionController>();
            if (typeof(WorldConstructionController).GetField("_input", hidden).GetValue(tools) == null)
                typeof(WorldConstructionController).GetMethod("OnEnable", hidden).Invoke(tools, null);
            Vector2 Point(int2 coord) => camera.WorldToScreenPoint(new Vector3(coord.x, coord.y, 0));
            // World 전환 시 입력기는 한 갱신 동안 취소만 공개하고, 다음 갱신에서 해제를 확인한다.
            Send("StepMouse", Point(cell), false, 0f);
            Send("StepMouse", Point(cell), false, 0f);
            Assert.AreEqual(cell, Get<WorldInputController>("_input").CurrentFrame.GridCell);
            InputSystem.QueueStateEvent(Get<Keyboard>("_keyboard"), new KeyboardState(Key.LeftShift));
            Send("QueueRight", Point(cell), true);
            Send("QueueRight", Point(cell), false);
            Send("QueueMouse", Point(paid ? targetCell : cell), true, 0f);
            Send("QueueMouse", Point(paid ? targetCell : cell), false, 0f);
            Send("StepPointerEvents", 0f);
            using var query = em.CreateEntityQuery(typeof(ChangeCrafterRecipeRequest));
            using var requests = query.ToComponentDataArray<ChangeCrafterRecipeRequest>(Allocator.Temp);
            string pendingCommands = string.Join(", ", requests.Select(r => $"{r.Source}={r.NewRecipeId}"));
            TestContext.WriteLine($"Single InputSystem.Update. tool={tools.Status}, direct={captured}, blueprint={blueprintId}, requests={pendingCommands}");
            Assert.AreEqual(1, requests.Count(r => r.Source == CrafterRecipeRequestSourceEnum.BuildingSettings
                && r.TargetCrafter == target), pendingCommands);
        }
        finally
        {
            inputs.TearDown();
        }
        Tick(world);
        AssertWorldIsValid(world);
        var after = em.GetComponentData<CrafterState>(target);
        int stock = InventoryTestUtility.Count(em, target);
        string state = $"Copied={captured}, blueprint={blueprintId}, target after command={after.SelectedRecipeId}, active={after.IsCraftingActive}, progress={after.Progress}, stock={stock}";
        TestContext.WriteLine(state);
        Assert.AreEqual(Recipe, after.SelectedRecipeId, state);
        if (paid) Assert.IsTrue(after.IsCraftingActive, state);
    }

    [UnityTest]
    public IEnumerator OriginalCompletion() => Fluid(false);

    [UnityTest]
    public IEnumerator UnownedFluidAtCompletion() => Fluid(true);

    private static IEnumerator Fluid(bool inject)
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), inject ? "invalid" : "valid");
        string mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        using var world = CreateWorld("Recipe fluid");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var cell = new int2(50, 50);
        Complete(world, cell);
        var data = GameWorldCapture.Capture(world.EntityManager);
        var id = data.CompletionRecipes.Single().BuildingId;
        var rows = data.Fluids.Buildings.Single(b => b.Id == id).Inventory;
        Assert.IsEmpty(rows);
        if (inject)
        {
            rows.Add(new FluidInventoryElement { FluidId = 16000001, Mode = FluidInventoryMode.Input, Amount = 1 });
        }
        var slot = new GameSaveSlot(root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(data).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        Assert.AreEqual(18, saved.SchemaVersion);
        var verification = VerifyRestoredWorld(world, saved.Snapshot, mods, restored =>
        {
            var em = restored.EntityManager;
            var entity = At<CrafterState>(em, cell);
            double Amount()
            {
                double total = 0;
                foreach (var row in em.GetBuffer<FluidInventoryElement>(entity, true)) total += row.Amount;
                return total;
            }
            double before = Amount();
            Tick(restored);
            double after = Amount();
            AssertWorldIsValid(restored);
            Assert.AreEqual(Recipe, em.GetComponentData<CrafterState>(entity).SelectedRecipeId);
            string message = $"PMSV 18. Restored={before}, first command={after}";
            TestContext.WriteLine(message);
            Assert.AreEqual(inject ? 1d : 0d, before, message);
            Assert.AreEqual(before, after, message);
        });
        // 실패할 때도 원본 World를 소유한 열거자 안에서 예외를 받는다.
        using (verification as IDisposable)
            while (verification.MoveNext()) yield return verification.Current;
    }
}
