using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class ModLocalizationTests
{
    private const string Research = "ironworks:research/rolling";
    private const string Recipe = "ironworks:recipe/rolled_rods";

    [TestCase("fr", Research, "displayName", "Laminage")]
    [TestCase("en", "base:item/iron", "displayName", "Metal")]
    [TestCase("en", "foundry:building/press", "displayName", "Press")]
    [TestCase("en", "ironworks:item/absent", "displayName", "Unknown")]
    [TestCase("en", Research, "cycleDuration", "1")]
    [TestCase("en", Research, "displayName", "<b>Metal</b>")]
    [TestCase("en", Research, "description", "First\nSecond")]
    [TestCase("en", Recipe, "displayName", "No original label")]
    [TestCase("en", "@pack", "description", "No original description")]
    [TestCase("en", Research, null, null)]
    public void InvalidUnusedTranslationsAreRejectedAtTheirSource(string language, string key, string field, string value)
    {
        using var packs = new PreviewPackFolder();
        packs.Install("ironworks", manifest =>
        {
            var row = new JObject();
            if (field != null) row[field] = value;
            manifest["translations"] = new JObject { [language] = new JObject { [key] = row } };
        });
        var selection = ModSelection.Discover(packs.Mods);
        selection.SetLanguage(ModLanguageEnum.Korean);
        var error = Assert.Throws<InvalidDataException>(() =>
            LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled));
        StringAssert.Contains("manifest.json", error.Message);
        StringAssert.Contains("translations", error.Message);
        StringAssert.Contains("행", error.Message);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void NeitherTheOriginalNorTheTranslationCanExceedUtf8Capacity(bool originalTooLong)
    {
        using var packs = new PreviewPackFolder();
        packs.Install("ironworks", manifest =>
        {
            string invalid = new string('철', 42);
            if (originalTooLong) manifest["researches"][0]["displayName"] = invalid;
            manifest["translations"] = new JObject
            {
                ["en"] = new JObject { [Research] = Name(originalTooLong ? "Rolling" : invalid) }
            };
        });
        var selection = ModSelection.Discover(packs.Mods);
        selection.SetLanguage(ModLanguageEnum.English);
        var error = Assert.Throws<InvalidDataException>(() =>
            LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled));
        StringAssert.Contains("125바이트", error.Message);
        StringAssert.Contains(originalTooLong ? "researches[0]" : "translations", error.Message);
    }

    [Test]
    public void LegacyDraftAutomaticLanguageAndRecoveryStayIndependentOfSaveMatching()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("saltworks", Translate);
        packs.Install("volcanic");
        string path = Path.Combine(Path.GetDirectoryName(packs.Mods), "disabled-mods.json");
        File.WriteAllText(path, "[\"local:volcanic\"]");
        var draft = ModSelection.Discover(packs.Mods);
        Assert.AreEqual(ModLanguageEnum.Original, draft.Language);
        var original = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, draft.Enabled);
        Assert.AreEqual("소금", original.Items.Single().DisplayName);
        draft.MatchSave(original.Packs);
        draft.SetLanguage(ModLanguageEnum.Automatic);
        Assert.IsTrue(draft.MatchingSave);
        Assert.IsTrue(JToken.Parse(File.ReadAllText(path)) is JArray);
        Assert.AreEqual(ModLanguageEnum.Korean, ModLocalization.PlatformLanguage(SystemLanguage.Korean));
        Assert.AreEqual(ModLanguageEnum.English, ModLocalization.PlatformLanguage(SystemLanguage.English));
        Assert.AreEqual(ModLanguageEnum.Original, ModLocalization.PlatformLanguage(SystemLanguage.Unknown));
        string expected = Application.systemLanguage switch
        {
            SystemLanguage.English => "Salt",
            SystemLanguage.Korean => "결정염",
            _ => "소금"
        };
        var automatic = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, draft.Enabled);
        Assert.AreEqual(expected, automatic.Items.Single().DisplayName);
        draft.ValidateCandidate(automatic.Packs);
        draft.Save();
        Assert.AreEqual(ModLanguageEnum.Automatic, ModSelection.Discover(packs.Mods).Language);
        Assert.IsNull(Task.Run(() => ModSelection.CheckInstalled(packs.Mods, original.Packs)).GetAwaiter().GetResult());
        draft.SetLanguage(ModLanguageEnum.Original);
        draft.Save();
        CollectionAssert.AreEqual(new[] { "local:volcanic" }, JArray.Parse(File.ReadAllText(path)).Values<string>());
        const string invalid = "{\"format\":2,\"disabled\":[],\"language\":\"xx\"}";
        File.WriteAllText(path, invalid);
        Assert.Throws<InvalidDataException>(() => ModSelection.Discover(packs.Mods));
        var recovered = ModSelection.Discover(packs.Mods, allowRecovery: true);
        Assert.IsNotEmpty(recovered.Warning);
        Assert.IsEmpty(recovered.Enabled);
        Assert.AreEqual(invalid, File.ReadAllText(path));
    }

    [Test]
    public void BiomeAndGoalNamesDoNotAffectTheirRulesOrIds()
    {
        using var packs = new PreviewPackFolder();
        const string biome = "volcanic:biome/ash";
        const string goal = "volcanic:goal/survey";
        packs.Install("volcanic", manifest =>
        {
            manifest["goals"] = new JArray(new JObject
            {
                ["id"] = goal, ["displayName"] = "재의 흔적", ["description"] = "돌을 납품하세요.",
                ["deliveries"] = new JArray(new JObject { ["item"] = "base:item/stone", ["amount"] = 2 })
            });
            manifest["translations"] = new JObject
            {
                ["en"] = new JObject
                {
                    [biome] = Name("Ash plain"),
                    [goal] = new JObject { ["displayName"] = "Ash trail", ["description"] = "Deliver stone." }
                }
            };
        });
        var draft = ModSelection.Discover(packs.Mods);
        var original = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, draft.Enabled);
        draft.SetLanguage(ModLanguageEnum.English);
        var translated = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, draft.Enabled);
        int id = original.Packs.Resolve(biome, ContentKindEnum.Biome);
        Assert.AreEqual("화산재 평원", original.Biomes.DisplayName(id));
        Assert.AreEqual("Ash plain", translated.Biomes.DisplayName(id));
        var objective = translated.Goals.Definitions.Single();
        Assert.AreEqual(original.Goals.Definitions.Single().Id, objective.Id);
        Assert.AreEqual(goal, objective.Key);
        Assert.AreEqual("Ash trail", objective.DisplayName);
        Assert.AreEqual("Deliver stone.", objective.Description);
        Assert.AreEqual(2, objective.Deliveries.Single().Amount);
        Assert.IsNull(ContentPackSet.Incompatibility(original.Packs, translated.Packs));
    }

    [Test]
    public void MenuLanguageChangeRefreshesTitlesPreservingTogglesUntilApply()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("saltworks", Translate);
        var window = ScriptableObject.CreateInstance<ModPanelTestWindow>();
        try
        {
            // 패널에 붙어 있어야 선택과 언어 변경 이벤트가 실제로 전파된다.
            window.Show();
            var root = window.rootVisualElement;
            var menu = new ModManagerView(root, _ => Assert.Fail("언어 선택만으로 적용하면 안 됩니다."), () => { }, packs.Mods);
            menu.Open(null, null, false);
            var language = root.Q<DropdownField>("mod-language");
            Assert.AreEqual("원문", language.value);
            // choices를 교체하면 기존 인덱스의 표시값도 바뀐다. 다시 열어 저장된 설정을 읽은 뒤 선택한다.
            menu.Close();
            language.choices = language.choices.AsEnumerable().Reverse().ToList();
            menu.Open(null, null, false);
            Assert.AreEqual("원문", language.value);
            var card = root.Q<VisualElement>("mod-local:saltworks");
            StringAssert.StartsWith("염수 처리", card.Q<Label>(className: "pm-section__title").text);
            card.Q<Toggle>("mod-enabled").value = false;
            language.value = "English";
            card = root.Q<VisualElement>("mod-local:saltworks");
            StringAssert.StartsWith("Tidal Works", card.Q<Label>(className: "pm-section__title").text);
            Assert.IsFalse(card.Q<Toggle>("mod-enabled").value);
            menu.Close();
        }
        finally
        {
            window.Close();
        }
        Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(packs.Mods), "disabled-mods.json")));
        var restored = ModSelection.Discover(packs.Mods);
        Assert.AreEqual(ModLanguageEnum.Original, restored.Language);
        Assert.AreEqual(1, restored.Enabled.Count());
    }

    [UnityTest]
    public IEnumerator LanguageChangedAfterPreparationCannotPreviewOrPublishStaleLabels()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("saltworks", Translate);
        var draft = ModSelection.Discover(packs.Mods);
        draft.SetLanguage(ModLanguageEnum.English);
        var scene = new Unity.Entities.Hash128(UnityEditor.AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        using var candidate = new GameLoadWorldPreparation(scene, packs.Mods, draft);
        draft.SetLanguage(ModLanguageEnum.Korean);
        double deadline = Time.realtimeSinceStartupAsDouble + 45;
        while (!candidate.IsReady)
        {
            candidate.AdvanceInitialization();
            Assert.IsFalse(candidate.HasFailed, candidate.ContentError);
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            yield return null;
        }

        // 설치 파일과 지문은 동일해도 다른 언어로 만든 후보를 공개하거나 선택 파일에 쓰면 안 된다.
        draft.ValidateCandidate(candidate.Packs);
        var inspection = Assert.Throws<InvalidDataException>(() => candidate.InspectMods(draft, null, null, false));
        StringAssert.Contains("표시 언어", inspection.Message);
        using var current = new World("Unchanged mod language");
        var previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World published = null;
        try
        {
            World.DefaultGameObjectInjectionWorld = current;
            var apply = Assert.Throws<InvalidDataException>(() => published = candidate.ActivateTitle(current, out _, draft));
            StringAssert.Contains("표시 언어", apply.Message);
            Assert.AreSame(current, World.DefaultGameObjectInjectionWorld);
            Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(packs.Mods), "disabled-mods.json")));
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            published?.Dispose();
        }
    }

    [UnityTest]
    public IEnumerator RestoredWorldSelectsAnotherLanguageWithoutChangingIdentityOrTheRunningWorld()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("saltworks", Translate);
        var draft = ModSelection.Discover(packs.Mods);
        var source = draft.Sources.Single();
        var original = source.Read(new PackImageReader());
        draft.SetLanguage(ModLanguageEnum.English);
        var localized = source.Read(null, readImages: false);
        Assert.AreEqual("Tidal Works", localized.Title);
        Assert.AreEqual(original.Description, localized.Description);
        Assert.AreEqual(original.Title, ModSource.Local(packs.Mods).Single().Read(null, false).Title);
        using var world = CreateWorld("English mod text");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.InitializeSelected(ContentCatalogLoader.ReadResource, () => draft.Enabled);
        Assert.IsNotNull(content.Packs, content.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        Assert.AreEqual(original.Digest, content.Packs.Packs.Single().Digest);
        var manager = world.EntityManager;
        Assert.AreEqual("Salt", content.Items.Single().DisplayName);
        int liquid = content.Packs.Resolve("saltworks:fluid/brine", ContentKindEnum.Fluid);
        Assert.IsTrue(FluidConfigLoader.TryGetDefinition(manager, liquid, out var brine));
        Assert.AreEqual("Brine", brine.DisplayName.ToString());
        int id = content.Packs.Resolve("saltworks:building/intake", ContentKindEnum.Building);
        using var buildings = manager.CreateEntityQuery(typeof(BuildingConfigElement));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buildings.GetSingletonBuffer<BuildingConfigElement>(true),
            id, out var intake));
        Assert.AreEqual("Brine intake", intake.DisplayName.ToString());
        int recipe = content.Packs.Resolve("saltworks:recipe/evaporate", ContentKindEnum.Recipe);
        Assert.AreEqual("Crystallize", content.Recipes.Names[recipe]);
        int research = content.Packs.Resolve("saltworks:research/salt", ContentKindEnum.Research);
        var study = content.Research.Definitions.Single(row => row.StableId == research);
        Assert.AreEqual("Salt processing", study.DisplayName.ToString());
        Assert.AreEqual("Process brine.", study.Description.ToString());

        var slot = new GameSaveSlot(Path.GetDirectoryName(packs.Mods));
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        draft.SetLanguage(ModLanguageEnum.Korean);
        draft.Save();
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        Assert.AreEqual("Salt", content.Items.Single().DisplayName);
        yield return VerifyRestoredWorld(world, saved.Snapshot, packs.Mods, restored =>
        {
            var current = restored.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
            Assert.IsNull(ContentPackSet.Incompatibility(saved.Packs, current.Packs));
            Assert.AreEqual("결정염", current.Items.Single().DisplayName);
            Assert.AreEqual("염수 결정화", current.Recipes.Names[recipe]);
            Assert.AreEqual(liquid, current.Packs.Resolve("saltworks:fluid/brine", ContentKindEnum.Fluid));
            Assert.AreEqual("Salt", content.Items.Single().DisplayName);
        });
    }

    private static JObject Name(string value) => new() { ["displayName"] = value };

    private static void Translate(JObject manifest)
    {
        manifest["recipes"][1]["displayName"] = "염수 결정화";
        manifest["translations"] = new JObject
        {
            ["ko"] = new JObject { ["saltworks:item/salt"] = Name("결정염") },
            ["en"] = new JObject
            {
                ["@pack"] = Name("Tidal Works"),
                ["saltworks:item/salt"] = Name("Salt"),
                ["saltworks:fluid/brine"] = Name("Brine"),
                ["saltworks:building/intake"] = Name("Brine intake"),
                ["saltworks:recipe/evaporate"] = Name("Crystallize"),
                ["saltworks:research/salt"] = new JObject
                {
                    ["displayName"] = "Salt processing", ["description"] = "Process brine."
                }
            }
        };
    }
}

public sealed class ModPanelTestWindow : UnityEditor.EditorWindow
{
}
