using System;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 시드와 후보 청크/자원 종류로 광맥을 계산하고 대상 청크 안에 생성 기록한다. 수원 후보는 광맥과 건물 점유를 피한다.
/// 입력·출력: 자원 설정과 등록 프리팹/해결된 참조 배열을 읽어 위치·품목·잔량·Transform을 호출자의 ECB에 기록한다.
/// 이용: ResourceGenerationCommandSystem이 청크 생성 요청에서 호출한다. 필요한 프리팹 조회 실패는 생성 기록 전에 false로 반환한다.
/// 수명·경계: 후보별 RNG는 시드 해시로 재생성하고 주변 후보 청크를 평가하므로 로드 순서가 광맥 경계를 바꾸지 않는다.
/// 임시 참조 배열은 호출 범위에서 Dispose하며 청크 생성 자원은 EndCommand에 공개한다.
/// 저장 복원은 자원 생성 원형 초기화를 공유하고 실물 공개는 별도 World의 전환 경계를 따른다.
/// </summary>
public static class ResourceGenerationUtility
{
    /// <summary>
    /// 월드 시드, 후보 청크 좌표, 자원 종류를 조합한 결정론적 해시 시드를 생성합니다.
    /// </summary>
    public static uint HashSeed(uint worldSeed, int2 chunkPosition, ItemTypeEnum type)
    {
        uint hash = worldSeed == 0 ? 1u : worldSeed;
        hash ^= (uint)chunkPosition.x * 73856093u;
        hash ^= (uint)chunkPosition.y * 19349663u;
        hash ^= (uint)type * 83492791u;

        return hash == 0 ? 1u : hash;
    }

    /// <summary>
    /// 설정 목록에서 모든 자원의 최대 패치 반경을 구합니다.
    /// </summary>
    public static int GetMaxPatchRadius(in DynamicBuffer<ResourceGenerationConfigElement> configs)
    {
        int maxRadius = 0;
        for (int i = 0; i < configs.Length; i++)
        {
            if (!IsValidConfig(configs[i]))
            {
                continue;
            }
            maxRadius = math.max(maxRadius, configs[i].MaxPatchRadius);
        }
        return maxRadius;
    }

    /// <summary>
    /// 자원 생성 설정 항목의 유효성을 검사합니다.
    /// </summary>
    public static bool IsValidConfig(in ResourceGenerationConfigElement config)
    {
        return (config.IsFluidSource || config.ResourceType > ItemTypeEnum.None) &&
               config.Patch.IsEnabled &&
               ResourceGenerationConfigLookupUtility.IsPatchRadiusSupported(config.MinPatchRadius, config.MaxPatchRadius) &&
               (config.IsFluidSource || ResourceGenerationConfigLookupUtility.IsAmountRangeSupported(config.MinAmount, config.MaxAmount));
    }

    /// <summary>
    /// 지정된 타깃 청크에 대해 시드 기반 광맥을 계산하고,
    /// 프리팹 데이터베이스를 참조하여 타깃 청크 내부에 포함되는 자원 셀에 대해 프리팹을 인스턴스화합니다.
    /// 필요한 프리팹이 하나라도 없으면 아무 스폰 명령도 기록하지 않습니다.
    /// </summary>
    public static bool GenerateChunkResources(
        ref EntityCommandBuffer ecb,
        int2 targetChunkCoord,
        uint worldSeed,
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        in DynamicBuffer<ResourcePrefabElement> prefabs)
    {
        using var resolvedPrefabs = new NativeArray<Entity>(configs.Length, Allocator.Temp);
        if (!TryResolvePrefabs(configs, prefabs, resolvedPrefabs))
        {
            return false;
        }

        GenerateChunkResources(ref ecb, targetChunkCoord, worldSeed, configs, resolvedPrefabs);
        return true;
    }

    /// <summary>업데이트당 한 번 조회하여 후보 청크마다 같은 프리팹 버퍼를 재검색하지 않는다.</summary>
    public static bool TryResolvePrefabs(
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        in DynamicBuffer<ResourcePrefabElement> prefabs,
        NativeArray<Entity> resolvedPrefabs)
    {
        for (int i = 0; i < configs.Length; i++)
        {
            resolvedPrefabs[i] = Entity.Null;
            if (configs[i].IsFluidSource || !IsValidConfig(configs[i]))
            {
                continue;
            }
            if (!PrefabLookupUtility.TryGetResourcePrefab(prefabs, configs[i].ResourceType, out var prefab))
            {
                return false;
            }
            resolvedPrefabs[i] = prefab;
        }
        return true;
    }

    public static void GenerateChunkResources(
        ref EntityCommandBuffer ecb,
        int2 targetChunkCoord,
        uint worldSeed,
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        NativeArray<Entity> resolvedPrefabs)
    {
        using var occupied = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        GenerateChunkResources(ref ecb, targetChunkCoord, worldSeed, configs, resolvedPrefabs, occupied);
    }

