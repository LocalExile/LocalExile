using GameServer.Core.Protocol.Instance;

public static class AbyssJewels
{
    public const string StygianVise = "Metadata/Items/Belts/BeltAbyss";

    // The Assembled Eye base belongs to Reclaimed Malevolence and has no ordinary affixes.
    public static bool CanRollAffixes(ItemCatalog.BaseType type) =>
        type.Class == "AbyssJewel" && !type.Tags.Contains("abyss_jewel_special");

    // Before #2740 ordinary rewards could use the historic-only base. A stash tab may be read
    // repeatedly before its next write, so the same saved jewel must always give the same roll.
    static readonly string[] EyeFamilies = ["Melee", "Ranged", "Caster", "Summoner"];

    internal static Item RecoverEmptyEye(Item item, ItemCatalog catalog)
    {
        if (item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare) || item.Mods.Count != 0
            || item.ItemLevel == 0 || item.StackSize != 1 || item.FracturedCount != 0) return item;

        uint seed = item.TypeHash ^ ((uint)item.ItemLevel << 8) ^ (uint)item.Rarity;
        foreach (uint word in item.NameWords) seed = unchecked(seed * 16777619u ^ word);
        var random = new Random(unchecked((int)seed));
        int start = random.Next(EyeFamilies.Length);
        for (int i = 0; i < EyeFamilies.Length; i++)
        {
            string family = EyeFamilies[(start + i) % EyeFamilies.Length];
            if (catalog.ById("Metadata/Items/Jewels/JewelAbyss" + family) is not { Supported: true } type
                || !CanRollAffixes(type) || type.DropLevel > item.ItemLevel) continue;

            var eye = item with
            {
                TypeHash = type.Hash, Components = type.Components, VisualIdentity = type.VisualIdentity,
            };
            var rolled = catalog.RecoveryRolls.Roll(eye, item.Rarity, random);
            if (rolled.Mods.Any(m => m.Section == ModSection.Explicit))
                return eye with
                {
                    Mods = rolled.Mods, NameWords = item.NameWords.Count > 0 ? item.NameWords : rolled.NameWords,
                };
        }
        return item;
    }

    public static bool Is(Item jewel, ItemCatalog catalog) => catalog.ByHash(jewel.TypeHash)?.Class == "AbyssJewel";

    public static Item StygianSockets(Item item, IReadOnlyDictionary<uint, int> local)
    {
        int count = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXAbyssSockets), 0, SocketLayout.MaximumSockets);
        return item with { Sockets = [.. Enumerable.Repeat(new ItemSocket(SocketColour.Abyss), count)], Links = null };
    }

    public static Item EquipmentSockets(Item item, ItemCatalog.BaseType type, ItemCatalog catalog,
        IReadOnlyDictionary<uint, int> local, Random random)
    {
        int capacity = CurrencyEffects.SocketCapacity(item, type);
        int eyes = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXAbyssSockets), 0, capacity);
        var sockets = new List<ItemSocket>();
        if (!local.ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets))
        {
            var ordinary = catalog.DefaultSockets(type, item.ItemLevel, item.Quality, random,
                local.ContainsKey(Stat.LocalSocketsCannotBeWhite)).Sockets;
            sockets.AddRange(ordinary.Take(Math.Max(0, Math.Min(capacity, ordinary.Count) - eyes)));
        }
        int normal = sockets.Count;
        sockets.AddRange(Enumerable.Repeat(new ItemSocket(SocketColour.Abyss), eyes));
        return item with { Sockets = sockets, Links = normal > 1 ? [(byte)normal, .. Enumerable.Repeat((byte)1, eyes)] : null };
    }

    static readonly string[] AbyssJewelScaledStatInputs = ["base_value", "effect_pct"];

    static int ScaleJewelStat(int value, int effect, bool hasOverrides)
    {
        int code = RadiusJewelCatalogue.ScaleEffect(value, effect);
        return !hasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of("wave11_abyss_jewel_scaled_stat", code,
                AbyssJewelScaledStatInputs, [value, effect])), int.MinValue, int.MaxValue);
    }

    // Equipment and its socket contents share activation. The projected rolls never change the saved jewel.
    public static IEnumerable<Item> Sources(IEnumerable<Item> active, ItemCatalog catalog)
    {
        bool hasOverrides = Quantities.HasOverrides;
        foreach (var item in active)
        {
            yield return item;
            foreach (var socket in item.Sockets)
            {
                if (socket is not { Colour: SocketColour.Abyss, Gem: { } jewel }
                    || catalog.ByHash(jewel.TypeHash) is not { Class: "AbyssJewel" } type) continue;
                var (all, eye) = ItemModStats.LocalValuePair(item, catalog.Mods,
                    Stat.LocalSocketedAbyssJewelEffectPlusPct, EyeEffectStat(type.Id, jewel.Rarity));
                int effect = all + eye;
                yield return effect == 0 ? jewel : jewel with
                {
                    Mods = [.. jewel.Mods.Select(mod => catalog.Mods.ByHash(mod.Hash) is { } row ? mod with
                    {
                        Values = [.. mod.Values.Select((value, n) => n < row.Stats.Count && !row.Stats[n].Local
                            ? ScaleJewelStat(value, effect, hasOverrides) : value)],
                    } : mod)],
                };
            }
        }
    }

    /// <summary>The Mirage's Stygian Vise prefixes (<c>Mods</c> MagicSearchingJewelEffect..RareGhastlyJewelEffect): more
    /// effect for one family and rarity of Eye Jewel (Searching = ranged, Murderous = melee, Hypnotic = caster, Ghastly =
    /// minion). 0 for the jewels none of them names.</summary>
    static uint EyeEffectStat(string type, ItemRarity rarity) => (type, rarity) switch
    {
        ("Metadata/Items/Jewels/JewelAbyssRanged", ItemRarity.Magic) => Stat.LocalSocketedMagicSearchingJewelEffectPlusPct,
        ("Metadata/Items/Jewels/JewelAbyssMelee", ItemRarity.Magic) => Stat.LocalSocketedMagicMurderousJewelEffectPlusPct,
        ("Metadata/Items/Jewels/JewelAbyssCaster", ItemRarity.Magic) => Stat.LocalSocketedMagicHypnoticJewelEffectPlusPct,
        ("Metadata/Items/Jewels/JewelAbyssSummoner", ItemRarity.Magic) => Stat.LocalSocketedMagicGhastlyJewelEffectPlusPct,
        ("Metadata/Items/Jewels/JewelAbyssRanged", ItemRarity.Rare) => Stat.LocalSocketedRareSearchingJewelEffectPlusPct,
        ("Metadata/Items/Jewels/JewelAbyssMelee", ItemRarity.Rare) => Stat.LocalSocketedRareMurderousJewelEffectPlusPct,
        ("Metadata/Items/Jewels/JewelAbyssCaster", ItemRarity.Rare) => Stat.LocalSocketedRareHypnoticJewelEffectPlusPct,
        ("Metadata/Items/Jewels/JewelAbyssSummoner", ItemRarity.Rare) => Stat.LocalSocketedRareGhastlyJewelEffectPlusPct,
        _ => 0,
    };

    public static void Count(IReadOnlyList<Item> active, ItemCatalog catalog, StatCatalog stats, Dictionary<uint, int> sources)
    {
        var kinds = new HashSet<string>();
        void Add(uint stat)
        {
            if (stat is var key) sources[key] = sources.GetValueOrDefault(key) + 1;
        }
        foreach (var item in active)
        {
            if (catalog.ByHash(item.TypeHash) is not { Class: "AbyssJewel" } type) continue;
            Add(Stat.NumberOfAbyssJewels);
            if (item.Rarity is ItemRarity.Magic or ItemRarity.Rare or ItemRarity.Unique)
                Add(Stat.Of($"number_of_{item.Rarity.ToString().ToLowerInvariant()}_abyss_jewels"));
            string? kind = type.Id switch
            {
                "Metadata/Items/Jewels/JewelAbyssMelee" => "melee",
                "Metadata/Items/Jewels/JewelAbyssRanged" => "ranged",
                "Metadata/Items/Jewels/JewelAbyssCaster" => "caster",
                "Metadata/Items/Jewels/JewelAbyssSummoner" => "minion",
                _ => null,
            };
            if (kind is null) continue;
            Add(Stat.Of($"number_of_{kind}_abyss_jewels"));
            if (kinds.Add(kind)) Add(Stat.NumberOfAbyssJewelTypes);
        }
    }
}
