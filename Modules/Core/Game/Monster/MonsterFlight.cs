public static partial class Game
{
    /// <summary>
    /// Switches a spawned monster's native <c>.act</c> stance byte (e.g. <c>0</c> = ground/Run, <c>1</c>+ = Hover/Fly/Enrage)
    /// and broadcasts S→C <c>0x1b5</c> to players in the area while keeping <c>MonsterOrigins</c> in sync for late joiners.
    /// Zero-allocation no-op when the monster already holds <paramref name="stance"/>.
    /// </summary>
    public static Task SetMonsterStanceAsync(Player player, uint id, SpawnedMonster monster, byte stance,
        string? actionKey = null, string? log = null)
    {
        if (!MonsterFlight.TrySetStance(player, id, monster, stance, out var packet, actionKey) || packet is null)
            return Task.CompletedTask;
        return SendWorldRecord(player, id, packet, log ?? $"0x01b5 monster 0x{id:x} stance {stance}");
    }

    /// <summary>
    /// Updates a spawned monster's fixed world-Z elevation (<c>null</c> restores terrain-following) and broadcasts
    /// S→C <c>0x1b7</c> to players in the area while keeping <c>MonsterOrigins</c> in sync for late joiners.
    /// Zero-allocation no-op when unchanged.
    /// </summary>
    public static Task SetMonsterElevationAsync(Player player, uint id, SpawnedMonster monster, float? worldZ,
        string? log = null)
    {
        double now = AreaTime(player);
        if (!MonsterFlight.TrySetElevation(player, id, monster, worldZ, out var packet, now) || packet is null)
            return Task.CompletedTask;
        return SendWorldRecord(player, id, packet,
            log ?? (worldZ is float z ? $"0x01b7 monster 0x{id:x} elevation z={z:0.##}" : $"0x01b7 monster 0x{id:x} follow terrain"));
    }

    /// <summary>
    /// Transitions a spawned monster into or out of an airborne/hovering combat phase: updates
    /// <see cref="SpawnedMonster.IsAirborne"/>, <see cref="SpawnedMonster.MeleeUntargetable"/>, optional
    /// <see cref="SpawnedMonster.CustomStanceActionKey"/>, and broadcasts any stance (<c>0x1b5</c>) and elevation
    /// (<c>0x1b7</c>) changes to the area.
    /// </summary>
    public static async Task SetMonsterAirborneAsync(Player player, uint id, SpawnedMonster monster, bool airborne,
        byte? stance = null, float? worldZ = null, bool? meleeUntargetable = null, string? actionKey = null, string? log = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monster);
        if (worldZ is float z && !float.IsFinite(z))
            throw new ArgumentOutOfRangeException(nameof(worldZ), worldZ, "World Z elevation must be finite.");

        var area = player.Area;
        monster.IsAirborne = airborne;
        monster.MeleeUntargetable = meleeUntargetable ?? airborne;
        if (actionKey is not null) monster.CustomStanceActionKey = actionKey;
        else if (!airborne) monster.CustomStanceActionKey = null;

        if (stance is byte nextStance)
            await SetMonsterStanceAsync(player, id, monster, nextStance, actionKey, log);

        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area))
            return;

        if (airborne)
        {
            if (worldZ is float airZ)
                await SetMonsterElevationAsync(player, id, monster, airZ, log);
        }
        else if (worldZ is float landZ)
        {
            await SetMonsterElevationAsync(player, id, monster, landZ, log);
        }
        else if (monster.FixedElevationZ is not null)
        {
            await SetMonsterElevationAsync(player, id, monster, null, log);
        }
    }
}
