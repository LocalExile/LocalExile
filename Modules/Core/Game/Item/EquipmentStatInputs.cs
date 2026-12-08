using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static bool HasTreeOrEventStat(Player player, uint statKey)
    {
        var tree = PassivesFor(player);
        bool NodeGrants(ushort node)
        {
            if (tree.Find(node) is not { } passive) return false;
            foreach (var (key, value) in passive.Stats)
                if (key == statKey && value > 0) return true;
            return false;
        }
        foreach (ushort node in player.Character.Passives)
            if (!player.Character.Tattoos.ContainsKey(node) && NodeGrants(node)) return true;
        foreach (ushort node in player.Character.MainAscendancy.Allocated)
            if (NodeGrants(node)) return true;
        foreach (ushort node in player.Character.DescendancyNodes)
            if (NodeGrants(node)) return true;
        foreach (ushort granted in player.Character.TattooKeystones.Values)
            if (NodeGrants(granted)) return true;
        if (GameEvents.Stats.Any)
        {
            long extra = 0;
            foreach (var (key, value) in GameEvents.RunStats(player))
                if (key == statKey) extra += value;
            if (extra > 0) return true;
        }
        return false;
    }

    /// <summary>Whether the player currently has the third ring slot unlocked via <c>enable_ring_slot_3</c>
    /// (The Unseen Hand ascendancy notable, stat hooks, or another equipped item granting it).</summary>
    public static bool Ring3Enabled(Player player, IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null)
    {
        if (HasTreeOrEventStat(player, Stat.EnableRingSlot3)) return true;
        if (equipment is not null)
        {
            var mods = ItemsFor(player).Mods;
            foreach (var (row, entry) in equipment)
                if (row != PlayerInventories.Ring3
                    && PlainItemSum(entry.Item, mods).GetValueOrDefault(Stat.EnableRingSlot3) > 0)
                    return true;
        }
        return false;
    }

    /// <summary>Whether Serpent's Price (<c>disable_amulet_slot</c>) prevents using Amulets.</summary>
    public static bool AmuletSlotDisabled(Player player) =>
        HasTreeOrEventStat(player, Stat.DisableAmuletSlot)
        || StatSourceValues(player).GetValueOrDefault(Stat.DisableAmuletSlot) != 0;

    /// <summary>Whether Beetle's Price (<c>disable_belt_slot</c>) prevents using Belts.</summary>
    public static bool BeltSlotDisabled(Player player) =>
        HasTreeOrEventStat(player, Stat.DisableBeltSlot)
        || StatSourceValues(player).GetValueOrDefault(Stat.DisableBeltSlot) != 0;

    /// <summary>Whether Toad's Price (<c>disable_utility_flasks</c>) disables Utility Flasks. Read per frame and per hit:
    /// the stats being built when given, else the player's last stats; only a stat rule without them sums the sources.
    /// A caller inside a stat build must pass <paramref name="stats"/>: outside a frame the last stats are built anew.</summary>
    public static bool UtilityFlasksDisabled(Player player, IReadOnlyDictionary<uint, int>? stats = null) =>
        stats is not null ? stats.GetValueOrDefault(Stat.DisableUtilityFlasks) != 0
        : !StatGraph.InRule ? PlayerStat(player, Stat.DisableUtilityFlasks) != 0
        : StatSourceValues(player).GetValueOrDefault(Stat.DisableUtilityFlasks) != 0
            || HasTreeOrEventStat(player, Stat.DisableUtilityFlasks);

    public static string? EquipmentPlacementRefusal(Player player, byte row, Item item)
    {
        if (row == PlayerInventories.Ring3
            && !Ring3Enabled(player, ItemsOf(player).EquipmentSnapshot())
            && CharacterPlayerStats(player).GetValueOrDefault(Stat.EnableRingSlot3) <= 0)
            return "third ring slot is not unlocked (requires enable_ring_slot_3)";
        if (row == PlayerInventories.Amulet && AmuletSlotDisabled(player))
            return "amulet slot is disabled (disable_amulet_slot)";
        if (row == PlayerInventories.Belt && BeltSlotDisabled(player))
            return "belt slot is disabled (disable_belt_slot)";
        return null;
    }

    sealed class StatEquipment(IReadOnlyList<(byte Row, InventoryItem Item)> items) : IReadOnlyList<(byte Row, InventoryItem Item)>
    {
        public int Count => items.Count;
        public (byte Row, InventoryItem Item) this[int index] => items[index];
        public IEnumerator<(byte Row, InventoryItem Item)> GetEnumerator() => items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Complete item inputs for stat calculation. Additional sources never become socket or skill hosts.</summary>
    public static IReadOnlyList<(byte Row, InventoryItem Item)> EquipmentForStats(Player player,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null)
    {
        equipment ??= ItemsOf(player).EquipmentSnapshot();
        if (equipment is StatEquipment) return equipment;
        var effective = EnergyBladeEquipment(player, equipment);
        bool? ring3Enabled = null;
        bool hasRing3 = false;
        for (int i = 0; i < effective.Count; i++)
            if (effective[i].Row == PlayerInventories.Ring3) { hasRing3 = true; break; }
        if (hasRing3 && !(ring3Enabled = Ring3Enabled(player, effective)).Value)
            effective = effective.Where(e => e.Row != PlayerInventories.Ring3).ToArray();
        if (!GameEvents.ItemStatSources.Any)
            return ReferenceEquals(equipment, effective) ? equipment : new StatEquipment(effective);
        var result = new List<(byte Row, InventoryItem Item)>(effective);
        var ids = equipment.Select(e => e.Item.Id).ToHashSet();
        foreach (var (owner, run) in GameEvents.ItemStatSources.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(GameEvents.ItemStatSources), () =>
            {
                foreach (var entry in run(player, equipment))
                    if (ItemModStats.EquipmentRows.Contains(entry.Row)
                        && (entry.Row != PlayerInventories.Ring3 || (ring3Enabled ??= Ring3Enabled(player, effective)))
                        && ids.Add(entry.Item.Id))
                        result.Add(entry);
            });
        return new StatEquipment(result);
    }
}
