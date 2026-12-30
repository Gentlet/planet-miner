using System.IO;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>드론 역할별 바이너리 필드 순서와 게임 컴포넌트를 정의한다. 틱마다 다시 만드는 Decision과 공간 인덱스는 제외한다.</summary>
internal static class GameDroneSaveSchema
{
    private static readonly IReadOnlyDictionary<SavedDroneKindEnum, Field[]> Fields =
        new Dictionary<SavedDroneKindEnum, Field[]>
        {
            [SavedDroneKindEnum.Worker] = new Field[]
            {
                Component<DroneBatteryState>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneWorkerObservation>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneWorkerAssignment>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneCargoState>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneActivityState>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneMovementState>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneMovementResult>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneDocked>(GameDroneBinaryLayout.Fields),
                Component<DroneStationRelocation>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.Task] = new Field[]
            {
                Component<DroneLogisticsTask>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneTransportRequirement>(GameDroneBinaryLayout.Fields),
                Component<DroneTransportProgress>(GameDroneBinaryLayout.Fields),
                Component<DroneDemolitionProgress>(GameDroneBinaryLayout.Fields),
                Component<BuildingDemolitionExecutionRequest>(GameDroneBinaryLayout.Fields),
                Component<BuildingDemolitionResult>(GameDroneBinaryLayout.Fields),
                Buffer<DroneDemolitionRefundElement>(GameDroneBinaryLayout.Fields),
                Buffer<DroneStationRelocationMemberElement>(GameDroneBinaryLayout.Fields),
                Component<GridPosition>(GameDroneBinaryLayout.Fields),
                Component<BuildingFootprint>(GameDroneBinaryLayout.Fields),
                Component<Direction>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.Assignment] = new Field[]
            {
                Component<DroneTaskAssignment>(GameDroneBinaryLayout.Fields, required: true),
                Component<ConstructionSupplyReservation>(GameDroneBinaryLayout.Fields),
                Component<DroneTransportReservation>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.Action] = new Field[]
            {
                Component<DroneActionReadyRequest>(GameDroneBinaryLayout.Fields),
                Component<DroneItemTransferResult>(GameDroneBinaryLayout.Fields),
                Component<DroneAutomaticActionRequest>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.StationRequest] = new Field[]
            {
                Component<DroneStationRequest>(GameDroneBinaryLayout.Fields),
                Component<DroneStationResult>(GameDroneBinaryLayout.Fields),
                Component<DroneAutomaticStationRequest>(GameDroneBinaryLayout.Fields),
                Component<DroneStationRelocationRequest>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.TaskRequest] = new Field[]
            {
                Component<DroneTaskRequest>(GameDroneBinaryLayout.Fields),
                Component<DroneTaskRequestResult>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.Route] = new Field[]
            {
                Component<DroneRouteEvaluationRequest>(GameDroneBinaryLayout.Fields, required: true),
                Component<DroneRouteEvaluationResult>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.Building] = new Field[]
            {
                Component<PendingBuildingDemolition>(GameDroneBinaryLayout.Fields),
                Component<PreparingStationDemolition>(GameDroneBinaryLayout.Fields),
                Buffer<DockedDroneElement>(GameDroneBinaryLayout.Fields),
                Buffer<DroneStationReservedSlotElement>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.Item] = new Field[]
            {
                Component<DroneRecoveryPending>(GameDroneBinaryLayout.Fields)
            },
            [SavedDroneKindEnum.Scheduling] = new Field[]
            {
                Buffer<DroneTaskGenerationBlockElement>(GameDroneBinaryLayout.Fields, required: true),
                Buffer<DroneTaskPendingPublicationElement>(GameDroneBinaryLayout.Fields, required: true),
                Buffer<DroneTransportPendingReservationElement>(GameDroneBinaryLayout.Fields, required: true)
            }
        };


    public static void Capture(EntityManager manager, Entity entity, SavedDroneEntity row, GameSnapshotArchive references)
    {
        foreach (Field field in Fields[row.Kind])
        {
            object value = field.Capture(manager, entity, references);
            if (value != null)
            {
                row.Fields.Add(field.Type, value);
            }
        }
        ValidateState(row);
    }

    public static void Transfer(GameSnapshotArchive archive, SavedDroneEntity row)
    {
        foreach (Field field in RequireFields(row.Kind))
        {
            row.Fields.TryGetValue(field.Type, out object value);
            bool present = value != null;
            archive.Value(ref present);
            if (present)
            {
                value = field.Transfer(archive, value);
                if (archive.Reading)
                {
                    row.Fields.Add(field.Type, value);
                }
            }
        }
        ValidateState(row);
    }

