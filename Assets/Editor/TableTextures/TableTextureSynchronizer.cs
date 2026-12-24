using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class TableTextureSynchronizer
{
    private const string SubScenePath = "Assets/Scenes/V2 Test Scene/sub.unity";
    private const string ConfigRoot = "Assets/Resources/Config/";
    private const string MaterialsRoot = "Assets/Resources/Materials/";
    private const string BaseMap = "_BaseMap";

    /// <summary>생성 JSON과 저장된 프리팹 등록을 대조해 프로젝트 머티리얼의 텍스처 참조를 저장한다.</summary>
    [MenuItem("Tools/Planet Miner/Apply Table Textures")]
    public static void Apply()
    {
        int updated = ApplyGeneratedTextures();
        Debug.Log($"Table textures applied. Updated materials: {updated}.");
    }

    /// <summary>Unity에 생성 JSON과 이미지 임포트를 완료한 뒤 저장이 확인된 머티리얼 수를 반환한다.</summary>
    public static int ApplyGeneratedTextures()
    {
        RequireEditMode();
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        string buildingJson = ReadImportedConfig("BuildingDefinitions.json");
        string itemJson = ReadImportedConfig("ItemConfig.json");
        string worldJson = ReadImportedConfig("WorldGenerationConfig.json");
        ValidateFluidTextures();
        // 임포트 이후 Play Mode 전환이 예약된 경우 머티리얼을 저장하지 않는다.
        RequireEditMode();
        return SaveChanges(ReadAssignments(buildingJson, itemJson, worldJson));
    }

    /// <summary>빌드가 사용할 생성 JSON과 저장된 머티리얼 참조를 확인한다.</summary>
    internal static void ValidateGeneratedTextures()
    {
        ValidateFluidTextures();
        var assignments = ReadAssignments(
            ReadImportedConfig("BuildingDefinitions.json"),
            ReadImportedConfig("ItemConfig.json"),
            ReadImportedConfig("WorldGenerationConfig.json"));
        foreach (var assignment in assignments)
        {
            Material material = assignment.Key;
            var (owner, texture, uv) = assignment.Value;
            string materialPath = AssetDatabase.GetAssetPath(material);
            if (EditorUtility.IsDirty(material))
            {
                throw new InvalidDataException($"{owner}: material '{materialPath}' has unsaved changes. Save or revert the edit before building.");
            }

            if (MatchesAssignment(material, texture, uv))
            {
                continue;
            }

            Texture actual = material.GetTexture(BaseMap);
            string expectedPath = texture == null ? "(none)" : AssetDatabase.GetAssetPath(texture);
            string actualPath = actual == null ? "(none)" : AssetDatabase.GetAssetPath(actual);
            throw new InvalidDataException(
                $"{owner}: material '{materialPath}' must reference '{expectedPath}' with its table UVs. Current texture: '{actualPath}'. " +
                "Run Tools > Planet Miner > Apply Table Textures before building.");
        }
    }

    internal static Dictionary<Material, (string Owner, Texture2D Texture, Rect? Uv)> ReadAssignments(
        string buildingJson, string itemJson, string worldJson)
    {
        var assignments = new Dictionary<Material, (string Owner, Texture2D Texture, Rect? Uv)>();
        Scene scene = EditorSceneManager.OpenPreviewScene(SubScenePath);
        try
        {
            var buildings = FindAuthoring<BuildingPrefabDatabaseAuthoring>(scene).Prefabs
                .ToDictionary(entry => entry.BuildingId);
            ValidateSharedCornerAssets(buildings.Values);
            var items = FindAuthoring<ItemPrefabDatabaseAuthoring>(scene).GetRegisteredPrefabs()
                .ToDictionary(entry => entry.Type, entry => entry.Prefab);
            var resources = FindAuthoring<ResourcePrefabDatabaseAuthoring>(scene).GetRegisteredPrefabs()
                .Where(entry => entry.Prefab != null && entry.TileId != 0)
                .ToDictionary(entry => entry.TileId, entry => entry.Prefab);
            var droneMaterials = FindPrefabDependencies(new[] { FindAuthoring<DronePrefabDatabaseAuthoring>(scene).Prefab });
            var protectedMaterials = FindPrefabDependencies(resources.Values);
            protectedMaterials.UnionWith(droneMaterials);
            var itemTypes = new Dictionary<int, BuiltInItemEnum>();

            foreach (JToken row in ReadRows(buildingJson, "buildingDefinitions"))
            {
                int id = row.Value<int>("buildingId");
                string owner = $"BuildingDefinitions {id}";
                if (!buildings.Remove(id, out var entry))
                {
                    throw new InvalidDataException($"{owner}: missing prefab or duplicate BuildingId.");
                }

                Material baseMaterial = AddBaseAssignment(assignments, protectedMaterials, entry.Prefab,
                    "Building", owner, row.Value<string>("textureResourcePath"));
                AddCornerAssignment(assignments, protectedMaterials, entry, baseMaterial,
                    owner, row.Value<string>("cornerTextureResourcePath"));
            }

            foreach (JToken row in ReadRows(itemJson, "Items"))
            {
                int id = row.Value<int>("ItemId");
                string owner = $"ItemConfig {id}";
                string name = row.Value<string>("ItemType");
                if (!Enum.TryParse(name, out BuiltInItemEnum type) || type == BuiltInItemEnum.None ||
                    type.ToString() != name || !items.Remove(type, out GameObject prefab))
                {
                    throw new InvalidDataException($"{owner}: missing prefab or duplicate ItemType '{name}'.");
                }

                itemTypes.Add(id, type);
                AddBaseAssignment(assignments, protectedMaterials, prefab, "Item", owner,
                    row.Value<string>("TextureResourcePath"));
            }

            var seenResourceTypes = new HashSet<int>();
            foreach (var row in ReadRows(worldJson, "configs"))
            {
                int fluidId = row.Value<int>("fluidId");
                int id = row.Value<int>("itemId");
                string owner = $"WorldGenerationConfig {(fluidId > 0 ? fluidId : id)}";
                int tileId = fluidId;
                if (fluidId == 0)
                {
                    if (!itemTypes.TryGetValue(id, out var type))
                    {
                        throw new InvalidDataException($"{owner}: unknown item ID.");
                    }
                    tileId = (int)type;
                }
                if (!seenResourceTypes.Add(tileId))
                {
                    throw new InvalidDataException($"{owner}: duplicate resource ID.");
                }

                string atlasPath = row.Value<string>("atlasResourcePath");
                if (!resources.TryGetValue(tileId, out var prefab))
                {
                    var patch = new ResourcePatchSettings
                    {
                        Weight = row.Value<float>("weight"),
                        CellFillChance = row.Value<float>("cellFillChance")
                    };
                    if (patch.IsEnabled)
                    {
                        throw new InvalidDataException($"{owner}: missing registered resource prefab.");
                    }
                    ReadAtlas(owner, atlasPath);
                    continue;
                }

                AddBaseAssignment(assignments, droneMaterials, prefab, "Resource", owner, atlasPath, isAtlas: true);
            }

            if (buildings.Count != 0 || items.Count != 0)
            {
                throw new InvalidDataException(
                    $"Missing texture rows for registered buildings [{string.Join(", ", buildings.Keys)}] " +
                    $"or items [{string.Join(", ", items.Keys)}].");
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }

        return assignments;
    }

    private static void RequireEditMode()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            throw new InvalidOperationException("Apply table textures while the Unity Editor is in Edit Mode.");
        }

        if (EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer)
        {
            throw new InvalidOperationException("Apply table textures after Unity finishes compiling or building.");
        }
    }

    private static string ReadImportedConfig(string fileName)
    {
        string path = ConfigRoot + fileName;
        var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        if (asset == null)
        {
            throw new InvalidDataException($"Missing generated table at '{path}'.");
        }

        string imported = asset.text;
        string onDisk = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Application.dataPath), path));
        if (!string.Equals(imported, onDisk, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Generated table '{path}' has changes Unity has not imported.");
        }

        return imported;
    }

    private static JArray ReadRows(string json, string key)
    {
        if (JObject.Parse(json)[key] is not JArray rows || rows.Count == 0)
        {
            throw new InvalidDataException($"Missing generated table rows for '{key}'.");
        }

        return rows;
    }

    private static T FindAuthoring<T>(Scene scene) where T : Component
    {
        return scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true)).Single();
    }

    private static HashSet<string> FindPrefabDependencies(IEnumerable<GameObject> prefabs)
    {
        var paths = prefabs.Select(prefab => AssetDatabase.GetAssetPath(prefab))
            .Where(path => !string.IsNullOrEmpty(path)).Distinct().ToArray();
        return AssetDatabase.GetDependencies(paths).ToHashSet();
    }

    private static Material AddBaseAssignment(
        Dictionary<Material, (string Owner, Texture2D Texture, Rect? Uv)> assignments,
        HashSet<string> protectedMaterials,
        GameObject prefab,
        string domain,
        string owner,
        string imagePath, bool isAtlas = false)
    {
        if (prefab == null)
        {
            throw new InvalidDataException($"{owner}: no prefab is registered for '{imagePath}'.");
        }

        Texture2D texture = isAtlas ? ReadAtlas(owner, imagePath) : ReadTexture(owner, imagePath);
        Rect? uv = isAtlas
            ? ResourceTileAtlasLayout.GetTileUv(0, texture.width == ResourceTileAtlasLayout.ConnectedAtlasSize)
            : null;
        var renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
        if (renderers.Length != 1)
        {
            throw new InvalidDataException($"{owner}: prefab '{prefab.name}' must have one MeshRenderer.");
        }

        var materials = renderers[0].sharedMaterials;
        if (materials.Length != 1)
        {
            throw new InvalidDataException($"{owner}: prefab '{prefab.name}' must have one material slot.");
        }

        Material material = materials[0];
        AddMaterialAssignment(assignments, protectedMaterials, material, domain, owner, texture, uv);
        return material;
    }

    private static void AddCornerAssignment(
        Dictionary<Material, (string Owner, Texture2D Texture, Rect? Uv)> assignments,
        HashSet<string> protectedMaterials,
        BuildingPrefabDatabaseAuthoring.BuildingPrefabEntry entry,
        Material baseMaterial,
        string owner,
        string imagePath)
    {
        Material material = entry.CornerMaterial;
        if (material == null)
        {
            if (!string.IsNullOrEmpty(imagePath))
            {
                throw new InvalidDataException($"{owner}: prefab '{entry.Prefab.name}' needs a registered corner material for '{imagePath}'.");
            }

            return;
        }

        if (material == baseMaterial)
        {
            throw new InvalidDataException($"{owner}: base and corner textures require separate materials.");
        }

        string cornerOwner = $"{owner} corner";
        Texture2D texture = null;
        if (!string.IsNullOrEmpty(imagePath))
        {
            if (entry.ClockwiseCornerMesh == null)
            {
                throw new InvalidDataException($"{cornerOwner}: prefab '{entry.Prefab.name}' needs a registered clockwise corner mesh.");
            }
            if (entry.Prefab.GetComponent<MeshRenderer>() == null)
            {
                throw new InvalidDataException($"{cornerOwner}: prefab '{entry.Prefab.name}' needs a root MeshRenderer.");
            }
            var filter = entry.Prefab.GetComponent<MeshFilter>();
            if (filter == null)
            {
                throw new InvalidDataException($"{cornerOwner}: prefab '{entry.Prefab.name}' needs a root MeshFilter.");
            }
            if (filter.sharedMesh == null)
            {
                throw new InvalidDataException($"{cornerOwner}: prefab '{entry.Prefab.name}' needs a base mesh.");
            }

            texture = ReadTexture(cornerOwner, imagePath);
        }

        // 행에서 코너 경로를 제거하면 전용 슬롯을 비워 다음 베이킹에서 코너 등록을 해제한다.
        AddMaterialAssignment(assignments, protectedMaterials, material, "Building", cornerOwner, texture);
    }

    private static void ValidateSharedCornerAssets(IEnumerable<BuildingPrefabDatabaseAuthoring.BuildingPrefabEntry> entries)
    {
        foreach (var registrations in entries.Where(entry => entry.Prefab != null).GroupBy(entry => entry.Prefab))
        {
            var entry = registrations.First();
            if (registrations.Any(other => !entry.HasSameCornerAssets(other)))
            {
                throw new InvalidDataException($"BuildingDefinitions: shared prefab '{entry.Prefab.name}' has conflicting corner assets.");
            }
        }
    }

    private static void ValidateFluidTextures()
    {
        foreach (var row in ReadRows(ReadImportedConfig("FluidConfig.json"), "fluids"))
        {
            string path = row.Value<string>("textureResourcePath");
            if (!string.IsNullOrEmpty(path))
            {
                ReadTexture($"Fluid {row.Value<int>("fluidId")}", path);
            }
        }
    }

    private static Texture2D ReadAtlas(string owner, string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw new InvalidDataException($"{owner}: atlas path is missing.");
        }
        if (!path.StartsWith("Sprites/Resource/Atlases/", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{owner}: atlas path must point into Sprites/Resource/Atlases.");
        }
        var texture = ReadTexture(owner, path);
        if (!ResourceTileAtlasLayout.IsSupportedAtlas(texture.width, texture.height))
        {
            throw new InvalidDataException($"{owner}: '{path}' must be a resource tile atlas.");
        }
        return texture;
    }

    private static Texture2D ReadTexture(string owner, string imagePath)
    {
        if (string.IsNullOrEmpty(imagePath) || !imagePath.StartsWith("Sprites/", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{owner}: invalid texture resource path '{imagePath}'.");
        }

        var texture = Resources.Load<Texture2D>(imagePath);
        if (texture == null)
        {
            throw new InvalidDataException($"{owner}: texture '{imagePath}' was not found.");
        }

        if (Path.ChangeExtension(AssetDatabase.GetAssetPath(texture), null) != "Assets/Resources/" + imagePath)
        {
            throw new InvalidDataException($"{owner}: texture path '{imagePath}' must match its asset path under Assets/Resources.");
        }

        return texture;
    }

    private static void AddMaterialAssignment(
        Dictionary<Material, (string Owner, Texture2D Texture, Rect? Uv)> assignments,
        HashSet<string> protectedMaterials,
        Material material,
        string domain,
        string owner,
        Texture2D texture,
        Rect? uv = null)
    {
        if (material == null)
        {
            throw new InvalidDataException($"{owner}: no material is assigned.");
        }

        string materialPath = AssetDatabase.GetAssetPath(material);
        if (!materialPath.StartsWith(MaterialsRoot + domain + "/", StringComparison.Ordinal) ||
            protectedMaterials.Contains(materialPath))
        {
            throw new InvalidDataException($"{owner}: material '{materialPath}' is outside its texture ownership.");
        }

        if (!material.HasProperty(BaseMap) || (uv.HasValue && !material.HasProperty("_MainTex")))
        {
            throw new InvalidDataException($"{owner}: material '{materialPath}' does not have a {BaseMap} texture slot.");
        }

        if (assignments.TryGetValue(material, out var existing) && (existing.Texture != texture || existing.Uv != uv))
        {
            throw new InvalidDataException(
                $"{owner} and {existing.Owner} request different textures for material '{materialPath}'.");
        }

        assignments[material] = (owner, texture, uv);
    }

    private static int SaveChanges(Dictionary<Material, (string Owner, Texture2D Texture, Rect? Uv)> changes)
    {
        var updates = new List<(Material Material, string Owner, Texture2D Texture, Rect? Uv)>();
        foreach (var change in changes)
        {
            Material material = change.Key;
            var (owner, texture, uv) = change.Value;
            // Inspector에서 미저장 텍스처가 Table과 이미 일치할 수 있으므로 변경 대상을 거르기 전에 확인한다.
            if (EditorUtility.IsDirty(material))
            {
                throw new InvalidOperationException(
                    $"{owner}: material '{AssetDatabase.GetAssetPath(material)}' has unsaved changes.");
            }

            if (MatchesAssignment(material, texture, uv))
            {
                continue;
            }

            if (!AssetDatabase.IsOpenForEdit(material))
            {
                throw new InvalidOperationException(
                    $"{owner}: material '{AssetDatabase.GetAssetPath(material)}' cannot be edited.");
            }

            CheckMaterialWriteAccess(AssetDatabase.GetAssetPath(material), owner);
            updates.Add((material, owner, texture, uv));
        }

        int savedCount = 0;
        foreach (var (material, owner, texture, uv) in updates)
        {
            string materialPath = AssetDatabase.GetAssetPath(material);
            Undo.RecordObject(material, "Apply Table Texture");
            material.SetTexture(BaseMap, texture);
            if (uv is Rect rect)
            {
                material.SetTextureScale(BaseMap, rect.size);
                material.SetTextureOffset(BaseMap, rect.position);
                material.SetTexture("_MainTex", texture);
                material.SetTextureScale("_MainTex", rect.size);
                material.SetTextureOffset("_MainTex", rect.position);
            }

            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);

            // 파일 교체에 실패해도 SaveAssetIfDirty가 반환할 수 있으므로 저장된 참조를 다시 확인한다.
            AssetDatabase.ImportAsset(materialPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            var saved = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (saved == null)
            {
                throw new IOException(
                    $"{owner}: could not reload material '{materialPath}' after saving. Verified before failure: {savedCount}.");
            }

            if (!MatchesAssignment(saved, texture, uv))
            {
                throw new IOException(
                    $"{owner}: texture was not saved to '{materialPath}'. Verified before failure: {savedCount}.");
            }

            savedCount++;
        }

        return savedCount;
    }

    private static bool MatchesAssignment(Material material, Texture2D texture, Rect? uv)
    {
        if (material.GetTexture(BaseMap) != texture)
        {
            return false;
        }
        return uv is not Rect rect || (material.GetTextureScale(BaseMap) == rect.size &&
            material.GetTextureOffset(BaseMap) == rect.position && material.GetTexture("_MainTex") == texture &&
            material.GetTextureScale("_MainTex") == rect.size && material.GetTextureOffset("_MainTex") == rect.position);
    }

    private static void CheckMaterialWriteAccess(string materialPath, string owner)
    {
        string fullPath = Path.Combine(Path.GetDirectoryName(Application.dataPath), materialPath);
        try
        {
            // 이미 쓰기가 차단된 파일은 Unity의 네이티브 저장 대화상자를 열기 전에 알린다.
            using var handle = File.Open(fullPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{owner}: material '{materialPath}' cannot be opened for writing. No textures were saved.", error);
        }
    }

}
