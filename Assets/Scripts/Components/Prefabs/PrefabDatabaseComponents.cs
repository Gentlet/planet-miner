using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 건물 ID별 프리팹 매핑의 단일 DB 소유자를 식별한다. 점유 크기는 BuildingConfig가 소유한다.
/// 부착 엔티티: BuildingPrefabElement 버퍼가 함께 있는 별도 베이킹 DB 엔티티다.
/// 생성: BuildingPrefabDatabaseAuthoring.Baker가 등록된 Authoring 항목을 베이킹한다.
/// 이용: PrefabDatabaseInitializationSystem(Initialization)이 DB 유일성·필수 항목·프리팹 생존/태그를 검증하고 BuildingLifecycleApplySystem/ConstructionLifecycleApplySystem(StateApply)의 완공 생성이 읽는다.
/// 제거: 생성 요청으로 DB를 소비하지 않는다. 검증 후 런타임 불변이며 DB 엔티티/World 수명을 따른다. 누락 시 대체 생성하지 않는다.
/// </summary>
public struct BuildingPrefabDatabase : IComponentData
{
}

/// <summary>
/// 역할: BuildingId별 프리팹 참조와 표시용 이미지 비율을 제공한다.
/// 부착 엔티티: BuildingPrefabDatabase 태그가 있는 DB 엔티티의 버퍼다.
/// 생성: BuildingPrefabDatabaseBaker가 각 항목의 Prefab 참조와 텍스처 높이 / 너비를 등록한다.
/// 이용: Initialization이 매핑을 검증한다. 생성, 복원, 벨트 회전, 공사 표시가 같은 비율을 읽는다.
/// 제거: 인스턴스 생성/삭제 때 매핑을 소비하지 않는다. 검증 후 변경하지 않으며 DB 엔티티/World 수명을 따른다.
/// </summary>
[InternalBufferCapacity(16)]
public struct BuildingPrefabElement : IBufferElementData
{
    public int BuildingId;
    public Entity Prefab;

    // 0이면 텍스처 비율을 얻지 못해 footprint의 높이를 사용한다.
    public float TextureHeightToWidth;

    public BuildingPrefabElement(Entity prefab, int buildingId, float textureHeightToWidth = 0f)
    {
        BuildingId = buildingId;
        Prefab = prefab;
        TextureHeightToWidth = textureHeightToWidth;
    }

}

/// <summary>
/// 역할·목적: 품목별 아이템 프리팹 매핑의 단일 DB 소유자를 식별한다.
/// 부착 엔티티: ItemPrefabElement 버퍼가 함께 있는 별도 베이킹 DB 엔티티다.
/// 생성: ItemPrefabDatabaseAuthoring.Baker가 등록된 Authoring 항목을 베이킹한다.
/// 이용: PrefabDatabaseInitializationSystem(Initialization)이 DB 유일성·필수 항목·프리팹 생존/태그를 검증하고 ItemLifecycleApplySystem(StateApply)의 Spawn·생산과 BuildingLifecycleApplySystem(StateApply)의 철거 환급이 읽는다.
/// 제거: 생성 요청으로 DB를 소비하지 않는다. 검증 후 런타임 불변이며 DB 엔티티/World 수명을 따른다. 누락 시 대체 생성하지 않는다.
/// </summary>
public struct ItemPrefabDatabase : IComponentData
{
}

/// <summary>
/// 역할·목적: 품목별 아이템 프리팹 매핑을 제공한다. Prefab은 실제 런타임 인스턴스와 구분한다.
/// 부착 엔티티: ItemPrefabDatabase 태그가 있는 DB 엔티티의 버퍼다.
/// 생성: ItemPrefabDatabaseAuthoring.Baker가 각 항목의 Prefab 참조를 등록한다.
/// 이용: PrefabDatabaseInitializationSystem(Initialization)이 항목 중복/타입/Prefab/LocalTransform 등을 검증하고 ItemLifecycleApplySystem(StateApply)의 Spawn/생산과 BuildingLifecycleApplySystem(StateApply)의 철거 환급이 품목 타입(Type)으로 조회하여 인스턴스화한다.
/// 제거: 인스턴스 생성/삭제 때 매핑을 소비하지 않는다. 검증 후 변경하지 않으며 DB 엔티티/World 수명을 따른다.
/// </summary>
[InternalBufferCapacity(16)]
public struct ItemPrefabElement : IBufferElementData
{
    public ItemTypeEnum Type;
    public Entity Prefab;

