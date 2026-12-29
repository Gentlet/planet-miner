using Unity.Collections;
using Unity.Entities;

/// <summary>
/// 역할·목적: 레시피가 제작 한 번에 선소비할 품목·개별 실물 수량을 정의한다.
/// 부착 엔티티: RecipeRegistry가 있는 World 단일 설정 엔티티의 재료 버퍼다.
/// 생성: RecipeInitSystem(Initialization)이 RecipeConfigLoader로 로드/검증하여 한 번 게시한다.
/// 이용: CrafterRecipeCommandSystem(Command)이 전용 슬롯을 계산하고 CrafterDecisionSystem(Decision)이 재료 충족을 확인하며 CrafterExecutionSystem(Execution)이 제작 착수 시 해당 수량을 선소비한다.
/// 제거: 제작으로 설정 항목을 소비하지 않는다. 게시 후 World 수명 동안 읽기 전용이며 버퍼 해제는 World가 관리한다.
/// </summary>
[InternalBufferCapacity(0)]
public struct RecipeIngredientElement : IBufferElementData
{
    public ItemIndex ItemType;
    public int Amount;
    public bool IsCatalyst;

    public RecipeIngredientElement(ItemIndex itemType, int amount)
    {
        ItemType = itemType;
        Amount = amount;
        IsCatalyst = false;
    }
}

/// <summary>
/// 역할·목적: 제작 완료 시 생성할 주생산품·부산물의 품목·실물 수량을 정의한다.
/// 부착 엔티티: RecipeRegistry가 있는 World 단일 설정 엔티티의 출력 버퍼다.
/// 생성: RecipeInitSystem(Initialization)이 RecipeConfigLoader로 레시피별 출력 연속 구간을 한 번 게시한다.
/// 이용: CrafterDecisionSystem(Decision)이 출력 여유를 검사하고 CrafterExecutionSystem(Execution)이 ProductResult를 기록한다. IsByproduct=false는 주생산품 식별이다.
/// 제거: 제작 완료로 설정을 소비하지 않는다. 게시 후 World 수명 동안 읽기 전용이며 버퍼 해제는 World가 관리한다.
/// </summary>
[InternalBufferCapacity(0)]
public struct RecipeOutputElement : IBufferElementData
{
    public ItemIndex ItemType;
    public int Amount;
    public bool IsByproduct;

    public RecipeOutputElement(ItemIndex itemType, int amount, bool isByproduct = false)
    {
        ItemType = itemType;
        Amount = amount;
        IsByproduct = isByproduct;
    }
}

/// <summary>
/// 역할·목적: 레시피 ID·제작 시간·조건 플래그와 같은 설정 엔티티의 재료/출력 연속 버퍼 범위를 정의한다.
/// 부착 엔티티: RecipeRegistry가 있는 World 단일 설정 엔티티의 레시피 버퍼다.
/// 생성: RecipeInitSystem(Initialization)이 RecipeConfigLoader로 검증된 범위 시작/개수를 한 번 게시한다.
/// 이용: CrafterRecipeCommandSystem(Command)이 레시피 선택/슬롯에 읽고 CrafterDecisionSystem(Decision)·CrafterExecutionSystem(Execution)이 재료/시간/출력 조건과 생산 결과에 사용한다.
/// 제거: 레시피 선택 변경으로 전역 설정을 수정하거나 소비하지 않는다. 정의 필드는 읽기 전용이며 IsUnlocked만 연구 초기화/완료 Apply가 갱신한다. 설정 엔티티/World 수명을 따른다.
/// </summary>
[InternalBufferCapacity(0)]
public struct RecipeConfigElement : IBufferElementData
{
    public int Id;
    /// <summary>이 레시피를 선택할 수 있는 건물 정의의 ID. 연구 해금과 별도로 검사한다.</summary>
    public int BuildingId;
    /// <summary>연구 초기화가 초기 목록/완료 원본으로 구성하고 완료 Apply가 EndBuilding에 해금한다. Command의 선택 권위다.</summary>
    public bool IsUnlocked;
    public float CraftTime;
    public byte ConditionFlags; // 기본 설정의 예약 필드다. 외부 팩의 재고 조건은 별도 범위에 게시한다.
    internal int CheckStart;
    internal int CheckCount;
    internal float MinimumPowerRatio;
    internal bool WaitForOutputs;
    public int IngredientStart;
    public int IngredientCount;
    public int OutputStart;
    public int OutputCount;
    public FixedList128Bytes<FluidRecipeAmount> FluidIngredients;
    public FixedList128Bytes<FluidRecipeAmount> FluidOutputs;

    public bool CanSelectAt(int buildingId) => IsUnlocked && BuildingId == buildingId;

    public bool TryGetPrimaryOutput(DynamicBuffer<RecipeOutputElement> outputs, out RecipeOutputElement primaryOutput)
    {
        for (int i = 0; i < OutputCount; i++)
        {
            var output = outputs[OutputStart + i];
            if (!output.IsByproduct)
            {
                primaryOutput = output;
                return true;
            }
        }

        if (OutputCount > 0)
        {
            primaryOutput = outputs[OutputStart];
            return true;
        }

        primaryOutput = default;
        return false;
    }
}

/// <summary>
/// 역할·목적: 레시피·재료·출력 설정 버퍼의 World 단일 소유자를 식별한다.
/// 부착 엔티티: RecipeConfigElement/RecipeIngredientElement/RecipeOutputElement를 함께 가진 별도 설정 엔티티다.
/// 생성: RecipeInitSystem(Initialization)이 한 번 게시한다. 사전 등록도 InitializeRecipeRegistry 경계로 수행하며 기존 설정 재게시를 거부한다.
/// 이용: CrafterRecipeCommandSystem(Command), CrafterDecisionSystem(Decision), CrafterExecutionSystem(Execution)이 버퍼와 함께 읽는다.
/// 제거: 초기화 시스템 종료나 제작/레시피 변경으로 소비하지 않는다. 설정과 버퍼 수명은 World에 속하며 실행 중 교체/삭제를 지원하지 않는다.
/// </summary>
public struct RecipeRegistry : IComponentData
{
}
