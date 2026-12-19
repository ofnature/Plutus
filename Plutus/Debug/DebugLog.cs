using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plutus.Debug;

public sealed record DebugEvent(DateTime Utc, string Kind, string Text, string? DataJson);

/// <summary>
/// In-memory ring buffer for the debug window + an append-only JSONL file per game process, so a session
/// at the bell can be read back afterwards (by us, or by Claude Code from the pluginConfigs folder).
/// Thread-safe: HTTP callbacks and the framework thread both write here.
/// </summary>
internal sealed class DebugLog : IDisposable
{
    private const int Capacity = 3000;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    private readonly object _gate = new();
    private readonly LinkedList<DebugEvent> _events = new();
    private StreamWriter? _file;

    public string FilePath { get; }
    public string Directory { get; }
    public long Total { get; private set; }

    public DebugLog(string configDir)
    {
        Directory = Path.Combine(configDir, "debug");
        System.IO.Directory.CreateDirectory(Directory);
        FilePath = Path.Combine(Directory, $"plutus-{DateTime.Now:yyyyMMdd-HHmmss}-pid{Environment.ProcessId}.jsonl");
        try
        {
            _file = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                AutoFlush = true,
            };
        }
        catch (Exception ex)
        {
            Service.Log.Warning(ex, "Plutus: could not open debug log file; in-memory only");
        }
    }

    /// <summary>Kinds used so far: SESSION, ROSTER, LISTING+, LISTING-, LISTING~, SNAPSHOT, GONE, SALE,
    /// CHAT, INV, ADDON, DUMP, CALLBACK, MB, UNIV, ERROR.</summary>
    public void Add(string kind, string text, object? data = null)
    {
        string? json = null;
        if (data != null)
        {
            try { json = JsonSerializer.Serialize(data, JsonOpts); }
            catch (Exception ex) { json = $"\"<serialize failed: {ex.Message}>\""; }
        }

        var ev = new DebugEvent(DateTime.UtcNow, kind, text, json);
        lock (_gate)
        {
            _events.AddLast(ev);
            while (_events.Count > Capacity)
                _events.RemoveFirst();
            Total++;

            try
            {
                _file?.WriteLine(json == null
                    ? $"{{\"t\":\"{ev.Utc:O}\",\"k\":{JsonSerializer.Serialize(kind)},\"msg\":{JsonSerializer.Serialize(text)}}}"
                    : $"{{\"t\":\"{ev.Utc:O}\",\"k\":{JsonSerializer.Serialize(kind)},\"msg\":{JsonSerializer.Serialize(text)},\"data\":{json}}}");
            }
            catch
            {
                // Disk hiccup must never break the game thread.
            }
        }

        Service.Log.Debug($"[{kind}] {text}");
    }

    public List<DebugEvent> Snapshot()
    {
        lock (_gate)
            return [.. _events];
    }

    public void Clear()
    {
        lock (_gate)
            _events.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _file?.Dispose(); } catch { /* shutdown */ }
            _file = null;
        }
    }
}
