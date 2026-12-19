using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Plutus.Market;

/// <summary>One recipe: what it makes, who crafts it, what it takes.</summary>
public sealed record RecipeLine(
    uint RecipeId, uint ResultId, int ResultAmount, string Crafter, int Level, int Stars, IReadOnlyList<(uint ItemId, int Amount)> Ingredients);

/// <summary>One currency-shop offer: what you get for what (tomestones, scrips, seals, tokens…), and who sells it.
/// A cost amount of 0 = the sheet gives no number. Cost item <see cref="ItemBook.CompanyCredits"/> = FC credits.</summary>
public sealed record ShopOffer(IReadOnlyList<(uint ItemId, int Amount)> Gets, IReadOnlyList<(uint ItemId, int Amount)> Costs, string Seller);

/// <summary>One kind of drop source and where: ("Duties", ["Sastasha", …]).</summary>
public sealed record DropGroup(string Label, IReadOnlyList<string> Names);

/// <summary>One way to gather an item: "Mining", "Logging"… or "Fishing · place".</summary>
public sealed record GatherLine(string Kind, int Level, int Stars);

/// <summary>
/// Where items come from and go, from the game's own sheets only: recipes and company workshop projects
/// (made by / used in), gathering and fishing, gil vendors (NPC name where the sheets link one). Drops are the one
/// outside source: ids from the bundled community files (<see cref="DropTables"/>), names from the sheets. Monster drops, duty loot, ventures and desynthesis are NOT in the sheets.
/// Built once (a few thousand rows per sheet) — takes the ExcelModule so it also runs outside the game.
/// </summary>
public sealed class ItemBook
{
    private readonly Dictionary<uint, List<RecipeLine>> _craftedBy = [];
    private readonly Dictionary<uint, List<RecipeLine>> _usedIn = [];
    private readonly Dictionary<uint, List<GatherLine>> _gathered = [];
    private readonly Dictionary<uint, List<string>> _vendors = [];
    private readonly Dictionary<uint, List<DropGroup>> _drops = [];
    private readonly Dictionary<uint, List<ShopOffer>> _boughtWith = [];
    private readonly Dictionary<uint, List<ShopOffer>> _buys = [];
    private DropTables _tables = new();

    public IReadOnlyList<RecipeLine> CraftedBy(uint itemId) => _craftedBy.GetValueOrDefault(itemId) ?? [];
    public IReadOnlyList<RecipeLine> UsedIn(uint itemId) => _usedIn.GetValueOrDefault(itemId) ?? [];
    public IReadOnlyList<GatherLine> Gathered(uint itemId) => _gathered.GetValueOrDefault(itemId) ?? [];

    public const string CompanyWorkshop = "Company Workshop";

    /// <summary>Who sells it for gil (the buy price is Item.PriceMid): NPC names, or the shop's name when no NPC is linked.</summary>
    public IReadOnlyList<string> Vendors(uint itemId) => _vendors.GetValueOrDefault(itemId) ?? [];

    /// <summary>FC credits have no item: this stands in as the cost item.</summary>
    public const uint CompanyCredits = uint.MaxValue;

    private const uint Gil = 1;

    /// <summary>Currency-shop offers that give this item.</summary>
    public IReadOnlyList<ShopOffer> BoughtWith(uint itemId) => _boughtWith.GetValueOrDefault(itemId) ?? [];

    /// <summary>What this item buys when it is the currency (not kept for gil).</summary>
    public IReadOnlyList<ShopOffer> Buys(uint itemId) => _buys.GetValueOrDefault(itemId) ?? [];

    /// <summary>Community drop data: submarine / airship sectors, monsters, duties, FATEs, ventures, field coffers.</summary>
    public IReadOnlyList<DropGroup> Drops(uint itemId) => _drops.GetValueOrDefault(itemId) ?? [];

