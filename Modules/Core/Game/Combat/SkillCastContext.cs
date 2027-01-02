using GameServer.Core.Protocol.Instance;
using DamagePacket = GameServer.Core.World.DamagePacket;
using HitResistances = GameServer.Core.World.HitResistances;

public static partial class Game
{
    /// <summary>
    /// Immutable per-use modifier overlay (<c>UseOverlay</c>) carried by <see cref="SkillCastContext"/> across the
    /// composable skill execution stages (Admission -&gt; Snapshot/UseOverlay -&gt; Target Selection -&gt; Delivery -&gt; Hit/Settlement).
    /// </summary>
    sealed record SkillUseModifiers
    {
        public static readonly SkillUseModifiers Default = new();

        // Damage & ailment multipliers / flat additions
        public double DamageMore { get; init; } = 1;
        public double HitAndAilmentMore { get; init; } = 1;
        public double HitMore { get; init; } = 1;
        public double SpellMore { get; init; } = 1;
        public double AilmentMore { get; init; } = 1;
        public double DecayMore { get; init; } = 1;
        public long PrepaidRawExtra { get; init; }
        public long BaseChaos { get; init; }
        public int ScaledBlastChaos { get; init; }
        public DamagePacket? BaseExtra { get; init; }
        public long ExtraDamageIncreased { get; init; }

        // Area, hand & melee shape overlays
        public bool? Melee { get; init; }
        public int? RadiusOverride { get; init; }
        public double RadiusMore { get; init; } = 1;
        public ImmolationChargeAdmission? ImmolationUse { get; init; }
        public int FistArea { get; init; }
        public bool NearbyOnly { get; init; }
        public bool AllowMeleeSplash { get; init; } = true;
        public bool OffHandWeapon { get; init; }

        // Critical, stun, knockback & ailment overlays
        public SkillCriticalRoll? CriticalRoll { get; init; }
        public int ExtraCriticalIncrease { get; init; }
        public int ExtraCriticalMultiplier { get; init; }
        public bool ForceCritical { get; init; }
        public int ExtraShockChance { get; init; }
        public int ExtraStunThresholdReduction { get; init; }
        public int ExtraStunDurationPct { get; init; }
        public int ExtraKnockbackDistancePct { get; init; }
        public bool RemoveStunAndKnockback { get; init; }
        public bool ExtraUnnerveOnHit { get; init; }
        public CascadeBurst CascadeBurst { get; init; } = CascadeBurst.None;

        // Warcry exertion & support-use overlays
        public bool? CryExerted { get; init; }
        public bool SeismicExerted { get; init; }
        public int AncestralTargets { get; init; }
        public int? RallyingDamage { get; init; }
        public int ExtraOtherWarcries { get; init; }
        public RuthlessUse? RuthlessUse { get; init; }
        public SacrificeUse? Sacrifice { get; init; }
        public DischargeUse? Discharge { get; init; }
        public TraumaUse? TraumaUse { get; init; }

        // Target filtering & deduplication overlays
        public uint ExcludeMonster { get; init; }
        public uint? SingleStrikeTarget { get; init; }
        public ISet<uint>? Once { get; init; }
        public ISet<uint>? PriorTargets { get; init; }
        public Func<uint, (int X, int Y), bool>? TargetFilter { get; init; }
        public IReadOnlyList<uint>? AdditionalStrikeTargets { get; init; }
        public IReadOnlyList<uint>? ContactTargets { get; init; }
        public MeleeRepeatTargets? RepeatTargets { get; init; }
        public SpawnedMonster? BrandedTarget { get; init; }

