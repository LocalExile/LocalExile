using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The unique a Valdo Map or a Reliquary vault rewards, by its name in world.db. Exact names only, never
/// UniqueCatalog.Find's substring fallback ("Cortex" must not become Replica Cortex): a class or base variant
/// ("Forbidden Flame (Witch)"), an exact unique, or a legendary map (Cortex, Vaults of Atziri).
/// </summary>
internal static class FoilRewards
{
    public static Item? Create(Player player, string name, Random random) =>
        Create(player, name, random, itemLevel: null);

    /// <summary>With <paramref name="itemLevel"/> the unique is rolled at that level (its level-dependent mods,
    /// implicits and counts) instead of its definition's. A map from the named-map catalogue keeps its own.</summary>
    public static Item? Create(Player player, string name, Random random, byte? itemLevel)
    {
        var uniques = UniquesFor(player);
        Item? Roll(UniqueCatalog.Definition definition) =>
            uniques.Create(itemLevel is { } level ? definition with { ItemLevel = level } : definition, random);
        string key = UniqueCatalog.NameKey(name);
        int variant = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (variant > 0 && name.EndsWith(')') && uniques.Find(name) is { CreationVariant: not null } chosen
            && UniqueCatalog.NameKey(chosen.Name).Equals(UniqueCatalog.NameKey(name[..variant]), StringComparison.OrdinalIgnoreCase))
            return Roll(chosen);
        var exact = uniques.All.Where(d => UniqueCatalog.NameKey(d.Name).Equals(key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length > 0) return Roll(exact[random.Next(exact.Length)]);
        return uniques.NamedMap(name);
    }

    /// <summary>The reward's name word (Words HASH32) for the Valdo Map's "Reward: Foil {0}" line; null when it resolves
    /// to nothing.</summary>
    public static uint? NameWord(Player player, string name, Random random) =>
        Create(player, name, random) is { NameWords.Count: > 0 } item ? item.NameWords[0] : null;
}
