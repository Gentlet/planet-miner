using Unity.Burst;
using Unity.Entities;
using Unity.Rendering;

internal struct FluidPipeRenderVariants : IComponentData { }

[UpdateInGroup(typeof(PresentationSystemGroup))]
[UpdateBefore(typeof(EntitiesGraphicsSystem))]
[BurstCompile]
internal partial struct FluidPipePresentationSystem : ISystem
{
    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        state.Dependency = new SelectPipeVisualJob().ScheduleParallel(state.Dependency);
    }

    internal static MaterialMeshInfo SelectVisual(byte faces)
    {
        // v4 원본의 열린 면은 직선 위/아래, 코너 위/오른쪽, 세 갈래 위/좌우다.
        (int material, int clockwiseTurns) = faces switch
        {
            2 or 8 or 10 => (0, 1),
            3 => (1, 0),
            6 => (1, 1),
            12 => (1, 2),
            9 => (1, 3),
            11 => (2, 0),
            7 => (2, 1),
            14 => (2, 2),
            13 => (2, 3),
            15 => (3, 0),
            _ => (0, 0)
        };
        return MaterialMeshInfo.FromRenderMeshArrayIndices(material, clockwiseTurns);
    }

    [BurstCompile]
    [WithAll(typeof(FluidPipeRenderVariants))]
    [WithChangeFilter(typeof(FluidPipeState))]
    private partial struct SelectPipeVisualJob : IJobEntity
    {
        public void Execute(ref MaterialMeshInfo visual, in FluidPipeState pipe)
        {
            visual = SelectVisual(pipe.ConnectedFaces);
        }
    }
}
