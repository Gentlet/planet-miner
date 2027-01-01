using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

public sealed class ModKitParityTests
{
    [Test]
    public void LocalLoaderAgreesWithModKitOnFreshManifests()
    {
        string project = Directory.GetParent(Application.dataPath).FullName;
        string id = Guid.NewGuid().ToString("N");
        string root = Path.Combine(project, "Temp", "ModKit-" + id);
        Assert.IsFalse(Directory.Exists(root));
        try
        {
            PrepareReferences(project, id);
            var references = JObject.Parse(File.ReadAllText(Path.Combine(root, "references.json")));
            foreach (string required in new[] { "combined", "sounding_expansion", "combined_expansion", "condensate", "definitions_512", "definitions_513",
                         "goals_64", "goals_65", "precise", "atlases", "atlas_reused_icon", "solid_outputs_121" })
            {
                Assert.IsNotNull(references[required], required);
            }
            foreach (var example in references.Properties())
            {
                Assert.IsTrue(Regex.IsMatch(example.Name, @"\A[a-z][a-z0-9_]*\z"), example.Name);
                string mods = Path.Combine(root, example.Name, "Mods");
                Assert.IsTrue(Directory.Exists(mods), mods);
                var expected = example.Value;
                var digests = new JObject();
                var keys = new JArray();
                int goalCount = 0;
                try
                {
                    var content = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, mods);
                    Assert.IsTrue((bool)expected["accepted"], example.Name);
                    foreach (var pack in content.Packs.Packs) digests.Add(pack.Id, pack.Digest);
                    keys = JArray.FromObject(content.Packs.Keys);
                    goalCount = content.Goals?.Definitions.Count ?? 0;
                }
                catch (InvalidDataException error)
                {
                    Assert.IsFalse((bool)expected["accepted"], $"{example.Name} / {error.Message}");
                }
                Assert.AreEqual(example.Name != "precise", (bool)expected["certain"], example.Name);
                // 정밀도 경고를 의도한 원문은 두 JSON 판독기의 소수 변환이 다를 수 있다.
                if ((bool)expected["certain"])
                    Assert.IsTrue(JToken.DeepEquals(expected["digests"], digests), $"{example.Name} / digest");
                Assert.IsTrue(JToken.DeepEquals(expected["keys"], keys), $"{example.Name} / keys");
                Assert.AreEqual((int)expected["goalCount"], goalCount, example.Name);
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void PrepareReferences(string project, string id)
    {
        var start = new ProcessStartInfo
        {
            FileName = Application.platform == RuntimePlatform.WindowsEditor ? "python" : "python3",
            Arguments = "-B -X utf8 tests/unity_cases.py editmode " + id,
            WorkingDirectory = Path.Combine(project, "Tools", "ModKit"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120000))
        {
            process.Kill();
            process.WaitForExit();
            Assert.Fail("ModKit 표본 생성 시간 초과");
        }
        Assert.AreEqual(0, process.ExitCode, output.Result + errors.Result);
    }
}
