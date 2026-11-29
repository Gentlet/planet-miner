using Unity.Entities;
using Unity.Rendering;

internal enum BuildingCornerShape : byte
{
    Straight,
    Corner,
    ClockwiseCorner
}

// 프리팹의 렌더 배열을 가리키는 인덱스다. 표시 시스템은 연결 판정 결과로 이 중 하나를 적용한다.
internal struct BuildingCornerRenderVariants : IComponentData
{
    public MaterialMeshInfo Straight;
    public MaterialMeshInfo Corner;
    public MaterialMeshInfo ClockwiseCorner;

    public readonly void Apply(BuildingCornerShape shape, ref MaterialMeshInfo visual)
    {
        MaterialMeshInfo selected = shape switch
        {
            BuildingCornerShape.Corner => Corner,
            BuildingCornerShape.ClockwiseCorner => ClockwiseCorner,
            _ => Straight
        };
        if (visual.Material != selected.Material || visual.Mesh != selected.Mesh)
        {
            visual = selected;
        }
    }
}
