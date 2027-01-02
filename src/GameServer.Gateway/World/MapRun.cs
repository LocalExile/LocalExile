using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// What a map device activation puts on the instance (21-hideouts.md §5): the map item's affixes and quality, plus the
/// scarabs and fragments' MapFragmentMods. Recipes without a map (Maven's Writ, four Sacrifice fragments) open their
/// MapDeviceRecipes area instead.
/// </summary>
public sealed class MapMods
{
    public static readonly MapMods None = new(new Dictionary<uint, int>());

    public MapMods(IReadOnlyDictionary<uint, int> stats, int quality = 0)
    {
        Stats = stats;
        Quality = Math.Clamp(quality, 0, 100);
    }

    public IReadOnlyDictionary<uint, int> Stats { get; }
    public int Quality { get; }

    /// <summary>What the area stats are composed from (InstanceEvents.AreaStats): each explicit (prefix / suffix) mod's
    /// stats on its own (they are scaled one by one, truncated, before summing), the implicit, enchant and quality stats,
    /// the fragments' MapFragmentMods stats; how many explicit mods, fragments and scarabs, the scarabs by kind
    /// ("divination", "harvest", …), the map's rarity and corruption. <see cref="Stats"/> is their flat sum.</summary>
    public IReadOnlyList<IReadOnlyDictionary<uint, int>> ExplicitMods { get; init; } = [];
    /// <summary>Parallel to <see cref="ExplicitMods"/>: <c>Mods.GenerationType</c> (1 = Prefix, 2 = Suffix) so map
    /// prefix/suffix-only modifiers (Scarab of the Sinistral / Dextral) scale or suppress each side accurately.</summary>
    public IReadOnlyList<int> ExplicitModKinds { get; init; } = [];
    public IReadOnlyDictionary<uint, int> Implicit { get; init; } = new Dictionary<uint, int>();
    public IReadOnlyDictionary<uint, int> Fragments { get; init; } = new Dictionary<uint, int>();
    public int FragmentCount { get; init; }
    public int ScarabCount { get; init; }
    public IReadOnlyDictionary<string, int> ScarabKinds { get; init; } = new Dictionary<string, int>();
    public ItemRarity MapRarity { get; init; }
    public bool Corrupted { get; init; }
    /// <summary>The Atlas passive families the map counts as held beside the opener's tree ("blight", "harvest", the
    /// second part of a node's id): what a module's own sources of those families' stats name. A family's league block is
    /// carried once, whoever holds it.</summary>
    public IReadOnlySet<string> AtlasFamilies { get; init; } = System.Collections.Frozen.FrozenSet<string>.Empty;
    /// <summary>Named, non-numeric map content selected by modules before device payment.</summary>
    public IReadOnlySet<string> ContentFlags { get; init; } = System.Collections.Frozen.FrozenSet<string>.Empty;

    public int Get(uint id) => Stats.GetValueOrDefault(id);

    /// <summary>Replaces one fragment contribution while preserving every other map source.</summary>
    public MapMods WithFragmentStat(uint id, int value) => WithFragmentStats(new Dictionary<uint, int> { [id] = value });

    public MapMods WithContentFlags(IEnumerable<string> flags) => Copy(Stats, Fragments, ContentFlags.Concat(flags).ToHashSet(StringComparer.Ordinal));

    public MapMods WithFragmentStats(IReadOnlyDictionary<uint, int> values)
    {
        var fragments = Fragments.ToDictionary();
        var stats = Stats.ToDictionary();
        foreach (var (id, value) in values)
        {
            stats[id] = checked(stats.GetValueOrDefault(id) - fragments.GetValueOrDefault(id) + value);
            fragments[id] = value;
        }
        return Copy(stats, fragments, ContentFlags);
    }

    MapMods Copy(IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> fragments, IReadOnlySet<string> flags) => new(stats, Quality)
    {
        ExplicitMods = ExplicitMods, ExplicitModKinds = ExplicitModKinds, Implicit = Implicit, Fragments = fragments,
        FragmentCount = FragmentCount, ScarabCount = ScarabCount, ScarabKinds = ScarabKinds,
        MapRarity = MapRarity, Corrupted = Corrupted, AtlasFamilies = AtlasFamilies, ContentFlags = flags,
    };

