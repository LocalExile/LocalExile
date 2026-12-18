using System.Collections.Concurrent;
using GameServer.Core.Projectiles;

public static partial class Game
{
    static readonly RuleTable<GameArea, List<EarthshatterSpike>> EarthshatterSpikes = new();

    internal sealed record EarthshatterAttack(ProjectileSession Session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem, ushort Sequence,
        SkillCriticalRoll Critical, RuthlessUse Ruthless, bool Exerted, bool SeismicExerted, int? RallyingDamage,
        RetainedAreaAttack Fissure, RetainedAreaAttack Burst)
    {
        internal bool Active => Session.Active && Session.Player.PlayerLife > 0;

        internal void Detonate((int X, int Y) centre, int radius)
        {
            double now = ProjectileWorldTime(Session.Player);
            var candidates = Session.Player.Area.MonstersNear(centre, radius)
                .Where(enemy => enemy.Value is { Dead: false, Life: > 0, Hostile: true, OwnerId: null, WorldHidden: false }
                    && Dist(centre, enemy.Value.Walk.Position(now)) <= radius)
                .Select(enemy => enemy.Key).ToArray();
            if (candidates.Length != 0) Hit(centre, radius, Burst, candidates: candidates);
        }

        internal void Hit((int X, int Y) centre, int radius, RetainedAreaAttack attack,
            ISet<uint>? struck = null, IReadOnlyList<uint>? candidates = null)
        {
            var player = Session.Player;
            var hit = AreaSkillHitStrike(player, Gem.Id, Gem, centre, centre, immediate: true, Sequence,
                actionToken: null, cooldownUse: null, melee: true, damageMore: 1, excludeMonster: 0, Critical,
                channelGeneration: null, targetId: 0, repeat: 0, radiusOverride: radius, once: struck, repeatDelay: 0,
                radiusMore: 1, sacrifice: null, swingAt: null, triggeredCurrent: () => Active, discharge: null, strikeIndex: 0,
                firstContactAt: null, Ruthless, priorTargets: null, scaledBlastChaos: 0,
                singleStrikeTarget: null, onHit: null, scheduledSession: Session, Exerted, prepaidRawExtra: 0,
                baseChaos: 0, hammer: null, retainedAttack: attack, allowMeleeSplash: false, contactTargets: candidates,
                seismicExerted: SeismicExerted, rallyingDamage: RallyingDamage);
            if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Earthshatter hit must not yield.");
            hit.GetAwaiter().GetResult();
        }
    }

    internal sealed class EarthshatterSpike(EarthshatterAttack attack, (int X, int Y) at, long expires, int radius, bool timed)
    {
        internal EarthshatterAttack Attack { get; } = attack;
        internal (int X, int Y) At { get; } = at;
        internal long Expires { get; } = expires;
        internal int Radius { get; } = radius;
        internal bool Timed { get; } = timed;
    }

    public sealed partial class ProjectileSession
    {
        GameArea? earthshatterArea;
        readonly ConcurrentQueue<(EarthshatterSpike Spike, long TriggeredAt, long Stagger)> earthshatterDetonations = new();

        internal void QueueEarthshatterDetonation(EarthshatterSpike spike, long triggeredAt, long stagger) =>
            earthshatterDetonations.Enqueue((spike, triggeredAt, stagger));

        internal void ScheduleEarthshatterDetonation(EarthshatterSpike spike, long triggeredAt, long stagger)
        {
            if (!spike.Attack.Active) return;
            Runtime.Schedule(Math.Max(Runtime.Now, triggeredAt) + stagger, () =>
            {
                if (spike.Attack.Active) spike.Attack.Detonate(spike.At, spike.Radius);
            });
        }

        void DrainEarthshatterDetonations()
        {
            while (earthshatterDetonations.TryDequeue(out var pending))
                ScheduleEarthshatterDetonation(pending.Spike, pending.TriggeredAt, pending.Stagger);
        }

        void ClearEarthshatterSpikes()
        {
            earthshatterDetonations.Clear();
            if (earthshatterArea is not { } area) return;
            earthshatterArea = null;
            void Remove()
            {
                if (EarthshatterSpikes.TryGetValue(area, out var spikes))
                    spikes.RemoveAll(spike => ReferenceEquals(spike.Attack.Session, this));
            }
            if (area.Driven && !area.Owned) area.Defer(_ => Remove());
            else Remove();
        }

        internal void PlaceEarthshatterSpike(EarthshatterAttack attack, (int X, int Y) at, int capacity,
            double seconds, int radius, bool timed)
        {
            if (capacity <= 0 || seconds <= 0 || !attack.Active) return;
            var area = earthshatterArea ??= Player.Area;
            var spikes = EarthshatterSpikes.GetOrCreateValue(area);
            int overflow = spikes.Count(spike => ReferenceEquals(spike.Attack.Session, this)) - capacity + 1;
            for (int i = 0; i < spikes.Count && overflow > 0;)
            {
                if (ReferenceEquals(spikes[i].Attack.Session, this))
                {
                    spikes.RemoveAt(i);
                    overflow--;
                }
                else i++;
            }
            long expires = Runtime.Now + ProjectileRuntime.Time(seconds);
            var spike = new EarthshatterSpike(attack, at, expires, radius, timed);
            spikes.Add(spike);
            Runtime.Schedule(expires, () =>
            {
                if (spikes.Remove(spike) && timed && attack.Active) attack.Detonate(at, radius);
            });
        }
    }

