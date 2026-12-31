using System.Collections.Generic;

internal sealed class SavedProduction
{
    public float? MiningProgress;
    public SavedCrafting Crafting;
    public float? RemainingFuelEnergy;
    public float? ActiveFuelCapacity;
    public SavedResearchCycle ResearchCycle;
    public List<SavedStorageSlot> Products;
}

internal sealed class SavedCrafting
{
    public int RecipeId;
    public float Progress;
    public bool IsActive;
    public int NextOutputSlot;
    public CrafterStatusEnum Status;
}

internal sealed class SavedResearch
{
    public int ActiveResearchId;
    public List<SavedResearchProgress> Progress = new();
}

internal sealed class SavedResearchProgress
{
    public int ResearchId;
    public double Progress;
    public bool IsCompleted;
}

internal sealed class SavedResearchCycle
{
    public int ResearchId;
    public float ElapsedTime;
    public bool InputConfigured;
    public List<SavedStorageSlot> Recovery = new();
}

internal sealed class SavedConstructionSite
{
    public string Id;
    public int TargetBuildingId;
    public int[] Origin;
    public DirectionEnum Direction;
    public SavedPlacementStamp Stamp;
    public bool Disabled;
    public bool AwaitingItemClearance;
    public int? PlannedRecipeId;
    public SavedStorageFilter PlannedStorageFilter;
    public List<SavedConstructionMaterial> Materials = new();
}

internal sealed class SavedConstructionMaterial
{
    public int ItemId;
    public int RequiredQuantity;
    public int DeliveredQuantity;
    public int ReservedQuantity;
}
