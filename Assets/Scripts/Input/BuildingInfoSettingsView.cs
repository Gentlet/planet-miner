using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine.UIElements;

internal sealed class BuildingInfoSettingsView
{
    private readonly BuildingInfoController _controller;
    private readonly BuildingInfoItemCatalog _catalog;
    private readonly Button _recipeButton;
    private readonly Button _filterButton;
    private readonly VisualElement _recipeEditor;
    private readonly VisualElement _filterEditor;
    private readonly VisualElement _recipeGrid;
    private readonly TextField _recipeSearch;
    private readonly Label _recipeCount;
    private RecipeGuide _guide;
    private readonly Foldout _recipeDetails;
    private readonly VisualElement _filterGrid;
    private readonly Label _recipeTitle;
    private readonly Label _recipeSummary;
    private readonly VisualElement _recipeFooter;
    private readonly Label _recipeTime;
    private readonly Label _recipeApplied;
    private readonly Label _filterApplied;
    private readonly Label _filterSummary;
    private readonly Foldout _filterSelectionDetails;
    private readonly Label _filterSelectionNames;
    private readonly DropdownField _filterMode;
    private readonly Button _applyRecipe;
    private readonly Button _clearRecipe;
    private readonly Button _applyFilter;
    private readonly VisualElement _recipeActions;
    private readonly VisualElement _filterActions;
    private readonly BuildingInfoInventoryView _recipeInput;
    private readonly BuildingInfoInventoryView _recipeOutput;
    private readonly List<BuildingInfoSlot> _input = new();
    private readonly List<BuildingInfoSlot> _output = new();
    private readonly List<BuildingInfoRecipeChoice> _recipeChoices = new();
    private readonly List<BuildingInfoItemTile> _recipeTiles = new();
    private readonly List<ItemIndex> _filterTypes = new();
    private readonly List<BuildingInfoItemTile> _filterTiles = new();
    private bool _recipeOpen;
    private bool _filterOpen;
    private World _displayWorld;
    private int _recipeDraft;
    private ItemMask _filterDraft;
    private Button _editorEntry;

    public VisualElement Root { get; } = new();
    public VisualElement Entry { get; } = new();
    public bool IsOpen => _recipeOpen || _filterOpen;
    public bool HasChanges => _recipeOpen && _recipeDraft != _controller.SelectedRecipe || _filterOpen && FilterChanged(DraftFilter);
    public bool CanApply => _recipeOpen ? _applyRecipe.enabledSelf : _filterOpen && _applyFilter.enabledSelf;
    public event Action EditorChanged;

