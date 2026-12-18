using GameServer.Core.Projectiles;

public static partial class Game
{
    sealed class TrarthusTargetLinks
    {
        readonly Lock gate = new();
        readonly Dictionary<uint, TrarthusLink> byOwner = [];

        public bool Contains(uint owner) { lock (gate) return byOwner.ContainsKey(owner); }

        public bool TryAdd(uint owner, TrarthusLink link)
        {
            lock (gate) return byOwner.TryAdd(owner, link);
        }

        public void Remove(uint owner, TrarthusLink link)
        {
            lock (gate)
            {
                if (byOwner.TryGetValue(owner, out var current) && ReferenceEquals(current, link))
                    byOwner.Remove(owner);
            }
        }

        public int RageFor(uint owner)
        {
            lock (gate) return byOwner.TryGetValue(owner, out var link) ? link.Strike?.Rage ?? 0 : 0;
        }
    }

    static readonly RuleTable<SpawnedMonster, TrarthusTargetLinks> TrarthusAttachments = new();

    static int TrarthusAttachmentRage(Player player, SpawnedMonster target) =>
        TrarthusAttachments.TryGetValue(target, out var links) ? links.RageFor(player.Id) : 0;

    internal sealed record TrarthusStrike(
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem,
        RetainedAreaAttack Attack, SkillCriticalRoll? Critical, int Radius, int Length, int Rage, ushort Buff,
        ushort Sequence, RuthlessUse Ruthless, bool? CryExerted, int? RallyingDamage);

    internal sealed record CompanionTrarthusStrike(SpawnedMonster Actor, ushort Skill, int Length, int Radius,
        Action<(int X, int Y), int, double> Snap);

    internal sealed record TrarthusLink(uint TargetId, SpawnedMonster Target, TrarthusStrike? Strike,
        CompanionTrarthusStrike? Companion = null);

    const int TrarthusSnapBaseRadius = 15;

    static bool IsTrarthusChainHook(string? effectId) => effectId is "ChainHookAltY" or "ChainHookAltMercenary";

