using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

[CreateAfter(typeof(EntitiesGraphicsSystem))]
[UpdateInGroup(typeof(PresentationSystemGroup))]
[UpdateBefore(typeof(EntitiesGraphicsSystem))]
internal partial class ResourceTilePresentationSystem : SystemBase
{
    private readonly List<(Material Material, BatchMaterialID Id)> _ownedMaterials = new();
    private EntitiesGraphicsSystem _graphics;
    private NativeParallelHashMap<int, ResourceTileMaterialRange> _tileMaterials;
    private NativeList<int> _materialSelections;

    protected override void OnCreate()
    {
        RequireForUpdate(SystemAPI.QueryBuilder().WithAll<ResourceNode, GridPosition>().Build());
        RequireForUpdate<PrefabDatabaseReady>();
        RequireForUpdate<ResourcePrefabDatabase>();
        RequireForUpdate<ResourceGenerationSettings>();
        RequireForUpdate<ResourceSpatialIndex>();
        RequireForUpdate<ResourceSpatialIndexFence>();
    }

    protected override void OnUpdate()
    {
        if (!_tileMaterials.IsCreated)
        {
            _graphics = World.GetExistingSystemManaged<EntitiesGraphicsSystem>();
            if (_graphics == null || !EntitiesGraphicsSystem.EntitiesGraphicsEnabled)
            {
                return;
            }
            var prefabs = EntityManager.GetBuffer<ResourcePrefabElement>(
                SystemAPI.GetSingletonEntity<ResourcePrefabDatabase>(), true);
            var configs = SystemAPI.GetSingletonBuffer<ResourceGenerationConfigElement>(true);
            PrepareMaterials(prefabs, configs);
        }
        if (_tileMaterials.IsEmpty)
        {
            return;
        }

        ref var fence = ref SystemAPI.GetSingletonRW<ResourceSpatialIndexFence>().ValueRW;
        var job = new SelectResourceTileJob
        {
            Cells = SystemAPI.GetSingleton<ResourceSpatialIndex>().AsReadOnly(),
            Nodes = SystemAPI.GetComponentLookup<ResourceNode>(true),
            LinkedEntities = SystemAPI.GetBufferLookup<LinkedEntityGroup>(true),
            Visuals = SystemAPI.GetComponentLookup<MaterialMeshInfo>(),
            TileMaterials = _tileMaterials.AsReadOnly(),
            MaterialSelections = _materialSelections.AsReadOnly(),
            WorldSeed = SystemAPI.GetSingleton<ResourceGenerationSettings>().WorldSeed
        };
        var readers = JobHandle.CombineDependencies(Dependency, fence.State.GetReaderDependency());
        Dependency = job.ScheduleParallel(readers);
        fence.State.AddReader(Dependency);
    }

    private void PrepareMaterials(DynamicBuffer<ResourcePrefabElement> prefabs,
        DynamicBuffer<ResourceGenerationConfigElement> configs)
    {
        _tileMaterials = new NativeParallelHashMap<int, ResourceTileMaterialRange>(prefabs.Length, Allocator.Persistent);
        _materialSelections = new NativeList<int>(Allocator.Persistent);
        foreach (var config in configs)
        {
            if (config.AtlasResourcePath.IsEmpty)
            {
                continue;
            }
            foreach (var entry in prefabs)
            {
                if (entry.TileId == config.TileId)
                {
                    AddTileMaterials(entry);
                    break;
                }
            }
        }
    }

