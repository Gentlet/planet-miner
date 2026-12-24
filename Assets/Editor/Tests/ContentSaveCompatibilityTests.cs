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
    public IEnumerator BakedWorld_SlotRestoresAndUnknownItemLeavesOriginalIntact() => CheckSlot(false);

    [UnityTest]
    public IEnumerator FoundryItemIsRegisteredAndAnotherUnknownItemLeavesOriginalIntact() => CheckSlot(true);

    private static IEnumerator CheckSlot(bool withFoundry)
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        try
        {
            if (withFoundry)
            {
                var folder = Directory.CreateDirectory(Path.Combine(mods, "foundry")).FullName;
                foreach (string file in Directory.GetFiles("Examples/Mods/foundry"))
                {
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
                }
            }

            using var source = BakedV2WorldTestUtility.CreateWorld("Content save source");
            var content = source.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
            if (withFoundry)
            {
                content.Initialize(ContentCatalogLoader.ReadResource, mods);
            }
            yield return BakedV2WorldTestUtility.WaitForPrefabs(source);
            var manager = source.EntityManager;
            using (var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending)))
            {
                manager.DestroyEntity(gate.GetSingletonEntity());
            }
            source.GetExistingSystemManaged<InitializationSystemGroup>().Update();
            BakedV2WorldTestUtility.Tick(source, 0.2f);
            var main = BakedV2WorldTestUtility.ReadSingleton<GameBootstrapState>(manager).MainFacility;
            int iron = BakedV2WorldTestUtility.CountCargoTypeInStorage(manager, main, ItemIndex.Iron);
            Assert.Greater(iron, 0);

            var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
            string path = Path.Combine(root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
            var slot = new GameSaveSlot(root);
            var previous = World.DefaultGameObjectInjectionWorld;
            var snapshot = GameWorldCapture.Capture(manager);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            byte[] original = File.ReadAllBytes(path);
            var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
            Assert.AreEqual(withFoundry ? 16 : 15, read.SchemaVersion);
            var registered = ItemConfigInitSystem.ReadRegisteredItemIds(manager);
            if (withFoundry)
            {
                int brass = read.Packs.Resolve("foundry:item/brass_rod", ContentKindEnum.Item);
                Assert.IsTrue(registered.ContainsKey(brass));
                Assert.AreEqual(12099999, brass);
            }
            else
            {
                Assert.IsNull(read.Packs);
                Assert.IsNull(content.Packs);
            }
            using (var valid = new GameLoadWorldPreparation(scene, mods))
            {
                yield return Prepare(valid);
                valid.RestoreSnapshot(read.Snapshot);
                Assert.IsFalse(valid.HasFailed);
            }

            // 디스크 원본은 유지하고 후보에 전달할 메모리 복사본의 품목만 바꾼다.
            var stored = read.Snapshot.Buildings.Single(row => row.Id == read.Snapshot.World.MainFacilityId).Storage;
            int firstId = ConfigIdUtility.ItemCategory * ConfigIdUtility.CategoryStride + 1;
            int missing = Enumerable.Range(firstId, ConfigIdUtility.CategoryStride - 1)
                .First(id => !registered.ContainsKey(id));
            stored.Slots.First(row => row.ItemId == 12000005).ItemId = missing;
            using (var invalid = new GameLoadWorldPreparation(scene, mods))
            {
                yield return Prepare(invalid);
                var error = Assert.Throws<InvalidDataException>(() => invalid.RestoreSnapshot(read.Snapshot));
                StringAssert.Contains("등록되지 않은 품목", error.Message);
            }
            Assert.AreSame(previous, World.DefaultGameObjectInjectionWorld);
            Assert.AreEqual(iron, BakedV2WorldTestUtility.CountCargoTypeInStorage(manager, main, ItemIndex.Iron));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(root, true);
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
