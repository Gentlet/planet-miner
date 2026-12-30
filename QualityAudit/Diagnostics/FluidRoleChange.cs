using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;

// 임시 World의 게시 설정만 변경한다. 실제 콘텐츠 파일과 저장 슬롯은 건드리지 않는다.
public static class FluidRoleChange
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Type Fixture = typeof(TestBuildingIds).Assembly.GetType("PlanetMiner.Tests.BakedV2WorldTestUtility");

    private static object Call(string method, params object[] args) =>
        Fixture.GetMethod(method, Static).Invoke(null, args);

    private static async Task Ready(World world)
    {
        var steps = (IEnumerator)Call("WaitForPrefabs", world);
        while (steps.MoveNext()) await Task.Yield();
    }

    public static async Task<string> Main()
    {
        using var source = (World)Call("CreateWorld", "Fluid role source");
        await Ready(source);
        Call("StartSimulation", source);
        Call("SpawnBuilding", source.EntityManager, TestBuildingIds.PowerPole, new int2(50, 50), DirectionEnum.Up);
        Call("Tick", source, 0.05f);
        var assembly = typeof(GameSaveSlot).Assembly;
        var capture = assembly.GetType("GameWorldCapture").GetMethod("Capture", Static);
        var snapshot = capture.Invoke(null, new object[] { source.EntityManager });
        var apply = assembly.GetType("GameWorldRestore").GetMethod("Apply", Static);
        using (var control = (World)Call("CreateWorld", "Unchanged definitions"))
        {
            await Ready(control);
            apply.Invoke(null, new object[] { control, snapshot });
        }
        using var candidate = (World)Call("CreateWorld", "New fluid role");
        await Ready(candidate);
        var manager = candidate.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var entity = query.GetSingletonEntity();
        var definitions = manager.GetBuffer<BuildingConfigElement>(entity);
        bool changed = false;
        for (int i = 0; i < definitions.Length; i++)
        {
            var config = definitions[i];
            if (config.BuildingId != TestBuildingIds.PowerPole) continue;
            if (config.Fluid.Role != FluidBuildingRole.None || !math.all(config.Footprint == 1))
                throw new Exception("Unexpected pole definition");
            config.Fluid = new BuildingFluidConfig { Role = FluidBuildingRole.Pipe, NetworkCapacity = 5 };
            definitions[i] = config;
            changed = true;
        }
        if (!changed || !BuildingConfigLoader.ValidatePublishedConfig(manager, entity))
            throw new Exception("Invalid definition");
        try
        {
            apply.Invoke(null, new object[] { candidate, snapshot });
        }
        catch (TargetInvocationException error) when (error.InnerException is InvalidDataException invalid)
        {
            if (!invalid.Message.Contains("유체 설비 기록 수")) throw;
            return $"Unchanged=accepted, publishedConfig=valid, id={TestBuildingIds.PowerPole}, None->Pipe, {invalid.Message}";
        }
        throw new Exception("Unexpected acceptance");
    }
}
