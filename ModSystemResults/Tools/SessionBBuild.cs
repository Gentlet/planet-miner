#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SessionBBuild
{
    private const string Workspace = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";
    private const string IsolatedProfile = "Assets/SessionBWindows.asset";
    private const string Scene = "Assets/Scenes/V2 Test Scene.unity";

    public static string Build(string run)
    {
        if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
            Path.GetFullPath(Application.dataPath) != Path.Combine(Workspace, "Assets") ||
            Environment.GetEnvironmentVariable("PLANETMINER_PROFILE_ROOT") != Path.Combine(Workspace, @"Library\ModSystemValidation\EditorProfile") ||
            !System.Text.RegularExpressions.Regex.IsMatch(run, @"\APlayer[0-9]{1,2}\z"))
        {
            throw new InvalidOperationException("A dedicated batch editor and a fresh run identifier are required.");
        }
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != Scene || scene.isDirty || EditorSceneManager.sceneCount != 1 ||
            !EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).SequenceEqual(new[] { Scene }))
        {
            throw new InvalidOperationException("A clean saved scene is required.");
        }
        string settings = File.ReadAllText(IsolatedProfile);
        if (!settings.Contains("companyName: SessionB26b713c4") || !settings.Contains("productName: ModProbe18e6af97") ||
            !settings.Contains("MOD_SYSTEM_PROBE") || settings.Contains("companyName: Lee WonHyuck") ||
            settings.Contains("productName: planet miner") || !settings.Contains("m_path: " + Scene))
        {
            throw new InvalidOperationException("Build profile is not isolated.");
        }
        var profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(IsolatedProfile);
        if (profile == null || profile != BuildProfile.GetActiveBuildProfile() ||
            PlayerSettings.companyName != "SessionB26b713c4" || PlayerSettings.productName != "ModProbe18e6af97")
        {
            throw new InvalidOperationException("Activate the isolated Windows profile before building.");
        }
        var current = BuildProfile.GetActiveBuildProfile();
        string dir = Path.Combine(Workspace, @"Builds\SessionB26b713c4", run);
        string record = Path.Combine(Workspace, @"ModSystemResults\Evidence", run + "-Build.json");
        if (Directory.Exists(dir) || File.Exists(record)) throw new IOException("Build already exists.");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, "Probe.exe");
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions
        {
            buildProfile = profile,
            locationPathName = target,
            options = BuildOptions.Development
        });
        if (report == null) throw new InvalidOperationException("No build report. Check the build console.");
        var summary = report.summary;
        string result = JsonConvert.SerializeObject(new
        {
            run,
            target,
            scene = Scene,
            unity = Application.unityVersion,
            settings = IsolatedProfile,
            status = summary.result.ToString(),
            options = summary.options.ToString(),
            platform = summary.platform.ToString(),
            bytes = summary.totalSize,
            errors = summary.totalErrors,
            warnings = summary.totalWarnings,
            seconds = summary.totalTime.TotalSeconds,
            unchangedProfile = current == BuildProfile.GetActiveBuildProfile(),
            messages = report.steps.SelectMany(s => s.messages).Where(m => m.type != LogType.Log)
                .Select(m => new { kind = m.type.ToString(), message = m.content }).Take(30)
        }, Formatting.Indented);
        File.WriteAllText(record, result);
        if (summary.result != BuildResult.Succeeded || current != BuildProfile.GetActiveBuildProfile())
        {
            throw new InvalidOperationException("Build did not finish with the expected active profile.");
        }
        return result;
    }
}
#endif
