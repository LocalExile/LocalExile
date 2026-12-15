using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// Vendor-specific quest/class gem membership from the reviewed snapshot, joined to native quest offers.
/// Siosa and campaign Lilly use their own all-class unlocks; hard mode keeps its native gem index.
/// </summary>
public sealed class GemVendorStock
{
    public sealed record Offer(string Vendor, string BaseTypeId, string? RequiredFlag = null,
        int? ClassRow = null, int MinimumLevel = 1, bool HardMode = false);

    static readonly GameEvent<Func<Offer>> overlays = new();

    public static IDisposable Register(string owner, Offer offer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(offer.Vendor);
        ArgumentException.ThrowIfNullOrWhiteSpace(offer.BaseTypeId);
        return GameEventOwners.Own(owner, overlays.Add(owner, () => offer));
    }

    readonly ItemCatalog items;
    readonly QuestRewardCatalog rewards;
    readonly NpcCatalog npcs;
    readonly SkillCatalog skills;
    readonly string folder;

    public GemVendorStock(ItemCatalog items, QuestRewardCatalog rewards, NpcCatalog npcs, SkillCatalog skills, string folder = "data")
    {
        this.items = items;
        this.rewards = rewards;
        this.npcs = npcs;
        this.skills = skills;
        this.folder = folder;
        hardModeRows = HardModeGemRows(folder);
        sellable = new[] { false, true }
            .SelectMany(support => new[] { 1, 2, 3, 4 }.SelectMany(colour => items.ShopGems(colour, support)))
            .ToDictionary(t => t.Id,t => t.Row,StringComparer.Ordinal);
        act1To3OffersByBase = VendorCatalog.Default is not null ? BuildAct1To3Offers(VendorCatalog.Default) : null;
    }