    public int Quantity => Get(Stat.MapItemDropQuantityPlusPct) + Get(Stat.MapImplicitItemDropQuantityPlusPct)
        + Get(Stat.MapUnscaledItemDropQuantityPlusPct);

    public int Rarity => Get(Stat.MapItemDropRarityPlusPct) + Get(Stat.MapImplicitItemDropRarityPlusPct)
        + Get(Stat.MapUnscaledItemDropRarityPlusPct)
        + (Get(Stat.MapItemDropQualityAlsoAppliesToMapItemDropRarity) > 0 ? Quality : 0);

    public int PackSize => Get(Stat.MapPackSizePlusPct) + Get(Stat.MapImplicitPackSizePlusPct)
        + Get(Stat.MapUnscaledPackSizePlusPct);

    public int MonsterLife => Get(Stat.MapMonstersLifePlusPct);
    public int MonsterDamage => Get(Stat.MapMonstersDamagePlusPct);
    public int ExtraRarePacks => Math.Max(0, Get(Stat.MapContainsXAdditionalRarePacks));
    public int ExtraMagicPacks => Math.Max(0, Get(Stat.MapContainsXAdditionalMagicPacks) + PacksDropCards);
    public int ExtraNormalPacks => Math.Max(0, Get(Stat.MapContainsXAdditionalNormalPacks));
    /// <summary>Extra magic packs whose monsters drop cards (the Divination Scarabs').</summary>
    public int PacksDropCards => Get(Stat.MapXMagicPacksDropCardsFromArea);
    public int CardDropChance => SumWhere(id => id.Contains("divination_card", StringComparison.OrdinalIgnoreCase)
        && id.Contains("chance", StringComparison.OrdinalIgnoreCase));
    public int ScarabDropChance => SumWhere(id => id.Contains("scarab", StringComparison.OrdinalIgnoreCase)
        && id.Contains("drop_chance", StringComparison.OrdinalIgnoreCase));
    public int CurrencyDropChance => SumWhere(id => id.Contains("currency", StringComparison.OrdinalIgnoreCase)
        && id.Contains("drop_chance", StringComparison.OrdinalIgnoreCase)
        && !id.Contains("divination", StringComparison.OrdinalIgnoreCase));

    int SumWhere(Func<string, bool> match) => Stats.Where(kv => match(Program.Stats.Name(kv.Key))).Sum(kv => kv.Value);
    public int RarePackIncrease => Get(Stat.MapNumberOfRarePacksPlusPct);
    public int MagicPackIncrease => Get(Stat.MapNumberOfMagicPacksPlusPct);

    public double QuantityFactor => Math.Max(0, 100 + Quantity) / 100.0;
    public double PackSizeFactor => Math.Max(0, 100 + PackSize) / 100.0;
    public double MagicPackSizeFactor => Math.Max(0, 100 + Get(Stat.MapMagicPackSizePlusPct)) / 100.0;

    public AreaPopulation.PackScale Packs =>
        new(PackSizeFactor, ExtraNormalPacks, ExtraMagicPacks, ExtraRarePacks, RarePackIncrease, MagicPackIncrease)
        {
            // "Area contains unbridged gaps to cross" (Pillars of Arun): players cross them with movement skills.
            UnbridgedGaps = Get(Stat.MapDisplayAreaContainsUnbridgedGapsToCross) > 0,
            AreaCardPacks = Math.Clamp(PacksDropCards, 0, ExtraMagicPacks),
            MagicPackSize = MagicPackSizeFactor,
            UpgradeToMagic = Get(Stat.MapUpgradeXPacksToMagic),
        };

    /// <summary>Folded into a spawned monster's life and hit (maximum_life_+% / damage_+%).</summary>
    public Dictionary<uint, int> MonsterEffectStats()
    {
        var extra = new Dictionary<uint, int>();
        if (MonsterLife != 0) extra[Stat.MaximumLifePlusPct] = MonsterLife;
        if (MonsterDamage != 0) extra[Stat.DamagePlusPct] = MonsterDamage;
        if (Get(Stat.MapMonsterDamageTakenPlusPctFinalFromAtlasKeystone) is int taken and not 0)
            extra[Stat.MapMonsterDamageTakenPlusPctFinalFromAtlasKeystone] = taken;
        // The map tier's hidden more life and damage (the area stats' tier block).
        foreach (uint hidden in new[] { MonsterModCatalog.MapHiddenLifeStat, MonsterModCatalog.MapHiddenDamageStat })
            if (Get(hidden) is int more and not 0) extra[hidden] = more;
        return extra;
    }

