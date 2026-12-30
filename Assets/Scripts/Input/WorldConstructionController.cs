using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

public enum BuildingToolModeEnum : byte
{
    None, Building, CopyRange, Blueprint, DemolitionRange
}

/// <summary>플레이어의 선택/제스처/배치 스냅샷만 소유한다. 실물/점유 변경은 공개 요청의 기존 소유자에게 맡긴다.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(WorldInputController))]
public sealed class WorldConstructionController : MonoBehaviour
{
    [SerializeField, Min(1)] private int _maximumCandidates = 1024;
    private WorldInputController _input;
    private World _world;
    private List<BuildingToolCatalogEntry> _catalog = new List<BuildingToolCatalogEntry>();
    private List<BuildingBlueprintElement> _blueprint = new List<BuildingBlueprintElement>();
    private readonly List<PlacementRequestCandidateElement> _candidates = new List<PlacementRequestCandidateElement>();
    private readonly List<BuildingToolPreviewItem> _preview = new List<BuildingToolPreviewItem>();
    private readonly SortedSet<int> _pipeFluidOptions = new();
    private readonly BuildingToolRequestFeedback _requestFeedback = new();
    private readonly List<BuildingToolRangeTarget> _rangeTargets = new();
    private readonly List<BuildingToolRangeTarget> _confirmedRange = new();
    private readonly List<BuildingToolRangeTarget> _recentExclusions = new();
    private int2 _rangeEnd;
    private bool _hasRangeSnapshot;
    private float _rangeReadAt;
    private PlacementRequestCandidateElement _selected;
    private bool _selectedCanRotate;
    private bool _selectedIsPipe;
    private int _initialPipeFluidId;
    private UndergroundTransportConfig _underground;
    private bool _choosingSecondEnd;
    internal bool HasTunnelTool => Mode == BuildingToolModeEnum.Building && _underground.Kind != UndergroundTransportKind.None;
    internal bool HasTunnelPreview => HasTunnelTool && _choosingSecondEnd && _hasPointer;
    internal bool IsChoosingTunnelExit => HasTunnelTool && _choosingSecondEnd;
    internal int TunnelMaximumGap => _underground.MaximumGap;
    internal int2 TunnelStart => _start;
    internal int2 TunnelEnd => _pointer;
    private PlannedBuildingSettings _copiedSettings;
    private bool _dragging;
    private bool _hasPointer;
    private int2 _start;
    private int2 _pointer;

    public BuildingToolModeEnum Mode { get; private set; }
    public string Status { get; private set; } = "건물을 선택하세요";
    internal string ActionFeedback { get; private set; } = string.Empty;
    internal bool HasActionWarning { get; private set; }
    internal string PreviewIssue { get; private set; } = string.Empty;
    internal int SelectedBuildingId => Mode == BuildingToolModeEnum.Building ? _selected.BuildingId : 0;
    internal int2 SelectedFootprint => BuildingFootprintUtility.GetEffectiveSize(_selected.FootprintSize, _selected.Direction);
    internal BuildingToolRequestFeedback RequestFeedback => _requestFeedback;
    internal IReadOnlyList<BuildingToolRangeTarget> RangeTargets => HasRangeConfirmation ? _confirmedRange : _rangeTargets;
    internal bool HasRangeConfirmation { get; private set; }
    internal bool IsAdjustingRange { get; private set; }
    internal bool WillConfirmRange => NeedsRangeConfirmation(RangeTargets);
    internal IReadOnlyList<BuildingToolRangeTarget> RangeExclusions =>
        HasSelectionRectangle ? RangeTargets : _recentExclusions;
    internal string HighlightedRangeExclusion { get; private set; }
    internal BuildingToolPreviewItem? HighlightedRejection { get; private set; }
    public int CatalogVersion { get; private set; }
    public bool CanRotate => Mode == BuildingToolModeEnum.Blueprint ||
        (Mode == BuildingToolModeEnum.Building && _selectedCanRotate);
    private bool IsPlacingPipe => Mode == BuildingToolModeEnum.Building && _selectedIsPipe;
    internal bool CanSelectPipeFluid => IsPlacingPipe && _pipeFluidOptions.Count > 1;
    internal string PipeFluidSelection { get; private set; } = string.Empty;
    public IReadOnlyList<BuildingToolCatalogEntry> Catalog => _catalog;
    public IReadOnlyList<BuildingToolPreviewItem> Preview => _preview;
    public bool HasSelectionRectangle => HasRangeConfirmation || IsAdjustingRange ||
        _dragging && Mode is BuildingToolModeEnum.None or BuildingToolModeEnum.CopyRange or BuildingToolModeEnum.DemolitionRange;
    public int2 SelectionFirst => _start;
    public int2 SelectionLast => HasRangeConfirmation || IsAdjustingRange ? _rangeEnd : _pointer;
    public event Action Changed;
    internal event Action<int2> SelectionPressed;

