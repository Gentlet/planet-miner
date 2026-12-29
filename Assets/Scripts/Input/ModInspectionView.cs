using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>미리보기 World를 폐기한 뒤에도 읽을 수 있는 진단과 표본만 표시한다.</summary>
internal sealed class ModInspectionView
{
    private readonly VisualElement _screen;
    private readonly Label _summary;
    private readonly ScrollView _rows;
    private readonly TextField _search;
    private readonly Button _back;
    private readonly Button[] _tabs;
    private readonly Button _selectSeed;
    private readonly Action<uint> _useSeed;
    private ModInspectionReport _report;
    private int _tab;

    internal bool IsOpen => _report != null;

    internal ModInspectionView(VisualElement root, Action dismiss, Action<uint> selectSeed)
    {
        _useSeed = selectSeed;
        var panel = GameSessionStartView.AddModal(root, "inspection-screen", "모드 미리보기", out _screen);
        panel.AddToClassList("pm-mod-manager");
        _summary = PlanetMinerUi.Text("", "pm-caption", "inspection-summary");
        panel.Add(_summary);
        var tabs = new VisualElement();
        tabs.AddToClassList("pm-wrap");
        tabs.AddToClassList("pm-session-actions");
        panel.Add(tabs);
        _tabs = new[]
        {
            PlanetMinerUi.Button("점검", () => Select(0), name: "inspection-issues"),
            PlanetMinerUi.Button("자원 분포", () => Select(1), name: "inspection-terrain"),
            PlanetMinerUi.Button("진행 순서", () => Select(2), name: "inspection-route"),
            PlanetMinerUi.Button("저장과 비교", () => Select(3), name: "inspection-packs")
        };
        foreach (var tab in _tabs) tabs.Add(tab);
        _search = new TextField("결과 검색") { name = "inspection-search" };
        _search.RegisterValueChangedCallback(_ => Refresh());
        panel.Add(_search);
        _rows = new ScrollView(ScrollViewMode.Vertical) { name = "inspection-rows" };
        _rows.style.flexGrow = 1;
        _rows.style.flexShrink = 1;
        _rows.style.marginTop = 10;
        panel.Add(_rows);
        var commands = new VisualElement();
        commands.AddToClassList("pm-wrap");
        commands.AddToClassList("pm-session-actions");
        panel.Add(commands);
        _selectSeed = PlanetMinerUi.Button("새 게임 시드로 사용", () =>
        {
            if (_report == null) return;
            _useSeed(_report.Seed);
            _selectSeed.text = $"시드 {_report.Seed} 선택됨";
            _selectSeed.SetEnabled(false);
        }, name: "inspection-select-seed");
        if (_useSeed != null) commands.Add(_selectSeed);
        _back = PlanetMinerUi.Button("목록으로", dismiss, name: "inspection-back");
        commands.Add(_back);
        Close();
    }

    internal void Open(ModInspectionReport report, int slot)
    {
        _report = report;
        _summary.text = $"슬롯 {slot:00} / 시드 {report.Seed} / 후보 월드 준비 성공 / 주의 {report.Issues.Count}건\n" +
            "현재 월드와 파일을 유지합니다. 새 게임 시드 선택은 타이틀 입력란에만 반영됩니다.";
        _selectSeed.text = "새 게임 시드로 사용";
        _selectSeed.SetEnabled(true);
        _search.SetValueWithoutNotify(string.Empty);
        PlanetMinerUi.Show(_screen, true);
        Select(0);
        _back.Focus();
    }

    internal void Close()
    {
        _report = null;
        _rows.Clear();
        PlanetMinerUi.Show(_screen, false);
    }

    private void Select(int tab)
    {
        _tab = tab;
        for (int i = 0; i < _tabs.Length; i++)
        {
            _tabs[i].EnableInClassList("pm-button--accent", i == tab);
        }
        Refresh();
    }

    private void Refresh()
    {
        if (_report == null) return;
        _rows.Clear();
        IReadOnlyList<string> rows = _tab switch
        {
            1 => _report.Terrain,
            2 => _report.Route,
            3 => _report.Packs,
            _ => _report.Issues
        };
        string query = _search.value.Trim();
        foreach (string row in rows)
        {
            if (row.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Append(row);
            }
        }
        if (_rows.contentContainer.childCount == 0)
        {
            Append(query.Length == 0 ? "발견된 문제가 없습니다. 배치와 운송, 실제 생산은 새 게임에서 확인하세요." : "일치하는 결과가 없습니다.");
        }
        _rows.scrollOffset = Vector2.zero;
    }

    private void Append(string text)
    {
        Label line = PlanetMinerUi.Text(text, "pm-text");
        line.enableRichText = false;
        line.style.whiteSpace = WhiteSpace.Normal;
        line.style.flexShrink = 0;
        line.AddToClassList("pm-mod-card");
        _rows.Add(line);
    }
}