        // Skill-specific payload overlays
        public HolySweepHammers.Settings? Hammer { get; init; }
        public RetainedAreaAttack? RetainedAttack { get; init; }
        public VaalUseReservation? SavedVaalPayment { get; init; }
        public VaalFlickerCuts? FlickerCuts { get; init; }
        public ShieldCrushUse? ShieldUse { get; init; }
        public BoneshatterContact? Boneshatter { get; init; }
        public InfernalBlowUse? InfernalBlast { get; init; }
        public BladeFlurryChannel? FlurryRelease { get; init; }
        public LacerateUse? Lacerate { get; init; }
        public SupportedGem? TriggeredSpellSource { get; init; }
        public IncinerateWave? IncinerateWave { get; init; }
        public FrostboltNovaUse? FrostboltNova { get; init; }
        public IReadOnlyList<(int X, int Y)>? SuspendExtraAreas { get; init; }
        public int? RingArt { get; init; }
        public SuspendedAreaSpell? SuspendedSpell { get; init; }

        // Hit callbacks & scheduled projectile session
        public Action<uint>? OnHit { get; init; }
        public Action<uint>? OnDirectHit { get; init; }
        public ProjectileSession? ScheduledSession { get; init; }
        public bool ProjectileImpact { get; init; }
    }

    /// <summary>
    /// Composable execution context for gem skill casts (<c>CastGemSkill</c>) and area/melee skill hits
    /// (<c>AreaSkillHit</c>), replacing the legacy 72-parameter <c>AreaSkillHitStrike</c> signature.
    /// </summary>
    sealed record SkillCastContext
    {
        public required Player Player { get; init; }
        public ushort SkillId { get; init; }
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem { get; init; }
        public (int X, int Y) From { get; init; }
        public (int X, int Y) To { get; init; }
        public uint TargetId { get; init; }
        public ushort Sequence { get; init; }
        public ushort Flags { get; init; }
        public byte ChannelActionByte { get; init; }
        public byte FeedbackDerived { get; init; }
        public int? ActionToken { get; init; }
        public CooldownUseTicket? CooldownUse { get; init; }
        public bool Immediate { get; init; }
        public int? ChannelGeneration { get; init; }
        public int Repeat { get; init; }
        public double RepeatDelay { get; init; }
        public double? SwingAt { get; init; }
        public int StrikeIndex { get; init; }
        public double? FirstContactAt { get; init; }
        public double? StrikeSeconds { get; init; }
        public Func<bool>? TriggeredCurrent { get; init; }

        // CastGemSkill-specific admission & delivery inputs
        public bool LocationInstant { get; init; }
        public DashUseReceipt? DashReceipt { get; init; }
        public LeapSlam.Use? Leap { get; init; }
        public bool MovedByCast { get; init; }
        public Action<Action>? OnShieldChargeReady { get; init; }
        public Action? InstantBuffStart { get; init; }
        public bool DeferMineDetonation { get; init; }

        public SkillUseModifiers UseOverlay { get; init; } = SkillUseModifiers.Default;
    }

    /// <summary>
    /// Hoisted, target-independent offensive snapshot built once at first accepted sweep contact and reused for every
    /// victim in the sweep (including cached target-independent critical-strike inputs).
    /// </summary>
    sealed class SweepHitCoreFast
    {
        public bool LifeFlaskChargeOnHit, NonUniqueFlaskChargeOnHit, DivineChargeOnHit, HallowOnHit,
            MonsterChargeWhenHit, MapRadiusBlock;
    }

