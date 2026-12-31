using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

public sealed partial class BuildingInfoController
{
    private readonly Dictionary<ItemIndex, int> _itemStackLimits = new();
    private readonly Dictionary<ItemIndex, int> _beltItems = new();
    internal string CurrentRecipeName { get; private set; }

    private void CompleteSection(string name, string title)
    {
        if (_text.Length == 0)
        {
            return;
        }

        Sections.Add((name, title, _text.ToString().TrimEnd()));
        _text.Clear();
    }

    private static bool TryReadBuildingConfig(EntityManager manager, int buildingId, out BuildingConfigElement config)
    {
        config = default;
        if (buildingId <= 0)
        {
            return false;
        }

        using var definitions = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        return definitions.HasSingleton<BuildingConfig>() &&
            BuildingConfigLookupUtility.TryGetConfig(manager.GetBuffer<BuildingConfigElement>(definitions.GetSingletonEntity(), true),
                buildingId, out config);
    }

    private static string ReadBuildingName(in BuildingConfigElement config, bool site = false) =>
        PlanetMinerUiNames.Building(config.DisplayName.ToString(), site ? "공사 현장" : "건물");

    private static string DescribeBuilding(EntityManager manager, Entity building)
    {
        if (!manager.Exists(building))
        {
            return "대상 없음";
        }

        bool site = manager.HasComponent<ConstructionSite>(building);
        if (!site && !manager.HasComponent<BuildingIdentity>(building))
        {
            return manager.HasComponent<ItemIdentity>(building)
                ? BuildingInfoItemCatalog.GetName(manager.GetComponentData<ItemIdentity>(building).Type) : "지정 지점";
        }

        if (!manager.HasComponent<GridPosition>(building))
        {
            return "시설";
        }

        int id = site ? manager.GetComponentData<ConstructionSite>(building).TargetBuildingId :
            manager.GetComponentData<BuildingIdentity>(building).BuildingId;
        TryReadBuildingConfig(manager, id, out var config);
        int2 position = manager.GetComponentData<GridPosition>(building).Value;
        return $"{ReadBuildingName(config, site)} ({position.x}, {position.y})";
    }

    private void ReadConstructionSite(EntityManager manager, Entity site)
    {
        var state = manager.GetComponentData<ConstructionSite>(site);
        CanCancelConstruction = CanChangeConstructionSite(manager, site);
        if (manager.HasBuffer<ConstructionMaterialRequirementElement>(site))
        {
            long required = 0;
            long delivered = 0;
            bool cancelled = (state.Flags & ConstructionSiteFlags.Cancelled) != 0;
            bool waitingForClearance = (state.Flags & ConstructionSiteFlags.AwaitingItemClearance) != 0;
            if (cancelled)
            {
                _text.AppendLine("취소 처리 중");
            }
            else if (waitingForClearance)
            {
                _text.AppendLine("바닥 아이템 회수 대기");
            }
            foreach (var material in manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true))
            {
                required += material.RequiredQuantity;
                delivered += Math.Min(material.DeliveredQuantity, material.RequiredQuantity);
                if (!cancelled && !material.IsSatisfied)
                {
                    string name = BuildingInfoItemCatalog.GetName(material.ItemType);
                    if (ConstructionSupplyUi.IsBlocked(manager, site, material.ItemType))
                    {
                        StoppedSupplies.Add(material.ItemType);
                        _text.AppendLine($"{name} 공급 중단됨");
                    }
                    else if (!waitingForClearance)
                    {
                        _text.AppendLine(material.ReservedQuantity > 0
                            ? $"{name} 공급 예약 {material.ReservedQuantity}개"
                            : $"{name} 드론 배정 대기");
                    }
                }
                ConstructionMaterials.Add(new BuildingInfoSlot(material.ItemType, material.DeliveredQuantity,
                    reservedQuantity: material.ReservedQuantity, requiredQuantity: material.RequiredQuantity));
            }

            ConstructionProgress = required > 0 ? (float)((double)delivered / required) : null;
            if (!cancelled && !waitingForClearance && delivered >= required)
            {
                _text.AppendLine("완공 처리 대기");
            }
        }
        if (manager.HasComponent<PlannedBuildingSettings>(site))
        {
            var planned = manager.GetComponentData<PlannedBuildingSettings>(site);
            if (planned.HasRecipe)
            {
                _text.AppendLine($"완공 후 레시피  {ReadRecipeName(manager, planned.RecipeId)}");
            }
            if (planned.HasStorageFilter)
            {
                _text.AppendLine($"완공 후 입고 필터  {FilterModeName(planned.Filter.Mode)}");
                if (planned.Filter.Mode != StorageFilterMode.AllowAll)
                {
                    foreach (ItemIndex item in _itemStackLimits.Keys)
                    {
                        if (item != ItemIndex.None && planned.Filter.Mask.IsSet((int)item))
                        {
                            _text.AppendLine(BuildingInfoItemCatalog.GetName(item));
                        }
                    }
                }
            }
        }

