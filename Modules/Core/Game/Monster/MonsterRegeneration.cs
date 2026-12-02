using GameServer.Core.Protocol.Instance;

/// <summary>
/// Monsters with life regeneration (of the Hydra) regain life: every 15 frames (about 0.5 s) the area adds it and every
/// player is sent the new life (S→C 0x1b1) of each one that changed, as for hits. The area's system, once for the area:
/// each connection's loop used to step it, so in an instance of two players the monsters regenerated twice as fast.
/// </summary>
public static class MonsterRegeneration
{
    const int EveryFrames = 15;
    internal static double IntervalSeconds => EveryFrames * Program.FrameMs / 1000d;

    public static void Start(GameArea area, Player player, object source)
    {
        // Capture area-scoped handles (never the joining Player, who may leave while others stay in the instance).
        var frames = player.Frames;
        Game.RegisterAreaFrames(area, frames);
        double last = double.NaN;
        area.Systems.Add("monster regeneration", AreaPhase.Recovery, a =>
        {
            double now = a.Time, seconds = double.IsNaN(last) ? 0 : now - last;
            last = now;
            if (seconds <= 0) return;
            var living = a.SyncLivingMonsters();
            if (living.Count > 0)
            {
                Game.RegenerateMonstersLocked(a, living, seconds, now);
                for (int i = 0; i < living.Count; i++)
                {
                    var (id, m) = living[i];
                    Game.StepMonsterEnergyShieldLocked(a, id, m, seconds, now);
                    Game.StepMonsterWardLocked(a, id, m, now);
                }
                Game.StepMonsterChargesLocked(a, living, now, frames.Rng);
            }
            Game.StepMonsterAurasLocked(a, frames, living, seconds, now);
            Game.StepMonsterRulesLocked(a, living, now);
        }, every: EveryFrames, source: source);
    }

}
