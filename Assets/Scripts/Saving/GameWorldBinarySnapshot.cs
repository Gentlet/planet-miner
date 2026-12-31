using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Entities;

/// <summary>완료 틱의 스냅샷을 받아 헤더와 섹션으로 구성된 바이너리 스트림을 읽고 쓴다.</summary>
internal static class GameWorldBinarySnapshot
{
    private const uint Magic = 0x56534d50; // PMSV
    // 추가 보존할 작업이 없으면 팩 유무와 키 종류에 맞는 기존 형식을 유지한다.
    internal const ushort CurrentSchemaVersion = 15;
    internal const ushort PackSchemaVersion = 16;
    // 외부 유체나 바이옴 키가 있으면 이전 Reader가 본문을 손상으로 오인하지 않도록 버전으로 구분한다.
    internal const ushort WorldPackSchemaVersion = 17;
    internal const ushort GoalSchemaVersion = 18;
    // 완공 레시피의 첫 Command와 정거장 반출의 새 회수 사유는 이전 Reader가 해석할 수 없다. 팩과 목표 유무는 본문에서 따로 판정한다.
    internal const ushort PendingWorkSchemaVersion = 19;
    // 다음 출고 순번을 보존할 때는 완공 대기 유무와 관계없이 섹션 9와 10을 함께 기록한다.
    internal const ushort OutputCursorSchemaVersion = 20;
    private const int MaxSectionBytes = 128 * 1024 * 1024;

    private enum Section : byte
    {
        World = 1,
        BuildingsAndItems = 2,
        ResearchAndConstruction = 3,
        Drones = 4,
        Fluids = 5,
        Underground = 6,
        Packs = 7,
        Goals = 8,
        CompletionRecipes = 9,
        OutputCursors = 10
    }

    private static ushort SchemaFor(ContentPackSet packs) => packs == null ? CurrentSchemaVersion :
        packs.HasGoals ? GoalSchemaVersion : packs.HasWorldKeys ? WorldPackSchemaVersion : PackSchemaVersion;

    private static ushort SchemaFor(GameWorldSnapshot snapshot)
    {
        if (snapshot.Buildings.Exists(HasOutputCursor)) return OutputCursorSchemaVersion;
        return HasPendingWork(snapshot) ? PendingWorkSchemaVersion : SchemaFor(snapshot.Packs);
    }

    private static bool HasOutputCursor(SavedBuilding building) =>
        (building.Production?.Crafting?.NextOutputSlot ?? 0) != 0;

    public static void Write(Stream destination, GameWorldSnapshot snapshot, DateTimeOffset savedAt)
    {
        ValidateSnapshot(snapshot);
        using var writer = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        ushort version = SchemaFor(snapshot);
        bool hasPacks = snapshot.Packs != null;
        writer.Write(version);
        writer.Write(savedAt.UtcDateTime.Ticks);
        var archive = new GameSnapshotArchive(writer);
        TransferHeaderVersions(archive, snapshot);
        if (version >= PendingWorkSchemaVersion)
        {
            archive.Value(ref hasPacks);
        }
        if (hasPacks)
        {
            WriteSection(writer, Section.Packs, snapshot, PackFields);
        }
        WriteSection(writer, Section.World, snapshot, GameWorldBinaryLayout.World);
        WriteSection(writer, Section.BuildingsAndItems, snapshot, GameWorldBinaryLayout.BuildingsAndItems);
        WriteSection(writer, Section.ResearchAndConstruction, snapshot, GameWorldBinaryLayout.ResearchAndConstruction);
        WriteSection(writer, Section.Drones, snapshot, DroneFields);
        WriteSection(writer, Section.Fluids, snapshot, GameFluidSave.Transfer);
        WriteSection(writer, Section.Underground, snapshot, GameUndergroundSave.Transfer);
        if (snapshot.Packs?.HasGoals == true)
        {
            WriteSection(writer, Section.Goals, snapshot, GameModGoalSave.Transfer);
        }
        if (version >= PendingWorkSchemaVersion)
        {
            WriteSection(writer, Section.CompletionRecipes, snapshot, GameWorldBinaryLayout.CompletionRecipes);
        }
        if (version == OutputCursorSchemaVersion)
        {
            WriteSection(writer, Section.OutputCursors, snapshot, OutputCursors);
        }
    }

