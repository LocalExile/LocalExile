using GameServer.Core;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    const int SandSpitterColdBarrage = 626;
    internal const int FungoidArtillery = 3942, FungoidImpact = 7744;
    internal const int IgnaVaalFireball = 3368;
    internal const int IncaMinionProjectileSpiral = 1242;
    internal const int IncaMinionProjectileSpiral2 = 1245;
    internal const int AntalieVaalBurningArrow = 3379;
    internal const int MercenaryVaalBurningArrow = 3377;
    const string HostileVaalBurningArrowBlast = "Vaal Burning Arrow explosion";
    internal const int AntalieIceShot = 2275;
    internal const int MercenaryCobraLash = 10791;
    internal const int MercenaryVaalLightningArrow = 12345;
    internal static bool IsMercenaryLightningArrow(int? effect) => effect is 1943 or 1944 or MercenaryVaalLightningArrow;
    internal const int IncursionWaterVortex = 4395;
    const int SpectreHydraForkArrow = 6185;

    static ProjectileProfile HydraForkArrow(ProjectileProfile profile, double distance)
    {
        var child = profile with { Count = 2, SpreadRadians = Math.PI / 3, Range = Math.Max(10, profile.Range / 2) };
        return profile with { Range = Math.Min(profile.Range, distance),
            EndEmission = new(child) { ExcludeImpactTarget = true } };
    }

    // Development fallback for lobbed skills without a radius stat, in cells. The Sand Spitter's native straight
    // projectile uses direct contact and never this fallback.
    public const double MonsterMortarRadiusCells = 10;

    public static double MonsterMortarRadius() =>
        double.TryParse(Environment.GetEnvironmentVariable("Game_MONSTER_MORTAR_RADIUS"), out double radius) && radius > 0
            ? radius : MonsterMortarRadiusCells;

    const int MercenarySpark = 939;
    const int ChestVaalSpark = 908;
    internal static bool IsMercenaryBarrage(int? effect) => effect is 3160 or 3161;

    /// <summary>The switch for a monster turning to a shot it aims afresh (MonsterProjectileUse).</summary>
    public static bool TurnToShot = true;

    const int MercenarySpectralThrowTrap = 2859;
    internal const int MercenaryKineticBolt = 10999;
    const string MercenaryKineticBlastStage = "mercenary kinetic blast";
    internal static bool IsMercenaryKineticBlast(int? effect) => effect is 4601 or 4602;

    internal const int PoporoLightningOrbs = 6248;

    internal static bool IsOrdinaryRollingMagma(MonsterCatalog.Variety? variety, int? effect) =>
        (variety?.Row, effect) is (5325, 5120) or (5324, 5124);
    internal const int MercenaryShatteringSteel = 10038;
    internal const int MercenarySplittingSteel = 11456;

    const int MercenaryFireball = 4;
    internal const int MercenaryCausticArrow = 690;
    internal static bool IsToruulSpectralThrow(int effect) => effect is 2915 or 2916;

    const int MercenaryFireballImpact = 6;

    // Match the native override's absolute percentage of the shared deceleration.
    internal static double ToruulDeceleration(int value) => value > 0 ? value / 100d : 1;

    // Prepared shots include skill arrows and spawn modifiers. The only remaining input is the live
    // change in extra projectiles. Fixed volleys can still emit fewer shots in a specialized release.
    internal static int MonsterVolleyCount(SpawnedMonster monster, int prepared, IReadOnlyDictionary<uint, int>? skill) =>
        NativeMonsterStat(skill, Stat.NumberOfProjectilesOverride) is > 0 and var fixedCount
            ? Math.Clamp(prepared, 1, Math.Min(fixedCount, 256))
            : (int)Math.Clamp((long)prepared + monster.Effects.AdditionalProjectiles
                - monster.Mods.Effects.AdditionalProjectiles, 1, 256);

    /// <summary>The signature without logRelease, kept for mods built against it; the release is logged.</summary>
    public static ProjectileUse MonsterProjectileUse(ProjectileSession session, uint id, SpawnedMonster m, MonsterAttack a,
        SkillCatalog.MonsterProjectileInfo projectile, int action, uint? aimedActor,
        (int X, int Y)? orderedAim, ushort sequence, (int X, int Y)? releasedFrom,
        bool turn, bool hideVisual, (double Angle, double Speed)? sharedRoll,
        int? lancingSteelSpent, ProjectileOffense.LancingSteelHitSeries? lancingSteelHits) =>
        MonsterProjectileUse(session, id, m, a, projectile, action, aimedActor, orderedAim, sequence, releasedFrom,
            turn, hideVisual, sharedRoll, lancingSteelSpent, lancingSteelHits, logRelease: true);

    /// <summary>The use for a monster's ranged attack released now: straight mortars and weapon shots keep their
    /// ordered aim independently of which side draws them. A
    /// mortar lands there and damages the area; a straight shot flies on past it. Team 2, so only the player (and friendly
    /// actors) are in its way, never the other monsters. A monster's action releases a projectile of the client's own only
    /// with a count on its skill record (the mortar attack's release, 0x141ba7c30): a <c>monster_mortar_attack</c>
    /// record carries one and the client draws it (MonsterProjectileProfile); any other shot's, a spell mortar's included,
    /// carries none, and the server's object is the projectile the player sees.
    /// <paramref name="logRelease"/> false leaves out the release's log line.</summary>
    public static ProjectileUse MonsterProjectileUse(ProjectileSession session, uint id, SpawnedMonster m, MonsterAttack a,
        SkillCatalog.MonsterProjectileInfo projectile, int action, uint? aimedActor = null,
        (int X, int Y)? orderedAim = null, ushort sequence = MonsterActionSequence, (int X, int Y)? releasedFrom = null,
        bool turn = false, bool hideVisual = false, (double Angle, double Speed)? sharedRoll = null,
        int? lancingSteelSpent = null, ProjectileOffense.LancingSteelHitSeries? lancingSteelHits = null,
        bool logRelease = true)
    {
        var use = BuildMonsterProjectile(session, id, m, a, projectile, action, aimedActor, orderedAim, sequence,
            releasedFrom, turn, hideVisual, sharedRoll, lancingSteelSpent, lancingSteelHits, logRelease);
        // No token means this launch was built once (launches built per player share a PartyShot of their own): any
        // copy another player gets is mirrored from this one (ShareStagedProjectile, CopyFor) and keeps its token.
        if (session.Player.Instance?.PlayersSnapshot.Length > 1
            && use.Payload is HostileProjectileOffense { Attack.SharedShot: null } alone)
            use = use with { Payload = alone with { Attack = new PartyShot().For(alone.Attack, session.Player) } };
        if ((a.Effect ?? a.ReleaseEffect) is not (MercenaryStationaryShield or MercenaryLancingSteel)) return use;
        int effect = (a.Effect ?? a.ReleaseEffect)!.Value;
        var stats = NativeMonsterSkillStats(SkillsFor(session.Player), effect, m.Level);
        int Get(uint key) => NativeMonsterStat(stats, key);
        if (effect == MercenaryStationaryShield)
        {
            var catalog = SkillsFor(session.Player);
            double shardSpeed = catalog.Projectile("Metadata/Projectiles/TrarthanShieldThrowSecondary") is { Speed: > 0 } shard
                ? Math.Max(.1, ProjectileSpeed.CellsPerSecond(shard.Speed, key => m.Effects[key],
                    key => ActorScale.Saturate((long)m.Effects[key] + NativeMonsterStat(stats, key)),
                    Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED")))
                : use.Profile.Speed;
            return MercenaryStationaryShieldRelease(use,
                key => ActorScale.Saturate((long)Get(key) + m.Effects[key]), shardSpeed);
        }
        return use.Payload is HostileProjectileOffense { LancingSteelHits: { } hits }
            ? AimLancingSteelCluster(session, use, Get(Stat.LancingSteelTargetingRangePlusPct), hits.Targets.Contains) : use;
    }

    static ProjectileUse BuildMonsterProjectile(ProjectileSession session, uint id, SpawnedMonster m, MonsterAttack a,
        SkillCatalog.MonsterProjectileInfo projectile, int action, uint? aimedActor,
        (int X, int Y)? orderedAim, ushort sequence, (int X, int Y)? releasedFrom,
        bool turn, bool hideVisual, (double Angle, double Speed)? sharedRoll,
        int? lancingSteelSpent = null, ProjectileOffense.LancingSteelHitSeries? lancingSteelHits = null,
        bool logRelease = true)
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
        else if (a.Effect == 5127)
        {
            var stats = NativeMonsterSkillStats(SkillsFor(player), 5127, m.Level);
            int Get(uint key) => NativeMonsterStat(stats, key);
            int variation = Get(Stat.GroundEffectVariation);
            if (GroundKindOf("Fire", variation) is { ArtCells: > 0 } groundK
                && Get(Stat.BaseSkillEffectDuration) is > 0 and var duration
                && Get(Stat.BaseFireDamageToDealPerMinute) is > 0 and var damage)
            {
                double radius = SkillArea.Radius((int)Math.Round(groundK.ArtCells), Get, spell: true);
                a = a with { Ground = new("Fire", variation, new Dictionary<uint, int>
                    { [Stat.BaseFireDamageTakenPerMinute] =
                        MonsterSkills.MonsterGroundDamage(player, m, damage, DamageType.Fire) },
                    radius, duration / 1000d) };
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
        if (a.Effect is int cloneEffect && IsMercenaryArrowClone(cloneEffect))
            return MercenaryCloneArrowFlight(session, id, m, a, projectile, cloneEffect, from, aim, action, sequence);
        // A barrage follow-up aimed at where its target stands now turns the monster to it through the session outbox.
        if (TurnToShot && turn && orderedAim is null && releasedFrom is null && (aim - from).Length >= 1)
            session.World(id, GameServer.Core.Protocol.Instance.InstanceProtocol.Orientation(id,
                MathF.Atan2((float)(aim.X - from.X), (float)(from.Y - aim.Y)), locked: false), null);
        var effects = m.Effects;
        int? grantedEffect = a.Effect ?? a.ReleaseEffect;
        bool toruulThrow = grantedEffect is int throwEffect && IsToruulSpectralThrow(throwEffect);
        var skill = grantedEffect is int sourceEffect ? NativeMonsterSkillStats(SkillsFor(player), sourceEffect, m.Level) : null;
        int SkillStat(uint key) => NativeMonsterStat(skill, key);
        bool sharpshooter = grantedEffect == MercenaryVaalIceShot && m.Variety?.Row == MercenarySharpshooterVariety;
        bool sandSpitterSweep = grantedEffect == SandSpitterColdBarrage && a.Release?.Clip == "spray";
        // The sequential barrage and the blood meteors already spent their volley budget on individual releases.
        bool singleRelease = sandSpitterSweep || AhuatotliBloodMeteors(m.Variety, grantedEffect)
            || projectile.Count == 1 && a.Projectile is { Count: > 1 }
            && grantedEffect is int barrage && BossMoves.IsSequentialBarrage(SkillsFor(player), barrage);
        int count = sharpshooter || singleRelease || m.Variety?.Row == 6688 && grantedEffect == SiloGasMortar
            ? 1 : IsMercenaryBarrage(grantedEffect) ? Math.Clamp(projectile.Count, 1, 256) : MonsterVolleyCount(m, projectile.Count, skill);
        bool mercenaryMagma = grantedEffect == 5101 && SkillStat(Stat.DisplayProjectilesChainWhenImpactingGround) != 0;
        if (mercenaryMagma)
            count = (int)Math.Clamp((long)Math.Max(1, SkillStat(Stat.BaseNumberOfProjectiles))
                + SkillStat(Stat.NumberOfAdditionalProjectiles) + effects.AdditionalProjectiles
                - m.Mods.Effects.AdditionalProjectiles, 1, 256);
        if (count != projectile.Count) projectile = projectile with { Count = count };
        int EffectStat(uint id) => effects[id];
        int nativeEffect = grantedEffect ?? -1;
        bool spectralTrap = nativeEffect == MercenarySpectralThrowTrap && releasedFrom is not null;
        bool ballLightning = MonsterBallLightningArt(nativeEffect) is not null;
        bool scaleAnimation = SkillStat(Stat.MortarProjectileScaleAnimationSpeedInsteadOfProjectileSpeed) != 0;
        int IncreasedSpeed(uint key) => scaleAnimation ? 0 : EffectStat(key);
        int RawSpeed(uint key) => scaleAnimation ? 0 : ActorScale.Saturate((long)EffectStat(key) + SkillStat(key));
        double speed = Math.Max(0.1, ProjectileSpeed.CellsPerSecond(projectile.Speed, IncreasedSpeed, RawSpeed,
            Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED")));
        bool greustBarrage = a.Effect == BossMoves.GreustSpearBarrageEffect;
        if (greustBarrage)
        {
            var roll = sharedRoll ?? RollSpear(player);
            double spread = SkillStat(Stat.GroundSlamConeAngleOverride) * Math.PI / 180;
            double variation = SkillStat(Stat.ProjectileSpeedVariationPlusPct) / 100d;
            aim = from + (aim - from).Rotate(roll.Angle * spread);
            speed = Math.Max(.1, speed * (1 + roll.Speed * variation));
        }
        double distance = Math.Max(1, (aim - from).Length);
        var toward = (aim - from).Unit;
        // The release point: the clip's contact keyframe along the line to the aim (the Spitter's lies 4.2 cells behind a
        // body that faces away from its target, so toward the player, 9 steps up), else 1.5 cells ahead at the default
        // height; never past half way to the aim, so a close target is not behind the shot. The shot still flies from the
        // monster toward the aim (maintain_projectile_direction_when_using_contact_position). Native straight mortar
        // attacks also rotate the lateral contact offset below.
        var release = a.Release;
        bool causticSpark = nativeEffect == MonsterCandidateCues.ViperCausticSpark && m.Variety?.Row == 7817;
        double ahead = releasedFrom is not null || causticSpark ? 0
            : release?.Point is { } point ? point.ForwardCells * (release.FacesAway ? -1 : 1) : OrdinaryRangedAttack.ReleaseAheadCells;
        bool fireSpray = BestiaryFireSpray.Handles(m.Variety, grantedEffect);
        if (!fireSpray) ahead = Math.Min(ahead, distance / 2);
        var origin = from + toward * ahead;
        if (fireSpray) aim += origin - from;
        ProjectileVector[]? nativeTargets = null;
        if (projectile is { Variation: > 0, Lobbed: false })
        {
            // The contact offset is rotated with the facing model, then quantized to Positioned cells.
            // maintain_projectile_direction_when_using_contact_position translates the aim by the same offset.
            double lateral = release?.Point is { } contact ? contact.X / WorldUnits.PerCell * (release.FacesAway ? 1 : -1) : 0;
            origin += new ProjectileVector(toward.Y, -toward.X) * lateral;
            origin = new(Math.Floor(origin.X + .5), Math.Floor(origin.Y + .5));
            var translated = aim + origin - from;
            if (sandSpitterSweep && SkillStat(Stat.ProjectileUsesContactDirection) != 0
                && release?.Point is not null && (origin - from).Length > 0)
                translated = origin + (origin - from).Unit * distance;
            int spreadRadius = (int)Math.Clamp((long)projectile.SpreadRadius
                + (long)(count - 1) * SkillStat(Stat.ProjectileSpreadRadiusPerAdditionalProjectile), 0, int.MaxValue);
            nativeTargets = new ProjectileVector[count];
            for (int i = 0; i < count; i++)
                nativeTargets[i] = MonsterMortarTarget(from, origin, translated, projectile.MinimumRange, spreadRadius, sequence, id, i);
        }
        int forks = projectile is { SpellMortarRow: > 0, Lobbed: true } ? SkillStat(Stat.MonsterMortarNumberOfForks) : 0;
        int mortarDistance = forks > 0 ? SkillStat(Stat.MortarProjectileDistanceOverride) : 0;
        int mortarForkSpread = projectile.SpreadRadius;
        if (forks > 0)
        {
            // The client draws these landings by itself, so the first one too goes where the client puts it.
            int forkSpread = (int)Math.Clamp((long)projectile.SpreadRadius
                + (long)(count - 1) * SkillStat(Stat.ProjectileSpreadRadiusPerAdditionalProjectile), 0, int.MaxValue);
            origin = new(Math.Floor(origin.X + .5), Math.Floor(origin.Y + .5));
            nativeTargets = new ProjectileVector[count];
            for (int i = 0; i < count; i++)
                nativeTargets[i] = MonsterMortarTarget(from, origin, aim, projectile.MinimumRange, forkSpread, sequence, id, i, mortarDistance);
            mortarForkSpread = forkSpread;
        }
        // Retain the legacy landing model for server-created lobbed skills. Native straight mortar attacks use
        // their cell-based minimum range and scattered destinations above, not this untraced lob model.
        double landing = Math.Max(0.5, Math.Max((aim - origin).Length, projectile.MinimumRange / WorldUnits.PerCell - ahead));
        var fungoidImpact = m.Variety?.Row == 10665 && a.Effect == FungoidArtillery
            ? m.Kit.FirstOrDefault(skill => skill.Effect == FungoidImpact)?.Attack : null;
        if (fungoidImpact is not null && release?.Point is { } muzzle)
        {
            origin += new ProjectileVector(toward.Y, -toward.X) * (-muzzle.X / WorldUnits.PerCell);
            var sourceOffset = origin - from;
            double first = double.PositiveInfinity;
            foreach (var actor in session.ActorsNear(from, sourceOffset.Length + projectile.CollisionRadius, session.Runtime.Now))
            {
                if (actor.Team == 2) continue;
                var position = actor.Position(session.Runtime.Now);
                if (ProjectileGeometry.Contact(from - position, origin - position, projectile.CollisionRadius + actor.Radius)
                    is double fraction && fraction < first) first = fraction;
            }
            if (first != double.PositiveInfinity)
            {
                origin = from;
                toward = sourceOffset.Unit;
                landing = Math.Max(.01, sourceOffset.Length * first);
            }
            else landing = Math.Max(.5, distance - ahead);
        }
        bool pitSpear = m.Variety?.Row == 10667 && a.Effect == PitStriderSpear;
        if (pitSpear && release?.Point is { } spearMuzzle)
        {
            origin += new ProjectileVector(toward.Y, -toward.X) * (-spearMuzzle.X / WorldUnits.PerCell);
            landing = Math.Max(.5, distance - ahead);
        }
        var target = projectile.Lobbed ? origin + toward * landing : aim;
        // Multi-projectile lobbed mortars without an angular fan (e.g. SlaveCatcherNetThrow's 3 nets with
        // projectile_spread_radius = 20) must scatter their landing points instead of stacking every projectile's
        // EndArea onto the exact same cell for an unavoidable count-times shotgun.
        if (projectile.Lobbed && count > 1 && nativeTargets is null && projectile.SpreadRadians == 0)
        {
            long rawSpread = (long)projectile.SpreadRadius
                + (long)(count - 1) * SkillStat(Stat.ProjectileSpreadRadiusPerAdditionalProjectile);
            int fallbackSpread = (int)Math.Ceiling(projectile.AreaRadius > 0 ? projectile.AreaRadius : MonsterMortarRadius());
            int lobSpread = (int)Math.Clamp(rawSpread > 0 ? rawSpread : fallbackSpread, 1, 40);
            nativeTargets = new ProjectileVector[count];
            for (int i = 0; i < count; i++)
                nativeTargets[i] = MonsterMortarTarget(from, origin, target, 0, lobSpread, sequence, id, i);
        }
        var profile = MonsterProjectileProfile(projectile, speed, landing, Math.Max(distance, a.Range) * 1.5 + 5);
        // ShaperProjectile (row 220) starts at 5 world units/s. Estimate acceleration from the
        // Shaper-touched version's mean 375 units/s over the first second, preserving speed modifiers.
        if (nativeEffect is AtlasBosses.AcceleratingProjectilesEffect or AtlasBosses.FragmentProjectilesEffect)
            profile = profile with { Acceleration = speed * (2 * (375d / 5 - 1)), Range = 150 };
        if (nativeEffect == ArchitectProjectiles.Nova && SkillStat(Stat.ProjectilesNova) != 0)
            profile = profile with { SpreadRadians = Math.Tau, Range = 150 };
        else if (ArchitectProjectiles.Child(m.Variety, nativeEffect))
            profile = ArchitectProjectiles.Glaive(profile, id, sequence, a, SkillStat);
        else if (causticSpark)
        {
            // Spark variant 9 is IncursionPipeSpark (no mesh). Its expiry leaves the visible ground.
            double life = SkillStat(Stat.BaseSkillEffectDuration) / 1000d;
            profile = profile with
            {
                DirectDamage = false, HideVisual = true,
                Legs = i => new SparkLegs(sequence, i, id, life, 0, speed),
            };
        }
        if (MonsterCandidateCues.IsVividComboMortar(m.Variety, a, projectile))
            profile = profile with { HideVisual = false };
        if (MonsterCandidateCues.IsDisgustMortar(m.Variety, a.Effect))
            profile = profile with { HideVisual = false, DirectDamage = false, EndArea = null };
        if (MonsterCandidateCues.RikerExplosionFor(m, a) is { Projectile: { } burstShot } burst)
        {
            // Riker's jump launches harmless carriers. Each landing creates its daemon's four-shot mortar nova.
            // Use the prepared explosion attack so rarity, level and map modifiers still determine the damage.
            var burstStats = NativeMonsterSkillStats(SkillsFor(player), MonsterCandidateCues.RikerExplosion, m.Level);
            int BurstStat(uint stat) => NativeMonsterStat(burstStats, stat);
            double burstRange = Math.Max(1, BurstStat(Stat.MortarProjectileDistanceOverride));
            double burstSpeed = Math.Max(.1, ProjectileSpeed.CellsPerSecond(burstShot.Speed, EffectStat,
                stat => ActorScale.Saturate((long)EffectStat(stat) + BurstStat(stat)),
                Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED")));
            var child = MonsterProjectileProfile(burstShot with { Variation = 0 }, burstSpeed, burstRange, burstRange);
            profile = profile with
            {
                DirectDamage = false,
                EndArea = null,
                EndEmission = new(child, Radial: true)
                {
                    EndReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain },
                    ChildPayload = payload => payload is HostileProjectileOffense carrier
                        ? new HostileProjectileOffense(carrier.MonsterId, carrier.Monster,
                            burst with { SharedShot = carrier.Attack.SharedShot }, carrier.Action,
                            $"{m.Label} {burstShot.Metadata}")
                        {
                            Sequence = carrier.Sequence,
                            Presentation = MonsterProjectilePresentation(SkillsFor(player).Clips(burstShot.Metadata), burstRange / burstSpeed),
                        } : payload,
                },
            };
        }
        profile = profile with
        {
            // Each Greust spear already rolled its speed at the animation release.
            SpeedVariationPercent = greustBarrage ? 0 : Math.Clamp(SkillStat(Stat.ProjectileSpeedVariationPlusPct), 0, 99),
            HideVisual = profile.HideVisual || hideVisual,
        };
        if (nativeEffect is MercenarySpark or ChestVaalSpark)
        {
            origin = from;
            target = aim;
            var (life, randomDuration) = MonsterSparkLife(skill, effects);
            profile = profile with
            {
                ContactCells = SkillsFor(player).ProjectileContactCells(projectile.Metadata),
                HitRule = new(ProjectileHitScope.Emission, ProjectileRepeat.Window, ProjectileRuntime.Time(.66)),
                Legs = index => new SparkLegs(sequence, index, id, life, randomDuration, speed),
                LegLeash = 150,
            };
        }
        if (m.Variety?.Row == 1572 && nativeEffect == 2297)
            profile = profile with
            {
                Range = Math.Max(.5, (aim - origin).Length),
                StopOnEnemy = true,
                EndArea = new("flame breath impact", a.AreaRadius * effects.AreaScaleFactor),
                EndAreaReasons = new HashSet<ProjectileEndReason>
                {
                    ProjectileEndReason.Distance, ProjectileEndReason.Enemy, ProjectileEndReason.Terrain,
                },
            };
        if (a.Effect == 5572 && a.Summon is not null)
            profile = profile with { DirectDamage = false, EndArea = null };
        if (nativeEffect is MercenaryShatteringSteel or MercenarySplittingSteel)
        {
            bool splits = nativeEffect == MercenarySplittingSteel;
            string steelEffect = splits ? "SplittingSteel" : "ShatteringSteel";
            int SteelStat(uint key) => splits && key == Stat.NumberOfAdditionalProjectiles
                ? SkillStat(key) + count - 1 : SkillStat(key);
            var steel = GatewayProjectileSkillProfiles.Resolve(steelEffect, projectile.Metadata, SteelStat, speed, attack: true);
            double areaScale = effects.AreaScaleFactor;
            steel = GatewayProjectileSkillProfiles.ScaleAreas(steel, steelEffect, SteelStat, spell: false, areaScale * areaScale);
            profile = steel with
            {
                Count = splits ? steel.Count : count,
                ParallelOrigins = steel.ParallelOrigins is { } parallel ? parallel with { PointsPerSide = count / 2 } : null,
                Radius = profile.Radius,
                HideVisual = profile.HideVisual,
            };
        }
        ProjectileOffense.LancingSteelHitSeries? steelHits = null;
        if (nativeEffect == MercenaryLancingSteel)
        {
            int spent = lancingSteelSpent ?? SpendMercenarySteel(player.Area, id, m, SkillStat(Stat.SteelAmmoConsumedPerUse));
            long bonus = (long)SkillStat(Stat.NumberOfProjectilesToFirePlusPctFinalPerSteelAmmoConsumed) * spent;
            var lancing = GatewayProjectileSkillProfiles.Resolve("LancingSteel", projectile.Metadata, SkillStat, speed, attack: true);
            profile = profile with
            {
                Count = (int)Math.Clamp(count * (100 + bonus) / 100, 1, 256),
                SequentialDelay = lancing.SequentialDelay,
                SpreadRadians = 0,
            };
            steelHits = lancingSteelHits ?? new(DamageFactor(SkillStat(Stat.LancingSteelDamagePlusPctFinalAfterFirstHitOnTarget)));
        }
        if (VaganCleave.IsSword(m.Variety?.Row, nativeEffect))
            profile = profile with
            {
                Legs = _ => new VaganCleave.SwordFlight(nativeEffect == VaganCleave.FirstSword,
                    SkillStat(Stat.LunarisGlaiveAngle), SkillStat(Stat.LunarisGlaiveAccelerationX),
                    SkillStat(Stat.LunarisGlaiveAccelerationY), speed),
            };
        bool batSpine = UsesBreachBatSpines(m.Variety, grantedEffect);
        if (batSpine)
            profile = profile with { Count = 1, DirectDamage = true, LobbedEnemyContacts = true,
                StopOnEnemy = true, EndArea = null };
        if (!profile.Lobbed)
        {
            bool alwaysPierce = nativeEffect == LitaniusCurseNova
                || nativeEffect == MercenaryScourgeMenace && SkillStat(Stat.BaseArrowsAlwaysPierce) != 0
                || EffectStat(Stat.AlwaysPierce) != 0 || EffectStat(Stat.ArrowsAlwaysPierce) != 0
                || SkillStat(Stat.AlwaysPierce) != 0 || SkillStat(Stat.ArrowsAlwaysPierce) != 0;
            int skillPierce = SkillStat(Stat.ProjectileNumberOfTargetsToPierce);
            if (nativeEffect == MercenaryVaalBurningArrow)
                skillPierce = Math.Max(skillPierce, SkillStat(Stat.ProjectileBaseNumberOfTargetsToPierce));
            int pierce = alwaysPierce ? -1 : Math.Clamp(profile.Pierce
                + EffectStat(Stat.ProjectileNumberOfTargetsToPierce) + EffectStat(Stat.ArrowNumberOfTargetsToPierce)
                + skillPierce + SkillStat(Stat.ArrowBaseNumberOfTargetsToPierce), 0, 64);
            int fork = EffectStat(Stat.ProjectilesFork) != 0 || EffectStat(Stat.ArrowsFork) != 0 || SkillStat(Stat.ProjectilesFork) != 0
                ? Math.Clamp(1 + EffectStat(Stat.NumberOfAdditionalForksBase) + SkillStat(Stat.NumberOfAdditionalForksBase), 1, 4)
                : profile.Fork;
            // The random terrain bounce (Spectral Sawblade). The client draws the leg's end in grid cells at
            // min(per bounce, all bounces - consumed) from the two max-travel stats
            // (Agents/docs/re/projectiles/continuation-and-memory.md §9), so they are cells here as they are.
            // Only shots with the terrain-only flag and a per-bounce distance take it: the others stay as before.
            int bounceX = EffectStat(Stat.ProjectilesBounceRandomlyOnCollisionXTimes)
                + SkillStat(Stat.ProjectilesBounceRandomlyOnCollisionXTimes);
            int bounceLeg = EffectStat(Stat.ProjectilesBounceMaxTravelDistancePerBounce)
                + SkillStat(Stat.ProjectilesBounceMaxTravelDistancePerBounce);
            int bounceAll = EffectStat(Stat.ProjectilesBounceMaxTravelDistanceAllBounces)
                + SkillStat(Stat.ProjectilesBounceMaxTravelDistanceAllBounces);
            bool bounceRandomly = bounceX > 0 && bounceLeg > 0
                && EffectStat(Stat.ProjectilesBounceRandomlyTerrainOnly)
                + SkillStat(Stat.ProjectilesBounceRandomlyTerrainOnly) != 0;
            profile = profile with
            {
                Chain = Math.Clamp(EffectStat(Stat.NumberOfChains) + SkillStat(Stat.NumberOfChains), 0, 256),
                CannotChainFromEnemies = SkillStat(Stat.SkillCannotChainFromEnemies) != 0
                    || EffectStat(Stat.SkillCannotChainFromEnemies) != 0,
                TerrainChainChance = Math.Clamp(EffectStat(Stat.ProjectileChainFromTerrainChancePct)
                    + SkillStat(Stat.ProjectileChainFromTerrainChancePct), 0, 100),
                Pierce = pierce,
                Fork = fork,
                TerrainBounces = bounceRandomly ? Math.Clamp(bounceX, 0, 256) : profile.TerrainBounces,
                BounceRandomly = bounceRandomly,
                BounceMaxLegCells = bounceRandomly ? bounceLeg : 0,
                BounceMaxTotalCells = bounceRandomly ? Math.Max(0, bounceAll) : 0,
            };
        }
        if (nativeEffect == MercenaryKineticBolt)
        {
            bool forksBecomeTurns = SkillStat(Stat.KineticBoltForksApplyToZigZags) != 0;
            int turns = SkillStat(Stat.KineticWandBaseNumberOfZigZags) + (forksBecomeTurns ? profile.Fork : 0);
            System.Diagnostics.Debug.Assert(turns >= 5);
            profile = GatewayProjectileSkillProfiles.WithKineticBoltLegs(profile with
            {
                ZigZags = Math.Clamp(turns, 0, 64), CannotFork = forksBecomeTurns,
            }, sequence);
        }
        if (!profile.Lobbed && SkillStat(Stat.FixedProjectileSpread) != 0) profile = NativeVolley(profile, SkillStat);
        if (a.Effect is 6183 or 6184) profile = HydraForkArrow(profile, distance);
        string? shieldShard = projectile.Metadata switch
        {
            "Metadata/Projectiles/ChattersShieldThrow" => "Metadata/Projectiles/ChattersShieldThrowSecondary",
            "Metadata/Projectiles/BloodwingShieldThrow" => "Metadata/Projectiles/BloodwingShieldThrowSecondary",
            "Metadata/Projectiles/ShieldThrowBetrayalGrenn" => "Metadata/Projectiles/ShieldThrowSecondaryBetrayalGrenn",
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
        if (IsMercenaryKineticBlast(nativeEffect))
        {
            bool clustering = SkillStat(Stat.KineticBlastModifiersToNumberOfProjectilesInsteadApplyToNumberOfClusters) != 0;
            int boltBursts = SkillStat(Stat.ClusterBurstSpawnAmount);
            double radius = SkillArea.Radius(SkillStat(Stat.ActiveSkillBaseAreaOfEffectRadius), SkillStat, spell: false)
                * effects.AreaScaleFactor;
            double offset = SkillArea.Radius(SkillStat(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), SkillStat, spell: false)
                * effects.AreaScaleFactor;
            System.Diagnostics.Debug.Assert(boltBursts > 0 && radius > 0 && offset > 0);
            var contactArea = new ProjectileAreaRecipe(MercenaryKineticBlastStage, radius,
                Math.Clamp(boltBursts + (clustering ? count - 1 : 0), 1, 256), offset,
                DamageFactor(SkillStat(Stat.ActiveSkillAreaDamagePlusPctFinal)))
            {
                ExcludeContactTarget = true, SectorPlacement = true, RespectTerrain = true, UpdateTimer = true,
                Delay = ProjectileRuntime.Time(GatewayProjectileSkillProfiles.ClusterDelaySeconds),
                Interval = ProjectileRuntime.Time(GatewayProjectileSkillProfiles.ClusterIntervalSeconds),
                PlacementAttempts = GatewayProjectileSkillProfiles.ClusterPlacementAttempts,
                MinimumOffset = offset,
                NativePlacementRandom = GatewayProjectileSkillProfiles.KineticBlastPlacementRandom,
                IncludeTargetSize = true, RequireOpenAreaEndpoint = true,
                CentreOnContactTargetBelowSize = 5,
                ExtraCountChancePercent = SkillStat(Stat.KineticBlastPctChanceForAdditionalBlast),
            };
            profile = profile with
            {
                Count = clustering ? 1 : profile.Count,
                CannotSplit = clustering,
                CountConsumer = clustering ? ProjectileCountConsumer.ContactAreas : ProjectileCountConsumer.Primary,
                ContactAreaOnForceWall = clustering,
                ContactAreaReplacesDirectContact = false,
                ContactArea = contactArea,
                EndArea = contactArea,
                EndAreaReasons = GatewayProjectileSkillProfiles.NonContactStops,
                EndAreaOnReturnTurnaround = true,
            };
        }
        if (m.Variety?.Row is 5312 or 5313 && nativeEffect == 6655 && profile.EndArea is { } firstImpact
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
        if (mercenaryMagma && profile.Lobbed)
        {
            double radius = SkillArea.Radius(SkillArea.BaseRadius("RollingMagma", SkillStat),
                SkillStat, spell: true) * effects.AreaScaleFactor;
            profile = profile with
            {
                GroundChains = Math.Clamp(SkillStat(Stat.NumberOfChains), 0, 32),
                GroundBounceDistance = GatewayProjectileSkillProfiles.RollingMagmaBounceCells,
                EndArea = new("rolling-magma", radius, Scope: ProjectileHitScope.Emission),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing },
            };
        }
        else if (IsOrdinaryRollingMagma(m.Variety, nativeEffect))
            profile = profile with
            {
                GroundChains = Math.Clamp(SkillStat(Stat.NumberOfChains), 0, 32),
                GroundBounceDistance = GatewayProjectileSkillProfiles.RollingMagmaBounceCells,
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing },
            };
        else if (a.Effect == 5107 && profile.Lobbed)
            profile = profile with { GroundChains = Math.Clamp(SkillStat(Stat.NumberOfChains), 0, 32) };
        if (SkillStat(Stat.LightningTrapProjectilesLeaveShockingGround) != 0
            && SkillStat(Stat.BaseSkillEffectDuration) is > 0 and var groundMs
            && GroundKindOf("Lightning") is { ArtCells: > 0 } shockGround)
        {
            int shock = SkillStat(Stat.ShockedGroundBaseMagnitudeOverride) is > 0 and var magnitude ? magnitude : 15;
            var groundStats = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = shock };
            profile = LeaveGroundDuringFlight(profile, shockGround.ArtCells, at =>
                PlaceHostileGround(player, id, shockGround, groundStats, at, shockGround.ArtCells, groundMs / 1000d));
        }
        if (m.Variety?.Row == 1092 && nativeEffect == PoporoLightningOrbs
            && SkillStat(Stat.ProjectilesDropGroundLightning) != 0
            && SkillStat(Stat.BaseProjectileGroundEffectDuration) is > 0 and var trailMs
            && GroundKindOf("Lightning", SkillStat(Stat.GroundLightningArtVariation)) is { ArtCells: > 0 } trail)
        {
            const int defaultShockMagnitude = 15;
            int shock = SkillStat(Stat.ShockedGroundBaseMagnitudeOverride) is > 0 and var overrideMagnitude
                ? overrideMagnitude : defaultShockMagnitude;
            double radius = SkillArea.Radius((int)Math.Round(trail.ArtCells), SkillStat, spell: true);
            var stats = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = shock };
            var trailArea = player.Area;
            var instance = player.Instance;
            profile = LeaveGroundDuringFlight(profile with
            {
                DirectDamage = false, StopOnEnemy = false, Pierce = -1, Chain = 0, Fork = 0, Split = 0,
            }, radius, at => StagedAttack.Viewer(player, instance, trailArea) is { } viewer && MonsterPresent(viewer, id, m)
                ? PlaceHostileGround(viewer, id, trail, stats, at, radius, trailMs / 1000d) : Task.CompletedTask);
        }
        // projectiles_drop_ground_effects_on_client: the client lays those patches itself; such shots are left alone.
        // A patch is shared by the whole party, so a party's hidden copy of a shot lays none. hideVisual alone does not
        // say that: a plain weapon shot's only projectile is hidden too.
        if (!(hideVisual && a.SharedShot is ShotCopy)
            && SkillStat(Stat.ProjectilesDropGroundIce) != 0
            && SkillStat(Stat.ProjectilesDropGroundEffectsOnClient) == 0
            && SkillStat(Stat.BaseProjectileGroundEffectDuration) is > 0 and var iceMs
            && GroundKindOf("Ice", SkillStat(Stat.GroundIceArtVariation)) is { ArtCells: > 0 } chilled)
        {
            int chill = SkillStat(Stat.ChilledGroundBaseMagnitudeOverride) is > 0 and var chillOverride
                ? chillOverride : 10;
            var groundStats = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = chill };
            var iceArea = player.Area;
            var instance = player.Instance;
            // At least a cell: the patches are spaced by this, and none would drop one every projectile quantum.
            double patch = Math.Max(1, SkillArea.Radius((int)Math.Round(chilled.ArtCells), SkillStat, spell: true));
            profile = LeaveGroundDuringFlight(profile, patch, at =>
                StagedAttack.Viewer(player, instance, iceArea) is { } viewer && MonsterPresent(viewer, id, m)
                    ? PlaceHostileGround(viewer, id, chilled, groundStats, at, patch, iceMs / 1000d)
                    : Task.CompletedTask);
        }
        bool hellionSpark = m.Variety?.Row == 8552 && nativeEffect == 955;
        if (hellionSpark
            && SkillStat(Stat.ProjectilesDropGroundFire) != 0
            && SkillStat(Stat.BaseProjectileGroundEffectDuration) is > 0 and var fireMs
            && GroundKindOf("Fire", SkillStat(Stat.GroundFireArtVariation)) is { ArtCells: > 0 } fire)
        {
            int fireDamage = SkillStat(Stat.ProjectileSkillDotGroundFireAreaDamagePerMinute);
            if (fireDamage <= 0) fireDamage = SkillStat(Stat.BaseProjectileSkillDotGroundFireAreaDamagePerMinute);
            var groundStats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = fireDamage };
            if (fireDamage > 0)
                profile = LeaveGroundDuringFlight(profile, fire.ArtCells, at =>
                    CurrentGameWork && session.Active && !player.LeavingArea && player.PendingTransfer is null
                        ? PlaceHostileGround(player, id, fire, groundStats, at, fire.ArtCells, fireMs / 1000d)
                        : Task.CompletedTask);
        }
        bool pipeSpark = IsIncursionPipe(m.Variety) && nativeEffect == IncursionPipeSpark;
        if ((m.Variety?.Row == 6588 && nativeEffect == 1688 || pipeSpark)
            && SkillStat(Stat.ProjectilesDropCausticCloud) != 0
            && SkillStat(Stat.BaseProjectileGroundEffectDuration) is > 0 and var causticMs
            && SkillStat(Stat.ProjectileGroundCausticCloudRadius) is > 0 and var causticRadius
            && SkillStat(Stat.BaseProjectileGroundCausticCloudDamagePerMinute) is > 0 and var causticDamage
            && GroundKindOf("CausticCloud", SkillStat(Stat.GroundCausticArtVariation)) is { } causticTrail)
        {
            var stats = new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = causticDamage };
            profile = LeaveGroundDuringFlight(profile, causticRadius, at =>
                session.Active && MonsterPresent(player, id, m) && !m.ScriptHeld && !m.EntranceGrace
                    ? PlaceHostileGround(player, id, causticTrail, stats, at, causticRadius, causticMs / 1000d)
                    : Task.CompletedTask);
        }
        bool skeletonSpark = m.Variety?.Row == 2445 && nativeEffect == 925;
        if ((hellionSpark || pipeSpark || skeletonSpark) && SkillStat(Stat.BaseSkillEffectDuration) is > 0 and var sparkMs)
        {
            double duration = sparkMs / 1000d;
            profile = profile with
            {
                Legs = index => new SparkLegs(sequence, index, id, duration,
                    SkillStat(Stat.SparkRandomDurationPct), speed),
                LegLeash = 150,
                HideVisual = false, DirectDamage = skeletonSpark,
            };
        }
        int secondFormCritical = SkillStat(Stat.IceSpearSecondFormCriticalStrikeChancePlusPct);
        if (IsMonsterIceSpear(grantedEffect))
            profile = IceSpearForms("IceSpear", profile, SkillStat);
        if (a.Effect is int effect && SkillsFor(player).EffectId(effect) is { } effectId && effectId.Contains("TornadoShot", StringComparison.Ordinal))
            profile = MonsterTornadoShot(profile, (aim - origin).Length, SkillsFor(player).EffectStats(effect, m.Level).FirstOrDefault(s => s.Item1 == Stat.TornadoShotNumOfSecondaryProjectiles).Item2);
        if (nativeEffect is AntalieVaalBurningArrow or MercenaryVaalBurningArrow
            && SkillStat(Stat.VaalBurningArrowExplodeOnHit) != 0)
        {
            int Own(uint key) => NativeMonsterStat(skill, key);
            // Not the player's 16: these rows carry no radius stat and nothing shows the enemy's, so it stays 12.
            int basis = Own(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var listed ? listed : 12;
            double blastRadius = SkillArea.Radius(basis, Own, spell: false)
                * (effects.AreaScaleFactor > 0 ? effects.AreaScaleFactor : 1);
            System.Diagnostics.Debug.Assert(blastRadius > 0);
            profile = profile with
            {
                ContactArea = new(HostileVaalBurningArrowBlast, blastRadius)
                {
                    CentreOnContactTarget = true,
                    ExcludeContactTarget = true,
                    RequiresEnemyHit = true,
                },
                ContactAreaReplacesDirectContact = true,
            };
        }
        if (nativeEffect == MercenaryFireball)
        {
            var fireball = GatewayProjectileSkillProfiles.Resolve("Fireball", projectile.Metadata, SkillStat, speed, attack: false);
            double areaScale = effects.AreaScaleFactor;
            fireball = GatewayProjectileSkillProfiles.ScaleAreas(fireball, "Fireball", SkillStat, spell: true,
                areaMore: areaScale * areaScale);
            profile = profile with { EndArea = fireball.EndArea, EndAreaReasons = fireball.EndAreaReasons };
        }
        if (nativeEffect == MercenaryChaoticShot)
            profile = ChaoticShotProfile(profile, SkillStat, distance);
        // Mercenary follow-ups mirror the player's straight projectile skills: their range is the client's 15 m cap,
        // not the melee/spell reach their kit action uses.
        if (nativeEffect is MercenaryWildStrikeEffect or MercenaryVaalCausticArrow or ChestVaalCausticArrow
            or MercenarySoulrendEffect)
            profile = profile with { Range = SystemSettings.Default.ProjectileMaximumRangeCells };
        if (nativeEffect == MercenaryFireballImpact && SkillStat(Stat.ProjectilesFireAtGround) != 0)
        {
            int basis = SkillArea.BaseRadius("FireballAltY", SkillStat);
            double moreArea = 1 + (count - 1) * SkillStat(Stat.ActiveSkillHasSkillAreaOfEffectPlusPctFinalPerAdditionalProjectile) / 100d;
            double radius = SkillArea.Radius(basis, SkillStat, spell: true, areaMore: moreArea) * effects.AreaScaleFactor;
            profile = profile with
            {
                EndsAtAim = true,
                DirectDamage = false,
                EndArea = new("fireball-explosion", radius),
                EndAreaReasons = new HashSet<ProjectileEndReason>
                    { ProjectileEndReason.Distance, ProjectileEndReason.Terrain, ProjectileEndReason.Landing },
            };
        }
        double creepingFrostBurst = 0;
        if (nativeEffect == MercenaryCreepingFrostTrap)
        {
            creepingFrostBurst = SkillArea.Radius(SkillStat(Stat.ActiveSkillBaseAreaOfEffectRadius), SkillStat, spell: true)
                * m.Effects.AreaScaleFactor;
            profile = profile with
            {
                EndsAtAim = true, StopOnEnemy = true, Pierce = 0, Fork = 0, Chain = 0, TerrainChainChance = 0,
                EndArea = new("creeping-frost-burst", creepingFrostBurst),
            };
        }
        if (nativeEffect == MercenaryCausticArrow
            && SkillStat(Stat.CausticArrowExplodeOnHitBaseAreaOfEffectRadius) is > 0 and var impactRadius)
        {
            int AreaStat(uint key) => key == SkillArea.BaseIncreased
                ? SkillStat(key) + SkillStat(Stat.CausticArrowRadiusPlusPct) : SkillStat(key);
            var radius = SkillArea.Radius(impactRadius, AreaStat, spell: false) * effects.AreaScaleFactor;
            profile = profile with
            {
                ContactArea = new("caustic-arrow-explosion", radius)
                {
                    CentreOnContactTarget = true,
                    ExcludeContactTarget = true,
                    RequiresEnemyHit = true,
                },
                ContactAreaReplacesDirectContact = true,
            };
        }
        MonsterGroundSpec? mercenaryTrail = null;
        if (nativeEffect is MercenaryVaalCausticArrow or ChestVaalCausticArrow)
        {
            System.Diagnostics.Debug.Assert(profile.Pierce == -1);
            double range = profile.Range;
            profile = profile with { Legs = _ => new VaalCausticArrowLegs(speed, range) };
            // The box daemon's skill is projectiles_nova: its arrows leave all round.
            if (nativeEffect == ChestVaalCausticArrow) profile = profile with { SpreadRadians = Math.Tau };
            mercenaryTrail = MercenaryCausticTrail(m, SkillStat, now);
        }
        MonsterDebuffSpec? travelDebuff = null;
        if (nativeEffect == MercenarySoulrendEffect)
        {
            (profile, travelDebuff) = MercenarySoulrendTravel(profile, m, SkillStat, now);
            System.Diagnostics.Debug.Assert(profile.Pierce == -1);
        }
        DamagePacket? coneDamage = null;
        if (IsHostileIceShot(nativeEffect))
        {
            int Own(uint key) => NativeMonsterStat(skill, key);
            var ice = GatewayProjectileSkillProfiles.Resolve("IceShot", projectile.Metadata, Own, speed, attack: true, arrows: true);
            if (ice.ContactArea is { } cone)
                profile = profile with { ContactArea = cone with { RequiresEnemyHit = true,
                    Radius = cone.Radius * (effects.AreaScaleFactor > 0 ? effects.AreaScaleFactor : 1) } };
            coneDamage = MonsterModEffects.ConvertHit(a.Damage, new DamageConversion().AddSkill(DamageType.Physical,
                DamageType.Cold, 100));
            a = a with { Damage = MonsterModEffects.ConvertHit(a.Damage,
                new DamageConversion().AddSkill(DamageType.Physical,
                DamageType.Cold,
                    Own(Stat.SkillPhysicalDamagePctToConvertToCold))) };
        }
        if (nativeEffect == IncursionWaterVortex)
        {
            profile = profile with
            {
                Count = 1, DirectDamage = false, StopOnEnemy = false, Pierce = -1, Chain = 0,
                HitRule = new(ProjectileHitScope.Projectile, ProjectileRepeat.Interval, ProjectileRuntime.Time(.25)),
                Pulse = new("incursion water vortex", a.AreaRadius * effects.AreaScaleFactor, ProjectileRuntime.TickQuanta)
                    { AreaDamage = false },
            };
        }
        if (ballLightning)
        {
            bool orbiting = nativeEffect == MercenaryOrbitingBallTrap;
            profile = BallLightningPulses(orbiting ? "BallLightningAltX" : "BallLightning", profile, SkillStat);
            int radius = SkillStat(Stat.ActiveSkillBaseAreaOfEffectRadius);
            if (nativeEffect == 2489) // IncaBossBallLightning has its own duration and +22% radius, no base.
            {
                if (radius == 0) radius = 20; // [ESTIMATE] BallLightning, GrantedEffectStatSets 2469.
                profile = profile with { Range = speed * SkillStat(Stat.BaseSkillEffectDuration) / 1000d };
            }
            if (profile.Pulse is { } pulse)
                profile = profile with { Pulse = pulse with
                    { Radius = SkillArea.Radius(radius, SkillStat, spell: true) * effects.AreaScaleFactor } };
        }
        if (toruulThrow || spectralTrap)
        {
            double deceleration = toruulThrow
                ? ToruulDeceleration(SkillStat(Stat.SpectralThrowDecelerationOverride))
                : Math.Max(.01, 1 + SkillStat(Stat.SpectralThrowProjectileDecelerationPlusPct) / 100d);
            int repeatMs = SkillStat(Stat.SpectralThrowForgetHitListTimeOverride);
            System.Diagnostics.Debug.Assert(!spectralTrap || repeatMs > 0);
            profile = profile with
            {
                Legs = _ => new SpectralThrowLegs(speed, deceleration, returnAtWall: true),
                LegLeash = SpectralThrowLegs.Leash(speed, deceleration),
                Pierce = -1,
                Returns = true,
                ReturnSpeedMultiplier = SpectralThrowLegs.ReturnSpeedMultiplier,
                ReturnOvershoot = spectralTrap ? 0 : profile.ReturnOvershoot,
                HitRule = spectralTrap && repeatMs > 0
                    ? new(ProjectileHitScope.Emission, ProjectileRepeat.Window, ProjectileRuntime.Time(repeatMs / 1000d))
                    : new(ProjectileHitScope.Projectile),
            };
        }
        if (nativeEffect is MercenarySpectralHelix or MercenarySpectralHelixTrap)
        {
            int rotations = SkillStat(Stat.SpectralHelixRotationsPct);
            System.Diagnostics.Debug.Assert(rotations > 0 && SkillStat(Stat.SpectralSpiralWeaponBaseNumberOfBounces) > 0);
            profile = SpectralHelixFlight(SpectralHelixProfile(profile, SkillStat), rotations, winding: -1);
            origin = new(Math.Round(origin.X), Math.Round(origin.Y));
            nativeTargets = null;
        }
        MonsterAttack? walkerImpact = null;
        if (m.Variety is { Row: 10658 } walker && a.Effect == PitWalkerDeathMortar
            && ClientTables.TableOrNull("GeometryAttack")?.Row(1319) is { } walkerGeometry)
        {
            walkerImpact = BossKits.TriggeredHit(player, m, walker, PitWalkerDeathImpact, a.SkillId);
            profile = profile with
            {
                Count = 1, EndArea = new("Abyssal Walker death impact", walkerGeometry.Int("__col6") * effects.AreaScaleFactor),
            };
        }
        bool venomGyre = nativeEffect == MercenaryVenomGyre;
        if (venomGyre)
            profile = profile with
            {
                Returns = SkillStat(Stat.ProjectilesReturn) != 0,
                PierceAllOnReturn = SkillStat(Stat.ReturningProjectilesAlwaysPierce) != 0,
                ReturnOvershoot = 0,
            };
        if (pitSpear)
            profile = profile with { DirectDamage = true, LobbedEnemyContacts = true, StopOnEnemy = true, EndArea = null };
        if (fungoidImpact is { AreaRadius: > 0 })
            profile = profile with
            {
                DirectDamage = true, LobbedEnemyContacts = true, StopOnEnemy = true,
                EndArea = new("Fungoid artillery impact", fungoidImpact.AreaRadius * effects.AreaScaleFactor)
                    { ReplacesDirectContact = true },
                EndAreaReasons = new HashSet<ProjectileEndReason>
                {
                    ProjectileEndReason.Enemy, ProjectileEndReason.Distance, ProjectileEndReason.Terrain, ProjectileEndReason.Landing,
                },
            };
        if (nativeTargets is not null || OrdinaryRangedAttack.IsWeaponShot(SkillsFor(player), a, projectile))
            profile = profile with { ContactCells = SkillsFor(player).ProjectileContactCells(projectile.Metadata) };
        if (m.Variety is { } templar && IsLegionDeceleratingShield(templar, nativeEffect))
            profile = LegionShieldFragmentProfile(player, m, templar, a, profile, nativeEffect);
        MonsterAttack? rocBurst = null;
        if (nativeEffect == RocDeceleratingShot && m.Variety is { } roc)
            (profile, rocBurst) = RocDeceleratingProfile(player, m, roc, a, profile);
        MonsterAttack? expeditionOrbBurst = null;
        if (m.Variety?.Row == 9290 && nativeEffect == ExpeditionOrb)
            (profile, expeditionOrbBurst) = ExpeditionOrbLanding(player, m, a, profile, (target - origin).Length);
        MonsterAttack? grenadeHit = null;
        string? grenadeArt = null;
        if (nativeEffect == HayoxiGrenade)
            (profile, grenadeHit, grenadeArt) = HayoxiGrenadeLanding(player, m, a, profile);
        bool defiledSaw = DefiledExtractorSawblade.Handles(m.Variety, a.Effect);
        if (defiledSaw) profile = DefiledExtractorSawblade.Flight(profile);
        bool scoutSnipe = ScoutQuicksand.Handles(m, a.Effect);
        if (scoutSnipe)
            profile = profile with { Range = Math.Max(.5, (target - origin).Length), Pierce = -1, StopOnEnemy = false };
        bool expeditionSnipe = m.Variety?.Row == 9276 && nativeEffect == ExpeditionSnipe;
        if (expeditionSnipe)
            profile = profile with
            {
                Count = 1, Range = Math.Max(.5, (target - origin).Length),
                Pierce = 0, StopOnEnemy = true, Chain = 0, HideVisual = false,
            };
        bool rocMarker = m.Variety?.Row == 7750 && a.Effect == RocMortarMarker.Arrow;
        if (rocMarker)
            profile = profile with { DirectDamage = false, EndArea = null, HideVisual = false };
        a = grenadeHit ?? rocBurst ?? expeditionOrbBurst ?? a;
        var projectileArea = player.Area;
        var owner = session.ActorKey(id, m);
        double flightCells = projectile.Lobbed ? landing : (aim - origin).Length;
        var presentation = MonsterProjectilePresentation(SkillsFor(player).Clips(projectile.Metadata), flightCells / profile.Speed);
        if (release?.Point is { } launch) presentation = (presentation ?? new ProjectilePresentation()) with { LaunchHeight = launch.HeightSteps };
        if ((grenadeArt ?? projectile.LandingArt) is { } landingArt)
            presentation = (presentation ?? new ProjectilePresentation()) with
            {
                EventEffect = value => value.Kind == ProjectileEventKind.Area ? landingArt : null,
                EffectAnimatedFlags = 8,
                EffectLifetime = ProjectileRuntime.Time(1.4),
            };
        if (logRelease) Console.WriteLine($"[gateway] {session.Player.Connection.Remote} monster 0x{id:x} ({m.Label}) releases {projectile.Metadata} from {origin}"
            + $" ({ahead:0.0} cells toward the aim, {(release?.Point is { } up ? up.HeightSteps.ToString() : "default")} steps up"
            + $"{(release is null ? "" : $", clip {release.Clip} at {release.Fraction:0.000} of the attack{(release.FacesAway ? ", facing away" : "")}")})"
            + $" aim={aim}{(projectile.Lobbed ? $" lands at {target} ({landing:0.0} cells)" : "")}");
        if (forks > 0)
            profile = MortarForks(profile, forks, from, projectile.MinimumRange, mortarForkSpread, mortarDistance, sequence, id);
        var chaoticBurst = nativeEffect == MercenaryChaoticShot && m.Variety is { } archer
            ? ChaoticBurst(player, projectileArea, id, m, archer, a.SkillId, sequence, a.PoisonChance, a.SharedShot)
            : null;
        var use = new ProjectileUse(profile, owner, owner, 2, origin, target)
            { ProjectileTargets = nativeTargets, ReturnAnchor = toruulThrow || venomGyre ? owner : null,
                ReturnPoint = spectralTrap ? origin : null,
                TargetPierce = target => target.Id == player.Id && PlayerStat(player, Stat.ProjectilesAlwaysPierceYou) != 0,
                Payload = new HostileProjectileOffense(id, m, fungoidImpact ?? walkerImpact ?? a, action, $"{m.Label} {projectile.Metadata}")
                    { Presentation = presentation, Sequence = sequence, AreaDamage = coneDamage, CausticTrail = mercenaryTrail, TravelDebuff = travelDebuff,
                        OnStop = rocMarker
                            ? stop => RocMortarMarker.Land(player, projectileArea, id, m, stop, origin) : null,
                        LightningArrowTargets = IsMercenaryLightningArrow(nativeEffect)
                            ? SkillStat(Stat.LightningArrowMaximumNumberOfExtraTargets) : 0,
                        LightningArrowRadius = IsMercenaryLightningArrow(nativeEffect)
                            ? SkillArea.Radius(SkillStat(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var nativeLightningRadius ? nativeLightningRadius : 18,
                                SkillStat, spell: false) * effects.AreaScaleFactor : 0,
                        MinionDamageFactor = Math.Max(0, 1 + SkillStat(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d),
                        CloseRangePenaltyPct = Math.Clamp(SkillStat(Stat.MonsterReversePointBlankDamageMinusPctAtMinimumRange)
                            + effects[Stat.MonsterReversePointBlankDamageMinusPctAtMinimumRange], 0, 100),
                        ProjectileDamagePct = effects[Stat.ProjectileDamagePlusPct],
                        PointBlank = !a.Spell && !a.Secondary && effects[Stat.KeystonePointBlank] != 0,
                        LancingSteelHits = steelHits,
                        SecondFormCriticalIncreasePct = secondFormCritical,
                        RemainingChainDamagePercent = SkillStat(Stat.CobraLashHitAndAilmentDamagePlusPctFinalForEachRemainingChain),
                        HostileVenomGyre = venomGyre
                            ? HostileVenomGyreCapture.From(player, nativeEffect, SkillStat, key => effects[key])
                            : null,
                        OnEnd = chaoticBurst is not null ? chaoticBurst : defiledSaw ? at => DefiledExtractorSawblade.Land(player, projectileArea, id, m, a, at)
                            : SanctusShatterShield.Handles(m, a.Effect)
                                ? at => SanctusShatterShield.Land(player, projectileArea, id, m, at)
                            : scoutSnipe ? at => ScoutQuicksand.Land(player, projectileArea, id, m, at,
                                ((int)Math.Round(target.X), (int)Math.Round(target.Y)))
                            : expeditionSnipe ? at => LandExpeditionSnipe(player, projectileArea, id, m, at)
                            : rocMarker ? null
                            : pitSpear ? at => ReferenceEquals(player.Area, projectileArea)
                                ? StrikePitStriderBolt(player, id, m, at) : Task.CompletedTask
                            : pipeSpark ? at => session.Active && MonsterPresent(player, id, m)
                                ? LeaveSkillGround(player, id, a, at) : Task.CompletedTask
                            : a.Effect == 5572 && a.Summon is { } orb ? at => MonsterSummon(player, id, m, orb, at)
                            : a.Effect == BossSummons.IntiBloodProjectile && BossSummons.IntiVassal() is { } vassal
                                ? IntiBloodLanding(session, projectileArea, id, m, vassal, profile, origin, target)
                            : nativeEffect == MercenaryCreepingFrostTrap
                                ? at =>
                                {
                                    // The destroying connection can leave while the burst still belongs to the area.
                                    if (player.Instance is { } instance && StagedAttack.Viewer(player, instance, projectileArea) is { } viewer)
                                        return MercenaryCreepingFrostImpact(viewer, projectileArea, id, m, a, sequence, SkillStat,
                                            creepingFrostBurst, at);
                                    return ReferenceEquals(player.Area, projectileArea)
                                        ? MercenaryCreepingFrostImpact(player, projectileArea, id, m, a, sequence, SkillStat,
                                            creepingFrostBurst, at)
                                        : Task.CompletedTask;
                                }
                                : a.Ground is null ? null : at => LeaveSkillGround(player, id, a, at) } };
        if (nativeEffect != MercenaryVaalLightningArrow) return use;
        int redirects = SkillStat(Stat.VaalLightningArrowNumberOfRedirects);
        bool replaceForkAndChain = SkillStat(Stat.VaalLightningArrowForkAndChainModifiersApplyToNumberOfRedirects) != 0;
        System.Diagnostics.Debug.Assert(redirects == 9 && profile.Count >= 5 && profile.Pierce == -1);
        var volley = use with
        {
            Profile = profile with
            {
                ZigZags = Math.Clamp(redirects + (replaceForkAndChain ? profile.Fork + profile.Chain : 0), 0, 64),
                CannotFork = replaceForkAndChain,
                CannotChain = replaceForkAndChain,
                CannotSplit = SkillStat(Stat.ProjectilesCannotSplit) != 0,
            },
            Sequence = sequence,
            ProjectileTargets = null,
            CanEmit = () => MonsterActionCurrent(player, id, m, action),
        };
        double attackRemaining = m.BusyUntil - AreaTime(player);
        return PrepareVaalLightningArrow(volley, attackRemaining > 0 ? attackRemaining : a.Seconds,
            SkillStat(Stat.ProjectileRandomAngleBasedOnDistanceToTargetLocationPct));
    }

    // Inti's blood balls leave one Vassal each where they end. A flight belongs to its target's connection, which drops
    // it without an end when that player leaves, so the area's clock waits it out too and then lands what is still in
    // the air at the end of its line. Every end reported leaves one (a forked ball's two too, the Vassal limit caps
    // them). balls drops by one per end and bounds what the watch lands, so a fork can only make it land fewer.
    static Func<(int X, int Y), Task> IntiBloodLanding(ProjectileSession session, GameArea area, uint id,
        SpawnedMonster m, SkillCatalog.MonsterSummonInfo vassal, ProjectileProfile profile, ProjectileVector origin,
        ProjectileVector aim)
    {
        var player = session.Player;
        var instance = player.Instance;
        int balls = profile.Count;
        var end = origin + (aim - origin).Unit * profile.Range;
        if (session.TraceTerrain(origin, end) is { } wall)
            end = wall.StopPosition ?? origin + (end - origin) * wall.Fraction;
        var planned = ((int)Math.Round(end.X), (int)Math.Round(end.Y));
        Task Spawn((int X, int Y) at)
        {
            // The thrower's target can leave while the ball still belongs to the area.
            var viewer = instance is not null ? StagedAttack.Viewer(player, instance, area)
                : ReferenceEquals(player.Area, area) ? player : null;
            return viewer is null ? Task.CompletedTask : MonsterSummon(viewer, id, m, vassal,
                BossSummons.IntiVassalSpot(viewer, vassal.Variety, origin, at), onSpawn: null, exactAim: true);
        }
        Func<(int X, int Y), Task> land = at =>
        {
            Interlocked.Decrement(ref balls);
            return Spawn(at);
        };
        bool Flying()
        {
            lock (LevelUpdatesFor(player).Gate)
                return session.Runtime.Projectiles.Any(p => p.Use.Payload is HostileProjectileOffense shot
                    && ReferenceEquals(shot.OnEnd, land));
        }
        // A pause, a chain or a fork keeps a ball up past its line's time. The watch still ends after a minute of
        // quarter-second looks, so a flight that never reports cannot keep it: past that, leaving only costs a Vassal.
        int looks = 240;
        void Await(double seconds) => MonsterAreaAfter(player, area, seconds, async () =>
        {
            if (Volatile.Read(ref balls) <= 0) return;
            // A connection still here reports the ends itself, so this only watches for it going while a ball is up.
            if (session.Active)
            {
                if (player.Paused || looks-- > 0 && Flying()) Await(.25);
                return;
            }
            for (int rest = Interlocked.Exchange(ref balls, 0); rest > 0; rest--) await Spawn(planned);
        });
        Await((end - origin).Length / profile.Speed + .25);
        return land;
    }

    static readonly HashSet<ProjectileEndReason> ImpactReasons =
        [ProjectileEndReason.Enemy, ProjectileEndReason.Terrain, ProjectileEndReason.Distance, ProjectileEndReason.Lifetime];

    static bool StagedMortar(SpawnedMonster monster, MonsterAttack attack) =>
        IsOrdinaryMoltenStrike(monster.Variety, attack.Effect) || IsOrdinaryRollingMagma(monster.Variety, attack.Effect)
        || attack.Effect is MercenaryFireballImpact or HayoxiBlast or HayoxiChildBlast or MonsterCombos.AtmohuaFirestorm
        || (monster.Variety?.Row, attack.Effect) is (9290, ExpeditionOrbBurst) or (8543, 4514) or (8546, 11204) or (7723, 10688)
            or (10665, FungoidImpact) or (10658, PitWalkerDeathImpact)
            or (7696, 4480) or (7699, ValakoMoltenArrows.Rain) or (7750, RocMortarMarker.Mortar)
        || SanctusShatterShield.Handles(monster, attack.Effect)
        || AhuatotliBloodMeteors(monster.Variety, attack.Effect);

    static bool StagedShot(SpawnedMonster monster, MonsterAttack attack) =>
        attack.Effect is LightningReprisal or MercenaryShatteringSteel || IsSandwornFrostBlades(monster.Variety, attack.Effect)
        || (monster.Variety?.Row, attack.Effect) is (6050, ErebixCurtain.Payload) or (6688, SiloGasMortar)
            or (4316, 4800) or (4184, 4802 or 4803)
        || monster.Variety?.Row == 7723 && (LioneyeRetractArrows.IsSnipe(attack.Effect)
            || LioneyeRetractArrows.Handles(monster.Variety, attack.Effect))
        || (monster.Variety?.Row, attack.Effect) is (6534, 1689 or 1691 or 1692) or (6588, 1688)
            or (7969, 1856) or (10461, BreachDemonFireball) or (10470, BreachSpikerProjectile)
            or (10667, PitStriderSpear) or (9276, ExpeditionSnipe) or (>= 7750 and <= 7752, RocDeceleratingBurst)
            or (7780, 8890 or 1838) or (7783, 1839)
        || attack.Effect == IncursionWaterVortex || DefiledExtractorSawblade.Handles(monster.Variety, attack.Effect)
        || ScoutQuicksand.Handles(monster, attack.Effect)
        || SpiralShot(attack)
        || BestiaryFireSpray.Handles(monster.Variety, attack.Effect)
        || SanctusShatterShield.Handles(monster, attack.Effect);

    // Spiral shots are StagedShot for the mirroring and the pause and immunity test:
    // once fired they fly and hit even if the caster has died.
    static bool SpiralShot(MonsterAttack attack) =>
        attack.Effect is IgnaVaalFireball or IncaMinionProjectileSpiral or IncaMinionProjectileSpiral2;

    static bool StagedSourcePresent(Player player, HostileProjectileOffense shot) =>
        shot.Monster.Variety?.Row == 10658 && shot.Attack.Effect == PitWalkerDeathImpact
            ? PitWalkerCorpsePresent(player, shot.MonsterId, shot.Monster)
            : MonsterPresent(player, shot.MonsterId, shot.Monster) && !StagedAttack.HeldGeneral(shot.Monster)
                && !shot.Monster.ScriptHeld && !shot.Monster.EntranceGrace;

    // Each connection simulates its own player. Mirror a piercing arrow without
    // drawing it twice. For mortars use the actual area event, so a late arrival
    // can be hit and the same projectile modifiers apply to each player.
    static void ShareStagedProjectile(ProjectileSession source, ProjectileUse use, HostileProjectileOffense shot,
        ProjectileEvent? landing = null)
    {
        var player = source.Player;
        if (player.Instance is not { } instance || instance.PlayersSnapshot.Length < 2) return;
        long at = landing?.At ?? source.Runtime.Now;
        foreach (var peer in instance.PlayersSnapshot)
        {
            if (peer == player || !StagedAttack.Eligible(peer, instance) || peer.PlayerUpdatesState is not PlayerUpdatesState updates)
                continue;
            InArea(peer, _area => _ = AsPlayer(peer, updates, () =>
            {
                bool Current() => StagedAttack.Eligible(peer, instance)
                    && (SpiralShot(shot.Attack) || StagedSourcePresent(peer, shot));
                if (!Current()) return Task.CompletedTask;
                var other = ProjectilesFor(peer);
                var mirror = CopyFor(shot, peer);
                other.ScheduleContact(at, Current, () =>
                {
                    if (landing is not null)
                    {
                        foreach (var actor in other.ActorsNear(landing.Position, landing.Radius + 2, at))
                            if (actor.Team != use.Team && (actor.Position(at) - landing.Position).Length <= landing.Radius + actor.Radius)
                                HostileHit(other, new(landing.Projectile, actor.Key, at, landing.Stage!, landing.Position)
                                    { IsArea = true }, mirror);
                        return;
                    }
                    var key = other.ActorKey(shot.MonsterId, shot.Monster);
                    other.Runtime.Release(use with
                    {
                        Owner = key, Emitter = key,
                        TargetPierce = target => target.Id == peer.Id && PlayerStat(peer, Stat.ProjectilesAlwaysPierceYou) != 0,
                        // The visible flight alone owns ground placement and the spear's shared bolt.
                        Profile = use.Profile with
                        {
                            HideVisual = true, TravelEmission = null,
                            EndEmission = use.Profile.EndEmission is { } emission
                                ? emission with { Child = emission.Child with { HideVisual = true } } : null,
                        },
                        Payload = mirror with { Presentation = null, OnEnd = null },
                    });
                });
                return Task.CompletedTask;
            }));
        }
    }

    static ProjectileProfile LeaveGroundDuringFlight(ProjectileProfile profile, double spacing, Func<(int X, int Y), Task> place)
    {
        var marker = new ProjectileProfile(profile.Id) { HideVisual = true, DirectDamage = false, Speed = 1, Range = .01 };
        return profile with
        {
            TravelEmission = new(marker, Interval: Math.Max(1, ProjectileRuntime.Time(spacing / profile.Speed)))
            {
                ChildPayload = parent => parent is HostileProjectileOffense shot ? shot with { OnEnd = place } : parent,
            },
        };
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
        // A straight shot can carry a terminal blast. The area replaces the
        // direct hit instead of striking the initial victim twice.
        EndArea = projectile.Lobbed ? new ProjectileAreaRecipe("monster mortar", projectile.AreaRadius > 0 ? projectile.AreaRadius : MonsterMortarRadius())
            : projectile is { AreaRadius: > 0, LandingArt: not null } ? new("monster impact", projectile.AreaRadius) : null,
        EndAreaReasons = projectile.Lobbed
            ? new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain }
            : projectile is { AreaRadius: > 0, LandingArt: not null } ? ImpactReasons : null,
        HideVisual = projectile.Variation > 0 || projectile.SpellMortarRow > 0,
    };

    /// <summary>A monster's Tornado Shot (ExileTornadoShot): each arrow pierces to the aimed cell and bursts there into
    /// tornado_shot_num_of_secondary_projectiles secondary arrows around it, as the player's does
    /// (GatewayProjectileSkillProfiles.TornadoShotChildren). A monster's action draws none of its arrows, so these are
    /// the server's objects: before, its two arrows flew on past the aim and never split.</summary>
    public static ProjectileProfile MonsterTornadoShot(ProjectileProfile arrow, double toAim, int secondaryCount)
    {
        int secondary = secondaryCount > 0 ? Math.Min(secondaryCount, 16) : 3;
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
            ImpactLifetime = Math.Max(existing.ImpactLifetime, clipPresentation.ImpactLifetime),
        };
    }

    // The release at the attack's contact: the flight owns contact and damage (HostileHit).
    // The AI action must still be current when the runtime releases it.
    /// <summary>A monster skill's shot that no longer belongs to the monster's own action (a trap's, set off): released now
    /// from <paramref name="origin"/> toward the player while <paramref name="still"/> holds; its flight then lands the
    /// monster's hit as any of its shots does.</summary>
    public static void LaunchDetachedMonsterProjectile(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, SkillCatalog.MonsterProjectileInfo projectile, (int X, int Y) origin,
        Func<bool> still, ushort sequence) =>
        LaunchDetachedMonsterProjectile(player, id, m, a, projectile, origin, still, sequence, 0);

    internal static void LaunchDetachedMonsterProjectile(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, SkillCatalog.MonsterProjectileInfo projectile, (int X, int Y) origin,
        Func<bool> still, ushort sequence, double delay, (int X, int Y)? orderedAim = null) =>
        LaunchDetachedMonsterProjectile(
            player, id, m, a, projectile, origin, still, sequence, delay, orderedAim, null);

    internal static void LaunchDetachedMonsterProjectile(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, SkillCatalog.MonsterProjectileInfo projectile,
        (int X, int Y) origin, Func<bool> still, ushort sequence, double delay, (int X, int Y)? orderedAim,
        PartyShot? party)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        int action = m.ActionGeneration;
        session.Schedule(session.Runtime.Now + ProjectileRuntime.Time(delay), () => still() && player.PlayerLife > 0 && !InGracePeriod(player),
            () => MonsterProjectileUse(session, id, m, party?.For(a, player) ?? a, projectile, action,
                orderedAim: orderedAim,
                sequence: sequence, releasedFrom: origin));
    }

    static (double Angle, double Speed) RollSpear(Player player)
    {
        var random = AreaRng(player);
        return (random.NextDouble() - .5, random.NextDouble() * 2 - 1);
    }

    // Each projectile session tests its own player. All sessions use the cast's aim and only one draws the volley.
    internal static void ReleaseSharedVolley(Player target, uint actor, SpawnedMonster source, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, (int X, int Y) aim, ushort sequence, double? releaseAt = null)
    {
        // One spread and speed roll per spear keeps party collision on the visible trajectory.
        (double Angle, double Speed)? roll = attack.Effect == BossMoves.GreustSpearBarrageEffect ? RollSpear(target) : null;
        var from = source.Walk.Position(AreaTime(target));
        int? steelSpent = null;
        ProjectileOffense.LancingSteelHitSeries? steelHits = null;
        if ((attack.Effect ?? attack.ReleaseEffect) == MercenaryLancingSteel)
        {
            var stats = NativeMonsterSkillStats(SkillsFor(target), MercenaryLancingSteel, source.Level);
            steelSpent = SpendMercenarySteel(target.Area, actor, source, NativeMonsterStat(stats, Stat.SteelAmmoConsumedPerUse));
            steelHits = new(DamageFactor(NativeMonsterStat(stats, Stat.LancingSteelDamagePlusPctFinalAfterFirstHitOnTarget)));
        }
        var party = new PartyShot();
        LaunchPartyMonsterProjectile(target, actor, source, attack, shot, action, aim, releaseAt, sequence,
            sharedRoll: roll, party: party,
            lancingSteelSpent: steelSpent, lancingSteelHits: steelHits is null ? null : new(steelHits.RepeatMultiplier));
        foreach (var peer in target.Instance.PlayersExcept(target.Id))
        {
            if (!ReferenceEquals(peer.Instance, target.Instance) || peer.PlayerLife == 0 ||
                !InWakeZone(from, peer.Walk.Position(AreaTime(peer)))) continue;
            LaunchPartyMonsterProjectile(peer, actor, source, attack, shot, action, aim, releaseAt, sequence,
                hideVisual: true, sharedRoll: roll, party: party,
                lancingSteelSpent: steelSpent, lancingSteelHits: steelHits is null ? null : new(steelHits.RepeatMultiplier));
        }
    }

    // The target's session may retire between contacts, also when another joined after the cast: the area's clock holds
    // each release and binds it to a live view of the original area, preserving aim and sequence.
    static void ScheduleStagedShot(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, (int X, int Y) aim, double due, ushort sequence,
        (int X, int Y)? releasedFrom = null)
    {
        var area = player.Area;
        var instance = player.Instance;
        monster.SharedActionGeneration = action;
        StagedAttack.After(player, Math.Max(0, due - AreaTime(player)), () =>
        {
            if (HeldReleaseViewer(player, instance, area,
                    peer => MonsterActionCurrent(peer, id, monster, action)) is { } viewer)
                LaunchMonsterProjectile(viewer, id, monster, attack, shot, action, aim, due, sequence, releasedFrom: releasedFrom);
            return Task.CompletedTask;
        });
    }

    public static void LaunchMonsterProjectile(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, SkillCatalog.MonsterProjectileInfo projectile, int action,
        (int X, int Y)? orderedAim = null, double? releaseAt = null, ushort sequence = MonsterActionSequence,
        bool turn = false, (int X, int Y)? releasedFrom = null, bool hideVisual = false,
        (double Angle, double Speed)? sharedRoll = null,
        int? lancingSteelSpent = null, ProjectileOffense.LancingSteelHitSeries? lancingSteelHits = null) =>
        LaunchPartyMonsterProjectile(player, id, m, a, projectile, action, orderedAim, releaseAt, sequence, turn,
            releasedFrom, hideVisual, sharedRoll, lancingSteelSpent, lancingSteelHits);

    /// <summary>LaunchMonsterProjectile for one player's copy of a shot the whole party gets (PartyShot).</summary>
    internal static void LaunchPartyMonsterProjectile(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, SkillCatalog.MonsterProjectileInfo projectile, int action,
        (int X, int Y)? orderedAim = null, double? releaseAt = null, ushort sequence = MonsterActionSequence,
        bool turn = false, (int X, int Y)? releasedFrom = null, bool hideVisual = false,
        (double Angle, double Speed)? sharedRoll = null,
        int? lancingSteelSpent = null, ProjectileOffense.LancingSteelHitSeries? lancingSteelHits = null,
        PartyShot? party = null)
    {
        if (a.Effect == ArchitectProjectiles.Nova && releaseAt is null && !hideVisual)
        {
            ArchitectProjectiles.Launch(player, id, m, a, projectile, action,
                orderedAim ?? player.Walk.Position(AreaTime(player)), sequence, releasedFrom);
            return;
        }
        var session = ProjectilesFor(player);
        session.Advance();
        int backlash = 0;
        bool forbiddenRite = a.Effect == MercenaryForbiddenRiteTotem && m.SummonerId is not null;
        session.Schedule(releaseAt is { } at ? ProjectileRuntime.Time(at) : session.Runtime.Now,
            () => MonsterActionCurrent(player, id, m, action) && !InGracePeriod(player),
            () =>
            {
                var shot = party?.For(a, player) ?? a;
                if (forbiddenRite)
                {
                    var cast = CaptureMercenaryForbiddenRite(player, m);
                    shot = shot with
                    {
                        Damage = shot.Damage.Add(DamageType.Chaos, new(cast.AddedChaos, cast.AddedChaos))
                    };
                    backlash = cast.Backlash;
                }
                var use = MonsterProjectileUse(session, id, m, shot, projectile, action, orderedAim: orderedAim, sequence: sequence,
                    turn: turn, releasedFrom: releasedFrom, hideVisual: hideVisual, sharedRoll: sharedRoll,
                    lancingSteelSpent: lancingSteelSpent, lancingSteelHits: lancingSteelHits);
                if (a.Effect is (MercenaryVaalIceShot or MercenaryIceShot) && m.SummonerId is null)
                {
                    var aim = ((int)Math.Round(use.Aim.X), (int)Math.Round(use.Aim.Y));
                    OnMercenaryIceShotRelease(session, id, m, a, projectile, aim);
                }
                return use;
            }, forbiddenRite ? () => ApplyMercenaryForbiddenRiteBacklash(session, id, m, backlash) : null);
        if (m.Variety?.Row == 7750 && a.Effect == RocMortarMarker.Mortar)
            RocMortarMarker.Release(player, id, m, a, action, orderedAim,
                releaseAt ?? session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond,
                sequence, releasedFrom);
    }

    /// <summary>A volley released one shot at a time, as a sweep: each of <paramref name="shots"/> leaves
    /// <c>Delay</c> seconds from now, <c>Turn</c> radians off the line to <paramref name="aim"/> (a boss turning its head
    /// across its volley), one projectile each; the first shot's use is the template of the others (as the fireball
    /// spiral's).</summary>
    internal static void LaunchMonsterProjectileSweep(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo projectile, int action, (int X, int Y) aim, ushort sequence,
        IReadOnlyList<(double Delay, double Turn)> shots) =>
        LaunchMonsterProjectileSweep(
            player, id, monster, attack, projectile, action, aim, sequence, shots, null);

    internal static void LaunchMonsterProjectileSweep(Player player, uint id, SpawnedMonster monster,
        MonsterAttack attack, SkillCatalog.MonsterProjectileInfo projectile, int action, (int X, int Y) aim,
        ushort sequence, IReadOnlyList<(double Delay, double Turn)> shots, PartyShot? party)
    {
        var session = ProjectilesFor(player);
        if (!session.Active || shots.Count == 0) return;
        session.Advance();
        long start = session.Runtime.Now;
        ProjectileUse? captured = null;
        foreach (var (delay, turn) in shots)
            session.Schedule(start + ProjectileRuntime.Time(delay),
                () => session.Active && MonsterPresent(player, id, monster) && monster.Hostile && !monster.Dead
                    && player.PlayerLife > 0 && !InGracePeriod(player),
                () =>
                {
                    if (captured is null)
                    {
                        var use = MonsterProjectileUse(session, id, monster, party?.For(attack, player) ?? attack,
                            projectile, action, orderedAim: aim,
                            sequence: sequence, releasedFrom: monster.Walk.Position(AreaTime(player)));
                        captured = use with { ProjectileTargets = null,
                            Profile = use.Profile with { Count = 1, SpreadRadians = 0, HideVisual = false } };
                    }
                    var line = captured.Aim - captured.Origin;
                    var direction = (line.Length > 0 ? line.Unit : new ProjectileVector(1, 0)).Rotate(turn);
                    return captured with { Aim = captured.Origin + direction * captured.Profile.Range };
                });
    }

    static void LaunchMonsterFireballSpiral(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo fireball, int action, (int X, int Y) aim, ushort sequence)
    {
        // The spiral's stats come from its own effect row (Igna's Vaal fireball, the Fragment bosses' and the
        // Archaic Construct's spirals).
        var stats = NativeMonsterSkillStats(SkillsFor(player), attack.Effect ?? IgnaVaalFireball, monster.Level);
        int basis = NativeMonsterStat(stats, Stat.BaseNumberOfProjectilesInSpiralNova);
        int span = NativeMonsterStat(stats, Stat.ProjectileSpiralNovaTimeMs);
        double sweep = NativeMonsterStat(stats, Stat.ProjectileSpiralNovaAngle) * Math.PI / 180;
        double startAngle = NativeMonsterStat(stats, Stat.ProjectileSpiralNovaStartingAngleOffset) * Math.PI / 180;
        var session = ProjectilesFor(player);
        if (!session.Active || basis < 2 || span <= 0) return;
        // A monster's additional projectiles join the spiral's total: the client counts the spiral's shots after the
        // first as additional projectiles too (Agents/docs/re/projectiles/count-stat-inputs.md §2).
        int count = MonsterVolleyCount(monster, basis + fireball.Count - 1, stats);
        // As the other spirals (SoulrendSpiral, ReleaseVaalSpectralThrow): added projectiles keep the base angle step,
        // the duration scales with the final count, and it is spread over the gaps between the shots.
        double step = sweep / (basis - 1);
        double duration = span / 1000d * count / basis;
        // Chosen here: every shot keeps the first shot's origin and aim, even if the monster has moved on since,
        // and every spiral ends with its caster's death. The tables say the latter for 1242 and 1245
        // (projectile_spiral_end_on_death), not for Igna's 3368.
        (int X, int Y)? origin = null; // set by the first shot that leaves
        ProjectileUse? captured = null;
        ProjectileSession? capturedBy = null;
        ProjectileUse Shot(ProjectileSession by, double turn)
        {
            if (captured is null || capturedBy != by)
            {
                origin ??= monster.Walk.Position(AreaTime(by.Player));
                var use = MonsterProjectileUse(by, id, monster, attack, fireball, action, orderedAim: aim,
                    sequence: sequence, releasedFrom: origin);
                captured = use with { ProjectileTargets = null,
                    Profile = use.Profile with { Count = 1, SpreadRadians = 0, HideVisual = false } };
                capturedBy = by;
            }
            var line = captured.Aim - captured.Origin;
            var direction = (line.Length > 0 ? line.Unit : new ProjectileVector(1, 0)).Rotate(turn);
            return captured with { Aim = captured.Origin + direction * captured.Profile.Range };
        }
        bool Holds(Player viewer) => MonsterPresent(viewer, id, monster) && monster.Hostile
            && (origin is not null || MonsterActionCurrent(viewer, id, monster, action));
        double Delay(int index) => index * duration / Math.Max(1, count - 1);

        // The first shot leaves at once. The area's clock holds each later one and picks who takes it when it is due:
        // one who joins after the first shot gets the rest when the target leaves.
        var area = player.Area;
        var instance = player.Instance;
        monster.SharedActionGeneration = action;
        void Release(Player viewer, double turn)
        {
            var by = ProjectilesFor(viewer);
            by.Advance();
            by.Schedule(by.Runtime.Now, () => by.Active && Holds(viewer), () =>
            {
                var use = Shot(by, turn);
                // One victim for a non-piercing shot, as ArchitectProjectiles.Launch: the mirrored copies share this
                // path, so the player it reaches first takes it.
                return instance?.PlayersSnapshot.Length > 1
                    && use.Profile is { Pierce: 0, Split: 0, Chain: 0, Fork: 0 }
                    && use.Payload is HostileProjectileOffense offense
                    ? use with { ProjectilePayloads = [ArchitectProjectiles.Path(offense, by)] } : use;
            });
        }
        for (int index = 0; index < count; index++)
        {
            double turn = startAngle + index * step;
            if (index == 0 && HeldReleaseViewer(player, instance, area, Holds) == player)
                Release(player, turn);
            else
                StagedAttack.After(player, Delay(index), () =>
                {
                    if (HeldReleaseViewer(player, instance, area, Holds) is { } viewer) Release(viewer, turn);
                    return Task.CompletedTask;
                });
        }
    }

    // Who takes a release the area's clock held, of those in the area for whom `holds` is true: the player it was aimed
    // at, else another. With others in the instance the taker must also be able to be hit (StagedAttack.Eligible).
    // Alone, `holds` decides by itself: one that asks for a current action drops the release of the dead.
    static Player? HeldReleaseViewer(Player target, InstanceState? instance, GameArea area, Func<Player, bool> holds)
    {
        bool Here(Player peer) => ReferenceEquals(peer.Area, area) && holds(peer);
        if (instance is null) return Here(target) ? target : null;
        var players = instance.PlayersSnapshot;
        if (players.Length < 2) return Array.Find(players, Here);
        bool Can(Player peer) => StagedAttack.Eligible(peer, instance) && Here(peer);
        return Can(target) ? target : Array.Find(players, Can);
    }

    static bool BurstBarred(Player player, int x, int y) =>
        player.ProjectileWalls.Contains((x, y)) || player.SightBarrier.Contains((x, y));

    // The cell the flight's wall trace (ProjectileGeometry.TraceGrid) has a point in: a half goes up.
    static (int X, int Y) FlightCell(ProjectileVector at) =>
        ((int)Math.Floor(at.X + .5), (int)Math.Floor(at.Y + .5));

    // An emitted child's FlightDistance also counts its parent's flight; it has flown only from where it was emitted.
    static double OwnFlight(ProjectileEntity flight, ProjectileVector stop) =>
        Math.Min(flight.FlightDistance, (stop - flight.Use.Origin).Length);

    // The cell a stopped lobbed shot bursts from. The flight ends on a wall cell's edge, so step back along the flown
    // path to the first open cell. A shot that stops as it starts has no path to step along: take an open cell
    // that its stop touches. With no open cell found, use the cell the shot was launched from.
    internal static (int X, int Y) LobbedBurstFrom(Player player, ProjectileVector stop, ProjectileVector direction,
        double flown)
    {
        bool Open(ProjectileVector at, out (int X, int Y) cell)
        {
            cell = FlightCell(at);
            return MeleeArcSight(player, cell, cell) && !BurstBarred(player, cell.X, cell.Y);
        }
        for (double back = .1; back <= Math.Min(2.1, flown); back += .5)
            if (Open(stop - direction * back, out var passed)) return passed;
        if (flown < .1)
            foreach (var step in (ReadOnlySpan<(double X, double Y)>)[(-.1, 0), (.1, 0), (0, -.1), (0, .1)])
                if (Open(stop + new ProjectileVector(step.X, step.Y), out var touched)) return touched;
        return FlightCell(stop - direction * flown);
    }

    internal static bool LobbedBurstReaches(Player player, (int X, int Y) from, (int X, int Y) target) =>
        MeleeArcSight(player, from, target)
        && !ClientPathfinder.LineBelow(from, target, (x, y) => BurstBarred(player, x, y) ? 0 : 1, 1);

    // Called under the XP -> Monsters lock by the runtime. Only the player takes a monster's projectile; a friendly monster in
    // its way is passed through. The monster's damage pipeline (CommitMonsterHitLocked) owns evasion, block, armour,
    // ailments, recovery and the hit packet; the presentation follows through the session's ordered outbox.
    public static ProjectileHitResult HostileHit(ProjectileSession session, ProjectileDamage contact, HostileProjectileOffense shot) =>
        HostileHit(session, contact, shot, out _);

    // rolled: the target decided the hit: a dodged, evaded or avoided one included, and one attacks_never_hit_you turns
    // down without a roll. Not one the shot passes over (an excluded or dead player, another member's minion) nor one the
    // target refuses before that (the Grace Period, immunity, a friendly cast's shield).
    static ProjectileHitResult HostileHit(ProjectileSession session, ProjectileDamage contact, HostileProjectileOffense shot,
        out bool rolled)
    {
        rolled = false;
        if (contact.Target.Id == shot.ExcludedReceiver) return ProjectileHitResult.Miss;
        var player = session.Player;
        if (contact.Stage == SoulrendPulseStage)
            return ApplyMercenarySoulrendPulse(session, contact.Target.Id, shot);
        if (!contact.IsArea && shot.Monster.Variety?.Row == 1572 && shot.Attack.Effect == 2297)
            return ProjectileHitResult.Blocked; // Contact detonates the single area hit.
        if (UsesBreachBatSpines(shot.Monster.Variety, shot.Attack.Effect))
            return ProjectileHitResult.Blocked; // Stops the flight; only its geometry payload can hit.
        if ((shot.Monster.Variety?.Row == 7723 || shot.Attack.Effect is 1949 or 1950
                || StagedMortar(shot.Monster, shot.Attack) || StagedShot(shot.Monster, shot.Attack))
            && (player.Paused || player.Immune
                || !SpiralShot(shot.Attack) && !StagedSourcePresent(player, shot))) return ProjectileHitResult.Miss;
        if (contact.Target.Id == shot.ExcludedTargetId || !shot.Monster.CanFight(player)) return ProjectileHitResult.Miss;
        if (contact.IsArea && shot.AreaSight is { } sees && (session.Actor(contact.Target, contact.At) is not { } seen
            || !sees(contact, seen.Position(contact.At)))) return ProjectileHitResult.Miss;
        // A wall stops this server's lobbed shots too, and the burst on its face stays on the side the shot came from.
        // A fall from above (Firestorm) has no flight for a wall to stop.
        if (contact.IsArea && contact.Projectile.Profile.Lobbed && !shot.FromAbove
            && session.Actor(contact.Target, contact.At)?.Position(contact.At) is { } struck
            && !LobbedBurstReaches(player, LobbedBurstFrom(player, contact.Position,
                    contact.Projectile.Direction, OwnFlight(contact.Projectile, contact.Position)),
                FlightCell(struck)))
            return ProjectileHitResult.Miss;
        if (OwnedFighter(player, contact.Target.Id) is { } golem)
        {
            bool landed = GolemTakeHitLocked(player, golem, shot.MonsterId, shot.Monster,
                HostileContactAttack(player, shot, contact, shot.ContactMultiplier(contact) * shot.MinionDamageFactor),
                Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond),
                area: contact.IsArea || shot.Attack.Projectile?.Lobbed == true, reflectedPhysical: false, actorSource: true,
                projectileContact: !contact.IsArea, sequence: shot.Sequence, out rolled);
            if (landed) HostileLightningArrowContact(session, contact, shot);
            session.Enqueue(() => PublishMinionOutcomes(player));
            return Accepted(landed);
        }
        if (player.Companion is { } comp && comp.EntityId == contact.Target.Id && CompanionAliveInArea(player, comp))
        {
            bool landed = CompanionTakeEnemyHitLocked(player, comp, shot.MonsterId, shot.Monster,
                HostileContactAttack(player, shot, contact, shot.ContactMultiplier(contact) * shot.MinionDamageFactor),
                Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond),
                area: contact.IsArea || shot.Attack.Projectile?.Lobbed == true, actorSource: true,
                projectileContact: !contact.IsArea, sequence: shot.Sequence, out rolled);
            if (landed) HostileLightningArrowContact(session, contact, shot);
            session.Enqueue(() => PublishMinionOutcomes(player));
            return Accepted(landed);
        }
        if (player.Area.Monsters.TryGetValue(contact.Target.Id, out var body) && DarkEffigyBodies.TryGetValue(body, out var effigy))
        {
            if ((shot.ExcludedTargetId is not null || shot.Attack.Effect is MercenaryVaalMoltenStrikeEffect or MercenarySoulrendEffect || IsMercenaryMoltenStrike(shot.Attack.Effect))
                && !ReferenceEquals(effigy.Owner, player)) return ProjectileHitResult.Miss;
            double now = Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            var damage = shot.Attack.Damage;
            if (HostileWallAugment(effigy.Owner, contact.Projectile) is { } wall)
                damage = damage.Add(DamageType.Fire, wall.AddedFire);
            double multiplier = shot.ContactMultiplier(contact);
            bool landed = DarkEffigyEnemyHitLocked(effigy, shot.MonsterId, shot.Monster,
                shot.Attack with { Damage = damage.Scale(multiplier) }, now, shot.Sequence, out rolled);
            if (landed) HostileLightningArrowContact(session, contact, shot);
            session.Enqueue(() => PublishMinionOutcomes(effigy.Owner));
            return Accepted(landed);
        }
        if (contact.Target.Id != player.Id)
        {
            // These actors report contact but do not intercept the flight.
            var observers = ObservedAllies(player);
            if (!observers.IsEmpty) ObserveProjectileContact(observers, player, shot, contact);
            var totems = player.Totems.All;
            for (int i = 0; i < totems.Count; i++)
                if (totems[i].Id == contact.Target.Id)
                {
                    double now = contact.At / (double)ProjectileRuntime.QuantaPerSecond;
                    bool landed = TotemTakeHitLocked(player, totems[i], shot.MonsterId, shot.Monster,
                        HostileContactAttack(player, shot, contact, 1), now, shot.ContactMultiplier(contact), shot.Sequence,
                        out rolled);
                    if (landed) HostileLightningArrowContact(session, contact, shot);
                    return Accepted(landed);
                }
            return ProjectileHitResult.Miss;
        }
        if (player.PlayerLife == 0 || InGracePeriod(player)) return ProjectileHitResult.Miss;
        if (shot.ExcludedReceiver == player.Id) return ProjectileHitResult.Miss;
        var outcome = CommitHostilePlayerHitLocked(session, contact, shot, out rolled);
        if (outcome is null) return ProjectileHitResult.Miss;
        if (!outcome.Blocked)
        {
            HostileLightningArrowContact(session, contact, shot);
            if (player.PlayerLife > 0) LioneyeRetractArrows.Attach(player, shot, contact);
        }
        session.World(shot.MonsterId, outcome.HitPacket, $"0x01af monster 0x{shot.MonsterId:x} projectile hit on the player ({shot.Label})");
        session.Enqueue(() => PresentMonsterHit(player, shot.MonsterId, outcome));
        if (!outcome.Blocked)
            AttachMonsterFuseArrow(session, shot, contact);
        if (!outcome.Blocked && player.PlayerLife > 0)
            session.AttachHostileSnare(contact, shot);
        return outcome.Blocked ? ProjectileHitResult.Blocked : Accepted(true);

        ProjectileHitResult Accepted(bool landed)
        {
            if (!landed) return ProjectileHitResult.Miss;
            shot.LancingSteelHits?.Targets.Add(contact.Target);
            return ProjectileHitResult.Hit;
        }
    }

    // A party flies one copy of a monster's shot per player, and each copy tests its own player. A friendly actor (Dark
    // Effigy, an observed ally) stands in every session, so it takes only as many contacts as the one copy that
    // reached it most often. A copy that misses or blasts elsewhere leaves the contact to the others.
    public sealed class PartyShot
    {
        readonly Dictionary<(SpawnedMonster Actor, uint Player), int> reached = [];
        readonly Dictionary<SpawnedMonster, int> taken = [];

        public MonsterAttack For(MonsterAttack attack, Player player) =>
            attack with { SharedShot = new ShotCopy(this, player.Id) };

        internal bool Admits(SpawnedMonster actor, uint player)
        {
            lock (taken)
            {
                int count = reached[(actor, player)] = reached.GetValueOrDefault((actor, player)) + 1;
                if (count <= taken.GetValueOrDefault(actor)) return false;
                taken[actor] = count;
                return true;
            }
        }
    }

    sealed record ShotCopy(PartyShot Shot, uint Player);

    static readonly object ContactJudged = new(); // another hit of the same copy tests the friendly actors

    static bool SharedContactDue(MonsterAttack attack, SpawnedMonster actor) =>
        attack.SharedShot is ShotCopy copy ? copy.Shot.Admits(actor, copy.Player) : attack.SharedShot != ContactJudged;

    // The same shot as another player's session flies it.
    internal static HostileProjectileOffense CopyFor(HostileProjectileOffense shot, Player player) =>
        shot.Attack.SharedShot is ShotCopy copy ? shot with { Attack = copy.Shot.For(shot.Attack, player) } : shot;

    static void QueueMercenaryLightningArrow(ProjectileSession session, ProjectileDamage contact,
        HostileProjectileOffense shot, ProjectileVector position)
    {
        var player = session.Player;
        var area = player.Area;
        var centre = ((int)Math.Round(position.X), (int)Math.Round(position.Y));
        uint primary = contact.Target.Id;
        double radius = shot.LightningArrowRadius;
        var attack = HostileContactAttack(player, shot, contact, shot.ContactMultiplier(contact)) with { AreaRadius = 0 };
        session.Enqueue(async () =>
        {
            if (!ReferenceEquals(player.Area, area)) return;
            var peers = AreaPlayers(player).Where(peer => !peer.Paused && peer.Connection.PlayerSent).ToArray();
            HashSet<uint> targets = [];
            await SendWorldBatch(player, [], _ =>
            {
                if (!ReferenceEquals(player.Area, area)
                    || !MonsterAreaAlive(area, shot.MonsterId, shot.Monster) || !shot.Monster.Hostile) return null;
                targets = MercenaryCombatTargets(peers, area, shot.Monster, AreaTime(player))
                    .Where(target => target.Id != primary)
                    .Select(target => (target.Id, Distance: Dist(centre, target.Position)))
                    .Where(target => target.Distance <= radius)
                    .OrderBy(target => target.Distance).ThenBy(target => target.Id)
                    .Take(shot.LightningArrowTargets).Select(target => target.Id).ToHashSet();
                return null;
            });
            if (targets.Count == 0) return;
            HashSet<uint> struck = [];
            foreach (var peer in peers)
                await MonsterPeerAreaHit(peer, area, shot.MonsterId, shot.Monster, attack, centre, radius, shot.Sequence,
                    hitOnce: struck, targets: targets,
                    current: () => MonsterAreaAlive(area, shot.MonsterId, shot.Monster) && shot.Monster.Hostile,
                    minionDamageFactor: shot.MinionDamageFactor);
        });
    }

    static async Task ShareMercenaryExplosion(Player firingView, GameArea area, HostileProjectileOffense shot,
        ProjectileEntity projectile, (int X, int Y) centre, double radius, double multiplier)
    {
        if (!ReferenceEquals(firingView.Area, area)) return;
        double contactMultiplier = shot.ContactMultiplierAt(multiplier, projectile.Distance);
        var attack = HostileContactAttack(firingView, shot, projectile, isArea: true, contactMultiplier, radius)
            with { SharedShot = ContactJudged };
        HashSet<uint> struck = [];
        // The flight's own area contact has already judged the friendly actors.
        foreach (var peer in AreaPlayers(firingView)
            .Where(peer => !ReferenceEquals(peer, firingView) && !peer.Paused && peer.PlayerLife > 0).ToArray())
            await MonsterPeerAreaHit(peer, area, shot.MonsterId, shot.Monster, attack, centre, radius, shot.Sequence,
                hitOnce: struck,
                current: () => MonsterAreaAlive(area, shot.MonsterId, shot.Monster) && shot.Monster.Hostile,
                minionDamageFactor: shot.MinionDamageFactor);
    }

    // The projectile runtime sees only one player's allied actors. Exhaust local chain targets
    // first, then hand the remaining flight to another eligible participant at the contact point.
    static void ContinueMercenaryCobra(ProjectileSession session, ProjectileEvent contact,
        HostileProjectileOffense shot, (int X, int Y) at)
    {
        var player = session.Player;
        var projectile = contact.Projectile;
        if (projectile.ChainsRemaining <= 0 || projectile.Profile.CannotChain || projectile.Profile.CannotChainFromEnemies
            || player.Instance is null || shot.Attack.Projectile is not { } info) return;
        if (contact.HitTarget is not { } key || session.Actor(key, contact.At) is not { } victim) return;
        var centre = victim.Position(contact.At);
        var visited = new HashSet<uint>(shot.CobraParticipants ?? []) { player.Id };
        double now = AreaTime(player);
        var next = AreaPlayers(player)
            .Where(peer => !visited.Contains(peer.Id) && !peer.Closed && !peer.LeavingArea && peer.PendingTransfer is null
                && peer.Connection.PlayerSent && peer.PlayerUpdatesState is PlayerUpdatesState
                && ReferenceEquals(peer.Area, player.Area) && shot.Monster.CanFight(peer) && !peer.Paused
                && peer.PlayerLife > 0 && !InGracePeriod(peer) && MonsterPresent(peer, shot.MonsterId, shot.Monster))
            .Select(peer => (Peer: peer, At: peer.Walk.Position(now)))
            .Select(target => (target.Peer, target.At, Distance: (ProjectileSession.Vector(target.At) - centre).Length))
            .Where(target => target.Distance <= projectile.Profile.ChainRange + LivingCollision.PlayerSize)
            .MinBy(target => target.Distance);
        if (next.Peer is null) return;
        var direction = (ProjectileSession.Vector(next.At) - ProjectileSession.Vector(at)).Unit;
        if (direction.Length == 0) direction = new(1, 0);
        ReleaseMercenaryProjectiles(player, [next.Peer], shot.MonsterId, shot.Monster, shot.Attack, info, null,
            at, direction, shot.Sequence, use => use with
            {
                Profile = use.Profile with { Count = 1, Chain = projectile.ChainsRemaining - 1 },
                Payload = ((HostileProjectileOffense)use.Payload!) with
                {
                    CobraParticipants = visited, PriorDistance = shot.PriorDistance + projectile.Distance,
                    Attack = shot.Attack }, // still the same copy of the same shot
            });
    }

    internal static void ReleaseMercenaryProjectiles(Player player, Player[] peers, uint id, SpawnedMonster source,
        MonsterAttack attack, SkillCatalog.MonsterProjectileInfo projectile, uint? primary, (int X, int Y) at,
        ProjectileVector direction, ushort sequence, Func<ProjectileUse, ProjectileUse>? configure = null,
        bool logRelease = true) =>
        ReleaseMercenaryProjectiles(player, peers, id, source, attack, projectile, primary, at, direction, sequence,
            configure, 10, logRelease);

    /// <summary>As above, for a volley aimed <paramref name="aimCells"/> cells from its release.</summary>
    internal static void ReleaseMercenaryProjectiles(Player player, Player[] peers, uint id, SpawnedMonster source,
        MonsterAttack attack, SkillCatalog.MonsterProjectileInfo projectile, uint? primary, (int X, int Y) at,
        ProjectileVector direction, ushort sequence, Func<ProjectileUse, ProjectileUse>? configure,
        double aimCells, bool logRelease)
    {
        var area = player.Area;
        int action = source.ActionGeneration;
        var origin = ProjectileSession.Vector(at);
        var aim = ((int)Math.Round(origin.X + direction.X * aimCells),
            (int)Math.Round(origin.Y + direction.Y * aimCells));
        var shot = attack with { Projectile = projectile, Ranged = true, AreaRadius = 0 };
        int? steelSpent = null;
        ProjectileOffense.LancingSteelHitSeries? steelHits = null;
        if ((attack.Effect ?? attack.ReleaseEffect) == MercenaryLancingSteel)
        {
            var stats = NativeMonsterSkillStats(SkillsFor(player), MercenaryLancingSteel, source.Level);
            steelSpent = SpendMercenarySteel(area, id, source, NativeMonsterStat(stats, Stat.SteelAmmoConsumedPerUse));
            steelHits = new(DamageFactor(NativeMonsterStat(stats, Stat.LancingSteelDamagePlusPctFinalAfterFirstHitOnTarget)));
        }
        // Each session independently owns its copy of the flight. Queue on the peer that will run it so the initiating
        // connection leaving the area cannot cancel the volley for the remaining party members.
        var party = new PartyShot();
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerUpdatesState is not PlayerUpdatesState updates
                || !ReferenceEquals(peer.Area, area)) continue;
            ProjectileSession peerSession;
            try { peerSession = ProjectilesFor(peer); }
            catch (OperationCanceledException) { continue; }
            peerSession.Enqueue(() => AsPlayer(peer, updates, () =>
            {
                using var mutation = ProjectileMutation(peer);
                if (!ReferenceEquals(peer.Area, area) || !MonsterPresent(peer, id, source)
                    || !source.CanFight(peer) || peer.Paused) return Task.CompletedTask;
                var use = MonsterProjectileUse(peerSession, id, source, shot, projectile, action,
                    orderedAim: aim, sequence: sequence, releasedFrom: at,
                    lancingSteelSpent: steelSpent, lancingSteelHits: steelHits is null ? null : new(steelHits.RepeatMultiplier),
                    logRelease: logRelease);
                use = use with
                {
                    Origin = origin, Aim = origin + direction,
                    Payload = ((HostileProjectileOffense)use.Payload!) with { ExcludedTargetId = primary },
                };
                if (use.Payload is HostileProjectileOffense own)
                    use = use with { Payload = own with { Attack = party.For(own.Attack, peer) } };
                peerSession.ReleaseNow(configure?.Invoke(use) ?? use);
                return Task.CompletedTask;
            }));
        }
    }

    public static MonsterHitOutcome? CommitHostilePlayerHitLocked(ProjectileSession session, ProjectileDamage contact,
        HostileProjectileOffense shot) => CommitHostilePlayerHitLocked(session, contact, shot, out _);

    static MonsterHitOutcome? CommitHostilePlayerHitLocked(ProjectileSession session, ProjectileDamage contact,
        HostileProjectileOffense shot, out bool rolled)
    {
        rolled = false;
        var player = session.Player;
        // Soul of Lunaris: avoid projectiles that have chained.
        if ((shot.CobraParticipants is not null || contact.Projectile.ChainsRemaining < contact.Projectile.Profile.Chain)
            && PlayerStat(player, Stat.AvoidChainedProjectilePctChance) is int avoidChained and > 0
            && GameServer.Core.World.RandomRolls.Chance(avoidChained, 100, player.IncomingHitRandom))
        {
            rolled = true;
            return null;
        }
        // The hit pipeline's timers (fortification, recent hits, ailments, evasion entropy) run on the connection clock and
        // refuse to go backwards. The contact's simulated instant lies a few milliseconds behind that clock, which other
        // reads (a stats refresh, a melee swing) may already have advanced, so the hit lands at whichever is later. The
        // runtime's fixtures run their simulation ahead of the clock; there the contact time wins.
        double now = Math.Max(contact.At / (double)ProjectileRuntime.QuantaPerSecond, AreaTime(player));
        var here = player.Walk.Position(now);
        var from = ((int)Math.Round(contact.Position.X), (int)Math.Round(contact.Position.Y));
        var outcome = CommitMonsterHitLocked(player, shot.MonsterId, shot.Monster,
            HostileContactAttack(player, shot, contact, shot.ContactMultiplier(contact)), now, here, from,
            checkRange: false, sequence: shot.Sequence, areaHit: false, out rolled);
        if (outcome is { Blocked: false, Spirit: false, Life: > 0 }
            && HostileWallAugment(player, contact.Projectile) is { Damage: > 0, Seconds: > 0 } wall)
            WallContact(player).Touch(wall, now);
        return outcome;
    }

    static MonsterAttack HostileContactAttack(Player player, HostileProjectileOffense shot, ProjectileDamage contact, double multiplier)
    {
        double areaRadius = shot.Attack.AreaRadius;
        if (contact.IsArea)
        {
            if (contact.Projectile.Profile.ContactArea is { } contactArea && contactArea.Stage == contact.Stage)
                areaRadius = contactArea.Radius;
            else if (contact.Projectile.Profile.EndArea is { } endArea && endArea.Stage == contact.Stage)
                areaRadius = endArea.Radius;
        }
        return HostileContactAttack(player, shot, contact.Projectile, contact.IsArea, multiplier, areaRadius);
    }

    static MonsterAttack HostileContactAttack(Player player, HostileProjectileOffense shot, ProjectileEntity projectile,
        bool isArea, double multiplier, double areaRadius)
    {
        var damage = isArea && shot.AreaDamage is { } area ? area : shot.Attack.Damage;
        if (HostileWallAugment(player, projectile) is { } wall)
            damage = damage.Add(DamageType.Fire, wall.AddedFire);
        return shot.Attack with
        {
            Damage = damage.Scale(multiplier),
            Debuffs = shot.Attack.Effect == ExileEnsnaringArrow
                ? shot.Attack.Debuffs.Where(debuff => debuff.Row != BuffRows.Find("tethered_debuff")).ToArray() : shot.Attack.Debuffs,
            AreaRadius = isArea ? areaRadius : shot.Attack.AreaRadius,
            ProjectileFormCriticalIncreasePct = projectile.Form == 0 ? 0 : shot.SecondFormCriticalIncreasePct,
            ProjectileContact = !isArea,
        };
    }

    internal static MonsterAttack HostileAreaAttack(HostileProjectileOffense shot, double baseMultiplier, double distance, double radius)
    {
        double multiplier = shot.ContactMultiplierAt(baseMultiplier, distance);
        var damage = shot.AreaDamage ?? shot.Attack.Damage;
        return shot.Attack with
        {
            Damage = damage.Scale(multiplier),
            Debuffs = shot.Attack.Effect == ExileEnsnaringArrow
                ? shot.Attack.Debuffs.Where(debuff => debuff.Row != BuffRows.Find("tethered_debuff")).ToArray() : shot.Attack.Debuffs,
            AreaRadius = radius,
            ProjectileFormCriticalIncreasePct = 0,
            ProjectileContact = false,
        };
    }
}

