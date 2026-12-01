using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;

internal static class ExportProfilerTimeline
{
    private static readonly string[] PhaseNames =
    {
        "SimulationPreparationGroup", "PowerSimulationGroup", "BuildingSimulationGroup",
        "DroneSimulationGroup", "SynchronizationGroup", "GameSimulationGroup"
    };

    private static readonly string[] ScopeNames =
    {
        "WorldInvariantValidationSystem", "BeltSpatialSyncSystem", "BuildingSpatialSyncSystem",
        "ItemSpatialSyncSystem", "ResourceSpatialSyncSystem", "DroneStationSpatialSyncSystem",
        "PowerGridConnectionSyncSystem", "EndCommandEntityCommandBufferSystem",
        "EndPowerEntityCommandBufferSystem", "EndBuildingEntityCommandBufferSystem",
        "EndSimulationEntityCommandBufferSystem", "DroneTaskDecisionSystem", "DroneFlightDecisionSystem",
        "DroneStationAutomationDecisionSystem", "DroneTaskReservationSystem", "DroneTaskLifecycleApplySystem",
        "DroneTaskAssignmentPublishSystem", "PowerSupplyExecutionSystem", "PowerSupplyReservationSystem"
    };

    private static readonly string[] JobNameParts =
    {
        "Spatial", "SpatialIndex", "ClearSpatialMapJob", "Drone", "Power", "Belt",
        "Validate", "FillMapJob", "PopulateMapJob"
    };

    public static void Export()
    {
        string[] args = Environment.GetCommandLineArgs();
        string directory = args[Array.IndexOf(args, "-pm-trace-dir") + 1];
        string[] traces = Directory.GetFiles(directory, "trace-*.raw");
        if (traces.Length == 0) throw new InvalidOperationException("No profiler captures found");
        foreach (string trace in traces)
        {
            ProfilerDriver.LoadProfile(trace, false);
            string output = Path.ChangeExtension(trace, ".timeline.csv");
            using var writer = new StreamWriter(output);
            writer.WriteLine("frame,thread,phase,scope,sample,calls,nanoseconds");
            int availableFrames = 0;
            for (int frame = ProfilerDriver.firstFrameIndex + 2; frame < ProfilerDriver.lastFrameIndex - 1; frame++)
            {
                bool hasMainThread = false;
                for (int thread = 0; ; thread++)
                {
                    using RawFrameDataView data = ProfilerDriver.GetRawFrameDataView(frame, thread);
                    if (!data.valid) break;
                    bool isMainThread = data.threadName == "Main Thread";
                    if (isMainThread) hasMainThread = true;
                    ExportFrame(writer, data, frame, isMainThread);
                }
                if (hasMainThread) availableFrames++;
            }
            if (availableFrames <= 0)
                throw new InvalidOperationException("Profiler timeline did not include any complete frames for " + trace);
            Debug.Log($"Exported {availableFrames} main-thread frames from {trace}");
        }
    }

    private static void ExportFrame(StreamWriter writer, RawFrameDataView data, int frame, bool isMainThread)
    {
        var tags = new Stack<(int end, string phase, string scope)>();
        var rows = new Dictionary<(string phase, string scope, string name), (int calls, ulong ns)>();
        for (int index = 0; index < data.sampleCount; index++)
        {
            while (tags.Count > 0 && tags.Peek().end < index) tags.Pop();
            var parent = tags.Count > 0 ? tags.Peek() : (end: 0, phase: "", scope: "");
            string name = data.GetSampleName(index);
            if (string.IsNullOrEmpty(name)) continue;
            string phase = Match(name, PhaseNames) ?? parent.phase;
            string scope = Match(name, ScopeNames) ?? parent.scope;
            if (phase != parent.phase || scope != parent.scope)
                tags.Push((index + data.GetSampleChildrenCountRecursive(index), phase, scope));

            bool wait = name.Contains("WaitForJobGroup");
            bool phaseOrScope = phase != parent.phase || scope != parent.scope;
            bool workerJob = !isMainThread
                && (name.Contains("Job") || name.Contains("Execute"))
                && JobNameParts.Any(part => name.Contains(part));
            bool relevant = phaseOrScope || (wait && isMainThread) || workerJob;
            if (!relevant) continue;

            var key = (phase, scope, name);
            rows.TryGetValue(key, out var timing);
            rows[key] = (timing.calls + 1, timing.ns + data.GetSampleTimeNs(index));
        }

        foreach (var row in rows)
        {
            writer.WriteLine(string.Join(",",
                frame.ToString(CultureInfo.InvariantCulture), Escape(data.threadName ?? ""), Escape(row.Key.phase),
                Escape(row.Key.scope), Escape(row.Key.name), row.Value.calls.ToString(CultureInfo.InvariantCulture),
                row.Value.ns.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private static string Match(string name, string[] options)
    {
        foreach (string option in options)
            if (name.EndsWith(" " + option, StringComparison.Ordinal) || name == option) return option;
        return null;
    }

    private static string Escape(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
}
