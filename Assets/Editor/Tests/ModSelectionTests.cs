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
    public void LaterLanguageChangePreventsStaleDraftFromDisablingMods()
    {
        Install("a", _sample);
        var path = Path.Combine(_root, "disabled-mods.json");
        var draft = Scan();
        draft.Save();
        draft.SetEnabled(draft.Sources.Single(), false);
        var other = Scan();
        other.SetLanguage(ModLanguageEnum.English);
        other.Save();
        byte[] expected = File.ReadAllBytes(path);
        StringAssert.Contains("새로고침", Assert.Throws<InvalidDataException>(() => draft.Save()).Message);
        CollectionAssert.AreEqual(expected, File.ReadAllBytes(path));
        Assert.AreEqual(1, Scan().Enabled.Count());
        Assert.IsEmpty(Directory.GetFiles(_root, "*.tmp"));
    }

    [TestCase(null)]
    [TestCase("broken")]
    [TestCase("[]")]
    public void NewChangedOrRemovedPreferencesSupersedeOpenRepair(string original)
    {
        Install("a", _sample);
        var path = Path.Combine(_root, "disabled-mods.json");
        if (original != null) File.WriteAllText(path, original);
        var draft = ModSelection.Discover(_mods, allowRecovery: true);
        if (original == "[]") File.Delete(path);
        else File.WriteAllText(path, "[\"local:a\"]");
        StringAssert.Contains("새로고침", Assert.Throws<InvalidDataException>(() => draft.Save()).Message);
        if (original == "[]") Assert.IsFalse(File.Exists(path));
        else Assert.AreEqual("[\"local:a\"]", File.ReadAllText(path));
        Assert.IsEmpty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Test]
    public void MalformedTextCannotQuietlyEnableDisabledContent()
    {
        Install("a", _sample);
        string path = Path.Combine(_root, "disabled-mods.json");
        var invalid = System.Text.Encoding.UTF8.GetBytes("[\"local:a\"]");
        invalid[Array.IndexOf(invalid, (byte)':') + 1] = 0xff;
        foreach (var prefix in new[] { Array.Empty<byte>(), new byte[] { 0xef, 0xbb, 0xbf } })
        {
            var original = prefix.Concat(invalid).ToArray();
            File.WriteAllBytes(path, original);
            StringAssert.Contains("인코딩", Assert.Throws<InvalidDataException>(() => Scan()).Message);
            var repair = ModSelection.Discover(_mods, allowRecovery: true);
            Assert.IsNotEmpty(repair.Warning);
            Assert.IsEmpty(repair.Enabled);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            repair.Save();
            Assert.IsEmpty(Scan().Enabled);
        }
    }

    [Test]
    public void ExistingUnicodePreferencesWithBomRemainReadable()
    {
        Install("a", _sample);
        string path = Path.Combine(_root, "disabled-mods.json");
        foreach (var encoding in new[] { System.Text.Encoding.Unicode, System.Text.Encoding.BigEndianUnicode,
            System.Text.Encoding.UTF32, new System.Text.UTF32Encoding(true, true) })
        {
            File.WriteAllText(path, "[\"local:a\"]", encoding);
            Assert.IsEmpty(Scan().Enabled, encoding.WebName);
        }
    }

    [Test]
    public void OversizedPreferencesRequireRefreshBeforeRepair()
    {
        var path = Path.Combine(_root, "disabled-mods.json");
        File.WriteAllBytes(path, new byte[1024 * 1024 + 1]);
        var draft = ModSelection.Discover(_mods, allowRecovery: true);
        Assert.IsNotEmpty(draft.Warning);
        File.WriteAllText(path, "[]");
        StringAssert.Contains("새로고침", Assert.Throws<InvalidDataException>(() => draft.Save()).Message);
        Assert.AreEqual("[]", File.ReadAllText(path));
        Scan().Save();
    }

    [Test]
    public void CompetingPublisherBlocksApplyUntilLockIsReleased()
    {
        Install("a", _sample);
        var path = Path.Combine(_root, "disabled-mods.json");
        File.WriteAllText(path, "[]", System.Text.Encoding.UTF8);
        var draft = Scan();
        draft.SetEnabled(draft.Sources.Single(), false);
        using (File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => draft.Save());
            Assert.AreEqual("[]", File.ReadAllText(path));
            Assert.IsEmpty(Directory.GetFiles(_root, "*.tmp"));
        }
        draft.Save();
        Assert.IsEmpty(Scan().Enabled);
        draft.SetEnabled(draft.Sources.Single(), true);
        draft.Save();
        Assert.AreEqual(1, Scan().Enabled.Count());
    }

