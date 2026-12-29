using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public class ModSelectionTests
{
    private string _root;
    private string _mods;
    private string _sample;
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [SetUp]
    public void SetUp()
    {
        _root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "ModSelectionTests",
            Guid.NewGuid().ToString("N")));
        _mods = Directory.CreateDirectory(Path.Combine(_root, "Mods")).FullName;
        _sample = File.ReadAllText("Examples/Mods/ironworks/manifest.json");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, true);

    private string Install(string id, string contents)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_mods, id));
        var path = Path.Combine(folder.FullName, "manifest.json");
        File.WriteAllText(path, contents);
        return path;
    }

    private ModSelection Scan() => ModSelection.Discover(_mods);

    private static WorldContent Load(ModSelection selection) =>
        LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled);

    [Test]
    public void DuplicateLocalCopiesRequireOneSelectionAndKeepSaveCompatibility()
    {
        Install("original", _sample);
        var saved = Load(Scan()).Packs;
        Install("copy", _sample);
        var selection = Scan();
        StringAssert.Contains("중복 팩", Assert.Throws<InvalidDataException>(() => Load(selection)).Message);
        Assert.Throws<InvalidDataException>(() => selection.MatchSave(saved));
        Assert.AreEqual(2, selection.Enabled.Count());
        selection.SetEnabled(selection.Sources.Single(s => s.SourceId == "local:original"), false);
        selection.Save();
        var reloaded = Scan();
        Assert.AreEqual("local:copy", reloaded.Enabled.Single().SourceId);
        Assert.IsNull(ContentPackSet.Incompatibility(saved, Load(reloaded).Packs));
    }

    [Test]
    public void SelectionMatchesExactSaveAndMismatchPreservesDraft()
    {
        string path = Install("a", _sample);
        var saved = Load(Scan()).Packs;
        Install("b", _sample.Replace("ironworks", "more"));
        var selection = Scan();
        selection.MatchSave(saved);
        Assert.AreEqual("local:a", selection.Enabled.Single().SourceId);
        Assert.IsNull(ContentPackSet.Incompatibility(saved, Load(selection).Packs));
        selection.Save();
        Assert.AreEqual("local:a", Scan().Enabled.Single().SourceId);
        File.WriteAllText(path, _sample.Replace("1.0.0", "2.0.0"));
        Assert.Throws<InvalidDataException>(() => selection.MatchSave(saved));
        Assert.AreEqual("local:a", selection.Enabled.Single().SourceId);
        selection.MatchSave(null);
        Assert.IsEmpty(selection.Enabled);
        selection.Save();
        Assert.IsNull(Load(Scan()).Packs);
    }

    [Test]
    public void NewFilesOrChangedMatchedPackCannotSilentlyChangeTheSelection()
    {
        string path = Install("a", _sample);
        var selection = Scan();
        var saved = Load(selection).Packs;
        selection.MatchSave(saved);
        File.WriteAllText(path, _sample.Replace("1.0.0", "1.0.1"));
        Assert.Throws<InvalidDataException>(() => selection.ValidateCandidate(Load(selection).Packs));
        Assert.Throws<InvalidDataException>(() => selection.ValidateCandidate(saved));
        selection.SetEnabled(selection.Sources.Single(), false);
        selection.ValidateCandidate(null);
        Install("b", _sample.Replace("ironworks", "more"));
        StringAssert.Contains("변경", Assert.Throws<InvalidDataException>(() => selection.ValidateCandidate(null)).Message);
        Assert.IsFalse(File.Exists(Path.Combine(_root, "disabled-mods.json")));
    }

    [Test]
    public void DisabledInvalidPackIsRecoverableEvenWhenPreferencesAreBroken()
    {
        Install("invalid", "{");
        var selection = Scan();
        Assert.Throws<InvalidDataException>(() => Load(selection));
        selection.SetEnabled(selection.Sources.Single(), false);
        Assert.IsNull(Load(selection).Packs);
        selection.Save();
        var path = Path.Combine(_root, "disabled-mods.json");
        File.WriteAllText(path, "broken");
        var repair = ModSelection.Discover(_mods, allowRecovery: true);
        Assert.IsNotEmpty(repair.Warning);
        Assert.IsEmpty(repair.Enabled);
        Assert.AreEqual("broken", File.ReadAllText(path));
        repair.Save();
        Assert.IsEmpty(Scan().Enabled);
    }

    [Test]
    public void DeclaredDependenciesCheckVersionsAndCyclesBeforePublication()
    {
        var package = JObject.Parse(_sample);
        package["dependencies"] = new JArray(new JObject { ["id"] = "tools", ["version"] = "1.0.0" });
        Install("first", package.ToString());
        StringAssert.Contains("tools 1.0.0", Assert.Throws<InvalidDataException>(() => Load(Scan())).Message);
        Install("second", _sample.Replace("ironworks", "tools").Replace("1.0.0", "1.1.0"));
        StringAssert.Contains("tools 1.0.0", Assert.Throws<InvalidDataException>(() => Load(Scan())).Message);
        var dependency = JObject.Parse(_sample.Replace("ironworks", "tools"));
        string file = Install("second", dependency.ToString());
        Assert.AreEqual(2, Load(Scan()).Packs.Packs.Count);
        dependency["dependencies"] = new JArray(new JObject { ["id"] = "ironworks", ["version"] = "1.0.0" });
        File.WriteAllText(file, dependency.ToString());
        StringAssert.Contains("순환", Assert.Throws<InvalidDataException>(() => Load(Scan())).Message);
    }

    [Test]
    public void MenuCancelDoesNotWriteAndSelectionIsSubmittedForValidationOnly()
    {
        Install("a", _sample);
        var root = new VisualElement();
        ModSelection pending = null;
        bool cancelled = false;
        var menu = new ModManagerView(root, draft => pending = draft, () => cancelled = true, _mods);
        menu.Open(null, null, true);
        Assert.IsTrue(menu.IsOpen);
        var toggle = root.Q<Toggle>("mod-enabled");
        Assert.IsTrue(toggle.value);
        Click(root, "mod-none");
        Assert.IsFalse(toggle.value);
        Click(root, "mod-refresh");
        Assert.IsTrue(root.Q<Toggle>("mod-enabled").value);
        Click(root, "mod-none");
        Assert.IsTrue(menu.HandleBack());
        Assert.IsTrue(cancelled);
        Assert.AreEqual(1, Scan().Enabled.Count());
        menu.Close();
        cancelled = false;
        menu.Open(null, null, true);
        Click(root, "mod-match");
        Click(root, "mod-apply");
        Assert.IsNotNull(pending);
        Assert.IsEmpty(pending.Enabled);
        Assert.AreEqual(1, Scan().Enabled.Count());
        Assert.IsFalse(root.Q<VisualElement>("mod-screen").enabledSelf);
        Assert.IsTrue(menu.HandleBack());
        Assert.IsFalse(cancelled);
        menu.ReportFailure("invalid pack");
        Assert.IsTrue(root.Q<VisualElement>("mod-screen").enabledSelf);
        Assert.AreEqual("invalid pack", root.Q<Label>("mod-message").text);
        menu.Close();
        Assert.IsFalse(menu.IsOpen);
    }

    [UnityTest]
    public IEnumerator TitleRepairRejectsInvalidCandidateAndCommitsOnlyValidatedSelection()
    {
        Install("a", _sample);
        Install("broken", "{}");
        string preference = Path.Combine(_root, "disabled-mods.json");
        using var host = new SessionMenu(new GameSaveSlot(_root));
        var root = host.Root;
        var original = host.Original;
        var menu = host.Menu;
        Assert.IsFalse(root.Q<Button>("new-game").enabledSelf);
        host.Invoke("StartNewGame");
        Assert.AreEqual(-1, (int)host.Get("_startClickFrame"));
        host.Click("title-mods");
        Assert.IsTrue(menu.IsOpen);
        Assert.IsFalse(root.Q<Button>("new-game").enabledSelf);
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*manifest.json"));
        host.Click("mod-apply");
        host.Invoke("AdvancePreparedWorld");
        Assert.IsNull(host.Get("_preparedWorld"));
        Assert.AreSame(original, World.DefaultGameObjectInjectionWorld);
        Assert.IsFalse(File.Exists(preference));
        Assert.IsTrue(menu.IsOpen);
        StringAssert.Contains("manifest.json", root.Q<Label>("mod-message").text);
        Assert.IsNotNull(root.Q<ScrollView>("mod-diagnostic").Q<Label>("mod-message"));
        var toggle = root.Q<VisualElement>("mod-local:broken").Q<Toggle>("mod-enabled");
        toggle.value = false;
        Directory.CreateDirectory(preference);
        host.Click("mod-apply");
        yield return host.FinishTransition();
        Assert.AreSame(original, World.DefaultGameObjectInjectionWorld);
        Assert.IsTrue(original.IsCreated);
        Assert.IsTrue(menu.IsOpen);
        StringAssert.Contains("선택 파일", root.Q<Label>("mod-message").text);
        Directory.Delete(preference);
        host.Click("mod-apply");
        yield return host.FinishTransition();
        var current = World.DefaultGameObjectInjectionWorld;
        Assert.AreNotSame(original, current, root.Q<Label>("mod-message").text);
        Assert.IsFalse(original.IsCreated);
        Assert.IsFalse(menu.IsOpen);
        Assert.IsTrue(File.Exists(preference));
        Assert.AreEqual("ironworks", current.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Packs.Packs.Single().Id);
        Assert.AreEqual("local:a", Scan().Enabled.Single().SourceId);
        using var gate = current.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending));
        Assert.AreEqual(1, gate.CalculateEntityCount());
        Assert.IsTrue(root.Q<Button>("new-game").enabledSelf);
    }

    [UnityTest]
    public IEnumerator ChangedSlotRejectsOldMatchAndAllowsMatchingAgain()
    {
        Install("a", _sample);
        var slot = new GameSaveSlot(_root);
        yield return SaveBakedWorld(_root, _mods);
        var alternate = Path.Combine(_root, "base");
        yield return SaveBakedWorld(alternate, null);
        byte[] replacement = File.ReadAllBytes(SlotPath(alternate));

        var selection = Scan();
        selection.SetEnabled(selection.Sources.Single(), false);
        selection.Save();
        var preference = Path.Combine(_root, "disabled-mods.json");
        var before = File.ReadAllBytes(preference);
        using var host = new SessionMenu(slot);
        host.CheckSlot();
        host.Click("title-mods");
        host.Click("mod-match");
        Assert.IsTrue(host.Root.Q<Toggle>("mod-enabled").value);
        host.Click("mod-apply");
        File.WriteAllBytes(SlotPath(_root), replacement);
        yield return host.FinishTransition();

        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        Assert.IsTrue(host.Menu.IsOpen);
        StringAssert.Contains("저장 파일", host.Root.Q<Label>("mod-message").text);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(preference));
        CollectionAssert.AreEqual(replacement, File.ReadAllBytes(SlotPath(_root)));
        host.Click("mod-match");
        Assert.IsFalse(host.Root.Q<Toggle>("mod-enabled").value);
        host.Click("mod-apply");
        yield return host.FinishTransition();
        Assert.IsFalse(host.Menu.IsOpen);
        Assert.IsFalse(host.Original.IsCreated);
        Assert.IsEmpty(Scan().Enabled);
        Assert.IsTrue(host.CanContinue);
        CollectionAssert.AreEqual(replacement, File.ReadAllBytes(SlotPath(_root)));
    }

    [UnityTest]
    public IEnumerator MissingSlotWhileMatchingKeepsTitleAndDoesNotPublishPreferences()
    {
        Install("a", _sample);
        yield return SaveBakedWorld(_root, _mods);
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.CheckSlot();
        host.Click("title-mods");
        host.Click("mod-match");
        host.Click("mod-apply");
        File.Delete(SlotPath(_root));
        yield return host.FinishTransition();
        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        Assert.IsFalse(File.Exists(Path.Combine(_root, "disabled-mods.json")));
        Assert.IsTrue(host.Menu.IsOpen);
        Assert.IsFalse(host.Root.Q<Button>("mod-match").enabledSelf);
        Assert.IsFalse(host.CanContinue);
        StringAssert.Contains("저장 파일", host.Root.Q<Label>("mod-message").text);
    }

    [UnityTest]
    public IEnumerator TimedOutMatchRechecksTheSlotBeforeContinueCanBeEnabled()
    {
        yield return SaveBakedWorld(_root, null);
        var alternate = Path.Combine(_root, "replacement");
        Install("a", _sample);
        yield return SaveBakedWorld(alternate, _mods);
        var selection = Scan();
        selection.SetEnabled(selection.Sources.Single(), false);
        selection.Save();
        var before = File.ReadAllBytes(Path.Combine(_root, "disabled-mods.json"));
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.Original.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource);
        host.CheckSlot();
        Assert.IsTrue(host.CanContinue);
        host.Click("title-mods");
        host.Click("mod-match");
        host.Click("mod-apply");
        var candidate = (GameLoadWorldPreparation)host.Get("_preparedWorld");
        double deadline = Time.realtimeSinceStartupAsDouble + 45;
        while (!candidate.IsReady)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            candidate.AdvanceInitialization();
            Assert.IsFalse(candidate.HasFailed);
            yield return null;
        }

        File.Copy(SlotPath(alternate), SlotPath(_root), true);
        var delayed = new System.Threading.Tasks.TaskCompletionSource<GameWorldReadResult>();
        host.Set("_matchCheck", delayed.Task);
        host.Set("_preparationDeadline", 0d);
        host.Invoke("AdvancePreparedWorld");
        Assert.IsNull(host.Get("_preparedWorld"));
        Assert.IsNotNull(host.Get("_slotCheck"));
        host.Click("mod-cancel");
        Assert.IsFalse(host.CanContinue);
        delayed.SetResult(default);
        host.FinishSlotCheck();
        Assert.IsFalse(host.CanContinue);
        StringAssert.Contains("ironworks", host.Root.Q<Label>("slot-details").text);
        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(_root, "disabled-mods.json")));
    }

    [UnityTest]
    public IEnumerator MissingOrChangedPackBlocksRefreshAndFailedContinueUntilRestored()
    {
        string path = Install("a", _sample);
        yield return SaveBakedWorld(_root, _mods);
        var original = File.ReadAllBytes(SlotPath(_root));
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.Original.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>()
            .Initialize(ContentCatalogLoader.ReadResource, _mods);
        host.CheckSlot();
        Assert.IsTrue(host.CanContinue);

        File.WriteAllText(path, _sample.Replace("1.0.0", "1.0.1"));
        host.RefreshSlot();
        Assert.IsFalse(host.CanContinue);
        StringAssert.Contains("버전", host.Root.Q<Label>("slot-details").text);
        File.WriteAllText(path, _sample);
        host.RefreshSlot();
        Assert.IsTrue(host.CanContinue);

        File.Delete(path);
        Directory.Delete(Path.GetDirectoryName(path));
        host.Click("continue-game");
        yield return host.FinishTransition();
        Assert.IsFalse(host.CanContinue);
        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        StringAssert.Contains("ironworks", host.Root.Q<Label>("slot-details").text);
        host.RefreshSlot();
        Assert.IsFalse(host.CanContinue);
        Install("a", _sample);
        host.RefreshSlot();
        Assert.IsTrue(host.CanContinue);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root)));
    }

    [UnityTest]
    public IEnumerator BrokenPackDuringPlayCanBeDisabledAfterFailedReturnOrCancelled()
    {
        var game = BakedV2WorldTestUtility.CreateWorld("Playing before mod install");
        try
        {
            game.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource, _mods);
            yield return BakedV2WorldTestUtility.WaitForPrefabs(game);
            BakedV2WorldTestUtility.StartSimulation(game);
            var slot = new GameSaveSlot(_root);
            Assert.AreEqual(GameSaveStatusEnum.Success,
                slot.WriteAsync(GameWorldCapture.Capture(game.EntityManager)).GetAwaiter().GetResult());
            byte[] original = File.ReadAllBytes(SlotPath(_root));
            var group = game.GetExistingSystemManaged<GameSimulationGroup>();
            using var host = new SessionMenu(slot, game);
            Install("broken", "{}");
            host.Click("pause-game");
            Assert.IsFalse(group.Enabled);
            host.Click("return-to-title");
            host.FinishSlotCheck();
            Assert.IsTrue(host.Root.Q<Button>("return-mods").ClassListContains("pm-hidden"));
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*manifest.json"));
            host.Click("confirm-return");
            yield return host.FinishTransition();
            Assert.IsFalse(host.Root.Q<Button>("return-mods").ClassListContains("pm-hidden"));
            host.Click("return-mods");
            Assert.IsTrue(host.Menu.IsOpen);
            Assert.IsTrue(host.Root.Q("return-screen").ClassListContains("pm-hidden"));
            host.Click("mod-cancel");
            Assert.IsFalse(host.Menu.IsOpen);
            Assert.AreSame(game, World.DefaultGameObjectInjectionWorld);
            Assert.IsFalse(group.Enabled);
            Assert.IsFalse(File.Exists(Path.Combine(_root, "disabled-mods.json")));
            host.Click("cancel-return");
            host.Click("resume-game");
            yield return null;
            host.Invoke("Update");
            Assert.IsTrue(group.Enabled);

            host.Click("pause-game");
            host.Click("return-to-title");
            host.FinishSlotCheck();
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*manifest.json"));
            host.Click("confirm-return");
            yield return host.FinishTransition();
            host.Click("return-mods");
            host.Click("mod-none");
            host.Click("mod-apply");
            yield return host.FinishTransition();
            Assert.IsFalse(host.Menu.IsOpen);
            Assert.IsFalse(game.IsCreated);
            Assert.IsEmpty(Scan().Enabled);
            Assert.IsTrue(host.CanContinue);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root)));
        }
        finally
        {
            if (game.IsCreated) game.Dispose();
        }
    }

    private static string SlotPath(string root) => Path.Combine(root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);

    private static IEnumerator SaveBakedWorld(string root, string mods)
    {
        using var world = BakedV2WorldTestUtility.CreateWorld("Slot for title menu");
        world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource, mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        BakedV2WorldTestUtility.StartSimulation(world);
        var slot = new GameSaveSlot(root);
        Assert.AreEqual(GameSaveStatusEnum.Success,
            slot.WriteAsync(GameWorldCapture.Capture(world.EntityManager)).GetAwaiter().GetResult());
    }

    private sealed class SessionMenu : IDisposable
    {
        private readonly World _previous = World.DefaultGameObjectInjectionWorld;
        private readonly PlayerLoopSystem _loop = PlayerLoop.GetCurrentPlayerLoop();
        private readonly GameObject _owner = new("Session menu test");
        private readonly GameObject _sceneObject = new("Test scene reference");
        private readonly PanelSettings _panel;
        private readonly GameSessionStartView _view;
        private readonly bool _ownsOriginal;
        internal readonly World Original;
        internal readonly VisualElement Root;
        internal ModManagerView Menu => (ModManagerView)Get("_mods");
        internal bool CanContinue => Root.Q<Button>("continue-game").enabledSelf;

        internal SessionMenu(GameSaveSlot slot, World game = null)
        {
            _ownsOriginal = game == null;
            Original = game ?? new World("Original title");
            _sceneObject.SetActive(false);
            var scene = _sceneObject.AddComponent<Unity.Scenes.SubScene>();
            var guid = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
            typeof(Unity.Scenes.SubScene).GetField("_SceneGUID", Hidden | BindingFlags.Public).SetValue(scene, guid);
            _panel = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset"));
            _view = _owner.AddComponent<GameSessionStartView>();
            try
            {
                World.DefaultGameObjectInjectionWorld = Original;
                Invoke("BindWorld");
                Set("_slot", slot);
                Set("_panelSettings", _panel);
                Set("_prefabSubScene", scene);
                Set("_input", _owner.GetComponent<WorldInputController>());
                Set("_camera", _owner.GetComponent<Camera>());
                Invoke("CreateMenu");
                Root = _owner.GetComponentInChildren<UIDocument>().rootVisualElement;
                Invoke("RefreshScreens");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Set(string name, object value) => typeof(GameSessionStartView).GetField(name, Hidden).SetValue(_view, value);
        internal object Get(string name) => typeof(GameSessionStartView).GetField(name, Hidden).GetValue(_view);
        internal void Invoke(string name) => typeof(GameSessionStartView).GetMethod(name, Hidden).Invoke(_view, null);
        internal void Click(string name) => ModSelectionTests.Click(Root, name);

        internal void CheckSlot()
        {
            Invoke("CheckSlot");
            FinishSlotCheck();
        }

        internal void RefreshSlot()
        {
            Click("refresh-slot");
            FinishSlotCheck();
        }

        internal void FinishSlotCheck()
        {
            ((System.Threading.Tasks.Task)Get("_slotCheck")).GetAwaiter().GetResult();
            Invoke("Update");
        }

        internal IEnumerator FinishTransition()
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 45;
            while (Get("_preparedWorld") != null || Get("_readTask") != null || Get("_slotCheck") != null)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
                Invoke("Update");
                yield return null;
            }
        }

        public void Dispose()
        {
            var current = World.DefaultGameObjectInjectionWorld;
            PlayerLoop.SetPlayerLoop(_loop);
            World.DefaultGameObjectInjectionWorld = _previous;
            Invoke("OnDisable");
            Invoke("OnDestroy");
            UnityEngine.Object.DestroyImmediate(_owner);
            UnityEngine.Object.DestroyImmediate(_sceneObject);
            UnityEngine.Object.DestroyImmediate(_panel);
            if (current != null && current != _previous && current != Original && current.IsCreated) current.Dispose();
            if (_ownsOriginal && Original.IsCreated) Original.Dispose();
        }
    }

    private static void Click(VisualElement root, string name)
    {
        Button button = root.Q<Button>(name);
        Assert.IsTrue(button.enabledSelf, name);
        typeof(Clickable).GetMethod("SimulateSingleClick", Hidden | BindingFlags.Public)
            .Invoke(button.clickable, new object[] { null, 0 });
    }
}
