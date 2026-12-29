using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>타이틀, 초기화 오류, 타이틀 복귀 실패 화면에서 연다. 적용 요청을 내기 전까지 행 선택은 현재 세션과 파일을 변경하지 않는다.</summary>
internal sealed class ModManagerView
{
    private static readonly (string Label, ModLanguageEnum Language)[] Languages =
    {
        ("원문", ModLanguageEnum.Original),
        ("시스템 언어", ModLanguageEnum.Automatic),
        ("한국어", ModLanguageEnum.Korean),
        ("English", ModLanguageEnum.English)
    };

    private readonly VisualElement _screen;
    private readonly ScrollView _list;
    private readonly Label _heading;
    private readonly Label _summary;
    private readonly Label _message;
    private readonly ScrollView _diagnostic;
    private readonly Button _match;
    private readonly Button _apply;
    private readonly Button _refresh;
    private readonly Button _inspect;
    private readonly TextField _seed;
    private readonly DropdownField _language;
    private readonly ModInspectionView _report;
    private int _slotNumber;
    private readonly Action<ModSelection> _submit;
    private readonly Action _dismiss;
    private readonly Dictionary<ModSource, Toggle> _checks = new();
    private readonly string _directory;
    private bool _returnToTitle;
    private ModSelection _draft;
    private ContentPackSet _saved;
    private bool _busy;

    internal bool IsOpen { get; private set; }
    internal bool IsInspecting { get; private set; }
    internal uint? PreviewSeed { get; private set; }
    internal const string SeedError = "시드는 1부터 4294967295까지의 정수입니다. 비우면 기본값을 사용합니다.";

    internal ModManagerView(VisualElement root, Action<ModSelection> submit, Action dismiss, string directory,
        Action<uint> selectSeed = null)
    {
        _submit = submit;
        _dismiss = dismiss;
        _directory = directory;
        var panel = GameSessionStartView.AddModal(root, "mod-screen", "모드 관리", out _screen);
        panel.AddToClassList("pm-mod-manager");
        _heading = PlanetMinerUi.Text("", "pm-caption", "mod-current");
        panel.Add(_heading);
        var tools = Actions(panel);
        tools.Add(PlanetMinerUi.Button("모드 폴더 열기", OpenFolder, name: "mod-folder"));
        _refresh = PlanetMinerUi.Button("새로고침", Refresh, name: "mod-refresh");
        tools.Add(_refresh);
        _seed = new TextField("시드") { name = "mod-seed" };
        _seed.style.width = 178;
        _seed.labelElement.style.minWidth = 38;
        _seed.labelElement.style.width = 38;
        tools.Add(_seed);
        _inspect = PlanetMinerUi.Button("미리보기", Inspect, name: "mod-inspect");
        tools.Add(_inspect);
        _list = new ScrollView(ScrollViewMode.Vertical) { name = "mod-list" };
        panel.Add(_list);
        _language = new DropdownField("모드 표시 언어", Languages.Select(option => option.Label).ToList(), 0)
        {
            name = "mod-language"
        };
        _language.RegisterValueChangedCallback(_ => ChangeLanguage());
        panel.Add(_language);
        _summary = PlanetMinerUi.Text("", "pm-caption", "mod-summary");
        panel.Add(_summary);
        _message = PlanetMinerUi.Text("", "pm-status", "mod-message");
        _message.enableRichText = false;
        _diagnostic = new ScrollView(ScrollViewMode.Vertical) { name = "mod-diagnostic" };
        _diagnostic.Add(_message);
        panel.Add(_diagnostic);
        var commands = Actions(panel);
        _match = PlanetMinerUi.Button("저장에 맞추기", MatchSave, name: "mod-match");
        commands.Add(_match);
        commands.Add(PlanetMinerUi.Button("전체 끄기", DisableAll, name: "mod-none"));
        commands.Add(PlanetMinerUi.Button("취소", _dismiss, name: "mod-cancel"));
        _apply = PlanetMinerUi.Button("검증 후 적용", Apply, "pm-button--accent", "mod-apply");
        commands.Add(_apply);
        _report = new ModInspectionView(root, CloseInspection, selectSeed);
        Close();
    }

