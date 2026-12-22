using GameServer.Core.Projectiles;


/// <summary>Named behavior and catalog policies on the common projectile runtime.</summary>
public static class GatewayProjectileSkillProfiles
{
    // User-tuned feel values, not official timings or frame measurements. Keep fractional milliseconds.
    // Client cluster timer (3.29.3c 0x141ac99c0): first area on the first update, then 0.1 s per area.
    public const double ClusterDelaySeconds = 0;
    public const double ClusterIntervalSeconds = 0.1;
    // Client placement (3.29.3c 0x141ac9630): three candidate angles per sector before it is omitted.
    public const int ClusterPlacementAttempts = 3;
    public const double RollingMagmaBounceCells = 16;
    public static IReadOnlyList<string> Effects { get; } = Array.AsReadOnly(new[]
        { "Fireball", "KineticBlast", "KineticBlastAltX", "KineticBlastAltY",
            "KineticBolt", "KineticBoltAltX", "KineticBoltAltY",
            "MoltenStrike", "MoltenStrikeAltX", "MoltenStrikeAltY", "VaalMoltenStrike", "HolyFlameTotem", "HolyFlameTotemAltX", "SpiritBurst" });

    static readonly HashSet<string> CannotReturn = new(StringComparer.Ordinal)
    {
        "Spark", "SparkAltX", "SparkAltY", "Twister", "RainOfArrows", "BlastRain", "SplittingSteel",
        "WinterOrb", "ForbiddenRite", "Cremation", "ToxicRain", "PoisonousConcoction"
    };
    static readonly IReadOnlySet<ProjectileEndReason> TerminalStops = new HashSet<ProjectileEndReason>
        { ProjectileEndReason.Enemy, ProjectileEndReason.Terrain, ProjectileEndReason.Distance, ProjectileEndReason.Returned };
    static readonly IReadOnlySet<ProjectileEndReason> ShatteringSteelStops =
        new HashSet<ProjectileEndReason>(TerminalStops) { ProjectileEndReason.Lifetime };
    internal static readonly IReadOnlySet<ProjectileEndReason> NonContactStops = new HashSet<ProjectileEndReason>
        { ProjectileEndReason.Distance, ProjectileEndReason.Returned };

    internal const string EssenceDrainBurstStage = "essence-drain-burst";
    static readonly IReadOnlySet<ProjectileEndReason> ImpactStops = new HashSet<ProjectileEndReason>
        { ProjectileEndReason.Enemy, ProjectileEndReason.Terrain };
    internal static bool IsEssenceDrain(string? effect) => effect is "EssenceDrain" or "EssenceDrainAltX" or "EssenceDrainAltY";

    const string SplittingSteelShard = "Metadata/Projectiles/ImpactingSteelProjectileSecondary";
    static readonly IReadOnlySet<ProjectileEndReason> SplittingSteelStops = new HashSet<ProjectileEndReason>
        { ProjectileEndReason.Split, ProjectileEndReason.Enemy, ProjectileEndReason.Terrain, ProjectileEndReason.Distance };

    internal static bool IsSplittingSteel(string? effect) => effect is "SplittingSteel" or "SplittingSteelAltX" or "SplittingSteelAltY";

    public static bool IsKineticBlast(string effect) => effect is "KineticBlast" or "KineticBlastAltX" or "KineticBlastAltY";
    public static bool IsKineticBolt(string effect) => effect is "KineticBolt" or "KineticBoltAltX" or "KineticBoltAltY";
    internal static bool UnearthEffect(string? effect) => effect is "Unearth" or "UnearthRoyale";
    public static bool IsFireball(string metadata) => metadata.Contains("Fireball", StringComparison.Ordinal);
    internal static bool IsBlazingSalvo(string? effect) => effect is "BlazingSalvo" or "BlazingSalvoRoyale";
    internal static bool IsSpark(string? effect) => effect is "Spark" or "SparkAltX" or "SparkAltY" or "VaalSpark";
    internal static bool IsSelfThrownSpectralWeapon(string? effect) =>
        effect is "SpectralThrow" or "SpectralThrowAltX" or "SpectralThrowRoyale" or Game.VaalSpectralThrowEffect;
    internal static bool IsSpectralThrowTrap(string? effect) => effect == "SpectralThrowAltY";
    // Only the versions that have the extra-targets area: the base skill, its AltY variant, the
    // Royale effect and the Vaal skill all carry the Area type and grant the extra-targets stat.
    // SkillCatalog.IsVariantOf is intentionally not consulted: it would also match AltX, which
    // has neither the Area type nor the stat.
    public static bool IsLightningArrow(string effect) =>
        effect is "LightningArrow" or "LightningArrowAltY" or "LightningArrowRoyale" or "VaalLightningArrow";
    internal static bool IsIceShot(string? effect) => effect is "IceShot" or "IceShotAltX" or "IceShotAltY" or "IceShotRoyale" or "VaalIceShot";
    internal static bool IsShatteringSteel(string? effect) => effect is "ShatteringSteel" or "ShatteringSteelAltX" or "ShatteringSteelRoyale";
    internal static bool IsHolyFlameTotem(string? effect) =>
        effect is "HolyFlameTotem" or "HolyFlameTotemAltX" or "HolyFlameTotemRoyale";
    internal static bool IsForbiddenRite(string? effect) => effect is "ForbiddenRite" or "ForbiddenRiteAltX";
    public static bool IsMoltenStrike(string? effect, Func<string, bool>? isVariantOf = null) =>
        effect is "MoltenStrike" or "MoltenStrikeAltX" or "MoltenStrikeAltY" or "VaalMoltenStrike" or Game.TriggeredMoltenStrikeEffect
        || isVariantOf?.Invoke("molten_strike") == true;
    public static bool IsCausticArrow(string? effect) =>
        effect is "CausticArrow" or "CausticArrowAltX" or "CausticArrowAltY" or "VaalCausticArrow";
    static bool IsRollingMagma(string? effect, Func<string, bool>? isVariantOf = null) =>
        effect is "RollingMagma" or "RollingMagmaAltX" or "RollingMagmaAltY" or "RollingMagmaRoyale"
        || isVariantOf?.Invoke("rolling_magma") == true;

