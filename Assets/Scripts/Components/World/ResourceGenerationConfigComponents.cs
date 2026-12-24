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
    public int FluidId;
    public float Weight;
    public int MinPatchRadius;
    public int MaxPatchRadius;
    public float CellFillChance;
    public int MinAmount;
    public int MaxAmount;
    public FixedString128Bytes AtlasResourcePath;

    public bool IsFluidSource => FluidId > 0;
    public int TileId => IsFluidSource ? FluidId : (int)ResourceType;

    public ResourcePatchSettings Patch => new(Weight, MinPatchRadius, MaxPatchRadius, CellFillChance);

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
        FluidId = 0;
        Weight = weight;
        MinPatchRadius = minPatchRadius;
        MaxPatchRadius = maxPatchRadius;
        CellFillChance = cellFillChance;
        MinAmount = minAmount;
        MaxAmount = maxAmount;
        AtlasResourcePath = default;
    }
}
