using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

internal sealed class BuildingInfoItemCatalog
{
    [Serializable]
    private sealed class ItemTextures
    {
        public ItemTexture[] Items = Array.Empty<ItemTexture>();
    }

    [Serializable]
    private sealed class ItemTexture
    {
        public string ItemType = string.Empty;
        public string TextureResourcePath = string.Empty;
    }

    private readonly Dictionary<ItemIndex, string> _paths = new();
    private Dictionary<int, string> _fluidPaths;
    private readonly Dictionary<string, Texture2D> _textures = new();

    public BuildingInfoItemCatalog()
    {
        var asset = Resources.Load<TextAsset>(ItemConfigInitSystem.DefaultResourcePath);
        if (asset == null)
        {
            return;
        }

        var config = JsonUtility.FromJson<ItemTextures>(asset.text);
        if (config?.Items == null)
        {
            return;
        }

        foreach (var item in config.Items)
        {
            if (Enum.TryParse(item.ItemType, out BuiltInItemEnum type) && !string.IsNullOrEmpty(item.TextureResourcePath))
            {
                _paths[type] = item.TextureResourcePath;
            }
        }
    }

    // HUD는 활성 World만 표시한다. 후보 World의 데이터를 전역 캐시에 넣지 않는다.
    private static PackItem ReadPackItem(ItemIndex type)
    {
        var world = Unity.Entities.World.DefaultGameObjectInjectionWorld;
        return world != null && world.IsCreated
            ? world.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.FindItem(type)
            : null;
    }

    public Texture2D GetTexture(ItemIndex type)
    {
        if (type.Value > ItemIndex.BuiltInCount)
        {
            var item = ReadPackItem(type);
            if (item?.Image != null)
            {
                return PackVisuals.Current?.Texture(item.Image);
            }
            type = item?.Template ?? ItemIndex.None;
        }
        return _paths.TryGetValue(type, out var path) ? LoadTexture(path) : null;
    }

    public Texture2D GetFluidTexture(int fluidId)
    {
        _fluidPaths ??= FluidConfigLoader.ReadTexturePaths();
        // 팩 번호는 다음 World에서 다른 유체에 배정될 수 있으므로 외부 이미지는 경로 캐시에 넣지 않는다.
        return _fluidPaths.TryGetValue(fluidId, out var path) ? LoadTexture(path) : PackVisuals.Current?.FluidIcon(fluidId);
    }

    private Texture2D LoadTexture(string path)
    {
        if (!_textures.TryGetValue(path, out var texture))
        {
            texture = Resources.Load<Texture2D>(path);
            _textures[path] = texture;
        }
        return texture;
    }

    public static string GetName(ItemIndex item) => item.Value switch
    {
        (int)BuiltInItemEnum.Iron_Ore => "철광석",
        (int)BuiltInItemEnum.Copper_Ore => "구리 광석",
        (int)BuiltInItemEnum.Coal => "석탄",
        (int)BuiltInItemEnum.Stone => "돌",
        (int)BuiltInItemEnum.Iron => "철",
        (int)BuiltInItemEnum.Copper => "구리",
        (int)BuiltInItemEnum.Iron_Stick => "철 막대",
        (int)BuiltInItemEnum.Copper_Stick => "구리 막대",
        (int)BuiltInItemEnum.Drone => "드론",
        (int)BuiltInItemEnum.None => "빈 칸",
        _ => ReadPackItem(item)?.DisplayName ?? "품목 정보 준비 중"
    };
}

internal sealed class BuildingInfoItemTile : Button
{
    private readonly BuildingInfoItemCatalog _catalog;
    private readonly Image _icon;
    private readonly Label _name;
    private readonly Label _value;
    private readonly Label _check;

    public BuildingInfoItemTile(BuildingInfoItemCatalog catalog, Action action = null) : base(action)
    {
        _catalog = catalog;
        AddToClassList("pm-selection-tile");
        EnableInClassList("pm-selection-tile--interactive", action != null);
        _icon = new Image { name = "icon", pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit };
        _icon.AddToClassList("pm-selection-tile__icon");
        Add(_icon);
        _name = PlanetMinerUi.Text(string.Empty, "pm-selection-tile__name", "item-name");
        Add(_name);
        _value = PlanetMinerUi.Text(string.Empty, "pm-selection-tile__value", "quantity");
        Add(_value);
        _check = PlanetMinerUi.Text("✓", "pm-selection-tile__check", "item-selected");
        Add(_check);
        SetSelected(false);
        PlanetMinerUi.AttachTooltip(this, () => tooltip);
    }

    public void Show(ItemIndex type, string value, string description = null, bool marked = false)
    {
        string label = type == ItemIndex.None ? null : BuildingInfoItemCatalog.GetName(type);
        ShowTexture(_catalog.GetTexture(type), label, value, description, marked);
    }

    public void ShowFluid(int fluidId, string label, string value = null, string description = null)
    {
        ShowTexture(_catalog.GetFluidTexture(fluidId), label, value, description ?? label, false);
    }

    private void ShowTexture(Texture2D texture, string label, string value, string description, bool marked)
    {
        EnableInClassList("pm-selection-tile--filled", label != null || !string.IsNullOrEmpty(value));
        EnableInClassList("pm-selection-tile--reserved", marked);
        _icon.image = texture;
        text = texture == null ? label ?? string.Empty : string.Empty;
        _name.text = label;
        PlanetMinerUi.Show(_name, texture != null && !string.IsNullOrEmpty(label));
        tooltip = description ?? label ?? "빈 슬롯";
        _value.text = value;
        PlanetMinerUi.Show(_value, !string.IsNullOrEmpty(value));
    }

    public void SetSelected(bool selected)
    {
        EnableInClassList("pm-selection-tile--selected", selected);
        PlanetMinerUi.Show(_check, selected);
    }

    public void SetGhost(bool ghost) => EnableInClassList("pm-selection-tile--ghost", ghost);

    public static VisualElement NewGrid(string name)
    {
        var grid = new VisualElement { name = name };
        grid.AddToClassList("pm-grid");
        grid.AddToClassList("pm-selection-grid");
        return grid;
    }
}
