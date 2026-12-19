using System.Globalization;

namespace Plutus.Market;

/// <summary>One row of ItemSupplement.csv seen from one side: the other item, how (<see cref="DropTables.YieldKind"/>), how many, how often.</summary>
public readonly record struct ItemYield(uint OtherItemId, int Kind, int Min, int Max, float? Chance);

/// <summary>A field-operation coffer that can hold an item: FieldOpCoffer.csv's Type ("Hydatos", "OccultPot"…) and ChestType ("Gold").</summary>
public readonly record struct CofferDrop(string Place, string Chest, float? Chance);

/// <summary>
/// Pure (unit tested): the bundled community drop data (LuminaSupplemental, GPL-3.0 — see Data/README.md), ids only.
/// Names come from the game sheets in <see cref="ItemBook"/>. Header, blank and malformed lines are skipped.
/// </summary>
public sealed class DropTables
{
    /// <summary>Every bundled file, as named in Data\ and in the embedded resources.</summary>
    public static readonly string[] Files =
    [
        "SubmarineDrop", "AirshipDrop", "MobDrop", "FateItem", "RetainerVentureItem", "DungeonDrop", "DungeonBossDrop",
        "DungeonBossChest", "DungeonChest", "DungeonChestItem", "FieldOpCoffer", "ItemSupplement",
    ];

    // Item id → ids of the game-sheet rows it comes from.
    public Dictionary<uint, List<uint>> Submarine { get; private init; } = [];   // SubmarineExploration
    public Dictionary<uint, List<uint>> Airship { get; private init; } = [];     // AirshipExplorationPoint
    public Dictionary<uint, List<uint>> Monsters { get; private init; } = [];    // BNpcName
    public Dictionary<uint, List<uint>> Fates { get; private init; } = [];       // Fate
    public Dictionary<uint, List<uint>> Ventures { get; private init; } = [];    // RetainerTaskRandom
    public Dictionary<uint, List<uint>> Duties { get; private init; } = [];      // ContentFinderCondition

    public Dictionary<uint, List<CofferDrop>> FieldCoffers { get; } = [];

    /// <summary>Item → the items it comes out of (desynthesis, reduction, lockboxes, coffers…).</summary>
    public Dictionary<uint, List<ItemYield>> FromItems { get; } = [];

    /// <summary>Source item → what it gives.</summary>
    public Dictionary<uint, List<ItemYield>> Gives { get; } = [];

    /// <param name="read">File name without extension (one of <see cref="Files"/>) → its text; "" when missing.</param>
    public static DropTables Parse(Func<string, string> read)
    {
        var tables = new DropTables
        {
            Submarine = Pairs(read("SubmarineDrop"), 0, 1),
            Airship = Pairs(read("AirshipDrop"), 0, 1),
            Monsters = Pairs(read("MobDrop"), 0, 1),
            Fates = Pairs(read("FateItem"), 0, 1),
            Ventures = Pairs(read("RetainerVentureItem"), 0, 1),
            Duties = Pairs(read("DungeonDrop"), 1, 2),
        };
        Merge(tables.Duties, Pairs(read("DungeonBossDrop"), 3, 1));
        Merge(tables.Duties, Pairs(read("DungeonBossChest"), 1, 2));

        // DungeonChestItem names a chest; DungeonChest says which duty the chest is in.
        var chestDuty = new Dictionary<uint, uint>();
        foreach (var row in Rows(read("DungeonChest"), 3))
            if (U(row[0], out var chest) && U(row[2], out var duty))
                chestDuty[chest] = duty;
        foreach (var row in Rows(read("DungeonChestItem"), 3))
            if (U(row[1], out var item) && item > 0 && U(row[2], out var chest) && chestDuty.TryGetValue(chest, out var duty))
                AddDistinct(tables.Duties, item, duty);

        foreach (var row in Rows(read("FieldOpCoffer"), 3))
            if (U(row[0], out var item) && item > 0 && row[1].Length > 0)
                AddDistinct(tables.FieldCoffers, item, new CofferDrop(row[1], row[2], Chance(row, 5)));

        foreach (var row in Rows(read("ItemSupplement"), 3))
        {
            if (!U(row[0], out var item) || !U(row[1], out var source) || !int.TryParse(row[2], out var kind) || item == 0 || source == 0)
                continue;
            var min = row.Length > 3 && int.TryParse(row[3], out var a) ? a : 0;
            var max = row.Length > 4 && int.TryParse(row[4], out var b) ? b : 0;
            var chance = Chance(row, 5);
            Add(tables.FromItems, item, new ItemYield(source, kind, min, max, chance));
            Add(tables.Gives, source, new ItemYield(item, kind, min, max, chance));
        }
        OnePerItem(tables.FromItems);
        OnePerItem(tables.Gives);
        return tables;
    }

    /// <summary>The file can list the same pair twice (Tactical Logogram → Featherfoot L as "Logogram" with a chance and
    /// again without one): keep the row with the best-known chance.</summary>
    private static void OnePerItem(Dictionary<uint, List<ItemYield>> map)
    {
        foreach (var (key, list) in map)
            if (list.Count > 1 && list.Select(y => y.OtherItemId).Distinct().Count() < list.Count)
                map[key] = list.GroupBy(y => y.OtherItemId).Select(g => g.MaxBy(y => y.Chance ?? -1)).ToList();
    }

    /// <summary>ItemSupplement.csv's ItemSupplementSource column (numbers from LuminaSupplemental's enum of that name).</summary>
    public static string YieldKind(int kind) => kind switch
    {
        1 => "Desynthesis",
        2 => "Aetherial reduction",
        3 => "Loot",
        4 => "Gardening",
        5 => "Skybuilder hand-in",
        6 => "Card pack",
        7 => "Coffer",
        8 => "Palace of the Dead",
        9 => "Heaven-on-High",
        10 => "Eureka Orthos",
        11 => "Eureka Anemos",
        12 => "Eureka Pagos",
        13 => "Eureka Pyros",
        14 => "Eureka Hydatos",
        15 => "Bozja",
        16 => "Logogram",
        17 => "Pilgrim's Traverse",
        18 => "Oizys",
        19 => "Auxesia",
        _ => "Other",
    };

    /// <summary>item column → distinct ids from another column, in file order.</summary>
    public static Dictionary<uint, List<uint>> Pairs(string csv, int itemColumn, int idColumn)
    {
        var map = new Dictionary<uint, List<uint>>();
        foreach (var row in Rows(csv, Math.Max(itemColumn, idColumn) + 1))
            if (U(row[itemColumn], out var item) && item > 0 && U(row[idColumn], out var id))
                AddDistinct(map, item, id);
        return map;
    }

    private static IEnumerable<string[]> Rows(string csv, int minColumns)
    {
        foreach (var line in csv.Split('\n'))
        {
            var row = line.TrimEnd('\r').Split(',');
            if (row.Length >= minColumns)
                yield return row;
        }
    }

    private static bool U(string s, out uint value) => uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static float? Chance(string[] row, int column) =>
        row.Length > column && float.TryParse(row[column], NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : null;

    private static void Merge(Dictionary<uint, List<uint>> into, Dictionary<uint, List<uint>> from)
    {
        foreach (var (item, ids) in from)
            foreach (var id in ids)
                AddDistinct(into, item, id);
    }

    private static void Add<T>(Dictionary<uint, List<T>> map, uint key, T value)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(value);
    }

    private static void AddDistinct<T>(Dictionary<uint, List<T>> map, uint key, T value)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        if (!list.Contains(value))
            list.Add(value);
    }
}
