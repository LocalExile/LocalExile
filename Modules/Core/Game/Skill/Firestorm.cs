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

        internal void ScheduleFallingStorm((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, double windup, Func<bool> current, SacrificeUse sacrifice, SkillCriticalRoll? critical,
            int repeat = 0, double damageMore = 1, SpawnedMonster? brandedTarget = null, PlacedAreaHit? placedHit = null,
            bool triggered = false, IReadOnlyDictionary<uint, int>? placedArea = null, TotemState.Totem? totem = null,
            ushort sequence = 0, bool allowDead = false)
        {
            if (!Active || !current()) return;
            var source = SupportedSkill(Player, gem.Id);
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
                string? effect = SkillsFor(Player).EffectId(gem.Effect);
                bool ice = effect == IcestormEffect;
                int radius = SkillRadius(Player, area, spell: true, gem.Effect);
                bool emitArt = ice || triggered || placedHit is not null || totem is not null;
                double chilledGround = ice && Own(Stat.FirestormDropGroundIceDurationMs) is int groundMs and > 0
                    ? SkillDurationModifiers.Seconds(groundMs, Caster, Own, DurationKinds(Player, gem.Effect)) : 0;
                var chillStats = chilledGround > 0 ? MergeSkillStats(playerStats, source.Stats) : null;
                if (effect == "FirestormAltX")
                {
                    Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(FirestormSingleMeteorDelay), () =>
                    {
                        if (CanImpact()) ImpactAt(aim, radius, damageMore, large: true);
                    });
                    return;
                }
                int baseDuration = ice
                    ? IcestormBaseDuration(Own(Stat.BaseSkillEffectDuration), Caster(Stat.Intelligence), Own(Stat.SkillEffectDurationPer100Int))
                    : Own(Stat.BaseSkillEffectDuration);
                double duration = SkillDurationModifiers.Seconds(baseDuration, Caster, Own,
                    ice ? DurationKinds(Player, gem.Effect) : SkillDurationModifiers.Kinds.None)
                    * (ice ? 1 : Math.Max(0, 1 + Caster(Stat.FirestormDurationPlusPct) / 100d));
                double interval = Own(Stat.FireStormFireballDelayMs) / 1000d * Math.Max(.01,
                    1 + (Own(Stat.FireStormFireballDelayPlusPct) + Caster(Stat.FireStormFireballDelayPlusPct)) / 100d);
                int limit = Own(Stat.FirestormMaxNumberOfStorms);
                if (duration <= 0 || interval <= 0 || limit <= 0) return;
                int spread = SkillRadius(Player, ice ? IcestormSpreadRadius : FirestormSpreadRadius, area, spell: true,
                    gem.Effect, playerStats);
                int firstRadius = (int)Math.Round(radius * SkillArea.RadiusMultiplier(Own(Stat.FirestormInitialImpactAreaOfEffectPlusPctFinal)));
                double firstDamage = Math.Max(0, 1 + Own(Stat.FirestormInitialImpactDamagePlusPctFinal) / 100d);
                var run = new FallingStormRun();
                var storms = ice ? icestorms : firestorms;
                while (storms.Count >= limit)
                {
                    storms[0].Replaced = true;
                    storms[0].RemoveArt?.Invoke();
                    storms.RemoveAt(0);
                }
                storms.Add(run);
                if (ice && GameServer.Core.Diagnostics.ServerTrace.Skills)
                    Console.WriteLine($"[icestorm] start at={aim} int={Caster(Stat.Intelligence)} seconds={duration:0.###} " +
                        $"interval={interval:0.###} radius={radius} spread={spread} active={storms.Count} totem={totem is not null}");
                long end = Runtime.Now + ProjectileRuntime.Time(duration);
                long spacing = Math.Max(1, ProjectileRuntime.Time(interval));
                if (emitArt)
                    Effect(aim.X, aim.Y, ice ? IcestormStormArt : FirestormStormArt, ProjectileRuntime.Time(duration), spread,
                        captureRemoval: remove => run.RemoveArt = remove);
                ScheduleImpact(Runtime.Now + spacing, large: effect == "Firestorm");
                Runtime.Schedule(end, () => storms.Remove(run));

                bool CanImpact() => Active && (allowDead || Player.PlayerLife > 0) && sacrifice.Current
                    && (placedHit is null && totem is null || current());
                void ImpactAt((int X, int Y) at, int hitRadius, double impactMore, bool large)
                {
                    if (emitArt)
                        Effect(at.X, at.Y, ice ? IcestormImpactArt : large ? FirestormImpactArt : FirestormSmallImpactArt,
                            ProjectileRuntime.Time(.4), hitRadius);
                    if (chillStats is not null)
                        PlaceSkillChillingGroundLocked(Player, at, hitRadius, chilledGround, chillStats);
                    if (placedHit is { } proxy)
                        proxy.Apply(Player, at, hitRadius, ProjectileWorldTime(Player), impactMore);
                    else if (totem is not null)
                        TotemNovaLocked(Player, this, totem, at, hitRadius, sequence, damageMore: impactMore, sharedCritical: critical);
                    else Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, repeat: repeat,
                        damageMore: impactMore, radiusOverride: hitRadius, criticalRoll: critical, sacrifice: sacrifice,
                        triggeredCurrent: CanImpact, brandedTarget: brandedTarget, hitAndAilmentMore: beidatMore,
                        triggeredSpellSource: ice ? source : null));
                }

                void ScheduleImpact(long due, bool large)
                {
                    if (due > end) return;
                    Runtime.Schedule(due, () =>
                    {
                        if (run.Replaced) return;
                        if (!CanImpact())
                        {
                            if (!ice && totem is not null)
                            {
                                run.RemoveArt?.Invoke();
                                storms.Remove(run);
                            }
                            return;
                        }
                        ImpactAt(large ? aim : Impact(), large ? firstRadius : radius,
                            damageMore * (large ? firstDamage : 1), large);
                        ScheduleImpact(due + spacing, large: false);
                    });
                }

                (int X, int Y) Impact()
                {
                    var rng = AreaRng(Player);
                    double angle = rng.NextDouble() * Math.Tau;
                    double distance = Math.Sqrt(rng.NextDouble()) * spread;
                    return (aim.X + (int)Math.Round(Math.Cos(angle) * distance), aim.Y + (int)Math.Round(Math.Sin(angle) * distance));
                }
            });
        }
    }
}
