using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>목록은 저장 자체의 정보만 보여 준다. 선택 후 타이틀이 본 파일과 활성 모드를 다시 검사한다.</summary>
internal sealed class GameSaveSlotPicker
{
    private readonly VisualElement _screen;
    private readonly Button _cancel;
    private readonly ScrollView _list;
    private readonly Button[] _choices = new Button[GameSaveSlot.SlotCount];
    private readonly Label[] _details = new Label[GameSaveSlot.SlotCount];
    private readonly Foldout[] _packLists = new Foldout[GameSaveSlot.SlotCount];
    private readonly Label[] _packDetails = new Label[GameSaveSlot.SlotCount];
    private readonly Button[] _deleteButtons = new Button[GameSaveSlot.SlotCount];
    private readonly bool[] _deletable = new bool[GameSaveSlot.SlotCount];
    private readonly Label _message;
    private readonly VisualElement _confirmation;
    private readonly Label _description;
    private readonly Button _cancelDelete;
    private readonly Button _confirmDelete;
    private readonly Func<bool> _canDelete;
    private readonly Action<int, GameSaveStatusEnum> _onDeletion;
    private GameSaveSlot _target;
    private Task<(GameWorldReadResult Summary, string Fingerprint)> _preview;
    private string _fingerprint;
    private Task<GameSaveStatusEnum> _deletion;
    private Task<GameWorldReadResult> _read;
    private bool _discardRead;
    private GameSaveSlot _current;
    private int _row;

    internal bool IsOpen => _current != null;

    internal bool IsListActive => IsOpen && _target == null;

    internal GameSaveSlotPicker(VisualElement root, Action<int> select, Action cancel,
        Func<bool> canDelete, Action<int, GameSaveStatusEnum> onDeletion)
    {
        _canDelete = canDelete;
        _onDeletion = onDeletion;
        var panel = GameSessionStartView.AddModal(root, "slot-screen", "저장 슬롯 선택", out _screen);
        panel.Add(PlanetMinerUi.Text("목록은 저장 시각과 모드 기록만 표시합니다. 슬롯을 선택하면 본문과 호환성을 검사합니다. 모드 설정은 그대로 유지됩니다.",
            "pm-caption"));
        _list = new ScrollView(ScrollViewMode.Vertical);
        _list.style.height = 340;
        panel.Add(_list);
        for (int row = 0; row < _choices.Length; row++)
        {
            int number = row + 1;
            var card = new VisualElement();
            card.AddToClassList("pm-session-slot");
            card.style.flexShrink = 0;
            var choice = PlanetMinerUi.Button("", () => select(number), name: $"select-slot-{number:00}");
            var details = PlanetMinerUi.Text("", "pm-caption", $"slot-{number:00}-summary");
            var actions = GameSessionStartView.AddActions(card, $"slot-{number:00}-actions");
            actions.Add(choice);
            _deleteButtons[row] = PlanetMinerUi.Button("삭제", () => BeginDeletion(number),
                "pm-session-danger", $"delete-slot-{number:00}");
            actions.Add(_deleteButtons[row]);
            card.Add(details);
            var packs = new Foldout { text = "저장에 사용된 모드" };
            var versions = PlanetMinerUi.Text("", "pm-caption", $"slot-{number:00}-packs");
            packs.Add(versions);
            card.Add(packs);
            _list.Add(card);
            _choices[row] = choice;
            _details[row] = details;
            _packLists[row] = packs;
            _packDetails[row] = versions;
        }
        _cancel = PlanetMinerUi.Button("취소", cancel, "pm-session-safe-action", "cancel-slot-selection");
        _message = PlanetMinerUi.Text("", "pm-caption", "slot-list-status");
        panel.Add(_message);
        panel.Add(_cancel);

        var confirmation = GameSessionStartView.AddModal(root, "delete-slot-screen", "저장 슬롯 삭제", out _confirmation);
        _description = PlanetMinerUi.Text("", "pm-caption", "delete-slot-details");
        confirmation.Add(_description);
        confirmation.Add(PlanetMinerUi.Text("이 저장 파일을 삭제하면 되돌릴 수 없습니다.", "pm-caption"));
        var buttons = GameSessionStartView.AddActions(confirmation, "delete-slot-actions");
        _cancelDelete = PlanetMinerUi.Button("취소", () => TryHandleDeletionBack(), "pm-session-safe-action", "cancel-slot-delete");
        _confirmDelete = PlanetMinerUi.Button("삭제", ConfirmDeletion, "pm-session-danger", "confirm-slot-delete");
        buttons.Add(_cancelDelete);
        buttons.Add(_confirmDelete);
        Close();
    }

