using GameServer.Core.Protocol.Instance;

/// <summary>
/// Per-monster life regeneration, ES recharge, and ward recovery driven natively inside
/// <see cref="LifeComponent.Update(float)"/> (every 0.5 s on awake living monsters inside <see cref="World.Step"/>),
/// paired with a 15-frame <see cref="World.Effects"/> sweep for area-wide monster auras, trails, charges, and rules.
/// </summary>
public static class MonsterRegeneration
{
    const int EveryFrames = 15;
    const int RecoveryMasteryRadius = 60;
    internal static double IntervalSeconds => EveryFrames * Program.FrameMs / 1000d;

    public static void Start(World area, Player player, object source)
    {
        var frames = player.Frames;
        var recoveryMasteries = new List<((int X, int Y) At, int Pct)>();
        long masteriesFrame = -1;

        void RefreshMasteries(World w, double now)
        {
            if (masteriesFrame == w.Frame) return;
            masteriesFrame = w.Frame;
            recoveryMasteries.Clear();
            var players = frames.Players();
            for (int i = 0; i < players.Length; i++)
            {
                var member = players[i];
                if (member.PlayerLife == 0 || member.Closed || member.LeavingArea) continue;
                int mastery = Game.PlayerStat(member, Stat.LifeMasteryNearbyEnemyLifeRegenerationRatePlusPct);
                if (mastery < 0) recoveryMasteries.Add((member.Walk.Position(now), mastery));
            }
        }

        int NearbyPct(SpawnedMonster monster, double now)
        {
            if (!monster.Hostile || recoveryMasteries.Count == 0) return 0;
            var target = monster.Walk.Position(now);
            int strongest = 0;
            for (int i = 0; i < recoveryMasteries.Count; i++)
            {
                var (at, pct) = recoveryMasteries[i];
                long dx = target.X - at.X, dy = target.Y - at.Y;
                if (pct < strongest && dx * dx + dy * dy <= RecoveryMasteryRadius * RecoveryMasteryRadius)
                    strongest = pct;
            }
            return strongest;
        }

        // Native per-entity LifeComponent.Update(dt) hook (0.5 s per awake living monster).
        area.MonsterRecoverySource = source;
        area.MonsterRecoveryStep = (entity, seconds, now) =>
        {
            if (entity.MonsterComp is not { } mc) return;
            var m = mc.Body;
            if (m.Dead || m.Life == 0) return;
            RefreshMasteries(entity.World, now);
            Func<SpawnedMonster, int>? nearby = recoveryMasteries.Count > 0 ? mon => NearbyPct(mon, now) : null;
            Game.RegenerateSingleMonsterLocked(entity.Id, m, seconds, now, nearby);
            Game.StepMonsterEnergyShieldLocked(entity.World, entity.Id, m, seconds, now);
            Game.StepMonsterWardLocked(entity.World, entity.Id, m, now);
        };

        // Area-wide 15-frame monster aura / trail / charge / rule upkeep as a native World.Effects entry.
        area.Effects.Add(new AreaMonsterUpkeepEffect(area, frames, source));
    }

    sealed class AreaMonsterUpkeepEffect(World area, AreaFrames frames, object source) : ITimedEffect
    {
        double last = double.NaN;
        public bool Active => true;
        public bool Dead => false;
        public object? Source => source;

        public void Update(float dt)
        {
            if (area.Frame % EveryFrames != 0) return;
            double now = area.Time, seconds = double.IsNaN(last) ? 0 : now - last;
            last = now;
            if (seconds <= 0) return;
            var living = area.SyncLivingMonsters();
            var players = frames.Players();
            if (living.Count > 0)
                Game.StepMonsterChargesLocked(area, living, now, frames.Rng);
            Game.StepMonsterAurasForPlayersLocked(area, players, living, seconds, now);
            Game.StepMonsterGroundTrailsLocked(area, living, now);
            Game.StepMonsterRulesLocked(area, living, now, players);
        }
    }
}
