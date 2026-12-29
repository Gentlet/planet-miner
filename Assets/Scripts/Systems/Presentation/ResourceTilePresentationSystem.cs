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
    private EntityQuery _resources;
    private EntityQuery _changedResourceLinks;
    private bool _hasSelectedTiles;
    private int _selectedResourceOrder;
    private int _selectedRendererOrder;
    private uint _selectedSeed;

    protected override void OnCreate()
    {
        _resources = SystemAPI.QueryBuilder().WithAll<ResourceNode, GridPosition>().Build();
        _changedResourceLinks = SystemAPI.QueryBuilder().WithAll<ResourceNode, LinkedEntityGroup>().Build();
        _changedResourceLinks.SetChangedVersionFilter(ComponentType.ReadOnly<LinkedEntityGroup>());
        RequireForUpdate(_resources);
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
            // 첫 조회는 메인 스레드에서 프리팹의 렌더러와 연결을 직접 읽는다.
            EntityManager.CompleteDependencyBeforeRO<MaterialMeshInfo>();
            EntityManager.CompleteDependencyBeforeRO<LinkedEntityGroup>();
            try
            {
                PrepareMaterials(prefabs, configs);
            }
            catch
            {
                // 부분 등록을 되돌려 다음 갱신에서 전체 재질 준비를 다시 시도한다.
                ReleaseMaterials();
                throw;
            }
        }
        if (_tileMaterials.IsEmpty)
        {
            return;
        }

        int resourceOrder = EntityManager.GetComponentOrderVersion<ResourceNode>();
        int rendererOrder = EntityManager.GetComponentOrderVersion<MaterialMeshInfo>();
        uint seed = SystemAPI.GetSingleton<ResourceGenerationSettings>().WorldSeed;
        if (_hasSelectedTiles && _selectedResourceOrder == resourceOrder && _selectedRendererOrder == rendererOrder &&
            _selectedSeed == seed && InputsUnchanged())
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
            Shores = SystemAPI.GetComponentLookup<WaterShoreNeighbors>(),
            TileMaterials = _tileMaterials.AsReadOnly(),
            MaterialSelections = _materialSelections.AsReadOnly(),
            WorldSeed = seed
        };
        var readers = JobHandle.CombineDependencies(Dependency, fence.State.GetReaderDependency());
        Dependency = job.ScheduleParallel(_resources, readers);
        fence.State.AddReader(Dependency);
        _selectedResourceOrder = resourceOrder;
        _selectedRendererOrder = rendererOrder;
        _selectedSeed = seed;
        _hasSelectedTiles = true;
    }

    private bool InputsUnchanged()
    {
        // 입력 Writer가 아직 처리 중이면 동기 완료를 기다리지 않고 기존 의존성으로 선택을 예약한다.
        if (!_resources.GetDependency().IsCompleted || !_changedResourceLinks.GetDependency().IsCompleted)
        {
            return false;
        }

        _resources.SetChangedVersionFilter(ComponentType.ReadOnly<ResourceNode>());
        try
        {
            _resources.AddChangedVersionFilter(ComponentType.ReadOnly<GridPosition>());
            return _resources.IsEmpty && _changedResourceLinks.IsEmpty;
        }
        finally
        {
            _resources.ResetFilter();
        }
    }

    protected override void OnStopRunning()
    {
        // 다시 실행할 때는 멈추기 전에 게시했던 선택으로 입력 변경 여부를 판단하지 않는다.
        _hasSelectedTiles = false;
    }

    private void PrepareMaterials(DynamicBuffer<ResourcePrefabElement> prefabs,
        DynamicBuffer<ResourceGenerationConfigElement> configs)
    {
        _tileMaterials = new NativeParallelHashMap<int, ResourceTileMaterialRange>(prefabs.Length, Allocator.Persistent);
        _materialSelections = new NativeList<int>(Allocator.Persistent);
        var content = World.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        foreach (var config in configs)
        {
            // 외부 광맥의 PNG는 Resources 경로가 없다. 팩 유체원은 기본 유체원 경로와 원형을 검증해 둔다.
            if (config.AtlasResourcePath.IsEmpty && content?.FindItem(config.ResourceType)?.DepositAtlas == null)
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
            BatchMaterialID id;
            try
            {
                id = _graphics.RegisterMaterial(material);
            }
            catch
            {
                UnityObjectLifecycleUtility.DestroyOwned(material);
                throw;
            }
            _ownedMaterials.Add((material, id));
            _materialSelections.Add((int)id.value);
        }
    }

    protected override void OnDestroy()
    {
        Dependency.Complete();
        ReleaseMaterials();
    }

    private void ReleaseMaterials()
    {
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
        _ownedMaterials.Clear();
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
    [NativeDisableParallelForRestriction] public ComponentLookup<WaterShoreNeighbors> Shores;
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
        // 물가의 꼭짓점은 4×4 아틀라스에서도 대각선 이웃이 필요하다. 타일 선택과 같은 조회 결과를 쓴다.
        bool hasShore = Shores.TryGetComponent(renderer, out var shore);
        var neighbors = ResourceTileSelector.ReadTileNeighbors(position.Value, node.TileId,
            range.UsesConnectedAtlas || hasShore, new ResourceTileCells { Cells = Cells, Nodes = Nodes });
        if (hasShore && shore.Value != (int)neighbors)
        {
            shore.Value = (int)neighbors;
            Shores[renderer] = shore;
        }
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
