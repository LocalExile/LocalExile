using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // The conditions of a stat-sources lookup (ItemConditionFlags) ask the worn items what they carry on every lookup,
    // hundreds a second in a fight, and each summed the items' mods from scratch (live 2026-11-17: 96 of a lookup's
    // 108 us, under the combat lock). ItemModStats.Sum is a pure function of the items (immutable records), the mod
    // and stat catalogs, the game rules and, for the recent-event form, the events: the sums below are remembered for
    // exactly those inputs. The tables are this module's and empty with it.
    sealed record ItemSum(ModCatalog Mods, object? Rules, long ExtraModsRevision, IReadOnlyDictionary<uint, int> Sum);
    static readonly RuleTable<Item, ItemSum> ItemSums = new();

    /// <summary>One item's global mod stats with no subject: <c>ItemModStats.Sum([item], mods)</c>.</summary>
    internal static IReadOnlyDictionary<uint, int> PlainItemSum(Item item, ModCatalog mods)
    {
        var rules = Program.GameLogicOrNull;
        long extraRev = GameEvents.ItemExtraMods.Revision;
        if (ItemSums.TryGetValue(item, out var known) && ReferenceEquals(known.Mods, mods) && ReferenceEquals(known.Rules, rules)
            && known.ExtraModsRevision == extraRev)
            return known.Sum;
        var sum = ItemModStats.Sum([item], mods);
        ItemSums.AddOrUpdate(item, new(mods, rules, extraRev, sum));
        return sum;
    }

    sealed record WornSum(Item[] Items, ModCatalog Mods, object? Rules, object Stats, long ExtraModsRevision, HashSet<string>? Recent,
        IReadOnlyDictionary<uint, int> Sum);
    // The callers pass a few different views of the worn items (all, the active ones): one remembered sum for each.
    sealed class WornSums { public readonly WornSum?[] Kept = new WornSum?[4]; public int Next; }
    static readonly Store<Player, WornSums> WornSumsOf = new();

    /// <summary>The items' global mod stats together: with no subject, or, given the recent events, with the stats
    /// that depend on them decided and folded onto their plain names (as SelfCurseConditionInputs sums its gear).</summary>
    static IReadOnlyDictionary<uint, int> WornItemSum(Player player, IEnumerable<Item> items, IReadOnlySet<string>? recent = null)
    {
        var list = items as Item[] ?? [.. items];
        var mods = ItemsFor(player).Mods;
        var rules = Program.GameLogicOrNull;
        long extraRev = GameEvents.ItemExtraMods.Revision;
        var memo = WornSumsOf.GetOrCreateValue(player);
        foreach (var kept in memo.Kept)
            if (kept is not null && ReferenceEquals(kept.Mods, mods) && ReferenceEquals(kept.Rules, rules)
                && ReferenceEquals(kept.Stats, Stats) && kept.ExtraModsRevision == extraRev && SameItems(kept.Items, list)
                && (recent is null ? kept.Recent is null : kept.Recent is not null && kept.Recent.SetEquals(recent)))
                return kept.Sum;
        var sum = recent is null ? ItemModStats.Sum(list, mods)
            : ItemModStats.Sum(list, mods, subject: new(Recent: recent, KnownRecent: TrackedItemRecentEvents), statExists: Stats.Has);
        // The entry owns its inputs: a caller's array or set may change after this call.
        memo.Kept[(uint)Interlocked.Increment(ref memo.Next) % memo.Kept.Length] =
            new([.. list], mods, rules, Stats, extraRev, recent is null ? null : [.. recent], sum);
        return sum;
    }

    static bool SameItems(Item[] a, Item[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    // WornGrantedSkills.For reads every mod of every worn item; its answer is a pure function of the catalog, the
    // left/right ring active state (for Kalandra's Touch ring reflection) and the items in their rows.
    sealed record WornGrants(WornGrantedSkills Owner, long ExtraModsRevision, bool LeftRingInactive, bool RightRingInactive,
        (byte Row, InventoryItem Item)[] Equipment, IReadOnlyList<WornGrantedSkills.Grant> Grants);
    static readonly Store<Player, WornGrants> WornGrantsOf = new();

    static Func<InventoryItem, bool>? ActiveItemFilter(HashSet<uint>? inactive) =>
        inactive is { Count: > 0 } ? item => !inactive.Contains(item.Id) : null;

    static IReadOnlyList<WornGrantedSkills.Grant> WornGrantsFor(Player player, IReadOnlyList<(byte Row, InventoryItem Item)> equipment)
    {
        var owner = WornGrantedSkillOwner(player);
        long extraRev = GameEvents.ItemExtraMods.Revision;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        bool leftInactive = false, rightInactive = false;
        if (inactive is { Count: > 0 })
        {
            for (int i = 0; i < equipment.Count; i++)
            {
                var (row, worn) = equipment[i];
                if (row == PlayerInventories.Ring1) leftInactive = inactive.Contains(worn.Id);
                else if (row == PlayerInventories.Ring2) rightInactive = inactive.Contains(worn.Id);
            }
        }
        if (WornGrantsOf.TryGetValue(player, out var known) && ReferenceEquals(known.Owner, owner)
            && known.ExtraModsRevision == extraRev && known.LeftRingInactive == leftInactive
            && known.RightRingInactive == rightInactive && Same(known.Equipment, equipment))
            return known.Grants;
        WornGrantedSkills.Grant[] grants = [.. owner.For(equipment, ActiveItemFilter(inactive))];
        WornGrantsOf.AddOrUpdate(player, new(owner, extraRev, leftInactive, rightInactive, [.. equipment], grants));
        return grants;

        // An inventory item is a new record whenever its place, its id or its item changes.
        static bool Same((byte Row, InventoryItem Item)[] a, IReadOnlyList<(byte Row, InventoryItem Item)> b)
        {
            if (a.Length != b.Count) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i].Row != b[i].Row || !ReferenceEquals(a[i].Item, b[i].Item)) return false;
            return true;
        }
    }
}