    internal void Open(GameSaveSlot current)
    {
        _current = current;
        _message.text = string.Empty;
        for (int row = 0; row < _choices.Length; row++)
        {
            bool selected = row + 1 == current.Number;
            _choices[row].text = $"슬롯 {row + 1:00}" + (selected ? " / 현재 선택" : " 선택");
            _choices[row].EnableInClassList("pm-button--accent", selected);
            _choices[row].SetEnabled(false);
            _deletable[row] = false;
            _deleteButtons[row].SetEnabled(false);
            _details[row].text = "저장 파일 확인 중";
            _packLists[row].value = false;
            PlanetMinerUi.Show(_packLists[row], false);
        }
        _list.scrollOffset = Vector2.zero;
        ReturnToList();
        _row = 0;
        if (_read == null) ReadNextSlot();
    }

    private void ReturnToList()
    {
        _target = null;
        _fingerprint = null;
        PlanetMinerUi.Show(_confirmation, false);
        PlanetMinerUi.Show(_screen, true);
        _cancel.schedule.Execute(() =>
        {
            if (IsListActive) _cancel.Focus();
        });
    }

    private void BeginDeletion(int number)
    {
        if (!IsListActive || !_canDelete() || _read != null || _preview != null ||
            !_deleteButtons[number - 1].enabledSelf) return;

        // 현재 번호는 세션 슬롯을 사용해 삭제 성공 시 복원 및 덮어쓰기 동의도 함께 해제한다.
        _target = number == _current.Number ? _current : new GameSaveSlot(_current.PersistentDataPath, number);
        _preview = _target.ReadDeletionPreviewAsync();
        _description.text = $"슬롯 {number:00} 파일 확인 중";
        _confirmDelete.SetEnabled(false);
        _cancelDelete.SetEnabled(true);
        PlanetMinerUi.Show(_screen, false);
        PlanetMinerUi.Show(_confirmation, true);
        _cancelDelete.schedule.Execute(() =>
        {
            if (_target != null) _cancelDelete.Focus();
        });
    }

    private void ConfirmDeletion()
    {
        if (_target == null || _fingerprint == null || !_canDelete()) return;
        _deletion = _target.DeleteConfirmedAsync(_fingerprint);
        _fingerprint = null;
        _confirmDelete.SetEnabled(false);
        _cancelDelete.SetEnabled(false);
        _description.text = $"슬롯 {_target.Number:00} 삭제 중";
    }

    internal bool TryHandleDeletionBack()
    {
        if (_target == null) return false;
        // 이미 제출했다면 결과가 나올 때까지 뒤로 가기만 소비한다.
        if (_deletion == null) ReturnToList();
        return true;
    }

    private void FinishDeletion(GameSaveStatusEnum status)
    {
        int number = _target.Number;
        _onDeletion(number, status);
        Open(_current);
        string message = status switch
        {
            GameSaveStatusEnum.Success => "저장 파일을 삭제했습니다.",
            GameSaveStatusEnum.Changed => "파일이 바뀌어 삭제하지 않았습니다. 새 정보를 확인하고 다시 선택하세요.",
            GameSaveStatusEnum.Missing => "저장 파일이 없어 삭제할 수 없습니다.",
            _ => "파일에 접근할 수 없어 삭제하지 않았습니다. 경로와 권한, 사용 중인 프로그램을 확인하세요."
        };
        _message.text = $"슬롯 {number:00} / {message}";
    }

