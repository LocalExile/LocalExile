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
            bool allowDead = false, IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null)
        {
            var intensity = CastingIntensity(Player, gem.Id);
            double beidatMore = CastingBeidatSpell(Player, gem.Id)?.More ?? 1;
            var source = SupportedSkill(Player, gem.Id);
            string? effect = SkillsFor(Player).EffectId(gem.Effect);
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
                    double scale = more * beidatMore;
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendFlameWall(gem, source, from, aim, suspendExtraAreas, scale);
                    ReleaseFlameWall(Player.Id, gem.Effect, source.Stats, CharacterPlayerStats(Player), from, aim, scale);
                    return;
                }
                if (IsFrostWall(effect))
                {
                    var from = origin ?? Player.Walk.Position(now);
                    if (CaptureFrostWall(gem.Effect, source.Stats, CharacterPlayerStats(Player)) is not { } pattern)
                        return;
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendFrostWall(gem, source, from, aim, suspendExtraAreas, pattern, sacrifice, more * beidatMore);
                    ReleaseFrostWall(Player.Id, pattern, from, aim, Current, contact =>
                            Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, contact.At, contact.At, immediate: true,
                                sequence: sequence, repeat: repeat, radiusOverride: contact.Radius,
                                criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: Current, targetFilter: contact.Covers,
                                onDirectHit: contact.Hit, hitAndAilmentMore: more * beidatMore * contact.More,
                                scheduledSession: this)));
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
                    int art = SkillArtVariation(Player, gem.Gem);
                    ReleaseBladeVortex(Player.Id, gem.Id, art, source, pattern, RollVortexBlades(pattern), Current,
                        (radius, scale, critIncrease) =>
                        {
                            var at = Player.Walk.Position(ProjectileWorldTime(Player));
                            // Repeats add blades to the same vortex. Its subsequent hits use the blade count.
                            var task = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, sequence: sequence,
                                radiusOverride: radius + BladeVortexSizeReach,
                                targetFilter: (id, p) => BladeVortexReaches(Player, at, radius, id, p),
                                sacrifice: sacrifice, triggeredCurrent: Current, scheduledSession: this,
                                extraCriticalIncrease: critIncrease, hitAndAilmentMore: scale);
                            if (!task.IsCompleted) throw new InvalidOperationException("Blade Vortex contact must not yield.");
                            task.GetAwaiter().GetResult();
                        });
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendBladeVortex(gem, source, Player.Walk.Position(now), aim, art, pattern, sacrifice);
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
                    ReleaseCremation(gem.Id, aim, target, effect == "CremationAltY", now, Current,
                        (at, radius, time) => Hit(at, radius, time), more * beidatMore);
                    return;
                }
                if (FrostBombEffect(effect))
                {
                    var pattern = CaptureFrostBomb(gem.Effect, source.Stats, CharacterPlayerStats(Player));
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendFrostBomb(gem, source, aim, suspendExtraAreas, pattern, more, beidatMore);
                    ReleaseFrostBomb(pattern, aim, Current, impact => Hit(impact.Centre, impact.Radius, impact.At,
                        hitMore: impact.HitMore, ailmentMore: impact.AilmentMore));
                    return;
                }
                if (VoidSphereEffect(effect))
                {
                    if (CaptureVoidSphere(gem.Effect, source.Stats) is not { } pattern) return;
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendVoidSphere(gem, source, origin ?? Player.Walk.Position(now), aim, pattern, more, beidatMore);
                    ReleaseVoidSphere(Player.Id, pattern, aim, Current, (at, radius, time) => Hit(at, radius, time));
                    return;
                }
                if (HydrosphereEffect(effect))
                {
                    ReleaseHydrosphere(Player.Id, gem.Effect, source.Stats, aim, Current,
                        (centre, radius, drenched, cold, lightning) => Hit(centre, radius, ProjectileWorldTime(Player),
                            targetFilter: drenched, spellSource: HydroDamageSource(source, cold, lightning)));
                    return;
                }
                if (GalvanicFieldEffect(effect))
                {
                    ArmGalvanicField(gem.Id, source, Current, (centre, radius, victim, multiplier) =>
                        Hit(centre, radius, ProjectileWorldTime(Player), stageMore: multiplier,
                            targetFilter: (id, _) => id == victim));
                    return;
                }
                if (TornadoEffect(effect))
                {
                    var element = TornadoElement(Player, source);
                    var damage = TornadoDamageSource(source, element);
                    ReleaseTornado(gem.Effect, gem.Level, source, element, origin ?? Player.Walk.Position(now), aim, Current,
                        (centre, radius) => Hit(centre, radius, ProjectileWorldTime(Player), spellSource: damage));
                    return;
                }
                if (effect == "BallLightningAltY")
                {
                    var pattern = CaptureStaticBall(gem.Effect, source.Stats);
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendStaticBall(gem, source, origin ?? Player.Walk.Position(now), aim, suspendExtraAreas,
                            pattern, sacrifice, more, beidatMore);
                    ReleaseStaticBall(pattern, aim, Current, (at, radius, time) => Hit(at, radius, time));
                    return;
                }
                if (OrbOfStormsEffect(effect))
                {
                    ReleaseStormOrb(Player.Id, gem.Effect, gem.Id, source.Stats, aim, Current, (centre, reach, targets, struck) =>
                    {
                        var task = AreaSkillHitForUse(null, Player, gem.Id, gem, centre, centre, immediate: true,
                            sequence: sequence, sacrifice: sacrifice, triggeredCurrent: Current, scheduledSession: this,
                            contactTargets: targets, radiusOverride: reach, onHit: struck, hitAndAilmentMore: more * beidatMore);
                        if (!task.IsCompleted) throw new InvalidOperationException("Orb of Storms contact must not yield.");
                        task.GetAwaiter().GetResult();
                    });
                    return;
                }
                if (BladefallEffect(effect))
                {
                    var from = origin ?? Player.Walk.Position(now);
                    var pattern = CaptureBladefall(gem.Effect, source.Stats);
                    if (suspendExtraAreas is not null && !sacrifice.Triggered)
                        SuspendBladefall(gem, source, from, aim, suspendExtraAreas, pattern, more, beidatMore);
                    ReleaseBladefall(gem.Id, pattern, from, aim, Current, volley =>
                        Hit(volley.At, volley.Radius, ProjectileWorldTime(Player), volley.More, volley.CriticalIncrease));
                    return;
                }

                bool scavenging = effect == "DetonateDeadAltX";
                bool vaal = effect == "VaalDetonateDead";
                bool chaining = effect == "DetonateDeadAltY";
                int limit = vaal ? 22 : chaining ? DetonateDeadChainLimit : effect == "DetonateDead"
                    ? DetonateDeadCorpseCount(source.Stats, CharacterPlayerStats(Player)) : 1;
                int radius = SkillRadius(Player, source.Stats, spell: true, gem.Effect);
                // An explicit target is tied to that corpse. A removed corpse cannot redirect a paid cast.
                if (target != 0)
                {
                    if (Player.Area.Monsters.TryGetValue(target, out var direct) && DetonateDeadUsable(direct, effect))
                        Detonate(new(target, direct), now, 0);
                }
                else
                    DetonateNearest(now, 0);

                void DetonateNearest(double at, int index)
                {
                    var next = PlacedSpellCorpses(aim, PlacedCorpseSearchRadius, at).FirstOrDefault(entry => DetonateDeadUsable(entry.Value, effect));
                    if (next.Value is not null) Detonate(next, at, index);
                }

                void Detonate(KeyValuePair<uint, SpawnedMonster> corpse, double at, int index)
                {
                    var pos = corpse.Value.Walk.Position(at);
                    ConsumeSpellCorpse(corpse.Key, corpse.Value, at);
                    Effect(pos.X, pos.Y, DetonateDeadArt, ProjectileRuntime.Time(.75), radius);
                    if (!scavenging) Hit(pos, radius, at);
                    ApplyCorpseExplosion(gem.Id, corpse.Value.MaxLife, pos, radius, at, more: more * beidatMore);
                    if (index + 1 >= limit || !Current()) return;
                    if (!vaal && !chaining)
                    {
                        DetonateNearest(at, index + 1);
                        return;
                    }
                    double gap = vaal ? .16 + .055 * index : DetonateDeadChainGap(index);
                    Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(gap), () =>
                    {
                        if (Current()) DetonateNearest(ProjectileWorldTime(Player), index + 1);
                    });
                }
            });

            void Hit((int X, int Y) at, int radius, double atTime, double stageMore = 1, int extraCriticalIncrease = 0,
                Func<uint, (int X, int Y), bool>? targetFilter = null, SupportedGem? spellSource = null,
                double hitMore = 1, double ailmentMore = 1)
            {
                using var scope = intensity is null ? null : new IntensityScope(intensity);
                var task = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, sequence: sequence,
                    radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: Current,
                    scheduledSession: this, repeat: repeat, damageMore: more * stageMore,
                    extraCriticalIncrease: extraCriticalIncrease, hitAndAilmentMore: beidatMore,
                    targetFilter: targetFilter, triggeredSpellSource: spellSource, hitMore: hitMore, ailmentMore: ailmentMore);
                if (!task.IsCompleted) throw new InvalidOperationException("Scheduled timed area spell hit must not yield.");
                task.GetAwaiter().GetResult();
            }
        }
    }
}