    public static GameWorldSnapshot Read(Stream source, out DateTimeOffset savedAt) => Read(source, out savedAt, out _);

    public static GameWorldSnapshot Read(Stream source, out DateTimeOffset savedAt, out ushort schemaVersion)
    {
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        var snapshot = ReadHeader(reader, out savedAt, out schemaVersion);
        ReadSection(reader, Section.World, snapshot, GameWorldBinaryLayout.World);
        ReadSection(reader, Section.BuildingsAndItems, snapshot, GameWorldBinaryLayout.BuildingsAndItems);
        ReadSection(reader, Section.ResearchAndConstruction, snapshot, GameWorldBinaryLayout.ResearchAndConstruction);
        ReadSection(reader, Section.Drones, snapshot, DroneFields);
        ReadSection(reader, Section.Fluids, snapshot, GameFluidSave.Transfer);
        ReadSection(reader, Section.Underground, snapshot, GameUndergroundSave.Transfer);
        if (snapshot.Packs?.HasGoals == true)
        {
            ReadSection(reader, Section.Goals, snapshot, GameModGoalSave.Transfer);
        }
        if (schemaVersion >= PendingWorkSchemaVersion)
        {
            ReadSection(reader, Section.CompletionRecipes, snapshot, GameWorldBinaryLayout.CompletionRecipes);
        }
        if (schemaVersion == OutputCursorSchemaVersion)
        {
            ReadSection(reader, Section.OutputCursors, snapshot, OutputCursors);
        }
        if (source.ReadByte() != -1)
        {
            throw new InvalidDataException("저장 섹션 뒤에 사용하지 않는 데이터가 있습니다.");
        }
        ValidateSnapshot(snapshot);
        if (schemaVersion != SchemaFor(snapshot))
        {
            throw new InvalidDataException("저장 형식과 완공/정거장 반출 작업 또는 생산품 출고 순번이 일치하지 않습니다.");
        }
        return snapshot;
    }

    internal static ContentPackSet ReadPackSummary(Stream source, out DateTimeOffset savedAt, out ushort schemaVersion)
    {
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        return ReadHeader(reader, out savedAt, out schemaVersion).Packs;
    }

    private static GameWorldSnapshot ReadHeader(BinaryReader reader, out DateTimeOffset savedAt, out ushort schemaVersion)
    {
        if (reader.ReadUInt32() != Magic)
        {
            throw new InvalidDataException("바이너리 스냅샷 식별자가 올바르지 않습니다.");
        }
        ushort version = reader.ReadUInt16();
        if (version >= 1 && version < CurrentSchemaVersion)
        {
            throw new RetiredSaveSchemaException();
        }
        bool hasPackFlag = version is PendingWorkSchemaVersion or OutputCursorSchemaVersion;
        if (version != CurrentSchemaVersion && version != PackSchemaVersion &&
            version != WorldPackSchemaVersion && version != GoalSchemaVersion && !hasPackFlag)
        {
            throw new NotSupportedException("지원하지 않는 바이너리 저장 버전입니다.");
        }
        long utcTicks = reader.ReadInt64();
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
        {
            throw new InvalidDataException("바이너리 저장 시각이 올바르지 않습니다.");
        }
        savedAt = new DateTimeOffset(utcTicks, TimeSpan.Zero);
        // 뒤의 콘텐츠 버전이나 본문이 거부되어도 검증한 헤더 정보는 슬롯 화면에 남긴다.
        schemaVersion = version;
        var snapshot = new GameWorldSnapshot();
        var archive = new GameSnapshotArchive(reader);
        TransferHeaderVersions(archive, snapshot);
        bool hasPacks = version != CurrentSchemaVersion;
        if (hasPackFlag)
        {
            archive.Value(ref hasPacks);
        }
        if (hasPacks)
        {
            ReadSection(reader, Section.Packs, snapshot, PackFields);
            if (!hasPackFlag && SchemaFor(snapshot.Packs) != version)
            {
                throw new NotSupportedException("저장 형식과 팩 콘텐츠 종류가 일치하지 않습니다.");
            }
        }
        return snapshot;
    }