    public BuildingInfoSettingsView(BuildingInfoController controller, BuildingInfoItemCatalog catalog)
    {
        _controller = controller;
        _catalog = catalog;
        Root.name = "selection-settings";
        Root.AddToClassList("pm-selection-settings");
        Entry.name = "selection-settings-entry";
        var body = new ScrollView { name = "selection-settings-scroll" };
        body.AddToClassList("pm-selection__content");
        Root.Add(body);
        _recipeButton = PlanetMinerUi.Button("레시피 선택", ToggleRecipe, name: "open-recipe");
        Entry.Add(_recipeButton);
        _recipeEditor = BuildingInfoView.AddSection(body, "레시피 편집", "recipe-editor");
        _recipeApplied = PlanetMinerUi.Text(string.Empty, "pm-caption", "recipe-applied");
        _recipeEditor.Add(_recipeApplied);
        _recipeSearch = new TextField("공정 검색") { name = "recipe-search" };
        _recipeSearch.RegisterValueChangedCallback(_ => FilterRecipes());
        _recipeEditor.Add(_recipeSearch);
        _recipeCount = PlanetMinerUi.Text("", "pm-caption", "recipe-search-count");
        _recipeEditor.Add(_recipeCount);
        _recipeGrid = BuildingInfoItemTile.NewGrid("recipe-options");
        _recipeEditor.Add(_recipeGrid);
        _recipeDetails = new Foldout { name = "recipe-preview", text = "재료와 생산품 자세히 보기" };
        _recipeDetails.AddToClassList("pm-selection-preview");
        _recipeEditor.Add(_recipeDetails);
        _recipeFooter = new VisualElement();
        _recipeFooter.AddToClassList("pm-selection__recipe-summary");
        _recipeTitle = PlanetMinerUi.Text(string.Empty, "pm-selection-section__title", "recipe-preview-name");
        _recipeFooter.Add(_recipeTitle);
        _recipeSummary = PlanetMinerUi.Text(string.Empty, "pm-selection__text", "recipe-pinned-summary");
        _recipeFooter.Add(_recipeSummary);
        Root.Add(_recipeFooter);
        _recipeInput = new BuildingInfoInventoryView(catalog, "투입 재료", "recipe-ingredients", showOccupancy: false);
        _recipeDetails.Add(_recipeInput.Root);
        _recipeTime = PlanetMinerUi.Text(string.Empty, "pm-caption", "recipe-time");
        _recipeDetails.Add(_recipeTime);
        _recipeOutput = new BuildingInfoInventoryView(catalog, "생산품", "recipe-outputs", showOccupancy: false);
        _recipeDetails.Add(_recipeOutput.Root);
        _clearRecipe = PlanetMinerUi.Button("레시피 해제", () => SelectRecipe(0), name: "clear-recipe");
        _applyRecipe = PlanetMinerUi.Button("적용", ApplyRecipe, "pm-button--accent", "apply-recipe");
        _recipeActions = BuildActions(_clearRecipe, PlanetMinerUi.Button("취소", CancelEditor, name: "cancel-recipe"), _applyRecipe);
        Root.Add(_recipeActions);

        _filterButton = PlanetMinerUi.Button("입고 필터", ToggleFilter, name: "open-filter");
        Entry.Add(_filterButton);
        _filterEditor = BuildingInfoView.AddSection(body, "입고 필터 편집", "filter-editor");
        _filterApplied = PlanetMinerUi.Text(string.Empty, "pm-caption", "filter-applied");
        _filterEditor.Add(_filterApplied);
        _filterMode = new DropdownField("필터 방식", new List<string> { "전체 허용", "허용 목록", "차단 목록" }, 0)
        {
            name = "filter-mode"
        };
        _filterMode.RegisterValueChangedCallback(_ => RenderFilterSelection());
        _filterEditor.Add(_filterMode);
        _filterGrid = BuildingInfoItemTile.NewGrid("filter-options");
        _filterSummary = PlanetMinerUi.Text(string.Empty, "pm-caption", "filter-draft-summary");
        _filterEditor.Add(_filterSummary);
        _filterSelectionDetails = new Foldout { name = "filter-selection-details", text = "선택한 품목 보기" };
        _filterSelectionNames = PlanetMinerUi.Text(string.Empty, "pm-caption", "filter-selection-names");
        _filterSelectionDetails.Add(_filterSelectionNames);
        _filterEditor.Add(_filterSelectionDetails);
        _filterEditor.Add(_filterGrid);
        _applyFilter = PlanetMinerUi.Button("적용", ApplyFilter, "pm-button--accent", "apply-filter");
        _filterActions = BuildActions(PlanetMinerUi.Button("취소", CancelEditor, name: "cancel-filter"), _applyFilter);
        Root.Add(_filterActions);
        CloseEditors();
    }

