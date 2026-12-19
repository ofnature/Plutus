using Lumina.Excel;

namespace Plutus.Market;

/// <summary>
/// The one <see cref="ItemBook"/> of this plugin, built off-thread (~2 s) the first time anything asks for it —
/// the item window, and the item search's "craftable" / "sold by NPC" switches.
/// </summary>
internal sealed class ItemBookLoader(ExcelModule excel, Action<string> onError)
{
    private volatile ItemBook? _book;
    private volatile string? _error;
    private int _started;

    /// <summary>Why the build failed, if it did.</summary>
    public string? Error => _error;

    /// <summary>The book once it is built, else null; the first call starts the build.</summary>
    public ItemBook? Get()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
            Task.Run(() =>
            {
                try { _book = ItemBook.Build(excel, DropTables.Parse(file => ReadData($"{file}.csv"))); }
                catch (Exception ex) { _error = ex.Message; onError(ex.Message); }
            });
        return _book;
    }

    /// <summary>A bundled data file (Data\README.md); empty when missing, so the rest of the book still builds.</summary>
    internal static string ReadData(string file)
    {
        using var stream = typeof(ItemBookLoader).Assembly.GetManifestResourceStream($"Plutus.Data.{file}");
        if (stream == null)
            return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
