using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Unity.Scenes;
using System.Threading.Tasks;

public sealed class GameLoadWorldPreparationTests
{
    [Test]
    public void MissingPanelKeepsStartupBlocked()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Start without panel");
        var owner = new GameObject("Start view");
        owner.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        var enable = typeof(GameSessionStartView).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic);
        var disable = typeof(GameSessionStartView).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            LogAssert.Expect(LogType.Error, "시작 화면에 HUD 패널 설정이 필요합니다.");
            enable.Invoke(view, null);
            using var gate = world.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending));
            Assert.AreEqual(1, gate.CalculateEntityCount());
            disable.Invoke(view, null);
            Assert.AreEqual(1, gate.CalculateEntityCount());
            typeof(GameSessionStartView).GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
            Assert.IsTrue(gate.IsEmptyIgnoreFilter);
        }
        finally
        {
            disable.Invoke(view, null);
            World.DefaultGameObjectInjectionWorld = previous;
            UnityEngine.Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public void ReenableOnRunningWorldRestoresSaveHudAndKeepsPendingWriteLocked()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Running session");
        world.EntityManager.CreateEntity(typeof(GameBootstrapState));
        using var gates = world.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending));
        var owner = new GameObject("Session HUD test");
        var sceneReference = new GameObject("Prefab scene");
        sceneReference.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(GameSessionStartView);
        var enable = type.GetMethod("OnEnable", flags);
        var disable = type.GetMethod("OnDisable", flags);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            type.GetField("_panelSettings", flags).SetValue(view,
                AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset"));
            type.GetField("_prefabSubScene", flags).SetValue(view, sceneReference.AddComponent<SubScene>());
            enable.Invoke(view, null);
            Assert.IsTrue(gates.IsEmptyIgnoreFilter);
            var writing = new TaskCompletionSource<GameSaveStatusEnum>();
            type.GetField("_writeTask", flags).SetValue(view, writing.Task);
            disable.Invoke(view, null);
            enable.Invoke(view, null);
            VisualElement hud = owner.GetComponentInChildren<UIDocument>().rootVisualElement;
            Assert.IsTrue(gates.IsEmptyIgnoreFilter);
            Assert.IsNull(hud.Q<Button>("new-game"));
            Assert.IsFalse(hud.Q<Button>("save-game").enabledSelf);
            Assert.IsFalse(hud.Q<Button>("quit-game").enabledSelf);
            writing.SetResult(GameSaveStatusEnum.Success);
            type.GetMethod("Update", flags).Invoke(view, null);
            Assert.IsTrue(hud.Q<Button>("save-game").enabledSelf);
            Assert.IsTrue(hud.Q<Button>("quit-game").enabledSelf);
            Assert.AreEqual("슬롯 01에 저장했습니다.", hud.Q<Label>("save-status").text);
            Assert.AreSame(world, World.DefaultGameObjectInjectionWorld);
        }
        finally
        {
            disable.Invoke(view, null);
            UnityEngine.Object.DestroyImmediate(owner);
            UnityEngine.Object.DestroyImmediate(sceneReference);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [UnityTest]
    public IEnumerator PrepareSavedV2SubScene_WithoutSteppingOrReplacingTheCurrentWorld()
    {
        const string scenePath = "Assets/Scenes/V2 Test Scene/sub.unity";
        var sceneGuid = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID(scenePath));
        Assert.IsTrue(sceneGuid.IsValid);

        World current = World.DefaultGameObjectInjectionWorld;
        Type preparationType = typeof(GameSaveSlot).Assembly.GetType("GameLoadWorldPreparation", throwOnError: true);
        World candidate = null;
        using (var preparation = (IDisposable)Activator.CreateInstance(preparationType, sceneGuid))
        {
            foreach (World world in World.All)
            {
                if (world.Name == "Planet Miner Load")
                {
                    Assert.IsNull(candidate);
                    candidate = world;
                }
            }
            Assert.IsNotNull(candidate);
            var advance = preparationType.GetMethod("AdvanceInitialization");
            var ready = preparationType.GetProperty("IsReady");
            var failed = preparationType.GetProperty("HasFailed");
            double deadline = Time.realtimeSinceStartupAsDouble + 45;
            while (!(bool)ready.GetValue(preparation) && Time.realtimeSinceStartupAsDouble < deadline)
            {
                advance.Invoke(preparation, null);
                Assert.IsFalse((bool)failed.GetValue(preparation));
                yield return null;
            }

            Assert.IsTrue((bool)ready.GetValue(preparation));
            Assert.AreSame(current, World.DefaultGameObjectInjectionWorld);
            using var bootstrap = candidate.EntityManager.CreateEntityQuery(typeof(GameBootstrapRequest));
            using var chunks = candidate.EntityManager.CreateEntityQuery(typeof(ChunkLoadRequestQueue));
            Assert.IsTrue(bootstrap.IsEmptyIgnoreFilter);
            Assert.IsTrue(chunks.IsEmptyIgnoreFilter);
        }

        Assert.IsFalse(candidate.IsCreated);
        Assert.AreSame(current, World.DefaultGameObjectInjectionWorld);
        var sharedSystems = DefaultWorldInitialization.GetAllSystemTypeIndices(WorldSystemFilterFlags.Default);
        Assert.Greater(sharedSystems.Length, 0);
    }
}