    private static bool HasPendingWork(GameWorldSnapshot snapshot) =>
        snapshot.CompletionRecipes.Count != 0 || snapshot.DroneLogistics.Entities.Exists(row =>
            row.Kind == SavedDroneKindEnum.Task && row.TryGet<DroneLogisticsTask>(out var task) &&
            task.RecoveryReason == DroneRecoveryReasonEnum.StationDemolition);

    // 기존 제작 레코드의 배치를 유지하고 기본값과 다른 순번만 건물 ID로 연결한다.
    private static void OutputCursors(GameSnapshotArchive archive, ref GameWorldSnapshot snapshot)
    {
        if (!archive.Reading)
        {
            var entries = snapshot.Buildings.FindAll(HasOutputCursor);
            int count = entries.Count;
            archive.Value(ref count);
            foreach (var building in entries)
            {
                archive.Value(ref building.Id);
                archive.Value(ref building.Production.Crafting.NextOutputSlot);
            }
            return;
        }

        int remaining = 0;
        archive.Value(ref remaining);
        if (remaining <= 0 || remaining > snapshot.Buildings.Count)
            throw new InvalidDataException("생산품 출고 순번 개수가 유효하지 않습니다.");

        var crafters = new Dictionary<string, SavedCrafting>(StringComparer.Ordinal);
        foreach (var building in snapshot.Buildings)
        {
            if (building.Production?.Crafting != null && !string.IsNullOrWhiteSpace(building.Id))
                crafters.TryAdd(building.Id, building.Production.Crafting);
        }
        while (remaining-- > 0)
        {
            string id = null;
            int next = 0;
            archive.Value(ref id);
            archive.Value(ref next);
            if (string.IsNullOrWhiteSpace(id) || next <= 0 || !crafters.Remove(id, out var crafting))
                throw new InvalidDataException("생산품 출고 순번이나 대상 제작기가 유효하지 않습니다.");
            crafting.NextOutputSlot = next;
        }
    }

    private static void PackFields(GameSnapshotArchive archive, ref GameWorldSnapshot snapshot)
    {
        int count = snapshot.Packs?.Packs.Count ?? 0;
        archive.Value(ref count);
        if (count < 1 || count > ContentPackSet.MaxPacks)
        {
            throw new InvalidDataException("저장 팩 개수 오류");
        }
        var packs = new List<ContentPackSet.Pack>();
        for (int i = 0; i < count; i++)
        {
            var pack = archive.Reading ? default : snapshot.Packs.Packs[i];
            string id = pack.Id;
            string version = pack.Version;
            string digest = pack.Digest;
            archive.Value(ref id);
            archive.Value(ref version);
            archive.Value(ref digest);
            packs.Add(new ContentPackSet.Pack(id, version, digest, "저장"));
        }
        int length = snapshot.Packs?.Keys.Count ?? 0;
        archive.Value(ref length);
        if (length < 1 || length > ContentPackSet.MaxDefinitions)
        {
            throw new InvalidDataException("저장 키 개수 오류");
        }
        var keys = new List<string>();
        for (int i = 0; i < length; i++)
        {
            string key = archive.Reading ? null : snapshot.Packs.Keys[i];
            archive.Value(ref key);
            keys.Add(key);
        }
        if (archive.Reading)
        {
            snapshot.Packs = new ContentPackSet(packs, keys);
        }
    }

