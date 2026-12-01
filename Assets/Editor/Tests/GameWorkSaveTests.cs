using PlanetMiner.Tests;
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;

public sealed partial class GameWorldSaveTests
{
    [UnityTest]
    public IEnumerator ActiveProductionResearchAndPartialConstructionResumeWithOriginalQuantities()
    {
        string path = Path.Combine(Path.GetTempPath(), "PlanetMinerProgressSave-" + Guid.NewGuid().ToString("N"));
        World previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World loaded = null;
        try
        {
            using var sourcePreparation = Prepare();
            yield return WaitUntilReady(sourcePreparation);
            World source = PreparedWorld(sourcePreparation);
            var manager = source.EntityManager;
            using (var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending)))
            {
                manager.DestroyEntity(gate.GetSingletonEntity());
            }
            Invoke(sourcePreparation, "AdvanceInitialization");
            Tick(source);
            RemoveStartingDrones(manager);

            const int unlockedResearchId = 14000002;
            const int activeResearchId = 14000001;
            const int recipeId = 13000003;
            SeedResearch(manager, unlockedResearchId, activeResearchId);

            var crafterCell = new int2(4, 0);
            var minerCell = new int2(12, 12);
            var generatorCell = new int2(12, 4);
            var unusedGeneratorCell = new int2(10, 8);
            var labCell = new int2(0, 4);
            var siteCell = new int2(6, 9);
            SpawnBuilding(manager, TestBuildingIds.Crafter, crafterCell, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.Miner, minerCell, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.CoalGenerator, generatorCell, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.CoalGenerator, unusedGeneratorCell, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.ResearchBuilding, labCell, DirectionEnum.Up);
            SubmitStorageSite(manager, siteCell);
            Tick(source);

            Entity crafter = At<CrafterState>(manager, crafterCell);
            Entity changeRecipe = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
            manager.SetComponentData(changeRecipe, new ChangeCrafterRecipeRequest(crafter, recipeId));
            Tick(source);
            var craft = manager.GetComponentData<CrafterState>(crafter);
            Assert.AreEqual(recipeId, craft.SelectedRecipeId);
            craft.IsCraftingActive = true;
            craft.Status = CrafterStatusEnum.Crafting;
            craft.Progress = 1f;
            manager.SetComponentData(crafter, craft);
            var craftStorage = manager.GetBuffer<StorageSlotElement>(crafter);
            craftStorage[0] = new StorageSlotElement(ItemTypeEnum.Iron, 3);
            manager.GetBuffer<ProductSlotElement>(crafter).Add(new ProductSlotElement(0, ItemTypeEnum.Iron_Stick, 2));

            Entity miner = At<MinerState>(manager, minerCell);
            var mining = manager.GetComponentData<MinerState>(miner);
            mining.Progress = 1.75f;
            manager.SetComponentData(miner, mining);
            manager.SetComponentData(At<FuelEnergyState>(manager, generatorCell),
                new FuelEnergyState { RemainingEnergy = 2.5f, ActiveFuelCapacity = 600f });

            Entity lab = At<ResearchCycleState>(manager, labCell);
            Assert.IsTrue(manager.IsComponentEnabled<ResearchInputConfigured>(lab));
            int ironSlot = InputSlot(manager, lab, ItemTypeEnum.Iron);
            int excessSlot = InputSlot(manager, lab, ItemTypeEnum.Iron_Stick);
            var labStorage = manager.GetBuffer<StorageSlotElement>(lab);
            labStorage[ironSlot] = new StorageSlotElement(ItemTypeEnum.Iron, 1);
            labStorage[excessSlot] = new StorageSlotElement(ItemTypeEnum.Iron_Stick, 2);
            manager.SetComponentData(lab, new ResearchCycleState { ResearchId = activeResearchId, ElapsedTime = 1.5f });
            manager.GetBuffer<ResearchRecoveryElement>(lab).Add(new ResearchRecoveryElement
            {
                SlotIndex = excessSlot, ItemType = ItemTypeEnum.Iron_Stick, Quantity = 2
            });
            Entity site = At<ConstructionSite>(manager, siteCell);
            Assert.AreEqual("Site / Storage", manager.GetName(site));
            manager.SetComponentData(site, new Direction(DirectionEnum.Left));
            var requirements = manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
            var partial = requirements[0];
            Assert.Greater(partial.RequiredQuantity, 1);
            partial.DeliveredQuantity = 1;
            requirements[0] = partial;
            ulong supplySequence = FindSupplySequence(manager, site);