    /// <summary>Items this one comes out of (desynthesis, reduction, lockboxes…).</summary>
    public IReadOnlyList<ItemYield> FromItems(uint itemId) => _tables.FromItems.GetValueOrDefault(itemId) ?? [];

    /// <summary>What this item gives when opened, desynthesised, reduced…</summary>
    public IReadOnlyList<ItemYield> Gives(uint itemId) => _tables.Gives.GetValueOrDefault(itemId) ?? [];

    /// <param name="drops">From <see cref="DropTables.Parse"/>; null = game data only.</param>
    public static ItemBook Build(ExcelModule excel, DropTables? drops = null)
    {
        var book = new ItemBook();
        book.ReadRecipes(excel);
        book.ReadCompanyCrafts(excel);
        book.ReadGathering(excel);
        book.ReadFishing(excel);
        var sellers = ShopSellers(excel);
        book.ReadVendors(excel, sellers);
        book.ReadCurrencyShops(excel, sellers);
        book.ReadQuests(excel);
        if (drops != null)
            book.ReadDrops(excel, drops);
        return book;
    }

    private void ReadRecipes(ExcelModule excel)
    {
        foreach (var r in excel.GetSheet<Recipe>())
        {
            var result = r.ItemResult.RowId;
            if (result == 0)
                continue;

            var ingredients = new List<(uint, int)>();
            for (var i = 0; i < r.Ingredient.Count; i++)
                if (r.Ingredient[i].RowId > 0 && r.AmountIngredient[i] > 0)
                    ingredients.Add((r.Ingredient[i].RowId, r.AmountIngredient[i]));

            var level = r.RecipeLevelTable.ValueNullable;
            var line = new RecipeLine(r.RowId, result, r.AmountResult, r.CraftType.ValueNullable?.Name.ExtractText() ?? "",
                level?.ClassJobLevel ?? 0, level?.Stars ?? 0, ingredients);

            Add(_craftedBy, result, line);
            foreach (var id in ingredients.Select(x => x.Item1).Distinct())
                Add(_usedIn, id, line);
        }
    }

    /// <summary>FC workshop projects (airship / submarine parts…): every phase's supplies added up.</summary>
    private void ReadCompanyCrafts(ExcelModule excel)
    {
        foreach (var seq in excel.GetSheet<CompanyCraftSequence>())
        {
            var result = seq.ResultItem.RowId;
            if (result == 0)
                continue;

            var totals = new Dictionary<uint, int>();
            foreach (var part in seq.CompanyCraftPart)
                foreach (var process in part.ValueNullable?.CompanyCraftProcess ?? [])
                {
                    if (process.ValueNullable is not { } p)
                        continue;
                    for (var i = 0; i < p.SupplyItem.Count; i++)
                    {
                        var item = p.SupplyItem[i].ValueNullable?.Item.RowId ?? 0;
                        if (item > 0 && p.SetQuantity[i] * p.SetsRequired[i] is > 0 and var amount)
                            totals[item] = totals.GetValueOrDefault(item) + amount;
                    }
                }
            if (totals.Count == 0)
                continue;

            // Ids offset so they never collide with Recipe row ids (used for UI ids only).
            var line = new RecipeLine(1_000_000 + seq.RowId, result, 1, CompanyWorkshop, 0, 0, totals.Select(kv => (kv.Key, kv.Value)).ToList());
            Add(_craftedBy, result, line);
            foreach (var id in totals.Keys)
                Add(_usedIn, id, line);
        }
    }