    sealed class AreaSweepSnapshot
    {
        public required IReadOnlyDictionary<uint, int> PlayerStats { get; init; }
        public long PlayerStatsVersion { get; init; } = -1L;
        public required Func<uint, int> PlayerGet { get; init; }
        public required Func<uint, int> SkillGet { get; init; }
        public double AilmentArea { get; init; } = 1;
        public required IReadOnlyDictionary<uint, int> AilmentSkillStats { get; init; }
        public required IReadOnlyDictionary<uint, int> FortifySkill { get; init; }
        public Penetration.PerType Penetration { get; init; }
        public HitResistances.Mods ResistMods { get; init; }
        public int ExtraArcRolls { get; init; }
        public required AreaSkillDamageProfile SweepProfile { get; init; }
        public AreaSkillDamageProfile? BlindedProfile { get; init; }
        public DamagePacket? AlternateBurningHit { get; init; }
        public DamagePacket? AlternateBlindedBurningHit { get; init; }
        public bool InitiallyBurning { get; init; }
        public int BurningMain { get; init; }
        public int BurningOff { get; init; }
        public SpiderDamageSource? SweepSpider { get; init; }
        public SpiderDamageSource? SweepOffSpider { get; init; }
        public double MainHandMore { get; init; } = 1;
        public double DualWieldMore { get; init; } = 1;
        public bool PrimaryChills { get; init; }
        public bool SplitChill { get; init; }
        public SweepHandHits? AlternateBurningHands { get; init; }
        public SweepHandHits? AlternateBlindedBurningHands { get; init; }
        public int SweepMultiplier { get; init; }
        public AttackAccuracyProfile Accuracy { get; init; }
        public AttackAccuracyProfile OffHandAccuracy { get; init; }
        public bool SplitDualStrike { get; init; }
        public int OffHandSourceMultiplier { get; init; }
        public Penetration.PerType OffHandPenetration { get; init; }
        public LeechSources? Leech { get; init; }
        public bool LeechSourcesZero { get; init; }
        public bool CrueltyPossible { get; init; }
        public bool OnHitChargeBuffsPossible { get; init; }
        public SweepCritical CritParams { get; init; }
        public bool CritRequiresShock { get; init; }
        public SweepStun? SweepStun { get; init; }
        public SweepStun? OffSweepStun { get; init; }
        public SweepHitCoreFast HitCoreFast { get; init; } = null!;
        public bool WeaponAttack { get; init; }
        public bool ClawAttack { get; init; }
        public int TotalExertWarcries { get; init; }
        public Item? WeaponContactSource { get; init; }
        public Item? SecondWeaponContactSource { get; init; }
        public WeaponHitTrigger[]? WeaponTriggers { get; init; }
        public BowKillTrigger? BowKillTrigger { get; init; }
        public PlayerSkillSource? GoreShockwave { get; init; }
        public TinctureKillBonus? TinctureKill { get; init; }
        public IReadOnlyDictionary<uint, int>? WeaponLocal { get; init; }
        public IReadOnlyDictionary<uint, int>? OffHandLocal { get; init; }
        public int WeaponWitherChance { get; init; }
        public string? SweepWeaponClass { get; init; }
        public string? SecondSweepWeaponClass { get; init; }
        public bool SweepMeleeWeapon { get; init; }
        public bool TwoHandedMeleeSweep { get; init; }
        public ImpaleRules Impale { get; init; }
        public ImpaleRules CriticalImpale { get; init; }
        public HitRollModifiers SweepDamageRoll { get; init; }
        public bool DoubleMainHand { get; init; }
        public int HeavyStrikeDoubleDamage { get; init; }
        public long CriticalDoubleDamage { get; init; }
        public long VsBleedingCritIncrease { get; init; }
        public long VsFullLifeCritIncrease { get; init; }
        public double OverexertionMore { get; init; } = 1;
        public int ExertedCritBonus { get; init; }
        public int BaseSourceMultiplier { get; init; }
        public int PerChill { get; init; }
        public int OverlordFortifyMs { get; init; }
        public int OverwhelmPhysicalPct { get; init; }
        public bool HasTargetStateCritMod { get; init; }
        public bool IsMeleeSkill { get; init; }
        public bool IsAttackSkill { get; init; }
        public bool IsStrikeSkill { get; init; }
        public bool IsMovementSkill { get; init; }
        public bool IsLeapSlam { get; init; }
        public bool IgnoresProximityShield { get; init; }
        public bool RemoveChillOnHit { get; init; }
        public bool HasProfaneGroundChance { get; init; }
        public bool HasElusiveCrit { get; init; }
        public bool CachedElusiveActive { get; set; }
        public Cull CullNormal { get; init; }
        public Cull CullCritical { get; init; }
        public KillLootSupport SweepKillLoot { get; init; }
        public BlindHitInput SweepBlind { get; init; }
        public required HitAilmentContext AilmentContext { get; init; }
        public bool GloveOnHit { get; init; }
        public bool ItemElementalOnHit { get; init; }
        public AttackAilmentGains SweepAttackGains { get; init; }
        public BloodSpellCast? BloodDebuff { get; init; }
        public string BaseHitLabel { get; init; } = "";
        public bool HasConditionalSupportDamage { get; init; }
        public bool HasResonance { get; init; }
        public bool HasStrikeDamageModifier { get; init; }
        public int WitheredElementalTakenPct { get; init; }
        public bool CannotSuppressSpell { get; init; }
        public bool MarkedCannotBlockOrSuppress { get; init; }
        public RageState.Inputs RageInputs { get; init; }
        public bool RageSpellFastPath { get; init; }
        public bool RageSoulGainPrevention { get; init; }
        public bool HitChargeEventPossible { get; init; }
        public bool StunEventsPossible { get; init; }
        public bool SkipNearbyCharges { get; init; }
        public bool StunCruciblePossible { get; init; }
        public GameEvents.OutgoingDamageCache? OutgoingDamageCache = null;