            var slot = new GameSaveSlot(path);
            var saving = WriteCurrentWorld(slot, manager);
            while (!saving.IsCompleted)
            {
                yield return null;
            }
            Assert.AreEqual(GameSaveStatusEnum.Success, saving.GetAwaiter().GetResult());
            var opening = ReadCurrentWorld(slot);
            while (!opening.IsCompleted)
            {
                yield return null;
            }
            object file = opening.GetAwaiter().GetResult();
            Type fileType = file.GetType();
            Assert.AreEqual(GameSaveStatusEnum.Success, fileType.GetField("Status").GetValue(file));
            object snapshot = fileType.GetField("Snapshot").GetValue(file);
            using var setup = Prepare();
            yield return WaitUntilReady(setup);
            loaded = (World)Invoke(setup, "RestoreAndActivate", snapshot, previous);

            var restored = loaded.EntityManager;
            Entity restoredCrafter = At<CrafterState>(restored, crafterCell);
            var restoredCraft = restored.GetComponentData<CrafterState>(restoredCrafter);
            Assert.IsTrue(restoredCraft.IsCraftingActive);
            Assert.AreEqual(1f, restoredCraft.Progress);
            Assert.AreEqual(recipeId, restoredCraft.SelectedRecipeId);
            Assert.AreEqual(2, restored.GetBuffer<ProductSlotElement>(restoredCrafter, true)[0].Quantity);
            Assert.AreEqual(1.75f, restored.GetComponentData<MinerState>(At<MinerState>(restored, minerCell)).Progress);
            var fuel = restored.GetComponentData<FuelEnergyState>(At<FuelEnergyState>(restored, generatorCell));
            Assert.AreEqual(2.5f, fuel.RemainingEnergy);
            Assert.AreEqual(600f, fuel.ActiveFuelCapacity);
            var unusedFuel = restored.GetComponentData<FuelEnergyState>(At<FuelEnergyState>(restored, unusedGeneratorCell));
            Assert.AreEqual(0f, unusedFuel.RemainingEnergy);
            Assert.AreEqual(0f, unusedFuel.ActiveFuelCapacity);
            Entity restoredLab = At<ResearchCycleState>(restored, labCell);
            Assert.AreEqual(1.5f, restored.GetComponentData<ResearchCycleState>(restoredLab).ElapsedTime);
            Assert.AreEqual(2, restored.GetBuffer<ResearchRecoveryElement>(restoredLab, true)[0].Quantity);
            AssertResearchProgress(restored, unlockedResearchId, activeResearchId);
            Entity restoredSite = At<ConstructionSite>(restored, siteCell);
            Assert.AreEqual("Site / Storage", restored.GetName(restoredSite));
            Assert.AreEqual(DirectionEnum.Left, restored.GetComponentData<Direction>(restoredSite).dir);
            Assert.IsFalse(restored.GetComponentData<PlannedBuildingSettings>(restoredSite).Filter.IsItemAllowed(ItemTypeEnum.Coal));
            var delivery = restored.GetBuffer<ConstructionMaterialRequirementElement>(restoredSite, true)[0];
            Assert.AreEqual(partial.RequiredQuantity, delivery.RequiredQuantity);
            Assert.AreEqual(1, delivery.DeliveredQuantity);
            Assert.AreEqual(0, delivery.ReservedQuantity);
            Assert.AreEqual(supplySequence, FindSupplySequence(restored, restoredSite));

