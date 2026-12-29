using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Unity.Entities;

internal sealed class SavedModGoal
{
    internal bool Completed;
    internal readonly Dictionary<string, int> Delivered = new(StringComparer.Ordinal);
}

/// <summary>완료 틱의 목표/품목별 누계만 보존한다. 요청, 예약, 화면 선택과 건물 가동 상태는 저장하지 않는다.</summary>
internal static class GameModGoalSave
{
    internal static Dictionary<string, SavedModGoal> Capture(EntityManager manager)
    {
        var goals = manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Goals;
        Entity owner = RequireSettledBoard(manager, goals);
        var progress = manager.GetBuffer<ModGoalProgressElement>(owner, true);
        var paid = manager.GetBuffer<ModGoalDeliveryElement>(owner, true);
        var saved = new Dictionary<string, SavedModGoal>(StringComparer.Ordinal);
        foreach (var goal in goals.Definitions)
        {
            var row = new SavedModGoal { Completed = progress[goal.Index].Completed };
            foreach (var delivery in goal.Deliveries)
            {
                row.Delivered.Add(delivery.ItemKey, paid[delivery.Index].Quantity);
            }
            saved.Add(goal.Key, row);
        }
        Validate(goals, saved);
        return saved;
    }

    internal static void Restore(EntityManager manager, Dictionary<string, SavedModGoal> saved)
    {
        var goals = manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Goals;
        if (goals == null && saved == null) return;
        Validate(goals, saved);
        Entity owner = RequireSettledBoard(manager, goals);
        var progress = manager.GetBuffer<ModGoalProgressElement>(owner);
        var paid = manager.GetBuffer<ModGoalDeliveryElement>(owner);
        foreach (var goal in goals.Definitions)
        {
            var row = saved[goal.Key];
            progress[goal.Index] = new ModGoalProgressElement { Completed = row.Completed };
            foreach (var delivery in goal.Deliveries)
            {
                paid[delivery.Index] = new ModGoalDeliveryElement { Quantity = row.Delivered[delivery.ItemKey] };
            }
        }
    }

    private static Entity RequireSettledBoard(EntityManager manager, PackGoals goals)
    {
        if (goals == null || !ModGoalBoard.TryGet(manager, out var owner) || ModGoalBoard.Pending(manager, owner) ||
            !manager.GetBuffer<ModGoalDebit>(owner, true).IsEmpty ||
            manager.GetBuffer<ModGoalProgressElement>(owner, true).Length != goals.Definitions.Count ||
            manager.GetBuffer<ModGoalDeliveryElement>(owner, true).Length != goals.DeliveryCount)
        {
            throw new InvalidDataException("목표 상태가 없거나 납품 처리가 끝나지 않았습니다.");
        }
        return owner;
    }

    // 완료 뒤 건물을 철거할 수 있다. 현재 건물 수는 재검사하지 않고 선행 관계와 실제 누계를 대조한다.
    private static void Validate(PackGoals goals, Dictionary<string, SavedModGoal> saved)
    {
        if (goals == null || saved == null || saved.Count != goals.Definitions.Count)
        {
            throw new InvalidDataException("저장 목표 수가 정의와 다릅니다.");
        }
        foreach (var goal in goals.Definitions)
        {
            if (!saved.TryGetValue(goal.Key, out var row) || row == null || row.Delivered.Count != goal.Deliveries.Count)
            {
                throw new InvalidDataException($"{goal.Key} / 저장된 목표 또는 납품 목록이 다릅니다.");
            }
            bool paid = true;
            bool started = row.Completed;
            foreach (var delivery in goal.Deliveries)
            {
                if (!row.Delivered.TryGetValue(delivery.ItemKey, out int amount) || amount < 0 || amount > delivery.Amount)
                {
                    throw new InvalidDataException($"{goal.Key} / {delivery.ItemKey} 납품량이 잘못되었습니다.");
                }
                paid &= amount == delivery.Amount;
                started |= amount > 0;
            }
            if ((row.Completed && !paid) || (!row.Completed && paid && goal.Buildings.Count == 0))
            {
                throw new InvalidDataException($"{goal.Key} / 납품량과 완료 상태가 다릅니다.");
            }
            if (!started) continue;
            foreach (int id in goal.Prerequisites)
            {
                string key = goals.Find(id).Key;
                if (!saved.TryGetValue(key, out var prerequisite) || prerequisite?.Completed != true)
                {
                    throw new InvalidDataException($"{goal.Key} / 선행 목표 {key}가 완료되지 않았습니다.");
                }
            }
        }
    }

    internal static void Transfer(GameSnapshotArchive archive, ref GameWorldSnapshot snapshot)
    {
        var rows = snapshot.Goals?.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        int count = rows?.Length ?? 0;
        archive.Value(ref count);
        if (count < 1 || count > PackGoals.MaxGoals || count != snapshot.Packs.GoalCount)
        {
            throw new InvalidDataException("저장 목표 수가 잘못되었습니다.");
        }
        if (archive.Reading) snapshot.Goals = new Dictionary<string, SavedModGoal>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string key = archive.Reading ? null : rows[i].Key;
            archive.Value(ref key);
            snapshot.Packs.Resolve(key, ContentKindEnum.Goal);
            var row = archive.Reading ? new SavedModGoal() : rows[i].Value;
            if (row == null || (archive.Reading && !snapshot.Goals.TryAdd(key, row)))
            {
                throw new InvalidDataException("저장 목표가 중복되거나 비어 있습니다.");
            }
            archive.Value(ref row.Completed);
            TransferDeliveries(archive, row);
        }
    }

    private static void TransferDeliveries(GameSnapshotArchive archive, SavedModGoal row)
    {
        var deliveries = archive.Reading ? null : row.Delivered.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        int count = deliveries?.Length ?? 0;
        archive.Value(ref count);
        if (count < 0 || count > PackGoals.MaxConditions)
        {
            throw new InvalidDataException("저장 납품 조건 수가 잘못되었습니다.");
        }
        for (int i = 0; i < count; i++)
        {
            string key = archive.Reading ? null : deliveries[i].Key;
            int amount = archive.Reading ? 0 : deliveries[i].Value;
            archive.Value(ref key);
            archive.Value(ref amount);
            if (key == null || key.Length > 160 || !Regex.IsMatch(key, @"\A[a-z][a-z0-9_]*:item/[a-z][a-z0-9_]*\z") ||
                amount < 0 || amount > PackGoals.MaxQuantity || archive.Reading && !row.Delivered.TryAdd(key, amount))
            {
                throw new InvalidDataException("저장 납품 품목, 수량 또는 중복 여부를 확인하세요.");
            }
            if (!key.StartsWith("base:", StringComparison.Ordinal))
            {
                archive.Packs.Resolve(key, ContentKindEnum.Item);
            }
        }
    }
}
