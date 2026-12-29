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
    // 경계에 걸친 2×2 수원도 같은 후보로 판정하기 위해 청크 바깥 한 줄까지 읽는다.
    private const int SourceStride = ChunkUtility.ChunkSize + 2;
    private const float MinLakeStretch = 1.08f;
    private const float MaxLakeStretch = 1.34f;
    private const float MaxLakeBend = 0.56f;
    private const float MaxLakeTaper = 0.27f;
    private const float LakeBendPivotSquared = 0.3f;
    private const float LakeRadiusLimitSquared = 1.08f;

    /// <summary>
    /// 월드 시드, 후보 청크 좌표, 자원 종류를 조합한 결정론적 해시 시드를 생성합니다.
    /// </summary>
    public static uint HashSeed(uint worldSeed, int2 chunkPosition, ItemIndex type)
        => HashMineralSeed(worldSeed, chunkPosition, (uint)type, WorldGeneratorVersions.Current);

    internal static uint HashMineralSeed(uint worldSeed, int2 chunkPosition, uint seedKey, WorldGeneratorVersionEnum version)
    {
        if (version == WorldGeneratorVersionEnum.Natural)
        {
            // 좌표와 종류를 각각 다른 축으로 섞고, 선형 결합에 남은 규칙을 첫 추첨 전에 흩는다.
            uint hashInput = math.hash(new uint4((uint)chunkPosition.x, (uint)chunkPosition.y, worldSeed, seedKey));
            return WorldGenerationHash.Mix(hashInput);
        }

        // Grid 저장의 미방문 청크는 기존 광맥과 경계를 공유한다.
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
        internal bool HasWeightBuffer => _weights.IsCreated;
        // 설정이 없는 광물 단독 호출은 새 게임의 생성 규칙을 따른다.
        internal WorldGeneratorVersionEnum Version => _floor.GeneratorVersion == WorldGeneratorVersionEnum.None
            ? WorldGeneratorVersions.Current : _floor.GeneratorVersion;

        public BiomeRules(EntityManager manager, Entity settings)
        {
            _floor = manager.GetComponentData<FloorGenerationSettings>(settings);
            _weights = manager.HasBuffer<BiomeResourceWeightElement>(settings)
                ? manager.GetBuffer<BiomeResourceWeightElement>(settings, true) : default;
            _biomes = _weights.IsCreated ? manager.GetBuffer<FloorBiomeElement>(settings, true) : default;
        }

        // 시드별 표본과 별도로 설정상 가능한 원천을 판정한다. 실제 셀 수는 다른 자원의 선점에도 좌우된다.
        internal bool[] SelectableBiomes()
        {
            if (!HasWeightBuffer) return Array.Empty<bool>();
            var edges = new float[_biomes.Length + 1];
            for (int i = 0; i < _biomes.Length; i++) edges[i + 1] = edges[i] + _biomes[i].SelectionWeight;
            var selectable = new bool[_biomes.Length];
            for (int i = 0; i < selectable.Length; i++)
            {
                selectable[i] = FloorBiomeSampler.CountDraws(edges[i], edges[i + 1], edges[_biomes.Length],
                    i == selectable.Length - 1) > 0;
            }
            return selectable;
        }

        internal bool CanGenerate(in ResourceGenerationConfigElement config, bool[] selectable)
        {
            if (!IsValidConfig(config)) return false;
            if (config.BiomeWeightOffset == 0) return true;
            for (int i = 0; i < selectable.Length; i++)
            {
                if (selectable[i] && _weights[config.BiomeWeightOffset - 1 + i].Weight > 0f) return true;
            }
            return false;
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
        BiomeRules biomeRules)
    {
        var output = new MineralSpawns { Commands = ecb, Prefabs = resolvedPrefabs };
        SampleChunkResources(targetChunkCoord, worldSeed, configs, output, occupied, fluidCandidates, biomeRules);
    }

    // 같은 패치 순회와 점유 판정을 사용한다. Command만 실물을 생성하고 새 게임 미리보기는 셀을 센다.
    internal interface IMineralOutput
    {
        void Record(int configIndex, int2 cell, in ResourceNode node);
    }

    private struct MineralSpawns : IMineralOutput
    {
        internal EntityCommandBuffer Commands;
        internal NativeArray<Entity> Prefabs;

        public void Record(int configIndex, int2 cell, in ResourceNode node)
        {
            SpawnResourceNode(ref Commands, Prefabs[configIndex], cell, node);
        }
    }

    internal static void SampleChunkResources<T>(
        int2 targetChunkCoord,
        uint worldSeed,
        in DynamicBuffer<ResourceGenerationConfigElement> configs,
        T minerals,
        NativeParallelHashSet<int2> occupied,
        NativeList<FluidSourceCandidate> fluidCandidates,
        BiomeRules biomeRules) where T : struct, IMineralOutput
    {
        bool hasLakes = ValidatePatchesAndFindLakes(configs, biomeRules);
        bool sampleLakes = hasLakes && biomeRules.Version == WorldGeneratorVersionEnum.Natural && fluidCandidates.IsCreated;
        var area = new PatchArea(targetChunkCoord, sampleLakes);
        int neighborRange = GetMaxPatchRadius(configs) / ChunkUtility.ChunkSize + 1;
        using var claims = area.HasBorder ? new NativeArray<int>(area.CellCount, Allocator.Temp) : default;
        using var patchCells = new NativeList<PatchCell>(Allocator.Temp);
        using var sampledBiomes = biomeRules.HasWeightBuffer ? new NativeArray<int>(area.CellCount, Allocator.Temp) : default;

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
                        : HashMineralSeed(worldSeed, candidate,
                            config.PackSeed != 0 ? config.PackSeed : (uint)config.ResourceType, biomeRules.Version);
                    SamplePatch(seed, candidate, area.SampleMin, area.SampleMax, config.Patch,
                        new int2(config.MinAmount, config.MaxAmount), area.HasBorder && config.IsLake, patchCells);
                    foreach (var cell in patchCells)
                    {
                        int cellIndex = area.IndexOf(cell.Position);
                        // 최대 가중치로 뽑은 후보를 셀의 실제 바이옴으로 거른다. 이 단계에서는 난수를 추가로 뽑지 않는다.
                        if (config.BiomeWeightOffset > 0 &&
                            !biomeRules.Allows(worldSeed, cell.Position, config.BiomeWeightOffset, cell.Roll, cellIndex, sampledBiomes))
                        {
                            continue;
                        }
                        if (area.HasBorder)
                        {
                            RecordClaim(claims, cellIndex, config);
                            if (!area.IsInChunk(cell.Position))
                            {
                                continue;
                            }
                        }
                        if (config.IsFluidSource)
                        {
                            fluidCandidates.Add(new FluidSourceCandidate { Cell = cell.Position, ConfigIndex = i });
                        }
                        else if (occupied.Add(cell.Position))
                        {
                            minerals.Record(i, cell.Position, new ResourceNode(config.ResourceType, cell.Amount));
                        }
                    }
                }
            }
        }

        if (area.HasBorder)
        {
            RetainLakeCells(fluidCandidates, configs, claims, area);
        }
    }

    // 모든 설정을 ECB 기록 전에 확인한다.
    private static bool ValidatePatchesAndFindLakes(in DynamicBuffer<ResourceGenerationConfigElement> configs,
        BiomeRules biomeRules)
    {
        bool hasLakes = false;
        for (int i = 0; i < configs.Length; i++)
        {
            ResourceGenerationConfigElement config = configs[i];
            if (config.IsLake)
            {
                hasLakes = true;
            }
            if (config.BiomeWeightOffset > 0 && !biomeRules.HasWeightBuffer)
            {
                throw new ArgumentException("바이옴 가중치 표가 없습니다.", nameof(biomeRules));
            }
            if (!ResourceGenerationConfigLookupUtility.IsPatchRadiusSupported(config.MinPatchRadius, config.MaxPatchRadius) ||
                (!config.IsFluidSource && !ResourceGenerationConfigLookupUtility.IsAmountRangeSupported(config.MinAmount, config.MaxAmount)))
            {
                throw new ArgumentException("Resource generation parameters exceed the supported ranges.", nameof(configs));
            }
        }
        return hasLakes;
    }

    // Natural의 유체원 후보를 생성할 때 호수 판정에 필요한 한 줄을 추가한다. 월드 끝에서 잘린 여백도 인덱스에는 빈칸으로 남겨 둔다.
    private readonly struct PatchArea
    {
        private readonly int2 _chunkMin;
        private readonly int _stride;
        private readonly int _firstCellIndex;
        public readonly int2 SampleMin;
        public readonly int2 SampleMax;
        public bool HasBorder => _stride == SourceStride;
        public int CellCount => _stride * _stride;

        public PatchArea(int2 chunk, bool includeBorder)
        {
            ChunkUtility.GetChunkBounds(chunk, out _chunkMin, out int2 chunkMax);
            _stride = includeBorder ? SourceStride : ChunkUtility.ChunkSize;
            _firstCellIndex = includeBorder ? SourceStride + 1 : 0;
            SampleMin = includeBorder ? math.max(_chunkMin, int.MinValue + 1) - 1 : _chunkMin;
            SampleMax = includeBorder ? math.min(chunkMax, int.MaxValue - 1) + 1 : chunkMax;
        }

        public int IndexOf(int2 position)
        {
            int2 local = position - _chunkMin;
            return _firstCellIndex + local.y * _stride + local.x;
        }

        public bool IsInChunk(int2 position)
        {
            int2 local = position - _chunkMin;
            return math.all(local >= 0) && math.all(local < ChunkUtility.ChunkSize);
        }
    }

    // 광물(-1)은 유체보다 우선하고 유체끼리는 먼저 도착한 후보의 ID를 유지한다.
    private static void RecordClaim(NativeArray<int> claims, int index, in ResourceGenerationConfigElement config)
    {
        if (!config.IsFluidSource || claims[index] == 0)
        {
            claims[index] = config.IsFluidSource ? config.FluidId : -1;
        }
    }

    private static void RetainLakeCells(NativeList<FluidSourceCandidate> candidates,
        in DynamicBuffer<ResourceGenerationConfigElement> configs, NativeArray<int> claims, in PatchArea area)
    {
        // 동일한 원본 점유에서 동시에 판단한다. 남은 각 물 셀은 같은 유체의 2×2 영역에 속한다.
        int write = 0;
        for (int i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            var config = configs[candidate.ConfigIndex];
            if (config.IsLake && !HasLakeBlock(claims, area.IndexOf(candidate.Cell), config.FluidId))
            {
                continue;
            }
            candidates[write++] = candidate;
        }
        candidates.ResizeUninitialized(write);
    }

    private static bool HasLakeBlock(NativeArray<int> claims, int index, int fluidId)
    {
        if (claims[index] != fluidId) return false;
        for (int row = -SourceStride; row <= SourceStride; row += 2 * SourceStride)
        {
            if (claims[index + row] != fluidId) continue;
            if ((claims[index - 1] == fluidId && claims[index + row - 1] == fluidId) ||
                (claims[index + 1] == fluidId && claims[index + row + 1] == fluidId)) return true;
        }
        return false;
    }

    // 주 시설은 첫 EndBuilding까지 공간 인덱스에 없다. 광물이 선점한 셀을 제외하고 수원 후보의 순서를 보존한다.
    internal static bool TryClaimFluidSource(int2 cell, int2 mainFacilityFootprint, NativeParallelHashSet<int2> occupied)
    {
        if (math.all(cell >= 0) && math.all(cell < mainFacilityFootprint)) return false;
        return occupied.Add(cell);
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
        in ResourcePatchSettings patch, int2 amountRange, bool lake, NativeList<PatchCell> cells)
    {
        // 동기 계산 동안 호출자가 보유한 패치 셀 리스트만 채운다.
        SamplePatchBurst(seed, candidateChunk, minCell, maxCell, patch, amountRange, lake, ref cells);
    }

    // 호수의 가장자리는 부동소수 비교로 정하므로 이웃 청크에서도 같은 연산 순서를 사용한다.
    [BurstCompile(FloatMode = FloatMode.Strict)]
    private static void SamplePatchBurst(uint seed, in int2 candidateChunk, in int2 minCell, in int2 maxCell,
        in ResourcePatchSettings patch, in int2 amountRange, bool lake, ref NativeList<PatchCell> cells)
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
        // 호수 장축은 추첨한 반경보다 길 수 있다. 설정 상한의 원 안에서 모양을 먼저 정하고
        // 대상 청크 밖의 셀도 같은 순서로 난수를 소비해 청크 경계에서 후보가 달라지지 않게 한다.
        int extent = lake ? patch.MaxRadius : radius;
        if (centerX + extent < minCell.x || centerX - extent > maxCell.x ||
            centerY + extent < minCell.y || centerY - extent > maxCell.y)
        {
            return;
        }

        // 같은 패치를 이웃 청크가 독립적으로 재현하므로 회전과 휘어짐도 패치 안에서만 추첨한다.
        float2 axis = lake ? random.NextFloat2Direction() : default;
        float stretch = lake ? random.NextFloat(MinLakeStretch, MaxLakeStretch) : 1f;
        float bend = lake ? random.NextFloat(-MaxLakeBend, MaxLakeBend) : 0f;
        float taper = lake ? random.NextFloat(-MaxLakeTaper, MaxLakeTaper) : 0f;
        long squaredRadius = (long)extent * extent;
        for (int y = -extent; y <= extent; y++)
        {
            // 원 안의 x 범위만 같은 순서로 순회한다. 지원 반경에서 제곱근을 내린 값은 정수 셀 경계와 일치한다.
            int rowHalfWidth = (int)Math.Sqrt(squaredRadius - (long)y * y);
            for (int x = -rowHalfWidth; x <= rowHalfWidth; x++)
            {
                if (lake)
                {
                    float u = (axis.x * x + axis.y * y) / (radius * stretch);
                    float v = (axis.x * y - axis.y * x) / radius;
                    v = (v + bend * (u * u - LakeBendPivotSquared)) * stretch / (1f + taper * u);
                    if (u * u + v * v > LakeRadiusLimitSquared) continue;
                }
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
