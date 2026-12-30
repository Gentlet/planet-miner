using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SlotPublicationExperiment
{
    private static readonly MethodInfo OpenLock = typeof(GameSaveSlot).GetMethod("OpenWriteLock", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo VerifyTemp = typeof(GameSaveSlot).GetMethod("WriteAndVerify", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly MethodInfo ReadExisting = typeof(GameSaveSlot).GetMethod("ReadFile", BindingFlags.Static | BindingFlags.NonPublic);

    // 정상 API와 교체 지점을 직접 관찰하는 대조를 분리한다. 이 대조는 본 파일의 소유자를 바꾸지 않는 전용 시험 슬롯에만 쓴다.
    [UnityTest]
    public IEnumerator Publication([Values(false, true)] bool observeReplace, [Values(false, true)] bool invalidTick)
    {
        using var world = CreateWorld("Slot publication");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var snapshot = GameWorldCapture.Capture(world.EntityManager);
        if (invalidTick) snapshot.World.PlacementTick = 0;

        var scope = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"),
            (observeReplace ? "steps-" : "api-") + invalidTick);
        Assert.IsFalse(Directory.Exists(scope));
        int attempts = 0, failures = 0, controls = 0;
        for (int series = 0; series < 16; ++series)
        {
            string folder = Path.Combine(scope, series.ToString());
            string primary = Path.Combine(folder, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
            var slot = new GameSaveSlot(folder);
            var initial = slot.WriteAsync(snapshot).GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, initial);
            var previous = slot.LastPublishedSave.Identity;
            // 초기 파일을 읽은 뒤 닫고 교체한다. 실패 시 이후 시도가 해당 폴더를 덮어쓰지 않도록 한다.
            for (int step = 0; step < 16; ++step)
            {
                var before = slot.ReadWorldAsync().GetAwaiter().GetResult();
                Assert.AreEqual(GameSaveStatusEnum.Success, before.Status);
                Assert.AreEqual(previous, before.Identity);
                string status = Publish(slot, primary, observeReplace, snapshot, previous);
                attempts++;
                var after = slot.ReadWorldAsync().GetAwaiter().GetResult();
                Assert.AreEqual(GameSaveStatusEnum.Success, after.Status);
                Assert.AreEqual(snapshot.World.PlacementTick, after.Snapshot.World.PlacementTick);
                if (status != "Success")
                {
                    failures++;
                    TestContext.WriteLine($"series={series} step={step} failure={status} temp={File.Exists(primary + ".tmp")} primaryUnchanged={after.Identity == previous}");
                    Assert.AreEqual(previous, after.Identity);
                    break;
                }
                Assert.AreNotEqual(previous, after.Identity);
                Assert.IsFalse(File.Exists(primary + ".tmp"));
                previous = after.Identity;
                if (step == 15)
                {
                    using (slot.HoldForModMatch())
                    {
                        string locked = Publish(slot, primary, observeReplace, snapshot, previous);
                        if (controls == 0) TestContext.WriteLine("Reader held: " + locked);
                        Assert.IsTrue(observeReplace ? locked.StartsWith("replace/") : locked == "IoError", locked);
                        Assert.IsTrue(File.Exists(primary + ".tmp"));
                        Assert.AreEqual(previous, slot.ReadWorldAsync().GetAwaiter().GetResult().Identity);
                    }
                    // 잠금이 사라지고 같은 원본이 유지됐을 때 별도의 저장을 실행한다.
                    string released = Publish(slot, primary, observeReplace, snapshot, previous);
                    Assert.AreEqual("Success", released);
                    Assert.IsFalse(File.Exists(primary + ".tmp"));
                    Assert.AreNotEqual(previous, slot.ReadWorldAsync().GetAwaiter().GetResult().Identity);
                    controls++;
                }
            }
            yield return null;
        }
        TestContext.WriteLine($"replace observation={observeReplace}, invalid tick={invalidTick}, attempts={attempts}, failures={failures}, held and released={controls}");
        Assert.AreEqual(0, failures);
        Assert.AreEqual(256, attempts);
        Assert.AreEqual(16, controls);
    }

    private static string Publish(GameSaveSlot slot, string path, bool observe, GameWorldSnapshot snapshot, string expected)
    {
        if (!observe) return slot.WriteAsync(snapshot).GetAwaiter().GetResult().ToString();
        return Task.Run(() =>
        {
            string stage = "open lock";
            try
            {
                using var guard = (FileStream)OpenLock.Invoke(slot, null);
                stage = "read";
                var before = (GameWorldReadResult)ReadExisting.Invoke(null, new object[] { path, true });
                if (before.Status != GameSaveStatusEnum.Success || before.Identity != expected) return stage + "/" + before.Status;
                stage = "write/verify";
                var temp = (GameWorldReadResult)VerifyTemp.Invoke(null, new object[] { path + ".tmp", snapshot, DateTimeOffset.UtcNow });
                if (temp.Status != GameSaveStatusEnum.Success) return stage + "/" + temp.Status;
                stage = "replace";
                File.Replace(path + ".tmp", path, null);
                return "Success";
            }
            catch (Exception error)
            {
                var inner = error.GetBaseException();
                if (inner is IOException || inner is UnauthorizedAccessException)
                    return stage + "/" + inner.GetType().Name + "/" + inner.HResult.ToString("X8") + "/" + inner.Message;
                throw;
            }
        }).GetAwaiter().GetResult();
    }
}
