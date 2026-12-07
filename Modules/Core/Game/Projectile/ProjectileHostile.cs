using GameServer.Core;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    internal const int BoneHuskConeMortar = 6336;
    internal const int SpectralSawblade = 6577;
    internal const int IgnaVaalFireball = 3368;
    internal const int AntalieVaalBurningArrow = 3379;
    internal const int AntalieIceShot = 2275;
    internal const int WurmSpitLaunch = 3849, WurmSpitImpact = 7405;
    internal const int FelixCausticTrap = 703;

    // Development fallback for lobbed skills without a radius stat, in cells. The Sand Spitter's native straight
    // projectile uses direct contact and never this fallback.
    public const double MonsterMortarRadiusCells = 10;

    public static double MonsterMortarRadius() =>
        double.TryParse(Environment.GetEnvironmentVariable("Game_MONSTER_MORTAR_RADIUS"), out double radius) && radius > 0
            ? radius : MonsterMortarRadiusCells;

    /// <summary>The switch for a monster turning to a shot it aims afresh (MonsterProjectileUse).</summary>
    public static bool TurnToShot = true;

    internal static bool IsToruulSpectralThrow(int effect) => effect is 2915 or 2916;

    // Match the native override's absolute percentage of the shared deceleration.
    internal static double ToruulDeceleration(int value) => value > 0 ? value / 100d : 1;

    /// <summary>The use for a monster's ranged attack released now: native straight mortars retain their ordered aim;
    /// other shots target the player's current cell. A
    /// mortar lands there and damages the area; a straight shot flies on past it. Team 2, so only the player (and friendly
    /// actors) are in its way, never the other monsters. A monster's action releases a projectile of the client's own only
    /// with a count on its skill record (the mortar attack's release, 0x141ba7c30): a <c>monster_mortar_attack</c>
    /// record carries one and the client draws it (MonsterProjectileProfile); any other shot's, a spell mortar's included,
    /// carries none, and the server's object is the projectile the player sees.</summary>
    public static ProjectileUse MonsterProjectileUse(ProjectileSession session, uint id, SpawnedMonster m, MonsterAttack a,
        SkillCatalog.MonsterProjectileInfo projectile, int action, uint? aimedActor = null,
        (int X, int Y)? orderedAim = null, ushort sequence = MonsterActionSequence, (int X, int Y)? releasedFrom = null,
        bool turn = false)
    {
        var player = session.Player;
        if (a.Effect == 4548)
        {
            const int bloodEffect = 5717;
            var stats = NativeMonsterSkillStats(SkillsFor(player), bloodEffect, m.Level);
            int Get(uint key) => NativeMonsterStat(stats, key);
            int variation = Get(Stat.GroundBloodArtVariation);
            if (GroundKindOf("Blood", variation) is { ArtCells: > 0 } blood
                && Get(Stat.BaseSkillEffectDuration) is > 0 and var duration
                && Get(Stat.BasePhysicalDamageToDealPerMinute) is > 0 and var damage)
            {
                double radius = SkillArea.Radius((int)Math.Round(blood.ArtCells), Get, spell: true);
                a = a with { Ground = new("Blood", variation,
                    new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = damage }, radius, duration / 1000d) };
            }
        }
        double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
        // A shot released from an object of the monster's (its trap) leaves that object, not the monster's hand.
        var from = ProjectileSession.Vector(releasedFrom ?? m.Walk.Position(now));
        var aim = ProjectileSession.Vector(orderedAim ?? (aimedActor is uint targetId
            ? OwnedFighter(player, targetId) is { } golem ? golem.Monster.Walk.Position(now)
                : player.Companion is { } comp && comp.EntityId == targetId && CompanionAliveInArea(player, comp)
                    ? comp.Monster.Walk.Position(now) : player.Walk.Position(now)
            : player.Walk.Position(now)));
        // A barrage follow-up aimed at where its target stands now turns the monster to it through the session outbox.
        if (TurnToShot && turn && orderedAim is null && releasedFrom is null && (aim - from).Length >= 1)
            session.World(id, GameServer.Core.Protocol.Instance.InstanceProtocol.Orientation(id,
                MathF.Atan2((float)(aim.X - from.X), (float)(from.Y - aim.Y)), locked: false), null);
        var effects = m.Effects;
        int? grantedEffect = a.Effect ?? a.ReleaseEffect;
        bool toruulThrow = grantedEffect is int throwEffect && IsToruulSpectralThrow(throwEffect);
        bool tulShield = TulShield.Handles(m, grantedEffect);
        var kosisSword = KosisSwords.For(m.Variety, grantedEffect);
        var skill = grantedEffect is int sourceEffect ? NativeMonsterSkillStats(SkillsFor(player), sourceEffect, m.Level) : null;
        int SkillStat(uint key) => NativeMonsterStat(skill, key);
        int count = (int)Math.Clamp((long)projectile.Count + effects.AdditionalProjectiles - m.Mods.Effects.AdditionalProjectiles
            + SkillStat(Stat.NumberOfAdditionalArrows), 1, 256);
        bool murgethTrunk = MurgethTree.Skill(m.Variety, grantedEffect ?? -1) && grantedEffect == MurgethTree.Trunk;
        projectile = projectile with { Count = tulShield || kosisSword is not null || murgethTrunk ? 1 : count };
        int EffectStat(uint id) => effects[id];
        int nativeEffect = grantedEffect ?? -1;
        string? ballLightningArt = MonsterBallLightningArt(nativeEffect);
        bool scaleAnimation = SkillStat(Stat.MortarProjectileScaleAnimationSpeedInsteadOfProjectileSpeed) != 0;
        int IncreasedSpeed(uint key) => scaleAnimation ? 0 : EffectStat(key);
        int RawSpeed(uint key) => scaleAnimation ? 0 : ActorScale.Saturate((long)EffectStat(key) + SkillStat(key));
        double speed = Math.Max(0.1, ProjectileSpeed.CellsPerSecond(projectile.Speed, IncreasedSpeed, RawSpeed,
            Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED")));
        bool greustBarrage = a.Effect == BossMoves.GreustSpearBarrageEffect;
        if (greustBarrage)
        {
            var random = AreaRng(player);
            double spread = SkillStat(Stat.GroundSlamConeAngleOverride) * Math.PI / 180;
            double variation = SkillStat(Stat.ProjectileSpeedVariationPlusPct) / 100d;
            aim = from + (aim - from).Rotate((random.NextDouble() - .5) * spread);
            speed = Math.Max(.1, speed * (1 + (random.NextDouble() * 2 - 1) * variation));
        }
        if (projectile.AimOffsetRadians != 0)
            aim = from + (aim - from).Rotate(projectile.AimOffsetRadians);

        double distance = Math.Max(1, (aim - from).Length);
        var toward = (aim - from).Unit;
        // The release point: the clip's contact keyframe along the line to the aim (the Spitter's lies 4.2 cells behind a
        // body that faces away from its target, so toward the player, 9 steps up), else 1.5 cells ahead at the default
        // height; never past half way to the aim, so a close target is not behind the shot. The shot still flies from the
        // monster toward the aim (maintain_projectile_direction_when_using_contact_position). Native straight mortar
        // attacks also rotate the lateral contact offset below.
        var release = a.Release;
        double ahead = releasedFrom is not null ? 0
            : release?.Point is { } point ? point.ForwardCells * (release.FacesAway ? -1 : 1) : OrdinaryRangedAttack.ReleaseAheadCells;
        ahead = Math.Min(ahead, distance / 2);
        var origin = from + toward * ahead;
        ProjectileVector[]? nativeTargets = null;
        if (projectile is { Variation: > 0, Lobbed: false })
        {
            // The contact offset is rotated with the facing model, then quantized to Positioned cells.
            // maintain_projectile_direction_when_using_contact_position translates the aim by the same offset.
            double lateral = release?.Point is { } contact ? contact.X / WorldUnits.PerCell * (release.FacesAway ? 1 : -1) : 0;
            origin += new ProjectileVector(toward.Y, -toward.X) * lateral;
            origin = new(Math.Floor(origin.X + .5), Math.Floor(origin.Y + .5));
            var translated = aim + origin - from;
            int spreadRadius = (int)Math.Clamp((long)projectile.SpreadRadius
                + (long)(count - 1) * SkillStat(Stat.ProjectileSpreadRadiusPerAdditionalProjectile), 0, int.MaxValue);
            nativeTargets = Enumerable.Range(0, projectile.Count).Select(i => MonsterMortarTarget(from, origin, translated,
                projectile.MinimumRange, spreadRadius, sequence, id, i)).ToArray();
        }
        // Retain the legacy landing model for server-created lobbed skills. Native straight mortar attacks use
        // their cell-based minimum range and scattered destinations above, not this untraced lob model.
        double landing = Math.Max(0.5, Math.Max((aim - origin).Length, projectile.MinimumRange / WorldUnits.PerCell - ahead));
        if (nativeEffect == BoneHuskConeMortar && projectile.Lobbed && SkillStat(Stat.MortarConeAngle) is > 0 and var coneDegrees)
        {
            double cone = Math.Clamp(coneDegrees, 1, 360) * Math.PI / 180;
            double minimum = projectile.MinimumRange / WorldUnits.PerCell;
            double maximum = Math.Max(minimum, projectile.SpreadRadius / WorldUnits.PerCell);
            double range = Math.Clamp((aim - from).Length, minimum, maximum);
            var forward = (aim - from).Unit;
            var rng = AreaRng(player);
            nativeTargets = new ProjectileVector[projectile.Count];
            for (int i = 0; i < projectile.Count; i++)
            {
                double angle = ((i + rng.NextDouble()) / projectile.Count - .5) * cone;
                nativeTargets[i] = from + forward.Rotate(angle) * range;
            }
            origin = from;
        }
        var target = projectile.Lobbed ? origin + toward * landing : aim;
        var profile = MonsterProjectileProfile(projectile, speed, landing, Math.Max(distance, a.Range) * 1.5 + 5);
        profile = profile with
        {
            // Each Greust spear already rolled its speed at the animation release.
            SpeedVariationPercent = greustBarrage ? 0 : Math.Clamp(SkillStat(Stat.ProjectileSpeedVariationPlusPct), 0, 99),
        };
        if (m.Variety?.Row == 4688 && a.Effect == FelixCausticTrap && a.FromTrapOrMine && a.Ground is { } caustic)
            profile = profile with
            {
                Range = Math.Max(.5, (aim - origin).Length),
                EndArea = new("Caustic Arrow impact", caustic.Radius * effects.AreaScaleFactor),
                EndAreaReasons = new HashSet<ProjectileEndReason>
                {
                    ProjectileEndReason.Distance, ProjectileEndReason.Enemy, ProjectileEndReason.Terrain,
                },
            };
        if (a.Effect == 5572 && a.Summon is not null)
            profile = profile with { DirectDamage = false, EndArea = null };
        if (!profile.Lobbed)
            profile = profile with
            {
                Chain = Math.Clamp(EffectStat(Stat.NumberOfChains), 0, 256),
                TerrainChainChance = Math.Clamp(EffectStat(Stat.ProjectileChainFromTerrainChancePct), 0, 100),
                Pierce = nativeEffect == LitaniusCurseNova || EffectStat(Stat.AlwaysPierce) != 0 || SkillStat(Stat.AlwaysPierce) != 0 ? -1 : profile.Pierce,
            };
        if (!profile.Lobbed && SkillStat(Stat.FixedProjectileSpread) != 0) profile = NativeVolley(profile, SkillStat);
        if (a.Effect == 6184)
        {
            var child = profile with { Count = 2, SpreadRadians = Math.PI / 3, Range = Math.Max(10, profile.Range / 2) };
            profile = profile with { Range = Math.Min(profile.Range, distance),
                EndEmission = new(child) { ExcludeImpactTarget = true } };
        }
        string? shieldShard = projectile.Metadata switch
        {
            "Metadata/Projectiles/ChattersShieldThrow" => "Metadata/Projectiles/ChattersShieldThrowSecondary",
            "Metadata/Projectiles/BloodwingShieldThrow" => "Metadata/Projectiles/BloodwingShieldThrowSecondary",
            _ => null,
        };
        if (shieldShard is not null && SkillStat(Stat.ThrownShieldNumAdditionalProjectiles) is > 0 and var shards)
        {
            var child = profile with { Id = shieldShard, Count = Math.Min(shards, 64),
                Pierce = 0, Range = Math.Max(10, profile.Range / 2) };
            profile = profile with { Pierce = -1,
                EndEmission = new(child, Radial: true)
                {
                    EndReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Enemy },
                    EmitOnContinueContact = true,
                    ExcludeImpactTarget = true,
                } };
        }
        if (a.Effect == 4608 && SkillStat(Stat.ClusterBurstSpawnAmount) is > 0 and var bursts)
        {
            double radius = SkillArea.Radius(SkillStat(Stat.ActiveSkillBaseAreaOfEffectRadius), SkillStat, spell: false);
            double offset = SkillArea.Radius(SkillStat(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), SkillStat, spell: false);
            profile = profile with
            {
                ContactArea = new("exile kinetic blast", radius, Math.Min(32, bursts), offset,
                    DamageFactor(SkillStat(Stat.ActiveSkillAreaDamagePlusPctFinal)))
                {
                    ExcludeContactTarget = true, SectorPlacement = true, RespectTerrain = true,
                    Delay = ProjectileRuntime.Time(.066), Interval = ProjectileRuntime.Time(.033), PlacementAttempts = 4,
                },
            };
        }
        if (m.Variety?.Row == 5312 && nativeEffect == 6655 && profile.EndArea is { } firstImpact
            && SkillStat(Stat.NumberOfChains) > 0)
        {
            var second = profile with
            {
                Id = "Metadata/Projectiles/MatriarchFireMortar2",
                Count = 1,
                Range = firstImpact.Radius * 2,
                HideVisual = false,
                EndArea = firstImpact with
                {
                    Stage = "Matriarch fire mortar second impact",
                    Multiplier = DamageFactor(SkillStat(Stat.FireMortarSecondHitDamagePlusPctFinal)),
                },
            };
            profile = profile with
            {
                Id = "Metadata/Projectiles/MatriarchFireMortar1",
                EndArea = firstImpact with { Stage = "Matriarch fire mortar first impact" },
                EndEmission = new(second)
                {
                    EndReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing },
                },
            };
        }
        if (murgethTrunk)
            profile = profile with { Range = Math.Max(.5, (target - origin).Length) };
        if (a.Effect == 5107 && profile.Lobbed)
            profile = profile with { GroundChains = Math.Clamp(SkillStat(Stat.NumberOfChains), 0, 32) };
        if (SkillStat(Stat.LightningTrapProjectilesLeaveShockingGround) != 0
            && SkillStat(Stat.BaseSkillEffectDuration) is > 0 and var groundMs
            && GroundKindOf("Lightning") is { ArtCells: > 0 } shockGround)
        {
            int shock = SkillStat(Stat.ShockedGroundBaseMagnitudeOverride) is > 0 and var magnitude ? magnitude : 15;
            var groundStats = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = shock };
            var marker = new ProjectileProfile(projectile.Metadata)
                { HideVisual = true, DirectDamage = false, Speed = 1, Range = .01 };
            profile = profile with
            {
                TravelEmission = new(marker,
                    Interval: Math.Max(1, ProjectileRuntime.Time(shockGround.ArtCells / speed)))
                {
                    ChildPayload = parent => parent is HostileProjectileOffense source
                        ? source with { OnEnd = at => PlaceHostileGround(player, id, shockGround, groundStats, at,
                            shockGround.ArtCells, groundMs / 1000d) }
                        : parent,
                },
            };
        }
        if (m.Variety?.Row == 4189 && nativeEffect == 2905
            && SkillStat(Stat.ProjectilesDropGroundFire) != 0
            && SkillStat(Stat.BaseProjectileGroundEffectDuration) is > 0 and var fireMs
            && GroundKindOf("Fire", SkillStat(Stat.GroundFireArtVariation)) is { ArtCells: > 0 } fire)
        {
            int fireDamage = SkillStat(Stat.ProjectileSkillDotGroundFireAreaDamagePerMinute);
            if (fireDamage <= 0) fireDamage = SkillStat(Stat.BaseProjectileSkillDotGroundFireAreaDamagePerMinute);
            if (fireDamage <= 0) fireDamage = (int)Math.Clamp(30 * a.Damage.MaxTotal, 1, int.MaxValue);
            var groundStats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = fireDamage };
            var marker = new ProjectileProfile(projectile.Metadata)
                { HideVisual = true, DirectDamage = false, Speed = 1, Range = .01 };
            profile = profile with
            {
                TravelEmission = new(marker, Interval: Math.Max(1, ProjectileRuntime.Time(fire.ArtCells / speed)))
                {
                    ChildPayload = parent => parent is HostileProjectileOffense source
                        ? source with { OnEnd = at => PlaceHostileGround(player, id, fire, groundStats,
                            at, fire.ArtCells, fireMs / 1000d) }
                        : parent,
                },
            };
        }
        int secondFormCritical = SkillStat(Stat.IceSpearSecondFormCriticalStrikeChancePlusPct);
        if (secondFormCritical != 0)
            profile = IceSpearForms("IceSpear", profile, SkillStat);
        if (a.Effect is int effect && SkillsFor(player).EffectId(effect) is { } effectId && effectId.Contains("TornadoShot", StringComparison.Ordinal))
            profile = MonsterTornadoShot(profile, (aim - origin).Length, SkillsFor(player).EffectStats(effect, m.Level));
        if (nativeEffect == AntalieVaalBurningArrow && NativeMonsterStat(skill, Stat.VaalBurningArrowExplodeOnHit) != 0)
        {
            int Own(uint key) => NativeMonsterStat(skill, key);
            double blastRadius = SkillArea.Radius(SkillArea.BaseRadius("VaalBurningArrow", Own), Own, spell: false)
                * (effects.AreaScaleFactor > 0 ? effects.AreaScaleFactor : 1);
            profile = profile with
            {
                ContactArea = new("Vaal Burning Arrow explosion", blastRadius)
                {
                    CentreOnContactTarget = true,
                    ExcludeContactTarget = true,
                    RequiresEnemyHit = true,
                },
                ContactAreaReplacesDirectContact = true,
            };
        }
        DamagePacket? coneDamage = null;
        if (nativeEffect == AntalieIceShot)
        {
            int Own(uint key) => NativeMonsterStat(skill, key);
            var ice = GatewayProjectileSkillProfiles.Resolve("IceShot", projectile.Metadata, Own, speed, attack: true, arrows: true);
            if (ice.ContactArea is { } cone)
                profile = profile with { ContactArea = cone with { RequiresEnemyHit = true,
                    Radius = cone.Radius * (effects.AreaScaleFactor > 0 ? effects.AreaScaleFactor : 1) } };
            coneDamage = a.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Cold, 100));
            a = a with { Damage = a.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Cold,
                    Own(Stat.SkillPhysicalDamagePctToConvertToCold))) };
        }
        if (ballLightningArt is not null)
        {
            profile = BallLightningPulses("BallLightning", profile, SkillStat);
            if (profile.Pulse is { } pulse)
            {
                int radius = SkillStat(Stat.ActiveSkillBaseAreaOfEffectRadius);
                if (radius == 0 && ballLightningArt == HarbingerCatalog.BallLightningProjectile)
                    radius = 20;
                profile = profile with { Pulse = pulse with { Radius = SkillArea.Radius(radius, SkillStat, spell: true) } };
            }
        }
        if (nativeEffect == SpectralSawblade && SkillStat(Stat.ProjectilesBounceRandomlyTerrainOnly) != 0)
        {
            int variance = SkillStat(Stat.ProjectilesBounceMaxVarianceDeg);
            profile = profile with
            {
                Range = Math.Max(1, SkillStat(Stat.ProjectilesBounceMaxTravelDistanceAllBounces)),
                TerrainBounceLegRange = Math.Max(0, SkillStat(Stat.ProjectilesBounceMaxTravelDistancePerBounce)),
                TerrainBounces = Math.Clamp(SkillStat(Stat.ProjectilesBounceRandomlyOnCollisionXTimes), 0, 256),
                RandomTerrainBounce = variance == 0,
                TerrainBounceVarianceRadians = variance * Math.PI / 180,
                Pierce = -1, Chain = 0, Fork = 0, Split = 0, StopOnEnemy = false,
            };
        }
        bool defiledSaw = DefiledExtractorSawblade.Handles(m.Variety, a.Effect);
        if (defiledSaw) profile = DefiledExtractorSawblade.Flight(profile);
        if (tulShield) profile = TulShield.Profile(profile, SkillStat);
        if (toruulThrow)
        {
            double deceleration = ToruulDeceleration(SkillStat(Stat.SpectralThrowDecelerationOverride));
            profile = profile with
            {
                Legs = _ => new SpectralThrowLegs(speed, deceleration, returnAtWall: true),
                LegLeash = SpectralThrowLegs.Leash(speed, deceleration),
                Pierce = -1,
                Returns = true,
                ReturnSpeedMultiplier = SpectralThrowLegs.ReturnSpeedMultiplier,
                HitRule = new(ProjectileHitScope.Projectile),
            };
        }
        var wurmImpact = m.Variety?.Row == 2832 && a.Effect == WurmSpitLaunch
            ? m.Kit.FirstOrDefault(skill => skill.Effect == WurmSpitImpact)?.Attack : null;
        if (wurmImpact is { AreaRadius: > 0 })
            profile = profile with
            {
                DirectDamage = false,
                Range = profile.Lobbed ? landing : Math.Max(.5, (target - origin).Length),
                EndArea = new("Wurm spit impact", wurmImpact.AreaRadius * effects.AreaScaleFactor),
                EndAreaReasons = new HashSet<ProjectileEndReason>
                {
                    ProjectileEndReason.Distance, ProjectileEndReason.Terrain, ProjectileEndReason.Landing,
                },
            };
        if (nativeTargets is not null)
            profile = profile with { ContactCells = SkillsFor(player).ProjectileContactCells(projectile.Metadata) };
        MaybeQueuePurunaNova(session, m, grantedEffect, sequence, aim);
        var owner = session.ActorKey(id, m);
        double flightCells = projectile.Lobbed ? landing : (aim - origin).Length;
        var presentation = MonsterProjectilePresentation(SkillsFor(player).Clips(projectile.Metadata), flightCells / profile.Speed);
        if (release?.Point is { } launch) presentation = (presentation ?? new ProjectilePresentation()) with { LaunchHeight = launch.HeightSteps };
        string? groundImpactArt = wurmImpact is null ? projectile.LandingArt
            : "Metadata/Effects/Spells/discharge_03/discharge_core.ao";
        if (groundImpactArt is { } landingArt)
            presentation = (presentation ?? new ProjectilePresentation()) with
            {
                EventEffect = value => value.Kind == ProjectileEventKind.Area ? landingArt : null,
                EffectAnimatedFlags = 8,
                EffectLifetime = ProjectileRuntime.Time(1.4),
            };
        Console.WriteLine($"[gateway] {session.Player.Connection.Remote} monster 0x{id:x} ({m.Label}) releases {projectile.Metadata} from {origin}"
            + $" ({ahead:0.0} cells toward the aim, {(release?.Point is { } up ? up.HeightSteps.ToString() : "default")} steps up"
            + $"{(release is null ? "" : $", clip {release.Clip} at {release.Fraction:0.000} of the attack{(release.FacesAway ? ", facing away" : "")}")})"
            + $" aim={aim}{(projectile.Lobbed ? $" lands at {target} ({landing:0.0} cells)" : "")}");
        var projectileArea = player.Area;
        return new ProjectileUse(profile, owner, owner, 2, origin, target)
            { ProjectileTargets = nativeTargets, ReturnAnchor = toruulThrow || tulShield ? owner : null,
                TargetPierce = target => target.Id == player.Id && PlayerStat(player, Stat.ProjectilesAlwaysPierceYou) != 0,
                Payload = new HostileProjectileOffense(id, m, wurmImpact ?? a, action, $"{m.Label} {projectile.Metadata}")
                    { Presentation = presentation, Sequence = sequence, AreaDamage = coneDamage,
                        MinionDamageFactor = Math.Max(0, 1 + SkillStat(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d),
                        CloseRangePenaltyPct = Math.Clamp(SkillStat(Stat.MonsterReversePointBlankDamageMinusPctAtMinimumRange), 0, 100),
                        SecondFormCriticalIncreasePct = secondFormCritical,
                        OnEnd = kosisSword is not null ? at => KosisSwords.Land(player, id, m, kosisSword, action, at)
                            : m.Variety?.Row == 8444 && a.Effect == OmniphobiaVomit.Mortar
                                ? at => OmniphobiaVomit.Land(player, id, m, a, at, sequence)
                            : defiledSaw ? at => DefiledExtractorSawblade.Land(player, projectileArea, id, m, a, at)
                            : a.Effect == 5572 && a.Summon is { } orb ? at => MonsterSummon(player, id, m, orb, at)
                            : a.Ground is null ? null : at => LeaveSkillGround(player, id, a, at) } };
    }

    /// <summary>The flight the server simulates for a monster's shot. A lobbed shot's range is its landing distance; a
    /// straight one flies <paramref name="straightRange"/> cells. A mortar attack the client draws (its record carries the
    /// row and count, MonsterProjectileSkillStats) gets no object, so the player sees one mortar, as from GGG, which creates
    /// none; the flight still lands its hit.</summary>
    public static ProjectileProfile MonsterProjectileProfile(SkillCatalog.MonsterProjectileInfo projectile, double speed,
        double landing, double straightRange) => new(projectile.Metadata)
    {
        Speed = speed, Radius = projectile.CollisionRadius, Count = Math.Max(1, projectile.Count), Lobbed = projectile.Lobbed,
        SpreadRadians = projectile.SpreadRadians,
        Range = projectile.Lobbed ? landing : straightRange,
        DirectDamage = !projectile.Lobbed,
        EndArea = projectile.Lobbed ? new ProjectileAreaRecipe("monster mortar", projectile.AreaRadius > 0 ? projectile.AreaRadius : MonsterMortarRadius()) : null,
        EndAreaReasons = projectile.Lobbed
            ? new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain } : null,
        HideVisual = projectile.Variation > 0,
    };

    /// <summary>A monster's Tornado Shot (ExileTornadoShot): each arrow pierces to the aimed cell and bursts there into
    /// tornado_shot_num_of_secondary_projectiles secondary arrows around it, as the player's does
    /// (GatewayProjectileSkillProfiles.TornadoShotChildren). A monster's action draws none of its arrows, so these are
    /// the server's objects: before, its two arrows flew on past the aim and never split.</summary>
    static ProjectileProfile MonsterTornadoShot(ProjectileProfile arrow, double toAim, IReadOnlyList<(uint, int)> stats)
    {
        int secondary = Stat.TornadoShotNumOfSecondaryProjectiles is var key
            && stats.FirstOrDefault(s => s.Item1 == key).Item2 is > 0 and var n ? Math.Min(n, 16) : 3;
        var child = arrow with
        {
            Id = "Metadata/Projectiles/TornadoShotSecondaryArrow",
            Count = secondary,
            SpreadRadians = 0,
            // The client's secondary action ends its flight after 300 ms (GatewayProjectileSkillProfiles).
            Range = arrow.Speed * .3,
            Lifetime = ProjectileRuntime.Time(.3),
            EndEmission = null,
        };
        return arrow with
        {
            Range = Math.Max(1, toAim),
            Pierce = -1,
            EndEmission = new(child, Radial: true, RandomDirections: true),
        };
    }

    /// <summary>A server-created projectile object plays nothing by itself. Start the rig's flight clip at spawn even
    /// when the .ao declares the same default animation: the explicit 0x1b2 is what guarantees the server object is
    /// drawn and animated (live 2026-10-31: the King's default-animation projectiles were static/invisible). A once-only
    /// clip is stretched over the flight (the mortar's 1 s <c>proj</c> over its arc:
    /// <c>mortar_projectile_scale_animation_speed_instead_of_projectile_speed</c>), and the impact clip plays where it
    /// stops, keeping the object for the clip's length. Null without clip data: the object then flies as its .ao
    /// presents it by itself.</summary>
    public static ProjectilePresentation? MonsterProjectilePresentation(SkillCatalog.ProjectileClips? clips, double flightSeconds)
    {
        if (clips is null || clips is { Flight: null, Impact: null }) return null;
        var presentation = new ProjectilePresentation();
        if (clips.Flight is { } flight)
            presentation = presentation with
            {
                FlightClip = flight.Index,
                FlightClipSpeed = flight.Once && flightSeconds > 0 ? (float)Math.Clamp(flight.Ms / 1000.0 / flightSeconds, 0.1, 10) : 1,
            };
        if (clips.Impact is { } impact)
            presentation = presentation with
            {
                ImpactClip = impact.Index,
                ImpactLifetime = ProjectileRuntime.Time(Math.Max(0.1, impact.Ms / 1000.0)),
            };
        return presentation;
    }

    /// <summary>Attaches flight and impact clips to a server-drawn projectile without clobbering existing clips,
    /// custom event effects (e.g. Arrow Nova's rain rig), or launch-height settings.</summary>
    public static ProjectilePresentation? WithProjectileClips(ProjectilePresentation? existing,
        SkillCatalog.ProjectileClips? clips, double flightSeconds)
    {
        if (existing is { EventEffect: not null } || existing is { FlightClip: not null } or { ImpactClip: not null })
            return existing;
        if (MonsterProjectilePresentation(clips, flightSeconds) is not { } clipPresentation)
            return existing;
        return existing is null ? clipPresentation : existing with
        {
            FlightClip = clipPresentation.FlightClip,
            FlightClipSpeed = clipPresentation.FlightClipSpeed,
            ImpactClip = clipPresentation.ImpactClip,
            ImpactLifetime = clipPresentation.ImpactLifetime,
        };
    }

    // The release at the attack's contact: the flight owns contact and damage (HostileHit).
    // The AI action must still be current when the runtime releases it.
    /// <summary>A monster skill's shot that no longer belongs to the monster's own action (a trap's, set off): released now
    /// from <paramref name="origin"/> toward the player while <paramref name="still"/> holds; its flight then lands the
    /// monster's hit as any of its shots does.</summary>
    public static void LaunchDetachedMonsterProjectile(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, SkillCatalog.MonsterProjectileInfo projectile, (int X, int Y) origin,
        Func<bool> still, ushort sequence)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        int action = m.ActionGeneration;
        session.Schedule(session.Runtime.Now, () => still() && player.PlayerLife > 0 && !InGracePeriod(player),
            () => MonsterProjectileUse(session, id, m, a, projectile, action, sequence: sequence, releasedFrom: origin));
    }

    public static void LaunchMonsterProjectile(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, SkillCatalog.MonsterProjectileInfo projectile, int action,
        (int X, int Y)? orderedAim = null, double? releaseAt = null, ushort sequence = MonsterActionSequence,
        bool turn = false, (int X, int Y)? releasedFrom = null)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        session.Schedule(releaseAt is { } at ? ProjectileRuntime.Time(at) : session.Runtime.Now,
            () => MonsterActionCurrent(player, id, m, action) && !InGracePeriod(player),
            () => MonsterProjectileUse(session, id, m, a, projectile, action, orderedAim: orderedAim, sequence: sequence, turn: turn, releasedFrom: releasedFrom));
    }

    static void LaunchMonsterFireballSpiral(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo fireball, int action, (int X, int Y) aim, ushort sequence)
    {
        var stats = NativeMonsterSkillStats(SkillsFor(player), IgnaVaalFireball, monster.Level);
        int count = NativeMonsterStat(stats, Stat.BaseNumberOfProjectilesInSpiralNova);
        int span = NativeMonsterStat(stats, Stat.ProjectileSpiralNovaTimeMs);
        double sweep = NativeMonsterStat(stats, Stat.ProjectileSpiralNovaAngle) * Math.PI / 180;
        var session = ProjectilesFor(player);
        if (!session.Active || count <= 0 || span <= 0) return;
        session.Advance();
        long start = session.Runtime.Now;
        ProjectileUse? captured = null;
        for (int index = 0; index < count; index++)
        {
            double fraction = index / (double)count;
            session.Schedule(start + ProjectileRuntime.Time(fraction * span / 1000d),
                () => session.Active && MonsterPresent(player, id, monster) && monster.Hostile
                    && (captured is not null || MonsterActionCurrent(player, id, monster, action)),
                () =>
                {
                    if (captured is null)
                    {
                        var use = MonsterProjectileUse(session, id, monster, attack, fireball, action, orderedAim: aim,
                            sequence: sequence, releasedFrom: monster.Walk.Position(AreaTime(player)));
                        captured = use with { ProjectileTargets = null,
                            Profile = use.Profile with { Count = 1, SpreadRadians = 0, HideVisual = false } };
                    }
                    var line = captured.Aim - captured.Origin;
                    var direction = (line.Length > 0 ? line.Unit : new ProjectileVector(1, 0)).Rotate(fraction * sweep);
                    return captured with { Aim = captured.Origin + direction * captured.Profile.Range };
                });
        }
    }

    // Called under the XP -> Monsters lock by the runtime. Only the player takes a monster's projectile; a friendly monster in
    // its way is passed through. The monster's damage pipeline (CommitMonsterHitLocked) owns evasion, block, armour,
    // ailments, recovery and the hit packet; the presentation follows through the session's ordered outbox.
    public static ProjectileHitResult HostileHit(ProjectileSession session, ProjectileDamage contact, HostileProjectileOffense shot)
    {
        var player = session.Player;
        if (OwnedFighter(player, contact.Target.Id) is { } golem)
        {
            bool landed = GolemTakeHitLocked(player, golem, shot.MonsterId, shot.Monster,
                HostileContactAttack(shot, contact, shot.ContactMultiplier(contact) * shot.MinionDamageFactor),
                Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond), area: contact.IsArea || shot.Attack.Projectile?.Lobbed == true);
            session.Enqueue(() => PublishMinionOutcomes(player));
            return landed ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
        }
        if (player.Companion is { } comp && comp.EntityId == contact.Target.Id && CompanionAliveInArea(player, comp))
        {
            bool landed = CompanionTakeEnemyHitLocked(player, comp, shot.MonsterId, shot.Monster,
                HostileContactAttack(shot, contact, shot.ContactMultiplier(contact) * shot.MinionDamageFactor),
                Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond),
                area: contact.IsArea || shot.Attack.Projectile?.Lobbed == true);
            session.Enqueue(() => PublishMinionOutcomes(player));
            return landed ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
        }
        if (player.Area.Monsters.TryGetValue(contact.Target.Id, out var body) && DarkEffigyBodies.TryGetValue(body, out var effigy))
        {
            double now = Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            bool landed = DarkEffigyEnemyHitLocked(effigy, shot.MonsterId, shot.Monster,
                shot.Attack with { Damage = shot.Attack.Damage.Scale(contact.Multiplier) }, now);
            session.Enqueue(() => PublishMinionOutcomes(effigy.Owner));
            return landed ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
        }
        if (contact.Target.Id != player.Id)
        {
            var totems = player.Totems.All;
            for (int i = 0; i < totems.Count; i++)
                if (totems[i].Id == contact.Target.Id)
                {
                    double now = contact.At / (double)ProjectileRuntime.QuantaPerSecond;
                    return TotemTakeHitLocked(player, totems[i], shot.MonsterId, shot.Monster,
                        HostileContactAttack(shot, contact, 1), now, shot.ContactMultiplier(contact))
                        ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
                }
            return ProjectileHitResult.Miss;
        }
        if (player.PlayerLife == 0 || InGracePeriod(player)) return ProjectileHitResult.Miss;
        var outcome = CommitHostilePlayerHitLocked(session, contact, shot);
        if (outcome is null) return ProjectileHitResult.Miss;
        session.World(shot.MonsterId, outcome.HitPacket, $"0x01af monster 0x{shot.MonsterId:x} projectile hit on the player ({shot.Label})");
        session.Enqueue(() => PresentMonsterHit(player, shot.MonsterId, outcome));
        return outcome.Blocked ? ProjectileHitResult.Blocked : ProjectileHitResult.Hit;
    }

    public static MonsterHitOutcome? CommitHostilePlayerHitLocked(ProjectileSession session, ProjectileDamage contact, HostileProjectileOffense shot)
    {
        var player = session.Player;
        // Soul of Lunaris: avoid projectiles that have chained.
        if (contact.Projectile.ChainsRemaining < contact.Projectile.Profile.Chain
            && PlayerStat(player, Stat.AvoidChainedProjectilePctChance) is int avoidChained and > 0
            && GameServer.Core.World.RandomRolls.Chance(avoidChained, 100, player.IncomingHitRandom))
            return null;
        // The hit pipeline's timers (fortification, recent hits, ailments, evasion entropy) run on the connection clock and
        // refuse to go backwards. The contact's simulated instant lies a few milliseconds behind that clock, which other
        // reads (a stats refresh, a melee swing) may already have advanced, so the hit lands at whichever is later. The
        // runtime's fixtures run their simulation ahead of the clock; there the contact time wins.
        double now = Math.Max(contact.At / (double)ProjectileRuntime.QuantaPerSecond, AreaTime(player));
        var here = player.Walk.Position(now);
        var from = ((int)Math.Round(contact.Position.X), (int)Math.Round(contact.Position.Y));
        return CommitMonsterHitLocked(player, shot.MonsterId, shot.Monster, HostileContactAttack(shot, contact, shot.ContactMultiplier(contact)), now, here, from,
            checkRange: false, sequence: shot.Sequence);
    }

    static MonsterAttack HostileContactAttack(HostileProjectileOffense shot, ProjectileDamage contact, double multiplier)
    {
        var damage = contact.IsArea && shot.AreaDamage is { } area ? area : shot.Attack.Damage;
        return shot.Attack with
        {
            Damage = damage.Scale(multiplier),
            ProjectileFormCriticalIncreasePct = contact.Projectile.Form == 0 ? 0 : shot.SecondFormCriticalIncreasePct,
        };
    }
}

