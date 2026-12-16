using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Foulborn versions of uniques: world.db's unique_item_foulborn_mods pairs each PoE 3.29 <c>MutatedUnique*</c>
/// modifier with the original modifier of the generated unique it replaces. Framework catalog only: game rules deciding
/// when/how many mutations apply live in modules.
/// </summary>
public static class MutatedUniqueCatalog
{
    /// <summary>Nothing to build: the pairs load with the game data (<see cref="GameDataCatalog.FoulbornMods"/>). Kept
    /// for compiled mods that call it.</summary>
    public static void LoadGameData(ModCatalog mods) { }

    /// <summary>The uniques that have a Foulborn version: those world.db's unique_item_foulborn_mods names (keys of
    /// <see cref="GameDataCatalog.FoulbornMods"/>, by <see cref="UniqueCatalog.NameKey"/>).</summary>
    public static IReadOnlyList<string> EligibleUniques(ModCatalog mods) => [.. GameDataCatalog.FoulbornMods.Keys.Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The Foulborn modifier rows for <paramref name="uniqueName"/>: the ones its unique_item_foulborn_mods
    /// pairs name, which <see cref="Mutate"/> puts in place of their originals. Empty when it has no Foulborn version.</summary>
    public static IReadOnlyList<ModCatalog.Mod> MutatedModsFor(string uniqueName, ModCatalog mods) =>
        GameDataCatalog.FoulbornMods.TryGetValue(UniqueCatalog.NameKey(uniqueName), out var pairs)
            ? [.. pairs.Select(p => mods.ById(p.Foulborn)).OfType<ModCatalog.Mod>().Distinct()]
            : [];

    /// <summary>A unique explicit modifier slot that has Foulborn counterparts: the item mod index, the original mod
    /// Id on the generated unique, and the Foulborn replacement mods that may take that slot.</summary>
    public sealed record FoulbornSlot(int Index, string OriginalId, IReadOnlyList<ModCatalog.Mod> Options);

    /// <summary>The explicit slots of <paramref name="uniqueItem"/> that have Foulborn counterparts, in item mod order.
    /// Each original goes to the explicit with its exact Id, else to one with the same stats in the same order (a
    /// definition can name a renamed or reissued row: FireResistUnique__9 and its copy, an …Updated row). Retired
    /// Foulborn rows are left out. Empty when the unique has no Foulborn version or none of its originals is on the
    /// item.</summary>
    public static IReadOnlyList<FoulbornSlot> FoulbornSlots(Item uniqueItem, string uniqueName, ModCatalog mods)
    {
        if (uniqueItem.Rarity != ItemRarity.Unique
            || !GameDataCatalog.FoulbornMods.TryGetValue(UniqueCatalog.NameKey(uniqueName), out var pairs)) return [];
        var explicits = new List<(int Index, ModCatalog.Mod Mod)>();
        for (int i = 0; i < uniqueItem.Mods.Count; i++)
            if (uniqueItem.Mods[i].Section == ModSection.Explicit && mods.ByHash(uniqueItem.Mods[i].Hash) is { } mod)
                explicits.Add((i, mod));
        var bySlot = new Dictionary<int, List<ModCatalog.Mod>>();
        foreach (var original in pairs.Select(p => p.Original).Distinct())
        {
            int slot = explicits.FindIndex(e => e.Mod.Id == original);
            if (slot < 0 && mods.ById(original) is { Stats.Count: > 0 } row)
                slot = explicits.FindIndex(e => e.Mod.Stats.Select(s => s.Id).SequenceEqual(row.Stats.Select(s => s.Id)));
            if (slot < 0) continue;
            var list = bySlot.TryGetValue(explicits[slot].Index, out var l) ? l : bySlot[explicits[slot].Index] = [];
            // Retired in 3.28. Existing items still need their definitions when loaded.
            list.AddRange(pairs.Where(p => p.Original == original
                && p.Foulborn is not ("MutatedUniqueRing20IgnitedEnemiesExplode" or "MutatedUniqueGlovesDexInt7PoisonSpread"))
                .Select(p => mods.ById(p.Foulborn)).OfType<ModCatalog.Mod>());
        }
        return [.. bySlot.Where(s => s.Value.Count > 0)
            .OrderBy(s => s.Key)
            .Select(s => new FoulbornSlot(s.Key, explicits.First(e => e.Index == s.Key).Mod.Id, s.Value))];
    }

    /// <summary>Replaces up to <paramref name="count"/> of <paramref name="uniqueItem"/>'s explicit modifiers with their own
    /// Foulborn counterparts: each Foulborn mod replaces the one original world.db's unique_item_foulborn_mods pairs it
    /// with (poewiki: "directly corresponds"), and an original with several counterparts takes one of them. The
    /// replaced slots are picked at random among those with a counterpart. Null when the unique has no Foulborn version
    /// or none of its originals is on the item.</summary>
    public static Item? Mutate(Item uniqueItem, string uniqueName, int count, ModCatalog mods, Random random)
    {
        if (count <= 0 || uniqueItem.Rarity != ItemRarity.Unique
            || !GameDataCatalog.FoulbornMods.TryGetValue(UniqueCatalog.NameKey(uniqueName), out _)) return null;
        var slots = FoulbornSlots(uniqueItem, uniqueName, mods);
        if (slots.Count == 0) return null;
        var nextMods = uniqueItem.Mods.ToList();
        foreach (var slot in slots.OrderBy(_ => random.Next()).Take(count))
            nextMods[slot.Index] = UniqueCatalog.RollOwn(slot.Options[random.Next(slot.Options.Count)], ModSection.Explicit, random, null);
        return uniqueItem with { Mods = nextMods, Foulborn = true };
    }
}
