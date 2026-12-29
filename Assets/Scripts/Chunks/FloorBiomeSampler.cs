using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 월드 셀의 바이옴/변형 선택 값. ECS 컴포넌트가 아닌 FloorBiomeSampler 반환 값이며 호출자가 표시/검사에 사용한다.
/// VariantIndex는 선택한 일반/전이 목록 내부의 로컬 인덱스다. GetVariant가 시작 오프셋과 결합하며 별도 셀 원본을 게시하지 않는다.
/// </summary>
public struct FloorTileSelection
{
    public int BiomeIndex;
    public int VariantIndex;
    public bool UsesTransitionVariant;

    public FloorTileSelection(int biomeIndex, int variantIndex, bool usesTransitionVariant)
    {
        BiomeIndex = biomeIndex;
        VariantIndex = variantIndex;
        UsesTransitionVariant = usesTransitionVariant;
    }
}

/// <summary>
/// 메시의 꼭짓점과 자원 배치, 바닥 미리보기가 같은 시드와 영역 경계를 사용한다.
/// 셀의 바이옴은 네 꼭짓점에 실제로 등장하는 종류 중에서만 선택한다.
/// </summary>
[BurstCompile]
public static class FloorBiomeSampler
{
    private const uint BiomeSalt = 0x4F1BBCDCu;
    private const uint TransitionSalt = 0x0F2C7B4Du;
    private const uint TransitionVariantSalt = 0x3F84D5B5u;
    private const uint VariantSalt = 0xB5297A4Du;
    private const uint WarpXSalt = 0x68E31DA4u;
    private const uint WarpYSalt = 0x1B56C4E9u;
    private const uint FineWarpSalt = 0x45BC5A3Bu;
    private const uint RegionCenterSalt = 0x52976A53u;
    private const float RotationCos = 0.9238795f;
    private const float RotationSin = 0.38268343f;
    private const float MaxWarpLengthRatio = 0.95f;
    private const int DrawCount = 1 << 24;

    /// <summary>
    /// 유효한 바닥 수치에서 int 월드 셀 전체의 노이즈/영역 좌표 변환과 이웃 +1/-1이 표현 가능한지 검사한다.
    /// 표시 정밀도나 실제 지도 크기를 보장하는 검사가 아니다.
    /// </summary>
    public static bool HasSafeCoordinateConversions(in FloorGenerationSettings settings)
    {
        // float로 변환한 int.MaxValue도 이 배타적 상한으로 반올림된다.
        float coordinateLimitExclusive = -(float)int.MinValue;
        if (settings.BoundaryNoiseAmplitudeInCells > 0f)
        {
            float maximumNoiseCoordinate = coordinateLimitExclusive / settings.BoundaryNoiseScaleInCells;
            if (!math.isfinite(maximumNoiseCoordinate) || maximumNoiseCoordinate >= coordinateLimitExclusive)
            {
                return false;
            }
        }

        // TableBuilder와 같은 좌표 한도를 쓴다. 영역 한 변이 최소 16셀이면 허용 진폭은 정수 한도의 15배 미만이다.
        // 회전과 굴곡을 합쳐도 한 축의 최대 크기는 정수 한도의 1.307 + 0.95 × 15 < 16배다.
        float maximumWarpedCell = coordinateLimitExclusive + settings.BoundaryNoiseAmplitudeInCells;
        float regionSizeInCells = settings.BiomeRegionSizeInChunks * (float)ChunkUtility.ChunkSize;
        float maximumRegionCoordinate = maximumWarpedCell / regionSizeInCells;
        return math.isfinite(maximumRegionCoordinate) && maximumRegionCoordinate < coordinateLimitExclusive;
    }

