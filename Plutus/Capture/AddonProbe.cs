using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Plutus.Debug;

namespace Plutus.Capture;

public sealed record AtkValueDump(int Index, string Type, string Value);
public sealed record TextNodeDump(string Path, uint NodeId, bool Visible, string Text);

public sealed class AddonDump
{
    public string Name { get; init; } = "";
    public string Reason { get; init; } = "";
    public DateTime Utc { get; init; }
    public List<AtkValueDump> Values { get; init; } = [];
    public List<TextNodeDump> Texts { get; init; } = [];
    public string Hash { get; init; } = "";
}

/// <summary>
/// Phase 0 discovery tooling for the game's retainer / market windows:
/// - sniffer: logs every addon that opens/closes while at the bell, so we learn the real addon names
///   (sell list, price dialog, sale history...) instead of guessing;
/// - dumper: AtkValues + every text node (recursing into components) of any addon, on demand and
///   automatically for the retainer sell windows — this is where our listing prices live;
/// - callback logger (opt-in hook on AtkUnitBase.FireCallback): records the exact callback args the
///   game sends when you click "Put up for sale" / "Adjust price", so Phase 5 can replay them.
/// </summary>
internal sealed unsafe class AddonProbe : IDisposable
{
    /// <summary>Auto-dumped on open/refresh. Names are best known guesses; the sniffer confirms them.</summary>
    public static readonly string[] AutoDumpAddons =
    [
        "RetainerSellList", "RetainerSell", "RetainerList", "RetainerHistory", "ItemSearchResult", "ItemHistory",
    ];

    private static readonly string[] CallbackWatchPrefixes =
    [
        "Retainer", "ItemSearch", "ItemHistory", "InputNumeric", "ContextMenu", "SelectString", "SelectYesno", "Inventory",
    ];

    private readonly DebugLog _log;
    private readonly Func<Configuration> _cfg;
    private readonly AddonLifecycleRegistration _lifecycle = new();
    private Hook<AtkUnitBase.Delegates.FireCallback>? _callbackHook;

    public Dictionary<string, AddonDump> LastDumps { get; } = new(StringComparer.Ordinal);
    public List<(DateTime Utc, string Name, string Event)> OpenClose { get; } = [];

    /// <summary>Fires for each new (changed) dump; RetainerProbe parses the sell list / price dialog from it.</summary>
    public event Action<AddonDump>? Dumped;

    public AddonProbe(DebugLog log, Func<Configuration> cfg)
    {
        _log = log;
        _cfg = cfg;

        _lifecycle.RegisterAll(AddonEvent.PostSetup, OnAnySetup);
        _lifecycle.RegisterAll(AddonEvent.PreFinalize, OnAnyFinalize);
        foreach (var name in AutoDumpAddons)
        {
            _lifecycle.Register(AddonEvent.PostSetup, name, OnWatchedChanged);
            _lifecycle.Register(AddonEvent.PostRefresh, name, OnWatchedChanged);
            _lifecycle.Register(AddonEvent.PostRequestedUpdate, name, OnWatchedChanged);
            _lifecycle.Register(AddonEvent.PreFinalize, name, OnWatchedChanged);
        }

        SetCallbackLogging(_cfg().LogAddonCallbacks);
    }

    private bool Sniffing => _cfg().SniffAddonsAlways || (_cfg().SniffAddonsAtBell && GameContext.AtSummoningBell);

    private void OnAnySetup(AddonEvent type, AddonArgs args) => NoteOpenClose(args.AddonName, "open");
    private void OnAnyFinalize(AddonEvent type, AddonArgs args) => NoteOpenClose(args.AddonName, "close");

    private void NoteOpenClose(string name, string ev)
    {
        if (!Sniffing || name.StartsWith('_'))
            return;
        OpenClose.Add((DateTime.UtcNow, name, ev));
        if (OpenClose.Count > 300)
            OpenClose.RemoveAt(0);
        _log.Add("ADDON", $"{ev}: {name}");

        // Anything history-looking that we did not predict gets dumped too (sale history discovery).
        if (ev == "open" && name.Contains("History", StringComparison.OrdinalIgnoreCase) && !AutoDumpAddons.Contains(name))
            Dump(name, "sniffed history addon");
    }

    private void OnWatchedChanged(AddonEvent type, AddonArgs args)
    {
        try
        {
            Dump(args.AddonName, type.ToString(), onlyIfChanged: type != AddonEvent.PostSetup);
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Dump {args.AddonName} on {type}: {ex.Message}");
        }
    }

