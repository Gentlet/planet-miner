using Unity.Collections;
using Unity.Entities;

/// <summary>
/// 종료 경계에 공개된 World UI 소유 결과만 소비한다. 미공개 요청/다른 호출자의 결과는 보존하며 UI 수명에 종속되지 않는다.
/// GameSimulation의 Fatal 차단 뒤에도 이미 공개된 결과를 정리하도록 Presentation에 둔다.
/// </summary>
[UpdateInGroup(typeof(PresentationSystemGroup))]
public partial struct WorldUiRequestResultConsumptionSystem : ISystem
{
    private EntityQuery _results;
    public void OnCreate(ref SystemState state)
    {
        _results = state.GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<WorldUiRequestOwner>() }, Any = new[] { ComponentType.ReadOnly<DroneTaskRequestResult>(), ComponentType.ReadOnly<DroneStationResult>(), ComponentType.ReadOnly<ResearchSelectionResult>(), ComponentType.ReadOnly<WorldUiBuildingCommandResult>() } });
        state.RequireForUpdate(_results);
    }

    public void OnUpdate(ref SystemState state)
    {
        using var results = _results.ToEntityArray(Allocator.Temp);
        foreach (Entity request in results)
        {
            var manager = state.EntityManager;
            ulong token = manager.GetComponentData<WorldUiRequestOwner>(request).FeedbackToken;
            string message;
            WorldUiRequestDispositionEnum disposition;
            Entity relatedTask = Entity.Null;
            if (manager.HasComponent<DroneTaskRequestResult>(request))
            {
                if (!RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, request, out var result))
                {
                    continue;
                }

                disposition = result.Status switch
                {
                    DroneTaskRequestStatusEnum.Created or DroneTaskRequestStatusEnum.Cancelled => WorldUiRequestDispositionEnum.Accepted,
                    DroneTaskRequestStatusEnum.Existing => WorldUiRequestDispositionEnum.Existing,
                    _ => WorldUiRequestDispositionEnum.Rejected
                };
                if (result.Status == DroneTaskRequestStatusEnum.Created || result.Status == DroneTaskRequestStatusEnum.Existing)
                {
                    relatedTask = result.Task;
                }
                message = result.Status switch
                {
                    DroneTaskRequestStatusEnum.Created => "작업을 등록했습니다.",
                    DroneTaskRequestStatusEnum.Existing => "같은 작업이 이미 진행 중입니다.",
                    DroneTaskRequestStatusEnum.Cancelled => "작업을 취소했습니다.",
                    DroneTaskRequestStatusEnum.Busy => "작업을 처리 중입니다. 잠시 뒤 다시 시도하세요.",
                    DroneTaskRequestStatusEnum.Unsupported => "이 대상에는 해당 작업을 요청할 수 없습니다.",
                    _ => "작업 요청을 처리할 수 없습니다."
                };
            }
            else if (manager.HasComponent<ResearchSelectionResult>(request))
            {
                if (!RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(manager, request, out var result))
                {
                    continue;
                }
                disposition = result.Status switch
                {
                    ResearchSelectionStatusEnum.Selected => WorldUiRequestDispositionEnum.Accepted,
                    ResearchSelectionStatusEnum.AlreadySelected => WorldUiRequestDispositionEnum.Existing,
                    _ => WorldUiRequestDispositionEnum.Rejected
                };
                message = result.Status switch
                {
                    ResearchSelectionStatusEnum.Selected => "연구를 시작했습니다.",
                    ResearchSelectionStatusEnum.AlreadySelected => "이미 진행 중인 연구입니다.",
                    ResearchSelectionStatusEnum.RejectedCompleted => "이미 완료한 연구입니다.",
                    ResearchSelectionStatusEnum.RejectedPrerequisites => "선행 연구를 완료해야 합니다.",
                    _ => "연구를 선택할 수 없습니다."
                };
            }
            else if (manager.HasComponent<WorldUiBuildingCommandResult>(request))
            {
                var result = manager.GetComponentData<WorldUiBuildingCommandResult>(request);
                if (!ConsumeBuildingCommand(manager, request, result.Kind))
                {
                    continue;
                }

                disposition = result.AcceptedCount > 0
                    ? WorldUiRequestDispositionEnum.Accepted
                    : WorldUiRequestDispositionEnum.Rejected;
                message = FormatBuildingCommand(result);
            }
            else
            {
                if (!DroneStationRequestUtility.TryConsumeResult(manager, request, out var result))
                {
                    continue;
                }

                disposition = result.Status switch
                {
                    DroneStationRequestStatus.Applied => WorldUiRequestDispositionEnum.Accepted,
                    DroneStationRequestStatus.Duplicate => WorldUiRequestDispositionEnum.Existing,
                    _ => WorldUiRequestDispositionEnum.Rejected
                };
                message = result.Status switch
                {
                    DroneStationRequestStatus.Applied => result.Operation switch
                    {
                        DroneStationOperation.Dock => "정박을 적용했습니다.",
                        DroneStationOperation.Store => "드론을 수납했습니다.",
                        DroneStationOperation.ActivateStored => "드론을 출고했습니다.",
                        _ => "정박을 해제했습니다."
                    },
                    DroneStationRequestStatus.NoSpace => "정거장에 빈 공간이 없습니다.",
                    DroneStationRequestStatus.Busy => "드론이 다른 요청을 처리 중입니다.",
                    DroneStationRequestStatus.Duplicate => "같은 드론 요청이 이미 있습니다.",
                    _ => "드론 요청을 처리할 수 없습니다."
                };
            }

            // TryConsumeResult는 요청을 파괴한다. 식별과 값만 전달하며 UI가 요청을 다시 조회하지 않는다.
            if (token != 0)
            {
                WorldUiRequestFeedbackRelay.Deliver(manager, token, new WorldUiRequestFeedback(request, message, disposition, relatedTask));
            }
        }
    }

    private static bool ConsumeBuildingCommand(EntityManager manager, Entity request, WorldUiBuildingCommandKindEnum kind) =>
        kind switch
        {
            WorldUiBuildingCommandKindEnum.Placement =>
                RequestResultUtility.TryConsumeResult<BuildingPlacementRequest, WorldUiBuildingCommandResult>(manager, request, out _),
            WorldUiBuildingCommandKindEnum.CancelConstruction =>
                RequestResultUtility.TryConsumeResult<CancelConstructionRequest, WorldUiBuildingCommandResult>(manager, request, out _),
            WorldUiBuildingCommandKindEnum.ChangeRecipe =>
                RequestResultUtility.TryConsumeResult<ChangeCrafterRecipeRequest, WorldUiBuildingCommandResult>(manager, request, out _),
            WorldUiBuildingCommandKindEnum.ChangeStorageFilter =>
                RequestResultUtility.TryConsumeResult<ChangeStorageFilterRequest, WorldUiBuildingCommandResult>(manager, request, out _),
            _ => false
        };

    private static string FormatBuildingCommand(in WorldUiBuildingCommandResult result)
    {
        bool accepted = result.AcceptedCount > 0;
        switch (result.Kind)
        {
            case WorldUiBuildingCommandKindEnum.Placement:
                if (accepted)
                {
                    return result.AcceptedCount == result.CandidateCount
                        ? $"배치 {result.AcceptedCount}개를 승인했습니다."
                        : $"배치 {result.CandidateCount}개 중 {result.AcceptedCount}개를 승인했습니다.";
                }

                return "배치 거절 / " + PlacementReason(result.Rejection);
            case WorldUiBuildingCommandKindEnum.CancelConstruction:
                return accepted ? "공사를 취소했습니다." : "공사를 취소할 수 없습니다.";
            case WorldUiBuildingCommandKindEnum.ChangeRecipe:
                return accepted ? "레시피를 적용했습니다." : "레시피 변경을 적용할 수 없습니다.";
            default:
                return accepted ? "입고 필터를 적용했습니다." : "입고 필터를 적용할 수 없습니다.";
        }
    }

    internal static string PlacementReason(PlacementValidationCode code) => code switch
    {
        PlacementValidationCode.BlockedByBuilding => "건물과 겹칩니다.",
        PlacementValidationCode.BlockedByConstructionSite => "다른 공사와 겹칩니다.",
        PlacementValidationCode.RequiresResourceNode => "이 채굴기가 캘 수 있는 광물이 남아 있는 칸이 필요합니다.",
        PlacementValidationCode.BlockedByResearch => "선행 연구가 필요합니다.",
        PlacementValidationCode.NotPlayerBuildable => "직접 건설할 수 없는 건물입니다.",
        PlacementValidationCode.InvalidBuildingSettings => "건물 설정을 적용할 수 없습니다.",
        PlacementValidationCode.InsufficientBeltSpacing => "벨트 아이템 사이 간격이 부족합니다.",
        PlacementValidationCode.InvalidBuildingDirection => "이 방향에는 배치할 수 없습니다.",
        PlacementValidationCode.RequiresFluidSource => "취수할 유체원이 필요합니다.",
        PlacementValidationCode.ReservedForFluidIntake => "취수에 사용할 수원입니다.",
        PlacementValidationCode.InvalidUndergroundPair => "지하 쌍을 연결할 수 없습니다.",
        _ => "위치나 건물 선택을 확인하세요."
    };
}