    static void TriggerEarthshatterSpikesLocked(Player trigger, (int X, int Y) centre, double radius, double now)
    {
        if (!EarthshatterSpikes.TryGetValue(trigger.Area, out var spikes) || spikes.Count == 0) return;
        long triggeredAt = ProjectileRuntime.Time(now);
        long stagger = 0;
        long interval = ProjectileRuntime.Time(.05);
        for (int i = 0; i < spikes.Count;)
        {
            var spike = spikes[i];
            if (spike.Timed || triggeredAt >= spike.Expires || !spike.Attack.Active || Dist(centre, spike.At) > radius)
            {
                i++;
                continue;
            }
            spikes.RemoveAt(i);
            var session = spike.Attack.Session;
            if (ReferenceEquals(session.Player, trigger)) session.ScheduleEarthshatterDetonation(spike, triggeredAt, stagger);
            else session.QueueEarthshatterDetonation(spike, triggeredAt, stagger);
            stagger += interval;
        }
    }

    static void ScheduleEarthshatterLocked(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem admitted,
        (int X, int Y) from, (int X, int Y) to, ushort sequence, int repeats, AttackHand hand,
        SkillCatalog.Unarmed weapon, int? offCritical, SkillCriticalRoll critical, double radiusMore, double damageMore,
        RuthlessUse ruthless, bool exerted, bool seismicExerted, int? rallyingDamage, double contactAt, uint? mirage = null)
    {
        var session = ProjectilesFor(player);
        long contact = ProjectileRuntime.Time(contactAt);
        if (session.Runtime.Now < contact) session.AdvanceTo(contact);
        var layout = player.Layout;
        var own = admitted.Stats;
        var stats = CharacterPlayerStats(player);
        var areaStats = SkillAreaStats(player, own, gem.Effect, stats);
        int AreaStat(uint key) => areaStats.GetValueOrDefault(key);
        int Own(uint key) => own.GetValueOrDefault(key);
        bool CanPass((int X, int Y) cell) => cell.X >= 0 && cell.Y >= 0 && cell.X < layout.GridW && cell.Y < layout.GridH
            && layout.WalkableFor(cell.X, cell.Y, 0) && !player.Barrier.Contains(cell);

        int repeatsLeft = Math.Max(0, MeleeAttackRepeats(player, skillId) - repeats);
        float areaScale = (float)((1 + SkillArea.RadiusPercent(AreaStat, spell: false) / 100d) * radiusMore);
        var fissures = EarthshatterFissures.Plan(from, to, sequence, mirage ?? player.Id, 0, (uint)repeatsLeft, 0,
            AreaStat(Stat.SpikeSlamNumSpikes), AreaStat(Stat.SpikeSlamAdditionalSpikePctChance),
            AreaStat(Stat.SpikeSlamFissureLengthPlusPct), areaScale, CanPass);
        if (fissures.Count == 0) return;

        double More(uint key) => Math.Max(0, 1 + AreaStat(key) / 100d);
        double fissureMore = More(Stat.SpikeSlamFissureDamagePlusPctFinal) * damageMore;
        double spikeMore = More(Stat.SpikeSlamExplosionDamagePlusPctFinal) * More(Stat.SpikeSlamSpikeDamagePlusPctFinal) * damageMore;
        var fissureSource = CaptureExertedAreaAttack(player, skillId, admitted, hand, weapon, offCritical, fissureMore, fissureMore, "fissure",
            exerted, (seismicExerted ? 1 : 0) + (MeleeWarcryTriggersFor(critical)?.Count ?? 0), rallyingDamage, critical);
        if (mirage is uint actor) fissureSource = fissureSource with { ProxyActor = (actor, from), MirageProxy = true };
        var attack = new EarthshatterAttack(session, gem, sequence, critical, ruthless, exerted, seismicExerted, rallyingDamage, fissureSource,
            fissureSource with { HitMore = spikeMore, AilmentMore = spikeMore, Phase = "spike" });
        int capacity = AreaStat(Stat.SpikeSlamMaxSpikes);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), stats.GetValueOrDefault, Own,
            DurationKinds(player, gem.Effect));
        int burstRadius = SkillArea.Radius(18, AreaStat, spell: false,
            More(Stat.EarthshatterSpikeAreaOfEffectPlusPctFinal));
        burstRadius = (int)(burstRadius * radiusMore);
        bool timed = SkillsFor(player).BehaviourVariation(gem.Effect) == EarthshatterFissures.TimedVariation;
        var start = fissures[0].Start;
        int scan = fissures.Max(fissure => fissure.Length + fissure.Width) + 1;
        int steps = fissures.Max(fissure => fissure.Steps);
        var struck = new HashSet<uint>();
        var candidates = new List<uint>();
        long begins = session.Runtime.Now;
        int step = 0;
        void Advance()
        {
            if (!attack.Active) return;
            double now = ProjectileWorldTime(player);
            candidates.Clear();
            foreach (var (id, enemy) in player.Area.MonstersNear(start, scan))
                if (!struck.Contains(id) && enemy is { Dead: false, Life: > 0, Hostile: true, OwnerId: null, WorldHidden: false })
                {
                    var cell = enemy.Walk.Position(now);
                    double body = LivingCollision.Size(enemy);
                    foreach (var fissure in fissures)
                        if (step <= fissure.Steps && fissure.Reaches(cell, body, step))
                        {
                            candidates.Add(id);
                            break;
                        }
                }
            if (candidates.Count != 0) attack.Hit(start, scan, attack.Fissure, struck, candidates);
            foreach (var fissure in fissures)
                if (fissure.Steps == step) session.PlaceEarthshatterSpike(attack, fissure.End, capacity, duration, burstRadius, timed);

            if (step < steps)
                session.Runtime.Schedule(begins + ProjectileRuntime.Time(++step * EarthshatterFissures.StepSeconds), Advance);
        }
        Advance();
    }
}