#if UNITY_EDITOR_WIN
    [Test]
    public void WindowsReaderDenyingReplacementRetainsOriginalUntilNextApply()
    {
        Install("a", _sample);
        var path = Path.Combine(_root, "disabled-mods.json");
        File.WriteAllText(path, "[]");
        var draft = Scan();
        draft.SetEnabled(draft.Sources.Single(), false);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Catch<IOException>(() => draft.Save());
            Assert.AreEqual("[]", File.ReadAllText(path));
            Assert.IsEmpty(Directory.GetFiles(_root, "*.tmp"));
        }
        draft.Save();
        Assert.IsEmpty(Scan().Enabled);
    }
#endif

    [UnityTest]
    public IEnumerator ExternalPreferencesChangeRejectsActivationAndRetainsTitleWorld()
    {
        Install("a", _sample);
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.Click("title-mods");
        host.Click("mod-apply");
        var other = Scan();
        other.SetLanguage(ModLanguageEnum.English);
        other.Save();
        yield return host.FinishTransition();
        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        Assert.IsTrue(host.Original.IsCreated);
        Assert.IsTrue(host.Menu.IsOpen);
        StringAssert.Contains("새로고침", host.Root.Q<Label>("mod-message").text);
        Assert.AreEqual(ModLanguageEnum.English, Scan().Language);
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
    public IEnumerator PreviewComparesTheLatestSlotButDoesNotAuthorizeAnOldMatch()
    {
        Install("a", _sample);
        yield return SaveBakedWorld(_root, _mods);
        var alternate = Path.Combine(_root, "base");
        yield return SaveBakedWorld(alternate, null);
        byte[] replacement = File.ReadAllBytes(SlotPath(alternate));

        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.CheckSlot();
        host.Click("title-mods");
        host.Click("mod-match");
        host.Click("mod-inspect");
        File.WriteAllBytes(SlotPath(_root), replacement);
        yield return host.FinishTransition();
        Assert.IsFalse(host.Root.Q("inspection-screen").ClassListContains("pm-hidden"),
            host.Root.Q<Label>("mod-message").text);
        host.Click("inspection-packs");
        StringAssert.Contains("저장과 다릅니다", host.Root.Q<ScrollView>("inspection-rows").Q<Label>().text);
        Assert.IsTrue(host.Menu.HandleBack());
        Assert.IsTrue(host.Root.Q<Toggle>("mod-enabled").value);
        host.Click("mod-apply");
        yield return host.FinishTransition();
        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        StringAssert.Contains("저장 파일", host.Root.Q<Label>("mod-message").text);
        Assert.IsFalse(File.Exists(Path.Combine(_root, "disabled-mods.json")));
        CollectionAssert.AreEqual(replacement, File.ReadAllBytes(SlotPath(_root)));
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

    [Test]
    public void SlotNumbersAreBoundedAndNewSessionsDoNotInheritOverwriteConsent()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameSaveSlot(_root, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameSaveSlot(_root, 4));
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "Saves")));
        Directory.CreateDirectory(Path.Combine(_root, "Saves"));
        byte[] bytes = { 7, 1, 9 };
        File.WriteAllBytes(SlotPath(_root), bytes);
        File.WriteAllBytes(SlotPath(_root, 2), bytes);
        var first = new GameSaveSlot(_root);
        var second = new GameSaveSlot(_root, 2);
        Assert.AreEqual(1, first.Number);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, first.WriteAsync(null).GetAwaiter().GetResult());
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, second.WriteConfirmedAsync(null).GetAwaiter().GetResult());
        var anotherSession = second.CreateSession();
        Assert.AreEqual(2, anotherSession.Number);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, anotherSession.WriteConfirmedAsync(null).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(SlotPath(_root)));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(SlotPath(_root, 2)));
        Assert.IsFalse(File.Exists(SlotPath(_root, 3)));
    }

    [UnityTest]
    public IEnumerator SelectingPackSlotMatchesOnlyThatSaveAndKeepsBaseGameIntact()
    {
        yield return SaveBakedWorld(_root, null);
        Install("a", _sample);
        yield return SaveBakedWorld(_root, _mods, 2);
        byte[] original = File.ReadAllBytes(SlotPath(_root));
        byte[] modded = File.ReadAllBytes(SlotPath(_root, 2));
        var selection = Scan();
        selection.SetEnabled(selection.Sources.Single(), false);
        selection.Save();
        string preferences = Path.Combine(_root, "disabled-mods.json");
        byte[] initialSettings = File.ReadAllBytes(preferences);
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.Original.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource);
        host.Original.EntityManager.CreateEntity(typeof(PrefabDatabaseReady));
        host.CheckSlot();
        Assert.IsTrue(host.CanContinue);
        yield return host.OpenSlots();
        StringAssert.Contains("기본 게임", host.Root.Q<Label>("slot-01-summary").text);
        StringAssert.Contains("ironworks 1.0.0", host.Root.Q<Label>("slot-02-summary").text);
        StringAssert.Contains("ironworks 1.0.0 / ", host.Root.Q<Label>("slot-02-packs").text);
        StringAssert.Contains("없습니다", host.Root.Q<Label>("slot-03-summary").text);
        host.Click("cancel-slot-selection");
        Assert.IsTrue(host.CanContinue);
        Assert.AreEqual(1, host.Slot.Number);
        yield return host.OpenSlots();
        host.Click("select-slot-02");
        Assert.IsFalse(host.CanContinue);
        Assert.IsFalse(host.Root.Q<Button>("new-game").enabledSelf);
        Assert.IsFalse(host.Root.Q<Button>("title-mods").enabledSelf);
        host.FinishSlotCheck();
        Assert.IsFalse(host.CanContinue);
        Assert.IsFalse(host.Root.Q<Button>("new-game").enabledSelf);
        Assert.AreEqual("슬롯 02", host.Root.Q<Label>("slot-heading").text);
        host.Click("title-mods");
        host.Click("mod-match");
        host.AssertSlotChoiceBlocked(2);
        Assert.IsTrue(host.Root.Q<Toggle>("mod-enabled").value);
        host.Click("mod-cancel");
        Assert.AreEqual(2, host.Slot.Number);
        CollectionAssert.AreEqual(initialSettings, File.ReadAllBytes(preferences));
        host.Click("title-mods");
        host.Click("mod-match");
        host.Click("mod-apply");
        host.AssertSlotChoiceBlocked(2);
        yield return host.FinishTransition();
        Assert.AreEqual(2, host.Slot.Number);
        Assert.IsTrue(host.CanContinue, host.Root.Q<Label>("slot-details").text);
        Assert.AreEqual("local:a", Scan().Enabled.Single().SourceId);
        CollectionAssert.AreEqual(modded, File.ReadAllBytes(SlotPath(_root, 2)));
        host.Click("continue-game");
        host.AssertSlotChoiceBlocked(2);
        yield return host.FinishTransition();
        host.Invoke("Update");
        var game = World.DefaultGameObjectInjectionWorld;
        Assert.IsTrue((bool)host.Get("_sessionReady"));
        Assert.AreEqual("ironworks", game.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Packs.Packs.Single().Id);
        BakedV2WorldTestUtility.AssertWorldIsValid(game);
        host.AssertSlotChoiceBlocked(2);
        host.Click("save-game");
        host.FinishSaveTick(GameSaveStatusEnum.Success);
        host.FinishSlotCheck();
        Assert.AreEqual("ironworks", host.Slot.LastPublishedSave.Packs.Packs.Single().Id);
        host.Click("pause-game");
        host.Click("return-to-title");
        host.FinishSlotCheck();
        host.Click("confirm-return");
        yield return host.FinishTransition();
        Assert.AreEqual(2, host.Slot.Number);
        Assert.IsTrue(host.CanContinue);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root)));
        Assert.IsFalse(File.Exists(SlotPath(_root, 3)));
    }

    [UnityTest]
    public IEnumerator DeletingOneOfThreeIncompatibleSlotsAllowsANewGameWithoutChangingMods()
    {
        yield return SaveBakedWorld(_root, null);
        var original = File.ReadAllBytes(SlotPath(_root));
        File.Copy(SlotPath(_root), SlotPath(_root, 2));
        File.Copy(SlotPath(_root), SlotPath(_root, 3));
        Install("a", _sample);
        using var host = new SessionMenu(new GameSaveSlot(_root, 2));
        host.Click("title-mods");
        host.Click("mod-apply");
        yield return host.FinishTransition();
        string preferences = Path.Combine(_root, "disabled-mods.json");
        byte[] settings = File.ReadAllBytes(preferences);
        Assert.IsFalse(host.Root.Q<Button>("new-game").enabledSelf);
        Assert.IsFalse(host.CanContinue);
        yield return host.OpenSlots();
        yield return host.PreviewDeletion(2);
        string details = host.Root.Q<Label>("delete-slot-details").text;
        StringAssert.Contains("슬롯 02", details);
        StringAssert.Contains("마지막 저장", details);
        StringAssert.Contains("기본 게임", details);
        host.Back();
        Assert.IsFalse(host.Root.Q("slot-screen").ClassListContains("pm-hidden"));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root, 2)));
        yield return host.PreviewDeletion(2);
        yield return host.ConfirmDeletion();
        Assert.IsFalse(File.Exists(SlotPath(_root, 2)));
        Assert.IsFalse(host.Root.Q<Button>("delete-slot-02").enabledSelf);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root)));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root, 3)));
        CollectionAssert.AreEqual(settings, File.ReadAllBytes(preferences));
        host.Click("cancel-slot-selection");
        Assert.IsFalse(host.Root.Q<Button>("new-game").enabledSelf);
        host.FinishSlotCheck();
        Assert.AreEqual(2, host.Slot.Number);
        Assert.IsFalse(host.CanContinue);
        StringAssert.Contains("없습니다", host.Root.Q<Label>("slot-details").text);
        host.Click("title-mods");
        Assert.IsFalse(host.Root.Q<Button>("mod-match").enabledSelf);
        Assert.IsTrue(host.Menu.HandleBack());
        host.Invoke("Update");
        yield return host.StartGame(2);
    }

    [UnityTest]
    public IEnumerator ChangedOrLockedFileRequiresNewDeletionConfirmationAndKeepsTheSelectedSlot()
    {
        yield return SaveBakedWorld(_root, null);
        var original = File.ReadAllBytes(SlotPath(_root));
        string path = SlotPath(_root, 3);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.CheckSlot();
        yield return host.OpenSlots();
        Assert.IsFalse(host.Root.Q<Button>("delete-slot-02").enabledSelf);
        yield return host.PreviewDeletion(3);
        StringAssert.Contains("읽을 수 없습니다", host.Root.Q<Label>("delete-slot-details").text);
        host.Click("cancel-slot-delete");
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        yield return host.PreviewDeletion(3);
        File.WriteAllBytes(path, original);
        yield return host.ConfirmDeletion();
        StringAssert.Contains("바뀌어", host.Root.Q<Label>("slot-list-status").text);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        yield return host.PreviewDeletion(3);
        StringAssert.Contains("마지막 저장", host.Root.Q<Label>("delete-slot-details").text);
        using (File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            yield return host.ConfirmDeletion();
            StringAssert.Contains("접근", host.Root.Q<Label>("slot-list-status").text);
        }
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        yield return host.PreviewDeletion(3);
        yield return host.ConfirmDeletion();
        Assert.IsFalse(File.Exists(path));
        host.Click("cancel-slot-selection");
        Assert.AreEqual(1, host.Slot.Number);
        Assert.IsTrue(host.CanContinue);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root)));
    }

    [UnityTest]
    public IEnumerator NewGameSavesOnlyToSelectedSlotAndCancelledOverwriteKeepsTheCurrentWorld()
    {
        yield return SaveBakedWorld(_root, null);
        byte[] original = File.ReadAllBytes(SlotPath(_root));
        Install("a", _sample);
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.Click("title-mods");
        host.Click("mod-apply");
        yield return host.FinishTransition();
        Assert.IsFalse(host.Root.Q<Button>("new-game").enabledSelf);
        yield return host.OpenSlots();
        // 목록 조회 뒤 바뀐 파일은 타이틀에서 다시 판정한다.
        File.WriteAllBytes(SlotPath(_root, 3), new byte[] { 1, 2, 3 });
        host.Click("select-slot-03");
        host.FinishSlotCheck();
        Assert.AreEqual("손상됨", host.Root.Q<Label>("slot-badge").text);
        File.Delete(SlotPath(_root, 3));
        host.RefreshSlot();
        yield return host.StartGame(3);
        Assert.IsFalse(File.Exists(SlotPath(_root, 3)));
        StringAssert.Contains("슬롯 03", host.Root.Q<Button>("save-game").text);
        host.Click("pause-game");
        host.Click("return-to-title");
        host.FinishSlotCheck();
        StringAssert.Contains("슬롯 03", host.Root.Q<Label>("return-slot-details").text);
        host.Click("save-and-exit");
        host.AssertSlotChoiceBlocked(3);
        host.FinishSaveTick(GameSaveStatusEnum.Success);
        yield return host.FinishTransition();
        Assert.AreEqual(3, host.Slot.Number);
        Assert.IsTrue(host.CanContinue);
        var summary = host.Slot.ReadSummaryAsync().GetAwaiter().GetResult();
        Assert.IsNull(summary.Snapshot);
        Assert.IsNull(summary.Identity);
        Assert.AreEqual("ironworks", summary.Packs.Packs.Single().Id);
        byte[] checkpoint = File.ReadAllBytes(SlotPath(_root, 3));
        yield return host.StartGame(3);
        var active = World.DefaultGameObjectInjectionWorld;
        host.Click("pause-game");
        host.Click("return-to-title");
        host.FinishSlotCheck();
        host.Click("save-and-exit");
        host.FinishSaveTick(GameSaveStatusEnum.ConfirmOverwrite);
        host.AssertSlotChoiceBlocked(3);
        StringAssert.Contains("슬롯 03", host.Root.Q<Label>("overwrite-slot-details").text);
        host.Click("cancel-overwrite");
        Assert.AreSame(active, World.DefaultGameObjectInjectionWorld);
        Assert.IsFalse(active.GetExistingSystemManaged<GameSimulationGroup>().Enabled);
        Assert.IsNull(host.Get("_preparedWorld"));
        CollectionAssert.AreEqual(checkpoint, File.ReadAllBytes(SlotPath(_root, 3)));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(SlotPath(_root)));
        Assert.IsFalse(File.Exists(SlotPath(_root, 2)));
    }

    [UnityTest]
    public IEnumerator ContinueCannotOpenAnOlderWorldIfTheSamePackSlotChangedDuringPreparation()
    {
        yield return SaveBakedWorld(_root, null);
        yield return SaveBakedWorld(_root, null, 2);
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.CheckSlot();
        Assert.IsTrue(host.CanContinue);
        var originalWorld = World.DefaultGameObjectInjectionWorld;
        var originalFile = File.ReadAllBytes(SlotPath(_root));
        var newerFile = File.ReadAllBytes(SlotPath(_root, 2));
        CollectionAssert.AreNotEqual(originalFile, newerFile);
        host.Click("continue-game");
        ((System.Threading.Tasks.Task)host.Get("_readTask")).GetAwaiter().GetResult();
        host.Invoke("CompleteRead");
        Assert.NotNull(host.Get("_preparedWorld"));
        File.WriteAllBytes(SlotPath(_root), newerFile);
        yield return host.FinishTransition();
        Assert.AreSame(originalWorld, World.DefaultGameObjectInjectionWorld);
        Assert.IsTrue(originalWorld.IsCreated);
        Assert.IsFalse((bool)host.Get("_sessionReady"));
        CollectionAssert.AreEqual(newerFile, File.ReadAllBytes(SlotPath(_root)));
        Assert.IsTrue(host.CanContinue);
        host.Click("continue-game");
        yield return host.FinishTransition();
        Assert.IsTrue((bool)host.Get("_sessionReady"));
        Assert.AreNotSame(originalWorld, World.DefaultGameObjectInjectionWorld);
    }

    [UnityTest]
    public IEnumerator ReopeningPickerWaitsForThePreviousReadAndDiscardsItsSummary()
    {
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.CheckSlot();
        var picker = (GameSaveSlotPicker)host.Get("_slotPicker");
        var read = typeof(GameSaveSlotPicker).GetField("_read", Hidden);
        host.Click("slot-list");
        ((System.Threading.Tasks.Task)read.GetValue(picker)).GetAwaiter().GetResult();
        var delayed = new System.Threading.Tasks.TaskCompletionSource<GameWorldReadResult>();
        read.SetValue(picker, delayed.Task);
        for (int i = 0; i < 3; i++)
        {
            host.Click("cancel-slot-selection");
            host.Click("slot-list");
            host.Invoke("Update");
            Assert.AreSame(delayed.Task, read.GetValue(picker));
            Assert.IsFalse(host.Root.Q<Button>("select-slot-01").enabledSelf);
        }
        delayed.SetResult(new GameWorldReadResult(GameSaveStatusEnum.Corrupt));
        host.Invoke("Update");
        Assert.IsFalse(host.Root.Q<Button>("select-slot-01").enabledSelf);
        double deadline = Time.realtimeSinceStartupAsDouble + 30;
        while (!host.Root.Q<Button>("select-slot-03").enabledSelf)
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            host.Invoke("Update");
            yield return null;
        }
        StringAssert.Contains("없습니다", host.Root.Q<Label>("slot-01-summary").text);
        host.Click("cancel-slot-selection");
        Assert.AreEqual(1, host.Slot.Number);
    }

    [UnityTest]
    public IEnumerator RejectedWorldProtectsTheSelectedFileUntilItChanges()
    {
        Install("a", _sample);
        yield return SaveBakedWorld(_root, _mods, 2);
        var source = new GameSaveSlot(_root, 2).ReadWorldAsync().GetAwaiter().GetResult();
        var snapshot = source.Snapshot;
        snapshot.Buildings.Single(row => row.Id == snapshot.World.MainFacilityId).Origin[0] = 1;
        Assert.AreEqual(GameSaveStatusEnum.Success, new GameSaveSlot(_root).WriteAsync(snapshot).GetAwaiter().GetResult());
        var bytes = File.ReadAllBytes(SlotPath(_root));
        using var host = new SessionMenu(new GameSaveSlot(_root));
        host.Original.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>()
            .Initialize(ContentCatalogLoader.ReadResource, _mods);
        host.CheckSlot();
        Assert.IsTrue(host.CanContinue);
        host.Click("continue-game");
        yield return host.FinishTransition();
        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        Assert.IsTrue(host.Original.IsCreated);
        Assert.IsFalse(host.CanContinue);
        Assert.IsFalse((bool)host.Get("_slotAllowsOverwrite"));
        Assert.AreEqual("복원 실패", host.Root.Q<Label>("slot-badge").text);
        StringAssert.Contains("주 시설", host.Root.Q<Label>("slot-details").text);
        StringAssert.DoesNotContain("모드 관리", host.Root.Q<Label>("slot-policy").text);
        host.RefreshSlot();
        Assert.IsFalse(host.CanContinue);
        yield return host.OpenSlots();
        host.Click("select-slot-01");
        host.FinishSlotCheck();
        Assert.IsFalse(host.CanContinue, "같은 슬롯 재선택");
        yield return host.OpenSlots();
        host.Click("select-slot-02");
        host.FinishSlotCheck();
        Assert.IsTrue(host.CanContinue, "같은 팩의 정상 슬롯");
        yield return host.OpenSlots();
        host.Click("select-slot-01");
        host.FinishSlotCheck();
        Assert.IsFalse(host.CanContinue, "거부한 파일로 돌아오기");
        using (File.Open(SlotPath(_root), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            host.RefreshSlot();
            Assert.IsFalse(host.CanContinue);
        }
        host.RefreshSlot();
        Assert.IsFalse(host.CanContinue, "일시적인 읽기 오류 뒤의 재검사");
        Assert.IsFalse((bool)host.Get("_slotAllowsOverwrite"));
        Assert.AreEqual("복원 실패", host.Root.Q<Label>("slot-badge").text);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(SlotPath(_root)));

        File.Copy(SlotPath(_root, 2), SlotPath(_root), true);
        host.RefreshSlot();
        Assert.IsTrue(host.CanContinue);
        File.WriteAllBytes(SlotPath(_root), bytes);
        host.RefreshSlot();
        Assert.IsFalse(host.CanContinue);

        yield return host.OpenSlots();
        yield return host.PreviewDeletion(1);
        StringAssert.Contains("ironworks 1.0.0", host.Root.Q<Label>("delete-slot-details").text);
        yield return host.ConfirmDeletion();
        Assert.IsFalse(File.Exists(SlotPath(_root)));
        File.WriteAllBytes(SlotPath(_root), bytes);
        host.Click("cancel-slot-selection");
        Assert.IsFalse(host.Root.Q<Button>("title-mods").enabledSelf);
        host.FinishSlotCheck();
        Assert.IsTrue(host.CanContinue, "삭제한 슬롯은 이전 거부 사유를 승계하지 않는다.");

        File.Copy(SlotPath(_root, 2), SlotPath(_root), true);
        host.RefreshSlot();
        Assert.IsTrue(host.CanContinue);
        Assert.AreEqual("이어하기 가능", host.Root.Q<Label>("slot-badge").text);
        host.Click("continue-game");
        yield return host.FinishTransition();
        Assert.IsTrue((bool)host.Get("_sessionReady"));
    }

    private static string SlotPath(string root, int number = 1) => Path.Combine(root, "Saves", $"slot-{number:00}.sav");

    private static IEnumerator SaveBakedWorld(string root, string mods, int number = 1)
    {
        using var world = BakedV2WorldTestUtility.CreateWorld("Slot for title menu");
        world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource, mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        BakedV2WorldTestUtility.StartSimulation(world);
        var slot = new GameSaveSlot(root, number);
        Assert.AreEqual(GameSaveStatusEnum.Success,
            slot.WriteAsync(GameWorldCapture.Capture(world.EntityManager)).GetAwaiter().GetResult());
    }

    [UnityTest]
    public IEnumerator InspectionUsesASeparateWorldAndOnlyAppliesSeedToTheNextNewGame()
    {
        Install("a", _sample);
        using var host = new SessionMenu(new GameSaveSlot(_root, 2));
        host.Click("title-mods");
        var root = host.Root;
        StringAssert.Contains("슬롯 02", root.Q<Label>("mod-current").text);
        var seed = root.Q<TextField>("mod-seed");
        seed.value = "4294967296";
        host.Click("mod-inspect");
        Assert.IsNull(host.Get("_preparedWorld"));
        Assert.AreEqual(ModManagerView.SeedError, root.Q<Label>("mod-message").text);
        seed.value = "42";
        host.Click("mod-inspect");
        Assert.IsTrue(host.Menu.IsInspecting);
        host.AssertSlotChoiceBlocked(2);
        yield return host.FinishTransition();
        Assert.AreSame(host.Original, World.DefaultGameObjectInjectionWorld);
        Assert.IsTrue(host.Original.IsCreated);
        Assert.IsFalse(File.Exists(Path.Combine(_root, "disabled-mods.json")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "Saves")));
        Assert.IsFalse(host.Menu.IsInspecting);
        Assert.IsFalse(root.Q("inspection-screen").ClassListContains("pm-hidden"), root.Q<Label>("mod-message").text);
        StringAssert.Contains("시드 42", root.Q<Label>("inspection-summary").text);
        host.Click("inspection-route");
        root.Q<TextField>("inspection-search").value = "rolled_rods";
        StringAssert.Contains("ironworks:recipe/rolled_rods", root.Q<ScrollView>("inspection-rows").Q<Label>().text);
        host.Click("inspection-select-seed");
        Assert.AreEqual("42", root.Q<TextField>("new-game-seed").value);
        Assert.IsTrue(host.Menu.HandleBack());
        Assert.IsTrue(host.Menu.IsOpen);
        Assert.IsTrue(root.Q("inspection-screen").ClassListContains("pm-hidden"));
        host.Click("mod-apply");
        yield return host.FinishTransition();
        host.Root.Q<TextField>("new-game-seed").value = "0";
        host.Click("new-game");
        Assert.AreEqual(-1, (int)host.Get("_startClickFrame"));
        host.Root.Q<TextField>("new-game-seed").value = "42";
        yield return host.StartGame(2);
        Assert.AreEqual(42u, WorldResourcePreview.CurrentSeed(World.DefaultGameObjectInjectionWorld.EntityManager));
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
        internal GameSaveSlot Slot => (GameSaveSlot)Get("_slot");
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

        internal IEnumerator OpenSlots()
        {
            Click("slot-list");
            Assert.IsFalse(CanContinue);
            Assert.IsFalse(Root.Q<Button>("title-mods").enabledSelf);
            Invoke("OpenMods");
            Assert.IsFalse(Menu.IsOpen);
            yield return WaitForSlotUi(() => Root.Q<Button>("select-slot-03").enabledSelf);
        }

        internal void Back() => Assert.IsTrue(_view.TryHandleBack());

        internal IEnumerator PreviewDeletion(int number)
        {
            Click($"delete-slot-{number:00}");
            yield return WaitForSlotUi(() => Root.Q<Button>("confirm-slot-delete").enabledSelf);
            Assert.IsTrue(Root.Q("slot-screen").ClassListContains("pm-hidden"));
        }

        internal IEnumerator ConfirmDeletion()
        {
            Click("confirm-slot-delete");
            Assert.IsFalse(Root.Q<Button>("confirm-slot-delete").enabledSelf);
            Back();
            Assert.IsFalse(Root.Q("delete-slot-screen").ClassListContains("pm-hidden"));
            yield return WaitForSlotUi(() => Root.Q("delete-slot-screen").ClassListContains("pm-hidden"));
            yield return WaitForSlotUi(() => Root.Q<Button>("select-slot-03").enabledSelf);
        }

        private IEnumerator WaitForSlotUi(Func<bool> ready)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 45;
            while (!ready())
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
                Invoke("Update");
                yield return null;
            }
        }

        internal void AssertSlotChoiceBlocked(int number)
        {
            Assert.IsFalse(Root.Q<Button>("slot-list").enabledSelf);
            Invoke("OpenSlotPicker");
            Assert.IsTrue(Root.Q("slot-screen").ClassListContains("pm-hidden"));
            Assert.IsTrue(Root.Q("delete-slot-screen").ClassListContains("pm-hidden"));
            Assert.AreEqual(number, Slot.Number);
        }

        internal IEnumerator StartGame(int number)
        {
            var world = World.DefaultGameObjectInjectionWorld;
            Click("new-game");
            AssertSlotChoiceBlocked(number);
            yield return null;
            Invoke("Update");
            using (var gate = world.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending)))
            {
                Assert.IsTrue(gate.IsEmptyIgnoreFilter);
            }
            world.GetExistingSystemManaged<InitializationSystemGroup>().Update();
            BakedV2WorldTestUtility.Tick(world, 0.2f);
            Invoke("Update");
            Assert.IsTrue((bool)Get("_sessionReady"));
            BakedV2WorldTestUtility.AssertWorldIsValid(world);
        }

        internal void FinishSaveTick(GameSaveStatusEnum expected)
        {
            BakedV2WorldTestUtility.Tick(World.DefaultGameObjectInjectionWorld);
            var write = (System.Threading.Tasks.Task<GameSaveStatusEnum>)Get("_writeTask");
            Assert.IsNotNull(write, (string)Get("_lastSaveResult"));
            Assert.AreEqual(expected, write.GetAwaiter().GetResult());
            Invoke("Update");
        }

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
