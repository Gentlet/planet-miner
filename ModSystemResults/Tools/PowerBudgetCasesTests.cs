using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

public sealed class PowerBudgetCasesTests
{
    private const string Workspace = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";

    private struct Grid
    {
        public float Delta;
        public FixedList128Bytes<float> Base;
        public FixedList128Bytes<float> Fuel;
        public FixedList128Bytes<float> Loads;
        public FixedList128Bytes<float> Generation;
        public FixedList128Bytes<float> Allocation;
        public float Start;

        // 본체의 float 필드에 기록된 틱 에너지를 모사한다. 곱을 즉시 double로 늘리지 않는다.
        private float TickEnergy(float rate) => math.asfloat(math.asuint(rate * Delta));

        public void Calculate()
        {
            PowerGridBudget grid = default;
            foreach (float power in Loads)
            {
                grid.StartRequested.Add((double)power * Delta);
                grid.Requested.Add(TickEnergy(power));
            }
            foreach (float power in Base)
            {
                grid.StartAvailable.Add((double)power * Delta);
                grid.BaseAvailable.Add(TickEnergy(power));
            }
            foreach (float power in Fuel)
            {
                grid.StartAvailable.Add((double)power * Delta);
                grid.FuelAvailable.Add(TickEnergy(power));
            }
            var first = grid.Requested.Min(grid.BaseAvailable);
            var second = grid.Requested.Subtract(first).Min(grid.FuelAvailable);
            double free = first.Ratio(grid.BaseAvailable);
            double paid = second.Ratio(grid.FuelAvailable);
            foreach (float power in Base)
                Generation.Add(first.Allocate(TickEnergy(power), grid.BaseAvailable, free));
            foreach (float power in Fuel)
                Generation.Add(second.Allocate(TickEnergy(power), grid.FuelAvailable, paid));
            foreach (float energy in Generation) grid.Assigned.Add(energy);
            grid.CompleteAllocation();
            Start = grid.StartSupplyRatio;
            foreach (float power in Loads)
                Allocation.Add(grid.Assigned.Allocate(TickEnergy(power), grid.Requested, grid.SupplyRatio));
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    private struct Allocate : IJobParallelFor
    {
        public NativeArray<Grid> Grids;
        public void Execute(int index)
        {
            var grid = Grids[index];
            grid.Calculate();
            Grids[index] = grid;
        }
    }

    [TestCase("PowerCases", 1940, false)]
    [TestCase("PowerCases", 1940, true)]
    [TestCase("WidePowerCases", 2400, false)]
    [TestCase("WidePowerCases", 2400, true)]
    public void ExactFloatResultsMatchIndependentRationalReference(string file, int count, bool throughJob)
    {
        Assert.AreEqual(Workspace, Directory.GetParent(Application.dataPath).FullName);
        Assert.IsTrue(Application.isBatchMode);
        var data = JArray.Parse(File.ReadAllText(Path.Combine(Workspace, "ModSystemResults/Evidence", file + ".json")));
        Assert.AreEqual(count, data.Count);
        using var storage = new NativeArray<Grid>(data.Count, Allocator.TempJob);
        var values = storage;
        for (int i = 0; i < data.Count; i++)
        {
            var row = data[i];
            var grid = new Grid { Delta = math.asfloat((uint)row["dt"]) };
            foreach (uint value in row["base"].Values<uint>()) grid.Base.Add(math.asfloat(value));
            foreach (uint value in row["fuel"].Values<uint>()) grid.Fuel.Add(math.asfloat(value));
            foreach (uint value in row["loads"].Values<uint>()) grid.Loads.Add(math.asfloat(value));
            if (!throughJob) grid.Calculate();
            values[i] = grid;
        }
        if (throughJob) new Allocate { Grids = values }.Schedule(data.Count, 32).Complete();
        Debug.Log($"Power oracle / {file} {count} job={throughJob} burst enabled={BurstCompiler.IsEnabled}");
        for (int i = 0; i < data.Count; i++)
        {
            var row = data[i];
            Assert.AreEqual((uint)row["start"], math.asuint(values[i].Start), $"grid {i} start");
            Compare(i, "generation", values[i].Generation);
            Compare(i, "allocations", values[i].Allocation);
        }

        void Compare(int i, string key, FixedList128Bytes<float> list)
        {
            var expected = (JArray)data[i][key];
            Assert.AreEqual(expected.Count, list.Length);
            for (int j = 0; j < expected.Count; j++)
                Assert.AreEqual((uint)expected[j], math.asuint(list[j]), $"grid {i} {key} {j}");
        }
    }
}
