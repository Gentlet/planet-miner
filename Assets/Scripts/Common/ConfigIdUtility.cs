/// <summary>설정 ID의 카테고리와 비영 일련번호를 판정한다.</summary>
public static class ConfigIdUtility
{
    public const int BuildingCategory = 110;
    public const int ItemCategory = 120;
    public const int RecipeCategory = 130;
    public const int ResearchCategory = 140;
    public const int FloorBiomeCategory = 150;
    public const int FluidCategory = 160;
    public const int GoalCategory = 170;
    public const int CategoryStride = 100000;

    public static bool IsInCategory(int id, int category)
    {
        return id / CategoryStride == category && GetSequence(id) != 0;
    }

    public static int GetSequence(int id) => id % CategoryStride;
}