    public void Render()
    {
        if (!ReferenceEquals(_displayWorld, World.DefaultGameObjectInjectionWorld))
        {
            _displayWorld = World.DefaultGameObjectInjectionWorld;
            _guide = null;
            _filterTypes.Clear();
            _recipeChoices.Clear();
            _recipeTiles.Clear();
            _filterTiles.Clear();
            _recipeGrid.Clear();
            _filterGrid.Clear();
            CloseEditors();
        }
        bool crafter = _controller.HasCrafting;
        bool filter = _controller.HasEditableFilter;
        PlanetMinerUi.Show(Entry, crafter || filter);
        PlanetMinerUi.Show(_recipeButton, crafter);
        _recipeButton.SetEnabled(_controller.CanEditRecipe);
        PlanetMinerUi.Show(_filterButton, filter);
        if (_recipeOpen && !_controller.CanEditRecipe || _filterOpen && !filter)
        {
            CloseEditors();
        }

        if (crafter)
        {
            _recipeButton.text = _controller.SelectedRecipe == 0 ? "레시피 선택" : $"레시피 변경 / {_controller.CurrentRecipeName}";
            _recipeApplied.text = $"현재 적용 / {_controller.CurrentRecipeName}";
        }
        if (filter)
        {
            string current = DescribeFilter(_controller.Filter, out _);
            _filterButton.text = $"입고 필터 / {current}";
            _filterApplied.text = $"현재 / {current}";
        }

        if (_recipeOpen)
        {
            if (UpdateRecipeChoices())
            {
                SelectRecipe(_recipeDraft);
            }
            UpdateRecipeApply();
            UpdateRecipeCaption();
        }
        if (_filterOpen)
        {
            UpdateFilterChoices();
            RenderFilterSelection();
        }
    }

    public void CloseEditors()
    {
        _recipeOpen = false;
        _filterOpen = false;
        UpdateEditorVisibility();
    }

    public bool TryCloseEditor()
    {
        if (!IsOpen)
        {
            return false;
        }

        CancelEditor();
        return true;
    }

    private void CancelEditor()
    {
        Button entry = _editorEntry;
        CloseEditors();
        entry?.schedule.Execute(() =>
        {
            if (!IsOpen)
            {
                entry.Focus();
            }
        });
    }

    private void UpdateEditorVisibility()
    {
        PlanetMinerUi.Show(Root, IsOpen);
        PlanetMinerUi.Show(_recipeEditor, _recipeOpen);
        PlanetMinerUi.Show(_filterEditor, _filterOpen);
        PlanetMinerUi.Show(_recipeActions, _recipeOpen);
        PlanetMinerUi.Show(_recipeFooter, _recipeOpen);
        PlanetMinerUi.Show(_filterActions, _filterOpen);
        EditorChanged?.Invoke();
    }

    private static VisualElement BuildActions(params Button[] buttons)
    {
        var row = new VisualElement();
        row.AddToClassList("pm-row");
        row.AddToClassList("pm-selection__editor-actions");
        foreach (var button in buttons)
        {
            row.Add(button);
        }
        return row;
    }

    private void ToggleRecipe()
    {
        bool open = !_recipeOpen && _controller.CanEditRecipe;
        CloseEditors();
        if (!open)
        {
            return;
        }

        _recipeOpen = true;
        _recipeSearch.SetValueWithoutNotify(string.Empty);
        _editorEntry = _recipeButton;
        _recipeDetails.SetValueWithoutNotify(false);
        _recipeDraft = _controller.SelectedRecipe;
        Render();
        FilterRecipes();
        SelectRecipe(_recipeDraft);
        UpdateEditorVisibility();
        (_recipeTiles.Count > 0 ? _recipeTiles[0] : (VisualElement)_clearRecipe).schedule.Execute(() =>
        {
            if (_recipeOpen)
            {
                FocusRecipe();
            }
        });
    }

    private void FocusRecipe()
    {
        int index = _recipeChoices.FindIndex(choice => choice.Id == _recipeDraft);
        if (_recipeTiles.Count > 0)
        {
            _recipeTiles[index >= 0 ? index : 0].Focus();
        }
    }

    public void FocusEditor()
    {
        Root.schedule.Execute(() =>
        {
            if (_recipeOpen)
            {
                FocusRecipe();
            }
            else if (_filterOpen)
            {
                _filterMode.Focus();
            }
        });
    }

