using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 시드와 후보 청크/자원 종류로 광맥을 계산하고 대상 청크 안에 생성 기록한다. 바이옴별 가중치가 있으면 각 셀을 거르고 수원 후보는 광맥과 건물 점유를 피한다.
/// 입력·출력: 광물 노드는 호출자의 ECB에 기록한다. 수원 후보는 광물과 건물 점유를 제외할 수 있도록 Command에 넘긴다.
/// 이용: ResourceGenerationCommandSystem이 청크 생성 요청에서 호출한다. 필요한 프리팹 조회 실패는 생성 기록 전에 false로 반환한다.
/// 수명·경계: 후보별 RNG는 시드 해시로 재생성하고 주변 후보 청크를 평가하므로 로드 순서가 광맥 경계를 바꾸지 않는다.
/// 임시 참조 배열은 호출 범위에서 Dispose하며 청크 생성 자원은 EndCommand에 공개한다.
/// 저장 복원은 자원 생성 원형 초기화를 공유하고 실물 공개는 별도 World의 전환 경계를 따른다.
/// </summary>
[BurstCompile]
public static class ResourceGenerationUtility
{
    /// <summary>
    /// 월드 시드, 후보 청크 좌표, 자원 종류를 조합한 결정론적 해시 시드를 생성합니다.
    /// </summary>
    public static uint HashSeed(uint worldSeed, int2 chunkPosition, ItemIndex type)
        => HashMineralSeed(worldSeed, chunkPosition, (uint)type);

    private static uint HashMineralSeed(uint worldSeed, int2 chunkPosition, uint seedKey)
    {
        uint hash = worldSeed == 0 ? 1u : worldSeed;
        hash ^= (uint)chunkPosition.x * 73856093u;
        hash ^= (uint)chunkPosition.y * 19349663u;
        hash ^= seedKey * 83492791u;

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
        return (config.IsFluidSource || config.ResourceType.Value > 0) &&
               config.Patch.IsEnabled &&
               ResourceGenerationConfigLookupUtility.IsPatchRadiusSupported(config.MinPatchRadius, config.MaxPatchRadius) &&
               (config.IsFluidSource || ResourceGenerationConfigLookupUtility.IsAmountRangeSupported(config.MinAmount, config.MaxAmount));
    }

    /// <summary>
    /// 건물 점유를 받지 않는 호출에서 광물만 생성한다. 필요한 광물 원형이 없으면 스폰을 기록하지 않는다.
    /// 바이옴 가중치를 참조하는 설정은 같은 World의 바이옴 규칙 표가 필요하다.
    /// </summary>
    public static bool GenerateChunkMinerals(
        ref EntityCommandBuffer ecb,
        int2 targetChunkCoord,
        uint worldSeed,
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        in DynamicBuffer<ResourcePrefabElement> prefabs,
        BiomeRules biomeRules = default)
    {
        using var resolvedPrefabs = new NativeArray<Entity>(configs.Length, Allocator.Temp);
        if (!TryResolvePrefabs(configs, prefabs, resolvedPrefabs, includeFluidSources: false))
        {
            return false;
        }

        using var occupied = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        GenerateChunkResources(ref ecb, targetChunkCoord, worldSeed, configs, resolvedPrefabs, occupied, default, biomeRules);
        return true;
    }

    /// <summary>업데이트당 한 번 조회하여 후보 청크마다 같은 프리팹 버퍼를 재검색하지 않는다.</summary>
    public static bool TryResolvePrefabs(
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        in DynamicBuffer<ResourcePrefabElement> prefabs,
        NativeArray<Entity> resolvedPrefabs,
        bool includeFluidSources = true)
    {
        for (int i = 0; i < configs.Length; i++)
        {
            resolvedPrefabs[i] = Entity.Null;
            var config = configs[i];
            if (!IsValidConfig(config) || (config.IsFluidSource && !includeFluidSources))
            {
                continue;
            }
            if (!PrefabLookupUtility.TryGetResourcePrefab(prefabs, config.TileId, out var prefab))
            {
                return false;
            }
            resolvedPrefabs[i] = prefab;
        }
        return true;
    }