            loaded.GetExistingSystemManaged<InitializationSystemGroup>().Update();
            Tick(loaded);
            Assert.AreEqual(3, restored.GetBuffer<StorageSlotElement>(restoredCrafter, true)[0].Quantity);
            Assert.AreEqual(3, restored.GetBuffer<ProductSlotElement>(restoredCrafter, true)[0].Quantity);
            Assert.AreEqual(1, restored.GetBuffer<StorageSlotElement>(restoredLab, true)[ironSlot].Quantity);
            delivery = restored.GetBuffer<ConstructionMaterialRequirementElement>(restoredSite, true)[0];
            Assert.AreEqual(1, delivery.DeliveredQuantity);
            Assert.IsFalse(SimulationFailureUtility.HasFatalError(restored));
            Assert.AreEqual(0, loaded.GetExistingSystemManaged<WorldInvariantValidationSystem>().TotalViolationCount);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            loaded?.Dispose();
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    [TestCase(1)]
    [TestCase(2)]
    public void PreviousFormatWithoutDroneGraphRemainsReadable(int version)
    {
        string path = Path.Combine(Path.GetTempPath(), "PlanetMinerLegacySave-" + Guid.NewGuid().ToString("N"));
        try
        {
            var document = new JObject
            {
                ["world"] = new JObject
                {
                    ["seed"] = 42, ["generatedChunks"] = new JArray(), ["pendingChunks"] = new JArray(),
                    ["resourceNodes"] = new JArray(), ["mainFacilityId"] = "main", ["placementTick"] = 1,
                    ["nextPlacementReceipt"] = 1, ["nextDroneTaskSequence"] = 1
                },
                ["buildings"] = new JArray(),
                ["worldItems"] = new JArray()
            };
            document["formatVersion"] = version;
            document["contentVersion"] = GameSaveSlot.ContentVersion;
            document["worldGeneratorVersion"] = GameSaveSlot.WorldGeneratorVersion;
            document["savedAtUtc"] = "2026-11-01T00:00:00Z";
            if (version == 2)
            {
                document["research"] = new JObject { ["activeResearchId"] = 0, ["progress"] = new JArray() };
                document["constructionSites"] = new JArray();
                document["passiveDroneTasks"] = new JArray();
            }
            Directory.CreateDirectory(Path.Combine(path, "Saves"));
            string file = Path.Combine(path, "Saves", "slot-01.json");
            File.WriteAllText(file, document.ToString());
            var result = LegacyGameSaveFile.Read(file);
            Assert.AreEqual(GameSaveStatusEnum.Success, result.Status);
            Assert.AreEqual(version == 1, result.Snapshot.IsLegacyFormat);
        }
        finally
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    private static Task<GameSaveStatusEnum> WriteCurrentWorld(GameSaveSlot slot, EntityManager manager)
    {
        object snapshot = Runtime.GetType("GameWorldCapture", true).GetMethod("Capture").Invoke(null, new object[] { manager });
        var write = typeof(GameSaveSlot).GetMethod("WriteAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        return (Task<GameSaveStatusEnum>)write.Invoke(slot, new[] { snapshot });
    }

    private static async Task<object> ReadCurrentWorld(GameSaveSlot slot)
    {
        var read = (Task)typeof(GameSaveSlot).GetMethod("ReadWorldAsync", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(slot, null);
        await read;
        return read.GetType().GetProperty("Result").GetValue(read);
    }

    private static void RemoveStartingDrones(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(GameBootstrapState));
        var storage = manager.GetBuffer<StorageSlotElement>(query.GetSingleton<GameBootstrapState>().MainFacility);
        for (int slot = 0; slot < storage.Length; slot++)
        {
            if (storage[slot].ItemType == ItemTypeEnum.Drone)
            {
                storage[slot] = default;
            }
        }
    }

    private static void SeedResearch(EntityManager manager, int unlockedId, int activeId)
    {
        using var query = manager.CreateEntityQuery(typeof(ResearchRegistry));
        Entity registry = query.GetSingletonEntity();
        var progress = manager.GetBuffer<ResearchProgressElement>(registry);
        for (int index = 0; index < progress.Length; index++)
        {
            var entry = progress[index];
            if (entry.ResearchId == unlockedId)
            {
                entry.Progress = 105d;
                entry.IsCompleted = true;
                progress[index] = entry;
            }
        }
        manager.SetComponentData(registry, new ResearchState { ActiveResearchId = activeId });
        ResearchRewardUtility.InitializeFromProgress(manager, registry);
    }

    private static void AssertResearchProgress(EntityManager manager, int unlockedId, int activeId)
    {
        using var query = manager.CreateEntityQuery(typeof(ResearchRegistry));
        Entity registry = query.GetSingletonEntity();
        Assert.AreEqual(activeId, manager.GetComponentData<ResearchState>(registry).ActiveResearchId);
        foreach (var entry in manager.GetBuffer<ResearchProgressElement>(registry, true))
        {
            if (entry.ResearchId == unlockedId)
            {
                Assert.AreEqual(105d, entry.Progress);
                Assert.IsTrue(entry.IsCompleted);
                return;
            }
        }
        Assert.Fail("Missing saved research progress");
    }

    private static int InputSlot(EntityManager manager, Entity research, ItemTypeEnum type)
    {
        var slots = manager.GetBuffer<BuildingInputSlotElement>(research, true);
        for (int index = 0; index < slots.Length; index++)
        {
            if (slots[index].ItemType == type)
            {
                return index;
            }
        }
        throw new InvalidOperationException("Research material slot missing");
    }

    private static void SubmitStorageSite(EntityManager manager, int2 cell)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig));
        foreach (var config in manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true))
        {
            if (!config.ItemStorage.FilterEditable)
            {
                continue;
            }
            var filter = new StorageFilter(StorageFilterMode.Blacklist);
            filter.Mask.Set((byte)ItemTypeEnum.Coal, true);
            var candidate = new PlacementRequestCandidateElement(config.BuildingId, config.Footprint, cell)
            {
                Settings = new PlannedBuildingSettings { HasStorageFilter = true, Filter = filter }
            };
            BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(), new[] { candidate });
            return;
        }
        Assert.Fail("Storage construction definition missing");
    }

    private static ulong FindSupplySequence(EntityManager manager, Entity site)
    {
        using var query = manager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var tasks = query.ToComponentDataArray<DroneLogisticsTask>(Unity.Collections.Allocator.Temp);
        foreach (var task in tasks)
        {
            if (task.Target == site && task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
            {
                return task.CreationSequence;
            }
        }
        throw new InvalidOperationException("Construction supply task missing");
    }
}