    static void AttachTrarthusLocked(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) aim, uint targetId, double now, AttackHand hand, SkillCatalog.Unarmed weapon, int? offCritical,
        SkillCriticalRoll? critical, ushort sequence, double radiusMore, double damageMore,
        RuthlessUse ruthless, bool? cryExerted, int? rallyingDamage,
        (uint Id, (int X, int Y) At)? mirage = null)
    {
        var stats = SkillAreaStats(player, source.Stats, gem.Effect);
        int StatValue(uint key) => stats.GetValueOrDefault(key);
        int maximum = StatValue(Stat.ChainHookMaxAttachedTargets);
        int count = Math.Min(maximum, StatValue(Stat.ChainHookAttachesToXTargets));
        int length = StatValue(Stat.ChainHookAttachmentRange);
        int range = Math.Min(length, ChainHookRange(StatValue(Stat.ChainHookRangePlusPct)));
        if (count <= 0 || range <= 0) return;

        var targets = TrarthusTargets(player, mirage?.Id ?? player.Id, mirage?.At ?? player.Walk.Position(now), aim, targetId, range, count, now);
        if (targets.Length == 0) return;

        var attack = CaptureAreaAttack(player, gem.Id, source, hand, weapon, offCritical, damageMore, damageMore, "chain snap");
        // ChainStrike variation 2 skips the forward sweep and uses only the scaled inner area at the anchor.
        int radius = (int)Math.Floor(SkillArea.Radius(TrarthusSnapBaseRadius,
            key => key == Stat.ActiveSkillBaseRadiusPlus ? 0 : StatValue(key), spell: false) * radiusMore);
        if (mirage is { } proxy) attack = attack with { ProxyActor = proxy, MirageProxy = true };
        var strike = new TrarthusStrike(gem, attack, critical, radius, length,
            StatValue(Stat.ChainHookAttachmentRageToGainPerHit), BuffRows.Find("chain_strike_attachment_buff"),
            sequence, ruthless, cryExerted, rallyingDamage);
        var session = ProjectilesFor(player);
        foreach (var (id, target) in targets)
            session.AttachTrarthus(new(id, target, strike), maximum, now);
    }

    static (uint Id, SpawnedMonster Target)[] TrarthusTargets(Player player, uint source, (int X, int Y) origin,
        (int X, int Y) aim, uint targetId, int range, int count, double now)
    {
        if (player.Area.Monsters.GetValueOrDefault(targetId) is { } aimed && ChainHookTarget(aimed))
            aim = aimed.Walk.Position(now);
        var direction = origin == aim ? (0d, -1d) : GroundSlamWave.Direction(origin, aim);
        // The native attachment collector keeps the nearest eligible targets in its 55-degree sector.
        return player.Area.MonstersNear(origin, range)
            .Where(e => ChainHookTarget(e.Value)
                && (!TrarthusAttachments.TryGetValue(e.Value, out var links) || !links.Contains(source)))
            .Select(e => (e.Key, e.Value, At: e.Value.Walk.Position(now)))
            .Select(e => (e.Key, e.Value, e.At, Distance: Dist(origin, e.At)))
            .Where(e => e.Distance <= range && ChainHookInSector(origin, e.At, direction, e.Distance, ChainHookSearchCosine)
                && ChainHookSight(player, origin, e.At))
            .OrderBy(e => e.Distance).Take(count).Select(e => (e.Key, e.Value)).ToArray();
    }

    public static void AttachCompanionTrarthusLocked(Player player, SpawnedMonster actor, ushort skill, int effect,
        (int X, int Y) aim, uint targetId, double now, Action<(int X, int Y), int, double> snap)
    {
        var stats = NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level);
        int Get(uint key) => ActorScale.Add(key, actor.Effects[key], NativeMonsterStat(stats, key));
        int maximum = Get(Stat.ChainHookMaxAttachedTargets);
        int count = Math.Min(maximum, Get(Stat.ChainHookAttachesToXTargets));
        int length = Get(Stat.ChainHookAttachmentRange);
        int range = Math.Min(length, ChainHookRange(Get(Stat.ChainHookRangePlusPct)));
        if (count <= 0 || range <= 0) return;
        int radius = SkillArea.Radius(15, key => key == Stat.ActiveSkillBaseRadiusPlus ? 0 : Get(key), spell: false);
        var strike = new CompanionTrarthusStrike(actor, skill, length, radius, snap);
        var session = ProjectilesFor(player);
        foreach (var (id, target) in TrarthusTargets(player, actor.ObjectId, actor.Walk.Position(now), aim, targetId, range, count, now))
            session.AttachTrarthus(new(id, target, null, strike), maximum, now);
    }

    public sealed partial class ProjectileSession
    {
        List<TrarthusLink>? trarthusLinks;
        GameArea? trarthusArea;

        uint TrarthusSource(TrarthusLink link) => link.Strike?.Attack.ProxyActor?.Id ?? link.Companion?.Actor.ObjectId ?? Player.Id;
        internal bool HasTrarthusLinks(uint owner) => trarthusLinks?.Any(link => TrarthusSource(link) == owner) == true;

        bool TrarthusCompanionCurrent(SpawnedMonster actor) => !actor.Dead && actor.Life > 0
            && Player.Companion?.EntityId == actor.ObjectId
            && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(actor.ObjectId), actor);

        internal void AttachTrarthus(TrarthusLink link, int maximum, double now)
        {
            uint source = TrarthusSource(link);
            if (!Active || !TrarthusAttachments.GetOrCreateValue(link.Target).TryAdd(source, link)) return;
            trarthusLinks ??= [];
            trarthusArea = Player.Area;
            while (trarthusLinks.Count(other => TrarthusSource(other) == source) >= maximum)
                BreakTrarthus(trarthusLinks.First(other => TrarthusSource(other) == source), now, snap: true);
            trarthusLinks.Add(link);
            ushort buff = link.Strike?.Buff ?? BuffRows.Find("chain_strike_attachment_buff");
            if (buff != 0)
                trarthusArea.Buffs.Set(link.TargetId, BuffRows.Spec(buff, source, null)
                    with { SourceSkill = link.Strike?.Gem.Id ?? link.Companion!.Skill });
        }

        void ReconcileTrarthus()
        {
            if (trarthusLinks is not { Count: > 0 } links) return;
            if (Player.PlayerLife == 0 || !ReferenceEquals(Player.Area, trarthusArea))
            {
                ClearTrarthus();
                return;
            }

            double now = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            for (int i = links.Count - 1; i >= 0; i--)
            {
                var link = links[i];
                if (link.Companion is { } companion && !TrarthusCompanionCurrent(companion.Actor))
                {
                    BreakTrarthus(link, now, snap: false);
                    continue;
                }
                var owner = link.Strike?.Attack.ProxyActor is { } proxy
                    ? trarthusArea!.Monsters.GetValueOrDefault(proxy.Id)?.Walk.Position(now)
                    : link.Companion?.Actor.Walk.Position(now) ?? Player.Walk.Position(now);
                int length = link.Strike?.Length ?? link.Companion!.Length;
                bool present = ReferenceEquals(trarthusArea!.Monsters.GetValueOrDefault(link.TargetId), link.Target);
                bool defeated = link.Target.Life == 0 || link.Target.Dead;
                if (defeated || !present || owner is null || Dist(owner.Value, link.Target.Walk.Position(now)) > length
                    || !ChainHookTarget(link.Target))
                    BreakTrarthus(link, now, snap: defeated || present && ChainHookTarget(link.Target));
            }
        }

        void ClearTrarthus()
        {
            if (trarthusLinks is not { } links) return;
            while (links.Count > 0) BreakTrarthus(links[^1], 0, snap: false);
            trarthusLinks = null;
            trarthusArea = null;
        }

        void BreakTrarthus(TrarthusLink link, double now, bool snap)
        {
            trarthusLinks!.Remove(link);
            uint source = TrarthusSource(link);
            if (TrarthusAttachments.TryGetValue(link.Target, out var links)) links.Remove(source, link);
            ushort buff = link.Strike?.Buff ?? BuffRows.Find("chain_strike_attachment_buff");
            if (buff != 0) trarthusArea!.Buffs.Clear(link.TargetId, buff, source);
            if (!snap || (link.Strike?.Radius ?? link.Companion!.Radius) <= 0) return;

            var centre = link.Target.Walk.Position(now);
            var area = trarthusArea;
            bool Current() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area)
                && (link.Companion is null || TrarthusCompanionCurrent(link.Companion.Actor));
            ScheduleContact(Runtime.Now, Current, () =>
            {
                if (link.Companion is { } companion)
                {
                    companion.Snap(centre, companion.Radius, ProjectileWorldTime(Player));
                    Enqueue(() => PublishMinionOutcomes(Player));
                    return;
                }
                var strike = link.Strike!;
                var gem = strike.Gem;
                var hit = AreaSkillHitForUse(strike.Ruthless, Player, gem.Id, gem, centre, centre, immediate: true,
                    sequence: strike.Sequence, criticalRoll: strike.Critical, radiusOverride: strike.Radius,
                    triggeredCurrent: () => Active && Player.PlayerLife > 0, scheduledSession: this,
                    retainedAttack: strike.Attack, cryExerted: strike.CryExerted, rallyingDamage: strike.RallyingDamage,
                    nearbyOnly: true, targetFilter: (id, at) =>
                        ChainHookTarget(Player.Area.Monsters.GetValueOrDefault(id)) && ChainHookSight(Player, centre, at));
                if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Chain Hook snap must not yield.");
                hit.GetAwaiter().GetResult();
            });
        }
    }
}