        // Hoisted critical-strike evaluation cache (invalidated across travelling wave pauses or elusive flips)
        public bool SweepCritReady { get; set; }
        public bool ExtraCritCached { get; set; }
        public int SweepUseCrit { get; set; }
        public int CachedExtraUseCrit { get; set; }
        public int? SweepCritVsBlinded { get; set; }
        public int? CachedExtraCritVsBlinded { get; set; }
        public GroundCritical SweepCritVsGround { get; set; }
        public GroundCritical CachedExtraCritVsGround { get; set; }
        public long CachedTargetExtraCrit { get; set; }

        public int CritCacheVersion { get; private set; }

        public void InvalidateCritCache()
        {
            SweepCritReady = false;
            ExtraCritCached = false;
            CritCacheVersion++;
        }
    }

    /// <summary>
    /// Mutable per-execution state passed through the five stages of <c>ExecuteAreaSkillHitAsync</c>:
    /// Admission -&gt; Snapshot/UseOverlay -&gt; Target Selection -&gt; Delivery -&gt; Hit/Settlement.
    /// </summary>
    sealed class AreaHitExecutionState(SkillCastContext context)
    {
        public SkillCastContext Context { get; } = context;
        public SkillUseModifiers Overlay => Context.UseOverlay;
        public Player Player => Context.Player;
        public ushort SkillId => Context.SkillId;
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem => Context.Gem;

        // Mutable coordinates/target updated on melee repeat retargeting
        public (int X, int Y) From = context.From;
        public (int X, int Y) To = context.To;
        public uint TargetId = context.TargetId;

