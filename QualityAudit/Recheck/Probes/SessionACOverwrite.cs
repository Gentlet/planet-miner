using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACOverwrite
{
    [UnityTest]
    public IEnumerator UnrejectedFile() => Inspect(false, false);

    [UnityTest]
    public IEnumerator RejectedFile() => Inspect(true, false);

    [UnityTest]
    public IEnumerator ChangedFile() => Inspect(true, true);

    private static IEnumerator Inspect(bool reject, bool replace)
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"),
            replace ? "changed" : reject ? "rejected" : "unchanged");
        string mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        var writer = new GameSaveSlot(root);
        using var source = CreateWorld("File with known content");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var snapshot = GameWorldCapture.Capture(source.EntityManager);
        var original = snapshot.World.PlacementTick;
        Assert.Greater(original, 0);
        if (reject) snapshot.World.PlacementTick = 0;
        Assert.AreEqual(GameSaveStatusEnum.Success, writer.WriteAsync(snapshot).GetAwaiter().GetResult());
        var slot = new GameSaveSlot(root);
        using var title = CreateWorld("Test title");
        title.GetExistingSystemManaged<ContentCatalogInitializationSystem>()
            .Initialize(ContentCatalogLoader.ReadResource, mods);
        yield return WaitForPrefabs(title);
        using (var gates = title.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending)))
            title.EntityManager.DestroyEntity(gates.GetSingletonEntity());

        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(ModSelectionTests).GetNestedType("SessionMenu", BindingFlags.NonPublic);
        using var host = (IDisposable)Activator.CreateInstance(type, hidden, null, new object[] { slot, title }, null);
        object Call(string method, params object[] args) => type.GetMethod(method, hidden).Invoke(host, args);
        void Click(string name) => Call("Click", name);
        void UpdateView() => Call("Invoke", "Update");
        var ui = (VisualElement)type.GetField("Root", hidden).GetValue(host);
        Call("CheckSlot");
        Assert.IsTrue(ui.Q<Button>("continue-game").enabledSelf);
        if (reject)
        {
            Click("continue-game");
            yield return Call("FinishTransition");
            Assert.AreSame(title, World.DefaultGameObjectInjectionWorld);
            Assert.IsFalse(ui.Q<Button>("continue-game").enabledSelf);
            StringAssert.Contains("순번", ui.Q<Label>("slot-details").text);
            TestContext.WriteLine("Title rejected this file: " + ui.Q<Label>("slot-details").text);
        }
        Click("new-game");
        Assert.GreaterOrEqual((int)Call("Get", "_startClickFrame"), 0);
        // EditMode에서는 다음 프레임의 시작 게이트 해제와 게임 그룹 갱신을 직접 진행한다.
        yield return null;
        Call("Invoke", "ReleaseStartGate");
        title.GetExistingSystemManaged<InitializationSystemGroup>().Update();
        Tick(title, .2f);
        UpdateView();
        Assert.IsTrue((bool)Call("Get", "_sessionReady"));
        if (replace)
        {
            snapshot.World.PlacementTick = original;
            Assert.AreEqual(GameSaveStatusEnum.Success, writer.WriteAsync(snapshot).GetAwaiter().GetResult());
        }
        string path = Path.Combine(root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        byte[] previous = File.ReadAllBytes(path);
        Click("save-game");
        Tick(title);
        ((Task)Call("Get", "_writeTask")).GetAwaiter().GetResult();
        UpdateView();
        Assert.IsTrue((bool)Call("Get", "_awaitingOverwrite"));
        string text = ui.Q<Label>("overwrite-slot-details").text;
        TestContext.WriteLine("Overwrite prompt: " + text);
        Click("cancel-overwrite");
        CollectionAssert.AreEqual(previous, File.ReadAllBytes(path));
        Assert.AreEqual(!reject || replace, text.Contains("이어하기 가능"), text);
    }
}
