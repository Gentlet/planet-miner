using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

internal readonly struct BuildingInfoSlot
{
    public readonly ItemIndex Type;
    public readonly double Quantity;
    public readonly int FluidId;
    public readonly string FluidName;
    public string DisplayName => FluidName ?? BuildingInfoItemCatalog.GetName(Type);
    public readonly int SourceIndex;
    public readonly bool CanActivateStored;
    public readonly int ReservedQuantity;
    public readonly int MaximumStack;
    public readonly double RequiredQuantity;
    public readonly bool IsCatalyst;

    // 최소 설정량은 0.001이다. 이송 후 더 작은 양이 남아도 빈 슬롯처럼 0으로 표시하지 않는다.
    internal static string FormatAmount(double value) =>
        value > 0d && value < 0.001d ? value.ToString("G3") : value.ToString("0.###");

    public BuildingInfoSlot(ItemIndex type, int quantity, int sourceIndex = -1, bool canActivateStored = false,
        int reservedQuantity = 0, int maximumStack = 0, int requiredQuantity = 0, bool isCatalyst = false) : this()
    {
        Type = type;
        Quantity = quantity;
        SourceIndex = sourceIndex;
        CanActivateStored = canActivateStored;
        ReservedQuantity = reservedQuantity;
        MaximumStack = maximumStack;
        RequiredQuantity = requiredQuantity;
        IsCatalyst = isCatalyst;
    }

    public BuildingInfoSlot(in FluidRecipeAmount fluid, string name, double? available = null) : this()
    {
        FluidId = fluid.FluidId;
        FluidName = name;
        Quantity = available ?? fluid.Amount;
        RequiredQuantity = available.HasValue ? fluid.Amount : 0;
        SourceIndex = -1;
    }
}

internal readonly struct BuildingInfoRecipeChoice
{
    public readonly int Id;
    public readonly ItemIndex Output;
    public readonly float CraftTime;
    public readonly int FluidOutputId;
    public readonly string FluidOutputName;
    public readonly string DisplayName;
    public string OutputName => FluidOutputName ?? BuildingInfoItemCatalog.GetName(Output);
    public string Title => DisplayName ?? OutputName;

    public BuildingInfoRecipeChoice(in RecipeConfigElement recipe, ItemIndex output, int fluidOutputId = 0,
        string fluidOutputName = null, string displayName = null)
    {
        Id = recipe.Id;
        Output = output;
        CraftTime = recipe.CraftTime;
        FluidOutputId = fluidOutputId;
        FluidOutputName = fluidOutputName;
        DisplayName = displayName;
    }
}

public sealed partial class BuildingInfoController
{
    private readonly HashSet<FluidNetwork> _fluidNetworks = new();
    internal readonly List<BuildingInfoSlot> GeneralSlots = new();
    internal readonly List<BuildingInfoSlot> InputSlots = new();
    internal readonly List<BuildingInfoSlot> ProductSlots = new();
    internal readonly List<BuildingInfoSlot> DroneSlots = new();
    internal readonly List<BuildingInfoRecipeChoice> Recipes = new();
    internal bool HasPowerGridSection { get; private set; }
    internal BuildingInfoPowerGrid GridDisplay { get; private set; }
    internal readonly List<string> PowerParticipants = new();
    internal bool ShowPowerParticipants { get; set; }
    internal bool HasDroneStationTarget { get; private set; }
    internal bool IsSelectedDroneDocked { get; private set; }
    internal string StationChargingSummary { get; private set; }
    internal string DroneStationName { get; private set; }
    internal string DroneStationActionName { get; private set; }
    internal string DroneStationActionReason { get; private set; }
    internal string DroneStoreReason { get; private set; }
    internal (float Current, float Maximum)? DroneBattery { get; private set; }
    internal string FuelGenerationSummary { get; private set; }

    private void ReadInventorySlots(EntityManager manager, Entity entity)
    {
        if (manager.HasBuffer<StorageSlotElement>(entity))
        {
            ReadStorageSlots(manager, entity);
        }

        if (manager.HasBuffer<ProductSlotElement>(entity))
        {
            ReadProductSlots(manager, entity);
        }
    }

