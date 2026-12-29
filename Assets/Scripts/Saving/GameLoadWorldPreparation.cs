using System;
using System.IO;
using Unity.Entities;
using Unity.Scenes;
using UnityEngine.LowLevel;

/// <summary>시작 대기 중인 후보 World를 준비하고 검증 후 공개한다. 공개 전에는 현재 게임 World와 PlayerLoop를 유지한다.</summary>
internal sealed class GameLoadWorldPreparation : IDisposable
{
    private World _world;
    private readonly Entity _startGate;
    private readonly InitializationSystemGroup _initialization;
    private readonly EntityQuery _ready;
    private readonly EntityQuery _fatal;
    private readonly ModLanguageEnum? _selectedLanguage;

    public GameLoadWorldPreparation(Unity.Entities.Hash128 prefabSceneGuid, string modsDirectory = null, ModSelection selection = null)
    {
        if (!prefabSceneGuid.IsValid)
        {
            throw new ArgumentException("복원용 프리팹 SubScene GUID가 필요합니다.", nameof(prefabSceneGuid));
        }

        _selectedLanguage = selection?.Language;
        _world = new World("Planet Miner Load", WorldFlags.Game);
        try
        {
            var manager = _world.EntityManager;
            _startGate = manager.CreateEntity(typeof(GameSessionStartPending));
            // Unity의 TypeManager가 다른 World와 공유하는 시스템 타입 목록이다.
            var systems = DefaultWorldInitialization.GetAllSystemTypeIndices(WorldSystemFilterFlags.Default);
            DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(_world, systems);
            // 적용 초안이 우선이다. 경로만 받으면 저장한 활성 폴더를, 둘 다 없으면 OrderFirst에서 기본 위치를 읽는다.
            if (selection != null || modsDirectory != null)
            {
                _world.GetExistingSystemManaged<ContentCatalogInitializationSystem>()
                    .InitializeSelected(ContentCatalogLoader.ReadResource,
                        () => (selection ?? ModSelection.Discover(modsDirectory)).Enabled);
            }
            _initialization = _world.GetExistingSystemManaged<InitializationSystemGroup>();
            _ready = manager.CreateEntityQuery(ComponentType.ReadOnly<PrefabDatabaseReady>());
            _fatal = manager.CreateEntityQuery(ComponentType.ReadOnly<SimulationFatalError>());
            SceneSystem.LoadSceneAsync(_world.Unmanaged, prefabSceneGuid);
        }
        catch
        {
            _world.Dispose();
            throw;
        }
    }

    internal ContentPackSet Packs => _world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Packs;
    internal string ContentError => _world.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.FailureReason;
    public bool IsReady => !_ready.IsEmptyIgnoreFilter;
    public bool HasFailed => !_fatal.IsEmptyIgnoreFilter;

    public void AdvanceInitialization()
    {
        _initialization.Update();
    }

    internal ModInspectionReport InspectMods(ModSelection selection, uint? seed, ContentPackSet saved, bool slotReadable)
    {
        if (selection == null) throw new ArgumentNullException(nameof(selection));
        if (!IsReady || HasFailed)
        {
            throw new InvalidDataException("미리보기 월드가 준비되지 않았습니다.");
        }
        ValidateSelection(selection);
        return ModInspectionReport.Create(_world.EntityManager, seed, saved, slotReadable);
    }

    public World RestoreAndActivate(GameWorldSnapshot snapshot, World previous)
    {
        EnsureCurrentSession(previous);
        RestoreSnapshot(snapshot);

        // 복원된 원본과 큐가 이 두 일회성 초기화의 결과를 이미 제공한다.
        _world.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
        var initialChunks = _world.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
        _world.Unmanaged.ResolveSystemStateRef(initialChunks).Enabled = false;
        _world.EntityManager.DestroyEntity(_startGate);
        return Activate(previous);
    }

    public World ActivateTitle(World previous, out Entity startGate, ModSelection selection = null)
    {
        EnsureCurrentSession(previous);
        if (!IsReady || HasFailed)
        {
            throw new InvalidOperationException("시작 화면의 월드가 준비되지 않았습니다.");
        }

        ValidateSelection(selection);
        World titleWorld = Activate(previous, selection);
        // 새 World를 공개한 뒤 시작 화면에 게이트 소유권을 넘긴다.
        startGate = _startGate;
        return titleWorld;
    }

    private void ValidateSelection(ModSelection selection)
    {
        // 표시 언어는 저장 지문에 들어가지 않으므로 후보를 만들 때의 초안과 별도로 대조한다.
        if (selection?.Language != _selectedLanguage)
        {
            throw new InvalidDataException("검증 중 모드 표시 언어가 변경되었습니다. 다시 검증하세요.");
        }
        selection?.ValidateCandidate(Packs);
    }

    private void EnsureCurrentSession(World previous)
    {
        if (previous == null || !previous.IsCreated || !ReferenceEquals(previous, World.DefaultGameObjectInjectionWorld))
        {
            throw new InvalidOperationException("현재 세션 또는 후보 월드가 준비되지 않았습니다.");
        }
    }

    private World Activate(World previous, ModSelection selection = null)
    {
        // 플레이어 루프의 필수 단계가 없으면 선택 파일을 건드리기 전에 실패한다.
        var original = selection == null ? default : PlayerLoop.GetCurrentPlayerLoop();
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        ScriptBehaviourUpdateOrder.RemoveWorldFromPlayerLoop(previous, ref loop);
        ScriptBehaviourUpdateOrder.AppendWorldToPlayerLoop(_world, ref loop);
        PlayerLoop.SetPlayerLoop(loop);
        if (selection != null)
        {
            try
            {
                selection.Save();
            }
            catch (Exception error)
            {
                // 메인 스레드의 동기 처리 구간이다. 현재 프레임에 후보 틱을 실행하지 않고 기존 루프를 복구한다.
                PlayerLoop.SetPlayerLoop(original);
                throw new InvalidDataException($"모드 선택 파일을 저장하지 못했습니다. {error.Message}", error);
            }
        }
        World.DefaultGameObjectInjectionWorld = _world;

        World restored = _world;
        _world = null;
        return restored;
    }

    internal void RestoreSnapshot(GameWorldSnapshot snapshot)
    {
        if (!IsReady || HasFailed)
        {
            throw new InvalidOperationException("복원용 World가 준비되지 않았습니다.");
        }
        GameWorldRestore.Apply(_world, snapshot);
        if (HasFailed || _world.GetExistingSystemManaged<WorldInvariantValidationSystem>().TotalViolationCount != 0)
        {
            throw new InvalidDataException("복원한 월드의 정합성 검사에 실패했습니다.");
        }
    }

    public void Dispose()
    {
        _world?.Dispose();
        _world = null;
    }
}
