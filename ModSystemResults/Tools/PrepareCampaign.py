"""Prepare only the verification fixture in Tools. Unity imports a temporary copy during the test."""
from pathlib import Path

root = Path(__file__).resolve().parents[1]
source = (root.parent / "Sounding/Tools/SoundingPackTests.cs").read_text(encoding="utf8")


def edit(needle, replacement):
    global source
    if source.count(needle) != 1:
        raise RuntimeError(needle)
    source = source.replace(needle, replacement)


edit("class SoundingPackTests", "class ExpandedCampaignTests")
edit("return BuildingToolWorld.Preview(manager, new[] { proposal }, new List<BuildingToolPreviewItem>());",
     """if (!BuildingToolWorld.Preview(manager, new[] { proposal }, new List<BuildingToolPreviewItem>())) return false;
        // 채취량 제한으로 멈춘 시험용 설비도 저장하면 점유 칸을 차지한다.
        using var disabled = manager.CreateEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<BuildingFootprint>(), ComponentType.ReadOnly<GridPosition>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var occupied = disabled.ToEntityArray(Allocator.Temp);
        foreach (var entity in occupied)
        {
            var origin = manager.GetComponentData<GridPosition>(entity).Value;
            var footprint = manager.GetComponentData<BuildingFootprint>(entity).Size;
            if (math.all(cell < origin + footprint) && math.all(origin < cell + size)) return false;
        }
        return true;""")
edit('"Library", "SoundingTests",', '"Library", "ModSystemValidation", "Campaigns",')
edit('CopyPack(Path.Combine(project, "Sounding", "Evidence", "Unpacked", "Mods", "sounding"), _folder);',
     '''string final = Path.Combine(project, "ModSystemResults", "Evidence", "Unpacked", "Mods", "sounding");
        string trial = Path.Combine(project, "Library", "ModSystemValidation", "Trial", "Unpacked", "Mods", "sounding");
        Assert.IsTrue(Application.isBatchMode);
        CopyPack(Directory.Exists(final) ? final : trial, _folder);''')
edit('" / id / "', '"$.recipes[15].id"')
edit('"research cycle", "cycle"', '"research cycle", "선행 연구 순환"')
edit('foreach (var ingredient in Rows(row, "ingredients"))\n        {\n            Supply(manager, machine,', '''foreach (var ingredient in Rows(row, "ingredients").Concat(Rows(row, "catalysts")))
        {
            Supply(manager, machine,''')
edit('''if (row["output"] != null)
        {
            var output = row["output"];''', '''foreach (var output in Rows(row, "byproducts").Concat(row["output"] == null ? Array.Empty<JToken>() : new[] { row["output"] }))
        {''')
edit('''Log($"produced {row["id"]} ticks={ticks}");''',
     '''foreach (var catalyst in Rows(row, "catalysts"))
        {
            Assert.AreEqual((int)catalyst["amount"], CountCargoTypeInStorage(manager, machine, Item((string)catalyst["item"])));
        }
        Log($"produced {row["id"]} ticks={ticks}");''')
edit("Assert.AreEqual(17, read.SchemaVersion);", "Assert.AreEqual(18, read.SchemaVersion);")
edit("Assert.AreEqual(rounded.SupplyRatio >= .8f, active);", """Assert.AreEqual(.8f, rounded.StartSupplyRatio);
        Assert.IsTrue(active);""")
edit('if (!stock.ContainsKey(output) && !output.StartsWith("base:", StringComparison.Ordinal)) rows.Add(output, row);',
     'if (row["catalysts"] == null && !stock.ContainsKey(output) && !output.StartsWith("base:", StringComparison.Ordinal)) rows.Add(output, row);')
edit("Build(world, intakeId, cell);", "Build(world, intakeId, cell, DirectionEnum.Right);")
edit("layout[x] == belt ? DirectionEnum.Left : DirectionEnum.Up;",
     "layout[x] == belt ? DirectionEnum.Left : layout[x] == intake ? DirectionEnum.Right : DirectionEnum.Up;")
edit("int2 origin = Around(new int2(-10, 14), 16).First(p =>",
     """int2 Offset(int x) => new int2(x, x == 2 || x == 6 ? 1 : 0);
        int2 origin = Around(new int2(-10, 14), 16).First(p =>""")
edit("p + new int2(b.Key, 0)", "p + Offset(b.Key)")
edit("origin + new int2(part.Key, 0)", "origin + Offset(part.Key)")
edit("yield return CheckSlot(world, machines, beacons);", """SubmitGoals(world, machines);
        yield return CheckSlot(world, machines, beacons);""")
edit("Tick(restored);\n            CheckArray(current, beacons);", """Tick(restored);
            CheckArray(current, beacons);
            CheckGoals(current);""")
edit('Log($"combined keys={_catalog.Packs.Keys.Count}");', '''Log($"combined keys={_catalog.Packs.Keys.Count}");
        var report = ModInspectionReport.Create(world.EntityManager, 24681357, null, false);
        foreach (string line in report.Issues) Log("combined issue / " + line);
        Assert.IsTrue(report.Route.Any(line => line.Contains("sounding:goal/triangle")));''')

extra = (root / "Tools/CampaignChecks.inc").read_text(encoding="utf8")
finite = (root / "Tools/ClosedCampaign.inc").read_text(encoding="utf8")
source = source.rstrip()[:-1] + extra + "\n" + finite + "\n}\n"
(root / "Tools/ExpandedCampaignTests.cs").write_text(source, encoding="utf8", newline="\n")