    private void ReadGathering(ExcelModule excel)
    {
        // GatheringItem row → the item; GatheringPointBase lists GatheringItem rows and says which kind of node.
        var kinds = new Dictionary<uint, HashSet<string>>();
        foreach (var point in excel.GetSheet<GatheringPointBase>())
        {
            var kind = point.GatheringType.ValueNullable?.Name.ExtractText() ?? "";
            if (kind.Length == 0)
                continue;
            foreach (var item in point.Item)
                if (item.RowId > 0 && item.Is<GatheringItem>())
                {
                    if (!kinds.TryGetValue(item.RowId, out var set))
                        kinds[item.RowId] = set = [];
                    set.Add(kind);
                }
        }

        foreach (var g in excel.GetSheet<GatheringItem>())
        {
            if (g.Item.RowId == 0 || !g.Item.Is<Item>() || !kinds.TryGetValue(g.RowId, out var set))
                continue;
            var level = g.GatheringItemLevel.ValueNullable;
            foreach (var kind in set)
                AddDistinct(_gathered, g.Item.RowId, new GatherLine(kind, level?.GatheringItemLevel ?? 0, level?.Stars ?? 0));
        }
    }

    private void ReadFishing(ExcelModule excel)
    {
        foreach (var spot in excel.GetSheet<FishingSpot>())
        {
            var place = spot.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            if (place.Length == 0)
                continue;
            foreach (var fish in spot.Item)
                if (fish.RowId > 0)
                    AddDistinct(_gathered, fish.RowId, new GatherLine($"Fishing · {place}", spot.GatheringLevel, 0));
        }
    }

    /// <summary>Shop row id (gil, special, FC credit — ids never overlap) → the NPCs offering it: directly in
    /// ENpcBase.ENpcData, or behind a TopicSelect menu, PreHandler, InclusionShop or CustomTalk script.</summary>
    private static Dictionary<uint, List<string>> ShopSellers(ExcelModule excel)
    {
        var sellers = new Dictionary<uint, List<string>>();
        var residents = excel.GetSheet<ENpcResident>();
        var special = excel.GetSheet<SpecialShop>();
        foreach (var npc in excel.GetSheet<ENpcBase>())
        {
            string? name = null;
            foreach (var data in npc.ENpcData)
                foreach (var shopId in Shops(data, special, 0))
                {
                    name ??= Title(residents.GetRowOrDefault(npc.RowId)?.Singular.ExtractText() ?? "");
                    if (name.Length > 0)
                        AddDistinct(sellers, shopId, name);
                }
        }
        return sellers;
    }

    private void ReadVendors(ExcelModule excel, Dictionary<uint, List<string>> sellers)
    {
        var shops = excel.GetSheet<GilShop>();
        foreach (var shop in excel.GetSubrowSheet<GilShopItem>())
        {
            if (!sellers.TryGetValue(shop.RowId, out var names))
            {
                var shopName = shops.GetRowOrDefault(shop.RowId)?.Name.ExtractText() ?? "";
                names = [shopName.Length > 0 ? shopName : UnnamedShop];
            }
            foreach (var row in shop)
                if (row.Item.RowId > 0)
                    foreach (var name in names)
                        AddDistinct(_vendors, row.Item.RowId, name);
        }

        // The nameless-shop placeholder only when nobody is named.
        foreach (var list in _vendors.Values.Where(l => l.Count > 1))
            list.Remove(UnnamedShop);
    }

    private const string UnnamedShop = "a gil shop";

