using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public sealed class GameSessionStartViewTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void MissingUiReferenceKeepsStartupBlocked(bool hasPanel)
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Start without panel");
        var owner = new GameObject("Start view");
        owner.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        var input = owner.GetComponent<WorldInputController>();
        PanelSettings panel = hasPanel ? ScriptableObject.CreateInstance<PanelSettings>() : null;
        typeof(GameSessionStartView).GetField("_panelSettings", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(view, panel);
        var enable = typeof(GameSessionStartView).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic);
        var disable = typeof(GameSessionStartView).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            LogAssert.Expect(LogType.Error, hasPanel
                ? "시작 화면의 프리팹 SubScene 참조가 필요합니다."
                : "시작 화면의 HUD 패널 설정이 필요합니다.");
            enable.Invoke(view, null);
            using var gate = world.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending));
            Assert.AreEqual(1, gate.CalculateEntityCount());
            Assert.IsTrue(input.IsGameplayStartupBlocked());
            disable.Invoke(view, null);
            Assert.AreEqual(1, gate.CalculateEntityCount());
            Assert.IsTrue(input.IsGameplayStartupBlocked());
            typeof(GameSessionStartView).GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
            Assert.IsTrue(gate.IsEmptyIgnoreFilter);
        }
        finally
        {
            disable.Invoke(view, null);
            World.DefaultGameObjectInjectionWorld = previous;
            Object.DestroyImmediate(owner);
            Object.DestroyImmediate(panel);
        }
    }

    [Test]
    public void TitleSlotRefreshEnablesContinueAfterAReadableSaveAppears()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Title slot refresh");
        var owner = new GameObject("Slot refresh view");
        var panel = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/PanelSettings.asset"));
        var view = owner.AddComponent<GameSessionStartView>();
        string directory = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
        string saves = Path.Combine(directory, GameSaveSlot.DirectoryName);
        string slotPath = Path.Combine(saves, GameSaveSlot.PrimaryName);
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            viewType.GetMethod("BindWorld", members).Invoke(view, null);
            viewType.GetField("_slot", members).SetValue(view, new GameSaveSlot(directory));
            viewType.GetField("_panelSettings", members).SetValue(view, panel);
            viewType.GetField("_input", members).SetValue(view, owner.GetComponent<WorldInputController>());
            viewType.GetMethod("CreateMenu", members).Invoke(view, null);
            VisualElement root = owner.GetComponentInChildren<UIDocument>().rootVisualElement;
            Button refresh = root.Q<Button>("refresh-slot");
            Button continueButton = root.Q<Button>("continue-game");
            var slotCheck = viewType.GetField("_slotCheck", members);
            viewType.GetMethod("CheckSlot", members).Invoke(view, null);
            var initialRead = ((Task<GameWorldReadResult>)slotCheck.GetValue(view)).GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Missing, initialRead.Status);
            viewType.GetMethod("Update", members).Invoke(view, null);
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.IsTrue(refresh.enabledSelf);

            Directory.CreateDirectory(saves);
            using (var file = new FileStream(slotPath, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                var manager = world.EntityManager;
                manager.CreateEntity(typeof(DroneBatteryConfig), typeof(DroneCapacityState));
                WorldSequenceUtility.GetOrCreate(manager, new DroneTaskSequence { NextValue = 1 });
                DroneSchedulingUtility.GetOrCreateCandidates(manager);
                var snapshot = new GameWorldSnapshot
                {
                    Research = new SavedResearch(),
                    DroneLogistics = GameDroneSave.Capture(manager, new Dictionary<Entity, string>())
                };
                GameSaveContainer.Write(file, snapshot, System.DateTimeOffset.UtcNow);
            }
            typeof(Clickable).GetMethod("SimulateSingleClick", members | BindingFlags.Public)
                .Invoke(refresh.clickable, new object[] { null, 0 });
            Assert.IsFalse(refresh.enabledSelf);
            var refreshed = ((Task<GameWorldReadResult>)slotCheck.GetValue(view)).GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, refreshed.Status);
            viewType.GetMethod("Update", members).Invoke(view, null);
            Assert.IsTrue(continueButton.enabledSelf);
            Assert.IsTrue(refresh.enabledSelf);
            Assert.That(root.Q<Label>("slot-badge").text, Is.EqualTo("이어하기 가능"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("저장 형식"));

            File.WriteAllBytes(slotPath, new byte[] { 1, 2, 3 });
            viewType.GetMethod("RefreshSlot", members).Invoke(view, null);
            ((Task<GameWorldReadResult>)slotCheck.GetValue(view)).GetAwaiter().GetResult();
            viewType.GetMethod("Update", members).Invoke(view, null);
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.That(root.Q<Label>("slot-badge").text, Is.EqualTo("손상됨"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Not.Contain("저장 형식"));
        }
        finally
        {
            viewType.GetMethod("OnDisable", members).Invoke(view, null);
            viewType.GetMethod("OnDestroy", members).Invoke(view, null);
            Object.DestroyImmediate(owner);
            Object.DestroyImmediate(panel);
            World.DefaultGameObjectInjectionWorld = previous;
            if (Directory.Exists(saves))
            {
                File.Delete(slotPath);
                Directory.Delete(saves);
                Directory.Delete(directory);
            }
        }
    }

    [Test]
    public void PendingSaveKeepsGameTicksRunningAndPauseReleasesOwnedGroup()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Session pause and save");
        GameSimulationGroup group = world.CreateSystemManaged<GameSimulationGroup>();
        world.EntityManager.CreateEntity(typeof(GameBootstrapState));
        var owner = new GameObject("Session view");
        owner.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            viewType.GetMethod("BindWorld", methods).Invoke(view, null);
            viewType.GetMethod("RequestSave", methods).Invoke(view, new object[] { false });
            viewType.GetMethod("OpenPause", methods).Invoke(view, null);
            Assert.IsTrue(group.Enabled, "A pending save requires another completed game tick.");

            viewType.GetMethod("StopCapture", methods).Invoke(view, null);
            viewType.GetMethod("OpenPause", methods).Invoke(view, null);
            Assert.IsFalse(group.Enabled);

            viewType.GetMethod("OnDisable", methods).Invoke(view, null);
            Assert.IsTrue(group.Enabled, "Disabling the menu must release its pause.");
        }
        finally
        {
            viewType.GetMethod("OnDestroy", methods).Invoke(view, null);
            World.DefaultGameObjectInjectionWorld = previous;
            UnityEngine.Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public void PausedSaveReturnsToPauseAtTheCompletedTickEvenWhenCaptureIsRejected()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Paused save tick");
        var owner = new GameObject("Paused save view");
        owner.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        var group = world.CreateSystemManaged<GameSimulationGroup>();
        var unrelatedGroup = world.CreateSystemManaged<InitializationSystemGroup>();
        unrelatedGroup.Enabled = false;
        EntityManager manager = world.EntityManager;
        manager.CreateEntity(typeof(GameBootstrapState), typeof(PrefabDatabaseReady));
        manager.CreateEntity(typeof(BuildingConfig), typeof(BuildingConfigElement),
            typeof(BuildingConstructionMaterialElement), typeof(ResearchStatBonuses));
        manager.CreateEntity(typeof(ItemRegistry), typeof(ItemConfigElement));
        manager.CreateEntity(typeof(RecipeRegistry), typeof(RecipeConfigElement),
            typeof(RecipeIngredientElement), typeof(RecipeOutputElement));
        manager.CreateEntity(typeof(ResourceGenerationSettings), typeof(ResourceGenerationConfigElement),
            typeof(FloorGenerationSettings), typeof(FloorBiomeElement), typeof(FloorVariantElement));
        int completedTicks = 0;
        Entity error = Entity.Null;
        group.TickCompleted += entityManager =>
        {
            completedTicks++;
            error = entityManager.CreateEntity(typeof(SimulationFatalError));
        };

        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            viewType.GetMethod("BindWorld", members).Invoke(view, null);
            viewType.GetMethod("OpenPause", members).Invoke(view, null);
            Assert.IsFalse(group.Enabled);
            Assert.IsFalse(unrelatedGroup.Enabled);

            viewType.GetMethod("RequestSave", members).Invoke(view, new object[] { false });
            Assert.IsTrue(group.Enabled);
            group.Update();
            Assert.AreEqual(1, completedTicks);
            Assert.IsFalse(group.Enabled);
            Assert.IsFalse(unrelatedGroup.Enabled);
            Assert.IsNull(viewType.GetField("_captureGroup", members).GetValue(view));
            Assert.IsNull(viewType.GetField("_writeTask", members).GetValue(view));
            manager.DestroyEntity(error);

            group.Update();
            Assert.AreEqual(1, completedTicks, "The owned game group stays paused after its save tick.");
        }
        finally
        {
            viewType.GetMethod("OnDisable", members).Invoke(view, null);
            viewType.GetMethod("OnDestroy", members).Invoke(view, null);
            World.DefaultGameObjectInjectionWorld = previous;
            Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public async Task OverwriteSummaryDescribesTheFileAwaitingConsentAndNewSessionKeepsTheTestPath()
    {
        string directory = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
        string saves = Path.Combine(directory, GameSaveSlot.DirectoryName);
        string slotPath = Path.Combine(saves, GameSaveSlot.PrimaryName);
        byte[] firstContents = { 1, 2, 3 };
        byte[] changedContents = { 4, 5, 6 };
        Directory.CreateDirectory(saves);
        try
        {
            File.WriteAllBytes(slotPath, firstContents);
            var slot = new GameSaveSlot(directory).CreateSession();
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await slot.WriteAsync(null));
            Assert.AreEqual(GameSaveStatusEnum.Corrupt, slot.PendingOverwriteDetails.Status);
            Assert.IsFalse(slot.PendingOverwriteDetails.HasVerifiedHeader);
            Assert.That(File.ReadAllBytes(slotPath), Is.EqualTo(firstContents));

            File.WriteAllBytes(slotPath, changedContents);
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await slot.WriteConfirmedAsync(null));
            Assert.AreEqual(GameSaveStatusEnum.Corrupt, slot.PendingOverwriteDetails.Status);
            Assert.That(File.ReadAllBytes(slotPath), Is.EqualTo(changedContents));
        }
        finally
        {
            File.Delete(slotPath);
            File.Delete(slotPath + ".lock");
            File.Delete(slotPath + ".tmp");
            Directory.Delete(saves);
            Directory.Delete(directory);
        }
    }
}
