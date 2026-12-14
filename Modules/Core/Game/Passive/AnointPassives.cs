using GameServer.Core.Protocol.Instance;

/// <summary>
/// Passive-tree allocation from Blight-anointed equipment (Amulets, Blight Uniques, Stranglegrasp, belts with
/// <c>local_can_be_anointed</c>): each distinct <c>mod_granted_passive_hash*</c> on an active equipped item grants
/// that notable's (or keystone's, e.g. <c>Worship the Blightheart</c>) stats once, skipping any node already
/// allocated on the passive tree so anointing an allocated notable never double-counts.
/// </summary>
public static class AnointPassives
{
    /// <summary>Distinct passive graph IDs granted by <paramref name="activeItems"/> that are not already in
    /// <paramref name="allocated"/> (or <paramref name="excluded"/>), preserving item/mod order.</summary>
    public static IReadOnlyList<ushort> Granted(IEnumerable<Item> activeItems, ModCatalog mods, IReadOnlySet<ushort> allocated,
        IReadOnlySet<ushort>? excluded = null)
    {
        List<ushort>? granted = null;
        HashSet<ushort>? seen = null;
        foreach (var item in activeItems)
        {
            var hashes = ItemAnoints.Read(item, mods);
            if (hashes.Count == 0) continue;
            for (int i = 0; i < hashes.Count; i++)
            {
                ushort node = hashes[i];
                if (allocated.Contains(node) || excluded?.Contains(node) == true) continue;
                if ((seen ??= []).Add(node))
                    (granted ??= []).Add(node);
            }
        }
        return granted ?? (IReadOnlyList<ushort>)[];
    }

    /// <summary>An anoint grants the current version of its passive, including tattoo and timeless jewel changes.</summary>
    public static IReadOnlyList<(uint Key, int Value)> StatsFor(ushort node, PassiveTree tree,
        IReadOnlyDictionary<ushort, string> tattoos) =>
        StatsFor(node, tree, tattoos, alternate: null);

    public static IReadOnlyList<(uint Key, int Value)> StatsFor(ushort node, PassiveTree tree,
        IReadOnlyDictionary<ushort, string> tattoos, TimelessJewelEngine.AlternateNode? alternate)
    {
        if (tree.Find(node) is not { } passive) return [];
        if (alternate is { Replaces: true }) return alternate.Stats;
        var stats = tattoos.TryGetValue(node, out string? tattooName)
            && TattooCatalogue.Find(tattooName) is { IsRunegraft: false, RequiresAdjacent: <= 0, MaxAdjacent: <= 0 }
            && TattooStats.For(tattooName) is { } tattooStats ? tattooStats : passive.Stats;
        return alternate is { Stats.Count: > 0 } ? [.. stats, .. alternate.Stats] : stats;
    }

    /// <summary>Adds attribute-input stats (<see cref="AttributeModifiers.IsInput"/>) from newly granted anointed
    /// passives on <paramref name="activeItems"/> into <paramref name="rawAttributes"/>. Runs inside
    /// <c>Progression.RawAttributes</c> so anointed attributes count toward item requirements without double-counting.</summary>
    public static void AddAttributes(IEnumerable<Item> activeItems, ModCatalog mods, PassiveTree tree,
        IReadOnlySet<ushort> allocated, IReadOnlyDictionary<ushort, string> tattoos, Dictionary<uint, long> rawAttributes,
        IReadOnlySet<ushort>? excluded = null) =>
        AddAttributes(activeItems, mods, tree, allocated, tattoos, rawAttributes, excluded, alternateFor: null);

    public static void AddAttributes(IEnumerable<Item> activeItems, ModCatalog mods, PassiveTree tree,
        IReadOnlySet<ushort> allocated, IReadOnlyDictionary<ushort, string> tattoos, Dictionary<uint, long> rawAttributes,
        IReadOnlySet<ushort>? excluded, Func<ushort, TimelessJewelEngine.AlternateNode?>? alternateFor)
    {
        var granted = Granted(activeItems, mods, allocated, excluded);
        if (granted.Count == 0) return;
        for (int i = 0; i < granted.Count; i++)
        {
            ushort node = granted[i];
            foreach (var (key, value) in StatsFor(node, tree, tattoos, alternateFor?.Invoke(node)))
                if (AttributeModifiers.IsInput(key))
                    rawAttributes[key] = rawAttributes.GetValueOrDefault(key) + value;
        }
    }

    /// <summary>Applies all stats and self-buffs of newly granted anointed passives on <paramref name="activeItems"/>
    /// into <paramref name="passives"/> (skipping any node already in <paramref name="allocated"/>). Returns the
    /// granted node IDs.</summary>
    public static IReadOnlyList<ushort> Apply(IEnumerable<Item> activeItems, ModCatalog mods, PassiveTree tree,
        IReadOnlySet<ushort> allocated, IReadOnlyDictionary<ushort, string> tattoos,
        Dictionary<uint, int> passives, bool hardMode = false, IReadOnlySet<ushort>? excluded = null) =>
        Apply(activeItems, mods, tree, allocated, tattoos, passives, hardMode, excluded, alternateFor: null);

    public static IReadOnlyList<ushort> Apply(IEnumerable<Item> activeItems, ModCatalog mods, PassiveTree tree,
        IReadOnlySet<ushort> allocated, IReadOnlyDictionary<ushort, string> tattoos,
        Dictionary<uint, int> passives, bool hardMode, IReadOnlySet<ushort>? excluded,
        Func<ushort, TimelessJewelEngine.AlternateNode?>? alternateFor)
    {
        var granted = Granted(activeItems, mods, allocated, excluded);
        if (granted.Count == 0) return granted;
        HashSet<ushort>? replaced = null;
        for (int i = 0; i < granted.Count; i++)
        {
            ushort node = granted[i];
            var alternate = alternateFor?.Invoke(node);
            if (alternate is { Replaces: true }) (replaced ??= []).Add(node);
            foreach (var (key, value) in StatsFor(node, tree, tattoos, alternate))
                passives[key] = ActorScale.Add(key, passives.GetValueOrDefault(key), value);
        }
        PassiveBuffAuras.WithSelfBuffs(passives, replaced is null ? granted : granted.Where(node => !replaced.Contains(node)), hardMode);
        return granted;
    }

    /// <summary>Active equipped anointed passives on <paramref name="player"/> that are not already allocated on the
    /// character's passive tree (for passive buffs, granted skills and notable counts).</summary>
    public static IReadOnlyList<ushort> GrantedFor(Player player)
    {
        var active = Game.ItemsOf(player).EquipmentSnapshot()
            .Where(e => !Game.IsInactive(player, e.Item.Id))
            .Select(e => e.Item.Item);
        var allocated = player.Character.Passives
            .Concat(player.Character.MainAscendancy.Allocated)
            .Concat(player.Character.DescendancyNodes)
            .ToHashSet();
        return Granted(active, Game.ItemsFor(player).Mods, allocated);
    }
}
