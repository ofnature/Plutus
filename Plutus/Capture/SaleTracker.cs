using System.Text.RegularExpressions;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Plutus.Debug;
using Plutus.Storage;

namespace Plutus.Capture;

/// <summary>
/// Sale detection, layer 1 (plan §4.2): the live chat line while logged in. English client wording,
/// as far as I know — Phase 0 confirms it against the raw CHAT lines this logs:
///   "The {item} you put up for sale in the {city} markets has sold for {gil} gil (after fees)."
/// Item id/HQ come from the line's ItemPayload when present (no name matching needed); the text regex is
/// only the fallback. Also exposes layer-2 inference records written by RetainerProbe.
/// </summary>
internal sealed partial class SaleTracker : IDisposable
{
    [GeneratedRegex(@"^\s*The\s+(?<item>.+?)\s+you put up for sale in the\s+(?<market>.+?)\s+markets?\s+(?:has|have)\s+sold for\s+(?<gil>[\d,\.]+)\s+gil",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SalePattern();

    private readonly DebugLog _log;
    private readonly Func<Configuration> _cfg;
    private readonly string _configDir;
    private ulong _loadedFor;

    public CharacterSales Sales { get; private set; } = new();

    /// <summary>A sale chat line on this client (framework thread). The fleet relay passes it on.</summary>
    public event Action<SaleRecord>? ChatSale;

    public SaleTracker(DebugLog log, Func<Configuration> cfg, string configDir)
    {
        _log = log;
        _cfg = cfg;
        _configDir = configDir;
        Service.ChatGui.ChatMessage += OnChatMessage;
    }

    private string SalesPath(ulong cid) => Path.Combine(_configDir, $"sales-{cid}.json");

    private void EnsureLoaded()
    {
        var cid = GameContext.ContentId;
        if (cid == 0)
            return;
        if (cid != _loadedFor)
        {
            Sales = JsonStore.Load<CharacterSales>(SalesPath(cid));
            Sales.ContentId = cid;
            _loadedFor = cid;
        }
        // The name can come after the content id at login: never stamp it empty.
        if (GameContext.Owner is { Length: > 0 } owner)
            Sales.Owner = owner;
    }

    /// <summary>This character's sales (loads the file if no sale has been seen this session); empty for anyone else.</summary>
    public IReadOnlyList<SaleRecord> SalesOf(ulong contentId)
    {
        EnsureLoaded();
        return Sales.ContentId == contentId ? Sales.Sales : [];
    }

    /// <summary>The stack size at the front of the sale line's item text: "22 beech logs" = 22, "Sapphire" = 1.</summary>
    internal static int QuantityOf(string itemText)
    {
        var m = Regex.Match(itemText.Trim(), @"^(?<n>\d[\d,\.]*)\s");
        return m.Success && int.TryParse(m.Groups["n"].Value.Replace(",", "").Replace(".", ""), out var n) && n > 0 ? n : 1;
    }

    private void Save()
    {
        if (_loadedFor != 0)
            JsonStore.Save(SalesPath(_loadedFor), Sales);
    }

    /// <summary>Most recent chat-confirmed sale of this item/quality after <paramref name="sinceUtc"/>.</summary>
    public SaleRecord? FindSaleSince(uint itemId, bool hq, DateTime sinceUtc)
    {
        EnsureLoaded();
        return Sales.Sales
            .Where(s => s.Source == "chat" && s.ItemId == itemId && s.Hq == hq && s.Utc >= sinceUtc && s.Retainer.Length == 0)
            .OrderByDescending(s => s.Utc)
            .FirstOrDefault();
    }

    public void RecordInferred(ListingRow gone, string retainer, DateTime lastSeenUtc)
    {
        EnsureLoaded();
        Sales.Sales.Add(new SaleRecord
        {
            Utc = DateTime.UtcNow,
            ItemId = gone.ItemId,
            Hq = gone.Hq,
            ItemName = ItemInfo.Name(gone.ItemId),
            Gil = gone.UnitPrice.HasValue ? (long)gone.UnitPrice.Value * gone.Quantity : 0,
            Source = "inferred",
            Retainer = retainer,
            Raw = $"gone between {lastSeenUtc:u} and {DateTime.UtcNow:u}",
        });
        Save();
    }

    private void OnChatMessage(Dalamud.Game.Chat.IHandleableChatMessage message)
    {
        try
        {
            var text = message.Message.TextValue;
            if (string.IsNullOrEmpty(text))
                return;

            var m = SalePattern().Match(text);
            if (!m.Success)
            {
                if (_cfg().LogMarketChatLines && LooksMarketRelated(text))
                    _log.Add("CHAT", text);
                return;
            }

            EnsureLoaded();
            var payload = message.Message.Payloads.OfType<ItemPayload>().FirstOrDefault();
            var itemName = StripGlyphs(m.Groups["item"].Value);
            uint itemId = payload?.ItemId ?? ItemInfo.FindByName(itemName) ?? 0;
            var hq = payload?.IsHQ ?? text.Contains('');
            var gil = long.TryParse(m.Groups["gil"].Value.Replace(",", "").Replace(".", ""), out var g) ? g : 0;

            var rec = new SaleRecord
            {
                Utc = DateTime.UtcNow,
                ItemId = itemId,
                Hq = hq,
                ItemName = itemId != 0 ? ItemInfo.Name(itemId) : itemName,
                Market = m.Groups["market"].Value,
                Gil = gil,
                Quantity = QuantityOf(itemName),
                Source = "chat",
                Raw = text,
            };
            Sales.Sales.Add(rec);
            Save();
            _log.Add("SALE", $"{rec.ItemName}{(hq ? " [HQ]" : "")} sold for {gil:N0} gil in {rec.Market} (item id {itemId}, payload={(payload != null)})", rec);
            ChatSale?.Invoke(rec);
        }
        catch (Exception ex)
        {
            _log.Add("ERROR", $"Sale chat handler: {ex.Message}");
        }
    }

    private static bool LooksMarketRelated(string text) =>
        text.Contains("market", StringComparison.OrdinalIgnoreCase)
        || text.Contains("retainer", StringComparison.OrdinalIgnoreCase)
        || text.Contains("put up for sale", StringComparison.OrdinalIgnoreCase)
        || text.Contains(" sold ", StringComparison.OrdinalIgnoreCase);

    /// <summary>Drops the private-use glyphs (HQ icon, link arrows) the game puts around item names.</summary>
    private static string StripGlyphs(string s) =>
        new string(s.Where(c => c < '' || c > '').ToArray()).Trim();

    public void Dispose()
    {
        Service.ChatGui.ChatMessage -= OnChatMessage;
        Save();
    }
}
