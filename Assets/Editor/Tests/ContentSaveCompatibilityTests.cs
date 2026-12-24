using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEditor;
using UnityEngine.TestTools;

public class ContentSaveCompatibilityTests
{
    [UnityTest]
    public IEnumerator BakedWorld_SlotRestoresAndUnknownItemLeavesOriginalIntact()
    {
        using var source = BakedV2WorldTestUtility.CreateWorld("Content save source");
        yield return BakedV2WorldTestUtility.WaitForPrefabs(source);
        var manager = source.EntityManager;
        using (var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending)))
        {
            manager.DestroyEntity(gate.GetSingletonEntity());
        }
        source.GetExistingSystemManaged<InitializationSystemGroup>().Update();
        BakedV2WorldTestUtility.Tick(source, 0.2f);
        var main = BakedV2WorldTestUtility.ReadSingleton<GameBootstrapState>(manager).MainFacility;
        int iron = BakedV2WorldTestUtility.CountCargoTypeInStorage(manager, main, ItemTypeEnum.Iron);
        Assert.Greater(iron, 0);

        var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string directory = Path.Combine(root, GameSaveSlot.DirectoryName);
        string path = Path.Combine(directory, GameSaveSlot.PrimaryName);
        var slot = new GameSaveSlot(root);
        var previous = World.DefaultGameObjectInjectionWorld;
        try
        {
            var snapshot = GameWorldCapture.Capture(manager);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            byte[] original = File.ReadAllBytes(path);
            var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
            using (var valid = new GameLoadWorldPreparation(scene))
            {
                yield return Prepare(valid);
                valid.RestoreSnapshot(read.Snapshot);
                Assert.IsFalse(valid.HasFailed);
            }

            // 디스크 원본은 유지하고 후보에 전달할 메모리 복사본의 품목만 바꾼다.
            var stored = read.Snapshot.Buildings.Single(row => row.Id == read.Snapshot.World.MainFacilityId).Storage;
            stored.Slots.First(row => row.ItemId == 12000005).ItemId = 12099999;
            using (var invalid = new GameLoadWorldPreparation(scene))
            {
                yield return Prepare(invalid);
                var error = Assert.Throws<InvalidDataException>(() => invalid.RestoreSnapshot(read.Snapshot));
                StringAssert.Contains("등록되지 않은 품목", error.Message);
            }
            Assert.AreSame(previous, World.DefaultGameObjectInjectionWorld);
            Assert.AreEqual(iron, BakedV2WorldTestUtility.CountCargoTypeInStorage(manager, main, ItemTypeEnum.Iron));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".lock");
            File.Delete(path + ".tmp");
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory);
                Directory.Delete(root);
            }
        }
    }

    private static IEnumerator Prepare(GameLoadWorldPreparation candidate)
    {
        double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + 45;
        while (!candidate.IsReady)
        {
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, deadline);
            candidate.AdvanceInitialization();
            Assert.IsFalse(candidate.HasFailed);
            yield return null;
        }
    }
}
