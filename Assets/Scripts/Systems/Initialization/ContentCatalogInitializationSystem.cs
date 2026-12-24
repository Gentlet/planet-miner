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

    internal bool HasDeposits
    {
        get
        {
            foreach (var item in Items)
            {
                if (item.Deposit.HasValue) return true;
            }
            foreach (var fluid in Fluids)
            {
                if (fluid.Source.HasValue) return true;
            }
            return false;
        }
    }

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
            throw new InvalidOperationException("팩 광맥/유체원과 사전 등록 월드 생성 설정을 함께 사용할 수 없습니다.");
        }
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
            var content = LocalContentLoader.LoadSelected(read, selected());
            if (content.Packs != null)
            {
                using var registries = EntityManager.CreateEntityQuery(new EntityQueryDesc
                {
                    Any = new[] { ComponentType.ReadOnly<RecipeRegistry>(), ComponentType.ReadOnly<ResearchRegistry>() }
                });
                if (!registries.IsEmptyIgnoreFilter)
                {
                    throw new InvalidOperationException("팩과 사전 등록 레시피/연구를 함께 사용할 수 없습니다.");
                }
            }
            // 사전 등록 품목이 같은 번호를 다른 품목으로 해석하면 뒤의 레시피와 저장 복원도 달라진다.
            if (ItemConfigInitSystem.ReadRegisteredItemIds(EntityManager, content.Catalog).Count > 0 && content.Items.Count != 0)
            {
                throw new InvalidOperationException("팩 품목과 사전 등록 품목을 함께 사용할 수 없습니다.");
            }
            if (content.Fluids.Count != 0)
            {
                using var registered = EntityManager.CreateEntityQuery(typeof(FluidConfig));
                if (!registered.IsEmptyIgnoreFilter)
                {
                    throw new InvalidOperationException("팩 유체와 사전 등록 유체 설정을 함께 사용할 수 없습니다.");
                }
            }
            if (content.Buildings != null)
            {
                using var existing = EntityManager.CreateEntityQuery(typeof(BuildingConfig));
                if (!existing.IsEmptyIgnoreFilter)
                {
                    throw new InvalidOperationException("팩 건물과 사전 등록 건물을 함께 사용할 수 없습니다.");
                }
            }
            foreach (var item in content.Items)
            {
                if (item.Deposit.HasValue)
                {
                    RejectPreRegisteredGeneration();
                    break;
                }
            }
            foreach (var fluid in content.Fluids)
            {
                if (fluid.Source.HasValue)
                {
                    RejectPreRegisteredGeneration();
                    break;
                }
            }
            Visuals = PackVisuals.Load(content);
            _content = content;
        }
        catch (Exception error)
        {
            FailureReason = error.Message.Replace("<", "＜");
            SimulationFailureUtility.RecordInitializationFailure(EntityManager,
                $"[ContentCatalogInitializationSystem] {error.Message} Game simulation stopped.",
                "Content catalog initialization failed.");
        }
    }
}