    private bool UpdateRecipeChoices()
    {
        var live = _controller.Recipes;
        if (live.Count == _recipeChoices.Count)
        {
            int index = 0;
            while (index < live.Count && live[index].Id == _recipeChoices[index].Id)
            {
                index++;
            }
            if (index == live.Count)
            {
                return false;
            }
        }

        _recipeChoices.Clear();
        _recipeChoices.AddRange(live);
        if (_displayWorld != null && _displayWorld.IsCreated)
        {
            _guide = RecipeGuide.Read(_displayWorld.EntityManager);
        }
        _recipeTiles.Clear();
        _recipeGrid.Clear();
        foreach (var choice in _recipeChoices)
        {
            var tile = new BuildingInfoItemTile(_catalog, () => SelectRecipe(choice.Id)) { name = $"recipe-{choice.Id}" };
            if (choice.FluidOutputId != 0)
            {
                tile.ShowFluid(choice.FluidOutputId, choice.FluidOutputName);
            }
            else
            {
                tile.Show(choice.Output, null);
            }
            AddRecipeDetails(tile, choice);
            _recipeTiles.Add(tile);
            _recipeGrid.Add(tile);
        }
        FilterRecipes();
        return true;
    }

    private void FilterRecipes()
    {
        string[] words = RecipeGuide.Words(_recipeSearch.value);
        int count = 0;
        for (int i = 0; i < _recipeChoices.Count; i++)
        {
            var choice = _recipeChoices[i];
            bool match = words.Length == 0 || (_guide?.Find(choice.Id)?.Matches(words) ??
                choice.Title.IndexOf(_recipeSearch.value, StringComparison.OrdinalIgnoreCase) >= 0);
            PlanetMinerUi.Show(_recipeTiles[i], match);
            if (match) count++;
        }
        _recipeCount.text = $"해금된 공정 {count}/{_recipeChoices.Count}개 / 잠긴 공정은 공정 메뉴에서 검색하세요.";
    }

    private void AddRecipeDetails(BuildingInfoItemTile tile, in BuildingInfoRecipeChoice choice)
    {
        _controller.ReadRecipeStacks(choice.Id, _input, _output);
        string ingredients = FormatRecipeStacks(_input);
        tile.AddToClassList("pm-selection-recipe-option");
        tile.Add(PlanetMinerUi.Text(RecipeDisplayName(choice, _input), "pm-selection-recipe-option__name"));
        tile.Add(PlanetMinerUi.Text($"{ingredients} / {choice.CraftTime:0.##}초", "pm-selection-recipe-option__detail"));
        tile.tooltip = string.Empty;
    }

    private string RecipeDisplayName(in BuildingInfoRecipeChoice choice, List<BuildingInfoSlot> ingredients)
    {
        if (choice.DisplayName != null) return choice.DisplayName;
        foreach (var other in _recipeChoices)
        {
            if (other.Id != choice.Id && other.OutputName == choice.OutputName)
            {
                return $"{choice.OutputName} ({FormatRecipeStacks(ingredients)})";
            }
        }

        return choice.OutputName;
    }

    private static string FormatRecipeStacks(List<BuildingInfoSlot> slots)
    {
        return slots.Count == 0 ? "없음" :
            string.Join(" + ", slots.ConvertAll(slot => $"{slot.DisplayName} {BuildingInfoSlot.FormatAmount(slot.Quantity)}" +
                (slot.FluidId == 0 ? "개" : " 유체 단위") + (slot.IsCatalyst ? " (촉매 유지)" : "")));
    }