    private void OnEnable()
    {
        _input = GetComponent<WorldInputController>();
        if (GetComponent<WorldInteractionController>() == null)
        {
            _input.FrameReady += OnFrame;
        }
        RefreshWorld();
    }

    private void OnDisable()
    {
        if (_input != null)
        {
            _input.FrameReady -= OnFrame;
        }
        _requestFeedback.SetWorld(null);
        CancelTool();
        _world = null;
        _catalog.Clear();
        _blueprint.Clear();
        _copiedSettings = default;
    }

    internal bool RefreshWorld()
    {
        World current = World.DefaultGameObjectInjectionWorld;
        if (!ReferenceEquals(current, _world))
        {
            _world = current;
            _requestFeedback.SetWorld(BuildingToolWorld.IsAvailable(current) ? current : null);
            _blueprint.Clear();
            _copiedSettings = default;
            ClearCatalog();
            CancelTool();
        }
        if (!BuildingToolWorld.IsAvailable(_world))
        {
            _requestFeedback.SetWorld(null);
            ClearCatalog();
            return false;
        }
        if (BuildingToolWorld.TryReadChangedCatalog(_world.EntityManager, _catalog, out var next, includeLocked: true))
        {
            _catalog = next;
            CatalogVersion++;
        }
        return true;
    }

    private void ClearCatalog()
    {
        if (_catalog.Count > 0)
        {
            _catalog.Clear();
            CatalogVersion++;
        }
    }

    public void SelectBuilding(int buildingId)
    {
        if (!isActiveAndEnabled || HasRangeConfirmation)
        {
            return;
        }
        if (!RefreshWorld())
        {
            return;
        }
        foreach (var entry in _catalog)
        {
            var config = entry.Config;
            if (config.BuildingId != buildingId || !config.IsUnlocked)
            {
                continue;
            }
            if (Mode == BuildingToolModeEnum.Building && _selected.BuildingId == buildingId)
            {
                CancelTool();
                return;
            }
            _selected = new PlacementRequestCandidateElement(buildingId, config.Footprint, int2.zero);
            _underground = config.Underground;
            _selectedCanRotate = config.UsesDirection && _underground.Kind == UndergroundTransportKind.None;
            _choosingSecondEnd = false;
            _selectedIsPipe = config.Fluid.Role == FluidBuildingRole.Pipe && _underground.Kind == UndergroundTransportKind.None;
            _initialPipeFluidId = 0;
            Mode = BuildingToolModeEnum.Building;
            _dragging = false;
            _requestFeedback.ClearSettings();
            ClearRangeSelection();
            HighlightedRejection = null;
            ActionFeedback = string.Empty;
            HasActionWarning = false;
            Status = _underground.Kind == UndergroundTransportKind.None ? config.DisplayName.ToString() : "첫 번째 끝을 선택하세요";
            UpdatePreview();
            return;
        }
    }

    public void BeginCopyRange() => SetRangeMode(BuildingToolModeEnum.CopyRange, "복사할 범위를 드래그하세요");
    public void BeginDemolitionRange() => SetRangeMode(BuildingToolModeEnum.DemolitionRange, "철거/현장 취소/바닥 회수 범위를 드래그하세요");