    // 자원 설정과 같은 World에서 읽는다. 규칙이 없는 기본 월드에서는 추가 버퍼와 셀 샘플링이 필요 없다.
    public readonly struct BiomeRules
    {
        private readonly FloorGenerationSettings _floor;
        private readonly DynamicBuffer<FloorBiomeElement> _biomes;
        private readonly DynamicBuffer<BiomeResourceWeightElement> _weights;
        internal bool IsCreated => _weights.IsCreated;

        public BiomeRules(EntityManager manager, Entity settings)
        {
            _floor = manager.GetComponentData<FloorGenerationSettings>(settings);
            _biomes = manager.GetBuffer<FloorBiomeElement>(settings, true);
            _weights = manager.GetBuffer<BiomeResourceWeightElement>(settings, true);
        }

        // 한 광맥의 모든 셀이 같은 추첨값을 사용한다. 셀 캐시의 0은 아직 바이옴을 조회하지 않았다는 뜻이다.
        internal bool Allows(uint seed, int2 cell, int weightOffset, float roll, int cellIndex,
            NativeArray<int> sampledBiomes)
        {
            int index = sampledBiomes[cellIndex] - 1;
            if (index < 0)
            {
                index = FloorBiomeSampler.SelectBiomeIndexForCell(seed, _floor, _biomes, cell, out _, out _);
                sampledBiomes[cellIndex] = index + 1;
            }
            // BiomeWeightOffset은 0을 규칙 없음으로 구분하기 위해 1부터 시작한다.
            float weight = _weights[weightOffset - 1 + index].Weight;
            return weight > 0f && roll <= weight;
        }
    }

