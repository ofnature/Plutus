using Lumina.Excel.Sheets;

namespace Plutus.Windows;

/// <summary>The class filter shared by the market board's advanced search and the item search: "All classes"
/// first, then every class and job A–Z, and which ClassJobCategory rows each can equip.</summary>
internal static class JobGear
{
    private static List<(string Name, string Abbreviation)>? _jobs;
    private static string[] _names = [];

    /// <summary>Combo labels; index 0 = all classes.</summary>
    public static string[] Names
    {
        get
        {
            if (_jobs == null)
            {
                // Classes without a ClassJobCategory column (Beastmaster, 2026-12-14) can't be filtered on: left out.
                _jobs = Service.DataManager.GetExcelSheet<ClassJob>()
                    .Select(j => (Name: j.NameEnglish.ExtractText(), Abbreviation: j.Abbreviation.ExtractText()))
                    .Where(j => j.Name.Length > 0 && j.Abbreviation.Length > 0 && j.Abbreviation != "ADV"
                                && typeof(ClassJobCategory).GetProperty(j.Abbreviation)?.PropertyType == typeof(bool))
                    .OrderBy(j => j.Name, StringComparer.OrdinalIgnoreCase)
                    .Prepend(("All classes", ""))
                    .ToList();
                _names = _jobs.Select(j => j.Name).ToArray();
            }
            return _names;
        }
    }

    /// <summary>The ClassJobCategory rows that include the class at this combo index (null for "All classes"):
    /// the sheet has one true / false column per class, named by its abbreviation ("RPR").</summary>
    public static HashSet<uint>? Categories(int index)
    {
        _ = Names;
        if (index <= 0 || index >= _jobs!.Count)
            return null;
        var column = typeof(ClassJobCategory).GetProperty(_jobs[index].Abbreviation)!;
        return Service.DataManager.GetExcelSheet<ClassJobCategory>()
            .Where(c => (bool)column.GetValue(c)!)
            .Select(c => c.RowId)
            .ToHashSet();
    }
}
