using System;
using System.IO;
using System.Reflection;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

// 원래의 격리된 메뉴 Play 시험을 그대로 진행하면서 현장의 완공과 일시정지 저장을 같은 틱에 맞춘다.
[InitializeOnLoad]
internal static class SessionARecipePlay
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;
    private const int Recipe = 13000001;
    private static readonly int2 Cell = new int2(50, 50);
    private static readonly string Root;
    private static int _step;
    private static Entity _target;
    private static Entity _paste;
    private static int _started;

    static SessionARecipePlay()
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-sessionAAudit");
        if (index < 0 || !Application.isBatchMode || !args[index + 1].StartsWith("recipeplay", StringComparison.Ordinal)) return;
        Root = Path.GetFullPath(Path.Combine("TestResults", "SessionA", args[index + 1]));
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.EnteredPlayMode) EditorApplication.update += Observe;
            if (state == PlayModeStateChange.ExitingPlayMode) EditorApplication.update -= Observe;
        };
    }

    private static T Read<T>(string field) => (T)typeof(SessionAPlay).GetField(field, Hidden).GetValue(null);

    private static void Mark(string message)
    {
        File.AppendAllText(Path.Combine(Root, "recipe.txt"), $"frame {Time.frameCount} / {message}\n");
        _step++;
    }

    private static void Observe()
    {
        try
        {
            int stage = Read<int>("_stage");
            if (stage < 1) return;
            var view = Read<GameSessionStartView>("_view");
            var slot = (GameSaveSlot)typeof(GameSessionStartView).GetField("_slot",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            if (slot.PersistentDataPath != Root) throw new InvalidOperationException("Unisolated slot");
            var world = World.DefaultGameObjectInjectionWorld;
            var manager = world.EntityManager;
            switch (_step)
            {
                case 0:
                    if (stage != 1 || Read<int>("_ticks") < 8) return;
                    var candidate = new PlacementRequestCandidateElement(TestBuildingIds.Crafter, new int2(2), Cell, DirectionEnum.Up)
                    {
                        Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = Recipe }
                    };
                    BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
                        new[] { candidate });
                    Mark("Placement submitted / recipe 13000001");
                    break;
                case 1:
                    if (stage != 2 || world.GetExistingSystemManaged<GameSimulationGroup>().Enabled) return;
                    var site = At<ConstructionSite>(manager, Cell);
                    var costs = manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
                    if (costs.IsEmpty) throw new InvalidOperationException("No costs");
                    for (int i = 0; i < costs.Length; i++)
                    {
                        var row = costs[i];
                        row.DeliveredQuantity = row.RequiredQuantity;
                        costs[i] = row;
                    }
                    Mark("Injected delivered quantities during pause");
                    break;
                case 2:
                    if (stage < 4) return;
                    var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
                    if (read.Status != GameSaveStatusEnum.Success || read.SchemaVersion != 18 ||
                        read.Snapshot.CompletionRecipes.Count != 1 || read.Snapshot.CompletionRecipes[0].RecipeId != Recipe)
                        throw new InvalidDataException("Expected one pending recipe in schema 18");
                    Mark("Read schema 18 / one pending recipe");
                    break;
                case 3:
                    if (stage != 6 || Read<int>("_ticks") < 5) return;
                    _target = At<CrafterState>(manager, Cell);
                    var crafter = manager.GetComponentData<CrafterState>(_target);
                    if (crafter.SelectedRecipeId != Recipe || manager.HasComponent<CrafterRecipeInputHold>(_target) ||
                        GameWorldCapture.Capture(manager).CompletionRecipes.Count != 0)
                        throw new InvalidOperationException("Unexpected recipe state after resume");
                    Mark("Restored recipe 13000001 / no pending request / input hold cleared");
                    // 전력망 밖 제작기에 진행 중인 선소비 주기를 부여하고 실제 설정 API와 정상 PlayerLoop를 통과시킨다.
                    crafter.IsCraftingActive = true;
                    crafter.Progress = .25;
                    manager.SetComponentData(_target, crafter);
                    if (!BuildingToolWorld.TryCapture(manager, _target, out var copy) || copy.Settings.RecipeId != Recipe)
                        throw new InvalidOperationException("Copy failed");
                    _paste = BuildingSettingsUtility.Submit(manager, _target, copy.Settings);
                    if (_paste == Entity.Null) throw new InvalidOperationException("Paste rejected");
                    _started = Read<int>("_ticks");
                    break;
                case 4:
                    if (Read<int>("_ticks") < _started + 3) return;
                    var result = manager.GetComponentData<CrafterState>(_target);
                    if (manager.HasComponent<ChangeCrafterRecipeRequest>(_paste) ||
                        result.SelectedRecipeId != Recipe || !result.IsCraftingActive || result.Progress != .25 ||
                        manager.HasComponent<CrafterRecipeInputHold>(_target))
                        throw new InvalidOperationException($"Same settings reset active cycle / progress {result.Progress}");
                    Mark("Injected paid progress 0.25 survived same-settings paste / PASS");
                    EditorApplication.update -= Observe;
                    break;
            }
        }
        catch (Exception error)
        {
            EditorApplication.update -= Observe;
            File.AppendAllText(Path.Combine(Root, "recipe.txt"), error + "\n");
            Debug.LogException(error);
        }
    }
}