    internal static void GenerateChunkResources(
        ref EntityCommandBuffer ecb,
        int2 targetChunkCoord,
        uint worldSeed,
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        NativeArray<Entity> resolvedPrefabs,
        NativeParallelHashSet<int2> occupied,
        NativeList<FluidSourceCandidate> fluidCandidates,
        BiomeRules biomeRules = default)
    {
        // 무효 입력을 정상적인 빈 생성으로 처리하지 않고 ECB 기록 전에 거절한다.
        ChunkUtility.GetChunkBounds(targetChunkCoord, out int2 minCell, out int2 maxCell);
        for (int i = 0; i < configs.Length; i++)
        {
            ResourceGenerationConfigElement config = configs[i];
            if (config.BiomeWeightOffset > 0 && !biomeRules.IsCreated)
            {
                throw new ArgumentException("바이옴 가중치 표가 없습니다.", nameof(biomeRules));
            }
            if (!ResourceGenerationConfigLookupUtility.IsPatchRadiusSupported(config.MinPatchRadius, config.MaxPatchRadius) ||
                (!config.IsFluidSource && !ResourceGenerationConfigLookupUtility.IsAmountRangeSupported(config.MinAmount, config.MaxAmount)))
            {
                throw new ArgumentException("Resource generation parameters exceed the supported ranges.", nameof(configs));
            }
        }

        int neighborRange = GetMaxPatchRadius(configs) / ChunkUtility.ChunkSize + 1;
        using var patchCells = new NativeList<PatchCell>(Allocator.Temp);
        using var sampledBiomes = biomeRules.IsCreated ? new NativeArray<int>(ChunkUtility.CellCount, Allocator.Temp) : default;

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
                        ? HashFluidSeed(worldSeed, candidate, config)
                        : HashMineralSeed(worldSeed, candidate, config.PackSeed != 0 ? config.PackSeed : (uint)config.ResourceType);
                    SamplePatch(seed, candidate, minCell, maxCell, config.Patch,
                        new int2(config.MinAmount, config.MaxAmount), patchCells);
                    foreach (var cell in patchCells)
                    {
                        // 최대 가중치로 뽑은 후보를 셀의 실제 바이옴으로 거른다. 이 단계에서는 난수를 추가로 뽑지 않는다.
                        if (config.BiomeWeightOffset > 0)
                        {
                            int2 local = cell.Position - minCell;
                            int cellIndex = local.y * ChunkUtility.ChunkSize + local.x;
                            if (!biomeRules.Allows(worldSeed, cell.Position, config.BiomeWeightOffset, cell.Roll, cellIndex, sampledBiomes))
                                continue;
                        }
                        if (config.IsFluidSource)
                        {
                            fluidCandidates.Add(new FluidSourceCandidate { Cell = cell.Position, ConfigIndex = i });
                        }
                        else if (occupied.Add(cell.Position))
                        {
                            SpawnResourceNode(ref ecb, resolvedPrefabs[i], cell.Position, new ResourceNode(config.ResourceType, cell.Amount));
                        }
                    }
                }
            }
        }
    }

    internal struct FluidSourceCandidate
    {
        public int2 Cell;
        public int ConfigIndex;
    }

    private static uint HashFluidSeed(uint worldSeed, int2 chunk, in ResourceGenerationConfigElement config)
    {
        uint sequence = config.PackSeed != 0 ? config.PackSeed : (uint)(ConfigIdUtility.GetSequence(config.FluidId) - 1);
        return math.hash(new uint3((uint)chunk.x, (uint)chunk.y, worldSeed ^ 0x9E3779B9u ^ sequence));
    }

    private struct PatchCell
    {
        public int2 Position;
        public int Amount;
        public float Roll;
    }

    private static void SamplePatch(uint seed, int2 candidateChunk, int2 minCell, int2 maxCell,
        in ResourcePatchSettings patch, int2 amountRange, NativeList<PatchCell> cells)
    {
        // 동기 계산 동안 호출자가 보유한 패치 셀 리스트만 채운다.
        SamplePatchBurst(seed, candidateChunk, minCell, maxCell, patch, amountRange, ref cells);
    }

    [BurstCompile]
    private static void SamplePatchBurst(uint seed, in int2 candidateChunk, in int2 minCell, in int2 maxCell,
        in ResourcePatchSettings patch, in int2 amountRange, ref NativeList<PatchCell> cells)
    {
        cells.Clear();
        // 같은 후보 광맥을 평가하는 모든 대상 청크가 같은 난수열에서 시작한다.
        var random = new Unity.Mathematics.Random(seed == 0 ? 1u : seed);
        float roll = random.NextFloat();
        if (roll > math.saturate(patch.Weight))
        {
            return;
        }

        int radius = random.NextInt(patch.MinRadius, patch.MaxRadius + 1);
        long centerX = (long)candidateChunk.x * ChunkUtility.ChunkSize + random.NextInt(0, ChunkUtility.ChunkSize);
        long centerY = (long)candidateChunk.y * ChunkUtility.ChunkSize + random.NextInt(0, ChunkUtility.ChunkSize);
        // 원을 감싸는 범위가 대상 청크와 떨어져 있으면 추가할 셀이 없다. 난수는 이 호출 안에서만 쓰므로 남은 흐름을 생략해도 결과가 같다.
        if (centerX + radius < minCell.x || centerX - radius > maxCell.x ||
            centerY + radius < minCell.y || centerY - radius > maxCell.y)
        {
            return;
        }

        long squaredRadius = (long)radius * radius;
        for (int y = -radius; y <= radius; y++)
        {
            // 원 안의 x 범위만 같은 순서로 순회한다. 지원 반경에서 제곱근을 내린 값은 정수 셀 경계와 일치한다.
            int rowHalfWidth = (int)Math.Sqrt(squaredRadius - (long)y * y);
            for (int x = -rowHalfWidth; x <= rowHalfWidth; x++)
            {
                if (random.NextFloat() > math.saturate(patch.CellFillChance))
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
                cells.Add(new PatchCell { Position = new int2((int)cellX, (int)cellY), Amount = amount, Roll = roll });
            }
        }
    }

    internal static void SpawnResourceNode(ref EntityCommandBuffer ecb, Entity prefab, int2 cell, in ResourceNode node)
    {
        Entity entity = RuntimePrefabLifecycleUtility.InstantiateWithComponents(ref ecb, prefab, new GridPosition(cell), node);
        RuntimeEntityDebugNames.SetResource(ecb, entity, node);
        ecb.SetComponent(entity, LocalTransform.FromPosition(new float3(cell.x, cell.y, 0f)));
    }
}