    /// <summary>Dump an addon by name. Returns null if it is not loaded.</summary>
    public AddonDump? Dump(string name, string reason, bool onlyIfChanged = false)
    {
        var addon = Service.GameGui.GetAddonByName<AtkUnitBase>(name);
        if (addon == null)
        {
            if (!onlyIfChanged)
                _log.Add("DUMP", $"{name}: not loaded");
            return null;
        }

        var values = new List<AtkValueDump>(addon->AtkValuesCount);
        for (var i = 0; i < addon->AtkValuesCount; i++)
            values.Add(ReadValue(i, ref addon->AtkValues[i]));

        var texts = new List<TextNodeDump>();
        WalkTextNodes(&addon->UldManager, "", 0, texts);

        var hash = string.Join("\u0001", values.Select(v => v.Value)) + "\u0002" + string.Join("\u0001", texts.Select(t => t.Text));
        if (onlyIfChanged && LastDumps.TryGetValue(name, out var prev) && prev.Hash == hash)
            return prev;

        var dump = new AddonDump
        {
            Name = name, Reason = reason, Utc = DateTime.UtcNow, Values = values, Texts = texts, Hash = hash,
        };
        LastDumps[name] = dump;
        _log.Add("DUMP", $"{name} ({reason}): {values.Count} AtkValues, {texts.Count} text nodes",
            new { values = values.Where(v => v.Value.Length > 0), texts = texts.Where(t => t.Text.Length > 0) });
        Dumped?.Invoke(dump);
        return dump;
    }

    private static AtkValueDump ReadValue(int index, ref AtkValue v)
    {
        string value;
        try
        {
            value = v.Type switch
            {
                AtkValueType.Undefined or AtkValueType.Null => "",
                AtkValueType.Int => v.Int.ToString(),
                AtkValueType.UInt => v.UInt.ToString(),
                AtkValueType.Bool => (v.Byte != 0).ToString(),
                AtkValueType.Float => v.Float.ToString("0.###"),
                AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString => Clean(v.GetValueAsString() ?? ""),
                _ => "",
            };
        }
        catch (Exception ex)
        {
            value = $"<{ex.GetType().Name}>";
        }

        return new AtkValueDump(index, v.Type.ToString(), value);
    }

    private static void WalkTextNodes(AtkUldManager* uld, string path, int depth, List<TextNodeDump> output)
    {
        if (uld == null || uld->NodeList == null || depth > 5 || output.Count > 2000)
            return;

        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null)
                continue;

            var here = $"{path}/{node->NodeId}";
            if (node->Type == NodeType.Text)
            {
                var text = Clean(((AtkTextNode*)node)->NodeText.ToString());
                if (text.Length > 0)
                    output.Add(new TextNodeDump(here, node->NodeId, node->IsVisible(), text));
            }
            else if ((ushort)node->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)node)->Component;
                if (comp != null)
                    WalkTextNodes(&comp->UldManager, here, depth + 1, output);
            }
        }
    }

    /// <summary>Strip control bytes / SeString macro noise so dumps are readable.</summary>
    private static string Clean(string s)
    {
        if (s.Length == 0) return s;
        var chars = s.Where(c => c >= ' ' && (c < '' || c > '')).ToArray();
        return new string(chars).Trim();
    }

    // ── Callback logger ────────────────────────────────────────────────

    public bool CallbackLoggingActive => _callbackHook?.IsEnabled == true;

    public void SetCallbackLogging(bool on)
    {
        try
        {
            if (on)
            {
                _callbackHook ??= Service.GameInterop.HookFromAddress<AtkUnitBase.Delegates.FireCallback>(
                    (nint)AtkUnitBase.MemberFunctionPointers.FireCallback, FireCallbackDetour);
                _callbackHook.Enable();
                _log.Add("CALLBACK", "callback logging ON");
            }
            else if (_callbackHook != null)
            {
                _callbackHook.Disable();
                _log.Add("CALLBACK", "callback logging OFF");
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Callback hook: {ex.Message}");
        }
    }

    private bool FireCallbackDetour(AtkUnitBase* self, uint valueCount, AtkValue* values, bool close)
    {
        try
        {
            if (self != null)
            {
                var name = self->NameString;
                if (GameContext.AtSummoningBell || CallbackWatchPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
                {
                    var args = new List<string>((int)valueCount);
                    for (var i = 0; i < valueCount && i < 32; i++)
                    {
                        var d = ReadValue(i, ref values[i]);
                        args.Add($"{d.Type}:{d.Value}");
                    }
                    _log.Add("CALLBACK", $"{name} ({valueCount}{(close ? ", close" : "")}): {string.Join(" | ", args)}");
                }
            }
        }
        catch
        {
            // Never let logging break a game callback.
        }

        return _callbackHook!.Original(self, valueCount, values, close);
    }

    public void Dispose()
    {
        _lifecycle.Dispose();
        _callbackHook?.Dispose();
    }
}
