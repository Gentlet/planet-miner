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

public sealed class RejectedOverwriteMenu
{
    [UnityTest]
    public IEnumerator ChangedFileAndWriteFailure([Values("cancel", "writer", "reader", "different")] string action)
    {
        string home = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), action);
        string root = Path.Combine(home, "session");
        string mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        string path = Path.Combine(root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        using var source = CreateWorld("Rejected save snapshots");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var snapshot = GameWorldCapture.Capture(source.EntityManager);
        snapshot.World.PlacementTick = 0;
        byte[] Prepare(string location)
        {
            var writer = new GameSaveSlot(location);
            Assert.AreEqual(GameSaveStatusEnum.Success, writer.WriteAsync(snapshot).GetAwaiter().GetResult());
            return File.ReadAllBytes(Path.Combine(location, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName));
        }
        var first = Prepare(root);
        Tick(source);
        snapshot = GameWorldCapture.Capture(source.EntityManager);
        snapshot.World.PlacementTick = 0;
        var second = Prepare(Path.Combine(home, "independent"));
        CollectionAssert.AreNotEqual(first, second);
        var slot = new GameSaveSlot(root);
        using var title = CreateWorld("Selected save");
        title.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource, mods);
        yield return WaitForPrefabs(title);
        using (var gates = title.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending)))
            title.EntityManager.DestroyEntity(gates.GetSingletonEntity());
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(ModSelectionTests).GetNestedType("SessionMenu", BindingFlags.NonPublic);
        using var host = (IDisposable)Activator.CreateInstance(type, hidden, null, new object[] { slot, title }, null);
        object Call(string method, params object[] args) => type.GetMethod(method, hidden).Invoke(host, args);
        void Click(string name) => Call("Click", name);
        void Invoke(string method) => Call("Invoke", method);
        var ui = (VisualElement)type.GetField("Root", hidden).GetValue(host);
        // A와 B의 생성은 서로 다른 빈 슬롯에서 마친다. 외부 파일 교체와 메뉴의 저장 실패를 따로 확인한다.
        foreach (var bytes in new[] { first, second })
        {
            if (bytes == second) File.WriteAllBytes(path, second);
            Call(bytes == first ? "CheckSlot" : "RefreshSlot");
            Assert.IsTrue(ui.Q<Button>("continue-game").enabledSelf);
            Click("continue-game");
            yield return Call("FinishTransition");
            Assert.AreSame(title, World.DefaultGameObjectInjectionWorld);
            Assert.IsFalse(ui.Q<Button>("continue-game").enabledSelf);
            StringAssert.Contains("순번", ui.Q<Label>("slot-details").text);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        }
        Click("new-game");
        yield return null;
        Invoke("ReleaseStartGate");
        title.GetExistingSystemManaged<InitializationSystemGroup>().Update();
        Tick(title, .2f);
        Invoke("Update");
        Assert.IsTrue((bool)Call("Get", "_sessionReady"));
        slot = (GameSaveSlot)Call("Get", "_slot");
        Assert.AreEqual(Path.GetFullPath(root), slot.PersistentDataPath);
        File.WriteAllBytes(path, first);
        Invoke("OpenPause");
        var group = title.GetExistingSystemManaged<GameSimulationGroup>();
        Assert.IsFalse(group.Enabled);
        GameSaveStatusEnum Write(string name)
        {
            Click(name);
            Assert.IsTrue(group.Enabled);
            Tick(title);
            var status = ((Task<GameSaveStatusEnum>)Call("Get", "_writeTask")).GetAwaiter().GetResult();
            Invoke("Update");
            Assert.AreSame(group, Call("Get", "_pauseGroup"));
            Assert.IsFalse(group.Enabled);
            Assert.AreSame(title, World.DefaultGameObjectInjectionWorld);
            Assert.IsTrue((bool)Call("Get", "_sessionReady"));
            return status;
        }
        string Prompt()
        {
            Assert.IsTrue((bool)Call("Get", "_awaitingOverwrite"));
            string text = ui.Q<Label>("overwrite-slot-details").text;
            StringAssert.Contains("복원 실패", text);
            StringAssert.DoesNotContain("이어하기 가능", text);
            return slot.PendingOverwriteDetails.Identity;
        }
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, Write("save-paused-game"));
        string original = Prompt();
        Assert.IsNotEmpty(original);
        if (action == "different")
        {
            File.WriteAllBytes(path, second);
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, Write("confirm-overwrite"));
            Assert.AreNotEqual(original, Prompt());
        }
        else if (action != "cancel")
        {
            using (action == "reader" ? slot.HoldForModMatch() :
                   File.Open(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.AreEqual(GameSaveStatusEnum.IoError, Write("confirm-overwrite"));
                Assert.IsFalse((bool)Call("Get", "_awaitingOverwrite"));
                Assert.IsTrue((bool)Call("Get", "_saveFailed"));
                StringAssert.Contains("파일 접근", (string)Call("Get", "_lastSaveResult"));
                StringAssert.Contains("파일 접근", ui.Q<Label>("pause-status").text);
                Assert.IsNull(slot.LastPublishedSave.Identity);
                CollectionAssert.AreEqual(first, File.ReadAllBytes(path));
                Assert.AreEqual(action == "reader", File.Exists(path + ".tmp"));
            }
            yield return null;
            Invoke("Update");
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, Write("save-paused-game"));
            Assert.AreEqual(original, Prompt());
        }
        Click("cancel-overwrite");
        Assert.IsFalse(group.Enabled);
        CollectionAssert.AreEqual(action == "different" ? second : first, File.ReadAllBytes(path));
        Assert.IsNull(slot.LastPublishedSave.Identity);
        TestContext.WriteLine($"A/B/A, {action}, rejected prompts, paused session and original bytes preserved, no publish");
    }
}