    public override string ToString() =>
        $"qty {Quantity:+#;-#;0}% rar {Rarity:+#;-#;0}% pack {PackSize:+#;-#;0}% q{Quality}";
}

/// <summary>MapFragmentMods.dat and MapDeviceRecipes.dat for one device activation.</summary>
public sealed class MapRunCatalog
{
    public sealed record Fragment(int Family, int Limit, int MinAreaLevel, IReadOnlyList<int> ModRows);

    public sealed record Recipe(string Id, IReadOnlyList<int> Items, bool AnyOne, int WorldArea, int AreaLevel,
        IReadOnlyList<int> ModRows)
    {
        /// <summary>MapDeviceRecipes.MicrotransactionPortalVariation as the 0x8f Index; 0 none. An init property so the
        /// constructor and Deconstruct mods compiled against stay as they were.</summary>
        public ushort PortalVariation { get; init; }
        /// <summary>MapDeviceRecipes.__col11: legacy single-fragment Vaal/Mortal recipe rows. Since 3.28 these
        /// fragments enhance a map or form a full set; the single-fragment row cannot open an area.</summary>
        public bool MapModifierFragment { get; init; }
    }

    readonly Dictionary<int, Fragment> _fragments;
    readonly List<Recipe> _recipes;
    readonly Dictionary<int, ushort> _portalByArea = [];
    readonly Dictionary<int, (int Scale, IReadOnlyList<uint> Stats)> _qualityTypes;
    readonly Dictionary<int, string> _scarabKindByBaseRow;
    readonly int? _defaultQualityType;

    public MapRunCatalog(IReadOnlyDictionary<int, Fragment> fragments, IReadOnlyList<Recipe> recipes,
        IReadOnlyDictionary<int, (int Scale, IReadOnlyList<uint> Stats)>? qualityTypes = null)
    {
        _fragments = new(fragments);
        _recipes = [.. recipes];
        foreach (var r in _recipes)
            if (r.PortalVariation != 0) _portalByArea.TryAdd(r.WorldArea, r.PortalVariation);
        _qualityTypes = qualityTypes is null ? [] : new(qualityTypes);
        _scarabKindByBaseRow = LoadScarabKinds();
        _defaultQualityType = _qualityTypes
            .Where(kv => kv.Value.Stats.Any(s => Program.Stats.Name(s).Contains("item_drop_quantity", StringComparison.OrdinalIgnoreCase)))
            .Select(kv => (int?)kv.Key).FirstOrDefault();
    }

    static Dictionary<int, string> LoadScarabKinds()
    {
        var map = new Dictionary<int, string>();
        if (!ClientTables.Has("Scarabs") || !ClientTables.Has("ScarabTypes")) return map;
        var types = ClientTables.Table("ScarabTypes").ToArray();
        foreach (var row in ClientTables.Table("Scarabs"))
        {
            if (row.IntOrNull("Type") is not int t || t < 0 || t >= types.Length) continue;
            string raw = (types[t].Text("Id") ?? "").Trim();
            if (raw.Length == 0) continue;
            // Canonical map_*_scarab_count stat stem (matches client.db Stats.dat 28/28).
            string kind = raw switch
            {
                "Maps" => "map",
                "Uniques" => "unique",
                "DivinationCards" => "divination",
                _ => raw.ToLowerInvariant(),
            };
            foreach (int baseRow in row.Ints("Items"))
                map.TryAdd(baseRow, kind);
        }
        return map;
    }