    private void SelectRecipe(int id)
    {
        _recipeDraft = id;
        int index = _recipeChoices.FindIndex(choice => choice.Id == id);
        for (int tile = 0; tile < _recipeTiles.Count; tile++)
        {
            _recipeTiles[tile].SetSelected(tile == index);
        }

        _clearRecipe.SetEnabled(id != 0);
        UpdateRecipeApply();
        UpdateRecipeCaption();
        PlanetMinerUi.Show(_recipeDetails, false);
        if (index < 0)
        {
            _recipeSummary.text = id == 0 ? "레시피 없음" : "이 레시피를 선택할 수 없습니다.";
            PlanetMinerUi.Show(_recipeTime, false);
            PlanetMinerUi.Show(_recipeInput.Root, false);
            PlanetMinerUi.Show(_recipeOutput.Root, false);
            return;
        }

        var recipe = _recipeChoices[index];
        _controller.ReadRecipeStacks(id, _input, _output);
        string conditions = _guide?.Find(id)?.Conditions;
        bool catalyst = _input.Exists(slot => slot.IsCatalyst);
        bool hasDetails = _input.Count + _output.Count > 2 || !string.IsNullOrEmpty(conditions) || catalyst;
        _recipeSummary.text = hasDetails ?
            $"{FormatLeadStack(_input)} → {FormatLeadStack(_output)} / {recipe.CraftTime:0.##}초" :
            $"{FormatRecipeStacks(_input)} → {FormatRecipeStacks(_output)} / {recipe.CraftTime:0.##}초";
        PlanetMinerUi.Show(_recipeDetails, hasDetails);
        _recipeTime.text = $"제작 시간  {recipe.CraftTime:0.##}초";
        if (catalyst) _recipeTime.text += "\n촉매 유지 / " + FormatRecipeStacks(_input.FindAll(slot => slot.IsCatalyst));
        if (!string.IsNullOrEmpty(conditions)) _recipeTime.text += "\n" + conditions;
        PlanetMinerUi.Show(_recipeTime, true);
        _recipeInput.Render(_input);
        _recipeOutput.Render(_output);
    }

    private void UpdateRecipeCaption()
    {
        if (_recipeDraft == _controller.SelectedRecipe)
        {
            _recipeTitle.text = $"현재 레시피 / {_controller.CurrentRecipeName}";
            return;
        }
        int index = _recipeChoices.FindIndex(choice => choice.Id == _recipeDraft);
        _recipeTitle.text = index >= 0 ? $"변경 예정 / {_recipeChoices[index].Title}" : "변경 예정 / 레시피 해제";
    }

    private static string FormatLeadStack(List<BuildingInfoSlot> slots)
    {
        if (slots.Count == 0)
        {
            return "없음";
        }
        var slot = slots[0];
        string unit = slot.FluidId == 0 ? "개" : " 유체 단위";
        string first = $"{slot.DisplayName} {BuildingInfoSlot.FormatAmount(slot.Quantity)}{unit}";
        return slots.Count == 1 ? first : $"{first} 외 {slots.Count - 1}종";
    }

    private void UpdateRecipeApply() => _applyRecipe.SetEnabled(_controller.CanEditRecipe &&
        _recipeDraft != _controller.SelectedRecipe && (_recipeDraft == 0 || _recipeChoices.Exists(choice => choice.Id == _recipeDraft)));

    private void ApplyRecipe()
    {
        if (SubmitDraft() != Entity.Null)
        {
            CancelEditor();
        }
    }

    private void ToggleFilter()
    {
        if (_filterOpen)
        {
            CancelEditor();
            return;
        }
        OpenFilter(_filterButton);
    }

    public void OpenFilter(Button entry)
    {
        if (!_controller.HasEditableFilter)
        {
            return;
        }
        CloseEditors();
        _editorEntry = entry;
        _filterOpen = true;
        _filterSelectionDetails.SetValueWithoutNotify(false);
        _filterDraft = _controller.Filter.Mask;
        _filterMode.index = (int)_controller.Filter.Mode;
        UpdateFilterChoices();
        RenderFilterSelection();
        UpdateEditorVisibility();
        _filterMode.schedule.Execute(() =>
        {
            if (_filterOpen)
            {
                _filterMode.Focus();
            }
        });
    }

