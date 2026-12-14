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
        public readonly BuildingInfoItemTile Icon;
        public readonly Label Name = PlanetMinerUi.Text(string.Empty, name: "inventory-item-name");
        public readonly Label Quantity = PlanetMinerUi.Text(string.Empty, "pm-status", "inventory-item-quantity");
        public readonly Label Disclosure = PlanetMinerUi.Text(string.Empty, "overview-item-disclosure", "inventory-location-disclosure");
        public readonly Button Toggle;

        public ItemRow(BuildingInfoItemCatalog catalog, ItemTypeEnum type, Action onToggle)
        {
            Root.AddToClassList("overview-item-row");
            Toggle = PlanetMinerUi.Button(string.Empty, onToggle, "overview-item-toggle", "inventory-item-" + type);
            Icon = new BuildingInfoItemTile(catalog) { pickingMode = PickingMode.Ignore, focusable = false };
            Icon.AddToClassList("overview-item-tile");
            Icon.Show(type, null);
            PlanetMinerUi.Show(Icon, catalog.GetTexture(type) != null);
            Name.AddToClassList("overview-inventory-name");
            Name.text = BuildingInfoItemCatalog.GetName(type);
            Toggle.Add(Icon);
            Toggle.Add(Name);
            Toggle.Add(Quantity);
            Toggle.Add(Disclosure);
            Root.Add(Toggle);
        }
    }

    private sealed class LocationRow
    {
        public readonly VisualElement Root = new() { pickingMode = PickingMode.Ignore };
        public readonly Label Address = PlanetMinerUi.Text(string.Empty, "overview-grow", "inventory-location");
        public Entity Store;

        public LocationRow(Action<Entity> move)
        {
            Root.AddToClassList("overview-location-row");
            Root.Add(Address);
            Root.Add(PlanetMinerUi.Button("이동", () => move(Store), name: "inventory-location-open"));
        }
    }

    private readonly BuildingInfoItemCatalog _catalog = new();
    private readonly Dictionary<ItemTypeEnum, long> _totals = new();
    private readonly Dictionary<Entity, long> _locations = new();
    private readonly List<ItemTypeEnum> _types = new();
    private readonly Dictionary<ItemTypeEnum, ItemRow> _rows = new();
    private readonly List<Entity> _orderedLocations = new();
    private readonly List<LocationRow> _locationRows = new();
    private readonly OverviewTargetFocus _focus;
    private readonly WorldSelectionController _selection;
    private World _world;
    private ItemTypeEnum _expanded;
    private readonly Label _empty;
    private readonly Label _capacity;
    private readonly Label _feedback;
    private readonly VisualElement _locationsPanel;
    private readonly Label _locationsTitle;
    private readonly ScrollView _locationContents;
    private readonly VisualElement _filters;
    private readonly TextField _search;
    private readonly Button _clearSearch;
    private readonly Button _resetSearch;
    private readonly DropdownField _sort;
    private readonly ScrollView _contents;

    public FactoryInventoryView(VisualElement page, OverviewTargetFocus focus, WorldSelectionController selection)
    {
        _focus = focus;
        _selection = selection;
        _capacity = PlanetMinerUi.Text(string.Empty, "pm-status", "inventory-capacity");
        _capacity.AddToClassList("overview-summary");
        const string scopeText = "완공 건물의 일반 보관만 집계합니다. 투입칸, 생산품칸, 드론/연료 전용 칸과 이동 중 화물은 제외합니다.";
        var scope = PlanetMinerUi.Text(scopeText, "pm-caption", "inventory-scope");
        var scopeHelp = PlanetMinerUi.Button("집계 도움말", () =>
            PlanetMinerUi.Show(scope, scope.ClassListContains("pm-hidden")), name: "inventory-scope-help");
        PlanetMinerUi.AttachTooltip(scopeHelp, () => scopeText);
        PlanetMinerUi.Show(scope, false);
        _filters = new VisualElement { name = "inventory-filters" };
        _filters.AddToClassList("pm-wrap");
        _search = new TextField("품목명") { name = "inventory-search" };
        _search.AddToClassList("overview-inventory-search");
        _search.RegisterValueChangedCallback(_ => Refresh());
        _sort = new DropdownField(new List<string> { "품목명순", "적은 수량순", "많은 수량순" }, 0) { name = "inventory-sort" };
        _sort.RegisterValueChangedCallback(_ => Refresh());
        _clearSearch = PlanetMinerUi.Button("지우기", ClearSearch, name: "inventory-clear-search");
        _resetSearch = PlanetMinerUi.Button("검색 초기화", ClearSearch, name: "inventory-reset-search");
        _filters.Add(_search);
        _filters.Add(_clearSearch);
        _filters.Add(_sort);
        _empty = PlanetMinerUi.Text(string.Empty, "pm-caption", "inventory-empty");
        _feedback = PlanetMinerUi.Text(string.Empty, "pm-warning", "inventory-feedback");
        _contents = new ScrollView { name = "inventory-items" };
        _contents.AddToClassList("overview-inventory-list");
        _locationsPanel = new VisualElement { name = "inventory-locations", pickingMode = PickingMode.Ignore };
        _locationsPanel.AddToClassList("overview-location-list");
        _locationsTitle = PlanetMinerUi.Text(string.Empty, "pm-section__title", "inventory-location-title");
        _locationContents = new ScrollView { name = "inventory-location-list" };
        _locationContents.AddToClassList("overview-inventory-location-scroll");
        _locationsPanel.Add(_locationsTitle);
        _locationsPanel.Add(_locationContents);
        var summary = new VisualElement { name = "inventory-summary", pickingMode = PickingMode.Ignore };
        summary.AddToClassList("pm-wrap");
        summary.Add(_capacity);
        summary.Add(scopeHelp);
        page.Add(summary);
        page.Add(scope);
        page.Add(_filters);
        page.Add(_empty);
        page.Add(_resetSearch);
        page.Add(_feedback);
        page.Add(_contents);
        page.Add(_locationsPanel);
    }

    public void Refresh()
    {
        World world = World.DefaultGameObjectInjectionWorld;
        if (!ReferenceEquals(_world, world))
        {
            _world = world;
            _expanded = ItemTypeEnum.None;
            _feedback.text = string.Empty;
        }
        if (world == null || !world.IsCreated)
        {
            _totals.Clear();
            _locations.Clear();
            Render(null, "공장 월드 준비 중");
            return;
        }

        ReadStoredItems(world.EntityManager, _totals, out long usedSlots, out long totalSlots, _expanded, _locations);
        Render($"일반 보관만 집계 / {usedSlots:N0} / {totalSlots:N0}칸 사용",
            totalSlots == 0 ? "일반 보관 칸이 없습니다." : "일반 보관 중인 품목이 없습니다.");
    }

    internal static void ReadStoredItems(EntityManager manager, Dictionary<ItemTypeEnum, long> totals,
        out long usedSlots, out long totalSlots) => ReadStoredItems(manager, totals, out usedSlots, out totalSlots,
        ItemTypeEnum.None, null);

    internal static void ReadStoredItems(EntityManager manager, Dictionary<ItemTypeEnum, long> totals,
        out long usedSlots, out long totalSlots, ItemTypeEnum locationType, Dictionary<Entity, long> locations)
    {
        usedSlots = 0;
        totalSlots = 0;
        totals.Clear();
        locations?.Clear();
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
            ReadRange(manager, store, slots.Length, out int start, out int end);
            totalSlots += end - start;
            long storedHere = 0;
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
                if (slot.ItemType == locationType)
                {
                    storedHere += slot.Quantity;
                }
            }
            if (storedHere > 0)
            {
                locations?.Add(store, storedHere);
            }
        }
    }

    private static void ReadRange(EntityManager manager, Entity store, int actualLength, out int start, out int end)
    {
        int publishedCount = Math.Max(0, Math.Min(actualLength, manager.GetComponentData<Storage>(store).SlotCount));
        DroneTransportEndpointUtility.ReadInventoryRange(manager, store, DroneTransportAreaEnum.GeneralStorage,
            publishedCount, out start, out end);
        start = Math.Clamp(start, 0, publishedCount);
        end = Math.Clamp(end, start, publishedCount);
    }

    private void Render(string capacity, string emptyMessage)
    {
        _capacity.text = capacity;
        PlanetMinerUi.Show(_capacity, capacity != null);
        bool hasSearch = !string.IsNullOrEmpty(_search.value);
        PlanetMinerUi.Show(_filters, _totals.Count > 0 || hasSearch);
        _clearSearch.SetEnabled(hasSearch);
        PlanetMinerUi.Show(_feedback, !string.IsNullOrEmpty(_feedback.text));
        _types.Clear();
        string query = _search.value?.Trim();
        foreach (ItemTypeEnum type in _totals.Keys)
        {
            if (string.IsNullOrEmpty(query) || BuildingInfoItemCatalog.GetName(type).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _types.Add(type);
            }
        }
        _types.Sort(CompareItems);
        _empty.text = _totals.Count == 0 ? emptyMessage : "검색에 맞는 품목이 없습니다.";
        PlanetMinerUi.Show(_empty, _types.Count == 0);
        PlanetMinerUi.Show(_resetSearch, _types.Count == 0 && hasSearch);
        PlanetMinerUi.Show(_contents, _types.Count > 0);
        foreach (var pair in _rows)
        {
            PlanetMinerUi.Show(pair.Value.Root, _types.Contains(pair.Key));
        }
        bool hasLocations = _types.Contains(_expanded) && _locations.Count > 0;
        PlanetMinerUi.Show(_locationsPanel, hasLocations);
        VisualElement previous = null;
        foreach (ItemTypeEnum type in _types)
        {
            if (!_rows.TryGetValue(type, out var row))
            {
                row = new ItemRow(_catalog, type, () => ToggleItem(type));
                _rows.Add(type, row);
                _contents.Add(row.Root);
            }
            PlanetMinerUi.Show(row.Root, true);
            if (previous == null)
            {
                row.Root.SendToBack();
            }
            else if (_contents.contentContainer.IndexOf(row.Root) != _contents.contentContainer.IndexOf(previous) + 1)
            {
                row.Root.PlaceInFront(previous);
            }
            previous = row.Root;
            bool expanded = _expanded == type;
            row.Quantity.text = $"{_totals[type]:N0}개";
            row.Disclosure.text = expanded ? "보관 위치 ▴" : "보관 위치 ▾";
            row.Toggle.EnableInClassList("overview-selected", expanded);
        }
        _contents.style.height = Mathf.Min(hasLocations ? 230 : 460, _types.Count * 46);
        if (hasLocations)
        {
            _locationsTitle.text = $"{BuildingInfoItemCatalog.GetName(_expanded)} / 보관 위치";
            _locationContents.style.height = Mathf.Min(132, _locations.Count * 44);
            RenderLocations(_world.EntityManager);
        }
    }

    private int CompareItems(ItemTypeEnum left, ItemTypeEnum right)
    {
        int quantity = _sort.index switch
        {
            1 => _totals[left].CompareTo(_totals[right]),
            2 => _totals[right].CompareTo(_totals[left]),
            _ => 0
        };
        return quantity != 0 ? quantity : StringComparer.Ordinal.Compare(
            BuildingInfoItemCatalog.GetName(left), BuildingInfoItemCatalog.GetName(right));
    }

    private void ToggleItem(ItemTypeEnum type)
    {
        _expanded = _expanded == type ? ItemTypeEnum.None : type;
        _locationContents.scrollOffset = Vector2.zero;
        _feedback.text = string.Empty;
        Refresh();
    }

    private void ClearSearch()
    {
        _search.value = string.Empty;
        _search.Focus();
    }

    private void RenderLocations(EntityManager manager)
    {
        _orderedLocations.Clear();
        _orderedLocations.AddRange(_locations.Keys);
        _orderedLocations.Sort((left, right) =>
        {
            int quantityOrder = _locations[right].CompareTo(_locations[left]);
            return quantityOrder != 0 ? quantityOrder : left.Index.CompareTo(right.Index);
        });
        using var buildings = manager.CreateEntityQuery(
            ComponentType.ReadOnly<BuildingConfig>(), ComponentType.ReadOnly<BuildingConfigElement>());
        var configs = buildings.HasSingleton<BuildingConfig>()
            ? manager.GetBuffer<BuildingConfigElement>(buildings.GetSingletonEntity(), true) : default;
        while (_locationRows.Count < _orderedLocations.Count)
        {
            var row = new LocationRow(MoveToLocation);
            _locationRows.Add(row);
            _locationContents.Add(row.Root);
        }
        for (int index = 0; index < _locationRows.Count; index++)
        {
            var row = _locationRows[index];
            bool visible = index < _orderedLocations.Count;
            PlanetMinerUi.Show(row.Root, visible);
            if (!visible)
            {
                continue;
            }
            row.Store = _orderedLocations[index];
            var cell = manager.GetComponentData<GridPosition>(row.Store).Value;
            string building = "보관 건물";
            if (configs.IsCreated && manager.HasComponent<BuildingIdentity>(row.Store) &&
                BuildingConfigLookupUtility.TryGetConfig(configs, manager.GetComponentData<BuildingIdentity>(row.Store).BuildingId, out var config))
            {
                building = PlanetMinerUiNames.Building(config.DisplayName.ToString());
            }
            row.Address.text = $"{building} ({cell.x}, {cell.y}) / {_locations[row.Store]:N0}개";
        }
    }

    private void MoveToLocation(Entity store)
    {
        World world = _world;
        ItemTypeEnum type = _expanded;
        if (!IsLocationCurrent(world, store, type))
        {
            ShowFeedback("이 위치에서 품목을 찾을 수 없습니다.");
            return;
        }
        if (_selection == null || !_selection.SelectEntity(world, store))
        {
            return;
        }
        ShowFeedback(string.Empty);
        _focus.Show(world, store, () => IsLocationCurrent(world, store, type), ShowFeedback);
    }

    private void ShowFeedback(string message)
    {
        _feedback.text = message;
        Refresh();
    }

    private static bool IsLocationCurrent(World world, Entity store, ItemTypeEnum type)
    {
        if (world == null || !world.IsCreated || !ReferenceEquals(world, World.DefaultGameObjectInjectionWorld) ||
            type == ItemTypeEnum.None)
        {
            return false;
        }
        var manager = world.EntityManager;
        if (!DroneSchedulingUtility.IsActiveEntity(manager, store) ||
            !manager.HasComponent<GeneralItemStorage>(store) || !manager.HasComponent<GridPosition>(store) ||
            !manager.HasComponent<Storage>(store) || !manager.HasBuffer<StorageSlotElement>(store) ||
            manager.HasComponent<ConstructionSite>(store) || manager.HasComponent<PendingBuildingDemolition>(store))
        {
            return false;
        }
        var slots = manager.GetBuffer<StorageSlotElement>(store, true);
        ReadRange(manager, store, slots.Length, out int start, out int end);
        for (int index = start; index < end; index++)
        {
            if (slots[index].ItemType == type && slots[index].Quantity > 0)
            {
                return true;
            }
        }
        return false;
    }
}
