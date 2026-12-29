using System.Collections.Generic;
using System.Text;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>표시할 목표만 선택한다. 납품 버튼으로 요청을 접수하고 해당 World의 보드에서 결과를 다시 읽는다.</summary>
internal sealed class ModGoalsView
{
    private readonly Label _summary;
    private readonly ScrollView _choices;
    private readonly ScrollView _detail;
    private readonly Label _heading;
    private readonly Label _description;
    private readonly Label _requirements;
    private readonly Label _notice;
    private readonly Label _feedback;
    private readonly Button _submit;
    private readonly Dictionary<int, Button> _buttons = new();
    private World _world;
    private Entity _owner;
    private PackGoals _goals;
    private PackGoals.Goal _selected;

    internal static bool Available
    {
        get
        {
            var world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated &&
                world.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Goals != null;
        }
    }

    internal ModGoalsView(VisualElement page)
    {
        _summary = PlanetMinerUi.Text("", "pm-status", "mod-goals-summary");
        _summary.AddToClassList("overview-summary");
        page.Add(_summary);
        _choices = new ScrollView(ScrollViewMode.Vertical) { name = "mod-goal-list" };
        _choices.style.maxHeight = Length.Percent(30);
        page.Add(_choices);
        _detail = new ScrollView(ScrollViewMode.Vertical) { name = "mod-goal-detail" };
        _detail.AddToClassList("overview-grow");
        _heading = PlanetMinerUi.Text("", "pm-section__title", "mod-goal-heading");
        _description = PlanetMinerUi.Text("", "pm-caption", "mod-goal-description");
        _requirements = PlanetMinerUi.Text("", "pm-text", "mod-goal-requirements");
        _requirements.style.marginTop = 5;
        _detail.Add(_heading);
        _detail.Add(_description);
        _detail.Add(_requirements);
        page.Add(_detail);
        _notice = PlanetMinerUi.Text("주 시설의 일반 슬롯에서 남은 목표량까지 납품합니다. 일부만 납품해도 물품은 반환되지 않습니다.",
            "pm-warning", "mod-goal-notice");
        _feedback = PlanetMinerUi.Text("", "pm-status", "mod-goal-feedback");
        _submit = PlanetMinerUi.Button("", Submit, "pm-button--accent", "mod-goal-submit");
        _submit.style.whiteSpace = WhiteSpace.Normal;
        page.Add(_notice);
        page.Add(_feedback);
        page.Add(_submit);
        Clear();
    }

    internal void Clear()
    {
        _world = null;
        _owner = Entity.Null;
        _goals = null;
        _selected = null;
        _buttons.Clear();
        _choices.Clear();
        _summary.text = "진행할 목표가 없습니다.";
        _heading.text = _description.text = _requirements.text = _feedback.text = string.Empty;
        PlanetMinerUi.Show(_notice, false);
        PlanetMinerUi.Show(_submit, false);
        _submit.SetEnabled(false);
    }

    internal void Refresh()
    {
        var world = World.DefaultGameObjectInjectionWorld;
        if (!Available || !ModGoalBoard.TryGet(world.EntityManager, out var owner))
        {
            Clear();
            return;
        }
        var manager = world.EntityManager;
        if (!ReferenceEquals(_world, world) || _owner != owner)
        {
            Clear();
            _world = world;
            _owner = owner;
            _goals = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Goals;
            foreach (var goal in _goals.Definitions)
            {
                var button = PlanetMinerUi.Button("", () => Select(goal), name: "mod-goal-" + goal.Id);
                button.style.whiteSpace = WhiteSpace.Normal;
                button.style.flexShrink = 0;
                _buttons.Add(goal.Id, button);
                _choices.Add(button);
            }
            _choices.scrollOffset = Vector2.zero;
            _detail.scrollOffset = Vector2.zero;
        }

        var progress = manager.GetBuffer<ModGoalProgressElement>(owner, true);
        var paid = manager.GetBuffer<ModGoalDeliveryElement>(owner, true);
        bool choosingFirstGoal = _selected == null;
        int finished = 0;
        foreach (var goal in _goals.Definitions)
        {
            bool done = progress[goal.Index].Completed;
            bool unlocked = ModGoalBoard.Unlocked(_goals, goal, progress);
            if (done) finished++;
            if (!done && unlocked) _selected ??= goal;
            string state = done ? "완료" : unlocked ? "진행 가능" : "잠김";
            _buttons[goal.Id].text = $"{state} / {goal.DisplayName}";
        }
        _summary.text = $"완료한 목표   {finished} / {_goals.Definitions.Count}";
        _selected ??= _goals.Definitions[0];
        if (choosingFirstGoal) RevealSelection();
        foreach (var pair in _buttons)
        {
            pair.Value.EnableInClassList("overview-selected", pair.Key == _selected.Id);
        }
        _heading.text = _selected.DisplayName;
        _description.text = _selected.Description;
        bool completed = progress[_selected.Index].Completed;
        bool available = ModGoalBoard.Unlocked(_goals, _selected, progress);
        bool pending = ModGoalBoard.Pending(manager, owner);
        bool outstanding = DescribeConditions(manager, progress, paid, completed);
        var result = manager.GetComponentData<ModGoalBoard>(owner);
        _feedback.text = pending ? "목표 요청을 처리하고 있습니다." : completed ? "목표를 완료했습니다." :
            !available ? "선행 목표를 먼저 완료하세요." : result.GoalId == _selected.Id ? Feedback(result) : string.Empty;
        _submit.text = outstanding ? "주 시설 물품 납품 및 완료 확인" : "완료 조건 확인";
        PlanetMinerUi.Show(_notice, available && outstanding);
        PlanetMinerUi.Show(_submit, !completed);
        _submit.SetEnabled(!completed && available && !pending);
    }