    private void SetRangeMode(BuildingToolModeEnum mode, string status)
    {
        if (!isActiveAndEnabled || HasRangeConfirmation)
        {
            return;
        }
        _choosingSecondEnd = false;
        Mode = mode;
        _dragging = false;
        _requestFeedback.ClearSettings();
        ClearRangeSelection();
        HighlightedRejection = null;
        _preview.Clear();
        PreviewIssue = string.Empty;
        ActionFeedback = string.Empty;
        HasActionWarning = false;
        Status = status;
        Changed?.Invoke();
    }

    public void CancelTool()
    {
        _choosingSecondEnd = false;
        Mode = BuildingToolModeEnum.None;
        _dragging = false;
        _requestFeedback.ClearSettings();
        ClearRangeSelection();
        HighlightedRejection = null;
        _preview.Clear();
        _candidates.Clear();
        PreviewIssue = string.Empty;
        ActionFeedback = string.Empty;
        HasActionWarning = false;
        ResetPipeFluidSelection();
        Status = "건물을 선택하세요";
        Changed?.Invoke();
    }

    private void OnFrame(WorldInputFrame frame)
    {
        if (isActiveAndEnabled) HandleFrame(frame);
    }

    internal WorldPointerStep? HandleFrame(WorldInputFrame frame)
    {
        int selectionIndex = frame.LastSelectionPressIndex();
        WorldPointerStep? selection = null;
        if (isActiveAndEnabled)
        {
            if (frame.Construction.SelectedSlot > 0 || frame.Construction.Has(WorldConstructionCommandEnum.Copy))
            {
                selectionIndex = -1;
            }
            ProcessFrame(frame, selectionIndex, out selection);
            if (!isActiveAndEnabled) return null;
        }
        else if (selectionIndex >= 0)
        {
            // 도구가 꺼진 동안에도 정보 선택과 셀 자원 표시는 같은 누름을 받는다.
            selection = frame.PointerSteps == null ? frame.CurrentPointer : frame.PointerSteps[selectionIndex];
        }
        if (selection.HasValue) SelectionPressed?.Invoke(selection.Value.GridCell);
        return selection;
    }

    private void ProcessFrame(WorldInputFrame frame, int selectionIndex, out WorldPointerStep? selection)
    {
        selection = null;
        if (!RefreshWorld())
        {
            _preview.Clear();
            ResetPipeFluidSelection();
            return;
        }
        if (HasRangeConfirmation)
        {
            return;
        }
        if (frame.Construction.Has(WorldConstructionCommandEnum.Cancel))
        {
            CancelTool();
            return;
        }
        int slot = frame.Construction.SelectedSlot;
        foreach (var entry in _catalog)
        {
            if (slot <= 0) break;
            if (entry.Config.IsUnlocked && --slot == 0)
            {
                SelectBuilding(entry.Config.BuildingId);
                break;
            }
        }
        if (frame.Construction.Has(WorldConstructionCommandEnum.Copy))
        {
            BeginCopyRange();
        }
        bool rotatePressed = frame.Construction.Has(WorldConstructionCommandEnum.Rotate);
        if (rotatePressed && !IsPlacingPipe)
        {
            Rotate();
        }

        // 복사 실패 뒤 같은 입력 묶음의 붙여넣기가 이전 복사본을 적용하지 않도록 한다.
        bool copyFailed = false;
        bool cancelled = frame.PointerCancelled;
        if (!cancelled && frame.PointerSteps != null)
        {
            // 이번 프레임의 최종 호버가 UI 위여도 그 전에 월드에서 끝낸 작업은 유효하다.
            _hasPointer = true;
            HighlightedRejection = null;
            for (int i = 0; i < frame.PointerSteps.Length; i++)
            {
                var step = frame.PointerSteps[i];
                if (selectionIndex == i && Mode == BuildingToolModeEnum.None && !_dragging)
                {
                    selection = step;
                }
                ProcessPointer(step, rotatePressed, ref copyFailed);
                rotatePressed = false;
                if (HasRangeConfirmation || !isActiveAndEnabled) return;
            }
        }
        _hasPointer = frame.HasWorldPosition;
        if (!_hasPointer || cancelled)
        {
            if (cancelled)
            {
                CancelTunnelGesture();
            }
            // UI/포커스 취소는 제스처만 버린다. 선택/복사본은 World 교체나 비활성화 때 정리한다.
            _dragging = false;
            if (!IsAdjustingRange)
            {
                ClearRangeSelection(clearReview: false);
            }
            _preview.Clear();
            PreviewIssue = string.Empty;
            ResetPipeFluidSelection();
            Changed?.Invoke();
            return;
        }
        if (frame.PointerSteps != null)
        {
            // 이동은 미리보기에만 반영한다. 마지막 해제 뒤 움직인 칸으로 범위를 다시 제출하지 않는다.
            if (!_pointer.Equals(frame.GridCell))
            {
                ProcessPointer(new WorldPointerStep(frame.WorldPosition, frame.GridCell,
                    frame.Primary & WorldPointerButtonStateEnum.Held, frame.Secondary & WorldPointerButtonStateEnum.Held,
                    frame.Construction.SettingsModifier), false, ref copyFailed);
            }
            return;
        }
        HighlightedRejection = null;
        var pointer = frame.CurrentPointer;
        if (selectionIndex == 0 && Mode == BuildingToolModeEnum.None && !_dragging)
        {
            selection = pointer;
        }
        ProcessPointer(pointer, rotatePressed, ref copyFailed);
    }

