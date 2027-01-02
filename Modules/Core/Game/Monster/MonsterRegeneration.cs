using GameServer.Core.Protocol.Instance;

/// <summary>
/// Monsters with life regeneration (of the Hydra) regain life: every 15 frames (about 0.5 s) the area adds it and every
/// player is sent the new life (S→C 0x1b1) of each one that changed, as for hits. The area's system, once for the area:
/// each connection's loop used to step it, so in an instance of two players the monsters regenerated twice as fast.
/// </summary>
public static class MonsterRegeneration
{
    const int EveryFrames = 15;
    const int RecoveryMasteryRadius = 60;
    internal static double IntervalSeconds => EveryFrames * Program.FrameMs / 1000d;

    public static void Start(GameArea area, Player player, object source)
    {
        // Capture area-scoped handles (never the joining Player, who may leave while others stay in the instance).
        var frames = player.Frames;
        double last = double.NaN;
        area.Systems.Add("monster regeneration", AreaPhase.Recovery, a =>
        {
            double now = a.Time, seconds = double.IsNaN(last) ? 0 : now - last;
            last = now;
            if (seconds <= 0) return;
            var living = a.SyncLivingMonsters();
            var players = frames.Players();
            if (living.Count > 0)
            {
                List<((int X, int Y) At, int Pct)>? recoveryMasteries = null;
                foreach (var member in players)
                {
                    if (member.PlayerLife == 0 || member.Closed || member.LeavingArea) continue;
                    int mastery = Game.PlayerStat(member, Stat.LifeMasteryNearbyEnemyLifeRegenerationRatePlusPct);
                    if (mastery < 0) (recoveryMasteries ??= []).Add((member.Walk.Position(now), mastery));
                }
                Game.RegenerateMonstersLocked(living, seconds, now, nearbyRegeneration:
                    recoveryMasteries is null ? null : NearbyPct);
                for (int i = 0; i < living.Count; i++)
                {
                    var (id, m) = living[i];
                    Game.StepMonsterEnergyShieldLocked(a, id, m, seconds, now);
                    Game.StepMonsterWardLocked(a, id, m, now);
                    Game.StepMonsterAegisLocked(a, id, m, now);
                }
                Game.StepMonsterChargesLocked(a, living, now, frames.Rng);
                Game.StepMonsterBerserkingLocked(a, frames, living);

                int NearbyPct(SpawnedMonster monster)
                {
                    if (!monster.Hostile) return 0;
                    var target = monster.Walk.Position(now);
                    int strongest = 0;
                    foreach (var (at, pct) in recoveryMasteries!)
                    {
                        long dx = target.X - at.X, dy = target.Y - at.Y;
                        if (pct < strongest && dx * dx + dy * dy <= RecoveryMasteryRadius * RecoveryMasteryRadius)
                            strongest = pct;
                    }
                    return strongest;
                }
            }
            Game.StepMercenaryFrostShieldsLocked(a, now, players);
            Game.StepMonsterAurasForPlayersLocked(a, players, living, seconds, now);
            Game.StepMonsterGroundTrailsLocked(a, living, now);
            Game.StepMonsterSoulEatersLocked(a, living, now, players);
            Game.StepMonsterRulesLocked(a, living, now, players);
        }, every: EveryFrames, source: source);
    }

}