    // 큰 월드의 읽기 작업을 한 번에 하나만 제출한다. 닫힌 목록의 결과는 새 목록이나 세션에 전달하지 않는다.
    private void ReadNextSlot()
    {
        _read = new GameSaveSlot(_current.PersistentDataPath, _row + 1).ReadSummaryAsync();
    }

    private void UpdateDeletion()
    {
        if (_preview != null && _preview.IsCompleted)
        {
            var preview = _preview;
            _preview = null;
            if (preview.IsFaulted) Debug.LogException(preview.Exception);
            if (_target == null) return;
            if (preview.IsFaulted)
            {
                FinishDeletion(GameSaveStatusEnum.IoError);
                return;
            }
            var (summary, fingerprint) = preview.GetAwaiter().GetResult();
            if (fingerprint == null)
            {
                FinishDeletion(summary.Status);
                return;
            }
            _fingerprint = fingerprint;
            string metadata = summary.HasVerifiedHeader ? GameSessionStartView.TitleSlotText(summary) :
                "저장 시각과 모드 정보를 읽을 수 없습니다.";
            if (summary.HasVerifiedHeader && summary.Status != GameSaveStatusEnum.HeaderOnly)
            {
                metadata += "\n모드 정보를 읽을 수 없습니다.";
            }
            _description.text = $"슬롯 {_target.Number:00}\n{metadata}";
        }
        if (_deletion != null && _deletion.IsCompleted)
        {
            var deletion = _deletion;
            _deletion = null;
            if (deletion.IsFaulted) Debug.LogException(deletion.Exception);
            FinishDeletion(deletion.IsFaulted ? GameSaveStatusEnum.IoError : deletion.GetAwaiter().GetResult());
            return;
        }
        if (_target != null) _confirmDelete.SetEnabled(_fingerprint != null && _canDelete());
    }

    internal void Update()
    {
        if (_preview != null || _target != null) UpdateDeletion();
        UpdateSlotRead();
        if (!IsListActive || _read != null) return;
        bool enabled = _preview == null && _canDelete();
        for (int row = 0; row < _deleteButtons.Length; row++)
        {
            _deleteButtons[row].SetEnabled(enabled && _deletable[row]);
        }
    }

    private void UpdateSlotRead()
    {
        if (_read == null || !_read.IsCompleted)
        {
            return;
        }
        // 슬롯 접근은 직렬화된다. 닫은 목록의 작업을 회수하기 전에는 새 읽기를 대기열에 쌓지 않는다.
        if (_discardRead)
        {
            if (_read.IsFaulted) Debug.LogException(_read.Exception);
            _read = null;
            _discardRead = false;
            if (IsOpen) ReadNextSlot();
            return;
        }
        try
        {
            GameWorldReadResult result = _read.GetAwaiter().GetResult();
            _details[_row].text = GameSessionStartView.TitleSlotText(result);
            // 본 파일 없이 남은 임시 원본은 삭제 대상이 아니다.
            _deletable[_row] = !result.IsPreviousFile && result.Status is GameSaveStatusEnum.HeaderOnly or
                GameSaveStatusEnum.Corrupt or GameSaveStatusEnum.Incompatible;
            if (result.Packs != null)
            {
                _packDetails[_row].text = string.Join("\n", result.Packs.Packs.Select(pack =>
                    $"{pack.Id} {pack.Version} / {pack.Digest.Substring(0, 12)}"));
                PlanetMinerUi.Show(_packLists[_row], true);
            }
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            _details[_row].text = "파일을 읽을 수 없습니다.";
        }
        _read = null;
        _choices[_row].SetEnabled(true);
        _row++;
        if (_row < _choices.Length)
        {
            ReadNextSlot();
        }
    }

    internal void Close()
    {
        _discardRead = _read != null;
        _current = null;
        _target = null;
        _fingerprint = null;
        // 제출 중에는 사용자가 닫을 수 없다. World 교체/뷰 해제 시에만 이전 화면의 결과를 버린다.
        _deletion = null;
        PlanetMinerUi.Show(_confirmation, false);
        PlanetMinerUi.Show(_screen, false);
    }
}