    /// <summary>Quest rewards: guaranteed items, the pick-one options ("choice"), the currency reward, and the
    /// per-job rewards (relic steps, job quests) with what has to be handed in for them.</summary>
    private void ReadQuests(ExcelModule excel)
    {
        var rewards = new Dictionary<uint, List<string>>();
        var items = excel.GetSheet<Item>();
        var jobRewards = excel.GetSubrowSheet<QuestClassJobReward>();
        foreach (var quest in excel.GetSheet<Quest>())
        {
            var name = quest.Name.ExtractText().Trim();
            if (name.Length == 0)
                continue;
            var level = quest.ClassJobLevel.Count > 0 ? quest.ClassJobLevel[0] : 0;

            // ItemRewardType 6: Reward[0] is a QuestClassJobReward row, one subrow per job (checked offline
            // 2026-12-14: 115 quests; "A New Path of Resistance" → WAR gets Augmented Law's Order Labrys for
            // Law's Order Labrys).
            if (quest.ItemRewardType == 6 && jobRewards.GetRowOrDefault(quest.Reward[0].RowId) is { } perJob)
                foreach (var job in perJob)
                {
                    var needs = new List<string>();
                    for (var i = 0; i < job.RequiredItem.Count; i++)
                        if (job.RequiredItem[i].RowId > 0 && job.RequiredAmount[i] > 0)
                            needs.Add(items.GetRowOrDefault(job.RequiredItem[i].RowId)?.Name.ExtractText() ?? "");
                    var detail = string.Join(", ", new[]
                    {
                        level > 0 ? $"level {level}" : "",
                        job.ClassJobCategory.ValueNullable?.Name.ExtractText() ?? "",
                        needs.Count > 0 ? $"for {string.Join(" + ", needs)}" : "",
                    }.Where(p => p.Length > 0));
                    for (var i = 0; i < job.RewardItem.Count; i++)
                        if (job.RewardItem[i].RowId > 0 && job.RewardAmount[i] > 0)
                            AddDistinct(rewards, job.RewardItem[i].RowId, detail.Length > 0 ? $"{name} ({detail})" : name);
                }

            var choice = level > 0 ? $"{name} (level {level}, choice)" : $"{name} (choice)";
            if (level > 0)
                name += $" (level {level})";

            for (var i = 0; i < quest.Reward.Count; i++)
                if (quest.Reward[i].RowId > 0 && quest.Reward[i].Is<Item>() && quest.ItemCountReward[i] > 0)
                    AddDistinct(rewards, quest.Reward[i].RowId, name);
            for (var i = 0; i < quest.ItemCatalyst.Count; i++)
                if (quest.ItemCatalyst[i].RowId > 0 && quest.ItemCountCatalyst[i] > 0)
                    AddDistinct(rewards, quest.ItemCatalyst[i].RowId, name);
            for (var i = 0; i < quest.OptionalItemReward.Count; i++)
                if (quest.OptionalItemReward[i].RowId > 0 && quest.OptionalItemCountReward[i] > 0)
                    AddDistinct(rewards, quest.OptionalItemReward[i].RowId, choice);
            if (quest.CurrencyReward.RowId > 0 && quest.CurrencyRewardCount > 0)
                AddDistinct(rewards, quest.CurrencyReward.RowId, name);
        }
        foreach (var (item, names) in rewards)
            Add(_drops, item, new DropGroup("Quest rewards", names));
    }

    private void ReadDrops(ExcelModule excel, DropTables drops)
    {
        _tables = drops;

        // Destination already carries the sector letter: "the Rimilala Shelf (V)".
        var submarine = excel.GetSheet<SubmarineExploration>();
        Group("Submarine Exploration", drops.Submarine, id => submarine.GetRowOrDefault(id)?.Destination.ExtractText());
        var airship = excel.GetSheet<AirshipExplorationPoint>();
        Group("Airship Exploration", drops.Airship, id => airship.GetRowOrDefault(id)?.Name.ExtractText());
        var monsters = excel.GetSheet<BNpcName>();
        Group("Monsters", drops.Monsters, id => Title(monsters.GetRowOrDefault(id)?.Singular.ExtractText() ?? ""));
        var duties = excel.GetSheet<ContentFinderCondition>();
        Group("Duties", drops.Duties, id => Sentence(duties.GetRowOrDefault(id)?.Name.ExtractText() ?? ""));
        var fates = excel.GetSheet<Fate>();
        Group("FATEs", drops.Fates, id => fates.GetRowOrDefault(id)?.Name.ExtractText());
        var ventures = excel.GetSheet<RetainerTaskRandom>();
        Group("Retainer ventures", drops.Ventures, id => ventures.GetRowOrDefault(id)?.Name.ExtractText());

        foreach (var (item, coffers) in drops.FieldCoffers)
            Add(_drops, item, new DropGroup("Field operation coffers", coffers.Select(CofferName).Distinct().ToList()));
    }

