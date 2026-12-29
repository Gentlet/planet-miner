using System;
using System.IO;
using System.Text;

/// <summary>같은 프로필의 선택 초안끼리 덮어쓰지 않도록 열 때 읽은 원본을 게시 직전까지 보관한다.</summary>
internal sealed class ModPreferenceFile
{
    private const int MaxBytes = 1024 * 1024;
    private readonly string _path;
    private byte[] _original;

    internal ModPreferenceFile(string path)
    {
        _path = path;
        _original = Read(path);
    }

    // 형식이 깨진 파일도 원본을 대조할 수 있다. 빈 파일은 파일이 없을 때와 구분한다.
    internal string Text
    {
        get
        {
            if (_original == null) return null;
            // 잘못된 바이트를 대체 문자로 읽으면 비활성화한 폴더와 다른 이름이 되어 팩이 다시 켜진다.
            using var reader = new StreamReader(new MemoryStream(_original), Encoding.UTF8, true);
            reader.Peek();
            var encoding = Encoding.GetEncoding(reader.CurrentEncoding.CodePage,
                EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var prefix = encoding.GetPreamble();
            int offset = _original.AsSpan().StartsWith(prefix) ? prefix.Length : 0;
            try
            {
                return encoding.GetString(_original, offset, _original.Length - offset);
            }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException("모드 선택 파일의 문자 인코딩이 잘못되었습니다.", error);
            }
        }
    }

    internal void Save(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        CheckSize(bytes.Length);
        string lockPath = _path + ".lock";
        CheckFile(lockPath);
        using var writer = File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (_original != null && _original.AsSpan().SequenceEqual(bytes))
        {
            CheckOriginal();
            return;
        }

        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(bytes, 0, bytes.Length);
                file.Flush(flushToDisk: true);
            }
            Publish(temp, bytes);
            created = false;
            _original = bytes;
        }
        finally
        {
            if (created && CheckFile(temp)) File.Delete(temp);
        }
    }

    private void Publish(string temp, byte[] bytes)
    {
        CheckOriginal();
        if (_original == null)
        {
            File.Move(temp, _path);
            return;
        }

        try
        {
            File.Replace(temp, _path, null);
        }
        catch (IOException)
        {
            // 일시적인 공유 충돌에 대비해 두 파일이 그대로일 때 한 번 더 시도한다. 원본 삭제로 교체를 흉내 내지 않는다.
            System.Threading.Thread.Yield();
            var pending = Read(temp);
            if (pending == null || !pending.AsSpan().SequenceEqual(bytes)) throw;
            CheckOriginal();
            File.Replace(temp, _path, null);
        }
    }

    private void CheckOriginal()
    {
        var current = Read(_path);
        if ((current == null) != (_original == null) || !current.AsSpan().SequenceEqual(_original))
        {
            throw new InvalidDataException("모드 선택 파일이 변경되었습니다. 새로고침 후 다시 선택하세요.");
        }
    }

    private static byte[] Read(string path)
    {
        if (!CheckFile(path)) return null;
        // 슬롯 조회 작업이 먼저 읽고 있어도 교체를 막지 않는다. 열린 핸들은 그 시점의 단일 파일을 읽는다.
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long length = stream.Length;
        CheckSize(length);
        using var reader = new BinaryReader(stream);
        var bytes = reader.ReadBytes((int)length);
        if (bytes.Length != length || length != stream.Length)
        {
            throw new InvalidDataException("모드 선택 파일을 끝까지 읽지 못했습니다.");
        }
        return bytes;
    }

    private static void CheckSize(long length)
    {
        if (length > MaxBytes)
        {
            throw new InvalidDataException("모드 선택 파일의 크기가 너무 큽니다.");
        }
    }

    private static bool CheckFile(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            throw new InvalidDataException($"모드 선택 경로에 일반 파일이 필요합니다. {path}");
        }
        return true;
    }
}
