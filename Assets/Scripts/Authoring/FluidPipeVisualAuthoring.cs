using Unity.Collections;
using Unity.Entities;
using Unity.Rendering;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class FluidPipeVisualAuthoring : MonoBehaviour
{
    [SerializeField] private Material elbow;
    [SerializeField] private Material tee;
    [SerializeField] private Material cross;
    [SerializeField] private Mesh clockwise90;
    [SerializeField] private Mesh clockwise180;
    [SerializeField] private Mesh clockwise270;

    private sealed class FluidPipeVisualBaker : Baker<FluidPipeVisualAuthoring>
    {
        public override void Bake(FluidPipeVisualAuthoring authoring)
        {
            var render = new FluidPipeVisualBakingInput
            {
                Straight = DependsOn(GetComponent<MeshRenderer>().sharedMaterial),
                Elbow = DependsOn(authoring.elbow),
                Tee = DependsOn(authoring.tee),
                Cross = DependsOn(authoring.cross),
                Quad = DependsOn(GetComponent<MeshFilter>().sharedMesh),
                Clockwise90 = DependsOn(authoring.clockwise90),
                Clockwise180 = DependsOn(authoring.clockwise180),
                Clockwise270 = DependsOn(authoring.clockwise270)
            };
            if (render.Straight.Value == null || render.Elbow.Value == null || render.Tee.Value == null ||
                render.Cross.Value == null || render.Quad.Value == null || render.Clockwise90.Value == null ||
                render.Clockwise180.Value == null || render.Clockwise270.Value == null)
            {
                Debug.LogError("Fluid pipe visual requires four materials and four quad orientations.", authoring);
                return;
            }
            AddComponent(GetEntity(TransformUsageFlags.Renderable), render);
        }
    }
}

[BakingType]
internal struct FluidPipeVisualBakingInput : IComponentData
{
    public UnityObjectRef<Material> Straight;
    public UnityObjectRef<Material> Elbow;
    public UnityObjectRef<Material> Tee;
    public UnityObjectRef<Material> Cross;
    public UnityObjectRef<Mesh> Quad;
    public UnityObjectRef<Mesh> Clockwise90;
    public UnityObjectRef<Mesh> Clockwise180;
    public UnityObjectRef<Mesh> Clockwise270;
}

[WorldSystemFilter(WorldSystemFilterFlags.BakingSystem)]
[UpdateInGroup(typeof(PostBakingSystemGroup))]
internal partial class FluidPipeVisualBakingSystem : SystemBase
{
    protected override void OnUpdate()
    {
        var query = SystemAPI.QueryBuilder().WithAll<FluidPipeVisualBakingInput, MaterialMeshInfo, RenderMeshArray>()
            .WithOptions(EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabledEntities).Build();
        using var prefabs = query.ToEntityArray(Allocator.Temp);
        foreach (var prefab in prefabs)
        {
            var input = EntityManager.GetComponentData<FluidPipeVisualBakingInput>(prefab);
            var variants = new RenderMeshArray(
                new[] { input.Straight.Value, input.Elbow.Value, input.Tee.Value, input.Cross.Value },
                new[] { input.Quad.Value, input.Clockwise90.Value, input.Clockwise180.Value, input.Clockwise270.Value });
            EntityManager.AddSharedComponent(prefab, new BuildingBaseRender
            {
                Meshes = EntityManager.GetSharedComponent<RenderMeshArray>(prefab),
                Selection = EntityManager.GetComponentData<MaterialMeshInfo>(prefab)
            });
            EntityManager.SetSharedComponent(prefab, variants);
            EntityManager.AddComponent<FluidPipeRenderVariants>(prefab);
            EntityManager.SetComponentData(prefab, FluidPipePresentationSystem.SelectVisual(0));
        }
    }
}
