using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Rendering;
using UnityEngine;
using UnityEngine.Serialization;

/// <summary>
/// BuildingId별 프리팹을 명시적으로 등록한다. 점유 크기와 표시 이름은 건물 설정 테이블이 소유한다.
/// Baker는 별도 DB 엔티티를 만들며 Initialization이 설정과의 대응·중복·원형을 검증한다.
/// 런타임 매핑은 World 동안 불변이다. 프리팹 이름으로 종류나 티어를 추론하지 않는다.
/// </summary>
[DisallowMultipleComponent]
public class BuildingPrefabDatabaseAuthoring : MonoBehaviour
{
    [System.Serializable]
    public struct BuildingPrefabEntry
    {
        public int BuildingId;
        public GameObject Prefab;
        public Material CornerMaterial;
        public Mesh ClockwiseCornerMesh;

        internal readonly bool HasSameCornerAssets(in BuildingPrefabEntry other) =>
            CornerMaterial == other.CornerMaterial && ClockwiseCornerMesh == other.ClockwiseCornerMesh;
    }

    [Tooltip("건물 ID / 역할 / 티어와 프리팹을 등록합니다. 건물 ID와 설정은 외부 TableBuilder의 BuildingDefinitions.xml에서 편집합니다.")]
    [FormerlySerializedAs("_entries")]
    public List<BuildingPrefabEntry> Prefabs = new List<BuildingPrefabEntry>();

    public class BuildingPrefabDatabaseBaker : Baker<BuildingPrefabDatabaseAuthoring>
    {
        private const string BaseMap = "_BaseMap";

        public override void Bake(BuildingPrefabDatabaseAuthoring authoring)
        {
            var entity = GetEntity(TransformUsageFlags.None);
            AddComponent<BuildingPrefabDatabase>(entity);
            var buffer = AddBuffer<BuildingPrefabElement>(entity);
            var corners = AddBuffer<BuildingCornerBakingEntry>(entity);
            foreach (var entry in authoring.Prefabs)
            {
                // 무효 등록도 검증 경계로 넘겨 미사용 행의 설정 오류를 조용히 제외하지 않는다.
                Entity prefabEntity = entry.Prefab == null
                    ? Entity.Null
                    : GetEntity(entry.Prefab, TransformUsageFlags.Renderable);
                float textureHeightToWidth = entry.Prefab == null ? 0f : ReadTextureHeightToWidth(entry.Prefab);
                buffer.Add(new BuildingPrefabElement(prefabEntity, entry.BuildingId, textureHeightToWidth));
            }

            foreach (var registrations in authoring.Prefabs.GroupBy(entry => entry.Prefab))
            {
                var entry = registrations.First();
                if (entry.Prefab == null)
                {
                    continue;
                }
                // 여러 BuildingId가 같은 프리팹을 참조하면 그 프리팹의 렌더 조합은 한 번만 만든다.
                if (registrations.Any(other => !entry.HasSameCornerAssets(other)))
                {
                    Debug.LogError($"Shared prefab '{entry.Prefab.name}' has conflicting corner assets.", authoring);
                    continue;
                }

                BakeCornerEntry(entry, GetEntity(entry.Prefab, TransformUsageFlags.Renderable), corners);
            }
        }

        private void BakeCornerEntry(in BuildingPrefabEntry entry, Entity prefab, DynamicBuffer<BuildingCornerBakingEntry> corners)
        {
            if (prefab == Entity.Null)
            {
                return;
            }

            Material cornerMaterial = DependsOn(entry.CornerMaterial);
            if (cornerMaterial == null)
            {
                return;
            }
            if (!cornerMaterial.HasProperty(BaseMap))
            {
                Debug.LogError($"Building {entry.BuildingId} corner material requires a {BaseMap} texture slot.", entry.Prefab);
                return;
            }
            // Table 텍스처 적용에서 비운 슬롯은 코너를 등록하지 않은 건물을 뜻한다.
            if (cornerMaterial.GetTexture(BaseMap) == null)
            {
                return;
            }

            Mesh clockwiseMesh = DependsOn(entry.ClockwiseCornerMesh);
            if (clockwiseMesh == null)
            {
                Debug.LogError($"Building {entry.BuildingId} requires a clockwise corner mesh.", entry.Prefab);
                return;
            }
            var renderer = GetComponent<MeshRenderer>(entry.Prefab);
            if (renderer == null)
            {
                Debug.LogError($"Building {entry.BuildingId} corner rendering requires a root MeshRenderer.", entry.Prefab);
                return;
            }
            var filter = DependsOn(entry.Prefab.GetComponent<MeshFilter>());
            if (filter == null)
            {
                Debug.LogError($"Building {entry.BuildingId} corner rendering requires a root MeshFilter.", entry.Prefab);
                return;
            }
            Material straightMaterial = DependsOn(renderer.sharedMaterial);
            if (straightMaterial == null)
            {
                Debug.LogError($"Building {entry.BuildingId} requires a base material.", entry.Prefab);
                return;
            }
            Mesh straightMesh = DependsOn(filter.sharedMesh);
            if (straightMesh == null)
            {
                Debug.LogError($"Building {entry.BuildingId} requires a base mesh.", entry.Prefab);
                return;
            }

            // DB Baker는 참조하는 프리팹의 소유자가 아니므로 후처리에 필요한 입력을 DB에 기록한다.
            corners.Add(new BuildingCornerBakingEntry
            {
                Prefab = prefab,
                StraightMaterial = straightMaterial,
                StraightMesh = straightMesh,
                CornerMaterial = cornerMaterial,
                ClockwiseMesh = clockwiseMesh
            });
        }