        // Stage 1: Admission & Pre-Contact Plan
        public VaalUseReservation? PaidVaal;
        public bool VaalGlacialHammerRingReleased;
        public SkillHitPlan HitPlan = default!;
        public bool Spell;
        public bool Melee;
        public bool FinalSpellRepeat;
        public bool Attack;
        public bool HoldsItsSwing;
        public bool PreservesSwing;
        public int InterruptionGeneration;
        public int Action;
        public SupportedGem AdmittedGem = default!;
        public (uint Id, (int X, int Y) At)? ProxyActor;
        public bool OwnerContact;
        public int? SuspendedArt;
        public bool LinkedSource;
        public bool MirageProxy;
        public bool PresentAttacker;
        public LinkedTriggerSource? CriticalTrigger;
        public LinkedTriggerSource? MeleeKillTrigger;
        public LinkedTriggerSource[]? ItemCriticalTrigger;
        public SacrificeUse? Sacrifice;
        public DischargeUse? Discharge;
        public SkillCriticalRoll CriticalRoll = default!;
        public IReadOnlyDictionary<uint, int> SkillStats = default!;
        public IReadOnlyDictionary<uint, int> AreaStats = default!;
        public bool ShockwaveSupport;
        public bool PyreSupport;
        public bool WildStrike;
        public bool Retaliation;
        public DualStrikeBonuses DualStrikeBonuses;
        public double ChargeAttackMore = 1;
        public double TectonicSlamMore = 1;
        public double ChargeRadius = 1;
        public bool? CryExerted;
        public bool SeismicExerted;
        public int AncestralTargets;
        public int? RallyingDamage;
        public int OtherWarcries;
        public MeleeWarcryTriggers? WarcryTriggers;
        public double RadiusMore;
        public AttackHand Hand;
        public SkillCatalog.Unarmed Weapon = default!;
        public string HandNote = "";
        public int? OffCritical;
        public int? SwingCritical;
        public RuthlessUse Ruthless;
        public bool RuthlessMelee;
        public double RuthlessAilmentMore = 1;
        public ushort? AreaAction;
        public string? EffectId;
        public bool Bladestorm;
        public bool Swordstorm;
        public bool CrushingFist;
        public double? FistStartedAt;
        public double FistPlacementDelay;
        public double? StormPeriod;
        public bool OwnSlam;
        public double Delay;
        public string? ContactClip;
        public double ContactFraction;
        public int FlameSurgeBurningMore;
        public int FlameSurgeExistingIgnite;
        public int FlameSurgeNewIgnite;
        public bool DivineBlast;
        public bool Reave;
        public bool InfernalStrike;
        public bool ViperStrike;
        public bool Immolation;
        public bool PestilentStrike;
        public bool KatabasisStrike;
        public bool FlickerStrike;
        public bool HolyPath;
        public double PhaseDamageMore = 1;
        public ShieldCrushUse? ShieldUse;
        public LacerateUse? Lacerate;
        public CleaveArc? Cleave;
        public bool CleaveAttack;
        public bool TumultContact;
        public int? RadiusOverride;
        public int Radius;
        public bool Wave;
        public bool VaalSlam;
        public bool VaalSweep;
        public bool VaalWave;
        public bool Fissure;
        public double WaveLength;
        public int WaveCloseDamage;
        public double WaveHalfAngle;
        public (double X, double Y) WaveDir;
        public (double X, double Y) CascadePush;
        public (int X, int Y) Centre;
        public ConsecratedPathUse HolyPathUse;
        public IReadOnlyList<uint> Spirit = [];
        public ((int X, int Y) Player, (int X, int Y) Centre)? Echo;
        public bool ShockConduit;
        public ushort FeedbackSequence;
        public List<Task>? CritFlasks;   // critical strikes' flask charges still waiting for the flask bar

        // Stage 2: Contact Geometry & Target Selection
        public double HitAndAilmentMore;
        public double DamageMore;
        public int AddedChaos;
        public int GlacialFreezeMore;
        public bool ShatteringCritical;
        public bool ShatterFrozen;
        public double ContactAt;
        public int Strikes;
        public ISet<uint>? AlreadyHit;
        public List<(uint Id, SpawnedMonster M)> Targets = [];
        public Dictionary<uint, double> SplashMore = [];
        public Dictionary<int, double>? SplashIndexMore;
        public bool ColdOnlySplash;
        public bool Ring;
        public bool TravellingSweep;
        public TectonicFissureUse? Tectonic;
        public double FrostboltMore = 1;
        public bool Hexblast;
        public int ConduitHitPct;
        public bool HexblastExpanded;
        public bool ReaveGained;
        public ReaveArc? ReaveArc;
        public bool ElementalHit;
        public int Element = 3;
        public int ElementalHitContacts;
        public int ElementalHitPerAilment;
        public HashSet<uint>? ElementalHitStruck;
        public (int Radius, double More)? ElementalHitSplash;
        public BladeFlurryBonus FlurryBonus;
        public double SweepStart;
        public double[] Reach = [];
        public (int X, int Y) FissureEnd;
        public HashSet<uint>? Struck;
        public int Epoch;
        public SunderWave? Sunder;
        public IceCrashUse? IceCrash;
        public GameServer.Core.Projectiles.ProjectileVector FissureOrigin;
        public GameServer.Core.Projectiles.ProjectileVector FissureDirection;
        public double FissureLength;
        public double FissureFront = -1;
        public List<(uint Id, SpawnedMonster M, double Distance)>? FissureContacts;

