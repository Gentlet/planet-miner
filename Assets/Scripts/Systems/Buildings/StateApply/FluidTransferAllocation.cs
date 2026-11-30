using System;
using System.Collections.Generic;
using static FluidQuantityMath;

internal sealed class FluidTransferBalance
{
    public int EndpointIndex;
    public int FluidId;
    public double Amount;
    public double RemainingSend;
    public double RemainingReceive;
    public double Sent;
    public double Received;
    public int SendCount;
    public int ReceiveCount;
}

internal sealed class FluidTransferRequest
{
    public FluidTransferBalance Source;
    public FluidTransferBalance Target;
    public ulong ConnectionOrder;
    public double RemainingLimit;
    public FluidTransferBudget DirectionBudget;
    public double CompleteInputAt;
    public double RoundShare;
}

/// <summary>제작기 한 대의 한 방향 한도를 같은 틱의 모든 유체와 이송 요청이 공유한다.</summary>
internal sealed class FluidTransferBudget
{
    public double Remaining;
    public int RequestCount;
}

/// <summary>같은 단계의 출발 잔량과 도착 공간을 개별 예산으로 중재한다. 도착량은 다음 이송의 출발 예산이 아니다.</summary>
internal static class FluidTransferAllocation
{
    private const double RelativeSettlementTolerance = 1e-9;
    private const double MaximumSettlementRoundoff = 1e-9;

    internal static void Allocate(List<FluidTransferRequest> requests, List<FluidTransferBalance> balances,
        List<FluidTransferReservationElement> reservations = null)
    {
        SelectTargetTypes(requests);
        for (int round = 0; round < requests.Count; round++)
        {
            foreach (var balance in balances)
            {
                balance.SendCount = 0;
                balance.ReceiveCount = 0;
            }
            foreach (var request in requests)
            {
                if (request.DirectionBudget != null)
                {
                    request.DirectionBudget.RequestCount = 0;
                }
            }
            foreach (var request in requests)
            {
                if (IsEligible(request))
                {
                    if (!TryCalculateSettlement(request, MaximumTransfer(request), out _))
                    {
                        request.RemainingLimit = 0;
                        continue;
                    }
                    request.Source.SendCount++;
                    request.Target.ReceiveCount++;
                    if (request.DirectionBudget != null)
                    {
                        request.DirectionBudget.RequestCount++;
                    }
                }
            }
            double smallestShare = double.MaxValue;
            foreach (var request in requests)
            {
                if (!IsEligible(request))
                {
                    continue;
                }
                double share = Math.Min(request.RemainingLimit, request.Source.RemainingSend / request.Source.SendCount);
                share = Math.Min(share, request.Target.RemainingReceive / request.Target.ReceiveCount);
                if (request.DirectionBudget != null)
                {
                    share = Math.Min(share, request.DirectionBudget.Remaining / request.DirectionBudget.RequestCount);
                }
                request.RoundShare = share;
                smallestShare = Math.Min(smallestShare, share);
            }
            if (smallestShare == double.MaxValue)
            {
                return;
            }
            // 최소 몫을 정한 경로가 정산 가능하면 기존 공통 몫과 접속 순서를 유지한다.
            bool useCommonShare = false;
            foreach (var request in requests)
            {
                if (IsEligible(request) && request.RoundShare == smallestShare &&
                    TryCalculateSettlement(request, smallestShare, out _))
                {
                    useCommonShare = true;
                    break;
                }
            }
            if (!useCommonShare)
            {
                SetConnectedGroupShares(requests);
            }
            bool transferred = false;
            foreach (var request in requests)
            {
                double share = useCommonShare ? smallestShare : request.RoundShare;
                if (!IsEligible(request) || !TryCalculateSettlement(request, Math.Min(share, MaximumTransfer(request)), out var settlement))
                {
                    continue;
                }
                if (request.DirectionBudget != null)
                {
                    request.DirectionBudget.Remaining -= settlement.Debit;
                }
                request.RemainingLimit -= settlement.Debit;
                request.Source.RemainingSend -= settlement.Debit;
                request.Target.RemainingReceive -= settlement.Credit;
                reservations?.Add(new FluidTransferReservationElement
                {
                    SourceIndex = request.Source.EndpointIndex,
                    TargetIndex = request.Target.EndpointIndex,
                    Debit = settlement.Debit,
                    Credit = settlement.Credit,
                    CompleteInputAt = request.CompleteInputAt,
                    SourceBefore = request.Source.Amount,
                    TargetBefore = request.Target.Amount,
                    SourceAfter = settlement.SourceAmount,
                    TargetAfter = settlement.TargetAmount
                });
                request.Source.Amount = settlement.SourceAmount;
                request.Target.Amount = settlement.TargetAmount;
                request.Source.Sent += settlement.Debit;
                request.Target.Received += settlement.Credit;
                transferred = true;
            }
            if (!transferred)
            {
                return;
            }
        }
    }

