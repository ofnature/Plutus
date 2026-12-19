using System.Globalization;

namespace Plutus.Market;

/// <summary>
/// Pure (unit tested): which patch added an item. The game's sheets don't say; this reads the bundled
/// ItemPatch.csv (LuminaSupplemental, GPL-3.0 — see Data/README.md): "StartItemId,EndItemId,PatchNo" id ranges.
/// Header, blank and malformed lines are skipped. An id in no range has no known patch ("").
/// </summary>
public sealed class ItemPatches
{
    private readonly (uint Start, uint End, string Patch)[] _ranges;

    /// <summary>Every patch named in the file, oldest first ("2.0" … "7.56").</summary>
    public IReadOnlyList<string> Patches { get; }

    private ItemPatches((uint Start, uint End, string Patch)[] ranges, List<string> patches)
    {
        _ranges = ranges;
        Patches = patches;
    }

    public static ItemPatches Parse(string csv)
    {
        var ranges = new List<(uint Start, uint End, string Patch)>();
        var numbers = new Dictionary<string, decimal>();
        foreach (var line in csv.Split('\n'))
        {
            var cells = line.Trim().Split(',');
            if (cells.Length < 3
                || !uint.TryParse(cells[0], NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                || !uint.TryParse(cells[1], NumberStyles.None, CultureInfo.InvariantCulture, out var end)
                || end < start
                || !decimal.TryParse(cells[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                continue;
            ranges.Add((start, end, cells[2]));
            numbers[cells[2]] = number;
        }
        return new ItemPatches(
            ranges.OrderBy(r => r.Start).ToArray(),
            numbers.OrderBy(n => n.Value).Select(n => n.Key).ToList());
    }

    /// <summary>The patch that added this item ("5.45"), or "" when the file doesn't cover it.</summary>
    public string PatchOf(uint itemId)
    {
        // The last range that starts at or before the id.
        int low = 0, high = _ranges.Length - 1, found = -1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (_ranges[mid].Start <= itemId)
            {
                found = mid;
                low = mid + 1;
            }
            else
                high = mid - 1;
        }
        return found >= 0 && itemId <= _ranges[found].End ? _ranges[found].Patch : "";
    }
}
