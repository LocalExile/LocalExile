using GameServer.Core.Protocol.Instance;

/// <summary>
/// Framework-level plumbing for mutating a spawned monster's networked stance (<c>Actor</c> stance byte, S→C <c>0x1b5</c>)
/// and fixed Z-elevation (<c>Positioned</c> fixed height, S→C <c>0x1b7</c>/<c>0x1ba</c>).
/// <para>
/// Contains zero game rules: validates inputs, skips no-op updates without allocating, keeps <see cref="SpawnedMonster"/>
/// and <c>MonsterOrigins</c>/<c>MinionOrigins</c> in sync so late joiners spawn in the same stance and elevation, and
/// builds the corresponding wire packets.
/// </para>
/// </summary>
public static class MonsterFlight
{
    public static bool IsCurrent(Player player, uint id, SpawnedMonster monster) =>
        !player.Closed && !player.LeavingArea && !monster.Dead && monster.Life > 0 && monster.ObjectId == id
        && monster.Binding is { } binding && binding.Area == player.Area && binding.Id == id
        && (!player.Area.Driven || player.Area.Owned) && player.Area.Monsters.GetValueOrDefault(id) == monster;

    internal static Player OriginOwner(Player player, uint id, SpawnedMonster monster)
    {
        Player owner = player;
        if (player.Instance is not null && (monster.OwnerId.HasValue || monster.IsAlliedCompanion))
            foreach (var peer in player.Instance.PlayersSnapshot)
                if (peer.Instance == player.Instance && peer.Area == player.Area
                    && (monster.IsAlliedCompanion || peer.Id == monster.OwnerId) && peer.MinionOrigins.ContainsKey(id))
                {
                    owner = peer;
                    break;
                }
        if (owner.MinionOrigins.ContainsKey(id)) monster.RememberOriginOwner(owner);
        return owner;
    }

    /// <summary>Safe finite world-Z bounds so <see cref="BlobWriter.FixedHeight"/> never overflows <see cref="int"/> or
    /// collides with <see cref="InstanceProtocol.FollowTerrain"/> (<c>0x7fffffff</c>).</summary>
    public const float MinWorldZ = MonsterObject.MinWorldZ;
    public const float MaxWorldZ = MonsterObject.MaxWorldZ;

    /// <summary>Converts an optional world-Z elevation (PoE convention: negative is above ground) into a
    /// <c>Positioned</c> fixed-height pair, or <c>null</c> to follow terrain.</summary>
    public static (int I, float F)? ToFixedHeight(float? worldZ)
    {
        if (worldZ is not float z) return null;
        if (!float.IsFinite(z))
            throw new ArgumentOutOfRangeException(nameof(worldZ), worldZ, "World Z elevation must be finite.");
        float clamped = Math.Clamp(z, MinWorldZ, MaxWorldZ);
        return BlobWriter.FixedHeight(clamped);
    }

    /// <summary>Whether ground melee attacks can reach <paramref name="monster"/>. This is flag-based
    /// (<see cref="SpawnedMonster.WorldHidden"/> and <see cref="SpawnedMonster.MeleeUntargetable"/>), not height-based:
    /// setting <see cref="SpawnedMonster.IsAirborne"/> or a world-Z elevation alone does not make a monster melee-
    /// unreachable. Use <c>Game.SetMonsterAirborneAsync</c> (which sets <c>MeleeUntargetable</c>, with an explicit
    /// override for low hover) to control reach.</summary>
    public static bool IsMeleeReachable(SpawnedMonster monster)
    {
        ArgumentNullException.ThrowIfNull(monster);
        return !monster.WorldHidden && !monster.MeleeUntargetable;
    }

