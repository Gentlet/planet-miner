using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

public readonly struct BuildingInfoTaskRow
{
    public readonly Entity Task;
    public readonly string Text;
    public readonly bool CanCancel;
    public BuildingInfoTaskRow(Entity task, string text, bool canCancel = true)
    {
        Task = task;
        Text = text;
        CanCancel = canCancel;
    }
}

internal enum BuildingInfoFeedbackScope : byte { Details, Transport, Tasks }
internal enum BuildingInfoTone : byte { Neutral, Normal, Warning }

/// <summary>선택 원본의 화면 투영과 요청 접수를 담당한다. 재고와 작업 상태는 ECS에 유지한다.</summary>
[RequireComponent(typeof(WorldSelectionController))]
public sealed partial class BuildingInfoController : PeriodicWorldView
{
    private WorldSelectionController _selection;
    private World _world;
    private ulong _feedbackToken;
    private bool _noticeInitialized;
    private uint _observedResetRevision;
    private Entity _constructionCancelRequest;
    private float _resetNoticeUntil;
    private ResearchCycleResetReasonEnum _resetReason;
    private readonly StringBuilder _text = new StringBuilder();
    private readonly Dictionary<Entity, (string Target, string Action, BuildingInfoFeedbackScope Scope)> _requestLabels = new();
    public readonly List<BuildingInfoTaskRow> Tasks = new List<BuildingInfoTaskRow>();
    public readonly List<ItemIndex> ItemTypes = new List<ItemIndex>();
    public string Title { get; private set; }
    public string Details { get; private set; }
    public string Feedback { get; private set; }
    internal bool IsFeedbackError { get; private set; }
    internal bool IsFeedbackPending { get; private set; }
    internal int PendingFeedbackCount => _requestLabels.Count;
    internal string FeedbackContext { get; private set; }
    internal BuildingInfoFeedbackScope FeedbackScope { get; private set; }
    internal float FeedbackExpiresAt { get; private set; }
    internal Entity TransportTask { get; private set; }
    internal string TransportRoute { get; private set; }
    internal string SelectionState { get; private set; }
    internal bool IsMainFacility { get; private set; }
    internal bool ShowSelectionDetails { get; private set; }
    internal bool IsDroneSelected { get; private set; }
    internal readonly List<(string Name, string Title, string Text)> Sections = new();
    public bool HasCrafting { get; private set; }
    public bool HasEditableFilter { get; private set; }
    public bool CanImportItems { get; private set; }
    public bool CanExportItems { get; private set; }
    public bool HasGeneralStorage { get; private set; }
    public bool HasInput { get; private set; }
    public bool HasProductOutput { get; private set; }
    public bool HasSelection { get; private set; }
    public int SelectedRecipe { get; private set; }
    internal int SelectedBuildingId { get; private set; }
    internal bool SelectedRecipeUsesFluid { get; private set; }
    public bool CanEditRecipe { get; private set; }
    public StorageFilter Filter { get; private set; }
    internal float? MiningProgress { get; private set; }
    internal float? CraftingProgress { get; private set; }
    internal float? ResearchProgress { get; private set; }
    internal string CraftingStatus { get; private set; }
    internal string WorkPowerStatus { get; private set; }
    internal BuildingInfoTone WorkPowerTone { get; private set; }
    internal BuildingInfoTone FuelTone { get; private set; }
    internal FuelEnergyState? FuelProgress { get; private set; }
    internal bool IsResearchFacility { get; private set; }
    internal bool HasActiveResearch { get; private set; }
    internal bool CanCancelConstruction { get; private set; }
    internal float? ConstructionProgress { get; private set; }
    internal readonly List<BuildingInfoSlot> ConstructionMaterials = new();
    internal readonly List<ItemIndex> StoppedSupplies = new();
    internal readonly List<BuildingInfoSlot> CraftingRequirements = new();
    internal readonly List<(ItemIndex Item, int Amount)> ResearchShortages = new();
    internal readonly List<(string Name, string Status, double Amount, double Capacity)> FluidNetworks = new();
    internal readonly List<(DirectionEnum Side, bool Input)> RoutingPorts = new();

    public event Action Changed;
    public event Action SelectionChanged;
    internal event Action<WorldUiRequestFeedback> RequestCompleted;
    private void OnEnable()
    {
        _selection = GetComponent<WorldSelectionController>();
        _selection.Changed += OnSelectionChanged;
        OnSelectionChanged();
    }