    private void ProcessPointer(in WorldPointerStep step, bool rotatePressed, ref bool copyFailed)
    {
        if (IsPlacingPipe && !_dragging && !_pointer.Equals(step.GridCell))
        {
            _initialPipeFluidId = 0;
        }
        _pointer = step.GridCell;
        if (rotatePressed && IsPlacingPipe)
        {
            UpdatePreview();
            AdvancePipeFluidSelection();
        }
        if (step.Secondary.HasFlag(WorldPointerButtonStateEnum.Pressed))
        {
            if (step.SettingsModifier)
            {
                if (Mode == BuildingToolModeEnum.None && _dragging && step.Secondary.HasFlag(WorldPointerButtonStateEnum.Released))
                {
                    ProcessGesture(WorldPointerButtonStateEnum.Released);
                }
                copyFailed = !CopySettings();
                return;
            }
            if (Mode != BuildingToolModeEnum.None)
            {
                CancelTool();
                return;
            }
        }
        if (step.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed))
        {
            if (step.SettingsModifier)
            {
                if (!copyFailed) PasteSettings();
                return;
            }
            if (Mode == BuildingToolModeEnum.None && _requestFeedback.SettingsTarget.Length > 0)
            {
                _requestFeedback.ClearSettings();
                Changed?.Invoke();
            }
        }
        if (Mode == BuildingToolModeEnum.None && !_dragging && step.Secondary == WorldPointerButtonStateEnum.None)
        {
            return;
        }
        ProcessGesture(Mode == BuildingToolModeEnum.None ? step.Secondary : step.Primary);
    }

    internal void RouteExternally()
    {
        if (_input != null)
        {
            _input.FrameReady -= OnFrame;
        }
    }

    private void CancelTunnelGesture()
    {
        if (!_choosingSecondEnd)
        {
            return;
        }
        _choosingSecondEnd = false;
        Status = "첫 번째 끝을 선택하세요";
    }

    internal void CancelGesture()
    {
        CancelTunnelGesture();
        _dragging = false;
        if (!HasRangeConfirmation)
        {
            ClearRangeSelection();
        }
        _hasPointer = false;
        _preview.Clear();
        _candidates.Clear();
        PreviewIssue = string.Empty;
        ResetPipeFluidSelection();
        Changed?.Invoke();
    }

    private void ProcessGesture(WorldPointerButtonStateEnum buttons)
    {
        if (Mode == BuildingToolModeEnum.Building && _underground.Kind != UndergroundTransportKind.None)
        {
            if (buttons.HasFlag(WorldPointerButtonStateEnum.Pressed))
            {
                UpdatePreview();
                if (!_choosingSecondEnd)
                {
                    if (_preview.Count != 1 || !_preview[0].Validation.IsValid)
                    {
                        return;
                    }
                    _start = _pointer;
                    _choosingSecondEnd = true;
                }
                else if (_preview.Count == 2 && _preview[0].Validation.IsValid && _preview[1].Validation.IsValid)
                {
                    SubmitPlacement();
                    _choosingSecondEnd = false;
                }
            }
            UpdatePreview();
            return;
        }
        bool usesSecondary = Mode == BuildingToolModeEnum.None;
        bool released = buttons.HasFlag(WorldPointerButtonStateEnum.Released);
        bool pressed = buttons.HasFlag(WorldPointerButtonStateEnum.Pressed);
        bool held = buttons.HasFlag(WorldPointerButtonStateEnum.Held);
        // 같은 갱신의 해제→새 누름은 이전 드래그부터 완료하고 마지막 Held를 새 제스처로 남긴다.
        if (released && _dragging)
        {
            if (Mode != BuildingToolModeEnum.DemolitionRange) UpdatePreview();
            CompleteGesture();
            _dragging = false;
        }
        if (pressed && usesSecondary == (Mode == BuildingToolModeEnum.None) && !HasRangeConfirmation)
        {
            _start = IsAdjustingRange ? OppositeRangeCorner(_start, _rangeEnd, _pointer) : _pointer;
            IsAdjustingRange = false;
            _recentExclusions.Clear();
            HighlightedRangeExclusion = null;
            _dragging = true;
            _hasRangeSnapshot = false;
            if (released && !held)
            {
                if (Mode != BuildingToolModeEnum.DemolitionRange) UpdatePreview();
                CompleteGesture();
                _dragging = false;
            }
        }
        UpdatePreview();
    }

    private void Rotate()
    {
        if (!CanRotate)
        {
            return;
        }
        if (Mode == BuildingToolModeEnum.Building)
        {
            _selected.Direction = RoutingDirectionUtility.RotateQuarterTurns(_selected.Direction, 1);
        }
        else if (!BuildingToolGeometry.TryRotate(_blueprint))
        {
            SetActionFeedback("회전할 수 없는 좌표 범위입니다", warning: true);
        }
    }

    private void UpdatePreview()
    {
        _preview.Clear();
        PreviewIssue = string.Empty;
        _pipeFluidOptions.Clear();
        PipeFluidSelection = string.Empty;
        if (Mode == BuildingToolModeEnum.DemolitionRange && !HasRangeConfirmation && !IsAdjustingRange)
        {
            if (!_dragging)
            {
                _rangeTargets.Clear();
                _hasRangeSnapshot = false;
            }
            else if (!_hasRangeSnapshot || !_rangeEnd.Equals(_pointer) || Time.unscaledTime >= _rangeReadAt + 0.2f)
            {
                ReadRangeTargets();
            }
        }
        if (!_hasPointer || !BuildingToolWorld.IsAvailable(_world))
        {
            Changed?.Invoke();
            return;
        }
        bool valid = false;
        if (Mode == BuildingToolModeEnum.Building)
        {
            if (_underground.Kind != UndergroundTransportKind.None)
            {
                _candidates.Clear();
                var segment = new UndergroundSegment(_start, _pointer);
                if (!_choosingSecondEnd || !segment.IsStraight || segment.Distance - 1 > _underground.MaximumGap)
                {
                    var entrance = _selected;
                    entrance.OriginPosition = _choosingSecondEnd ? _start : _pointer;
                    entrance.IsEntrance = true;
                    _candidates.Add(entrance);
                    BuildingToolWorld.PreviewUndergroundEntrance(_world.EntityManager, _candidates, _preview);
                    if (_choosingSecondEnd)
                    {
                        string maximum = $"최대 {_underground.MaximumGap}칸";
                        PreviewIssue = segment.Distance == 0 ? $"입구와 다른 셀에서 출구를 선택하세요 / {maximum}" :
                            !segment.IsStraight ? $"출구는 입구와 같은 행 또는 열에 놓으세요 / {maximum}" :
                            $"사이 {segment.Distance - 1:N0}칸 / {maximum} 초과";
                    }
                    Changed?.Invoke();
                    return;
                }
                valid = true;
                var first = _selected;
                first.Direction = segment.Direction;
                first.IsEntrance = true;
                first.OriginPosition = _start;
                first.PartnerIndexPlusOne = 2;
                var second = first;
                second.IsEntrance = false;
                second.OriginPosition = _pointer;
                second.PartnerIndexPlusOne = 1;
                _candidates.Add(first);
                _candidates.Add(second);
            }
            else
            {
                valid = BuildingToolGeometry.TryLine(_selected, _dragging ? _start : _pointer, _pointer, _maximumCandidates, _candidates);
            }
        }
        else if (Mode == BuildingToolModeEnum.Blueprint)
        {
            valid = BuildingToolGeometry.TryBlueprint(_blueprint, _dragging ? _start : _pointer, _maximumCandidates, _candidates);
        }
        if (Mode == BuildingToolModeEnum.Building || Mode == BuildingToolModeEnum.Blueprint)
        {
            if (!valid)
            {
                PreviewIssue = $"배치 범위 또는 후보 {_maximumCandidates:N0}개 제한을 초과했습니다";
            }
            else
            {
                bool ready = BuildingToolWorld.Preview(_world.EntityManager, _candidates, _preview);
                if (_preview.Count == 0 && _candidates.Count > 0)
                {
                    PreviewIssue = "배치에 필요한 월드 정보 확인 중";
                }
                if (ready && IsPlacingPipe)
                {
                    UpdatePipeFluidOptions();
                }
            }
        }
        Changed?.Invoke();
    }

    private void UpdatePipeFluidOptions()
    {
        EntityManager manager = _world.EntityManager;
        BuildingToolWorld.ReadAdjacentPipeFluids(manager, _candidates, _pipeFluidOptions);
        if (_initialPipeFluidId != 0 && FluidConfigLoader.TryGetDefinition(manager, _initialPipeFluidId, out var fluid))
        {
            PipeFluidSelection = fluid.DisplayName.ToString();
        }
        else if (CanSelectPipeFluid)
        {
            PipeFluidSelection = "자동";
        }
    }

    private void AdvancePipeFluidSelection()
    {
        if (!CanSelectPipeFluid)
        {
            return;
        }
        foreach (int fluidId in _pipeFluidOptions)
        {
            if (fluidId > _initialPipeFluidId)
            {
                _initialPipeFluidId = fluidId;
                return;
            }
        }
        _initialPipeFluidId = 0;
    }

    private void ResetPipeFluidSelection()
    {
        _initialPipeFluidId = 0;
        _pipeFluidOptions.Clear();
        PipeFluidSelection = string.Empty;
    }

    private void CompleteGesture()
    {
        if (Mode == BuildingToolModeEnum.None)
        {
            _requestFeedback.BeginRange();
            BuildingToolWorld.RequestBuildingRemoval(_world.EntityManager, SelectionFirst, SelectionLast, _requestFeedback.TrackRange);
        }
        else if (Mode == BuildingToolModeEnum.CopyRange)
        {
            _blueprint = BuildingToolWorld.Copy(_world.EntityManager, _start, _pointer);
            Mode = _blueprint.Count > 0 ? BuildingToolModeEnum.Blueprint : BuildingToolModeEnum.None;
            SetActionFeedback(_blueprint.Count > 0 ? $"배치 정보 {_blueprint.Count:N0}개 복사" : "복사할 건물이 없습니다",
                warning: _blueprint.Count == 0);
        }
        else if (Mode == BuildingToolModeEnum.DemolitionRange)
        {
            ReadRangeTargets();
            if (WillConfirmRange)
            {
                _confirmedRange.Clear();
                _confirmedRange.AddRange(_rangeTargets);
                HasRangeConfirmation = true;
            }
            else
            {
                SubmitRange();
            }
        }
        else if (Mode == BuildingToolModeEnum.Building || Mode == BuildingToolModeEnum.Blueprint)
        {
            bool ready = BuildingToolWorld.Preview(_world.EntityManager, _candidates, _preview);
            if (ready && _candidates.Count > 0)
            {
                if (IsPlacingPipe && _initialPipeFluidId != 0)
                {
                    for (int i = 0; i < _candidates.Count; i++)
                    {
                        var candidate = _candidates[i];
                        candidate.Settings.InitialPipeFluidId = _initialPipeFluidId;
                        _candidates[i] = candidate;
                    }
                }
                SubmitPlacement();
            }
            else
            {
                SetActionFeedback("사전 검증에서 배치 요청을 보내지 않았습니다", warning: true);
            }
            ResetPipeFluidSelection();
        }
    }

    private void ReadRangeTargets()
    {
        _rangeEnd = _pointer;
        _rangeReadAt = Time.unscaledTime;
        _hasRangeSnapshot = true;
        BuildingToolWorld.ReadRangeTargets(_world.EntityManager, _start, _rangeEnd, _rangeTargets);
    }

    private static bool NeedsRangeConfirmation(IReadOnlyList<BuildingToolRangeTarget> targets)
    {
        int removal = 0;
        foreach (var target in targets)
        {
            if (target.Kind is BuildingToolRangeRequestKind.Excluded or BuildingToolRangeRequestKind.Recovery)
                continue;
            if (target.HasStock || target.HasNetworkFluid || target.IsPartner || ++removal > 1)
                return true;
        }
        return false;
    }

    // 제외 안내는 최신 목록에서 표시하되, 실제 요청과 함께 제거될 짝 및 위험만 재확인한다.
    private bool RangeRequestsUnchanged()
    {
        int confirmedIndex = 0;
        foreach (var current in _rangeTargets)
        {
            if (current.Kind == BuildingToolRangeRequestKind.Excluded) continue;
            while (confirmedIndex < _confirmedRange.Count && _confirmedRange[confirmedIndex].Kind == BuildingToolRangeRequestKind.Excluded)
            {
                confirmedIndex++;
            }
            if (confirmedIndex == _confirmedRange.Count) return false;
            var confirmed = _confirmedRange[confirmedIndex++];
            if (current.Target != confirmed.Target || current.Kind != confirmed.Kind ||
                !current.Position.Equals(confirmed.Position) || !current.Size.Equals(confirmed.Size) ||
                current.HasStock != confirmed.HasStock || current.HasNetworkFluid != confirmed.HasNetworkFluid ||
                current.IsPartner != confirmed.IsPartner)
            {
                return false;
            }
        }
        for (; confirmedIndex < _confirmedRange.Count; confirmedIndex++)
        {
            if (_confirmedRange[confirmedIndex].Kind != BuildingToolRangeRequestKind.Excluded) return false;
        }
        return true;
    }

    internal void ConfirmRange()
    {
        if (!HasRangeConfirmation || !RefreshWorld() || !HasRangeConfirmation)
        {
            return;
        }
        BuildingToolWorld.ReadRangeTargets(_world.EntityManager, _start, _rangeEnd, _rangeTargets);
        if (RangeRequestsUnchanged())
        {
            SubmitRange();
            ClearRangeSelection(clearReview: false);
        }
        else
        {
            _confirmedRange.Clear();
            _confirmedRange.AddRange(_rangeTargets);
            SetActionFeedback("범위 대상이 바뀌었습니다. 다시 확인하세요", warning: true);
        }
        Changed?.Invoke();
    }

    internal void CancelRangeConfirmation()
    {
        if (!HasRangeConfirmation) return;
        ClearRangeSelection();
        ActionFeedback = string.Empty;
        HasActionWarning = false;
        Changed?.Invoke();
    }

    internal void AdjustRange()
    {
        if (!HasRangeConfirmation) return;
        HasRangeConfirmation = false;
        IsAdjustingRange = true;
        _rangeTargets.Clear();
        _rangeTargets.AddRange(_confirmedRange);
        _confirmedRange.Clear();
        HighlightedRangeExclusion = null;
        ActionFeedback = string.Empty;
        HasActionWarning = false;
        Changed?.Invoke();
    }

    private static int2 OppositeRangeCorner(int2 first, int2 last, int2 point)
    {
        int2 min = math.min(first, last);
        int2 max = math.max(first, last);
        return new int2(2L * point.x < (long)min.x + max.x ? max.x : min.x,
            2L * point.y < (long)min.y + max.y ? max.y : min.y);
    }

    private void ClearRangeSelection(bool clearReview = true)
    {
        HasRangeConfirmation = false;
        IsAdjustingRange = false;
        _hasRangeSnapshot = false;
        _rangeTargets.Clear();
        _confirmedRange.Clear();
        if (clearReview)
        {
            _recentExclusions.Clear();
            HighlightedRangeExclusion = null;
        }
    }

    private void SubmitRange()
    {
        _requestFeedback.BeginRange();
        _recentExclusions.Clear();
        foreach (var target in _rangeTargets)
        {
            if (target.Kind == BuildingToolRangeRequestKind.Excluded)
                _recentExclusions.Add(target);
        }
        ActionFeedback = string.Empty;
        HasActionWarning = false;
        if (!BuildingToolWorld.SubmitRangeTargets(_world.EntityManager, _rangeTargets, _requestFeedback.TrackRange))
        {
            SetActionFeedback("범위 작업 요청을 접수할 수 없습니다", warning: true);
        }
    }

    internal void HighlightRejection(BuildingToolPreviewItem? item)
    {
        HighlightedRejection = item;
        Changed?.Invoke();
    }

    internal void HighlightRangeExclusion(string reason)
    {
        HighlightedRangeExclusion = HighlightedRangeExclusion == reason ? null : reason;
        Changed?.Invoke();
    }

    private void SubmitPlacement()
    {
        Entity request = BuildingPlacementRequestUtility.Submit(_world.EntityManager,
            new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), _candidates.ToArray());
        const string receipt = "건설 요청 접수";
        _requestFeedback.TrackPlacement(request, receipt, _candidates.Count);
        Status = receipt;
        ActionFeedback = string.Empty;
        HasActionWarning = false;
    }

    private void SetActionFeedback(string message, bool warning = false)
    {
        Status = message;
        ActionFeedback = message;
        HasActionWarning = warning;
    }

    private bool CopySettings()
    {
        _dragging = false;
        _requestFeedback.ClearSettings();
        Entity target = BuildingToolWorld.TargetAt(_world.EntityManager, _pointer);
        if (!BuildingToolWorld.TryCapture(_world.EntityManager, target, out var candidate) || !candidate.Settings.HasValues)
        {
            SetActionFeedback("복사할 설정이 없습니다", warning: true);
            Changed?.Invoke();
            return false;
        }
        if (candidate.Settings.InitialPipeFluidId != 0)
        {
            SetActionFeedback("첫 연결 유체는 범위 복사에 포함됩니다");
            Changed?.Invoke();
            return false;
        }
        _copiedSettings = candidate.Settings;
        SetActionFeedback("설정을 복사했습니다");
        Changed?.Invoke();
        return true;
    }

    private void PasteSettings()
    {
        _dragging = false;
        _requestFeedback.ClearSettings();
        Entity target = BuildingToolWorld.TargetAt(_world.EntityManager, _pointer);
        SetActionFeedback("설정을 적용할 수 없습니다", warning: true);
        if (!BuildingToolWorld.TryCapture(_world.EntityManager, target, out var candidate))
        {
            Changed?.Invoke();
            return;
        }
        if (_world.EntityManager.HasComponent<ConstructionSite>(target))
        {
            SetActionFeedback("설정 붙여넣기는 완공 건물만 지원합니다", warning: true);
            Changed?.Invoke();
            return;
        }
        Entity request = BuildingSettingsUtility.Submit(_world.EntityManager, target, _copiedSettings);
        if (request != Entity.Null)
        {
            string name = BuildingToolbarContent.GetBuildingName(_catalog, candidate.BuildingId);
            _requestFeedback.TrackSettings(request, name, _pointer);
            ActionFeedback = string.Empty;
            HasActionWarning = false;
        }
        Changed?.Invoke();
    }
}
