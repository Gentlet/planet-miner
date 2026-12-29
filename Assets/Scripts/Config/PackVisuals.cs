using System;
using System.Collections.Generic;
using System.IO;
using Unity.Entities;
using Unity.Rendering;
using UnityEngine;

/// <summary>
/// 현재 World의 외부 PNG와 복제 머티리얼을 소유한다. 원본 머티리얼과 다른 World의 매핑은 공유 변경하지 않는다.
/// UI에는 활성 World의 이미지만 노출하고 후보 폐기 또는 세션 종료 때 함께 해제한다.
/// </summary>
internal sealed class PackVisuals : IDisposable
{
    private readonly Dictionary<PackImage, Texture2D> _textures = new();
    private readonly List<Material> _materials = new();
    private readonly Dictionary<int, Texture2D> _fluidIcons = new();
    private readonly List<Texture2D> _floorTextures = new();

    internal Texture2D FloorTexture(int index) =>
        index > 0 && index <= _floorTextures.Count ? _floorTextures[index - 1] : null;

    internal static PackVisuals Current
    {
        get
        {
            var world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated ? world.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Visuals : null;
        }
    }

    internal Texture2D Texture(PackImage image) => _textures[image];

    internal Texture2D FluidIcon(int id) => _fluidIcons.GetValueOrDefault(id);