public static partial class Game
{
    /// <summary>The life in seconds of a monster's spark, and the percentage each spark's own life is drawn within
    /// (<see cref="SparkLegs"/>).</summary>
    static (double Life, int RandomPct) MonsterSparkLife(IReadOnlyDictionary<uint, int>? skill, MonsterModEffects effects) =>
        (SkillDurationModifiers.Seconds(NativeMonsterStat(skill, Stat.BaseSkillEffectDuration), key => effects[key],
                key => NativeMonsterStat(skill, key)),
            NativeMonsterStat(skill, Stat.SparkRandomDurationPct));

    /// <summary>The longest life in seconds a spark of this skill can be drawn with when <paramref name="releaser"/>'s
    /// session releases it: read in that player's league, whose quantities may change durations.</summary>
    internal static double LongestMonsterSparkLife(Player releaser, SpawnedMonster monster, int effect)
    {
        using var scope = new GameEvents.ItemLeagueScope(releaser);
        var (life, randomPct) = MonsterSparkLife(
            NativeMonsterSkillStats(SkillsFor(releaser), effect, (byte)monster.Level), monster.Effects);
        return life * (1 + Math.Clamp(randomPct, 0, 100) / 100.0);
    }
}

/// <summary>One hit window for every shot that carries it: a target meets at most one of their contacts per period (in
/// projectile runtime quanta), a dodged or avoided one included;
/// a contact refused before the target decides the hit does not use it. Targets are told apart by object id: each
/// session numbers its own generations, and one object can be in the path of every member's copy of the shots.</summary>
internal sealed class HostileHitWindow(long period)
{
    readonly Dictionary<uint, long> last = [];
    public bool Closed(uint target, long at) =>
        last.TryGetValue(target, out long hit) && Math.Abs(at - hit) < period;
    public void Take(uint target, long at) => last[target] = at;
}

