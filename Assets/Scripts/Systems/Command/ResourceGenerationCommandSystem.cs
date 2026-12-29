using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: Command에서 청크별 광맥과 수원을 선정한다. 실물과 수원 좌표, 완료 알림은 같은 EndCommand에 공개한다.
/// 입력·생성자: ChunkLoadCommandSystem의 GeneratedChunkReadyElement, WorldGeneration 설정과 베이킹된 ResourcePrefabDatabase.
/// 출력·소유권: ResourceGenerationUtility의 직접 스폰과 같은 순서의 완료 알림을 EndCommand ECB에 기록한다. Tracker의 완료 Map은 쓰지 않는다.
/// 이용·정리: 준비 버퍼를 소비해도 GeneratedChunkTracker.Pending은 유지한다. 다음 Command에 ChunkLoadCommandSystem이 완료를 확정한다.
/// 가시화: 필수 프리팹/Transform 준비 전에는 요청을 보존한다. 자원은 EndCommand에 실체화하고 인덱스 등록은 Synchronization에서 수행한다.
/// </summary>
[UpdateInGroup(typeof(CommandGroup))]
[UpdateAfter(typeof(ChunkLoadCommandSystem))]
[UpdateBefore(typeof(BuildingPlacementCommandSystem))]
public partial struct ResourceGenerationCommandSystem : ISystem
{
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<ResourceGenerationSettings>();
        state.RequireForUpdate<GeneratedChunkTracker>();
        state.RequireForUpdate<ResourcePrefabDatabase>();
    }

    public void OnUpdate(ref SystemState state)
    {
        Entity trackerEntity = SystemAPI.GetSingletonEntity<GeneratedChunkTracker>();
        var readyBuffer = state.EntityManager.GetBuffer<GeneratedChunkReadyElement>(trackerEntity);
        var pendingSources = state.EntityManager.GetBuffer<FluidSourcePendingElement>(trackerEntity);
        pendingSources.Clear();

        if (readyBuffer.IsEmpty)
        {
            return;
        }

        Entity prefabDbEntity = SystemAPI.GetSingletonEntity<ResourcePrefabDatabase>();
        if (!state.EntityManager.HasBuffer<ResourcePrefabElement>(prefabDbEntity))
        {
            return;
        }

        var prefabs = state.EntityManager.GetBuffer<ResourcePrefabElement>(prefabDbEntity);
        Entity settingsEntity = SystemAPI.GetSingletonEntity<ResourceGenerationSettings>();
        if (!state.EntityManager.HasBuffer<ResourceGenerationConfigElement>(settingsEntity))
        {
            return;
        }

        var configs = state.EntityManager.GetBuffer<ResourceGenerationConfigElement>(settingsEntity);
        if (configs.IsEmpty)
        {
            return;
        }

        var ecbSystem = state.World.GetExistingSystemManaged<EndCommandEntityCommandBufferSystem>();
        if (ecbSystem == null)
        {
            return;
        }

        using var resolvedPrefabs = new NativeArray<Entity>(configs.Length, Allocator.Temp);
        if (!ResourceGenerationUtility.TryResolvePrefabs(configs, prefabs, resolvedPrefabs))
        {
            return;
        }

        // 잘못된 엔티티/Transform으로 ECB가 부분 재생되지 않도록 기록 전에 확인한다.
        for (int i = 0; i < resolvedPrefabs.Length; i++)
        {
            Entity prefab = resolvedPrefabs[i];
            if (prefab == Entity.Null)
            {
                continue;
            }
            if (!state.EntityManager.HasComponent<LocalTransform>(prefab))
            {
                return;
            }
        }

        ResourceGenerationSettings settings = SystemAPI.GetSingleton<ResourceGenerationSettings>();
        bool hasFluidSources = false;
        foreach (var config in configs)
        {
            if (config.IsFluidSource && config.Patch.IsEnabled)
            {
                hasFluidSources = true;
                break;
            }
        }
        NativeParallelHashMap<int2, BuildingInfo>.ReadOnly buildings = default;
        DynamicBuffer<InactiveBuildingFootprint> inactive = default;
        int2 mainFacilityFootprint = default;
        if (hasFluidSources)
        {
            if (!SystemAPI.TryGetSingleton<BuildingSpatialIndex>(out var buildingIndex) ||
                !SystemAPI.TryGetSingleton<BuildingSpatialIndexFence>(out var buildingFence) ||
                !SystemAPI.TryGetSingletonBuffer<BuildingConfigElement>(out var buildingConfigs, true))
            {
                return;
            }

            buildingFence.State.GetReaderDependency().Complete();
            buildings = buildingIndex.Map.AsReadOnly();
            SystemAPI.TryGetSingletonBuffer<InactiveBuildingFootprint>(out inactive, true);
            if (BuildingConfigLookupUtility.TryGetMainFacilityConfig(buildingConfigs, out var mainFacility))
                mainFacilityFootprint = mainFacility.Footprint;
        }

        // 광물만 활성화된 기존 월드도 저장된 생성 버전으로 미방문 청크를 만든다.
        var terrain = state.EntityManager.HasComponent<FloorGenerationSettings>(settingsEntity)
            ? new ResourceGenerationUtility.BiomeRules(state.EntityManager, settingsEntity) : default;
        using var resourceCells = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var fluidCandidates = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        var ecb = ecbSystem.CreateCommandBuffer();
        for (int i = 0; i < readyBuffer.Length; i++)
        {
            int2 chunkCoord = readyBuffer[i].ChunkCoord;
            resourceCells.Clear();
            fluidCandidates.Clear();
            ResourceGenerationUtility.GenerateChunkResources(
                ref ecb,
                chunkCoord,
                settings.WorldSeed,
                configs,
                resolvedPrefabs,
                resourceCells,
                fluidCandidates, terrain);
            foreach (var source in fluidCandidates)
            {
                int2 cell = source.Cell;
                if (!buildings.ContainsKey(cell) && !InactiveBuildingFootprint.TryFind(inactive, cell, new int2(1), out _) &&
                    ResourceGenerationUtility.TryClaimFluidSource(cell, mainFacilityFootprint, resourceCells))
                {
                    int fluidId = configs[source.ConfigIndex].FluidId;
                    pendingSources.Add(new FluidSourcePendingElement { Cell = cell });
                    ResourceGenerationUtility.SpawnResourceNode(ref ecb, resolvedPrefabs[source.ConfigIndex], cell,
                        new ResourceNode(fluidId));
                    ecb.AppendToBuffer(trackerEntity, new FluidSourceElement { Cell = cell, FluidId = fluidId });
                }
            }
            ecb.AppendToBuffer(trackerEntity, new GeneratedChunkCompletedElement { ChunkCoord = chunkCoord });
        }

        // 전달은 소비하되 Pending은 유지한다. 완료 알림을 받는 ChunkLoadCommandSystem만 해제한다.
        readyBuffer.Clear();
    }
}
