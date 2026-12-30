using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public class ContentSaveCompatibilityTests
{
    [TestCase(false, DroneRecoveryReasonEnum.StationDemolition)]
    [TestCase(true, DroneRecoveryReasonEnum.StationDemolition)]
    [TestCase(false, DroneRecoveryReasonEnum.Count)]
    [TestCase(true, DroneRecoveryReasonEnum.Count)]
    public void FloorRecoveryCannotUseStationOriginsOrTheEnumLimit(bool item, DroneRecoveryReasonEnum invalid)
    {
        var row = new SavedDroneEntity { Kind = item ? SavedDroneKindEnum.Item : SavedDroneKindEnum.Task };
        void SetReason(DroneRecoveryReasonEnum reason)
        {
            if (item)
                row.Fields[typeof(DroneRecoveryPending)] = new DroneRecoveryPending { Reason = reason };
            else
                row.Fields[typeof(DroneLogisticsTask)] = new DroneLogisticsTask
                {
                    Kind = DroneLogisticsTaskKindEnum.WorldItemRecovery,
                    Target = new Entity { Index = 1 }, RecoveryReason = reason
                };
        }
        SetReason(DroneRecoveryReasonEnum.DroneDrop);
        Assert.DoesNotThrow(() => GameDroneSaveSchema.ValidateState(row));
        SetReason(invalid);
        Assert.Throws<InvalidDataException>(() => GameDroneSaveSchema.ValidateState(row));
    }

    [UnityTest]
    public IEnumerator RestoredInactiveBuildingStillPreventsASecondPlacementAndCanBeSavedAgain()
    {
        var cell = new int2(6, 3);
        var candidate = new PlacementRequestCandidateElement(TestBuildingIds.PowerPole, new int2(1), cell);
        var preview = new List<BuildingToolPreviewItem>();
        GameWorldSnapshot savedAgain = null;
        using var source = BakedV2WorldTestUtility.CreateWorld("Inactive placement source");
        yield return BakedV2WorldTestUtility.WaitForPrefabs(source);
        BakedV2WorldTestUtility.StartSimulation(source);
        BakedV2WorldTestUtility.Tick(source);
        var manager = source.EntityManager;
        Assert.IsTrue(BuildingToolWorld.Preview(manager, new[] { candidate }, preview));
        BakedV2WorldTestUtility.SpawnBuilding(manager, TestBuildingIds.PowerPole, cell, DirectionEnum.Up);
        BakedV2WorldTestUtility.Tick(source);
        var pole = BakedV2WorldTestUtility.At<BuildingIdentity>(manager, cell);
        Assert.AreNotEqual(Entity.Null, pole);
        manager.SetEnabled(pole, false);
        BakedV2WorldTestUtility.Tick(source);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.IsTrue(snapshot.Buildings.Single(row => row.BuildingTypeId == TestBuildingIds.PowerPole).Disabled);
        yield return BakedV2WorldTestUtility.VerifyRestoredWorld(source, snapshot, null, restored =>
        {
            var current = restored.EntityManager;
            bool allowed = BuildingToolWorld.Preview(current, new[] { candidate }, preview);
            var firstEnd = new PlacementRequestCandidateElement(11000016, new int2(1), cell);
            var entrance = new List<BuildingToolPreviewItem>();
            BuildingToolWorld.PreviewUndergroundEntrance(current, new[] { firstEnd }, entrance);
            Assert.AreEqual(PlacementValidationCode.BlockedByBuilding, entrance.Single().Validation.Code);
            BuildingPlacementRequestUtility.Submit(current,
                new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
            BakedV2WorldTestUtility.Tick(restored);
            using var sites = current.CreateEntityQuery(typeof(ConstructionSite));
            Assert.AreEqual(0, sites.CalculateEntityCount(), "같은 칸에 현장이 생성됐습니다.");
            Assert.IsFalse(allowed);
            Assert.AreEqual(PlacementValidationCode.BlockedByBuilding, preview.Single().Validation.Code);
            savedAgain = GameWorldCapture.Capture(current);
        });
        Assert.IsNotNull(savedAgain);
        using var next = BakedV2WorldTestUtility.CreateWorld("Inactive placement second load");
        yield return BakedV2WorldTestUtility.VerifyRestoredWorld(next, savedAgain, null, restored =>
        {
            Assert.IsFalse(BuildingToolWorld.Preview(restored.EntityManager, new[] { candidate }, preview));
            var latest = GameWorldCapture.Capture(restored.EntityManager);
            Assert.IsTrue(latest.Buildings.Single(row => row.BuildingTypeId == TestBuildingIds.PowerPole).Disabled);
        });
    }

    [UnityTest]
    public IEnumerator CaptureRejectsAnOccupiedCellEvenWhenTheOverlappingBuildingIsDisabled()
    {
        using var source = BakedV2WorldTestUtility.CreateWorld("Save footprint checks");
        yield return BakedV2WorldTestUtility.WaitForPrefabs(source);
        BakedV2WorldTestUtility.StartSimulation(source);
        BakedV2WorldTestUtility.Tick(source, 0.1f);
        var manager = source.EntityManager;
        var main = BakedV2WorldTestUtility.ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var size = manager.GetComponentData<BuildingFootprint>(main).Size;
        var origin = manager.GetComponentData<GridPosition>(main).Value;
        var overlay = manager.CreateEntity(typeof(BuildingIdentity), typeof(GridPosition),
            typeof(PlacementStamp), typeof(BuildingFootprint), typeof(Disabled));
        manager.SetComponentData(overlay, new BuildingIdentity { BuildingId = TestBuildingIds.PowerPole });
        manager.SetComponentData(overlay, new GridPosition { Value = origin + size - 1 });
        manager.SetComponentData(overlay, new BuildingFootprint(1, 1));
        string error = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager)).Message;
        StringAssert.Contains("겹치는", error);
        Assert.IsTrue(manager.HasComponent<Disabled>(overlay));
        manager.DestroyEntity(overlay);
        Assert.IsNotNull(GameWorldCapture.Capture(manager));
    }

    [UnityTest]
    public IEnumerator SimultaneousCompletions_RestoreNextCommandAndInputHoldOnlyOnce()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        try
        {
            using var source = CreateWorld("Pending construction recipes");
            yield return WaitForPrefabs(source);
            StartSimulation(source);
            var manager = source.EntityManager;
            var cells = new[] { new int2(50, 50), new int2(54, 50) };
            int[] recipes = { 13000001, 0 };
            var candidates = cells.Select((cell, i) =>
                new PlacementRequestCandidateElement(TestBuildingIds.Crafter, new int2(2), cell, DirectionEnum.Up)
                {
                    Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = recipes[i] }
                }).ToArray();
            BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), candidates);
            Tick(source);
            foreach (var cell in cells)
            {
                var site = At<ConstructionSite>(manager, cell);
                var requirements = manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
                for (int index = 0; index < requirements.Length; index++)
                {
                    var row = requirements[index];
                    row.DeliveredQuantity = row.RequiredQuantity;
                    requirements[index] = row;
                }
            }
            var simulation = source.GetExistingSystemManaged<GameSimulationGroup>();
            GameWorldSnapshot snapshot = null;
            void Capture(EntityManager current) => snapshot = GameWorldCapture.Capture(current);
            simulation.TickCompleted += Capture;
            try
            {
                Tick(source);
            }
            finally
            {
                simulation.TickCompleted -= Capture;
            }
            CollectionAssert.AreEquivalent(recipes, snapshot.CompletionRecipes.Select(row => row.RecipeId));
            var slot = new GameSaveSlot(root);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
            Assert.AreEqual(19, read.SchemaVersion);
            Assert.IsNull(read.Packs);

            void VerifyFirstCommands(World world)
            {
                var restored = world.EntityManager;
                var targets = cells.Select(cell => At<CrafterState>(restored, cell)).ToArray();
                foreach (var target in targets)
                {
                    Assert.AreEqual(0, restored.GetComponentData<CrafterState>(target).SelectedRecipeId);
                    Assert.IsFalse(restored.HasComponent<CrafterRecipeInputHold>(target));
                }
                Assert.AreEqual(2, GameWorldCapture.Capture(restored).CompletionRecipes.Count);
                Tick(world);
                for (int i = 0; i < targets.Length; i++)
                {
                    Assert.AreEqual(recipes[i], restored.GetComponentData<CrafterState>(targets[i]).SelectedRecipeId);
                    Assert.IsTrue(restored.HasComponent<CrafterRecipeInputHold>(targets[i]));
                }
                Assert.IsEmpty(GameWorldCapture.Capture(restored).CompletionRecipes);
                Tick(world);
                Assert.IsFalse(targets.Any(target => restored.HasComponent<CrafterRecipeInputHold>(target)));
            }
            yield return VerifyRestoredWorld(source, read.Snapshot, mods, VerifyFirstCommands);
            VerifyFirstCommands(source);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
            Assert.AreEqual(15, slot.ReadWorldAsync().GetAwaiter().GetResult().SchemaVersion);

            var target = At<CrafterState>(manager, cells[0]);
            var request = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
            foreach (var origin in new[] { CrafterRecipeRequestSourceEnum.Direct, CrafterRecipeRequestSourceEnum.BuildingSettings })
            {
                manager.SetComponentData(request, new ChangeCrafterRecipeRequest(target, 0, origin));
                Assert.Throws<InvalidOperationException>(() => GameWorldCapture.Capture(manager));
            }
            var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
            var first = read.Snapshot.CompletionRecipes[0];
            var marked = snapshot.DroneLogistics.Entities.SingleOrDefault(row => row.Id == first.BuildingId);
            if (marked == null)
            {
                marked = new SavedDroneEntity { Kind = SavedDroneKindEnum.Building, Id = first.BuildingId };
                snapshot.DroneLogistics.Entities.Add(marked);
            }
            marked.Fields.Add(typeof(PendingBuildingDemolition), new PendingBuildingDemolition());
            using (var candidate = new GameLoadWorldPreparation(scene, mods))
            {
                yield return Prepare(candidate);
                var error = Assert.Throws<InvalidDataException>(() => candidate.RestoreSnapshot(snapshot));
                StringAssert.Contains("완공 레시피", error.Message);
            }
            foreach (var invalid in new[]
            {
                first,
                new SavedCompletionRecipe { BuildingId = snapshot.World.MainFacilityId, RecipeId = 0 },
                new SavedCompletionRecipe { BuildingId = read.Snapshot.CompletionRecipes[1].BuildingId, RecipeId = -1 }
            })
            {
                read.Snapshot.CompletionRecipes[1] = invalid;
                using var candidate = new GameLoadWorldPreparation(scene, mods);
                yield return Prepare(candidate);
                Assert.Throws<InvalidDataException>(() => candidate.RestoreSnapshot(read.Snapshot));
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [UnityTest]
    public IEnumerator CompletionWithUnownedFluid_IsRejectedBeforeFirstRecipeCommand()
    {
        using var source = CreateWorld("Recipe without published fluid inputs");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        var cell = new int2(50, 50);
        SpawnBuilding(manager, TestBuildingIds.Crafter, cell, DirectionEnum.Up);
        Tick(source);
        Entity target = At<CrafterState>(manager, cell);
        var command = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        manager.SetComponentData(command, new ChangeCrafterRecipeRequest(target, 13000001,
            CrafterRecipeRequestSourceEnum.Construction));
        var snapshot = GameWorldCapture.Capture(manager);
        string id = snapshot.CompletionRecipes.Single().BuildingId;
        var inventory = snapshot.Fluids.Buildings.Single(row => row.Id == id).Inventory;
        Assert.IsEmpty(inventory);
        var fluid = new FluidInventoryElement { FluidId = 16000001, Mode = FluidInventoryMode.Input, Amount = 1 };
        manager.GetBuffer<FluidInventoryElement>(target).Add(fluid);
        var capture = Assert.Throws<InvalidOperationException>(() => GameWorldCapture.Capture(manager));
        StringAssert.Contains("완공 레시피", capture.Message);
        Assert.AreEqual(1, manager.GetBuffer<FluidInventoryElement>(target)[0].Amount);

        inventory.Add(fluid);
        var copy = RoundTrip(snapshot);
        using var invalid = CreateWorld("Unowned fluid on pending recipe");
        yield return WaitForPrefabs(invalid);
        invalid.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(invalid, copy));
        StringAssert.Contains("완공 레시피", error.Message);
        Assert.AreEqual(1, manager.GetBuffer<FluidInventoryElement>(target)[0].Amount);
        Assert.IsTrue(manager.Exists(command));
    }

    private static GameWorldSnapshot RoundTrip(GameWorldSnapshot data)
    {
        using var bytes = new MemoryStream();
        GameWorldBinarySnapshot.Write(bytes, data, DateTimeOffset.UtcNow);
        bytes.Position = 0;
        return GameWorldBinarySnapshot.Read(bytes, out _, out _);
    }

    [UnityTest]
    public IEnumerator BakedWorld_SlotRestoresAndUnknownItemLeavesOriginalIntact() => CheckSlot(false);

    [UnityTest]
    public IEnumerator FoundryItemIsRegisteredAndAnotherUnknownItemLeavesOriginalIntact() => CheckSlot(true);

    private static IEnumerator CheckSlot(bool withFoundry)
    {
        string root = BakedV2WorldTestUtility.NewProfilePath();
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