    private void OnDisable()
    {
        if (_selection != null)
        {
            _selection.Changed -= OnSelectionChanged;
        }

        WorldUiRequestFeedbackRelay.Unregister(_feedbackToken);
        _requestLabels.Clear();
        _feedbackToken = 0;
        _world = null;
        HasSelection = false;
        Changed?.Invoke();
    }

    private void OnSelectionChanged()
    {
        _noticeInitialized = false;
        _resetNoticeUntil = 0f;
        WorldUiRequestFeedbackRelay.ClearPending(_feedbackToken);
        _requestLabels.Clear();
        Feedback = string.Empty;
        IsFeedbackError = false;
        IsFeedbackPending = false;
        FeedbackContext = string.Empty;
        TransportTask = Entity.Null;
        Refresh();
        SelectionChanged?.Invoke();
    }

    public override void Refresh()
    {
        if (!ReferenceEquals(_world, _selection.SelectedWorld))
        {
            _constructionCancelRequest = Entity.Null;
            WorldUiRequestFeedbackRelay.Unregister(_feedbackToken);
            _requestLabels.Clear();
            _feedbackToken = 0;
            _world = _selection.SelectedWorld;
            _feedbackToken = WorldUiRequestFeedbackRelay.Register(_world, ReceiveFeedback);
        }

        ClearDisplayData();
        HasSelection = CanSubmit();
        if (HasSelection)
        {
            ReadSelectionData(_world.EntityManager, _selection.Selected);
        }
        else
        {
            Title = string.Empty;
            Details = string.Empty;
        }

        // 주기 갱신과 선택 전환 모두 표시 자료가 준비된 뒤 한 번만 알린다.
        Changed?.Invoke();
    }

    private void ClearDisplayData()
    {
        GeneralSlots.Clear();
        InputSlots.Clear();
        ProductSlots.Clear();
        DroneSlots.Clear();
        ConstructionMaterials.Clear();
        StoppedSupplies.Clear();
        CraftingRequirements.Clear();
        ResearchShortages.Clear();
        FluidNetworks.Clear();
        RoutingPorts.Clear();
        PowerParticipants.Clear();
        Recipes.Clear();
        _itemStackLimits.Clear();
        Sections.Clear();
        SelectedRecipe = 0;
        SelectedBuildingId = 0;
        SelectedRecipeUsesFluid = false;
        Filter = default;
        SelectionState = string.Empty;
        IsMainFacility = false;
        ShowSelectionDetails = false;
        IsDroneSelected = false;
        CurrentRecipeName = string.Empty;
        HasPowerGridSection = false;
        GridDisplay = default;
        HasDroneStationTarget = false;
        IsSelectedDroneDocked = false;
        StationChargingSummary = string.Empty;
        DroneStationName = string.Empty;
        DroneStationActionName = string.Empty;
        DroneStationActionReason = string.Empty;
        DroneStoreReason = string.Empty;
        DroneBattery = null;
        FuelGenerationSummary = string.Empty;
        IsResearchFacility = false;
        HasActiveResearch = false;
        CanCancelConstruction = false;
        ConstructionProgress = null;
        Tasks.Clear();
        ItemTypes.Clear();
        HasCrafting = false;
        HasEditableFilter = false;
        CanImportItems = false;
        CanExportItems = false;
        HasGeneralStorage = false;
        HasInput = false;
        HasProductOutput = false;
        CanEditRecipe = false;
        TransportRoute = string.Empty;
        MiningProgress = null;
        CraftingProgress = null;
        ResearchProgress = null;
        CraftingStatus = string.Empty;
        WorkPowerStatus = string.Empty;
        WorkPowerTone = BuildingInfoTone.Neutral;
        FuelTone = BuildingInfoTone.Neutral;
        FuelProgress = null;
    }

