using System.Collections.Concurrent;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const string FuseArrowProjectile = "Metadata/Projectiles/FuseArrow";
    const string ExplosiveArrowExplosion = "Metadata/Effects/Spells/explosivearrow_2/explosion/explosion.ao";

    static bool SpectreExplosiveArrow(int effect) => effect is 1111 or 1114;

    static bool IsExplosiveArrow(string? effect) =>
        effect is "ExplosiveArrow" or "ExplosiveArrowAltX" or "ExplosiveArrowAltY" or "ExplosiveArrowRoyale";

    public sealed record ExplosiveFuseSpec(long Duration, int Limit, int BaseRadius, int RadiusPerFuse, int RadiusCap,
        double RadiusScale, int HitPerFuse, int AilmentPerFuse, string Art, ProjectileOffenseAlternate Damage)
    {
        internal SupportedHitInputs? HitInputs { get; init; }
    }

    static ExplosiveFuseSpec CaptureExplosiveFuse(ProjectileReleaseContext context, SupportedHitInputs inputs,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> own,
        string hand, IReadOnlyDictionary<uint, int>? local)
    {
        var raw = inputs.Raw.Scale(Math.Max(0, 1 + context.Get(Stat.ExplosiveArrowExplosionBaseDamagePlusPermyriad) / 10000d));
        raw = raw.Add(DamageType.Fire, new(context.Get(Stat.ExplosiveArrowExplosionMinimumAddedFireDamage),
            context.Get(Stat.ExplosiveArrowExplosionMaximumAddedFireDamage)));
        var explosion = inputs with { Raw = raw };
        var rows = SupportedAilmentRowsFrom(explosion, hand, 0, capturePoisonAgainstVines: true);
        var player = context.Player;
        var skill = context.SkillId;
        var stats = SkillAreaStats(player, own, context.Gem.Effect, playerStats);
        int Area(uint key) => key == SkillArea.BaseIncreased
            ? stats.GetValueOrDefault(key) + context.Get(Stat.ExplosiveArrowRadiusPlusPct)
            : stats.GetValueOrDefault(key);
        int baseRadius = Math.Max(0, 15 + stats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus));
        var damage = new ProjectileOffenseAlternate(SupportedHitFrom(explosion, suppress: false), null,
            WithOverheat(player, skill, NotedIgnite(player, skill, WithIgniteSpread(
                IgniteSettingsFrom(rows, hand, context.Get, player), playerStats, own, spell: false, hand))),
            WithOverheat(player, skill, BleedSettings(rows, hand, context.Get, local, melee: false, bow: true, projectileAttack: true, player: player)),
            WithOverheat(player, skill, PoisonSettingsFrom(rows, hand, context.Get, local, projectileAttack: true, player: player)));
        double seconds = SkillDurationModifiers.Seconds(context.Own(Stat.BaseSkillEffectDuration), context.PlayerStat,
            key => context.Own(key) + (key == Stat.SkillEffectDurationPlusPct ? context.Get(Stat.ExplosiveArrowDurationPlusPct) : 0));
        return new(Math.Max(1, ProjectileRuntime.Time(seconds)), Math.Clamp(context.Get(Stat.ExplosiveArrowStackLimit), 1, 256),
            baseRadius, context.Get(Stat.FuseArrowExplosionRadiusPlusPerFuseArrowOrb),
            context.Get(Stat.ExplosiveArrowMaximumBonusExplosionRadius),
            1 + SkillArea.RadiusPercent(Area, spell: false, context.SingleBowProjectileAreaMultiplier) / 100d,
            context.Get(Stat.ExplosiveArrowHitDamagePlusPctFinalPerStack),
            context.Get(Stat.ExplosiveArrowAilmentDamagePlusPctFinalPerStack),
            Art.AnimatedInPlaceOf(ExplosiveArrowExplosion, context.Variation), damage) { HitInputs = explosion };
    }

    internal sealed class ExplosiveFuses(ProjectileSession session, ProjectileUse first, ExplosiveFuseSpec? spec,
        ProjectileVector position, SpawnedMonster? target, uint targetId)
    {
        public ProjectileSession Session { get; } = session;
        public ProjectileUse First { get; } = first;
        public ExplosiveFuseSpec? Spec { get; } = spec;
        public Action<ProjectileUse, ProjectileVector, int>? LegacyImpact { get; init; }
        public long LegacyExpiry { get; private set; }

        public void AddLegacy(long expiry)
        {
            Count++;
            LegacyExpiry = expiry;
        }
        public ProjectileVector Position { get; } = position;
        public SpawnedMonster? Target { get; } = target;
        public uint TargetId { get; } = targetId;
        public Func<long, ProjectileVector>? AttachedPosition { get; init; }
        public DamagePacket Hit { get; private set; } = DamagePacket.Empty;
        readonly List<(Player Owner, ProjectileOffense Shot, ExplosiveFuseSpec Spec, double HitMore, double AilmentMore)> hitSources = [];
        public double IgniteMin, IgniteMax, IgniteCritMin, IgniteCritMax;
        public double BleedMin, BleedMax, BleedCritMin, BleedCritMax;
        public int Count { get; private set; }
        int detonated;
        public bool Detonated => Volatile.Read(ref detonated) != 0;
        public bool TryDetonate() => Interlocked.Exchange(ref detonated, 1) == 0;

        public void Add(Player owner, ProjectileOffense shot, ExplosiveFuseSpec fuse)
        {
            Count++;
            var damage = fuse.Damage;
            Hit = Hit.Add(damage.Hit.Scale(shot.HitProfileMore));
            double more = shot.AilmentProfileMore;
            hitSources.Add((owner, shot, fuse, shot.HitProfileMore, more));
            IgniteMin += damage.Ignite.Min * more;
            IgniteMax += damage.Ignite.Max * more;
            IgniteCritMin += damage.Ignite.CriticalMin * more;
            IgniteCritMax += damage.Ignite.CriticalMax * more;
            BleedMin += damage.Bleed.Min * more;
            BleedMax += damage.Bleed.Max * more;
            BleedCritMin += damage.Bleed.CriticalMin * more;
            BleedCritMax += damage.Bleed.CriticalMax * more;
        }

        public MonsterPoisons.Settings ExplosionPoison(double more)
        {
            MonsterPoisons.ContactPoisonRanges Combine(int condition)
            {
                MonsterIgnites.DamageRanges regular = default, vines = default;
                bool hasVines = false;
                foreach (var (_, _, fuse, _, ailmentMore) in hitSources)
                {
                    var ranges = fuse.Damage.Poison.RangesFor(condition).Scale(ailmentMore, ailmentMore);
                    regular = Sum(regular, ranges.Regular);
                    vines = Sum(vines, ranges.AgainstVines ?? ranges.Regular);
                    hasVines |= ranges.AgainstVines.HasValue;
                }
                return new MonsterPoisons.ContactPoisonRanges(regular, hasVines ? vines : null).Scale(more, more);
            }

            var normal = Combine(0);
            return Spec!.Damage.Poison with
            {
                Min = normal.Regular.Min, Max = normal.Regular.Max,
                CriticalMin = normal.Regular.CriticalMin, CriticalMax = normal.Regular.CriticalMax,
                AllDamageAgainstVines = normal.AgainstVines,
                TargetConditions = hitSources.Any(source => source.Spec.Damage.Poison.TargetConditions is not null)
                    ? [null, Combine(MonsterPoisons.FreshTarget), Combine(MonsterPoisons.BleedingTarget),
                        Combine(MonsterPoisons.FreshTarget | MonsterPoisons.BleedingTarget)] : null,
            };

            static MonsterIgnites.DamageRanges Sum(MonsterIgnites.DamageRanges left, MonsterIgnites.DamageRanges right) =>
                new(left.Min + right.Min, left.Max + right.Max, left.CriticalMin + right.CriticalMin, left.CriticalMax + right.CriticalMax);
        }

        // Kept for callers compiled before the target's burning state resolved Immolate.
        public DamagePacket ExplosionHit(DamageRange addedPhysical) => ExplosionHit(addedPhysical, burning: false);

        public DamagePacket ExplosionHit(DamageRange addedPhysical = default, bool burning = false)
        {
            var hit = Hit;
            if (!addedPhysical.IsZero || burning)
            {
                hit = DamagePacket.Empty;
                foreach (var (_, _, fuse, more, _) in hitSources)
                {
                    hit = hit.Add(FuseHit(fuse, addedPhysical, burning).Scale(more));
                }
            }
            return hit.Scale(Math.Max(0, 1 + Count * Spec!.HitPerFuse / 100d));
        }

        static DamagePacket FuseHit(ExplosiveFuseSpec fuse, DamageRange addedPhysical, bool burning)
        {
            var fuseHit = fuse.Damage.Hit;
            if (fuse.HitInputs is { } inputs)
            {
                var fire = default(DamageRange);
                if (burning)
                {
                    int min = inputs.Get(Stat.GlobalMinimumAddedFireDamageVsBurningEnemies);
                    int max = inputs.Get(Stat.GlobalMaximumAddedFireDamageVsBurningEnemies);
                    fire = new(min, Math.Max(min, max));
                }
                if (!fire.IsZero)
                    inputs = inputs with { Raw = inputs.Raw.Add(DamageType.Fire, fire.Scale(inputs.AddedDamageEffectiveness)) };
                if (!fire.IsZero || !addedPhysical.IsZero)
                    fuseHit = SupportedHitFrom(inputs, suppress: false, addedPhysical);
            }
            return fuseHit;
        }

        public (DamagePacket Hit, MonsterIgnites.Settings Ignite, bool Critical, bool IgniteCritical) Resolve(
            SpawnedMonster target, uint targetId, double at, DamageRange addedPhysical, Random random,
            IReadOnlyDictionary<uint, int> firstOwnerStats)
        {
            var hit = DamagePacket.Empty;
            var ignite = MonsterIgnites.Settings.None;
            bool critical = false, igniteCritical = false;
            double igniteMin = 0, igniteMax = 0;
            bool chilled = target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, at) > 0;
            bool burning = BurningTarget(Session.Player, target, at);
            foreach (var (owner, shot, fuse, _, _) in hitSources)
            {
                var stats = shot.ActualCaster ?? (ReferenceEquals(owner, Session.Player)
                    ? firstOwnerStats : CharacterPlayerStats(owner));
                var weapon = shot.WeaponAttack ? shot.WeaponLocal : null;
                int chance = CriticalChanceOn(owner, targetId, shot.CriticalChance,
                    shot.VsBlindedCriticalChance, shot.VsGroundCriticalChance, applyTargetStateFactors: false);
                chance = TargetStateCriticalChance(owner, target, chance, stats, shot.SkillStats, shot.Spell,
                    includeFullLifeIncrease: true, at: at, targetId: targetId, melee: false);
                bool twice = false;
                bool fuseCrit = CanCritTarget(target, stats, at)
                    && RollCriticalStrike(owner, WeaponCriticalChanceOverride(chance, weapon), out twice,
                        shot.SkillStats, attack: !shot.Spell, skillRoll: shot.CriticalRoll, playerStats: stats);
                var fuseHit = FuseHit(fuse, addedPhysical, burning);
                double hitMore = shot.HitProfileMore;
                if (fuseCrit)
                {
                    int multiplier = CriticalMultiplierOn(target, CriticalMultiplierWithWeapon(shot.CriticalMultiplier, target, weapon),
                        shot.TargetCritical, at, shot.NoExtraCriticalDamage, owner);
                    hitMore *= BifurcatedCriticalMultiplier(multiplier, twice) / 100d;
                    critical = true;
                }
                hit = hit.Add(fuseHit.Scale(hitMore));

                var settings = fuse.Damage.Ignite;
                bool ailmentCrit = fuseCrit && !settings.NeverFromCrit;
                if (settings.Seconds <= 0 || settings.OnlyFromCrit && !ailmentCrit || !settings.CanIgnite(fuseHit))
                    continue;
                var ranges = chilled && settings.ChilledTarget is { } onChilled ? onChilled : settings.Ranges;
                double maximum = ailmentCrit ? ranges.CriticalMax : ranges.Max;
                if (maximum <= 0 || (!ailmentCrit || settings.CriticalNeedsIgniteChance
                    || target.Effects[Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments] != 0)
                    && !RandomRolls.Chance(IgniteChanceOnTarget(target, at, settings.Chance, shot.ActualCaster is null,
                        stats, shot.SkillStats), 100, random))
                    continue;
                if (ignite.Seconds <= 0) ignite = settings;
                igniteMin += (ailmentCrit ? ranges.CriticalMin : ranges.Min) * shot.AilmentProfileMore;
                igniteMax += maximum * shot.AilmentProfileMore;
                igniteCritical |= ailmentCrit;
            }
            double ailments = Math.Max(0, 1 + Count * Spec!.AilmentPerFuse / 100d);
            ignite = ignite.WithRanges(new(igniteMin, igniteMax, igniteMin, igniteMax)).ScaleDamage(ailments) with
            {
                Chance = int.MaxValue, ChilledTarget = null, NeverFromCrit = false, OnlyFromCrit = false,
            };
            return (hit.Scale(Math.Max(0, 1 + Count * Spec.HitPerFuse / 100d)), ignite, critical, igniteCritical);
        }
    }

    static readonly RuleTable<SpawnedMonster, List<ExplosiveFuses>> FusedEnemies = new();

    static void DetonateExplosiveFusesOnDeath(SpawnedMonster monster, ProjectileSession? currentSession = null)
    {
        if (!FusedEnemies.TryGetValue(monster, out var fuses)) return;
        ExplosiveFuses[] pending;
        lock (fuses)
        {
            if (fuses.Count == 0) return;
            pending = [.. fuses];
        }
        foreach (var group in pending)
        {
            if (!group.Session.Active || group.Detonated) continue;
            if (ReferenceEquals(group.Session, currentSession))
            {
                // Keep group in FusedEnemies until detonation runs so a lethal 2nd+ Explosive Arrow can add its fuse first.
                var session = group.Session;
                session.Runtime.Schedule(session.Runtime.Now, () => session.DetonateExplosiveArrow(group, session.Runtime.Now));
            }
            else if (currentSession is null)
            {
                var session = group.Session;
                lock (LevelUpdatesFor(session.Player).Gate)
                {
                    if (!session.Active || group.Detonated) continue;
                    session.Runtime.Schedule(session.Runtime.Now, () => session.DetonateExplosiveArrow(group, session.Runtime.Now));
                    session.Runtime.AdvanceTo(session.Runtime.Now);
                }
            }
            else
            {
                // Never acquire another player's Gate while holding currentSession's Gate or mutate their Runtime cross-thread.
                group.Session.QueueDeathDetonation(group);
            }
        }
    }

    public sealed partial class ProjectileSession
    {
        readonly HashSet<ExplosiveFuses> activeExplosiveFuses = new(ReferenceEqualityComparer.Instance);
        readonly ConcurrentQueue<ExplosiveFuses> pendingDeathDetonations = new();

        internal void QueueDeathDetonation(ExplosiveFuses group) => pendingDeathDetonations.Enqueue(group);

        void DrainPendingExplosiveDetonations()
        {
            while (pendingDeathDetonations.TryDequeue(out var group))
                if (Active && !group.Detonated)
                    Runtime.Schedule(Runtime.Now, () => DetonateExplosiveArrow(group, Runtime.Now));
        }

        void ClearExplosiveFuses()
        {
            hostileFuses.Clear();
            while (pendingDeathDetonations.TryDequeue(out _)) { }
            ExplosiveFuses[] owned;
            lock (activeExplosiveFuses)
            {
                if (activeExplosiveFuses.Count == 0) return;
                owned = [.. activeExplosiveFuses];
                activeExplosiveFuses.Clear();
            }
            foreach (var group in owned)
            {
                ClaimExplosiveFuses(group);
            }
        }

        void ExplosiveArrowAtEnd(ProjectileEvent value)
        {
            if (value.Projectile.Use.Payload is not ProjectileOffense { ExplosiveFuse: { } fuse } shot) return;
            SpawnedMonster? target = null;
            Func<long, ProjectileVector>? attachedPosition = null;
            uint id = 0;
            if (value.HitTarget is { } key && Player.Area.Monsters.TryGetValue(key.Id, out var enemy)
                && Key(key.Id, enemy) == key)
            {
                target = enemy;
                id = key.Id;
            }
            else if (waterSphere is { Actor: { } sphereActor } sphere && value.HitTarget == sphereActor.Key && HydroCurrent(sphere, value.At))
                attachedPosition = at => HydroCurrent(sphere, at) ? sphere.Position(at) : value.Position;
            else if (value.Reason != ProjectileEndReason.Terrain) return;
            if (target is { Invulnerable: true }) return;

            ExplosiveFuses CreateGroup() => new(this, value.Projectile.Use, fuse, value.Position, target, id)
                { AttachedPosition = attachedPosition };
            ExplosiveFuses group;
            bool first;
            bool immediate;
            if (target is null)
            {
                group = CreateGroup();
                group.Add(Player, shot, fuse);
                first = true;
                immediate = group.Count >= fuse.Limit;
            }
            else
            {
                var fuses = FusedEnemies.GetOrCreateValue(target);
                lock (fuses)
                {
                    fuses.RemoveAll(candidate => !candidate.Session.Active || candidate.Detonated);
                    var existing = fuses.Find(candidate => candidate.Spec is not null);
                    first = existing is null;
                    group = existing ?? CreateGroup();
                    group.Add(Player, shot, fuse);
                    immediate = group.Count >= group.Spec!.Limit || target.Dead;
                    if (immediate) fuses.Remove(group);
                    else if (first) fuses.Add(group);
                }
            }

            if (first)
            {
                lock (activeExplosiveFuses) activeExplosiveFuses.Add(group);
                Runtime.Schedule(value.At + (immediate ? 0 : fuse.Duration),
                    () => DetonateExplosiveArrow(group, Runtime.Now));
            }
            else if (immediate)
            {
                // Let the contact resolver finish before detonating on the first arrow's session.
                if (ReferenceEquals(group.Session, this))
                    Runtime.Schedule(Math.Max(Runtime.Now, value.At), () => DetonateExplosiveArrow(group, Runtime.Now));
                else
                    group.Session.QueueDeathDetonation(group);
            }
        }

        public void AddSpectreExplosiveFuse(ProjectileEvent value, long duration, int limit,
            Action<ProjectileUse, ProjectileVector, int> impact, bool fixedDeadline = false)
        {
            var use = value.Projectile.Use;
            long expiry = value.At + duration;
            int stackLimit = Math.Max(1, limit);
            ExplosiveFuses group;
            bool first, immediate = false;
            if (value.HitTarget is { } key && Player.Area.Monsters.TryGetValue(key.Id, out var target)
                && Key(key.Id, target) == key && !target.Invulnerable)
            {
                var fuses = FusedEnemies.GetOrCreateValue(target);
                lock (fuses)
                {
                    fuses.RemoveAll(candidate => !candidate.Session.Active || candidate.Detonated);
                    var existing = fuses.Find(candidate => candidate.LegacyImpact is not null
                        && ReferenceEquals(candidate.Session, this) && candidate.First.Owner == use.Owner);
                    first = existing is null;
                    group = existing ?? new(this, use, null, value.Position, target, key.Id) { LegacyImpact = impact };
                    immediate = target.Dead || group.Count + 1 >= stackLimit;
                    group.AddLegacy(immediate ? value.At : first || !fixedDeadline ? expiry : group.LegacyExpiry);
                    if (immediate) fuses.Remove(group);
                    else if (first) fuses.Add(group);
                }
            }
            else
            {
                if (value.Reason != ProjectileEndReason.Terrain) return;
                first = true;
                group = new(this, use, null, value.Position, null, 0) { LegacyImpact = impact };
                group.AddLegacy(expiry);
            }
            if (first)
            {
                lock (activeExplosiveFuses) activeExplosiveFuses.Add(group);
            }
            long deadline = group.LegacyExpiry;
            Runtime.Schedule(immediate ? Math.Max(Runtime.Now, value.At) : deadline, () =>
            {
                if (immediate || group.LegacyExpiry == deadline) DetonateExplosiveArrow(group, Runtime.Now);
            });
        }

        public void ImpactSpectreExplosiveFuse(ProjectileUse use, ProjectileVector centre, double radius, string stage = "spectre-explosive-arrow")
        {
            Effect((int)Math.Round(centre.X), (int)Math.Round(centre.Y), ExplosiveArrowExplosion, ProjectileRuntime.Time(1), radius);
            Runtime.Impact(use, centre, new(stage, radius));
        }

        static bool ClaimExplosiveFuses(ExplosiveFuses group)
        {
            if (group.Target is not { } target || !FusedEnemies.TryGetValue(target, out var fuses))
                return group.TryDetonate();
            lock (fuses)
            {
                fuses.Remove(group);
                return group.TryDetonate();
            }
        }

        internal void DetonateExplosiveArrow(ExplosiveFuses group, long at)
        {
            if (!Active || !ClaimExplosiveFuses(group)) return;
            lock (activeExplosiveFuses) activeExplosiveFuses.Remove(group);
            var target = group.Target;
            var centre = group.AttachedPosition?.Invoke(at) ?? group.Position;
            if (target is not null)
            {
                if (Player.Area.Monsters.TryGetValue(group.TargetId, out var current) && ReferenceEquals(current, target))
                    centre = Vector(target.Walk.Position(at / (double)ProjectileRuntime.QuantaPerSecond));
            }

            if (group.LegacyImpact is { } legacyImpact)
            {
                legacyImpact(group.First, centre, group.Count);
                return;
            }

            var spec = group.Spec!;
            var first = (ProjectileOffense)group.First.Payload!;
            double ailments = Math.Max(0, 1 + group.Count * spec.AilmentPerFuse / 100d);
            var blast = first with
            {
                ExplosiveBlast = group,
                Bleed = spec.Damage.Bleed with { Min = group.BleedMin * ailments, Max = group.BleedMax * ailments,
                    CriticalMin = group.BleedCritMin * ailments, CriticalMax = group.BleedCritMax * ailments },
                Poison = group.ExplosionPoison(ailments),
                AlwaysHits = true, AccuracyProfile = null, ProjectileAttack = true, DirectAttackContact = false,
                ExplosiveFuse = null, Spider = null, SpiderArea = null, VsBlinded = null,
                HitPacket = false, MirageSource = null
            };
            double radius = Math.Max(1, Math.Floor((spec.BaseRadius + Math.Min(spec.RadiusCap, group.Count * spec.RadiusPerFuse)) * spec.RadiusScale));
            Effect((int)Math.Round(centre.X), (int)Math.Round(centre.Y), spec.Art, ProjectileRuntime.Time(1), radius);
            Runtime.Impact(group.First with { Payload = blast }, centre, new("explosive-arrow", radius));
        }
    }
}