    public static FloorTileSelection SelectFloor(
        uint worldSeed,
        in FloorGenerationSettings settings,
        in DynamicBuffer<FloorBiomeElement> biomes,
        in DynamicBuffer<FloorVariantElement> variants,
        int2 worldCell)
    {
        // 경계는 연속 노이즈로 휘게 하고 변형은 셀 해시로 고정한다. 표시/청크 로드 순서가 선택을 바꾸지 않는다.
        int biomeIndex = SelectBiomeIndexForCell(worldSeed, settings, biomes, worldCell,
            out bool isInTransition, out float distanceRatio);
        bool usesTransition = isInTransition &&
            HashToUnitFloat(Hash(worldSeed, worldCell.x, worldCell.y, TransitionVariantSalt, settings.GeneratorVersion)) <=
            1f - SmoothStep(distanceRatio);

        // 전이 목록은 버퍼 앞부분, 일반 변형은 바이옴 범위를 사용한다. 반환 인덱스는 이 범위 안의 로컬 값이다.
        int start = usesTransition ? 0 : biomes[biomeIndex].VariantStart;
        int count = usesTransition ? settings.TransitionVariantCount : biomes[biomeIndex].VariantCount;
        uint salt = usesTransition ? TransitionVariantSalt + 1u : VariantSalt + (uint)biomeIndex;
        float selection = HashToUnitFloat(Hash(worldSeed, worldCell.x, worldCell.y, salt, settings.GeneratorVersion));
        int variantIndex = SelectVariantIndex(variants, start, count, selection);
        return new FloorTileSelection(biomeIndex, variantIndex, usesTransition);
    }

    public static FloorVariantElement GetVariant(
        in DynamicBuffer<FloorBiomeElement> biomes,
        in DynamicBuffer<FloorVariantElement> variants,
        in FloorTileSelection selection)
    {
        int start = selection.UsesTransitionVariant ? 0 : biomes[selection.BiomeIndex].VariantStart;
        return variants[start + selection.VariantIndex];
    }

    public static int SampleRegionBiome(
        uint worldSeed,
        in FloorGenerationSettings settings,
        in DynamicBuffer<FloorBiomeElement> biomes,
        float2 worldPosition)
    {
        int2 region = SampleRegion(worldSeed, settings, worldPosition, out _, out _);
        return SelectBiomeIndex(worldSeed, biomes, region, settings.GeneratorVersion);
    }

    public static FloorVariantElement SelectBiomeVariant(
        uint worldSeed,
        in FloorBiomeElement biome,
        in DynamicBuffer<FloorVariantElement> variants,
        int biomeIndex,
        int2 worldCell,
        WorldGeneratorVersionEnum version)
    {
        uint salt = VariantSalt + (uint)biomeIndex;
        float selection = HashToUnitFloat(Hash(worldSeed, worldCell.x, worldCell.y, salt, version));
        int index = SelectVariantIndex(variants, biome.VariantStart, biome.VariantCount, selection);
        return variants[biome.VariantStart + index];
    }

    internal static int2 SampleCornerRegion(uint worldSeed, in FloorGenerationSettings settings, int2 origin, int x, int y,
        out float boundaryDistanceInCells)
    {
        // 청크의 오른쪽과 위쪽 끝점도 int 범위를 넘기 전에 double로 넓혀 인접 메시와 좌표를 맞춘다.
        var corner = new float2((float)((double)origin.x + x - 0.5d), (float)((double)origin.y + y - 0.5d));
        return SampleRegion(worldSeed, settings, corner, out _, out boundaryDistanceInCells);
    }

    internal static int SelectBiomeIndexForCell(
        uint worldSeed,
        in FloorGenerationSettings settings,
        in DynamicBuffer<FloorBiomeElement> biomes,
        int2 worldCell,
        out bool isInTransition,
        out float distanceRatio)
    {
        int2 firstRegion = SampleCornerRegion(worldSeed, settings, worldCell, 0, 0, out _);
        int first = SelectBiomeIndex(worldSeed, biomes, firstRegion, settings.GeneratorVersion);
        int4 corners = new int4(first);
        for (int i = 1; i < 4; i++)
        {
            int2 region = SampleCornerRegion(worldSeed, settings, worldCell, i & 1, i >> 1, out _);
            if (!region.Equals(firstRegion))
            {
                corners[i] = SelectBiomeIndex(worldSeed, biomes, region, settings.GeneratorVersion);
            }
        }

        if (math.all(corners == first))
        {
            isInTransition = false;
            distanceRatio = 1f;
            return first;
        }

        // 혼합 셀의 전이 추첨에서 보이지 않는 이웃이 뽑히면 같은 시드로 꼭짓점 하나를 고른다.
        int selected = SelectTransitionBiome(worldSeed, settings, biomes, worldCell, out isInTransition, out distanceRatio);
        if (math.any(corners == selected)) return selected;
        uint choice = Hash(worldSeed, worldCell.x, worldCell.y, TransitionSalt, settings.GeneratorVersion);
        return corners[(int)(choice & 3u)];
    }

