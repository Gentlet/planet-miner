using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PlanetMiner.Tests
{
    internal sealed class PreviewPackFolder : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp",
            "Preview-" + Guid.NewGuid().ToString("N"));
        internal string Mods => Path.Combine(_root, "Mods");

        internal void Install(string package, Action<JObject> edit = null)
        {
            string folder = Directory.CreateDirectory(Path.Combine(Mods, package)).FullName;
            foreach (string file in Directory.GetFiles(Path.Combine("Examples", "Mods", package)))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
            if (edit == null) return;
            string path = Path.Combine(folder, "manifest.json");
            var manifest = JObject.Parse(File.ReadAllText(path));
            edit(manifest);
            File.WriteAllText(path, manifest.ToString());
        }

        internal static JObject Biome(string key, double weight) => new()
        {
            ["id"] = key,
            ["displayName"] = "회색 사막",
            ["selectionWeight"] = weight,
            ["floorVariants"] = new JArray(new JObject { ["texture"] = "ash.png", ["weight"] = 1 })
        };

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }
}
