using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

/// <summary>게시 전 후보에서 분포와 시작 비용을 진단한다. 결과에는 World에 속한 핸들을 남기지 않는다.</summary>
internal sealed class ModInspectionReport
{
    internal uint Seed { get; private set; }
    internal readonly List<string> Issues = new();
    internal readonly List<string> Terrain = new();
    internal readonly List<string> Packs = new();
    internal readonly List<string> Route = new();

    internal static ModInspectionReport Create(EntityManager manager, uint? seed, ContentPackSet saved, bool slotReadable)
    {
        var content = manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        var report = new ModInspectionReport { Seed = seed ?? WorldResourcePreview.CurrentSeed(manager) };
        var samples = WorldResourcePreview.Sample(manager, report.Seed);
        report.Issues.AddRange(content.Warnings);
        if (content.Biomes != null) report.Issues.AddRange(content.Biomes.Warnings);
        if (content.Biomes != null)
        {
            foreach (string key in content.Packs.Keys.Where(k => k.Contains(":biome/")))
            {
                int id = content.Packs.Resolve(key, ContentKindEnum.Biome);
                report.Terrain.Add($"바이옴 / {content.Biomes.DisplayName(id)} / {key}");
            }
        }
        report.ComparePacks(content.Packs, saved, slotReadable);
        report.DescribeTerrain(samples);
        new NewGameProgress(manager, content, samples).Analyze(report);
        return report;
    }

    private void DescribeTerrain(IReadOnlyList<ResourcePreviewRow> samples)
    {
        Terrain.Add("원점 중심 3×3 / 9×9 청크의 생성 셀 수입니다. 넓은 범위는 안쪽을 포함합니다. 셀 수와 매장량은 다릅니다.");
        foreach (var row in samples.OrderBy(r => r.WideCells).ThenBy(r => r.Key, StringComparer.Ordinal))
        {
            string kind = row.IsFluidSource ? "유체원" : "광맥";
            string state = !row.HasGenerationRule ? "원천 정의 없음" : !row.CanGenerate ? "생성 조건 미충족" :
                row.WideCells == 0 ? "9×9 밖 탐색 필요" : row.NearCells == 0 ? "외곽" : "근처";
            string label = $"{kind} / {row.Key} / {state}";
            Terrain.Add($"{label}\n3×3에 {row.NearCells:N0}칸 / 9×9에 {row.WideCells:N0}칸");
            if (row.WideCells == 0)
            {
                Issues.Add(label + (row.HasIntake ? " / 이 범위에는 해당 취수기를 설치할 수 없습니다." : ""));
            }
        }
    }

    private void ComparePacks(ContentPackSet current, ContentPackSet saved, bool slotReadable)
    {
        var installed = current?.Packs ?? Array.Empty<ContentPackSet.Pack>();
        string mismatch = slotReadable ? ContentPackSet.Incompatibility(saved, current) : null;
        string status = !slotReadable ? "비교할 수 있는 저장이 없습니다." :
            mismatch == null ? "저장과 선택한 팩 구성이 일치합니다." : $"저장과 다릅니다.\n{mismatch}";
        Packs.Add($"선택 {installed.Count}개 / 외부 정의 {current?.Keys.Count ?? 0}개\n{status}");
        if (mismatch != null) Issues.Add(status);
        foreach (var pack in saved?.Packs ?? Array.Empty<ContentPackSet.Pack>())
        {
            var found = installed.FirstOrDefault(p => p.Id == pack.Id);
            if (found.Id == null)
            {
                Packs.Add($"누락 / {pack.Id} {pack.Version} / {pack.Digest.Substring(0, 12)}");
            }
            else if (pack.Digest != found.Digest)
            {
                Packs.Add($"변경 / {pack.Id} / 저장 {pack.Version} {pack.Digest.Substring(0, 12)} / " +
                    $"선택 {found.Version} {found.Digest.Substring(0, 12)}");
                Packs.AddRange(ContentPackSet.DescribeFileChanges(pack, found));
            }
        }
        foreach (var item in installed)
        {
            string extra = slotReadable && (saved == null || saved.Packs.All(pack => pack.Id != item.Id)) ? "추가" : "선택";
            Packs.Add($"{extra} / {item.Id} {item.Version} / {item.Digest.Substring(0, 12)}");
        }
    }
}
