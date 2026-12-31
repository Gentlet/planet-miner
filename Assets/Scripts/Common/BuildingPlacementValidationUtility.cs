using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 단일/묶음 배치의 회전 점유·자원 필요·해금·바닥 실물 여부를 검증한다.
/// 입력·출력: 직전 동기화의 공간 인덱스와 후보/설정을 읽고 후보별 승인/거부 값을 쓴다. 월드 상태와 인덱스를 변경하지 않는다.
/// 이용: BuildingPlacementCommandSystem(Command)과 BuildingToolWorld 미리보기가 같은 설정 조회와 검증 규칙을 사용한다.
/// 수명·경계: 묶음 내부 claimedCells와 Command가 전달한 최종 승인 셀을 함께 검사한다. 외부 승인 셀은 읽기만 하며 영속 예약이나 조기 공간 동기화가 아니다.
/// </summary>
[BurstCompile]
public static class BuildingPlacementValidationUtility
{
    internal static PlacementValidationResult ValidateSinglePlacement(
        EntityManager manager,
        in PlacementCandidate candidate,
        in NativeParallelHashMap<int2, BuildingInfo>.ReadOnly buildingMap,
        in NativeParallelHashMap<int2, Entity>.ReadOnly resourceMap,
        in NativeParallelMultiHashMap<int2, Entity>.ReadOnly itemMap,
        in BuildingConfigElement config,
        in NativeParallelHashMap<int2, DirectionEnum> batchRedirects,
        in NativeParallelHashMap<int2, DirectionEnum> approvedRedirects,
        in DynamicBuffer<FluidSourceElement> fluidSources,
        in NativeParallelHashSet<int2> pendingFluidSources = default,
        in DynamicBuffer<InactiveBuildingFootprint> inactive = default)
    {
        if (config.Placement.BootstrapOnly)
        {
            return new PlacementValidationResult(PlacementValidationCode.NotPlayerBuildable);
        }
        if (!config.IsUnlocked)
        {
            return new PlacementValidationResult(PlacementValidationCode.BlockedByResearch);
        }

        if ((uint)candidate.Direction >= (uint)DirectionEnum.Count ||
            (candidate.Direction != DirectionEnum.Up && !config.HasPlacementDirection))
        {
            return new PlacementValidationResult(PlacementValidationCode.InvalidBuildingDirection);
        }

        if (candidate.FootprintSize.x <= 0 || candidate.FootprintSize.y <= 0)
        {
            return new PlacementValidationResult(PlacementValidationCode.InvalidFootprint);
        }
        bool isIntake = config.Fluid.Role == FluidBuildingRole.WaterIntake;
        if (isIntake && (!FluidSourceElement.TryGetFluidId(fluidSources, candidate.OriginPosition, out int sourceFluid) ||
            sourceFluid != config.Fluid.ProducedFluidId))
        {
            return new PlacementValidationResult(PlacementValidationCode.RequiresFluidSource);
        }

        int2 effectiveSize = BuildingFootprintUtility.GetEffectiveSize(candidate.FootprintSize, candidate.Direction);
        if ((long)candidate.OriginPosition.x + effectiveSize.x - 1 > int.MaxValue ||
            (long)candidate.OriginPosition.y + effectiveSize.y - 1 > int.MaxValue)
        {
            return new PlacementValidationResult(PlacementValidationCode.InvalidFootprint);
        }

        if (InactiveBuildingFootprint.TryFind(inactive, candidate.OriginPosition, effectiveSize, out var blocked))
        {
            return new PlacementValidationResult(blocked.IsSite
                ? PlacementValidationCode.BlockedByConstructionSite
                : PlacementValidationCode.BlockedByBuilding);
        }

        bool hasResource = false;
        bool hasGroundItems = false;
        Entity beltToRedirect = Entity.Null;
        BuildingInfo originBuilding = default;
        // 방향 변경은 기존 벨트의 원점에서 실행하므로 같은 원점의 회전 점유를 검사한다.
        if (config.BeltTransport.IsPresent &&
            buildingMap.TryGetValue(candidate.OriginPosition, out originBuilding) &&
            manager.HasComponent<BeltComponent>(originBuilding.Entity) && originBuilding.BuildingId == candidate.BuildingId &&
            math.all(originBuilding.OriginPosition == candidate.OriginPosition))
        {
            beltToRedirect = originBuilding.Entity;
        }

        for (int y = 0; y < effectiveSize.y; y++)
        {
            for (int x = 0; x < effectiveSize.x; x++)
            {
                int2 cell = candidate.OriginPosition + new int2(x, y);
                if (!isIntake && (FluidSourceElement.TryGetFluidId(fluidSources, cell, out _) ||
                    pendingFluidSources.IsCreated && pendingFluidSources.Contains(cell)))
                {
                    return new PlacementValidationResult(PlacementValidationCode.ReservedForFluidIntake);
                }

                // 1. 기존 건물 및 공사 현장 점유 검사
                if (buildingMap.TryGetValue(cell, out var existingBuilding) &&
                    (beltToRedirect == Entity.Null || existingBuilding.Entity != beltToRedirect))
                {
                    if (manager.HasComponent<ConstructionSite>(existingBuilding.Entity) ||
                        existingBuilding.BuildingId == 0 && !manager.Exists(existingBuilding.Entity))
                    {
                        return new PlacementValidationResult(PlacementValidationCode.BlockedByConstructionSite);
                    }
                    return new PlacementValidationResult(PlacementValidationCode.BlockedByBuilding);
                }

                // 공통 인덱스에는 수원도 들어 있으므로 작업 준비와 같은 조건으로 남아 있는 허용 광맥을 찾는다.
                if (config.Mining.IsPresent && !hasResource && resourceMap.TryGetValue(cell, out Entity resource) &&
                    config.MiningTargets.CanMine(manager.GetComponentData<ResourceNode>(resource)))
                {
                    hasResource = true;
                }

                // 3. 바닥 월드 아이템 검사 (배치를 차단하지는 않고 회수 대기 플래그에 활용)
                if (itemMap.ContainsKey(cell))
                {
                    hasGroundItems = true;
                }
            }
        }

        // 다른 점유 칸의 충돌까지 검사한 뒤 채굴 가능 여부를 판정한다.
        if (config.Mining.IsPresent && !hasResource)
        {
            return new PlacementValidationResult(PlacementValidationCode.RequiresResourceNode);
        }

        if (beltToRedirect != Entity.Null)
        {
            if (manager.GetComponentData<Direction>(beltToRedirect).dir != candidate.Direction &&
                !HasSafeBeltRedirect(manager, candidate, buildingMap, itemMap, batchRedirects, approvedRedirects))
            {
                return new PlacementValidationResult(PlacementValidationCode.InsufficientBeltSpacing);
            }
            return new PlacementValidationResult(PlacementValidationCode.BeltUpgradeAllowed, hasGroundItems);
        }

        return new PlacementValidationResult(PlacementValidationCode.Success, hasGroundItems);
    }

