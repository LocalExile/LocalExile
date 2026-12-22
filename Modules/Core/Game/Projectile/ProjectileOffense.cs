using GameServer.Core.Projectiles;
using GameServer.Core.World;


/// <summary>Damage outputs captured for a target condition at release. A null
/// <see cref="ProjectileOffense.VsBlinded"/> means the shot has no frozen alternate and must stay on its normal
/// damage if the target later becomes Blinded.</summary>
public sealed record ProjectileOffenseAlternate(DamagePacket Hit, DamagePacket? AreaHit, MonsterIgnites.Settings Ignite,
    MonsterIgnites.Settings Bleed, MonsterPoisons.Settings Poison);

/// <summary>Frozen offensive inputs. Targets, including evasion and resistance, are resolved at contact.</summary>
public sealed record ProjectileOffense(DamagePacket Hit, bool Spell, int Accuracy, int CriticalChance,
    int CriticalMultiplier, string Label)
{
    internal Game.ArrowDistanceCritical? DistanceCritical { get; init; }
    public bool WeaponAttack { get; init; }
    internal bool FiresWandProjectiles { get; init; }
    internal bool OwnerAttackProjectile { get; init; }
    internal bool DirectAttackContact { get; init; }
    internal bool Secondary { get; init; }
    internal bool FinalSpellRepeat { get; init; }
    /// <summary>The skill's damage source, set at release; the contact's hit is reported under it.</summary>
    internal DamageSource? Source { get; init; }
    public GameServer.Core.Protocol.Instance.Item? SkeletonWeaponContactSource { get; init; }
    /// <summary>Whether an attack hit counts as a projectile attack (false for non-projectile rains and secondary explosions).</summary>
    public bool? ProjectileAttack { get; init; }
    public Game.TinctureKillBonus? TinctureKill { get; init; }
    public bool NoExtraCriticalDamage { get; init; }
    internal Game.TargetCriticalBonuses TargetCritical { get; init; }
    /// <summary>An optional encounter owner; expired owners cannot commit further contacts.</summary>
    public IReadOnlyDictionary<uint, int>? ActualCaster { get; init; }
    public SpawnedMonster? BrandedTarget { get; init; }
    public object? Owner { get; init; }
    public bool IntimidatingCryExerted { get; init; }
    internal int OtherWarcryExertions { get; init; }
    internal int? RallyingDamage { get; init; }
    public double HitProfileMore { get; init; } = 1;
    public double AilmentProfileMore { get; init; } = 1;
    public double DotProfileMore { get; init; } = 1;
    public Func<bool>? Valid { get; init; }
    public DamagePacket? AreaHit { get; init; }
    internal sealed record AreaAilments(MonsterIgnites.Settings Ignite, MonsterIgnites.Settings Bleed, MonsterPoisons.Settings Poison);
    internal AreaAilments? ConeAilments { get; init; }
    internal AreaAilments? BlindedConeAilments { get; init; }
    internal Game.ForbiddenRiteCast? ForbiddenRite { get; init; }
    internal Action<SpawnedMonster, double>? CrystalfallContact { get; init; }
    public Penetration.PerType Penetration { get; init; }
    public HitResistances.Mods ResistanceMods { get; init; }
    public int ImpaleChance { get; init; }
    /// <summary>The ignite its hits can inflict, captured at release (MonsterIgnites); the default ignites nothing.</summary>
    public MonsterIgnites.Settings Ignite { get; init; }
    /// <summary>The bleed an attack's hits can inflict, captured at release (MonsterBleeds); the default bleeds nothing.</summary>
    public MonsterIgnites.Settings Bleed { get; init; }
    /// <summary>The maim chance an attack's hits can inflict, captured at release; the default maims nothing.</summary>
    public int MaimChance { get; init; }
    internal int MaimMovementSlowPct { get; init; }
    /// <summary>The poison damage and duration its hits deal, captured at release (MonsterPoisons); the default poisons
    /// nothing.</summary>
    public MonsterPoisons.Settings Poison { get; init; }
    /// <summary>The poison rules a Crucible weapon tree granted the released skill by name (SkillPoisonStats): its
    /// whole hit can poison, and its poisons may deal 100% more damage. The default grants neither.</summary>
    public SkillPoisonStats PoisonSkill { get; init; }
    public MonsterEssenceDrain.Cast? EssenceDrain { get; init; }

    public DamageOverTime? TrarthusBurn { get; init; }
    internal DamageOverTime? ConflagrationBurn { get; init; }
    internal MonsterContagion.Cast? Soulrend { get; init; }
    internal Game.FleshrendCast? Fleshrend { get; init; }
    internal double GhorrDotMore { get; init; } = 1;
    /// <summary>Caustic Arrow's non-stacking caustic ground cloud, spawned at every arrow impact and end (CausticClouds.cs).</summary>
    public sealed record CausticCloudSpec(int Radius, double Duration, double Dps, int ArtVariation);
    public CausticCloudSpec? CausticCloud { get; init; }
    public CausticCloudSpec? CausticTrail { get; init; }
    public sealed record GroundBladeSpec(int EveryProjectile, int Maximum, long Lifetime);
    public GroundBladeSpec? GroundBlade { get; init; }
    internal Game.UnearthCorpse? Unearth { get; init; }
    public Game.ExplosiveFuseSpec? ExplosiveFuse { get; init; }
    internal Game.ExplosiveFuses? ExplosiveBlast { get; init; }
    public Game.EnsnareSpec? Ensnare { get; init; }
    internal Game.ElectrocutionSpec? Electrocution { get; init; }
    internal Game.VenomGyreCapture? VenomGyre { get; init; }
    internal Game.FusilladeCast? Fusillade { get; init; }
    internal Action<(int X, int Y), double>? VoidShotArrival { get; init; }
    // Only the base settings can differ on a critical hit. Keep the two optional values and their
    // shared mastery percentages inline so copying a shot never allocates a separate Impale profile.
    readonly ImpaleStats.Settings impaleSettings, criticalImpaleSettings;
    readonly bool hasImpaleSettings, hasCriticalImpaleSettings;
    public ImpaleStats.Settings? ImpaleSettings
    {
        get => hasImpaleSettings ? impaleSettings : null;
        init { impaleSettings = value.GetValueOrDefault(); hasImpaleSettings = value.HasValue; }
    }
    public ImpaleStats.Settings? CriticalImpaleSettings
    {
        get => hasCriticalImpaleSettings ? criticalImpaleSettings : null;
        init { criticalImpaleSettings = value.GetValueOrDefault(); hasCriticalImpaleSettings = value.HasValue; }
    }
    internal readonly struct ImpaleModifiers(Game.ImpaleRules rules)
    {
        readonly int matureEffect = rules.MatureEffectPercent;
        readonly int nonImpaledEffect = rules.NonImpaledEffectPercent;
        // WeaponImpaleRules caps all five percentages at 100.
        readonly byte consumeAll = (byte)rules.ConsumeAllChance;
        readonly byte doNotConsume = (byte)rules.DoNotConsumeHitChance;
        readonly byte additional = (byte)rules.AdditionalImpaleChance;
        readonly byte ignore = (byte)rules.IgnorePhysReductionChance;
        readonly byte overwhelm = (byte)rules.OverwhelmPhysReductionPct;
        internal Game.ImpaleRules WithBase(ImpaleStats.Settings settings) =>
            new(settings, nonImpaledEffect, consumeAll, doNotConsume, additional, ignore, overwhelm, matureEffect);
    }
    internal ImpaleModifiers ImpaleMasteries { get; init; }
    internal Game.ImpaleRules ImpaleFor(bool critical) =>
        ImpaleMasteries.WithBase(critical && hasCriticalImpaleSettings ? criticalImpaleSettings
            : hasImpaleSettings ? impaleSettings : new(ImpaleChance));
    public AttackAccuracyProfile? AccuracyProfile { get; init; }
    public SkillCriticalRoll? CriticalRoll { get; init; }
    /// <summary>Released by the player's own totem: its kills are the player's own device's (OwnedKills).</summary>
    public bool FromTotem { get; init; }
    /// <summary>Thrown by a trap or mine: Bear Trap's damage taken from traps and mines applies (MonsterTakesTrapOrMineHit).</summary>
    public bool FromTrapOrMine { get; init; }
    public bool FromMine { get; init; }
    internal bool FreezingPulseFalloff { get; init; }
    internal int RemainingChainDamagePercent { get; init; }
    internal int CompletedChainDamagePercent { get; init; }
    internal ProjectileDistanceDamage DistanceDamage { get; init; }
    internal int CloseArrowHitMorePct { get; init; }
    internal int DamageIncreasePerChain { get; init; }
    internal int DamageIncreasePerRemainingChain { get; init; }
    internal int DamageIncreasePerPreviousHit { get; init; }
    internal int DamageIncreasePerPierce { get; init; }
    /// <summary>The local stats of the weapon an attack was made with (HitRollModifiers.ForWeapon); null for a spell.</summary>
    public IReadOnlyDictionary<uint, int>? WeaponLocal { get; init; }
    internal bool OffHandWeapon { get; init; }
    internal Game.LinkedTriggerSource? FreezingBowTrigger { get; init; }
    public string? WeaponClass { get; init; }
    public LeechSources Leech { get; init; } = new(DamagePacket.Empty, DamagePacket.Empty, DamagePacket.Empty);
    public int Effect { get; init; } = -1;
    public ushort SourceSkill { get; init; }
    public Game.LinkedTriggerSource? CriticalTrigger { get; init; }
    internal Game.WeaponHitTrigger[]? WeaponHitTriggers { get; init; }
    internal Game.BowKillTrigger? BowKillTrigger { get; init; }
    internal Game.SupportedGem? KineticFluxDriver { get; init; }
    internal Game.SupportedGem? VoidstormDriver { get; init; }
    public long? RampageEpoch { get; init; }
    public RampageCatalog.SkillLevel? RampageSkill { get; init; }
    internal double RampageAddedEffectiveness { get; init; } = 1;
    public int Level { get; init; } = 1;
    /// <summary>The skill's gem type, for the art its worn skill effects pick.</summary>
    public uint Gem { get; init; }
    public int Quality { get; init; }
    public int AccuracyMoreUnique { get; init; }
    public int AccuracyMoreClose { get; init; }
    public int LocalStunThresholdReduction { get; init; }
    public bool AlwaysHits { get; init; }
    /// <summary>A hybrid strike's melee victim cannot also take that strike's projectile damage.</summary>
    public GameServer.Core.Projectiles.ProjectileActorKey? ExcludedTarget { get; init; }
    public bool FarShot { get; init; }
    public bool PointBlank { get; init; }
    internal int FarArrowHitMorePct { get; init; }
    public double ReturnMultiplier { get; init; } = 1;
    public int DamageMorePerGroundBounce { get; init; }
    public int DamageMoreAfterPierce { get; init; }
    public int DamageMorePerElementalAilment { get; init; }
    public sealed class LancingSteelHitSeries(double repeatMultiplier)
    {
        public readonly HashSet<ProjectileActorKey> Targets = [];
        public double RepeatMultiplier { get; } = repeatMultiplier;
    }

    internal LancingSteelHitSeries? LancingSteelHits { get; init; }
    internal double ShatteringSteelAmmoHitBonus { get; init; }
    public BlindHitInput Blind { get; init; }
    /// <summary>The hit, area hit and damaging ailments captured with the conditional increased damage against a
    /// Blinded target, or null when the shot has none.</summary>
    public ProjectileOffenseAlternate? VsBlinded { get; init; }
    public SpiderDamageSource? Spider { get; init; }
    public SpiderDamageSource? SpiderArea { get; init; }
    public int? SecondFormCriticalChance { get; init; }
    internal sealed record FormCriticalOptions(int? VsBlinded, Game.GroundCritical? VsGround, int MultiplierPlus);
    internal FormCriticalOptions? SecondFormOptions { get; init; }
    /// <summary>The chance against a target the player has Blinded (Program.CriticalChanceOn), or null.</summary>
    public int? VsBlindedCriticalChance { get; init; }
    /// <summary>The chances against a target on the player's profane or consecrated ground (Game.GroundCritical), or null.</summary>
    public Game.GroundCritical? VsGroundCriticalChance { get; init; }
    public string? AreaVisual { get; init; }
    public string? FlightVisual { get; init; }
    internal uint? MirageAttacker { get; init; }
    public Game.SupportedGem? MirageSource { get; init; }
    /// <summary>A Mirage Archer's shot: damage it deals later (Caustic Arrow's ground) takes the mirage's less damage.</summary>
    public bool Mirage { get; init; }
    /// <summary>The client spawns this use's primary projectiles itself (its own skill use), so the server sends no object
    /// for them; continuation children still get one.</summary>
    public bool ClientPredicted { get; init; }
    /// <summary>Released by the player's ordinary gem action, whose animation can supply the flight visual.</summary>
    public bool PlayerAction { get; init; }
    public Game.ProjectilePresentation? Presentation { get; init; }
    /// <summary>Send S→C 0x1af on each contact (the target's blood and particles), as the melee default attack does.
    /// <see cref="ActionSequence"/> is the shot's action, so the client matches the package to it (kind 3,
    /// action-hit-packet-3.29.3b.md §3); without one the fabricated 0xffff still plays immediately.</summary>
    public bool HitPacket { get; init; }
    // A retired device may no longer be the flight's presentation emitter.
    internal uint? KillerId { get; init; }

    // Per-volley contact caches: a multi-hit projectile volley shares the same offense record and player stats,
    // so hit roll modifiers, cull rules, outgoing-damage hook cache, and ailment context are computed once per snapshot.
    internal sealed class ContactCache
    {
        public IReadOnlyDictionary<uint, int>? PlayerStats;
        public long StatsVersion = -1;
        public HitRollModifiers BaseRolls;
        public HitRollModifiers AreaRolls;
        public HitRollModifiers FinalRepeatBaseRolls;
        public HitRollModifiers FinalRepeatAreaRolls;
        public byte RollsMask; // bit 0 = !final&!area, 1 = !final&area, 2 = final&!area, 3 = final&area
        public long CriticalDoubleDamage;
        public int OverwhelmPhys;
        public GameEvents.OutgoingDamageCache? OutgoingDamage;
        public Game.Cull CullNormal;
        public Game.Cull CullCrit;
        public bool HasCull;
        public LeechSources ClawLeech = default!;
        public bool HasClawLeech;
        public bool CloseRangeBowKnockbackStat;
        public bool WeaponAllDamageChills;
        public int WeaponWitherChance;
        public bool HasWeaponFlags;
        public IReadOnlyDictionary<uint, int>? AilmentSkillStats;
        public BlindHitInput WeaponHandBlind;
        public Game.AttackAilmentGains AttackGains;
        public object? AilmentContext;
        public double AilmentContextArea = double.NaN;
        public int AilmentGalvanicChance;
        public int AilmentGalvanicDuration;
        public int AilmentEffectRulesRev;
        public int AilmentEffectConfigureVer;
        public long AilmentCombatEventsRev;
        public int AilmentMonstersVersion;
        public long AilmentGemContent;
        public long AilmentItemChanges;
        public bool AilmentCorruptingFever;
    }

    // External weak cache keyed by reference identity so record value equality, GetHashCode, and `with`-clones
    // stay strictly immutable and isolated across clones, and hot-reload drops the cache via RuleTable.
    static readonly RuleTable<ProjectileOffense, ContactCache> ContactCaches = new();
    internal ContactCache GetContactCache(IReadOnlyDictionary<uint, int> playerStats, long statsVersion = -1, bool immutableCaster = false)
    {
        if (ContactCaches.TryGetValue(this, out var cache)
            && ReferenceEquals(cache.PlayerStats, playerStats)
            && (immutableCaster ? cache.StatsVersion < 0 : statsVersion >= 0 && cache.StatsVersion == statsVersion))
            return cache;
        cache = new ContactCache { PlayerStats = playerStats, StatsVersion = immutableCaster ? -1L : statsVersion };
        ContactCaches.AddOrUpdate(this, cache);
        return cache;
    }
    public ushort? ActionSequence { get; init; }
    public IReadOnlyDictionary<uint, int> SkillStats { get; init; } = new Dictionary<uint, int>();
    internal int ArtVariation { get; init; }
    internal int ScourgePods { get; init; }
    internal bool ScourgePodsPerProjectile { get; init; }
    internal Game.SomaticShellApplications? SomaticApplications { get; init; }
    internal bool BypassesSomaticShell { get; init; }
    internal int SkillResistanceInversionChance { get; init; }
    /// <summary>The use's once-per-use grants (the Frenzy gem's charge), shared by its volley: the first enemy hit
    /// claims them.</summary>
    public UseOnce? FirstHit { get; init; }
    internal Game.TraumaUse? Trauma { get; init; }
    internal Game.SupportedGem? TraumaSource { get; init; }

    /// <summary>Selects the frozen output for the target's state before this hit's side effects, without recapturing
    /// release inputs or drawing random numbers.</summary>
    public ProjectileOffense Against(bool targetWasBlinded, int webs = 0, bool ignited = false, bool bleeding = false, bool lowLife = false)
        => Against(targetWasBlinded, webs, ignited, bleeding, lowLife, maimed: false);

    internal ProjectileOffense Against(bool targetWasBlinded, int webs, bool ignited, bool bleeding, bool lowLife, bool maimed,
        Game.TargetContact contact = default, bool? areaContact = null, TargetStateEffects targetEffects = default,
        Random? random = null)
    {
        var cone = areaContact is true ? ConeAilments : null;
        if ((cone is null ? Spider : SpiderArea) is { } spider
            && Game.ProjectileTargetChangesDamage(spider, targetWasBlinded, webs, ignited, bleeding, lowLife, maimed, contact, targetEffects))
        {
            var profile = Game.SpiderDamageProfile(spider, webs, targetWasBlinded, ignited, bleeding, lowLife, maimed,
                contact: contact, evaluatedEffects: targetEffects, random: random);
            if (cone is not null)
                return this with { AreaHit = profile.Hit.Scale(HitProfileMore),
                    Ignite = Scale(profile.Ignite, AilmentProfileMore), Bleed = Scale(profile.Bleed, AilmentProfileMore),
                    Poison = Scale(profile.Poison, AilmentProfileMore) };
            var areaHit = areaContact is not false && SpiderArea is { } area
                ? Game.SpiderDamageProfile(area, webs, targetWasBlinded, ignited, bleeding, lowLife, maimed,
                    contact: contact, hitOnly: true, evaluatedEffects: targetEffects, random: random).Hit.Scale(HitProfileMore) : AreaHit;
            return this with { Hit = profile.Hit.Scale(HitProfileMore), AreaHit = areaHit,
                Ignite = Scale(profile.Ignite, AilmentProfileMore), Bleed = Scale(profile.Bleed, AilmentProfileMore),
                Poison = Scale(profile.Poison, AilmentProfileMore) };
        }
        if (cone is not null)
        {
            if (targetWasBlinded && BlindedConeAilments is { } blinded) cone = blinded;
            return this with
            {
                AreaHit = targetWasBlinded && VsBlinded?.AreaHit is { } hit ? hit.Scale(HitProfileMore) : AreaHit,
                Ignite = Scale(cone.Ignite, AilmentProfileMore), Bleed = Scale(cone.Bleed, AilmentProfileMore),
                Poison = Scale(cone.Poison, AilmentProfileMore),
            };
        }
        return targetWasBlinded && VsBlinded is { } alternate ? this with
        {
            Hit = alternate.Hit.Scale(HitProfileMore),
            AreaHit = alternate.AreaHit?.Scale(HitProfileMore),
            Ignite = Scale(alternate.Ignite, AilmentProfileMore),
            Bleed = Scale(alternate.Bleed, AilmentProfileMore),
            Poison = Scale(alternate.Poison, AilmentProfileMore),
        }
        : this;
    }

    public ProjectileOffense ScaleDamage(double more) => more == 1 ? this : this with
    {
        Hit = Hit.Scale(more), AreaHit = AreaHit?.Scale(more),
        HitProfileMore = HitProfileMore * more, AilmentProfileMore = AilmentProfileMore * more,
        DotProfileMore = DotProfileMore * more,
        Ignite = Scale(Ignite, more), Bleed = Scale(Bleed, more), Poison = Scale(Poison, more),
        Soulrend = Soulrend is { } cast ? cast with { DamagePerSecond = cast.DamagePerSecond * more } : null,
    };

    public ProjectileOffense ScaleHitAndAilmentDamage(double more) => more == 1 ? this : this with
    {
        Hit = Hit.Scale(more), AreaHit = AreaHit?.Scale(more),
        HitProfileMore = HitProfileMore * more, AilmentProfileMore = AilmentProfileMore * more,
        Ignite = Scale(Ignite, more), Bleed = Scale(Bleed, more), Poison = Scale(Poison, more),
    };

    static MonsterIgnites.Settings Scale(MonsterIgnites.Settings value, double more) => value.ScaleDamage(more);

    static MonsterPoisons.Settings Scale(MonsterPoisons.Settings value, double more) => value.ScaleDamage(more);
}

internal readonly record struct ProjectileDistanceDamage(long FarIncrease, int NearIncrease)
{
    internal bool HasIncrease => FarIncrease != 0 || NearIncrease != 0;

    internal static ProjectileDistanceDamage Capture(Func<uint, int> get, bool arrow) =>
        new((long)get(Stat.ProjectileDamagePlusPctMaxAsDistanceTravelledIncreases)
            + (arrow ? get(Stat.ArrowDamagePlusPctMaxAsDistanceTravelledIncreases) : 0),
            get(Stat.ProjectileDamagePlusPctMaxBeforeDistanceIncrease));

    internal long IncreasedHit(double distance)
    {
        double far = Math.Clamp((distance - 35) / 35, 0, 1);
        return (long)(FarIncrease * far + NearIncrease * (1 - far));
    }
}

/// <summary>Claimed once by whichever of a use's projectiles hits first.</summary>
public sealed class UseOnce
{
    int claimed;
    public bool Claim() => Interlocked.Exchange(ref claimed, 1) == 0;
}
