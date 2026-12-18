public static partial class Game
{
    internal const int MercenaryHolySweep = 120;

    static async Task ReleaseMercenaryHolySweep(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        int action, ushort sequence, (int X, int Y) facing)
    {
        var stats = GolemData.Skill(SkillsFor(player), MercenaryHolySweep, source.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        var area = player.Area;
        var instance = player.Instance;
        bool Present() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, source)
            && !MonsterDamageSuppressed(source, AreaTime(player));
        bool Current() => Present() && MonsterActionCurrent(player, id, source, action);

        double contactAt = AreaTime(player);
        var centre = source.Walk.Position(contactAt);
        double scale = source.Effects.AreaScaleFactor;
        var struck = new List<(uint Id, (int X, int Y) At)>();
        var peers = AreaPlayers(player).ToArray();
        var targets = MercenaryCombatTargets(peers, area, source, contactAt).Select(target => target.Id).ToHashSet();
        var seen = new HashSet<uint>();
        foreach (var peer in peers)
            await MonsterPeerAreaHit(peer, area, id, source, attack, centre, attack.AreaRadius * scale, sequence,
                hitOnce: seen, current: Current, targets: targets, onTargetHit: (target, at) => struck.Add((target, at)));

        if (struck.Count == 0 || HolySweepHammers.For(Get) is not { } hammers || !Present()) return;
        var ordered = ClientEntityGrid.Ordered(player, struck, target => target.Id, target => target.At);
        var picked = HolySweepHammers.Pick(ordered, hammers.Count, sequence, id,
            target => HolySweepHammers.SweepAngle(centre, facing, target.At));
        double radius = SkillArea.Radius(hammers.BaseRadius, Get, spell: false) * scale;
        var hammer = attack with
        {
            AreaRadius = radius, Damage = attack.Damage.Scale(hammers.More), CannotBeEvaded = hammers.CannotBeEvaded,
        };
        MonsterAreaAfter(player, area, Math.Max(0, contactAt + HolySweepHammers.FallSeconds - AreaTime(player)), async () =>
        {
            if (instance is null || AreaViewer(player, instance, area) is not { } view) return;
            bool Here(Player peer) => ReferenceEquals(peer.Area, area) && MonsterPresent(peer, id, source)
                && !MonsterDamageSuppressed(source, AreaTime(peer));
            if (!Here(view)) return;
            var nearby = AreaPlayersIn(instance, area);
            var victims = MercenaryCombatTargets(nearby, area, source, AreaTime(view)).Select(target => target.Id).ToHashSet();
            foreach (var target in picked)
            {
                seen.Clear();
                foreach (var peer in nearby)
                    await MonsterPeerAreaHit(peer, area, id, source, hammer, target.At, radius, sequence,
                        hitOnce: seen, current: () => Here(peer), targets: victims);
            }
        });
    }
}
