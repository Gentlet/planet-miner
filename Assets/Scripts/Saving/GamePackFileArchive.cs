using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/// <summary>PMGZ 2의 압축 본문 앞에 팩별 진단 정보를 둔다. 이름과 지문은 검증된 ASCII 문자열만 허용한다.</summary>
internal static class GamePackFileArchive
{
    private const int DigestLength = 64;

    internal static void Write(Stream stream, ContentPackSet packs)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(checked((byte)packs.Packs.Count));
        int remaining = PackFileIndex.MaxImages;
        foreach (var pack in packs.Packs)
        {
            var files = pack.Files;
            if (files == null || files.Images.Count > remaining)
            {
                throw new InvalidDataException("팩 파일별 지문이 없거나 PNG 개수 한도를 초과했습니다.");
            }
            remaining -= files.Images.Count;
            WriteName(writer, pack.Id);
            WriteName(writer, pack.Version);
            writer.Write(Encoding.ASCII.GetBytes(pack.Digest));
            writer.Write(Encoding.ASCII.GetBytes(files.ManifestDigest));
            writer.Write(checked((ushort)files.Images.Count));
            foreach (var image in files.Images)
            {
                WriteName(writer, image.Key);
                writer.Write(Encoding.ASCII.GetBytes(image.Value));
            }
        }
    }

    internal static ContentPackSet.Pack[] Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        int count = reader.ReadByte();
        if (count < 1 || count > ContentPackSet.MaxPacks)
        {
            throw new InvalidDataException("파일별 지문을 가진 팩 개수가 잘못되었습니다.");
        }
        var records = new ContentPackSet.Pack[count];
        int remaining = PackFileIndex.MaxImages;
        for (int i = 0; i < count; i++)
        {
            string id = ReadName(reader, 48);
            string version = ReadName(reader, 20);
            string digest = ReadAscii(reader, DigestLength);
            string manifest = ReadAscii(reader, DigestLength);
            int imageCount = reader.ReadUInt16();
            if (imageCount > remaining)
            {
                throw new InvalidDataException("팩 PNG 지문 개수가 저장 전체 한도를 초과했습니다.");
            }
            remaining -= imageCount;
            var images = new KeyValuePair<string, string>[imageCount];
            for (int j = 0; j < imageCount; j++)
            {
                string name = ReadName(reader, 100);
                images[j] = new KeyValuePair<string, string>(name, ReadAscii(reader, DigestLength));
            }
            var files = new PackFileIndex(manifest, images);
            records[i] = new ContentPackSet.Pack(id, version, digest, "저장 파일별 지문", files);
        }
        return records;
    }

    // 진단 표가 식별자나 순서를 바꾸지 않도록 PMSV 본문과 대조한 뒤 본문의 키만으로 번호를 재구성한다.
    internal static ContentPackSet Attach(ContentPackSet saved, ContentPackSet.Pack[] records)
    {
        if (saved == null || saved.Packs.Count != records.Length)
        {
            throw new InvalidDataException("파일별 지문과 저장 본문의 팩 개수가 다릅니다.");
        }
        for (int i = 0; i < records.Length; i++)
        {
            var expected = saved.Packs[i];
            var actual = records[i];
            if (expected.Id != actual.Id || expected.Version != actual.Version || expected.Digest != actual.Digest)
            {
                throw new InvalidDataException("파일별 지문과 저장 본문의 팩 구성이 다릅니다.");
            }
        }
        return new ContentPackSet(records, saved.Keys);
    }

    private static void WriteName(BinaryWriter writer, string value)
    {
        writer.Write(checked((byte)value.Length));
        writer.Write(Encoding.ASCII.GetBytes(value));
    }

    private static string ReadName(BinaryReader reader, int maxLength)
    {
        int length = reader.ReadByte();
        if (length < 1 || length > maxLength)
        {
            throw new InvalidDataException("파일별 지문 이름 길이가 잘못되었습니다.");
        }
        return ReadAscii(reader, length);
    }

    private static string ReadAscii(BinaryReader reader, int length)
    {
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
        {
            throw new EndOfStreamException();
        }
        return Encoding.ASCII.GetString(bytes);
    }
}
