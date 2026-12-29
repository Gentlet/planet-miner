using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(MeshRenderer))]
public sealed class WaterShoreAuthoring : MonoBehaviour
{
    private sealed class WaterShoreBaker : Baker<WaterShoreAuthoring>
    {
        public override void Bake(WaterShoreAuthoring authoring)
        {
            AddComponent<WaterShoreNeighbors>(GetEntity(TransformUsageFlags.Renderable));
        }
    }
}

[WorldSystemFilter(WorldSystemFilterFlags.BakingSystem)]
[UpdateInGroup(typeof(PostBakingSystemGroup))]
internal partial class WaterShoreBoundsBakingSystem : SystemBase
{
    protected override void OnUpdate()
    {
        foreach (var bounds in SystemAPI.Query<RefRW<RenderBounds>>().WithAll<WaterShoreNeighbors>()
            .WithOptions(EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabledEntities))
        {
            // 셀 중심에서 반 칸인 Quad의 꼭짓점이 축마다 최대 0.25칸 더 움직일 수 있다.
            ref var extents = ref bounds.ValueRW.Value.Extents;
            extents.xy = math.max(extents.xy, new float2(0.75f));
        }
    }
}
