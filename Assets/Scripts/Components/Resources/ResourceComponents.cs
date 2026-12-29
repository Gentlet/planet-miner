using Unity.Entities;
using Unity.Rendering;

/// <summary>
/// 역할·목적: 천연 자원의 품목 또는 유체 ID를 가진다. 매장량은 채굴 자원에만 있고 위치 원본은 GridPosition이다.
/// 부착 엔티티: 셀별 자원 노드 실물 엔티티다.
/// 생성: 등록된 원형을 복제해 EndCommand에 노드를 공개한다. 수원의 취수·저장 원본인 FluidSourceElement도 같은 경계에 공개한다.
/// 이용: ResourceSpatialSyncSystem이 위치를 등록한다. Presentation이 TileId로 외형을 고르고 채굴 준비는 양수 잔량의 광물을 읽는다.
/// MinerDecisionSystem(BuildingDecision)은 준비 결과와 전력 공급을 읽고 MinerExecutionSystem(BuildingExecution)이 유한 모드에서 매장량을 차감한다.
/// 제거: 매장량 고갈 시 MinerExecutionSystem이 EndBuilding에 자원 엔티티 삭제를 기록한다. 무한 모드는 Amount를 차감하지 않는다.
/// </summary>
public struct ResourceNode : IComponentData
{
    public ItemIndex ResourceType;
    public int Amount;
    public int FluidId;

    public readonly bool IsFluidSource => FluidId != 0;

    // 노드는 광물 품목과 유체 ID 중 하나만 가지며 나머지 값은 0이다.
    public readonly int TileId => FluidId + (int)ResourceType;

    public ResourceNode(ItemIndex resourceType, int amount)
    {
        ResourceType = resourceType;
        Amount = amount;
        FluidId = 0;
    }

    public ResourceNode(int fluidId)
    {
        ResourceType = ItemIndex.None;
        Amount = 0;
        FluidId = fluidId;
    }
}

/// <summary>
/// 물가 렌더러의 표시 전용 8방향 이웃 마스크다. WaterShoreAuthoring이 베이킹할 때 추가한다.
/// SelectResourceTileJob이 아틀라스 형식과 무관하게 갱신하고 물가 셰이더가 공유 꼭짓점을 옮길 때 읽는다.
/// 수원 좌표와 취수 판정은 FluidSourceElement를 사용한다.
/// </summary>
[MaterialProperty("_ShoreNeighbors")]
public struct WaterShoreNeighbors : IComponentData
{
    public float Value;
}