    private void ReadSelectionData(EntityManager manager, Entity entity)
    {
        _text.Clear();
        HasCrafting = manager.HasComponent<CrafterState>(entity);
        HasEditableFilter = manager.HasComponent<EditableStorageFilter>(entity);
        HasGeneralStorage = DroneTransportEndpointUtility.IsArea(manager, entity, DroneTransportAreaEnum.GeneralStorage);
        HasInput = DroneTransportEndpointUtility.IsArea(manager, entity, DroneTransportAreaEnum.Input);
        HasProductOutput = DroneTransportEndpointUtility.IsArea(manager, entity, DroneTransportAreaEnum.Product);
        CanImportItems = (HasGeneralStorage || HasInput) &&
            DroneTransportEndpointUtility.AllowsExplicitTarget(manager, DroneLogisticsTaskKindEnum.StorageImport, entity);
        CanExportItems = (HasGeneralStorage || HasInput || HasProductOutput) &&
            DroneTransportEndpointUtility.AllowsExplicitTarget(manager, DroneLogisticsTaskKindEnum.StorageExport, entity);
        bool site = manager.HasComponent<ConstructionSite>(entity);
        bool building = manager.HasComponent<BuildingIdentity>(entity);
        IsDroneSelected = manager.HasComponent<DroneWorker>(entity);
        ShowSelectionDetails = site || building || IsDroneSelected;
        if (!ShowSelectionDetails)
        {
            Title = manager.HasComponent<ItemIdentity>(entity)
                ? BuildingInfoItemCatalog.GetName(manager.GetComponentData<ItemIdentity>(entity).Type) : string.Empty;
            Details = string.Empty;
            return;
        }

        int buildingId = site ? manager.GetComponentData<ConstructionSite>(entity).TargetBuildingId :
            building ? manager.GetComponentData<BuildingIdentity>(entity).BuildingId : 0;
        SelectedBuildingId = buildingId;
        TryReadBuildingConfig(manager, buildingId, out var buildingConfig);
        Title = IsDroneSelected ? "드론" : ReadBuildingName(buildingConfig, site);
        SelectionState = site ? "공사 현장" : string.Empty;
        ReadCatalog(manager, buildingId);

        if (site)
        {
            ReadConstructionSite(manager, entity);
        }
        IsMainFacility = buildingConfig.Placement.BootstrapOnly && !site;
        if (IsMainFacility)
        {
            SelectionState = buildingConfig.Placement.Indestructible ? "철거 불가" : string.Empty;
        }
        ReadWorkStatus(manager, entity);
        if (building && manager.HasComponent<BuildingBehavior>(entity))
        {
            ReadBehavior(manager, entity, manager.GetComponentData<BuildingBehavior>(entity));
        }
        if (IsDroneSelected)
        {
            ReadDrone(manager, entity);
            CompleteSection("drone", "드론 활동");
        }
        ReadBelt(manager, entity);
        CompleteSection("belt", manager.HasComponent<SplitterRoutingState>(entity) ? "분배" :
            manager.HasComponent<MergerRoutingState>(entity) ? "합류" : "벨트");
        AppendUndergroundStatus(manager, entity);
        CompleteSection("underground", "지하 운송");
        AppendFluidStatus(manager, entity);
        CompleteSection("fluid", "유체");

        if (building) ReadItemTransport(buildingConfig);
        ReadPowerStatus(manager, entity, buildingConfig);
        ReadServiceRanges(manager, entity, buildingConfig);
        if (manager.HasComponent<StorageFilter>(entity))
        {
            Filter = manager.GetComponentData<StorageFilter>(entity);
        }
        ReadInventorySlots(manager, entity);
        ReadTasks(manager, entity);

        BuildDetailsText();
    }

    private void ReadWorkStatus(EntityManager manager, Entity entity)
    {
        if (HasCrafting)
        {
            ReadCraftingStatus(manager, entity);
        }
        if (manager.HasComponent<MinerState>(entity))
        {
            ReadMiningStatus(manager, entity);
        }
        IsResearchFacility = manager.HasComponent<ResearchCycleState>(entity);
        if (IsResearchFacility)
        {
            HasActiveResearch = ResearchStatusTextUtility.Append(manager, entity, _text, out float? researchProgress, ResearchShortages,
                BuildingInfoPowerGrid.ReadSampleDuration(_world) > 0f);
            ResearchProgress = researchProgress;
            if (HasActiveResearch)
            {
                ReadWorkPowerStatus(manager, entity);
            }
            ReadResearchResetNotice(manager);
            CompleteSection("lab", "연구");
        }
    }

    private void BuildDetailsText()
    {
        _text.Clear();
        foreach (var section in Sections)
        {
            _text.AppendLine(section.Text);
        }
        if (!string.IsNullOrEmpty(WorkPowerStatus))
        {
            _text.AppendLine(WorkPowerStatus);
        }
        Details = _text.ToString();
    }