    static Dictionary<string, int[]> BuildAct1To3Offers(VendorCatalog catalog)
    {
        var map = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (string vendor in new[] { "Nessa", "Yeena", "Clarissa" })
            foreach (var rule in catalog.Gems(vendor))
            {
                if (rule.Offers.Length == 0) continue;
                if (!map.TryGetValue(rule.Base, out var offers)) map[rule.Base] = offers = [];
                foreach (int offer in rule.Offers) offers.Add(offer);
            }
        return map.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal);
    }

    // Cache immutable catalogues, never character stock: quest/class/rule filters are evaluated on every open.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemCatalog,
        System.Collections.Concurrent.ConcurrentDictionary<(NpcCatalog Npcs, SkillCatalog Skills, bool Hard, bool Supports),
            Lazy<GemVendorStock>>> Cache = new();

    public static GemVendorStock For(ItemCatalog items, NpcCatalog npcs, SkillCatalog skills,
        bool hardMode = false, bool supportGems = true) => Cache.GetOrCreateValue(items)
        .GetOrAdd((npcs,skills,hardMode,supportGems), key => new(() => new(items,
            QuestRewardCatalog.Load(hardMode:key.Hard,supportGems:key.Supports),key.Npcs,key.Skills))).Value;

    static readonly string[] CurrencyIds =
    [
        "Metadata/Items/Currency/CurrencyIdentification", "Metadata/Items/Currency/CurrencyUpgradeToMagic",
        "Metadata/Items/Currency/CurrencyRerollMagic", "Metadata/Items/Currency/CurrencyUpgradeRandomly",
        "Metadata/Items/Currency/CurrencyUpgradeToRare",
    ];
    /// <summary>Campaign Lilly's gem shop opens with this flag (a6q4 "Fallen from Grace").</summary>
    public const string LillyUnlock = "UnlockedLillyGemShop";

    /// <summary>Siosa sells after a3q12 "A Fixture of Fate".</summary>
    public const string SiosaUnlock = "a3q12-DeliveredPages";

    /// <summary>The currency/flask/jewellery vendors that also sell gems (poedb "Vendor" roles), by NPCs.dat Id.
    /// Lani has no gem tab in retail (Act 5/10/Epilogue).</summary>
    static readonly HashSet<string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/NPC/Act1/Nessa", "Metadata/NPC/Act2/Yeena", "Metadata/NPC/Act3/ClarissaTown",
        "Metadata/NPC/Act4/PetarusVanja", "Metadata/NPC/Act6/Lilly",
        "Metadata/NPC/Act7/YeenaTown", "Metadata/NPC/Act8/ClarissaTown", "Metadata/NPC/Act9/PetarusVanja",
        "Metadata/NPC/Act10/Lilly", "Metadata/NPC/Epilogue/Lilly", "Metadata/NPC/Epilogue/Lilly2",
        "Metadata/NPC/Epilogue/LillyHideout", "Metadata/NPC/Act3/Siosa",
    };

    public static bool Sells(string npcId) => Vendors.Contains(npcId);

    readonly Dictionary<string,int> sellable;
    readonly IReadOnlySet<int> hardModeRows;
    volatile Dictionary<string, int[]>? act1To3OffersByBase;

    /// <summary>The NPC's gem stock at character level/quest state: BaseItemTypes rows, in row order. Empty before the
    /// character has completed a quest that offers gems (or when campaign Lilly/Siosa's unlock is missing).
    /// Hideout Lilly serves every character who can visit her; her availability is the hideout unlock.</summary>
    public IReadOnlyList<int> Stock(string npcId, int classRow, IReadOnlySet<string> flags, bool hardMode = false, int level = 100, LeagueRules? rules = null)
    {
        bool hideoutLilly = npcId.Equals("Metadata/NPC/Epilogue/LillyHideout",StringComparison.OrdinalIgnoreCase);
        bool lilly = npcId.EndsWith("/Lilly", StringComparison.OrdinalIgnoreCase)
            || npcId.EndsWith("/Lilly2", StringComparison.OrdinalIgnoreCase)
            || npcId.EndsWith("/LillyHideout", StringComparison.OrdinalIgnoreCase);
        bool siosa = npcId.EndsWith("/Siosa", StringComparison.OrdinalIgnoreCase);
        if (!Sells(npcId)) return [];
        if ((lilly && !hideoutLilly && !flags.Contains(LillyUnlock)) || (siosa && !flags.Contains(SiosaUnlock))) return [];
        rules ??= LeagueRules.Standard;
        if (!rules.SellsGemsAt(npcId)) return [];
        IEnumerable<int> AdditionalRows()
        {
            if (!overlays.Any) yield break;
            string name = lilly ? "Lilly" : npcId.Split('/')[^1].Replace("Town", "", StringComparison.Ordinal);
            foreach (var read in overlays.All)
            {
                var offer = read();
                if (offer.HardMode != hardMode || level < offer.MinimumLevel
                    || offer.ClassRow is int required && required != classRow
                    || offer.RequiredFlag is string flag && !flags.Contains(flag)
                    || !(offer.Vendor.Equals(name, StringComparison.OrdinalIgnoreCase)
                        || offer.Vendor.Equals(npcId, StringComparison.OrdinalIgnoreCase))) continue;
                if (items.ById(offer.BaseTypeId) is { Supported: true } type
                    && items.Gem(type) is { Variants.Count: > 0 } gem
                    && rules.AllowsGemEffect(skills.EffectId(gem.Variants[0].Effect))) yield return type.Row;
            }
        }
        // The HardMode index lists what its vendor exchanges.
        if (hardMode)
            return [.. sellable.Values.Intersect(hardModeRows).Union(AdditionalRows()).Where(row => items.Row(row) is { } type
                && rules.AllowsGemBase(type.Id)
                && items.Gem(type) is { Variants.Count: > 0 } gem && (rules.SellsSupportGems || !gem.IsSupport)
                && skills.PlayerLevelReq(gem.Variant(0).Effect, 1) <= level).Order()];
        if (lilly) return Filter((VendorCatalog.Default?.Gems("Lilly Roth") ?? [])
            .Where(rule => sellable.ContainsKey(rule.Base)).Select(rule => sellable[rule.Base]).Distinct().Order());
        var available = npcs.AvailableOrNextRewards(flags);
        bool Done(int row) => available.Contains(row) || rewards.Find(row)?.TakenFlag is { } taken && flags.Contains(taken);
        string vendor = npcId.Contains("/Act1/") ? "Nessa" : npcId.Contains("/Act2/") ? "Yeena"
            : npcId.Contains("/Act3/") ? "Clarissa" : npcId.Contains("/Act4/") ? "Petarus and Vanja" : "";
        if (siosa) vendor = "Siosa";
        var catalog = VendorCatalog.Default;
        if (catalog is null) return Filter([]);
        var act1To3Offers = act1To3OffersByBase;
        if (act1To3Offers is null)
            act1To3OffersByBase = act1To3Offers = BuildAct1To3Offers(catalog);
        var selected = siosa
            // Siosa's reviewed snapshot omits 6 Act 1-3 vendor gems (Alchemist's Mark, Galvanic Field, Holy Hammers,
            // Lightning Conduit, Volcanic Fissure, Overcharge Support); union Act 1-3 vendors so quest-gated Act 1-3 gems
            // are complete across all classes.
            ? catalog.Gems("Siosa")
                .Concat(new[] { "Nessa", "Yeena", "Clarissa" }.SelectMany(catalog.Gems))
                .DistinctBy(r => r.Base, StringComparer.Ordinal)
            : vendor.Length > 0 ? catalog.Gems(vendor)
                : new[] { "Nessa", "Yeena", "Clarissa", "Petarus and Vanja" }.SelectMany(catalog.Gems);
        var rows = new SortedSet<int>();
        foreach (var rule in selected)
        {
            bool unlocked = siosa
                // Siosa sells all classes' Act 1-3 gems only once their Act 1-3 quest offers are completed;
                // Library-exclusive gems without Act 1-3 vendor offers unlock from Siosa's own a3q12 quest.
                ? (act1To3Offers is null || !act1To3Offers.TryGetValue(rule.Base, out var questOffers) || questOffers.Any(Done))
                : (rule.Class == classRow && rule.Offers.Any(Done));
            if (unlocked && sellable.TryGetValue(rule.Base, out int row)) rows.Add(row);
        }
        return Filter(rows);

        IReadOnlyList<int> Filter(IEnumerable<int> selectedRows) => [.. selectedRows.Union(AdditionalRows()).Order().Where(row =>
            items.Row(row) is { } type && rules.AllowsGemBase(type.Id)
            && (rules.SellsSupportGems || items.Gem(type)?.IsSupport != true)
            && (!rules.GemVendorsFollowLevel
                || items.Gem(type) is { Variants.Count: > 0 } gem && skills.PlayerLevelReq(gem.Variant(0).Effect, 1) <= level))];
    }

    static IReadOnlySet<int> HardModeGemRows(string folder)
    {
        if (!ClientTables.Has("SkillGems") || !ClientTables.Has("IndexableSkillGems")) return new HashSet<int>();
        var gems = ClientTables.Table("SkillGems");
        return ClientTables.Table("IndexableSkillGems").Where(r => !r.IsNull("IndexRuthless"))
            .SelectMany(r => r.Ints("SkillGem2"))
            .Where(row => row >= 0 && row < gems.Count)
            .Select(row => gems[row].Int("BaseItemTypesKey")).ToHashSet();
    }

    /// <summary>A vendor's price for one unlevelled gem: the currency by the gem's level-1 character level requirement
    /// (the official vendor tiers: 1–7 Scroll of Wisdom, 8–15 Orb of Transmutation, 16–27 Orb of Alteration, 28–37 Orb of
    /// Chance, 38+ Orb of Alchemy), one of it.</summary>
    public (string Currency, int Amount) Price(ItemCatalog.BaseType type)
    {
        int required = items.Gem(type) is { Variants.Count: > 0 } gem ? skills.PlayerLevelReq(gem.Variant(0).Effect, 1) : 0;
        return (CurrencyIds[Tier(required)], 1);
    }

    public static int Tier(int requiredLevel) =>
        requiredLevel <= 7 ? 0 : requiredLevel <= 15 ? 1 : requiredLevel <= 27 ? 2 : requiredLevel <= 37 ? 3 : 4;
}
