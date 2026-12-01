using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.Build.Profile;
using UnityEngine;

internal static class BuildPlayerBenchmark
{
    public static void Development() => Build(BuildOptions.Development);
    public static void Release() => Build(BuildOptions.None);

    private static void Build(BuildOptions options)
    {
        string[] arguments = Environment.GetCommandLineArgs();
        int outputIndex = Array.IndexOf(arguments, "-buildOutput");
        if (outputIndex < 0 || outputIndex + 1 == arguments.Length)
            throw new ArgumentException("Missing -buildOutput");
        string output = arguments[outputIndex + 1];
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
        if (!scenes.SequenceEqual(new[] { "Assets/Scenes/V2 Test Scene.unity" }))
            throw new InvalidOperationException("Unexpected Windows build scenes");
        var profile = AssetDatabase.LoadAssetAtPath<BuildProfile>("Assets/Settings/Build Profiles/Windows.asset");
        if (profile == null)
            throw new InvalidOperationException("Windows build profile missing");
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions
        {
            buildProfile = profile,
            locationPathName = output,
            options = options
        });
        var summary = report.summary;
        Debug.Log($"Benchmark build {summary.options}: {summary.result}, {summary.totalErrors} errors, {summary.totalWarnings} warnings, {summary.totalSize} bytes.");
        if (summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Player build did not succeed");
    }
}