    internal static void GenerateChunkResources(
        ref EntityCommandBuffer ecb,
        int2 targetChunkCoord,
        uint worldSeed,
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        NativeArray<Entity> resolvedPrefabs,
        NativeParallelHashSet<int2> occupied,
        NativeList<FluidSourceElement> fluidCandidates = default)
    {
        // 무효 입력을 정상적인 빈 생성으로 처리하지 않고 ECB 기록 전에 거절한다.
        ChunkUtility.GetChunkBounds(targetChunkCoord, out int2 minCell, out int2 maxCell);
        for (int i = 0; i < configs.Length; i++)
        {
            ResourceGenerationConfigElement config = configs[i];
            if (!ResourceGenerationConfigLookupUtility.IsPatchRadiusSupported(config.MinPatchRadius, config.MaxPatchRadius) ||
                (!config.IsFluidSource && !ResourceGenerationConfigLookupUtility.IsAmountRangeSupported(config.MinAmount, config.MaxAmount)))
            {
                throw new ArgumentException("Resource generation parameters exceed the supported ranges.", nameof(configs));
            }
        }

        int neighborRange = GetMaxPatchRadius(configs) / ChunkUtility.ChunkSize + 1;
        using var patchCells = new NativeList<PatchCell>(Allocator.Temp);

        for (int y = -neighborRange; y <= neighborRange; y++)
        {
            for (int x = -neighborRange; x <= neighborRange; x++)
            {
                int2 candidate = targetChunkCoord + new int2(x, y);
                for (int i = 0; i < configs.Length; i++)
                {
                    var config = configs[i];
                    if (!IsValidConfig(config))
                    {
                        continue;
                    }
                    if (config.IsFluidSource && !fluidCandidates.IsCreated)
                    {
                        continue;
                    }
                    uint seed = config.IsFluidSource
                        ? HashFluidSeed(worldSeed, candidate, config.FluidId)
                        : HashSeed(worldSeed, candidate, config.ResourceType);
                    SamplePatch(seed, candidate, minCell, maxCell, config.Patch,
                        new int2(config.MinAmount, config.MaxAmount), patchCells);
                    foreach (var cell in patchCells)
                    {
                        if (config.IsFluidSource)
                        {
                            fluidCandidates.Add(new FluidSourceElement { Cell = cell.Position, FluidId = config.FluidId });
                        }
                        else if (occupied.Add(cell.Position))
                        {
                            SpawnResourceNode(ref ecb, resolvedPrefabs[i], cell.Position, config.ResourceType, cell.Amount);
                        }
                    }
                }
            }
        }
    }

    private static uint HashFluidSeed(uint worldSeed, int2 chunk, int fluidId)
    {
        uint sequence = (uint)(ConfigIdUtility.GetSequence(fluidId) - 1);
        return math.hash(new uint3((uint)chunk.x, (uint)chunk.y, worldSeed ^ 0x9E3779B9u ^ sequence));
    }

    private struct PatchCell
    {
        public int2 Position;
        public int Amount;
    }

    private static void SamplePatch(uint seed, int2 candidateChunk, int2 minCell, int2 maxCell,
        in ResourcePatchSettings patch, int2 amountRange, NativeList<PatchCell> cells)
    {
        cells.Clear();
        // 타깃 청크가 달라도 후보 광맥의 난수 흐름을 끝까지 재현한다.
        var random = new Unity.Mathematics.Random(seed == 0 ? 1u : seed);
        if (random.NextFloat() > math.saturate(patch.Weight))
        {
            return;
        }

        int radius = random.NextInt(patch.MinRadius, patch.MaxRadius + 1);
        long centerX = (long)candidateChunk.x * ChunkUtility.ChunkSize + random.NextInt(0, ChunkUtility.ChunkSize);
        long centerY = (long)candidateChunk.y * ChunkUtility.ChunkSize + random.NextInt(0, ChunkUtility.ChunkSize);
        long squaredRadius = (long)radius * radius;
        for (int y = -radius; y <= radius; y++)
        {
            for (int x = -radius; x <= radius; x++)
            {
                long squaredDistance = (long)x * x + (long)y * y;
                if (squaredDistance > squaredRadius || random.NextFloat() > math.saturate(patch.CellFillChance))
                {
                    continue;
                }

                int amount = random.NextInt(amountRange.x, amountRange.y + 1);
                long cellX = centerX + x;
                long cellY = centerY + y;
                if (cellX < minCell.x || cellX > maxCell.x || cellY < minCell.y || cellY > maxCell.y)
                {
                    continue;
                }
                cells.Add(new PatchCell { Position = new int2((int)cellX, (int)cellY), Amount = amount });
            }
        }
    }

    internal static void SpawnResourceNode(ref EntityCommandBuffer ecb, Entity prefab, int2 cell, ItemTypeEnum type, int amount)
    {
        Entity entity = RuntimePrefabLifecycleUtility.Instantiate(ref ecb, prefab);
        RuntimeEntityDebugNames.SetResource(ecb, entity, type);
        ecb.SetComponent(entity, LocalTransform.FromPosition(new float3(cell.x, cell.y, 0f)));
        ecb.AddComponent(entity, new GridPosition(cell));
        ecb.AddComponent(entity, new ResourceNode(type, amount));
    }
}
