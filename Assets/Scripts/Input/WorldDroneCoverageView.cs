using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

/// <summary>공개 정거장 활동 영역과 유효한 배치 후보를 비교해 드론 범위만 표시한다.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Camera), typeof(WorldConstructionController))]
public sealed class WorldDroneCoverageView : PeriodicWorldView
{
    private static readonly Color CoverageFill = new(0.12f, 0.74f, 0.64f, 0.025f);
    private static readonly Color CoverageEdge = new(0.43f, 0.90f, 0.79f, 0.90f);
    private static readonly Color ProposedFill = new(0.94f, 0.74f, 0.30f, 0.04f);
    private static readonly Color ProposedEdge = new(1f, 0.82f, 0.51f, 1f);
    private static readonly Color CoveredCell = new(0.36f, 0.96f, 0.84f, 0.10f);
    private static readonly Color UncoveredFootprint = new(1f, 0.58f, 0.35f, 0.81f);

    private readonly List<(Entity Station, DroneStationActivityBounds Bounds)> _stationBounds = new();
    private readonly Dictionary<int, int> _stationRanges = new();
    private readonly List<BuildingToolPreviewItem> _placements = new();
    private readonly Plane[] _viewFrustum = new Plane[6];
    private World _world;
    private WorldConstructionController _tools;
    private WorldSelectionController _selection;
    private Camera _camera;
    private WorldOverlayMesh _mesh;
    private bool _hasStationSnapshot;
    private bool _wasPlacing;

    public string Status { get; private set; } = string.Empty;
    internal string Readout { get; private set; } = string.Empty;
    internal string Annotation { get; private set; } = string.Empty;
    internal int2 AnnotationCell { get; private set; }
    public event Action StatusChanged;

    private void OnEnable()
    {
        var shader = Shader.Find("Sprites/Default");
        if (shader == null)
        {
            Debug.LogError("드론 범위 오버레이 셰이더가 없습니다.", this);
            enabled = false;
            return;
        }

        _tools = GetComponent<WorldConstructionController>();
        _selection = GetComponent<WorldSelectionController>();
        _camera = GetComponent<Camera>();
        _mesh = new WorldOverlayMesh(shader, "Drone coverage overlay", 1400);
        _tools.Changed += OnToolChanged;
        if (_selection != null)
        {
            _selection.Changed += Refresh;
        }
        Refresh();
    }

    private void OnDisable()
    {
        if (_tools != null)
        {
            _tools.Changed -= OnToolChanged;
        }
        if (_selection != null)
        {
            _selection.Changed -= Refresh;
        }
        _mesh?.Dispose();
        _mesh = null;
        ResetWorld(null);
        SetStatus(string.Empty);
    }

    public override void Refresh() => UpdateOverlay(refreshStations: true);

    private void OnToolChanged() => UpdateOverlay(refreshStations: false);

    private void UpdateOverlay(bool refreshStations)
    {
        if (_mesh == null)
        {
            return;
        }

        World current = World.DefaultGameObjectInjectionWorld;
        if (!ReferenceEquals(current, _world))
        {
            ResetWorld(current);
            refreshStations = true;
        }
        if (!BuildingToolWorld.IsAvailable(_world))
        {
            Annotation = string.Empty;
            _mesh.Hide();
            SetStatus(string.Empty);
            return;
        }

        bool hasTool = _tools.isActiveAndEnabled && _tools.Mode != BuildingToolModeEnum.None;
        if (!hasTool)
        {
            if (refreshStations || _wasPlacing)
            {
                DrawSelection(_world.EntityManager);
            }
            _wasPlacing = false;
            _placements.Clear();
            _hasStationSnapshot = false;
            return;
        }

        _wasPlacing = true;
        Annotation = string.Empty;
        if (_tools.Preview.Count == 0)
        {
            _placements.Clear();
            _hasStationSnapshot = false;
            _mesh.Hide();
            SetStatus(string.Empty);
            return;
        }

        bool placementsChanged = CapturePlacements();
        if (refreshStations || !_hasStationSnapshot)
        {
            var manager = _world.EntityManager;
            ReadStationRanges(manager);
            _hasStationSnapshot = TryReadStationBounds(manager);
            if (!_hasStationSnapshot)
            {
                _mesh.Hide();
                SetStatus("드론 범위 확인 대기");
                return;
            }
        }
        else if (!placementsChanged)
        {
            return;
        }

        GeometryUtility.CalculateFrustumPlanes(_camera, _viewFrustum);
        _mesh.Begin();
        DrawExistingBounds();
        DrawPlacements();
        _mesh.Publish();
    }