    private static VisualElement Actions(VisualElement panel)
    {
        var row = new VisualElement();
        row.AddToClassList("pm-wrap");
        row.AddToClassList("pm-session-actions");
        panel.Add(row);
        return row;
    }

    internal void UpdateSlot(ContentPackSet current, ContentPackSet saved, bool slotReadable)
    {
        _saved = saved;
        _match.SetEnabled(slotReadable);
        _heading.text = $"슬롯 {_slotNumber:00} / 현재 적용 {current?.Packs.Count ?? 0}개   /   " +
            (slotReadable ? $"저장에 사용된 모드 {saved?.Packs.Count ?? 0}개" : "사용 가능한 저장 기록 없음");
    }

    internal void Open(ContentPackSet current, ContentPackSet saved, bool slotReadable, bool returnToTitle = false,
        int slotNumber = 1, string seed = null)
    {
        IsOpen = true;
        _slotNumber = slotNumber;
        _seed.SetValueWithoutNotify(seed ?? string.Empty);
        _returnToTitle = returnToTitle;
        _apply.text = returnToTitle ? "검증 후 타이틀 복귀" : "검증 후 적용";
        UpdateSlot(current, saved, slotReadable);
        PlanetMinerUi.Show(_screen, true);
        Refresh();
        _refresh.schedule.Execute(() =>
        {
            if (IsOpen) _refresh.Focus();
        });
    }

    internal void Close()
    {
        IsOpen = false;
        IsInspecting = false;
        _report.Close();
        _draft = null;
        _saved = null;
        _checks.Clear();
        _list.Clear();
        SetBusy(false);
        PlanetMinerUi.Show(_screen, false);
    }

    internal bool HandleBack()
    {
        if (!IsOpen) return false;
        if (_report.IsOpen) CloseInspection();
        else if (!_busy) _dismiss();
        return true;
    }

    private void Refresh()
    {
        _list.Clear();
        _checks.Clear();
        _draft = null;
        _summary.text = string.Empty;
        _apply.SetEnabled(false);
        _inspect.SetEnabled(false);
        try
        {
            _draft = ModSelection.Discover(_directory, allowRecovery: true);
            _language.SetValueWithoutNotify(Languages.Single(option => option.Language == _draft.Language).Label);
            RebuildRows();
            _apply.SetEnabled(true);
            _inspect.SetEnabled(true);
            string hint = _returnToTitle
                ? "검증에 성공하면 추가 저장 없이 타이틀로 돌아갑니다. 취소하면 현재 게임을 유지합니다."
                : "미리보기로 진행 경로와 자원 분포를 확인하세요. 시드를 비우면 기본값을 씁니다.";
            ShowMessage(_draft.Warning ?? hint, _draft.Warning != null);
        }
        catch (Exception error)
        {
            ShowMessage(error.Message, true);
        }
    }

    private void ChangeLanguage()
    {
        if (_busy || _draft == null || _language.index < 0) return;
        _draft.SetLanguage(Languages.Single(option => option.Label == _language.value).Language);
        RebuildRows();
        ShowMessage("번역이 없는 항목에는 원문을 표시합니다. 검증 후 적용하면 다음 월드부터 사용합니다.");
    }

    private void RebuildRows()
    {
        _list.Clear();
        _checks.Clear();
        foreach (var source in _draft.Sources) AddRow(source);
        if (_draft.Sources.Count == 0)
        {
            _list.Add(PlanetMinerUi.Text("설치된 모드가 없습니다. 모드 폴더에 manifest.json을 담은 폴더를 넣고 새로고침하세요.", "pm-caption"));
        }
        SyncChoices();
    }

