using PlanetMiner.Tests;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public sealed partial class GameWorldSaveTests
{
    [UnityTest]
    public IEnumerator WorldEntityBrowserShowsNewGameAndRefreshesToRestoredSlot()
    {
        string directory = DroneSaveDirectory();
        var slot = new GameSaveSlot(directory);
        World previous = World.DefaultGameObjectInjectionWorld;
        var previousSelection = Selection.activeObject;
        PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
        var window = ScriptableObject.CreateInstance<WorldEntityBrowserWindow>();
        var refresh = typeof(WorldEntityBrowserWindow).GetMethod("OnInspectorUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
        World loaded = null;
        try
        {
            using var setup = Prepare();
            yield return WaitUntilReady(setup);
            World source = BeginDroneScenario(setup);
            World.DefaultGameObjectInjectionWorld = source;
            var manager = source.EntityManager;
            var itemCell = new int2(4, 4);
            var updatedCell = new int2(4, 5);
            var beltCell = new int2(8, 8);
            Entity iron = CreateLooseItem(source, itemCell, ItemTypeEnum.Iron);
            SpawnBuilding(manager, TestBuildingIds.Belt, beltCell, DirectionEnum.Up);
            Tick(source);

            int2 resourceCell;
            string resourceName;
            Entity resource;
            using (var query = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition)))
            using (var resources = query.ToEntityArray(Allocator.Temp))
            {
                Assert.Greater(resources.Length, 0);
                resource = resources[resources.Length - 1];
                resourceCell = manager.GetComponentData<GridPosition>(resource).Value;
                resourceName = $"Resource / {manager.GetComponentData<ResourceNode>(resource).ResourceType}";
            }

            window.position = new Rect(60f, 60f, 480f, 620f);
            window.Show();
            yield return null;
            Assert.AreEqual(source.Name, window.rootVisualElement.Q<Label>("world").text);
            yield return AssertBrowserRow(window, "Resource", resource, resourceName, resourceCell, source);
            yield return AssertBrowserRow(window, "Item", iron, "Item / Iron", itemCell, source);
            yield return AssertBrowserRow(window, "Building", At<BeltComponent>(manager, beltCell), "Belt", beltCell, source);
            yield return AssertBrowserConfig(window, source);

            var items = window.rootVisualElement.Q<Foldout>("Item");
            items.value = false;
            Assert.AreEqual(DisplayStyle.None, items.contentContainer.style.display.value);
            items.value = true;
            Assert.AreNotEqual(DisplayStyle.None, items.contentContainer.style.display.value);

            var save = slot.WriteAsync(GameWorldCapture.Capture(manager));
            while (!save.IsCompleted)
            {
                yield return null;
            }
            Assert.AreEqual(GameSaveStatusEnum.Success, save.GetAwaiter().GetResult());

            manager.SetComponentData(iron, new GridPosition(updatedCell));
            refresh.Invoke(window, null);
            yield return AssertBrowserRow(window, "Item", iron, "Item / Iron", updatedCell);

            var read = slot.ReadWorldAsync();
            while (!read.IsCompleted)
            {
                yield return null;
            }
            var file = read.GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, file.Status);
            using var load = (GameLoadWorldPreparation)Prepare();
            yield return WaitUntilReady(load);
            loaded = load.RestoreAndActivate(file.Snapshot, source);
            setup.Dispose();
            refresh.Invoke(window, null);
            Assert.AreSame(loaded, World.DefaultGameObjectInjectionWorld);
            Assert.AreEqual(loaded.Name, window.rootVisualElement.Q<Label>("world").text);
            var restored = loaded.EntityManager;
            yield return AssertBrowserRow(window, "Resource", At<ResourceNode>(restored, resourceCell), resourceName, resourceCell, loaded);
            yield return AssertBrowserRow(window, "Item", At<ItemIdentity>(restored, itemCell), "Item / Iron", itemCell, loaded);
            yield return AssertBrowserRow(window, "Building", At<BeltComponent>(restored, beltCell), "Belt", beltCell, loaded);
            yield return AssertBrowserConfig(window, loaded);
        }
        finally
        {
            window.Close();
            Selection.activeObject = previousSelection;
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            loaded?.Dispose();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static IEnumerator AssertBrowserConfig(WorldEntityBrowserWindow window, World world)
    {
        var manager = world.EntityManager;
        var expected = new (System.Type Component, string Name)[]
        {
            (typeof(ItemRegistry), "Config / Items"),
            (typeof(RecipeRegistry), "Config / Recipes"),
            (typeof(BuildingConfig), "Config / Buildings"),
            (typeof(ResourceGenerationSettings), "Config / World Generation"),
            (typeof(ResearchRegistry), "Config / Research"),
            (typeof(StartingItemConfig), "Config / Starting Items"),
            (typeof(DroneCapacityState), "Config / Drone Capacity"),
            (typeof(DroneBatteryConfig), "Config / Drone Battery"),
            (typeof(DroneMovementConfig), "Config / Drone Movement"),
            (typeof(DroneChargingConfig), "Config / Drone Charging")
        };
        var list = window.rootVisualElement.Q<Foldout>("ConfigData").Q<ListView>("entities");
        Assert.AreEqual(expected.Length, list.itemsSource.Count);
        foreach (var setting in expected)
        {
            using var query = manager.CreateEntityQuery(setting.Component, typeof(ConfigDataDebugTag));
            Entity entity = query.GetSingletonEntity();
            Assert.IsTrue(list.itemsSource.Contains(entity), setting.Name);
            Assert.AreEqual(setting.Name, manager.GetName(entity));
            Assert.IsFalse(manager.HasComponent<Parent>(entity), setting.Name);
        }

        Entity recipes;
        using (var query = manager.CreateEntityQuery(typeof(RecipeRegistry)))
        {
            recipes = query.GetSingletonEntity();
        }
        yield return AssertBrowserRow(window, "ConfigData", recipes, "Config / Recipes", null, world);

        // Unity Inspector가 Runtime 선택에 사용하는 실제 Editor를 초기화한다.
        var selected = Selection.activeObject;
        var inspectorType = selected.GetType().Assembly.GetType("Unity.Entities.Editor.EntityEditor", throwOnError: true);
        var inspector = UnityEditor.Editor.CreateEditor(selected, inspectorType);
        try
        {
            var immediate = inspectorType.GetProperty("ImmediateInitialize", BindingFlags.Instance | BindingFlags.NonPublic);
            immediate.SetValue(inspector, true);
            var root = inspector.CreateInspectorGUI();
            Assert.AreEqual("Entity Inspector", root.name);
            Assert.GreaterOrEqual(root.childCount, 2);
        }
        finally
        {
            Object.DestroyImmediate(inspector);
        }
    }

    private static IEnumerator AssertBrowserRow(WorldEntityBrowserWindow window, string group, Entity entity, string expectedName,
        int2? cell, World inspectInWorld = null)
    {
        var foldout = window.rootVisualElement.Q<Foldout>(group);
        ListView list = foldout.Q<ListView>("entities");
        int index = list.itemsSource.IndexOf(entity);
        Assert.GreaterOrEqual(index, 0, $"Expected {expectedName} in {group}");
        window.rootVisualElement.Q<ScrollView>().ScrollTo(foldout);
        list.ScrollToItem(index);
        yield return null;
        double deadline = Time.realtimeSinceStartupAsDouble + 10;
        VisualElement row = list.GetRootElementForIndex(index);
        while (row == null || !(row.layout.height > 0f))
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, $"The {group} row {index} was not laid out.");
            yield return null;
            row = list.GetRootElementForIndex(index);
        }
        Assert.AreEqual(expectedName, row.Q<Label>("entity-name").text);
        string coordinates = cell.HasValue ? $"({cell.Value.x}, {cell.Value.y})" : string.Empty;
        Assert.AreEqual(coordinates, row.Q<Label>("grid-cell").text);
        if (inspectInWorld != null)
        {
            ClickBrowserRow(row);
            Assert.AreEqual(index, list.selectedIndex);
            var selected = Selection.activeObject;
            Assert.IsNotNull(selected);
            var proxyType = selected.GetType();
            Assert.AreEqual("Unity.Entities.Editor.EntitySelectionProxy", proxyType.FullName);
            Assert.AreSame(inspectInWorld, proxyType.GetProperty("World").GetValue(selected));
            Assert.AreEqual(entity, proxyType.GetProperty("Entity").GetValue(selected));
        }
    }

    private static void ClickBrowserRow(VisualElement row)
    {
        var mouse = new Event { type = EventType.MouseDown, mousePosition = row.worldBound.center, button = 0, clickCount = 1 };
        using var down = PointerDownEvent.GetPooled(mouse);
        down.target = row;
        row.SendEvent(down);

        mouse.type = EventType.MouseUp;
        using var up = PointerUpEvent.GetPooled(mouse);
        up.target = row;
        row.SendEvent(up);
    }
}
