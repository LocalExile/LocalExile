public static partial class Game
{
    const int MercenaryArcEffect = 2307;

    internal static IEnumerable<(uint Target, (int X, int Y) From, int Remaining)> MercenaryArcPath(
        (uint Id, (int X, int Y) Position) first, (int X, int Y) from, int range, int chains,
        IReadOnlyList<(uint Id, (int X, int Y) Position)> targets)
    {
        HashSet<uint> main = [];
        var current = first;
        for (int remaining = chains; ; remaining--)
        {
            if (!main.Add(current.Id)) yield break;
            yield return (current.Id, from, remaining);
            if (remaining == 0) yield break;

            var nearby = targets.Where(x => !main.Contains(x.Id))
                .Select(x => (Target: x, Distance: Dist(current.Position, x.Position)))
                .Where(x => x.Distance <= range).OrderBy(x => x.Distance).ThenBy(x => x.Target.Id).ToArray();
            if (nearby.Length == 0) yield break;
            foreach (var branch in nearby.Skip(1))
                if (main.Add(branch.Target.Id))
                {
                    yield return (branch.Target.Id, current.Position, remaining - 1);
                    break;
                }
            (from, current) = (current.Position, nearby[0].Target);
        }
    }

    static async Task ReleaseMercenaryArc(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, uint targetId)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var peers = AreaPlayersIn(instance, area).Where(peer => !peer.Paused && peer.Connection.PlayerSent).ToArray();
        var stats = GolemData.Skill(SkillsFor(player), MercenaryArcEffect, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int range = ArcChainRange(Get(Stat.ArcChainDistance), (long)Get(Stat.ChainingRangePlusPct)
            + monster.Effects[Stat.ChainingRangePlusPct]);
        int chains = FinalChainCount(Get(Stat.NumberOfChains), Get(Stat.SupportChainCountPlusPctFinal));
        // GrantedEffectStatSets 2317 (MercenaryArcEffect 2307) carries no arc_damage_+%_final_for_each_remaining_chain:
        // the encounter Arc has no remaining-chain damage decay (the player's effect 2306 does).
        double chainMore = Get(Stat.ArcDamagePlusPctFinalForEachRemainingChain) / 100d;
        bool Current() => MonsterActionRunning(area, id, monster, action);
        bool Alive(Player peer) => ReferenceEquals(peer.Area, area) && MonsterAreaAlive(area, id, monster);
        (uint Target, (int X, int Y) From, int Remaining)[] path = [];
        if (AreaViewer(player, instance, area) is not { } sender) return;
        await SendWorldBatch(sender, [], _ =>
        {
            if (!Current()) return null;
            double now = AreaTime(sender);
            var from = monster.Walk.Position(now);
            var candidates = MercenaryCombatTargets(peers, area, monster, now).DistinctBy(x => x.Id).ToArray();
            var first = candidates.FirstOrDefault(x => x.Id == targetId);
            if (first.Id == 0)
                first = candidates.Where(x => Dist(from, x.Position) <= attack.Range && MeleeArcSight(sender, from, x.Position))
                    .OrderBy(x => Dist(from, x.Position)).ThenBy(x => x.Id).FirstOrDefault();
            if (first.Id != 0 && Dist(from, first.Position) <= attack.Range && MeleeArcSight(sender, from, first.Position))
                path = MercenaryArcPath(first, from, range, chains, candidates).ToArray();
            return null;
        });

        bool initial = true;
        var struckAll = new HashSet<uint>();
        foreach (var (target, from, remaining) in path)
        {
            var hit = attack with { Damage = attack.Damage.Scale(Math.Max(0, 1 + remaining * chainMore)) };
            double reach = initial ? attack.Range : range;
            initial = false;
            var only = new HashSet<uint> { target };
            foreach (var peer in peers)
            {
                await MonsterPeerAreaHit(peer, area, id, monster, hit, from, reach, sequence, hitOnce: struckAll,
                    current: () => Alive(peer), targets: only);
                if (struckAll.Contains(target)) break;
            }
        }
    }
}