    private static bool HasSafeBeltRedirect(EntityManager manager, in PlacementCandidate candidate,
        in NativeParallelHashMap<int2, BuildingInfo>.ReadOnly buildings,
        in NativeParallelMultiHashMap<int2, Entity>.ReadOnly items,
        in NativeParallelHashMap<int2, DirectionEnum> batchRedirects,
        in NativeParallelHashMap<int2, DirectionEnum> approvedRedirects)
    {
        int2 origin = candidate.OriginPosition;
        DirectionEnum exit = candidate.Direction;
        if (items.TryGetFirstValue(origin, out Entity item, out var iterator))
        {
            do
            {
                if (manager.HasComponent<BeltMovementState>(item) && manager.IsComponentEnabled<BeltMovementState>(item))
                {
                    var movement = manager.GetComponentData<BeltMovementState>(item);
                    // 중심에 닿기 전에 실제 입구를 출구로 바꾸면 진행도는 그대로인데 실물 위치가 반대쪽으로 튄다.
                    if (movement.Progress < 0.5f && BeltPathUtility.IsHeadOn(movement.EntryDirection, exit))
                    {
                        return false;
                    }
                }
            } while (items.TryGetNextValue(out item, ref iterator));
        }

        int2 next = origin + exit.ToInt2();
        if (TryGetPhysicalBeltDirection(manager, next, buildings, batchRedirects, approvedRedirects, out var nextExit, out _) &&
            !HasRedirectSpacing(manager, items, origin, next, exit, BeltPathUtility.IsHeadOn(exit, nextExit)))
        {
            return false;
        }

        // 반대편 벨트가 이 셀을 향하고 있으면 회전으로 막혔던 입구가 열릴 수 있다.
        for (int i = 0; i < (int)DirectionEnum.Count; i++)
        {
            var approach = (DirectionEnum)i;
            int2 source = origin - approach.ToInt2();
            if (source.Equals(next) ||
                !TryGetPhysicalBeltDirection(manager, source, buildings, batchRedirects, approvedRedirects, out var sourceExit, out var inactive) ||
                inactive || sourceExit != approach)
            {
                continue;
            }
            if (!HasRedirectSpacing(manager, items, source, origin, approach, headOn: false))
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryGetPhysicalBeltDirection(EntityManager manager, int2 cell,
        in NativeParallelHashMap<int2, BuildingInfo>.ReadOnly buildings,
        in NativeParallelHashMap<int2, DirectionEnum> batchRedirects,
        in NativeParallelHashMap<int2, DirectionEnum> approvedRedirects, out DirectionEnum direction, out bool inactive)
    {
        direction = default;
        inactive = false;
        if (!buildings.TryGetValue(cell, out var building) || !building.OriginPosition.Equals(cell) ||
            !manager.HasComponent<BeltComponent>(building.Entity))
        {
            return false;
        }
        inactive = manager.HasComponent<Disabled>(building.Entity);
        if (inactive && !manager.HasComponent<UndergroundEndpoint>(building.Entity))
        {
            return false;
        }
        if (!batchRedirects.TryGetValue(cell, out direction) &&
            !(approvedRedirects.IsCreated && approvedRedirects.TryGetValue(cell, out direction)))
        {
            direction = manager.GetComponentData<Direction>(building.Entity).dir;
        }
        return true;
    }

    // 방향 변경은 실물 진행도를 보존하므로 새 출구/입구에 이미 있는 아이템 사이의 간격을 승인 전에 확인한다.
    private static bool HasRedirectSpacing(EntityManager manager, in NativeParallelMultiHashMap<int2, Entity>.ReadOnly items,
        int2 origin, int2 next, DirectionEnum inbound, bool headOn)
    {
        if (!items.TryGetFirstValue(origin, out Entity item, out var sourceIterator) ||
            !items.TryGetFirstValue(next, out Entity ahead, out var targetIterator))
        {
            return true;
        }
        float maxSourceProgress = float.NegativeInfinity;
        do
        {
            if (manager.HasComponent<BeltMovementState>(item) && manager.IsComponentEnabled<BeltMovementState>(item))
            {
                maxSourceProgress = math.max(maxSourceProgress, manager.GetComponentData<BeltMovementState>(item).Progress);
            }
        } while (items.TryGetNextValue(out item, ref sourceIterator));
        do
        {
            if (manager.HasComponent<BeltMovementState>(ahead) && manager.IsComponentEnabled<BeltMovementState>(ahead))
            {
                var movement = manager.GetComponentData<BeltMovementState>(ahead);
                bool onThisEntry = movement.Progress >= 0.5f ||
                    movement.EntryDirection == DirectionEnum.Count || movement.EntryDirection == inbound;
                if (headOn || onThisEntry)
                {
                    bool spacingIsValid = headOn
                        ? BeltPathUtility.HasHeadOnSpacing(maxSourceProgress, movement.Progress)
                        : BeltEntryUtility.HasBoundarySpacing(maxSourceProgress, movement.Progress);
                    if (!spacingIsValid)
                    {
                        return false;
                    }
                }
            }
        } while (items.TryGetNextValue(out ahead, ref targetIterator));
        return true;
    }

    /// <summary>
    /// ID로 해석한 건물 정의와 현재 점유를 기준으로 묶음 배치를 검증한다.
    /// </summary>
    public static void ValidateBatchPlacement(
        EntityManager manager,
        NativeArray<PlacementCandidate> candidates,
        PlacementFlags flags,
        in NativeParallelHashMap<int2, BuildingInfo>.ReadOnly buildingMap,
        in NativeParallelHashMap<int2, Entity>.ReadOnly resourceMap,
        in NativeParallelMultiHashMap<int2, Entity>.ReadOnly itemMap,
        NativeArray<PlacementValidationResult> results,
        in NativeArray<BuildingConfigElement> configs,
        Allocator allocator = Allocator.Temp,
        NativeParallelHashSet<int2> approvedCells = default,
        NativeArray<PlacementValidationCode> settingsRejections = default,
        NativeParallelHashMap<int2, DirectionEnum> approvedRedirects = default,
        System.Collections.Generic.List<UndergroundSegment> approvedTunnels = null,
        NativeParallelHashSet<int2> pendingFluidSources = default)
    {
        var claimedCells = new NativeParallelHashSet<int2>(math.max(16, candidates.Length * 4), allocator);
        // 같은 묶음에서 먼저 승인한 방향도 후속 후보의 인접 경계가 된다.
        using var batchRedirects = new NativeParallelHashMap<int2, DirectionEnum>(candidates.Length, allocator);
        System.Collections.Generic.List<UndergroundSegment> tunnels = null;
        bool anyFailed = false;
        using var fluidSourceQuery = manager.CreateEntityQuery(ComponentType.ReadOnly<FluidSourceElement>());
        fluidSourceQuery.TryGetSingletonBuffer<FluidSourceElement>(out var fluidSources, true);
        using var inactiveQuery = manager.CreateEntityQuery(ComponentType.ReadOnly<InactiveBuildingFootprint>());
        inactiveQuery.TryGetSingletonBuffer<InactiveBuildingFootprint>(out var inactive, true);

        for (int i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            if (!BuildingConfigLookupUtility.TryGetConfig(configs, candidate.BuildingId, out var config))
            {
                results[i] = new PlacementValidationResult(PlacementValidationCode.UnknownBuildingId);
                anyFailed = true;
                continue;
            }
            if (config.Underground.Kind != UndergroundTransportKind.None)
            {
                bool valid = UndergroundPlacementUtility.TryGetSegment(candidates, i, config.Underground, flags, out var segment);
                if (valid && candidate.IsEntrance)
                {
                    tunnels ??= UndergroundPlacementUtility.ReadSegments(manager, approvedTunnels);
                    valid = UndergroundPlacementUtility.TryClaimSegment(tunnels, segment);
                }
                if (!valid)
                {
                    results[i] = new PlacementValidationResult(PlacementValidationCode.InvalidUndergroundPair);
                    anyFailed = true;
                    continue;
                }
            }
            else if (candidate.PartnerIndexPlusOne != 0)
            {
                results[i] = new PlacementValidationResult(PlacementValidationCode.InvalidUndergroundPair);
                anyFailed = true;
                continue;
            }
            if (settingsRejections.IsCreated && settingsRejections[i] != PlacementValidationCode.Success)
            {
                results[i] = new PlacementValidationResult(settingsRejections[i]);
                anyFailed = true;
                continue;
            }
            // 전달 크기는 미리보기의 설정 스냅샷이다. 설정과 다르면 어떤 셀도 승인하거나 선점하지 않는다.
            if (config.IsUnlocked && !math.all(candidate.FootprintSize == config.Footprint))
            {
                results[i] = new PlacementValidationResult(PlacementValidationCode.InvalidFootprint);
                anyFailed = true;
                continue;
            }

            var singleResult = ValidateSinglePlacement(
                manager,
                candidate,
                buildingMap,
                resourceMap,
                itemMap,
                config,
                batchRedirects,
                approvedRedirects,
                fluidSources,
                pendingFluidSources,
                inactive);

            if (!singleResult.IsValid)
            {
                results[i] = singleResult;
                anyFailed = true;
                continue;
            }

            int2 effectiveSize = BuildingFootprintUtility.GetEffectiveSize(candidate.FootprintSize, candidate.Direction);
            bool internallyConflict = false;

            for (int y = 0; y < effectiveSize.y && !internallyConflict; y++)
            {
                for (int x = 0; x < effectiveSize.x; x++)
                {
                    int2 cell = candidate.OriginPosition + new int2(x, y);
                    if (claimedCells.Contains(cell) ||
                        (approvedCells.IsCreated && approvedCells.Contains(cell)))
                    {
                        internallyConflict = true;
                        break;
                    }
                }
            }

            if (internallyConflict)
            {
                results[i] = new PlacementValidationResult(PlacementValidationCode.BlockedByConstructionSite);
                anyFailed = true;
                continue;
            }

            for (int y = 0; y < effectiveSize.y; y++)
            {
                for (int x = 0; x < effectiveSize.x; x++)
                {
                    claimedCells.Add(candidate.OriginPosition + new int2(x, y));
                }
            }

            if (singleResult.Code == PlacementValidationCode.BeltUpgradeAllowed)
            {
                batchRedirects.Add(candidate.OriginPosition, candidate.Direction);
            }
            results[i] = singleResult;
        }

        claimedCells.Dispose();

        bool allowPartial = (flags & PlacementFlags.AllowPartialPlacement) != 0;
        if (!allowPartial && anyFailed)
        {
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i].IsValid)
                {
                    results[i] = new PlacementValidationResult(PlacementValidationCode.BatchAllOrNothingRolledBack);
                }
            }
        }
    }

    /// <summary>Command가 최종 승인해 ECB에 기록하는 후보의 회전 셀을 등록한다. Strict로 거부한 후보에는 호출하지 않는다.</summary>
    public static void ClaimApprovedPlacement(
        in PlacementCandidate candidate,
        NativeParallelHashSet<int2> approvedCells)
    {
        int2 effectiveSize = BuildingFootprintUtility.GetEffectiveSize(candidate.FootprintSize, candidate.Direction);
        for (int y = 0; y < effectiveSize.y; y++)
        {
            for (int x = 0; x < effectiveSize.x; x++)
            {
                approvedCells.Add(candidate.OriginPosition + new int2(x, y));
            }
        }
    }
}
