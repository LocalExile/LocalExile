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
        caster.Rage.Hit(now, inputs, attack: true, melee: false, critical: false, maximumChanceRoll: 0);
    }

    static async Task TickMercenaryChains(Player player)
    {
        var area = player.Area;
        if (!MercenaryChains.TryGetValue(area, out var casters) || casters.Count == 0) return;
        List<(uint Id, SpawnedMonster Source, MercenaryChain Link, (int X, int Y) Centre, HashSet<uint> Targets)> snaps = [];
        var peers = AreaPlayers(player).ToArray();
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
                    if (!ends.TryGetValue(link.Target, out var at))
                        BreakMercenaryChain(area, id, caster, i, null);
                    else if (Dist(origin, at) > link.Length)
                        BreakMercenaryChain(area, id, caster, i, at);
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
                targets: targets, current: () => MonsterPresent(peer, id, source))));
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