    internal static PackVisuals Load(WorldContent content)
    {
        var result = new PackVisuals();
        try
        {
            foreach (var item in content.Items)
            {
                result.Decode(item.Image);
                result.Decode(item.DepositAtlas);
            }
            foreach (var fluid in content.Fluids)
            {
                result.Decode(fluid.SourceAtlas);
                if (fluid.Image == null) continue;
                result.Decode(fluid.Image);
                result._fluidIcons.Add(fluid.Definition.FluidId, result.Texture(fluid.Image));
            }
            if (content.Biomes != null)
            {
                foreach (var image in content.Biomes.Images)
                {
                    result.Decode(image);
                    result._floorTextures.Add(result.Texture(image));
                }
            }
            if (content.Buildings != null)
            {
                foreach (var building in content.Buildings.Templates)
                {
                    result.Decode(building.Image);
                }
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private void Decode(PackImage image)
    {
        if (image == null || _textures.ContainsKey(image))
        {
            return;
        }
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
        {
            name = Path.GetFileName(image.Path),
            hideFlags = HideFlags.HideAndDontSave,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        _textures.Add(image, texture);
        if (!ImageConversion.LoadImage(texture, image.Bytes, true) || texture.width != image.Width || texture.height != image.Height)
        {
            throw new InvalidDataException($"{image.Path} / PNG 디코딩 실패");
        }
        image.ReleaseEncodedData();
    }

    // 모든 DB를 검사한 뒤 한 번 호출한다. 복제로 인한 구조 변경이 끝난 뒤에만 원본 버퍼를 다시 얻는다.
    internal void Publish(EntityManager manager, IReadOnlyList<PackItem> items, PackBuildings buildings,
        IReadOnlyList<PackFluid> fluids)
    {
        using var itemQuery = manager.CreateEntityQuery(typeof(ItemPrefabDatabase));
        using var buildingQuery = manager.CreateEntityQuery(typeof(BuildingPrefabDatabase));
        using var resourceQuery = manager.CreateEntityQuery(typeof(ResourcePrefabDatabase));
        Entity itemDb = itemQuery.GetSingletonEntity();
        Entity buildingDb = buildingQuery.GetSingletonEntity();
        Entity resourceDb = resourceQuery.GetSingletonEntity();
        var itemEntries = new List<ItemPrefabElement>();
        var buildingEntries = new List<BuildingPrefabElement>();
        var resourceEntries = new List<ResourcePrefabElement>();
        var clones = new List<Entity>();
        try
        {
            foreach (var item in items)
            {
                var type = item.Config.ItemType;
                if (!PrefabLookupUtility.TryGetItemPrefab(manager.GetBuffer<ItemPrefabElement>(itemDb, true),
                    item.Template, out Entity source))
                {
                    throw new InvalidDataException($"품목 원형 누락 / {item.Template}");
                }
                var prefab = CreateVisual(manager, source, item.Image, clones);
                if (prefab != source)
                {
                    manager.SetComponentData(prefab, new ItemIdentity(type));
                }
                itemEntries.Add(new ItemPrefabElement(type, prefab));
                if (!item.Deposit.HasValue)
                {
                    continue;
                }
                if (!PrefabLookupUtility.TryGetResourcePrefab(manager.GetBuffer<ResourcePrefabElement>(resourceDb, true),
                    item.Template.Value, out Entity mineral))
                {
                    throw new InvalidDataException($"광물 원형 누락 / {item.Template}");
                }
                // 아틀라스가 없는 광맥은 기존 팩의 품목 이미지 전체를 표시한다.
                var deposit = CreateVisual(manager, mineral, item.DepositAtlas ?? item.Image, clones,
                    isResourceAtlas: item.DepositAtlas != null);
                resourceEntries.Add(new ResourcePrefabElement(type, deposit));
            }
            foreach (var fluid in fluids)
            {
                if (!fluid.Source.HasValue) continue;
                if (!PrefabLookupUtility.TryGetResourcePrefab(manager.GetBuffer<ResourcePrefabElement>(resourceDb, true),
                    fluid.SourceTemplate, out var prefab))
                {
                    throw new InvalidDataException($"유체원 원형 누락 / {fluid.SourceTemplate}");
                }
                var source = CreateVisual(manager, prefab, fluid.SourceAtlas, clones, isResourceAtlas: true);
                resourceEntries.Add(new ResourcePrefabElement(ItemIndex.None, source, fluid.Definition.FluidId));
            }
            if (buildings != null)
            {
                foreach (var building in buildings.Templates)
                {
                    if (!PrefabLookupUtility.TryGetBuildingPrefab(manager.GetBuffer<BuildingPrefabElement>(buildingDb, true),
                        building.TemplateId, out Entity source, out float ratio))
                    {
                        throw new InvalidDataException($"건물 원형 누락 / {building.TemplateId}");
                    }
                    var prefab = CreateVisual(manager, source, building.Image, clones);
                    if (building.Image != null)
                    {
                        ratio = (float)building.Image.Height / building.Image.Width;
                    }
                    buildingEntries.Add(new BuildingPrefabElement(prefab, building.Id, ratio));
                }
            }
            var itemRows = manager.GetBuffer<ItemPrefabElement>(itemDb);
            var buildingRows = manager.GetBuffer<BuildingPrefabElement>(buildingDb);
            var resourceRows = manager.GetBuffer<ResourcePrefabElement>(resourceDb);
            itemRows.EnsureCapacity(itemRows.Length + itemEntries.Count);
            buildingRows.EnsureCapacity(buildingRows.Length + buildingEntries.Count);
            resourceRows.EnsureCapacity(resourceRows.Length + resourceEntries.Count);
            foreach (var entry in itemEntries) itemRows.Add(entry);
            foreach (var entry in buildingEntries) buildingRows.Add(entry);
            foreach (var entry in resourceEntries) resourceRows.Add(entry);
        }
        catch
        {
            foreach (var clone in clones)
            {
                if (manager.Exists(clone))
                {
                    manager.DestroyEntity(clone);
                }
            }
            throw;
        }
    }

    private Entity CreateVisual(EntityManager manager, Entity source, PackImage image, List<Entity> clones,
        bool isResourceAtlas = false)
    {
        if (image == null)
        {
            return source;
        }

        Entity root = manager.Instantiate(source);
        clones.Add(root);
        var group = new List<Entity> { root };
        if (manager.HasBuffer<LinkedEntityGroup>(root))
        {
            foreach (var member in manager.GetBuffer<LinkedEntityGroup>(root, true))
            {
                if (member.Value != root)
                {
                    group.Add(member.Value);
                }
            }
        }
        // 복제본을 원형으로 유지한다. 자식도 실물 조회와 렌더링에서 배제한다.
        int renderers = 0;
        foreach (Entity member in group)
        {
            manager.AddComponent<Prefab>(member);
            if (!manager.HasComponent<MaterialMeshInfo>(member))
            {
                continue;
            }
            var info = manager.GetComponentData<MaterialMeshInfo>(member);
            if (info.HasMaterialMeshIndexRange || !manager.HasComponent<RenderMeshArray>(member))
            {
                throw new InvalidDataException($"{image.Path} / 단일 메시 원형이 필요합니다.");
            }
            var meshes = manager.GetSharedComponent<RenderMeshArray>(member);
            var original = meshes.GetMaterial(info);
            var mesh = meshes.GetMesh(info);
            if (original == null || mesh == null || !original.HasProperty("_BaseMap"))
            {
                throw new InvalidDataException($"{image.Path} / 원형 메시 또는 머티리얼을 찾을 수 없습니다.");
            }
            var material = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
            _materials.Add(material);
            // 첫 타일은 원형 머티리얼을 그대로 쓰며 나머지는 ResourceTilePresentationSystem이 선택한다.
            var uv = isResourceAtlas
                ? ResourceTileAtlasLayout.GetTileUv(0, image.Width == ResourceTileAtlasLayout.ConnectedAtlasSize)
                : new Rect(0f, 0f, 1f, 1f);
            ApplyTexture(material, "_BaseMap", Texture(image), uv);
            if (material.HasProperty("_MainTex"))
            {
                ApplyTexture(material, "_MainTex", Texture(image), uv);
            }
            manager.SetSharedComponent(member, new RenderMeshArray(new[] { material }, new[] { mesh }));
            manager.SetComponentData(member, MaterialMeshInfo.FromRenderMeshArrayIndices(0, 0, info.SubMesh));
            renderers++;
        }
        if (renderers != 1)
        {
            throw new InvalidDataException($"{image.Path} / 단일 렌더러 원형이 필요합니다.");
        }
        return root;
    }

    private static void ApplyTexture(Material material, string property, Texture2D texture, Rect uv)
    {
        material.SetTexture(property, texture);
        material.SetTextureScale(property, uv.size);
        material.SetTextureOffset(property, uv.position);
    }

    public void Dispose()
    {
        foreach (var material in _materials) UnityObjectLifecycleUtility.DestroyOwned(material);
        foreach (var texture in _textures.Values) UnityObjectLifecycleUtility.DestroyOwned(texture);
        _materials.Clear();
        _floorTextures.Clear();
        _fluidIcons.Clear();
        _textures.Clear();
    }
}
