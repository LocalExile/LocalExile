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
    /// <summary>Safe finite world-Z bounds so <see cref="BlobWriter.FixedHeight"/> never overflows <see cref="int"/> or
    /// collides with <see cref="InstanceProtocol.FollowTerrain"/> (<c>0x7fffffff</c>).</summary>
    public const float MinWorldZ = -100_000f;
    public const float MaxWorldZ = 100_000f;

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

    /// <summary>Returns the <c>0x1ba</c> <c>MoveTo</c> height marker for <paramref name="monster"/>: fixed-height marker
    /// when <see cref="SpawnedMonster.FixedElevationZ"/> is set, or <see cref="InstanceProtocol.FollowTerrain"/>.</summary>
    public static uint MoveHeightMarker(SpawnedMonster monster)
    {
        ArgumentNullException.ThrowIfNull(monster);
        return monster.FixedElevationZ is float z && float.IsFinite(z)
            ? (uint)BlobWriter.FixedHeight(Math.Clamp(z, MinWorldZ, MaxWorldZ)).I
            : InstanceProtocol.FollowTerrain;
    }

    /// <summary>Whether ground melee attacks can reach <paramref name="monster"/>.</summary>
    public static bool IsMeleeReachable(SpawnedMonster monster)
    {
        ArgumentNullException.ThrowIfNull(monster);
        return !monster.MeleeUntargetable;
    }

    /// <summary>
    /// Updates <paramref name="monster"/>'s native <c>.act</c> stance byte and builds the S→C <c>0x1b5</c> packet.
    /// Returns <c>false</c> with <c>packet = null</c> when both the monster and its origin record
    /// already hold <paramref name="stance"/>.
    /// </summary>
    public static bool TrySetStance(Player player, uint id, SpawnedMonster monster, byte stance, out byte[]? packet,
        string? actionKey = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        packet = null;
        lock (monster.FlightGate)
        {
            if (monster.Dead || monster.Life == 0) return false;
            if (actionKey is not null) monster.CustomStanceActionKey = actionKey;

            var origins = player.Instance?.World.MonsterOrigins;
            bool originMatches = origins is null || !origins.TryGetValue(id, out var existingOrigin)
                || existingOrigin.Object.ActorStance == stance;
            bool minionMatches = !player.MinionOrigins.TryGetValue(id, out var existingMinion)
                || existingMinion.Object.ActorStance == stance;
            if (monster.ActorStance == stance && originMatches && minionMatches)
                return false;

            monster.ActorStance = stance;
            if (origins is not null && origins.TryGetValue(id, out var origin))
                origins[id] = origin with { Object = origin.Object with { ActorStance = stance } };
            if (player.MinionOrigins.TryGetValue(id, out var minionOrigin))
                player.MinionOrigins[id] = minionOrigin with { Object = minionOrigin.Object with { ActorStance = stance } };
        }

        packet = InstanceProtocol.SetStance(id, stance, InstanceProtocol.WorldOrderKey(id), 0xa001);
        return true;
    }

    /// <summary>
    /// Updates <paramref name="monster"/>'s fixed world-Z elevation (<c>null</c> restores terrain-following) and builds
    /// the S→C <c>0x1b7</c> teleport-in-place packet. Returns <c>false</c> with <c>packet = null</c> when unchanged.
    /// </summary>
    public static bool TrySetElevation(Player player, uint id, SpawnedMonster monster, float? worldZ, out byte[]? packet,
        double now = 0)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        packet = null;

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
            if (monster.Dead || monster.Life == 0) return false;
            var origins = player.Instance?.World.MonsterOrigins;
            bool originMatches = origins is null || !origins.TryGetValue(id, out var existingOrigin)
                || existingOrigin.Object.FixedHeight == fixedHeight;
            bool minionMatches = !player.MinionOrigins.TryGetValue(id, out var existingMinion)
                || existingMinion.Object.FixedHeight == fixedHeight;
            if (monster.FixedElevationZ == clamped && originMatches && minionMatches)
                return false;

            monster.FixedElevationZ = clamped;
            if (origins is not null && origins.TryGetValue(id, out var origin))
                origins[id] = origin with { Object = origin.Object with { FixedHeight = fixedHeight } };
            if (player.MinionOrigins.TryGetValue(id, out var minionOrigin))
                player.MinionOrigins[id] = minionOrigin with { Object = minionOrigin.Object with { FixedHeight = fixedHeight } };
        }

        var at = monster.Walk.Position(now);
        packet = fixedHeight is { } fh
            ? InstanceProtocol.Teleport(id, at.X, at.Y, (uint)fh.I, fh.F, InstanceProtocol.WorldOrderKey(id), 0)
            : InstanceProtocol.Teleport(id, at.X, at.Y, InstanceProtocol.FollowTerrain, InstanceProtocol.FollowTerrainZ,
                InstanceProtocol.WorldOrderKey(id), 0);
        return true;
    }
}
