using System;
using System.Collections;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class ModPowerThresholdTests
{
    private const string Generator = "automation:building/test_generator";
    private const string LargeGenerator = "automation:building/large_generator";
    private const string Collector = "automation:building/collector";
    private const string Press = "automation:building/press";
    private string _mods;

    [SetUp]
    public void SetUp()
    {
        _mods = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "..", "Temp",
            "ModPowerThreshold-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Path.Combine(_mods, "factory"));
    }

    [TearDown]
    public void Clean() => Directory.Delete(_mods, true);

    [UnityTest]
    public IEnumerator TenthSecondStartsBothAndFuelShortageOnlySlowsPaidBatch() =>
        CheckBoundary(0.1f, 40f, true, checkContinuation: true);

    [UnityTest]
    public IEnumerator TwentiethSecondStartsBoth() => CheckBoundary(0.05f, 40f, true);

    [UnityTest]
    public IEnumerator SixteenthSecondStartsBoth() => CheckBoundary(1f / 16f, 40f, true);

    [UnityTest]
    public IEnumerator CappedTickStartsBoth() => CheckBoundary(0.2f, 40f, true);

    [UnityTest]
    public IEnumerator OneFloatBelowRatedThresholdWaitsAndConsumesReservedFuel() =>
        CheckBoundary(0.1f, math.asfloat(math.asuint(40f) - 1u), false);

    [UnityTest]
    public IEnumerator OneFloatAboveRatedThresholdStartsBoth() =>
        CheckBoundary(0.1f, math.asfloat(math.asuint(40f) + 1u), true);

    [UnityTest]
    public IEnumerator TinyRatedLoadHasTheSameBoundary() =>
        CheckBoundary(0.1f, 40f, true, scale: 1f / 8192f);

    [UnityTest]
    public IEnumerator FuelLimitOneFloatBelowFourDoesNotBorrowTheRatedOutput() =>
        CheckBoundary(0.1f, 40f, false, fuel: math.asfloat(math.asuint(4f) - 1u));

    [UnityTest]
    public IEnumerator DefaultCollectorAcceptsFullRatedGrid() => CheckBoundary(0.1f, 50f, true, full: true);

    [UnityTest]
    public IEnumerator ExactFuelForPublishedEnergyCoversRatedDemand() =>
        CheckBoundary(0.1f, 40f, true, fuel: 4f, full: true, work: 17f, collection: 23f);

    [UnityTest]
    public IEnumerator DefaultCollectorRejectsPartialGrid() =>
        CheckBoundary(0.1f, math.asfloat(math.asuint(50f) - 1u), false, full: true);

    [UnityTest]
    public IEnumerator RoundedFullEnergyCannotMaskAShortfallAtTheStartThreshold() =>
        CheckBoundary(0.1f, math.asfloat(math.asuint(28f) - 1u), false, full: true, work: 5f, collection: 23f);

    [UnityTest]
    public IEnumerator ExactlyRepresentedTickRejectsTheSameShortfall() =>
        CheckBoundary(1f / 16, math.asfloat(math.asuint(28f) - 1u), false, full: true, work: 5f, collection: 23f);

    [UnityTest]
    public IEnumerator VeryDifferentLoadsPreserveTheSmallGeneratorShortfall() => MixedScale(0.1f, false);

    [UnityTest]
    public IEnumerator VeryDifferentLoadsAtBinaryTickRejectTheSameShortfall() => MixedScale(1f / 16, false);

    [UnityTest]
    public IEnumerator VeryDifferentLoadsAllowExactlyEqualRatedSources() => MixedScale(0.1f, true);

    [UnityTest]
    public IEnumerator TinyFuelGeneratorFundsTheFullRemainingLoad() =>
        CheckBoundary(.1f, .0010000003967434168f, true, full: true, work: 1_000_000f,
            collection: .0010000003967434168f, passive: 1_000_000f);

    [UnityTest]
    public IEnumerator TinyFuelGeneratorNeverDebitsMoreThanTheRemainingLoad() =>
        CheckBoundary(.1f, .0010000003967434168f, true, full: true, work: 1_000_000f,
            collection: .001000000280328095f, passive: 1_000_000f);

    [UnityTest]
    public IEnumerator OneMissingUnitOfSmallestEnergyCannotRoundUpConsumerAllocations() =>
        CheckBoundary(.1f, .0012207030085846782f, false, full: true, work: 1_000_000f,
            collection: .001220703125f, passive: 1_000_000f);

    private IEnumerator MixedScale(float delta, bool full)
    {
        // 100만에 더하면 0.1초 정격 에너지 합에서 이웃한 두 float의 차이가 double 반올림으로 가려진다.
        float demand = math.asfloat(0x3a831273u);
        float supply = full ? demand : math.asfloat(math.asuint(demand) - 1u);
        return CheckBoundary(delta, supply, full, full: true, work: 1_000_000f, collection: demand, passive: 1_000_000f);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PreRegisteredLoadBelowTheSecondScaleStillConsumesEnergy(bool ascending)
    {
        // 1/16초에 정격 524288과 128이 공급하며 추가 부하는 정격 1/512다.
        const float a = 32768f;
        const float b = 8f;
        const float extra = 1f / 8192;
        PowerGridBudget grid = default;
        grid.Assigned.Add(a);
        grid.Assigned.Add(b);
        grid.StartAvailable = grid.Assigned;
        foreach (float amount in ascending ? new[] { extra, b, a } : new[] { a, b, extra })
        {
            grid.Requested.Add(amount);
        }
        grid.StartRequested = grid.Requested;
        grid.CompleteAllocation();
        var shortage = grid.Requested.Subtract(grid.Assigned);
        Assert.IsTrue(shortage.HasEnergy);
        Assert.AreEqual(math.asfloat(math.asuint(1f) - 1u), grid.StartSupplyRatio);
        foreach (float demand in new[] { a, b, extra })
        {
            float share = grid.Assigned.Allocate(demand, grid.Requested, grid.SupplyRatio);
            Assert.AreEqual(math.asfloat(math.asuint(demand) - 1u), share);
        }
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)]
    public void APartialSupplyNearHalfKeepsTheDemandRemainder(int offset)
    {
        const double tick = 1d / 16;
        PowerGridBudget grid = default;
        grid.Assigned.Add(65535d);
        for (int i = 0; i < 4; i++) grid.StartRequested.Add(524288d * tick);
        grid.StartRequested.Add(0.001953125d * tick);
        grid.StartRequested.Add(math.asfloat(math.asint(0.001953125f) + offset) * tick);
        grid.StartAvailable.Add(524288d * tick);
        grid.StartAvailable.Add(524287.96875d * tick);
        grid.StartAvailable.Add(0.001953125d * tick);
        grid.CompleteAllocation();
        Assert.AreEqual(offset > 0 ? math.asfloat(math.asuint(.5f) - 1u) : .5f, grid.StartSupplyRatio);
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)]
    public void EightyPercentRoundsTheExactMidpointToEvenAndAcceptsTheNextSupply(int offset)
    {
        const double tick = 1d / 16;
        PowerGridBudget grid = default;
        grid.Assigned.Add(104857d);
        for (int i = 0; i < 4; i++) grid.StartRequested.Add(524288d * tick);
        foreach (double power in new[] { 838860.75, 838860.75, .03125, .0234375, .0048828125, .00146484375 })
        {
            grid.StartAvailable.Add(power * tick);
        }
        grid.StartAvailable.Add(math.asfloat(math.asint(.00146484375f) + offset) * tick);
        grid.CompleteAllocation();
        Assert.AreEqual(offset > 0 ? .8f : math.asfloat(math.asuint(.8f) - 1u), grid.StartSupplyRatio);
    }

    [TestCase(0.1f)]
    [TestCase(0.05f)]
    [TestCase(1f / 16)]
    public void FullDemandUsesTheRatedBoundaryEvenWhenActualEnergyRoundsToFull(float duration)
    {
        foreach (int offset in new[] { -1, 0, 1 })
        {
            PowerGridBudget budget = default;
            budget.Requested.Add(5f * duration);
            budget.Requested.Add(23f * duration);
            budget.StartRequested.Add(28d * duration);
            float rate = math.asfloat((uint)(math.asint(28f) + offset));
            budget.Assigned.Add(rate * duration);
            budget.StartAvailable.Add((double)rate * duration);
            budget.CompleteAllocation();
            Assert.AreEqual(offset >= 0, budget.StartSupplyRatio == 1f, $"rate={rate:R}");
        }
    }

    private IEnumerator CheckBoundary(float delta, float generation, bool starts, float scale = 1f,
        float fuel = 5f, bool full = false, bool checkContinuation = false, float work = 36f, float collection = 14f,
        float passive = 0f)
    {
        InstallPack(generation * scale, work * scale, collection * scale, fuel, full, passive);
        using var world = CreateWorld("Mod power thresholds");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        var packs = catalog.Packs;
        Assert.IsNotNull(packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        UnlockPress(world, packs.Resolve("automation:research/control", ContentKindEnum.Research));
        // 주 시설에서 떨어진 별도 전력망에 제작기와 수집기만 동시에 요청한다.
        var pole = new int2(12, 10);
        var left = pole - new int2(2, 0);
        var right = pole + new int2(2, 0);
        var top = pole + new int2(0, 2);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, pole, DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve(Generator, ContentKindEnum.Building), top, DirectionEnum.Up);
        var bottom = pole - new int2(0, 2);
        if (passive > 0f)
        {
            SpawnBuilding(manager, packs.Resolve(LargeGenerator, ContentKindEnum.Building), bottom, DirectionEnum.Up);
        }
        SpawnBuilding(manager, packs.Resolve(Press, ContentKindEnum.Building), left, DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), right, DirectionEnum.Up);
        Tick(world);
        var generator = At<BuildingIdentity>(manager, top);
        var press = At<CrafterState>(manager, left);
        var collector = At<BuildingIdentity>(manager, right);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(press, packs.Resolve("automation:recipe/rod", ContentKindEnum.Recipe)));
        Tick(world);
        var input = manager.GetBuffer<StorageSlotElement>(press);
        input[0] = new StorageSlotElement(ItemIndex.Copper, 3);
        var stored = manager.GetBuffer<StorageSlotElement>(generator);
        stored[0] = new StorageSlotElement(ItemIndex.Coal, 1);
        var item = CreateLooseItem(world, right + new int2(0, 1), ItemIndex.Iron);

        Tick(world, delta);
        float duration = math.min(delta, GameConstants.MaxSimulationDeltaTime);
        float first = manager.GetComponentData<PowerDemand>(press).RequestedEnergy;
        float second = manager.GetComponentData<PowerDemand>(collector).RequestedEnergy;
        Assert.AreEqual(work * scale * duration, first);
        Assert.IsTrue(manager.IsComponentEnabled<PowerDemand>(press));
        Assert.IsTrue(manager.IsComponentEnabled<PowerConsumer>(press));
        Assert.IsTrue(manager.IsComponentEnabled<PowerDemand>(collector));
        Assert.IsTrue(manager.IsComponentEnabled<PowerConsumer>(collector));
        Assert.AreEqual(collection * scale * duration, second);
        var plan = manager.GetComponentData<PowerGeneratorSupplyPlan>(generator);
        float capacity = math.min(generation * scale * duration, fuel);
        if (passive > 0f)
        {
            Assert.Greater(plan.AllocatedEnergy, 0);
            Assert.LessOrEqual(plan.AllocatedEnergy, capacity);
            // 무연료 발전이 큰 소비자와 일치하므로 연료는 나머지 한 요청까지만 지불한다.
            Assert.AreEqual(first, passive * duration);
            Assert.AreEqual(math.min(capacity, second), plan.AllocatedEnergy);
        }
        else
        {
            Assert.AreEqual(capacity, plan.AllocatedEnergy);
        }
        Assert.AreEqual((double)fuel - plan.AllocatedEnergy, manager.GetComponentData<FuelEnergyState>(generator).RemainingEnergy);
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, generator, ItemIndex.Coal));
        var a = manager.GetComponentData<PowerSupplyResult>(press);
        var b = manager.GetComponentData<PowerSupplyResult>(collector);
        double assigned = plan.AllocatedEnergy;
        if (passive > 0f)
        {
            assigned += manager.GetComponentData<PowerGeneratorSupplyPlan>(At<BuildingIdentity>(manager, bottom)).AllocatedEnergy;
        }
        double ratio = Math.Min(1d, assigned / ((double)first + second));
        Assert.AreEqual((float)ratio, a.SupplyRatio);
        Assert.AreEqual(a.SupplyRatio, b.SupplyRatio);
        Assert.AreEqual(a.StartSupplyRatio, b.StartSupplyRatio);
        if (passive > 0f && capacity < second)
        {
            // 이 조합은 실제 비율이 1 미만이고 두 개별 float 요청에서 모두 한 단위 미만이 부족하다.
            Assert.AreEqual(math.asfloat(math.asuint(first) - 1u), a.AllocatedEnergy);
            Assert.AreEqual(math.asfloat(math.asuint(second) - 1u), b.AllocatedEnergy);
        }
        else
        {
            Assert.AreEqual(PowerFrameUtility.RoundEnergyDown(first * ratio, first), a.AllocatedEnergy);
            Assert.AreEqual(PowerFrameUtility.RoundEnergyDown(second * ratio, second), b.AllocatedEnergy);
        }
        Assert.LessOrEqual((double)a.AllocatedEnergy + b.AllocatedEnergy, assigned);
        Assert.AreEqual(starts, a.MeetsStartPower(full ? 1f : 0.8f));
        if (generation == 40f && fuel == 5f)
        {
            Assert.AreEqual(0.8f, a.StartSupplyRatio);
            if (duration != 1f / 16f) Assert.Less(a.SupplyRatio, a.StartSupplyRatio);
        }
        var state = manager.GetComponentData<CrafterState>(press);
        Assert.AreEqual(starts, state.IsCraftingActive);
        Assert.AreEqual(starts ? 2 : 3, CountCargoTypeInStorage(manager, press, ItemIndex.Copper));
        Assert.AreEqual(starts ? duration * math.min(a.SupplyRatio, a.AllocatedEnergy / first) : 0f, (float)state.Progress);
        Assert.AreEqual(!starts, manager.Exists(item));
        Assert.AreEqual(starts ? 1 : 0, CountCargoTypeInStorage(manager, collector, ItemIndex.Iron));
        if (checkContinuation)
        {
            Tick(world, delta);
            var next = manager.GetComponentData<PowerSupplyResult>(press);
            Assert.IsFalse(next.MeetsStartPower(0.8f));
            Assert.Greater(manager.GetComponentData<CrafterState>(press).Progress, state.Progress);
            Assert.AreEqual(2, CountCargoTypeInStorage(manager, press, ItemIndex.Copper));
            Assert.AreEqual(0d, manager.GetComponentData<FuelEnergyState>(generator).RemainingEnergy);
        }
        AssertWorldIsValid(world);
    }

    private static void UnlockPress(World world, int research)
    {
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.ResearchBuilding, cell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var lab = At<BuildingIdentity>(manager, cell);
        var slots = manager.GetBuffer<BuildingInputSlotElement>(lab);
        int index = 0;
        while (index < slots.Length && slots[index].ItemType != ItemIndex.Iron) index++;
        InventoryTestUtility.Add(manager, lab, ItemIndex.Iron, index);
        ResearchSelectionRequestUtility.Submit(manager, research);
        TickUntil(world, () =>
        {
            using var query = manager.CreateEntityQuery(typeof(ResearchProgressElement));
            foreach (var progress in query.GetSingletonBuffer<ResearchProgressElement>(true))
                if (progress.ResearchId == research) return progress.IsCompleted;
            return false;
        });
    }

    private void InstallPack(float generation, float pressPower, float collectorPower, float fuel, bool full, float passive)
    {
        var pack = JObject.Parse(File.ReadAllText("Examples/Mods/automation/manifest.json"));
        var buildings = (JArray)pack["buildings"];
        var collector = (JObject)buildings[0];
        collector["features"]["workPower"]["maximumConsumption"] = (double)collectorPower;
        if (full)
            collector["behavior"]["when"][0].Remove();
        else
            collector["behavior"]["when"][0]["ratio"] = 0.8;
        var press = (JObject)buildings[1];
        press["features"] = JObject.Parse("{crafting:{speed:1},workPower:{maximumConsumption:1}}");
        press["features"]["workPower"]["maximumConsumption"] = (double)pressPower;
        press["behavior"]["when"][2]["ratio"] = full ? 1d : 0.8;
        var generator = (JObject)collector.DeepClone();
        generator["id"] = Generator;
        generator.Remove("behavior");
        generator["features"] = JObject.Parse("{powerGeneration:{fuelStorage:{slots:1,beltOutput:false," +
            "fuels:[{item:'base:item/coal'}]}}}");
        generator["features"]["powerGeneration"]["maximumGeneration"] = (double)generation;
        generator["features"]["powerGeneration"]["fuelStorage"]["fuels"][0]["energyPerItem"] = (double)fuel;
        buildings.Add(generator);
        if (passive > 0f)
        {
            var extra = (JObject)generator.DeepClone();
            extra["id"] = LargeGenerator;
            extra["features"]["powerGeneration"] = new JObject { ["maximumGeneration"] = (double)passive };
            buildings.Add(extra);
        }
        File.WriteAllText(Path.Combine(_mods, "factory", "manifest.json"), pack.ToString());
    }
}
