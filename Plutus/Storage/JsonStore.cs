using System.Text.Json;

namespace Plutus.Storage;

/// <summary>
/// Tiny load/save-whole-file JSON store. Phase 1 swaps this for SQLite (WAL) — for the debug phase the
/// files are per character (contentId in the name) so 4 clients on one install never write the same file.
/// </summary>
internal static class JsonStore
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static T Load<T>(string path) where T : new()
    {
        try
        {
            if (!File.Exists(path))
                return new T();
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Opts) ?? new T();
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, $"Plutus: failed to read {path}; starting empty");
            return new T();
        }
    }

    public static void Save<T>(string path, T value)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Opts));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, $"Plutus: failed to write {path}");
        }
    }
}