    private void AddRow(ModSource source)
    {
        var card = new VisualElement { name = "mod-" + source.SourceId };
        card.AddToClassList("pm-mod-card");
        var line = new VisualElement();
        line.AddToClassList("pm-row");
        card.Add(line);
        var toggle = new Toggle { name = "mod-enabled" };
        toggle.AddToClassList("pm-mod-switch");
        line.Add(toggle);
        var heading = PlanetMinerUi.Text(source.Label, "pm-section__title");
        heading.enableRichText = false;
        line.Add(heading);
        var detail = PlanetMinerUi.Text("", "pm-caption");
        detail.enableRichText = false;
        card.Add(detail);
        _list.Add(card);
        _checks.Add(source, toggle);
        toggle.RegisterValueChangedCallback(change =>
        {
            if (_busy || _draft == null) return;
            _draft.SetEnabled(source, change.newValue);
            SyncChoices();
        });
        try
        {
            var manifest = source.Read(null, readImages: false);
            heading.text = $"{manifest.Title}   {manifest.Version}";
            string dependencies = string.Join(", ", manifest.Dependencies.Select(p => $"{p.Key} {p.Value}"));
            detail.text = "로컬 / " + source.Label +
                (manifest.Title == manifest.Id ? "" : $" / {manifest.Id}") +
                (string.IsNullOrEmpty(manifest.Description) ? "" : "\n" + manifest.Description) +
                (string.IsNullOrEmpty(dependencies) ? "" : "\n필요한 모드 / " + dependencies);
        }
        catch (InvalidDataException error)
        {
            detail.text = error.Message;
            detail.AddToClassList("pm-warning");
        }
    }

    private void SyncChoices()
    {
        if (_draft == null) return;
        foreach (var pair in _checks)
        {
            pair.Value.SetValueWithoutNotify(_draft.IsEnabled(pair.Key));
        }
        int count = _draft.Enabled.Count();
        _summary.text = $"선택 {count}개 / 설치 {_checks.Count}개     같은 모드의 여러 버전은 하나만 선택하세요.";
    }

    private void MatchSave()
    {
        if (_draft == null || _busy) return;
        try
        {
            _draft.MatchSave(_saved);
            SyncChoices();
            ShowMessage("저장에 맞게 선택했습니다. 적용 시 최신 저장과 다시 대조합니다.");
        }
        catch (Exception error)
        {
            ShowMessage(error.Message, true);
        }
    }

    private void DisableAll()
    {
        if (_draft == null || _busy) return;
        foreach (var source in _draft.Sources) _draft.SetEnabled(source, false);
        SyncChoices();
        ShowMessage("모두 해제했습니다. 검증 후 적용하면 기본 게임으로 돌아갑니다.");
    }

    private void Apply()
    {
        if (_draft == null || _busy) return;
        SetBusy(true);
        ShowMessage("선택한 모드와 게임 데이터를 확인하고 있습니다.");
        _submit(_draft);
    }

    internal static bool TryReadSeed(string text, out uint? seed)
    {
        seed = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!uint.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint parsed) || parsed == 0)
        {
            return false;
        }
        seed = parsed;
        return true;
    }

    private void Inspect()
    {
        if (_draft == null || _busy) return;
        if (!TryReadSeed(_seed.value, out uint? seed))
        {
            ShowMessage(SeedError, true);
            _seed.Focus();
            return;
        }
        PreviewSeed = seed;
        IsInspecting = true;
        SetBusy(true);
        ShowMessage("미리보기용 월드에서 설정과 프리팹을 확인하고 있습니다.");
        _submit(_draft);
    }

    internal void ShowInspection(ModInspectionReport report)
    {
        SetBusy(false);
        IsInspecting = false;
        PlanetMinerUi.Show(_screen, false);
        _report.Open(report, _slotNumber);
        ShowMessage("점검을 마쳤습니다. 선택을 반영하려면 검증 후 적용하세요.");
    }

    private void CloseInspection()
    {
        _report.Close();
        PlanetMinerUi.Show(_screen, true);
        _inspect.Focus();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _screen.SetEnabled(!busy);
    }

    internal void ReportFailure(string message)
    {
        IsInspecting = false;
        SetBusy(false);
        ShowMessage(message, true);
    }

    private void ShowMessage(string message, bool warning = false)
    {
        _message.text = message;
        _diagnostic.scrollOffset = Vector2.zero;
        _message.EnableInClassList("pm-warning", warning);
    }

    private void OpenFolder()
    {
        try
        {
            var directory = Directory.CreateDirectory(_directory);
            LocalContentLoader.CheckPath(directory);
            Application.OpenURL(new Uri(directory.FullName).AbsoluteUri);
        }
        catch (Exception error)
        {
            ShowMessage(error.Message, true);
        }
    }
}
