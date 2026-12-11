using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

public sealed partial class BuildingInfoController
{
    private readonly Dictionary<ItemTypeEnum, int> _itemStackLimits = new();
    private readonly Dictionary<ItemTypeEnum, int> _beltItems = new();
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
                    foreach (ItemTypeEnum item in Enum.GetValues(typeof(ItemTypeEnum)))
                    {
                        if (item != ItemTypeEnum.None && planned.Filter.Mask.IsSet((byte)item))
                        {
                            _text.AppendLine(BuildingInfoItemCatalog.GetName(item));
                        }
                    }
                }
            }
        }

        if (manager.HasBuffer<ConstructionMaterialRequirementElement>(site))
        {
            foreach (var material in manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true))
            {
                _text.AppendLine($"{BuildingInfoItemCatalog.GetName(material.ItemType)}  도착 {material.DeliveredQuantity} / 필요 {material.RequiredQuantity}개");
            }
        }
        CompleteSection("construction", "공사 준비");
    }

    private void ReadCraftingStatus(EntityManager manager, Entity building)
    {
        var state = manager.GetComponentData<CrafterState>(building);
        SelectedRecipe = state.SelectedRecipeId;
        CurrentRecipeName = ReadRecipeName(manager, SelectedRecipe);
        CanEditRecipe = BuildingSettingsUtility.IsEditableCrafter(manager, building);
        CraftingProgress = SelectedRecipe > 0 ? state.Progress : null;
        CraftingStatus = manager.HasComponent<PendingBuildingDemolition>(building) ? "철거 대기 / 제작 중단" : state.Status switch
        {
            CrafterStatusEnum.NoRecipe => "레시피 미선택",
            CrafterStatusEnum.WaitingForInput => "재료 대기",
            CrafterStatusEnum.WaitingForOutput => "출력 공간 대기",
            CrafterStatusEnum.WaitingForByproductOutput => "이전 재고 배출 대기",
            CrafterStatusEnum.Crafting => "제작 중",
            _ => "착수 대기"
        };
        _text.AppendLine(CraftingStatus);
        if (SelectedRecipe > 0 && !state.IsCraftingActive)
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
            if (quantity < ingredient.Amount)
            {
                _text.AppendLine($"{BuildingInfoItemCatalog.GetName(ingredient.ItemType)}  착수까지 {ingredient.Amount - quantity}개 부족");
            }
        }

        var fluidInventory = manager.HasBuffer<FluidInventoryElement>(building)
            ? manager.GetBuffer<FluidInventoryElement>(building, true) : default;
        foreach (var ingredient in recipe.FluidIngredients)
        {
            double amount = fluidInventory.IsCreated ? FluidInventoryUtility.GetAmount(fluidInventory, ingredient.FluidId, FluidInventoryMode.Input) : 0d;
            if (amount < ingredient.Amount)
            {
                _text.AppendLine($"{ReadFluidName(manager, ingredient.FluidId)}  착수까지 {ingredient.Amount - amount:0.##} 유체 단위 부족");
            }
        }
    }

    private void ReadMiningStatus(EntityManager manager, Entity miner)
    {
        MiningProgress = manager.GetComponentData<MinerState>(miner).Progress;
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
                string remaining = infinite ? "무한 매장" : $"남은 매장량 {node.Amount}개";
                _text.AppendLine($"{BuildingInfoItemCatalog.GetName(node.ResourceType)}  /  {remaining}");
            }
            else
            {
                _text.AppendLine(preparation.TargetResource == Entity.Null ? "채굴 가능한 광물 없음" : "이전 채굴 대상 없음");
            }

            if (hasNode && !preparation.CanMine)
            {
                var resource = manager.GetComponentData<ResourceNode>(preparation.TargetResource).ResourceType;
                _text.AppendLine(ReadMiningOutputState(manager, miner, resource));
            }
            else if (hasNode && manager.HasComponent<PowerSupplyResult>(miner) &&
                manager.GetComponentData<PowerSupplyResult>(miner).SupplyRatio <= 0f)
            {
                _text.AppendLine("전력 공급 대기");
            }
        }
        CompleteSection("mining", "채굴 대상");
    }

    private string ReadMiningOutputState(EntityManager manager, Entity miner, ItemTypeEnum resource)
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

    private void ReadPowerStatus(EntityManager manager, Entity entity, in BuildingConfigElement config)
    {
        if (manager.HasComponent<PowerSupplyResult>(entity) && manager.HasComponent<PowerDemand>(entity) &&
            manager.IsComponentEnabled<PowerDemand>(entity) && manager.GetComponentData<PowerDemand>(entity).RequestedEnergy > 0f)
        {
            var supply = manager.GetComponentData<PowerSupplyResult>(entity);
            _text.AppendLine($"전력 공급률  {supply.SupplyRatio:P0}");
        }
        CompleteSection("power-supply", "전력 공급");
        if (manager.HasComponent<FuelEnergyState>(entity))
        {
            FuelProgress = manager.GetComponentData<FuelEnergyState>(entity);
            foreach (var fuel in config.Power.Generation.FuelStorage.Fuels)
            {
                _text.AppendLine($"{BuildingInfoItemCatalog.GetName(fuel.ItemType)}  {fuel.EnergyPerItem:0.##} 에너지/개");
            }
        }
        CompleteSection("fuel", "허용 연료");
        HasPowerGridSection = manager.HasComponent<PowerPole>(entity) || config.Placement.BootstrapOnly;
        if (HasPowerGridSection)
        {
            GridDisplay = BuildingInfoPowerGrid.Read(_world, entity);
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
            _text.AppendLine($"기본 속도  {belt.Speed:0.##}칸/초");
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
            _text.AppendLine("현재 셀 아이템 없음");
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
            AppendRoutingBelt(manager, "사용한 입력 벨트", splitter.InputBelt, position, hasPosition);
            _text.AppendLine($"출력 포트  {DirectionName(RoutingDirectionUtility.GetSplitterOutput(forward, 0))} / " +
                $"{DirectionName(RoutingDirectionUtility.GetSplitterOutput(forward, 1))} / {DirectionName(RoutingDirectionUtility.GetSplitterOutput(forward, 2))}");
        }
        else if (manager.HasComponent<MergerRoutingState>(entity))
        {
            var merger = manager.GetComponentData<MergerRoutingState>(entity);
            var forward = merger.ForwardDirection;
            _text.AppendLine($"입력 포트  {DirectionName(RoutingDirectionUtility.GetMergerInput(forward, 0))} / " +
                $"{DirectionName(RoutingDirectionUtility.GetMergerInput(forward, 1))} / {DirectionName(RoutingDirectionUtility.GetMergerInput(forward, 2))}");
            AppendRoutingBelt(manager, "사용한 출력 벨트", merger.OutputBelt, position, hasPosition);
        }
        else if (manager.HasComponent<Direction>(entity))
        {
            _text.AppendLine($"이송 방향  {DirectionName(manager.GetComponentData<Direction>(entity).dir)}");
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
        HasDroneStationTarget = TryGetDroneStation(manager, drone, out _, out bool docked);
        IsSelectedDroneDocked = docked;
        if (manager.HasComponent<DroneBatteryState>(drone))
        {
            using var battery = manager.CreateEntityQuery(typeof(DroneBatteryConfig));
            float current = manager.GetComponentData<DroneBatteryState>(drone).CurrentCharge;
            string capacity = battery.HasSingleton<DroneBatteryConfig>()
                ? $" / {battery.GetSingleton<DroneBatteryConfig>().MaximumCharge:0.##}" : string.Empty;
            _text.AppendLine($"배터리  {current:0.##}{capacity} 에너지");
        }
        if (manager.HasComponent<DroneActivityState>(drone))
        {
            string activity = manager.GetComponentData<DroneActivityState>(drone).Activity switch
            {
                DroneActivityKind.Moving => "이동 중",
                DroneActivityKind.Acting => "작업 수행 중",
                DroneActivityKind.Charging => "충전 중",
                DroneActivityKind.WaitingForCharge => "충전 대기",
                _ => "대기"
            };
            _text.AppendLine(activity);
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
        if (work.ItemType != ItemTypeEnum.None)
        {
            _text.AppendLine($"운반 배정량  {BuildingInfoItemCatalog.GetName(work.ItemType)} {work.AssignedQuantity}개");
        }
    }

    internal int? ReadExportAvailable(DroneTransportAreaEnum area, ItemTypeEnum item)
    {
        if (!CanSubmit())
        {
            return null;
        }

        var manager = _world.EntityManager;
        Entity source = _selection.Selected;
        if (!DroneTransportEndpointUtility.IsArea(manager, source, area))
        {
            return null;
        }

        var task = new DroneLogisticsTask { Kind = DroneLogisticsTaskKindEnum.StorageExport, Area = area, ItemType = item };
        // 일반 운반의 확보량은 목표 수량에 속한다. 실물 출발 재고는 수집 시점에 다시 검사한다.
        return DroneTransportEndpointUtility.SourceQuantity(manager, task, source);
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
