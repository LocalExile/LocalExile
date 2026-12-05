using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Data-driven mapping from PoE 3.29 <c>MutatedUnique*</c> (Foulborn) modifiers in <c>Mods</c> (365 rows) to the base
/// unique items they mutate, resolved from <c>ItemVisualIdentity.Id</c> + <c>UniqueStashLayout</c> + <c>Words</c>, and
/// the mutation itself, which follows world.db's unique_item_foulborn_mods pairs (the Foulborn mod and the original it
/// replaces). Framework catalog only: game rules deciding when/how many mutations apply live in modules.
/// </summary>
public static partial class MutatedUniqueCatalog
{
    static readonly Lock Sync = new();
    static long _loadedRevision = -1;
    static Dictionary<string, string[]> _modIdsByUnique = new(StringComparer.OrdinalIgnoreCase);

    // GGG mod-ID typos / irregular ItemVisualIdentity names across the 365 MutatedUnique* rows.
    static readonly Dictionary<string, string> TokenAliases = new(StringComparer.Ordinal)
    {
        ["UniqueBottsStr7"] = "UniqueBootsStr7",
        ["UniqueAmluet24"] = "UniqueAmulet24",
        ["UniqueHelmetDex2"] = "UniqueHelmetDex2x",
    };

    // UniqueHelmetInt2 has no ItemVisualIdentity.Id of that exact token (Asenath's Mark uses HelmetInt2).
    static readonly Dictionary<string, string> DirectUniqueNames = new(StringComparer.Ordinal)
    {
        ["UniqueHelmetInt2"] = "Asenath's Mark",
    };

    [GeneratedRegex(@"^(Unique[A-Za-z]+[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex UniqueTokenRegex();

    /// <summary>Builds the mutated unique lookup table once at Gateway startup (<see cref="WorldLoader"/>).</summary>
    public static void LoadGameData(ModCatalog mods) => EnsureLoaded(mods);

    static void EnsureLoaded(ModCatalog mods)
    {
        long rev = mods.Revision;
        if (Volatile.Read(ref _loadedRevision) == rev) return;
        lock (Sync)
        {
            if (_loadedRevision == rev) return;
            var byVisual = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (ClientTables.Has("Words") && ClientTables.Has("UniqueStashLayout") && ClientTables.Has("ItemVisualIdentity"))
            {
                var words = ClientTables.Table("Words");
                var visuals = ClientTables.Table("ItemVisualIdentity");
                var wordByRow = new Dictionary<int, string>();
                for (int i = 0; i < words.Count; i++)
                    if (words[i].Int("Wordlist") == 6 && words[i].Text("Text") is { Length: > 0 } text)
                        wordByRow[i] = UniqueCatalog.NameKey(text);
                foreach (var row in ClientTables.Table("UniqueStashLayout"))
                {
                    int wk = row.Int("WordsKey"), vk = row.Int("ItemVisualIdentityKey");
                    if (!wordByRow.TryGetValue(wk, out string? uniqueName) || vk < 0 || vk >= visuals.Count) continue;
                    string? iviId = visuals[vk].TextOrNull("Id")?.TrimEnd('_');
                    if (string.IsNullOrEmpty(iviId)) continue;
                    if (!byVisual.TryGetValue(iviId, out var names)) byVisual[iviId] = names = [];
                    if (!names.Contains(uniqueName, StringComparer.OrdinalIgnoreCase)) names.Add(uniqueName);
                }
            }

            var grouped = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in mods.All)
            {
                if (!mod.Id.StartsWith("MutatedUnique", StringComparison.Ordinal)) continue;
                string suffix = mod.Id["Mutated".Length..];
                if (suffix.StartsWith("UniqueUnique", StringComparison.Ordinal))
                    suffix = suffix["Unique".Length..];
                var match = UniqueTokenRegex().Match(suffix);
                if (!match.Success) continue;
                string token = match.Groups[1].Value;
                if (TokenAliases.TryGetValue(token, out string? alias)) token = alias;

                if (DirectUniqueNames.TryGetValue(token, out string? direct))
                {
                    Add(grouped, direct, mod.Id);
                    continue;
                }
                if (byVisual.TryGetValue(token, out var names))
                    foreach (string uniqueName in names)
                        Add(grouped, uniqueName, mod.Id);
            }

            _modIdsByUnique = grouped.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
            Volatile.Write(ref _loadedRevision, rev);
        }
    }

    static void Add(Dictionary<string, List<string>> map, string key, string modId)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        if (!list.Contains(modId, StringComparer.Ordinal)) list.Add(modId);
    }

