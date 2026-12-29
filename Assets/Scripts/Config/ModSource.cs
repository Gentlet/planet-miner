using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static PackFields;

/// <summary>로컬 모드의 설치 경로. 폴더 이름은 목록 표시와 사용 여부 저장에 쓰고 콘텐츠는 매니페스트의 키로 식별한다.</summary>
internal sealed class ModSource
{
    internal readonly string SourceId;
    internal readonly string Folder;
    internal string Label => Path.GetFileName(Folder);
    internal string TranslationCode;

    private ModSource(string folder)
    {
        Folder = folder;
        SourceId = "local:" + Label;
    }

    internal static IEnumerable<ModSource> Local(string directory)
    {
        if (directory == null)
        {
            return Array.Empty<ModSource>();
        }
        var root = new DirectoryInfo(directory);
        try
        {
            LocalContentLoader.CheckPath(root);
        }
        catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException)
        {
            return Array.Empty<ModSource>();
        }
        // 비활성 폴더가 있어도 시작 시 현재 선택만 검증한다.
        return root.EnumerateDirectories().Select(folder => new ModSource(folder.FullName));
    }

    internal PackManifest Read(PackImageReader images, bool readImages = true)
    {
        var file = new FileInfo(Path.Combine(Folder, "manifest.json"));
        try
        {
            LocalContentLoader.CheckPath(new DirectoryInfo(Folder));
            LocalContentLoader.CheckPath(file);
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > PackManifest.MaxBytes)
            {
                throw new InvalidDataException("manifest.json 크기 제한 초과");
            }
            using var text = new StreamReader(stream, new UTF8Encoding(true, true), false);
            using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 12 };
            var root = JObject.Load(reader, new JsonLoadSettings
            {
                LineInfoHandling = LineInfoHandling.Load,
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (reader.Read())
            {
                throw new InvalidDataException("팩 뒤에 추가 데이터가 있습니다.");
            }
            PackFileIndex files = null;
            string digest = readImages ? images.Fingerprint(Folder, root, out files) : null;
            return new PackManifest(file.FullName, root, digest, files, TranslationCode);
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{file.FullName} / {error.Message}", error);
        }
    }
}

internal sealed class PackManifest
{
    internal const int MaxBytes = 256 * 1024;
    internal readonly string File;
    internal readonly JObject Data;
    internal readonly string Id;
    internal readonly string Version;
    internal readonly string Title;
    internal readonly string Description;
    internal readonly string Digest;
    internal readonly PackFileIndex Files;
    internal readonly Dictionary<string, string> Dependencies = new(StringComparer.Ordinal);

    internal PackManifest(string file, JObject data, string digest, PackFileIndex files, string translationCode = null)
    {
        RequireFields(data, "format", "id", "version", "recipes?", "researches?", "items?", "buildings?",
            "fluids?", "biomes?", "title?", "description?", "dependencies?", "translations?", "goals?");
        // 유체/바이옴/목표 팩은 생산 표를 생략할 수 있다. 기존 생산 팩은 두 표를 함께 선언한다.
        if ((data["fluids"] == null && data["biomes"] == null && data["goals"] == null) ||
            data["recipes"] != null || data["researches"] != null)
        {
            ArrayField(data, "recipes");
            ArrayField(data, "researches");
        }
        if (Integer(data["format"]) != 1)
        {
            throw new InvalidDataException($"{Location(data["format"])} / 지원하지 않는 format");
        }
        File = file;
        Data = data;
        Id = RequireString(data["id"]);
        Version = RequireString(data["version"]);
        ContentPackSet.ValidateIdentity(Id, Version, Location(data["id"]), Location(data["version"]));
        Digest = digest;
        Files = files;
        // 전체 원문과 이미지 지문을 확정한 뒤 이번 읽기에서만 소유하는 JSON의 표시 필드를 고른다.
        ModLocalization.Apply(data, Id, translationCode);
        Title = data["title"] == null ? Id : Label(data["title"], 120);
        Description = data["description"] == null ? "" : Label(data["description"], 500);
        if (data["dependencies"] == null)
        {
            return;
        }
        foreach (var entry in ArrayField(data, "dependencies"))
        {
            JObject required = ObjectValue(entry);
            RequireFields(required, "id", "version");
            string dependency = RequireString(required["id"]);
            string version = RequireString(required["version"]);
            ContentPackSet.ValidateIdentity(dependency, version, Location(required["id"]), Location(required["version"]));
            if (dependency == Id || !Dependencies.TryAdd(dependency, version))
            {
                throw new InvalidDataException($"{Location(required["id"])} / 자기 참조 또는 중복 의존성 {dependency}");
            }
        }
    }

    internal static void ValidateDependencies(IReadOnlyDictionary<string, PackManifest> packs)
    {
        var done = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new List<string>();
        foreach (var pack in packs.Values)
        {
            Visit(pack);
        }

        void Visit(PackManifest pack)
        {
            if (done.Contains(pack.Id))
            {
                return;
            }
            visiting.Add(pack.Id);
            foreach (var requirement in pack.Dependencies)
            {
                var entry = pack.Data["dependencies"].First(token => (string)token["id"] == requirement.Key);
                if (!packs.TryGetValue(requirement.Key, out var dependency))
                {
                    throw new InvalidDataException($"{pack.File} / {Location(entry["id"])} / {pack.Id}에 필요한 팩 / {requirement.Key} {requirement.Value}");
                }
                if (dependency.Version != requirement.Value)
                {
                    throw new InvalidDataException($"{pack.File} / {Location(entry["version"])} / {pack.Id}에 필요한 팩 / {requirement.Key} {requirement.Value} / 선택한 버전 {dependency.Version}");
                }
                int start = visiting.IndexOf(requirement.Key);
                if (start >= 0)
                {
                    string cycle = string.Join(" → ", visiting.Skip(start).Append(requirement.Key));
                    throw new InvalidDataException($"{pack.File} / {Location(entry["id"])} / 순환 의존성 / {cycle}");
                }
                Visit(dependency);
            }
            visiting.RemoveAt(visiting.Count - 1);
            done.Add(pack.Id);
        }
    }
}
