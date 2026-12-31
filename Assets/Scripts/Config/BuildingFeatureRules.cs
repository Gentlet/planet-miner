// 설정 생략과 네 경로를 명시적으로 모두 끈 경우를 구분한다.
public struct BuildingItemIOConfig
{
    public bool IsPresent;
    public bool BeltInput;
    public bool DroneInput;
    public bool BeltOutput;
    public bool DroneOutput;
}

internal enum BuildingFeatureConflictEnum
{
    None,
    MultipleWork,
    WorkPower,
    DroneCharging,
    SharedInputStorage,
    UnsupportedCombination,
    ItemTransport
}

// 표 변환과 런타임 검증에서 같은 기능 조합을 판정한다. 수치와 원본 필드 진단은 각 로더가 담당한다.
internal struct BuildingFeatureRules
{
    public bool Mining;
    public bool Crafting;
    public bool Research;
    public bool FluidPump;
    public bool GroundCollection;
    public bool WorkPower;
    public bool DroneCharging;
    public bool ItemStorage;
    public bool DroneStation;
    public bool FuelStorage;
    public bool Underground;
    public bool BeltTransport;
    public bool BeltRouting;
    public bool PowerGrid;
    public bool PowerGeneration;
    public bool FluidFacility;

    public BuildingItemIOConfig ItemIO;

    // 전용 드론 칸은 일반 운반의 상대 창고가 아니다. 연구 입력 잔량은 드론으로 반출할 수 있다.
    public readonly BuildingItemIOConfig SupportedIO => new BuildingItemIOConfig
    {
        IsPresent = true,
        BeltInput = Crafting || Research || ItemStorage || DroneStation || FuelStorage,
        DroneInput = Crafting || Research || ItemStorage || FuelStorage,
        BeltOutput = Mining || Crafting || ItemStorage || DroneStation || FuelStorage,
        DroneOutput = Mining || Crafting || Research || ItemStorage || FuelStorage
    };

    private readonly bool HasValidItemIO()
    {
        if (!ItemIO.IsPresent)
        {
            return !ItemIO.BeltInput && !ItemIO.DroneInput && !ItemIO.BeltOutput && !ItemIO.DroneOutput;
        }
        if (Underground || BeltTransport || BeltRouting || FluidPump || FluidFacility && !Crafting)
        {
            return false;
        }

        var supported = SupportedIO;
        return (!ItemIO.BeltInput || supported.BeltInput) && (!ItemIO.BeltOutput || supported.BeltOutput) &&
            (!ItemIO.DroneInput || supported.DroneInput) && (!ItemIO.DroneOutput || supported.DroneOutput);
    }

    private readonly int WorkCount => (Mining ? 1 : 0) + (Crafting ? 1 : 0) + (Research ? 1 : 0) +
        (FluidPump ? 1 : 0) + (GroundCollection ? 1 : 0);

    public readonly bool HasWork => WorkCount != 0;

    // 동시에 여러 조건을 위반한 팩은 첫 충돌에 해당하는 원본 필드를 표시한다.
    public readonly BuildingFeatureConflictEnum FindConflict()
    {
        if (WorkCount > 1)
        {
            return BuildingFeatureConflictEnum.MultipleWork;
        }
        if (HasWork != WorkPower)
        {
            return BuildingFeatureConflictEnum.WorkPower;
        }
        if (DroneCharging && (HasWork || !DroneStation))
        {
            return BuildingFeatureConflictEnum.DroneCharging;
        }
        if ((Crafting || Research) && (ItemStorage || DroneStation || FuelStorage))
        {
            return BuildingFeatureConflictEnum.SharedInputStorage;
        }
        bool hasFunction = Underground || HasWork || BeltTransport || BeltRouting || ItemStorage ||
            DroneStation || PowerGrid || PowerGeneration || FluidFacility;
        if (!hasFunction || BeltTransport && (HasWork || BeltRouting))
        {
            return BuildingFeatureConflictEnum.UnsupportedCombination;
        }
        return HasValidItemIO() ? BuildingFeatureConflictEnum.None : BuildingFeatureConflictEnum.ItemTransport;
    }
}
