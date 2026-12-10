using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 세 제품 ECB 종료 경계가 런타임 프리팹의 연결 그룹을 장면 수명에서 분리하는지 검증한다.
/// 장면 삭제는 Unity 언로드와 같은 SceneTag 쿼리로 재현하며 실제 SubScene 재임포트는 Play 검증에서 확인한다.
/// </summary>
public class RuntimePrefabLifetimeTests : EcsWorldTestFixture
{
    public enum CommitBoundary
    {
        Command,
        Building,
        Simulation
    }

    [TestCase(CommitBoundary.Command, false)]
    [TestCase(CommitBoundary.Command, true)]
    [TestCase(CommitBoundary.Building, false)]
    [TestCase(CommitBoundary.Building, true)]
    [TestCase(CommitBoundary.Simulation, false)]
    [TestCase(CommitBoundary.Simulation, true)]
    public void Commit_DetachesLinkedGroup_AndPreservesItWhenItsSourceSceneUnloads(CommitBoundary boundaryKind, bool disabled)
    {
        Entity section = _entityManager.CreateEntity();
        Entity prefab = CreateScenePrefab(section, out Entity prefabChild);
        Entity authored = _entityManager.CreateEntity();
        _entityManager.AddSharedComponent(authored, new SceneTag { SceneEntity = section });
        var boundary = CreateBoundary(boundaryKind);
        var ecb = boundary.CreateCommandBuffer();
        Entity instance = RuntimePrefabLifecycleUtility.Instantiate(ref ecb, prefab);
        if (disabled)
        {
            ecb.AddComponent<Disabled>(instance);
        }

        using var pending = _entityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<PendingPrefabSceneDetach>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        Assert.AreEqual(0, pending.CalculateEntityCount());
        boundary.Update();

        Assert.AreEqual(0, pending.CalculateEntityCount());
        Assert.IsTrue(_entityManager.HasComponent<SceneTag>(prefab));
        Assert.IsTrue(_entityManager.HasComponent<SceneSection>(prefabChild));
        Assert.IsTrue(_entityManager.HasComponent<SceneTag>(authored));
        using var members = _entityManager.GetBuffer<LinkedEntityGroup>(instance).ToNativeArray(Allocator.Temp);
        Assert.AreEqual(2, members.Length);
        foreach (var member in members)
        {
            Assert.IsFalse(_entityManager.HasComponent<SceneTag>(member.Value));
            Assert.IsFalse(_entityManager.HasComponent<SceneSection>(member.Value));
            Assert.IsFalse(_entityManager.HasComponent<PendingPrefabSceneDetach>(member.Value));
        }

        using var sceneContents = _entityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<SceneTag>() },
            Options = EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IncludePrefab
        });
        sceneContents.SetSharedComponentFilter(new SceneTag { SceneEntity = section });
        _entityManager.DestroyEntity(sceneContents);

        Assert.IsFalse(_entityManager.Exists(prefab));
        Assert.IsFalse(_entityManager.Exists(prefabChild));
        Assert.IsFalse(_entityManager.Exists(authored));
        foreach (var member in members)
        {
            Assert.IsTrue(_entityManager.Exists(member.Value));
            Assert.IsTrue(_entityManager.HasComponent<LocalTransform>(member.Value));
        }
        Assert.AreEqual(disabled, _entityManager.HasComponent<Disabled>(instance));
    }

    [TestCase(CommitBoundary.Command)]
    [TestCase(CommitBoundary.Building)]
    [TestCase(CommitBoundary.Simulation)]
    public void Commit_HandlesPrefabWithoutSceneMetadataOrLinkedGroup(CommitBoundary boundaryKind)
    {
        Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform));
        _entityManager.SetComponentData(prefab, LocalTransform.FromPosition(new float3(2, 3, 0)));
        var boundary = CreateBoundary(boundaryKind);
        var ecb = boundary.CreateCommandBuffer();
        Entity instance = RuntimePrefabLifecycleUtility.Instantiate(ref ecb, prefab);
        boundary.Update();

        Assert.IsTrue(_entityManager.Exists(instance));
        Assert.IsFalse(_entityManager.HasComponent<PendingPrefabSceneDetach>(instance));
        Assert.AreEqual(new float3(2, 3, 0), _entityManager.GetComponentData<LocalTransform>(instance).Position);
    }

    [Test]
    public void Commit_IgnoresRootDeletedByTheSameBuffer()
    {
        Entity prefab = CreateScenePrefab(_entityManager.CreateEntity(), out _);
        var boundary = CreateBoundary(CommitBoundary.Building);
        var ecb = boundary.CreateCommandBuffer();
        Entity instance = RuntimePrefabLifecycleUtility.Instantiate(ref ecb, prefab);
        ecb.DestroyEntity(instance);

        Assert.DoesNotThrow(() => boundary.Update());
        Assert.IsFalse(_entityManager.Exists(instance));
        Assert.IsTrue(_entityManager.Exists(prefab));
    }

    [Test]
    public void Commit_IgnoresDeletedChildReferences()
    {
        Entity prefab = CreateScenePrefab(_entityManager.CreateEntity(), out _);
        Entity instance;
        var recorded = new EntityCommandBuffer(Allocator.Temp);
        try
        {
            instance = RuntimePrefabLifecycleUtility.Instantiate(ref recorded, prefab);
            recorded.Playback(_entityManager);
        }
        finally
        {
            recorded.Dispose();
        }
        Entity child = _entityManager.GetBuffer<LinkedEntityGroup>(instance)[1].Value;
        var boundary = CreateBoundary(CommitBoundary.Building);
        var ecb = boundary.CreateCommandBuffer();
        ecb.DestroyEntity(child);

        Assert.DoesNotThrow(() => boundary.Update());
        Assert.IsTrue(_entityManager.Exists(instance));
        Assert.IsFalse(_entityManager.Exists(child));
        Assert.IsFalse(_entityManager.HasComponent<SceneTag>(instance));
        Assert.IsFalse(_entityManager.HasComponent<PendingPrefabSceneDetach>(instance));
    }

    [Test]
    public void Commit_DetachesEveryMember_WhenLinkedGroupExceedsInitialScratchCapacity()
    {
        Entity prefab = CreateScenePrefab(_entityManager.CreateEntity(), out Entity prefabChild);
        for (int i = 1; i < 128; i++)
        {
            Entity extraChild = _entityManager.Instantiate(prefabChild);
            _entityManager.AddComponent<Prefab>(extraChild);
            _entityManager.GetBuffer<LinkedEntityGroup>(prefab).Add(new LinkedEntityGroup { Value = extraChild });
        }
        var boundary = CreateBoundary(CommitBoundary.Building);
        var ecb = boundary.CreateCommandBuffer();
        Entity instance = RuntimePrefabLifecycleUtility.Instantiate(ref ecb, prefab);
        boundary.Update();

        var members = _entityManager.GetBuffer<LinkedEntityGroup>(instance);
        Assert.AreEqual(129, members.Length);
        foreach (var member in members)
        {
            Assert.IsTrue(_entityManager.Exists(member.Value));
            Assert.IsFalse(_entityManager.HasComponent<SceneTag>(member.Value));
            Assert.IsFalse(_entityManager.HasComponent<SceneSection>(member.Value));
            Assert.IsFalse(_entityManager.HasComponent<PendingPrefabSceneDetach>(member.Value));
        }
        Assert.IsTrue(_entityManager.HasComponent<SceneTag>(prefabChild));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Command_InitializesResourceRootAndDetachesLinkedMembers(bool hasResourceComponents, bool fluidSource)
    {
        Entity prefab = CreateScenePrefab(_entityManager.CreateEntity(), out Entity prefabChild);
        if (hasResourceComponents)
        {
            _entityManager.AddComponentData(prefab, new GridPosition(new int2(1, 2)));
            _entityManager.AddComponentData(prefab, new ResourceNode(ItemTypeEnum.Copper_Ore, 9));
        }

        var boundary = CreateBoundary(CommitBoundary.Command);
        var ecb = boundary.CreateCommandBuffer();
        var cell = new int2(-7, 18);
        ResourceNode expected = fluidSource ? new ResourceNode(16000001) : new ResourceNode(ItemTypeEnum.Iron_Ore, 41);
        ResourceGenerationUtility.SpawnResourceNode(ref ecb, prefab, cell, expected);
        boundary.Update();

        using var resources = _entityManager.CreateEntityQuery(typeof(GridPosition), typeof(ResourceNode));
        Entity resource = resources.GetSingletonEntity();
        var node = _entityManager.GetComponentData<ResourceNode>(resource);
        Assert.AreEqual(expected.ResourceType, node.ResourceType);
        Assert.AreEqual(expected.Amount, node.Amount);
        Assert.AreEqual(expected.FluidId, node.FluidId);
        Assert.AreEqual(cell, _entityManager.GetComponentData<GridPosition>(resource).Value);
        Assert.AreEqual(new float3(cell.x, cell.y, 0f), _entityManager.GetComponentData<LocalTransform>(resource).Position);

        var members = _entityManager.GetBuffer<LinkedEntityGroup>(resource);
        Assert.AreEqual(2, members.Length);
        Assert.AreNotEqual(prefabChild, members[1].Value);
        Assert.IsFalse(_entityManager.HasComponent<ResourceNode>(members[1].Value));
        foreach (var member in members)
        {
            Assert.IsFalse(_entityManager.HasComponent<SceneTag>(member.Value));
            Assert.IsFalse(_entityManager.HasComponent<SceneSection>(member.Value));
            Assert.IsFalse(_entityManager.HasComponent<PendingPrefabSceneDetach>(member.Value));
        }
        Assert.IsTrue(_entityManager.HasComponent<SceneTag>(prefab));
        Assert.IsTrue(_entityManager.HasComponent<SceneTag>(prefabChild));
    }

    private Entity CreateScenePrefab(Entity section, out Entity child)
    {
        Entity root = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform));
        child = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform));
        foreach (Entity entity in new[] { root, child })
        {
            _entityManager.SetComponentData(entity, LocalTransform.Identity);
            _entityManager.AddSharedComponent(entity, new SceneTag { SceneEntity = section });
            _entityManager.AddSharedComponent(entity, new SceneSection { SceneGUID = new Hash128(1, 2, 3, 4), Section = 0 });
        }
        var group = _entityManager.AddBuffer<LinkedEntityGroup>(root);
        group.Add(new LinkedEntityGroup { Value = root });
        group.Add(new LinkedEntityGroup { Value = child });
        return root;
    }

    private EntityCommandBufferSystem CreateBoundary(CommitBoundary boundaryKind)
    {
        switch (boundaryKind)
        {
            case CommitBoundary.Command:
                return _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
            case CommitBoundary.Building:
                return _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
            default:
                return _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        }
    }
}