    public ItemPrefabElement(ItemTypeEnum type, Entity prefab)
    {
        Type = type;
        Prefab = prefab;
    }
}

/// <summary>
/// 역할·목적: 광물 품목과 유체 ID를 자원 프리팹으로 연결하는 단일 DB를 식별한다.
/// 부착 엔티티: ResourcePrefabElement 버퍼가 함께 있는 별도 베이킹 DB 엔티티다.
/// 생성: ResourcePrefabDatabaseAuthoring.Baker가 등록된 Authoring 항목을 베이킹한다.
/// 이용: PrefabDatabaseInitializationSystem(Initialization)이 DB 유일성·필수 항목·프리팹 생존/태그를 검증하고 ResourceGenerationCommandSystem(Command)의 자원 생성이 읽는다.
/// 제거: 생성 요청으로 DB를 소비하지 않는다. 검증 후 런타임 불변이며 DB 엔티티/World 수명을 따른다. 누락 시 대체 생성하지 않는다.
/// </summary>
public struct ResourcePrefabDatabase : IComponentData
{
}

/// <summary>
/// 역할·목적: 광물 품목 또는 유체 ID에 해당하는 자원 노드 프리팹을 제공한다.
/// 부착 엔티티: ResourcePrefabDatabase 태그가 있는 DB 엔티티의 버퍼다.
/// 생성: ResourcePrefabDatabaseAuthoring.Baker가 각 항목의 Prefab 참조를 등록한다.
/// 이용: PrefabDatabaseInitializationSystem이 매핑과 원형을 검증하고 청크 생성 및 저장 복원이 TileId로 조회한다.
/// 제거: 인스턴스 생성/삭제 때 매핑을 소비하지 않는다. 검증 후 변경하지 않으며 DB 엔티티/World 수명을 따른다.
/// </summary>
[InternalBufferCapacity(8)]
public struct ResourcePrefabElement : IBufferElementData
{
    public ItemTypeEnum ResourceType;
    public int FluidId;
    public Entity Prefab;

    public readonly int TileId => FluidId != 0 ? FluidId : (int)ResourceType;

    public ResourcePrefabElement(ItemTypeEnum resourceType, Entity prefab, int fluidId = 0)
    {
        ResourceType = resourceType;
        FluidId = fluidId;
        Prefab = prefab;
    }
}

/// <summary>
/// 역할·목적: 드론 표시 원형 DB를 식별한다. DronePrefabDatabaseAuthoring의 Baker가 단독 참조와 함께 게시한다.
/// 부착 엔티티: DronePrefab을 가진 별도 DB 엔티티다. 수행자 Entity가 아니다.
/// 이용: PrefabDatabaseInitializationSystem이 유일성과 원형을 검증한다. 준비 결과는 정거장 출고와 저장 복원의 수행자 생성에 사용한다.
/// 제거: 준비 이후 불변이며 DB 엔티티/World 수명을 따른다.
/// </summary>
public struct DronePrefabDatabase : IComponentData
{
}

/// <summary>
/// 역할·목적: 활성 드론 생성에 사용할 단일 표시 원형 참조다. 런타임 수행자 상태를 원형에 저장하지 않는다.
/// 부착 엔티티: DronePrefabDatabase가 있는 DB 엔티티다. Baker가 Dynamic 원형 참조를 게시한다.
/// 이용: 정거장 출고와 저장 복원에서 원형을 복제한다. DroneSpawnUtility가 위치, 관측, 배터리, 빈 화물과 배정 상태를 호출자의 ECB에 초기화한다.
/// 수명: 준비 이후 불변이며 DB 엔티티와 World 수명을 따른다. 생성된 수행자의 배차, 이동, 충전은 각 실행 시스템이 맡는다.
/// </summary>
public struct DronePrefab : IComponentData
{
    public Entity Prefab;

    public DronePrefab(Entity prefab)
    {
        Prefab = prefab;
    }
}