    public static void ValidateState(SavedDroneEntity row)
    {
        int knownFields = 0;
        foreach (Field field in RequireFields(row.Kind))
        {
            if (row.Fields.ContainsKey(field.Type))
            {
                knownFields++;
            }
            else if (field.Required)
            {
                throw new InvalidDataException($"필수 드론 상태가 없습니다. {field.Type.Name}");
            }
        }
        if (knownFields != row.Fields.Count)
        {
            throw new InvalidDataException("드론 역할에 지원하지 않는 상태가 있습니다.");
        }
        if (row.TryGet<DroneBatteryState>(out var battery) &&
            (!math.isfinite(battery.FlightChargeRemainder) || battery.FlightChargeRemainder < 0d ||
             (battery.FlightChargeRemainder > 0d && PowerFrameUtility.RoundEnergyDown(battery.AvailableFlightCharge, float.MaxValue) != battery.CurrentCharge)))
        {
            throw new InvalidDataException("드론의 비행 배터리 잔량이 유효하지 않습니다.");
        }
        if (row.TryGet<DroneMovementState>(out var movement))
        {
            if (!math.isfinite(movement.PendingDistance) || movement.PendingDistance < 0d)
            {
                throw new InvalidDataException("드론의 미반영 이동 거리가 유효하지 않습니다.");
            }
            if (movement.PendingLeg.Purpose != DroneFlightPurposeEnum.None &&
                (movement.PendingLeg.Purpose is not (DroneFlightPurposeEnum.Task or DroneFlightPurposeEnum.ChargingStop or DroneFlightPurposeEnum.StationRelocation) ||
                 !math.all(math.isfinite(movement.PendingLeg.Target))))
            {
                throw new InvalidDataException("드론의 미반영 이동 구간이 유효하지 않습니다.");
            }
        }
        if (row.TryGet<DroneRecoveryPending>(out var pending) &&
            (pending.Reason == DroneRecoveryReasonEnum.StationDemolition || pending.Reason >= DroneRecoveryReasonEnum.Count))
        {
            throw new InvalidDataException("바닥 아이템의 회수 사유가 유효하지 않습니다.");
        }
        if (row.TryGet<DroneLogisticsTask>(out var task))
        {
            if (task.RecoveryReason >= DroneRecoveryReasonEnum.Count)
            {
                throw new InvalidDataException("드론 작업의 회수 사유가 유효하지 않습니다.");
            }
            bool isDemolition = task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition;
            if (task.RecoveryReason == DroneRecoveryReasonEnum.StationDemolition &&
                (task.Target == Entity.Null || (isDemolition ? task.DemolitionRoot != Entity.Null :
                    task.Kind != DroneLogisticsTaskKindEnum.StorageExport ||
                    task.Purpose != DroneTransportPurposeEnum.DemolitionRecovery || task.DemolitionRoot == Entity.Null)))
            {
                throw new InvalidDataException("정거장 재고의 출처가 철거 반출 작업과 일치하지 않습니다.");
            }
            // 철거 Writer는 환급이 아직 0이어도 버퍼를 생성하고, EndBuilding은 그 버퍼를 교체한다.
            if (row.Has<DroneDemolitionProgress>() != isDemolition || row.Has<List<DroneDemolitionRefundElement>>() != isDemolition)
            {
                throw new InvalidDataException("철거 작업에는 진행 기록과 환급 버퍼가 함께 있어야 합니다.");
            }
            bool isTransport = DroneSchedulingUtility.IsTransportKind(task.Kind);
            if (row.Has<DroneTransportRequirement>() != isTransport || row.Has<DroneTransportProgress>() != isTransport)
            {
                throw new InvalidDataException("반입/반출 작업에는 운반 요구량과 진행량이 함께 있어야 합니다.");
            }
        }

        bool validRequest = row.Kind switch
        {
            SavedDroneKindEnum.Action => row.Has<DroneActionReadyRequest>() != row.Has<DroneItemTransferResult>(),
            SavedDroneKindEnum.StationRequest => row.Has<DroneStationRequest>() != row.Has<DroneStationResult>(),
            SavedDroneKindEnum.TaskRequest => row.Has<DroneTaskRequest>() != row.Has<DroneTaskRequestResult>(),
            _ => true
        };
        if (!validRequest)
        {
            throw new InvalidDataException("드론 요청에는 접수 상태와 완료 결과 중 하나만 있어야 합니다.");
        }
    }

    public static void ValidateReferences(SavedDroneEntity row, GameSnapshotArchive references)
    {
        foreach (Field field in Fields[row.Kind])
        {
            if (row.Fields.TryGetValue(field.Type, out object value))
            {
                field.Transfer(references, value);
            }
        }
    }

    private static Field[] RequireFields(SavedDroneKindEnum kind)
    {
        if (!Fields.TryGetValue(kind, out Field[] fields))
        {
            throw new InvalidDataException("저장된 드론 엔티티의 역할을 읽을 수 없습니다.");
        }
        return fields;
    }

    public static void Record(EntityCommandBuffer ecb, Entity entity, SavedDroneEntity row, GameSnapshotArchive references)
    {
        foreach (Field field in Fields[row.Kind])
        {
            if (row.Fields.TryGetValue(field.Type, out object value))
            {
                field.Record(ecb, entity, value, references);
            }
        }
        RecordRequestRuntime(ecb, entity, row);
    }