    private void ReadStorageSlots(EntityManager manager, Entity entity)
    {
        var items = manager.GetBuffer<StorageSlotElement>(entity, true);
        bool isStation = manager.HasComponent<DroneStation>(entity);
        bool canActivateStored = isStation && !manager.HasComponent<PreparingStationDemolition>(entity) &&
            !manager.HasComponent<PendingBuildingDemolition>(entity);
        bool isGeneralStorage = manager.HasComponent<GeneralItemStorage>(entity);
        int nonFuel = StationStorageUtility.NonFuelSlotCount(manager, entity, items.Length);
        int dedicatedStart = nonFuel - StationStorageUtility.ReadDedicatedCount(manager, entity);
        var docks = isStation && manager.HasBuffer<DockedDroneElement>(entity)
            ? manager.GetBuffer<DockedDroneElement>(entity, true) : default;
        var reservations = isStation && manager.HasBuffer<DroneStationReservedSlotElement>(entity)
            ? manager.GetBuffer<DroneStationReservedSlotElement>(entity, true) : default;

        if (docks.IsCreated)
        {
            ReadStationCharging(manager, entity, docks);
        }
        for (int index = 0; index < items.Length; index++)
        {
            var item = items[index];
            int reserved = reservations.IsCreated && index >= dedicatedStart && index < nonFuel
                ? DroneStationRelocationUtility.CountReservedDrones(reservations, index) : 0;
            _itemStackLimits.TryGetValue(item.ItemType, out int maximumStack);
            var slot = new BuildingInfoSlot(item.ItemType, item.Quantity, index,
                canActivateStored && index >= dedicatedStart && index < nonFuel && item.ItemType == ItemIndex.Drone && item.Quantity > 0,
                reserved, maximumStack);
            if (index >= nonFuel)
            {
                InputSlots.Add(slot);
            }
            else if (index >= dedicatedStart)
            {
                DroneSlots.Add(slot);
            }
            else
            {
                (isGeneralStorage ? GeneralSlots : InputSlots).Add(slot);
            }
        }
    }

    private void ReadStationCharging(EntityManager manager, Entity station, DynamicBuffer<DockedDroneElement> docks)
    {
        using var config = manager.CreateEntityQuery(typeof(DroneBatteryConfig));
        if (!config.HasSingleton<DroneBatteryConfig>())
        {
            return;
        }
        float maximum = config.GetSingleton<DroneBatteryConfig>().MaximumCharge;
        int docked = 0;
        int charging = 0;
        int powerWaiting = 0;
        int storageWaiting = 0;
        foreach (var entry in docks)
        {
            if (!StationStorageUtility.MatchesDockedWorker(manager, station, entry.Drone) ||
                manager.HasComponent<Disabled>(entry.Drone))
            {
                continue;
            }
            docked++;
            if (manager.GetComponentData<DroneBatteryState>(entry.Drone).CurrentCharge >= maximum)
            {
                var assignment = manager.GetComponentData<DroneWorkerAssignment>(entry.Drone);
                var cargo = manager.GetComponentData<DroneCargoState>(entry.Drone);
                if (assignment.Assignment == Entity.Null && cargo.Quantity == 0)
                {
                    storageWaiting++;
                }
            }
            else if (manager.GetComponentData<DroneActivityState>(entry.Drone).Activity == DroneActivityKind.Charging)
            {
                charging++;
            }
            else
            {
                powerWaiting++;
            }
        }
        StationChargingSummary = $"정박 {docked}기 / 충전 중 {charging}기 / 충전 대기 {powerWaiting}기 / 수납 대기 {storageWaiting}기";
    }

