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
    [UnityTest]
    public IEnumerator DefaultBuildingFluidRolesMatchTheSaveContentVersion()
    {
        const string version = "v2-dev-1";
        Assert.AreEqual(version, GameSaveSlot.ContentVersion, "현재 콘텐츠 버전에 맞춰 기본 건물 유체 역할 기준표를 갱신하세요.");
        var expected = new Dictionary<int, FluidBuildingRole>
        {
            [11000001] = FluidBuildingRole.None,
            [11000002] = FluidBuildingRole.None,
            [11000003] = FluidBuildingRole.Crafter,
            [11000004] = FluidBuildingRole.None,
            [11000005] = FluidBuildingRole.None,
            [11000006] = FluidBuildingRole.None,
            [11000007] = FluidBuildingRole.None,
            [11000008] = FluidBuildingRole.None,
            [11000009] = FluidBuildingRole.None,
            [11000010] = FluidBuildingRole.None,
            [11000011] = FluidBuildingRole.None,
            [11000012] = FluidBuildingRole.Pipe,
            [11000013] = FluidBuildingRole.Pump,
            [11000014] = FluidBuildingRole.Tank,
            [11000015] = FluidBuildingRole.WaterIntake,
            [11000016] = FluidBuildingRole.None,
            [11000017] = FluidBuildingRole.Pipe
        };
        using var world = CreateWorld("Default building fluid roles");
        yield return WaitForPrefabs(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var published = new Dictionary<int, FluidBuildingRole>();
        foreach (var building in manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true))
            published.Add(building.BuildingId, building.Fluid.Role);

        foreach (var entry in expected)
        {
            string instruction = $"기본 건물 {entry.Key}가 사라지거나 유체 역할이 바뀌면 GameSaveSlot.ContentVersion을 올리고 기준표를 갱신하세요.";
            Assert.IsTrue(published.TryGetValue(entry.Key, out var role), instruction);
            Assert.AreEqual(entry.Value, role, instruction);
        }
        foreach (var entry in published)
            Assert.IsTrue(expected.ContainsKey(entry.Key), $"새 건물 {entry.Key}의 유체 역할 {entry.Value}을 기준표에 추가하세요.");
    }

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
    public IEnumerator ResearchRestoreKeepsConfiguredStockAndDefersNewSlotsUntilPreparation()
    {
        using var source = CreateWorld("Research input restoration");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        Tick(source);
        var manager = source.EntityManager;
        var first = new int2(6, 3);
        var second = new int2(6, -4);
        SpawnBuilding(manager, TestBuildingIds.ResearchBuilding, first, DirectionEnum.Up);
        Tick(source);
        SpawnBuilding(manager, TestBuildingIds.ResearchBuilding, second, DirectionEnum.Up);
        Tick(source);
        Entity ready = At<ResearchCycleState>(manager, first);
        var layout = manager.GetBuffer<BuildingInputSlotElement>(ready, true);
        int count = layout.Length;
        Assert.Greater(count, 0);
        var type = layout[0].ItemType;
        InventoryTestUtility.Add(manager, ready, type);
        var snapshot = RoundTrip(GameWorldCapture.Capture(manager));

        yield return VerifyRestoredWorld(source, snapshot, null, restored =>
        {
            var current = restored.EntityManager;
            Entity configured = At<ResearchCycleState>(current, first);
            Entity pending = At<ResearchCycleState>(current, second);
            Assert.IsTrue(current.IsComponentEnabled<ResearchInputConfigured>(configured));
            Assert.IsFalse(current.IsComponentEnabled<ResearchInputConfigured>(pending));
            Assert.AreEqual(0, current.GetBuffer<StorageSlotElement>(pending).Length);
            Assert.AreEqual(1, InventoryTestUtility.Count(current, configured, type));
            Tick(restored);
            Assert.IsTrue(current.IsComponentEnabled<ResearchInputConfigured>(pending));
            Assert.AreEqual(count, current.GetBuffer<StorageSlotElement>(pending).Length);
            Assert.IsTrue(current.GetComponentData<StorageFilter>(pending).IsItemAllowed(type));
            InventoryTestUtility.Add(current, pending, type);
            Tick(restored);
            Assert.AreEqual(1, InventoryTestUtility.Count(current, pending, type));
            Assert.AreEqual(1, InventoryTestUtility.Count(current, configured, type));
        });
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

            // 완공 요청과 순번을 함께 기록해도 섹션 9가 보존된다. 레시피 범위는 후보 World가 검사한다.
            var combined = RoundTrip(snapshot);
            combined.Buildings.First(row => row.Production?.Crafting != null).Production.Crafting.NextOutputSlot = 1;
            var combinedRead = RoundTrip(combined);
            CollectionAssert.AreEquivalent(recipes, combinedRead.CompletionRecipes.Select(row => row.RecipeId));
            Assert.AreEqual(1, combinedRead.Buildings.Count(row => row.Production?.Crafting?.NextOutputSlot == 1));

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
    public IEnumerator StoredDepartures_RequireSourceStockUntilSuccessfulActivation()
    {
        using var source = CreateWorld("Stored departures");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        DroneStationWorldTests.StartRelocation(source, cell, false);
        TickUntil(source, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        var snapshot = GameWorldCapture.Capture(manager);
        var row = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
        Assert.IsTrue(row.TryGet(out List<DroneStationRelocationMemberElement> members));
        var member = members[0];
        Assert.AreEqual(Entity.Null, member.Request);
        Assert.AreNotEqual(member.SourceSlotIndex, members[1].SourceSlotIndex);
        member.SourceSlotIndex = members[1].SourceSlotIndex;
        members[0] = member;
        using (var invalid = CreateWorld("Two departures for a single drone"))
        {
            yield return WaitForPrefabs(invalid);
            invalid.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
            var copy = RoundTrip(snapshot);
            var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(invalid, copy));
            StringAssert.Contains("전용 슬롯 재고", error.Message);
        }

        Tick(source);
        var activated = GameWorldCapture.Capture(manager);
        Assert.AreEqual(2, activated.DroneLogistics.Entities.Count(r => r.TryGet<DroneStationResult>(out var result) &&
            result.Operation == DroneStationOperation.ActivateStored && result.Status == DroneStationRequestStatus.Applied));
        using var valid = CreateWorld("Stock already withdrawn");
        yield return WaitForPrefabs(valid);
        GameWorldRestore.Apply(valid, RoundTrip(activated));
        GameDroneSaveValidation.Validate(valid.EntityManager);
        AssertWorldIsValid(source);
    }

    [UnityTest]
    public IEnumerator DockReceipt_MustMatchThePublishedDockBeforeTheNextDecision()
    {
        using var source = CreateWorld("Pending relocation dock result");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        var task = DroneStationWorldTests.StartRelocation(source, cell, false);
        TickUntil(source, () =>
        {
            var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
            return !roster.IsEmpty && manager.HasComponent<DroneStationResult>(roster[0].Request) &&
                manager.GetComponentData<DroneStationResult>(roster[0].Request).Operation == DroneStationOperation.Dock;
        });
        var snapshot = GameWorldCapture.Capture(manager);
        var receipt = snapshot.DroneLogistics.Entities.First(r => r.Has<DroneStationRelocationRequest>() &&
            r.TryGet<DroneStationResult>(out var result) && result.Operation == DroneStationOperation.Dock);
        Assert.IsTrue(receipt.TryGet(out DroneStationResult dock));
        Assert.AreEqual(DroneStationRequestStatus.Applied, dock.Status);
        dock.Status = DroneStationRequestStatus.Rejected;
        receipt.Fields[typeof(DroneStationResult)] = dock;
        var copy = RoundTrip(snapshot);
        using var invalid = CreateWorld("Rejected dock with actual occupancy");
        yield return WaitForPrefabs(invalid);
        invalid.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(invalid, copy));
        StringAssert.Contains("이관 요청", error.Message);
        AssertWorldIsValid(source);
    }

    [UnityTest]
    public IEnumerator StoreReceipts_RequireEnoughStockAndALiveWorkerForRejectedRequests()
    {
        using var source = CreateWorld("Stored relocation receipts");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        DroneStationWorldTests.StartRelocation(source, cell, true);
        TickUntil(source, () => CountCargoTypeInStorage(manager, main, ItemIndex.Drone) > 0);
        var snapshot = GameWorldCapture.Capture(manager);
        var receipts = snapshot.DroneLogistics.Entities.Where(row => row.Has<DroneStationRelocationRequest>() &&
            row.TryGet<DroneStationResult>(out var result) && result.Operation == DroneStationOperation.Store &&
            result.Status == DroneStationRequestStatus.Applied).ToArray();
        Assert.AreEqual(2, receipts.Length);
        Assert.IsTrue(receipts[0].TryGet(out DroneStationResult first));
        Assert.IsTrue(receipts[1].TryGet(out DroneStationResult second));
        Assert.AreEqual(first.Station, second.Station);
        Assert.AreEqual(first.SlotIndex, second.SlotIndex);
        var slot = snapshot.Buildings.Single(row => row.Id == snapshot.World.MainFacilityId)
            .Storage.Slots.Single(row => row.Slot == first.SlotIndex);
        Assert.AreEqual(2, slot.Quantity);

        using (var valid = CreateWorld("Two stores in one slot"))
        {
            yield return WaitForPrefabs(valid);
            GameWorldRestore.Apply(valid, RoundTrip(snapshot));
            GameDroneSaveValidation.Validate(valid.EntityManager);
        }
        foreach (bool changeStatus in new[] { false, true })
        {
            slot.Quantity = changeStatus ? 2 : 1;
            first.Status = changeStatus ? DroneStationRequestStatus.Rejected : DroneStationRequestStatus.Applied;
            receipts[0].Fields[typeof(DroneStationResult)] = first;
            var copy = RoundTrip(snapshot);
            using var invalid = CreateWorld("Inconsistent store receipts");
            yield return WaitForPrefabs(invalid);
            invalid.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
            var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(invalid, copy));
            StringAssert.Contains(changeStatus ? "이관 요청" : "전용 슬롯 재고", error.Message);
        }
        Assert.AreEqual(2, CountCargoTypeInStorage(manager, main, ItemIndex.Drone));
        AssertWorldIsValid(source);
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

    [UnityTest]
    public IEnumerator CursorSectionRequiresUniqueExistingCraftersAndAValidRecipeRange()
    {
        using var world = CreateWorld("Output cursors");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        SpawnBuilding(manager, TestBuildingIds.Crafter, new int2(50, 50), DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.Crafter, new int2(54, 50), DirectionEnum.Up);
        Tick(world);
        var snapshot = GameWorldCapture.Capture(manager);
        var machines = snapshot.Buildings.Where(b => b.Production?.Crafting != null).ToArray();
        Assert.AreEqual(2, machines.Length);
        foreach (var machine in machines) machine.Production.Crafting.NextOutputSlot = 1;
        using var bytes = new MemoryStream();
        GameWorldBinarySnapshot.Write(bytes, snapshot, DateTimeOffset.UtcNow);
        bytes.Position = 0;
        var disk = GameWorldBinarySnapshot.Read(bytes, out _, out var version);
        Assert.AreEqual(20, version);
        Assert.AreEqual(2, disk.Buildings.Count(b => b.Production?.Crafting?.NextOutputSlot == 1));

        // 마지막 섹션의 개수와 두 레코드를 같은 길이의 잘못된 값으로 교체한다.
        int lastSlotOffset = (int)bytes.Length - sizeof(int);
        int idBytes = System.Text.Encoding.UTF8.GetByteCount(machines[1].Id);
        int firstSlotOffset = lastSlotOffset - idBytes - 2 * sizeof(int);
        int countOffset = firstSlotOffset - System.Text.Encoding.UTF8.GetByteCount(machines[0].Id) - 2 * sizeof(int);
        void Reject(int offset, byte[] replacement)
        {
            byte[] invalid = bytes.ToArray();
            replacement.CopyTo(invalid, offset);
            using var stream = new MemoryStream(invalid);
            Assert.Throws<InvalidDataException>(() => GameWorldBinarySnapshot.Read(stream, out _, out _));
        }
        Reject(countOffset, BitConverter.GetBytes(0));
        Reject(lastSlotOffset, BitConverter.GetBytes(0));
        Reject(lastSlotOffset, BitConverter.GetBytes(-1));
        Reject(lastSlotOffset - idBytes, System.Text.Encoding.UTF8.GetBytes(new string('x', idBytes)));
        Reject(lastSlotOffset - idBytes, System.Text.Encoding.UTF8.GetBytes(machines[0].Id));

        var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        using var candidate = new GameLoadWorldPreparation(scene);
        yield return Prepare(candidate);
        var error = Assert.Throws<InvalidDataException>(() => candidate.RestoreSnapshot(disk));
        StringAssert.Contains("출고 순번", error.Message);
        AssertWorldIsValid(world);
    }

    private static GameWorldSnapshot RoundTrip(GameWorldSnapshot data)
    {
        using var bytes = new MemoryStream();
        GameWorldBinarySnapshot.Write(bytes, data, DateTimeOffset.UtcNow);
        bytes.Position = 0;
        return GameWorldBinarySnapshot.Read(bytes, out _, out _);
    }

    [UnityTest]
    public IEnumerator FluidRestore_RejectsMissingBuildingOrNetworkBeforePublishingEmptyStorage()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        try
        {
            using var source = CreateWorld("Fluid snapshot coverage");
            yield return WaitForPrefabs(source);
            StartSimulation(source);
            var manager = source.EntityManager;
            var cell = new int2(50, 50);
            SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
            SpawnBuilding(manager, 11000012, cell + new int2(1, 0), DirectionEnum.Up);
            SpawnBuilding(manager, 11000012, cell + new int2(10, 0), DirectionEnum.Up);
            Tick(source);
            var pipe = At<FluidBuilding>(manager, cell);
            var network = ReadFluidNetwork(manager, pipe);
            network.FluidId = 16000001;
            network.Amount = 1.25;
            var slot = new GameSaveSlot(root);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
            var valid = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, valid.Status);
            Assert.AreEqual(2, valid.Snapshot.Fluids.Networks.Count);
            yield return VerifyRestoredWorld(source, valid.Snapshot, mods, restored =>
            {
                var em = restored.EntityManager;
                Assert.AreEqual(1.25, ReadFluidNetwork(em, At<FluidBuilding>(em, cell)).Amount);
                Assert.AreEqual(0, ReadFluidNetwork(em, At<FluidBuilding>(em, cell + new int2(10, 0))).Amount);
            });
            var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
            foreach (var remove in new Action<GameWorldSnapshot>[]
            {
                data => data.Fluids = null,
                data => data.Fluids.Buildings.RemoveAt(0),
                data => data.Fluids.Networks.Clear(),
                data => data.Fluids.Networks.Single(row => row.Amount > 0).Members.RemoveAt(0),
                data => data.Fluids.Networks.RemoveAll(row => row.Amount == 0),
                data => data.Fluids.Buildings[1] = data.Fluids.Buildings[0]
            })
            {
                var copy = slot.ReadWorldAsync().GetAwaiter().GetResult().Snapshot;
                remove(copy);
                using var candidate = new GameLoadWorldPreparation(scene, mods);
                yield return Prepare(candidate);
                Assert.Throws<InvalidDataException>(() => candidate.RestoreSnapshot(copy));
                Assert.AreEqual(1.25, ReadFluidNetwork(manager, pipe).Amount);
            }
            network.Members.RemoveAt(0);
            Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [UnityTest]
    public IEnumerator InvalidStationSlot_IsRefusedAtCaptureAndBeforeDiagnosticValidation()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using var source = CreateWorld("Station claim source");
            yield return WaitForPrefabs(source);
            StartSimulation(source);
            var manager = source.EntityManager;
            var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            var valid = GameWorldCapture.Capture(manager);
            var invalid = new DroneStationReservedSlotElement { SlotIndex = int.MaxValue, MemberIndex = 0 };
            manager.GetBuffer<DroneStationReservedSlotElement>(main).Add(invalid);
            Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));
            manager.GetBuffer<DroneStationReservedSlotElement>(main).Clear();

            var building = valid.DroneLogistics.Entities.Single(row => row.Id == valid.World.MainFacilityId);
            Assert.IsTrue(building.TryGet(out List<DroneStationReservedSlotElement> reservations));
            reservations.Add(invalid);
            var slot = new GameSaveSlot(root);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(valid).GetAwaiter().GetResult());
            var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
            foreach (bool enabled in new[] { false, true })
            {
                using var candidate = CreateWorld("Station claim candidate");
                yield return WaitForPrefabs(candidate);
                var diagnostics = candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>();
                diagnostics.SetLogDirectory(root);
                diagnostics.Enabled = enabled;
                var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, read.Snapshot));
                StringAssert.Contains("슬롯 예약", error.Message);
                Assert.AreEqual(0, diagnostics.TotalViolationCount);
            }
            Assert.IsTrue(manager.GetBuffer<DroneStationReservedSlotElement>(main).IsEmpty);
            Assert.IsNotNull(GameWorldCapture.Capture(manager));
        }
        finally
        {
            Directory.Delete(root, true);
        }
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

    [UnityTest]
    public IEnumerator StationPreparation_CannotRestartOrCountUnconsumedStores([Values(false, true)] bool restart)
    {
        using var world = CreateWorld("Station preparation before result consumption");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        var task = DroneStationWorldTests.StartRelocation(world, cell, true);
        TickUntil(world, () => CountCargoTypeInStorage(manager, main, ItemIndex.Drone) == 2);
        var source = At<DroneStation>(manager, cell);
        var original = manager.GetComponentData<PreparingStationDemolition>(source);
        Assert.AreEqual(task, original.Task);
        Assert.IsTrue(original.Started);
        Assert.AreEqual(2, original.TotalCount);
        Assert.AreEqual(0, original.CompletedCount);
        var snapshot = GameWorldCapture.Capture(manager);
        var row = snapshot.DroneLogistics.Entities.Single(r => r.Has<PreparingStationDemolition>());
        Assert.IsTrue(row.TryGet(out PreparingStationDemolition saved));

        var changed = original;
        if (restart) changed.Started = saved.Started = false;
        else changed.CompletedCount = saved.CompletedCount = 1;
        manager.SetComponentData(source, changed);
        var captureError = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));
        StringAssert.Contains("이관 명부", captureError.Message);
        manager.SetComponentData(source, original);

        row.Fields[typeof(PreparingStationDemolition)] = saved;
        var copy = RoundTrip(snapshot);
        using var candidate = CreateWorld("Inconsistent preparation");
        yield return WaitForPrefabs(candidate);
        candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        var restoreError = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, copy));
        StringAssert.Contains("이관 명부", restoreError.Message);
        Tick(world);
        Assert.AreEqual(2, manager.GetComponentData<PreparingStationDemolition>(source).CompletedCount);
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator StationPreparation_RequiresEveryStoredDroneInTheFixedRoster()
    {
        using var world = CreateWorld("Origin with unlisted stock");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        var task = DroneStationWorldTests.StartRelocation(world, cell, false);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        int index = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true)[0].SourceSlotIndex;
        var snapshot = GameWorldCapture.Capture(manager);
        string source = snapshot.DroneLogistics.Entities.Single(row => row.Has<PreparingStationDemolition>()).Id;
        var slot = snapshot.Buildings.Single(row => row.Id == source).Storage.Slots.Single(row => row.Slot == index);
        Assert.AreEqual(1, slot.Quantity);
        slot.Quantity++;
        var copy = RoundTrip(snapshot);
        using var candidate = CreateWorld("Extra stock on a departing station");
        yield return WaitForPrefabs(candidate);
        candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, copy));
        StringAssert.Contains("출고 대기 수량", error.Message);
        Assert.AreEqual(2, CountCargoTypeInStorage(manager, At<DroneStation>(manager, cell), ItemIndex.Drone));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator CancelledStationPreparation_FinishedMembersDoNotCountAsStored()
    {
        using var world = CreateWorld("Cancelled awaiting departure");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        var task = DroneStationWorldTests.StartRelocation(world, cell, false);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        DroneTaskRequestUtility.SubmitCancel(manager, task);
        Tick(world);
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Cancelled, manager.GetComponentData<DroneLogisticsTask>(task).State);
        var source = At<DroneStation>(manager, cell);
        Assert.AreEqual(0, manager.GetComponentData<PreparingStationDemolition>(source).CompletedCount);
        var members = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
        Assert.AreEqual(2, members.Length);
        Assert.IsTrue(members[0].Finished && members[1].Finished);
        var copy = RoundTrip(GameWorldCapture.Capture(manager));
        using var candidate = CreateWorld("Cancelled relocation");
        yield return WaitForPrefabs(candidate);
        GameWorldRestore.Apply(candidate, copy);
        var restored = candidate.EntityManager;
        Assert.AreEqual(2, CountCargoTypeInStorage(restored, At<DroneStation>(restored, cell), ItemIndex.Drone));
        Assert.AreEqual(0, restored.GetBuffer<DroneStationReservedSlotElement>(
            ReadSingleton<GameBootstrapState>(restored).MainFacility).Length);
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator OrdinaryWithdrawal_CannotCreateAnUnownedRelocation()
    {
        using var world = CreateWorld("Ordinary withdrawal");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        int slot = manager.GetComponentData<Storage>(main).SlotCount - 1;
        InventoryTestUtility.Add(manager, main, ItemIndex.Drone, slot);
        var request = DroneStationRequestUtility.Submit(manager, Entity.Null, main, DroneStationOperation.ActivateStored, slot);
        var snapshot = GameWorldCapture.Capture(manager);
        var row = snapshot.DroneLogistics.Entities.Single(r => r.Has<DroneStationRequest>());
        Assert.IsTrue(row.TryGet(out DroneStationRequest saved));
        saved.RelocationTask = saved.Station;
        row.Fields[typeof(DroneStationRequest)] = saved;
        var copy = RoundTrip(snapshot);
        using var candidate = CreateWorld("Withdrawal with an unrelated task");
        yield return WaitForPrefabs(candidate);
        candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, copy));
        StringAssert.Contains("이관 작업", error.Message);
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, main, ItemIndex.Drone));
        Tick(world);
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(manager, request, out var result));
        Assert.AreEqual(DroneStationRequestStatus.Applied, result.Status);
        Assert.IsFalse(manager.HasComponent<DroneStationRelocation>(result.Drone));
        GameWorldCapture.Capture(manager);
    }

    [UnityTest]
    public IEnumerator StationDemolition_CannotRemainWithoutAnOwner([Values(false, true)] bool final)
    {
        using var world = CreateWorld("Station without a demolition task");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        SpawnBuilding(manager, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
        Tick(world);
        var station = At<DroneStation>(manager, cell);
        GameWorldCapture.Capture(manager);
        if (final) manager.AddComponent<PendingBuildingDemolition>(station);
        else manager.AddComponent<PreparingStationDemolition>(station);
        var error = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));
        StringAssert.Contains("철거", error.Message);
    }

    [UnityTest]
    public IEnumerator RelocationReceipt_HasOneOwnerAndAnEmptyWorker([Values("automatic", "origin", "cargo")] string change)
    {
        using var world = CreateWorld("Relocation receipt");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        DroneStationWorldTests.StartRelocation(world, cell, false);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        Tick(world);
        var snapshot = GameWorldCapture.Capture(manager);
        var receipt = snapshot.DroneLogistics.Entities.First(r => r.Has<DroneStationRelocationRequest>() &&
            r.TryGet<DroneStationResult>(out var result) && result.Operation == DroneStationOperation.ActivateStored &&
            result.Status == DroneStationRequestStatus.Applied);
        if (change == "automatic")
        {
            receipt.Fields.Add(typeof(DroneAutomaticStationRequest), new DroneAutomaticStationRequest());
        }
        else
        {
            var worker = snapshot.DroneLogistics.Entities.First(r => r.Has<DroneStationRelocation>());
            worker.Fields[typeof(DroneCargoState)] = new DroneCargoState
            {
                Origin = DroneCargoOriginEnum.Supply,
                ItemType = change == "cargo" ? ItemIndex.Iron : ItemIndex.None,
                Quantity = change == "cargo" ? 1 : 0
            };
        }
        var copy = RoundTrip(snapshot);
        using var candidate = CreateWorld("Conflicting relocation");
        yield return WaitForPrefabs(candidate);
        candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, copy));
        StringAssert.Contains("이관", error.Message);
        AssertWorldIsValid(world);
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
