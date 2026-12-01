using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;

namespace PlanetMiner.Tests
{
    /// <summary>EndSimulation과 동기화가 끝난 원본에서 배정/예약 합계와 공개 연결을 검증한다. 상태를 복구하지 않는다.</summary>
    public static class DronePublishedInvariantAssertions
    {
        public static void AssertValid(EntityManager manager)
        {
            using (var workers = manager.CreateEntityQuery(typeof(DroneWorker), typeof(DroneWorkerAssignment)))
            {
                using (var entities = workers.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity worker in entities)
                    {
                        Entity assignment = manager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
                        if (assignment == Entity.Null)
                        {
                            continue;
                        }

                        Assert.IsTrue(manager.HasComponent<DroneTaskAssignment>(assignment), "Worker has an orphan assignment");
                        Assert.AreEqual(worker, manager.GetComponentData<DroneTaskAssignment>(assignment).Worker);
                    }
                }
            }

            var transportTotals = new Dictionary<Entity, int>();
            using (var reservations = manager.CreateEntityQuery(typeof(DroneTransportReservation)))
            {
                using (var rows = reservations.ToComponentDataArray<DroneTransportReservation>(Allocator.Temp))
                {
                    foreach (var row in rows)
                    {
                        Assert.GreaterOrEqual(row.RemainingQuantity, 0);
                        if (row.RemainingQuantity == 0)
                        {
                            continue;
                        }

                        Assert.IsTrue(manager.HasComponent<DroneTransportProgress>(row.Task), "Unsettled transport lost its root");
                        Add(transportTotals, row.Task, row.RemainingQuantity);
                    }
                }
            }

            using (var pending = manager.CreateEntityQuery(typeof(DroneTransportPendingReservationElement)))
            {
                using (var owners = pending.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity owner in owners)
                    {
                        foreach (var row in manager.GetBuffer<DroneTransportPendingReservationElement>(owner, true))
                        {
                            if (!row.PublicationQueued && row.Reservation.RemainingQuantity > 0)
                            {
                                Add(transportTotals, row.Reservation.Task, row.Reservation.RemainingQuantity);
                            }
                        }
                    }
                }
            }

