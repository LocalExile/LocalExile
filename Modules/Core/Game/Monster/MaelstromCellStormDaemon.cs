/// <summary>
/// Dario's Orb of Storms (the Maelström Cell's Lightning and Final forms): MaelstromCellSummonOrbOfStormsDaemon (6688)
/// summons a helper daemon at the player (SummonedSpecificMonsters 308) which casts the orb and does nothing else.
/// </summary>
public static partial class Game
{
    internal const int MaelstromCellStormSummon = 6688;
    const string MaelstromCellStormDaemon = "Metadata/Monsters/Daemon/DaemonMaelstromCellOrbOfStorms";

    // The daemon's .ot (AbstractDaemon) makes it hidden, undamageable and untargetable; its AI is NoAi, so the server
    // casts its one skill (MonsterVarieties GrantedEffectsKeys). The orb dies with its caster
    // (storm_cloud_destroy_when_caster_dies), so the daemon lasts as long as the orb.
    static void StartMaelstromCellStorm(Player player, uint id, SpawnedMonster daemon, MonsterCatalog.Variety variety)
    {
        if (variety.GrantedEffects is not [var orb, ..]) return;
        var attack = BossKits.TriggeredHit(player, daemon, variety, orb, 0x4000) with { Spell = true };
        double seconds = GolemData.Skill(SkillsFor(player), orb, daemon.Level).Stats
            .GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        // ESTIMATED: the daemon goes one second after its orb; less could end the orb early.
        daemon.ExpiresAt = AreaTime(player) + seconds + 1;
        using (ProjectileMutation(player))
            if (MonsterPresent(player, id, daemon))
                EncounterProjectiles(player).ReleaseHostileStormOrb(id, daemon, attack,
                    daemon.Walk.Position(AreaTime(player)));
    }
}
