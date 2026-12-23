using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string AstralTouchedMod = "MonsterModAstralDaemon";
    // BuffDefinitions astral_empowered_monster "Astrally Empowered": the buff MonsterBonuses MonsterFaridunAstralDaemon
    // pairs with the mod (BuffVisuals astrally_empowered: the astral_empowerment effect on the model; with no duration or
    // value the client draws no icon under the life bar).
    const ushort AstralEmpoweredBuff = 2697;

    /// <summary>map_enable_faridun_daemon (3.30's Mirage, set by whatever makes one): the map's own boss is Astral-touched,
    /// Mods MonsterModAstralDaemon; a scarab's or Beyond's boss is not. The mod has no stats, so the client draws no line for
    /// it under the boss's name; what shows it is the bonus's buff (<see cref="ShowAstralTouched"/>). The spells of its daemon
    /// (FaridunAstralDaemon: the ring nova and the slowing mines) are cast by <see cref="StartAstralDaemon"/>.</summary>
    static MonsterModSet MapAstralTouched(Player player, MonsterCatalog.Variety variety, MonsterModSet mods)
    {
        if (MapModsOf(player)?.Get(Stat.MapEnableFaridunDaemon) is not > 0 || !IsAuthoredMapBoss(player, variety)
            || MonsterModRolls.Mods.ById(AstralTouchedMod) is not { } mod || mods.Mods.Any(m => m.Hash == mod.Hash)) return mods;
        return mods with { Mods = [.. mods.Mods, new ItemMod(ModSection.Implicit, mod.Hash, [])] };
    }

    static bool IsAstralTouched(MonsterModSet mods) =>
        mods.Mods.Count > 0 && MonsterModRolls.Mods.ById(AstralTouchedMod) is { } mod && mods.Mods.Any(m => m.Hash == mod.Hash);

    /// <summary>The Astral-touched boss's buff, kept by the area's buffs so a player who comes in later sees it too.</summary>
    static void ShowAstralTouched(Player player, uint id, MonsterModSet mods)
    {
        if (!IsAstralTouched(mods)) return;
        player.Area.Buffs.Keep(id, BuffRows.Spec(AstralEmpoweredBuff, id, null));
        StartAstralDaemon(player, id);
    }

    /// <summary>Makes a spawned unique Astral-touched (Breach: Vruun with map_breach_faridun_empowered_monsters): the mod, the
    /// buff and the daemon's spells, as the map boss gets them.</summary>
    public static void MakeAstralTouched(Player player, uint id)
    {
        if (player.Area.Monsters.GetValueOrDefault(id) is not { } body || MonsterModRolls.Mods.ById(AstralTouchedMod) is not { } mod) return;
        if (!IsAstralTouched(body.Mods))
        {
            body.Mods = body.Mods with { Mods = [.. body.Mods.Mods, new ItemMod(ModSection.Implicit, mod.Hash, [])] };
            InvalidateRemnantAuraRoster(player.Area);
        }
        ShowAstralTouched(player, id, body.Mods);
    }

    /// <summary>Ends it at death (the row is CancelOnDeath; the area's buffs would send it again on the corpse).</summary>
    static void ClearAstralTouched(Player player, uint id, SpawnedMonster m)
    {
        if (m.Rarity == MonsterRarity.Unique && IsAstralTouched(m.Mods)) player.Area.Buffs.ClearRow(id, AstralEmpoweredBuff);
    }
}
