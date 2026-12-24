using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

public enum FluidPhase : byte
{
    Liquid,
    Gas
}

/// <summary>World의 유체 정의와 배관망 범위. 초기화가 한 번 게시하고 배관망 구성에서 읽는다.</summary>
public struct FluidConfig : IComponentData
{
    public int MaximumNetworkSpan;
}

public struct FluidDefinitionElement : IBufferElementData
{
    public int FluidId;
    public int MaxStack;
    public FixedString128Bytes DisplayName;
    public FluidPhase Phase;
}

[UpdateInGroup(typeof(InitializationSystemGroup))]
[UpdateBefore(typeof(BuildingConfigInitSystem))]
[UpdateBefore(typeof(RecipeInitSystem))]
public partial class FluidConfigInitializationSystem : SystemBase
{
    protected override void OnUpdate()
    {
        Enabled = false;
        if (SimulationFailureUtility.HasFatalError(EntityManager))
        {
            return;
        }

        try
        {
            using var query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<FluidConfig>());
            var fluids = World.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Fluids;
            Entity entity;
            if (query.IsEmptyIgnoreFilter)
            {
                entity = FluidConfigLoader.LoadAndPublish(EntityManager, fluids);
            }
            else
            {
                if (fluids != null && fluids.Count > 0)
                {
                    throw new ArgumentException("사전 등록 유체 설정이 팩 유체를 대체할 수 없습니다.");
                }
                if (query.CalculateEntityCount() != 1 || !FluidConfigLoader.IsPublishedConfigValid(EntityManager, query.GetSingletonEntity()))
                {
                    throw new ArgumentException("Invalid pre-registered fluid configuration.");
                }
                entity = query.GetSingletonEntity();
            }
            EntityManager.AddBuffer<FluidTransferEndpointSnapshotElement>(entity);
            EntityManager.AddBuffer<FluidTransferCandidateElement>(entity);
            EntityManager.AddBuffer<FluidTransferReservationElement>(entity);
            EntityManager.AddBuffer<FluidTransferApplyPlanElement>(entity);
            EntityManager.AddBuffer<WaterIntakeProductionDecisionElement>(entity);
            EntityManager.AddBuffer<WaterIntakeProductionResult>(entity);
        }
        catch (Exception exception)
        {
            SimulationFailureUtility.RecordInitializationFailure(EntityManager,
                $"[FluidConfigInitializationSystem] {exception.Message}", "Fluid configuration initialization failed.");
        }
    }
}

internal static class FluidConfigLoader
{
    internal const string ResourcePath = "Config/FluidConfig";

    private static FluidFile ReadFile()
    {
        var asset = Resources.Load<TextAsset>(ResourcePath);
        return asset == null ? null : JsonConvert.DeserializeObject<FluidFile>(asset.text);
    }

    // 대표 이미지는 UI에서만 읽는다. 유체망과 생산이 순회하는 ECS 정의에는 경로를 복사하지 않는다.
    internal static Dictionary<int, string> ReadTexturePaths()
    {
        var paths = new Dictionary<int, string>();
        FluidFile file;
        try
        {
            file = ReadFile();
        }
        catch (JsonException error)
        {
            Debug.LogWarning($"유체 대표 이미지 설정을 읽을 수 없습니다. {error.Message}");
            return paths;
        }
        if (file == null)
        {
            return paths;
        }
        foreach (var row in file.Fluids)
        {
            if (row == null)
            {
                continue;
            }
            if (string.IsNullOrEmpty(row.TextureResourcePath))
            {
                continue;
            }
            paths[row.FluidId] = row.TextureResourcePath;
        }
        return paths;
    }

    internal static FluidPhase ParsePhase(string phase, string source) => phase switch
    {
        "Liquid" => FluidPhase.Liquid,
        "Gas" => FluidPhase.Gas,
        _ => throw new ArgumentException($"{source} / phase는 Liquid 또는 Gas여야 합니다.")
    };

