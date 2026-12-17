public static partial class Game
{
    const int MercenaryArcEffect = 2307;

    internal static IEnumerable<(uint Target, (int X, int Y) From, int Remaining)> MercenaryArcPath(
        (uint Id, (int X, int Y) Position) first, (int X, int Y) from, int range, int chains,
        IReadOnlyList<(uint Id, (int X, int Y) Position)> targets)
    {
        HashSet<uint> main = [];
        var current = first;
        uint previous = 0;
        for (int remaining = chains; ; remaining--)
        {
            main.Add(current.Id);
            yield return (current.Id, from, remaining);
            if (remaining == 0) yield break;

            var nearby = targets.Where(x => x.Id != current.Id && x.Id != previous)
                .Select(x => (Target: x, Distance: Dist(current.Position, x.Position)))
                .Where(x => x.Distance <= range).OrderBy(x => x.Distance).ThenBy(x => x.Target.Id).ToArray();
            if (nearby.Length == 0) yield break;
            if (nearby.Skip(1).FirstOrDefault(x => !main.Contains(x.Target.Id)).Target is { Id: > 0 } secondary)
                yield return (secondary.Id, current.Position, remaining - 1);
            (previous, from, current) = (current.Id, current.Position, nearby[0].Target);
        }
    }

    static async Task ReleaseMercenaryArc(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence)
    {
        var area = player.Area;
        var peers = AreaPlayers(player).Where(peer => !peer.Paused && peer.Connection.PlayerSent).ToArray();
        var stats = GolemData.Skill(SkillsFor(player), MercenaryArcEffect, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int range = ArcChainRange(Get(Stat.ArcChainDistance), (long)Get(Stat.ChainingRangePlusPct)
            + monster.Effects[Stat.ChainingRangePlusPct]);
        int chains = FinalChainCount(Get(Stat.NumberOfChains), Get(Stat.SupportChainCountPlusPctFinal));
        double chainMore = Get(Stat.ArcDamagePlusPctFinalForEachRemainingChain) / 100d;
        (uint Target, (int X, int Y) From, int Remaining)[] path = [];
        await SendWorldBatch(player, [], _ =>
        {
            if (!ReferenceEquals(player.Area, area) || !MonsterActionCurrent(player, id, monster, action)) return null;
            double now = AreaTime(player);
            var from = monster.Walk.Position(now);
            var candidates = MercenaryCombatTargets(peers, area, monster, now).DistinctBy(x => x.Id).ToArray();
            var first = candidates.FirstOrDefault(x => x.Id == player.Id);
            if (first.Id != 0 && Dist(from, first.Position) <= attack.Range && MeleeArcSight(player, from, first.Position))
                path = MercenaryArcPath(first, from, range, chains, candidates).ToArray();
            return null;
        });

        bool initial = true;
        foreach (var (target, from, remaining) in path)
        {
            var hit = attack with { Damage = attack.Damage.Scale(Math.Max(0, 1 + remaining * chainMore)) };
            double reach = initial ? attack.Range : range;
            initial = false;
            var only = new HashSet<uint> { target };
            var struck = new HashSet<uint>();
            foreach (var peer in peers)
            {
                await MonsterPeerAreaHit(peer, area, id, monster, hit, from, reach, sequence, hitOnce: struck,
                    current: () => MonsterPresent(peer, id, monster), targets: only);
                if (struck.Count != 0) break;
            }
        }
    }
}