            using (var progress = manager.CreateEntityQuery(typeof(DroneTransportRequirement), typeof(DroneTransportProgress)))
            {
                using (var roots = progress.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity root in roots)
                    {
                        var value = manager.GetComponentData<DroneTransportProgress>(root);
                        Assert.GreaterOrEqual(value.DeliveredQuantity, 0);
                        Assert.GreaterOrEqual(value.ReservedQuantity, 0);
                        Assert.LessOrEqual(value.DeliveredQuantity + value.ReservedQuantity, manager.GetComponentData<DroneTransportRequirement>(root).Quantity);
                        transportTotals.TryGetValue(root, out int expected);
                        Assert.AreEqual(expected, value.ReservedQuantity, "Transport aggregate differs from live/pending claims");
                    }
                }
            }

            var siteTotals = new Dictionary<(Entity, ItemTypeEnum), int>();
            using (var reservations = manager.CreateEntityQuery(typeof(ConstructionSupplyReservation)))
            {
                using (var rows = reservations.ToComponentDataArray<ConstructionSupplyReservation>(Allocator.Temp))
                {
                    foreach (var row in rows)
                    {
                        Assert.GreaterOrEqual(row.RemainingQuantity, 0);
                        if (row.RemainingQuantity > 0)
                        {
                            Assert.IsTrue(manager.HasBuffer<ConstructionMaterialRequirementElement>(row.Site), "Unsettled site claim has no site");
                            Add(siteTotals, (row.Site, row.ItemType), row.RemainingQuantity);
                        }
                    }
                }
            }

            using (var pending = manager.CreateEntityQuery(typeof(DroneTaskPendingPublicationElement)))
            {
                using (var owners = pending.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity owner in owners)
                    {
                        foreach (var row in manager.GetBuffer<DroneTaskPendingPublicationElement>(owner, true))
                        {
                            if (!row.PublicationQueued && row.CommittedQuantity > 0)
                            {
                                Assert.IsTrue(manager.HasBuffer<ConstructionMaterialRequirementElement>(row.Candidate.Destination), "Unpublished site claim has no site");
                                Add(siteTotals, (row.Candidate.Destination, row.Candidate.ItemType), row.CommittedQuantity);
                            }
                        }
                    }
                }
            }

            using (var sites = manager.CreateEntityQuery(typeof(ConstructionSite), typeof(ConstructionMaterialRequirementElement)))
            {
                using (var entities = sites.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity site in entities)
                    {
                        var reservedByItem = new Dictionary<ItemTypeEnum, int>();
                        foreach (var requirement in manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true))
                        {
                            Add(reservedByItem, requirement.ItemType, requirement.ReservedQuantity);
                            Assert.GreaterOrEqual(requirement.ReservedQuantity, 0);
                            Assert.GreaterOrEqual(requirement.DeliveredQuantity, 0);
                            Assert.LessOrEqual(requirement.DeliveredQuantity + requirement.ReservedQuantity, requirement.RequiredQuantity);
                        }

                        // 같은 품목의 여러 요구 행은 개별 예약의 현장/품목 합계와 한 번만 대조한다.
                        foreach (var reserved in reservedByItem)
                        {
                            siteTotals.TryGetValue((site, reserved.Key), out int expected);
                            Assert.AreEqual(expected, reserved.Value, "Site aggregate differs from live/pending claims");
                        }
                    }
                }
            }

            using (var stations = manager.CreateEntityQuery(typeof(DroneStationReservedSlotElement)))
            using (var registry = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement)))
            {
                using (var entities = stations.ToEntityArray(Allocator.Temp))
                {
                    var reservedMembers = new HashSet<(Entity Task, int MemberIndex)>();
                    var itemDefinitions = manager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true);
                    foreach (Entity station in entities)
                    {
                        var reservedBySlot = new Dictionary<int, StorageSlotElement>();
                        foreach (var claim in manager.GetBuffer<DroneStationReservedSlotElement>(station, true))
                        {
                            var inventory = manager.GetBuffer<StorageSlotElement>(station, true);
                            Assert.That(claim.SlotIndex, Is.InRange(0, inventory.Length - 1));
                            var itemType = DroneDemolitionStorageUtility.ReservedType(claim);
                            int quantity = DroneDemolitionStorageUtility.ReservedQuantity(claim);
                            Assert.Greater(quantity, 0);
                            reservedBySlot.TryGetValue(claim.SlotIndex, out var reserved);
                            if (reserved.Quantity > 0)
                            {
                                Assert.AreEqual(reserved.ItemType, itemType, "A slot has claims for different item types");
                            }
                            reserved = new StorageSlotElement(itemType, reserved.Quantity + quantity);
                            reservedBySlot[claim.SlotIndex] = reserved;
                            int maxStack = ItemRegistry.GetMaxStack(itemDefinitions, itemType);
                            Assert.LessOrEqual(reserved.Quantity, InventorySlotUtility.FreeQuantity(inventory[claim.SlotIndex], itemType, maxStack),
                                "Slot reservations exceed the available stack space");
                            if (claim.TransportWorker != Entity.Null) continue;
                            Assert.IsTrue(reservedMembers.Add((claim.Task, claim.MemberIndex)), "Relocation member has more than one arrival claim");
                            Assert.IsTrue(manager.HasBuffer<DroneStationRelocationMemberElement>(claim.Task), "Arrival claim has no roster");
                            var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(claim.Task, true);
                            Assert.That(claim.MemberIndex, Is.InRange(0, roster.Length - 1));
                            var relocation = roster[claim.MemberIndex];
                            Assert.AreEqual(station, relocation.Destination);
                            Assert.AreEqual(claim.SlotIndex, relocation.SlotIndex);
                        }
                    }
                }
            }

            using (var networks = manager.CreateEntityQuery(typeof(DroneStationNetwork)))
            {
                using (var rows = networks.ToComponentDataArray<DroneStationNetwork>(Allocator.Temp))
                {
                    foreach (var row in rows)
                    {
                        if (row.RepresentativeStation != Entity.Null)
                        {
                            Assert.IsTrue(manager.HasComponent<DroneStation>(row.RepresentativeStation), "Network representative is stale");
                        }
                    }
                }
            }
        }

        private static void Add<TKey>(Dictionary<TKey, int> values, TKey key, int quantity)
        {
            values.TryGetValue(key, out int previous);
            values[key] = previous + quantity;
        }
    }
}