        CompleteSection("construction", "공사 준비");
    }

    private static bool IsConstructionCancellable(EntityManager manager, Entity site)
    {
        if (!DroneSchedulingUtility.IsSite(manager, site))
        {
            return false;
        }
        if (!manager.HasComponent<UndergroundEndpoint>(site))
        {
            return true;
        }

        Entity partner = manager.GetComponentData<UndergroundEndpoint>(site).Partner;
        return DroneSchedulingUtility.IsSite(manager, partner);
    }

    private void ReadBehavior(EntityManager manager, Entity entity, in BuildingBehavior behavior)
    {
        bool collector = behavior.Action == BuildingActionEnum.Collect;
        if (collector)
        {
            string order = behavior.FarthestFirst ? "먼 순서" : "가까운 순서";
            _text.AppendLine($"바닥 수집 / 반경 {behavior.Radius}칸 / {order} / 틱당 최대 {behavior.Limit}개");
            if (behavior.Items.Length > 0)
            {
                _text.Append(behavior.ExcludeListed ? "제외 품목 / " : "허용 품목 / ");
                for (int i = 0; i < behavior.Items.Length; i++)
                {
                    if (i > 0) _text.Append(", ");
                    _text.Append(BuildingInfoItemCatalog.GetName(behavior.Items[i]));
                }
                _text.AppendLine();
            }
            ReadWorkPowerStatus(manager, entity);
        }
        // 화면에서는 마지막 틱에 확정된 수량을 보여 준다. 착수 시점의 판단은 Preparation이 담당한다.
        var stored = manager.GetBuffer<StorageSlotElement>(entity, true);
        var products = collector ? default : manager.GetBuffer<ProductSlotElement>(entity, true);
        foreach (var condition in behavior.Conditions)
        {
            string location = condition.Output ? "산출" : collector ? "보관" : "입력";
            string comparison = condition.Below ? "미만" : "이상";
            long count = condition.Count(stored, products);
            string status = condition.Matches(count) ? "충족" : "미충족";
            _text.AppendLine($"{location} / {BuildingInfoItemCatalog.GetName(condition.Item)} {condition.Amount}개 {comparison} / 현재 {count}개 / {status}");
        }
        if (behavior.MinimumPowerRatio > 0f)
        {
            AppendStartPower(manager, entity, behavior.MinimumPowerRatio);
        }
        CompleteSection("behavior", collector ? "자동 수집 조건" : "제작 착수 조건");
    }

    private void AppendStartPower(EntityManager manager, Entity entity, float minimum)
    {
        _text.Append($"최소 전력 공급률 {minimum:P1}");
        if (ReadPowerRatio(manager, entity).HasValue)
        {
            var supply = manager.GetComponentData<PowerSupplyResult>(entity);
            string result = supply.MeetsStartPower(minimum) ? "충족" : "미달";
            _text.Append($" / 직전 착수 판정 {supply.StartSupplyRatio:P1} / {result}");
        }
        _text.AppendLine();
    }

    private void ReadCraftingStatus(EntityManager manager, Entity building)
    {
        var state = manager.GetComponentData<CrafterState>(building);
        SelectedRecipe = state.SelectedRecipeId;
        CurrentRecipeName = ReadRecipeName(manager, SelectedRecipe);
        SelectedRecipeUsesFluid = RecipeUsesFluid(manager, SelectedRecipe);
        CanEditRecipe = BuildingSettingsUtility.IsEditableCrafter(manager, building);
        bool demolition = manager.HasComponent<PendingBuildingDemolition>(building);
        CraftingProgress = state.IsCraftingActive && !demolition ? (float)state.Progress : null;
        CraftingStatus = demolition ? "철거 대기 / 제작 중단" : state.Status switch
        {
            CrafterStatusEnum.NoRecipe => "레시피 미선택",
            CrafterStatusEnum.WaitingForInput when manager.HasComponent<BuildingBehavior>(building) &&
                manager.GetComponentData<BuildingBehavior>(building).Conditions.Length > 0 => "재료 또는 착수 조건 대기",
            CrafterStatusEnum.WaitingForInput => "재료 대기",
            CrafterStatusEnum.WaitingForOutput => "출력 공간 대기",
            CrafterStatusEnum.WaitingForByproductOutput => "이전 재고 배출 대기",
            CrafterStatusEnum.Crafting => "제작 중",
            _ => "착수 대기"
        };
        _text.AppendLine(CraftingStatus);
        ReadWorkPowerStatus(manager, building);
        if (SelectedRecipe > 0 && !state.IsCraftingActive && !demolition)
        {
            AppendCraftingShortages(manager, building, SelectedRecipe);
        }
        CompleteSection("crafting", "제작 상태");
    }

    private void AppendCraftingShortages(EntityManager manager, Entity building, int recipeId)
    {
        using var query = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement), typeof(RecipeIngredientElement));
        if (!query.HasSingleton<RecipeRegistry>())
        {
            return;
        }

        Entity registry = query.GetSingletonEntity();
        if (!RecipeConfigLookupUtility.TryGetRecipe(manager.GetBuffer<RecipeConfigElement>(registry, true), recipeId, out var recipe))
        {
            return;
        }

        var ingredients = manager.GetBuffer<RecipeIngredientElement>(registry, true);
        var items = manager.HasBuffer<StorageSlotElement>(building) ? manager.GetBuffer<StorageSlotElement>(building, true) : default;
        for (int i = recipe.IngredientStart; i < recipe.IngredientStart + recipe.IngredientCount; i++)
        {
            var ingredient = ingredients[i];
            int quantity = items.IsCreated ? InventorySlotUtility.Count(items, ingredient.ItemType) : 0;
            CraftingRequirements.Add(new BuildingInfoSlot(ingredient.ItemType, quantity, requiredQuantity: ingredient.Amount,
                isCatalyst: ingredient.IsCatalyst));
            if (ingredient.IsCatalyst)
            {
                _text.AppendLine($"촉매 유지 / {BuildingInfoItemCatalog.GetName(ingredient.ItemType)} {ingredient.Amount}개");
            }
            if (quantity < ingredient.Amount)
            {
                _text.AppendLine($"{BuildingInfoItemCatalog.GetName(ingredient.ItemType)}  착수까지 {ingredient.Amount - quantity}개 부족");
            }
        }

        var fluidInventory = manager.HasBuffer<FluidInventoryElement>(building)
            ? manager.GetBuffer<FluidInventoryElement>(building, true) : default;
        if (recipe.MinimumPowerRatio > 0f) AppendStartPower(manager, building, recipe.MinimumPowerRatio);
        if (recipe.CheckCount > 0)
        {
            var products = manager.GetBuffer<ProductSlotElement>(building, true);
            var checks = manager.GetBuffer<RecipeStartCheckElement>(registry, true);
            for (int i = 0; i < recipe.CheckCount; i++)
            {
                var check = checks[recipe.CheckStart + i];
                string name = check.FluidId == 0 ? BuildingInfoItemCatalog.GetName(check.Item) : ReadFluidName(manager, check.FluidId);
                double count = check.Count(items, products, fluidInventory);
                string status = check.Matches(count) ? "충족" : "미충족";
                _text.AppendLine($"{RecipeGuide.CheckText(check, name)} / 현재 {BuildingInfoSlot.FormatAmount(count)} / {status}");
            }
        }
        foreach (var ingredient in recipe.FluidIngredients)
        {
            double amount = fluidInventory.IsCreated ? FluidInventoryUtility.GetAmount(fluidInventory, ingredient.FluidId, FluidInventoryMode.Input) : 0d;
            CraftingRequirements.Add(new BuildingInfoSlot(ingredient, ReadFluidName(manager, ingredient.FluidId), amount));
            if (amount < ingredient.Amount)
            {
                _text.AppendLine($"{ReadFluidName(manager, ingredient.FluidId)}  착수까지 {BuildingInfoSlot.FormatAmount(ingredient.Amount - amount)} 유체 단위 부족");
            }
        }
    }

    private void ReadMiningStatus(EntityManager manager, Entity miner)
    {
        bool restricted = manager.HasComponent<MiningResourceFilter>(miner);
        if (restricted)
        {
            var filter = manager.GetComponentData<MiningResourceFilter>(miner);
            foreach (var item in ItemTypes)
            {
                if (filter.Allows(item)) _text.AppendLine(BuildingInfoItemCatalog.GetName(item));
            }
        }
        else
        {
            _text.AppendLine("전체");
        }
        CompleteSection("mining-targets", "채굴 허용 광물");

        if (manager.HasComponent<PendingBuildingDemolition>(miner))
        {
            _text.AppendLine("철거 대기 / 채굴 중단");
        }
        else if (manager.HasComponent<MinerWorkPreparation>(miner) && manager.IsComponentEnabled<MinerWorkPreparation>(miner))
        {
            var preparation = manager.GetComponentData<MinerWorkPreparation>(miner);
            bool hasNode = manager.HasComponent<ResourceNode>(preparation.TargetResource);
            if (hasNode)
            {
                using var resourceConfig = manager.CreateEntityQuery(typeof(ResourceConfig));
                bool infinite = resourceConfig.HasSingleton<ResourceConfig>() && resourceConfig.GetSingleton<ResourceConfig>().IsResourceInfinite;
                var node = manager.GetComponentData<ResourceNode>(preparation.TargetResource);
                string remaining = infinite ? "무한 매장" : node.Amount <= 0 ? "매장량 고갈" : $"남은 매장량 {node.Amount}개";
                _text.AppendLine($"{BuildingInfoItemCatalog.GetName(node.ResourceType)}  /  {remaining}");
            }
            else
            {
                _text.AppendLine(preparation.TargetResource == Entity.Null ? "채굴 가능한 광물 없음" : "이전 채굴 대상 없음");
                _text.AppendLine(restricted
                    ? "허용한 광물이 남아 있는 칸에 채굴기를 설치하세요."
                    : "광물이 남아 있는 칸에 채굴기를 설치하세요.");
            }

            if (hasNode && !preparation.CanMine)
            {
                var resource = manager.GetComponentData<ResourceNode>(preparation.TargetResource).ResourceType;
                _text.AppendLine(ReadMiningOutputState(manager, miner, resource));
            }
            else if (hasNode && ReadPowerRatio(manager, miner) is > 0f)
            {
                MiningProgress = (float)manager.GetComponentData<MinerState>(miner).Progress;
            }
            ReadWorkPowerStatus(manager, miner);
        }
        else
        {
            _text.AppendLine("채굴 조건 확인 중");
        }
        CompleteSection("mining", "채굴 대상");
    }

    private string ReadMiningOutputState(EntityManager manager, Entity miner, ItemIndex resource)
    {
        if (manager.HasBuffer<ProductResult>(miner) && !manager.GetBuffer<ProductResult>(miner, true).IsEmpty)
        {
            return "생산 결과 반영 대기";
        }
        if (manager.HasBuffer<ProductSlotElement>(miner) && _itemStackLimits.TryGetValue(resource, out int maximum))
        {
            var products = manager.GetBuffer<ProductSlotElement>(miner, true);
            if (InventorySlotUtility.ProductFreeQuantity(products, 0, resource, maximum) == 0)
            {
                return "현재 생산품 칸에 광물을 넣을 공간 없음";
            }
        }
        return "채굴 준비 조건 미충족";
    }

    private void ReadItemTransport(in BuildingConfigElement config)
    {
        var supported = config.FeatureRules.SupportedIO;
        if (!supported.BeltInput && !supported.BeltOutput && !supported.DroneInput && !supported.DroneOutput)
        {
            return;
        }

        var io = config.EffectiveItemIO;
        var fuel = config.Power.Generation.FuelStorage;
        bool fuelBlocked = io.BeltOutput && fuel.IsPresent && !fuel.BeltOutput;
        bool fuelOnly = !config.ItemStorage.IsPresent && !config.DroneStation.IsPresent &&
            !config.Crafting.IsPresent && !config.Mining.IsPresent;
        _text.Append("벨트  입고 ").Append(io.BeltInput ? "허용" : "불가")
            .Append(" / 출고 ").AppendLine(io.BeltOutput && !(fuelBlocked && fuelOnly) ? "허용" : "불가");
        if (fuelBlocked)
        {
            _text.AppendLine("연료 칸은 벨트로 출고할 수 없습니다.");
        }
        _text.Append("일반 드론 운반  입고 ").Append(io.DroneInput ? "허용" : "불가")
            .Append(" / 출고 ").AppendLine(io.DroneOutput ? "허용" : "불가");
        if ((config.Mining.IsPresent || config.Crafting.IsPresent) && !io.BeltOutput && !io.DroneOutput)
        {
            _text.AppendLine("반출 수단이 없어 산출 칸이 차면 멈춥니다.");
            if (config.Crafting.IsPresent)
            {
                _text.AppendLine("고체 재료나 고체 생산품이 남은 채 레시피를 바꾸면 잔량을 내보낼 수 없어 다음 제작이 시작되지 않습니다.");
            }
        }
        CompleteSection("item-io", "운반 허용");
    }

    private void ReadPowerStatus(EntityManager manager, Entity entity, in BuildingConfigElement config)
    {
        if (!HasCrafting && !IsResearchFacility && !manager.HasComponent<MinerState>(entity))
        {
            ReadWorkPowerStatus(manager, entity);
        }
        CompleteSection("power-supply", "전력 공급");
        if (manager.HasComponent<FuelEnergyState>(entity))
        {
            FuelProgress = manager.GetComponentData<FuelEnergyState>(entity);
            var grid = BuildingInfoPowerGrid.Read(_world, entity);
            FuelGenerationSummary = ReadFuelGeneration(manager, entity, grid);
            if (grid.HasPowerSample && grid.IsConnected && manager.HasBuffer<PowerFuelSpend>(entity) &&
                manager.HasComponent<PowerGeneratorSupplyPlan>(entity) && manager.IsComponentEnabled<PowerGeneratorSupplyPlan>(entity))
            {
                foreach (var spend in manager.GetBuffer<PowerFuelSpend>(entity, true))
                {
                    _text.AppendLine($"이번 전력 정산에 사용 / {BuildingInfoItemCatalog.GetName(spend.ItemType)} {spend.Quantity}개");
                }
            }
            foreach (var fuel in config.Power.Generation.FuelStorage.Fuels)
            {
                _text.AppendLine($"{BuildingInfoItemCatalog.GetName(fuel.ItemType)}  {fuel.EnergyPerItem:0.##} 에너지/개");
            }
        }
        CompleteSection("fuel", "허용 연료");
        HasPowerGridSection = manager.HasComponent<PowerPole>(entity) || config.Placement.BootstrapOnly;
        if (HasPowerGridSection)
        {
            GridDisplay = BuildingInfoPowerGrid.Read(_world, entity, ShowPowerParticipants ? PowerParticipants : null);
        }
    }

    private void ReadServiceRanges(EntityManager manager, Entity entity, in BuildingConfigElement config)
    {
        if (manager.HasComponent<PowerPole>(entity) && config.Power.Grid.IsPresent)
        {
            long supplyWidth = 2L * config.Power.Grid.SupplyRange + 1;
            long connectionWidth = 2L * config.Power.Grid.ConnectionRange + 1;
            _text.AppendLine($"공급 {supplyWidth}×{supplyWidth}칸 / 연결 {connectionWidth}×{connectionWidth}칸");
            CompleteSection("power-range", "전력 범위");
        }

        if (manager.HasComponent<DroneStation>(entity) && config.DroneStation.IsPresent &&
            manager.HasComponent<GridPosition>(entity) && manager.HasComponent<BuildingFootprint>(entity))
        {
            var origin = manager.GetComponentData<GridPosition>(entity).Value;
            var footprint = manager.GetComponentData<BuildingFootprint>(entity).Size;
            var direction = BuildingFootprintUtility.GetFootprintDirection(manager, entity);
            var bounds = DroneStationRangeUtility.GetActivityBounds(origin, footprint, direction, config.DroneStation.RangeInChunks);
            _text.AppendLine($"{bounds.MaxX - bounds.MinX + 1}×{bounds.MaxY - bounds.MinY + 1}칸");
            CompleteSection("drone-range", "드론 활동 범위");
        }
    }

    private string ReadFuelGeneration(EntityManager manager, Entity entity, in BuildingInfoPowerGrid grid)
    {
        if (manager.HasComponent<PendingBuildingDemolition>(entity))
        {
            return "철거 대기 / 발전 중단";
        }
        if (!grid.HasPowerSample)
        {
            return "발전량 측정 대기";
        }
        if (!grid.IsConnected)
        {
            FuelTone = BuildingInfoTone.Warning;
            return "전력망 미연결";
        }
        if (!grid.HasConfiguration || !manager.HasComponent<PowerGeneratorSupplyPlan>(entity) ||
            !manager.IsComponentEnabled<PowerGeneratorSupplyPlan>(entity))
        {
            return "발전량 측정 대기";
        }
        var plan = manager.GetComponentData<PowerGeneratorSupplyPlan>(entity);
        float current = plan.AllocatedEnergy / grid.SampleDuration;
        FuelTone = current > 0f ? BuildingInfoTone.Normal : BuildingInfoTone.Neutral;
        string state = grid.RequestedEnergy <= 0d ? "전력망 수요 없음" : plan.AllocatedEnergy > 0f ? "발전 중" :
            plan.AvailableEnergy <= 0f && FuelProgress.Value.RemainingEnergy <= 0f ? "가용 연료 에너지 없음" : "발전 배정 없음";
        return $"실제 발전 {current:0.##} 에너지/초 / {state}";
    }

    private float? ReadPowerRatio(EntityManager manager, Entity entity)
    {
        return BuildingInfoPowerGrid.ReadSampleDuration(_world) > 0f && manager.HasComponent<PowerSupplyResult>(entity) &&
            manager.HasComponent<PowerDemand>(entity) && manager.IsComponentEnabled<PowerDemand>(entity) &&
            manager.GetComponentData<PowerDemand>(entity).RequestedEnergy > 0f
            ? manager.GetComponentData<PowerSupplyResult>(entity).SupplyRatio : null;
    }

    private void ReadWorkPowerStatus(EntityManager manager, Entity entity)
    {
        if (!manager.HasComponent<PowerConsumer>(entity) || manager.HasComponent<PendingBuildingDemolition>(entity))
        {
            return;
        }
        if (BuildingInfoPowerGrid.ReadSampleDuration(_world) <= 0f)
        {
            WorkPowerStatus = "전력 측정 대기";
            return;
        }
        if (!BuildingInfoPowerGrid.IsConnectedToGrid(manager, entity))
        {
            WorkPowerStatus = "전력망 미연결";
            WorkPowerTone = BuildingInfoTone.Warning;
            return;
        }
        if (ReadPowerRatio(manager, entity) is float ratio)
        {
            WorkPowerStatus = ratio <= 0f ? "전력 공급 대기" : ratio < 1f ? $"전력 부족 / 공급 {ratio:P0}" : "전력 공급 정상";
            WorkPowerTone = ratio < 1f ? BuildingInfoTone.Warning : BuildingInfoTone.Normal;
        }
    }

    private void AppendUndergroundStatus(EntityManager manager, Entity entity)
    {
        if (!manager.HasComponent<UndergroundEndpoint>(entity))
        {
            return;
        }

        var end = manager.GetComponentData<UndergroundEndpoint>(entity);
        _text.AppendLine(end.IsEntrance ? "입구" : "출구");
        if (manager.HasComponent<GridPosition>(end.Partner) && manager.HasComponent<GridPosition>(entity))
        {
            int2 other = manager.GetComponentData<GridPosition>(end.Partner).Value;
            _text.AppendLine($"연결 {(!end.IsEntrance ? "입구" : "출구")}  ({other.x}, {other.y})");
            var segment = new UndergroundSegment(manager.GetComponentData<GridPosition>(entity).Value, other);
            if (segment.Distance - 1 > end.Transport.MaximumGap)
            {
                _text.AppendLine($"최대 거리 초과로 정지  /  최대 {end.Transport.MaximumGap}칸");
            }
        }

        if (end.Transport.Kind == UndergroundTransportKind.Belt)
        {
            _text.AppendLine($"터널 기본 속도  {end.Transport.Speed:0.##}칸/초");
            Entity entrance = end.IsEntrance ? entity : end.Partner;
            if (manager.HasBuffer<UndergroundBeltCargo>(entrance))
            {
                _text.AppendLine($"터널 운송 중  {manager.GetBuffer<UndergroundBeltCargo>(entrance, true).Length}개");
            }
        }
    }

    private void ReadBelt(EntityManager manager, Entity entity)
    {
        bool hasBelt = manager.HasComponent<BeltComponent>(entity);
        bool hasRouting = manager.HasComponent<SplitterRoutingState>(entity) || manager.HasComponent<MergerRoutingState>(entity);
        if ((!hasBelt && !hasRouting) || manager.HasComponent<UndergroundEndpoint>(entity))
        {
            return;
        }

        if (hasBelt)
        {
            var belt = manager.GetComponentData<BeltComponent>(entity);
            string direction = manager.HasComponent<Direction>(entity) ?
                $" / {DirectionName(manager.GetComponentData<Direction>(entity).dir)}으로 이송" : string.Empty;
            _text.AppendLine($"기본 속도 {belt.Speed:0.##}칸/초{direction}");
        }
        ReadBeltDirections(manager, entity);
        using var query = manager.CreateEntityQuery(typeof(ItemSpatialIndex), typeof(ItemSpatialIndexFence));
        if (!query.HasSingleton<ItemSpatialIndex>() || !manager.HasComponent<GridPosition>(entity))
        {
            return;
        }

        Entity indexOwner = query.GetSingletonEntity();
        // 선택 패널은 공유 실물 인덱스의 마지막 Writer가 완료된 뒤 읽는다.
        manager.GetComponentData<ItemSpatialIndexFence>(indexOwner).State.GetReaderDependency().Complete();
        var index = manager.GetComponentData<ItemSpatialIndex>(indexOwner);
        var position = manager.GetComponentData<GridPosition>(entity).Value;
        int entryFaces = 0;
        _beltItems.Clear();
        if (index.TryGetFirstItem(position, out Entity item, out var iterator))
        {
            do
            {
                if (manager.HasComponent<ItemIdentity>(item) && !DroneSchedulingUtility.HasDestroy(manager, item))
                {
                    var type = manager.GetComponentData<ItemIdentity>(item).Type;
                    _beltItems.TryGetValue(type, out int count);
                    _beltItems[type] = count + 1;
                    if (hasBelt && manager.HasComponent<BeltMovementState>(item) &&
                        manager.IsComponentEnabled<BeltMovementState>(item))
                    {
                        var entry = manager.GetComponentData<BeltMovementState>(item).EntryDirection;
                        if ((uint)entry < (uint)DirectionEnum.Count)
                        {
                            entryFaces |= 1 << (int)Opposite(entry);
                        }
                    }
                }
            }
            while (index.TryGetNextItem(out item, ref iterator));
        }

        if (_beltItems.Count == 0)
        {
            _text.AppendLine("현재 칸에 아이템 없음");
        }
        foreach (var stack in _beltItems)
        {
            _text.AppendLine($"{BuildingInfoItemCatalog.GetName(stack.Key)}  {stack.Value}개");
        }
        if (entryFaces != 0)
        {
            var faces = new List<string>();
            for (int i = 0; i < (int)DirectionEnum.Count; i++)
            {
                if ((entryFaces & (1 << i)) != 0)
                {
                    faces.Add(DirectionName((DirectionEnum)i));
                }
            }
            _text.AppendLine($"현재 아이템 유입 방향  {string.Join(" / ", faces)}");
        }
    }

    private void ReadBeltDirections(EntityManager manager, Entity entity)
    {
        bool hasPosition = manager.HasComponent<GridPosition>(entity);
        int2 position = hasPosition ? manager.GetComponentData<GridPosition>(entity).Value : default;
        if (manager.HasComponent<SplitterRoutingState>(entity))
        {
            var splitter = manager.GetComponentData<SplitterRoutingState>(entity);
            var forward = splitter.ForwardDirection;
            RoutingPorts.Add((Opposite(forward), true));
            for (byte i = 0; i < RoutingDirectionUtility.RoutingPortCount; i++)
            {
                RoutingPorts.Add((RoutingDirectionUtility.GetSplitterOutput(forward, i), false));
            }
            AppendRoutingBelt(manager, "사용한 입력 벨트", splitter.InputBelt, position, hasPosition);
            _text.AppendLine($"입력 1방향 / 출력 3방향 / 정면 {DirectionName(forward)}");
        }
        else if (manager.HasComponent<MergerRoutingState>(entity))
        {
            var merger = manager.GetComponentData<MergerRoutingState>(entity);
            var forward = merger.ForwardDirection;
            for (byte i = 0; i < RoutingDirectionUtility.RoutingPortCount; i++)
            {
                RoutingPorts.Add((RoutingDirectionUtility.GetMergerInput(forward, i), true));
            }
            RoutingPorts.Add((forward, false));
            _text.AppendLine($"입력 3방향 / 출력 1방향 / 정면 {DirectionName(forward)}");
            AppendRoutingBelt(manager, "사용한 출력 벨트", merger.OutputBelt, position, hasPosition);
        }
    }

    private void AppendRoutingBelt(EntityManager manager, string label, Entity belt, int2 router, bool hasPosition)
    {
        if (!hasPosition || !manager.HasComponent<GridPosition>(belt) || !manager.HasComponent<BeltComponent>(belt))
        {
            return;
        }

        int2 beltCell = manager.GetComponentData<GridPosition>(belt).Value;
        if (RoutingDirectionUtility.TryGetDirection(router, beltCell, out var direction))
        {
            float speed = manager.GetComponentData<BeltComponent>(belt).Speed;
            _text.AppendLine($"{label}  {DirectionName(direction)} / {speed:0.##}칸/초");
        }
    }

    private void ReadDrone(EntityManager manager, Entity drone)
    {
        HasDroneStationTarget = TryGetDroneStation(manager, drone, out var station, out bool docked);
        IsSelectedDroneDocked = docked;
        if (manager.HasComponent<DroneBatteryState>(drone))
        {
            using var battery = manager.CreateEntityQuery(typeof(DroneBatteryConfig));
            float current = manager.GetComponentData<DroneBatteryState>(drone).CurrentCharge;
            if (battery.HasSingleton<DroneBatteryConfig>())
            {
                DroneBattery = (current, battery.GetSingleton<DroneBatteryConfig>().MaximumCharge);
            }
            else
            {
                _text.AppendLine($"배터리  {current:0.##} 에너지 / 한도 확인 중");
            }
        }
        if (manager.HasComponent<DroneActivityState>(drone))
        {
            string activity = manager.GetComponentData<DroneActivityState>(drone).Activity switch
            {
                DroneActivityKind.Moving => "비행 중",
                DroneActivityKind.Acting => "작업 수행 중",
                DroneActivityKind.Charging => "충전 중",
                DroneActivityKind.WaitingForCharge => "충전 대기",
                _ => "대기"
            };
            SelectionState = activity;
        }
        if (manager.HasComponent<DroneMovementDecision>(drone))
        {
            var movement = manager.GetComponentData<DroneMovementDecision>(drone);
            if (movement.Ready)
            {
                string target = manager.Exists(movement.Station) ? DescribeBuilding(manager, movement.Station) :
                    $"({movement.Target.x:0.##}, {movement.Target.y:0.##})";
                _text.AppendLine($"이동 목표  {FlightPurposeName(movement.Purpose)} / {target}");
            }
        }
        if (manager.HasComponent<DroneDocked>(drone))
        {
            _text.AppendLine($"정박  {DescribeBuilding(manager, manager.GetComponentData<DroneDocked>(drone).Station)}");
        }
        if (manager.HasComponent<DroneWorkerAssignment>(drone))
        {
            AppendDroneAssignment(manager, manager.GetComponentData<DroneWorkerAssignment>(drone).Assignment);
        }
        if (manager.HasComponent<DroneCargoState>(drone))
        {
            var cargo = manager.GetComponentData<DroneCargoState>(drone);
            _text.AppendLine(cargo.Quantity > 0 ? $"실제 적재  {BuildingInfoItemCatalog.GetName(cargo.ItemType)} {cargo.Quantity}개" : "적재 화물 없음");
        }
        ReadDroneStationActions(manager, drone, station);
    }

    private void ReadDroneStationActions(EntityManager manager, Entity drone, Entity station)
    {
        if (!HasDroneStationTarget)
        {
            DroneStationActionReason = "정거장에 도착하면 정박하거나 수납할 수 있습니다.";
            DroneStoreReason = DroneStationActionReason;
            return;
        }

        DroneStationName = DescribeBuilding(manager, station);
        DroneStationActionName = "정거장";
        if (manager.HasComponent<BuildingIdentity>(station) && TryReadBuildingConfig(manager,
            manager.GetComponentData<BuildingIdentity>(station).BuildingId, out var definition))
        {
            DroneStationActionName = ReadBuildingName(definition);
        }
        if (manager.HasComponent<DroneStationRelocation>(drone))
        {
            DroneStationActionReason = "정거장 이전 중입니다.";
        }
        else if (!manager.HasComponent<DroneActivityState>(drone) || manager.GetComponentData<DroneActivityState>(drone).Activity != DroneActivityKind.Idle)
        {
            DroneStationActionReason = "드론이 대기 중일 때 이용할 수 있습니다.";
        }

        bool preparing = manager.HasComponent<PreparingStationDemolition>(station);
        bool hasAssignment = manager.HasComponent<DroneWorkerAssignment>(drone) &&
            manager.GetComponentData<DroneWorkerAssignment>(drone).Assignment != Entity.Null;
        var cargo = manager.HasComponent<DroneCargoState>(drone) ? manager.GetComponentData<DroneCargoState>(drone) : default;
        bool hasCargo = cargo.Quantity > 0 || cargo.Origin != DroneCargoOriginEnum.None;
        DroneStoreReason = !string.IsNullOrEmpty(DroneStationActionReason) ? DroneStationActionReason : preparing ? "정거장이 철거를 준비 중입니다." :
            hasAssignment || hasCargo ? "작업과 화물을 마친 뒤 수납할 수 있습니다." :
            !DroneBattery.HasValue || DroneBattery.Value.Current != DroneBattery.Value.Maximum ? "배터리를 완전히 충전해야 수납할 수 있습니다." :
            string.Empty;
        if (string.IsNullOrEmpty(DroneStoreReason) && !HasDroneStorageSpace(manager, station))
        {
            DroneStoreReason = "전용 보관에 수납 공간이 없습니다.";
        }
        if (preparing && string.IsNullOrEmpty(DroneStationActionReason) &&
            (!IsSelectedDroneDocked || !hasAssignment && cargo.Quantity == 0))
        {
            DroneStationActionReason = "정거장이 철거를 준비 중입니다.";
        }
    }

    private bool HasDroneStorageSpace(EntityManager manager, Entity station)
    {
        if (!manager.HasBuffer<StorageSlotElement>(station) || !_itemStackLimits.TryGetValue(ItemIndex.Drone, out int maximum))
        {
            return false;
        }
        var items = manager.GetBuffer<StorageSlotElement>(station, true);
        var reservations = manager.HasBuffer<DroneStationReservedSlotElement>(station)
            ? manager.GetBuffer<DroneStationReservedSlotElement>(station, true) : default;
        int nonFuel = StationStorageUtility.NonFuelSlotCount(manager, station, items.Length);
        return StationStorageUtility.CanStoreDrone(items, reservations, nonFuel,
            StationStorageUtility.ReadDedicatedCount(manager, station), maximum);
    }

    private void AppendDroneAssignment(EntityManager manager, Entity assignment)
    {
        if (!manager.HasComponent<DroneTaskAssignment>(assignment))
        {
            _text.AppendLine("배정 작업 없음");
            return;
        }

        var work = manager.GetComponentData<DroneTaskAssignment>(assignment);
        string kind = manager.HasComponent<DroneLogisticsTask>(work.Task)
            ? TaskKindName(manager.GetComponentData<DroneLogisticsTask>(work.Task).Kind) : "화물 처리";
        string state = work.State switch
        {
            DroneTaskAssignmentStateEnum.AwaitingRoute => "경로 대기",
            DroneTaskAssignmentStateEnum.MovingToSource => "수거처로 이동",
            DroneTaskAssignmentStateEnum.AwaitingCollection => "수거 대기",
            DroneTaskAssignmentStateEnum.MovingToDestination => "목적지로 이동",
            DroneTaskAssignmentStateEnum.AwaitingDelivery => "인계 대기",
            DroneTaskAssignmentStateEnum.Retargeting => "새 목적지 지정 중",
            DroneTaskAssignmentStateEnum.Completed => "완료",
            DroneTaskAssignmentStateEnum.Cancelled => "취소됨",
            _ => "대기"
        };
        _text.AppendLine($"배정  {kind} / {state}");
        if (work.ItemType != ItemIndex.None)
        {
            _text.AppendLine($"운반 배정량  {BuildingInfoItemCatalog.GetName(work.ItemType)} {work.AssignedQuantity}개");
        }
    }

    internal void ReadTransportItems(DroneLogisticsTaskKindEnum kind, DroneTransportAreaEnum area, List<ItemIndex> destination)
    {
        destination.Clear();
        if (!CanSubmit())
        {
            return;
        }

        var manager = _world.EntityManager;
        Entity target = _selection.Selected;
        if (!DroneTransportEndpointUtility.IsArea(manager, target, area) ||
            !DroneTransportEndpointUtility.AllowsExplicitTarget(manager, kind, target) ||
            manager.HasComponent<PreparingStationDemolition>(target))
        {
            return;
        }

        using var registry = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        Entity owner = registry.HasSingleton<ItemRegistry>() ? registry.GetSingletonEntity() : Entity.Null;
        foreach (var type in ItemTypes)
        {
            bool available = kind == DroneLogisticsTaskKindEnum.StorageImport
                ? DroneSchedulingUtility.CanReceiveStorageItem(manager, target, type, owner, area)
                : DroneTransportEndpointUtility.CountSource(manager, target, type, area) > 0;
            if (available)
            {
                destination.Add(type);
            }
        }
    }

    internal int ReadTransportMaximum(DroneLogisticsTaskKindEnum kind, DroneTransportAreaEnum area, ItemIndex item,
        out string reason)
    {
        reason = "현재 대상에서 이 운반을 이용할 수 없습니다.";
        if (!CanSubmit() || !DroneSchedulingUtility.IsTransportKind(kind))
        {
            return 0;
        }

        Entity target = _selection.Selected;
        var manager = _world.EntityManager;
        if (manager.HasComponent<PreparingStationDemolition>(target))
        {
            reason = "정거장이 철거를 준비 중입니다.";
            return 0;
        }
        var task = new DroneLogisticsTask { Kind = kind, Area = area, ItemType = item, Target = target };
        if (!DroneTransportEndpointUtility.IsTarget(manager, task))
        {
            return 0;
        }
        if (kind == DroneLogisticsTaskKindEnum.StorageExport)
        {
            reason = "현재 반출할 재고가 없습니다.";
            return DroneTransportEndpointUtility.SourceQuantity(manager, task, target);
        }

        using var registry = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        Entity owner = registry.HasSingleton<ItemRegistry>() ? registry.GetSingletonEntity() : Entity.Null;
        if (!DroneSchedulingUtility.CanReceiveStorageItem(manager, target, item, owner, area))
        {
            reason = "현재 이 영역에 반입할 수 없는 품목입니다.";
            return 0;
        }
        reason = "반입할 수 있는 공간이 없습니다.";
        return DroneTransportEndpointUtility.DestinationSpace(manager, task, target, owner, int.MaxValue);
    }

    internal string ReadTransportEmptyReason(DroneLogisticsTaskKindEnum kind, DroneTransportAreaEnum area)
    {
        if (kind == DroneLogisticsTaskKindEnum.StorageExport)
        {
            return "반출할 재고가 없습니다. 입고나 생산이 끝난 뒤 다시 확인하세요.";
        }
        if (!CanSubmit())
        {
            return "선택한 시설을 확인하세요.";
        }
        var manager = _world.EntityManager;
        Entity target = _selection.Selected;
        if (manager.HasComponent<PreparingStationDemolition>(target))
        {
            return "정거장이 철거를 준비 중입니다.";
        }
        if (area == DroneTransportAreaEnum.GeneralStorage && HasEditableFilter && ItemTypes.Count > 0 &&
            ItemTypes.TrueForAll(item => !Filter.IsItemAllowed(item)))
        {
            return "입고 필터가 모든 품목을 차단합니다. 입고 필터를 수정하세요.";
        }
        if (area == DroneTransportAreaEnum.Input && IsResearchFacility)
        {
            return HasActiveResearch ? "현재 연구에서 받는 품목이 없습니다. 회수 대기와 연구 재료를 확인하세요." : "연구를 먼저 선택하세요.";
        }
        return area == DroneTransportAreaEnum.Input && HasCrafting && SelectedRecipe == 0 ? "레시피를 먼저 선택하세요." :
            "이 영역은 현재 반입할 품목을 받지 않습니다. 다른 영역을 선택하세요.";
    }

    internal static string TransportAreaName(DroneTransportAreaEnum area) => area switch
    {
        DroneTransportAreaEnum.GeneralStorage => "일반 보관",
        DroneTransportAreaEnum.Input => "투입 재고",
        DroneTransportAreaEnum.Product => "생산품 보관",
        _ => "알 수 없는 영역"
    };

    internal static string FilterModeName(StorageFilterMode mode) => mode switch
    {
        StorageFilterMode.AllowAll => "전체 허용",
        StorageFilterMode.Whitelist => "허용 목록",
        StorageFilterMode.Blacklist => "차단 목록",
        _ => "설정 확인 중"
    };

    private static string TaskKindName(DroneLogisticsTaskKindEnum kind) => kind switch
    {
        DroneLogisticsTaskKindEnum.ConstructionSupply => "공사 자재 공급",
        DroneLogisticsTaskKindEnum.WorldItemRecovery => "바닥 아이템 회수",
        DroneLogisticsTaskKindEnum.StorageImport => "반입",
        DroneLogisticsTaskKindEnum.StorageExport => "반출",
        DroneLogisticsTaskKindEnum.BuildingDemolition => "철거",
        _ => "운반"
    };

    private static string FlightPurposeName(DroneFlightPurposeEnum purpose) => purpose switch
    {
        DroneFlightPurposeEnum.Task => "작업 이동",
        DroneFlightPurposeEnum.ChargingStop => "충전 경유",
        DroneFlightPurposeEnum.EmergencyReturn => "비상 귀환",
        DroneFlightPurposeEnum.WaitingForCharge => "충전 대기",
        DroneFlightPurposeEnum.WaitingForStation => "정거장 대기",
        DroneFlightPurposeEnum.AwaitingAction => "작업 수행 대기",
        DroneFlightPurposeEnum.NormalReturn => "정거장 귀환",
        DroneFlightPurposeEnum.StationRelocation => "정거장 이전",
        _ => "이동"
    };

    private static DirectionEnum Opposite(DirectionEnum direction) =>
        RoutingDirectionUtility.RotateQuarterTurns(direction, RoutingDirectionUtility.OppositeQuarterTurns);

    private static string DirectionName(DirectionEnum direction) => direction switch
    {
        DirectionEnum.Up => "북쪽",
        DirectionEnum.Right => "동쪽",
        DirectionEnum.Down => "남쪽",
        DirectionEnum.Left => "서쪽",
        _ => "방향 확인 중"
    };

}