    /// <summary>
    /// Updates <paramref name="monster"/>'s native <c>.act</c> stance byte and builds the S→C <c>0x1b5</c> packet.
    /// Returns <c>false</c> with <c>packet = null</c> when both the monster and its origin record
    /// already hold <paramref name="stance"/>. <paramref name="actionKey"/> is metadata
    /// (<see cref="SpawnedMonster.CustomStanceActionKey"/>): it is written only when the stance actually changes, and
    /// <c>null</c> leaves the existing key unchanged.
    /// </summary>
    public static bool TrySetStance(Player player, uint id, SpawnedMonster monster, byte stance, out byte[]? packet,
        string? actionKey = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        packet = null;
        lock (monster.FlightGate)
        {
            if (!IsCurrent(player, id, monster)) return false;
            var owner = OriginOwner(player, id, monster);

            var origins = player.Instance?.World.MonsterOrigins;
            bool originMatches = origins is null || !origins.TryGetValue(id, out var existingOrigin)
                || existingOrigin.Object.ActorStance == stance;
            bool minionMatches = !owner.MinionOrigins.TryGetValue(id, out var existingMinion)
                || existingMinion.Object.ActorStance == stance;
            if (monster.ActorStance == stance && originMatches && minionMatches)
                return false;

            if (actionKey is not null) monster.CustomStanceActionKey = actionKey;
            monster.ActorStance = stance;
            if (origins is not null && origins.TryGetValue(id, out var origin))
                origins[id] = origin with { Object = origin.Object with { ActorStance = stance } };
            if (owner.MinionOrigins.TryGetValue(id, out var minionOrigin))
                owner.MinionOrigins[id] = minionOrigin with { Object = minionOrigin.Object with { ActorStance = stance } };
        }

        packet = InstanceProtocol.SetStance(id, stance, InstanceProtocol.WorldOrderKey(id), 0xa001);
        return true;
    }

    /// <summary>
    /// Updates <paramref name="monster"/>'s fixed world-Z elevation (<c>null</c> restores terrain-following) and builds
    /// the S→C <c>0x1b7</c> teleport-in-place packet. Returns <c>false</c> with <c>packet = null</c> when unchanged.
    /// <paramref name="now"/> is area clock seconds used to sample the monster's current cell; when omitted
    /// (<see cref="double.NaN"/>) the current connection/area-frame clock is sampled instead of time 0.
    /// </summary>
    public static bool TrySetElevation(Player player, uint id, SpawnedMonster monster, float? worldZ, out byte[]? packet,
        double now = double.NaN)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        packet = null;

        if (double.IsNaN(now)) now = player.Frames.Now(player);
        if (!double.IsFinite(now)) throw new ArgumentOutOfRangeException(nameof(now));
        float? clamped = null;
        (int I, float F)? fixedHeight = null;
        if (worldZ is float z)
        {
            if (!float.IsFinite(z))
                throw new ArgumentOutOfRangeException(nameof(worldZ), worldZ, "World Z elevation must be finite.");
            clamped = Math.Clamp(z, MinWorldZ, MaxWorldZ);
            fixedHeight = BlobWriter.FixedHeight(clamped.Value);
        }

        lock (monster.FlightGate)
        {
            if (!IsCurrent(player, id, monster)) return false;
            var owner = OriginOwner(player, id, monster);
            var origins = player.Instance?.World.MonsterOrigins;
            bool originMatches = origins is null || !origins.TryGetValue(id, out var existingOrigin)
                || existingOrigin.Object.FixedHeight == fixedHeight;
            bool minionMatches = !owner.MinionOrigins.TryGetValue(id, out var existingMinion)
                || existingMinion.Object.FixedHeight == fixedHeight;
            if (monster.FixedElevationZ == clamped && originMatches && minionMatches)
                return false;

            var at = monster.Walk.Position(now);
            packet = fixedHeight is { } fh
                ? InstanceProtocol.Teleport(id, at.X, at.Y, (uint)fh.I, fh.F, InstanceProtocol.WorldOrderKey(id), 0)
                : InstanceProtocol.Teleport(id, at.X, at.Y, InstanceProtocol.FollowTerrain, InstanceProtocol.FollowTerrainZ,
                    InstanceProtocol.WorldOrderKey(id), 0);
            monster.FixedElevationZ = clamped;
            if (origins is not null && origins.TryGetValue(id, out var origin))
                origins[id] = origin with { Object = origin.Object with { FixedHeight = fixedHeight } };
            if (owner.MinionOrigins.TryGetValue(id, out var minionOrigin))
                owner.MinionOrigins[id] = minionOrigin with { Object = minionOrigin.Object with { FixedHeight = fixedHeight } };
        }

        return true;
    }
}