    private static void RecordRequestRuntime(EntityCommandBuffer ecb, Entity entity, SavedDroneEntity row)
    {
        switch (row.Kind)
        {
            case SavedDroneKindEnum.Action:
                if (!row.Has<DroneAutomaticActionRequest>())
                {
                    ecb.AddComponent<RestoredDroneActionResultOwner>(entity);
                }
                if (row.Has<DroneActionReadyRequest>())
                {
                    ecb.AddComponent<DroneItemTransferDecision>(entity);
                    ecb.AddBuffer<DroneItemTransferItemDecisionElement>(entity);
                    ecb.AddBuffer<DroneItemTransferSlotDecisionElement>(entity);
                }
                break;
            case SavedDroneKindEnum.StationRequest:
                if (!row.Has<DroneAutomaticStationRequest>() && !row.Has<DroneStationRelocationRequest>())
                {
                    ecb.AddComponent<WorldUiRequestOwner>(entity);
                }
                if (row.Has<DroneStationRequest>())
                {
                    ecb.AddComponent<DroneStationDecision>(entity);
                }
                break;
            case SavedDroneKindEnum.TaskRequest:
                ecb.AddComponent<WorldUiRequestOwner>(entity);
                if (row.Has<DroneTaskRequest>())
                {
                    ecb.AddComponent<DroneTaskRequestDecision>(entity);
                    ecb.AddComponent<DroneTaskRequestExecution>(entity);
                }
                break;
            case SavedDroneKindEnum.Route:
                ecb.AddComponent<DroneRouteEvaluationDecision>(entity);
                break;
        }
    }


    private static Field Component<T>(GameSnapshotArchive.Layout<T> layout, bool required = false)
        where T : unmanaged, IComponentData => new ComponentField<T>(layout, required);

    private static Field Buffer<T>(GameSnapshotArchive.Layout<T> layout, bool required = false)
        where T : unmanaged, IBufferElementData => new BufferField<T>(layout, required);

    private abstract class Field
    {
        public readonly Type Type;
        public readonly bool Required;

        protected Field(Type type, bool required)
        {
            Type = type;
            Required = required;
        }

        public abstract object Capture(EntityManager manager, Entity entity, GameSnapshotArchive references);
        public abstract object Transfer(GameSnapshotArchive archive, object value);
        public abstract void Record(EntityCommandBuffer ecb, Entity entity, object value, GameSnapshotArchive references);
    }

    private sealed class ComponentField<T> : Field where T : unmanaged, IComponentData
    {
        private readonly GameSnapshotArchive.Layout<T> _layout;

        public ComponentField(GameSnapshotArchive.Layout<T> layout, bool required)
            : base(typeof(T), required) => _layout = layout;

        public override object Capture(EntityManager manager, Entity entity, GameSnapshotArchive references)
        {
            if (!manager.HasComponent<T>(entity))
            {
                return null;
            }
            T value = ComponentType.ReadOnly<T>().IsZeroSized ? default : manager.GetComponentData<T>(entity);
            _layout(references, ref value);
            return value;
        }

        public override object Transfer(GameSnapshotArchive archive, object value)
        {
            T entry = archive.Reading ? default : (T)value;
            _layout(archive, ref entry);
            return entry;
        }

        public override void Record(EntityCommandBuffer ecb, Entity entity, object value, GameSnapshotArchive references)
        {
            if (ComponentType.ReadOnly<T>().IsZeroSized)
            {
                ecb.AddComponent<T>(entity);
                return;
            }
            T entry = (T)value;
            _layout(references, ref entry);
            ecb.AddComponent(entity, entry);
        }

    }

    private sealed class BufferField<T> : Field where T : unmanaged, IBufferElementData
    {
        private readonly GameSnapshotArchive.Layout<T> _layout;

        public BufferField(GameSnapshotArchive.Layout<T> layout, bool required)
            : base(typeof(List<T>), required) => _layout = layout;

        public override object Capture(EntityManager manager, Entity entity, GameSnapshotArchive references)
        {
            if (!manager.HasBuffer<T>(entity))
            {
                return null;
            }
            var buffer = manager.GetBuffer<T>(entity, true);
            var entries = new List<T>(buffer.Length);
            foreach (T item in buffer)
            {
                T entry = item;
                _layout(references, ref entry);
                entries.Add(entry);
            }
            return entries;
        }

        public override object Transfer(GameSnapshotArchive archive, object value)
        {
            var entries = (List<T>)value;
            archive.List(ref entries, _layout);
            return entries;
        }

        public override void Record(EntityCommandBuffer ecb, Entity entity, object value, GameSnapshotArchive references)
        {
            var buffer = ecb.AddBuffer<T>(entity);
            foreach (T item in (List<T>)value)
            {
                T entry = item;
                _layout(references, ref entry);
                buffer.Add(entry);
            }
        }

    }
}
