using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>공개된 연결과 Command/Power 뒤 Decision에서 읽은 재고/공간으로 이송 후보를 작성한다.</summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
[UpdateAfter(typeof(CrafterDecisionSystem))]
public partial class FluidTransferDecisionSystem : SystemBase
{
    private EntityQuery _configuration;
    private EntityQuery _recipeRegistry;

    protected override void OnCreate()
    {
        _configuration = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>(),
            ComponentType.ReadWrite<FluidTransferEndpointSnapshotElement>(), ComponentType.ReadWrite<FluidTransferCandidateElement>());
        _recipeRegistry = GetEntityQuery(ComponentType.ReadOnly<RecipeRegistry>(), ComponentType.ReadOnly<RecipeConfigElement>());
        RequireForUpdate(_configuration);
    }

    protected override void OnUpdate()
    {
        Entity owner = _configuration.GetSingletonEntity();
        var endpoints = EntityManager.GetBuffer<FluidTransferEndpointSnapshotElement>(owner);
        var candidates = EntityManager.GetBuffer<FluidTransferCandidateElement>(owner);
        endpoints.Clear();
        candidates.Clear();
        float elapsed = math.clamp(SystemAPI.Time.DeltaTime, 0f, GameConstants.MaxSimulationDeltaTime);
        if (elapsed <= 0 || !EntityManager.HasComponent<FluidNetworkWorldState>(owner))
        {
            return;
        }

        var state = EntityManager.GetComponentObject<FluidNetworkWorldState>(owner);
        if (state.ConnectionsByBuilding.Count == 0)
        {
            return;
        }
        var recipes = _recipeRegistry.IsEmptyIgnoreFilter ? default :
            EntityManager.GetBuffer<RecipeConfigElement>(_recipeRegistry.GetSingletonEntity(), true);
        var definitions = EntityManager.GetBuffer<FluidDefinitionElement>(owner, true);
        var demands = GetComponentLookup<PowerDemand>(true);
        var supplies = GetComponentLookup<PowerSupplyResult>(true);
        var decision = new TransferCandidates(endpoints, candidates);
        foreach (var (building, connections) in state.ConnectionsByBuilding)
        {
            if (EntityManager.HasComponent<PendingBuildingDemolition>(building))
            {
                continue;
            }
            var config = EntityManager.GetComponentData<FluidBuilding>(building).Config;
            if (config.Role == FluidBuildingRole.Pump &&
                FluidPumpConnectionUtility.TryGetNetworks(EntityManager, state, building, out var source, out var target, out ulong order))
            {
                double seconds = PowerFrameUtility.GetPoweredDeltaTime(building, elapsed, demands, supplies);
                int sourceIndex = decision.GetOrAddNetwork(source);
                int targetIndex = decision.GetOrAddNetwork(target);
                decision.Add(sourceIndex, targetIndex, config.MaximumTransferPerSecond * seconds, order);
            }
            else if (config.Role == FluidBuildingRole.WaterIntake)
            {
                var inventory = EntityManager.GetBuffer<FluidInventoryElement>(building, true);
                int output = decision.GetOrAddInventory(building, config.ProducedFluidId, FluidInventoryMode.Output, inventory, 0);
                foreach (var (network, access) in ReadConnectedNetworks(state, connections))
                {
                    if (access.TryGetOrder(config.ProducedFluidId, FluidInventoryMode.Output, out ulong connectionOrder))
                        decision.Add(output, decision.GetOrAddNetwork(network), config.MaximumTransferPerSecond * elapsed, connectionOrder);
                }
            }
            else if (config.Role == FluidBuildingRole.Crafter && recipes.IsCreated &&
                RecipeConfigLookupUtility.TryGetRecipe(recipes, EntityManager.GetComponentData<CrafterState>(building).SelectedRecipeId, out var recipe) &&
                recipe.IsUnlocked && (recipe.FluidIngredients.Length > 0 || recipe.FluidOutputs.Length > 0))
            {
                var inventory = EntityManager.GetBuffer<FluidInventoryElement>(building, true);
                PlanCrafterTransfers(decision, building, config, recipe, inventory, definitions,
                    ReadConnectedNetworks(state, connections), elapsed, EntityManager.HasComponent<CrafterRecipeInputHold>(building));
            }
        }
    }

    private static void PlanCrafterTransfers(TransferCandidates decision, Entity building, in BuildingFluidConfig config,
        in RecipeConfigElement recipe, in DynamicBuffer<FluidInventoryElement> inventory,
        in DynamicBuffer<FluidDefinitionElement> definitions, Dictionary<FluidNetwork, NetworkAccess> networks,
        double elapsed, bool holdInput)
    {
        double inputLimit = config.InputPerSecond * elapsed;
        double outputLimit = config.OutputPerSecond * elapsed;
        // 제작 착수로 새로 생길 공간과 이 틱 생산품은 다음 Decision의 입력이다.
        foreach (var (network, access) in networks)
        {
            int endpoint = decision.GetOrAddNetwork(network);
            if (network.Amount == 0)
            {
                foreach (var output in recipe.FluidOutputs)
                {
                    if (!access.TryGetOrder(output.FluidId, FluidInventoryMode.Output, out ulong order)) continue;
                    int source = decision.GetOrAddInventory(building, output.FluidId, FluidInventoryMode.Output, inventory, 0);
                    decision.Add(source, endpoint, outputLimit, order);
                }
                continue;
            }

            int fluidId = network.FluidId;
            double required = FluidInventoryUtility.GetRecipeAmount(recipe.FluidIngredients, fluidId);
            bool isOutput = FluidInventoryUtility.GetRecipeAmount(recipe.FluidOutputs, fluidId) > 0;
            double available = FluidInventoryUtility.GetAmount(inventory, fluidId, FluidInventoryMode.Input);
            if (required > 0 && (!isOutput || available < required) &&
                access.TryGetOrder(fluidId, FluidInventoryMode.Input, out ulong inputOrder))
            {
                if (!holdInput && FluidConfigLoader.TryGetDefinition(definitions, fluidId, out var definition))
                {
                    double capacity = FluidInventoryUtility.InputCapacity(required, definition.MaxStack, isOutput);
                    int target = decision.GetOrAddInventory(building, fluidId, FluidInventoryMode.Input, inventory, capacity);
                    // 입력 전용도 한 주기분이 모자라면 마지막 미세 이송을 허용한다. 추가 비축에는 보정을 쓰지 않는다.
                    decision.Add(endpoint, target, inputLimit, inputOrder, available < required ? required : 0);
                }
            }
            else if (isOutput && access.TryGetOrder(fluidId, FluidInventoryMode.Output, out ulong outputOrder))
            {
                int source = decision.GetOrAddInventory(building, fluidId, FluidInventoryMode.Output, inventory, 0);
                decision.Add(source, endpoint, outputLimit, outputOrder);
            }
        }
    }

    private Dictionary<FluidNetwork, NetworkAccess> ReadConnectedNetworks(FluidNetworkWorldState state,
        List<FluidBuildingConnection> connections)
    {
        var networks = new Dictionary<FluidNetwork, NetworkAccess>();
        foreach (var connection in connections)
        {
            if (!FluidTransferEndpointUtility.TryGetConnectedNetwork(EntityManager, state, connection.Storage, out var network))
                continue;
            networks.TryGetValue(network, out var access);
            access.Include(connection);
            networks[network] = access;
        }
        return networks;
    }

    // 같은 망에 여러 면이 닿아도 한 번만 제안한다. 최초 순번은 그 이송을 허용하는 면에서만 고른다.
    private struct NetworkAccess
    {
        private ulong _unrestrictedOrder;
        private Dictionary<(int FluidId, FluidInventoryMode Mode), ulong> _orders;

        internal void Include(in FluidBuildingConnection connection)
        {
            if (connection.Port.FluidId == 0)
            {
                if (_unrestrictedOrder == 0 || connection.Order < _unrestrictedOrder)
                    _unrestrictedOrder = connection.Order;
                return;
            }
            _orders ??= new Dictionary<(int, FluidInventoryMode), ulong>();
            var key = (connection.Port.FluidId, connection.Port.Mode);
            if (!_orders.TryGetValue(key, out var previous) || connection.Order < previous)
                _orders[key] = connection.Order;
        }

        internal readonly bool TryGetOrder(int fluidId, FluidInventoryMode mode, out ulong order)
        {
            order = _unrestrictedOrder;
            return _orders == null || _orders.TryGetValue((fluidId, mode), out order);
        }
    }

    private sealed class TransferCandidates
    {
        private readonly DynamicBuffer<FluidTransferEndpointSnapshotElement> _endpoints;
        private readonly DynamicBuffer<FluidTransferCandidateElement> _candidates;
        private readonly Dictionary<FluidNetwork, int> _networks = new();
        private readonly Dictionary<(Entity Building, int FluidId, FluidInventoryMode Mode), int> _inventories = new();

        public TransferCandidates(DynamicBuffer<FluidTransferEndpointSnapshotElement> endpoints,
            DynamicBuffer<FluidTransferCandidateElement> candidates)
        {
            _endpoints = endpoints;
            _candidates = candidates;
        }

        public int GetOrAddNetwork(FluidNetwork network)
        {
            if (!_networks.TryGetValue(network, out int index))
            {
                index = _endpoints.Length;
                _networks.Add(network, index);
                _endpoints.Add(new FluidTransferEndpointSnapshotElement
                {
                    Endpoint = new FluidTransferEndpoint(network.Members[0].Building),
                    FluidId = network.Amount > 0 ? network.FluidId : 0,
                    Amount = network.Amount,
                    Capacity = network.Capacity
                });
            }
            return index;
        }

        public int GetOrAddInventory(Entity entity, int fluidId, FluidInventoryMode mode, in DynamicBuffer<FluidInventoryElement> inventory,
            double capacity)
        {
            var key = (entity, fluidId, mode);
            if (!_inventories.TryGetValue(key, out int index))
            {
                index = _endpoints.Length;
                _inventories.Add(key, index);
                _endpoints.Add(new FluidTransferEndpointSnapshotElement
                {
                    Endpoint = new FluidTransferEndpoint(entity, fluidId, mode),
                    FluidId = fluidId,
                    Amount = FluidInventoryUtility.GetAmount(inventory, fluidId, mode),
                    Capacity = capacity
                });
            }
            return index;
        }

        public void Add(int sourceIndex, int targetIndex, double limit, ulong order, double completeInputAt = 0)
        {
            var source = _endpoints[sourceIndex];
            var target = _endpoints[targetIndex];
            if (limit <= 0 || source.Amount <= 0 || target.Capacity <= target.Amount ||
                (target.FluidId != 0 && target.FluidId != source.FluidId))
            {
                return;
            }
            _candidates.Add(new FluidTransferCandidateElement
            {
                SourceIndex = sourceIndex, TargetIndex = targetIndex, ConnectionOrder = order,
                Limit = limit, CompleteInputAt = completeInputAt
            });
        }
    }
}
