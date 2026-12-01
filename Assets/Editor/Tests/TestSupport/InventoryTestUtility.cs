using System;
using Unity.Collections;
using Unity.Entities;

namespace PlanetMiner.Tests
{
    internal static class InventoryTestUtility
    {
        public static void Initialize(EntityManager manager, Entity owner)
        {
            if (!manager.HasComponent<Storage>(owner) || manager.HasBuffer<StorageSlotElement>(owner)) return;
            int size = manager.GetComponentData<Storage>(owner).SlotCount;
            manager.AddBuffer<StorageSlotElement>(owner).Resize(size, NativeArrayOptions.ClearMemory);
        }

        public static int Count(EntityManager manager, Entity owner, ItemTypeEnum type = ItemTypeEnum.None)
        {
            if (manager.HasComponent<DroneCargoState>(owner))
            {
                var cargo = manager.GetComponentData<DroneCargoState>(owner);
                return type == ItemTypeEnum.None || cargo.ItemType == type ? cargo.Quantity : 0;
            }
            if (manager.HasBuffer<StorageSlotElement>(owner))
            {
                int count = 0;
                foreach (var slot in manager.GetBuffer<StorageSlotElement>(owner, true))
                    if (type == ItemTypeEnum.None || slot.ItemType == type) count += slot.Quantity;
                return count;
            }
            if (manager.HasBuffer<ConstructionMaterialRequirementElement>(owner))
            {
                int count = 0;
                foreach (var row in manager.GetBuffer<ConstructionMaterialRequirementElement>(owner, true))
                    if (type == ItemTypeEnum.None || row.ItemType == type) count += row.DeliveredQuantity;
                return count;
            }
            return 0;
        }

        public static ItemTypeEnum[] Types(EntityManager manager, Entity owner)
        {
            var types = new System.Collections.Generic.List<ItemTypeEnum>();
            if (manager.HasComponent<DroneCargoState>(owner))
            {
                var cargo = manager.GetComponentData<DroneCargoState>(owner);
                for (int index = 0; index < cargo.Quantity; index++) types.Add(cargo.ItemType);
            }
            else if (manager.HasBuffer<StorageSlotElement>(owner))
            {
                foreach (var item in manager.GetBuffer<StorageSlotElement>(owner, true))
                    for (int index = 0; index < item.Quantity; index++) types.Add(item.ItemType);
            }
            else if (manager.HasBuffer<ConstructionMaterialRequirementElement>(owner))
            {
                foreach (var item in manager.GetBuffer<ConstructionMaterialRequirementElement>(owner, true))
                    for (int index = 0; index < item.DeliveredQuantity; index++) types.Add(item.ItemType);
            }
            return types.ToArray();
        }

        public static void Add(EntityManager manager, Entity owner, ItemTypeEnum type, int index = 0, int quantity = 1)
        {
            if (manager.HasComponent<DroneCargoState>(owner))
            {
                var cargo = manager.GetComponentData<DroneCargoState>(owner);
                cargo.ItemType = type;
                cargo.Quantity += quantity;
                if (cargo.Origin == DroneCargoOriginEnum.None) cargo.Origin = DroneCargoOriginEnum.Supply;
                manager.SetComponentData(owner, cargo);
                return;
            }
            Initialize(manager, owner);
            var slots = manager.GetBuffer<StorageSlotElement>(owner);
            if (index >= slots.Length)
                slots.Resize(index + 1, NativeArrayOptions.ClearMemory);
            var slot = slots[index];
            slots[index] = new StorageSlotElement(type, slot.Quantity + quantity);
        }

        public static void Take(EntityManager manager, Entity owner, int index, int quantity = 1)
        {
            var slots = manager.GetBuffer<StorageSlotElement>(owner);
            var slot = slots[index];
            slot.Quantity -= quantity;
            slots[index] = slot.Quantity <= 0 ? default : slot;
        }

        public static void CollectWorldItem(EntityManager manager, Entity item, Entity worker)
        {
            var type = manager.GetComponentData<ItemIdentity>(item).Type;
            Add(manager, worker, type);
            var cargo = manager.GetComponentData<DroneCargoState>(worker);
            cargo.Origin = DroneCargoOriginEnum.Recovery;
            manager.SetComponentData(worker, cargo);
            manager.DestroyEntity(item);
        }

        public static void AddProduct(EntityManager manager, Entity owner, int index, ItemTypeEnum type, int quantity = 1)
        {
            var slots = manager.GetBuffer<ProductSlotElement>(owner);
            for (int at = 0; at <= slots.Length; at++)
            {
                if (at < slots.Length && slots[at].SlotIndex < index) continue;
                if (at < slots.Length && slots[at].SlotIndex == index)
                {
                    var slot = slots[at];
                    slot.Quantity += quantity;
                    slots[at] = slot;
                }
                else slots.Insert(at, new ProductSlotElement(index, type, quantity));
                return;
            }
        }
    }
}
