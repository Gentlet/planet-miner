using System;
using Unity.Entities;
using PlanetMiner.Config;

/// <summary>기본 World와 복원 후보가 각각 소유한다. 검증이 끝난 표만 설정 초기화 전에 한 번 공개한다.</summary>
[UpdateInGroup(typeof(InitializationSystemGroup), OrderFirst = true)]
public partial class ContentCatalogInitializationSystem : SystemBase
{
    private WorldContent _content;
    internal ContentCatalog Catalog => _content?.Catalog;
    internal ContentPackSet Packs => _content?.Packs;
    internal System.Collections.Generic.IReadOnlyList<PackItem> Items => _content?.Items ?? Array.Empty<PackItem>();
    internal PackItem FindItem(ItemIndex item)
    {
        int offset = item.Value - ItemIndex.BuiltInCount - 1;
        return (uint)offset < (uint)Items.Count ? Items[offset] : null;
    }

    internal System.Collections.Generic.IReadOnlyList<PackFluid> Fluids => _content?.Fluids ?? Array.Empty<PackFluid>();
    internal PackBiomes Biomes => _content?.Biomes;
    internal PackGoals Goals => _content?.Goals;
    internal System.Collections.Generic.IReadOnlyList<string> Warnings => _content?.Warnings ?? Array.Empty<string>();
    internal PackBuildings Buildings => _content?.Buildings;
    internal PackVisuals Visuals { get; private set; }

    protected override void OnDestroy()
    {
        Visuals?.Dispose();
    }

    internal RecipeConfigData Recipes => _content?.Recipes;
    internal ResearchConfigData Research => _content?.Research;
    internal string FailureReason { get; private set; }

    internal void RejectVisuals(string reason)
    {
        FailureReason = reason.Replace("<", "＜");
        Visuals?.Dispose();
        Visuals = null;
    }

    internal bool HasDeposits => _content?.HasDeposits == true;

    internal int ResourceTemplate(in ResourceGenerationConfigElement requirement)
    {
        if (requirement.IsFluidSource)
        {
            foreach (var fluid in Fluids)
            {
                if (fluid.Definition.FluidId == requirement.FluidId && fluid.Source.HasValue)
                {
                    return fluid.SourceTemplate;
                }
            }
        }
        var item = FindItem(requirement.ResourceType);
        return item?.Deposit != null ? item.Template.Value : requirement.TileId;
    }

    private void RejectPreRegisteredGeneration()
    {
        using var existing = EntityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        if (!existing.IsEmptyIgnoreFilter)
        {
            throw new InvalidOperationException("팩 광맥/유체원/바이옴과 사전 등록 월드 생성 설정을 함께 사용할 수 없습니다.");
        }
    }

    private PackRegistration ReadRegisteredSettings(ContentCatalog catalog)
    {
        using var registries = EntityManager.CreateEntityQuery(new EntityQueryDesc
        {
            Any = new[] { ComponentType.ReadOnly<RecipeRegistry>(), ComponentType.ReadOnly<ResearchRegistry>() }
        });
        if (!registries.IsEmptyIgnoreFilter)
        {
            throw new InvalidOperationException("팩과 사전 등록 레시피/연구를 함께 사용할 수 없습니다.");
        }
        var registered = new PackRegistration();
        ItemConfigInitSystem.ReadRegisteredItemIds(EntityManager, catalog, registered.ItemStacks);
        using var fluids = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<FluidConfig>());
        if (!fluids.IsEmptyIgnoreFilter)
        {
            var entity = fluids.GetSingletonEntity();
            if (!FluidConfigLoader.IsPublishedConfigValid(EntityManager, entity))
            {
                throw new InvalidOperationException("사전 등록 유체 설정이 올바르지 않습니다.");
            }
            registered.Fluids = EntityManager.GetBuffer<FluidDefinitionElement>(entity, true).AsNativeArray().ToArray();
        }
        using var buildings = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<BuildingConfig>());
        if (!buildings.IsEmptyIgnoreFilter)
        {
            if (!BuildingConfigLoader.TryReadRegisteredBuildings(EntityManager, buildings.GetSingletonEntity(), out var configs))
            {
                throw new InvalidOperationException("사전 등록 건물의 정의와 건설 재료를 확인하세요.");
            }
            registered.Buildings = configs;
        }
        return registered;
    }

    protected override void OnUpdate()
    {
        InitializeSelected(ContentCatalogLoader.ReadResource, () => ModSelection.Current().Enabled);
    }

    internal void Initialize(Func<string, string> read, string directory = null) =>
        InitializeSelected(read, () => ModSource.Local(directory));

    internal void InitializeSelected(Func<string, string> read, Func<System.Collections.Generic.IEnumerable<ModSource>> selected)
    {
        // 초기화는 한 번만 시도하며 실패한 World는 표 없이 Fatal 상태를 유지한다.
        Enabled = false;
        if (Catalog != null || SimulationFailureUtility.HasFatalError(EntityManager))
        {
            return;
        }

        try
        {
            PackRegistration registered = null;
            var content = LocalContentLoader.LoadSelected(read, selected(), catalog =>
                registered = ReadRegisteredSettings(catalog));
            if (registered == null)
            {
                ItemConfigInitSystem.ReadRegisteredItemIds(EntityManager, content.Catalog);
            }
            else
            {
                // 기본 레시피를 포함한 최종 표도 실제 게시자가 쓸 스택과 제작 건물에 대조한다.
                if (registered.ItemStacks.Count != 0) RecipeConfigLoader.ValidateItemSlots(EntityManager, content.Recipes);
                if (registered.Buildings != null) RecipeConfigLoader.ValidateCraftingBuildings(EntityManager, content.Recipes);
                if (registered.Fluids != null) RecipeConfigLoader.ValidateFluidReferences(EntityManager, content.Recipes);
            }
            if (content.Biomes != null || content.HasDeposits)
            {
                RejectPreRegisteredGeneration();
            }
            Visuals = PackVisuals.Load(content);
            ModGoalBoard.Create(EntityManager, content.Goals);
            _content = content;
        }
        catch (Exception error)
        {
            RejectVisuals(error.Message);
            SimulationFailureUtility.RecordInitializationFailure(EntityManager,
                $"[ContentCatalogInitializationSystem] {error.Message} Game simulation stopped.",
                "Content catalog initialization failed.");
        }
    }
}
