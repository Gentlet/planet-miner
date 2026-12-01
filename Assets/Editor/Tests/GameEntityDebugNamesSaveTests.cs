using PlanetMiner.Tests;
using System.Collections;
using System.IO;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;

public sealed partial class GameWorldSaveTests
{
    [UnityTest]
    public IEnumerator EntityNamesSurviveSavingAndLoadingAfterSpawning17000ResourcesInSameEditor()
    {
        AssertBulkResourcesShareName();

        string directory = DroneSaveDirectory();
        var slot = new GameSaveSlot(directory);
        World previous = World.DefaultGameObjectInjectionWorld;
        PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
        World loaded = null;
        try
        {
            using var sourcePreparation = Prepare();
            yield return WaitUntilReady(sourcePreparation);
            World source = BeginDroneScenario(sourcePreparation);
            var manager = source.EntityManager;
            var beltCell = new int2(8, 8);
            SpawnBuilding(manager, TestBuildingIds.Belt, beltCell, DirectionEnum.Up);
            TickDroneWorld(source);
            Assert.AreEqual("Belt", manager.GetName(At<BeltComponent>(manager, beltCell)));

            int2 resourceCell;
            string resourceName;
            using (var query = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition)))
            using (var entities = query.ToEntityArray(Allocator.Temp))
            {
                Assert.IsNotEmpty(entities);
                Entity resource = entities[0];
                resourceCell = manager.GetComponentData<GridPosition>(resource).Value;
                resourceName = $"Resource / {manager.GetComponentData<ResourceNode>(resource).ResourceType}";
                Assert.AreEqual(resourceName, manager.GetName(resource));
            }

            var save = slot.WriteAsync(GameWorldCapture.Capture(manager));
            while (!save.IsCompleted)
            {
                yield return null;
            }
            Assert.AreEqual(GameSaveStatusEnum.Success, save.GetAwaiter().GetResult());

            var read = slot.ReadWorldAsync();
            while (!read.IsCompleted)
            {
                yield return null;
            }
            var file = read.GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, file.Status);
            using var loadPreparation = Prepare();
            yield return WaitUntilReady(loadPreparation);
            loaded = ((GameLoadWorldPreparation)loadPreparation).RestoreAndActivate(file.Snapshot, previous);
            Assert.AreSame(loaded, World.DefaultGameObjectInjectionWorld);
            var restored = loaded.EntityManager;
            Assert.IsFalse(SimulationFailureUtility.HasFatalError(restored));
            Assert.AreEqual("Belt", restored.GetName(At<BeltComponent>(restored, beltCell)));
            Assert.AreEqual(resourceName, restored.GetName(At<ResourceNode>(restored, resourceCell)));
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            loaded?.Dispose();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static void AssertBulkResourcesShareName()
    {
        const int resourceCount = 17000;
        using var world = new World("Bulk resource names");
        var manager = world.EntityManager;
        Entity prefab = manager.CreateEntity(typeof(Prefab), typeof(LocalTransform));
        var ecb = new EntityCommandBuffer(Allocator.TempJob);
        try
        {
            for (int index = 0; index < resourceCount; index++)
            {
                ResourceGenerationUtility.SpawnResourceNode(ref ecb, prefab, new int2(index, 200), ItemTypeEnum.Coal, 10);
            }
            ecb.Playback(manager);
        }
        finally
        {
            ecb.Dispose();
        }

        using var query = manager.CreateEntityQuery(typeof(ResourceNode));
        using var entities = query.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(resourceCount, entities.Length);
        foreach (Entity entity in entities)
        {
            Assert.AreEqual("Resource / Coal", manager.GetName(entity));
        }
    }
}