    private void Group(string label, Dictionary<uint, List<uint>> table, Func<uint, string?> name)
    {
        var names = new Dictionary<uint, string>();
        foreach (var (item, ids) in table)
        {
            var list = new List<string>();
            foreach (var id in ids)
            {
                if (!names.TryGetValue(id, out var n))
                    names[id] = n = name(id) ?? "";
                if (n.Length > 0 && !list.Contains(n))
                    list.Add(n);
            }
            if (list.Count > 0)
                Add(_drops, item, new DropGroup(label, list));
        }
    }

    /// <summary>"Hydatos" / "Gold" → "Eureka Hydatos bunny coffer (Gold)"; "OccultNorthHornPot" → "Occult North Horn Pot (Gold)".</summary>
    private static string CofferName(CofferDrop c)
    {
        var place = c.Place is "Pagos" or "Pyros" or "Hydatos"
            ? $"Eureka {c.Place} bunny coffer"
            : System.Text.RegularExpressions.Regex.Replace(c.Place, "(?<=[a-z])(?=[A-Z])", " ");
        var chance = c.Chance is { } p ? $" {p:0.##}%" : "";
        return c.Chest.Length > 0 ? $"{place} ({c.Chest}){chance}" : place + chance;
    }

    /// <summary>Duty names start lower case in the sheet ("the Aurum Vale").</summary>
    private static string Sentence(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// SpecialShop (tomestones, scrips, tokens, seals), grand company seal shops and FC credit shops.
    /// Only special shops an NPC offers are read: the sheet also holds test shops ("Currency Test", "Items in
    /// Development") and retired ones whose costs no longer mean what they say — none of those has an NPC
    /// (1,038 of 1,218 shops with items are reachable, 2026-12-14).
    /// </summary>
    private void ReadCurrencyShops(ExcelModule excel, Dictionary<uint, List<string>> sellers)
    {
        // CostType 2: the cost id is a Tomestones row (1 = Poetics, the rest rotate each patch) → its item.
        var tomestones = new Dictionary<uint, uint>();
        foreach (var t in excel.GetSheet<TomestonesItem>())
            if (t.Tomestones.RowId > 0 && t.Item.RowId > 0)
                tomestones[t.Tomestones.RowId] = t.Item.RowId;

        var offers = new Dictionary<string, (List<(uint, int)> Gets, List<(uint, int)> Costs, List<string> Sellers)>();
        void Offer(List<(uint, int)> gets, List<(uint, int)> costs, IEnumerable<string> names)
        {
            if (gets.Count == 0 || costs.Count == 0)
                return;
            var key = $"{string.Join(';', gets)}<{string.Join(';', costs)}";
            if (!offers.TryGetValue(key, out var offer))
                offers[key] = offer = (gets, costs, []);
            foreach (var name in names)
                if (name.Length > 0 && !offer.Sellers.Contains(name))
                    offer.Sellers.Add(name);
        }

        foreach (var shop in excel.GetSheet<SpecialShop>())
        {
            if (!sellers.TryGetValue(shop.RowId, out var names))
                continue;
            foreach (var entry in shop.Item)
            {
                var gets = new List<(uint, int)>();
                foreach (var r in entry.ReceiveItems)
                    if (r.Item.RowId > 0)
                        gets.Add((r.Item.RowId, (int)r.ReceiveCount));
                if (gets.Count == 0)
                    continue;
                var costs = new List<(uint, int)>();
                foreach (var c in entry.ItemCosts)
                    if (CostItem(c.CostType, c.ItemCost.RowId, tomestones) is > 0 and var id)
                        costs.Add((id, (int)c.CurrencyCost));
                Offer(gets, costs, names);
            }
        }

        // Grand company seals: Storm / Serpent / Flame Seal are items 20 / 21 / 22 (company 1 / 2 / 3).
        var categories = excel.GetSheet<GCScripShopCategory>();
        foreach (var category in excel.GetSubrowSheet<GCScripShopItem>())
        {
            if (categories.GetRowOrDefault(category.RowId)?.GrandCompany is not { RowId: >= 1 and <= 3 } company)
                continue;
            foreach (var row in category)
                if (row.Item.RowId > 0 && row.CostGCSeals > 0)
                    Offer([(row.Item.RowId, 1)], [(19 + company.RowId, (int)row.CostGCSeals)], [company.ValueNullable?.Name.ExtractText() ?? ""]);
        }

        foreach (var shop in excel.GetSheet<FccShop>())
            foreach (var row in shop.ItemData)
                if (row.Item.RowId > 0 && row.Cost > 0)
                    Offer([(row.Item.RowId, 1)], [(CompanyCredits, (int)row.Cost)], sellers.GetValueOrDefault(shop.RowId) ?? [shop.Name.ExtractText()]);

        foreach (var (gets, costs, names) in offers.Values)
        {
            var seller = string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" +{names.Count - 3}" : "");
            var offer = new ShopOffer(gets, costs, seller);
            foreach (var id in gets.Select(g => g.Item1).Distinct())
                Add(_boughtWith, id, offer);
            foreach (var id in costs.Select(c => c.Item1).Distinct())
                if (id != Gil)
                    Add(_buys, id, offer);
        }
    }