        // Stage 3-5: Offensive Snapshot, Delivery & Settlement
        public AreaSweepSnapshot? Snapshot;
        public PlayerStatScope? SweepStats;
        public bool SharedCastStats;
        public bool FortificationGranted;
        public bool VigilGranted;
        public bool OffHandSplash;
        public bool RageGranted;
        public HolySweepHammers.Settings? HolyHammers;
        public List<(uint Id, (int X, int Y) At)>? HammerTargets;
        public double BloodMore = 1;
        public bool BloodSpell;
        public bool Reap;
        public int Landed;
        public ImmolationChargeAdmission? ImmolationUse;
        public bool PrimaryChargeUsed;
        public string? ImpactArt;
        public readonly List<(uint Id, SpawnedMonster M)> Deaths = [];
        public readonly List<MonsterElementalAilments.Effect> Reflected = [];
        public int SettledDeaths;

        public int SkillStat(uint key) => SkillStats.GetValueOrDefault(key);

        bool? vaalBudget;
        bool HasVaalBudget() => vaalBudget ??= SkillsFor(Player).VaalBudget(Gem.Effect, Gem.Level) is not null;

        public bool TokenCurrent() => Overlay.FrostboltNova is { Attached: true } nova
            ? nova.Current(Player)
            : HoldsItsSwing || PreservesSwing ? PlayerStateAllowsAction(Player)
                : Context.CooldownUse?.Current(Player) ?? (Context.ActionToken is null || Player.ActionCount == Context.ActionToken);

        public bool Current() => (Context.TriggeredCurrent?.Invoke() ?? true) && TokenCurrent()
            && (Lacerate?.Current(Player) ?? true)
            && (Context.Repeat == 0 || Spell || Player.ActionInterruptionGeneration == InterruptionGeneration)
            && (!HasVaalBudget()
                || PaidVaal is { } payment && (Overlay.SavedVaalPayment is not null
                    ? Context.TriggeredCurrent is not null && RetainedVaalPaymentCurrent(Player, payment, SkillId, Gem.Effect)
                    : VaalAdmissionCurrent(Player, payment)))
            && (Context.ChannelGeneration is not int generation
                || ChannelCurrent(Player, SkillId, Context.ActionToken ?? Player.ActionCount, generation));

        public bool Replaced()
        {
            if (Context.TriggeredCurrent is not null || Context.CooldownUse?.Instant == true
                || Overlay.FrostboltNova is { Attached: true } || Player.ActionCount == Action)
                return false;
            if ((HoldsItsSwing || PreservesSwing) && PlayerStateAllowsAction(Player))
            {
                Console.WriteLine($"[gateway] {Player.Connection.Remote} skill 0x{SkillId:x4} {Gem.Name}: the swing keeps its hit over the "
                    + $"queued move order (action {Action} -> {Player.ActionCount})");
                return false;
            }
            Console.WriteLine($"[gateway] {Player.Connection.Remote} skill 0x{SkillId:x4} {Gem.Name}: the swing was replaced by action "
                + $"{Player.ActionCount} before its hit (action {Action}), no hit lands");
            return true;
        }
    }

}