    public static MapRunCatalog Load(string folder)
    {
        var fragments = new Dictionary<int, Fragment>();
        if (ClientTables.Has("MapFragmentMods"))
        {
            foreach (var row in ClientTables.Table("MapFragmentMods"))
            {
                if (row.IntOrNull("BaseItemTypesKey") is not int baseKey) continue;
                int[] mods = [.. row.Ints("ModsKeys")];
                fragments[baseKey] = new(
                    (row.IntOrNull("MapFragmentFamilies") ?? -1),
                    row.IntOrNull("MapFragmentLimit") is int lim ? Math.Max(1, lim) : 1,
                    (row.IntOrNull("MinAreaLevel") ?? 1),
                    mods);
            }
        }

        var recipes = new List<Recipe>();
        if (ClientTables.Has("MapDeviceRecipes"))
        {
            foreach (var row in ClientTables.Table("MapDeviceRecipes"))
            {
                int area = (row.IntOrNull("WorldArea") ?? 0);
                if (area <= 0) continue;
                int[] items = [.. row.Ints("RecipeItems")];
                if (items.Length == 0) continue;
                // __col9: one item from the list (Maven invitations). Else the full multiset (Atziri, Shaper, 4× uber).
                bool anyOne = row.BoolOrNull("__col9") == true;
                int[] recipeMods = [.. row.Ints("Mods")];
                recipes.Add(new(row.Text("Id") ?? "", items, anyOne,
                    area, (row.IntOrNull("AreaLevel") ?? 0),
                    recipeMods)
                {
                    PortalVariation = PortalVariationOf(row.IntOrNull("MicrotransactionPortalVariation")),
                    MapModifierFragment = row.BoolOrNull("__col11") == true,
                });
            }
        }
        return new MapRunCatalog(fragments, recipes, LoadQualityTypes(folder));
    }

    /// <summary>The portal variation (0x8f Index) of the recipe that opens this WorldAreas row; 0 when it has none.</summary>
    public ushort PortalVariationOfArea(int worldArea) => _portalByArea.GetValueOrDefault(worldArea);

    // MicrotransactionPortalVariation is a row of MicrotransactionPortalVariations; 0x8f names that row by its Index.
    static ushort PortalVariationOf(int? row) =>
        row is int r && ClientTables.TableOrNull("MicrotransactionPortalVariations")?.Row(r) is { } v
            && v.IntOrNull("Index") is int index and > 0 and <= ushort.MaxValue ? (ushort)index : (ushort)0;

    static Dictionary<int, (int Scale, IReadOnlyList<uint> Stats)> LoadQualityTypes(string folder)
    {
        var types = new Dictionary<int, (int, IReadOnlyList<uint>)>();
        if (!ClientTables.Has("Stats") || !ClientTables.Has("AlternateQualityTypes")) return types;
        var stats = ClientTables.Table("Stats").Select(r => r.Text("Id") ?? "").ToList();
        var alt = ClientTables.Table("AlternateQualityTypes");
        int row = 0;
        foreach (var r in alt)
        {
            int scale = (r.IntOrNull("__col5") ?? 100);
            uint[] ids = [.. r.Ints("MapStats")
                    .Where(i => i >= 0 && i < stats.Count && stats[i].Length > 0).Select(i => (uint)i + 1)];
            if (ids.Length > 0) types[row] = (scale, ids);
            row++;
        }
        return types;
    }

    public IReadOnlyList<Recipe> Recipes => _recipes;

    public Fragment? FragmentOf(int baseRow) => _fragments.GetValueOrDefault(baseRow);

    public Recipe? Match(IReadOnlyList<int> baseRows)
    {
        if (baseRows.Count == 0) return null;
        var have = baseRows.Order().ToList();
        foreach (var recipe in _recipes)
        {
            if (recipe.AnyOne)
            {
                if (have.Count == 1 && recipe.Items.Contains(have[0])) return recipe;
            }
            else if (have.SequenceEqual(recipe.Items.Order())) return recipe;
        }
        return null;
    }

