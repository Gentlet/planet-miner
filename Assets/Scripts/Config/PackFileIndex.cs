using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;

/// <summary>팩 전체 지문이 다를 때 원인을 설명한다. 저장에서 읽은 이름으로 파일에 접근하지 않는다.</summary>
internal sealed class PackFileIndex
{
    // 외부 정의별 아이콘/자원 타일과 바이옴 바닥 이미지를 합친 저장 전체 상한이다.
    internal const int MaxImages = 2048;
    internal string ManifestDigest { get; }
    internal IReadOnlyDictionary<string, string> Images { get; }

    internal PackFileIndex(string manifestDigest, IEnumerable<KeyValuePair<string, string>> images)
    {
        if (!ContentPackSet.IsDigest(manifestDigest))
        {
            throw new InvalidDataException("manifest.json 지문이 잘못되었습니다.");
        }
        ManifestDigest = manifestDigest;
        var checkedImages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var image in images)
        {
            if (checkedImages.Count >= MaxImages || !PackImageReader.IsImageName(image.Key) ||
                !ContentPackSet.IsDigest(image.Value) || checkedImages.ContainsKey(image.Key))
            {
                throw new InvalidDataException("팩 PNG 목록의 개수, 이름, 중복 또는 지문이 잘못되었습니다.");
            }
            checkedImages.Add(image.Key, image.Value);
        }
        Images = new ReadOnlyDictionary<string, string>(checkedImages);
    }
}