    // 한 망의 표현 간격 때문에 최소 몫을 쓸 수 없다. 원본 잔량·도착 공간·방향 예산을
    // 직간접으로 공유하는 요청끼리는 같은 최소 몫을 유지하고 독립된 경로만 진행시킨다.
    private static void SetConnectedGroupShares(List<FluidTransferRequest> requests)
    {
        var parents = new int[requests.Count];
        var ownerByBudget = new Dictionary<object, int>();
        for (int i = 0; i < requests.Count; i++)
        {
            parents[i] = i;
            var request = requests[i];
            if (!IsEligible(request))
            {
                continue;
            }
            JoinBudget(i, request.Source);
            JoinBudget(i, request.Target);
            if (request.DirectionBudget != null)
            {
                JoinBudget(i, request.DirectionBudget);
            }
        }
        for (int i = 0; i < requests.Count; i++)
        {
            requests[i].RoundShare = requests[FindGroup(parents, i)].RoundShare;
        }

        void JoinBudget(int index, object budget)
        {
            if (!ownerByBudget.TryGetValue(budget, out int owner))
            {
                ownerByBudget.Add(budget, index);
                return;
            }
            int group = FindGroup(parents, index);
            int other = FindGroup(parents, owner);
            parents[other] = group;
            requests[group].RoundShare = Math.Min(requests[group].RoundShare, requests[other].RoundShare);
        }
    }

    internal static int FindGroup(int[] groups, int index)
    {
        while (groups[index] != index)
        {
            groups[index] = groups[groups[index]];
            index = groups[index];
        }
        return index;
    }

    internal static void SelectTargetTypes(List<FluidTransferRequest> requests)
    {
        requests.Sort((first, second) =>
        {
            int order = first.ConnectionOrder.CompareTo(second.ConnectionOrder);
            return order != 0 ? order : first.Source.FluidId.CompareTo(second.Source.FluidId);
        });
        foreach (var request in requests)
        {
            if (request.Target.FluidId == 0 && request.Source.RemainingSend > 0 &&
                request.Target.RemainingReceive > 0 && HasRemainingLimit(request) &&
                TryCalculateSettlement(request, MaximumTransfer(request), out _))
            {
                request.Target.FluidId = request.Source.FluidId;
            }
        }
    }

    private static bool IsEligible(FluidTransferRequest request)
    {
        return HasRemainingLimit(request) && request.Source.RemainingSend > 0 &&
            request.Target.RemainingReceive > 0 && request.Source.FluidId == request.Target.FluidId;
    }

    private static bool HasRemainingLimit(FluidTransferRequest request) =>
        request.RemainingLimit > 0 && (request.DirectionBudget == null || request.DirectionBudget.Remaining > 0);

    private static double MaximumTransfer(FluidTransferRequest request)
    {
        double limit = Math.Min(request.RemainingLimit, Math.Min(request.Source.RemainingSend, request.Target.RemainingReceive));
        return request.DirectionBudget == null ? limit : Math.Min(limit, request.DirectionBudget.Remaining);
    }

    internal static bool TryCalculateSettlement(FluidTransferRequest request, double limit,
        out (double SourceAmount, double TargetAmount, double Debit, double Credit) settlement, double maximumCredit = double.MaxValue)
    {
        limit = Math.Min(limit, request.Source.Amount);
        return TryCalculateOrdinarySettlement(request, limit, maximumCredit, out settlement) ||
            TryCompleteSharedInput(request, limit, maximumCredit, out settlement);
    }