/// <summary>A monster's projectile attack in flight: the monster that released it, its attack and the AI action it belongs
/// to. The player is its only target (<c>Game.HostileHit</c>); the monster's own damage pipeline commits the hit when
/// the flight reaches the player, or, for a mortar, when it lands on them.</summary>
public sealed record HostileProjectileOffense(uint MonsterId, SpawnedMonster Monster, MonsterAttack Attack, int Action, string Label)
{
    public uint? ExcludedReceiver { get; init; }
    public uint? ExcludedTargetId { get; init; }
    public bool FromAbove { get; init; }
    public DamagePacket? AreaDamage { get; init; }
    /// <summary>Whether the shot's blast reaches a target at a position (walls). Null: it ignores terrain.</summary>
    internal Func<ProjectileDamage, ProjectileVector, bool>? AreaSight { get; init; }
    public MonsterGroundSpec? CausticTrail { get; init; }
    public MonsterDebuffSpec? TravelDebuff { get; init; }
    /// <summary>A hit window the shots of one cast share. Null: each shot hits by its own rule.</summary>
    internal HostileHitWindow? Window { get; init; }
    internal ProjectileOffense.LancingSteelHitSeries? LancingSteelHits { get; init; }
    public double MinionDamageFactor { get; init; } = 1;
    public int CloseRangePenaltyPct { get; init; }
    public int ProjectileDamagePct { get; init; }
    public bool PointBlank { get; init; }
    public int SecondFormCriticalIncreasePct { get; init; }
    public double PriorDistance { get; init; }
    public HashSet<uint>? CobraParticipants { get; init; }
    public int RemainingChainDamagePercent { get; init; }
    internal Game.HostileVenomGyreCapture? HostileVenomGyre { get; init; }
    public int LightningArrowTargets { get; init; }
    public double LightningArrowRadius { get; init; }
    internal static double CloseRangeFactor(int penaltyPct, double distance) =>
        1 - penaltyPct / 100d * Math.Clamp((35 - distance) / 25, 0, 1);

