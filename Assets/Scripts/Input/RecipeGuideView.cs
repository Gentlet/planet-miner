using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>전체 레시피를 조사하고 공급망을 따라간다. 잠긴 공정에서도 해금 연구를 열 수 있다.</summary>
internal sealed class RecipeGuideView
{
    private const int PageSize = 12;
    private readonly Action<int> _research;
    private readonly TextField _search;
    private readonly Label _summary;
    private readonly ScrollView _rows;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Toggle _unlocked;
    private BuildingInfoItemCatalog _textures;
    private World _world;
    private RecipeGuide _guide;
    private string _materialKey;
    private int _offset;

    internal RecipeGuideView(VisualElement page, Action<int> research)
    {
        _research = research;
        page.Add(PlanetMinerUi.Text("이름, 영구 키, 건물, 재료, 산출물, 해금 연구를 함께 검색합니다.", "pm-caption"));
        _search = new TextField("검색") { name = "guide-search" };
        _search.RegisterValueChangedCallback(_ =>
        {
            _materialKey = null;
            Show(0);
        });
        page.Add(_search);
        _unlocked = new Toggle("해금된 공정만") { name = "guide-unlocked" };
        _unlocked.RegisterValueChangedCallback(_ => Show(0));
        page.Add(_unlocked);
        _rows = new ScrollView { name = "guide-rows" };
        _rows.AddToClassList("overview-grow");
        page.Add(_rows);
        var paging = new VisualElement();
        paging.AddToClassList("pm-row");
        _previous = PlanetMinerUi.Button("이전", () => Show(_offset - PageSize), name: "guide-prev");
        _next = PlanetMinerUi.Button("다음", () => Show(_offset + PageSize), name: "guide-next");
        _summary = PlanetMinerUi.Text("", "pm-caption", "guide-summary");
        _summary.AddToClassList("overview-grow");
        paging.Add(_previous);
        paging.Add(_summary);
        paging.Add(_next);
        page.Add(paging);
    }

    internal void Clear()
    {
        _rows.Clear();
        _summary.text = string.Empty;
        _guide = null;
        _materialKey = null;
        _world = null;
        _search.SetValueWithoutNotify(string.Empty);
        _unlocked.SetValueWithoutNotify(false);
    }

    internal void Refresh()
    {
        var world = World.DefaultGameObjectInjectionWorld;
        if (!ReferenceEquals(world, _world)) Clear();
        if (world == null || !world.IsCreated) return;
        _world = world;
        if (_guide == null)
        {
            _guide = RecipeGuide.Read(world.EntityManager);
            Show(0);
        }
        else if (_guide.RefreshUnlocks(world.EntityManager))
        {
            Show(_offset);
        }
    }

    // 연관 품목 링크는 동일한 키의 입출력과 촉매만 찾는다. 검색창을 편집하면 일반 부분 검색으로 돌아간다.
    private void FollowMaterial(string key)
    {
        _materialKey = key;
        _search.SetValueWithoutNotify(key);
        Show(0);
    }

    private void Show(int offset)
    {
        if (_guide == null) return;
        var terms = RecipeGuide.Words(_search.value);
        var matches = _guide.Entries.Where(e => (!_unlocked.value || e.Unlocked) &&
                (_materialKey == null ? e.Matches(terms) : e.Links.Any(link => link.Key == _materialKey)))
            .OrderByDescending(e => e.Unlocked).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        _offset = offset < 0 || offset >= matches.Count ? 0 : offset;
        int end = Math.Min(_offset + PageSize, matches.Count);
        string count = matches.Count == 0 ? "일치하는 공정 없음" : $"{_offset + 1}~{end} / {matches.Count}개";
        _summary.text = _materialKey == null ? count : $"연관 공정 / {count}";
        _previous.SetEnabled(_offset > 0);
        _next.SetEnabled(end < matches.Count);
        _rows.Clear();
        for (int i = _offset; i < end; i++) AddRow(matches[i]);
        _rows.scrollOffset = Vector2.zero;
    }

    private void AddRow(RecipeGuide.Entry entry)
    {
        _textures ??= new BuildingInfoItemCatalog();
        var card = PlanetMinerUi.Section(_rows, null);
        card.name = "guide-recipe-" + entry.Id;
        card.style.flexShrink = 0;
        var heading = new VisualElement();
        heading.AddToClassList("pm-row");
        var image = new Image
        {
            image = entry.IconFluid != 0 ? _textures.GetFluidTexture(entry.IconFluid) : _textures.GetTexture(entry.IconItem),
            scaleMode = ScaleMode.ScaleToFit,
            pickingMode = PickingMode.Ignore
        };
        image.style.width = 34;
        image.style.height = 34;
        image.style.marginRight = 8;
        heading.Add(image);
        var title = PlanetMinerUi.Text(entry.Title, "pm-section__title");
        title.style.whiteSpace = WhiteSpace.Normal;
        title.style.flexShrink = 1;
        heading.Add(title);
        card.Add(heading);
        card.Add(PlanetMinerUi.Text(entry.Key, "pm-caption"));
        card.Add(PlanetMinerUi.Text($"{entry.Building} / 기본 {entry.Seconds:0.###}초 / {(entry.Unlocked ? "해금" : "잠김")}", "pm-status"));
        card.Add(PlanetMinerUi.Text($"투입  {entry.Inputs}\n산출  {entry.Outputs}", "pm-text"));
        if (entry.Conditions.Length > 0) card.Add(PlanetMinerUi.Text(entry.Conditions, "pm-caption"));
        var links = new Foldout { text = "연관 공정과 연구", value = false };
        var actions = new VisualElement();
        actions.AddToClassList("pm-wrap");
        foreach (var link in entry.Links)
        {
            actions.Add(PlanetMinerUi.Button(link.Label, () => FollowMaterial(link.Key)));
        }
        links.Add(actions);
        if (entry.ResearchId > 0)
        {
            var button = PlanetMinerUi.Button("연구 / " + entry.Research, () => _research(entry.ResearchId), name: "guide-research-" + entry.Id);
            button.style.whiteSpace = WhiteSpace.Normal;
            links.Add(button);
        }
        else links.Add(PlanetMinerUi.Text(entry.Research, "pm-caption"));
        card.Add(links);
    }
}
