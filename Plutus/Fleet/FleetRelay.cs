using System.Text.Json;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Ipc;
using Plutus.Capture;
using Plutus.Debug;
using Plutus.Storage;

namespace Plutus.Fleet;

/// <summary>
/// The fleet over the Daedalus LAN relay (PLAN.md §2, §5): this character's retainers and listings go out, other
/// clients' come in. Daedalus needs no changes — <c>Daedalus.Relay.Publish</c> / <c>Daedalus.Relay.Message</c> carry
/// opaque {channel, json} frames to every other client, on other machines and on this one (loopback), and
/// <c>Daedalus.Party.GetRosterJson</c> says who is on the LAN. Without Daedalus (call gate fails) Plutus stays local.
///
/// Only live clients talk: each announces its own character — on login (after a hello), when its listings change,
/// every 10 minutes, and when another client says hello. Characters whose listings file is in this config folder
/// (same machine) are never taken from the relay: their own file is the truth. The rest are kept in memory and in
/// <c>fleet/listings-{cid}.json</c>, so they still count as fleet after their owner logs out. Every client on this
/// machine hears the same messages and writes the same files (a process-unique temp file, then a move).
/// Framework thread throughout: relay messages arrive on it.
/// </summary>
internal sealed class FleetRelay : IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReannounceEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(5);
    private const int MaxQueue = 200;
    private static readonly JsonSerializerOptions FileOpts = new() { WriteIndented = true };

    public sealed class ChannelStats
    {
        public int In;
        public int Out;
        public int Bad;
        public int LastWireBytes;
        public int MaxWireBytes;
        public DateTime LastUtc;
    }

    private readonly Plugin _p;
    private readonly DebugLog _log;
    private readonly string _configDir;
    private readonly string _fleetDir;
    private readonly ICallGateSubscriber<string, string, object?> _publish;
    private readonly ICallGateSubscriber<string, string, object?> _message;
    private readonly ICallGateSubscriber<string> _roster;
    private readonly FleetBook _book = new();
    private readonly FleetAssembler _assembler = new();
    private readonly Queue<(string Channel, string Json)> _out = new();
    private readonly HashSet<ulong> _dirty = [];

    private DateTime _nextCheckUtc;
    private DateTime _nextAnnounceUtc = DateTime.MaxValue;
    private DateTime _helloReplyUtc = DateTime.MaxValue;
    private DateTime _saveUtc = DateTime.MaxValue;
    private string _lastAnnounced = "";
    private ulong _helloSentFor;

    public Dictionary<string, ChannelStats> Stats { get; } = new()
    {
        [FleetChannel.Hello] = new(),
        [FleetChannel.Retainers] = new(),
        [FleetChannel.Listings] = new(),
        [FleetChannel.Sold] = new(),
    };

    /// <summary>Daedalus answered its roster call gate at the last check.</summary>
    public bool DaedalusPresent { get; private set; }

    public List<FleetRosterEntry> Roster { get; private set; } = [];
    public int Queued => _out.Count;
    public int Dropped { get; private set; }
    public int OpenAssemblies => _assembler.Open;
    public DateTime LastAnnounceUtc { get; private set; }
    public int LastAnnounceMessages { get; private set; }

    public string Status => !Plugin.Config.FleetRelay ? "off in Settings — local only"
        : !DaedalusPresent ? "Daedalus not loaded — local only"
        : Roster.Count == 0 ? "Daedalus loaded, but its LAN is off or no one else is on it"
        : $"{Roster.Count} on the Daedalus LAN roster ({Roster.Count(r => r.Online)} online)";

    public FleetRelay(Plugin plugin, DebugLog log, string configDir)
    {
        _p = plugin;
        _log = log;
        _configDir = configDir;
        _fleetDir = Path.Combine(configDir, "fleet");
        LoadFiles();

        var pi = Service.PluginInterface;
        _publish = pi.GetIpcSubscriber<string, string, object?>("Daedalus.Relay.Publish");
        _message = pi.GetIpcSubscriber<string, string, object?>("Daedalus.Relay.Message");
        _roster = pi.GetIpcSubscriber<string>("Daedalus.Party.GetRosterJson");
        _message.Subscribe(OnMessage);
        _p.Sales.ChatSale += OnChatSale;
        Service.Framework.Update += OnUpdate;
    }

    /// <summary>Other machines' characters as last heard (a copy of the list; the entries are live).</summary>
    public List<CharacterListings> Characters => _book.Characters.Values.ToList();

    public IEnumerable<string> RetainerNames() =>
        _book.Characters.Values.SelectMany(c => c.Retainers.Values).Select(r => r.RetainerName).Where(n => n.Length > 0);

    /// <summary>Debug: announce this character now, whether or not anything changed.</summary>
    public void AnnounceNow() => _nextAnnounceUtc = DateTime.UtcNow;

    /// <summary>Debug: say hello again, so every other client re-announces.</summary>
    public void SayHello() => _helloSentFor = 0;

    private bool IsSameMachine(ulong cid) =>
        cid == GameContext.ContentId || File.Exists(Path.Combine(_configDir, $"listings-{cid}.json"));

    private void LoadFiles()
    {
        try
        {
            if (!Directory.Exists(_fleetDir))
                return;
            foreach (var file in Directory.EnumerateFiles(_fleetDir, "listings-*.json"))
            {
                var c = JsonStore.Load<CharacterListings>(file);
                if (c.ContentId != 0 && !IsSameMachine(c.ContentId))
                    _book.Characters[c.ContentId] = c;
            }
            _log.Add("FLEET", $"Loaded {_book.Characters.Count} fleet characters from {_fleetDir}");
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Fleet: reading {_fleetDir}: {ex.Message}");
        }
    }

    // ── Out ──────────────────────────────────────────────────────────

    private void OnUpdate(Dalamud.Plugin.Services.IFramework _)
    {
        try
        {
            var now = DateTime.UtcNow;
            SendOne();
            if (_dirty.Count > 0 && now >= _saveUtc)
                SaveDirty();

            var cfg = Plugin.Config;
            if (now >= _helloReplyUtc && cfg.FleetRelay && DaedalusPresent)
                Announce(force: true, now);
            if (now < _nextCheckUtc)
                return;
            _nextCheckUtc = now + CheckEvery;

            var wasPresent = DaedalusPresent;
            RefreshRoster();
            if (!wasPresent && DaedalusPresent)
                _helloSentFor = 0; // Daedalus (re)loaded: say hello again.

            if (!Service.ClientState.IsLoggedIn)
            {
                _helloSentFor = 0;
                return;
            }
            if (!cfg.FleetRelay || !DaedalusPresent)
            {
                _helloSentFor = 0; // turned back on: say hello again.
                return;
            }

            var mine = _p.Retainers.Listings;
            if (mine.ContentId == 0 || mine.ContentId != GameContext.ContentId || mine.Owner.Length == 0)
                return;

            if (_helloSentFor != mine.ContentId)
            {
                _helloSentFor = mine.ContentId;
                Enqueue(FleetChannel.Hello, FleetPayloads.Hello(FleetPayloads.OwnerOf(mine)));
                Announce(force: true, now);
            }
            else
                Announce(force: now >= _nextAnnounceUtc, now);
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Fleet update: {ex.Message}");
        }
    }

    private void RefreshRoster()
    {
        try
        {
            Roster = FleetRoster.Parse(_roster.InvokeFunc());
            DaedalusPresent = true;
        }
        catch
        {
            Roster = [];
            DaedalusPresent = false;
        }
    }

    /// <summary>This character's retainers + listings. Unless forced, only when they changed since the last announce.</summary>
    private void Announce(bool force, DateTime now)
    {
        _helloReplyUtc = DateTime.MaxValue;
        var mine = _p.Retainers.Listings;
        if (mine.ContentId == 0 || mine.ContentId != GameContext.ContentId || mine.Owner.Length == 0)
            return;

        var sales = _p.Sales.SalesOf(mine.ContentId);
        var content = string.Join("\n", FleetPayloads.Announce(mine, sales, "").Select(m => m.Json));
        if (!force && content == _lastAnnounced)
            return;
        _lastAnnounced = content;

        var messages = FleetPayloads.Announce(mine, sales, Guid.NewGuid().ToString("N")[..8]);
        foreach (var (channel, json) in messages)
            Enqueue(channel, json);
        LastAnnounceUtc = now;
        LastAnnounceMessages = messages.Count;
        _nextAnnounceUtc = now + ReannounceEvery + TimeSpan.FromSeconds(Random.Shared.Next(0, 60));
        _log.Add("FLEET", $"Announce {mine.Owner}: {mine.Retainers.Count} retainers, {messages.Count} messages{(force ? "" : " (changed)")}");
    }

    private void Enqueue(string channel, string json)
    {
        if (_out.Count >= MaxQueue)
        {
            Dropped++;
            return;
        }
        _out.Enqueue((channel, json));
    }

    /// <summary>One message per frame: Daedalus dedups on (sender, timestamp ticks, type), so two in the same tick could lose one.</summary>
    private void SendOne()
    {
        if (_out.Count == 0)
            return;
        if (!Plugin.Config.FleetRelay || !DaedalusPresent)
        {
            _out.Clear();
            return;
        }

        var (channel, json) = _out.Dequeue();
        try
        {
            _publish.InvokeAction(channel, json);
            Count(channel, json, outgoing: true);
        }
        catch (Exception ex)
        {
            DaedalusPresent = false;
            _out.Clear();
            _log.Add("FLEET", $"Publish failed, local only until Daedalus answers again: {ex.Message}");
        }
    }

    private void OnChatSale(SaleRecord rec)
    {
        var mine = _p.Retainers.Listings;
        if (!Plugin.Config.FleetRelay || !DaedalusPresent || mine.ContentId == 0 || mine.Owner.Length == 0)
            return;
        Enqueue(FleetChannel.Sold, FleetPayloads.Sold(new FleetSale(FleetPayloads.OwnerOf(mine), rec.ItemId, rec.Hq, rec.Quantity, rec.Gil,
            FleetPayloads.ToUnix(rec.Utc))));
    }

    // ── In ───────────────────────────────────────────────────────────

    private void OnMessage(string channel, string json)
    {
        try
        {
            if (!Stats.ContainsKey(channel) || !Plugin.Config.FleetRelay)
                return;
            Count(channel, json, outgoing: false);
            var now = DateTime.UtcNow;

            switch (channel)
            {
                case FleetChannel.Hello:
                {
                    var o = FleetPayloads.ReadHello(json);
                    if (o == null) { Stats[channel].Bad++; return; }
                    if (o.ContentId == GameContext.ContentId)
                        return;
                    // Everyone answers a hello: stagger so a new client isn't hit by every box in the same instant.
                    var at = now + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1500));
                    if (at < _helloReplyUtc)
                        _helloReplyUtc = at;
                    _log.Add("FLEET", $"Hello from {o.Name}");
                    return;
                }
                case FleetChannel.Retainers:
                {
                    var m = FleetPayloads.ReadRetainers(json);
                    if (m == null) { Stats[channel].Bad++; return; }
                    if (IsSameMachine(m.Owner.ContentId))
                        return;
                    _book.ApplyRetainers(m, now);
                    MarkDirty(m.Owner.ContentId, now);
                    return;
                }
                case FleetChannel.Listings:
                {
                    var chunk = FleetPayloads.ReadListings(json);
                    if (chunk == null) { Stats[channel].Bad++; return; }
                    if (IsSameMachine(chunk.Owner.ContentId))
                        return;
                    if (_assembler.Add(chunk, now) is { } done && _book.ApplyListings(done, now))
                        MarkDirty(done.Owner.ContentId, now);
                    return;
                }
                case FleetChannel.Sold:
                {
                    var s = FleetPayloads.ReadSold(json);
                    if (s == null) { Stats[channel].Bad++; return; }
                    if (s.Owner.ContentId == GameContext.ContentId)
                        return;
                    if (!IsSameMachine(s.Owner.ContentId) && _book.ApplySold(s, now))
                        MarkDirty(s.Owner.ContentId, now);
                    var what = s.ItemId == 0 ? "an item" : ItemInfo.Name(s.ItemId);
                    _log.Add("FLEET", $"Sold by {s.Owner.Name}: {s.Quantity}× {what}{(s.Hq ? " [HQ]" : "")} for {s.Gil:N0} gil");
                    if (Plugin.Config.FleetSaleChat)
                        PrintSale(s);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Fleet message on {channel}: {ex.Message}");
        }
    }

    private static void PrintSale(FleetSale s)
    {
        var b = new SeStringBuilder().AddText($"[Plutus] {s.Owner.Name} sold ");
        if (s.ItemId != 0)
            b.AddItemLink(s.ItemId, s.Hq);
        else
            b.AddText("an item");
        Service.ChatGui.Print(b.AddText($" ×{s.Quantity} for {s.Gil:N0} gil").Build());
    }

    private void Count(string channel, string json, bool outgoing)
    {
        if (!Stats.TryGetValue(channel, out var s))
            return;
        if (outgoing) s.Out++; else s.In++;
        s.LastWireBytes = FleetPayloads.WireBytes(channel, json);
        s.MaxWireBytes = Math.Max(s.MaxWireBytes, s.LastWireBytes);
        s.LastUtc = DateTime.UtcNow;
    }

    // ── Files ────────────────────────────────────────────────────────

    private void MarkDirty(ulong cid, DateTime now)
    {
        _dirty.Add(cid);
        if (_saveUtc == DateTime.MaxValue)
            _saveUtc = now + SaveAfter;
    }

    private void SaveDirty()
    {
        _saveUtc = DateTime.MaxValue;
        try
        {
            Directory.CreateDirectory(_fleetDir);
            foreach (var cid in _dirty)
            {
                if (!_book.Characters.TryGetValue(cid, out var c))
                    continue;
                var path = Path.Combine(_fleetDir, $"listings-{cid}.json");
                var tmp = $"{path}.{Environment.ProcessId}.tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(c, FileOpts));
                File.Move(tmp, path, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Fleet: writing {_fleetDir}: {ex.Message}");
        }
        _dirty.Clear();
    }

    public void Dispose()
    {
        Service.Framework.Update -= OnUpdate;
        _p.Sales.ChatSale -= OnChatSale;
        _message.Unsubscribe(OnMessage);
        if (_dirty.Count > 0)
            SaveDirty();
    }
}
