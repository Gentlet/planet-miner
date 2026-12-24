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
    private readonly Label _activateReason;
    private readonly Button _showEmpty;
    private readonly string _title;
    private readonly bool _showOccupancy;
    private IReadOnlyList<BuildingInfoSlot> _slots = Array.Empty<BuildingInfoSlot>();
    private string _renderedTitle;
    private int _selectedSlot = -1;
    private bool _emptyExpanded;

    public VisualElement Root { get; } = new();
    public VisualElement Header { get; } = new();

    public BuildingInfoInventoryView(BuildingInfoItemCatalog catalog, string title, string gridName,
        Action<int> activateStored = null, bool showOccupancy = true, bool collapseEmpty = false)
    {
        _catalog = catalog;
        _activateStored = activateStored;
        _title = title;
        _showOccupancy = showOccupancy;
        Root.name = gridName + "-section";
        Root.AddToClassList("pm-selection-section");
        Header.AddToClassList("pm-selection-inventory-heading");
        _heading = PlanetMinerUi.Text(title, "pm-selection-section__title", gridName + "-heading");
        Header.Add(_heading);
        Root.Add(Header);
        _grid = BuildingInfoItemTile.NewGrid(gridName);
        Root.Add(_grid);
        if (collapseEmpty)
        {
            _showEmpty = PlanetMinerUi.Button("빈 칸 표시", ToggleEmpty, name: gridName + "-show-empty");
            Header.Add(_showEmpty);
        }
        if (activateStored != null)
        {
            _activateButton = PlanetMinerUi.Button("1기 출고", Activate, "pm-button--accent", gridName + "-activate");
            _activateReason = PlanetMinerUi.Text(string.Empty, "pm-caption", gridName + "-activate-reason");
            Root.Add(_activateButton);
            Root.Add(_activateReason);
            UpdateActivateButton();
        }
    }

    public void Render(IReadOnlyList<BuildingInfoSlot> slots, string title = null)
    {
        _slots = slots;
        _renderedTitle = title ?? _title;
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
        int empty = 0;
        for (int index = 0; index < _tiles.Count; index++)
        {
            var tile = _tiles[index];
            bool visible = index < slots.Count;
            if (!visible)
            {
                PlanetMinerUi.Show(tile, false);
                continue;
            }

            var data = slots[index];
            bool hasReservation = data.ReservedQuantity > 0;
            bool unused = data.Quantity <= 0 && data.RequiredQuantity == 0 && !hasReservation;
            if (unused)
            {
                empty++;
            }
            PlanetMinerUi.Show(tile, _showEmpty == null || _emptyExpanded || !unused);
            tile.EnableInClassList("pm-selection-tile--empty", unused && _showEmpty != null);
            string description = data.Type == ItemIndex.None ? null : $"{data.DisplayName} / {data.Quantity:0}개";
            string value = data.Quantity > 0 ? BuildingInfoSlot.FormatAmount(data.Quantity) : null;
            if (data.MaximumStack > 0)
            {
                value = $"{data.Quantity:0}/{data.MaximumStack}";
                description = $"{data.DisplayName}  {data.Quantity:0} / 최대 {data.MaximumStack}개";
            }
            if (hasReservation)
            {
                value ??= $"예약 {data.ReservedQuantity}";
                description = $"{description ?? data.DisplayName} / 이전 예약 {data.ReservedQuantity}기";
            }
            if (data.RequiredQuantity > 0)
            {
                value = $"{BuildingInfoSlot.FormatAmount(data.Quantity)}/{BuildingInfoSlot.FormatAmount(data.RequiredQuantity)}";
                string unit = data.FluidId == 0 ? "개" : " 유체 단위";
                string reservation = hasReservation ? $" / 공급 예약 {data.ReservedQuantity}개" : string.Empty;
                description = $"{data.DisplayName} / {BuildingInfoSlot.FormatAmount(data.Quantity)}{unit} / 필요 {BuildingInfoSlot.FormatAmount(data.RequiredQuantity)}{unit}{reservation}";
            }
            if (data.FluidId != 0)
            {
                tile.ShowFluid(data.FluidId, data.FluidName, value, data.RequiredQuantity > 0
                    ? description : $"{data.DisplayName}  {BuildingInfoSlot.FormatAmount(data.Quantity)} 유체 단위");
            }
            else
            {
                tile.Show(data.Type, value, description, hasReservation);
            }
            tile.focusable = !unused || data.CanActivateStored;
            tile.EnableInClassList("pm-selection-tile--interactive", data.CanActivateStored);
            tile.SetGhost(data.RequiredQuantity > 0 && data.Quantity < data.RequiredQuantity);
            tile.SetSelected(index == _selectedSlot && data.CanActivateStored);
            if (data.Quantity > 0)
            {
                occupied++;
            }
        }
        _heading.text = _showOccupancy ? $"{_renderedTitle}  사용 {occupied} / {slots.Count}칸" : _renderedTitle;
        if (_showEmpty != null)
        {
            _showEmpty.text = _emptyExpanded ? "빈 칸 접기" : $"빈 칸 {empty}개 보기";
            PlanetMinerUi.Show(_showEmpty, empty > 0);
        }
        UpdateActivateButton();
    }

    private void ToggleEmpty()
    {
        _emptyExpanded = !_emptyExpanded;
        Render(_slots, _renderedTitle);
    }

    public void ResetSelection()
    {
        _selectedSlot = -1;
        _emptyExpanded = false;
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
            bool canActivate = HasStoredSelection();
            _activateButton.SetEnabled(canActivate);
            _activateButton.EnableInClassList("pm-button--accent", canActivate);
            bool hasCandidate = false;
            foreach (var slot in _slots)
            {
                hasCandidate |= slot.CanActivateStored;
            }
            _activateReason.text = canActivate ? $"전용 보관 {_selectedSlot + 1}번 칸에서 출고합니다." : hasCandidate
                ? "드론이 있는 칸을 선택하세요." : "현재 출고할 수 있는 드론이 없습니다.";
        }
    }
}