    private void ReadResearchResetNotice(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(ResearchRegistry), typeof(ResearchCycleResetResult));
        if (query.CalculateEntityCount() != 1)
        {
            return;
        }
        var notice = manager.GetComponentData<ResearchCycleResetResult>(query.GetSingletonEntity());
        if (_noticeInitialized && notice.Revision != _observedResetRevision)
        {
            _resetNoticeUntil = Time.unscaledTime + 2.5f;
            _resetReason = notice.Reason;
        }
        _noticeInitialized = true;
        _observedResetRevision = notice.Revision;
        if (Time.unscaledTime < _resetNoticeUntil)
        {
            _text.AppendLine(_resetReason == ResearchCycleResetReasonEnum.SelectionChanged
                ? "연구 변경으로 시설의 진행 주기를 초기화했습니다." : "연구 완료로 시설의 진행 주기를 초기화했습니다.");
        }
    }

    private void ReadTasks(EntityManager manager, Entity entity)
    {
        Entity demolition = Entity.Null;
        if (manager.HasComponent<PendingBuildingDemolition>(entity))
        {
            Entity owner = entity;
            if (manager.HasComponent<UndergroundEndpoint>(entity))
            {
                var end = manager.GetComponentData<UndergroundEndpoint>(entity);
                if (!end.IsEntrance) owner = end.Partner;
            }
            demolition = manager.GetComponentData<PendingBuildingDemolition>(owner).Task;
        }
        else if (manager.HasComponent<PreparingStationDemolition>(entity))
            demolition = manager.GetComponentData<PreparingStationDemolition>(entity).Task;
        if (manager.HasComponent<DroneLogisticsTask>(demolition) && manager.HasComponent<DroneDemolitionProgress>(demolition))
        {
            var task = manager.GetComponentData<DroneLogisticsTask>(demolition);
            var status = manager.GetComponentData<DroneDemolitionProgress>(demolition);
            string text = task.State == DroneLogisticsTaskStateEnum.ExecutionConfirmed ? "철거 확정" :
                status.AwaitingRelocation ? "정거장 드론 이전 중" :
                status.AwaitingSpace && status.RemainingStock > 0 ? $"창고 공간 부족 / 재고 {status.RemainingStock}개 남음" :
                status.AwaitingSpace ? "창고 공간 부족" :
                status.RemainingStock > 0 ? $"재고 {status.RemainingStock}개 남음" :
                status.RequiredWorkers == 0 ? "재고 확인 중" :
                status.AssignedWorkers == 0 ? $"운반 가능한 드론 대기 / {status.RequiredWorkers}기 필요" :
                $"환급 드론 {status.ArrivedWorkers}/{status.AssignedWorkers}기 도착";
            if (task.State == DroneLogisticsTaskStateEnum.Open || task.State == DroneLogisticsTaskStateEnum.ExecutionConfirmed)
                Tasks.Add(new BuildingInfoTaskRow(demolition, text, task.State == DroneLogisticsTaskStateEnum.Open));
        }

        using var query = manager.CreateEntityQuery(typeof(DroneLogisticsTask), typeof(DroneTransportRequirement), typeof(DroneTransportProgress));
        using var tasks = query.ToEntityArray(Allocator.Temp);
        foreach (Entity root in tasks)
        {
            var task = manager.GetComponentData<DroneLogisticsTask>(root);
            if (task.Target != entity || task.DemolitionRoot != Entity.Null)
            {
                continue;
            }

            var goal = manager.GetComponentData<DroneTransportRequirement>(root);
            var progress = manager.GetComponentData<DroneTransportProgress>(root);
            string caption = $"{TaskKindName(task.Kind)} / {TransportAreaName(task.Area)} / {BuildingInfoItemCatalog.GetName(task.ItemType)}";
            string status = task.State switch
            {
                DroneLogisticsTaskStateEnum.Open => "진행 중",
                DroneLogisticsTaskStateEnum.Closed => "종료",
                DroneLogisticsTaskStateEnum.Cancelled => "취소됨",
                DroneLogisticsTaskStateEnum.ExecutionConfirmed => "실행 확정",
                _ => "상태 확인 중"
            };
            bool canCancel = task.State != DroneLogisticsTaskStateEnum.Cancelled;
            Tasks.Add(new BuildingInfoTaskRow(root, $"{caption}\n인계 {progress.DeliveredQuantity} / {goal.Quantity}개 / {status}", canCancel));
        }
        if (TransportTask != Entity.Null && Tasks.Exists(task => task.Task == TransportTask))
        {
            TransportRoute = ReadTransportRoute(manager, TransportTask);
        }
    }

    private static string ReadTransportRoute(EntityManager manager, Entity task)
    {
        var route = manager.GetComponentData<DroneLogisticsTask>(task);
        bool importing = route.Kind == DroneLogisticsTaskKindEnum.StorageImport;
        var counterparts = new HashSet<Entity>();
        using var query = manager.CreateEntityQuery(typeof(DroneTaskAssignment));
        using var assignments = query.ToComponentDataArray<DroneTaskAssignment>(Allocator.Temp);
        foreach (var assignment in assignments)
        {
            if (assignment.Task != task || assignment.State < DroneTaskAssignmentStateEnum.MovingToSource ||
                assignment.State > DroneTaskAssignmentStateEnum.AwaitingDelivery)
            {
                continue;
            }
            Entity counterpart = importing ? assignment.Source : assignment.Destination;
            if (DroneSchedulingUtility.IsActiveEntity(manager, counterpart))
            {
                counterparts.Add(counterpart);
            }
        }
        if (counterparts.Count == 0)
        {
            return string.Empty;
        }
        var names = new List<string>();
        foreach (Entity counterpart in counterparts)
        {
            names.Add(DescribeBuilding(manager, counterpart));
        }
        names.Sort(StringComparer.Ordinal);
        return $"배정된 {(importing ? "가져올" : "받을")} 보관소 / {string.Join(", ", names)}";
    }

    private void ReadCatalog(EntityManager manager, int buildingId)
    {
        using (var query = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement)))
        {
            if (query.CalculateEntityCount() == 1)
            {
                foreach (var item in manager.GetBuffer<ItemConfigElement>(query.GetSingletonEntity(), true))
                {
                    if (item.ItemType != ItemIndex.None && item.MaxStack > 0)
                    {
                        ItemTypes.Add(item.ItemType);
                        _itemStackLimits[item.ItemType] = item.MaxStack;
                    }
                }
            }
        }

        ReadRecipeChoices(manager, buildingId);
    }

    public void RequestTransport(DroneLogisticsTaskKindEnum kind, DroneTransportAreaEnum area, ItemIndex type, int quantity)
    {
        if (!CanSubmit())
        {
            return;
        }
        int maximum = ReadTransportMaximum(kind, area, type, out string reason);
        if (quantity <= 0 || quantity > maximum)
        {
            Feedback = maximum > 0 ? $"수량을 1~{maximum}개로 입력하세요." : reason;
            IsFeedbackError = true;
            IsFeedbackPending = false;
            FeedbackContext = Title;
            FeedbackScope = BuildingInfoFeedbackScope.Transport;
            Changed?.Invoke();
            return;
        }

        Entity request = DroneTaskRequestUtility.SubmitTransport(_world.EntityManager, kind, _selection.Selected, type, quantity, area);
        TransportTask = Entity.Null;
        TransportRoute = string.Empty;
        string direction = kind == DroneLogisticsTaskKindEnum.StorageImport ? "반입" : "반출";
        TrackRequest(request, $"{BuildingInfoItemCatalog.GetName(type)} {quantity}개 {direction}", BuildingInfoFeedbackScope.Transport);
    }

    internal bool IsSupplyResumePending(ItemIndex item) =>
        CanSubmit() && ConstructionSupplyUi.IsResumePending(_world.EntityManager, _selection.Selected, item);

    internal void ResumeSupply(ItemIndex item)
    {
        if (!CanSubmit() || !CanChangeConstructionSite(_world.EntityManager, _selection.Selected))
        {
            return;
        }

        Entity request = ConstructionSupplyUi.RequestResume(_world.EntityManager, _selection.Selected, item);
        if (request == Entity.Null)
        {
            Refresh();
            return;
        }

        TrackRequest(request, $"{BuildingInfoItemCatalog.GetName(item)} 공급 재개 요청");
    }

    internal void CancelConstruction()
    {
        if (!CanSubmit() || !CanChangeConstructionSite(_world.EntityManager, _selection.Selected))
        {
            return;
        }

        var manager = _world.EntityManager;
        Entity request = manager.CreateEntity(typeof(CancelConstructionRequest));
        manager.SetComponentData(request, new CancelConstructionRequest(_selection.Selected));
        _constructionCancelRequest = request;
        CanCancelConstruction = false;
        TrackRequest(request, "공사 취소 요청");
    }

    private bool CanChangeConstructionSite(EntityManager manager, Entity site) => IsConstructionCancellable(manager, site) &&
        (!manager.HasComponent<CancelConstructionRequest>(_constructionCancelRequest) ||
         manager.GetComponentData<CancelConstructionRequest>(_constructionCancelRequest).TargetSite != site);

    public void CancelTask(Entity task)
    {
        if (!CanSubmit())
        {
            return;
        }

        Entity request = DroneTaskRequestUtility.SubmitCancel(_world.EntityManager, task);
        TrackRequest(request, "작업 취소 요청", BuildingInfoFeedbackScope.Tasks);
    }

    internal void ActivateStoredDrone(int sourceSlotIndex)
    {
        if (!CanSubmit())
        {
            return;
        }
        if (!_world.EntityManager.HasComponent<DroneStation>(_selection.Selected))
        {
            return;
        }

        SubmitStationRequest(Entity.Null, _selection.Selected, DroneStationOperation.ActivateStored, sourceSlotIndex);
    }

    internal void RequestDroneStation(DroneStationOperation operation)
    {
        if (!CanSubmit())
        {
            return;
        }
        if (!TryGetDroneStation(_world.EntityManager, _selection.Selected, out var station, out _))
        {
            return;
        }

        SubmitStationRequest(_selection.Selected, station, operation);
    }

    private void SubmitStationRequest(Entity drone, Entity station, DroneStationOperation operation, int sourceSlotIndex = -1)
    {
        Entity request = DroneStationRequestUtility.Submit(_world.EntityManager, drone, station, operation, sourceSlotIndex);
        TrackRequest(request, "드론 요청");
    }

    public Entity SubmitSettings(in PlannedBuildingSettings settings)
    {
        if (!CanSubmit())
        {
            return Entity.Null;
        }

        Entity request = BuildingSettingsUtility.Submit(_world.EntityManager, _selection.Selected, settings);
        TrackRequest(request, settings.HasRecipe ? "레시피 변경 요청" : "입고 필터 변경 요청");
        return request;
    }

    private void TrackRequest(Entity request, string label, BuildingInfoFeedbackScope scope = BuildingInfoFeedbackScope.Details)
    {
        IsFeedbackError = request == Entity.Null;
        IsFeedbackPending = !IsFeedbackError;
        FeedbackScope = scope;
        FeedbackContext = Title;
        if (!IsFeedbackError)
        {
            WorldUiRequestFeedbackRelay.Track(_world.EntityManager, _feedbackToken, request);
            _requestLabels.Add(request, (Title, label, scope));
        }
        Feedback = IsFeedbackError ? $"현재 상태에서 {label}을 제출할 수 없습니다." : $"{label} 처리 대기";
        Changed?.Invoke();
    }

    internal void DismissTransportError()
    {
        if (FeedbackScope == BuildingInfoFeedbackScope.Transport && IsFeedbackError)
        {
            Feedback = string.Empty;
            IsFeedbackError = false;
        }
    }

    internal void DismissCompletedFeedback()
    {
        if (!IsFeedbackError && !IsFeedbackPending)
        {
            Feedback = string.Empty;
        }
    }

    private bool CanSubmit()
    {
        if (!isActiveAndEnabled)
        {
            return false;
        }

        if (_world == null)
        {
            return false;
        }

        if (!_world.IsCreated)
        {
            return false;
        }

        if (!ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld))
        {
            return false;
        }

        if (!ReferenceEquals(_world, _selection.SelectedWorld))
        {
            return false;
        }

        if (_selection.Selected == Entity.Null)
        {
            return false;
        }

        return _world.EntityManager.Exists(_selection.Selected);
    }

    private void ReceiveFeedback(WorldUiRequestFeedback result)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }


        // 선택 갱신보다 이전 World의 결과 소비가 먼저 실행될 수 있다.
        if (!ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld))
        {
            return;
        }

        if (!_requestLabels.Remove(result.Request, out var context))
        {
            return;
        }
        bool rejected = result.Disposition == WorldUiRequestDispositionEnum.Rejected;
        // 동시에 처리한 요청의 성공 알림이 먼저 도착한 거절 사유를 덮지 않게 한다.
        if (rejected || !IsFeedbackError)
        {
            Feedback = result.Message;
            IsFeedbackError = rejected;
            IsFeedbackPending = false;
            FeedbackContext = $"{context.Target} / {context.Action}";
            FeedbackScope = context.Scope;
            FeedbackExpiresAt = Time.unscaledTime + 4f;
        }
        if (context.Scope == BuildingInfoFeedbackScope.Transport && !rejected)
        {
            TransportTask = result.RelatedTask;
        }
        Refresh();
        RequestCompleted?.Invoke(result);
    }
}
