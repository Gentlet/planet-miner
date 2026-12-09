using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public sealed class ResourceDebugNameTests
{
    [Test]
    public void BulkResourcesShareOneDebugName()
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
                ResourceGenerationUtility.SpawnResourceNode(ref ecb, prefab, new int2(index, 200), new ResourceNode(ItemTypeEnum.Coal, 10));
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
