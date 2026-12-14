using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.Rendering;

public enum WorldTaskVisualKindEnum : byte
{
    Construction,
    Demolition,
    Recovery
}

public readonly struct WorldTaskVisualRecord
{
    public readonly Entity Target;
    public readonly WorldTaskVisualKindEnum Kind;
    public readonly int2 Position;
    public readonly int2 Footprint;
    public readonly DirectionEnum Direction;
    public readonly int BuildingId;
    public readonly bool RotateVisualHalfTurn;
    public readonly float? MaterialDeliveryProgress;
    public WorldTaskVisualRecord(Entity target, WorldTaskVisualKindEnum kind, int2 position, int2 footprint,
        DirectionEnum direction, int buildingId = 0, bool rotateVisualHalfTurn = false, float? materialDeliveryProgress = null)
    {
        Target = target;
        Kind = kind;
        Position = position;
        Footprint = footprint;
        Direction = direction;
        BuildingId = buildingId;
        RotateVisualHalfTurn = rotateVisualHalfTurn;
        MaterialDeliveryProgress = materialDeliveryProgress;
    }
}

/// <summary>
/// 현장/작업 원본의 관찰자다. 현재 World의 Mesh 참조는 빌려 쓰고, 표시 GameObject/재질은 뷰가 소유한다.
/// 남는 풀 객체는 숨겨 재사용하며 World 교체/뷰 종료에만 소유 객체를 해제한다. ECS 실물/점유/요청에는 참여하지 않는다.
/// </summary>
public sealed class WorldTaskVisualView : PeriodicWorldView
{
    private static readonly Color ConstructionOutline = new(0.47f, 0.76f, 1f, 0.94f);
    private static readonly Color ConstructionGhost = new(0.78f, 0.92f, 1f, 0.72f);
    private static readonly Color ConstructionTrack = new(0.07f, 0.15f, 0.20f, 0.96f);
    private static readonly Color ConstructionDelivery = new(0.56f, 0.91f, 0.82f, 1f);
    private static readonly int BaseMapProperty = Shader.PropertyToID("_BaseMap");
    private static readonly int MainTextureProperty = Shader.PropertyToID("_MainTex");
    private static readonly Color DemolitionMark = new(1f, 0.36f, 0.27f, 0.98f);
    private static readonly Color RecoveryMark = new(1f, 0.81f, 0.40f, 0.98f);

    private sealed class GhostTemplate
    {
        public readonly List<Mesh> Meshes = new List<Mesh>();
        public readonly List<Matrix4x4> Transforms = new List<Matrix4x4>();
        public readonly List<Texture> Textures = new List<Texture>();
        public bool HasAuthoredPostTransform;
        public float4x4 AuthoredPostTransform;
        public float TextureHeightToWidth;
        public float OverlapPerSide;
    }
    private sealed class Visual
    {
        public GameObject Root;
        public readonly List<LineRenderer> Lines = new List<LineRenderer>();
        public readonly List<GameObject> Parts = new List<GameObject>();
        public GhostTemplate Template;
    }
    private World _world;
    private Material _lineMaterial;
    private Material _ghostMaterial;
    private WorldOverlayMesh _siteOutlines;
    private MaterialPropertyBlock _ghostProperties;
    private readonly List<Visual> _pool = new List<Visual>();
    private readonly Dictionary<int, GhostTemplate> _templates = new();
    private readonly List<WorldTaskVisualRecord> _records = new List<WorldTaskVisualRecord>();
    public IReadOnlyList<WorldTaskVisualRecord> Records => _records;

    private void OnEnable()
    {
        Shader shader = Shader.Find("Sprites/Default");
        _siteOutlines = new WorldOverlayMesh(shader, "Construction site boundaries", 1619);
        _lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        Shader ghostShader = Shader.Find("Universal Render Pipeline/Unlit");
        if (ghostShader == null)
        {
            ghostShader = shader;
        }
        _ghostMaterial = new Material(ghostShader) { hideFlags = HideFlags.HideAndDontSave };
        _ghostMaterial.SetColor("_BaseColor", ConstructionGhost);
        _ghostMaterial.color = ConstructionGhost;
        _ghostMaterial.SetFloat("_Surface", 1f);
        _ghostMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        _ghostMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        _ghostMaterial.SetFloat("_ZWrite", 0f);
        _ghostMaterial.SetFloat("_Cull", (float)CullMode.Off);
        _ghostMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        _ghostMaterial.renderQueue = (int)RenderQueue.Transparent;
        _ghostProperties = new MaterialPropertyBlock();
        Refresh();
    }