    private static void TransferHeaderVersions(GameSnapshotArchive archive, GameWorldSnapshot snapshot)
    {
        string content = GameSaveSlot.ContentVersion;
        int generator = (int)snapshot.GeneratorVersion;
        archive.Value(ref content);
        archive.Value(ref generator);
        var version = (WorldGeneratorVersionEnum)generator;
        if (content != GameSaveSlot.ContentVersion || !WorldGeneratorVersions.IsSupported(version))
        {
            throw new GameSaveVersionMismatchException();
        }
        if (archive.Reading)
        {
            snapshot.GeneratorVersion = version;
        }
    }

    private static void WriteSection(BinaryWriter writer, Section section, GameWorldSnapshot snapshot,
        GameSnapshotArchive.Layout<GameWorldSnapshot> layout)
    {
        using var payload = new MemoryStream();
        using (var payloadWriter = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true))
        {
            layout(new GameSnapshotArchive(payloadWriter) { Packs = snapshot.Packs }, ref snapshot);
        }
        if (payload.Length > MaxSectionBytes)
        {
            throw new InvalidDataException("저장 섹션이 너무 큽니다.");
        }
        writer.Write((byte)section);
        writer.Write((int)payload.Length);
        payload.WriteTo(writer.BaseStream);
    }

    private static void ReadSection(BinaryReader reader, Section expected, GameWorldSnapshot snapshot,
        GameSnapshotArchive.Layout<GameWorldSnapshot> layout)
    {
        if (reader.ReadByte() != (byte)expected)
        {
            throw new InvalidDataException($"필수 저장 섹션이 빠졌거나 순서가 잘못되었습니다. {expected}");
        }
        int length = reader.ReadInt32();
        int limit = expected is Section.Packs or Section.Goals ? 256 * 1024 : MaxSectionBytes;
        if (length <= 0 || length > limit)
        {
            throw new InvalidDataException("저장 섹션의 길이가 잘못되었습니다.");
        }
        Stream source = reader.BaseStream;
        if (source.CanSeek && length > source.Length - source.Position)
        {
            throw new EndOfStreamException();
        }
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
        {
            throw new EndOfStreamException();
        }
        using var payload = new MemoryStream(bytes, writable: false);
        using var payloadReader = new BinaryReader(payload, Encoding.UTF8);
        layout(new GameSnapshotArchive(payloadReader) { Packs = snapshot.Packs }, ref snapshot);
        if (payload.Position != payload.Length)
        {
            throw new InvalidDataException($"저장 섹션의 내용과 길이가 일치하지 않습니다. {expected}");
        }
    }

    private static void DroneFields(GameSnapshotArchive archive, ref GameWorldSnapshot snapshot)
    {
        archive.Record(ref snapshot.DroneLogistics, (GameSnapshotArchive data, ref SavedDroneWorld drones) =>
        {
            data.Maybe(ref drones.NextActionReceipt, TransferSequence);
            data.Maybe(ref drones.NextStationRequest, TransferSequence);
            data.Maybe(ref drones.NextTaskRequest, TransferSequence);
            data.List(ref drones.References, (GameSnapshotArchive item, ref string id) => item.Value(ref id));
            data.List(ref drones.Entities, ReadOrWriteDrone);
        });
    }

    private static void TransferSequence(GameSnapshotArchive archive, ref ulong sequence) => archive.Value(ref sequence);

    private static void ReadOrWriteDrone(GameSnapshotArchive archive, ref SavedDroneEntity entity)
    {
        if (archive.Reading)
        {
            entity = new SavedDroneEntity();
        }
        if (entity == null)
        {
            throw new InvalidDataException("드론 저장 기록이 없습니다.");
        }
        archive.Value(ref entity.Id);
        archive.EnumValue(ref entity.Kind);
        archive.Value(ref entity.Disabled);
        if (entity.Kind == SavedDroneKindEnum.Worker)
        {
            if (archive.Reading)
            {
                entity.Position = new float[3];
            }
            for (int axis = 0; axis < 3; axis++)
            {
                archive.Value(ref entity.Position[axis]);
            }
        }
        GameDroneSaveSchema.Transfer(archive, entity);
    }

    private static void ValidateSnapshot(GameWorldSnapshot snapshot)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }
        if ((snapshot.Packs?.HasGoals == true) != (snapshot.Goals != null))
        {
            throw new InvalidDataException("저장 팩과 목표 진척 정보가 일치하지 않습니다.");
        }
        var drones = snapshot.DroneLogistics;
        if (drones == null)
        {
            throw new InvalidDataException("드론 상태가 없습니다.");
        }
        GameDroneSave.ValidateFileStructure(drones);
        var worldIds = new HashSet<string>(StringComparer.Ordinal);
        var buildings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var building in snapshot.Buildings)
        {
            AddId(worldIds, building?.Id);
            if (building.Production?.Crafting?.NextOutputSlot < 0)
                throw new InvalidDataException("생산품 출고 순번이 음수입니다.");
            buildings.Add(building.Id);
        }
        foreach (var site in snapshot.ConstructionSites)
        {
            AddId(worldIds, site?.Id);
            buildings.Add(site.Id);
        }
        foreach (var item in snapshot.WorldItems)
        {
            AddId(worldIds, item?.Id);
        }

        var knownIds = new HashSet<string>(worldIds, StringComparer.Ordinal);
        foreach (var row in drones.Entities)
        {
            switch (row.Kind)
            {
                case SavedDroneKindEnum.Building:
                    if (!buildings.Contains(row.Id))
                    {
                        throw new InvalidDataException("드론 상태의 건물 기록이 없습니다.");
                    }
                    break;
                case SavedDroneKindEnum.Item:
                    if (!worldIds.Contains(row.Id) || buildings.Contains(row.Id))
                    {
                        throw new InvalidDataException("드론 상태의 아이템 기록이 없습니다.");
                    }
                    break;
                default:
                    AddId(knownIds, row.Id);
                    break;
            }
        }
        var referenceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in drones.References)
        {
            if (string.IsNullOrEmpty(id))
            {
                throw new InvalidDataException("드론 저장 참조가 비어 있습니다.");
            }
            if (!referenceIds.Add(id))
            {
                throw new InvalidDataException("드론 저장 참조가 중복됩니다.");
            }
            if (!knownIds.Contains(id) && !GameDroneSave.IsRemovedReference(id))
            {
                throw new InvalidDataException("드론 상태가 파일에 없는 대상을 참조합니다.");
            }
        }
        var references = new GameSnapshotArchive(reference =>
        {
            GameDroneSave.ReadReferenceId(drones, reference);
            return reference;
        });
        foreach (var row in drones.Entities)
        {
            GameDroneSaveSchema.ValidateReferences(row, references);
        }
    }

    private static void AddId(HashSet<string> ids, string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            throw new InvalidDataException("월드 저장 ID가 비어 있습니다.");
        }
        if (GameDroneSave.IsRemovedReference(id))
        {
            throw new InvalidDataException("월드 저장 ID가 예약 이름을 사용합니다.");
        }
        if (!ids.Add(id))
        {
            throw new InvalidDataException("월드 저장 ID가 중복됩니다.");
        }
    }
}

internal sealed class GameSaveVersionMismatchException : NotSupportedException
{
    public GameSaveVersionMismatchException() : base("지원하지 않는 콘텐츠 또는 월드 생성 버전입니다.") { }
}

internal sealed class RetiredSaveSchemaException : NotSupportedException
{
    public RetiredSaveSchemaException() : base("이전 바이너리 저장 버전입니다.") { }
}
