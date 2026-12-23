using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const string IcestormEffect = "Icestorm";
    static bool IsFallingStorm(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) is "Firestorm" or "FirestormAltX" or "FirestormAltY" or IcestormEffect;

    static int IcestormBaseDuration(int milliseconds, int intelligence, int msPer100Intelligence) =>
        ActorScale.Saturate(milliseconds + (long)(Math.Max(0, intelligence) / 100) * msPer100Intelligence);

    public sealed partial class ProjectileSession
    {
        sealed class FallingStormRun
        {
            public bool Replaced;
            public Action? RemoveArt;
        }
        readonly List<FallingStormRun> firestorms = [];
        readonly List<FallingStormRun> companionIcestorms = [];
        readonly List<FallingStormRun> icestorms = [];
        const int FirestormSpreadRadius = 25;
        const int IcestormSpreadRadius = 22; // Drop radius from the 3.12 Icestorm rebalance.
        // Meteors has no periodic interval in its data; use the base storm's first landing delay.
        const double FirestormSingleMeteorDelay = .15;
        const string FirestormStormArt = "Metadata/Effects/Spells/meteor_shower/meteor_shower.ao";
        const string FirestormImpactArt = "Metadata/Effects/Spells/meteor_shower/meteor_aoe.ao";
        const string FirestormSmallImpactArt = "Metadata/Effects/Spells/meteor_shower/meteor_aoe_shards.ao";
        const string IcestormStormArt = "Metadata/Effects/Spells/ice_storm/icestorm_01.ao";
        const string IcestormImpactArt = "Metadata/Effects/Spells/ice_storm/ice_storm_impact.ao";

        readonly record struct FirestormPattern(int Radius, int Spread, int FirstRadius, double FirstDamage,
            double Duration, double Interval, int Limit, bool SingleMeteor, bool LargeFirst);

        FirestormPattern FirestormAtRelease(int effect, SupportedGem source, IReadOnlyDictionary<uint, int> caster,
            IReadOnlyDictionary<uint, int>? areaOverride = null)
        {
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            int Caster(uint key) => caster.GetValueOrDefault(key);
            var area = areaOverride ?? source.Stats;
            string? effectId = SkillsFor(Player).EffectId(effect);
            int radius = SkillRadius(Player, area, spell: true, effect);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster, Own)
                * Math.Max(0, 1 + Caster(Stat.FirestormDurationPlusPct) / 100d);
            double interval = Own(Stat.FireStormFireballDelayMs) / 1000d * Math.Max(.01,
                1 + (Own(Stat.FireStormFireballDelayPlusPct) + Caster(Stat.FireStormFireballDelayPlusPct)) / 100d);
            return new(radius, SkillRadius(Player, FirestormSpreadRadius, area, spell: true, effect, caster),
                (int)Math.Round(radius * SkillArea.RadiusMultiplier(Own(Stat.FirestormInitialImpactAreaOfEffectPlusPctFinal))),
                Math.Max(0, 1 + Own(Stat.FirestormInitialImpactDamagePlusPctFinal) / 100d),
                duration, interval, Own(Stat.FirestormMaxNumberOfStorms), effectId == "FirestormAltX", effectId == "Firestorm");
        }

        internal void ScheduleFallingStorm((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, double windup, Func<bool> current, SacrificeUse sacrifice, SkillCriticalRoll? critical,
            int repeat = 0, double damageMore = 1, SpawnedMonster? brandedTarget = null, PlacedAreaHit? placedHit = null,
            bool triggered = false, IReadOnlyDictionary<uint, int>? placedArea = null, TotemState.Totem? totem = null,
            ushort sequence = 0, bool allowDead = false, IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null,
            bool extraUnnerveOnHit = false)
        {
            if (!Active || !current()) return;
            var source = SupportedSkill(Player, gem.Id);
            var intensity = CastingIntensity(Player, gem.Id);
            bool draw = triggered || placedHit is not null;
            var suspendedAreas = !draw && totem is null ? suspendExtraAreas : null;
            bool ice = SkillsFor(Player).EffectId(gem.Effect) == IcestormEffect;
            bool showFirst = !draw && totem is null && SkillsFor(Player).EffectId(gem.Effect) == "Firestorm";
            int artVariation = !ice && (suspendedAreas is not null || draw || showFirst)
                ? SentSkillStat(Player, gem.Id, Stat.SkillArtVariation, gem.Effect)
                    ?? SuspendedSpellArt(gem.Effect, source, WornSkillArt(Player, gem.Gem))
                : 0;
            double beidatMore = CastingBeidatSpell(Player, gem.Id)?.More ?? 1;
            long release = Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player))) + ProjectileRuntime.Time(windup);
            Runtime.Schedule(release, () =>
            {
                if (!Active || !current() || !sacrifice.Current || !SameTriggerSource(source, SupportedSkill(Player, gem.Id))) return;
                var playerStats = totem is null ? CharacterPlayerStats(Player) : TotemCasterStats(CharacterPlayerStats(Player));
                int Own(uint key) => source.Stats.GetValueOrDefault(key);
                int Caster(uint key) => playerStats.GetValueOrDefault(key);
                var area = placedArea ?? source.Stats;
                if (repeat > 0 && area.GetValueOrDefault(SkillArea.IncreasedPerRepeat) is var perRepeat and not 0)
                    area = new Dictionary<uint, int>(area)
                    {
                        [SkillArea.Increase] = ActorScale.Saturate((long)area.GetValueOrDefault(SkillArea.Increase) + (long)perRepeat * repeat)
                    };
                bool emitArt = ice || draw;
                bool CanImpact() => Active && (allowDead || Player.PlayerLife > 0) && sacrifice.Current
                    && (placedHit is null && totem is null || current());
                if (!ice)
                {
                    var pattern = FirestormAtRelease(gem.Effect, source, playerStats, placedArea);
                    (string Storm, string Large, string Small)? art = draw || showFirst ? FirestormArt(artVariation) : null;
                    if (suspendedAreas is not null)
                        SuspendFirestorm(gem, source, aim, suspendedAreas, pattern, damageMore, beidatMore, artVariation);
                    ReleaseFirestorm(pattern, aim, firestorms, emitArt, CanImpact, (at, hitRadius, more) =>
                    {
                        if (placedHit is { } proxy)
                            proxy.Apply(Player, at, hitRadius, ProjectileWorldTime(Player), damageMore * more);
                        else if (totem is not null)
                            TotemNovaLocked(Player, this, totem, at, hitRadius, sequence, damageMore: damageMore * more, sharedCritical: critical);
                        else Enqueue(async () =>
                        {
                            using var scope = intensity is null ? null : new IntensityScope(intensity);
                            await AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, repeat: repeat,
                            damageMore: damageMore * more, radiusOverride: hitRadius, criticalRoll: critical, sacrifice: sacrifice,
                            triggeredCurrent: CanImpact, brandedTarget: brandedTarget, hitAndAilmentMore: beidatMore,
                            extraUnnerveOnHit: extraUnnerveOnHit);
                        });
                    }, art, showFirst);
                    return;
                }
                int radius = SkillRadius(Player, area, spell: true, gem.Effect);
                double chilledGround = Own(Stat.FirestormDropGroundIceDurationMs) is int groundMs and > 0
                    ? SkillDurationModifiers.Seconds(groundMs, Caster, Own, DurationKinds(Player, gem.Effect)) : 0;
                var chillStats = chilledGround > 0 ? MergeSkillStats(playerStats, source.Stats) : null;
                int baseDuration = IcestormBaseDuration(Own(Stat.BaseSkillEffectDuration), Caster(Stat.Intelligence), Own(Stat.SkillEffectDurationPer100Int));
                double duration = SkillDurationModifiers.Seconds(baseDuration, Caster, Own, DurationKinds(Player, gem.Effect));
                double interval = Own(Stat.FireStormFireballDelayMs) / 1000d * Math.Max(.01,
                    1 + (Own(Stat.FireStormFireballDelayPlusPct) + Caster(Stat.FireStormFireballDelayPlusPct)) / 100d);
                int limit = Own(Stat.FirestormMaxNumberOfStorms);
                if (duration <= 0 || interval <= 0 || limit <= 0) return;
                int spread = SkillRadius(Player, IcestormSpreadRadius, area, spell: true, gem.Effect, playerStats);
                var run = new FallingStormRun();
                while (icestorms.Count >= limit)
                {
                    icestorms[0].Replaced = true;
                    icestorms[0].RemoveArt?.Invoke();
                    icestorms.RemoveAt(0);
                }
                icestorms.Add(run);
                if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                    Console.WriteLine($"[icestorm] start at={aim} int={Caster(Stat.Intelligence)} seconds={duration:0.###} " +
                        $"interval={interval:0.###} radius={radius} spread={spread} active={icestorms.Count} totem={totem is not null}");
                long end = Runtime.Now + ProjectileRuntime.Time(duration);
                long spacing = Math.Max(1, ProjectileRuntime.Time(interval));
                Effect(aim.X, aim.Y, IcestormStormArt, ProjectileRuntime.Time(duration), spread,
                    captureRemoval: remove => run.RemoveArt = remove);
                ScheduleIceImpact(Runtime.Now + spacing);
                Runtime.Schedule(end, () => icestorms.Remove(run));

                void ScheduleIceImpact(long due)
                {
                    if (due > end) return;
                    Runtime.Schedule(due, () =>
                    {
                        if (run.Replaced || !CanImpact()) return;
                        var rng = AreaRng(Player);
                        double angle = rng.NextDouble() * Math.Tau;
                        double distance = Math.Sqrt(rng.NextDouble()) * spread;
                        (int X, int Y) at = (aim.X + (int)Math.Round(Math.Cos(angle) * distance), aim.Y + (int)Math.Round(Math.Sin(angle) * distance));
                        Effect(at.X, at.Y, IcestormImpactArt, ProjectileRuntime.Time(.4), radius);
                        if (chillStats is not null)
                            PlaceSkillChillingGroundLocked(Player, at, radius, chilledGround, chillStats,
                                proxy: placedHit is not null || totem is not null);
                        if (placedHit is { } proxy)
                            proxy.Apply(Player, at, radius, ProjectileWorldTime(Player), damageMore);
                        else if (totem is not null)
                            TotemNovaLocked(Player, this, totem, at, radius, sequence, damageMore: damageMore, sharedCritical: critical);
                        else Enqueue(async () =>
                        {
                            using var scope = intensity is null ? null : new IntensityScope(intensity);
                            await AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, repeat: repeat,
                            damageMore: damageMore, radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice,
                            triggeredCurrent: CanImpact, brandedTarget: brandedTarget, hitAndAilmentMore: beidatMore,
                            triggeredSpellSource: source, extraUnnerveOnHit: extraUnnerveOnHit);
                        });
                        ScheduleIceImpact(due + spacing);
                    });
                }
            });
        }

        long ReleaseFirestorm(FirestormPattern pattern, (int X, int Y) aim, List<FallingStormRun> storms,
            bool emitArt, Func<bool> current, Action<(int X, int Y), int, double> hit,
            (string Storm, string Large, string Small)? art = null, bool showFirst = false)
        {
            if (pattern.SingleMeteor)
            {
                long landing = Runtime.Now + ProjectileRuntime.Time(FirestormSingleMeteorDelay);
                Runtime.Schedule(landing, () => { if (current()) ImpactAt(aim, pattern.Radius, 1, large: true); });
                return landing;
            }
            if (pattern.Duration <= 0 || pattern.Interval <= 0 || pattern.Limit <= 0) return Runtime.Now;
            var run = new FallingStormRun();
            while (storms.Count >= pattern.Limit)
            {
                storms[0].Replaced = true;
                storms[0].RemoveArt?.Invoke();
                storms.RemoveAt(0);
            }
            storms.Add(run);
            long duration = ProjectileRuntime.Time(pattern.Duration);
            long end = Runtime.Now + duration;
            long spacing = Math.Max(1, ProjectileRuntime.Time(pattern.Interval));
            if (emitArt || showFirst)
                Effect(aim.X, aim.Y, art?.Storm ?? FirestormStormArt, duration, pattern.Spread,
                    captureRemoval: remove => run.RemoveArt = remove);
            ScheduleImpact(Runtime.Now + spacing, pattern.LargeFirst);
            Runtime.Schedule(end, () => storms.Remove(run));
            return end;

            void ScheduleImpact(long due, bool large)
            {
                if (due > end) return;
                Runtime.Schedule(due, () =>
                {
                    if (run.Replaced && !large) return;
                    if (!current())
                    {
                        run.Replaced = true;
                        run.RemoveArt?.Invoke();
                        storms.Remove(run);
                        return;
                    }
                    ImpactAt(large ? aim : RandomImpact(), large ? pattern.FirstRadius : pattern.Radius,
                        large ? pattern.FirstDamage : 1, large);
                    if (!run.Replaced) ScheduleImpact(due + spacing, large: false);
                });
            }

            void ImpactAt((int X, int Y) at, int radius, double more, bool large)
            {
                if (emitArt || large && showFirst)
                    Effect(at.X, at.Y, large ? art?.Large ?? FirestormImpactArt : art?.Small ?? FirestormSmallImpactArt,
                        ProjectileRuntime.Time(.4), radius);
                hit(at, radius, more);
            }

            (int X, int Y) RandomImpact()
            {
                var rng = AreaRng(Player);
                double angle = rng.NextDouble() * Math.Tau;
                double distance = Math.Sqrt(rng.NextDouble()) * pattern.Spread;
                return (aim.X + (int)Math.Round(Math.Cos(angle) * distance), aim.Y + (int)Math.Round(Math.Sin(angle) * distance));
            }
        }

        internal static (string Storm, string Large, string Small) FirestormArt(int variation) =>
            (Art.Animated("fire_storm_big_meteor", variation) ?? FirestormStormArt,
                Art.Animated("fire_storm_big_impact", variation) ?? FirestormImpactArt,
                Art.Animated("fire_storm_impact", variation) ?? FirestormSmallImpactArt);

        void SuspendFirestorm((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem spell,
            (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas, FirestormPattern pattern,
            double damageMore, double hitAndAilmentMore, int suspendedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos: 0) is not { } snapshot) return;

            var from = Player.Walk.Position(ProjectileWorldTime(Player));
            var art = FirestormArt(suspendedArt);
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var saved = snapshot with { Actor = id, Origin = from };
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable);
                var storms = new List<FallingStormRun>();
                long end = Runtime.Now;
                foreach (var centre in extraAreas.Prepend(aim))
                    end = Math.Max(end, ReleaseFirestorm(pattern, centre, storms, emitArt: true, Current, Impact, art));
                return Task.FromResult(end);

                void Impact((int X, int Y) at, int radius, double more) =>
                    ReplayDelayedMirageHit(gem, saved, at, radius, critical, Current, damageMore * more,
                        hitAndAilmentMore * suspension.More);
            }, art: suspendedArt);
        }
        public void ClearCompanionIcestorms()
        {
            foreach (var run in companionIcestorms)
            {
                run.Replaced = true;
                run.RemoveArt?.Invoke();
            }
            companionIcestorms.Clear();
        }

        public void ReleaseCompanionIcestorm(int effect, (int X, int Y) aim, int radius,
            IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> caster, Func<bool> current,
            Action<(int X, int Y), int> hit)
        {
            int Own(uint key) => skill.GetValueOrDefault(key);
            int Caster(uint key) => caster.GetValueOrDefault(key);
            var kinds = DurationKinds(Player, effect);
            double ground = SkillDurationModifiers.Seconds(Own(Stat.FirestormDropGroundIceDurationMs), Caster, Own, kinds);
            var chillStats = NonPlayerSkillAreaStats(Player, skill, effect, caster);
            int spread = SkillArea.Radius(IcestormSpreadRadius, chillStats.GetValueOrDefault, spell: true);
            ReleaseIcestorm(aim, radius, spread, Own, Caster, kinds, companionIcestorms, current, (at, hitRadius) =>
            {
                if (ground > 0) PlaceSkillChillingGroundLocked(Player, at, hitRadius, ground, chillStats, session: this);
                hit(at, hitRadius);
            });
        }

        void ReleaseIcestorm((int X, int Y) aim, int radius, int spread, Func<uint, int> own, Func<uint, int> caster,
            SkillDurationModifiers.Kinds kinds, List<FallingStormRun> storms, Func<bool> current, Action<(int X, int Y), int> hit)
        {
            int baseDuration = IcestormBaseDuration(own(Stat.BaseSkillEffectDuration), caster(Stat.Intelligence), own(Stat.SkillEffectDurationPer100Int));
            double duration = SkillDurationModifiers.Seconds(baseDuration, caster, own, kinds);
            double interval = own(Stat.FireStormFireballDelayMs) / 1000d * Math.Max(.01,
                1 + (own(Stat.FireStormFireballDelayPlusPct) + caster(Stat.FireStormFireballDelayPlusPct)) / 100d);
            int limit = own(Stat.FirestormMaxNumberOfStorms);
            if (!current() || duration <= 0 || interval <= 0 || limit <= 0) return;
            var run = new FallingStormRun();
            while (storms.Count >= limit)
            {
                storms[0].Replaced = true;
                storms[0].RemoveArt?.Invoke();
                storms.RemoveAt(0);
            }
            storms.Add(run);
            if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                Console.WriteLine($"[icestorm] start at={aim} seconds={duration:0.###} interval={interval:0.###} radius={radius} spread={spread} active={storms.Count}");
            long end = Runtime.Now + ProjectileRuntime.Time(duration);
            long spacing = Math.Max(1, ProjectileRuntime.Time(interval));
            Effect(aim.X, aim.Y, IcestormStormArt, ProjectileRuntime.Time(duration), spread,
                captureRemoval: remove => run.RemoveArt = remove);
            ScheduleIceImpact(Runtime.Now + spacing);
            Runtime.Schedule(end, () => storms.Remove(run));

            void ScheduleIceImpact(long due)
            {
                if (due > end) return;
                Runtime.Schedule(due, () =>
                {
                    if (run.Replaced) return;
                    if (!current())
                    {
                        run.Replaced = true;
                        run.RemoveArt?.Invoke();
                        storms.Remove(run);
                        return;
                    }
                    var rng = AreaRng(Player);
                    double angle = rng.NextDouble() * Math.Tau;
                    double distance = Math.Sqrt(rng.NextDouble()) * spread;
                    (int X, int Y) at = (aim.X + (int)Math.Round(Math.Cos(angle) * distance), aim.Y + (int)Math.Round(Math.Sin(angle) * distance));
                    Effect(at.X, at.Y, IcestormImpactArt, ProjectileRuntime.Time(.4), radius);
                    hit(at, radius);
                    ScheduleIceImpact(due + spacing);
                });
            }
        }

    }
}
