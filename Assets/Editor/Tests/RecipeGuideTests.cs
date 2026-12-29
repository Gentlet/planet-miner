using System.Collections;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class RecipeGuideTests
{
    private const string Evaporate = "saltworks:recipe/evaporate";
    private const string Brine = "saltworks:fluid/brine";

    [UnityTest]
    public IEnumerator LockedProcessCanBeFoundFromAnyInputOutputOrUnlock()
    {
        using var folder = new PreviewPackFolder();
        folder.Install("saltworks", pack =>
        {
            var recipe = pack["recipes"][1];
            recipe["displayName"] = "세척과 증발";
            recipe["catalysts"] = JArray.Parse("[{item:'base:item/iron',amount:1}]");
            recipe["byproducts"] = JArray.Parse("[{item:'base:item/stone',amount:1}]");
            recipe["when"] = JArray.Parse("[{type:'storedAtLeast',fluid:'saltworks:fluid/brine',amount:2}]");
        });
        using var world = CreateWorld("Recipe guide");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, folder.Mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var guide = RecipeGuide.Read(manager);
        int id = catalog.Packs.Resolve(Evaporate, ContentKindEnum.Recipe);
        var entry = guide.Find(id);
        Assert.IsFalse(entry.Unlocked);
        Assert.AreEqual("세척과 증발", RecipeGuide.Name(manager, id));
        Assert.AreEqual(catalog.Packs.Resolve("saltworks:research/salt", ContentKindEnum.Research), entry.ResearchId);
        Assert.IsTrue(entry.Matches(RecipeGuide.Words("  증발  SALTWORKS:FLUID/CHLORINE\t촉매  부산물 ")));
        Assert.IsFalse(entry.Matches(RecipeGuide.Words("증발 염소 판금")));
        StringAssert.Contains("산출 공간", entry.Conditions);
        StringAssert.Contains("입력 염수 2 이상", entry.Conditions);
        CollectionAssert.AreEquivalent(new[] { "base:item/iron", Brine, "saltworks:item/salt", "base:item/stone",
            "saltworks:fluid/chlorine" }, entry.Links.Select(link => link.Key));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator FollowingAnExactMaterialDoesNotIncludeOtherKeysThatShareItsPrefix()
    {
        using var world = CreateWorld("Material links");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var guide = RecipeGuide.Read(world.EntityManager);
        var iron = guide.Entries.Single(e => e.Key == "base:recipe/iron");
        var drone = guide.Entries.Single(e => e.Key == "base:recipe/drone");
        string material = iron.Links.Single(link => link.Key == "base:item/iron").Label;
        Assert.IsTrue(drone.Links.Any(link => link.Key == "base:item/iron_stick"));
        var previous = World.DefaultGameObjectInjectionWorld;
        var window = ScriptableObject.CreateInstance<ModPanelTestWindow>();
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            window.Show();
            var root = window.rootVisualElement;
            var panel = new RecipeGuideView(root, _ => { });
            panel.Refresh();
            var search = root.Q<TextField>("guide-search");
            string droneCard = "guide-recipe-" + drone.Id;
            string ironCard = "guide-recipe-" + iron.Id;
            search.value = "base:item/iron";
            Assert.NotNull(root.Q(droneCard));
            root.Q(ironCard).Q<Foldout>().value = true;
            Submit(root.Q(ironCard).Query<Button>().ToList().Single(button => button.text == material));
            Assert.AreEqual("base:item/iron", search.value);
            Assert.IsNull(root.Q(droneCard));
            Assert.NotNull(root.Q(ironCard));
            var unlocked = root.Q<Toggle>("guide-unlocked");
            unlocked.value = true;
            unlocked.value = false;
            Assert.IsNull(root.Q(droneCard));
            search.value = "base:item/iron_";
            Assert.NotNull(root.Q(droneCard));
        }
        finally
        {
            window.Close();
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [UnityTest]
    public IEnumerator SearchFollowsAFluidOpensResearchAndResetsWhenWorldChanges()
    {
        using var folder = new PreviewPackFolder();
        folder.Install("saltworks");
        using var first = CreateWorld("Search with mods");
        var catalog = first.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, folder.Mods);
        yield return WaitForPrefabs(first);
        StartSimulation(first);
        using var second = CreateWorld("Search without mods");
        yield return WaitForPrefabs(second);
        StartSimulation(second);
        int recipe = catalog.Packs.Resolve(Evaporate, ContentKindEnum.Recipe);
        int research = 0;
        var previous = World.DefaultGameObjectInjectionWorld;
        var window = ScriptableObject.CreateInstance<ModPanelTestWindow>();
        try
        {
            World.DefaultGameObjectInjectionWorld = first;
            window.Show();
            var root = window.rootVisualElement;
            var panel = new RecipeGuideView(root, id => research = id);
            panel.Refresh();
            var search = root.Q<TextField>("guide-search");
            var showUnlocked = root.Q<Toggle>("guide-unlocked");
            search.value = Evaporate;
            string card = "guide-recipe-" + recipe;
            Assert.NotNull(root.Q(card));
            showUnlocked.value = true;
            Assert.IsNull(root.Q(card));
            showUnlocked.value = false;
            root.Q(card).Q<Foldout>().value = true;
            Submit(root.Q<Button>("guide-research-" + recipe));
            Assert.AreEqual(catalog.Packs.Resolve("saltworks:research/salt", ContentKindEnum.Research), research);
            Submit(root.Q(card).Query<Button>().ToList().First(button => button.text == "염수"));
            Assert.AreEqual(Brine, search.value);
            StringAssert.Contains("2개", root.Q<Label>("guide-summary").text);
            World.DefaultGameObjectInjectionWorld = second;
            panel.Refresh();
            Assert.AreEqual("", search.value);
            search.value = "saltworks:";
            Assert.IsNull(root.Q(card));
            Assert.AreEqual("일치하는 공정 없음", root.Q<Label>("guide-summary").text);
        }
        finally
        {
            window.Close();
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    private static void Submit(Button button)
    {
        using var submit = NavigationSubmitEvent.GetPooled();
        submit.target = button;
        button.SendEvent(submit);
    }
}