    /// <summary>The map item's rolled mods and quality, plus each scarab/fragment's MapFragmentMods (StatNMin).</summary>
    public MapMods Of(IReadOnlyList<MapDevice.Slot> slots, ModCatalog mods)
    {
        var explicitMods = new List<IReadOnlyDictionary<uint, int>>();
        var explicitModKinds = new List<int>();
        var implicitStats = new Dictionary<uint, int>();
        var fragmentStats = new Dictionary<uint, int>();
        var scarabKinds = new Dictionary<string, int>();
        int quality = 0, fragmentCount = 0, scarabCount = 0;
        var rarity = ItemRarity.Normal;
        bool corrupted = false;
        foreach (var slot in slots)
        {
            if (slot.IsMap)
            {
                quality = slot.Quality;
                rarity = slot.Rarity;
                corrupted = slot.Corrupted;
                // The map item's own local_explicit_mod_effect_+% (the corruption implicit) raises each of its explicit
                // values first, rounded down as on any other item; the Atlas map-mod effect then applies on top
                // (estimated: the order is not in the client data). The local stat is not an area stat.
                int ownEffect = ItemModStats.LocalValue(new Item(0, [], 0) { Mods = slot.Mods }, mods,
                    Stat.LocalExplicitModEffectPlusPct);
                foreach (var mod in slot.Mods.Where(m => m.Section == ModSection.Explicit))
                {
                    var own = new Dictionary<uint, int>();
                    AddItemMods(own, [mod], mods);
                    // Only stats the client marks scalable (Stats.IsScalable): rule ids, flags and counts keep their value.
                    if (ownEffect != 0 && mods.ByHash(mod.Hash) is { } row)
                        foreach (var stat in row.Stats)
                            if (stat.Scalable && own.TryGetValue(stat.Id, out int value))
                                own[stat.Id] = ItemModStats.Scale(value, ownEffect);
                    explicitMods.Add(own);
                    explicitModKinds.Add(mods.ByHash(mod.Hash)?.GenerationType ?? 0);
                }
                AddItemMods(implicitStats, [.. slot.Mods.Where(m => m.Section != ModSection.Explicit)], mods);
                AddQuality(implicitStats, slot.Quality, slot.AlternateQualityType);
            }
            else if (FragmentOf(slot.BaseRow) is { } fragment)
            {
                fragmentCount++;
                AddModRows(fragmentStats, fragment.ModRows, mods);
                string leaf = slot.BaseId.Split('/')[^1];
                if (leaf.StartsWith("Scarab", StringComparison.Ordinal))
                {
                    scarabCount++;
                    if (_scarabKindByBaseRow.TryGetValue(slot.BaseRow, out string? canonicalKind))
                    {
                        scarabKinds[canonicalKind] = scarabKinds.GetValueOrDefault(canonicalKind) + 1;
                    }
                    else if (System.Text.RegularExpressions.Regex.Match(leaf, @"^Scarab([A-Za-z]+?)\d") is { Success: true } kind)
                    {
                        string name = kind.Groups[1].Value.ToLowerInvariant();
                        if (name.EndsWith("new", StringComparison.Ordinal) && name.Length > 3) name = name[..^3];
                        scarabKinds[name] = scarabKinds.GetValueOrDefault(name) + 1;
                    }
                }
            }
        }
        var sum = new Dictionary<uint, int>();
        foreach (var part in explicitMods.Append(implicitStats).Append(fragmentStats))
            foreach (var (id, value) in part) sum[id] = sum.GetValueOrDefault(id) + value;
        return new MapMods(sum, quality)
        {
            ExplicitMods = explicitMods, ExplicitModKinds = explicitModKinds, Implicit = implicitStats, Fragments = fragmentStats, FragmentCount = fragmentCount,
            ScarabCount = scarabCount, ScarabKinds = scarabKinds, MapRarity = rarity, Corrupted = corrupted,
        };
    }

    /// <summary>A recipe opening's mods without its key items'.</summary>
    public MapMods OfRecipe(Recipe recipe, ModCatalog catalog) => OfRecipe(recipe, catalog, []);

