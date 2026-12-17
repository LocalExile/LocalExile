using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryChainHook = 10642;

    sealed record MercenaryChain(uint Target, int Length, int Rage, ushort Buff, MonsterAttack Attack,
        ushort Sequence);

    sealed class MercenaryChainCaster(SpawnedMonster source)
    {
        public readonly SpawnedMonster Source = source;
        public readonly RageState Rage = new();
        public readonly List<MercenaryChain> Links = [];
        public readonly List<(MercenaryChain Link, (int X, int Y) Centre)> Snaps = [];
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MercenaryChainCaster>> MercenaryChains = new();

    static bool MercenaryChainHookContact(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) aim, double now, ushort sequence = MonsterActionSequence)
    {
        if (attack.Effect != MercenaryChainHook || attack.AreaRadius > 0) return false;
        if (!source.Hostile || !source.CanFight(player) || !MonsterPresent(player, id, source)
            || MonsterDamageSuppressed(source, now)) return true;

        var stats = GolemData.Skill(SkillsFor(player), MercenaryChainHook, source.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int length = Get(Stat.ChainHookAttachmentRange), maximum = Get(Stat.ChainHookMaxAttachedTargets);
        int count = Math.Min(maximum, Get(Stat.ChainHookAttachesToXTargets));
        int reach = Math.Min(length, ChainHookRange(Get(Stat.ChainHookRangePlusPct)));
        if (count <= 0 || reach <= 0) return true;

        var area = player.Area;
        var casters = MercenaryChains.GetOrCreateValue(area);
        if (!casters.TryGetValue(id, out var caster) || !ReferenceEquals(caster.Source, source))
            casters[id] = caster = new(source);
        var candidates = MercenaryCombatTargets(AreaPlayers(player), area, source, now).ToDictionary(t => t.Id, t => t.Position);
        var origin = source.Walk.Position(now);
        var direction = origin == aim ? (0d, -1d) : GroundSlamWave.Direction(origin, aim);
        double radius = SkillArea.Radius(TrarthusSnapBaseRadius, key => key == Stat.ActiveSkillBaseRadiusPlus ? 0 : Get(key), spell: false)
            * source.Effects.AreaScaleFactor;
        var snap = attack with { AreaRadius = radius, AreaHitsAllPlayers = true };
        int rage = Get(Stat.ChainHookAttachmentRageToGainPerHit);
        ushort buff = BuffRows.Find("chain_strike_attachment_buff");
        foreach (var (target, _) in candidates
            .Where(e => caster.Links.All(link => link.Target != e.Key))
            .Select(e => (Target: e.Key, Distance: Dist(origin, e.Value)))
            .Where(e => e.Distance <= reach && ChainHookInSector(origin, candidates[e.Target], direction, e.Distance, ChainHookSearchCosine)
                && ChainHookSight(player, origin, candidates[e.Target]))
            .OrderBy(e => e.Distance).ThenBy(e => e.Target).Take(count).ToArray())
        {
            if (caster.Links.Count >= maximum)
                BreakMercenaryChain(area, id, caster, 0, candidates.TryGetValue(caster.Links[0].Target, out var at) ? at : null);
            caster.Links.Add(new(target, length, rage, buff, snap, sequence));
            if (buff != 0)
                area.Buffs.Set(target, BuffRows.Spec(buff, id, null) with { SourceSkill = attack.SkillId });
        }
        return true;
    }

    static void BreakMercenaryChain(GameArea area, uint id, MercenaryChainCaster caster, int index, (int X, int Y)? centre)
    {
        var link = caster.Links[index];
        caster.Links.RemoveAt(index);
        if (link.Buff != 0) area.Buffs.Clear(link.Target, link.Buff, id);
        if (centre is { } at && link.Attack.AreaRadius > 0) caster.Snaps.Add((link, at));
    }

    static DamagePacket ApplyEnemyAttackResources(GameArea area, uint id, SpawnedMonster source, MonsterAttack attack,
        DamagePacket damage, double now)
    {
        damage = ApplyEnemyTraumaDamage(damage, source, attack, now);
        if (attack.Spell || attack.Secondary || !MercenaryChains.TryGetValue(area, out var casters)
            || !casters.TryGetValue(id, out var caster) || !ReferenceEquals(caster.Source, source)) return damage;
        int rage = caster.Rage.Read(now, RageStats.Inputs(key => source.Effects[key])).Effective;
        return rage > 0 ? damage.Scale(1 + rage / 100d) : damage;
    }

    static void GainMercenaryChainRage(Player player, uint id, SpawnedMonster source, MonsterAttack attack, uint target,
        (int X, int Y) at, double now)
    {
        if (attack.Spell || attack.Secondary || !MercenaryChains.TryGetValue(player.Area, out var casters)
            || !casters.TryGetValue(id, out var caster) || !ReferenceEquals(caster.Source, source)) return;
        var link = caster.Links.Find(link => link.Target == target);
        if (link is not { Rage: > 0 } || Dist(source.Walk.Position(now), at) > link.Length) return;
        var inputs = RageStats.Inputs(key => source.Effects[key]) with { GainOnAttackHit = link.Rage, MaximumOnHitGainChance = 0 };
        caster.Rage.Hit(now, inputs, attack: true, melee: true, critical: false, maximumChanceRoll: 0);
    }

    static (bool Found, bool Defeated, (int X, int Y) At) ChainTargetState(Player[] peers, uint targetId, double now)
    {
        foreach (var peer in peers)
        {
            if (peer.Id == targetId) return (true, peer.PlayerLife == 0, peer.Walk.Position(now));
            foreach (var golem in peer.Golems.All.Values.Concat(peer.Reservations.Fighters.Values).Concat(peer.Summons.Fighters.Values))
                if (golem.Id == targetId)
                    return (true, golem.Monster.Dead || golem.Monster.Life == 0, golem.Monster.Walk.Position(now));
            if (DarkEffigies.TryGetValue(peer, out var effigy) && effigy.Id == targetId)
                return (true, !DarkEffigyCurrent(effigy, now) || effigy.Body.Dead, effigy.Body.Walk.Position(now));
            if (peer.Companion is { } comp && comp.EntityId == targetId)
                return (true, comp.Monster.Dead || comp.Monster.Life == 0, comp.Monster.Walk.Position(now));
            foreach (var entry in ObservedAllies(peer).ToArray())
                if (entry.TryGetTarget(out var ally) && ally.Id == targetId)
                    return (true, !ally.Current(peer), ally.Body.Walk.Position(now));
            foreach (var totem in peer.Totems.All)
                if (totem.Id == targetId) return (true, !totem.Alive(now), totem.At);
        }
        return (false, false, default);
    }

    static async Task TickMercenaryChains(Player player)
    {
        var area = player.Area;
        if (!MercenaryChains.TryGetValue(area, out var casters) || casters.Count == 0) return;
        List<(uint Id, SpawnedMonster Source, MercenaryChain Link, (int X, int Y) Centre, HashSet<uint> Targets)> snaps = [];
        var peers = (player.Instance is { } instance ? AreaPlayersIn(instance, area) : AreaPlayers(player).ToArray())
            .Where(peer => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, area)).ToArray();
        await SendWorldBatch(player, [], _ =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area))
                return null;
            double now = AreaTime(player);
            foreach (var (id, caster) in casters.ToArray())
            {
                var source = caster.Source;
                if (!MonsterPresent(player, id, source))
                {
                    while (caster.Links.Count > 0) BreakMercenaryChain(area, id, caster, caster.Links.Count - 1, null);
                    casters.Remove(id);
                    continue;
                }
                if (caster.Links.Count == 0 && caster.Snaps.Count == 0)
                {
                    if (caster.Rage.Read(now, RageStats.Inputs(key => source.Effects[key])).Current == 0) casters.Remove(id);
                    continue;
                }
                var ends = MercenaryCombatTargets(peers, area, source, now).ToDictionary(t => t.Id, t => t.Position);
                var origin = source.Walk.Position(now);
                for (int i = caster.Links.Count - 1; i >= 0; i--)
                {
                    var link = caster.Links[i];
                    var state = ChainTargetState(peers, link.Target, now);
                    if (!state.Found)
                        BreakMercenaryChain(area, id, caster, i, null);
                    else if (state.Defeated)
                        BreakMercenaryChain(area, id, caster, i, state.At);
                    else if (Dist(origin, state.At) > link.Length)
                        BreakMercenaryChain(area, id, caster, i, state.At);
                }
                if (caster.Snaps.Count == 0) continue;
                var targets = ends.Keys.ToHashSet();
                foreach (var (link, centre) in caster.Snaps)
                    snaps.Add((id, source, link, centre, targets));
                caster.Snaps.Clear();
            }
            return null;
        });
        foreach (var (id, source, link, centre, targets) in snaps)
            await Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, source, link.Attack,
                centre, link.Attack.AreaRadius, link.Sequence, coverage: at => ChainHookSight(peer, centre, at),
                targets: targets, current: () => MonsterAreaAlive(area, id, source)
                    && !MonsterDamageSuppressed(source, AreaTime(peer)))));
    }

    static void RemoveMercenaryChainsOnUnload()
    {
        foreach (var (area, casters) in MercenaryChains)
        {
            void Remove(GameArea world)
            {
                foreach (var (id, caster) in casters)
                    while (caster.Links.Count > 0) BreakMercenaryChain(world, id, caster, caster.Links.Count - 1, null);
                casters.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}
