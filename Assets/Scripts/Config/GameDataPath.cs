using System;
using System.IO;
using UnityEngine;

/// <summary>프로세스 전용 프로필을 지정하면 시작 월드, 후보 월드, 설정, 슬롯이 같은 루트를 사용한다.</summary>
internal static class GameDataPath
{
    private static readonly string Profile = Environment.GetEnvironmentVariable("PLANETMINER_PROFILE_ROOT");

    internal static bool IsIsolated => Profile != null;
    internal static string Root => IsIsolated ? CheckProfile(Profile) : Application.persistentDataPath;

    // 잘못된 프로필을 지정했을 때 일반 프로필로 되돌아가 쓰지 않는다.
    internal static string CheckProfile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidDataException("PLANETMINER_PROFILE_ROOT에 기존 폴더의 절대 경로를 지정하세요.");
        }
        var folder = new DirectoryInfo(path);
        if (!folder.Exists || folder.Parent == null)
        {
            throw new InvalidDataException($"프로필 폴더를 찾을 수 없습니다. {folder.FullName}");
        }
        // 링크가 중간 디렉터리에 있으면 일반 저장 폴더와 같은 곳을 가리킬 수 있다.
        for (var parent = folder; parent != null; parent = parent.Parent)
        {
            if ((File.GetAttributes(parent.FullName) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException($"격리 프로필 경로에 링크를 사용할 수 없습니다. {parent.FullName}");
            }
        }
        return folder.FullName;
    }

    internal static string ReadControls()
    {
        var file = new FileInfo(Path.Combine(Root, "controls.json"));
        if (!file.Exists)
        {
            return null;
        }
        LocalContentLoader.CheckPath(file);
        if (file.Length > 1024 * 1024)
        {
            throw new InvalidDataException("조작 설정 파일의 크기가 너무 큽니다.");
        }
        return File.ReadAllText(file.FullName);
    }

    internal static void SaveControls(string json)
    {
        string path = Path.Combine(Root, "controls.json");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            {
                writer.Write(json);
            }
            if (File.Exists(path))
            {
                LocalContentLoader.CheckPath(new FileInfo(path));
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