    private static bool TryCalculateOrdinarySettlement(FluidTransferRequest request, double limit, double maximumCredit,
        out (double SourceAmount, double TargetAmount, double Debit, double Credit) settlement)
    {
        settlement = default;
        double source = request.Source.Amount;
        double target = request.Target.Amount;
        // 양쪽 실재고의 표현 간격으로 내림한다. 큰 망이 작은 요청만큼 변하지 않으면 양쪽 모두 적용을 보류한다.
        for (int attempt = 0; attempt < 3 && limit > 0; attempt++)
        {
            double nextSource = source - limit;
            if (AdditionRoundoff(source, -limit, nextSource) > 0)
            {
                nextSource = AdjacentAmount(nextSource, 1);
            }
            double debit = source - nextSource;
            if (debit <= 0 || debit > limit)
            {
                return false;
            }

            double receivable = AdditionRoundoff(source, -nextSource, debit) < 0 ? AdjacentAmount(debit, -1) : debit;
            receivable = Math.Min(receivable, maximumCredit);
            double nextTarget = target + receivable;
            if (AdditionRoundoff(target, receivable, nextTarget) < 0)
            {
                nextTarget = AdjacentAmount(nextTarget, -1);
            }
            double credit = nextTarget - target;
            if (credit <= 0 || credit > debit || credit > maximumCredit)
            {
                return false;
            }
            double maximumLoss = Math.Min(MaximumSettlementRoundoff, debit * RelativeSettlementTolerance);
            if (HasConservedTotal(source, target, nextSource, nextTarget, maximumLoss))
            {
                settlement = (nextSource, nextTarget, debit, credit);
                return true;
            }
            limit = AdditionRoundoff(nextTarget, -target, credit) < 0 ? AdjacentAmount(credit, -1) : credit;
        }
        return false;
    }

    private static bool TryCompleteSharedInput(FluidTransferRequest request, double limit, double maximumCredit,
        out (double SourceAmount, double TargetAmount, double Debit, double Credit) settlement)
    {
        settlement = default;
        double target = request.Target.Amount;
        double credit = request.CompleteInputAt - target;
        if (credit <= 0 || credit > MaximumSettlementRoundoff || credit > limit || credit > maximumCredit)
        {
            return false;
        }

        // 1회분 직전의 마지막 이송에서만 출발망 차감량을 올림한다. 수신량은 부족분 그대로이며,
        // 차감량은 실제 이송 예산을 지키고 두 재고의 합계 감소는 정산 오차 한도 이내로 제한한다.
        double source = request.Source.Amount;
        double nextSource = source - credit;
        if (AdditionRoundoff(source, -credit, nextSource) < 0)
        {
            nextSource = AdjacentAmount(nextSource, -1);
        }
        double debit = source - nextSource;
        if (debit < credit || debit > request.RemainingLimit || debit > request.Source.RemainingSend ||
            (request.DirectionBudget != null && debit > request.DirectionBudget.Remaining) ||
            !HasConservedTotal(source, target, nextSource, request.CompleteInputAt, MaximumSettlementRoundoff))
        {
            return false;
        }

        settlement = (nextSource, request.CompleteInputAt, debit, credit);
        return true;
    }

    private static bool HasConservedTotal(double source, double target, double nextSource, double nextTarget, double maximumLoss)
    {
        double before = source + target;
        double after = nextSource + nextTarget;
        double beforeRoundoff = AdditionRoundoff(source, target, before);
        double afterRoundoff = AdditionRoundoff(nextSource, nextTarget, after);
        // 합이 같은 double로 반올림돼도 잔차를 비교해야 작은 재고의 증가를 놓치지 않는다.
        if (after > before || (after == before && afterRoundoff > beforeRoundoff))
        {
            return false;
        }
        double loss = (before - after) + (beforeRoundoff - afterRoundoff);
        return loss <= maximumLoss;
    }
}
