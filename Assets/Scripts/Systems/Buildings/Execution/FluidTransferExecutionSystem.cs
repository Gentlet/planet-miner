using System;
using System.Collections.Generic;
using Unity.Entities;

/// <summary>재료 차감 뒤의 실제 수량에 승인된 이송 예약을 적용할 계획을 준비한다.</summary>
[UpdateInGroup(typeof(BuildingExecutionGroup))]
[UpdateAfter(typeof(CrafterExecutionSystem))]
public partial class FluidTransferExecutionSystem : SystemBase
{
    private EntityQuery _configuration;

    protected override void OnCreate()
    {
        _configuration = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>(), ComponentType.ReadOnly<FluidTransferEndpointSnapshotElement>(),
            ComponentType.ReadOnly<FluidTransferReservationElement>(), ComponentType.ReadWrite<FluidTransferApplyPlanElement>());
        RequireForUpdate(_configuration);
    }

    protected override void OnUpdate()
    {
        Entity owner = _configuration.GetSingletonEntity();
        var plan = EntityManager.GetBuffer<FluidTransferApplyPlanElement>(owner);
        plan.Clear();

        var reservations = EntityManager.GetBuffer<FluidTransferReservationElement>(owner, true);
        if (reservations.Length > 0)
        {
            var state = EntityManager.GetComponentObject<FluidNetworkWorldState>(owner);
            var snapshots = EntityManager.GetBuffer<FluidTransferEndpointSnapshotElement>(owner, true);
            PrepareTransfers(state, snapshots, reservations, plan);
        }
    }

    private void PrepareTransfers(FluidNetworkWorldState state, in DynamicBuffer<FluidTransferEndpointSnapshotElement> snapshots,
        in DynamicBuffer<FluidTransferReservationElement> reservations, DynamicBuffer<FluidTransferApplyPlanElement> plan)
    {
        var endpoints = new FluidTransferApplyPlanElement[snapshots.Length];
        var valid = new bool[snapshots.Length];
        var participating = new bool[snapshots.Length];
        var groups = new int[snapshots.Length];
        for (int i = 0; i < snapshots.Length; i++)
        {
            var snapshot = snapshots[i];
            valid[i] = FluidTransferEndpointUtility.TryRead(EntityManager, state, snapshot.Endpoint, out int fluidId, out double amount) &&
                fluidId == snapshot.FluidId && (amount == snapshot.Amount ||
                    (!snapshot.Endpoint.IsNetwork && snapshot.Endpoint.Mode == FluidInventoryMode.Input && amount < snapshot.Amount));
            endpoints[i] = new FluidTransferApplyPlanElement
            {
                Endpoint = snapshot.Endpoint, BeforeFluidId = fluidId, AfterFluidId = fluidId,
                BeforeAmount = amount, AfterAmount = amount
            };
            groups[i] = i;
        }

        // 승인량을 공유하는 경로는 함께 검증한다. 일부만 반영하면 다른 경로가 받은 예산과 달라진다.
        foreach (var reservation in reservations)
        {
            participating[reservation.SourceIndex] = true;
            participating[reservation.TargetIndex] = true;
            int sourceGroup = FindGroup(groups, reservation.SourceIndex);
            int targetGroup = FindGroup(groups, reservation.TargetIndex);
            groups[targetGroup] = sourceGroup;
        }
        var blocked = new HashSet<int>();
        for (int i = 0; i < groups.Length; i++)
        {
            endpoints[i].Group = FindGroup(groups, i);
            if (!valid[i])
            {
                blocked.Add(endpoints[i].Group);
            }
        }

        // 같은 승인 순서로 정산하되, 제작기가 이미 사용한 재료 때문에 실제 정산 시작값이 달라질 수 있다.
        var request = new FluidTransferRequest { Source = new FluidTransferBalance(), Target = new FluidTransferBalance() };
        foreach (var reservation in reservations)
        {
            ref var source = ref endpoints[reservation.SourceIndex];
            ref var target = ref endpoints[reservation.TargetIndex];
            if (blocked.Contains(source.Group))
            {
                continue;
            }
            // 예약 기준과 수량이 같으면 검증된 전후 값을 그대로 쓴다. 양쪽 변화량을 다시 한도로 쓰면 반올림이 달라진다.
            if (source.AfterAmount == reservation.SourceBefore && target.AfterAmount == reservation.TargetBefore)
            {
                target.AfterFluidId = source.AfterFluidId;
                source.AfterAmount = reservation.SourceAfter;
                target.AfterAmount = reservation.TargetAfter;
                continue;
            }
            double availableSpace = Math.Max(0, snapshots[reservation.TargetIndex].Capacity - target.AfterAmount);
            request.Source.Amount = source.AfterAmount;
            request.Source.RemainingSend = Math.Min(source.AfterAmount, reservation.Debit);
            request.Target.Amount = target.AfterAmount;
            request.Target.RemainingReceive = Math.Min(availableSpace, reservation.Credit);
            request.RemainingLimit = reservation.Debit;
            request.CompleteInputAt = reservation.CompleteInputAt;
            if (!FluidTransferAllocation.TryCalculateSettlement(request, request.Source.RemainingSend, out var settlement,
                    request.Target.RemainingReceive))
            {
                blocked.Add(source.Group);
                continue;
            }
            target.AfterFluidId = source.AfterFluidId;
            source.AfterAmount = settlement.SourceAmount;
            target.AfterAmount = settlement.TargetAmount;
        }

        for (int i = 0; i < endpoints.Length; i++)
        {
            var endpoint = endpoints[i];
            if (participating[i] && !blocked.Contains(endpoint.Group))
            {
                plan.Add(endpoint);
            }
        }
    }

    private static int FindGroup(int[] groups, int index)
    {
        while (groups[index] != index)
        {
            groups[index] = groups[groups[index]];
            index = groups[index];
        }
        return index;
    }
}
