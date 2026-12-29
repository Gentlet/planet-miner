using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 점유 셀의 엔티티, 건물 ID, 방향과 배치 원점을 공간 조회에 전달한다.
/// 부착 엔티티: 독립 ECS 컴포넌트가 아니며 BuildingSpatialIndex.Map의 셀별 값이다.
/// 생성·이용: BuildingSpatialSyncSystem(Synchronization)이 현재 ECS 원본에서 회전 footprint 셀마다 등록하고 배치 Command와 건물 입고 Decision이 읽는다.
/// 제거: 다음 재구축 또는 Native 맵 해제 때까지 유지된다. 요약 값 수정으로 실제 건물 상태를 바꾸지 않는다.
/// </summary>
public struct BuildingInfo
{
    public Entity Entity;
    public int BuildingId;
    public DirectionEnum Direction;
    public int2 OriginPosition;

    public BuildingInfo(Entity entity, DirectionEnum direction, int buildingId,
        int2 originPosition)
    {
        Entity = entity;
        BuildingId = buildingId;
        Direction = direction;
        OriginPosition = originPosition;
    }
}

/// <summary>
/// 역할·목적: 회전 footprint의 모든 점유 셀에서 건물/현장을 조회하는 파생 공간 인덱스다. ECS 좌표/소유권 원본을 대체하지 않는다.
/// 부착 엔티티: BuildingSpatialIndexFence와 함께 있는 World 단일 인덱스 엔티티다.
/// 생성: BuildingSpatialSyncSystem.OnCreate가 Persistent Native 맵을 생성하여 붙인다.
/// 이용: BuildingSpatialSyncSystem(Synchronization)이 첫 게시, 점유 변경 감지 또는 원본 Writer 진행 중에는 현재 ECS 원본을 재등록하고 BuildingPlacementCommandSystem(Command)의 배치 검증과 BuildingItemInputDecisionSystem(Decision)이 읽는다.
/// 제거: 엔티티 개별 삭제를 즉시 맵에서 반영하지 않고 다음 Synchronization에 재구축한다. SyncSystem.OnDestroy가 Fence 완료 후 Native 맵을 Dispose한다.
/// 동일 틱 구조 변경은 아직 이 맵에 없을 수 있으며 Reader는 BuildingSpatialIndexFence 의존성을 등록해야 한다.
/// </summary>
public struct BuildingSpatialIndex : IComponentData
{
    public NativeParallelHashMap<int2, BuildingInfo> Map;
}

/// <summary>
/// 비활성 일반 건물과 현장도 저장/복원할 때 자리를 차지한다. 물류 및 선택용 맵에는 추가하지 않는다.
/// BuildingSpatialSyncSystem이 인덱스 소유자에 두고 Synchronization에서 다시 쓰며
/// 배치 미리보기와 다음 Command의 건설/수원 생성 판정이 읽는다. 비활성 지하 끝점은 기존 맵이 담당한다.
/// </summary>
[InternalBufferCapacity(0)]
internal struct InactiveBuildingFootprint : IBufferElementData
{
    public int2 Origin;
    public int2 Size;
    public bool IsSite;

    public readonly bool Intersects(int2 origin, int2 size) =>
        (long)origin.x < (long)Origin.x + Size.x && (long)Origin.x < (long)origin.x + size.x &&
        (long)origin.y < (long)Origin.y + Size.y && (long)Origin.y < (long)origin.y + size.y;

    public static bool TryFind(in DynamicBuffer<InactiveBuildingFootprint> footprints, int2 origin, int2 size,
        out InactiveBuildingFootprint occupant)
    {
        if (footprints.IsCreated)
        {
            foreach (var footprint in footprints)
            {
                if (!footprint.Intersects(origin, size)) continue;
                occupant = footprint;
                return true;
            }
        }
        occupant = default;
        return false;
    }
}

/// <summary>
/// 역할·목적: BuildingSpatialIndex의 Native 맵 접근에 Reader/Writer Job 의존성을 결합한다. ECS 컴포넌트 의존성만으로 맵 접근을 보장하지 않는다.
/// 부착 엔티티: BuildingSpatialIndex와 같은 World 단일 인덱스 엔티티다.
/// 생성: BuildingSpatialSyncSystem.OnCreate가 기본 JobHandle 상태로 함께 붙인다.
/// 이용: 맵 Reader는 마지막 Writer를 선행으로 읽고 자신의 핸들을 AddReader한다. BuildingSpatialSyncSystem(Synchronization)은 이전 Writer와 모든 Reader를 기다린 뒤 SetWriter한다.
/// Complete는 메인 스레드 직접 접근·용량 재할당·Dispose 전에 전체 등록 작업을 완료한다.
/// 제거: Complete/SetWriter가 이미 반영한 Reader 핸들을 초기화한다. 컴포넌트 자체는 인덱스 엔티티/World 수명을 따른다.
/// </summary>
public struct BuildingSpatialIndexFence : IFenceComponent
{
    /// <summary>인덱스별 독립 의존성. ref로 수정하거나 수정한 전체 컴포넌트를 저장한다.</summary>
    public NativeContainerFence State;
}