    internal static Entity LoadAndPublish(EntityManager manager, IReadOnlyList<PackFluid> fluids = null)
    {
        var file = ReadFile();
        if (file == null)
        {
            throw new ArgumentException($"Missing Resources/{ResourcePath}.json.");
        }
        if (file.MaximumNetworkSpan <= 0 || file.Fluids.Count == 0)
        {
            throw new ArgumentException("Fluid configuration requires a positive network span and fluid definitions.");
        }
        var definitions = new List<FluidDefinitionElement>(file.Fluids.Count);
        var ids = new HashSet<int>();
        foreach (var row in file.Fluids)
        {
            if (row == null || !ConfigIdUtility.IsInCategory(row.FluidId, ConfigIdUtility.FluidCategory) ||
                !ids.Add(row.FluidId) || row.MaxStack <= 0 || string.IsNullOrWhiteSpace(row.DisplayName) ||
                Encoding.UTF8.GetByteCount(row.DisplayName) > new FixedString128Bytes().Capacity)
            {
                throw new ArgumentException("Invalid or duplicate fluid definition.");
            }
            definitions.Add(new FluidDefinitionElement
            {
                FluidId = row.FluidId,
                MaxStack = row.MaxStack,
                DisplayName = new FixedString128Bytes(row.DisplayName),
                Phase = ParsePhase(row.Phase, row.FluidId.ToString())
            });
        }
        // 기본 행 순서와 망 범위는 유지하고, 검증된 팩 행을 키 순서대로 같은 버퍼에 한 번 게시한다.
        if (fluids != null)
        {
            foreach (var fluid in fluids)
            {
                if (!ids.Add(fluid.Definition.FluidId))
                {
                    throw new ArgumentException($"유체 ID 중복 / {fluid.Definition.FluidId}");
                }
                definitions.Add(fluid.Definition);
            }
        }

        Entity entity = manager.CreateEntity();
        manager.AddComponentData(entity, new FluidConfig { MaximumNetworkSpan = file.MaximumNetworkSpan });
        var buffer = manager.AddBuffer<FluidDefinitionElement>(entity);
        foreach (var definition in definitions)
        {
            buffer.Add(definition);
        }
        return entity;
    }

    internal static bool IsPublishedConfigValid(EntityManager manager, Entity entity)
    {
        if (manager.GetComponentData<FluidConfig>(entity).MaximumNetworkSpan <= 0 ||
            !manager.HasBuffer<FluidDefinitionElement>(entity))
        {
            return false;
        }
        var definitions = manager.GetBuffer<FluidDefinitionElement>(entity, true);
        var ids = new HashSet<int>();
        foreach (var definition in definitions)
        {
            if (!ConfigIdUtility.IsInCategory(definition.FluidId, ConfigIdUtility.FluidCategory) ||
                !ids.Add(definition.FluidId) || string.IsNullOrWhiteSpace(definition.DisplayName.ToString()) ||
                definition.Phase > FluidPhase.Gas || definition.MaxStack <= 0)
            {
                return false;
            }
        }
        return definitions.Length > 0;
    }

    internal static bool TryGetDefinition(EntityManager manager, int fluidId, out FluidDefinitionElement definition)
    {
        using var query = manager.CreateEntityQuery(typeof(FluidConfig), typeof(FluidDefinitionElement));
        if (query.CalculateEntityCount() == 1)
        {
            Entity entity = query.GetSingletonEntity();
            return TryGetDefinition(manager.GetBuffer<FluidDefinitionElement>(entity, true), fluidId, out definition);
        }
        definition = default;
        return false;
    }

    internal static bool TryGetDefinition(in DynamicBuffer<FluidDefinitionElement> definitions, int fluidId,
        out FluidDefinitionElement definition)
    {
        for (int i = 0; i < definitions.Length; i++)
        {
            if (definitions[i].FluidId == fluidId)
            {
                definition = definitions[i];
                return true;
            }
        }
        definition = default;
        return false;
    }

    private sealed class FluidFile
    {
        [JsonProperty(Required = Required.Always)] public int MaximumNetworkSpan { get; set; }
        [JsonProperty(Required = Required.Always)] public List<FluidRow> Fluids { get; set; }
    }

    private sealed class FluidRow
    {
        [JsonProperty(Required = Required.Always)] public int FluidId { get; set; }
        [JsonProperty(Required = Required.Always)] public string DisplayName { get; set; }
        [JsonProperty(Required = Required.Always)] public string Phase { get; set; }
        [JsonProperty(Required = Required.Always)] public int MaxStack { get; set; }
        public string TextureResourcePath { get; set; }
    }
}
