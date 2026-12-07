using Unity.Entities;

/// <summary>
/// 역할·목적: 특정 제작기의 레시피 선택·해제를 요청하는 일회성 입력이다.
/// 부착 엔티티: 제작기와 별도인 요청 엔티티이며 TargetCrafter로 대상을 참조한다.
/// 설정 적용과 붙여넣기는 BuildingSettingsUtility.Submit으로 접수한다. 완공 시 예정된 레시피는 EndBuilding에 요청으로 공개되어 다음 Command에서 처리한다.
/// 이용: CrafterRecipeCommandSystem(Command)이 대상·레시피를 검사하여 작업 중단·잔여 입력 이관·필터/전용 슬롯/상태를 갱신한다.
/// 처리한 요청은 EndCommand에 삭제한다. 선택에 필요한 설정이 아직 게시되지 않았으면 요청을 유지한다.
/// </summary>
public struct ChangeCrafterRecipeRequest : IRequestComponent
{
    public Entity TargetCrafter;
    public int NewRecipeId;

    public ChangeCrafterRecipeRequest(Entity targetCrafter, int newRecipeId)
    {
        TargetCrafter = targetCrafter;
        NewRecipeId = newRecipeId;
    }
}

/// <summary>입력을 재구성한 제작기 표식. 레시피 Command가 EndCommand에 게시하고 다음 틱에 해제한다.</summary>
public struct CrafterRecipeInputHold : IComponentData
{
}