    /// <summary>A recipe opening's mods: the recipe's own mod rows plus the key items' implicits, quality, rarity,
    /// corruption, and explicit mods (with any local explicit mod effect applied).</summary>
    public MapMods OfRecipe(Recipe recipe, ModCatalog catalog, IReadOnlyList<MapDevice.Slot> keys)
    {
        var implicitStats = new Dictionary<uint, int>();
        AddModRows(implicitStats, recipe.ModRows, catalog);
        var explicitMods = new List<IReadOnlyDictionary<uint, int>>();
        var explicitModKinds = new List<int>();
        int quality = 0;
        var rarity = ItemRarity.Normal;
        bool corrupted = false;
        foreach (var key in keys)
        {
            if (key.Quality > quality) quality = key.Quality;
            if (key.Rarity > rarity) rarity = key.Rarity;
            corrupted |= key.Corrupted;
            int ownEffect = ItemModStats.LocalValue(new Item(0, [], 0) { Mods = key.Mods }, catalog,
                Stat.LocalExplicitModEffectPlusPct);
            foreach (var mod in key.Mods.Where(m => m.Section == ModSection.Explicit))
            {
                var own = new Dictionary<uint, int>();
                AddItemMods(own, [mod], catalog);
                if (own.Count == 0) continue;
                if (ownEffect != 0 && catalog.ByHash(mod.Hash) is { } row)
                    foreach (var stat in row.Stats)
                        if (stat.Scalable && own.TryGetValue(stat.Id, out int value))
                            own[stat.Id] = ItemModStats.Scale(value, ownEffect);
                explicitMods.Add(own);
                explicitModKinds.Add(catalog.ByHash(mod.Hash)?.GenerationType ?? 0);
            }
            AddItemMods(implicitStats, [.. key.Mods.Where(m => m.Section != ModSection.Explicit)], catalog);
            AddQuality(implicitStats, key.Quality, key.AlternateQualityType);
        }
        var sum = new Dictionary<uint, int>(implicitStats);
        foreach (var part in explicitMods)
            foreach (var (id, value) in part) sum[id] = sum.GetValueOrDefault(id) + value;
        // Recipe and key implicits stay unscaled in Implicit; key explicits stay separate in ExplicitMods so
        // MapAreaStats scales map-eligible areas while callers like MavenWitnessing.InvitationRolls inspect raw rolls.
        return sum.Count == 0 && explicitMods.Count == 0 && quality == 0 && rarity == ItemRarity.Normal && !corrupted
            ? MapMods.None
            : new MapMods(sum, quality)
            {
                Implicit = implicitStats,
                ExplicitMods = explicitMods,
                ExplicitModKinds = explicitModKinds,
                MapRarity = rarity,
                Corrupted = corrupted,
            };
    }

    public bool FragmentsAllowed(IReadOnlyList<MapDevice.Slot> fragments, int areaLevel, out string why)
    {
        why = "";
        // MapFragmentMods stores 149 (or null) for ungrouped fragments/oils/vessels without a family; count each BaseRow separately.
        static int FamilyKey(Fragment fragment, MapDevice.Slot slot) => fragment.Family is < 0 or 149 ? -slot.BaseRow - 1 : fragment.Family;
        // Each slot is one item (a stack in one slot uses one). The whole family counts against every member's own limit,
        // so slot order does not matter (Breach Scarab of the Hive, limit 1, shares family 24 with Instability, limit 2).
        var count = new Dictionary<int, int>();
        foreach (var slot in fragments)
            if (FragmentOf(slot.BaseRow) is { } f) count[FamilyKey(f, slot)] = count.GetValueOrDefault(FamilyKey(f, slot)) + 1;
        int divineVessels = 0;
        foreach (var slot in fragments)
        {
            if (PantheonCatalog.IsDivineVessel(slot.BaseId) && ++divineVessels > 1)
            {
                why = "Only 1 Divine Vessel can be used at once.";
                return false;
            }
            if (FragmentOf(slot.BaseRow) is not { } fragment) continue;
            if (areaLevel > 0 && areaLevel < fragment.MinAreaLevel)
            {
                why = $"{slot.Name} needs an area level of {fragment.MinAreaLevel}.";
                return false;
            }
            if (count[FamilyKey(fragment, slot)] > fragment.Limit)
            {
                why = $"Only {fragment.Limit} of that kind of map fragment can be used at once.";
                return false;
            }
        }
        return true;
    }

    static void AddItemMods(Dictionary<uint, int> sum, IReadOnlyList<ItemMod> mods, ModCatalog catalog)
    {
        foreach (var (id, value) in ItemModStats.Sum([new Item(0, [], 0) { Mods = mods }], catalog))
            if (value != 0) sum[id] = sum.GetValueOrDefault(id) + value;
    }

    void AddQuality(Dictionary<uint, int> sum, byte quality, byte? alternate)
    {
        if (quality == 0) return;
        if ((alternate ?? _defaultQualityType) is not int type || !_qualityTypes.TryGetValue(type, out var spec)) return;
        int amount = quality * spec.Scale / 100;
        if (amount == 0) return;
        foreach (uint id in spec.Stats)
            sum[id] = sum.GetValueOrDefault(id) + amount;
    }

    static void AddModRows(Dictionary<uint, int> sum, IReadOnlyList<int> rows, ModCatalog catalog)
    {
        foreach (int row in rows)
            if (catalog.Row(row) is { } mod)
                foreach (var stat in mod.Stats)
                    if (stat.Min != 0) sum[stat.Id] = sum.GetValueOrDefault(stat.Id) + stat.Min;
    }
}
