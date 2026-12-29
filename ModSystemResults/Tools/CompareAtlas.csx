var home = System.IO.Directory.GetParent(UnityEngine.Application.dataPath).FullName;
if (home != @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod") throw new System.Exception("wrong project");
var results = new System.Collections.Generic.List<object>();
var output = System.IO.Path.Combine(home,"ModSystemResults","Evidence","TileStudio","Exports");
var original = System.IO.Path.Combine(home,"ModSystemResults","Release","sounding");
foreach (string key in new [] { "amber", "quartz", "brine", "shale" })
{
    string file = key + "_seam.png";
    var a = new UnityEngine.Texture2D(2, 2, UnityEngine.TextureFormat.RGBA32, false);
    var b = new UnityEngine.Texture2D(2, 2, UnityEngine.TextureFormat.RGBA32, false);
    try
    {
        var data = System.IO.File.ReadAllBytes(System.IO.Path.Combine(output, file));
        var prior = System.IO.File.ReadAllBytes(System.IO.Path.Combine(original, file));
        if (!UnityEngine.ImageConversion.LoadImage(a, data) || !UnityEngine.ImageConversion.LoadImage(b, prior) ||
            a.width != 1024 || a.height != 1024 || b.width != 1024 || b.height != 1024)
            throw new System.Exception(file);
        var left = a.GetPixels32();
        var right = b.GetPixels32();
        int different = 0;
        for (int i = 0; i < left.Length; ++i)
        {
            if (left[i].r != right[i].r || left[i].g != right[i].g ||
                left[i].b != right[i].b || left[i].a != right[i].a) ++different;
        }
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            results.Add(new {file, width = a.width, height = a.height, pixels = left.Length, different,
                browser = System.BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant(),
                release = System.BitConverter.ToString(sha.ComputeHash(prior)).Replace("-","").ToLowerInvariant() });
        }
    }
    finally
    {
        UnityEngine.Object.DestroyImmediate(a);
        UnityEngine.Object.DestroyImmediate(b);
    }
}
return new { project = home, unity = UnityEngine.Application.unityVersion, results };
