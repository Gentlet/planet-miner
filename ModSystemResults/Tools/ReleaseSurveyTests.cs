using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

/// <summary>제작 도구와 같은 격리 표본을 게임 로더에 전달한다. 로컬 설치나 저장을 자동 탐색하지 않는다.</summary>
public sealed class ReleaseSurveyTests
{
    private const string Workspace = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";
    private static readonly string Root = Path.Combine(Workspace, "Library", "ModSystemValidation", "ToolTemp", "ReleaseSurvey");

    [SetUp]
    public void VerifyWorkspace()
    {
        Assert.AreEqual(Workspace, Directory.GetParent(Application.dataPath).FullName);
        Assert.IsTrue(Application.isBatchMode);
        AssertRegular(Path.Combine(Workspace, "Library"));
        AssertRegular(Path.Combine(Workspace, "Library", "ModSystemValidation"));
        AssertRegular(Path.Combine(Workspace, "Library", "ModSystemValidation", "ToolTemp"));
        AssertRegular(Root);
    }

    private static void AssertRegular(string path)
    {
        Assert.IsFalse(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), path);
    }

    private static string TestMods(string name)
    {
        Assert.IsTrue(Regex.IsMatch(name, @"\A[a-z][a-z0-9_]*\z"), name);
        var path = Path.Combine(Root, name);
        AssertRegular(path);
        path = Path.Combine(path, "Mods");
        AssertRegular(path);
        return path;
    }

    private static void Publish(string file, JObject data)
    {
        var destination = Path.Combine(Root, file);
        string serialized = data.ToString();
        if (File.Exists(destination))
        {
            AssertRegular(destination);
            // JSON을 다시 읽으면 Single이 Double이 된다. 양쪽 모두 같은 직렬화 단계를 거쳐 비교한다.
            Assert.IsTrue(JToken.DeepEquals(JObject.Parse(File.ReadAllText(destination)), JObject.Parse(serialized)), file);
            return;
        }
        using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(serialized);
    }

    private static JObject PackDigests(ContentPackSet packs)
    {
        var result = new JObject();
        foreach (var pack in packs.Packs)
        {
            result.Add(pack.Id, pack.Digest);
        }
        return result;
    }

    [UnityTest]
    public IEnumerator SampleSinglePack()
    {
        yield return SampleRegions("sounding");
    }

    [UnityTest]
    public IEnumerator SamplePackSet()
    {
        yield return SampleRegions("combined");
    }

    private static IEnumerator SampleRegions(string name)
    {
        using var world = CreateWorld("ModKit resource survey");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, TestMods(name));
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        var manager = world.EntityManager;
        var keys = ResourceKeys(catalog);
        using var buildings = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buildings.GetSingletonBuffer<BuildingConfigElement>(true),
            TestBuildingIds.MainFacility, out var facility));
        var samples = new JArray();
        // 시드는 생성 함수의 인자로만 주입한다. 플레이 설정과 World의 원본 시드를 변경하지 않는다.
        for (uint seed = 1; seed <= 16; seed++)
        {
            foreach (int radius in new[] { 1, 4 })
            {
                samples.Add(Sample(manager, keys, seed, radius, facility.Footprint));
                yield return null;
            }
        }
        Assert.AreEqual(1u, ReadSingleton<ResourceGenerationSettings>(manager).WorldSeed);
        Publish(name + "-survey.json", new JObject
        {
            ["format"] = "planetminer-survey-v1",
            ["digests"] = PackDigests(catalog.Packs),
            ["tables"] = JObject.Parse(File.ReadAllText(Path.Combine(Root, "tables.json"))),
            ["samples"] = samples
        });
    }

    private static Dictionary<int, string> ResourceKeys(ContentCatalogInitializationSystem system)
    {
        var keys = new Dictionary<int, string>();
        for (int i = 1; i <= system.Catalog.Count; i++)
        {
            var definition = system.Catalog[i];
            if (definition.Kind != ContentKindEnum.Item && definition.Kind != ContentKindEnum.Fluid)
            {
                continue;
            }
            int id = definition.LegacyId;
            if (definition.Kind == ContentKindEnum.Item)
            {
                id = id == 0 ? system.Packs.ResolveItem(system.Packs.Resolve(definition.Key, definition.Kind)).Value
                    : ConfigIdUtility.GetSequence(id);
            }
            else if (id == 0)
            {
                id = system.Packs.Resolve(definition.Key, definition.Kind);
            }
            keys.Add(id, definition.Key);
        }
        return keys;
    }

    private static JObject Sample(EntityManager manager, Dictionary<int, string> keys, uint seed, int radius, int2 mainSize)
    {
        using var configQuery = manager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        using var prefabQuery = manager.CreateEntityQuery(typeof(ResourcePrefabElement));
        var config = configQuery.GetSingletonEntity();
        var rows = manager.GetBuffer<ResourceGenerationConfigElement>(config, true);
        var rules = new ResourceGenerationUtility.BiomeRules(manager, config);
        using var prefabs = new NativeArray<Entity>(rows.Length, Allocator.Temp);
        Assert.IsTrue(ResourceGenerationUtility.TryResolvePrefabs(rows, prefabQuery.GetSingletonBuffer<ResourcePrefabElement>(true), prefabs));
        using var cells = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var sources = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        using var nodes = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        Assert.IsTrue(nodes.IsEmptyIgnoreFilter);
        var counts = new Dictionary<string, int>();
        foreach (var row in rows)
        {
            counts.Add(keys[row.TileId], 0);
        }
        var commands = new EntityCommandBuffer(Allocator.Temp);
        try
        {
            for (int y = -radius; y <= radius; y++)
            {
                for (int x = -radius; x <= radius; x++)
                {
                    cells.Clear();
                    sources.Clear();
                    ResourceGenerationUtility.GenerateChunkResources(ref commands, new int2(x, y), seed,
                        rows, prefabs, cells, sources, rules);
                    // 수원 후보는 지상 자원이나 시작 주 시설이 점유하지 않은 칸에만 등록한다.
                    foreach (var source in sources)
                    {
                        int2 cell = source.Cell;
                        if (math.all(cell >= 0) && math.all(cell < mainSize) || !cells.Add(cell))
                        {
                            continue;
                        }
                        ResourceGenerationUtility.SpawnResourceNode(ref commands, prefabs[source.ConfigIndex], cell,
                            new ResourceNode(rows[source.ConfigIndex].FluidId));
                    }
                }
            }
            commands.Playback(manager);
        }
        finally
        {
            commands.Dispose();
        }
        // 시작 게이트를 유지한 전용 World에 방금 생성한 노드만 집계하고 제거한다.
        using var entities = nodes.ToEntityArray(Allocator.Temp);
        using var clear = new EntityCommandBuffer(Allocator.Temp);
        foreach (var entity in entities)
        {
            counts[keys[manager.GetComponentData<ResourceNode>(entity).TileId]]++;
            clear.DestroyEntity(entity);
        }
        clear.Playback(manager);
        return new JObject { ["seed"] = seed, ["radius"] = radius, ["counts"] = JObject.FromObject(counts) };
    }
}