    private void ReadProductSlots(EntityManager manager, Entity entity)
    {
        var products = manager.GetBuffer<ProductSlotElement>(entity, true);
        int capacity = manager.HasComponent<MinerState>(entity) ? 1 : 0;
        if (HasCrafting && SelectedRecipe > 0)
        {
            using var registry = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement));
            if (registry.HasSingleton<RecipeRegistry>() &&
                RecipeConfigLookupUtility.TryGetRecipe(manager.GetBuffer<RecipeConfigElement>(registry.GetSingletonEntity(), true),
                    SelectedRecipe, out var recipe))
            {
                capacity = recipe.OutputCount;
            }
        }
        if (!products.IsEmpty)
        {
            capacity = System.Math.Max(capacity, products[products.Length - 1].SlotIndex + 1);
        }

        int productIndex = 0;
        for (int slotIndex = 0; slotIndex < capacity; slotIndex++)
        {
            if (productIndex < products.Length && products[productIndex].SlotIndex == slotIndex)
            {
                var product = products[productIndex++];
                ProductSlots.Add(new BuildingInfoSlot(product.ItemType, product.Quantity));
            }
            else
            {
                ProductSlots.Add(default);
            }
        }
    }

    private void ReadRecipeChoices(EntityManager manager, int buildingId)
    {
        if (!HasCrafting)
        {
            return;
        }

        using var registry = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement), typeof(RecipeOutputElement));
        if (!registry.HasSingleton<RecipeRegistry>())
        {
            return;
        }

        Entity entity = registry.GetSingletonEntity();
        var outputs = manager.GetBuffer<RecipeOutputElement>(entity, true);
        var names = _world.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Recipes?.Names;
        foreach (var recipe in manager.GetBuffer<RecipeConfigElement>(entity, true))
        {
            if (!recipe.CanSelectAt(buildingId))
            {
                continue;
            }
            if (recipe.TryGetPrimaryOutput(outputs, out var primary))
            {
                Recipes.Add(new BuildingInfoRecipeChoice(recipe, primary.ItemType, displayName: names?.GetValueOrDefault(recipe.Id)));
            }
            else if (recipe.FluidOutputs.Length > 0)
            {
                int fluidId = recipe.FluidOutputs[0].FluidId;
                Recipes.Add(new BuildingInfoRecipeChoice(recipe, ItemIndex.None, fluidId, ReadFluidName(manager, fluidId),
                    names?.GetValueOrDefault(recipe.Id)));
            }
        }
    }

    private static bool RecipeUsesFluid(EntityManager manager, int recipeId)
    {
        if (recipeId <= 0)
        {
            return false;
        }
        using var recipes = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement));
        return recipes.HasSingleton<RecipeRegistry>() &&
            RecipeConfigLookupUtility.TryGetRecipe(manager.GetBuffer<RecipeConfigElement>(recipes.GetSingletonEntity(), true), recipeId, out var recipe) &&
            (recipe.FluidIngredients.Length > 0 || recipe.FluidOutputs.Length > 0);
    }

    private static string ReadRecipeName(EntityManager manager, int recipeId)
    {
        if (recipeId == 0)
        {
            return "미선택";
        }
        if (RecipeGuide.Name(manager, recipeId) is string title) return title;

        using var registry = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement), typeof(RecipeOutputElement));
        if (registry.HasSingleton<RecipeRegistry>())
        {
            Entity owner = registry.GetSingletonEntity();
            if (RecipeConfigLookupUtility.TryGetRecipe(manager.GetBuffer<RecipeConfigElement>(owner, true), recipeId, out var recipe))
            {
                if (recipe.TryGetPrimaryOutput(manager.GetBuffer<RecipeOutputElement>(owner, true), out var primary))
                {
                    return BuildingInfoItemCatalog.GetName(primary.ItemType);
                }
                if (recipe.FluidOutputs.Length > 0)
                {
                    return ReadFluidName(manager, recipe.FluidOutputs[0].FluidId);
                }
            }
        }
        return "레시피 정보 준비 중";
    }

    private static string ReadFluidName(EntityManager manager, int fluidId)
    {
        return FluidConfigLoader.TryGetDefinition(manager, fluidId, out var definition)
            ? definition.DisplayName.ToString() : "유체 정보 준비 중";
    }

    private void AppendFluidStatus(EntityManager manager, Entity building)
    {
        if (!manager.HasComponent<FluidBuilding>(building))
        {
            return;
        }
        var config = manager.GetComponentData<FluidBuilding>(building).Config;
        switch (config.Role)
        {
            case FluidBuildingRole.Pump:
                if (manager.HasComponent<Direction>(building))
                {
                    var forward = manager.GetComponentData<Direction>(building).dir;
                    _text.AppendLine($"펌프 입력  {DirectionName(Opposite(forward))} / 출력  {DirectionName(forward)}");
                }
                _text.AppendLine($"설정 최대 이송량  {BuildingInfoSlot.FormatAmount(config.MaximumTransferPerSecond)} 유체 단위/초");
                break;
            case FluidBuildingRole.Tank:
                _text.AppendLine($"탱크 자체 용량  {BuildingInfoSlot.FormatAmount(config.NetworkCapacity)} 유체 단위");
                break;
            case FluidBuildingRole.WaterIntake:
                _text.AppendLine($"{ReadFluidName(manager, config.ProducedFluidId)} 생산  {BuildingInfoSlot.FormatAmount(config.AmountPerCycle)} 유체 단위/주기");
                _text.AppendLine($"취수기 출력 보관 한도  {BuildingInfoSlot.FormatAmount(config.OutputCapacity)} 유체 단위");
                break;
        }
        if (manager.HasBuffer<FluidInventoryElement>(building))
        {
            foreach (var row in manager.GetBuffer<FluidInventoryElement>(building, true))
            {
                string direction = row.Mode == FluidInventoryMode.Input ? "입력" : "출력";
                _text.AppendLine($"{direction}  {ReadFluidName(manager, row.FluidId)} {BuildingInfoSlot.FormatAmount(row.Amount)} 유체 단위");
            }
        }
        using var configQuery = manager.CreateEntityQuery(typeof(FluidConfig), typeof(FluidNetworkWorldState));
        if (configQuery.CalculateEntityCount() != 1)
        {
            _text.AppendLine("유체망 확인 중");
            return;
        }
        var state = manager.GetComponentObject<FluidNetworkWorldState>(configQuery.GetSingletonEntity());
        BuildingFluidPortText.Append(_text, manager, building, state);
        if (state.Topology.NetworkByBuilding.TryGetValue(building, out var network))
        {
            AppendFluidNetwork(manager, network, "유체망", state.MaximumSpan);
            return;
        }
        if (!state.ConnectionsByBuilding.TryGetValue(building, out var connections) || connections.Count == 0)
        {
            AppendFluidNetwork(manager, null, "유체망", state.MaximumSpan);
            return;
        }

        if (config.Role == FluidBuildingRole.Pump)
        {
            AppendPumpNetworks(manager, state, connections);
            return;
        }

        _fluidNetworks.Clear();
        foreach (var connection in connections)
        {
            if (state.Topology.NetworkByBuilding.TryGetValue(connection.Storage, out var connected) && _fluidNetworks.Add(connected))
            {
                AppendFluidNetwork(manager, connected, "유체망", state.MaximumSpan);
            }
        }
    }

    private void AppendPumpNetworks(EntityManager manager, FluidNetworkWorldState state, List<FluidBuildingConnection> connections)
    {
        FluidPumpConnectionUtility.TryGetEnds(connections, out var input, out var output);
        state.Topology.NetworkByBuilding.TryGetValue(input.Storage, out var source);
        state.Topology.NetworkByBuilding.TryGetValue(output.Storage, out var target);
        if (source != null && ReferenceEquals(source, target))
        {
            AppendFluidNetwork(manager, source, "입력/출력 공통 유체망", state.MaximumSpan);
            return;
        }

        AppendFluidNetwork(manager, source, "입력 유체망", state.MaximumSpan);
        AppendFluidNetwork(manager, target, "출력 유체망", state.MaximumSpan);
    }

    private void AppendFluidNetwork(EntityManager manager, FluidNetwork network, string label, int maximumSpan)
    {
        if (network == null)
        {
            FluidNetworks.Add((label, "미연결", 0, 0));
            return;
        }

        string fluid = network.FluidId == 0 ? "비어 있음" : ReadFluidName(manager, network.FluidId);
        string status = network.ExceedsSpan ? $"연결됨 / {fluid} / 범위 초과 (최대 {maximumSpan}칸)" : $"연결됨 / {fluid}";
        FluidNetworks.Add((label, status, network.Amount, network.Capacity));
    }

    internal void ReadRecipeStacks(int recipeId, List<BuildingInfoSlot> input, List<BuildingInfoSlot> output)
    {
        input.Clear();
        output.Clear();
        if (!CanSubmit() || recipeId <= 0)
        {
            return;
        }

        var manager = _world.EntityManager;
        using var registry = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement),
            typeof(RecipeIngredientElement), typeof(RecipeOutputElement));
        if (!registry.HasSingleton<RecipeRegistry>())
        {
            return;
        }

        Entity entity = registry.GetSingletonEntity();
        if (!RecipeConfigLookupUtility.TryGetRecipe(manager.GetBuffer<RecipeConfigElement>(entity, true), recipeId, out var recipe))
        {
            return;
        }

        var ingredients = manager.GetBuffer<RecipeIngredientElement>(entity, true);
        for (int index = recipe.IngredientStart; index < recipe.IngredientStart + recipe.IngredientCount; index++)
        {
            var ingredient = ingredients[index];
            input.Add(new BuildingInfoSlot(ingredient.ItemType, ingredient.Amount, isCatalyst: ingredient.IsCatalyst));
        }
        var outputs = manager.GetBuffer<RecipeOutputElement>(entity, true);
        for (int index = recipe.OutputStart; index < recipe.OutputStart + recipe.OutputCount; index++)
        {
            var product = outputs[index];
            output.Add(new BuildingInfoSlot(product.ItemType, product.Amount));
        }
        foreach (var fluid in recipe.FluidIngredients)
        {
            input.Add(new BuildingInfoSlot(fluid, ReadFluidName(manager, fluid.FluidId)));
        }
        foreach (var fluid in recipe.FluidOutputs)
        {
            output.Add(new BuildingInfoSlot(fluid, ReadFluidName(manager, fluid.FluidId)));
        }
    }

    private static bool TryGetDroneStation(EntityManager manager, Entity drone, out Entity station, out bool docked)
    {
        station = Entity.Null;
        docked = false;
        if (!manager.HasComponent<DroneWorker>(drone))
        {
            return false;
        }

        if (manager.HasComponent<DroneDocked>(drone))
        {
            station = manager.GetComponentData<DroneDocked>(drone).Station;
            docked = true;
            return DroneSchedulingUtility.IsActiveEntity(manager, station) && manager.HasComponent<DroneStation>(station) &&
                !manager.HasComponent<PendingBuildingDemolition>(station);
        }

        if (!manager.HasComponent<GridPosition>(drone) || !manager.HasComponent<LocalTransform>(drone))
        {
            return false;
        }

        var position = manager.GetComponentData<GridPosition>(drone).Value;
        float3 actual = manager.GetComponentData<LocalTransform>(drone).Position;
        if (!math.all(math.isfinite(actual)) || !math.all(math.floor(actual.xy) == position))
        {
            return false;
        }

        using var stations = manager.CreateEntityQuery(typeof(DroneStation), typeof(GridPosition),
            typeof(BuildingFootprint));
        using var entities = stations.ToEntityArray(Allocator.Temp);
        foreach (Entity candidate in entities)
        {
            if (manager.HasComponent<PendingBuildingDemolition>(candidate))
            {
                continue;
            }
            var origin = manager.GetComponentData<GridPosition>(candidate).Value;
            var footprint = manager.GetComponentData<BuildingFootprint>(candidate);
            var direction = BuildingFootprintUtility.GetFootprintDirection(manager, candidate);
            if (BuildingFootprintUtility.Contains(origin, footprint.GetEffectiveSize(direction), position))
            {
                station = candidate;
                return true;
            }
        }
        return false;
    }
}
