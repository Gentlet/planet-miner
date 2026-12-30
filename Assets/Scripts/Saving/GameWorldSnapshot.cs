using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;

internal sealed class GameWorldSnapshot
{
    // 생성 버전은 World 섹션 앞의 헤더에 기록된다.
    internal WorldGeneratorVersionEnum GeneratorVersion = WorldGeneratorVersions.Current;
    internal ContentPackSet Packs;
    internal Dictionary<string, SavedModGoal> Goals;
    public SavedWorld World = new();
    public List<SavedBuilding> Buildings = new();
    public List<SavedWorldItem> WorldItems = new();
    public SavedResearch Research;
    public List<SavedConstructionSite> ConstructionSites = new();
    public List<SavedCompletionRecipe> CompletionRecipes = new();
    public SavedDroneWorld DroneLogistics;
    public SavedFluidWorld Fluids;
    public List<SavedUndergroundPair> Underground = new();

    // 캡처와 복원은 비활성 설비까지 같은 방향/크기 규칙으로 검사한다. 충돌한 후보는 쓰기 전에 폐기한다.
    internal static void AddFootprint(HashSet<int2> occupied, int2 origin, in BuildingConfigElement config,
        DirectionEnum direction)
    {
        if (direction < DirectionEnum.Up || direction >= DirectionEnum.Count)
            throw new InvalidDataException("건물 방향이 유효하지 않습니다.");
        int2 size = config.UsesDirection
            ? BuildingFootprintUtility.GetEffectiveSize(config.Footprint, direction)
            : config.Footprint;
        if ((long)origin.x + size.x - 1 > int.MaxValue || (long)origin.y + size.y - 1 > int.MaxValue)
        {
            throw new InvalidDataException("건물 위치가 격자 범위를 벗어납니다.");
        }
        for (int y = 0; y < size.y; y++)
        {
            for (int x = 0; x < size.x; x++)
            {
                var cell = origin + new int2(x, y);
                if (!occupied.Add(cell))
                    throw new InvalidDataException($"저장 데이터에 위치가 겹치는 건물이 있습니다. ({cell.x}, {cell.y})");
            }
        }
    }

    internal static void ValidateBeltSpacing(SavedBeltPathCells beltCells, List<SavedWorldItem> items)
    {
        var byCell = new Dictionary<int2, List<SavedWorldItem>>();
        foreach (var item in items)
        {
            if (item == null)
            {
                throw new InvalidDataException("월드 아이템 기록이 비어 있습니다.");
            }
            if (!item.BeltProgress.HasValue)
            {
                continue;
            }
            int2 cell = ReadCell(item.Cell);
            float progress = item.BeltProgress.Value;
            if (!beltCells.Belts.TryGetValue(cell, out var exit) || !float.IsFinite(progress) || progress < 0f || progress > 1f)
            {
                throw new InvalidDataException("벨트 아이템의 위치나 진행도가 유효하지 않습니다.");
            }
            if (progress < 0.5f && item.Direction.HasValue && BeltPathUtility.IsHeadOn(item.Direction.Value, exit))
            {
                throw new InvalidDataException("벨트 아이템의 진입 방향이 유효하지 않습니다.");
            }
            if (!byCell.TryGetValue(cell, out var entries))
            {
                entries = new List<SavedWorldItem>(GameConstants.MaxItemsPerBeltTile);
                byCell.Add(cell, entries);
            }
            entries.Add(item);
        }

        foreach (var queue in byCell.Values)
        {
            if (queue.Count > GameConstants.MaxItemsPerBeltTile)
            {
                throw new InvalidDataException("벨트 한 칸의 아이템 수가 한도를 넘었습니다.");
            }
            queue.Sort((a, b) => a.BeltProgress.Value.CompareTo(b.BeltProgress.Value));
            for (int i = 1; i < queue.Count; i++)
            {
                if (queue[i].BeltProgress.Value - queue[i - 1].BeltProgress.Value < GameConstants.ItemSpacing - GameConstants.AlignmentEpsilon)
                {
                    throw new InvalidDataException("같은 벨트 칸의 아이템 간격이 유효하지 않습니다.");
                }
            }
        }

        foreach (var (cell, queue) in byCell)
        {
            DirectionEnum direction = beltCells.Belts[cell];
            int2 next = cell + direction.ToInt2();
            if (!byCell.TryGetValue(next, out var ahead))
            {
                continue;
            }
            float front = queue[queue.Count - 1].BeltProgress.Value;
            if (BeltPathUtility.IsHeadOn(direction, beltCells.Belts[next]))
            {
                if (!BeltPathUtility.HasHeadOnSpacing(front, ahead[ahead.Count - 1].BeltProgress.Value))
                {
                    throw new InvalidDataException("대면 벨트의 표면 아이템 간격이 유효하지 않습니다.");
                }
                continue;
            }

            // 정지한 지하 출구도 표면 실물을 보유하므로 실제 진입 면의 간격을 검사한다.
            if (!beltCells.IsInactiveExit(cell) && (!beltCells.HasSurfaceBoundary(cell, next) ||
                BeltPathUtility.GetEntryDirection(next, beltCells.Belts[next], beltCells) != direction))
            {
                continue;
            }
            var first = ahead.Find(item => item.BeltProgress.Value >= 0.5f ||
                beltCells.ResolveEntryDirection(next, item.Direction) == direction);
            if (first != null && !BeltEntryUtility.HasBoundarySpacing(front, first.BeltProgress.Value))
            {
                throw new InvalidDataException("인접 벨트 칸의 아이템 간격이 유효하지 않습니다.");
            }
        }
    }

