using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;

/// <summary>
/// The Legion timeless jewels (versions 1–6) and 3.29 Abyss Historic jewels (versions 7–11): their unique name, base
/// type, faction, mod row, real seed range and current conquerors/keystones. Legion jewels carry one
/// <c>UniqueJewelAlternateTreeInRadius*</c> mod; Abyss jewels carry one <c>UniqueJewelAlternateTreeAbyss*</c> mod
/// (see Agents/docs/game/timeless-jewels.md). Militant Faith also carries two random per-10-Devotion mods.
/// </summary>
public static class TimelessJewelCatalog
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        NameWords = LoadNameWords("data");
    }

    public const string BaseId = "Metadata/Items/Jewels/JewelTimeless";
    const string AbyssMod = "UniqueJewelAlternateTreeAbyss";
    const string AbyssBase = "Metadata/Items/Jewels/JewelAbyss";
    static readonly (string Name, string Base, string Mod, string Keystone, uint Word)[] Abyss =
    [
        ("Festering Vengeance", "Melee", "Murderous", "Overwhelming Hate", 590219494),
        ("Extinguishing Grasp", "Ranged", "Searching", "Weighted Exchange", 1183396727),
        ("Baleful Dominion", "Caster", "Hypnotic", "Reconstructed Essence", 1900449238),
        ("Destructive Aspiration", "Summoner", "Ghastly", "The Loyal Few", 627151828),
        ("Reclaimed Malevolence", "Conglomerate", "Special", "", 3415138911),
    ];

    public sealed record Conqueror(string Name, int Index, int Version);
    public sealed record Entry(string Name, int TreeVersion, string Faction, string ModId, int MinSeed, int MaxSeed,
        int DisplayMultiplier, Conqueror[] Conquerors)
    {
        public int DisplayedMinSeed => MinSeed * DisplayMultiplier;
        public int DisplayedMaxSeed => MaxSeed * DisplayMultiplier;
        public bool IsElegantHubris => DisplayMultiplier > 1;
        public bool IsAbyss => TreeVersion is >= 7 and <= 11;
    }

    public static Entry[] All => GameDataCatalog.TimelessJewels;

    public static string[] Names => [.. All.Select(entry => entry.Name)];

    public static Entry? Find(string query) =>
        All.FirstOrDefault(entry => entry.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
        ?? All.FirstOrDefault(entry => entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase));

    public static Entry? ForTreeVersion(int version) => All.FirstOrDefault(entry => entry.TreeVersion == version);

    // Name lookup and creation exchange a single integer. Negative selectors distinguish the old owner
    // of a reused index. Only the positive client index and the item revision go into the mod.
    public static Conqueror? FindConqueror(Entry entry, string text)
    {
        if (int.TryParse(text, out int index)) return entry.Conquerors.FirstOrDefault(c => c.Index == index);
        foreach (var current in entry.Conquerors)
            if (LegacyName(entry, current.Index) is { } legacy && legacy.Equals(text, StringComparison.OrdinalIgnoreCase))
                return new(legacy, -current.Index, 0);
        return entry.Conquerors.FirstOrDefault(c => c.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
            ?? entry.Conquerors.FirstOrDefault(c => c.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Recognizes Historic jewels, including copies saved before their Abyss mods were rolled.</summary>
    public static bool IsTimeless(Item item, ItemCatalog items)
    {
        string? id = items.ByHash(item.TypeHash)?.Id;
        return id == BaseId || item.Rarity == ItemRarity.Unique && item.NameWords is [var word]
            && Abyss.Any(jewel => id == AbyssBase + jewel.Base && word == jewel.Word);
    }

    /// <summary>A jewel with the Historic limit: a timeless jewel or one of Zorath's Abyss jewels, whose mod is a
    /// UniqueJewelAlternateTreeAbyss* row.</summary>
    public static bool IsHistoric(Item item, ItemCatalog items) =>
        IsTimeless(item, items) || item.Mods.Any(m =>
            items.Mods.ByHash(m.Hash)?.Id.StartsWith("UniqueJewelAlternateTreeAbyss", StringComparison.Ordinal) == true);

    /// <summary>The per-10-Devotion mods Militant Faith rolls two of.</summary>
    internal static ModCatalog.Mod[] DevotionModifiers(ModCatalog mods) =>
        [.. mods.All.Where(m => m.GenerationType == 3 && m.Id.Contains("PerDevotion", StringComparison.Ordinal)
            && m.Id != "ReducedManaCostPerDevotion")];

    /// <summary>Create a timeless or Abyss Historic jewel. <paramref name="displayedSeed"/> is what the tooltip or a
    /// calculator shows: Elegant Hubris multiplies its stored 100..8000 seed by 20, the other jewels do not.
    /// <paramref name="random"/> lets a caller (a test) make the seed and the Militant Faith devotion mods deterministic.</summary>
    public static Item? Create(ItemCatalog items, string name, int? displayedSeed = null, int? conquerorIndex = null,
        string folder = "data", Random? random = null)
    {
        if (Find(name) is not { } entry) return null;
        ItemCatalog.BaseType? baseType = entry.IsAbyss
            ? items.ById(AbyssBase + Abyss[entry.TreeVersion - 7].Base)
            : items.Find("Timeless Jewel");
        if (baseType is null) return null;
        int expectedStats = entry.TreeVersion == 11 ? 7 : 6;
        if (items.Mods.ById(entry.ModId) is not { } mod || mod.Stats.Count != expectedStats) return null;
        if (UniqueJewelVisuals.Of(entry.Name) is not ushort visual) return null;
        if (WordHash(entry.Name, folder) is not uint word) return null;

        var rng = random ?? Random.Shared;
        int shown;
        int real;
        if (displayedSeed is int asked)
        {
            if (asked < entry.DisplayedMinSeed || asked > entry.DisplayedMaxSeed) return null;
            if (entry.DisplayMultiplier > 1 && asked % entry.DisplayMultiplier != 0) return null;
            shown = asked;
            real = asked / entry.DisplayMultiplier;
        }
        else
        {
            real = rng.Next(entry.MinSeed, entry.MaxSeed + 1);
            shown = real * entry.DisplayMultiplier;
        }

        bool legacy = !entry.IsAbyss && conquerorIndex is < 0;
        if (legacy)
        {
            if (conquerorIndex == int.MinValue || LegacyName(entry, -conquerorIndex!.Value) is null) return null;
            conquerorIndex = -conquerorIndex;
        }
        var conqueror = conquerorIndex is int index
            ? entry.Conquerors.FirstOrDefault(c => c.Index == index)
            : entry.Conquerors.FirstOrDefault();
        if (conqueror is null) return null;

        int[] values = entry.TreeVersion switch
        {
            11 => [11, real, conqueror.Index, 1, 1, 1, 1],
            >= 7 and <= 10 => [entry.TreeVersion, real, conqueror.Index, 60, 1, 1],
            // The internal revision is the item-data generation, not the conqueror version: current items are 1.
            // The client picks the highest alternate keystone version <= this value (so v0-only conquerors still work).
            _ => [entry.TreeVersion, real, conqueror.Index, 1500, 1, legacy ? 0 : 1],
        };
        var mods = new List<ItemMod> { new(ModSection.Explicit, mod.Hash, values) };
        if (entry.Name == "Militant Faith")
        {
            // Militant Faith also carries two distinct per-10-Devotion mods. The client keeps the pre-3.29.0
            // "1% reduced Mana Cost of Skills" row for legacy items; current items roll the Mana Cost Efficiency row.
            var pool = DevotionModifiers(items.Mods);
            if (pool.Length < 2) return null;
            int first = rng.Next(pool.Length);
            int second = rng.Next(pool.Length - 1);
            if (second >= first) second++;
            mods.Add(pool[first].Roll(ModSection.Explicit, rng));
            mods.Add(pool[second].Roll(ModSection.Explicit, rng));
        }

        return ItemCatalog.Create(baseType) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            ItemLevel = (byte)(entry.IsAbyss ? 86 : 20),
            VisualIdentity = visual,
            NameWords = [word],
            Mods = mods,
        };
    }

    /// <summary>Read the alternate-tree values from an item's mod, or null when it is not a readable timeless jewel.
    /// The stat keys are 0-based Stats.dat row indices in Mods.dat, which ModCatalog has already resolved by Id.</summary>
    public static TimelessSpec? Read(Item item, ModCatalog mods)
    {
        foreach (var mod in item.Mods)
        {
            if (mods.ByHash(mod.Hash) is not { } row) continue;
            int? Value(uint id)
            {
                for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                    if (row.Stats[i].Id == id) return mod.Values[i];
                return null;
            }

            if (Value(Stat.LocalUniqueJewelAlternateTreeVersion) is not int version
                || Value(Stat.LocalUniqueJewelAlternateTreeSeed) is not int seed
                || Value(Stat.LocalUniqueJewelAlternateTreeKeystone) is not int keystone) continue;
            if (version is >= 7 and <= 11)
            {
                var entry = ForTreeVersion(version);
                var abyss = Abyss[version - 7];
                string expectedMod = entry?.ModId ?? AbyssMod + abyss.Mod;
                int minSeed = entry?.MinSeed ?? 100;
                int maxSeed = entry?.MaxSeed ?? 8000;
                var conquerorMatch = entry?.Conquerors.FirstOrDefault(c => c.Index == keystone);
                if (row.Id != expectedMod || seed < minSeed || seed > maxSeed
                    || (entry is not null ? conquerorMatch is null : keystone != 1)) continue;
                int ascendancyCount = Math.Max(0, Value(Stat.LocalUniqueJewelXAbyssAscendancyNotables) ?? 0);
                return new TimelessSpec(entry?.Name ?? abyss.Name, version, entry?.Faction ?? "Abyss", seed, seed,
                    keystone, conquerorMatch?.Name ?? abyss.Keystone, conquerorMatch?.Version ?? 0, 0)
                {
                    AbyssSize = Value(Stat.LocalUniqueJewelPassiveTreeAbyssSize) ?? 0,
                    AbyssToCharacterStart = Value(Stat.LocalUniqueJewelPassiveTreeAbyssToCharacterStart) == 1,
                    AbyssAscendancyCount = ascendancyCount,
                };
            }
            if (Value(Stat.LocalJewelEffectBaseRadius) is not int radius) continue;
            if (ForTreeVersion(version) is not { } legion || seed < legion.MinSeed || seed > legion.MaxSeed
                || legion.Conquerors.FirstOrDefault(c => c.Index == keystone) is not { } conqueror) continue;
            int revision = Value(Stat.LocalUniqueJewelAlternateTreeInternalRevision) ?? 1;
            string name = revision == 0 ? LegacyName(legion, keystone) ?? conqueror.Name : conqueror.Name;
            return new TimelessSpec(legion.Name, version, legion.Faction, seed, seed * legion.DisplayMultiplier,
                keystone, name, revision == 0 ? 0 : conqueror.Version, RadiusJewelCatalogue.EffectRadius(radius));
        }
        return null;
    }

    /// <summary>The pre-3.11 conqueror that uses the v0 row at a given index. A legacy item's keystone stat is only the
    /// index; the current name at that index belongs to the v1 item.</summary>
    static string? LegacyName(Entry entry, int keystone) => (entry.TreeVersion, keystone) switch
    {
        (1, 2) => "Zerphi",
        (2, 3) => "Kiloava",
        (3, 1) => "Deshret",
        (4, 1) => "Venarius",
        (5, 3) => "Chitus",
        _ => null,
    };

    static Dictionary<string, uint> NameWords = default!;

    static uint? WordHash(string name, string folder) =>
        folder == "data" ? NameWords.GetValueOrDefault(name) : LoadNameWords(folder).GetValueOrDefault(name);

    static Dictionary<string, uint> LoadNameWords(string folder)
    {
        var result = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (!ClientTables.Has("Words")) return result;
        foreach (var row in ClientTables.Table("Words"))
            if (row.Int("Wordlist") == 6)
                result[row.Text("Text") ?? ""] = row.UInt("HASH32");
        return result;
    }
}

/// <summary>The values a socketed timeless jewel contributes to the passive tree. <see cref="Seed"/> is the real
/// generation seed; <see cref="DisplayedSeed"/> is what the item tooltip shows (Elegant Hubris ×20).</summary>
public sealed record TimelessSpec(string Name, int TreeVersion, string Faction, int Seed, int DisplayedSeed,
    int ConquerorIndex, string ConquerorName, int ConquerorVersion, int Radius)
{
    public bool IsAbyss => TreeVersion is >= 7 and <= 11;
    public int AbyssSize { get; init; }
    public bool AbyssToCharacterStart { get; init; }
    public int AbyssAscendancyCount { get; init; }
    public bool AbyssAscendancyNotable
    {
        get => AbyssAscendancyCount > 0;
        init => AbyssAscendancyCount = value ? Math.Max(1, AbyssAscendancyCount) : 0;
    }
}
