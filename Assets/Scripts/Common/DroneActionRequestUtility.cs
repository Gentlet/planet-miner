using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

/// <summary>
/// 역할/목적: 외부 행동/자동 픽업/납품 신호의 World 접수 번호와 요청/결과 수명을 소유한다.
/// 입력·출력: 외부 단건 요청과 정렬된 자동 요청은 주 스레드의 같은 World 순번으로 접수하며, 요청과 비어 있는 인계 계획을 즉시 공개한다.
/// 이용: 인계 Decision/Execution이 준비한 계획을 DroneTaskLifecycleApplySystem이 정산한 뒤 요청을 소유한 외부 수행부 또는 자동 Producer가 TryConsumeResult로 결과를 읽는다.
/// 수명·가시화: 접수 순번 상태는 World 수명 동안 유지한다. 요청 제거/결과 게시는 EndSimulation, 결과 확인 후 Entity 삭제는 해당 요청 소유자의 소비 경계다. 실물을 직접 변경하지 않는다.
/// </summary>
public static class DroneActionRequestUtility
{
    private const string InvalidReceiptSequence = "Drone action receipt sequence is exhausted or invalid.";

    /// <summary>호출 시점의 행동 요청을 접수 순서로 캡처한다. 반환 목록의 수명은 호출자가 소유한다.</summary>
    internal static NativeList<PendingAction> ReadInReceiptOrder(EntityManager manager, EntityQuery requests, Allocator allocator)
    {
        using var entities = requests.ToEntityArray(Allocator.Temp);
        var ordered = new NativeList<PendingAction>(entities.Length, allocator);
        try
        {
            for (int i = 0; i < entities.Length; i++)
            {
                ordered.Add(new PendingAction
                {
                    Entity = entities[i],
                    Request = manager.GetComponentData<DroneActionReadyRequest>(entities[i])
                });
            }
            ordered.AsArray().Sort(new ReceiptComparer());
            return ordered;
        }
        catch
        {
            ordered.Dispose();
            throw;
        }
    }

    internal struct PendingAction
    {
        internal Entity Entity;
        internal DroneActionReadyRequest Request;
    }

    // 준비와 실물 반영이 같은 접수 순서와 Entity 동률 기준을 사용한다.
    internal struct ReceiptComparer : IComparer<PendingAction>
    {
        public int Compare(PendingAction first, PendingAction second)
        {
            int order = first.Request.ReceiptSequence.CompareTo(second.Request.ReceiptSequence);
            if (order != 0)
            {
                return order;
            }

            order = first.Entity.Index.CompareTo(second.Entity.Index);
            return order != 0 ? order : first.Entity.Version.CompareTo(second.Entity.Version);
        }
    }

    /// <summary>외부 수행부의 단건 행동 요청을 접수한다. 행동 번호와 별도로 World 접수 번호를 발급한다.</summary>
    public static Entity Submit(EntityManager manager, in DroneActionReadyRequest request)
    {
        Entity sequenceEntity = WorldSequenceUtility.GetOrCreate(manager, new DroneActionReceiptSequence { NextValue = 1 });
        var sequence = manager.GetComponentData<DroneActionReceiptSequence>(sequenceEntity);
        if (sequence.NextValue == 0 || sequence.NextValue == ulong.MaxValue)
        {
            throw new InvalidOperationException(InvalidReceiptSequence);
        }

        var accepted = request;
        accepted.ReceiptSequence = sequence.NextValue;
        sequence.NextValue++;
        manager.SetComponentData(sequenceEntity, sequence);
        // 요청과 계획 버퍼를 같은 엔티티에 준비한다. 결과 공개 후 해당 소유자의 결과 소비까지 같은 Entity가 행동 참조를 유지한다.
        Entity entity = manager.CreateEntity(typeof(DroneActionReadyRequest), typeof(DroneItemTransferDecision));
        manager.AddBuffer<DroneItemTransferItemDecisionElement>(entity);
        manager.AddBuffer<DroneItemTransferSlotDecisionElement>(entity);
        manager.SetComponentData(entity, accepted);
        return entity;
    }

    internal static EntityArchetype CreateAutomaticRequestArchetype(EntityManager manager) =>
        manager.CreateArchetype(typeof(DroneActionReadyRequest), typeof(DroneItemTransferDecision),
            typeof(DroneItemTransferItemDecisionElement), typeof(DroneItemTransferSlotDecisionElement),
            typeof(DroneAutomaticActionRequest));

    /// <summary>
    /// 판단을 마친 자동 요청을 입력 순서대로 접수하고 같은 Decision에서 공개한다.
    /// 순번이 고갈되면 유효한 앞쪽 요청을 접수한 뒤 예외를 던진다.
    /// </summary>
    internal static void SubmitAutomaticBatch(EntityManager manager, EntityArchetype archetype,
        NativeArray<DroneActionReadyRequest> requests)
    {
        if (requests.Length == 0)
        {
            return;
        }

        Entity sequenceEntity = WorldSequenceUtility.GetOrCreate(manager, new DroneActionReceiptSequence { NextValue = 1 });
        var sequence = manager.GetComponentData<DroneActionReceiptSequence>(sequenceEntity);
        int count = (int)Math.Min((ulong)requests.Length, ulong.MaxValue - sequence.NextValue);
        if (sequence.NextValue == 0 || count == 0)
        {
            throw new InvalidOperationException(InvalidReceiptSequence);
        }

        using var entities = new NativeArray<Entity>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
        manager.CreateEntity(archetype, entities);
        for (int i = 0; i < count; i++)
        {
            var accepted = requests[i];
            accepted.ReceiptSequence = sequence.NextValue++;
            manager.SetComponentData(entities[i], accepted);
        }
        manager.SetComponentData(sequenceEntity, sequence);

        if (count != requests.Length)
        {
            throw new InvalidOperationException(InvalidReceiptSequence);
        }
    }

    /// <summary>EndSimulation 이후 요청 소유자가 공개된 결과를 읽고 해당 Entity를 소비한다.</summary>
    public static bool TryConsumeResult(EntityManager manager, Entity entity, out DroneItemTransferResult result)
    {
        result = default;
        if (entity == Entity.Null)
        {
            return false;
        }

        if (manager.HasComponent<DroneActionReadyRequest>(entity))
        {
            return false;
        }

        if (!manager.HasComponent<DroneItemTransferResult>(entity))
        {
            return false;
        }

        var completed = manager.GetComponentData<DroneItemTransferResult>(entity);
        if (completed.Status == DroneItemTransferStatusEnum.None)
        {
            return false;
        }

        result = completed;
        manager.DestroyEntity(entity);
        return true;
    }
}
