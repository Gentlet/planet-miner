using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>디코드 전까지만 PNG 원본 바이트를 보관한다. 이후 UI와 렌더러는 같은 World의 텍스처를 쓴다.</summary>
internal sealed class PackImage
{
    internal readonly string Path;
    internal byte[] Bytes { get; private set; } // 디코드 후 null
    internal readonly int Width;
    internal readonly int Height;
    internal readonly string Digest;

    internal void ReleaseEncodedData() => Bytes = null;

    internal PackImage(string path, byte[] bytes, int width, int height)
    {
        Path = path;
        Bytes = bytes;
        Width = width;
        Height = height;
        Digest = PackImageReader.Digest(bytes);
    }
}

/// <summary>World 한 개가 읽는 이미지의 압축 전후 총량을 제한하고, 동일한 팩 파일은 한 번만 읽는다.</summary>
internal sealed class PackImageReader
{
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private const int MaxDimension = 2048;
    private const int MaxBytes = 32 * 1024 * 1024;
    private const int MaxPixels = 16 * 1024 * 1024;
    private int _bytes;
    private int _pixels;
    private readonly Dictionary<string, PackImage> _images = new(StringComparer.Ordinal);

    internal static string Digest(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    // 호환 판정은 선언 순서와 반복 참조까지 포함한다. 파일별 진단은 같은 원본을 한 번만 기록한다.
    internal string Fingerprint(string folder, JObject manifest, out PackFileIndex files)
    {
        string json = manifest.ToString(Formatting.None);
        var source = new StringBuilder(json);
        var images = new Dictionary<string, string>(StringComparer.Ordinal);

        void AppendTexture(JToken token)
        {
            if (token == null)
            {
                return;
            }
            PackImage image;
            try
            {
                image = Read(folder, token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new InvalidDataException($"{PackFields.Location(token)} / {error.Message}", error);
            }
            source.Append('\n').Append(image.Digest);
            images[(string)token] = image.Digest;
        }

        foreach (string table in new[] { "items", "buildings", "fluids" })
        {
            if (manifest[table] is not JArray entries)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                if (entry is not JObject row)
                {
                    continue;
                }
                AppendTexture(row["texture"]);
                if (table == "items" && row["deposit"] is JObject deposit)
                {
                    AppendTexture(deposit["texture"]);
                }
                if (table == "fluids" && row["source"] is JObject fluidSource)
                {
                    AppendTexture(fluidSource["texture"]);
                }
            }
        }
        if (manifest["biomes"] is JArray biomes)
        {
            foreach (var biome in biomes)
            {
                if (biome is not JObject row || row["floorVariants"] is not JArray variants) continue;
                foreach (var variant in variants)
                {
                    if (variant is JObject tile)
                    {
                        AppendTexture(tile["texture"]);
                    }
                }
            }
        }
        string manifestDigest = Digest(Encoding.UTF8.GetBytes(json));
        files = new PackFileIndex(manifestDigest, images);
        return images.Count == 0 ? manifestDigest : Digest(Encoding.UTF8.GetBytes(source.ToString()));
    }

    internal PackImage ForDefinition(string manifest, JObject row)
    {
        return row["texture"] == null ? null : Read(Path.GetDirectoryName(manifest), row["texture"]);
    }

    internal static bool IsImageName(string name) => Regex.IsMatch(name ?? "", @"\A[a-zA-Z0-9_-]{1,96}\.png\z");

    private PackImage Read(string folder, JToken token)
    {
        // 파일명만 허용해 절대 경로, 상위 경로, 대체 스트림, 폴더 링크를 경유하지 않는다.
        if (token.Type != JTokenType.String || !IsImageName((string)token))
        {
            throw new InvalidDataException("같은 폴더의 PNG 파일명이 필요합니다.");
        }
        string path = Path.Combine(folder, (string)token);
        if (_images.TryGetValue(path, out var existing))
        {
            return existing;
        }
        LocalContentLoader.CheckPath(new FileInfo(path));
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // PNG 서명 8바이트와 IHDR 25바이트, 마지막 IEND 12바이트를 먼저 확보한다.
        if (stream.Length < 45 || stream.Length > MaxFileBytes || _bytes + stream.Length > MaxBytes)
        {
            throw new InvalidDataException($"{path} / PNG 파일 크기 한도를 확인하세요.");
        }

        using var reader = new BinaryReader(stream);
        int length = (int)stream.Length;
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length || BigEndian(bytes, 0) != 0x89504e47u || BigEndian(bytes, 4) != 0x0d0a1a0au ||
            BigEndian(bytes, 8) != 13 || BigEndian(bytes, 12) != 0x49484452u ||
            BigEndian(bytes, length - 8) != 0x49454e44u)
        {
            throw new InvalidDataException($"{path} / 올바른 PNG가 아닙니다.");
        }
        uint width = BigEndian(bytes, 16);
        uint height = BigEndian(bytes, 20);
        if (width == 0 || height == 0 || width > MaxDimension || height > MaxDimension ||
            _pixels + width * height > MaxPixels)
        {
            throw new InvalidDataException($"{path} / PNG 해상도가 허용 범위를 벗어났습니다.");
        }
        _pixels += (int)(width * height);
        _bytes += bytes.Length;
        var image = new PackImage(path, bytes, (int)width, (int)height);
        _images.Add(path, image);
        return image;
    }

    private static uint BigEndian(byte[] bytes, int start) =>
        (uint)bytes[start] << 24 | (uint)bytes[start + 1] << 16 | (uint)bytes[start + 2] << 8 | bytes[start + 3];
}
