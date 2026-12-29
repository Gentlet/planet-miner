#if UNITY_EDITOR || MOD_SYSTEM_PROBE
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

/// <summary>격리된 실행에서만 UI 요청을 보내고, 실제 플레이어 루프가 게시한 결과를 다음 프레임에 읽는다.</summary>
public sealed class SessionBSceneProbe : MonoBehaviour
{
    private const string Workspace = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";
    private const string ScenePath = "Assets/Scenes/V2 Test Scene.unity";
    private const string Marker = "PlanetMiner.SessionB.24681357";
    private const string Version = "1.1.0";
    private const uint Seed = 24681357;
    private const string Sift = "sounding:recipe/sift_quartz";
    private const string Survey = "sounding:research/survey";
    private const int Lab = 11000010;
    private const int Crafter = 11000003;
    private const int Pole = 11000005;

    private readonly Stack<IEnumerator> _steps = new();
    private readonly JArray _events = new();
    private readonly JArray _warnings = new();
    private readonly JArray _errors = new();
    private readonly JObject _record = new();
    private string _profile;
    private FileStream _output;
    private string _step;
    private string _digest;
    private int2 _labCell;
    private int2 _crafterCell;
    private int2 _poleCell;
    private double _started;
    private bool _running;

    private static World Active => World.DefaultGameObjectInjectionWorld;
    private static EntityManager Manager => Active.EntityManager;
    private static ContentCatalogInitializationSystem Content =>
        Active.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
    private static double Now => Time.realtimeSinceStartupAsDouble;
    private string SelectionPath => Path.Combine(_profile, "disabled-mods.json");
    private string SavePath => Path.Combine(_profile, "Saves", "slot-01.sav");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void StartIfRequested()
    {
#if !UNITY_EDITOR && MOD_SYSTEM_PROBE
        if (!Application.isBatchMode || Application.companyName != "SessionB26b713c4" ||
            Application.productName != "ModProbe18e6af97")
        {
            Application.Quit(85);
            return;
        }
#endif
        string path = Environment.GetEnvironmentVariable("PLANETMINER_PROFILE_ROOT");
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return;
        try
        {
            string profile = new DirectoryInfo(path).FullName.TrimEnd('\\', '/');
            string boundary = Path.Combine(Workspace, "Library", "ModSystemValidation") + Path.DirectorySeparatorChar;
            if (!profile.StartsWith(boundary, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFullPath(Application.dataPath).StartsWith(Workspace + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            for (var parent = new DirectoryInfo(profile); parent != null; parent = parent.Parent)
            {
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) return;
            }
            string marker = Path.Combine(profile, "scene-probe.run");
            if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(marker).Length > 128 || File.ReadAllText(marker).Trim() != Marker)
            {
                return;
            }
            string resultPath = Path.Combine(profile, "scene-probe.json");
            if (File.Exists(resultPath)) return;
            var probe = new GameObject(nameof(SessionBSceneProbe)).AddComponent<SessionBSceneProbe>();
            probe.Begin(profile, resultPath);
        }
        catch (Exception error)
        {
            Debug.LogError($"격리 검증을 시작할 수 없습니다. {error}");
#if !UNITY_EDITOR && MOD_SYSTEM_PROBE
            Application.Quit(86);
#endif
        }
    }

    private void Begin(string profile, string path)
    {
        _profile = profile;
        _output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _started = Now;
        _record["status"] = "running";
        _record["startedUtc"] = DateTime.UtcNow.ToString("O");
        _record["profile"] = profile;
        _record["scene"] = SceneManager.GetActiveScene().path;
        _record["editor"] = Application.isEditor;
        _record["batch"] = Application.isBatchMode;
        _record["unity"] = Application.unityVersion;
        _record["graphics"] = SystemInfo.graphicsDeviceType.ToString();
        _record["company"] = Application.companyName;
        _record["product"] = Application.productName;
        _record["seed"] = Seed;
        _record["input"] = "UI Toolkit NavigationSubmitEvent / field value changes / gameplay requests";
        _record["events"] = _events;
        _record["warnings"] = _warnings;
        _record["errors"] = _errors;
        _running = true;
        Application.logMessageReceived += CaptureMessage;
        _steps.Push(Run());
        Note("begin", Application.dataPath);
    }

    private void CaptureMessage(string message, string stack, LogType kind)
    {
        if (kind == LogType.Warning && _warnings.Count < 32) _warnings.Add(message);
        if (kind is LogType.Error or LogType.Assert or LogType.Exception && _errors.Count < 16)
        {
            _errors.Add(new JObject { ["message"] = message, ["stack"] = stack, ["step"] = _step });
        }
    }

    // 중첩된 단계의 예외도 한 결과 파일에 남긴다. 각 null 반환은 반드시 실제 프레임을 한 번 넘긴다.
    private void Update()
    {
        if (!_running) return;
        try
        {
            Check(_errors.Count == 0, "Unity 오류가 기록되었습니다.");
            while (_steps.Count > 0)
            {
                IEnumerator step = _steps.Peek();
                if (!step.MoveNext())
                {
                    _steps.Pop();
                    continue;
                }
                if (step.Current is not IEnumerator nested) return;
                _steps.Push(nested);
            }
            Finish(null);
        }
        catch (Exception error)
        {
            Finish(error);
        }
    }

    private void OnDisable()
    {
        if (_running) Finish(new InvalidOperationException("실행 도중 검증 오브젝트가 중단되었습니다."));
    }

    private void Finish(Exception error)
    {
        _running = false;
        Application.logMessageReceived -= CaptureMessage;
        _record["status"] = error == null && _errors.Count == 0 ? "passed" : "failed";
        _record["finishedUtc"] = DateTime.UtcNow.ToString("O");
        if (error != null)
        {
            _record["exception"] = error.ToString();
            try
            {
                _record["visibleButtons"] = new JArray(Documents().SelectMany(root => root.Query<Button>().ToList())
                    .Where(Shown).Select(b => $"{b.name} / {b.text} / {b.enabledInHierarchy}").Take(60));
                _record["visibleLabels"] = new JArray(Documents().SelectMany(root => root.Query<Label>().ToList())
                    .Where(label => Shown(label) && !string.IsNullOrEmpty(label.name))
                    .Select(label => $"{label.name} / {label.text}").Take(60));
            }
            catch (Exception detail)
            {
                _record["diagnosticError"] = detail.Message;
            }
        }
        try
        {
            Publish();
        }
        finally
        {
            _output.Dispose();
            _steps.Clear();
            enabled = false;
#if !UNITY_EDITOR && MOD_SYSTEM_PROBE
            Application.Quit(error == null && _errors.Count == 0 ? 0 : 87);
#endif
        }
    }

    private void Publish()
    {
        _record["step"] = _step;
        _record["seconds"] = Math.Round(Now - _started, 3);
        byte[] bytes = Encoding.UTF8.GetBytes(_record.ToString(Formatting.Indented));
        _output.Position = 0;
        _output.Write(bytes, 0, bytes.Length);
        _output.SetLength(bytes.Length);
        _output.Flush();
    }

    private void Note(string step, string detail = "")
    {
        _step = step;
        _events.Add(new JObject
        {
            ["step"] = step, ["detail"] = detail, ["frame"] = Time.frameCount,
            ["seconds"] = Math.Round(Now - _started, 3)
        });
        Publish();
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private IEnumerator Wait(string name, Func<bool> ready, int timeout = 30)
    {
        _step = name;
        Publish();
        double deadline = Now + timeout;
        while (!ready())
        {
            if (Now >= deadline) throw new TimeoutException($"{name} ({timeout}s)");
            yield return null;
        }
    }

    private static IEnumerable<VisualElement> Documents()
    {
        // 런타임 HUD는 DontSave다. 로드된 문서 중 활성 장면의 실제 패널만 고른다.
        foreach (var document in Resources.FindObjectsOfTypeAll<UIDocument>())
        {
            if (document != null && document.gameObject.scene.IsValid() && document.isActiveAndEnabled &&
                document.rootVisualElement?.panel != null)
            {
                yield return document.rootVisualElement;
            }
        }
    }

    private static T Find<T>(string name) where T : VisualElement
    {
        foreach (var root in Documents())
        {
            T item = root.Q<T>(name);
            if (item != null) return item;
        }
        return null;
    }

    private static bool Shown(VisualElement item)
    {
        if (item?.panel == null) return false;
        for (var node = item; node != null; node = node.parent)
        {
            if (node.resolvedStyle.display == DisplayStyle.None || node.resolvedStyle.visibility == Visibility.Hidden)
            {
                return false;
            }
        }
        return true;
    }

    private static bool Ready(string name)
    {
        var button = Find<Button>(name);
        return Shown(button) && button.enabledInHierarchy;
    }

    private static string Text(string name) => Find<Label>(name)?.text ?? "";

    private IEnumerator Press(string name)
    {
        yield return Wait("button " + name, () => Ready(name), 75);
        var button = Find<Button>(name);
        Note("submit " + name, button.text);
        button.Focus();
        using (var submit = NavigationSubmitEvent.GetPooled())
        {
            submit.target = button;
            button.SendEvent(submit);
        }
        yield return null;
        yield return null;
    }

    private IEnumerator Screenshot(string name)
    {
        if (Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
        {
            Note("screenshot skipped " + name, "batch or null graphics");
            yield break;
        }
        string file = Path.Combine(_profile, $"scene-probe-{name}.png");
        Check(!File.Exists(file) && !Directory.Exists(file), "기존 화면 파일 보호 / " + file);
        yield return null;
        ScreenCapture.CaptureScreenshot(file);
        double deadline = Now + 5;
        while (Now < deadline)
        {
            yield return null;
            if (File.Exists(file) && new FileInfo(file).Length > 32)
            {
                Note("screenshot " + name, $"{Path.GetFileName(file)} / {Screen.width} x {Screen.height}");
                yield break;
            }
        }
        Note("screenshot unavailable " + name, "5s");
    }

    private static void CheckFolder(DirectoryInfo folder)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            Check((entry.Attributes & FileAttributes.ReparsePoint) == 0, "링크 발견 / " + entry.FullName);
            if (entry is DirectoryInfo child) CheckFolder(child);
        }
    }

    private void RequireFreshSlots()
    {
        string folder = Path.Combine(_profile, "Saves");
        Check(!File.Exists(folder) && (!Directory.Exists(folder) ||
            !Directory.EnumerateFileSystemEntries(folder).Any()), "기존 세이브가 있는 경로에서는 실행할 수 없습니다.");
    }

    private IEnumerator Run()
    {
        Check(SceneManager.GetActiveScene().path == ScenePath, "지정된 저장 장면만 실행할 수 있습니다.");
        Check(GameDataPath.IsIsolated && string.Equals(GameDataPath.Root.TrimEnd('\\', '/'), _profile,
            StringComparison.OrdinalIgnoreCase), "게임 프로필이 일치하지 않습니다.");
        CheckFolder(new DirectoryInfo(_profile));
        RequireFreshSlots();
        Check(!File.Exists(SelectionPath), "이미 모드 선택이 있는 프로필을 보호합니다.");
        yield return Wait("title ready", () => Ready("new-game") && Ready("title-mods"), 120);
        if (new DirectoryInfo(_profile).Name == "ControlProfile")
        {
            _record["seed"] = BaseSeed;
            yield return SaveBaseGame();
            yield return RestoreBaseGame();
            Check(!File.Exists(SavePath) && !File.Exists(SelectionPath), "기본 프로필에 모드 설정 또는 슬롯 01이 생겼습니다.");
            Note("completed", "no installed mods / created and restored base slot 02");
            yield break;
        }
        CheckPack();
        yield return ChooseSlot(2);
        yield return ChooseSlot(1);
        yield return PreviewAndApply();
        yield return Press("new-game");
        yield return Wait("bootstrap", () => Has<GameBootstrapState>() && !Has<GameSessionStartPending>() &&
            Ready("pause-game") && Ready("open-recipes"), 90);
        CheckPack();
        Check(Single<ResourceGenerationSettings>().WorldSeed == Seed, "새 게임 시드가 일치하지 않습니다.");
        Note("new game", $"seed {Seed} / main facility {Single<GameBootstrapState>().MainFacility}");
        yield return Screenshot("world");
        yield return BuildFacilities();
        yield return ResearchSurvey();
        yield return Produce();
        yield return Goals();
        yield return CompleteSectionMilestone();
        yield return SaveAndRestore();
        VerifySectionRestored();
        yield return CompleteSurveyFromCheckpoint();
        Check(_baseBytes.SequenceEqual(File.ReadAllBytes(BaseSlot)), "마지막 납품 도중 기본 슬롯이 바뀌었습니다.");
        Note("completed", "UI, research, production, goals, save, mismatch, restore");
    }

    private void CheckPack()
    {
        var packs = Content.Packs?.Packs;
        Check(packs != null && packs.Count == 1 && packs[0].Id == "sounding" && packs[0].Version == Version,
            "sounding " + Version + " 단독 활성화가 필요합니다.");
        _digest ??= packs[0].Digest;
        Check(_digest == packs[0].Digest, "검증 중 팩 파일이 바뀌었습니다.");
        Check(Content.Goals != null && Content.Goals.Definitions.Count > 0, "목표 누락");
        Note("active pack", $"sounding {Version} / {_digest} / goals {Content.Goals.Definitions.Count}");
    }

    private IEnumerator ChooseSlot(int number)
    {
        yield return Press("slot-list");
        yield return Press($"select-slot-{number:00}");
        yield return Wait("empty slot", () => Ready("new-game") && Text("slot-heading").Contains($"{number:00}"));
        Check(!Ready("continue-game"), "빈 슬롯에서 이어하기가 활성화되었습니다.");
        Note("empty slot", Text("slot-heading"));
    }

    private IEnumerator PreviewAndApply()
    {
        var title = Active;
        yield return Press("title-mods");
        var list = Find<ScrollView>("mod-list");
        var language = Find<DropdownField>("mod-language");
        Check(list.Query<Toggle>("mod-enabled").ToList().Count == 1 && Find<Toggle>("mod-enabled").value,
            "단일 활성 모드 선택이 필요합니다.");
        int original = language.index;
        Find<Toggle>("mod-enabled").value = false;
        language.index = (int)ModLanguageEnum.English;
        yield return null;
        Check(language.value == "English" && !Find<Toggle>("mod-enabled").value, "영어 전환에서 끈 선택이 유실되었습니다.");
        Find<Toggle>("mod-enabled").value = true;
        language.index = original;
        yield return null;
        Check(language.index == original && Find<Toggle>("mod-enabled").value, "원문 복귀에서 켠 선택이 유실되었습니다.");
        Note("language and choices", $"English disabled / restored {language.value} enabled");
        Find<TextField>("mod-seed").value = Seed.ToString();
        yield return Press("mod-inspect");
        yield return Wait("preview", () => Ready("inspection-terrain"), 120);
        Check(Text("inspection-summary").Contains(Seed.ToString()), "미리보기 시드가 일치하지 않습니다.");
        Note("preview", Text("inspection-summary"));
        foreach (string tab in new[] { "terrain", "route", "packs" })
        {
            yield return Press("inspection-" + tab);
            var rows = Find<ScrollView>("inspection-rows").Query<Label>().ToList().Select(label => label.text).ToList();
            Check(rows.Count != 0, "빈 미리보기 / " + tab);
            if (tab == "terrain") Check(rows.Any(row => row.Contains("sounding:")), "모드 자원 분포가 없습니다.");
            if (tab == "packs") Check(rows.Any(row => row.Contains("sounding " + Version)), "팩 비교가 일치하지 않습니다.");
            Note("preview " + tab, $"{rows.Count} rows / " + string.Join(" / ", rows.Take(5)));
            if (tab == "terrain") yield return Screenshot("preview");
        }
        yield return Press("inspection-select-seed");
        yield return Press("inspection-back");
        Check(ReferenceEquals(title, Active) && !File.Exists(SelectionPath), "미리보기에서 월드 또는 설정이 변경되었습니다.");
        Check(Find<Toggle>("mod-enabled").value, "미리보기 후 모드 선택 유실");
        yield return Press("mod-apply");
        yield return Wait("activate", () => !ReferenceEquals(title, Active) && Ready("new-game"), 120);
        Check(File.Exists(SelectionPath) && Find<TextField>("new-game-seed").value == Seed.ToString(),
            "적용 후 선택 파일 또는 새 게임 시드를 확인하지 못했습니다.");
        CheckPack();
    }

    private static bool Has<T>() where T : unmanaged, IComponentData
    {
        using var query = Manager.CreateEntityQuery(typeof(T));
        return !query.IsEmptyIgnoreFilter;
    }

    private static T Single<T>() where T : unmanaged, IComponentData
    {
        using var query = Manager.CreateEntityQuery(typeof(T));
        return query.GetSingleton<T>();
    }

    private static Entity BuildingAt(int id, int2 cell)
    {
        var manager = Manager;
        using var query = manager.CreateEntityQuery(typeof(BuildingIdentity), typeof(GridPosition));
        using var entities = query.ToEntityArray(Allocator.Temp);
        foreach (var entity in entities)
        {
            if (manager.GetComponentData<BuildingIdentity>(entity).BuildingId == id &&
                manager.GetComponentData<GridPosition>(entity).Value.Equals(cell)) return entity;
        }
        return Entity.Null;
    }

    private bool Plan(out PlacementRequestCandidateElement[] candidates)
    {
        var preview = new List<BuildingToolPreviewItem>();
        for (int y = -3; y <= 3; y++)
        {
            for (int x = 3; x <= 5; x++)
            {
                _labCell = new int2(-x - 1, y);
                _crafterCell = new int2(x, y);
                _poleCell = new int2(0, y < 0 ? -3 : 3);
                candidates = new[]
                {
                    new PlacementRequestCandidateElement(Pole, new int2(1), _poleCell, DirectionEnum.Up),
                    new PlacementRequestCandidateElement(Lab, new int2(3), _labCell, DirectionEnum.Up),
                    new PlacementRequestCandidateElement(Crafter, new int2(2), _crafterCell, DirectionEnum.Up)
                };
                if (BuildingToolWorld.Preview(Manager, candidates, preview)) return true;
            }
        }
        candidates = null;
        return false;
    }

    private IEnumerator BuildFacilities()
    {
        PlacementRequestCandidateElement[] candidates = null;
        yield return Wait("placement preview", () => Plan(out candidates));
        Note("placement request", $"pole {_poleCell} / lab {_labCell} / crafter {_crafterCell} / game construction");
        BuildingPlacementRequestUtility.Submit(Manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            candidates);
        yield return Wait("construction", () => BuildingAt(Pole, _poleCell) != Entity.Null &&
            BuildingAt(Lab, _labCell) != Entity.Null && BuildingAt(Crafter, _crafterCell) != Entity.Null, 150);
        yield return Wait("power", () =>
        {
            var grid = Manager.GetComponentData<PowerGridConnection>(Single<GameBootstrapState>().MainFacility).Grid;
            return grid != Entity.Null && Manager.GetComponentData<PowerGridConnection>(BuildingAt(Lab, _labCell)).Grid == grid &&
                Manager.GetComponentData<PowerGridConnection>(BuildingAt(Crafter, _crafterCell)).Grid == grid;
        });
        Note("powered", "3 completed buildings / same grid as main facility");
        yield return Screenshot("construction");
    }

    private static int RecipeId => Content.Packs.Resolve(Sift, ContentKindEnum.Recipe);
    private static int SurveyId => Content.Packs.Resolve(Survey, ContentKindEnum.Research);
    private static ItemIndex Quartz => Content.Packs.ResolveItem(Content.Packs.Resolve("sounding:item/quartz", ContentKindEnum.Item));

    private static bool Unlocked()
    {
        using var query = Manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement));
        return RecipeConfigLookupUtility.TryGetRecipe(query.GetSingletonBuffer<RecipeConfigElement>(true), RecipeId,
            out var recipe) && recipe.IsUnlocked;
    }

    private static ResearchProgressElement Progress()
    {
        using var query = Manager.CreateEntityQuery(typeof(ResearchRegistry), typeof(ResearchProgressElement));
        foreach (var row in query.GetSingletonBuffer<ResearchProgressElement>(true))
        {
            if (row.ResearchId == SurveyId) return row;
        }
        throw new InvalidDataException(Survey);
    }

    private IEnumerator Guide(bool unlocked)
    {
        Check(Unlocked() == unlocked && Progress().IsCompleted == unlocked, "ECS 연구 해금 상태가 다릅니다.");
        yield return Press("open-recipes");
        Find<TextField>("guide-search").value = Sift;
        yield return null;
        string card = "guide-recipe-" + RecipeId;
        var item = Find<VisualElement>(card);
        Check(Shown(item) && item.Query<Label>().ToList().Any(label => label.text.Contains(unlocked ? "해금" : "잠김")),
            "공정 검색의 잠금 상태가 다릅니다.");
        var filter = Find<Toggle>("guide-unlocked");
        filter.value = true;
        yield return null;
        Check((Find<VisualElement>(card) != null) == unlocked, "해금 필터 결과가 다릅니다.");
        Note(unlocked ? "guide unlocked" : "guide locked", Sift + " / " + Text("guide-summary"));
        filter.value = false;
        yield return Screenshot(unlocked ? "unlocked" : "locked");
        if (unlocked)
        {
            yield return Press("close-overview");
            yield break;
        }
        Find<VisualElement>(card).Q<Foldout>().value = true;
        yield return Press("guide-research-" + RecipeId);
        yield return Press("start-research");
        yield return Wait("selected survey", () => Single<ResearchState>().ActiveResearchId == SurveyId);
        yield return Press("close-overview");
    }

    // 연구/제작 시스템의 선소비, 전력과 진행 처리는 그대로 둔다. 유일한 지급은 빈 입력 슬롯의 한 주기분이다.
    private void Supply(Entity machine, ItemIndex item, int amount)
    {
        var manager = Manager;
        var inputs = manager.GetBuffer<BuildingInputSlotElement>(machine, true);
        var slots = manager.GetBuffer<StorageSlotElement>(machine);
        for (int at = 0; at < inputs.Length; at++)
        {
            if (inputs[at].ItemType != item) continue;
            Check(slots[at].Quantity == 0, "입력 슬롯에 기존 재료가 있습니다.");
            slots[at] = new StorageSlotElement(item, amount);
            Note("fixture input", $"{machine} / {item} x {amount} / slot {at}");
            return;
        }
        throw new InvalidDataException("입력 슬롯 없음 / " + item);
    }

    private IEnumerator ResearchSurvey()
    {
        yield return Guide(false);
        var lab = BuildingAt(Lab, _labCell);
        for (int cycle = 1; cycle <= 3; cycle++)
        {
            Supply(lab, ItemIndex.Iron, 1);
            Supply(lab, ItemIndex.Copper, 1);
            yield return Wait($"survey cycle {cycle}", () => Progress().Progress >= cycle || Progress().IsCompleted, 45);
            Note("survey progress", $"cycle {cycle} / {Progress().Progress} / complete {Progress().IsCompleted}");
        }
        yield return Wait("research unlock", () => Progress().IsCompleted && Unlocked());
        yield return Guide(true);
    }

    private static int ProductCount(Entity crafter)
    {
        var quartz = Quartz;
        int count = 0;
        foreach (var slot in Manager.GetBuffer<ProductSlotElement>(crafter, true))
        {
            if (slot.ItemType == quartz) count += slot.Quantity;
        }
        return count;
    }

    private IEnumerator Produce()
    {
        var machine = BuildingAt(Crafter, _crafterCell);
        int recipeId = RecipeId;
        var manager = Manager;
        var request = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        manager.SetComponentData(request, new ChangeCrafterRecipeRequest(machine, recipeId));
        yield return Wait("crafter recipe", () => Manager.GetComponentData<CrafterState>(machine).SelectedRecipeId == recipeId);
        Check(ProductCount(machine) == 0, "제작 전 산출물 발견");
        Supply(machine, ItemIndex.Stone, 6);
        yield return Wait("crafting", () =>
        {
            var state = Manager.GetComponentData<CrafterState>(machine);
            return state.IsCraftingActive && state.Progress > 0;
        });
        Note("crafting progress", Manager.GetComponentData<CrafterState>(machine).Progress.ToString("0.0000"));
        yield return Wait("quartz", () => ProductCount(machine) == 1, 60);
        Note("product", "6 stone / 1 sounding:item/quartz");
        yield return Screenshot("production");
    }

    private IEnumerator Goals()
    {
        yield return Press("open-mod-goals");
        var rows = Find<ScrollView>("mod-goal-list").Query<Button>().ToList();
        var goals = Content.Goals.Definitions;
        Check(rows.Count == goals.Count && goals.All(g => rows.Any(row => row.name == "mod-goal-" + g.Id)),
            "목표 정의와 목록이 일치하지 않습니다.");
        Note("goals", Text("mod-goals-summary") + " / " + string.Join(" / ", rows.Select(row => row.text)));
        var first = goals.First(g => g.Prerequisites.Count == 0);
        yield return Press("mod-goal-" + first.Id);
        Check(Text("mod-goal-heading") == first.DisplayName, "목표 상세 제목이 다릅니다.");
        Note("goal conditions", first.Key + " / " + Text("mod-goal-requirements"));
        yield return Screenshot("goals");
        yield return Press("mod-goal-submit");
        yield return Wait("goal response", () => Single<ModGoalBoard>().GoalId == first.Id &&
            Single<ModGoalBoard>().Status != ModGoalStatusEnum.None);
        var board = Single<ModGoalBoard>();
        Note("goal response", $"{first.Key} / {board.Status} / {board.Accepted} / {Text("mod-goal-feedback")}");
        yield return Press("close-overview");
    }

    private IEnumerator CompleteSectionMilestone()
    {
        var catalog = Content.Goals;
        var first = catalog.Definitions.Single(goal => goal.Key == "sounding:goal/section");
        var next = catalog.Definitions.Single(goal => goal.Key == "sounding:goal/echo");
        var waiting = Single<ModGoalBoard>();
        Check(waiting.GoalId == first.Id && waiting.Status == ModGoalStatusEnum.Waiting && waiting.Accepted == 0,
            "자재와 건물이 없을 때의 첫 목표 대기 판정을 확인할 수 없습니다.");
        CheckSectionProgress(first, next, 0, 0, false);
        var packs = Content.Packs;
        int millId = packs.Resolve("sounding:building/mill", ContentKindEnum.Building);
        int shaleRecipe = packs.Resolve("sounding:recipe/sift_shale", ContentKindEnum.Recipe);
        int gritRecipe = packs.Resolve("sounding:recipe/grit", ContentKindEnum.Recipe);
        int slateRecipe = packs.Resolve("sounding:recipe/slate", ContentKindEnum.Recipe);
        ItemIndex shale = packs.ResolveItem(packs.Resolve("sounding:item/shale", ContentKindEnum.Item));
        ItemIndex grit = packs.ResolveItem(packs.Resolve("sounding:item/grit", ContentKindEnum.Item));
        ItemIndex slate = packs.ResolveItem(packs.Resolve("sounding:item/slate", ContentKindEnum.Item));
        var coalKey = Content.Catalog.Resolve(ContentKindEnum.Item, "base:item/coal", "sounding");
        var coal = (ItemIndex)ConfigIdUtility.GetSequence(Content.Catalog[coalKey].LegacyId);

        Entity mill = Entity.Null;
        Entity auxiliary = Entity.Null;
        yield return BuildMilestoneMachine(millId, result => mill = result);
        yield return BuildMilestoneMachine(Crafter, result => auxiliary = result);
        var original = BuildingAt(Crafter, _crafterCell);
        Check(original != auxiliary && ProductCount(original) == 1, "기존 제작기 산출 수량이 다릅니다.");
        yield return SetMilestoneRecipe(auxiliary, shaleRecipe);
        yield return SetMilestoneRecipe(mill, gritRecipe);
        yield return Screenshot("mill-built");

        // 기존 제작기의 한 개는 저장 왕복 검사용으로 남기고, 두 주기분만 더 만든다.
        Supply(original, ItemIndex.Stone, 12);
        Supply(auxiliary, ItemIndex.Stone, 5);
        Supply(auxiliary, coal, 1);
        yield return Wait("sift two more quartz and two shale", () =>
            ProductCount(original) == 3 && MilestoneProducts(auxiliary, shale) == 2, 120);
        Note("sifted inputs", "fixture stone 17 + coal 1 / quartz 1 -> 3 / shale 0 -> 2");
        MoveMilestoneOutput(original, mill, Quartz, 2, 1);
        yield return WaitForMill(mill, grit, "grit");
        var main = Single<GameBootstrapState>().MainFacility;
        MoveMilestoneOutput(mill, main, grit, 4, 0);
        yield return SubmitSection(first, next, grit, false);

        yield return SetMilestoneRecipe(mill, slateRecipe);
        MoveMilestoneOutput(auxiliary, mill, shale, 2, 0);
        yield return WaitForMill(mill, slate, "slate");
        MoveMilestoneOutput(mill, main, slate, 4, 0);
        yield return SubmitSection(first, next, slate, true);
        Check(ProductCount(original) == 1 && MilestoneProducts(auxiliary, shale) == 0 &&
            MilestoneProducts(mill, grit) == 0 && MilestoneProducts(mill, slate) == 0,
            "최종 장치별 잔량이 일치하지 않습니다.");
        Note("section completed", "grit 4 + slate 4 / echo unlocked / 1 original quartz preserved");
    }

    private IEnumerator BuildMilestoneMachine(int id, Action<Entity> completed)
    {
        BuildingConfigElement config;
        using (var query = Manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement)))
        {
            Check(BuildingConfigLookupUtility.TryGetConfig(query.GetSingletonBuffer<BuildingConfigElement>(true),
                id, out config) && config.IsUnlocked, "잠긴 건물 / " + id);
        }
        var preview = new List<BuildingToolPreviewItem>();
        var candidate = new PlacementRequestCandidateElement[1];
        bool found = false;
        for (int radius = 1; radius <= 4 && !found; radius++)
        {
            for (int y = -radius; y <= radius && !found; y++)
            {
                for (int x = -radius; x <= radius; x++)
                {
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) != radius) continue;
                    int2 position = _poleCell + new int2(x, y);
                    candidate[0] = new PlacementRequestCandidateElement(id, config.Footprint, position, DirectionEnum.Up);
                    if (!BuildingToolWorld.Preview(Manager, candidate, preview)) continue;
                    found = true;
                    break;
                }
            }
        }
        Check(found, "기존 전신주 공급 범위 안에 배치 가능한 셀이 없습니다.");
        int2 cell = candidate[0].OriginPosition;
        var main = Single<GameBootstrapState>().MainFacility;
        int iron = MilestoneStock(main, ItemIndex.Iron);
        int copper = MilestoneStock(main, ItemIndex.Copper);
        Note("milestone placement", $"{config.DisplayName} / {id} at {cell} / iron {iron} / copper {copper}");
        BuildingPlacementRequestUtility.Submit(Manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            candidate);
        yield return Wait("milestone construction " + id, () => BuildingAt(id, cell) != Entity.Null, 150);
        var building = BuildingAt(id, cell);
        yield return Wait("milestone power " + id, () =>
        {
            var grid = Manager.GetComponentData<PowerGridConnection>(main).Grid;
            return grid != Entity.Null && Manager.GetComponentData<PowerGridConnection>(building).Grid == grid;
        });
        int usedIron = iron - MilestoneStock(main, ItemIndex.Iron);
        int usedCopper = copper - MilestoneStock(main, ItemIndex.Copper);
        Note("milestone construction powered", $"{id} at {cell} / main storage -{usedIron} iron, -{usedCopper} copper");
        Check(usedIron == 3 && usedCopper == (id == Crafter ? 0 : 1), "건설 전후 주 시설 자재량이 다릅니다.");
        completed(building);
    }

    private static int MilestoneStock(Entity owner, ItemIndex item)
    {
        int total = 0;
        foreach (var slot in Manager.GetBuffer<StorageSlotElement>(owner, true))
        {
            if (slot.ItemType == item) total += slot.Quantity;
        }
        return total;
    }

    private static int MilestoneProducts(Entity machine, ItemIndex item)
    {
        int total = 0;
        foreach (var slot in Manager.GetBuffer<ProductSlotElement>(machine, true))
        {
            if (slot.ItemType == item) total += slot.Quantity;
        }
        return total;
    }

    private IEnumerator SetMilestoneRecipe(Entity machine, int recipe)
    {
        var manager = Manager;
        var request = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        manager.SetComponentData(request, new ChangeCrafterRecipeRequest(machine, recipe));
        yield return Wait("milestone recipe " + recipe, () =>
            Manager.GetComponentData<CrafterState>(machine).SelectedRecipeId == recipe);
        Note("milestone recipe selected", $"{machine} / {recipe}");
    }

    private IEnumerator WaitForMill(Entity mill, ItemIndex output, string name)
    {
        yield return Wait("mill working " + name, () =>
        {
            var state = Manager.GetComponentData<CrafterState>(mill);
            return state.IsCraftingActive && state.Progress > 0;
        });
        Note("mill working " + name, Manager.GetComponentData<CrafterState>(mill).Progress.ToString("0.0000"));
        yield return Wait("mill output " + name, () => MilestoneProducts(mill, output) == 4, 90);
        Check(!Manager.GetComponentData<CrafterState>(mill).IsCraftingActive,
            "목표 수량 도달 뒤 추가 제작이 시작되었습니다.");
        Note("mill output", $"2 inputs / 4 {name} / actual product buffer");
        yield return Screenshot("mill-" + name);
    }

    // 수송 수단만 대체한다. 빈 목적지와 미예약 일반 슬롯을 먼저 검사하고 한 프레임 안에서 같은 실물을 옮긴다.
    private void MoveMilestoneOutput(Entity from, Entity to, ItemIndex item, int amount, int keep)
    {
        var manager = Manager;
        Check(ModGoalConditions.TryGetMainStorage(manager, out var main, out int general),
            "주 시설 일반 슬롯을 읽을 수 없습니다.");
        Check(from != to && amount > 0 && keep >= 0 && MilestoneProducts(from, item) == amount + keep &&
            MilestoneStock(to, item) == 0, "시험 운반 전 수량이 일치하지 않습니다.");
        int destination = -1;
        if (to == main)
        {
            var reserved = ModGoalConditions.ReservedSlots(manager, main, general);
            var storage = manager.GetBuffer<StorageSlotElement>(main, true);
            for (int i = 0; i < general; i++)
            {
                if (reserved[i] || storage[i].Quantity != 0) continue;
                destination = i;
                break;
            }
        }
        else
        {
            var inputs = manager.GetBuffer<BuildingInputSlotElement>(to, true);
            for (int i = 0; i < inputs.Length; i++)
            {
                if (inputs[i].ItemType == item) destination = i;
            }
        }
        var slots = manager.GetBuffer<StorageSlotElement>(to);
        Check(destination >= 0 && destination < slots.Length && slots[destination].Quantity == 0,
            "시험 운반을 받을 빈 슬롯이 없습니다.");
        var products = manager.GetBuffer<ProductSlotElement>(from);
        int index = -1;
        for (int i = 0; i < products.Length; i++)
        {
            if (products[i].ItemType == item && products[i].Quantity == amount + keep) index = i;
        }
        Check(index >= 0, "산출물의 품목 또는 수량이 예상과 다릅니다.");
        var before = products[index];
        var remainder = before;
        remainder.Quantity = keep;
        if (keep == 0) products.RemoveAt(index);
        else products[index] = remainder;
        try
        {
            slots[destination] = new StorageSlotElement(item, amount);
        }
        catch
        {
            if (keep == 0) products.Insert(index, before);
            else products[index] = before;
            throw;
        }
        Check(MilestoneProducts(from, item) == keep && MilestoneStock(to, item) == amount,
            "시험 운반 전후 수량이 보존되지 않았습니다.");
        Note("fixture transport", $"{item} / {from} product {before.Quantity} -> {keep} / {to} slot {destination} 0 -> {amount}");
    }

    private static void CheckSectionProgress(PackGoals.Goal first, PackGoals.Goal next, int grit, int slate, bool complete)
    {
        var manager = Manager;
        Check(ModGoalBoard.TryGet(manager, out var owner), "목표 진행 데이터가 없습니다.");
        var progress = manager.GetBuffer<ModGoalProgressElement>(owner, true);
        var paid = manager.GetBuffer<ModGoalDeliveryElement>(owner, true);
        Check(progress[first.Index].Completed == complete && !progress[next.Index].Completed &&
            ModGoalBoard.Unlocked(Content.Goals, next, progress) == complete, "첫 목표 완료 또는 두 번째 목표 해금 오류");
        Check(first.Deliveries.Count == 2 &&
            paid[first.Deliveries.Single(row => row.ItemKey == "sounding:item/grit").Index].Quantity == grit &&
            paid[first.Deliveries.Single(row => row.ItemKey == "sounding:item/slate").Index].Quantity == slate,
            "첫 목표의 품목별 납품 누계가 다릅니다.");
    }

    private IEnumerator SubmitSection(PackGoals.Goal first, PackGoals.Goal next, ItemIndex item, bool complete)
    {
        var main = Single<GameBootstrapState>().MainFacility;
        yield return Press("open-mod-goals");
        yield return Press("mod-goal-" + first.Id);
        Check(MilestoneStock(main, item) == 4, "납품 요청 전 주 시설 재고가 다릅니다.");
        yield return Press("mod-goal-submit");
        yield return Wait("section debit", () => MilestoneStock(main, item) == 0 &&
            Single<ModGoalBoard>().GoalId == first.Id && Single<ModGoalBoard>().Accepted == 4);
        CheckSectionProgress(first, next, 4, complete ? 4 : 0, complete);
        var board = Single<ModGoalBoard>();
        Check(board.Status == (complete ? ModGoalStatusEnum.Completed : ModGoalStatusEnum.Delivered),
            "납품 결과 상태가 다릅니다. " + board.Status);
        Note("section submission", $"{item} / accepted {board.Accepted} / {board.Status} / {GoalState()}");
        if (complete)
        {
            yield return Press("mod-goal-" + next.Id);
            yield return Wait("echo available", () => Ready("mod-goal-submit") &&
                Text("mod-goal-heading") == next.DisplayName);
            Note("echo available", Text("mod-goals-summary") + " / " + Text("mod-goal-heading"));
        }
        yield return Screenshot(complete ? "echo-unlocked" : "section-partial");
        yield return Press("close-overview");
    }

    private void VerifySectionRestored()
    {
        var catalog = Content.Goals;
        CheckSectionProgress(catalog.Definitions.Single(goal => goal.Key == "sounding:goal/section"),
            catalog.Definitions.Single(goal => goal.Key == "sounding:goal/echo"), 4, 4, true);
        int millId = Content.Packs.Resolve("sounding:building/mill", ContentKindEnum.Building);
        int shale = Content.Packs.Resolve("sounding:recipe/sift_shale", ContentKindEnum.Recipe);
        int slate = Content.Packs.Resolve("sounding:recipe/slate", ContentKindEnum.Recipe);
        var manager = Manager;
        using var query = manager.CreateEntityQuery(typeof(BuildingIdentity), typeof(CrafterState));
        using var machines = query.ToEntityArray(Allocator.Temp);
        int mills = 0;
        int auxiliaries = 0;
        foreach (var machine in machines)
        {
            int id = manager.GetComponentData<BuildingIdentity>(machine).BuildingId;
            int recipe = manager.GetComponentData<CrafterState>(machine).SelectedRecipeId;
            if (id == millId && recipe == slate) mills++;
            if (id == Crafter && recipe == shale) auxiliaries++;
        }
        Check(mills == 1 && auxiliaries == 1, "추가 건물과 선택 공정 복원 실패");
        Note("section restored", "mill / slate, auxiliary crafter / shale, section 4 + 4, echo unlocked");
    }

    private static string GoalState()
    {
        var manager = Manager;
        Check(ModGoalBoard.TryGet(manager, out var owner), "목표 진행 데이터가 없습니다.");
        var values = new List<string>();
        foreach (var row in manager.GetBuffer<ModGoalProgressElement>(owner, true)) values.Add(row.Completed.ToString());
        foreach (var row in manager.GetBuffer<ModGoalDeliveryElement>(owner, true)) values.Add(row.Quantity.ToString());
        return string.Join(",", values);
    }

    private void VerifySurvey(bool completed)
    {
        CheckPack();
        Check(Single<ResourceGenerationSettings>().WorldSeed == 1, "진행 시험 시드가 달라졌습니다.");
        var manager = Manager;
        var last = Content.Goals.Definitions.Single(goal => goal.Key == "sounding:goal/triangle");
        Check(ModGoalBoard.TryGet(manager, out var owner), "목표 보드 미복원");
        var state = manager.GetBuffer<ModGoalProgressElement>(owner, true);
        var amounts = manager.GetBuffer<ModGoalDeliveryElement>(owner, true);
        Check(ModGoalConditions.TryGetMainStorage(manager, out var main, out _), "주 시설 미복원");
        Check(state.Length == 4 && last.Deliveries.Count == 3, "마지막 목표 형식이 달라졌습니다.");
        int total = 0;
        foreach (var goal in Content.Goals.Definitions)
        {
            bool expected = completed || last.Id != goal.Id;
            Check(state[goal.Index].Completed == expected, "완료 상태 불일치 / " + goal.Key);
            foreach (var row in goal.Deliveries)
            {
                int expectedAmount = expected ? row.Amount : 0;
                Check(amounts[row.Index].Quantity == expectedAmount, "납품 상태 불일치 / " + row.ItemKey);
                if (goal.Id != last.Id) continue;
                Check(MilestoneStock(main, row.Item) == row.Amount - expectedAmount, "실제 납품 재고 불일치 / " + row.ItemKey);
                total += row.Amount;
            }
        }
        Check(total == 3, "최종 납품 대상 수 불일치");
        using var research = manager.CreateEntityQuery(typeof(ResearchRegistry), typeof(ResearchProgressElement));
        int studied = 0;
        foreach (var row in research.GetSingletonBuffer<ResearchProgressElement>(true))
            if (row.IsCompleted) studied++;
        Check(studied == 18, "연구 완료 수 불일치 / " + studied);
        int stations = CountStations(false);
        Check(stations == 3, "관측소 수 불일치 / " + stations);
        Note(completed ? "survey complete" : "survey pending",
            "slot 03 / seed 1 / research " + studied + " / beacons " + stations + " / goals " + GoalState());
    }

    private int CountStations(bool requireActiveGenerator)
    {
        var manager = Manager;
        int station = Content.Packs.Resolve("sounding:building/beacon", ContentKindEnum.Building);
        int count = 0;
        using var buildings = manager.CreateEntityQuery(typeof(BuildingIdentity));
        using var entities = buildings.ToEntityArray(Allocator.Temp);
        foreach (var entity in entities)
        {
            if (manager.GetComponentData<BuildingIdentity>(entity).BuildingId != station) continue;
            if (!requireActiveGenerator || manager.IsComponentEnabled<PowerGenerator>(entity)) count++;
        }
        return count;
    }

    private IEnumerator CompleteSurveyFromCheckpoint()
    {
        // 외부 파일을 검색하지 않는다. 이 워크스페이스의 완주 시험이 만든 전용 복사본만 빈 슬롯에 넣는다.
        string folder = Path.Combine(Workspace, "Library", "ModSystemValidation", "Bridge");
        if (!Directory.Exists(folder))
        {
            Note("checkpoint skipped", "no isolated bridge");
            yield break;
        }
        Check((File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0, "체크포인트 폴더에 링크가 있습니다.");
        CheckFolder(new DirectoryInfo(folder));
        string source = Path.Combine(folder, "slot-03.sav");
        string target = Path.Combine(_profile, GameSaveSlot.DirectoryName, "slot-03.sav");
        Check(File.Exists(source) && !File.Exists(target), "빈 슬롯 03과 시험용 체크포인트가 필요합니다.");
        byte[] original = File.ReadAllBytes(source);
        byte[] first = File.ReadAllBytes(SavePath);
        var game = Active;
        yield return Press("pause-game");
        yield return Press("return-to-title");
        yield return Press("confirm-return");
        yield return Wait("return to slot 01", () => !ReferenceEquals(game, Active) && Ready("continue-game"), 120);
        CheckFolder(new DirectoryInfo(_profile));
        string rejected = Path.Combine(Workspace, "Library", "ModSystemValidation", "RejectedBridge-Finite3");
        bool rejectFirst = Directory.Exists(rejected);
        if (rejectFirst)
        {
            Check((File.GetAttributes(rejected) & FileAttributes.ReparsePoint) == 0, "거절 시험 원본 폴더 링크");
            CheckFolder(new DirectoryInfo(rejected));
        }
        string initial = rejectFirst ? Path.Combine(rejected, "slot-03.sav") : source;
        File.Copy(initial, target, false);
        yield return Press("slot-list");
        yield return Wait("slot 03 listed", () => Text("slot-03-packs").Contains("sounding " + Version));
        yield return Press("select-slot-03");
        yield return Wait("slot 03 ready", () => Ready("continue-game") && Text("slot-heading").Contains("03"));
        if (rejectFirst)
        {
            yield return RejectOverlappingSave(initial, source, target);
        }
        Check(original.SequenceEqual(File.ReadAllBytes(target)), "슬롯 03 시험 복사 실패");
        yield return LoadSurvey();
        VerifySurvey(false);
        var finalGoal = Content.Goals.Definitions.Single(row => row.Key == "sounding:goal/triangle");
        yield return Press("open-mod-goals");
        yield return Press("mod-goal-" + finalGoal.Id);
        yield return Wait("3 of 4", () => Ready("mod-goal-submit") && Text("mod-goals-summary").Contains("3 / 4"));
        Note("last goal requirements", Text("mod-goal-requirements"));
        yield return Press("mod-goal-submit");
        yield return Wait("4 of 4", () => Single<ModGoalBoard>().Status == ModGoalStatusEnum.Completed &&
            Text("mod-goals-summary").Contains("4 / 4") && !Ready("mod-goal-submit"));
        Check(Single<ModGoalBoard>().Accepted == 3, "최종 납품 실수량 오류");
        VerifySurvey(true);
        yield return Press("close-overview");
        game = Active;
        yield return Press("pause-game");
        yield return Press("return-to-title");
        yield return Press("save-and-exit");
        yield return Wait("slot 03 save", () => Ready("confirm-overwrite") ||
            !ReferenceEquals(game, Active) && Ready("continue-game"), 120);
        if (Ready("confirm-overwrite"))
        {
            Check(original.SequenceEqual(File.ReadAllBytes(target)), "확인 전 슬롯이 바뀌었습니다.");
            yield return Press("confirm-overwrite");
            yield return Wait("final title", () => !ReferenceEquals(game, Active) && Ready("continue-game"), 120);
        }
        var saved = File.ReadAllBytes(target);
        Check(!original.SequenceEqual(saved) && !File.Exists(target + ".tmp"), "완주 상태를 저장하지 못했습니다.");
        yield return LoadSurvey();
        VerifySurvey(true);
        Check(saved.SequenceEqual(File.ReadAllBytes(target)) && first.SequenceEqual(File.ReadAllBytes(SavePath)) &&
            original.SequenceEqual(File.ReadAllBytes(source)), "슬롯 간 격리 또는 원본 보존 실패");
        yield return Press("open-mod-goals");
        yield return Press("mod-goal-" + finalGoal.Id);
        yield return Wait("survey restored", () => Text("mod-goals-summary").Contains("4 / 4") &&
            !Ready("mod-goal-submit"));
        Note("final checkpoint restored", $"slot 01 preserved, slot 03 {original.Length} -> {saved.Length} bytes / " +
            Text("mod-goals-summary") + " / " + Text("mod-goal-heading") + " / " + Text("mod-goal-requirements"));
    }

    private IEnumerator RejectOverlappingSave(string broken, string replacement, string target)
    {
        var title = Active;
        byte[] invalid = File.ReadAllBytes(broken);
        yield return Press("continue-game");
        yield return Wait("overlap rejected", () => Ready("refresh-slot") && Text("slot-badge") == "복원 실패", 120);
        Check(ReferenceEquals(title, Active) && !Ready("continue-game") && !Ready("new-game") &&
            Text("slot-details").Contains("위치가 겹치는 건물") && !Text("slot-policy").Contains("모드 관리"),
            "거절된 슬롯에 잘못된 안내 또는 전환");
        Note("rejected restore", Text("slot-badge") + " / " + Text("slot-details") + " / " + Text("slot-policy"));
        yield return Press("refresh-slot");
        yield return Wait("rejection retained", () => Ready("refresh-slot") && Text("slot-badge") == "복원 실패");
        CheckFolder(new DirectoryInfo(_profile));
        Check(invalid.SequenceEqual(File.ReadAllBytes(target)) && invalid.SequenceEqual(File.ReadAllBytes(broken)) &&
            !Ready("continue-game") && ReferenceEquals(title, Active), "거절된 원본 또는 상태 변경");
        // 이 실행이 만든 거절 시험용 복사본만 정상 체크포인트로 교체한다.
        File.Copy(replacement, target, true);
        yield return Press("refresh-slot");
        yield return Wait("repaired slot", () => Ready("continue-game") && Text("slot-badge") == "이어하기 가능");
        Note("replaced test copy", "same title / slot 03 repaired / both originals preserved");
    }

    private IEnumerator LoadSurvey()
    {
        var title = Active;
        yield return Press("continue-game");
        yield return Wait("slot 03 load", () => !ReferenceEquals(title, Active) && Has<GameBootstrapState>() &&
            Ready("open-mod-goals") && Ready("pause-game"), 120);
        // 복원한 원본과 첫 Power Decision이 게시하는 enableable 표식은 다른 시점의 값이다.
        Note("stations at activation", $"built {CountStations(false)} / generating {CountStations(true)}");
        yield return Wait("first power publication", () => CountStations(true) == 3);
        Check(CountStations(false) == 3, "관측소 복원 수량 오류");
        Note("stations after power decision", "built 3 / generating 3");
    }

    private const uint BaseSeed = 13579246;
    private string BaseSlot => Path.Combine(_profile, "Saves", "slot-02.sav");
    private byte[] _baseBytes;

    private void CheckBaseGame()
    {
        Check((Content.Packs?.Packs.Count ?? 0) == 0 && (Content.Goals?.Definitions.Count ?? 0) == 0,
            "기본 게임이 확장팩 또는 목표를 포함합니다.");
        Check(Single<ResourceGenerationSettings>().WorldSeed == BaseSeed, "기본 게임 시드가 다릅니다.");
    }

    private IEnumerator SaveBaseGame()
    {
        yield return ChooseSlot(2);
        Find<TextField>("new-game-seed").value = BaseSeed.ToString();
        yield return Press("new-game");
        yield return Wait("base game ready", () => Has<GameBootstrapState>() && !Has<GameSessionStartPending>() &&
            Ready("pause-game") && Ready("open-recipes"), 90);
        CheckBaseGame();
        yield return SaveBaseAndReturn();
        var read = new GameSaveSlot(_profile, 2).ReadWorldAsync();
        yield return Wait("base file", () => read.IsCompleted);
        var result = read.GetAwaiter().GetResult();
        Check(result.Status == GameSaveStatusEnum.Success && result.SchemaVersion == 15 && result.Packs == null &&
            result.Snapshot.Goals == null && result.Snapshot.World.Seed == BaseSeed, "기본 게임 저장 형식 또는 시드 오류");
        Note("base saved", $"slot 02 / seed {BaseSeed} / schema 15 / {_baseBytes.Length} bytes / no pack or goal");
    }

    private IEnumerator SaveBaseAndReturn()
    {
        var game = Active;
        yield return Press("pause-game");
        yield return Press("return-to-title");
        yield return Press("save-and-exit");
        yield return Wait("base game title", () => !ReferenceEquals(game, Active) && Ready("continue-game") &&
            Text("slot-heading").Contains("02"), 120);
        _baseBytes = File.ReadAllBytes(BaseSlot);
    }

    private IEnumerator RestoreBaseGame()
    {
        var title = Active;
        yield return Press("continue-game");
        yield return Wait("continue base", () => !ReferenceEquals(title, Active) && Has<GameBootstrapState>() &&
            Ready("pause-game"), 120);
        CheckBaseGame();
        Check(_baseBytes.SequenceEqual(File.ReadAllBytes(BaseSlot)), "기본 게임을 불러올 때 원본이 변경됐습니다.");
        Note("base restored", $"slot 02 / seed {BaseSeed} / no pack or goal");
    }

    private IEnumerator MatchOtherSlot(int number, bool enabled)
    {
        var previous = Active;
        yield return Press("slot-list");
        yield return Press($"select-slot-{number:00}");
        yield return Wait("mismatch in slot " + number, () => Text("slot-heading").Contains($"{number:00}") &&
            Text("slot-badge") == "비호환" && Ready("title-mods"));
        Check(!Ready("new-game") && !Ready("continue-game"), "다른 팩 조합의 슬롯에서 시작이 허용되었습니다.");
        yield return Press("title-mods");
        yield return Press("mod-match");
        Check(Find<Toggle>("mod-enabled").value == enabled, "슬롯의 팩 선택이 다릅니다.");
        yield return Press("mod-apply");
        yield return Wait("match slot " + number, () => !ReferenceEquals(previous, Active) && Ready("continue-game"), 120);
        Check((Content.Packs?.Packs.Count ?? 0) == (enabled ? 1 : 0) &&
            _baseBytes.SequenceEqual(File.ReadAllBytes(BaseSlot)), "기본 슬롯 보존 또는 선택 팩 수 오류");
        Note("slot matched", $"slot {number:00} / sounding {enabled} / base bytes preserved");
    }

    private IEnumerator SaveAndRestore()
    {
        CheckFolder(new DirectoryInfo(_profile));
        RequireFreshSlots();
        string goals = GoalState();
        var session = Active;
        yield return Press("pause-game");
        yield return Press("return-to-title");
        yield return Press("save-and-exit");
        yield return Wait("save and title", () => !ReferenceEquals(session, Active) && Ready("continue-game"), 120);
        Check(File.Exists(SavePath) && !File.Exists(SavePath + ".tmp"), "슬롯 게시 실패");
        byte[] saved = File.ReadAllBytes(SavePath);
        Note("saved", $"slot 01 / {saved.Length} bytes / goals {goals}");
        yield return Press("slot-list");
        yield return Wait("slot list", () => Ready("select-slot-03"));
        Check(Text("slot-01-packs").Contains("sounding " + Version), "슬롯 팩 목록이 다릅니다.");
        Note("slot list", Text("slot-01-packs") + " / " + Text("slot-02-summary") + " / " + Text("slot-03-summary"));
        yield return Press("select-slot-01");
        yield return Wait("continue ready", () => Ready("continue-game"));
        var title = Active;
        yield return Press("title-mods");
        yield return Press("mod-none");
        Check(!Find<Toggle>("mod-enabled").value, "모드를 끌 수 없습니다.");
        yield return Press("mod-apply");
        yield return Wait("mismatch title", () => !ReferenceEquals(title, Active) && Ready("title-mods") &&
            Text("slot-file-metadata").Contains("호환 상태"), 120);
        Check((Content.Packs?.Packs.Count ?? 0) == 0 && !Ready("continue-game") && !Ready("new-game"),
            "모드 불일치 슬롯에서 시작이 허용되었습니다.");
        Note("disabled save protected", Text("slot-file-metadata") + " / " + Text("slot-details"));
        yield return Screenshot("mismatch");
        yield return SaveBaseGame();
        yield return MatchOtherSlot(1, true);
        CheckPack();
        yield return MatchOtherSlot(2, false);
        yield return RestoreBaseGame();
        yield return SaveBaseAndReturn();
        yield return MatchOtherSlot(1, true);
        CheckPack();
        title = Active;
        yield return Press("continue-game");
        yield return Wait("restore", () => !ReferenceEquals(title, Active) && Has<GameBootstrapState>() &&
            Ready("pause-game"), 120);
        CheckPack();
        var machine = BuildingAt(Crafter, _crafterCell);
        Check(machine != Entity.Null && BuildingAt(Lab, _labCell) != Entity.Null && BuildingAt(Pole, _poleCell) != Entity.Null,
            "건물 복원 실패");
        Check(Progress().IsCompleted && Unlocked() && Single<ResourceGenerationSettings>().WorldSeed == Seed,
            "연구 / 시드 복원 실패");
        Check(Manager.GetComponentData<CrafterState>(machine).SelectedRecipeId == RecipeId && ProductCount(machine) == 1,
            "공정 / 산출물 복원 실패");
        Check(goals == GoalState(), "목표 진행 복원 실패");
        Check(saved.SequenceEqual(File.ReadAllBytes(SavePath)), "모드 전환 또는 불러오기 중 슬롯이 바뀌었습니다.");
        Note("restored", $"new World / seed {Seed} / 3 original buildings / {Survey} / {Sift} / 1 quartz / goals {goals}");
        yield return Screenshot("restored");
    }
}
#endif
