using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

/// <summary>압축 길이와 헤더/압축 본문의 해시를 확인한 뒤 바이너리 스키마에 전달한다.</summary>
internal static class GameSaveContainer
{
    private const uint Magic = 0x5a474d50; // PMGZ
    private const ushort OriginalVersion = 1;
    private const ushort PackFileVersion = 2;
    private const int HashLength = 32;
    private const int HashOffset = sizeof(uint) + sizeof(ushort) + sizeof(long);
    private const int HeaderSize = HashOffset + HashLength;
    // 본문 각 섹션의 길이 검사와 별도로 압축 파일 전체의 크기를 제한한다.
    private const long MaxCompressedBytes = 520L * 1024 * 1024;

    public static void Write(Stream file, GameWorldSnapshot snapshot, DateTimeOffset savedAt)
    {
        // 기본 게임과 파일별 지문이 없는 이전 스냅샷은 원래 컨테이너 형식을 유지한다.
        bool includeFiles = snapshot.Packs?.Packs.All(pack => pack.Files != null) == true;
        if (snapshot.Packs?.HasGoals == true && !includeFiles)
        {
            throw new InvalidDataException("목표 저장에 필요한 팩 파일별 지문이 없습니다.");
        }
        file.Position = HeaderSize;
        using (var compressed = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: true))
        {
            if (includeFiles)
            {
                GamePackFileArchive.Write(compressed, snapshot.Packs);
            }
            GameWorldBinarySnapshot.Write(compressed, snapshot, savedAt);
        }
        long length = file.Length - HeaderSize;
        file.Position = 0;
        using var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(includeFiles ? PackFileVersion : OriginalVersion);
        writer.Write(length);
        byte[] checksum = HashContent(file);
        file.Position = HashOffset;
        writer.Write(checksum);
    }

    public static GameWorldSnapshot Read(Stream file, out DateTimeOffset savedAt, out string identity, out ushort schemaVersion)
    {
        using var compressed = OpenPayload(file, out identity, out ushort version);
        var files = version == PackFileVersion ? GamePackFileArchive.Read(compressed) : null;
        var snapshot = GameWorldBinarySnapshot.Read(compressed, out savedAt, out schemaVersion);
        snapshot.Packs = AttachFiles(snapshot.Packs, files);
        return snapshot;
    }

    // 동일한 슬롯을 불러오는 마지막 확인에서는 전체 압축 바이트만 다시 검증한다.
    internal static bool Matches(Stream file, string expected)
    {
        using var payload = OpenPayload(file, out var identity, out _);
        return identity == expected;
    }

    // 목록에서 압축 바이트 전체의 해시는 확인하지만 월드 섹션은 읽지 않는다.
    // 복원 또는 덮어쓰기에 쓸 수 있는 파일 식별자와 성공 상태는 전체 Reader만 발급한다.
    internal static GameWorldReadResult ReadSummary(Stream file) => ReadSummary(file, out _, out _);

    // 팩 검증이 실패할 때도 삭제 확인에는 이미 검증한 헤더의 시각을 표시할 수 있다.
    internal static GameWorldReadResult ReadSummary(Stream file, out DateTimeOffset savedAt, out ushort schema)
    {
        using var compressed = OpenPayload(file, out _, out ushort version);
        var files = version == PackFileVersion ? GamePackFileArchive.Read(compressed) : null;
        var packs = GameWorldBinarySnapshot.ReadPackSummary(compressed, out savedAt, out schema);
        return new GameWorldReadResult(GameSaveStatusEnum.HeaderOnly, savedAt: savedAt, schemaVersion: schema,
            packs: AttachFiles(packs, files));
    }

    private static GZipStream OpenPayload(Stream file, out string identity, out ushort version)
    {
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic)
        {
            throw new InvalidDataException("저장 파일 식별자가 올바르지 않습니다.");
        }
        version = reader.ReadUInt16();
        long length = reader.ReadInt64();
        if (length <= 0 || length > MaxCompressedBytes || length != file.Length - HeaderSize)
        {
            throw new InvalidDataException("압축 저장 길이가 올바르지 않습니다.");
        }
        byte[] expected = reader.ReadBytes(HashLength);
        byte[] actual = HashContent(file);
        if (!expected.AsSpan().SequenceEqual(actual))
        {
            throw new InvalidDataException("압축 저장 바이트가 손상되었습니다.");
        }
        if (version != OriginalVersion && version != PackFileVersion)
        {
            throw new NotSupportedException("지원하지 않는 압축 저장 버전입니다.");
        }
        file.Position = HeaderSize;
        identity = Convert.ToBase64String(actual);
        return new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
    }

    private static ContentPackSet AttachFiles(ContentPackSet packs, ContentPackSet.Pack[] files)
    {
        if (files != null)
        {
            return GamePackFileArchive.Attach(packs, files);
        }
        if (packs?.HasGoals == true)
        {
            throw new NotSupportedException("목표 저장의 컨테이너 형식이 일치하지 않습니다.");
        }
        return packs;
    }

    // 이후 컨테이너 버전도 이 헤더 검증 방식으로 손상과 미지원 버전을 구분할 수 있게 한다.
    private static byte[] HashContent(Stream file)
    {
        file.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        hash.AppendData(reader.ReadBytes(HashOffset));
        file.Position = HeaderSize;
        var buffer = new byte[8192];
        int count;
        while ((count = file.Read(buffer, 0, buffer.Length)) != 0)
        {
            hash.AppendData(buffer, 0, count);
        }
        return hash.GetHashAndReset();
    }
}
