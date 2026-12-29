using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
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
        SetReference(view, "_panelSettings", panel);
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
        var view = owner.AddComponent<GameSessionStartView>();
        string directory = PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath();
        string saves = Path.Combine(directory, GameSaveSlot.DirectoryName);
        string slotPath = Path.Combine(saves, GameSaveSlot.PrimaryName);
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            var slot = new GameSaveSlot(directory);
            using var menu = new SessionMenu(view, slot);
            VisualElement root = menu.Root;
            Button refresh = root.Q<Button>("refresh-slot");
            Button continueButton = root.Q<Button>("continue-game");
            Submit(refresh);
            var initialRead = menu.FinishSlotCheck();
            Assert.AreEqual(GameSaveStatusEnum.Missing, initialRead.Status);
            menu.Update();
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.IsTrue(refresh.enabledSelf);
            Assert.IsTrue(root.Q<Button>("new-game").ClassListContains("pm-button--accent"));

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
            Submit(refresh);
            Assert.IsFalse(refresh.enabledSelf);
            Assert.IsFalse(root.Q<Button>("slot-list").enabledSelf);
            Assert.IsTrue(root.Q("delete-slot-screen").ClassListContains("pm-hidden"));
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("확인하고 있습니다"));
            var refreshed = menu.FinishSlotCheck();
            Assert.AreEqual(GameSaveStatusEnum.Success, refreshed.Status);
            menu.Update();
            Assert.IsTrue(continueButton.enabledSelf);
            Assert.IsTrue(refresh.enabledSelf);
            Assert.That(root.Q<Label>("slot-badge").text, Is.EqualTo("이어하기 가능"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("마지막 저장"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Not.Contain("저장 형식"));
            Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("저장 형식"));
            Assert.IsTrue(continueButton.ClassListContains("pm-button--accent"));
            Assert.IsFalse(root.Q<Button>("new-game").ClassListContains("pm-button--accent"));
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("이번 게임의 진행이 모두"));
            viewType.GetField("_sessionCheckpointIdentity", members).SetValue(view, refreshed.Identity);
            menu.Update();
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("마지막 저장 이후"));

            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(refreshed.Snapshot).GetAwaiter().GetResult());
            Assert.IsNull(slot.LastPublishedSave.Identity);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteConfirmedAsync(refreshed.Snapshot).GetAwaiter().GetResult());
            GameWorldReadResult published = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(published.Identity, slot.LastPublishedSave.Identity);
            Assert.AreEqual(published.SavedAtUtc, slot.LastPublishedSave.SavedAtUtc);
            viewType.GetField("_writeTask", members).SetValue(view, Task.FromResult(GameSaveStatusEnum.Success));
            menu.Update();
            Assert.That(root.Q<Label>("pause-last-save").text,
                Does.Contain(published.SavedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")));
            menu.FinishSlotCheck();
            menu.Update();

            world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource);
            var pack = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource,
                ModSource.Local("Examples/Mods").Where(row => row.Label is "foundry" or "ironworks"));
            published.Snapshot.Packs = pack.Packs;
            using (var file = new FileStream(slotPath, FileMode.Create, FileAccess.ReadWrite))
            {
                GameSaveContainer.Write(file, published.Snapshot, System.DateTimeOffset.UtcNow);
            }
            Submit(refresh);
            menu.FinishSlotCheck();
            menu.Update();
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("ironworks 1.0.0"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("foundry 1.0.0"));
            Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("저장 형식 16"));

            // 팩 본문을 읽기 전 끊긴 파일도 확인한 스키마를 잃지 않는다.
            using (var truncated = new MemoryStream())
            {
                GameWorldBinarySnapshot.Write(truncated, published.Snapshot, published.SavedAtUtc);
                truncated.SetLength(sizeof(uint) + sizeof(ushort) + sizeof(long));
                truncated.Position = 0;
                ushort schema = 0;
                System.DateTimeOffset savedAt = default;
                Assert.Throws<EndOfStreamException>(() => GameWorldBinarySnapshot.Read(truncated, out savedAt, out schema));
                Assert.AreEqual(16, schema);
                var damaged = new GameWorldReadResult(GameSaveStatusEnum.Corrupt, savedAt: savedAt, schemaVersion: schema);
                viewType.GetMethod("SetSlotDetails", members).Invoke(view, new object[] { damaged });
                menu.Update();
                Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("저장 형식 16"));
                Assert.IsFalse(continueButton.enabledSelf);
            }

            File.WriteAllBytes(slotPath, new byte[] { 1, 2, 3 });
            Submit(refresh);
            menu.FinishSlotCheck();
            menu.Update();
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.That(root.Q<Label>("slot-badge").text, Is.EqualTo("손상됨"));
            Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("확인할 수 없습니다"));
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("이번 게임의 진행이 모두"));
        }
        finally
        {
            Object.DestroyImmediate(owner);
            World.DefaultGameObjectInjectionWorld = previous;
            if (Directory.Exists(saves))
            {
                File.Delete(slotPath);
                File.Delete(slotPath + ".lock");
                File.Delete(slotPath + ".tmp");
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
        var view = owner.AddComponent<GameSessionStartView>();
        const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            using (var menu = new SessionMenu(view, new GameSaveSlot(PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath())))
            {
                var pause = menu.Root.Q<Button>("pause-game");
                Submit(menu.Root.Q<Button>("save-game"));
                Assert.IsFalse(pause.enabledInHierarchy);
                // 차단된 버튼을 우회한 요청도 저장용 틱을 막아서는 안 된다.
                viewType.GetMethod("OpenPause", methods).Invoke(view, null);
                Assert.IsTrue(group.Enabled, "A pending save requires another completed game tick.");

                viewType.GetMethod("StopCapture", methods).Invoke(view, null);
                menu.Update();
                Submit(pause);
                Assert.IsFalse(group.Enabled);
                menu.Disable();
                Assert.IsTrue(group.Enabled, "Disabling the menu must release its pause.");
            }
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = previous;
            UnityEngine.Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public void WriteFailureAfterFatalPreservesAnEarlierCaptureFailure()
    {
        var owner = new GameObject("Fatal save view");
        owner.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        FieldInfo writeTask = viewType.GetField("_writeTask", members);
        FieldInfo fatalFailure = viewType.GetField("_fatalSaveFailure", members);
        MethodInfo completeWrite = viewType.GetMethod("CompleteWrite", members);
        try
        {
            viewType.GetField("_fatalMessage", members).SetValue(view, "fatal");
            writeTask.SetValue(view, Task.FromResult(GameSaveStatusEnum.IoError));
            completeWrite.Invoke(view, null);
            Assert.That(fatalFailure.GetValue(view), Does.Contain("파일 접근"));

            fatalFailure.SetValue(view, "캡처를 중단했습니다.");
            writeTask.SetValue(view, Task.FromResult(GameSaveStatusEnum.Incompatible));
            completeWrite.Invoke(view, null);
            Assert.That(fatalFailure.GetValue(view), Is.EqualTo("캡처를 중단했습니다."));
        }
        finally
        {
            Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public void OppositeMovementDraftRequiresExplicitConfirmation()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type fixtureType = System.Type.GetType(
            "UnityEngine.InputSystem.InputTestFixture, Unity.InputSystem.TestFramework", true);
        object fixture = System.Activator.CreateInstance(fixtureType);
        fixtureType.GetMethod("Setup").Invoke(fixture, null);
        var owner = new GameObject("Settings conflict");
        owner.SetActive(false);
        owner.AddComponent<Camera>().orthographic = true;
        var input = owner.AddComponent<WorldInputController>();
        var bindings = AssetDatabase.LoadAssetAtPath<InputActionAsset>("Assets/InputSystem_Actions.inputactions");
        SetReference(input, "_inputActions", bindings);
        var window = ScriptableObject.CreateInstance<SettingsTestWindow>();
        WorldInputSettingsView view = null;
        try
        {
            owner.SetActive(true);
            if (!input.IsReady)
            {
                typeof(WorldInputController).GetMethod("OnEnable", members).Invoke(input, null);
            }
            // 실제 패널에 연결되어야 Slider가 변경 이벤트를 발행한다.
            window.Show();
            VisualElement root = window.rootVisualElement;
            view = new WorldInputSettingsView(root, input, () => { });
            view.Open(null);
            WorldInputBindingDescriptor up = input.GetRebindableBindings().First(binding =>
                binding.ActionName == "Player/Move" && binding.Name == "up");
            uint revision = input.SettingsRevision;

            Submit(root.Q<Button>("change-" + up.BindingId));
            typeof(WorldInputSettingsView).GetMethod("EndCapture", members).Invoke(view, new object[] { "<Keyboard>/s" });
            Assert.That(root.Q<Label>("controls-conflicts").text, Does.Contain("위 / 아래 이동"));
            root.Q<Slider>("ui-text-scale").value = 1.35f;
            Label preview = root.Q<Label>("ui-scale-preview");
            Assert.That(preview.style.fontSize.value.value, Is.EqualTo(14f * 1.35f).Within(0.01f));

            Submit(root.Q<Button>("apply-controls"));
            Assert.IsFalse(root.Q("controls-confirm-conflicts").ClassListContains("pm-hidden"));
            Assert.AreEqual(revision, input.SettingsRevision);
            Submit(root.Q<Button>("accept-conflicting-controls"));
            Assert.AreEqual(revision + 1, input.SettingsRevision);
            Assert.That(preview.style.fontSize.value.value, Is.EqualTo(14f).Within(0.01f));
            Assert.That(input.GetSettings().BindingOverrides.Single(entry => entry.BindingId == up.BindingId).OverridePath,
                Is.EqualTo("<Keyboard>/s"));
        }
        finally
        {
            view?.Close();
            window.Close();
            if (input.IsReady)
            {
                typeof(WorldInputController).GetMethod("OnDisable", members).Invoke(input, null);
            }
            Object.DestroyImmediate(owner);
            fixtureType.GetMethod("TearDown").Invoke(fixture, null);
        }
    }

    private static void SetReference(Object owner, string property, Object value)
    {
        using var serialized = new SerializedObject(owner);
        serialized.FindProperty(property).objectReferenceValue = value;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    // EditMode에서는 MonoBehaviour의 프레임과 종료 콜백을 직접 구동한다.
    // OnEnable의 사용자 설정 로딩은 건너뛰고 격리된 슬롯을 메뉴 생성 전에 연결한다.
    private sealed class SessionMenu : System.IDisposable
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly GameSessionStartView _view;
        private readonly PanelSettings _panel;
        internal readonly VisualElement Root;
        internal readonly System.Action Update;

        internal SessionMenu(GameSessionStartView view, GameSaveSlot slot)
        {
            _view = view;
            var type = typeof(GameSessionStartView);
            _panel = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/PanelSettings.asset"));
            try
            {
                type.GetMethod("BindWorld", Hidden).Invoke(view, null);
                type.GetField("_slot", Hidden).SetValue(view, slot);
                SetReference(view, "_panelSettings", _panel);
                type.GetField("_input", Hidden).SetValue(view, view.GetComponent<WorldInputController>());
                type.GetMethod("CreateMenu", Hidden).Invoke(view, null);
                Root = view.GetComponentInChildren<UIDocument>().rootVisualElement;
                Update = (System.Action)type.GetMethod("Update", Hidden).CreateDelegate(typeof(System.Action), view);
                Update();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal GameWorldReadResult FinishSlotCheck()
        {
            var check = typeof(GameSessionStartView).GetField("_slotCheck", Hidden).GetValue(_view);
            Assert.IsNotNull(check, "슬롯 조회 요청이 접수되어야 한다.");
            return ((Task<(GameWorldReadResult Slot, string PackError)>)check).GetAwaiter().GetResult().Slot;
        }

        private bool _disabled;

        internal void Disable()
        {
            if (_disabled) return;
            typeof(GameSessionStartView).GetMethod("OnDisable", Hidden).Invoke(_view, null);
            _disabled = true;
        }

        public void Dispose()
        {
            Disable();
            typeof(GameSessionStartView).GetMethod("OnDestroy", Hidden).Invoke(_view, null);
            Object.DestroyImmediate(_panel);
        }
    }

    public sealed class SettingsTestWindow : EditorWindow
    {
    }

    private static void Submit(Button button)
    {
        Assert.IsNotNull(button);
        Assert.IsTrue(button.enabledInHierarchy, button.name);
        using var submit = NavigationSubmitEvent.GetPooled();
        submit.target = button;
        button.SendEvent(submit);
    }

    [Test]
    public void PausedSaveReturnsToPauseAtTheCompletedTickEvenWhenCaptureIsRejected()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Paused save tick");
        var owner = new GameObject("Paused save view");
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
            using var menu = new SessionMenu(view, new GameSaveSlot(PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath()));
            Submit(menu.Root.Q<Button>("pause-game"));
            Assert.IsFalse(group.Enabled);
            Assert.IsFalse(unrelatedGroup.Enabled);

            Submit(menu.Root.Q<Button>("save-paused-game"));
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
            World.DefaultGameObjectInjectionWorld = previous;
            Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public async Task OverwriteSummaryDescribesTheFileAwaitingConsentAndNewSessionKeepsTheTestPath()
    {
        string directory = PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath();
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
