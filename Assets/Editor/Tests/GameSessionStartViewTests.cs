using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class GameSessionStartViewTests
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
}