    private void ResetWorld(World world)
    {
        Annotation = string.Empty;
        _world = world;
        _stationRanges.Clear();
        _stationBounds.Clear();
        _placements.Clear();
        _hasStationSnapshot = false;
        _wasPlacing = false;
    }

    private bool CapturePlacements()
    {
        int count = 0;
        bool changed = false;
        foreach (var item in _tools.Preview)
        {
            if (!item.Validation.IsValid)
            {
                continue;
            }
            if (count == _placements.Count)
            {
                _placements.Add(item);
                changed = true;
            }
            else if (!_placements[count].MatchesPlacement(item))
            {
                _placements[count] = item;
                changed = true;
            }
            count++;
        }
        if (count < _placements.Count)
        {
            _placements.RemoveRange(count, _placements.Count - count);
            changed = true;
        }
        return changed;
    }

    private void ReadStationRanges(EntityManager manager)
    {
        if (_stationRanges.Count > 0)
        {
            return;
        }
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        if (!query.HasSingleton<BuildingConfig>())
        {
            return;
        }
        foreach (var config in manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true))
        {
            if (config.DroneStation.IsPresent)
            {
                _stationRanges.Add(config.BuildingId, config.DroneStation.RangeInChunks);
            }
        }
    }

    private bool TryReadStationBounds(EntityManager manager)
    {
        _stationBounds.Clear();
        using var query = manager.CreateEntityQuery(typeof(DroneStationSpatialIndex), typeof(DroneStationSpatialIndexFence));
        if (!query.HasSingleton<DroneStationSpatialIndex>())
        {
            return false;
        }
        // 공개 맵의 Writer만 기다리고 같은 호출에서 값으로 복사한다. Native 맵을 프레임 사이에 보관하지 않는다.
        query.GetSingleton<DroneStationSpatialIndexFence>().State.GetReaderDependency().Complete();
        var index = query.GetSingleton<DroneStationSpatialIndex>();
        if (!index.Map.IsCreated)
        {
            return false;
        }
        foreach (var entry in index.AsReadOnly())
        {
            _stationBounds.Add((entry.Key, entry.Value.Bounds));
        }
        return true;
    }

    private void DrawExistingBounds(DroneStationActivityBounds? focus = null)
    {
        foreach (var station in _stationBounds)
        {
            if (!focus.HasValue || station.Bounds.Overlaps(focus.Value))
            {
                DrawPublishedBounds(station.Bounds);
            }
        }
    }

    private void DrawPublishedBounds(in DroneStationActivityBounds bounds)
    {
        WorldOverlayMesh.GetCellBounds(bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY, out var min, out var max);
        if (WorldOverlayMesh.IsVisible(_viewFrustum, min, max))
        {
            _mesh.Fill(min, max, CoverageFill);
            var inset = Vector2.one * 0.12f;
            _mesh.Outline(min + inset, max - inset, CoverageEdge, dashed: true, thickness: 0.085f);
        }
    }

    private void DrawSelection(EntityManager manager)
    {
        Annotation = string.Empty;
        if (_selection == null || !ReferenceEquals(_selection.SelectedWorld, _world) ||
            _selection.Selected == Entity.Null || !manager.Exists(_selection.Selected) ||
            !manager.HasComponent<GridPosition>(_selection.Selected) || !manager.HasComponent<BuildingFootprint>(_selection.Selected))
        {
            _mesh.Hide();
            SetStatus(string.Empty);
            return;
        }
        if (!TryReadStationBounds(manager))
        {
            _mesh.Hide();
            SetStatus("드론 범위 확인 대기");
            return;
        }

        Entity selected = _selection.Selected;
        AnnotationCell = manager.GetComponentData<GridPosition>(selected).Value;
        string name = BuildingToolbarContent.GetBuildingName(manager, selected);
        GeometryUtility.CalculateFrustumPlanes(_camera, _viewFrustum);
        _mesh.Begin();
        foreach (var station in _stationBounds)
        {
            if (station.Station == selected)
            {
                DrawPublishedBounds(station.Bounds);
                _mesh.Publish();
                Annotation = name + " / 드론 활동 범위 1곳";
                SetStatus(DescribeStationBounds(station.Bounds));
                return;
            }
        }

        var origin = AnnotationCell;
        var footprint = manager.GetComponentData<BuildingFootprint>(selected);
        var direction = BuildingFootprintUtility.GetFootprintDirection(manager, selected);
        var bounds = GetFootprintBounds(origin, footprint.GetEffectiveSize(direction));
        DrawExistingBounds(bounds);
        int coverage = DrawBuildingCoverage(bounds);
        _mesh.Publish();
        Annotation = name + (coverage > 0 ? $" / 드론 범위 {coverage:N0}곳" : " / 드론 범위 밖");
        SetStatus(coverage > 0 ? "드론 범위 안" : "드론 범위 밖");
    }

    private void DrawPlacements()
    {
        Annotation = string.Empty;
        int stations = 0;
        int connectedStations = 0;
        int coveredBuildings = 0;
        DroneStationActivityBounds proposedBounds = default;
        foreach (var item in _placements)
        {
            var candidate = item.Candidate;
            if (_stationRanges.TryGetValue(candidate.BuildingId, out int range))
            {
                stations++;
                proposedBounds = DroneStationRangeUtility.GetActivityBounds(candidate.OriginPosition,
                    candidate.FootprintSize, candidate.Direction, range);
                if (DrawProposedStation(proposedBounds))
                {
                    connectedStations++;
                }
            }
            else if (DrawBuildingCoverage(GetFootprintBounds(candidate.OriginPosition,
                BuildingFootprintUtility.GetEffectiveSize(candidate.FootprintSize, candidate.Direction))) > 0)
            {
                coveredBuildings++;
            }
        }

        int buildings = _placements.Count - stations;
        string stationStatus = string.Empty;
        if (stations == 1)
        {
            string network = connectedStations > 0 ? "기존 드론망과 연결 예상" : "독립 드론망 예상";
            stationStatus = DescribeStationBounds(proposedBounds) + " / " + network;
        }
        else if (stations > 1)
        {
            stationStatus = $"기존 드론망 직접 연결 예상 {connectedStations}/{stations}";
        }
        string buildingStatus = buildings switch
        {
            0 => string.Empty,
            1 => coveredBuildings > 0 ? "드론 범위 안" : "드론 범위 밖",
            _ => $"드론 범위 안 {coveredBuildings}/{buildings}"
        };
        string readout = stations == 1 ? DescribeStationBounds(proposedBounds) : string.Empty;
        SetStatus(JoinStatus(stationStatus, buildingStatus), JoinStatus(readout, buildings == 1 ? buildingStatus : string.Empty));
    }

    private bool DrawProposedStation(in DroneStationActivityBounds bounds)
    {
        WorldOverlayMesh.GetCellBounds(bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY, out var min, out var max);
        _mesh.Fill(min, max, ProposedFill);
        _mesh.BorderedOutline(min, max, ProposedEdge, new Color(0.34f, 0.20f, 0.06f, 0.94f),
            dashed: true, thickness: 0.11f);
        foreach (var existing in _stationBounds)
        {
            if (existing.Bounds.Overlaps(bounds))
            {
                return true;
            }
        }
        return false;
    }

    private static DroneStationActivityBounds GetFootprintBounds(int2 origin, int2 size)
    {
        return new DroneStationActivityBounds
        {
            MinX = origin.x,
            MinY = origin.y,
            MaxX = (long)origin.x + size.x - 1,
            MaxY = (long)origin.y + size.y - 1
        };
    }

    private int DrawBuildingCoverage(in DroneStationActivityBounds bounds)
    {
        int covered = 0;
        foreach (var entry in _stationBounds)
        {
            var station = entry.Bounds;
            if (station.Overlaps(bounds))
            {
                WorldOverlayMesh.GetCellBounds(Math.Max(station.MinX, bounds.MinX), Math.Max(station.MinY, bounds.MinY),
                    Math.Min(station.MaxX, bounds.MaxX), Math.Min(station.MaxY, bounds.MaxY), out var min, out var max);
                _mesh.Fill(min, max, CoveredCell);
                covered++;
            }
        }
        if (covered == 0)
        {
            WorldOverlayMesh.GetCellBounds(bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY, out var min, out var max);
            _mesh.Outline(min, max, UncoveredFootprint, dashed: true);
        }
        return covered;
    }

    private static string DescribeStationBounds(in DroneStationActivityBounds bounds) =>
        $"드론 활동 범위 {bounds.MaxX - bounds.MinX + 1L}×{bounds.MaxY - bounds.MinY + 1L}칸";

    private static string JoinStatus(string first, string second) =>
        first.Length > 0 && second.Length > 0 ? first + " / " + second : first + second;

    private void SetStatus(string status, string readout = null)
    {
        readout ??= status;
        if (Status != status || Readout != readout)
        {
            Status = status;
            Readout = readout;
            StatusChanged?.Invoke();
        }
    }
}
