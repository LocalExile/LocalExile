using GameServer.Core.Protocol.Instance;

/// <summary>
/// Framework-level plumbing for mutating a spawned monster's networked <c>StateMachine</c> component
/// (typeId 209 / <c>ClientInternalStateMachine</c> typeId 125; S→C <c>0x2bc</c> slot 20 reader <c>0x141e42a90</c>).
/// <para>
/// Contains zero game rules: validates the component index and shared-state names, skips no-op updates without
/// allocating, keeps <see cref="SpawnedMonster.States"/> and <c>MonsterOrigins</c> (and <c>MinionOrigins</c>) in sync
/// so late joiners receive the updated state in <c>0x2bb</c>, and encodes the full shared-state snapshot wire packet.
/// </para>
/// </summary>
public static class MonsterStateMachine
{
    /// <summary>Precomputed index of the <c>StateMachine</c> component on <paramref name="variety"/>, or −1.</summary>
    public static int ComponentIndex(MonsterCatalog.Variety? variety) => variety?.StateMachineComponentIndex ?? -1;

    /// <summary>
    /// Updates a single named shared state on <paramref name="monster"/> and builds the S→C <c>0x2bc</c> update packet.
    /// Returns <c>false</c> with <c>packet = null</c> (zero allocations) if the variety has no <c>StateMachine</c>,
    /// the state name does not exist, or the state already holds <paramref name="value"/>.
    /// </summary>
    public static bool TrySet(Player player, uint id, SpawnedMonster monster, string name, int value, out byte[]? packet) =>
        TrySetCore(player.Instance, player, id, monster, name, value, out packet);

    /// <summary>Commit to the captured instance even when no viewer remains to receive the update. Requires the
    /// monster to still occupy <paramref name="id"/> in its current area.</summary>
    public static bool TrySet(InstanceState? instance, Player? viewer, uint id, SpawnedMonster monster, string name, int value, out byte[]? packet)
    {
        packet = null;
        if (viewer is not null && viewer.Instance != instance) return false;
        var area = viewer?.Area ?? instance?.World.Frames.Area ?? monster.Binding?.Area;
        if (area is null || monster.ObjectId != id || area.Monsters.GetValueOrDefault(id) != monster) return false;
        return TrySetCore(instance, viewer, id, monster, name, value, out packet);
    }

    /// <summary>Commit a shared-state change even when the monster has already been removed from its area (for
    /// example a part break dispatched after a lethal shatter/corpse removal). The caller is responsible for checking
    /// that the removal/part generation still belongs to the same actor; no area-membership check is made here.</summary>
    public static bool TrySetCommitted(InstanceState? instance, Player? viewer, uint id, SpawnedMonster monster, string name, int value, out byte[]? packet)
    {
        packet = null;
        if (monster.ObjectId != id) return false;
        if (viewer is not null && viewer.Instance != instance) return false;
        return TrySetCore(instance, viewer, id, monster, name, value, out packet);
    }

    static bool TrySetCore(InstanceState? instance, Player? viewer, uint id, SpawnedMonster monster, string name, int value, out byte[]? packet)
    {
        packet = null;
        if (monster.Variety is not { } variety || monster.States is not { } current) return false;
        int componentIndex = variety.StateMachineComponentIndex;
        if (componentIndex < 0) return false;
        int stateIndex = current.IndexOf(name);
        if ((uint)stateIndex >= (uint)current.SharedStates.Count) return false;
        if (current.SharedStates[stateIndex] == value
            && (current.Overridden.Contains(stateIndex) || !IsClientWriter(variety, name)))
            return false;

        var updated = current.Set(name, value);
        Commit(instance, viewer, id, monster, updated);
        if (viewer is not null) packet = InstanceEntities.StateMachineUpdate(id, (byte)componentIndex, updated);
        return true;
    }

    /// <summary>
    /// Atomically updates multiple named shared states on <paramref name="monster"/> in one S→C <c>0x2bc</c> snapshot.
    /// Returns <c>false</c> with <c>packet = null</c> (zero allocations) when no named state changes.
    /// </summary>
    public static bool TrySet(Player player, uint id, SpawnedMonster monster, ReadOnlySpan<(string Name, int Value)> changes, out byte[]? packet)
    {
        packet = null;
        if (changes.IsEmpty || monster.Variety is not { } variety || monster.States is not { } current) return false;
        int componentIndex = variety.StateMachineComponentIndex;
        if (componentIndex < 0) return false;

        StateMachineData updated = current;
        bool changed = false;
        for (int i = 0; i < changes.Length; i++)
        {
            var (name, value) = changes[i];
            int stateIndex = updated.IndexOf(name);
            if ((uint)stateIndex >= (uint)updated.SharedStates.Count) continue;
            if (updated.SharedStates[stateIndex] == value
                && (updated.Overridden.Contains(stateIndex) || !IsClientWriter(variety, name)))
                continue;
            updated = updated.Set(name, value);
            changed = true;
        }
        if (!changed) return false;

        Commit(player.Instance, player, id, monster, updated);
        packet = InstanceEntities.StateMachineUpdate(id, (byte)componentIndex, updated);
        return true;
    }

    static bool IsClientWriter(MonsterCatalog.Variety variety, string name) =>
        variety.StateMeta.TryGetValue(name, out var meta) && meta.HasClientWriter;

    static void Commit(InstanceState? instance, Player? player, uint id, SpawnedMonster monster, StateMachineData updated)
    {
        monster.States = updated;
        if (instance?.World.MonsterOrigins is { } origins && origins.TryGetValue(id, out var origin))
            origins[id] = origin with { Object = origin.Object with { StateMachine = updated } };

        // Private minions/companions live only in an owner's MinionOrigins. Update every known owner even when no
        // viewer remains (the owner may have left the area/presence before the part break was dispatched).
        void Apply(Player? owner)
        {
            if (owner is null) return;
            if (owner.MinionOrigins.TryGetValue(id, out var minionOrigin))
                owner.MinionOrigins[id] = minionOrigin with { Object = minionOrigin.Object with { StateMachine = updated } };
        }
        Apply(monster.OriginOwner);
        if (player is not null && player.Instance == instance)
        {
            var owner = MonsterFlight.OriginOwner(player, id, monster);
            Apply(owner);
            Apply(player);
            if (owner.MinionOrigins.ContainsKey(id)) monster.RememberOriginOwner(owner);
            else if (player.MinionOrigins.ContainsKey(id)) monster.RememberOriginOwner(player);
        }
        if (instance is not null)
        {
            foreach (var peer in instance.PlayersSnapshot)
            {
                if (ReferenceEquals(peer, player) || !peer.MinionOrigins.ContainsKey(id)) continue;
                Apply(peer);
                monster.RememberOriginOwner(peer);
            }
        }
    }
}