/// <summary>A monster's projectile attack in flight: the monster that released it, its attack and the AI action it belongs
/// to. The player is its only target (<c>Game.HostileHit</c>); the monster's own damage pipeline commits the hit when
/// the flight reaches the player, or, for a mortar, when it lands on them.</summary>
public sealed record HostileProjectileOffense(uint MonsterId, SpawnedMonster Monster, MonsterAttack Attack, int Action, string Label)
{
    public DamagePacket? AreaDamage { get; init; }
    public double MinionDamageFactor { get; init; } = 1;
    public int CloseRangePenaltyPct { get; init; }
    public int SecondFormCriticalIncreasePct { get; init; }
    public double ContactMultiplier(ProjectileDamage contact) => CloseRangePenaltyPct == 0 ? contact.Multiplier
        : contact.Multiplier * (1 - CloseRangePenaltyPct / 100d * Math.Clamp((35 - contact.Projectile.Distance) / 25, 0, 1));
    /// <summary>The action that released this shot, retained for the client's hit lookup (0x141e977f0).</summary>
    public ushort Sequence { get; init; } = Game.MonsterActionSequence;
    /// <summary>The rig clips the object needs to be seen (Game.MonsterProjectilePresentation).</summary>
    public Game.ProjectilePresentation? Presentation { get; init; }
    /// <summary>What the shot does where it stops (a hit, a wall, its range or its landing): the ground its skill leaves
    /// (MonsterAttack.Ground). Run after the flight's end, outside the runtime's lock.</summary>
    public Func<(int X, int Y), Task>? OnEnd { get; init; }
}

/// <summary>A shot of a server object that is no monster (a Trial of Ascendancy's dart trap). Its own rule commits a
/// contact, under the connection's lock as <c>Game.HostileHit</c> is; a miss lets the flight go on.</summary>
public sealed record ObjectProjectileOffense(string Label, Func<Game.ProjectileSession, ProjectileDamage, ProjectileHitResult> Hit)
{
    /// <summary>The rig clips the object needs to be seen (Game.MonsterProjectilePresentation).</summary>
    public Game.ProjectilePresentation? Presentation { get; init; }
    /// <summary>No release, visual or end lines in the log: the shot's own rule logs what matters (its hits).</summary>
    public bool Quiet { get; init; }
}
