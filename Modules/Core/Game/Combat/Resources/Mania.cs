public static partial class Game
{
    const int ManiaRadius = 60;
    static readonly StackingMonsterDebuff Mania = new(1500, "GloriousMadnessMania", 15, 15,
        new Dictionary<uint, int>
        {
            [Stat.BaseDamageTakenPlusPct] = 4,
            [Stat.ActionSpeedMinusPct] = 2,
            [Stat.LifeRecoveryRatePlusPct] = -10,
            [Stat.EnergyShieldRecoveryRatePlusPct] = -10,
        });

    static void StepManiaLocked(Player player, double now)
    {
        var state = player.Madness;
        if (!state.Active)
        {
            state.NextMania = 0;
            return;
        }
        if (state.NextMania <= 0)
        {
            state.NextMania = now + 1;
            return;
        }
        if (now < state.NextMania) return;
        state.NextMania = now + 1;
        if (CharacterPlayerStats(player).GetValueOrDefault(Stat.InflictManiaOnNearbyEnemiesEverySecondWhileAffectedByGloriousMadness) <= 0)
            return;

        var origin = player.Walk.Position(now);
        foreach (var (_, enemy) in player.Area.MonstersNear(origin, ManiaRadius))
            if (enemy is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                && Dist(origin, enemy.Walk.Position(now)) <= ManiaRadius)
                ApplyManiaLocked(player.Area, enemy);
    }

    internal static void ApplyManiaLocked(GameArea area, SpawnedMonster enemy) => Mania.Apply(area, enemy);
}
