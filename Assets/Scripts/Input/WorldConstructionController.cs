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
    private PlacementRequestCandidateElement _selected;
    private bool _selectedCanRotate;
    private bool _selectedIsPipe;
    private int _initialPipeFluidId;
    private UndergroundTransportConfig _underground;
    private bool _choosingSecondEnd;
    internal bool HasTunnelPreview => Mode == BuildingToolModeEnum.Building && _choosingSecondEnd && _hasPointer;
    internal int2 TunnelStart => _start;
    internal int2 TunnelEnd => _pointer;
    private PlannedBuildingSettings _copiedSettings;
    private bool _dragging;
    private bool _hasPointer;
    private int2 _start;
    private int2 _pointer;

    public BuildingToolModeEnum Mode { get; private set; }
    public string Status { get; private set; } = "건물을 선택하세요";
    public int CatalogVersion { get; private set; }
    public bool CanRotate => Mode == BuildingToolModeEnum.Blueprint ||
        (Mode == BuildingToolModeEnum.Building && _selectedCanRotate);
    private bool IsPlacingPipe => Mode == BuildingToolModeEnum.Building && _selectedIsPipe;
    internal bool CanSelectPipeFluid => IsPlacingPipe && _pipeFluidOptions.Count > 1;
    internal string PipeFluidSelection { get; private set; } = string.Empty;
    public IReadOnlyList<BuildingToolCatalogEntry> Catalog => _catalog;
    public IReadOnlyList<BuildingToolPreviewItem> Preview => _preview;
    public bool HasSelectionRectangle => _dragging && Mode is BuildingToolModeEnum.None or BuildingToolModeEnum.CopyRange or BuildingToolModeEnum.DemolitionRange;
    public int2 SelectionFirst => _start;
    public int2 SelectionLast => Mode == BuildingToolModeEnum.None ? BuildingToolGeometry.GetLineEnd(_start, _pointer) : _pointer;
    public event Action Changed;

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
        CancelTool();
        _world = null;
        _catalog.Clear();
        _blueprint.Clear();
        _copiedSettings = default;
    }

    private bool RefreshWorld()
    {
        World current = World.DefaultGameObjectInjectionWorld;
        if (!ReferenceEquals(current, _world))
        {
            _world = current;
            _blueprint.Clear();
            _copiedSettings = default;
            CancelTool();
        }
        if (!BuildingToolWorld.IsAvailable(_world))
        {
            _catalog.Clear();
            return false;
        }
        var next = BuildingToolWorld.ReadCatalog(_world.EntityManager);
        bool same = next.Count == _catalog.Count;
        for (int i = 0; same && i < next.Count; i++)
        {
            var a = next[i].Config;
            var b = _catalog[i].Config;
            same = a.BuildingId == b.BuildingId && a.DisplayName == b.DisplayName &&
                a.Footprint.Equals(b.Footprint) &&
                a.UsesDirection == b.UsesDirection && a.Fluid.Role == b.Fluid.Role &&
                a.Underground.Kind == b.Underground.Kind && a.Underground.MaximumGap == b.Underground.MaximumGap;
        }
        if (!same)
        {
            _catalog = next;
            CatalogVersion++;
        }
        return true;
    }

    public void SelectBuilding(int buildingId)
    {
        if (!isActiveAndEnabled)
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
            if (config.BuildingId != buildingId)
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
            Status = _underground.Kind == UndergroundTransportKind.None ? config.DisplayName.ToString() : "첫 번째 끝을 선택하세요";
            UpdatePreview();
            return;
        }
    }

    public void BeginCopyRange() => SetRangeMode(BuildingToolModeEnum.CopyRange, "복사할 범위를 드래그하세요");
    public void BeginDemolitionRange() => SetRangeMode(BuildingToolModeEnum.DemolitionRange, "철거/현장 취소/바닥 회수 범위를 드래그하세요");

    private void SetRangeMode(BuildingToolModeEnum mode, string status)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }
        _choosingSecondEnd = false;
        Mode = mode;
        _dragging = false;
        _preview.Clear();
        Status = status;
        Changed?.Invoke();
    }

    public void CancelTool()
    {
        _choosingSecondEnd = false;
        Mode = BuildingToolModeEnum.None;
        _dragging = false;
        _preview.Clear();
        _candidates.Clear();
        ResetPipeFluidSelection();
        Status = "건물을 선택하세요";
        Changed?.Invoke();
    }

    private void OnFrame(WorldInputFrame frame)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }
        if (!RefreshWorld())
        {
            _preview.Clear();
            ResetPipeFluidSelection();
            return;
        }
        if (frame.Construction.Has(WorldConstructionCommandEnum.Cancel))
        {
            CancelTool();
            return;
        }
        int slot = frame.Construction.SelectedSlot;
        if (slot > 0 && slot <= _catalog.Count)
        {
            SelectBuilding(_catalog[slot - 1].Config.BuildingId);
        }
        if (frame.Construction.Has(WorldConstructionCommandEnum.Copy))
        {
            BeginCopyRange();
        }
        if (frame.Construction.Has(WorldConstructionCommandEnum.RangeDemolish))
        {
            BeginDemolitionRange();
        }
        bool rotatePressed = frame.Construction.Has(WorldConstructionCommandEnum.Rotate);
        if (rotatePressed && !IsPlacingPipe)
        {
            Rotate();
        }

        bool cancelled = frame.Primary.HasFlag(WorldPointerButtonStateEnum.Cancelled) ||
            frame.Secondary.HasFlag(WorldPointerButtonStateEnum.Cancelled);
        _hasPointer = frame.HasWorldPosition;
        if (!_hasPointer || cancelled)
        {
            if (cancelled)
            {
                CancelTunnelGesture();
            }
            // UI/포커스 취소는 제스처만 버린다. 선택/복사본은 World 교체나 비활성화 때 정리한다.
            _dragging = false;
            _preview.Clear();
            ResetPipeFluidSelection();
            Changed?.Invoke();
            return;
        }
        if (IsPlacingPipe && !_dragging && !_pointer.Equals(frame.GridCell))
        {
            _initialPipeFluidId = 0;
        }
        _pointer = frame.GridCell;
        if (rotatePressed && IsPlacingPipe)
        {
            UpdatePreview();
            AdvancePipeFluidSelection();
        }
        if (frame.Secondary.HasFlag(WorldPointerButtonStateEnum.Pressed))
        {
            if (frame.Construction.SettingsModifier)
            {
                if (Mode == BuildingToolModeEnum.None && _dragging && frame.Secondary.HasFlag(WorldPointerButtonStateEnum.Released))
                {
                    ProcessGesture(WorldPointerButtonStateEnum.Released);
                }
                CopySettings();
                return;
            }
            if (Mode != BuildingToolModeEnum.None)
            {
                CancelTool();
                return;
            }
        }
        if (frame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed))
        {
            if (frame.Construction.SettingsModifier)
            {
                PasteSettings();
                return;
            }
        }
        // 모드 없음은 우클릭 철거, 선택 도구는 좌클릭 제스처를 소유한다.
        ProcessGesture(Mode == BuildingToolModeEnum.None ? frame.Secondary : frame.Primary);
    }

    internal bool HandleFrame(WorldInputFrame frame)
    {
        bool consumed = Mode != BuildingToolModeEnum.None || _dragging || frame.Construction.SettingsModifier ||
            frame.Secondary != WorldPointerButtonStateEnum.None || frame.Construction.SelectedSlot > 0 ||
            frame.Construction.Has(WorldConstructionCommandEnum.Copy) ||
            frame.Construction.Has(WorldConstructionCommandEnum.RangeDemolish) ||
            frame.Construction.Has(WorldConstructionCommandEnum.Cancel);
        OnFrame(frame);
        return consumed || Mode != BuildingToolModeEnum.None;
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
        _hasPointer = false;
        _preview.Clear();
        _candidates.Clear();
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
                    BuildingPlacementRequestUtility.Submit(_world.EntityManager,
                        new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), _candidates.ToArray());
                    _choosingSecondEnd = false;
                    Status = "지하 연결 건설 요청을 접수했습니다. 다음 입구를 선택하세요";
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
            UpdatePreview();
            CompleteGesture();
            _dragging = false;
        }
        // 빈 복사를 끝내 도구가 해제되면 같은 좌클릭으로 우클릭 철거를 시작할 수 없다.
        if (pressed && usesSecondary == (Mode == BuildingToolModeEnum.None))
        {
            _start = _pointer;
            _dragging = true;
            if (released && !held)
            {
                UpdatePreview();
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
            Status = "회전할 수 없는 좌표 범위입니다";
        }
    }

    private void UpdatePreview()
    {
        _preview.Clear();
        _pipeFluidOptions.Clear();
        PipeFluidSelection = string.Empty;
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
                        Status = $"같은 행이나 열에서 출구 선택 / 최대 {_underground.MaximumGap}칸";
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
                Status = $"사이 {segment.Distance - 1}칸 / 최대 {_underground.MaximumGap}칸";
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
                Status = "배치 범위 또는 후보 수 제한을 초과했습니다";
            }
            else
            {
                bool ready = BuildingToolWorld.Preview(_world.EntityManager, _candidates, _preview);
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
            BuildingToolWorld.RequestBuildingRemoval(_world.EntityManager, SelectionFirst, SelectionLast);
        }
        else if (Mode == BuildingToolModeEnum.CopyRange)
        {
            _blueprint = BuildingToolWorld.Copy(_world.EntityManager, _start, _pointer);
            Mode = _blueprint.Count > 0 ? BuildingToolModeEnum.Blueprint : BuildingToolModeEnum.None;
            Status = _blueprint.Count + "개 배치 정보 복사";
        }
        else if (Mode == BuildingToolModeEnum.DemolitionRange)
        {
            BuildingToolWorld.RequestRange(_world.EntityManager, _start, _pointer);
            Status = "범위 작업 요청을 접수했습니다";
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
                BuildingPlacementRequestUtility.Submit(_world.EntityManager,
                    new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), _candidates.ToArray());
                Status = _candidates.Count + "개 묶음 요청 접수";
            }
            else
            {
                Status = "배치 불가능한 후보가 있어 전체 요청을 보내지 않았습니다";
            }
            ResetPipeFluidSelection();
        }
    }

    private void CopySettings()
    {
        _dragging = false;
        Entity target = BuildingToolWorld.TargetAt(_world.EntityManager, _pointer);
        if (!BuildingToolWorld.TryCapture(_world.EntityManager, target, out var candidate))
        {
            Status = "복사할 설정이 없습니다";
            Changed?.Invoke();
            return;
        }
        if (!candidate.Settings.HasValues)
        {
            Status = "복사할 설정이 없습니다";
            Changed?.Invoke();
            return;
        }
        if (candidate.Settings.InitialPipeFluidId != 0)
        {
            Status = "첫 연결 유체는 범위 복사에 포함됩니다";
            Changed?.Invoke();
            return;
        }
        _copiedSettings = candidate.Settings;
        Status = "설정을 복사했습니다";
        Changed?.Invoke();
    }

    private void PasteSettings()
    {
        _dragging = false;
        Entity target = BuildingToolWorld.TargetAt(_world.EntityManager, _pointer);
        Status = "설정을 적용할 수 없습니다";
        if (!BuildingToolWorld.TryCapture(_world.EntityManager, target, out _))
        {
            Changed?.Invoke();
            return;
        }
        if (_world.EntityManager.HasComponent<ConstructionSite>(target))
        {
            Status = "설정 붙여넣기는 완공 건물만 지원합니다";
            Changed?.Invoke();
            return;
        }
        Entity request = BuildingSettingsUtility.Submit(_world.EntityManager, target, _copiedSettings);
        Status = request == Entity.Null ? "설정을 적용할 수 없습니다" : "설정 적용 요청 접수";
        Changed?.Invoke();
    }
}
