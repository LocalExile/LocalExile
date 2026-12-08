public static partial class Game
{
    const string BarnacleAuraTemplate = "CrustaceousGrowthBarnicleAura";
    static readonly StackingMonsterDebuff Barnacles = new(2729, BarnacleAuraTemplate, 10, 30,
        new Dictionary<uint, int>
        {
            [Stat.BaseSelfChillDurationMinusPct] = -5,
            [Stat.BaseFromEnemyPhysicalDamagePctToConvertToCold] = 5,
            [Stat.BaseSelfFreezeDurationMinusPct] = -5,
        });

    sealed class BarnaclePulse(GameArea area, double next)
    {
        public GameArea Area { get; } = area;
        public double Next { get; set; } = next;
    }

    static readonly RuleTable<Player, BarnaclePulse> BarnaclePulses = new();

    static void StepBarnacleDebuffLocked(Player player, double now, int radius)
    {
        if (player.PlayerLife == 0 || radius <= 0)
        {
            BarnaclePulses.Remove(player);
            return;
        }
        var area = player.Area;
        if (!BarnaclePulses.TryGetValue(player, out var pulse) || !ReferenceEquals(pulse.Area, area))
        {
            BarnaclePulses.AddOrUpdate(player, new(area, now + 1));
            return;
        }
        if (now < pulse.Next) return;
        pulse.Next += Math.Floor(now - pulse.Next) + 1;
        var origin = player.Walk.Position(now);
        foreach (var (_, enemy) in area.MonstersNear(origin, radius))
            if (enemy is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                && Dist(origin, enemy.Walk.Position(now)) <= radius)
                ApplyBarnaclesLocked(area, enemy);
    }

    internal static void ApplyBarnaclesLocked(GameArea area, SpawnedMonster enemy) => Barnacles.Apply(area, enemy);
}