    private bool DescribeConditions(EntityManager manager, DynamicBuffer<ModGoalProgressElement> progress,
        DynamicBuffer<ModGoalDeliveryElement> paid, bool completed)
    {
        var text = new StringBuilder();
        foreach (int id in _selected.Prerequisites)
        {
            var prerequisite = _goals.Find(id);
            string status = progress[prerequisite.Index].Completed ? "완료" : "미완료";
            text.Append($"\n선행 / {prerequisite.DisplayName} / {status}");
        }
        if (_selected.Buildings.Count > 0)
        {
            text.Append("\n완공 건물");
            var counts = ModGoalConditions.BuildingCounts(manager, _selected);
            for (int i = 0; i < counts.Length; i++)
            {
                var required = _selected.Buildings[i];
                string kind = required.Powered ? " / 작업 전력 공급 중" : "";
                string state = completed ? $"{required.Count}개 달성" : $"{counts[i]} / {required.Count}";
                text.Append($"\n{required.DisplayName}{kind}   {state}");
            }
        }
        bool outstanding = false;
        if (_selected.Deliveries.Count > 0)
        {
            text.Append("\n누적 납품");
            bool found = ModGoalConditions.TryGetMainStorage(manager, out var main, out int generalSlots);
            var storage = found ? manager.GetBuffer<StorageSlotElement>(main, true) : default;
            var reserved = ModGoalConditions.ReservedSlots(manager, main, generalSlots);
            foreach (var required in _selected.Deliveries)
            {
                int delivered = paid[required.Index].Quantity;
                outstanding |= delivered < required.Amount;
                long stock = 0;
                for (int slot = 0; slot < generalSlots; slot++)
                {
                    if (!reserved[slot] && storage[slot].ItemType == required.Item) stock += storage[slot].Quantity;
                }
                text.Append($"\n{BuildingInfoItemCatalog.GetName(required.Item)}   {delivered} / {required.Amount}   주 시설 {stock}");
            }
        }
        _requirements.text = text.ToString().TrimStart();
        return outstanding;
    }

    private static string Feedback(ModGoalBoard result) => result.Status switch
    {
        ModGoalStatusEnum.Delivered => $"{result.Accepted}개를 납품했습니다. 남은 조건을 확인하세요.",
        ModGoalStatusEnum.Waiting => "건물 가동 상태와 주 시설의 물품을 확인하세요.",
        ModGoalStatusEnum.Unavailable => "목표와 주 시설을 다시 확인하세요.",
        _ => string.Empty
    };

    private void Select(PackGoals.Goal goal)
    {
        if (_goals?.Find(goal.Id) != goal) return;
        _selected = goal;
        _detail.scrollOffset = Vector2.zero;
        Refresh();
        RevealSelection();
    }

    private void RevealSelection()
    {
        // 버튼이 배치된 뒤 한 번만 이동한다. 진척 갱신마다 사용자가 직접 스크롤한 위치를 되돌리지 않는다.
        var goal = _selected;
        _choices.schedule.Execute(() =>
        {
            if (goal == _selected && _buttons.TryGetValue(goal.Id, out var button))
            {
                _choices.ScrollTo(button);
            }
        });
    }

    private void Submit()
    {
        if (_world == null || !_world.IsCreated || !ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld) ||
            _selected == null || !_submit.enabledInHierarchy)
        {
            return;
        }
        ModGoalBoard.TrySubmit(_world.EntityManager, _owner, _selected.Id);
        Refresh();
    }
}