    /// <summary>
    /// What a SpecialShop cost id means, by its CostType (surveyed 2026-12-14): 2 = Tomestones row; 3 = scrip slot
    /// (2 / 4 = Purple Crafters' / Gatherers' Scrip, 6 / 7 = Orange — not in any sheet; the slots' shops are the
    /// purple and orange scrip exchanges, items 33913 / 33914 / 41784 / 41785); anything else = a real item id.
    /// 0 = unknown slot, cost dropped.
    /// </summary>
    private static uint CostItem(byte costType, uint id, Dictionary<uint, uint> tomestones) => costType switch
    {
        2 => tomestones.GetValueOrDefault(id),
        3 => id switch { 2 => 33913, 4 => 33914, 6 => 41784, 7 => 41785, _ => 0 },
        _ => id,
    };

    private static IEnumerable<uint> Shops(RowRef data, Lumina.Excel.ExcelSheet<SpecialShop> special, int depth)
    {
        if (data.RowId == 0 || depth > 3)
            yield break;
        if (data.TryGetValue<GilShop>(out var gil))
            yield return gil.RowId;
        else if (data.TryGetValue<SpecialShop>(out var shop))
            yield return shop.RowId;
        else if (data.TryGetValue<FccShop>(out var fcc))
            yield return fcc.RowId;
        else if (data.TryGetValue<PreHandler>(out var pre))
        {
            foreach (var id in Shops(pre.Target, special, depth + 1))
                yield return id;
        }
        else if (data.TryGetValue<TopicSelect>(out var topic))
        {
            foreach (var entry in topic.Shop)
                foreach (var id in Shops(entry, special, depth + 1))
                    yield return id;
        }
        else if (data.TryGetValue<InclusionShop>(out var inclusion))
        {
            foreach (var category in inclusion.Category)
                foreach (var series in category.ValueNullable?.InclusionShopSeries.ValueNullable ?? default)
                    if (series.SpecialShop.RowId > 0)
                        yield return series.SpecialShop.RowId;
        }
        else if (data.TryGetValue<CustomTalk>(out var talk))
        {
            // Scripted vendors name their shops as script arguments.
            foreach (var script in talk.Script)
                if (special.GetRowOrDefault(script.ScriptArg) is { } viaScript)
                    yield return viaScript.RowId;
        }
    }

    /// <summary>"material supplier" → "Material Supplier" (ENpcResident.Singular is lower case for generic NPCs).</summary>
    private static string Title(string s) =>
        string.Join(' ', s.Split(' ').Select(Sentence)); // not ToTitleCase: it turns "12th" into "12Th"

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