    public static int[] WriteCell(int2 cell) => new[] { cell.x, cell.y };

    public static int2 ReadCell(int[] coordinates)
    {
        if (coordinates == null)
        {
            throw new InvalidDataException("저장 좌표가 없습니다.");
        }
        if (coordinates.Length != 2)
        {
            throw new InvalidDataException("저장 좌표는 두 축이 필요합니다.");
        }
        return new int2(coordinates[0], coordinates[1]);
    }
}

internal sealed class SavedWorld
{
    public uint Seed;
    public List<int[]> GeneratedChunks = new();
    public List<int[]> PendingChunks = new();
    public List<SavedResourceNode> ResourceNodes = new();
    public string MainFacilityId;
    public ulong PlacementTick;
    public ulong NextPlacementReceipt;
    public ulong NextDroneTaskSequence;
}

internal sealed class SavedResourceNode
{
    public int[] Cell;
    public int ItemId;
    public int RemainingAmount;
}

internal sealed class SavedBuilding
{
    public string Id;
    public int BuildingTypeId;
    public int[] Origin;
    public DirectionEnum Direction;
    public SavedPlacementStamp Stamp;
    public bool Disabled;
    public SavedStorage Storage;
    public SavedRouting Routing;
    public SavedProduction Production;
}

internal struct SavedCompletionRecipe
{
    public string BuildingId;
    public int RecipeId;
}

internal sealed class SavedPlacementStamp
{
    public ulong Tick;
    public ulong Receipt;
    public uint Order;
}

internal class SavedStorageFilter
{
    public StorageFilterMode FilterMode;
    public List<int> FilterItemIds = new();
}

internal sealed class SavedStorage : SavedStorageFilter
{
    public List<SavedStorageSlot> Slots = new();
}

internal sealed class SavedStorageSlot
{
    public int Slot;
    public int ItemId;
    public int Quantity;
}

internal sealed class SavedRouting
{
    public string BeltId;
    public DirectionEnum ForwardDirection;
    public byte Cursor;
}

internal sealed class SavedWorldItem
{
    public string Id;
    public int[] Cell;
    public int ItemId;
    public float? BeltProgress;
    public DirectionEnum? Direction;
}
