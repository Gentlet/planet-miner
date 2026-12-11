using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>재고 페이지 진입 시와 열린 동안의 주기 갱신마다 공개된 일반 보관 슬롯을 품목별로 집계한다.</summary>
internal sealed class FactoryInventoryView
{
    private sealed class ItemRow
    {
        public readonly VisualElement Root = new() { pickingMode = PickingMode.Ignore };
        public readonly Image Icon = new() { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
        public readonly Label Name = PlanetMinerUi.Text(string.Empty, name: "inventory-item-name");
        public readonly Label Quantity = PlanetMinerUi.Text(string.Empty, "pm-status", "inventory-item-quantity");

        public ItemRow()
        {
            Root.AddToClassList("overview-item-row");
            Icon.AddToClassList("overview-item-icon");
            Name.AddToClassList("overview-grow");
            Root.Add(Icon);
            Root.Add(Name);
            Root.Add(Quantity);
        }
    }

    private readonly BuildingInfoItemCatalog _catalog = new();
    private readonly Dictionary<ItemTypeEnum, long> _totals = new();
    private readonly List<ItemTypeEnum> _types = new();
    private readonly List<ItemRow> _rows = new();
    private readonly Label _empty;
    private readonly Label _capacity;
    private readonly ScrollView _contents;

    public FactoryInventoryView(VisualElement page)
    {
        _capacity = PlanetMinerUi.Text(string.Empty, "pm-status", "inventory-capacity");
        _capacity.AddToClassList("overview-summary");
        _empty = PlanetMinerUi.Text(string.Empty, "pm-caption", "inventory-empty");
        _contents = new ScrollView { name = "inventory-items" };
        _contents.AddToClassList("overview-grow");
        page.Add(_capacity);
        page.Add(_empty);
        page.Add(_contents);
    }

    public void Refresh()
    {
        World world = World.DefaultGameObjectInjectionWorld;
        if (world == null || !world.IsCreated)
        {
            _totals.Clear();
            Render(null, "공장 월드 준비 중");
            return;
        }

        ReadStoredItems(world.EntityManager, _totals, out long usedSlots, out long totalSlots);
        Render($"일반 보관 / 사용 {usedSlots:N0}칸 / 전체 {totalSlots:N0}칸",
            totalSlots == 0 ? "일반 보관 칸이 없습니다." : "일반 보관 중인 품목이 없습니다.");
    }

    internal static void ReadStoredItems(EntityManager manager, Dictionary<ItemTypeEnum, long> totals,
        out long usedSlots, out long totalSlots)
    {
        usedSlots = 0;
        totalSlots = 0;
        totals.Clear();
        using var storageQuery = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[]
            {
                ComponentType.ReadOnly<GeneralItemStorage>(), ComponentType.ReadOnly<GridPosition>(),
                ComponentType.ReadOnly<Storage>(), ComponentType.ReadOnly<StorageSlotElement>()
            },
            None = new[] { ComponentType.ReadOnly<ConstructionSite>(), ComponentType.ReadOnly<PendingBuildingDemolition>() }
        });
        using var stores = storageQuery.ToEntityArray(Allocator.Temp);
        foreach (Entity store in stores)
        {
            var slots = manager.GetBuffer<StorageSlotElement>(store, true);
            int publishedCount = Math.Min(slots.Length, manager.GetComponentData<Storage>(store).SlotCount);
            DroneTransportEndpointUtility.ReadInventoryRange(manager, store, DroneTransportAreaEnum.GeneralStorage,
                publishedCount, out int start, out int end);
            end = Math.Min(end, publishedCount);
            totalSlots += Math.Max(0, end - start);
            for (int index = start; index < end; index++)
            {
                var slot = slots[index];
                if (slot.ItemType == ItemTypeEnum.None || slot.Quantity <= 0)
                {
                    continue;
                }

                usedSlots++;
                totals.TryGetValue(slot.ItemType, out long quantity);
                totals[slot.ItemType] = quantity + slot.Quantity;
            }
        }
    }

    private void Render(string capacity, string emptyMessage)
    {
        _capacity.text = capacity;
        PlanetMinerUi.Show(_capacity, capacity != null);
        _empty.text = emptyMessage;
        PlanetMinerUi.Show(_empty, _totals.Count == 0);
        _types.Clear();
        _types.AddRange(_totals.Keys);
        _types.Sort();
        while (_rows.Count < _types.Count)
        {
            var row = new ItemRow();
            _rows.Add(row);
            _contents.Add(row.Root);
        }

        for (int index = 0; index < _rows.Count; index++)
        {
            var row = _rows[index];
            bool visible = index < _types.Count;
            PlanetMinerUi.Show(row.Root, visible);
            if (!visible)
            {
                continue;
            }

            ItemTypeEnum type = _types[index];
            row.Icon.image = _catalog.GetTexture(type);
            row.Name.text = BuildingInfoItemCatalog.GetName(type);
            row.Quantity.text = $"{_totals[type]:N0}개";
        }
    }
}
