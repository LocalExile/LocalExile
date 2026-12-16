using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string PenanceMarkEffect = "PenanceMark";
    const string PenancePhantasmVariety = "Metadata/Monsters/SummonedPhantasm/SummonedPhantasmPenanceMark";

    sealed class PenanceSpawnClock
    {
        public double NextWave;
    }

    static readonly RuleTable<SpawnedMonster, PenanceSpawnClock> PenanceWaves = new();
    static readonly MonsterModSet PenancePhantasmMods = MonsterModSet.None with
    {
        Effects = MonsterModEffects.None.Plus(Stat.ImmuneToCurses, 1).Plus(Stat.CannotBeKnockedBack, 1),
    };

    static void PenanceMarkOnHitLocked(Player player, SpawnedMonster target, double now)
    {
        if (!target.HasCurses || target.Curses[Stat.PenanceMarkSummonPhantasmsWhenHit] <= 0
            || !target.Hostile || target.Invulnerable || target.EntranceGrace) return;

        // The same Mark from more than one player cannot stack. Reapplying it cannot reset this target's cooldown.
        var clock = PenanceWaves.GetValue(target, _ => new());
        if (now < clock.NextWave) return;
        MonsterCurses.Curse? strongest = null;
        int count = 0;
        foreach (var curse in target.Curses.All.Values)
        {
            if (curse.Effect != PenanceMarkEffect || !curse.IsActiveAt(now)) continue;
            int phantasms = curse.Stats.GetValueOrDefault(Stat.PenanceMarkSummonPhantasmsWhenHit);
            if (phantasms <= count) continue;
            strongest = curse;
            count = phantasms;
        }
        if (strongest is not { SkillEffectSeconds: > 0 }
            || Monsters.Find(PenancePhantasmVariety) is not { Supported: true } variety) return;

        clock.NextWave = now + 1;
        QueuePenanceWave(player, target, variety, count, strongest.SkillEffectSeconds, now);
    }

    static void QueuePenanceWave(Player player, SpawnedMonster target, MonsterCatalog.Variety variety,
        int count, double seconds, double now)
    {
        var area = player.Area;
        var at = target.Walk.Position(now);
        _ = AreaFrames.Start(async () =>
        {
            bool Current() => ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea;
            for (int i = 0; i < count && Current(); i++)
            {
                var (x, y) = ScatterDropPosition(player, at, AreaRng(player));
                await SpawnMonster(player, variety, target.Level, MonsterRarity.Normal, x, y,
                    extraMods: PenancePhantasmMods, ownedCurrent: Current, owned: (_, phantasm) =>
                    {
                        phantasm.ExpiresAt = AreaTime(player) + seconds;
                        phantasm.NoRewards = true;
                        phantasm.SummonerId = target.ObjectId;
                    });
            }
        });
    }
}
