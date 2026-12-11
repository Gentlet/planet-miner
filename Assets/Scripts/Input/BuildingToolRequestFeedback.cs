using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

/// <summary>최근 배치와 범위 작업의 접수 건수 및 공개된 요청 결과를 보관한다.</summary>
internal sealed class BuildingToolRequestFeedback
{
    private readonly Dictionary<Entity, BuildingToolRangeRequestKind> _pending = new();
    private World _world;
    private ulong _rangeToken;
    private ulong _placementToken;
    private ulong _settingsToken;
    private RequestCounts _siteCancellation;
    private RequestCounts _demolition;
    private RequestCounts _recovery;

    internal struct RequestCounts
    {
        public int Submitted;
        public int Accepted;
        public int Existing;
        public int Unavailable;
        public readonly int Waiting => Submitted - Accepted - Existing - Unavailable;
    }

    public bool HasRange { get; private set; }
    public RequestCounts SiteCancellation => _siteCancellation;
    public RequestCounts Demolition => _demolition;
    public RequestCounts Recovery => _recovery;
    public string PlacementMessage { get; private set; } = string.Empty;
    public bool PlacementRejected { get; private set; }
    public int PlacementCount { get; private set; }
    public string PlacementTime { get; private set; } = string.Empty;
    public float PlacementVisibleUntil { get; private set; }
    public string SettingsTarget { get; private set; } = string.Empty;
    public string SettingsMessage { get; private set; } = string.Empty;
    public bool SettingsRejected { get; private set; }
    public event Action Changed;

    public void SetWorld(World world)
    {
        if (ReferenceEquals(_world, world))
        {
            return;
        }

        WorldUiRequestFeedbackRelay.Unregister(_rangeToken);
        WorldUiRequestFeedbackRelay.Unregister(_placementToken);
        WorldUiRequestFeedbackRelay.Unregister(_settingsToken);
        _world = world;
        _rangeToken = WorldUiRequestFeedbackRelay.Register(world, ReceiveRangeResult);
        _placementToken = WorldUiRequestFeedbackRelay.Register(world, ReceivePlacementResult);
        _settingsToken = WorldUiRequestFeedbackRelay.Register(world, ReceiveSettingsResult);
        ClearRange();
        ClearPlacement();
        ClearSettings();
    }

    public void BeginRange()
    {
        ClearRange();
        HasRange = true;
    }

    private void ClearRange()
    {
        WorldUiRequestFeedbackRelay.ClearPending(_rangeToken);
        _pending.Clear();
        _siteCancellation = default;
        _demolition = default;
        _recovery = default;
        HasRange = false;
    }

    public void TrackRange(Entity request, BuildingToolRangeRequestKind kind)
    {
        WorldUiRequestFeedbackRelay.Track(_world.EntityManager, _rangeToken, request);
        _pending.Add(request, kind);
        GetRangeCounts(kind).Submitted++;
    }

    private void ReceiveRangeResult(WorldUiRequestFeedback feedback)
    {
        if (!ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld) ||
            !_pending.Remove(feedback.Request, out var kind))
        {
            return;
        }

        ref var counts = ref GetRangeCounts(kind);
        switch (feedback.Disposition)
        {
            case WorldUiRequestDispositionEnum.Accepted:
                counts.Accepted++;
                break;
            case WorldUiRequestDispositionEnum.Existing:
                counts.Existing++;
                break;
            default:
                counts.Unavailable++;
                break;
        }
        Changed?.Invoke();
    }

    private ref RequestCounts GetRangeCounts(BuildingToolRangeRequestKind kind)
    {
        switch (kind)
        {
            case BuildingToolRangeRequestKind.CancelSite:
                return ref _siteCancellation;
            case BuildingToolRangeRequestKind.Demolition:
                return ref _demolition;
            default:
                return ref _recovery;
        }
    }

    private void ClearPlacement()
    {
        WorldUiRequestFeedbackRelay.ClearPending(_placementToken);
        PlacementMessage = string.Empty;
        PlacementRejected = false;
        PlacementCount = 0;
        PlacementTime = string.Empty;
        PlacementVisibleUntil = 0f;
    }

    public void TrackPlacement(Entity request, string receipt, int count)
    {
        ClearPlacement();
        WorldUiRequestFeedbackRelay.Track(_world.EntityManager, _placementToken, request);
        PlacementMessage = receipt;
        PlacementCount = count;
        PlacementTime = DateTime.Now.ToString("HH:mm:ss");
        PlacementVisibleUntil = Time.unscaledTime + 8f;
    }

    private void ReceivePlacementResult(WorldUiRequestFeedback feedback)
    {
        if (!ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld))
        {
            return;
        }

        PlacementMessage = feedback.Message;
        PlacementRejected = feedback.Disposition == WorldUiRequestDispositionEnum.Rejected;
        PlacementVisibleUntil = Time.unscaledTime + 8f;
        Changed?.Invoke();
    }

    public void ClearSettings()
    {
        WorldUiRequestFeedbackRelay.ClearPending(_settingsToken);
        SettingsTarget = string.Empty;
        SettingsMessage = string.Empty;
        SettingsRejected = false;
    }

    public void TrackSettings(Entity request, string buildingName, int2 cell)
    {
        ClearSettings();
        WorldUiRequestFeedbackRelay.Track(_world.EntityManager, _settingsToken, request);
        SettingsTarget = $"{buildingName} ({cell.x:N0}, {cell.y:N0})";
        SettingsMessage = "설정 적용 요청 접수";
    }

    private void ReceiveSettingsResult(WorldUiRequestFeedback feedback)
    {
        if (!ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld))
        {
            return;
        }
        SettingsMessage = feedback.Message;
        SettingsRejected = feedback.Disposition == WorldUiRequestDispositionEnum.Rejected;
        Changed?.Invoke();
    }
}
