using Unity.Entities;

internal enum WorldUiBuildingCommandKindEnum : byte
{
    Placement,
    CancelConstruction,
    ChangeRecipe,
    ChangeStorageFilter
}

/// <summary>
/// 같은 요청의 Command 결과. UI 소유 요청에만 EndCommand에서 공개하며 시뮬레이션 상태에는 사용하지 않는다.
/// Presentation이 소비한 뒤 결과 엔티티를 제거한다.
/// </summary>
internal struct WorldUiBuildingCommandResult : IComponentData
{
    public WorldUiBuildingCommandKindEnum Kind;
    public int AcceptedCount;
    public int CandidateCount;
    public PlacementValidationCode Rejection;

    public static void Finish<TRequest>(ref EntityCommandBuffer ecb, Entity request, bool uiOwned,
        WorldUiBuildingCommandKindEnum kind, int acceptedCount, int candidateCount = 1,
        PlacementValidationCode rejection = PlacementValidationCode.Success)
        where TRequest : unmanaged, IComponentData
    {
        if (!uiOwned)
        {
            ecb.DestroyEntity(request);
            return;
        }

        ecb.RemoveComponent<TRequest>(request);
        ecb.AddComponent(request, new WorldUiBuildingCommandResult
        {
            Kind = kind,
            AcceptedCount = acceptedCount,
            CandidateCount = candidateCount,
            Rejection = rejection
        });
    }
}
