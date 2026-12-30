using System.Collections;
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

public class S11PaidCopy
{
    [UnityTest]
    public IEnumerator CopyMissDoesNotReplayOldClearOntoAPaidCycle()
    {
        const int recipe = 13000001;
        using var world = CreateWorld("Clipboard after a failed copy");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var targetCell = em.GetComponentData<GridPosition>(main).Value + new int2(4, 0);
        var blankCell = targetCell + new int2(0, 4);
        var missCell = targetCell + new int2(4, 3);
        SpawnBuilding(em, TestBuildingIds.PowerPole, targetCell + new int2(0, -1), DirectionEnum.Up);
        SpawnBuilding(em, TestBuildingIds.Crafter, targetCell, DirectionEnum.Up);
        SpawnBuilding(em, TestBuildingIds.Crafter, blankCell, DirectionEnum.Up);
        Tick(world);
        var target = At<CrafterState>(em, targetCell);
        var blank = At<CrafterState>(em, blankCell);
        Assert.AreEqual(0, em.GetComponentData<CrafterState>(blank).SelectedRecipeId);
        Assert.AreEqual(Entity.Null, BuildingToolWorld.TargetAt(em, missCell));
        BuildingSettingsUtility.Submit(em, target, new PlannedBuildingSettings { HasRecipe = true, RecipeId = recipe });
        Tick(world);
        InventoryTestUtility.Add(em, target, ItemIndex.Iron_Ore, 0);
        Tick(world, .15f);
        var active = em.GetComponentData<CrafterState>(target);
        Assert.IsTrue(active.IsCraftingActive);
        Assert.AreEqual(0, InventoryTestUtility.Count(em, target));
        var fixture = new WorldInputPipelineTests();
        fixture.SetUp();
        try
        {
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            T Get<T>(string name) => (T)typeof(WorldInputPipelineTests).GetField(name, hidden).GetValue(fixture);
            void Call(string name, params object[] args) =>
                typeof(WorldInputPipelineTests).GetMethod(name, hidden).Invoke(fixture, args);
            World.DefaultGameObjectInjectionWorld = world;
            var camera = Get<Camera>("_camera");
            camera.transform.position = new Vector3(targetCell.x + 2f, targetCell.y + 2.5f, -10f);
            var tools = camera.gameObject.AddComponent<WorldConstructionController>();
            if (typeof(WorldConstructionController).GetField("_input", hidden).GetValue(tools) == null)
                typeof(WorldConstructionController).GetMethod("OnEnable", hidden).Invoke(tools, null);
            Vector2 Point(int2 c) => camera.WorldToScreenPoint(new Vector3(c.x, c.y, 0));
            Call("StepMouse", Point(blankCell), false, 0f);
            Call("StepMouse", Point(blankCell), false, 0f);
            Assert.AreEqual(blankCell, Get<WorldInputController>("_input").CurrentFrame.GridCell);
            InputSystem.QueueStateEvent(Get<Keyboard>("_keyboard"), new KeyboardState(Key.LeftShift));
            Call("QueueRight", Point(blankCell), true);
            Call("QueueRight", Point(blankCell), false);
            Call("StepPointerEvents", 0f);
            Assert.AreEqual("설정을 복사했습니다", tools.Status);
            Call("QueueRight", Point(missCell), true);
            Call("QueueRight", Point(missCell), false);
            Call("QueueMouse", Point(targetCell), true, 0f);
            Call("QueueMouse", Point(targetCell), false, 0f);
            Call("StepPointerEvents", 0f);
            var steps = Get<WorldInputController>("_input").CurrentFrame.PointerSteps;
            Assert.AreEqual(4, steps.Length);
            Assert.AreEqual(missCell, steps[0].GridCell);
            Assert.AreEqual(targetCell, steps[2].GridCell);
            using var changes = em.CreateEntityQuery(typeof(ChangeCrafterRecipeRequest));
            int requests = changes.CalculateEntityCount();
            int sent = requests == 0 ? -1 : changes.GetSingleton<ChangeCrafterRecipeRequest>().NewRecipeId;
            Tick(world, .1f);
            var next = em.GetComponentData<CrafterState>(target);
            TestContext.WriteLine($"After a miss. request={sent}, active={next.IsCraftingActive}, recipe={next.SelectedRecipeId}, progress={active.Progress}->{next.Progress}, inventory={InventoryTestUtility.Count(em, target)}");
            Assert.IsTrue(next.IsCraftingActive);
            Assert.AreEqual(recipe, next.SelectedRecipeId);
            Assert.Greater(next.Progress, active.Progress);
            Assert.AreEqual(0, requests);
            AssertWorldIsValid(world);

            // 다음 독립 붙여넣기에서 명시 해제가 실제 주기를 지우는지 대조한다.
            Call("QueueMouse", Point(targetCell), true, 0f);
            Call("QueueMouse", Point(targetCell), false, 0f);
            Call("StepPointerEvents", 0f);
            var clear = changes.GetSingleton<ChangeCrafterRecipeRequest>();
            Assert.AreEqual(0, clear.NewRecipeId);
            Tick(world, .1f);
            var afterClear = em.GetComponentData<CrafterState>(target);
            TestContext.WriteLine($"Deliberate next update. request={clear.NewRecipeId}, active={afterClear.IsCraftingActive}, recipe={afterClear.SelectedRecipeId}, inventory={InventoryTestUtility.Count(em, target)}");
            Assert.IsFalse(afterClear.IsCraftingActive);
            Assert.AreEqual(0, afterClear.SelectedRecipeId);
            AssertWorldIsValid(world);
        }
        finally
        {
            fixture.TearDown();
        }
    }
}