    public static ProjectileProfile Resolve(string effect, string metadata, Func<uint, int> get, double speed, bool attack,
        bool arrows = false, Func<string, bool>? isVariantOf = null)
    {
        if (effect == Game.SpectrumHitEffect && !arrows) metadata = "Metadata/Projectiles/ElementalHitWandCombined";
        var p = GatewayProjectileDefaults.Create(metadata, get, speed, arrows) with
        {
            CannotReturn = CannotReturn.Contains(effect), ReturnOnDistance = effect != "FreezingPulse"
        };
        // These flights fade independently of the generic range cap. Freezing Pulse uses Mark_GGG's ~375 ms
        // (p13504526). The 2800-unit/s Ethereal Knives projectile's 45-cell native action reach gives ~175 ms.
        // For Frost Blades, the 3.29.3c ice shard's contact and trail finish at 227 and 251 ms, respectively.
        p = effect switch
        {
            "FreezingPulse" => p with { Lifetime = ProjectileRuntime.Time(.375) },
            "EtherealKnives" or "EtherealKnivesAltX" or "EtherealKnivesAltY" => p with { Lifetime = ProjectileRuntime.Time(.175) },
            "FrostBlades" => p with { Lifetime = ProjectileRuntime.Time(.25) },
            _ => p,
        };
        if (get(Stat.PowerSiphonBaseFireAtXTargets) is > 0 and var siphonTargets)
            p = p with { Count = siphonTargets };
        if (effect == Game.SpectrumHitEffect) p = p with { ContactArea = Game.ElementalHitBurst(0) };
        if (Game.VenomGyreEffect(effect)) p = p with { ReturnOvershoot = 0 };
        if (IsKineticBlast(effect))
        {
            bool clustering = effect == "KineticBlastAltX";
            int count = get(Stat.ClusterBurstSpawnAmount) is > 0 and var amount ? amount : clustering ? 3 : 4;
            int areaFinal = get(Stat.ActiveSkillAreaDamagePlusPctFinal);
            // Exported normal/compatibility profiles carry -40; the default also supports synthetic inputs.
            double multiplier = 1 + (areaFinal != 0 ? areaFinal : clustering ? 0 : -40) / 100d;
            p = p with
            {
                Count = clustering ? 1 : p.Count,
                CannotSplit = clustering,
                CountConsumer = clustering ? ProjectileCountConsumer.ContactAreas : ProjectileCountConsumer.Primary,
                ContactAreaOnForceWall = clustering,
                ContactArea = new("kinetic-blast", 0, count, Multiplier: Math.Max(0, multiplier))
                    { SectorPlacement = true, RespectTerrain = true, ExcludeContactTarget = true,
                        NativePlacementRandom = KineticBlastPlacementRandom, IncludeTargetSize = true, RequireOpenAreaEndpoint = true,
                        CentreOnContactTargetBelowSize = 5,
                        Delay = ProjectileRuntime.Time(ClusterDelaySeconds),
                        Interval = ProjectileRuntime.Time(ClusterIntervalSeconds),
                        UpdateTimer = true, PlacementAttempts = ClusterPlacementAttempts,
                        ExtraCountChancePercent = get(Stat.KineticBlastPctChanceForAdditionalBlast) },
                EndAreaReasons = NonContactStops, EndAreaOnReturnTurnaround = true
            };
        }
        else if (IsFireball(metadata))
            p = p with { EndArea = new("fireball-explosion", 0), EndAreaReasons = TerminalStops };
        // The projectile bursts where it stops on an enemy or terrain: no hit damage, only the debuff (the wiki's "AoE";
        // the gem's area spell type). Piercing, forking or chaining on does not burst.
        else if (IsEssenceDrain(effect))
            p = p with { EndArea = new(EssenceDrainBurstStage, 0) { ExcludeContactTarget = true, ReplacesDirectContact = false },
                EndAreaReasons = ImpactStops };
        else if (effect == Game.VaalBurningArrowEffect && get(Stat.VaalBurningArrowExplodeOnHit) != 0)
            p = p with
            {
                ContactArea = new("vaal-burning-arrow-explosion", 0)
                {
                    CentreOnContactTarget = true,
                    ExcludeContactTarget = true,
                    RequiresEnemyHit = true,
                },
                ContactAreaReplacesDirectContact = true,
            };
        else if (Game.IsCreepingFrost(effect))
            p = p with { EndArea = new("creeping-frost-burst", 0), EndAreaReasons = TerminalStops };
        else if (IsBlazingSalvo(effect))
            p = p with
            {
                Lobbed = true,
                LobbedEnemyContacts = true,
                // An angular fan grows in world size with distance instead of rescaling to a fixed target width.
                AimSpreadDistance = 0,
                EndArea = new("blazing-salvo", 16),
                EndAreaReasons = new HashSet<ProjectileEndReason>
                    { ProjectileEndReason.Enemy, ProjectileEndReason.Terrain, ProjectileEndReason.Landing, ProjectileEndReason.Returned },
                EndAreaOnReturnTurnaround = true,
                ReturnOvershoot = 0,
            };
        else if (IsForbiddenRite(effect))
            p = p with
            {
                Lobbed = true, DirectDamage = false,
                CannotPierce = true, CannotFork = true, CannotSplit = true, CannotChain = true, CannotReturn = true,
                EndArea = new("forbidden-rite", 0),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain }
            };
        else if (effect == "AvengingFlame")
            p = p with
            {
                Lobbed = true, DirectDamage = false,
                CannotPierce = true, CannotFork = true, CannotSplit = true, CannotChain = true, CannotReturn = true,
                EndArea = new("avenging-flame", 0),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing },
            };
        // Wiki Spark: a set of sparks forgets the enemies it hit every 0.66 seconds, so one cast can hit a target again.
        // The transfigured and Vaal versions share the rule.
        // Their wander is the client's own legs (SparkLegs, set at release from the use's sequence).
        else if (IsSpark(effect))
            p = p with { HitRule = new(ProjectileHitScope.Emission, ProjectileRepeat.Window, ProjectileRuntime.Time(0.66)) };
        // Spark behaviour variation 4 selects tornado art and forgets contacts every 100 ms (native action).
        // An official server contact trace remains separate from this client-side repeat policy.
        else if (effect == "Twister")
            p = p with { HitRule = new(ProjectileHitScope.Projectile, ProjectileRepeat.Window, ProjectileRuntime.Time(.1)) };

        // Rolling Magma lobs its orb onto the aim, where it explodes, then chains along the ground: each of its chains
        // (number_of_chains, 2 at level 1) is a bounce forward and another explosion, which may hit the same monsters.
        // The client's bounces go straight on without seeking an enemy (Frida 2026-11-01, trace-chain-decisions.js).
        // shortcut: 16 cells between impacts and the 14-cell base radius (SkillArea.BaseRadius) are not read from the
        // client; it takes 375 ms per bounce, slower than this flight at the orb's speed, so a bounce's hits land ~0.1 s early.
        else if (IsRollingMagma(effect, isVariantOf))
            p = p with
            {
                Lobbed = true, DirectDamage = false, GroundBounceDistance = RollingMagmaBounceCells,
                ReturnOnDistance = false,
                ReturnOvershoot = 0,
                EndArea = new("rolling-magma", 0, Scope: ProjectileHitScope.Emission),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Returned },
                EndAreaOnReturnTurnaround = true,
            };
        else if (IsLightningArrow(effect) && get(Stat.LightningArrowMaximumNumberOfExtraTargets) is > 0 and var extra)
            p = p with
            {
                ContactTargets = new("lightning-arrow-targets", extra, 18)
            };
        else if (IsIceShot(effect))
        {
            bool sideways = effect == "IceShotAltX";
            // The client selects visual variants by angle stat; the base damage angle is an estimate.
            // Gem quality grants skill_area_angle_+%, while enchantments/items use ice_shot_area_angle_+%.
            int angleIncrease = get(Stat.SkillAreaAnglePlusPct) + get(Stat.IceShotAreaAnglePlusPct);
            var halfAngle = Math.Clamp(Math.PI / 4 * (1 + angleIncrease / 100d), double.Epsilon, Math.PI);
            p = p with
            {
                ContactArea = new("ice-shot-cone", 0, sideways ? 2 : 1)
                {
                    ConeHalfAngle = halfAngle,
                    ConeAxisRotation = sideways ? Math.PI / 2 : 0,
                    ConeAxisStep = sideways ? Math.PI : 0,
                    ExcludeContactTarget = true,
                    CentreOnContactTarget = true,
                }
            };
        }
        // Molten Strike's balls are lobbed onto sampled landing cells and deal area damage there without direct contacts,
        // piercing, forking, splitting or monster chaining (3.29.3c RE: 0x141b6ade0 / 0x141b6baa0, base radius 9).
        // Vaal Molten Strike / Wildfire enable ground-chaining along the sampled trajectory (0x141b6b710 / 0x141b6b790).
        else if (IsMoltenStrike(effect, isVariantOf))
            p = p with
            {
                Lobbed = true, DirectDamage = false,
                CannotPierce = true, CannotFork = true, CannotSplit = true,
                CannotChain = get(Stat.MoltenStrikeProjectilesChainWhenImpactingGround) == 0,
                EndArea = new("molten-strike", 0),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain, ProjectileEndReason.Returned },
                EndAreaOnReturnTurnaround = true,
                ReturnOvershoot = 0,
            };

        else if (Game.IsPyroclastMine(effect))
            p = p with
            {
                Lobbed = true, DirectDamage = false,
                CannotPierce = true, CannotFork = true, CannotSplit = true, CannotChain = true, CannotReturn = true,
                EndArea = new("pyroclast-mine", 0),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing },
            };
        else if (effect is "VolcanicFissure" or Game.VaalVolcanicFissureEffect)
            p = p with
            {
                Count = p.Count + Math.Max(0, get(Stat.VolcanicFissureNumberOfAdditionalProjectiles)),
                Lobbed = true, DirectDamage = false,
                CannotPierce = true, CannotFork = true, CannotSplit = true, CannotChain = true, CannotReturn = true,
                EndArea = new("volcanic-fissure", 0),
                EndAreaReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing }
            };
        else if (UnearthEffect(effect))
            p = p with { Lobbed = true, LobbedEnemyContacts = true, CannotReturn = true };
        else if (IsHolyFlameTotem(effect))
            p = p with { Count = Math.Max(1, get(Stat.BaseNumberOfProjectiles)), Pierce = -1, CannotReturn = true };
        else if (IsCausticArrow(effect) && effect != Game.VaalCausticArrowEffect)
            p = p with
            {
                ContactArea = new("caustic-arrow-explosion", 0) { ExcludeContactTarget = true },
                EndAreaReasons = NonContactStops,
            };

        else if (IsSplittingSteel(effect))
            p = p with
            {
                EndsAtAim = true, CannotReturn = true, SplitWithoutTargets = true,
                EndArea = new("splitting-steel-split", 0) { ExcludeContactTarget = true },
                EndAreaReasons = SplittingSteelStops,
                // Projectiles.dat's split shard has 3000 speed and 2 contact cells, versus 5000 and 3 for the initial bolt.
                SplitForm = new(.6, Pierce: 0)
                {
                    Metadata = SplittingSteelShard, ContactCells = 2, PreservePierce = true, HidePredictedVisual = true,
                    EndArea = new("splitting-steel-shard", 0) { ExcludeContactTarget = true },
                },
            };

        else if (IsShatteringSteel(effect))
            p = p with
            {
                // 3.29.3c 0x141481630 starts the 140 ms flight timer at projectile launch.
                // Each projectile keeps that timer while its resolved speed changes how far it travels.
                Lifetime = ProjectileRuntime.Time(.14),
                EndArea = new("shattering-steel-cone", 0)
                {
                    ConeHalfAngle = Math.PI / 2,
                    ReplacesDirectContact = false,
                    ExcludeContactTarget = true,
                },
                EndAreaReasons = ShatteringSteelStops,
            };
        else if (effect is "LancingSteel" or "LancingSteelAltX")
            p = p with
            {
                SequentialDelay = ProjectileRuntime.Time(2d / 30),
                AimSpreadDistance = 0,
                SpreadRadians = 0,
            };

        // Arrow Nova's payload and circular volley. The child count keeps this stage's base count; the shared modifier
        // pass below adds the skill's and the support's extra arrows to it.
        if (get(Stat.ProjectilesRain) != 0 || get(Stat.SkillIsRainSkill) != 0) p = ArrowNovaChildren(p, effect == "TornadoShotAltX");

        // These player stats belong to a particular active skill, including its transfigured variants.
        int extraProjectiles = effect switch
        {
            "FreezingPulse" or "FreezingPulseAltX" or "FreezingPulseAltY" or "FreezingPulseRoyale"
                => get(Stat.FreezingPulseNumberOfAdditionalProjectiles),
            "FrostBolt" or "FrostBoltAltX" or "FrostBoltAltY" or "FrostBoltRoyale"
                => get(Stat.FrostboltNumberOfAdditionalProjectiles),
            "BlazingSalvo" or "BlazingSalvoRoyale" => get(Stat.BlazingSalvoNumberOfAdditionalProjectiles),
            "ForbiddenRite" or "ForbiddenRiteAltX" => get(Stat.ForbiddenRiteNumberOfAdditionalProjectiles),
            "SoulrendAltY" => Math.Max(0, get(Stat.BaseNumberOfProjectilesInSpiralNova) - 1),
            "VaalFireball" when get(Stat.ModifiersToNumberOfProjectilesInsteadApplyToSplitting) != 0
                => Math.Max(0, get(Stat.BaseNumberOfProjectilesInSpiralNova) - 1),
            // The Split Arrow helmet enchant is a named active-skill input: the ordinary and Vaal gems add arrows;
            // Split Arrow of Splitting converts the same count into split targets through the pass below.
            "SplitArrow" or "SplitArrowAltX" or "SplitArrowAltY" or "VaalSplitArrow"
                => get(Stat.SplitArrowNumOfAdditionalProjectiles),
            "Spark" or "SparkAltX" or "SparkAltY" or "VaalSpark"
                => get(Stat.SparkNumOfAdditionalProjectiles),
            _ => 0
        };
        int pierce = IsIceShot(effect) ? get(Stat.IceShotPiercePlus)
            : effect is "LancingSteel" or "LancingSteelAltX" ? get(Stat.PrimaryProjectileBaseTargetsToPiercePlus)
            : 0;
        bool nova = effect switch
        {
            "Spark" or "SparkAltX" or "SparkAltY" or "VaalSpark" => get(Stat.SparkProjectilesNova) != 0,
            "EtherealKnives" or "EtherealKnivesAltX" or "EtherealKnivesAltY" or "EtherealKnivesRoyale"
                => get(Stat.EtherealKnivesProjectilesNova) != 0,
            _ => false
        };
        if (nova && get(Stat.SupportParallelProjectileNumberOfPointsPerSide) == 0)
            p = p with { NativeVolley = new() { Nova = true } };
        p = GatewayProjectileModifiers.Resolve(p, get, attack, arrows, skillExtraProjectiles: extraProjectiles, skillPierce: pierce);
        if (effect == Game.VaalSplitArrowEffect)
            p = p with { ForkAfterDistance = Math.Max(0, get(Stat.ProjectilesForkAfterTravelingXUnitsDistance)) };
        if (Game.IsSpectralHelix(effect)) p = Game.SpectralHelixProfile(p, get);
        if (effect == "SoulrendAltY") p = SoulrendSpiral(p, get);
        if (Game.MovingBallLightning(effect)) p = Game.BallLightningPulses(effect, p, get);
        if (Game.IsIceSpear(effect)) p = Game.IceSpearForms(effect, p, get);
        if (IsShatteringSteel(effect) && p.ParallelOrigins is null
            && get(Stat.ActiveSkillAdditionalProjectilesFireParallelXDist) is > 0 and var parallelGap)
            p = p with
            {
                AimSpreadDistance = 0,
                SpreadRadians = 0,
                ParallelOrigins = new(p.Count / 2, parallelGap / WorldUnits.PerCell, 0),
            };
        if (IsMoltenStrike(effect, isVariantOf))
        {
            bool groundChains = get(Stat.MoltenStrikeProjectilesChainWhenImpactingGround) != 0
                && get(Stat.KeystoneBarbedTips) == 0;
            int groundChainCount = groundChains ? Math.Max(0, p.Chain + get(Stat.MoltenStrikeChainCountPlus)) : 0;
            p = p with
            {
                CannotChain = !groundChains,
                Chain = 0,
                GroundChains = groundChainCount,
                GroundBounceKeepsRange = groundChainCount > 0
            };
            int countFinal = get(Stat.ThresholdJewelMoltenStrikeDamageProjectileCountPlusPctFinal);
            if (countFinal != 0)
                p = p with { Count = Math.Max(1, (int)Math.Floor(p.Count * Math.Max(0, 1 + countFinal / 100.0))) };
        }
        if (Game.IsCreepingFrost(effect) && get(Stat.ModifiersToProjectileCountDoNotApply) != 0)
            p = p with { Count = Math.Max(1, get(Stat.BaseNumberOfProjectiles)) };
        // Its chains bounce on the ground instead of seeking another monster.
        if (IsRollingMagma(effect, isVariantOf))
            p = p with { GroundChains = p.CannotChain ? 0 : p.Chain, Chain = 0 };
        if (effect == "HolyFlameTotemAltX" && get(Stat.ModifiersToProjectileCountDoNotApply) != 0)
            p = p with { Count = Math.Max(1, get(Stat.BaseNumberOfProjectiles)) };
        // Spectral Throw pierces every enemy and flies back to the thrower, hitting again on the way back.
        if (effect is "SpectralThrow" or "SpectralThrowRoyale" or Game.VaalSpectralThrowEffect || IsSpectralThrowTrap(effect))
        {
            int repeatMs = get(Stat.SpectralThrowForgetHitListTimeOverride);
            p = p with { Pierce = -1, Returns = true,
                HitRule = repeatMs > 0
                    ? new(effect == Game.VaalSpectralThrowEffect ? ProjectileHitScope.Projectile : ProjectileHitScope.Emission,
                        ProjectileRepeat.Window, ProjectileRuntime.Time(repeatMs / 1000d))
                    : p.HitRule };
        }
        if (effect == "SpectralThrowAltX")
        {
            int repeatMs = get(Stat.SpectralThrowForgetHitListTimeOverride);
            p = p with
            {
                Returns = true,
                PierceAllOnReturn = true,
                OutboundHitLimit = 0,
                ReturnHitRule = repeatMs > 0
                    ? new(ProjectileHitScope.Projectile, ProjectileRepeat.Window, ProjectileRuntime.Time(repeatMs / 1000d)) : null
            };
        }
        if (effect == "Twister") p = p with { Pierce = -1 };
        if (IsKineticBolt(effect)) p = WithKineticBoltLegs(p);
        if (IsTornadoShot(effect))
            p = p is { CountConsumer: ProjectileCountConsumer.Children, EndEmission: { } novaEmission }
                ? p with { EndEmission = novaEmission with { Child = TornadoShotChildren(novaEmission.Child, get, effect == "TornadoShot") } }
                : TornadoShotChildren(p, get, effect == "TornadoShot");
        // The endpoint cluster uses the same already-resolved quantity as each contact cluster.
        if (p.ContactArea is { RequiresEnemyHit: false } contact && !IsIceShot(effect)) p = p with { EndArea = contact };
        p = ScaleAreas(p, effect, get, spell: !attack, isVariantOf);
        if (ResolvedHook is not { } hook) return p;
        string error = "it returned null";
        try
        {
            if (hook(effect, p, get) is { } changed)
            {
                if (ReferenceEquals(changed, p) || ProjectileLimits.Allows(changed, p)) return changed;
                error = $"it returned a profile outside ProjectileLimits (count {changed.Count}, speed {changed.Speed}, range {changed.Range})";
            }
        }
        catch (Exception ex) { error = ex.Message; }
        GameServer.Core.Diagnostics.HookFailures.Report("GatewayProjectileSkillProfiles.ResolvedHook", effect, error);
        return p;
    }

    /// <summary>Changes a skill's finished projectile profile (<see cref="Resolve"/>): receives the GrantedEffects Id,
    /// the profile and the skill's stats, and returns the profile to fire (its count, hit rules, what its areas do...). A
    /// player's release then scales the radii and placement of its areas from the skill's stats, and Kinetic Blast's and
    /// Caustic Arrow's end area is their contact area, so those are not changed here. A profile that cannot be fired or
    /// is outside <see cref="ProjectileLimits"/> gives way to the game's. Only profiles made by
    /// <see cref="Resolve"/> ask: mercenaries and monsters that use the skill do too (some take just part of the answer), while
    /// a skill with a launch of its own does not (rains of arrows, Kinetic Rain and Fusillade, Scourge Arrow, Winter Orb, Eye of
    /// Winter, Spectral Shield Throw, the ballistas, the concoctions, Wild Strike, Windburst, Somatic Shell...). Null is the
    /// game's.</summary>
    public static Func<string, ProjectileProfile, Func<uint, int>, ProjectileProfile>? ResolvedHook
    {
        get => Volatile.Read(ref s_resolvedHook);
        set
        {
            if (ReferenceEquals(Interlocked.Exchange(ref s_resolvedHook, value), value)) return;
            Interlocked.Increment(ref s_resolvedHookRevision);
            SourceRevisionClock.Bump();
        }
    }

    static Func<string, ProjectileProfile, Func<uint, int>, ProjectileProfile>? s_resolvedHook;
    static long s_resolvedHookRevision;

    // For the skill panels, whose projectile numbers come from the profile.
    internal static long ResolvedHookRevision => Volatile.Read(ref s_resolvedHookRevision);

    static ProjectileProfile SoulrendSpiral(ProjectileProfile profile, Func<uint, int> get)
    {
        int basis = get(Stat.BaseNumberOfProjectilesInSpiralNova);
        int milliseconds = get(Stat.ProjectileSpiralNovaTimeMs);
        if (basis < 2 || profile.Count < 2 || milliseconds <= 0) return profile;

        // 3.29.3c: 0x141bb6690 keeps the base angular step when supports add bolts and scales the
        // total duration by the final projectile count. 0x141bb6940 distributes the wait across the gaps.
        double radians = Math.PI / 180;
        double start = get(Stat.ProjectileSpiralNovaStartingAngleOffset) * radians;
        double step = get(Stat.ProjectileSpiralNovaAngle) * radians / (basis - 1);
        double duration = milliseconds / 1000d * profile.Count / basis;
        var angles = new double[profile.Count];
        for (int i = 0; i < angles.Length; i++) angles[i] = start + i * step;
        return profile with
        {
            SequentialDelay = ProjectileRuntime.Time(duration / (profile.Count - 1)),
            NativeVolley = new() { Angles = angles },
        };
    }

    public static ProjectileProfile WithKineticBoltLegs(ProjectileProfile parent, ushort sequence = 0)
    {
        var secondary = KineticBoltSecondary(parent);
        return parent with
        {
            // Native ZigZagProjectile (0x141a8ce97..0x141a8ced8) adds the volley index for all multi-projectile fans
            // (LMP/GMP/Kinetic Bolt of Fragmentation), not only sequential Barrage volleys.
            Legs = i => new KineticBoltLegs(sequence, i, parent.ZigZags,
                parent.Speed, parent.Range, secondary),
            LegLeash = 0
        };
    }

    public static ProjectileProfile KineticBoltSecondary(ProjectileProfile parent) => parent with
    {
        Id = "Metadata/Projectiles/ZigZagSecondaryWandProjectile",
        Count = 1,
        NativeVolley = null,
        SpreadRadians = 0,
        AimSpreadDistance = 0,
        SequentialDelay = 0,
        CountConsumer = ProjectileCountConsumer.Primary,
        Returns = false,
        ReturnChancePercent = 0,
        ReturnRolls = null,
        CannotReturn = true,
        ZigZags = 0,
        Legs = null,
        LegLeash = 0,
        HidePredictedVisual = true
    };

    static bool IsTornadoShot(string effect) => effect is "TornadoShot" or "TornadoShotAltY";

    // The client predicts the primary arrow and its terminal group itself (Frida: seven local and seven server
    // TornadoShotArrow objects for one use), so the server sends no object for either and only simulates the damage.
    // The group is three TornadoShotSecondaryArrow flights around the client's terminal RNG base ray, so both sides
    // fan out the same way (TornadoShotBaseDirection).
    static ProjectileProfile TornadoShotChildren(ProjectileProfile parent, Func<uint, int> get, bool shareChainTargets)
    {
        int count = Math.Clamp(get(Stat.TornadoShotNumOfSecondaryProjectiles) is > 0 and var n ? n : 3, 1, 256);
        var child = parent with
        {
            Id = "Metadata/Projectiles/TornadoShotSecondaryArrow",
            Count = count,
            NativeVolley = null,
            SpreadRadians = 0,
            AimSpreadDistance = 0,
            Range = SystemSettings.Default.ProjectileMaximumRangeCells,
            // Client trace: the secondary action's final callback caps at 300 ms, so projectile speed sets the range.
            Lifetime = ProjectileRuntime.Time(.3),
            SequentialDelay = 0,
            CountConsumer = ProjectileCountConsumer.Primary,
            Pierce = parent.Pierce, Fork = parent.Fork, Chain = parent.Chain, Split = 0,
            ForkExtraProjectileChancePercent = parent.ForkExtraProjectileChancePercent,
            CannotPierce = parent.CannotPierce, CannotFork = parent.CannotFork, CannotChain = parent.CannotChain,
            CannotSplit = parent.CannotSplit,
            Returns = false, ReturnChancePercent = 0, ReturnRolls = null, CannotReturn = true,
            EndEmission = null, TravelEmission = null, Pulse = null,
            EndArea = null, EndAreaReasons = null, EndAreaOnReturnTurnaround = false, ContactArea = null,
            ContactTargets = null, Lobbed = false, Legs = null, LegLeash = 0, GroundChains = 0,
            FormChange = null, SplitForm = null, SplitOnTerrain = false,
            HideVisual = true, SkipDeniedContacts = true, RememberMissedContacts = true
        };
        return parent with
        {
            // Client +0x330 bit 0x4: the ordinary primary arrow pierces before its terminal child group. The negative
            // sentinel is the runtime's never-decrementing pierce and the panel's virtual_always_pierce.
            Pierce = parent.CannotPierce ? 0 : -1,
            // The client draws its own primary arrow; a server object would be a second arrow from the bow contact.
            HideVisual = true,
            EndEmission = new(child, Radial: true, BaseDirection: TornadoShotBaseDirection) { ShareChainTargets = shareChainTargets }
        };
    }

    // The client's terminal RNG (0x1419c73c0) seeds [sequence, mother-derived byte, owner, repeats left,
    // secondary-release byte, 0, 0, 0]. A fresh mother's derived byte is 2, and each arrow of a volley adds its index.
    // The radial emitter then spaces children around that sampled base ray with no extra phase.
    public static ProjectileVector TornadoShotBaseDirection(ushort sequence, uint derived, uint owner, uint repeats)
    {
        var random = new AnimationVariantSelector.NativeRandom([sequence, derived, owner, repeats, 0, 0, 0, 0]);
        uint sample = TornadoBounded(ref random, 7001);
        float phi = (float)sample / 7000f * 6.283180236816406f;
        return new(MathF.Sin(phi), -MathF.Cos(phi));
    }

    static ProjectileVector TornadoShotBaseDirection(ProjectileEntity parent) =>
        TornadoShotBaseDirection(parent.Use.Sequence, (uint)(2 + parent.ContinuationIndex), parent.Use.Owner.Id,
            parent.Use.RepeatsLeft);

    internal static Func<float> KineticBlastPlacementRandom(ProjectileEntity source, int index)
    {
        var random = new AnimationVariantSelector.NativeRandom([source.Use.Sequence, (byte)(index + 2),
            source.Use.Owner.Id, source.Use.RepeatsLeft, 0, 0, 0, 0]);
        return () => TornadoBounded(ref random, 2001) / 2000f;
    }

    // The native bounded draw (0x1404d0990): reject the incomplete top bucket, then take the remainder.
    static uint TornadoBounded(ref AnimationVariantSelector.NativeRandom random, uint exclusiveMax)
    {
        ulong limit = (1UL << 32) / exclusiveMax * exclusiveMax;
        while (true)
        {
            uint value = random.NextUInt();
            if (value < limit) return value % exclusiveMax;
        }
    }

    // Arrow Nova (support projectiles_rain + skill_is_rain_skill): the supported bow attack fires one payload arrow
    // that lands at the aim and releases the skill's whole volley in a circle from there. Frida 2026-11-04 (Split
    // Arrow, 18 arrows): all children started on one cell and the directions were exactly 20 degrees apart, the first
    // on the aim ray; the client drew both the payload and the children, and the payload dealt no damage.
    static ProjectileProfile ArrowNovaChildren(ProjectileProfile parent, bool cloudburst)
    {
        var child = parent with
        {
            // Keep the base count, contact/terminal areas and return behavior of the skill's normal arrows.
            NativeVolley = null, SpreadRadians = 0, AimSpreadDistance = 0,
            // The client draws these itself (Frida 2026-11-04: the 18 SplitArrowDefault children were client objects),
            // so a server object would be a second, later volley at the landing cell.
            HideVisual = true,
            CountConsumer = ProjectileCountConsumer.Primary,
            DirectDamage = true, Lobbed = false,
            EndEmission = null, TravelEmission = null, Pulse = null,
            EndAreaOnReturnTurnaround = false, Legs = null, LegLeash = 0, GroundChains = 0,
            FormChange = null, SplitForm = null, SplitOnTerrain = false
        };
        return parent with
        {
            // One payload arrow: no hits, no contacts, and no server object (the official server sends none; the
            // parabola was ours). The rain rig and its attached arrow art carry the visual; the children stay hidden.
            Count = 1, CountConsumer = ProjectileCountConsumer.Children,
            DirectDamage = false, HideVisual = true, Lobbed = true, ArcHeight = 200,
            Pierce = 0, CannotPierce = true, Fork = 0, Chain = 0, Split = 0, CannotSplit = true,
            Returns = false, ReturnChancePercent = 0, ReturnRolls = null, CannotReturn = true,
            EndArea = null, EndAreaReasons = null, EndAreaOnReturnTurnaround = false,
            ContactArea = null, ContactTargets = null,
            // The first ray is the aim direction. Keep the circular release inside one server tick.
            EndEmission = new(child, Radial: true)
            {
                Delay = ProjectileRuntime.Time(cloudburst ? 0.250 : 0.221),
                LaunchWindow = ProjectileRuntime.TickQuanta,
            }
        };
    }

    public static ProjectileProfile ScaleAreas(ProjectileProfile p, string effect, Func<uint, int> get, bool spell,
        Func<string, bool>? isVariantOf = null) =>
        ScaleAreas(p, effect, get, spell, 1, isVariantOf);

    internal static ProjectileProfile ScaleAreas(ProjectileProfile p, string effect, Func<uint, int> get, bool spell,
        double areaMore, Func<string, bool>? isVariantOf = null)
    {
        int Value(uint key, int fallback) => get(key) is > 0 and var value ? value : fallback;
        if (Game.MovingBallLightning(effect) && p.Pulse is { } pulse)
        {
            int basis = Value(Stat.ActiveSkillBaseAreaOfEffectRadius, effect == "BallLightningRoyale" ? 18 : 20);
            return p with { Pulse = pulse with { Radius = SkillArea.Radius(basis, get, spell, areaMore) } };
        }
        if (IsKineticBlast(effect) && p.ContactArea is { } contact)
        {
            bool clustering = effect == "KineticBlastAltX";
            int blast = SkillArea.Radius(Value(Stat.ActiveSkillBaseAreaOfEffectRadius, clustering ? 19 : 14), get, spell, areaMore);
            int placement = SkillArea.Radius(Value(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius, clustering ? 28 : 20), get, spell, areaMore);
            // Centers lie on the scaled placement circle; only the angle is sampled within each sector.
            var area = contact with { Radius = blast, Offset = placement, MinimumOffset = placement };
            return p with { ContactArea = area, EndArea = area };
        }
        if (IsLightningArrow(effect) && p.ContactTargets is { } targets)
            return p with { ContactTargets = targets with
                { Radius = SkillArea.Radius(Value(Stat.ActiveSkillBaseAreaOfEffectRadius, 18), get, spell, areaMore) } };
        if (effect == Game.VaalBurningArrowEffect && p.ContactArea is { } burningArrow)
            return p with { ContactArea = burningArrow with
                { Radius = SkillArea.Radius(SkillArea.BaseRadius(effect, get), get, spell, areaMore) } };
        if (effect == Game.SpectrumHitEffect && p.ContactArea is { } spectrum)
            return p with { ContactArea = spectrum with { Radius = SkillArea.Radius(SkillArea.BaseRadius(effect, get), get, spell, areaMore) } };
        if (IsIceShot(effect) && p.ContactArea is { } iceCone)
        {
            int AreaStat(uint key) => key == SkillArea.BaseIncreased
                ? ActorScale.Add(key, get(key), get(Stat.IceShotRadiusPlusPct)) : get(key);
            int basis = Value(Stat.ActiveSkillBaseAreaOfEffectRadius, effect == "IceShotAltX" ? 26 : 24);
            return p with { ContactArea = iceCone with { Radius = SkillArea.Radius(basis, AreaStat, spell, areaMore) } };
        }
        if (IsMoltenStrike(effect, isVariantOf) && p.EndArea is { } moltenArea)
        {
            int AreaStat(uint name) => name == SkillArea.BaseIncreased
                ? get(name) + get(Stat.MoltenStrikeRadiusPlusPct) : get(name);
            int baseRadius = Value(Stat.ActiveSkillBaseAreaOfEffectRadius, 9);
            return p with { EndArea = moltenArea with { Radius = SkillArea.Radius(baseRadius, AreaStat, spell, areaMore) } };
        }
        // The gem has no radius stat; Path of Building gives Essence Drain a base radius of 8.
        if (IsEssenceDrain(effect) && p.EndArea is { } drainArea)
            return p with { EndArea = drainArea with
                { Radius = SkillArea.Radius(Value(Stat.ActiveSkillBaseAreaOfEffectRadius, 8), get, spell, areaMore) } };
        if (IsForbiddenRite(effect) && p.EndArea is { } riteArea)
            return p with { EndArea = riteArea with
                { Radius = SkillArea.Radius(Value(Stat.ActiveSkillBaseAreaOfEffectRadius, 8), get, spell, areaMore) } };
        if (IsCausticArrow(effect) && p.ContactArea is { } causticArea)
        {
            int AreaStat(uint name) => name == SkillArea.BaseIncreased
                ? get(name) + get(Stat.CausticArrowRadiusPlusPct) : get(name);
            int baseRadius = Value(Stat.CausticArrowExplodeOnHitBaseAreaOfEffectRadius, 12);
            var scaled = causticArea with { Radius = SkillArea.Radius(baseRadius, AreaStat, spell, areaMore) };
            return p with { ContactArea = scaled, EndArea = scaled };
        }
        if (Game.IsPyroclastMine(effect) && p.EndArea is { } pyroclast)
            return p with { EndArea = pyroclast with { Radius = SkillArea.Radius(12, get, spell, areaMore) } };
        if (IsSplittingSteel(effect) && p.EndArea is { } splitArea && p.SplitForm is { EndArea: { } shardArea } splitForm)
        {
            int basis = SkillArea.BaseRadius(effect, get);
            double shardMore = Math.Max(0, 1 + get(Stat.SplittingSteelAreaPlusPctFinalAfterSplitting) / 100d);
            return p with
            {
                EndArea = splitArea with { Radius = SkillArea.Radius(basis, get, spell, areaMore) },
                SplitForm = splitForm with { EndArea = shardArea with { Radius = SkillArea.Radius(basis, get, spell, areaMore * shardMore) } },
            };
        }
        if (p.EndArea is { } terminal)
        {
            int basis = SkillArea.BaseRadius(effect, get);
            terminal = terminal with { Radius = SkillArea.Radius(basis, get, spell, areaMore) };
            if (terminal.Stage == "fireball-explosion"
                && get(Stat.FireballBaseRadiusUpToPlusAtLongerRanges) is int maxTravelBonus and not 0)
            {
                // The client adds flat base radius before area scaling and reaches the full bonus at 50 cells.
                terminal = terminal with { RadiusForTravel = distance => SkillArea.Radius(
                    basis + (int)(Math.Clamp((float)distance / 50, 0, 1) * maxTravelBonus), get, spell, areaMore) };
            }
            return p with { EndArea = terminal };
        }
        return p;
    }
}