    public static void ReadRecords(EntityManager manager, List<WorldTaskVisualRecord> records)
    {
        records.Clear();
        using (var query = manager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition), typeof(BuildingFootprint)))
        using (var sites = query.ToEntityArray(Allocator.Temp))
        {
            foreach (Entity entity in sites)
            {
                var site = manager.GetComponentData<ConstructionSite>(entity);
                if ((site.Flags & ConstructionSiteFlags.Cancelled) != 0)
                {
                    continue;
                }
                int2 origin = manager.GetComponentData<GridPosition>(entity).Value;
                var direction = BuildingFootprintUtility.GetFootprintDirection(manager, entity);
                bool rotateVisualHalfTurn = false;
                if (manager.HasComponent<UndergroundEndpoint>(entity))
                {
                    var endpoint = manager.GetComponentData<UndergroundEndpoint>(entity);
                    if (endpoint.Transport.Kind == UndergroundTransportKind.Pipe &&
                        UndergroundBuildingUtility.TryGetSegment(manager, endpoint, origin, out var segment))
                    {
                        direction = segment.Direction;
                        rotateVisualHalfTurn = !endpoint.IsEntrance;
                    }
                }
                records.Add(new WorldTaskVisualRecord(entity, WorldTaskVisualKindEnum.Construction, origin,
                    manager.GetComponentData<BuildingFootprint>(entity).Size, direction, site.TargetBuildingId,
                    rotateVisualHalfTurn, ReadMaterialDeliveryProgress(manager, entity)));
            }
        }
        var marked = new HashSet<(Entity, WorldTaskVisualKindEnum)>();
        using var tasks = manager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var roots = tasks.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp);
        foreach (var task in roots)
        {
            if (task.State != DroneLogisticsTaskStateEnum.Open && task.State != DroneLogisticsTaskStateEnum.ExecutionConfirmed)
            {
                continue;
            }
            if (!manager.HasComponent<GridPosition>(task.Target))
            {
                continue;
            }
            if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
            {
                MarkDemolition(task.Target);
                if (manager.HasComponent<UndergroundEndpoint>(task.Target))
                    MarkDemolition(manager.GetComponentData<UndergroundEndpoint>(task.Target).Partner);
            }
            if (task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery)
            {
                if (!DroneSchedulingUtility.IsWorldItem(manager, task.Target, task.ItemType))
                {
                    continue;
                }
                if (marked.Add((task.Target, WorldTaskVisualKindEnum.Recovery)))
                {
                    records.Add(new WorldTaskVisualRecord(task.Target, WorldTaskVisualKindEnum.Recovery,
                        manager.GetComponentData<GridPosition>(task.Target).Value, new int2(1), DirectionEnum.Up));
                }
            }
        }

        void MarkDemolition(Entity target)
        {
            if (!manager.HasComponent<GridPosition>(target) || !manager.HasComponent<BuildingFootprint>(target)) return;
            if (!marked.Add((target, WorldTaskVisualKindEnum.Demolition))) return;
            records.Add(new WorldTaskVisualRecord(target, WorldTaskVisualKindEnum.Demolition,
                manager.GetComponentData<GridPosition>(target).Value, manager.GetComponentData<BuildingFootprint>(target).Size,
                BuildingFootprintUtility.GetFootprintDirection(manager, target)));
        }
    }

    private static float? ReadMaterialDeliveryProgress(EntityManager manager, Entity site)
    {
        if (!manager.HasBuffer<ConstructionMaterialRequirementElement>(site))
        {
            return null;
        }

        long required = 0;
        long delivered = 0;
        foreach (var material in manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true))
        {
            if (material.RequiredQuantity > 0)
            {
                required += material.RequiredQuantity;
                delivered += math.clamp(material.DeliveredQuantity, 0, material.RequiredQuantity);
            }
        }
        return required > 0 ? (float)((double)delivered / required) : null;
    }

    public override void Refresh()
    {
        World current = World.DefaultGameObjectInjectionWorld;
        if (!ReferenceEquals(current, _world))
        {
            ClearVisuals();
            _templates.Clear();
            _world = current;
        }
        if (_world == null)
        {
            HideAll();
            return;
        }
        if (!_world.IsCreated)
        {
            HideAll();
            return;
        }
        ReadRecords(_world.EntityManager, _records);
        _siteOutlines.Begin();
        while (_pool.Count < _records.Count)
        {
            _pool.Add(CreateVisual());
        }
        for (int i = 0; i < _pool.Count; i++)
        {
            _pool[i].Root.SetActive(i < _records.Count);
            if (i < _records.Count)
            {
                UpdateVisual(_pool[i], _records[i]);
            }
        }
        _siteOutlines.Publish();
    }

    private Visual CreateVisual()
    {
        var visual = new Visual { Root = new GameObject("World task display") { hideFlags = HideFlags.DontSave, layer = 2 } };
        for (int i = 0; i < 3; i++)
        {
            var child = new GameObject("Marker") { hideFlags = HideFlags.DontSave, layer = 2 };
            child.transform.SetParent(visual.Root.transform, false);
            var line = child.AddComponent<LineRenderer>();
            line.sharedMaterial = _lineMaterial;
            line.useWorldSpace = true;
            line.startWidth = 0.065f;
            line.endWidth = 0.065f;
            line.sortingOrder = 1620 + i;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            visual.Lines.Add(line);
        }
        return visual;
    }

    private void UpdateVisual(Visual visual, WorldTaskVisualRecord record)
    {
        int2 size = new BuildingFootprint(record.Footprint).GetEffectiveSize(record.Direction);
        var min = new Vector3(record.Position.x - 0.5f, record.Position.y - 0.5f, -0.3f);
        var max = new Vector3((float)((long)record.Position.x + size.x) - 0.5f, (float)((long)record.Position.y + size.y) - 0.5f, -0.3f);
        DrawMarker(visual, record, min, max);
        bool construction = record.Kind == WorldTaskVisualKindEnum.Construction;
        if (construction)
            _siteOutlines.Outline(min, max, ConstructionOutline, dashed: true, thickness: 0.065f);
        var template = construction ? ReadTemplate(record.BuildingId) : null;
        if (!ReferenceEquals(template, visual.Template))
        {
            foreach (var part in visual.Parts)
            {
                UnityObjectLifecycleUtility.DestroyOwned(part);
            }
            visual.Parts.Clear();
            visual.Template = template;
            if (template != null)
            {
                for (int i = 0; i < template.Meshes.Count; i++)
                {
                    var part = new GameObject("Planned building mesh") { hideFlags = HideFlags.DontSave, layer = 2 };
                    part.transform.SetParent(visual.Root.transform, false);
                    part.AddComponent<MeshFilter>().sharedMesh = template.Meshes[i];
                    var renderer = part.AddComponent<MeshRenderer>();
                    var materials = new Material[Mathf.Max(1, template.Meshes[i].subMeshCount)];
                    for (int material = 0; material < materials.Length; material++)
                    {
                        materials[material] = _ghostMaterial;
                    }
                    renderer.sharedMaterials = materials;
                    Texture texture = template.Textures[i];
                    if (texture != null)
                    {
                        _ghostProperties.SetTexture(BaseMapProperty, texture);
                        _ghostProperties.SetTexture(MainTextureProperty, texture);
                        renderer.SetPropertyBlock(_ghostProperties);
                    }
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    visual.Parts.Add(part);
                }
            }
        }
        if (template == null)
        {
            return;
        }
        if (template.Meshes.Count == 0)
        {
            return;
        }
        Matrix4x4 root = Matrix4x4.TRS(new Vector3(record.Position.x, record.Position.y, -0.3f),
            record.Direction.ToWorldRotation(), Vector3.one);
        float4x4 postTransform = template.HasAuthoredPostTransform ? template.AuthoredPostTransform :
            BuildingFootprintUtility.GetVisualPostTransform(record.Footprint, record.Direction, template.TextureHeightToWidth, template.OverlapPerSide);
        if (record.RotateVisualHalfTurn)
        {
            postTransform = BuildingFootprintUtility.RotateVisualHalfTurn(postTransform);
        }
        root *= (Matrix4x4)postTransform;
        for (int i = 0; i < visual.Parts.Count; i++)
        {
            Matrix4x4 matrix = root * template.Transforms[i];
            var target = visual.Parts[i].transform;
            target.position = matrix.GetColumn(3);
            target.rotation = matrix.rotation;
            target.localScale = matrix.lossyScale;
        }
    }

    private static void DrawMarker(Visual visual, WorldTaskVisualRecord record, Vector3 min, Vector3 max)
    {
        var kind = record.Kind;
        var outline = visual.Lines[0];
        var firstMark = visual.Lines[1];
        var secondMark = visual.Lines[2];
        outline.enabled = kind != WorldTaskVisualKindEnum.Construction;
        outline.loop = true;
        outline.positionCount = 4;
        Vector3 center = (min + max) * 0.5f;
        Color color = kind switch
        {
            WorldTaskVisualKindEnum.Demolition => DemolitionMark,
            WorldTaskVisualKindEnum.Recovery => RecoveryMark,
            _ => ConstructionOutline
        };
        foreach (var line in visual.Lines)
        {
            line.startColor = color;
            line.endColor = color;
        }

        firstMark.enabled = kind != WorldTaskVisualKindEnum.Construction;
        secondMark.enabled = firstMark.enabled;
        if (kind == WorldTaskVisualKindEnum.Recovery)
        {
            outline.SetPosition(0, center + Vector3.up * 0.38f);
            outline.SetPosition(1, center + Vector3.right * 0.38f);
            outline.SetPosition(2, center + Vector3.down * 0.38f);
            outline.SetPosition(3, center + Vector3.left * 0.38f);
            DrawSegment(firstMark, center + Vector3.up * 0.18f, center + Vector3.down * 0.13f);
            secondMark.positionCount = 3;
            secondMark.SetPosition(0, center + new Vector3(-0.11f, -0.02f, 0));
            secondMark.SetPosition(1, center + Vector3.down * 0.13f);
            secondMark.SetPosition(2, center + new Vector3(0.11f, -0.02f, 0));
            return;
        }

        outline.SetPosition(0, min);
        outline.SetPosition(1, new Vector3(max.x, min.y, min.z));
        outline.SetPosition(2, max);
        outline.SetPosition(3, new Vector3(min.x, max.y, min.z));
        if (kind == WorldTaskVisualKindEnum.Construction && record.MaterialDeliveryProgress is float progress)
        {
            DrawConstructionProgress(firstMark, secondMark, min, max, progress);
        }
        if (kind == WorldTaskVisualKindEnum.Demolition)
        {
            Vector3 inset = new(0.13f, 0.13f, 0);
            DrawSegment(firstMark, min + inset, max - inset);
            DrawSegment(secondMark, new Vector3(min.x + inset.x, max.y - inset.y, min.z),
                new Vector3(max.x - inset.x, min.y + inset.y, min.z));
        }
    }

    private static void DrawConstructionProgress(LineRenderer track, LineRenderer fill, Vector3 min, Vector3 max,
        float progress)
    {
        float center = (min.x + max.x) * 0.5f;
        float halfWidth = Mathf.Min(0.34f, (max.x - min.x) * 0.34f);
        var start = new Vector3(center - halfWidth, min.y + 0.16f, min.z - 0.04f);
        var end = new Vector3(center + halfWidth, start.y, start.z);
        track.enabled = true;
        track.startColor = track.endColor = ConstructionTrack;
        DrawSegment(track, start, end);
        fill.enabled = progress > 0f;
        if (fill.enabled)
        {
            fill.startColor = fill.endColor = ConstructionDelivery;
            DrawSegment(fill, start, Vector3.Lerp(start, end, progress));
        }
    }

    private static void DrawSegment(LineRenderer line, Vector3 start, Vector3 end)
    {
        line.positionCount = 2;
        line.SetPosition(0, start);
        line.SetPosition(1, end);
    }

    private GhostTemplate ReadTemplate(int buildingId)
    {
        if (_templates.TryGetValue(buildingId, out var known))
        {
            return known;
        }
        var manager = _world.EntityManager;
        using var database = manager.CreateEntityQuery(typeof(BuildingPrefabDatabase), typeof(BuildingPrefabElement));
        if (database.CalculateEntityCount() != 1)
        {
            return null;
        }
        if (!PrefabLookupUtility.TryGetBuildingPrefab(manager.GetBuffer<BuildingPrefabElement>(database.GetSingletonEntity(), true),
                buildingId, out Entity prefab, out float textureHeightToWidth))
        {
            return null;
        }
        using var configs = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        if (configs.CalculateEntityCount() != 1)
        {
            return null;
        }
        var definitions = manager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity(), true);
        if (!BuildingConfigLookupUtility.TryGetConfig(definitions, buildingId, out var config))
        {
            return null;
        }

        var template = new GhostTemplate
        {
            HasAuthoredPostTransform = manager.HasComponent<PostTransformMatrix>(prefab),
            TextureHeightToWidth = textureHeightToWidth,
            OverlapPerSide = BuildingFootprintUtility.GetVisualOverlapPerSide(config)
        };
        if (template.HasAuthoredPostTransform)
        {
            template.AuthoredPostTransform = manager.GetComponentData<PostTransformMatrix>(prefab).Value;
        }
        var entities = new List<Entity> { prefab };
        if (manager.HasBuffer<LinkedEntityGroup>(prefab))
        {
            foreach (var entry in manager.GetBuffer<LinkedEntityGroup>(prefab, true))
            {
                if (entry.Value != prefab)
                {
                    entities.Add(entry.Value);
                }
            }
        }
        foreach (Entity entity in entities)
        {
            if (!manager.HasComponent<RenderMeshArray>(entity) || !manager.HasComponent<MaterialMeshInfo>(entity))
            {
                continue;
            }
            var meshes = manager.GetSharedComponent<RenderMeshArray>(entity);
            var info = manager.GetComponentData<MaterialMeshInfo>(entity);
            Mesh mesh = meshes.GetMesh(info);
            if (mesh == null)
            {
                continue;
            }
            Matrix4x4 relative = Matrix4x4.identity;
            Entity current = entity;
            if (manager.HasComponent<LocalToWorld>(entity) && manager.HasComponent<LocalToWorld>(prefab))
            {
                relative = (Matrix4x4)math.mul(math.inverse(manager.GetComponentData<LocalToWorld>(prefab).Value),
                    manager.GetComponentData<LocalToWorld>(entity).Value);
                current = prefab;
            }
            while (current != prefab)
            {
                if (!manager.HasComponent<LocalTransform>(current) || !manager.HasComponent<Parent>(current))
                {
                    break;
                }
                var local = manager.GetComponentData<LocalTransform>(current);
                var matrix = Matrix4x4.TRS(local.Position, local.Rotation, Vector3.one * local.Scale);
                if (manager.HasComponent<PostTransformMatrix>(current))
                {
                    matrix *= (Matrix4x4)manager.GetComponentData<PostTransformMatrix>(current).Value;
                }
                relative = matrix * relative;
                current = manager.GetComponentData<Parent>(current).Value;
            }
            template.Meshes.Add(mesh);
            template.Transforms.Add(relative);
            var sourceMaterial = meshes.GetMaterial(info);
            template.Textures.Add(sourceMaterial != null ? sourceMaterial.mainTexture : null);
        }
        // 그래픽이 없는 유효 프리팹도 현장 윤곽은 남긴다. 게임 생성/승인에 대체 프리팹을 공급하지 않는다.
        _templates.Add(buildingId, template);
        return template;
    }

    private void HideAll()
    {
        _siteOutlines?.Hide();
        _records.Clear();
        foreach (var visual in _pool)
        {
            visual.Root.SetActive(false);
        }
    }

    private void ClearVisuals()
    {
        foreach (var visual in _pool)
        {
            UnityObjectLifecycleUtility.DestroyOwned(visual.Root);
        }
        _pool.Clear();
        _records.Clear();
    }

    private void OnDisable()
    {
        ClearVisuals();
        _siteOutlines?.Dispose();
        _siteOutlines = null;
        _templates.Clear();
        _world = null;
        _ghostProperties = null;
        if (_lineMaterial != null)
        {
            UnityObjectLifecycleUtility.DestroyOwned(_lineMaterial);
        }
        if (_ghostMaterial != null)
        {
            UnityObjectLifecycleUtility.DestroyOwned(_ghostMaterial);
        }
    }
}
