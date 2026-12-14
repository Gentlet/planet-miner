using Unity.Entities;

/// <summary>EndSimulation에서 공개한 공급 중단만 읽고, 재개는 기존 명시 생성 요청으로 접수한다.</summary>
internal static class ConstructionSupplyUi
{
    internal static bool IsBlocked(EntityManager manager, Entity site, ItemTypeEnum item)
    {
        if (!NeedsMaterial(manager, site, item))
        {
            return false;
        }

        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneTaskGenerationBlockElement>());
        if (!query.TryGetSingletonBuffer<DroneTaskGenerationBlockElement>(out var blocks, true))
        {
            return false;
        }

        var key = DroneTaskGenerationKey.From(DroneLogisticsTaskKindEnum.ConstructionSupply, site, item);
        foreach (var block in blocks)
        {
            if (block.Key.Equals(key))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool TryFindBlockedSite(EntityManager manager, out Entity site)
    {
        site = Entity.Null;
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneTaskGenerationBlockElement>());
        if (!query.TryGetSingletonBuffer<DroneTaskGenerationBlockElement>(out var blocks, true))
        {
            return false;
        }

        foreach (var block in blocks)
        {
            var key = block.Key;
            if (key.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply && NeedsMaterial(manager, key.Target, key.ItemType))
            {
                site = key.Target;
                return true;
            }
        }
        return false;
    }

    private static bool NeedsMaterial(EntityManager manager, Entity site, ItemTypeEnum item)
    {
        if (!DroneSchedulingUtility.IsSite(manager, site))
        {
            return false;
        }
        foreach (var material in manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true))
        {
            if (material.ItemType == item && !material.IsSatisfied)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsResumePending(EntityManager manager, Entity site, ItemTypeEnum item)
    {
        // 같은 틱에 다른 현장을 거쳐 돌아와도 이미 접수된 재개를 중복 제출하지 않는다.
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneTaskRequest>());
        using var requests = query.ToComponentDataArray<DroneTaskRequest>(Unity.Collections.Allocator.Temp);
        foreach (var request in requests)
        {
            if (request.Operation == DroneTaskRequestOperationEnum.Create &&
                request.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply &&
                request.Target == site && request.ItemType == item)
            {
                return true;
            }
        }
        return false;
    }

    internal static Entity RequestResume(EntityManager manager, Entity site, ItemTypeEnum item)
    {
        if (!IsBlocked(manager, site, item) || IsResumePending(manager, site, item))
        {
            return Entity.Null;
        }
        return DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.ConstructionSupply, site, item);
    }
}