    /// <summary>The uniques that have a Foulborn version: those world.db's unique_item_foulborn_mods names (keys of
    /// <see cref="GameDataCatalog.FoulbornMods"/>, by <see cref="UniqueCatalog.NameKey"/>).</summary>
    public static IReadOnlyList<string> EligibleUniques(ModCatalog mods) => [.. GameDataCatalog.FoulbornMods.Keys.Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The <c>MutatedUnique*</c> modifier rows for <paramref name="uniqueName"/>, or empty when none exist.</summary>
    public static IReadOnlyList<ModCatalog.Mod> MutatedModsFor(string uniqueName, ModCatalog mods)
    {
        EnsureLoaded(mods);
        if (!_modIdsByUnique.TryGetValue(UniqueCatalog.NameKey(uniqueName), out var ids)) return [];
        var result = new List<ModCatalog.Mod>(ids.Length);
        foreach (string id in ids)
            if (mods.ById(id) is { } mod) result.Add(mod);
        return result;
    }

    /// <summary>Replaces up to <paramref name="count"/> of <paramref name="uniqueItem"/>'s explicit modifiers with their own
    /// Foulborn counterparts: each Foulborn mod replaces the one original world.db's unique_item_foulborn_mods pairs it
    /// with (poewiki: "directly corresponds"), and an original with several counterparts takes one of them. The
    /// replaced slots are picked at random among those with a counterpart. Null when the unique has no Foulborn version
    /// or none of its originals is on the item.</summary>
    public static Item? Mutate(Item uniqueItem, string uniqueName, int count, ModCatalog mods, Random random)
    {
        if (count <= 0 || uniqueItem.Rarity != ItemRarity.Unique
            || !GameDataCatalog.FoulbornMods.TryGetValue(UniqueCatalog.NameKey(uniqueName), out var pairs)) return null;
        var explicits = new List<(int Index, ModCatalog.Mod Mod)>();
        for (int i = 0; i < uniqueItem.Mods.Count; i++)
            if (uniqueItem.Mods[i].Section == ModSection.Explicit && mods.ByHash(uniqueItem.Mods[i].Hash) is { } mod)
                explicits.Add((i, mod));
        // Each original goes to the explicit with its exact Id, else to one with the same stats in the same order (a
        // definition can name a renamed or reissued row: FireResistUnique__9 and its copy, an …Updated row).
        var bySlot = new Dictionary<int, List<ModCatalog.Mod>>();
        foreach (var original in pairs.Select(p => p.Original).Distinct())
        {
            int slot = explicits.FindIndex(e => e.Mod.Id == original);
            if (slot < 0 && mods.ById(original) is { Stats.Count: > 0 } row)
                slot = explicits.FindIndex(e => e.Mod.Stats.Select(s => s.Id).SequenceEqual(row.Stats.Select(s => s.Id)));
            if (slot < 0) continue;
            var list = bySlot.TryGetValue(explicits[slot].Index, out var l) ? l : bySlot[explicits[slot].Index] = [];
            list.AddRange(pairs.Where(p => p.Original == original).Select(p => mods.ById(p.Foulborn)).OfType<ModCatalog.Mod>());
        }
        var slots = bySlot.Where(s => s.Value.Count > 0).Select(s => (Index: s.Key, Options: s.Value.ToArray())).OrderBy(s => s.Index).ToList();
        if (slots.Count == 0) return null;
        var nextMods = uniqueItem.Mods.ToList();
        foreach (var (index, options) in slots.OrderBy(_ => random.Next()).Take(count))
            nextMods[index] = options[random.Next(options.Length)].Roll(ModSection.Explicit, random);
        return uniqueItem with { Mods = nextMods, Foulborn = true };
    }
}
