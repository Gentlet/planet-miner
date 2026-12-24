using System;
using System.Collections;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Scenes;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;

namespace PlanetMiner.Tests
{
    internal static class BakedV2WorldTestUtility
    {
        internal static World CreateWorld(string name)
        {
            var sceneGuid = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
            Assert.IsTrue(sceneGuid.IsValid);
            var world = new World(name, WorldFlags.Game);
            try
            {
                world.EntityManager.CreateEntity(typeof(GameSessionStartPending));
                var systems = DefaultWorldInitialization.GetAllSystemTypeIndices(WorldSystemFilterFlags.Default);
                DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(world, systems);
                // 테스트에서는 실제 사용자의 Mods와 선택 파일을 읽는 자동 초기화를 사용하지 않는다.
                world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Enabled = false;
                SceneSystem.LoadSceneAsync(world.Unmanaged, sceneGuid);
                return world;
            }
            catch
            {
                world.Dispose();
                throw;
            }
        }

        internal static IEnumerator WaitForPrefabs(World world)
        {
            // 팩 테스트가 먼저 주입한 설정은 유지한다. 기본 테스트는 명시적으로 빈 모드 목록을 사용한다.
            var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
            if (catalog.Catalog == null)
            {
                catalog.Initialize(ContentCatalogLoader.ReadResource);
            }
            var initialization = world.GetExistingSystemManaged<InitializationSystemGroup>();
            using var ready = world.EntityManager.CreateEntityQuery(typeof(PrefabDatabaseReady));
            double deadline = Time.realtimeSinceStartupAsDouble + 45;
            while (ready.IsEmptyIgnoreFilter)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "The V2 prefab database was not ready.");
                initialization.Update();
                Assert.IsFalse(SimulationFailureUtility.HasFatalError(world.EntityManager));
                yield return null;
            }
        }

        // 실제 SubScene에서 후보를 활성화한다. 원본 World는 호출자가 유지한다.
        // 검사 중 예외가 나도 테스트 전 PlayerLoop와 기본 World를 복구하고 후보를 해제한다.
        internal static IEnumerator VerifyRestoredWorld(World source, GameWorldSnapshot snapshot, string mods, Action<World> verify)
        {
            var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
            using var candidate = new GameLoadWorldPreparation(scene, mods);
            double deadline = Time.realtimeSinceStartupAsDouble + 45;
            while (!candidate.IsReady)
            {
                candidate.AdvanceInitialization();
                Assert.IsFalse(candidate.HasFailed, candidate.ContentError);
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "복원 후보 World의 초기화 시간을 초과했습니다.");
                yield return null;
            }
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var previous = World.DefaultGameObjectInjectionWorld;
            World restored = null;
            try
            {
                World.DefaultGameObjectInjectionWorld = source;
                restored = candidate.RestoreAndActivate(snapshot, source);
                verify(restored);
                AssertWorldIsValid(restored);
            }
            finally
            {
                PlayerLoop.SetPlayerLoop(loop);
                World.DefaultGameObjectInjectionWorld = previous;
                restored?.Dispose();
            }
        }

        internal static void StartSimulation(World world)
        {
            var manager = world.EntityManager;
            using (var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending)))
            {
                manager.DestroyEntity(gate.GetSingletonEntity());
            }
            world.GetExistingSystemManaged<InitializationSystemGroup>().Update();
            Tick(world, 0.2f);
            RemoveStartingDrones(manager);
        }

        internal static void Tick(World world, float deltaTime = 0.05f)
        {
            world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + deltaTime, deltaTime));
            world.GetExistingSystemManaged<GameSimulationGroup>().Update();
            world.EntityManager.CompleteAllTrackedJobs();
        }

        internal static void TickUntil(World world, Func<bool> condition)
        {
            for (int tick = 0; tick < 180 && !condition(); tick++)
            {
                Tick(world, 0.2f);
            }
            Assert.IsTrue(condition(), "Expected simulation state was not reached.");
        }

        internal static Entity CreateLooseItem(World world, int2 cell, ItemIndex type)
        {
            var manager = world.EntityManager;
            using var query = manager.CreateEntityQuery(typeof(ItemPrefabDatabase), typeof(ItemPrefabElement));
            Assert.IsTrue(PrefabLookupUtility.TryGetItemPrefab(manager.GetBuffer<ItemPrefabElement>(query.GetSingletonEntity(), true), type, out Entity prefab));
            var end = world.GetExistingSystemManaged<EndBuildingEntityCommandBufferSystem>();
            var ecb = end.CreateCommandBuffer();
            ItemLifecycleUtility.SpawnPrefabItem(ref ecb, prefab, type, cell);
            end.Update();
            world.GetExistingSystemManaged<SynchronizationGroup>().Update();
            return At<ItemIdentity>(manager, cell);
        }

        internal static void CreateWorker(World world, float3 position)
        {
            var end = world.GetExistingSystemManaged<EndSimulationEntityCommandBufferSystem>();
            var ecb = end.CreateCommandBuffer();
            float maximum = ReadSingleton<DroneBatteryConfig>(world.EntityManager).MaximumCharge;
            Assert.IsTrue(DroneSpawnUtility.TrySpawnActiveDrone(world.EntityManager, ref ecb, position, maximum, out _, out string error), error);
            end.Update();
        }

        internal static int CountCargoTypeInStorage(EntityManager manager, Entity storage, ItemIndex item)
        {
            int count = 0;
            foreach (var slot in manager.GetBuffer<StorageSlotElement>(storage, true))
            {
                if (slot.ItemType == item)
                {
                    count += slot.Quantity;
                }
            }
            return count;
        }

        internal static FluidNetwork ReadFluidNetwork(EntityManager manager, Entity member)
        {
            using var config = manager.CreateEntityQuery(typeof(FluidConfig));
            var state = manager.GetComponentObject<FluidNetworkWorldState>(config.GetSingletonEntity());
            return state.Topology.NetworkByBuilding[member];
        }

        internal static T ReadSingleton<T>(EntityManager manager) where T : unmanaged, IComponentData
        {
            using var query = manager.CreateEntityQuery(typeof(T));
            return query.GetSingleton<T>();
        }

        internal static void AssertWorldIsValid(World world)
        {
            Assert.IsFalse(SimulationFailureUtility.HasFatalError(world.EntityManager));
            Assert.AreEqual(0, world.GetExistingSystemManaged<WorldInvariantValidationSystem>().TotalViolationCount);
        }

        internal static void SpawnBuilding(EntityManager manager, int type, int2 position, DirectionEnum direction)
        {
            using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
            foreach (var definition in manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true))
            {
                if (definition.BuildingId == type)
                {
                    BuildingPlacementRequestUtility.SubmitSpawn(manager, new SpawnBuildingRequest(definition.BuildingId, position, direction));
                    return;
                }
            }
            Assert.Fail("Building definition missing");
        }

        internal static void PlaceTunnel(EntityManager manager, int id, int2 start, int2 end)
        {
            var direction = new UndergroundSegment(start, end).Direction;
            var first = new PlacementRequestCandidateElement(id, new int2(1), start, direction)
                { IsEntrance = true, PartnerIndexPlusOne = 2 };
            var second = new PlacementRequestCandidateElement(id, new int2(1), end, direction) { PartnerIndexPlusOne = 1 };
            BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { first, second });
        }

        internal static void DeliverTunnelIron(EntityManager manager, int2 cell)
        {
            var materials = manager.GetBuffer<ConstructionMaterialRequirementElement>(At<ConstructionSite>(manager, cell));
            Assert.AreEqual(1, materials.Length);
            var iron = materials[0];
            Assert.AreEqual(ItemIndex.Iron, iron.ItemType);
            Assert.AreEqual(1, iron.RequiredQuantity);
            iron.DeliveredQuantity = 1;
            materials[0] = iron;
        }

        internal static void SpawnBeltItem(EntityManager manager, int2 position, float progress = 0.3f, DirectionEnum entry = DirectionEnum.Up)
        {
            using var itemDb = manager.CreateEntityQuery(typeof(ItemPrefabDatabase), typeof(ItemPrefabElement));
            Assert.IsTrue(PrefabLookupUtility.TryGetItemPrefab(manager.GetBuffer<ItemPrefabElement>(itemDb.GetSingletonEntity(), true),
                ItemIndex.Iron, out Entity prefab));
            var ecb = new EntityCommandBuffer(Allocator.Temp);
            try
            {
                Entity item = ItemLifecycleUtility.SpawnPrefabItem(ref ecb, prefab, ItemIndex.Iron, position);
                ecb.SetComponent(item, new BeltMovementState(progress, entry));
                ecb.AddComponent(item, new Direction(entry));
                ecb.SetComponentEnabled<BeltMovementState>(item, true);
                ecb.Playback(manager);
                using var pendingDetach = manager.CreateEntityQuery(typeof(PendingPrefabSceneDetach));
                RuntimePrefabLifecycleUtility.DetachSceneOwnership(manager, pendingDetach);
            }
            finally
            {
                ecb.Dispose();
            }
        }

        internal static Entity At<T>(EntityManager manager, int2 position) where T : unmanaged, IComponentData
        {
            using var query = manager.CreateEntityQuery(typeof(T), typeof(GridPosition));
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
            {
                if (manager.GetComponentData<GridPosition>(entity).Value.Equals(position))
                {
                    return entity;
                }
            }
            Assert.Fail("Missing " + typeof(T).Name + " at " + position);
            return Entity.Null;
        }

        private static void RemoveStartingDrones(EntityManager manager)
        {
            using var query = manager.CreateEntityQuery(typeof(GameBootstrapState));
            var storage = manager.GetBuffer<StorageSlotElement>(query.GetSingleton<GameBootstrapState>().MainFacility);
            for (int slot = 0; slot < storage.Length; slot++)
            {
                if (storage[slot].ItemType == ItemIndex.Drone)
                {
                    storage[slot] = default;
                }
            }
        }
    }
}