    public double ContactMultiplier(ProjectileDamage contact) =>
        ContactMultiplierAt(contact.Multiplier * Math.Max(0, 1 + RemainingChainDamagePercent * (double)contact.Projectile.ChainsRemaining / 100),
            PriorDistance + contact.Projectile.Distance)
        * (contact.Phase > 0 && HostileVenomGyre is { } venom ? venom.ReturnMore : 1)
        * (LancingSteelHits is { } steel && steel.Targets.Contains(contact.Target) ? steel.RepeatMultiplier : 1);

    public double ContactMultiplierAt(double baseMultiplier, double distance)
    {
        double factor = baseMultiplier;
        if (ProjectileDamagePct != 0) factor *= Math.Max(0, 1 + ProjectileDamagePct / 100d);
        if (CloseRangePenaltyPct != 0)
            factor *= CloseRangeFactor(CloseRangePenaltyPct, distance);
        if (PointBlank) factor *= WardBreakEffects.PointBlank(distance);
        return factor;
    }
    /// <summary>The action that released this shot, retained for the client's hit lookup (0x141e977f0).</summary>
    public ushort Sequence { get; init; } = Game.MonsterActionSequence;
    /// <summary>The rig clips the object needs to be seen (Game.MonsterProjectilePresentation).</summary>
    public Game.ProjectilePresentation? Presentation { get; init; }
    /// <summary>What the shot does where it stops (a hit, a wall, its range or its landing): the ground its skill leaves
    /// (MonsterAttack.Ground). Run after the flight's end, outside the runtime's lock.</summary>
    public Func<(int X, int Y), Task>? OnEnd { get; init; }
    /// <summary>End callback that also receives the projectile's termination reason (only for callers that distinguish
    /// a landing from a hit, wall, lifetime or distance stop).</summary>
    public Func<(int X, int Y), ProjectileEndReason, Task>? OnEndReason { get; init; }
    /// <summary>End callback that receives the unrounded stop position, in addition to the callbacks above.</summary>
    public Func<ProjectileVector, Task>? OnStop { get; init; }
}

/// <summary>A shot of a server object that is no monster (a Trial of Ascendancy's dart trap). Its own rule commits a
/// contact, under the connection's lock as <c>Game.HostileHit</c> is; a miss lets the flight go on.</summary>
public sealed record ObjectProjectileOffense(string Label, Func<Game.ProjectileSession, ProjectileDamage, ProjectileHitResult> Hit)
{
    public Action<(int X, int Y)>? OnLanding { get; init; }
    public Action<ProjectileEntity>? OnSpawn { get; init; }
    public Action<ProjectileEntity>? OnReturn { get; init; }
    public Action<ProjectileEvent>? OnEnd { get; init; }
    public Game.EnsnareSpec? Ensnare { get; init; }
    /// <summary>The rig clips the object needs to be seen (Game.MonsterProjectilePresentation).</summary>
    public Game.ProjectilePresentation? Presentation { get; init; }
    /// <summary>No release, visual or end lines in the log: the shot's own rule logs what matters (its hits).</summary>
    public bool Quiet { get; init; }
}
