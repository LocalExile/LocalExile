using GameServer.Core.World;

public static partial class Game
{
    const int BloodTendrilReach = 25;
    // The client describes a narrow cone. Keep the initial cone and the later chain reach separate.
    const double BloodTendrilConeDot = .8660254037844386; // cos(30 degrees)
    // 3.29.3c BloodTendrils beam travel uses 50 cells scaled by chaining_range_+% (FUN_1414533f0).
    const int BloodTendrilChainReach = 50;

    static bool IsBloodTendrils(string? effect) => effect is "Exsanguinate" or "ExsanguinateAltX" or "ExsanguinateAltY";

    static List<KeyValuePair<uint, SpawnedMonster>> SelectBloodTendrils(Player player, (int X, int Y) origin,
        (int X, int Y) aim, uint requested, double now, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> caster, Func<uint, (int X, int Y), bool>? allowed = null)
    {
        long Get(uint stat) => (long)own.GetValueOrDefault(stat) + caster.GetValueOrDefault(stat);
        bool Eligible(uint id, SpawnedMonster m, (int X, int Y) at) =>
            m is { Hostile: true, OwnerId: null, Dead: false, Life: > 0, Invulnerable: false, WorldHidden: false, Asleep: false }
                && !MonsterAsleep(player, id) && allowed?.Invoke(id, at) != false;

        var targets = player.Area.MonstersNear(origin, BloodTendrilReach)
            .Select(pair => (Pair: pair, At: pair.Value.Walk.Position(now)))
            .Where(c => Dist(origin, c.At) <= BloodTendrilReach && Eligible(c.Pair.Key, c.Pair.Value, c.At)
                && MeleeArcSight(player, origin, c.At)).ToList();
        if (targets.Count == 0) return [];
        if (aim == origin)
            aim = targets.OrderByDescending(t => t.Pair.Key == requested)
                .ThenBy(t => Dist(origin, t.At)).ThenBy(t => t.Pair.Key).First().At;

        var direction = GroundSlamWave.Direction(origin, aim);
        int beamCount = (int)Math.Clamp(Get(Stat.BloodTendrilsBeamCount), 0, 256);
        var first = targets.Where(c =>
            (c.At.X - origin.X) * direction.X + (c.At.Y - origin.Y) * direction.Y
                >= BloodTendrilConeDot * Dist(origin, c.At))
            .OrderByDescending(c => c.Pair.Key == requested)
            .ThenBy(c => Dist(aim, c.At)).ThenBy(c => c.Pair.Key).Take(beamCount).ToArray();
        var selected = first.Select(c => c.Pair).ToList();
        if (selected.Count == 0 || Get(Stat.SkillCannotChainFromEnemies) != 0) return selected;
        int chains = Math.Min(256, FinalChainCount(Get(Stat.NumberOfChains),
            (int)Math.Clamp(Get(Stat.SupportChainCountPlusPctFinal), int.MinValue, int.MaxValue)));
        int extraChainChance = (int)Math.Clamp(Get(Stat.ExsanguinateAdditionalChainChancePct)
            + Get(Stat.AdditionalChainChancePct), 0, 100);
        if (chains == 0 && extraChainChance == 0) return selected;
        double chainReach = Math.Max(1, (100 + Get(Stat.ChainingRangePlusPct)) * BloodTendrilChainReach / 100d);

        // Reserve the initial targets before following any tendril. One cast applies its debuff at most once per enemy.
        var seen = new HashSet<uint>(selected.Select(target => target.Key));
        foreach (var beam in first)
        {
            var at = beam.At;
            int hops = chains + (extraChainChance > 0 && RandomRolls.Chance(extraChainChance, 100, AreaRng(player)) ? 1 : 0);
            for (int hop = 0; hop < hops; ++hop)
            {
                var next = player.Area.MonstersNear(at, chainReach)
                    .Where(pair => !seen.Contains(pair.Key))
                    .Select(pair => (Pair: pair, At: pair.Value.Walk.Position(now)))
                    .Where(c => Dist(at, c.At) <= chainReach && Eligible(c.Pair.Key, c.Pair.Value, c.At)
                        && MeleeArcSight(player, at, c.At))
                    .OrderBy(c => Dist(at, c.At)).ThenBy(c => c.Pair.Key).FirstOrDefault();
                if (next.Pair.Key == 0) break;
                seen.Add(next.Pair.Key);
                selected.Add(next.Pair);
                at = next.At;
            }
        }
        return selected;
    }
}