    private bool UpdateFilterChoices()
    {
        if (_filterTypes.Count == _controller.ItemTypes.Count)
        {
            int index = 0;
            while (index < _filterTypes.Count && _filterTypes[index] == _controller.ItemTypes[index])
            {
                index++;
            }
            if (index == _filterTypes.Count)
            {
                return false;
            }
        }

        _filterTypes.Clear();
        _filterTypes.AddRange(_controller.ItemTypes);
        _filterTiles.Clear();
        _filterGrid.Clear();
        foreach (ItemIndex type in _filterTypes)
        {
            var tile = new BuildingInfoItemTile(_catalog, () => SetFilterItem(type, !_filterDraft.IsSet((int)type))) { name = $"filter-{type}" };
            tile.Show(type, null);
            tile.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 1)
                {
                    evt.StopPropagation();
                }
            });
            tile.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 1)
                {
                    evt.StopPropagation();
                    SetFilterItem(type, false);
                }
            });
            _filterTiles.Add(tile);
            _filterGrid.Add(tile);
        }
        return true;
    }

    private void SetFilterItem(ItemIndex type, bool selected)
    {
        if (_filterMode.index == (int)StorageFilterMode.AllowAll)
        {
            return;
        }
        _filterDraft.Set((int)type, selected);
        RenderFilterSelection();
    }

    private void RenderFilterSelection()
    {
        bool usesList = _filterMode.index != (int)StorageFilterMode.AllowAll;
        _filterGrid.SetEnabled(usesList);
        for (int index = 0; index < _filterTiles.Count; index++)
        {
            bool selected = usesList && _filterDraft.IsSet((int)_filterTypes[index]);
            _filterTiles[index].SetSelected(selected);
        }
        var draft = DraftFilter;
        string summary = DescribeFilter(draft, out var names);
        bool changed = FilterChanged(draft);
        _filterSummary.text = changed ? $"변경 후 / {summary}" : $"현재와 같음 / {summary}";
        bool blocksAll = draft.Mode == StorageFilterMode.Whitelist && names.Count == 0;
        _filterSummary.EnableInClassList("pm-warning", blocksAll);
        if (blocksAll)
        {
            _filterSummary.text += "\n벨트와 드론이 품목을 입고할 수 없습니다.";
        }
        DescribeFilter(_controller.Filter, out var currentNames);
        bool moreCurrent = currentNames.Count > 2;
        bool moreDraft = names.Count > 2;
        PlanetMinerUi.Show(_filterSelectionDetails, moreCurrent || moreDraft);
        string currentList = moreCurrent ? $"현재 / {string.Join(", ", currentNames)}" : string.Empty;
        string draftList = moreDraft && changed ? $"변경 후 / {string.Join(", ", names)}" : string.Empty;
        _filterSelectionNames.text = moreCurrent && moreDraft && changed ? $"{currentList}\n{draftList}" : currentList + draftList;
        _applyFilter.SetEnabled(changed && _controller.HasEditableFilter);
    }

    private void ApplyFilter()
    {
        if (SubmitDraft() != Entity.Null)
        {
            CancelEditor();
        }
    }

    private StorageFilter DraftFilter => new((StorageFilterMode)_filterMode.index) { Mask = _filterDraft };

    private bool FilterChanged(in StorageFilter draft) => draft.Mode != _controller.Filter.Mode ||
        draft.Mode != StorageFilterMode.AllowAll && !draft.Mask.Equals(_controller.Filter.Mask);

    private string DescribeFilter(in StorageFilter filter, out List<string> names)
    {
        names = new List<string>();
        if (filter.Mode == StorageFilterMode.AllowAll)
        {
            return "전체 허용";
        }
        foreach (var item in _controller.ItemTypes)
        {
            if (filter.Mask.IsSet((int)item))
            {
                names.Add(BuildingInfoItemCatalog.GetName(item));
            }
        }
        if (names.Count == 0)
        {
            return filter.Mode == StorageFilterMode.Whitelist ? "모든 입고 차단" : "전체 허용 / 차단 품목 없음";
        }
        string mode = BuildingInfoController.FilterModeName(filter.Mode);
        return names.Count > 2 ? $"{mode} / {names.Count}개 품목" : filter.Mode == StorageFilterMode.Whitelist ?
            $"{string.Join(", ", names)}만 허용" : $"{string.Join(", ", names)} 차단";
    }

    public Entity SubmitDraft()
    {
        if (!HasChanges || !CanApply)
        {
            return Entity.Null;
        }
        return _controller.SubmitSettings(_recipeOpen ? new PlannedBuildingSettings { HasRecipe = true, RecipeId = _recipeDraft } :
            new PlannedBuildingSettings { HasStorageFilter = true, Filter = DraftFilter });
    }
}
