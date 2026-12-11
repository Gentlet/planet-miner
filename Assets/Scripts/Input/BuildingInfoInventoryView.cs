using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

internal sealed class BuildingInfoInventoryView
{
    private readonly BuildingInfoItemCatalog _catalog;
    private readonly Action<int> _activateStored;
    private readonly List<BuildingInfoItemTile> _tiles = new();
    private readonly VisualElement _grid;
    private readonly Label _heading;
    private readonly Button _activateButton;
    private readonly string _title;
    private readonly bool _showOccupancy;
    private IReadOnlyList<BuildingInfoSlot> _slots = Array.Empty<BuildingInfoSlot>();
    private int _selectedSlot = -1;

    public VisualElement Root { get; } = new();

    public BuildingInfoInventoryView(BuildingInfoItemCatalog catalog, string title, string gridName,
        Action<int> activateStored = null, bool showOccupancy = true)
    {
        _catalog = catalog;
        _activateStored = activateStored;
        _title = title;
        _showOccupancy = showOccupancy;
        Root.name = gridName + "-section";
        Root.AddToClassList("pm-selection-section");
        _heading = PlanetMinerUi.Text(title, "pm-selection-section__title", gridName + "-heading");
        Root.Add(_heading);
        _grid = BuildingInfoItemTile.NewGrid(gridName);
        Root.Add(_grid);
        if (activateStored != null)
        {
            _activateButton = PlanetMinerUi.Button("1기 출고", Activate, "pm-button--accent", gridName + "-activate");
            Root.Add(_activateButton);
            UpdateActivateButton();
        }
    }

    public void Render(IReadOnlyList<BuildingInfoSlot> slots, string title = null)
    {
        _slots = slots;
        PlanetMinerUi.Show(Root, slots.Count > 0);
        if (slots.Count == 0)
        {
            ResetSelection();
            return;
        }

        while (_tiles.Count < slots.Count)
        {
            int index = _tiles.Count;
            Action select = _activateStored != null ? () => Select(index) : null;
            var tile = new BuildingInfoItemTile(_catalog, select) { name = _grid.name + "-" + index };
            _grid.Add(tile);
            _tiles.Add(tile);
        }

        int occupied = 0;
        for (int index = 0; index < _tiles.Count; index++)
        {
            var tile = _tiles[index];
            bool visible = index < slots.Count;
            PlanetMinerUi.Show(tile, visible);
            if (!visible)
            {
                continue;
            }

            var data = slots[index];
            bool hasReservation = data.ReservedQuantity > 0;
            string description = data.Type == ItemTypeEnum.None && !hasReservation ? null : data.DisplayName;
            string value = data.Quantity > 0 ? $"{data.Quantity:0.##}" : null;
            if (data.MaximumStack > 0)
            {
                value = $"{data.Quantity:0}/{data.MaximumStack}";
                description = $"{data.DisplayName}  {data.Quantity:0} / 최대 {data.MaximumStack}개";
            }
            if (hasReservation)
            {
                value = data.Quantity > 0 ? $"{data.Quantity:0}\n예약 {data.ReservedQuantity}" : $"예약 {data.ReservedQuantity}";
                description = $"{data.DisplayName}  이전 예약 {data.ReservedQuantity}기";
            }
            if (data.FluidId != 0)
            {
                tile.ShowFluid(data.FluidId, data.FluidName, value, $"{data.DisplayName}  {data.Quantity:0.##} 유체 단위");
            }
            else
            {
                tile.Show(data.Type, value, description, hasReservation);
            }
            tile.focusable = data.CanActivateStored;
            tile.SetSelected(index == _selectedSlot && data.CanActivateStored);
            if (data.Quantity > 0)
            {
                occupied++;
            }
        }
        title ??= _title;
        _heading.text = _showOccupancy ? $"{title}  {occupied} / {slots.Count}칸" : title;
        UpdateActivateButton();
    }

    public void ResetSelection()
    {
        _selectedSlot = -1;
        UpdateActivateButton();
    }

    private void Select(int index)
    {
        if (index >= _slots.Count)
        {
            return;
        }

        var slot = _slots[index];
        if (slot.CanActivateStored)
        {
            if (_selectedSlot >= 0)
            {
                _tiles[_selectedSlot].SetSelected(false);
            }
            _selectedSlot = index;
            _tiles[index].SetSelected(true);
            UpdateActivateButton();
        }
    }

    private void Activate()
    {
        if (HasStoredSelection())
        {
            _activateStored(_slots[_selectedSlot].SourceIndex);
        }
    }

    private bool HasStoredSelection() => _selectedSlot >= 0 && _selectedSlot < _slots.Count &&
        _slots[_selectedSlot].CanActivateStored;

    private void UpdateActivateButton()
    {
        if (_activateButton != null)
        {
            PlanetMinerUi.Show(_activateButton, HasStoredSelection());
        }
    }
}
