using GameServer.Core.Projectiles;

public static partial class Game
{
    static bool TimedAreaSpellEffect(string? effect) =>
        effect is ForceWallEffect or FlameWallEffect || IsFrostWall(effect) || CorpseDamageSpell(effect) || CremationEffect(effect) || BladefallEffect(effect)
        || FrostBombEffect(effect) || OrbOfStormsEffect(effect) || VoidSphereEffect(effect) || HydrosphereEffect(effect) || TornadoEffect(effect) || IsBladeVortex(effect)
        || GalvanicFieldEffect(effect) || effect is "BallLightningAltY" or VaalBladeVortexEffect;

    public sealed partial class ProjectileSession
    {
        internal void ScheduleTimedAreaSpell(
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, uint target, double windup, ushort sequence, Func<bool> commit,
            SkillCriticalRoll? critical, SacrificeUse sacrifice, double more, int repeat, (int X, int Y)? origin = null,
            bool allowDead = false, IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null,
            bool extraUnnerveOnHit = false)
        {
            var intensity = CastingIntensity(Player, gem.Id);
            double beidatMore = CastingBeidatSpell(Player, gem.Id)?.More ?? 1;
            var source = SupportedSkill(Player, gem.Id);
            string? effect = SkillsFor(Player).EffectId(gem.Effect);
            // Keep the opening animation's origin, but check the landing cell when the cast releases.
            if (effect == "OrbOfStorms" && !sacrifice.Triggered)
                origin ??= Player.Walk.Position(AreaTime(Player));
            int suspendedArt = IsBladeVortex(effect) || (suspendExtraAreas is not null && !sacrifice.Triggered)
                ? SentSkillStat(Player, gem.Id, Stat.SkillArtVariation, gem.Effect)
                    ?? SuspendedSpellArt(gem.Effect, source, WornSkillArt(Player, gem.Gem))
                : 0;
            var lifetime = CombatLifetime;
            var sourceLifetime = CaptureGemSourceLifetimeLocked(Player, gem.Id, gem.Effect);
            bool Current() => Active && ReferenceEquals(lifetime, CombatLifetime) && (allowDead || Player.PlayerLife > 0)
                && sourceLifetime is not null && Player.GemSourceLifetimes.IsCurrent(sourceLifetime)
                && sacrifice.Current && SameTriggerSource(source, SupportedSkill(Player, gem.Id));
            long release = Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player))) + ProjectileRuntime.Time(windup);
            Runtime.Schedule(release, () =>
            {
                if (!Current() || !commit()) return;
                double now = ProjectileWorldTime(Player);
                if (effect == ForceWallEffect)
                {
                    ReleaseForceWall(gem.Effect, source.Stats, CharacterPlayerStats(Player),
                        origin ?? Player.Walk.Position(now), aim);
                    return;
                }
                if (effect == FlameWallEffect)
                {
                    var from = origin ?? Player.Walk.Position(now);
                    var caster = CharacterPlayerStats(Player);
                    double scale = more * beidatMore;
                    if (sacrifice.Triggered)
                        scale *= TriggerbotsDamageFactor(key => caster.GetValueOrDefault(key));
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendFlameWall(gem, source, from, aim, suspendExtraAreas, scale, suspendedArt);
                    ReleaseFlameWall(Player.Id, gem.Effect, source.Stats, caster, from, aim, scale);
                    return;
                }
                if (IsFrostWall(effect))
                {
                    var from = origin ?? Player.Walk.Position(now);
                    if (CaptureFrostWall(gem.Effect, source.Stats, CharacterPlayerStats(Player)) is not { } pattern)
                        return;
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendFrostWall(gem, source, from, aim, suspendExtraAreas, pattern, sacrifice, more * beidatMore, suspendedArt);
                    ReleaseFrostWall(Player.Id, pattern, from, aim, Current, contact =>
                            Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, contact.At, contact.At, immediate: true,
                                sequence: sequence, repeat: repeat, radiusOverride: contact.Radius,
                                criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: Current, targetFilter: contact.Covers,
                                onDirectHit: contact.Hit, hitAndAilmentMore: more * beidatMore * contact.More,
                                scheduledSession: this, extraUnnerveOnHit: extraUnnerveOnHit)));
                    return;
                }
                if (effect == VaalBladeVortexEffect)
                {
                    ReleaseVaalBladeVortex(source, CharacterPlayerStats(Player), Player.Walk.Position(now), Current,
                        (at, radius) => Hit(at, radius, ProjectileWorldTime(Player)));
                    return;
                }
                if (IsBladeVortex(effect))
                {
                    if (CaptureBladeVortex(source, CharacterPlayerStats(Player)) is not { } pattern) return;
                    ReleaseBladeVortex(Player.Id, gem.Id, suspendedArt, source, pattern, RollVortexBlades(pattern), Current,
                        (radius, scale, critIncrease, critMulti) =>
                        {
                            var at = Player.Walk.Position(ProjectileWorldTime(Player));
                            // Repeats add blades to the same vortex. Its subsequent hits use the blade count.
                            var task = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, sequence: sequence,
                                radiusOverride: radius + BladeVortexSizeReach,
                                targetFilter: (id, p) => BladeVortexReaches(Player, at, radius, id, p),
                                sacrifice: sacrifice, triggeredCurrent: Current, scheduledSession: this,
                                extraCriticalIncrease: critIncrease, hitAndAilmentMore: scale,
                                extraCriticalMultiplier: critMulti, extraUnnerveOnHit: extraUnnerveOnHit);
                            if (!task.IsCompleted) throw new InvalidOperationException("Blade Vortex contact must not yield.");
                            task.GetAwaiter().GetResult();
                        });
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendBladeVortex(gem, source, Player.Walk.Position(now), aim, pattern, sacrifice, suspendedArt);
                    return;
                }
                if (VolatileDeadEffect(effect))
                {
                    ReleaseVolatileDead(gem.Id, aim, now, Current, (at, radius, time) => Hit(at, radius, time), more: more * beidatMore);
                    return;
                }

                if (CremationEffect(effect))
                {
                    using var scope = intensity is null ? null : new IntensityScope(intensity);
                    var criticalTemplate = critical ?? CaptureSkillCriticalRoll(Player, gem.Id);
                    ReleaseCremation(gem.Id, aim, target, effect == "CremationAltY", now, Current,
                        (at, radius, time) => Hit(at, radius, time, hitCritical: criticalTemplate.Independent()), more * beidatMore);
                    return;
                }
                if (FrostBombEffect(effect))
                {
                    var pattern = CaptureFrostBomb(gem.Effect, WithRepeatSpellArea(Player, gem.Id, gem.Effect, source.Stats, repeat), CharacterPlayerStats(Player).GetValueOrDefault);
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendFrostBomb(gem, source, aim, suspendExtraAreas, pattern, more, beidatMore, suspendedArt);
                    ReleaseFrostBomb(pattern, aim, Current, impact => Hit(impact.Centre, impact.Radius, impact.At,
                        hitMore: impact.HitMore, ailmentMore: impact.AilmentMore));
                    return;
                }
                if (VoidSphereEffect(effect))
                {
                    if (CaptureVoidSphere(gem.Effect, source.Stats) is not { } pattern) return;
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendVoidSphere(gem, source, origin ?? Player.Walk.Position(now), aim, pattern, more, beidatMore, suspendedArt);
                    ReleaseVoidSphere(Player.Id, pattern, aim, Current, (at, radius, time) => Hit(at, radius, time));
                    return;
                }
                if (HydrosphereEffect(effect))
                {
                    ReleaseHydrosphere(Player.Id, gem.Id, gem.Effect, source.Stats, aim, Current,
                        (centre, radius, drenched, cold, lightning) => Hit(centre, radius, ProjectileWorldTime(Player),
                            targetFilter: drenched, spellSource: HydroDamageSource(source, cold, lightning)));
                    return;
                }
                if (GalvanicFieldEffect(effect))
                {
                    ArmGalvanicField(gem.Id, source, Current, (centre, radius, victim, multiplier) =>
                        Hit(centre, radius, ProjectileWorldTime(Player), stageMore: multiplier,
                            targetFilter: (id, _) => id == victim),
                        (victim, multiplier) => HydrosphereSkillHit(victim, gem.Id, source, spell: true,
                            critical, area: true, more: more * multiplier * beidatMore));
                    return;
                }
                if (TornadoEffect(effect))
                {
                    var element = TornadoElement(Player, source);
                    var damage = TornadoDamageSource(source, element);
                    ReleaseTornado(gem.Effect, gem.Level, source, element, origin ?? Player.Walk.Position(now), aim, Current,
                        (centre, radius) => Hit(centre, radius, ProjectileWorldTime(Player), spellSource: damage),
                        areaStats: WithRepeatSpellArea(Player, gem.Id, gem.Effect, source.Stats, repeat));
                    return;
                }
                if (effect == "BallLightningAltY")
                {
                    var pattern = CaptureStaticBall(gem.Effect, source.Stats);
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendStaticBall(gem, source, origin ?? Player.Walk.Position(now), aim, suspendExtraAreas,
                            pattern, sacrifice, more, beidatMore, suspendedArt);
                    ReleaseStaticBall(pattern, aim, Current, (at, radius, time) => Hit(at, radius, time));
                    return;
                }
                if (OrbOfStormsEffect(effect))
                {
                    // The direct StormCloud ring is 12 cells along the aim even with a closer cursor.
                    if (effect == "OrbOfStorms" && !sacrifice.Triggered && origin is { } from && aim != from)
                    {
                        var at = RoundCell(Vector(from) + (Vector(aim) - Vector(from)).Unit * 12);
                        aim = Player.Layout.WalkableFor(at.X, at.Y, 0) && !Player.Barrier.Contains(at) ? at : from;
                    }
                    ReleaseStormOrb(Player.Id, gem.Effect, gem.Id, source.Stats, aim, Current, (centre, reach, targets, struck) =>
                    {
                        var task = AreaSkillHitForUse(null, Player, gem.Id, gem, centre, centre, immediate: true,
                            sequence: sequence, sacrifice: sacrifice, triggeredCurrent: Current, scheduledSession: this,
                            repeat: effect == "OrbOfStormsAltX" ? repeat : 0,
                            contactTargets: targets, radiusOverride: reach, onHit: struck, hitAndAilmentMore: more * beidatMore,
                            extraUnnerveOnHit: extraUnnerveOnHit);
                        if (!task.IsCompleted) throw new InvalidOperationException("Orb of Storms contact must not yield.");
                        task.GetAwaiter().GetResult();
                    }, companion: null, hitHydrosphere: victim => HydrosphereSkillHit(victim, gem.Id, source, spell: true, criticalRoll: null,
                        area: true, more: more * beidatMore), suppressCasterVisual: !sacrifice.Triggered);
                    return;
                }
                if (BladefallEffect(effect))
                {
                    var from = origin ?? Player.Walk.Position(now);
                    var pattern = CaptureBladefall(gem.Effect, WithRepeatSpellArea(Player, gem.Id, gem.Effect, source.Stats, repeat));
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendBladefall(gem, source, from, aim, suspendExtraAreas, pattern, more, beidatMore, suspendedArt);
                    ReleaseBladefall(gem.Id, pattern, from, aim, Current, volley =>
                        Hit(volley.At, volley.Radius, ProjectileWorldTime(Player), volley.More, volley.CriticalIncrease));
                    return;
                }

                // An explicit target is tied to that corpse. A removed corpse cannot redirect a paid cast.
                ScheduleDetonateDeadSequence(gem.Id, source, effect, aim, now, CharacterPlayerStats(Player),
                    playerConsumes: true, Current,
                    (pos, radius, at) => Hit(pos, radius, at),
                    (skill, corpse, pos, radius, at) =>
                        ApplyCorpseExplosion(skill, corpse.MaxLife, pos, radius, at, more: more * beidatMore),
                    firstTarget: target);
            });

            void Hit((int X, int Y) at, int radius, double atTime, double stageMore = 1, int extraCriticalIncrease = 0,
                Func<uint, (int X, int Y), bool>? targetFilter = null, SupportedGem? spellSource = null,
                double hitMore = 1, double ailmentMore = 1, SkillCriticalRoll? hitCritical = null)
            {
                using var scope = intensity is null ? null : new IntensityScope(intensity);
                var task = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, sequence: sequence,
                    radiusOverride: radius, criticalRoll: hitCritical ?? critical, sacrifice: sacrifice, triggeredCurrent: Current,
                    scheduledSession: this, repeat: repeat, damageMore: more * stageMore,
                    extraCriticalIncrease: extraCriticalIncrease, hitAndAilmentMore: beidatMore,
                    targetFilter: targetFilter, triggeredSpellSource: spellSource, hitMore: hitMore, ailmentMore: ailmentMore,
                    extraUnnerveOnHit: extraUnnerveOnHit);
                if (!task.IsCompleted) throw new InvalidOperationException("Scheduled timed area spell hit must not yield.");
                task.GetAwaiter().GetResult();
            }
        }
    }
}