    private static int SelectTransitionBiome(uint worldSeed, in FloorGenerationSettings settings,
        in DynamicBuffer<FloorBiomeElement> biomes, int2 worldCell, out bool isInTransition, out float distanceRatio)
    {
        int2 currentRegion = SampleRegion(worldSeed, settings, worldCell, out int2 neighboringRegion,
            out float boundaryDistance);
        int currentBiomeIndex = SelectBiomeIndex(worldSeed, biomes, currentRegion, settings.GeneratorVersion);

        isInTransition = false;
        distanceRatio = 1f;
        if (settings.TransitionWidthInChunks == 0) return currentBiomeIndex;

        float halfTransitionWidthInCells = settings.TransitionWidthInChunks * (float)ChunkUtility.ChunkSize * 0.5f;
        if (boundaryDistance >= halfTransitionWidthInCells) return currentBiomeIndex;

        int neighboringBiomeIndex = SelectBiomeIndex(worldSeed, biomes, neighboringRegion, settings.GeneratorVersion);
        if (neighboringBiomeIndex == currentBiomeIndex) return currentBiomeIndex;

        isInTransition = true;
        distanceRatio = math.saturate(boundaryDistance / halfTransitionWidthInCells);
        float nearBiomePreference = math.pow(SmoothStep(distanceRatio), settings.NearBiomePreferenceExponent);
        float currentBiomeProbability = math.lerp(0.5f, 1f, nearBiomePreference);
        float selection = HashToUnitFloat(Hash(worldSeed, worldCell.x, worldCell.y, TransitionSalt, settings.GeneratorVersion));
        return selection <= currentBiomeProbability ? currentBiomeIndex : neighboringBiomeIndex;
    }

    internal static int SelectBiomeIndex(uint worldSeed, in DynamicBuffer<FloorBiomeElement> biomes, int2 region,
        WorldGeneratorVersionEnum version)
    {
        float totalWeight = 0f;
        for (int i = 0; i < biomes.Length; i++) totalWeight += biomes[i].SelectionWeight;
        float threshold = HashToUnitFloat(Hash(worldSeed, region.x, region.y, BiomeSalt, version)) * totalWeight;
        float accumulated = 0f;
        for (int i = 0; i < biomes.Length; i++)
        {
            accumulated += biomes[i].SelectionWeight;
            if (threshold < accumulated) return i;
        }
        return biomes.Length - 1;
    }

    private static int SelectVariantIndex(in DynamicBuffer<FloorVariantElement> variants, int start, int count, float selection)
    {
        float totalWeight = 0f;
        for (int i = 0; i < count; i++) totalWeight += variants[start + i].Weight;
        float threshold = selection * totalWeight;
        float accumulated = 0f;
        for (int i = 0; i < count; i++)
        {
            accumulated += variants[start + i].Weight;
            if (threshold < accumulated) return i;
        }
        return count - 1;
    }

    private static int2 SampleRegion(uint seed, in FloorGenerationSettings settings, float2 worldPosition,
        out int2 neighbor, out float boundaryDistanceInCells)
    {
        float regionSizeInCells = settings.BiomeRegionSizeInChunks * (float)ChunkUtility.ChunkSize;
        if (settings.GeneratorVersion == WorldGeneratorVersionEnum.Grid)
        {
            return SampleLegacyGrid(seed, settings, worldPosition, regionSizeInCells, out neighbor,
                out boundaryDistanceInCells);
        }

        SampleOrganicRegion(seed, worldPosition, regionSizeInCells, settings.BoundaryNoiseScaleInCells,
            settings.BoundaryNoiseAmplitudeInCells, out int2 region, out neighbor, out boundaryDistanceInCells);
        return region;
    }

