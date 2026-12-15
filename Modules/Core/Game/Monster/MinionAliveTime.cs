public static partial class Game
{
    // Necromantic bloodline (Afarud Ritual): damageable minions deal and take increased damage for every whole second since
    // they arrived in the area. A new body (area change, revival) restarts the clock; a replacement of the same minion
    // keeps it. The client's stat text caps them at 150% and 50%.
    const int AliveDamageCap = 150, AliveDamageTakenCap = 50;

    sealed class AliveClock { public double Since = double.NaN; }
    static readonly RuleTable<GolemState.Golem, AliveClock> AliveClocks = new();

    static double MinionAliveSince(GolemState.Golem g, double now)
    {
        var clock = AliveClocks.GetValue(g, static _ => new());
        if (double.IsNaN(clock.Since)) clock.Since = now;
        return clock.Since;
    }

    static void MinionAliveCarry(GolemState.Golem from, GolemState.Golem to, double now)
    {
        if (AliveClocks.TryGetValue(from, out var clock) && !double.IsNaN(clock.Since))
            AliveClocks.AddOrUpdate(to, new AliveClock { Since = clock.Since });
    }

    // Agony Crawler and the Skitterbots cannot be damaged here, so they are not "damageable minions".
    static (int Damage, int Taken) MinionAliveBonus(GolemState.Golem g, IReadOnlyDictionary<uint, int> ownerStats, double now)
    {
        int damagePerSecond = GolemStat(ownerStats, Stat.MinionsHaveDamagePlusPctPerSecondTheyHaveBeenAlive);
        int takenPerSecond = GolemStat(ownerStats, Stat.MinionsHaveDamageTakenPlusPctPerSecondTheyHaveBeenAlive);
        if (damagePerSecond == 0 && takenPerSecond == 0 || GolemCannotBeDamaged(g)) return (0, 0);
        int seconds = (int)Math.Clamp(Math.Floor(now - MinionAliveSince(g, now)), 0, 100000);
        return (Scaled(damagePerSecond, AliveDamageCap), Scaled(takenPerSecond, AliveDamageTakenCap));

        int Scaled(int perSecond, int cap) => perSecond == 0 ? 0 : (int)Math.Clamp((long)perSecond * seconds, -cap, cap);
    }
}