        private float ReadTextureHeightToWidth(GameObject prefab)
        {
            var renderers = GetComponentsInChildren<MeshRenderer>(prefab);
            if (renderers.Length != 1)
            {
                return 0f;
            }

            var materials = renderers[0].sharedMaterials;
            if (materials.Length != 1)
            {
                return 0f;
            }

            Material material = DependsOn(materials[0]);
            if (material == null)
            {
                return 0f;
            }

            if (!material.HasProperty(BaseMap))
            {
                return 0f;
            }

            var texture = DependsOn(material.GetTexture(BaseMap) as Texture2D);
            return texture != null ? (float)texture.height / texture.width : 0f;
        }
    }
}

[BakingType]
internal struct BuildingCornerBakingEntry : IBufferElementData
{
    public Entity Prefab;
    public UnityObjectRef<Material> StraightMaterial;
    public UnityObjectRef<Mesh> StraightMesh;
    public UnityObjectRef<Material> CornerMaterial;
    public UnityObjectRef<Mesh> ClockwiseMesh;
}

[BakingType]
internal struct BuildingCornerBaseRender : ISharedComponentData, IRefCounted
{
    public RenderMeshArray Meshes;
    public MaterialMeshInfo Selection;

    // 코너 배열을 설치한 동안에도 기본 배열의 Entities Graphics 호스트를 유지한다.
    public void Retain() => Meshes.Retain();
    public void Release() => Meshes.Release();
}

[WorldSystemFilter(WorldSystemFilterFlags.BakingSystem)]
[UpdateInGroup(typeof(PreBakingSystemGroup))]
internal partial class BuildingCornerVisualBakingCleanupSystem : SystemBase
{
    protected override void OnUpdate()
    {
        var previousVariants = SystemAPI.QueryBuilder().WithAll<BuildingCornerBaseRender>()
            .WithOptions(EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabledEntities).Build();
        using var prefabs = previousVariants.ToEntityArray(Allocator.Temp);
        foreach (Entity prefab in prefabs)
        {
            // 증분 베이킹에서 기본 렌더러가 재실행되지 않아도 원래 배열과 인덱스가 서로 맞아야 한다.
            var original = EntityManager.GetSharedComponent<BuildingCornerBaseRender>(prefab);
            EntityManager.SetSharedComponent(prefab, original.Meshes);
            EntityManager.SetComponentData(prefab, original.Selection);
            EntityManager.RemoveComponent<BuildingCornerRenderVariants>(prefab);
            EntityManager.RemoveComponent<BuildingCornerBaseRender>(prefab);
        }
    }
}

[WorldSystemFilter(WorldSystemFilterFlags.BakingSystem)]
[UpdateInGroup(typeof(PostBakingSystemGroup))]
internal partial class BuildingCornerVisualBakingSystem : SystemBase
{
    protected override void OnUpdate()
    {
        var databases = SystemAPI.QueryBuilder().WithAll<BuildingCornerBakingEntry>().Build();
        using var databaseEntities = databases.ToEntityArray(Allocator.Temp);
        foreach (Entity database in databaseEntities)
        {
            // 프리팹 구조가 바뀌는 동안 DB 버퍼를 직접 순회하면 버퍼가 무효화된다.
            using var entries = EntityManager.GetBuffer<BuildingCornerBakingEntry>(database, true)
                .ToNativeArray(Allocator.Temp);
            foreach (var entry in entries)
            {
                BakeCornerVariants(entry);
            }
        }
    }

    private void BakeCornerVariants(in BuildingCornerBakingEntry entry)
    {
        Entity prefab = entry.Prefab;
        if (!EntityManager.HasComponent<RenderMeshArray>(prefab) || !EntityManager.HasComponent<MaterialMeshInfo>(prefab))
        {
            return;
        }

        var renderMeshes = new RenderMeshArray(
            new[] { entry.StraightMaterial.Value, entry.CornerMaterial.Value },
            new[] { entry.StraightMesh.Value, entry.ClockwiseMesh.Value });
        var variants = new BuildingCornerRenderVariants
        {
            Straight = MaterialMeshInfo.FromRenderMeshArrayIndices(0, 0),
            Corner = MaterialMeshInfo.FromRenderMeshArrayIndices(1, 0),
            ClockwiseCorner = MaterialMeshInfo.FromRenderMeshArrayIndices(1, 1)
        };
        // 기본 메시 베이킹 뒤에 전용 렌더 배열과 그 배열을 가리키는 인덱스를 함께 게시한다.
        EntityManager.AddSharedComponent(prefab, new BuildingCornerBaseRender
        {
            Meshes = EntityManager.GetSharedComponent<RenderMeshArray>(prefab),
            Selection = EntityManager.GetComponentData<MaterialMeshInfo>(prefab)
        });
        EntityManager.SetSharedComponent(prefab, renderMeshes);
        EntityManager.AddComponentData(prefab, variants);
        EntityManager.SetComponentData(prefab, variants.Straight);
    }
}