    // Burst가 연산 순서를 바꿔 중심점이 거의 같은 거리인 곳에서 바닥과 자원이 다른 영역을 고르지 않도록 한다.
    [BurstCompile(FloatMode = FloatMode.Strict)]
    private static void SampleOrganicRegion(uint seed, in float2 worldPosition, float regionSizeInCells,
        float noiseScale, float noiseAmplitude, out int2 nearest, out int2 neighbor, out float boundaryDistanceInCells)
    {
        // 중심점 배치를 청크 축에서 기울이고 월드 좌표를 휘어 보로노이 변의 직선 구간을 나눈다.
        float2 warped = worldPosition + GetBoundaryWarp(seed, worldPosition, noiseScale, noiseAmplitude);
        float2 position = Rotate(warped) / regionSizeInCells;
        int2 origin = (int2)math.floor(position);
        float2 local = math.frac(position) - 0.5f;
        float nearestSq = float.MaxValue;
        float secondSq = float.MaxValue;
        nearest = default;
        neighbor = default;
        float2 nearestCenter = default;
        float2 secondCenter = default;

        // 중심 이동을 간격의 30%로 제한하면 가장 가까운 두 점 모두 3×3 안에 있다.
        // 동률이면 영역 y, x 순으로 먼저 본 점을 유지해 청크 생성 순서의 영향을 받지 않는다.
        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                int2 offset = new int2(x, y);
                int2 region = origin + offset;
                float2 center = offset + RandomOffset(seed, region, RegionCenterSalt) * 0.3f;
                float distanceSq = math.lengthsq(center - local);
                if (distanceSq < nearestSq)
                {
                    secondSq = nearestSq;
                    secondCenter = nearestCenter;
                    neighbor = nearest;
                    nearestSq = distanceSq;
                    nearestCenter = center;
                    nearest = region;
                }
                else if (distanceSq < secondSq)
                {
                    secondSq = distanceSq;
                    secondCenter = center;
                    neighbor = region;
                }
            }
        }

        // 두 중심점의 수직 이등분선까지 거리를 메시와 셀의 전이 추첨이 함께 사용한다.
        boundaryDistanceInCells = (secondSq - nearestSq) * regionSizeInCells /
            (2f * math.distance(nearestCenter, secondCenter));
    }

    private static float2 Rotate(float2 p) =>
        new float2(RotationCos * p.x - RotationSin * p.y, RotationSin * p.x + RotationCos * p.y);

    private static float2 GetBoundaryWarp(uint seed, float2 position, float scale, float amplitude)
    {
        if (amplitude <= 0f) return float2.zero;

        // 큰 굴곡을 따라 작은 굴곡의 위치도 달라진다. 세부 주기는 극단 좌표에서도 정수 격자 범위에 둔다.
        float2 broad = SampleWarpNoise(seed, position / scale, WarpXSalt);
        float2 middleUV = Rotate(position / math.max(2f, scale * 0.45f)) + broad * 0.22f;
        float2 medium = SampleWarpNoise(seed, middleUV, WarpYSalt);
        float2 fineUV = position / math.max(2f, scale * 0.2f) + medium * 0.22f;
        float2 fine = SampleWarpNoise(seed, fineUV, FineWarpSalt);
        // 큰 흐름과 잔결을 따로 감쇠해 두 흐름이 상쇄되는 곳에서도 잔결이 경계를 뒤집지 않게 한다.
        float2 flow = broad + medium;
        flow /= math.sqrt(0.4f + math.lengthsq(flow));
        fine /= math.sqrt(0.4f + math.lengthsq(fine));
        return (flow * 0.65f + fine * 0.35f) * (amplitude * MaxWarpLengthRatio);
    }

    private static float2 SampleWarpNoise(uint seed, float2 position, uint salt)
    {
        int2 origin = (int2)math.floor(position);
        float2 t = math.frac(position);
        t = t * t * (3f - 2f * t);
        float2 bottom = math.lerp(RandomOffset(seed, origin, salt),
            RandomOffset(seed, origin + new int2(1, 0), salt), t.x);
        float2 top = math.lerp(RandomOffset(seed, origin + new int2(0, 1), salt),
            RandomOffset(seed, origin + 1, salt), t.x);
        return math.lerp(bottom, top, t.y);
    }

    private static float2 RandomOffset(uint seed, int2 coordinate, uint salt)
    {
        uint hash = Hash(seed, coordinate.x, coordinate.y, salt, WorldGeneratorVersionEnum.Natural);
        return new float2(hash & 65535u, hash >> 16) * (2f / 65535f) - 1f;
    }

    // 생성 버전 1은 복원 후 처음 방문하는 청크도 저장 시점의 격자와 난수 순서를 따른다.
    private static int2 SampleLegacyGrid(uint seed, in FloorGenerationSettings settings, float2 position,
        float regionSizeInCells, out int2 neighbor, out float boundaryDistanceInCells)
    {
        float2 grid = (position + GetLegacyBoundaryWarp(seed, settings, position)) / regionSizeInCells;
        float2 origin = math.floor(grid);
        float2 fraction = grid - origin;
        float2 distances = math.min(fraction, 1f - fraction) * regionSizeInCells;
        neighbor = (int2)origin;
        if (distances.x <= distances.y)
        {
            neighbor.x += fraction.x < 0.5f ? -1 : 1;
        }
        else
        {
            neighbor.y += fraction.y < 0.5f ? -1 : 1;
        }
        boundaryDistanceInCells = math.cmin(distances);
        return (int2)origin;
    }

    private static float2 GetLegacyBoundaryWarp(uint worldSeed, in FloorGenerationSettings settings, float2 worldPosition)
    {
        if (settings.BoundaryNoiseAmplitudeInCells <= 0f) return float2.zero;
        float2 samplePosition = worldPosition / settings.BoundaryNoiseScaleInCells;
        float x = (SampleValueNoise(worldSeed, samplePosition, WarpXSalt) * 2f - 1f) * settings.BoundaryNoiseAmplitudeInCells;
        float y = (SampleValueNoise(worldSeed, samplePosition, WarpYSalt) * 2f - 1f) * settings.BoundaryNoiseAmplitudeInCells;
        return new float2(x, y);
    }

    private static float SampleValueNoise(uint worldSeed, float2 samplePosition, uint salt)
    {
        int2 minimum = (int2)math.floor(samplePosition);
        float2 fraction = samplePosition - minimum;
        float2 smooth = new float2(SmoothStep(fraction.x), SmoothStep(fraction.y));
        const WorldGeneratorVersionEnum grid = WorldGeneratorVersionEnum.Grid;
        float bottom = math.lerp(HashToUnitFloat(Hash(worldSeed, minimum.x, minimum.y, salt, grid)),
            HashToUnitFloat(Hash(worldSeed, minimum.x + 1, minimum.y, salt, grid)), smooth.x);
        float top = math.lerp(HashToUnitFloat(Hash(worldSeed, minimum.x, minimum.y + 1, salt, grid)),
            HashToUnitFloat(Hash(worldSeed, minimum.x + 1, minimum.y + 1, salt, grid)), smooth.x);
        return math.lerp(bottom, top, smooth.y);
    }

    private static uint Hash(uint worldSeed, int x, int y, uint salt, WorldGeneratorVersionEnum version)
    {
        uint hash = worldSeed == 0 ? 1u : worldSeed;
        hash ^= (uint)x * 0x9E3779B9u;
        // 두 축의 부호가 함께 바뀔 때 같은 위치의 비트가 서로 상쇄되는 대칭을 줄인다.
        uint row = (uint)y * 0x85EBCA6Bu;
        hash ^= version == WorldGeneratorVersionEnum.Grid ? row : (row << 16) | (row >> 16);
        hash ^= salt;
        return WorldGenerationHash.Mix(hash);
    }

    // 선택식의 반올림까지 포함해 해당 행을 뽑는 해시 하위 24비트의 개수를 센다.
    // 마지막 행은 부동소수점 반올림으로 누적합과 같아진 추첨값도 받는다.
    internal static int CountDraws(float start, float end, float totalWeight, bool last)
    {
        int stop = last ? DrawCount : FirstDrawAtOrAbove(end, totalWeight);
        return stop - FirstDrawAtOrAbove(start, totalWeight);
    }

    private static int FirstDrawAtOrAbove(float edge, float totalWeight)
    {
        int low = 0;
        int high = DrawCount;
        while (low < high)
        {
            int middle = (low + high) / 2;
            float threshold = HashToUnitFloat((uint)middle) * totalWeight;
            if (threshold < edge) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static float HashToUnitFloat(uint hash) => (hash & 0x00FFFFFFu) / (float)DrawCount;
    private static float SmoothStep(float value)
    {
        float clamped = math.saturate(value);
        return clamped * clamped * (3f - 2f * clamped);
    }
}
