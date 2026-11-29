using System;
using System.Collections.Generic;
using Unity.Entities;

/// <summary>Decision의 재고와 공간을 같은 틱의 공급/소비 요청에 배정한다.</summary>
[UpdateInGroup(typeof(BuildingReservationGroup))]
public partial class FluidTransferReservationSystem : SystemBase
{
    private EntityQuery _configuration;

    protected override void OnCreate()
    {
        _configuration = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>(), ComponentType.ReadOnly<FluidTransferCandidateElement>(),
            ComponentType.ReadOnly<FluidTransferEndpointSnapshotElement>(), ComponentType.ReadWrite<FluidTransferReservationElement>());
        RequireForUpdate(_configuration);
    }

    protected override void OnUpdate()
    {
        Entity owner = _configuration.GetSingletonEntity();
        var results = EntityManager.GetBuffer<FluidTransferReservationElement>(owner);
        results.Clear();
        var candidates = EntityManager.GetBuffer<FluidTransferCandidateElement>(owner, true);
        if (candidates.Length == 0)
        {
            return;
        }

        var endpoints = EntityManager.GetBuffer<FluidTransferEndpointSnapshotElement>(owner, true);
        var balances = new List<FluidTransferBalance>(endpoints.Length);
        for (int i = 0; i < endpoints.Length; i++)
        {
            var snapshot = endpoints[i];
            balances.Add(new FluidTransferBalance
            {
                EndpointIndex = i, FluidId = snapshot.FluidId, Amount = snapshot.Amount,
                RemainingSend = snapshot.Amount, RemainingReceive = Math.Max(0, snapshot.Capacity - snapshot.Amount)
            });
        }

        var budgets = new Dictionary<(Entity Building, FluidInventoryMode Mode), FluidTransferBudget>();
        var supply = new List<FluidTransferRequest>();
        var consumption = new List<FluidTransferRequest>();
        var offers = new List<FluidTransferRequest>(candidates.Length);
        foreach (var candidate in candidates)
        {
            var source = endpoints[candidate.SourceIndex].Endpoint;
            var target = endpoints[candidate.TargetIndex].Endpoint;
            var request = new FluidTransferRequest
            {
                Source = balances[candidate.SourceIndex], Target = balances[candidate.TargetIndex],
                ConnectionOrder = candidate.ConnectionOrder, RemainingLimit = candidate.Limit,
                CompleteInputAt = candidate.CompleteInputAt
            };
            var building = source.IsNetwork ? target : source;
            if (!building.IsNetwork)
            {
                var key = (building.Building, building.Mode);
                if (!budgets.TryGetValue(key, out var budget))
                {
                    budget = new FluidTransferBudget { Remaining = candidate.Limit };
                    budgets.Add(key, budget);
                }
                request.DirectionBudget = budget;
            }
            (source.IsNetwork ? consumption : supply).Add(request);
            offers.Add(request);
        }

        // 빈 망의 유체 순번은 공급원/펌프 전체에서 정한다. 두 배정은 같은 도착 공간을 사용하고
        // 공급으로 늘어난 잔량도, 출고로 생긴 공간도 이번 틱 예산에는 더하지 않는다.
        FluidTransferAllocation.SelectTargetTypes(offers);
        var reservations = new List<FluidTransferReservationElement>();
        FluidTransferAllocation.Allocate(supply, balances, reservations);
        FluidTransferAllocation.Allocate(consumption, balances, reservations);
        foreach (var reservation in reservations)
        {
            results.Add(reservation);
        }
    }
}
