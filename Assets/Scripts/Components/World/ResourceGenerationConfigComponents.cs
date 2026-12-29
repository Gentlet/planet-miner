using Unity.Entities;
using Unity.Collections;

/// <summary>후보 청크마다 광맥과 수원에 같은 반경과 셀 선택 규칙을 적용하는 값이다.</summary>
public struct ResourcePatchSettings
{
    public float Weight;
    public int MinRadius;
    public int MaxRadius;
    public float CellFillChance;

    public bool IsEnabled => Weight > 0f && CellFillChance > 0f;

    public ResourcePatchSettings(float weight, int minRadius, int maxRadius, float cellFillChance)
    {
        Weight = weight;
        MinRadius = minRadius;
        MaxRadius = maxRadius;
        CellFillChance = cellFillChance;
    }
}

/// <summary>
/// 역할·목적: 자원 품목별 생성 가중치·광맥 반경·셀 채움 확률·매장량 범위를 정의한다.
/// 부착 엔티티: ResourceGenerationSettings가 있는 World 설정 엔티티의 버퍼다.
/// 생성: WorldGenerationConfigLoadSystem(Initialization)이 WorldGenerationConfigLoader로 검증하여 게시한다.
/// 이용: ResourceGenerationCommandSystem(Command)이 청크별 자원 후보/수량을 샘플링하고 PrefabDatabaseInitializationSystem(Initialization)이 필수 자원 프리팹 품목을 검증한다.
/// 제거: 자원 생성으로 설정 항목을 소비하지 않는다. 버퍼는 설정 엔티티/World 수명을 따른다.
/// </summary>
public struct ResourceGenerationConfigElement : IBufferElementData
{
    public ItemIndex ResourceType;
    // 기본 광물은 0이며 기존 품목 번호를 사용한다. 팩 광물은 영구 키에서 계산한 시드 값을 사용한다.
    public uint PackSeed;
    // 0은 기존 패치 추첨을 유지한다. 양수는 바이옴 순서별 가중치 구간의 시작 위치 + 1이다.
    public int BiomeWeightOffset;
    // 셀별 바이옴을 확인하기 전에 광맥 전체를 건너뛸 수 있는 추첨 상한이다.
    public float MaxBiomeWeight;
    public int FluidId;
    // Natural에서 호수 모양과 같은 유체의 2×2 점유 검사를 적용한다. 팩 유체원은 원형을 유지한다.
    public bool IsLake;
    public float Weight;
    public int MinPatchRadius;
    public int MaxPatchRadius;
    public float CellFillChance;
    public int MinAmount;
    public int MaxAmount;
    public FixedString128Bytes AtlasResourcePath;

    public bool IsFluidSource => FluidId > 0;
    public int TileId => IsFluidSource ? FluidId : (int)ResourceType;

    public ResourcePatchSettings Patch => new(BiomeWeightOffset > 0 ? MaxBiomeWeight : Weight, MinPatchRadius, MaxPatchRadius, CellFillChance);

    public ResourceGenerationConfigElement(
        ItemIndex resourceType,
        float weight,
        int minPatchRadius,
        int maxPatchRadius,
        float cellFillChance,
        int minAmount,
        int maxAmount)
    {
        ResourceType = resourceType;
        PackSeed = 0;
        BiomeWeightOffset = 0;
        MaxBiomeWeight = 0f;
        FluidId = 0;
        IsLake = false;
        Weight = weight;
        MinPatchRadius = minPatchRadius;
        MaxPatchRadius = maxPatchRadius;
        CellFillChance = cellFillChance;
        MinAmount = minAmount;
        MaxAmount = maxAmount;
        AtlasResourcePath = default;
    }
}

/// <summary>World 초기화에서 확정하고 자원 Command가 읽는 자원별 바이옴 가중치 구간이다.</summary>
public struct BiomeResourceWeightElement : IBufferElementData
{
    public float Weight;
}