    private void AddTileMaterials(in ResourcePrefabElement entry)
    {
        Entity renderer = SelectResourceTileJob.FindRenderer(entry.Prefab,
            GetComponentLookup<MaterialMeshInfo>(true), GetBufferLookup<LinkedEntityGroup>(true));
        if (renderer == Entity.Null || !EntityManager.HasComponent<RenderMeshArray>(renderer))
        {
            return;
        }
        var selection = EntityManager.GetComponentData<MaterialMeshInfo>(renderer);
        if (selection.HasMaterialMeshIndexRange)
        {
            return;
        }
        Material original = EntityManager.GetSharedComponent<RenderMeshArray>(renderer).GetMaterial(selection);
        if (original == null)
        {
            return;
        }

        var texture = original.GetTexture("_BaseMap");
        bool usesConnectedAtlas = texture != null && texture.width == ResourceTileAtlasLayout.ConnectedAtlasSize &&
            texture.height == ResourceTileAtlasLayout.ConnectedAtlasSize;
        _tileMaterials.Add(entry.TileId, new ResourceTileMaterialRange(_materialSelections.Length, usesConnectedAtlas));
        // 테이블이 저장한 첫 슬롯 머티리얼을 원본으로 두고 World 안에서만 다른 UV를 등록한다.
        _materialSelections.Add(selection.Material);
        int tileCount = usesConnectedAtlas ? ResourceTileSelector.ConnectedTileCount :
            ResourceTileAtlasLayout.TilesPerSide * ResourceTileAtlasLayout.TilesPerSide;
        for (int tile = 1; tile < tileCount; tile++)
        {
            var material = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
            Rect uv = ResourceTileAtlasLayout.GetTileUv(tile, usesConnectedAtlas);
            material.SetTextureScale("_BaseMap", uv.size);
            material.SetTextureOffset("_BaseMap", uv.position);
            material.SetTextureScale("_MainTex", uv.size);
            material.SetTextureOffset("_MainTex", uv.position);
            var id = _graphics.RegisterMaterial(material);
            _ownedMaterials.Add((material, id));
            _materialSelections.Add((int)id.value);
        }
    }

    protected override void OnDestroy()
    {
        Dependency.Complete();
        if (_tileMaterials.IsCreated)
        {
            _tileMaterials.Dispose();
        }
        if (_materialSelections.IsCreated)
        {
            _materialSelections.Dispose();
        }
        foreach (var (material, id) in _ownedMaterials)
        {
            _graphics.UnregisterMaterial(id);
            UnityObjectLifecycleUtility.DestroyOwned(material);
        }
    }
}

internal readonly struct ResourceTileMaterialRange
{
    public readonly int Start;
    public readonly bool UsesConnectedAtlas;

    public ResourceTileMaterialRange(int start, bool usesConnectedAtlas)
    {
        Start = start;
        UsesConnectedAtlas = usesConnectedAtlas;
    }
}

[BurstCompile]
internal partial struct SelectResourceTileJob : IJobEntity
{
    public NativeParallelHashMap<int2, Entity>.ReadOnly Cells;
    [ReadOnly] public ComponentLookup<ResourceNode> Nodes;
    [ReadOnly] public BufferLookup<LinkedEntityGroup> LinkedEntities;
    // 원형마다 단일 렌더러가 있고 인스턴스마다 자신의 루트 또는 복제된 하위 렌더러만 쓴다.
    [NativeDisableParallelForRestriction] public ComponentLookup<MaterialMeshInfo> Visuals;
    public NativeParallelHashMap<int, ResourceTileMaterialRange>.ReadOnly TileMaterials;
    public NativeArray<int>.ReadOnly MaterialSelections;
    public uint WorldSeed;

    public void Execute(Entity entity, in ResourceNode node, in GridPosition position)
    {
        if (!TileMaterials.TryGetValue(node.TileId, out var range))
        {
            return;
        }
        Entity renderer = FindRenderer(entity, Visuals, LinkedEntities);
        if (renderer == Entity.Null)
        {
            return;
        }
        var neighbors = ResourceTileSelector.ReadNeighbors(position.Value, node.TileId,
            new ResourceTileCells { Cells = Cells, Nodes = Nodes });
        int tile = range.UsesConnectedAtlas ? ResourceTileSelector.SelectConnected(neighbors) :
            ResourceTileSelector.Select(neighbors, WorldSeed, position.Value);
        int selected = MaterialSelections[range.Start + tile];
        var visual = Visuals[renderer];
        if (visual.Material != selected)
        {
            visual.Material = selected;
            Visuals[renderer] = visual;
        }
    }

    internal static Entity FindRenderer(Entity root, in ComponentLookup<MaterialMeshInfo> visuals,
        in BufferLookup<LinkedEntityGroup> linkedEntities)
    {
        if (visuals.HasComponent(root))
        {
            return root;
        }
        if (linkedEntities.TryGetBuffer(root, out var linked))
        {
            foreach (var child in linked)
            {
                if (visuals.HasComponent(child.Value))
                {
                    return child.Value;
                }
            }
        }
        return Entity.Null;
    }

    private struct ResourceTileCells : IResourceTileCells
    {
        public NativeParallelHashMap<int2, Entity>.ReadOnly Cells;
        public ComponentLookup<ResourceNode> Nodes;

        public bool Contains(int2 cell, int resourceId) => Cells.TryGetValue(cell, out Entity entity) &&
            Nodes.TryGetComponent(entity, out var node) && node.TileId == resourceId;
    }
}
