using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;
using Kind = MonsterElementalAilments.Kind;

/// <summary>
/// Brand skill system (Storm Brand + Indecision, Armageddon Brand + Volatility/Recall, Penance Brand +
/// Dissipation/Conduction, Wintertide Brand, Arcanist Brand, Brand Recall, Brandsurge).
///
/// Verified 3.29.3c client presentation (<c>Client/Game.exe</c> + <c>client.db</c>):
/// - Ground (detached) brand: <see cref="EffectObject"/> (<c>Metadata/Effects/PermanentServerEffect</c>) with the
///   family's <c>MiscAnimated</c> <c>sigil.ao</c>.
/// - Attached brand: native <c>0x1c1</c> <c>ActiveSigil</c> buff on the monster (<c>1218 conduit_sigil</c>,
///   <c>1230 cataclysm_sigil</c>, <c>1547 magma_sigil</c>, <c>1548 immolation_sigil</c>, <c>1549 trigger_sigil</c>).
///   The client's <c>ActiveSigil</c> ctor (<c>0x1415c6860</c>) and update (<c>0x1415c6d60</c>) read <c>buff+0x80</c>
///   (<c>list</c>) entries <c>[0]</c> (MiscAnimated row index: <c>4478..4482</c>) and <c>[1]</c> (animation mode
///   <c>0 = fadein</c>, <c>1 = chargeup_start</c>) unchecked, so every <c>ActiveSigil</c> <c>0x1c1</c> sends
///   <c>list: [attachedMiscAnimatedRow, 0]</c>.
/// - Penance energy: <c>1551 magma_pustule</c> (<c>PenanceBrandCharge</c>) displays stacks relative to the maximum in <c>list[0]</c>.
/// - Wintertide DoT: <c>1550 immolation_brand_burn</c> (primary) and <c>1552 immolation_brand_burn_secondary</c>
///   (Wintertide's End). Primary <c>WinterBrandIntensity</c> (3.29.3d <c>0x141631f40</c>) reads
///   <c>list: [stages, maxStages]</c> unchecked; the secondary has no intensity list.
/// - HUD counters: <c>SigilDisplay</c> stats (<c>current_number_of_active_*_sigils</c>,
///   <c>current_number_of_inactive_*_sigils</c>, <c>current_total_number_of_sigils</c>) published via
///   <see cref="GameEvents.PlayerStatSources"/> and <c>0x1b3</c> <see cref="InstanceEntities.StatsUpdate"/>.
/// - Beams: <see cref="BeamEffectObject"/> (<c>Metadata/Effects/ServerBeamEffect</c>) using <c>MiscBeams</c> rows.
/// </summary>
public static partial class Game
{
    public enum BrandFamily { Conduit, Cataclysm, Magma, Immolation, Trigger }

    public sealed record BrandPresentation(
        BrandFamily Family,
        ushort AttachedBuffRow,
        uint AttachedMiscAnimatedRow,
        string GroundAo,
        ushort AttachBeamRow,
        string RecallCircleAo,
        string ExplosionAo,
        string ActiveCountStat,
        string InactiveCountStat);

    static readonly BrandPresentation[] BrandPresentations =
    [
        new(BrandFamily.Conduit, 1218, 4478,
            "Metadata/Effects/Spells/conduit_sigil/lightning/sigil.ao", 114,
            "Metadata/Effects/Spells/conduit_sigil/lightning/recall_circle.ao",
            "Metadata/Effects/Spells/conduit_sigil/explosion/lightning_explosion.ao",
            "current_number_of_active_conduit_sigils", "current_number_of_inactive_conduit_sigils"),
        new(BrandFamily.Cataclysm, 1230, 4479,
            "Metadata/Effects/Spells/conduit_sigil/fire/sigil.ao", 120,
            "Metadata/Effects/Spells/conduit_sigil/fire/recall_circle.ao",
            "Metadata/Effects/Spells/conduit_sigil/explosion/fire_explosion.ao",
            "current_number_of_active_cataclysm_sigils", "current_number_of_inactive_cataclysm_sigils"),
        new(BrandFamily.Magma, 1547, 4481,
            "Metadata/Effects/Spells/conduit_sigil/phys_lightning/sigil.ao", 273,
            "Metadata/Effects/Spells/conduit_sigil/phys_lightning/recall_circle.ao",
            "Metadata/Effects/Spells/conduit_sigil/explosion/lightning_explosion.ao",
            "current_number_of_active_magma_sigils", "current_number_of_inactive_magma_sigils"),
        new(BrandFamily.Immolation, 1548, 4482,
            "Metadata/Effects/Spells/conduit_sigil/cold/sigil.ao", 281,
            "Metadata/Effects/Spells/conduit_sigil/cold/recall_circle.ao",
            "Metadata/Effects/Spells/conduit_sigil/explosion/cold_explosion.ao",
            "current_number_of_active_immolation_sigils", "current_number_of_inactive_immolation_sigils"),
        new(BrandFamily.Trigger, 1549, 4480,
            "Metadata/Effects/Spells/conduit_sigil/trigger/sigil.ao", 271,
            "Metadata/Effects/Spells/conduit_sigil/trigger/recall_circle.ao",
            "Metadata/Effects/Spells/conduit_sigil/explosion/arcane_explosion.ao",
            "current_number_of_active_trigger_sigils", "current_number_of_inactive_trigger_sigils"),
    ];

    const int StormBrandBeamSearchRadius = 22;
    const double IndecisionReattachInterval = 0.3;
    const ushort StormBrandDamageBeamRow = 115;       // MiscBeams ConduitSigilBeamEffect
    const ushort PenanceBrandChargeBeamRow = 274;     // MiscBeams PenanceBrandChargeBeam
    const ushort BrandsurgeCastBeamRow = 297;         // MiscBeams BrandDetonateCastBeam
    const ushort PenanceEnergyBuffRow = 1551;         // BuffDefinitions magma_pustule (PenanceBrandCharge)
    const ushort WintertidePrimaryBuffRow = 1550;     // BuffDefinitions immolation_brand_burn
    const ushort WintertideSecondaryBuffRow = 1552;   // BuffDefinitions immolation_brand_burn_secondary

    const string StormBrandImpactAo = "Metadata/Effects/Spells/conduit_sigil/lightning/impact.ao";
    const string ArmageddonMeteorAo = "Metadata/Effects/Spells/conduit_sigil/fire/meteor.ao";
    const string ArmageddonImpactAo = "Metadata/Effects/Spells/conduit_sigil/fire/impact.ao";
    const string PenanceExplosionSmallAo = "Metadata/Effects/Spells/conduit_sigil/phys_lightning/explosion_S.ao";
    const string PenanceExplosionBigAo = "Metadata/Effects/Spells/conduit_sigil/phys_lightning/explosion_B.ao";
    const string WintertideNovaAo = "Metadata/Effects/Spells/conduit_sigil/cold/nova.ao";

    /// <summary>Base brand attachment search radius in cells (PoE: 2.8m = 28 cells).</summary>
    public const double BrandBaseAttachmentRangeCells = 28;
    const int PenanceMaxEnergy = 20;
    // Base energy spread radius (1.0 m = 10 cells) before the gem level's penance_brand_base_spread_radius_+
    // (0..17 cells) is added. The gem's spread radius is slightly larger than a one-energy explosion (8 + 1 cells);
    // its stat is scaled down by the spreading enemy's distance from the brand ("Up to +(0-0.9) metres to Energy
    // spread radius, scaled by distance from Brand").
    const double PenanceBaseSpreadRadiusCells = 10;
    const double ArmageddonMeteorDelaySeconds = 0.6;
    const double BrandMinActivationSeconds = 0.033;
    const double BrandsurgeStepSeconds = 0.5;
    const int MaxBrandActivationsPerStep = 32;

    static readonly string[] WintertideDotSupportMore =
    [
        "support_area_concentrate_area_damage_+%_final",
        "support_controlled_destruction_spell_damage_+%_final",
        "support_gem_elemental_damage_+%_final",
        "support_rapid_decay_damage_over_time_+%_final",
        "support_efficacy_spell_damage_+%_final",
        "support_efficacy_damage_over_time_+%_final",
        "support_bonechill_cold_damage_+%_final",
        "support_hypothermia_cold_damage_over_time_+%_final",
        "cruelty_damage_over_time_+%_final",
    ];

    public sealed class ActiveBrand
    {
        internal object? ChillSource;
        public required long Id;
        public required ushort SkillId;
        public required int Effect;
        public required string EffectId;
        public required BrandFamily Family;
        public required int Level;
        public required int Quality;
        public required SupportedGem Gem;
        public required (int X, int Y) At;
        // Where the brand was cast or last recalled; it returns here when its attached enemy dies.
        public required (int X, int Y) Home;
        public required double CreatedAt;
        public required double AttachedDurationTotal;
        public required double AttachedRemaining;
        public required double DetachedDurationTotal;
        public required double DetachedRemaining;
        public required bool InfiniteAttachedDuration;
        public required bool CannotBeRecalled;
        public required bool RemovedAfterActivating;
        public required bool ReattachOnActivation;
        public required bool PenancePulses;
        public required bool PenanceSpreads;
        public required bool PenanceExplodesOnDetach;
        internal PlacedAreaHit? Placement;
        internal TotemState.Totem? Totem;
        internal GemSourceLifetimes.SourceLifetime? SourceLifetime;

        public uint GroundObjectId;
        public uint AttachedMonsterId;
        public SpawnedMonster? AttachedMonster;
        public double AttachedAt;
        public double LastActivationReattachAt = double.NegativeInfinity;
        public double DetachedAt;
        public int RecallSearchBonus;
        public double NextActivationAt;
        public double SteppedAt;
        internal double AttachedExpiryRate = 1;
        internal Queue<(double At, double Rate)>? AttachedRateChanges;

        // Penance Brand energy stacks on this brand (Dissipation) or contributed to attached monster
        public int Energy;
        // Retain the exact recipients so teardown cannot clear energy on a replacement actor with the same id.
        internal readonly Dictionary<SpawnedMonster, uint> SpreadRecipients = new(ReferenceEqualityComparer.Instance);
        public IReadOnlyCollection<uint> EnergizedMonsters => SpreadRecipients.Values;
        // Reused per activation so chaining under the area lock does not allocate a source list, claim set or
        // spatial query buffer every 100 ms.
        internal readonly List<(uint Id, SpawnedMonster Monster, (int X, int Y) At)> SpreadSourceScratch = [];
        internal readonly List<(uint Id, SpawnedMonster Monster)> SpreadStaleScratch = [];
        internal readonly List<(SpawnedMonster Monster, uint Id)> SpreadExplodeScratch = [];
        internal readonly List<EntityId> SpreadNearScratch = [];

        // Wintertide Brand stage count (1..20)
        public int Stages;
        public int WintertideMaxStages = 1;
        public double WintertidePrimaryDps;
        public int AttachedTakenPct;
        // Arcanist Brand linked spell rotation cursor
        public int TriggerRotation;
        // Brandsurge overcharge state
        public bool Overcharged;
        public double OverchargedAt;
        public ushort OverchargeSkillId;
        public SupportedGem? OverchargeGem;
        internal PlacedAreaHit? OverchargePlacement;
        public TotemState.Totem? OverchargeTotem;
        public int OverchargeFasterActivationPctPerSec;
        public int OverchargeFasterDurationPctPerSec;
        public double OverchargeDamageMore = 1;
        public double OverchargeAreaMore = 1;

        public bool Attached => AttachedMonsterId != 0 && AttachedMonster is not null;
    }

    sealed class PendingMeteor
    {
        public required uint VisualId;
        public required ushort SkillId;
        public required int Effect;
        public required string EffectId;
        public required SupportedGem Gem;
        public required (int X, int Y) At;
        public required uint BrandedTargetId;
        public required double ImpactAt;
        public required bool FromRecall;
        public required int Radius;
        public required double AreaMore;
        public PlacedAreaHit? Placement;
        public TotemState.Totem? Totem;
    }

    internal sealed class WintertideEndDot(SpawnedMonster monster, double now)
    {
        readonly record struct Effect(double Start, double Until, double Dps, Player? Owner);
        public readonly SpawnedMonster Monster = monster;
        readonly List<Effect> effects = [];
        double last = now, carry;
        Player? carryOwner;
        public double ShownUntil;
        public double Until => effects.Count == 0 ? 0 : effects.Max(e => e.Until);
        public bool NeedsAdvance(double now) => now > last;

        public void Apply(double start, double until, double dps, Player? owner = null) => effects.Add(new(start, until, dps, owner));

        public bool HasOwner(Player owner) => effects.Exists(e => ReferenceEquals(e.Owner, owner));

        public void RemoveOwner(Player owner)
        {
            effects.RemoveAll(e => ReferenceEquals(e.Owner, owner));
            if (ReferenceEquals(carryOwner, owner)) { carry = 0; carryOwner = null; }
        }

        public void Retime(double now, double previousRate, double rate)
        {
            for (int i = 0; i < effects.Count; ++i)
            {
                var effect = effects[i];
                effects[i] = effect with { Until = RecipientEffectTime.RetimedDeadline(effect.Until, now, previousRate, rate) };
            }
        }

        public void RemoveUnavailableOwners(GameArea area, Player? keepOwner = null)
        {
            for (int i = effects.Count - 1; i >= 0; --i)
                if (effects[i].Owner is { } owner && !ReferenceEquals(owner, keepOwner)
                    && (owner.Closed || owner.LeavingArea || owner.PlayerLife == 0
                        || !ReferenceEquals(owner.Area, area)))
                {
                    if (ReferenceEquals(carryOwner, owner)) { carry = 0; carryOwner = null; }
                    effects.RemoveAt(i);
                }
        }

        public int Advance(double now, double factor, Func<double, double, double>? factorBetween = null,
            Action<Player?, int>? apply = null)
        {
            if (now <= last) return 0;
            int dealt = 0;
            Player? owner = carryOwner;
            double damage = carry;
            void Settle()
            {
                int whole = (int)Math.Min(int.MaxValue - dealt, Math.Floor(damage));
                if (whole <= 0) return;
                dealt += whole;
                damage -= whole;
                apply?.Invoke(owner, whole);
            }
            while (last < now && effects.Count > 0)
            {
                double next = now;
                Effect strongest = default;
                foreach (var effect in effects)
                {
                    if (effect.Start > last) next = Math.Min(next, effect.Start);
                    else if (effect.Until > last && effect.Dps > strongest.Dps) strongest = effect;
                    if (effect.Until > last) next = Math.Min(next, effect.Until);
                }
                if (strongest.Dps > 0)
                {
                    if (!ReferenceEquals(owner, strongest.Owner))
                    {
                        Settle();
                        damage = 0;
                        owner = strongest.Owner;
                    }
                    damage += (next - last) * strongest.Dps * (factorBetween?.Invoke(last, next) ?? factor);
                }
                last = next;
            }
            effects.RemoveAll(e => e.Until <= now);
            last = now;
            Settle();
            carry = damage;
            carryOwner = damage > 0 ? owner : null;
            return dealt;
        }
    }

    sealed class MonsterBrandVisuals
    {
        public readonly Dictionary<BrandFamily, (ushort Buff, int Stacks, double Until)> Attached = [];
        public readonly Dictionary<BrandFamily, (int Count, double MaxRemaining, ushort SkillId, int Stages, int MaxStages)> Desired = [];
        public ushort WintertidePrimaryBuff;
        public (int Stages, int MaxStages) WintertideIntensity;
        public double WintertideCarry;
        public double WintertidePending;
        public SpawnedMonster? WintertideTarget;
    }

    sealed class MonsterBrandMark
    {
        public List<ActiveBrand>? AttachedBrands;
        public int AttachedCount => AttachedBrands?.Count ?? 0;
        public int TakenPct;
        public int PenanceEnergy;
        public ActiveBrand? SpreadSource;
    }

    sealed class BrandState
    {
        public readonly List<ActiveBrand> Brands = [];
        public readonly List<PendingTotemBrand> TotemCasts = [];
        public readonly List<PendingMeteor> Meteors = [];
        public readonly List<FoulgraspHand> FoulgraspHands = [];
        public readonly List<(uint ObjectId, double RemoveAt)> TempObjects = [];
        public readonly Dictionary<uint, MonsterBrandVisuals> MonsterVisuals = [];
        public readonly Dictionary<uint, WintertideEndDot> WintertideEnds = [];
        public double LastBrandCastAt = double.NegativeInfinity;
        public long NextBrandId = 1;
        public int Epoch;

        // Cached HUD counts (O(1) read in PlayerStatSources)
        public readonly int[] ActiveByFamily = new int[5];
        public readonly int[] InactiveByFamily = new int[5];
        public int TotalBrands;
        public readonly int[] PublishedActive = new int[5];
        public readonly int[] PublishedInactive = new int[5];
        public int PublishedTotal;
    }

    static readonly RuleTable<Player, BrandState> BrandStates = new();
    static readonly RuleTable<SpawnedMonster, MonsterBrandMark> BrandMonsterMarks = new();
    static readonly RuleTable<SpawnedMonster, WintertideEndDot> WintertideEndsOf = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, HashSet<uint>> WintertidePresentedBuffs = new();
    static int _globalActiveBrandCount;

    sealed record PendingTotemBrand(TotemState.Totem Totem, int Effect, (int X, int Y) Aim, double ReleaseAt);

    static bool IsTotemBrandEffect(string? effect) =>
        effect is "StormBrand" or "StormBrandAltX" or "WintertideBrand"
            or "PenanceBrand" or "PenanceBrandAltX" or "PenanceBrandAltY"
            or "ArmageddonBrand" or "ArmageddonBrandAltX" or "ArmageddonBrandAltY";

    static void QueueTotemBrandLocked(Player player, TotemState.Totem totem, int effect, (int X, int Y) aim)
    {
        var state = BrandStates.GetOrCreateValue(player);
        state.Epoch = player.ProjectileEpoch;
        state.TotemCasts.Add(new(totem, effect, aim, totem.NextCast));
    }

    static int BrandStat(IReadOnlyDictionary<uint, int> stats, string name) =>
        Stats.Key(name) is uint key ? stats.GetValueOrDefault(key) : 0;

    public static BrandFamily? BrandFamilyOf(string? effectId) => effectId switch
    {
        "StormBrand" or "StormBrandAltX" or "StormBrandAltY" => BrandFamily.Conduit,
        "ArmageddonBrand" or "ArmageddonBrandAltX" or "ArmageddonBrandAltY" => BrandFamily.Cataclysm,
        "PenanceBrand" or "PenanceBrandAltX" or "PenanceBrandAltY" => BrandFamily.Magma,
        "WintertideBrand" or "WintertideBrandAltX" or "WintertideBrandAltY" => BrandFamily.Immolation,
        "BrandSupport" => BrandFamily.Trigger,
        _ => null,
    };

    public static BrandPresentation PresentationOf(BrandFamily family) => BrandPresentations[(int)family];

    public static bool IsBrandSkill(Player player, int effect) =>
        SkillsFor(player).IsBrand(effect) && BrandFamilyOf(SkillsFor(player).EffectId(effect)) is not null;

    public static bool IsBrandRecall(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) == "BrandRecall";

    public static bool IsBrandsurge(Player player, int effect) =>
        IsBrandsurgeEffect(SkillsFor(player).EffectId(effect));

    public static bool IsBrandsurgeEffect(string? effectId) => effectId == "Brandsurge";

    public static int BrandCountFor(Player player) =>
        SkillDynamic.RecordInt(SkillDynamicKey.BrandCount,
            BrandStates.TryGetValue(player, out var state) ? state.TotalBrands : 0);

    public static int AttachedBrandCountFor(Player player)
    {
        if (!BrandStates.TryGetValue(player, out var state)) return 0;
        int sum = 0;
        for (int i = 0; i < state.ActiveByFamily.Length; i++) sum += state.ActiveByFamily[i];
        return sum;
    }

    public static IReadOnlyList<ActiveBrand> ActiveBrandsFor(Player player) =>
        BrandStates.TryGetValue(player, out var state) ? [.. state.Brands] : [];

    public static int BrandMaxTotal(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own)
    {
        int total = player.GetValueOrDefault(Stat.BaseTotalNumberOfSigilsAllowed)
            + own.GetValueOrDefault(Stat.BaseTotalNumberOfSigilsAllowed);
        if (total <= 0) total = PanelStatDefaults.Default(Stat.BaseTotalNumberOfSigilsAllowed);
        return Math.Clamp(total, 1, 20);
    }

    public static int BrandMaxPerTarget(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own)
    {
        // Note: BrandPlayerStats already adds +1 to base_number_of_sigils_allowed_per_target when keystone_runebinder
        // is present in player stats, so check raw sources or avoid double-counting.
        int perTarget = BrandStat(own, "base_number_of_sigils_allowed_per_target");
        if (perTarget <= 0) perTarget = 1;
        int playerBase = BrandStat(player, "base_number_of_sigils_allowed_per_target");
        if (playerBase > 0) perTarget += playerBase;
        else if (BrandStat(player, "keystone_runebinder") != 0) perTarget += 1;
        perTarget += BrandStat(own, "active_skill_brands_allowed_on_enemy_+")
            + BrandStat(player, "active_skill_brands_allowed_on_enemy_+");
        return Math.Clamp(perTarget, 1, 10);
    }

    public static double BrandAttachmentRange(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own,
        double detachedSeconds = 0, int recallBonusPct = 0)
    {
        long pct = (long)BrandStat(player, "sigil_target_search_range_+%")
            + BrandStat(own, "sigil_target_search_range_+%")
            + recallBonusPct;
        int perSec = BrandStat(player, "unattached_sigil_attachment_range_+%_per_second")
            + BrandStat(own, "unattached_sigil_attachment_range_+%_per_second");
        if (perSec > 0 && detachedSeconds > 0)
            pct += (long)Math.Min(100, Math.Floor(detachedSeconds) * perSec);
        return Math.Max(5, BrandBaseAttachmentRangeCells * Math.Max(0.1, 1 + pct / 100.0));
    }

    public static double BrandAttachedDurationSeconds(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own)
    {
        if (BrandStat(own, "brand_atttached_duration_is_infinite") != 0) return double.PositiveInfinity;
        int baseMs = GolemStat(own, Stat.BaseSkillEffectDuration);
        if (baseMs <= 0) return BrandStat(own, "brand_removed_after_activating") != 0 ? 10.0 : 5.0;
        return Math.Max(0.1, SkillDurationModifiers.Seconds(baseMs,
            k => player.GetValueOrDefault(k), k => own.GetValueOrDefault(k), SkillDurationModifiers.Kinds.Brand));
    }

    public static double BrandDetachedDurationSeconds(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own)
    {
        int baseMs = GolemStat(own, Stat.BaseSecondarySkillEffectDuration);
        if (baseMs <= 0) baseMs = 6000;
        return Math.Max(0.1, SkillDurationModifiers.Seconds(baseMs,
            k => player.GetValueOrDefault(k), k => own.GetValueOrDefault(k),
            SkillDurationModifiers.Kinds.Brand | SkillDurationModifiers.Kinds.Secondary));
    }

    public static int BrandCastSpeedBonusPct(Player player, int effect, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own) =>
        BrandCastSpeedBonusPct(player, effect, k => playerStats.GetValueOrDefault(k), k => own.GetValueOrDefault(k));

    public static int BrandCastSpeedBonusPct(Player player, int effect, Func<uint, int> playerStat, Func<uint, int> own)
    {
        if (!SkillsFor(player).IsBrand(effect)) return 0;
        int bonus = playerStat(Stat.CastSpeedForBrandSkillsPlusPct) + own(Stat.CastSpeedForBrandSkillsPlusPct);
        string? id = SkillsFor(player).EffectId(effect);
        if (id is "PenanceBrand" or "PenanceBrandAltX" or "PenanceBrandAltY")
            bonus += playerStat(Stat.PenanceBrandCastSpeedPlusPct) + own(Stat.PenanceBrandCastSpeedPlusPct);
        else if (id == "BrandSupport")
            bonus += playerStat(Stat.ArcanistBrandCastSpeedPlusPct) + own(Stat.ArcanistBrandCastSpeedPlusPct);
        return bonus;
    }

    public static double BrandActivationSeconds(Player player, SupportedGem gem, IReadOnlyDictionary<uint, int> playerStats,
        double attachedFraction = 0, double overchargeElapsed = 0, int overchargeFasterPctPerSec = 0) =>
        BrandActivationSeconds(player, gem, playerStats, attachedFraction, overchargeElapsed, overchargeFasterPctPerSec, null);

    static readonly string[] BrandActivationRateInputs = ["increased_pct", "more_factor"];

    static double BrandActivationSeconds(Player player, SupportedGem gem, IReadOnlyDictionary<uint, int> playerStats,
        double attachedFraction, double overchargeElapsed, int overchargeFasterPctPerSec, double? activationAt)
    {
        var own = gem.Stats;
        int baseMs = BrandStat(own, "base_sigil_repeat_frequency_ms");
        if (baseMs <= 0)
            return Math.Max(BrandMinActivationSeconds,
                BrandsurgeTimeFor(overchargeElapsed, 0.5, overchargeFasterPctPerSec) - overchargeElapsed);
        long increased = (long)BrandStat(playerStats, "sigil_repeat_frequency_+%") + BrandStat(own, "sigil_repeat_frequency_+%");
        if (BrandStat(own, "additive_cast_speed_modifiers_apply_to_sigil_repeat_frequency") != 0)
            increased += CastSpeedPct(playerStats) + BrandStat(own, "base_cast_speed_+%")
                + BrandCastSpeedBonusPct(player, gem.Effect, playerStats, own);
        string? effectId = SkillsFor(player).EffectId(gem.Effect);
        if (effectId is "ArmageddonBrand" or "ArmageddonBrandAltX" or "ArmageddonBrandAltY")
            increased += BrandStat(playerStats, "armageddon_brand_repeat_frequency_+%")
                + BrandStat(own, "armageddon_brand_repeat_frequency_+%");
        int notRecent = BrandStat(playerStats, "sigil_repeat_frequency_+%_if_havent_used_a_brand_skill_recently");
        double brandNow = activationAt ?? AreaTime(player);
        bool brandRecentlyCast = BrandStates.TryGetValue(player, out var st) && brandNow - st.LastBrandCastAt <= 4.0;
        if (notRecent != 0 && !SkillDynamic.RecordBool(SkillDynamicKey.BrandRecentCast, brandRecentlyCast))
            increased += notRecent;

        double more = Math.Max(0.05, 1 + BrandStat(own, "support_rapid_activation_brand_activation_rate_+%_final") / 100.0);
        if (attachedFraction <= 0.2)
            more *= Math.Max(0.05, 1 + BrandStat(playerStats, "brand_activation_rate_+%_final_during_first_20%_of_active_duration") / 100.0);
        // Sign of Purpose: despite the stat's name, the 3.29 client text is "Brands have {0}% more Activation Frequency if
        // 75% of Attached Duration expired".
        if (attachedFraction >= 0.75)
            more *= Math.Max(0.05, 1 + BrandStat(playerStats, "brand_activation_rate_+%_final_during_last_20%_of_active_duration") / 100.0);
        if (attachedFraction >= 0.75)
            more *= Math.Max(0.05, 1 + (BrandStat(playerStats, "combined_brand_activation_rate_+%_final_if_75%_attached_duration_expired")
                + BrandStat(own, "from_quality_brand_activation_rate_+%_final_if_75%_attached_duration_expired")) / 100.0);
        double rate = Math.Max(0.05, (1 + increased / 100.0) * more);
        if (Quantities.HasOverrides)
            rate = Math.Max(0.05, Quantities.OfDouble("brand_activation_rate_factor", rate,
                BrandActivationRateInputs, [increased, more], LeagueFor(player)));
        double due = BrandsurgeTimeFor(overchargeElapsed, baseMs / 1000.0 / rate, overchargeFasterPctPerSec);
        return Math.Max(BrandMinActivationSeconds, due - overchargeElapsed);
    }

    // Elapsed time in units of unaccelerated time. Each half-second has one more increment than the previous one.
    static double BrandsurgeProgress(double elapsed, int fasterPct)
    {
        if (elapsed <= 0 || fasterPct <= 0) return elapsed;
        double bonus = fasterPct / 100.0;
        double steps = Math.Floor(elapsed / BrandsurgeStepSeconds);
        double boundary = steps * BrandsurgeStepSeconds;
        return boundary * (1 + bonus * (steps + 1) / 2) + (elapsed - boundary) * (1 + bonus * (steps + 1));
    }

    static double BrandsurgeTimeFor(double elapsed, double remaining, int fasterPct)
    {
        if (fasterPct <= 0) return elapsed + remaining;
        double progress = BrandsurgeProgress(elapsed, fasterPct) + remaining;
        if (progress <= 0) return progress;
        double bonus = fasterPct / 100.0;
        // Solve the sum of complete half-seconds for the last boundary, then take the fraction of the next step.
        double quadratic = BrandsurgeStepSeconds * bonus / 2;
        double linear = BrandsurgeStepSeconds + quadratic;
        double steps = Math.Floor(2 * progress / (linear + Math.Sqrt(linear * linear + 4 * quadratic * progress)));
        double boundary = steps * BrandsurgeStepSeconds;
        return boundary + (progress - BrandsurgeProgress(boundary, fasterPct)) / (1 + bonus * (steps + 1));
    }

    public static int BrandRecallCooldownBonusPct(Player player, IReadOnlyDictionary<uint, int> playerStats)
    {
        int bonus = BrandStat(playerStats, "sigil_recall_cooldown_speed_+%");
        int perBrand = BrandStat(playerStats, "sigil_recall_cooldown_speed_+%_per_brand_up_to_40%");
        if (perBrand > 0) bonus += Math.Min(40, perBrand * BrandCountFor(player));
        return bonus;
    }

    /// <summary>Hot-path-cheap player stat hook (<see cref="GameEvents.PlayerStatSources"/>): Runebinder +1 brand per
    /// target, SigilDisplay HUD counters, per-brand crit/cooldown bonuses, and recent brand flag.</summary>
    public static Dictionary<uint, int> BrandPlayerStats(Player player, Dictionary<uint, int> stats)
    {
        if (Stats.Key("keystone_runebinder") is uint rbKey && stats.GetValueOrDefault(rbKey) != 0
            && Stats.Key("base_number_of_sigils_allowed_per_target") is uint perKey)
            stats[perKey] = stats.GetValueOrDefault(perKey) + 1;

        if (!BrandStates.TryGetValue(player, out var state)) return stats;
        int total = state.TotalBrands;
        if (total > 0)
        {
            for (int i = 0; i < BrandPresentations.Length; i++)
            {
                var p = BrandPresentations[i];
                if (state.ActiveByFamily[i] > 0 && Stats.Key(p.ActiveCountStat) is uint ak)
                    stats[ak] = state.ActiveByFamily[i];
                if (state.InactiveByFamily[i] > 0 && Stats.Key(p.InactiveCountStat) is uint ik)
                    stats[ik] = state.InactiveByFamily[i];
            }
            if (Stats.Key("current_total_number_of_sigils") is uint tk) stats[tk] = total;
            if (Stats.Key("critical_strike_chance_+%_per_brand") is uint critPerKey
                && stats.GetValueOrDefault(critPerKey) is int critPer and not 0
                && Stats.Key("critical_strike_chance_+%") is uint critKey)
                stats[critKey] = stats.GetValueOrDefault(critKey) + critPer * total;
            if (Stats.Key("cooldown_speed_+%_per_brand_up_to_40%") is uint cdPerKey
                && stats.GetValueOrDefault(cdPerKey) is int cdPer and not 0
                && Stats.Key("base_cooldown_speed_+%") is uint cdKey)
                stats[cdKey] = stats.GetValueOrDefault(cdKey) + Math.Min(40, cdPer * total);
        }
        if (Stats.Key("have_used_a_brand_skill_recently") is uint recentKey
            && AreaTime(player) - state.LastBrandCastAt <= 4.0)
            stats[recentKey] = 1;
        return stats;
    }

    /// <summary>O(1) fast path for <see cref="MonsterDamageTaken"/>: zero overhead when no brands exist.</summary>
    public static int BrandMonsterTakenPctLocked(SpawnedMonster m) =>
        Volatile.Read(ref _globalActiveBrandCount) == 0 ? 0
        : BrandMonsterMarks.TryGetValue(m, out var mark) ? mark.TakenPct : 0;

    public static void RecordBrandSkillUsedLocked(Player player, double at)
    {
        BrandStates.GetOrCreateValue(player).LastBrandCastAt = at;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.BrandRecentCast);
    }

    internal static double? BrandRecentCastUntil(Player player, double now)
    {
        if (!BrandStates.TryGetValue(player, out var state) || !double.IsFinite(state.LastBrandCastAt)) return null;
        double until = state.LastBrandCastAt + 4.0;
        return until > now ? until : null;
    }

    public static IDisposable CleanupBrandsOnUnload() => new BrandUnloadHandle();

    sealed class BrandUnloadHandle : IDisposable
    {
        public void Dispose()
        {
            Interlocked.Exchange(ref _globalActiveBrandCount, 0);
            foreach (var (_, state) in BrandStates)
                foreach (var brand in state.Brands)
                    if (brand.ChillSource is { } token)
                        brand.AttachedMonster?.Ailments.RemoveAttachedChill(token);
            foreach (var (area, ids) in WintertidePresentedBuffs)
            {
                uint[] snapshot;
                lock (ids) { snapshot = [.. ids]; ids.Clear(); }
                foreach (uint id in snapshot)
                    area.Buffs.Clear(id, WintertideSecondaryBuffRow);
            }
            WintertidePresentedBuffs.Clear();
        }
    }

    public static void ClearBrands(Player player)
    {
        if (!BrandStates.TryGetValue(player, out var state)) return;
        foreach (var brand in state.Brands)
            ClearBrandMonsterMarkLocked(player, brand);
        int removed = state.Brands.Count;
        if (removed > 0) Interlocked.Add(ref _globalActiveBrandCount, -removed);
        state.Brands.Clear();
        state.Meteors.Clear();
        state.FoulgraspHands.Clear();
        state.TempObjects.Clear();
        state.MonsterVisuals.Clear();
        ClearWintertideEndsLocked(player, state, AreaTime(player));
        Array.Clear(state.ActiveByFamily);
        Array.Clear(state.InactiveByFamily);
        bool hadBrands = state.TotalBrands != 0;
        state.TotalBrands = 0;
        BrandStates.Remove(player);
        if (hadBrands) SkillDynamic.MarkChanged(player, SkillDynamicKey.BrandCount);
    }

    // ---- Casting: Brand, Brand Recall, Brandsurge -----------------------------------------------------------------------

    public static async Task<bool> CastBrand(Player player, ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, Func<bool> current,
        SkillCriticalRoll? criticalRoll)
    {
        int? castMs = CastMs(player, gem.Effect, skillId);
        if (castMs is null) return false;
        double delay = castMs.Value / 1000.0 * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
        int repeats = SpellRepeats(player, skillId, gem.Effect);
        var source = SupportedSkill(player, skillId);
        bool spawned = false;
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            await AreaDelay(player, repeat == 0 ? Math.Max(TickSeconds, delay) : castMs.Value / 1000d);
            await WhilePaused(player);
            if (player.Closed || player.LeavingArea || !current() || player.ActionInterruptionGeneration != recoveryGeneration
                || !SameTriggerSource(source, SupportedSkill(player, skillId))) break;
            spawned |= await ResolveCastBrand(player, skillId, gem, to, recoveryGeneration, current);
        }
        return spawned;
    }

    internal static async Task<bool> ResolveCastBrand(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) to,
        int? recoveryGeneration, Func<bool> current)
    {
        bool spawned = false;
        await SendWorldBatch(player, [], admission =>
        {
            var bytes = new WorldRecordBuilder(player, admission);
            spawned = ResolveCastBrandLocked(player, skillId, gem.Effect, to, recoveryGeneration, current, bytes);
            return bytes.Count > 0 ? bytes.Build() : null;
        });

        if (spawned) await PublishMinionOutcomes(player);
        return spawned;
    }

    static bool ResolveCastBrandLocked(Player player, ushort skillId, int effect, (int X, int Y) to,
        int? recoveryGeneration, Func<bool> current, WorldRecordBuilder bytes, PlacedAreaHit? placement = null,
        SupportedGem? capturedSkill = null, TotemState.Totem? totem = null)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
            || !current() || recoveryGeneration is int generation && player.ActionInterruptionGeneration != generation) return false;
        var supported = capturedSkill ?? SupportedSkill(player, skillId);
        if (supported.Effect != effect || !supported.RequirementsMet) return false;
        string? effectId = SkillsFor(player).EffectId(effect);
        if (BrandFamilyOf(effectId) is not { } family) return false;

        double now = AreaTime(player);
        var state = BrandStates.GetOrCreateValue(player);
        state.Epoch = player.ProjectileEpoch;
        if (recoveryGeneration is not null)
        {
            state.LastBrandCastAt = now;
            SkillDynamic.MarkChanged(player, SkillDynamicKey.BrandRecentCast);
        }

        var playerStats = PlayerStatValues(player);
        var own = supported.Stats;
        int maxTotal = BrandMaxTotal(playerStats, own);
        int count = Math.Clamp(1 + BrandStat(playerStats, "additional_number_of_brands_to_create")
            + BrandStat(own, "additional_number_of_brands_to_create"), 1, maxTotal);
        int extraChance = BrandStat(playerStats, "create_additional_brand_%_chance")
            + BrandStat(own, "create_additional_brand_%_chance");
        if (extraChance > 0 && AreaRng(player).Next(100) < extraChance) count++;

        var place = player.Layout.WalkableFor(to.X, to.Y, 0) ? to : totem?.At ?? player.Walk.Position(now);
        var session = ProjectilesFor(player);

        for (int i = 0; i < count; i++)
        {
            while (state.Brands.Count >= maxTotal && state.Brands.Count > 0)
                ExpireBrandLocked(player, session, state, state.Brands[0], now, bytes, replaced: true);

            var brand = CreateBrandLocked(state, skillId, effect, effectId!, family, supported, playerStats, place, now);
            var distiller = totem is null ? CastingMasterDistiller(player, skillId)
                : TotemDistillers.TryGetValue(totem, out var capturedDistiller) ? capturedDistiller : null;
            if (distiller is not null) BrandDistillers.Add(brand, distiller);
            brand.Placement = placement;
            brand.Totem = totem;
            if (placement is null) brand.SourceLifetime = CaptureGemSourceLifetimeLocked(player, skillId, effect);
            state.Brands.Add(brand);
            Interlocked.Increment(ref _globalActiveBrandCount);

            if (!TryAttachBrandLocked(player, session, state, brand, playerStats, now, bytes, excludeMonster: 0))
                SpawnDetachedVisualLocked(player, brand, bytes);
        }

        ReconcileBrandPresentationLocked(player, state, now, bytes);
        return true;
    }

    public static Task<bool> CastBrandRecall(Player player, ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        Func<bool> current) => CastBrandRecallFrom(player, skillId, current, origin: null);

    static async Task<bool> CastBrandRecallFrom(Player player, ushort skillId, Func<bool> current, (int X, int Y)? origin)
    {
        bool recalled = false;
        bool paid = false;
        bool foulgraspTriggered = false;
        uint extraLifeSpent = 0;
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0 || !current())
                return null;
            if (!BrandStates.TryGetValue(player, out var state) || state.Brands.Count == 0) return null;

            double now = AreaTime(player);
            var recallGem = SupportedSkill(player, skillId);
            var playerStats = PlayerStatValues(player);
            var here = origin ?? player.Walk.Position(now);
            int searchBonus = BrandStat(recallGem.Stats, "recall_sigil_target_search_range_+%")
                + BrandStat(playerStats, "recall_sigil_target_search_range_+%");
            int spendPct = BrandStat(recallGem.Stats, "brand_recall_spend_%_of_recalled_brands_cost");
            double extendAttached = BrandStat(recallGem.Stats, "sigil_recall_extend_base_skill_effect_duration") / 1000.0
                + BrandStat(playerStats, "sigil_recall_extend_base_skill_effect_duration") / 1000.0;
            double extendDetached = BrandStat(recallGem.Stats, "sigil_recall_extend_base_secondary_skill_effect_duration") / 1000.0
                + BrandStat(playerStats, "sigil_recall_extend_base_secondary_skill_effect_duration") / 1000.0;

            var bytes = new WorldRecordBuilder(player, admission);
            var session = ProjectilesFor(player);
            var recallCircles = new uint[BrandPresentations.Length];
            Dictionary<ushort, int>? foulgrasp = null;

            foreach (var brand in state.Brands.ToArray())
            {
                if (!state.Brands.Contains(brand) || brand.CannotBeRecalled) continue;
                if (!StepBrandLocked(player, session, state, brand, playerStats, now, bytes, attachOnGround: false)
                    || !state.Brands.Contains(brand)) continue;
                // Detach from old target (triggers Penance / Wintertide detach effects at old position)
                if (brand.Attached)
                    DetachBrandLocked(player, session, state, brand, now, bytes, spawnGround: false);
                else
                    RemoveDetachedVisualLocked(brand, bytes);

                // Move to the recall origin and refresh or extend the remaining duration.
                brand.At = here;
                brand.Home = here;
                brand.RecallSearchBonus = searchBonus;
                brand.DetachedAt = now;
                if (!brand.InfiniteAttachedDuration && extendAttached > 0)
                    brand.AttachedRemaining = Math.Min(brand.AttachedDurationTotal, brand.AttachedRemaining + extendAttached);
                if (extendDetached > 0)
                    brand.DetachedRemaining = Math.Min(brand.DetachedDurationTotal, brand.DetachedRemaining + extendDetached);

                ref uint circle = ref recallCircles[(int)brand.Family];
                if (circle == 0)
                    circle = SpawnTempEffectLocked(player, state, here,
                        PresentationOf(brand.Family).RecallCircleAo, now + 0.6, bytes);
                recalled = true;
                if (FoulgraspForRecallLocked(player, brand) is ushort foulgraspSkill)
                {
                    foulgrasp ??= [];
                    foulgrasp[foulgraspSkill] = foulgrasp.GetValueOrDefault(foulgraspSkill) + 1;
                }

                void Reattach()
                {
                    if (!TryAttachBrandLocked(player, session, state, brand, playerStats, now, bytes,
                        excludeMonster: 0, triggerOnAttach: false))
                        SpawnDetachedVisualLocked(player, brand, bytes);
                }

                // Armageddon Brands place the recalled meteor at the player before picking their next target.
                bool activateAtPlayer = brand.Family == BrandFamily.Cataclysm;
                if (!activateAtPlayer) Reattach();
                if (!state.Brands.Contains(brand)) continue;

                if (spendPct > 0)
                {
                    if (SupportedSkill(player, brand.SkillId).Effect != brand.Effect ||
                        !PayMana(player, brand.SkillId, out var mana, out var life, spendPct, useSpell: false, upfront: false))
                    {
                        if (activateAtPlayer) Reattach();
                        continue;
                    }
                    paid |= mana > 0 || life > 0;
                    extraLifeSpent += life;
                }
                ActivateBrandLocked(player, session, state, brand, playerStats, now, bytes, recallCircle: circle);
                if (activateAtPlayer) Reattach();
                double interval = BrandActivationSeconds(player, brand.Gem, playerStats, AttachedFraction(brand),
                    brand.Overcharged ? now - brand.OverchargedAt : 0, brand.OverchargeFasterActivationPctPerSec);
                brand.NextActivationAt = now + interval;
            }

            if (foulgrasp is not null)
                foreach (var (skill, count) in foulgrasp)
                    if (TryReleaseFoulgraspLocked(player, state, skill, count, here, now, playerStats, bytes,
                        out uint mana, out uint life))
                    {
                        foulgraspTriggered = true;
                        paid |= mana > 0 || life > 0;
                        extraLifeSpent += life;
                    }

            ApplyWintertidePrimaryLocked(player, state, now);
            ReconcileBrandPresentationLocked(player, state, now, bytes);
            return bytes.Count > 0 ? bytes.Build() : null;
        });

        if (paid) await SendSkillCost(player, extraLifeSpent, "Brand Recall activation");
        if (foulgraspTriggered) await SendNativeCooldownRefresh(player);
        if (recalled) await PublishMinionOutcomes(player);
        return true;
    }

    public static async Task<bool> CastBrandsurge(Player player, ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, Func<bool> current,
        SkillCriticalRoll? criticalRoll)
    {
        int? castMs = CastMs(player, gem.Effect, skillId);
        if (castMs is null) return false;
        double delay = castMs.Value / 1000.0 * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
        var source = SupportedSkill(player, skillId);
        int repeats = SpellRepeats(player, skillId, gem.Effect);
        bool Current() => current() && player.ActionInterruptionGeneration == recoveryGeneration
            && SameTriggerSource(source, SupportedSkill(player, skillId));
        bool released = false;
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            await AreaDelay(player, repeat == 0 ? Math.Max(TickSeconds, delay) : castMs.Value / 1000d);
            await WhilePaused(player);
            if (player.Closed || player.LeavingArea || !Current()) break;
            await ReleaseBrandsurge(player, skillId, source, to, Current);
            released = true;
        }
        return released;
    }

    static (int X, int Y)? BrandsurgeTotemAim(Player player, (int X, int Y) origin, double range, double now)
    {
        if (!BrandStates.TryGetValue(player, out var state)) return null;
        (int X, int Y)? nearest = null;
        foreach (var brand in state.Brands)
        {
            if (brand.Overcharged) continue;
            var at = BrandsurgeTarget(player, brand, now);
            double distance = Dist(origin, at);
            if (distance > range) continue;
            nearest = at;
            range = distance;
        }
        return nearest;
    }

    static bool BrandTargetable(SpawnedMonster target) =>
        target is { Hostile: true, Dead: false, Life: > 0, NonTargetable: false };

    static (int X, int Y) BrandsurgeTarget(Player player, ActiveBrand brand, double now) =>
        brand.Attached && player.Area.Monsters.TryGetValue(brand.AttachedMonsterId, out var target) && BrandTargetable(target)
            ? target.Walk.Position(now) : brand.At;

    static Task ReleaseBrandsurge(Player player, ushort skillId, SupportedGem surgeGem,
        (int X, int Y) to, Func<bool> current, (int X, int Y)? origin = null, TotemState.Totem? totem = null)
    {
        return SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
                || !current()) return null;
            var bytes = new WorldRecordBuilder(player, admission);
            double now = AreaTime(player);
            ApplyBrandsurgeLocked(player, skillId, surgeGem, totem?.At ?? origin ?? player.Walk.Position(now),
                totem?.Id ?? player.Id, to, now, bytes, totem: totem);
            return bytes.Count > 0 ? bytes.Build() : null;
        });
    }

    static void ApplyBrandsurgeLocked(Player player, ushort skillId, SupportedGem surgeGem,
        (int X, int Y) from, uint casterId, (int X, int Y) to, double now, WorldRecordBuilder bytes,
        PlacedAreaHit? placement = null, TotemState.Totem? totem = null)
    {
        if (!BrandStates.TryGetValue(player, out var state) || state.Brands.Count == 0) return;
        int fasterAct = BrandStat(surgeGem.Stats, "brand_detonate_faster_activation_%_per_second");
        if (fasterAct <= 0) fasterAct = 35;
        int fasterDur = BrandStat(surgeGem.Stats, "brand_detonate_faster_duration_%_per_second");
        if (fasterDur <= 0) fasterDur = 150;
        double dmgMore = Math.Max(0.1, 1 + BrandStat(surgeGem.Stats, "brand_detonate_detonating_brand_all_damage_+%_final") / 100.0);
        double aoeMore = SkillArea.RadiusMultiplier(BrandStat(surgeGem.Stats, "brand_detonate_detonating_brand_area_of_effect_+%_final"));

        var session = ProjectilesFor(player);
        var playerStats = PlayerStatValues(player);
        foreach (var brand in state.Brands.ToArray())
        {
            var at = BrandsurgeTarget(player, brand, now);
            if (Dist(at, to) > 100 || totem is not null && brand.Overcharged) continue;
            if (!StepBrandLocked(player, session, state, brand, playerStats, now, bytes, attachOnGround: false)
                || !state.Brands.Contains(brand)) continue;
            if (brand.Attached && double.IsFinite(brand.NextActivationAt))
            {
                double remaining = brand.NextActivationAt - now;
                if (brand.Overcharged)
                    remaining = BrandsurgeProgress(brand.NextActivationAt - brand.OverchargedAt, brand.OverchargeFasterActivationPctPerSec)
                        - BrandsurgeProgress(now - brand.OverchargedAt, brand.OverchargeFasterActivationPctPerSec);
                brand.NextActivationAt = now + BrandsurgeTimeFor(0, Math.Max(0, remaining), fasterAct);
            }
            brand.Overcharged = true;
            brand.OverchargedAt = now;
            brand.OverchargeSkillId = skillId;
            brand.OverchargeGem = surgeGem;
            brand.OverchargePlacement = placement;
            brand.OverchargeTotem = totem;
            brand.OverchargeFasterActivationPctPerSec = fasterAct;
            brand.OverchargeFasterDurationPctPerSec = fasterDur;
            brand.OverchargeDamageMore = dmgMore;
            brand.OverchargeAreaMore = aoeMore;
            // For infinite-duration base Penance Brand, give it a finite countdown so Brandsurge can detonate it
            if (brand.InfiniteAttachedDuration)
            {
                brand.InfiniteAttachedDuration = false;
                brand.AttachedDurationTotal = 2.0;
                brand.AttachedRemaining = 2.0;
            }
            SpawnBeamLocked(player, state, from, casterId, brand.At, brand.Attached ? brand.AttachedMonsterId : 0,
                BrandsurgeCastBeamRow, now + 0.35, bytes);
        }
        ApplyWintertidePrimaryLocked(player, state, now);
        ReconcileBrandPresentationLocked(player, state, now, bytes);
    }

    // ---- Brand tick (GameEvents.CompanionTick) -------------------------------------------------------------------------

    public static async Task TickBrands(Player player, double now)
    {
        if (!BrandStates.TryGetValue(player, out var state)) return;
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return null;
            if (!BrandStates.TryGetValue(player, out var live) || !ReferenceEquals(live, state)) return null;
            if (state.Brands.Count == 0 && state.Meteors.Count == 0 && state.TempObjects.Count == 0
                && state.MonsterVisuals.Count == 0 && state.WintertideEnds.Count == 0 && state.FoulgraspHands.Count == 0
                && state.TotemCasts.Count == 0)
                return null;

            var bytes = new WorldRecordBuilder(player, admission);
            var session = ProjectilesFor(player);

            // On player death or area epoch change, tear down all active brands cleanly
            if (player.PlayerLife == 0 || state.Epoch != player.ProjectileEpoch)
            {
                state.TotemCasts.Clear();
                foreach (var b in state.Brands.ToArray())
                    RemoveBrandCleanlyLocked(player, state, b, bytes);
                foreach (var m in state.Meteors)
                    if (m.VisualId != 0) bytes.Remove(m.VisualId);
                state.Meteors.Clear();
                foreach (var hand in state.FoulgraspHands) bytes.Remove(hand.Object);
                state.FoulgraspHands.Clear();
                // Beams are created after their endpoints and must be removed first.
                for (int i = state.TempObjects.Count - 1; i >= 0; i--) bytes.Remove(state.TempObjects[i].ObjectId);
                state.TempObjects.Clear();
                ClearAllBrandVisualsLocked(state, bytes);
                ClearWintertideEndsLocked(player, state, now, settleBeforeRemove: true);
                ReconcileBrandPresentationLocked(player, state, now, bytes);
                return bytes.Count > 0 ? bytes.Build() : null;
            }

            var playerStats = PlayerStatValues(player);

            for (int i = 0; i < state.TotemCasts.Count;)
            {
                var cast = state.TotemCasts[i];
                if (cast.ReleaseAt > now)
                {
                    i++;
                    continue;
                }
                state.TotemCasts.RemoveAt(i);
                bool Current() => SpellTotemCurrent(player, cast.Totem);
                using var distillerScope = TotemDistillers.TryGetValue(cast.Totem, out var distiller)
                    ? new MasterDistillerScope(distiller) : null;
                ResolveCastBrandLocked(player, cast.Totem.SkillId, cast.Effect, cast.Aim, recoveryGeneration: null,
                    Current, bytes, totem: cast.Totem);
            }

            foreach (var brand in state.Brands.ToArray())
                if (state.Brands.Contains(brand))
                    StepBrandLocked(player, session, state, brand, playerStats, now, bytes);

            // 2. Step falling Armageddon Brand meteors
            for (int i = state.Meteors.Count - 1; i >= 0; i--)
            {
                var meteor = state.Meteors[i];
                bool sourceCurrent = meteor.Totem is not { } totem || SpellTotemCurrent(player, totem);
                if (sourceCurrent && now < meteor.ImpactAt) continue;
                state.Meteors.RemoveAt(i);
                if (meteor.VisualId != 0) bytes.Remove(meteor.VisualId);
                if (sourceCurrent) ResolveArmageddonMeteorImpactLocked(player, state, meteor, playerStats, now, bytes);
            }

            // 3. Step Wintertide Brand Cold DoTs (primary attached + secondary Wintertide's End)
            ApplyWintertidePrimaryLocked(player, state, now);
            TickWintertideEndsLocked(player, state, now);
            TickFoulgraspHandsLocked(player, state, now, playerStats, bytes);

            // 4. Clean up expired temporary effects/beams
            for (int i = state.TempObjects.Count - 1; i >= 0; i--)
            {
                if (now < state.TempObjects[i].RemoveAt) continue;
                bytes.Remove(state.TempObjects[i].ObjectId);
                state.TempObjects.RemoveAt(i);
            }

            // 5. Reconcile monster buffs and HUD brand counters
            ReconcileBrandPresentationLocked(player, state, now, bytes);
            return bytes.Count > 0 ? bytes.Build() : null;
        });
    }

    public static void BrandOnMonsterKill(KillContext kill)
    {
        var player = kill.Player;
        if (Volatile.Read(ref _globalActiveBrandCount) == 0) return;
        if (!BrandStates.TryGetValue(player, out var state)) return;
        // Branded enemy chaos explosion on death (branded_enemy_explode_for_25%_life_as_chaos_on_death_chance_%)
        if (BrandMonsterMarks.TryGetValue(kill.Monster, out var mark) && mark.AttachedCount > 0)
        {
            using var _source = DamageSourceScope.Enter(SkillDamageSource(player, mark.AttachedBrands![0].SkillId));
            var playerStats = PlayerStatValues(player);
            int chance = BrandStat(playerStats, "branded_enemy_explode_for_25%_life_as_chaos_on_death_chance_%");
            if (state.Brands.Any(b => ReferenceEquals(b.AttachedMonster, kill.Monster) && b.Family is BrandFamily.Immolation or BrandFamily.Trigger))
                chance += BrandStat(playerStats, "wintertide_and_arcanist_brand_branded_enemy_explode_for_25%_life_as_chaos_on_death_chance_%");
            if (chance > 0 && AreaRng(player).Next(100) < chance && kill.Monster.MaxLife > 0)
            {
                double chaosDmg = kill.Monster.MaxLife * 0.25;
                double now = AreaTime(player);
                foreach (var (id, m) in player.Area.MonstersNear(kill.At, 22, now).ToArray())
                {
                    if (ReferenceEquals(m, kill.Monster) || m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, NonTargetable: false })
                        continue;
                    if (Dist(m.Walk.Position(now), kill.At) > 22) continue;
                    var packet = m.Effects.IsImmuneTo(DamageType.Chaos) ? DamagePacket.Empty : DamagePacket.Of(DamageType.Chaos, chaosDmg, chaosDmg);
                    var mitigated = DamageModel.Mitigate(packet, type => MonsterHitResistance(m, type, default, now));
                    int chaos = (int)Math.Floor(mitigated.Components.Sum(c => c.Range.Min) * MonsterDamageTaken(m, false, now, false, true, true));
                    int physical = PoachersAddedPhysical(m, now).Roll(AreaRng(player));
                    int damage = physical == 0 ? chaos : ActorScale.Saturate((long)chaos + MonsterTakesMitigated(m,
                        DamagePacket.Of(DamageType.Physical, physical, physical), spell: false, now));
                    if (damage <= 0 || ApplyTypedMonsterHitLocked(player, m, damage, chaos,
                        cull: new Cull(0, 0, CannotKill: playerStats.GetValueOrDefault(Stat.HitsCannotKillEnemies) != 0)
                        { OnlyKillsFrozen = playerStats.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0 }) is not { } hit) continue;
                    if (hit is { Life: 0, StageStarts: false })
                        KilledByOwnHitLocked(player, id, m, playerStats, null, now, AreaRng(player), sourceEffect: -1);
                    CommitAcceptedHitLocked(player, id, m, hit, damage, now, "branded enemy explosion", playerKill: true);
                }
            }
        }
    }

    // ---- Core Lifecycle Helpers -----------------------------------------------------------------------------------------

    static ActiveBrand CreateBrandLocked(BrandState state, ushort skillId, int effect, string effectId,
        BrandFamily family, SupportedGem gem, IReadOnlyDictionary<uint, int> player, (int X, int Y) at, double now)
    {
        var own = gem.Stats;
        double attachedDur = BrandAttachedDurationSeconds(player, own);
        double detachedDur = BrandDetachedDurationSeconds(player, own);
        return new ActiveBrand
        {
            Id = state.NextBrandId++,
            SkillId = skillId,
            Effect = effect,
            EffectId = effectId,
            Family = family,
            Level = gem.Level,
            Quality = gem.Quality,
            Gem = gem,
            At = at,
            Home = at,
            CreatedAt = now,
            SteppedAt = now,
            DetachedAt = now,
            AttachedDurationTotal = attachedDur,
            AttachedRemaining = attachedDur,
            DetachedDurationTotal = detachedDur,
            DetachedRemaining = detachedDur,
            InfiniteAttachedDuration = BrandStat(own, "brand_atttached_duration_is_infinite") != 0,
            CannotBeRecalled = BrandStat(own, "brand_cannot_be_recalled") != 0,
            RemovedAfterActivating = BrandStat(own, "brand_removed_after_activating") != 0,
            ReattachOnActivation = BrandStat(own, "brands_reattach_on_activation") != 0,
            PenancePulses = BrandStat(own, "penance_brand_pulses_instead_of_explode") != 0,
            PenanceSpreads = BrandStat(own, "penance_brand_spreads_energy") != 0,
            PenanceExplodesOnDetach = BrandStat(own, "penance_brand_explodes_on_death_and_detach") != 0,
        };
    }

    static bool BrandTargetPresent(Player player, ActiveBrand brand) =>
        player.Area.Monsters.TryGetValue(brand.AttachedMonsterId, out var target)
        && ReferenceEquals(target, brand.AttachedMonster)
        && target is { Hostile: true, Dead: false, Life: > 0, NonTargetable: false };

    static bool StepBrandLocked(Player player, ProjectileSession session, BrandState state, ActiveBrand brand,
        IReadOnlyDictionary<uint, int> playerStats, double now, WorldRecordBuilder bytes, bool attachOnGround = true)
    {
        if (now < brand.SteppedAt) return false;
        if (brand.Placement is null && !RefreshBrandSourceLocked(player, brand))
        {
            RemoveBrandCleanlyLocked(player, state, brand, bytes);
            return false;
        }
        bool detached = false;
        if (brand.Attached && !BrandTargetPresent(player, brand))
        {
            double endedAt = Math.Clamp(brand.AttachedMonster!.LastLifeEndedAt ?? now, brand.SteppedAt, now);
            if (!AdvanceBrandDurationLocked(state, brand, endedAt))
            {
                ExpireBrandLocked(player, session, state, brand, brand.SteppedAt, bytes, replaced: false);
                return true;
            }
            DetachBrandLocked(player, session, state, brand, endedAt, bytes, spawnGround: true);
            detached = true;
        }

        int activations = 0;
        while (brand.Attached && brand.NextActivationAt <= now)
        {
            // Leave the original deadline queued if a long gap exceeds this frame's work budget.
            if (activations++ >= MaxBrandActivationsPerStep) return false;
            double at = Math.Max(brand.SteppedAt, brand.NextActivationAt);
            if (!AdvanceBrandDurationLocked(state, brand, at))
            {
                ExpireBrandLocked(player, session, state, brand, brand.SteppedAt, bytes, replaced: false);
                return true;
            }
            brand.At = brand.AttachedMonster!.Walk.Position(at);
            double interval = BrandActivationSeconds(player, brand.Gem, playerStats, AttachedFraction(brand),
                brand.Overcharged ? at - brand.OverchargedAt : 0, brand.OverchargeFasterActivationPctPerSec, at);
            brand.NextActivationAt = at + interval;

            ActivateBrandLocked(player, session, state, brand, playerStats, at, bytes);
            if (!state.Brands.Contains(brand)) return true;
            if (brand.RemovedAfterActivating)
            {
                ExpireBrandLocked(player, session, state, brand, at, bytes, replaced: false);
                return true;
            }
            bool masteryReady = at - brand.LastActivationReattachAt >= IndecisionReattachInterval - 1e-9
                && BrandStat(playerStats, "brands_reattach_on_activation") != 0;
            bool reattach = brand.ReattachOnActivation || masteryReady
                || (brand.Family == BrandFamily.Cataclysm
                    && BrandStat(playerStats, "armageddon_brand_brands_attach_to_new_enemy_each_activation_%_chance") is int chance and > 0
                    && AreaRng(player).Next(100) < chance);
            bool switchReady = brand.EffectId != "StormBrandAltX" || at - brand.AttachedAt >= IndecisionReattachInterval - 1e-9;
            if (reattach && switchReady && FindAttachTargetLocked(player, state, brand, playerStats, at,
                excludeMonster: brand.AttachedMonsterId) is { } next)
            {
                DetachBrandLocked(player, session, state, brand, at, bytes, spawnGround: false);
                brand.LastActivationReattachAt = at;
                AttachToMonsterLocked(player, state, brand, next.Id, next.Monster, playerStats, at, bytes,
                    triggerImmediately: false, session);
            }
            else if (!BrandTargetPresent(player, brand))
            {
                DetachBrandLocked(player, session, state, brand, at, bytes, spawnGround: true);
                detached = true;
                break;
            }
        }

        if (!AdvanceBrandDurationLocked(state, brand, now))
            ExpireBrandLocked(player, session, state, brand, brand.SteppedAt, bytes, replaced: false);
        else if (brand.AttachedMonster is { } current)
            brand.At = current.Walk.Position(now);
        else if (attachOnGround && !detached)
            TryAttachBrandLocked(player, session, state, brand, playerStats, now, bytes, excludeMonster: 0);
        return true;
    }

    static bool RefreshBrandSourceLocked(Player player, ActiveBrand brand)
    {
        using var distillerScope = BrandDistillers.TryGetValue(brand, out var distiller) ? new MasterDistillerScope(distiller) : null;
        var live = SupportedSkill(player, brand.SkillId);
        if (live.Effect != brand.Effect || !live.RequirementsMet || live.Host != brand.Gem.Host
            || live.WornGrant != brand.Gem.WornGrant
            || brand.SourceLifetime is { } lifetime && !player.GemSourceLifetimes.IsCurrent(lifetime)
            || !ReferenceEquals(live.SourceGem is { } item ? PlayerInventories.GemIdentity(item) : null,
                brand.Gem.SourceGem is { } previous ? PlayerInventories.GemIdentity(previous) : null)
            || PlacedKind(live) is not (false, false)
            || (brand.Totem is { } totem ? !SpellTotemCurrent(player, totem) : live.Stats.GetValueOrDefault(Stat.IsTotem) != 0))
            return false;
        // A new activation reads the current supports. The duration already granted at placement stays on the brand.
        brand.Gem = live;
        brand.Level = live.Level;
        brand.Quality = live.Quality;
        return true;
    }

    static bool AdvanceBrandDurationLocked(BrandState state, ActiveBrand brand, double until)
    {
        double from = brand.SteppedAt;
        until = Math.Max(from, until);
        bool attached = brand.Attached;
        ref double remaining = ref (attached ? ref brand.AttachedRemaining : ref brand.DetachedRemaining);
        bool finite = !attached || !brand.InfiniteAttachedDuration;
        if (finite)
        {
            double start = from;
            while (attached && brand.AttachedRateChanges is { } changes
                && changes.TryPeek(out var change) && change.At <= until)
            {
                double boundary = Math.Max(start, change.At);
                start = SpendBrandDuration(brand, ref remaining, start, boundary, brand.AttachedExpiryRate);
                if (remaining == 0) break;
                changes.Dequeue();
                brand.AttachedExpiryRate = change.Rate;
            }
            double rate = attached ? brand.AttachedExpiryRate : 1;
            until = remaining > 0 ? SpendBrandDuration(brand, ref remaining, start, until, rate) : start;
        }
        if (brand.WintertidePrimaryDps > 0 && brand.AttachedMonster is { } target && until > from)
        {
            uint id = brand.AttachedMonsterId;
            if (!state.MonsterVisuals.TryGetValue(id, out var vis)) state.MonsterVisuals[id] = vis = new();
            if (!ReferenceEquals(vis.WintertideTarget, target))
            {
                vis.WintertideTarget = target;
                vis.WintertideCarry = vis.WintertidePending = 0;
            }
            vis.WintertidePending += (until - from) * brand.WintertidePrimaryDps
                * MonsterDotTakenOver(target, DamageType.Cold, from, until, until);
        }
        brand.SteppedAt = until;
        return !finite || remaining > 0;
    }

    static double SpendBrandDuration(ActiveBrand brand, ref double remaining, double from, double until, double rate)
    {
        double spent = until - from;
        if (brand.Overcharged)
        {
            int faster = brand.OverchargeFasterDurationPctPerSec;
            double start = from - brand.OverchargedAt;
            spent = BrandsurgeProgress(until - brand.OverchargedAt, faster) - BrandsurgeProgress(start, faster);
            if (spent * rate >= remaining)
                until = brand.OverchargedAt + BrandsurgeTimeFor(start, remaining / rate, faster);
        }
        else if (spent * rate >= remaining)
            until = from + remaining / rate;
        remaining = Math.Max(0, remaining - spent * rate);
        return until;
    }

    static void TrackAttachedBrandExpiryRate(SpawnedMonster monster, double now, double rate)
    {
        if (Volatile.Read(ref _globalActiveBrandCount) == 0
            || !BrandMonsterMarks.TryGetValue(monster, out var mark) || mark.AttachedBrands is not { } attached) return;
        // Activations can still be due before this change. Consume the boundary in the brand's own timeline.
        foreach (var brand in attached)
        {
            if (brand.InfiniteAttachedDuration) brand.AttachedExpiryRate = rate;
            else (brand.AttachedRateChanges ??= new()).Enqueue((now, rate));
        }
    }

    static double AttachedFraction(ActiveBrand brand) =>
        brand.InfiniteAttachedDuration || brand.AttachedDurationTotal <= 0
            ? 0 : Math.Clamp(1.0 - brand.AttachedRemaining / brand.AttachedDurationTotal, 0, 1);

    static (uint Id, SpawnedMonster Monster)? FindAttachTargetLocked(Player player, BrandState state,
        ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats, double now, uint excludeMonster)
    {
        double detachedSecs = brand.Attached ? 0 : Math.Max(0, now - brand.DetachedAt);
        double range = BrandAttachmentRange(playerStats, brand.Gem.Stats, detachedSecs, brand.RecallSearchBonus);
        int perTargetLimit = BrandMaxPerTarget(playerStats, brand.Gem.Stats);

        uint bestId = 0;
        SpawnedMonster? bestMonster = null;
        double bestDist = double.MaxValue;
        foreach (var (id, m) in player.Area.MonstersNear(brand.At, range, now))
        {
            if (id == excludeMonster || m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
                || m.OwnerId is not null || MonsterAsleep(player, id)) continue;
            double d = Dist(m.Walk.Position(now), brand.At);
            if (d > range || d >= bestDist) continue;
            int attachedCount = 0;
            for (int i = 0; i < state.Brands.Count; i++)
                if (state.Brands[i].AttachedMonsterId == id) attachedCount++;
            if (attachedCount >= perTargetLimit) continue;
            bestDist = d;
            bestId = id;
            bestMonster = m;
        }
        return bestMonster is not null ? (bestId, bestMonster) : null;
    }

    static bool TryAttachBrandLocked(Player player,
        ProjectileSession session, BrandState state, ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats,
        double now, WorldRecordBuilder bytes, uint excludeMonster, bool triggerOnAttach = true)
    {
        var target = FindAttachTargetLocked(player, state, brand, playerStats, now, excludeMonster);
        if (target is null) return false;
        AttachToMonsterLocked(player, state, brand, target.Value.Id, target.Value.Monster, playerStats, now, bytes,
            triggerOnAttach, session);
        return true;
    }

    static void AttachToMonsterLocked(Player player, BrandState state, ActiveBrand brand, uint monsterId,
        SpawnedMonster monster, IReadOnlyDictionary<uint, int> playerStats, double now, WorldRecordBuilder bytes,
        bool triggerImmediately, ProjectileSession session)
    {
        var fromAt = brand.At;
        brand.RecallSearchBonus = 0;
        var targetAt = monster.Walk.Position(now);
        bool attachBeam = Dist(fromAt, targetAt) >= 2;
        uint source = 0;
        if (attachBeam)
        {
            // Beam endpoints retain their object reference until removal, including immediate attachments.
            SpawnDetachedVisualLocked(player, brand, bytes);
            source = brand.GroundObjectId;
            state.TempObjects.Add((source, now + 0.25));
            brand.GroundObjectId = 0;
        }
        else RemoveDetachedVisualLocked(brand, bytes);

        brand.AttachedMonsterId = monsterId;
        brand.AttachedMonster = monster;
        brand.AttachedAt = now;
        brand.At = targetAt;
        brand.AttachedExpiryRate = monster.RecipientDebuffRate;

        var mark = BrandMonsterMarks.GetOrCreateValue(monster);
        (mark.AttachedBrands ??= []).Add(brand);
        brand.AttachedTakenPct = BrandStat(playerStats, "sigil_attached_target_damage_taken_+%");
        mark.TakenPct += brand.AttachedTakenPct;

        // Visual attach beam from old location to target
        if (attachBeam)
            SpawnBeamLocked(player, state, fromAt, source, brand.At, monsterId, PresentationOf(brand.Family).AttachBeamRow, now + 0.25, bytes);

        double interval = BrandActivationSeconds(player, brand.Gem, playerStats, AttachedFraction(brand),
            brand.Overcharged ? now - brand.OverchargedAt : 0, brand.OverchargeFasterActivationPctPerSec);
        if (triggerImmediately)
        {
            brand.NextActivationAt = now + interval;
            ActivateBrandLocked(player, session, state, brand, playerStats, now, bytes);
            if (state.Brands.Contains(brand) && brand.RemovedAfterActivating)
                ExpireBrandLocked(player, session, state, brand, now, bytes, replaced: false);
        }
        else
        {
            brand.NextActivationAt = now + interval;
        }
    }

    static void DetachBrandLocked(Player player,
        ProjectileSession session, BrandState state, ActiveBrand brand, double now, WorldRecordBuilder bytes, bool spawnGround)
    {
        if (!brand.Attached) return;
        var oldMonster = brand.AttachedMonster!;
        uint oldId = brand.AttachedMonsterId;
        var at = oldMonster.Walk.Position(now);
        brand.At = at;

        var playerStats = PlayerStatValues(player);
        // Trigger end-of-attachment effects before detaching
        if (brand.PenanceExplodesOnDetach)
            TriggerPenanceExplosionLocked(player, state, brand, oldId, oldMonster, at, playerStats, now, bytes);
        else if (brand.Family == BrandFamily.Immolation)
            TriggerWintertideEndLocked(player, state, brand, at, playerStats, now, bytes);

        ClearBrandMonsterMarkLocked(player, brand);
        brand.AttachedMonsterId = 0;
        brand.AttachedMonster = null;
        brand.DetachedAt = now;
        brand.Energy = 0;

        // spawnGround means the target is gone: the brand goes back to its cast/recall position (end effects stay at `at`).
        if (spawnGround) brand.At = brand.Home;
        if (spawnGround && state.Brands.Contains(brand))
            SpawnDetachedVisualLocked(player, brand, bytes);
    }

    static void ExpireBrandLocked(Player player,
        ProjectileSession session, BrandState state, ActiveBrand brand, double now, WorldRecordBuilder bytes, bool replaced)
    {
        if (!state.Brands.Contains(brand)) return;
        var playerStats = PlayerStatValues(player);
        bool wasAttached = brand.Attached;
        var oldMonster = brand.AttachedMonster;
        uint oldId = brand.AttachedMonsterId;
        var at = wasAttached && oldMonster is not null ? oldMonster.Walk.Position(now) : brand.At;

        // End-of-attachment effects (Penance Brand explosion, Wintertide's End)
        if (wasAttached && oldMonster is not null)
        {
            if (brand.PenanceExplodesOnDetach)
                TriggerPenanceExplosionLocked(player, state, brand, oldId, oldMonster, at, playerStats, now, bytes);
            else if (brand.Family == BrandFamily.Immolation)
                TriggerWintertideEndLocked(player, state, brand, at, playerStats, now, bytes);

            // Brand Mastery Brand1: "Recover 10% of Mana when a Brand expires while Attached"
            if (!replaced && !ManaRecoveryBlocked(player, now)
                && BrandStat(playerStats, "recover_%_mana_when_attached_brand_expires") is int manaPct and > 0)
            {
                uint gain = (uint)Math.Max(1, player.Pools.Mana * (long)manaPct / 100);
                uint cap = (uint)Math.Max(0, UnreservedMana(player));
                if (player.PlayerMana < cap)
                {
                    player.PlayerMana = Math.Min(cap, player.PlayerMana + gain);
                    var (flat, bp) = ReservedManaWire(player);
                    bytes.World(player.Id, InstanceProtocol.LifeUpdate(player.Id, player.PlayerMana, flat, pool: ManaPool, u2a: bp,
                        u2c: InstanceProtocol.LifeReasonCost));
                }
            }
        }

        // Brandsurge overcharged expiry explosion!
        if (brand.Overcharged && brand.OverchargeGem is not null)
            TriggerBrandsurgeExplosionLocked(player, state, brand, at, playerStats, now, bytes);

        RemoveBrandCleanlyLocked(player, state, brand, bytes);
    }

    static void RemoveBrandCleanlyLocked(Player player, BrandState state, ActiveBrand brand, WorldRecordBuilder bytes)
    {
        RemoveDetachedVisualLocked(brand, bytes);
        ClearBrandMonsterMarkLocked(player, brand);
        brand.AttachedMonsterId = 0;
        brand.AttachedMonster = null;
        if (state.Brands.Remove(brand))
            Interlocked.Decrement(ref _globalActiveBrandCount);
    }

    static void ClearBrandMonsterMarkLocked(Player player, ActiveBrand brand)
    {
        foreach (var (recipient, id) in brand.SpreadRecipients)
        {
            if (!BrandMonsterMarks.TryGetValue(recipient, out var spread) || !ReferenceEquals(spread.SpreadSource, brand))
                continue;
            spread.SpreadSource = null;
            // Another brand may have built up energy on this target after the single spread stack.
            SetPenanceEnergyLocked(player.Area, id, recipient, spread, Math.Max(0, spread.PenanceEnergy - 1));
        }
        brand.SpreadRecipients.Clear();

        if (brand.AttachedMonster is not { } monster) return;
        if (brand.ChillSource is { } token) monster.Ailments.RemoveAttachedChill(token);
        if (!BrandMonsterMarks.TryGetValue(monster, out var mark)) return;
        mark.TakenPct -= brand.AttachedTakenPct;
        brand.AttachedTakenPct = 0;
        brand.WintertidePrimaryDps = 0;
        mark.AttachedBrands?.Remove(brand);
        brand.AttachedRateChanges?.Clear();
        if (brand.Family == BrandFamily.Magma) ClearPenanceEnergyLocked(player.Area, brand.AttachedMonsterId, monster, mark);
        else if (mark.AttachedCount == 0 && mark.PenanceEnergy == 0) BrandMonsterMarks.Remove(monster);
    }

    static void SetPenanceEnergyLocked(GameArea area, uint id, SpawnedMonster monster, MonsterBrandMark mark, int energy)
    {
        bool changed = mark.PenanceEnergy != energy;
        mark.PenanceEnergy = energy;
        if (changed && ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster))
        {
            if (energy == 0) area.Buffs.Clear(id, PenanceEnergyBuffRow);
            else area.Buffs.Set(id, PenanceEnergyBuff((ushort)energy));
        }
        if (energy == 0 && mark.AttachedCount == 0) BrandMonsterMarks.Remove(monster);
    }

    static void ClearPenanceEnergyLocked(GameArea area, uint id, SpawnedMonster monster, MonsterBrandMark mark)
    {
        mark.SpreadSource?.SpreadRecipients.Remove(monster);
        mark.SpreadSource = null;
        SetPenanceEnergyLocked(area, id, monster, mark, 0);
    }

    // ---- Per-Brand Activation Dispatcher --------------------------------------------------------------------------------

    static void ActivateBrandLocked(Player player,
        ProjectileSession session, BrandState state, ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats,
        double now, WorldRecordBuilder bytes, uint recallCircle = 0)
    {
        switch (brand.Family)
        {
            case BrandFamily.Conduit:
                ActivateStormBrandLocked(player, state, brand, playerStats, now, bytes, recallCircle);
                break;
            case BrandFamily.Cataclysm:
                ActivateArmageddonBrandLocked(player, state, brand, playerStats, now, bytes, fromRecall: recallCircle != 0);
                break;
            case BrandFamily.Magma:
                ActivatePenanceBrandLocked(player, state, brand, playerStats, now, bytes);
                break;
            case BrandFamily.Immolation:
                ActivateWintertideBrandLocked(player, state, brand, playerStats, now);
                break;
            case BrandFamily.Trigger:
                ActivateArcanistBrandLocked(player, session, brand, playerStats, now);
                break;
        }
    }

    // ---- 1. Storm Brand (+ Indecision) ----------------------------------------------------------------------------------

    static void ActivateStormBrandLocked(
        Player player, BrandState state, ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats,
        double now, WorldRecordBuilder bytes, uint recallCircle)
    {
        var origin = brand.At;
        if (brand.Totem is not null) playerStats = TotemCasterStats(playerStats);
        var areaStats = BrandAreaStats(player, brand, playerStats);
        int Get(uint stat) => areaStats.GetValueOrDefault(stat);
        int impactRadius = Math.Max(4, SkillArea.Radius(SkillArea.BaseRadius(brand.EffectId, Get), Get, spell: true));
        int beamTargets = Math.Max(1, BrandStat(brand.Gem.Stats, "conduit_sigil_number_of_beam_targets"));
        int extraChainChance = BrandStat(playerStats, "storm_brand_additional_chain_chance_%")
            + BrandStat(brand.Gem.Stats, "storm_brand_additional_chain_chance_%");
        if (extraChainChance > 0 && AreaRng(player).Next(100) < extraChainChance) beamTargets++;

        var targets = new List<(uint Id, SpawnedMonster Monster, (int X, int Y) At)>(beamTargets);
        if (brand.Attached && brand.AttachedMonster is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, NonTargetable: false } attached)
            targets.Add((brand.AttachedMonsterId, attached, attached.Walk.Position(now)));

        if (targets.Count < beamTargets)
        {
            int searchRadius = Math.Max(4, SkillArea.Radius(StormBrandBeamSearchRadius, Get, spell: true));
            var extras = player.Area.MonstersNear(origin, searchRadius)
                .Where(kv => kv.Key != brand.AttachedMonsterId
                    && kv.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false, OwnerId: null })
                .Select(kv => (Id: kv.Key, Monster: kv.Value, At: kv.Value.Walk.Position(now)))
                .Where(hit => Dist(hit.At, origin) <= searchRadius)
                .OrderBy(hit => Dist(hit.At, origin))
                .ThenBy(hit => hit.Id)
                .Take(beamTargets - targets.Count);
            targets.AddRange(extras);
        }

        if (targets.Count == 0) return;

        // All impacts from one activation share a hit set. Later activations and other brands can hit again.
        var victims = new Dictionary<uint, SpawnedMonster>(targets.Count);
        // Recall can activate a detached brand. Its stationary circle outlives every beam from this activation.
        uint source = brand.Attached ? brand.AttachedMonsterId : recallCircle;
        foreach (var (id, monster, at) in targets)
        {
            victims.Add(id, monster);
            if (id != brand.AttachedMonsterId)
                SpawnBeamLocked(player, state, origin, source, at, id,
                    StormBrandDamageBeamRow, now + 0.25, bytes);
            SpawnTempEffectLocked(player, state, at, StormBrandImpactAo, now + 0.25, bytes);
        }
        var hydro = ProjectilesFor(player);
        foreach (var (_, _, at) in targets)
        {
                if (brand.Attached && brand.Placement is null && brand.Totem is null)
                    hydro.HydrospheresInArea(brand.SkillId, brand.Effect, at, impactRadius, spell: true,
                        criticalRoll: null, targetFilter: null, damageMore: 1, extraShockChance: 0);
            foreach (var (id, monster) in player.Area.MonstersNear(at, impactRadius))
            {
                if (monster is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false, OwnerId: null }
                    && Dist(monster.Walk.Position(now), at) <= impactRadius)
                    victims.TryAdd(id, monster);
            }
        }

        int attachedMorePct = BrandStat(brand.Gem.Stats, "sigil_attached_target_hit_damage_+%_final");
        int extraPen = BrandStat(playerStats, "storm_brand_attached_target_lightning_penetration_%")
            + BrandStat(playerStats, "sigil_attached_target_lightning_penetration_%");
        var multipliers = BrandHitMultipliers(player, playerStats, brand.Gem);
        foreach (var (id, monster) in victims)
        {
            bool isBranded = id == brand.AttachedMonsterId;
            double hitMore = isBranded ? Math.Max(0, 1 + attachedMorePct / 100.0) : 1.0;
            DealBrandSpellHitLocked(player, brand.SkillId, brand.Gem, playerStats, multipliers, id, monster,
                now, hitMore, ailmentMore: 1.0, extraPenetrationType: isBranded && extraPen > 0 ? (DamageType.Lightning, extraPen) : null,
                label: brand.EffectId, placement: brand.Placement, totem: brand.Totem);
        }
    }

    // ---- 2. Armageddon Brand (+ Volatility, Recall) ---------------------------------------------------------------------

    static void ActivateArmageddonBrandLocked(Player player, BrandState state, ActiveBrand brand,
        IReadOnlyDictionary<uint, int> playerStats, double now, WorldRecordBuilder bytes, bool fromRecall)
    {
        var at = brand.At;
        int radius = BrandEffectiveRadius(player, brand, playerStats);
        uint visualId = player.TakeObjectId();
        bytes.Create(visualId, InstanceEntities.CreateObject(visualId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, ArmageddonMeteorAo) { Flags0 = EffectObject.FixedRotation }.Blob()));
        bytes.Presentation(visualId, InstanceProtocol.EnterWakeZone(visualId));

        state.Meteors.Add(new PendingMeteor
        {
            VisualId = visualId,
            SkillId = brand.SkillId,
            Effect = brand.Effect,
            EffectId = brand.EffectId,
            Gem = brand.Gem,
            At = at,
            BrandedTargetId = brand.AttachedMonsterId,
            ImpactAt = now + ArmageddonMeteorDelaySeconds,
            FromRecall = fromRecall,
            Radius = radius,
            AreaMore = 1.0,
            Placement = brand.Placement,
            Totem = brand.Totem,
        });
    }

    static void ResolveArmageddonMeteorImpactLocked(
        Player player, BrandState state, PendingMeteor meteor, IReadOnlyDictionary<uint, int> playerStats,
        double now, WorldRecordBuilder bytes)
    {
        if (meteor.Totem is not null) playerStats = TotemCasterStats(playerStats);
        using var distillerScope = meteor.Totem is { } totem && TotemDistillers.TryGetValue(totem, out var distiller)
            ? new MasterDistillerScope(distiller) : null;
        float scale = (float)Math.Clamp(meteor.Radius / 22.0, 0.5, 3.0);
        SpawnTempEffectLocked(player, state, meteor.At, ArmageddonImpactAo, now + 0.5, bytes, scale);

        int attachedMorePct = BrandStat(meteor.Gem.Stats, "sigil_attached_target_hit_damage_+%_final");
        // Armageddon Brand of Recall (ArmageddonBrandAltY) has -80% hit damage on normal activations,
        // bypassed when triggered by Brand Recall.
        bool bypassPenalty = meteor.FromRecall && meteor.EffectId == "ArmageddonBrandAltY";
        int extraFirePen = BrandStat(playerStats, "armageddon_brand_attached_target_fire_penetration_%")
            + BrandStat(playerStats, "sigil_attached_target_fire_penetration_%");
        var multipliers = BrandHitMultipliers(player, playerStats, meteor.Gem);

        foreach (var (id, m) in player.Area.MonstersNear(meteor.At, meteor.Radius, now).ToArray())
        {
            if (m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
                || m.OwnerId is not null || MonsterAsleep(player, id)
                || Dist(m.Walk.Position(now), meteor.At) > meteor.Radius) continue;
            bool isBranded = id == meteor.BrandedTargetId;
            double hitMore = isBranded && !bypassPenalty ? Math.Max(0, 1 + attachedMorePct / 100.0) : 1.0;
            DealBrandSpellHitLocked(player, meteor.SkillId, meteor.Gem, playerStats, multipliers, id, m,
                now, hitMore, ailmentMore: 1.0,
                extraPenetrationType: isBranded && extraFirePen > 0 ? (DamageType.Fire, extraFirePen) : null,
                label: meteor.EffectId, placement: meteor.Placement, totem: meteor.Totem);
        }
    }

    // ---- 3. Penance Brand (+ Dissipation, Conduction) -------------------------------------------------------------------

    static double PenanceSpreadRadius(ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats,
        (int X, int Y) sourceAt, (int X, int Y) brandAt)
    {
        double radius = PenanceBaseSpreadRadiusCells;
        int bonus = BrandStat(brand.Gem.Stats, "penance_brand_base_spread_radius_+");
        if (bonus <= 0) return radius;
        double attachRange = BrandAttachmentRange(playerStats, brand.Gem.Stats);
        if (!(attachRange > 0)) return radius;
        double scale = Math.Clamp(1 - Dist(sourceAt, brandAt) / attachRange, 0, 1);
        return radius + bonus * scale;
    }

    // A recipient that is still a live hostile enemy keeps its mark while temporarily ineligible (Invulnerable or
    // Asleep); only a dead, replaced, unowned or drained recipient is permanently stale and pruned.
    static bool PenanceSpreadHolderValid(SpawnedMonster monster) =>
        monster is { Hostile: true, Dead: false, Life: > 0, NonTargetable: false } && monster.OwnerId is null;

    static bool PenanceSpreadEligible(Player player, uint id, SpawnedMonster monster) =>
        PenanceSpreadHolderValid(monster) && !monster.Invulnerable && !monster.Asleep && !MonsterAsleep(player, id);

    static bool PenanceCanReceiveSpread(Player player, uint id, SpawnedMonster monster) =>
        PenanceSpreadEligible(player, id, monster)
        && (!BrandMonsterMarks.TryGetValue(monster, out var mark) || mark.PenanceEnergy == 0);

    static SpawnedMonster? NearestPenanceSpreadTarget(Player player, uint sourceId, uint targetId,
        (int X, int Y) sourceAt, double spreadRadius, double now, List<EntityId> candidateIds, out uint chosenId)
    {
        uint bestId = 0;
        SpawnedMonster? chosen = null;
        double chosenDist = double.MaxValue;
        var area = player.Area;
        if (area.Grid.Count > 0)
        {
            candidateIds.Clear();
            area.Grid.Near(sourceAt, (int)Math.Ceiling(spreadRadius) + GameArea.WalkSlack, candidateIds);
            foreach (var entity in candidateIds)
                if (area.Monsters.TryGetValue(entity.Value, out var other)) Consider(entity.Value, other);
        }
        else
        {
            // An area whose grid has not been stepped (tests/fixtures) still spreads from its monster table.
            foreach (var (otherId, other) in area.Monsters) Consider(otherId, other);
        }
        chosenId = bestId;
        return chosen;

        void Consider(uint otherId, SpawnedMonster other)
        {
            if (otherId == sourceId || otherId == targetId || !PenanceCanReceiveSpread(player, otherId, other)) return;
            double distance = Dist(other.Walk.Position(now), sourceAt);
            if (distance > spreadRadius || distance > chosenDist
                || (distance == chosenDist && bestId != 0 && otherId >= bestId)) return;
            bestId = otherId;
            chosen = other;
            chosenDist = distance;
        }
    }

    static void ActivatePenanceBrandLocked(
        Player player, BrandState state, ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats,
        double now, WorldRecordBuilder bytes)
    {
        if (!brand.Attached || brand.AttachedMonster is not { } target) return;
        uint targetId = brand.AttachedMonsterId;
        var at = target.Walk.Position(now);

        // Dissipation (PenanceBrandAltX): builds energy on the brand/enemy and pulses AoE damage EVERY activation!
        if (brand.PenancePulses)
        {
            var mark = BrandMonsterMarks.GetOrCreateValue(target);
            brand.Energy = Math.Min(PenanceMaxEnergy, mark.PenanceEnergy + 1);
            SetPenanceEnergyLocked(player.Area, targetId, target, mark, brand.Energy);

            int perEnergyHit = BrandStat(brand.Gem.Stats, "magma_brand_hit_damage_+%_final_per_additional_pustule");
            int perEnergyAilment = BrandStat(brand.Gem.Stats, "magma_brand_ailment_damage_+%_final_per_additional_pustule");
            int attachedMorePct = BrandStat(brand.Gem.Stats, "sigil_attached_target_hit_damage_+%_final");
            int extraEnergy = Math.Max(0, brand.Energy - 1);
            double energyHitMore = Math.Max(0, 1 + extraEnergy * perEnergyHit / 100.0);
            double energyAilmentMore = Math.Max(0, 1 + extraEnergy * perEnergyAilment / 100.0);

            if (brand.Totem is not null) playerStats = TotemCasterStats(playerStats);
            int radius = PenanceRadius(player, brand, playerStats, null, brand.Energy);
            bool atMax = brand.Energy >= PenanceMaxEnergy;
            SpawnTempEffectLocked(player, state, at, atMax ? PenanceExplosionBigAo : PenanceExplosionSmallAo,
                now + 0.45, bytes, (float)Math.Clamp(radius / 22.0, 0.5, 3.0));
            var multipliers = BrandHitMultipliers(player, playerStats, brand.Gem);

            foreach (var (id, m) in player.Area.MonstersNear(at, radius, now).ToArray())
            {
                if (m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
                    || m.OwnerId is not null || MonsterAsleep(player, id)
                    || Dist(m.Walk.Position(now), at) > radius) continue;
                double brandedMore = id == targetId ? Math.Max(0, 1 + attachedMorePct / 100.0) : 1.0;
                DealBrandSpellHitLocked(player, brand.SkillId, brand.Gem, playerStats, multipliers, id, m,
                    now, energyHitMore * brandedMore, energyAilmentMore, label: "PenanceBrandAltX", placement: brand.Placement, totem: brand.Totem);
            }
            return;
        }

        // Base Penance Brand & Penance Brand of Conduction: build energy stacks on the attached enemy
        var targetMark = BrandMonsterMarks.GetOrCreateValue(target);
        brand.Energy = Math.Min(PenanceMaxEnergy, targetMark.PenanceEnergy + 1);
        SetPenanceEnergyLocked(player.Area, targetId, target, targetMark, brand.Energy);

        // Conduction (PenanceBrandAltY) spreads energy from each energised enemy this brand owns to a non-energised
        // enemy within range, chaining outward on each activation. Newly energised enemies spread on the next
        // activation (the source list is snapshotted before spreading).
        if (brand.PenanceSpreads)
        {
            // Only live energised monsters still owned by this brand spread; stale recipients (dead, replaced,
            // unowned or drained) are pruned so the set cannot grow without bound over the brand's life.
            var sources = brand.SpreadSourceScratch;
            sources.Clear();
            if (PenanceSpreadEligible(player, targetId, target))
                sources.Add((targetId, target, at));
            var stale = brand.SpreadStaleScratch;
            stale.Clear();
            foreach (var (other, otherId) in brand.SpreadRecipients)
            {
                if (ReferenceEquals(other, target)) continue;
                if (player.Area.Monsters.GetValueOrDefault(otherId) != other
                    || !PenanceSpreadHolderValid(other)
                    || !BrandMonsterMarks.TryGetValue(other, out var sourceMark)
                    || sourceMark.PenanceEnergy <= 0
                    || !ReferenceEquals(sourceMark.SpreadSource, brand))
                {
                    stale.Add((otherId, other));
                    continue;
                }
                if (!PenanceSpreadEligible(player, otherId, other)) continue;
                sources.Add((otherId, other, other.Walk.Position(now)));
            }
            foreach (var (otherId, other) in stale)
            {
                brand.SpreadRecipients.Remove(other);
                if (!BrandMonsterMarks.TryGetValue(other, out var staleMark)
                    || !ReferenceEquals(staleMark.SpreadSource, brand)) continue;
                ClearPenanceEnergyLocked(player.Area, otherId, other, staleMark);
            }
            stale.Clear();

            // Each source picks its nearest non-energised enemy inside the spatial grid around it; a fresh target
            // is energised immediately, so PenanceCanReceiveSpread excludes it from later sources this activation.
            foreach (var (sourceId, source, sourceAt) in sources)
            {
                double spreadRadius = PenanceSpreadRadius(brand, playerStats, sourceAt, at);
                var chosen = NearestPenanceSpreadTarget(player, sourceId, targetId, sourceAt, spreadRadius, now,
                    brand.SpreadNearScratch, out uint chosenId);
                if (chosen is null || chosenId == 0) continue;
                var otherMark = BrandMonsterMarks.GetOrCreateValue(chosen);
                otherMark.SpreadSource = brand;
                brand.SpreadRecipients[chosen] = chosenId;
                SetPenanceEnergyLocked(player.Area, chosenId, chosen, otherMark, 1);
                SpawnBeamLocked(player, state, sourceAt, sourceId, chosen.Walk.Position(now), chosenId,
                    PenanceBrandChargeBeamRow, now + 0.25, bytes);
            }
            sources.Clear();
        }

        // Base Penance Brand explodes & removes itself when reaching max energy (20)
        if (!brand.PenanceExplodesOnDetach && targetMark.PenanceEnergy >= PenanceMaxEnergy)
        {
            TriggerPenanceExplosionLocked(player, state, brand, targetId, target, at, playerStats, now, bytes);
            RemoveBrandCleanlyLocked(player, state, brand, bytes);
        }
    }

    static void TriggerPenanceExplosionLocked(
        Player player, BrandState state, ActiveBrand brand, uint primaryId, SpawnedMonster primary,
        (int X, int Y) primaryAt, IReadOnlyDictionary<uint, int> playerStats, double now, WorldRecordBuilder bytes)
    {
        int attachedMorePct = BrandStat(brand.Gem.Stats, "sigil_attached_target_hit_damage_+%_final");
        var caster = brand.Totem is null ? playerStats : TotemCasterStats(playerStats);
        var multipliers = BrandHitMultipliers(player, caster, brand.Gem);

        void ExplodeAt(uint centreId, SpawnedMonster centreMonster, (int X, int Y) centreAt, int energy)
        {
            if (energy <= 0) return;
            bool full = energy >= PenanceMaxEnergy;
            int radius = brand.PenanceSpreads
                ? BrandEffectiveRadius(player, brand, caster, extraBaseRadius: energy / 2)
                : PenanceRadius(player, brand, caster, 28);
            if (brand.PenanceSpreads)
            {
                if (PenanceSpreadEligible(player, centreId, centreMonster))
                {
                    SpawnTempEffectLocked(player, state, centreAt, full ? PenanceExplosionBigAo : PenanceExplosionSmallAo,
                        now + 0.55, bytes, (float)Math.Clamp(radius / 22.0, 0.6, 3.0));
                    double brandedMore = centreId == primaryId ? Math.Max(0, 1 + attachedMorePct / 100.0) : 1.0;
                    DealBrandSpellHitLocked(player, brand.SkillId, brand.Gem, caster, multipliers, centreId, centreMonster,
                        now, brandedMore, 1.0, label: brand.EffectId, placement: brand.Placement, totem: brand.Totem);
                }
            }
            else
            {
                SpawnTempEffectLocked(player, state, centreAt, full ? PenanceExplosionBigAo : PenanceExplosionSmallAo,
                    now + 0.55, bytes, (float)Math.Clamp(radius / 22.0, 0.6, 3.0));
                foreach (var (id, m) in player.Area.MonstersNear(centreAt, radius).ToArray())
                {
                    if (m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
                        || m.OwnerId is not null || MonsterAsleep(player, id)
                        || Dist(m.Walk.Position(now), centreAt) > radius) continue;
                    double brandedMore = id == primaryId ? Math.Max(0, 1 + attachedMorePct / 100.0) : 1.0;
                    DealBrandSpellHitLocked(player, brand.SkillId, brand.Gem, caster, multipliers, id, m,
                        now, brandedMore, 1.0, label: brand.EffectId, placement: brand.Placement, totem: brand.Totem);
                }
            }
            if (BrandMonsterMarks.TryGetValue(centreMonster, out var mark))
                ClearPenanceEnergyLocked(player.Area, centreId, centreMonster, mark);
        }

        // Explode attached target
        int primaryEnergy = BrandMonsterMarks.TryGetValue(primary, out var pm) ? pm.PenanceEnergy : brand.Energy;
        ExplodeAt(primaryId, primary, primaryAt, primaryEnergy);

        // Conduction: explode any nearby enemies that received spread energy from this brand
        var explode = brand.SpreadExplodeScratch;
        explode.Clear();
        foreach (var (other, otherId) in brand.SpreadRecipients) explode.Add((other, otherId));
        foreach (var (other, otherId) in explode)
        {
            if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(otherId), other)) continue;
            if (!BrandMonsterMarks.TryGetValue(other, out var mark) || !ReferenceEquals(mark.SpreadSource, brand)) continue;
            ExplodeAt(otherId, other, other.Walk.Position(now), mark.PenanceEnergy);
        }
        explode.Clear();
        brand.Energy = 0;
    }

    // ---- 4. Wintertide Brand (Stacking Cold DoT + Wintertide's End) -----------------------------------------------------

    static double WintertideDpsFor(Player player, SupportedGem gem, IReadOnlyDictionary<uint, int> playerStats,
        int stages, double now, PlacedAreaHit? placement, bool totem,
        IReadOnlyDictionary<uint, int>? preMerged = null)
    {
        var caster = placement is null ? playerStats
            : placement.Device.Offense?.Caster ?? PlacedCasterStats(playerStats);
        var merged = preMerged ?? MergeSkillStats(caster, gem.Stats);
        int Get(uint key) => merged.GetValueOrDefault(key);
        int Own(string name) => BrandStat(gem.Stats, name);
        double baseDps = Get(Stat.BaseColdDamageToDealPerMinute) / 60.0;
        if (!(baseDps > 0) || DamageStats.ProhibitedOverTime(DamageType.Cold, Get)) return 0;

        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.ColdDamagePlusPct) + Get(Stat.ElementalDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ColdDamageOverTimePlusPct) + Get(Stat.AreaDamagePlusPct)
            + Get(Stat.SigilDamagePlusPct) + Get(Stat.WinterBrandDamagePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells)
            + (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0 ? DamageStats.SpellIncrease(Get) : 0);
        double more = WintertideDotSupportMore.Aggregate(
            DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal))
                * Math.Max(0, 1 + gem.Stats.GetValueOrDefault(Stat.SupportCastWhileChannellingTriggeredSkillDamagePlusPctFinal) / 100d),
            (m, name) => m * Math.Max(0, 1 + Own(name) / 100.0));
        if (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
        {
            more *= PlayerHitDamage.SpellDamageMore(caster.GetValueOrDefault, DamageTypeHistory.Cold);
            int surge = gem.Stats.GetValueOrDefault(
                Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge);
            if (surge != 0 && SkillDynamic.RecordBool(SkillDynamicKey.ArcaneSurge, ArcaneSurgeActive(player, now)))
                more *= Math.Max(0, 1 + surge / 100d);
        }
        more *= LifetapDamageOverTimeMore(player, now, gem.Stats.GetValueOrDefault);
        int inspirationMore = gem.Stats.GetValueOrDefault(Stat.ElementalDamagePlusPctFinalPerRighteousCharge);
        if (inspirationMore != 0)
        {
            int charges = SkillDynamic.RecordInt(
                SkillDynamicKey.InspirationCharges, player.SupportGems.InspirationCharges);
            more *= 1 + Math.Max(0, inspirationMore) * (double)charges / 100;
        }
        if (Get(Stat.OccultistColdDamagePlusPctFinal) is var occultistCold and not 0)
            more *= Math.Max(0, 1 + occultistCold / 100.0);
        if (totem)
        {
            increased += Get(Stat.TotemDamagePlusPct);
            more *= TotemDotSupportMore(gem.Stats);
        }
        if (placement is not null)
        {
            increased += (double)Get(placement.Device.Mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct)
                + Get(Stat.TrapOrMineDamagePlusPct);
            more *= placement.DamageMore * Math.Max(0, 1 + Get(Stat.SupportTrapDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Get(Stat.SupportRemoteMine2DamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Get(Stat.SupportTrapAndMineDamagePlusPctFinal) / 100d);
        }
        if (Get(Stat.KeystoneElementalOverloadDamagePlusPctFinal) is int eo and not 0)
            more *= Math.Max(0, 1 + eo / 100.0);
        int perStage = Math.Max(0, GolemStat(gem.Stats, Stat.ImmolationBrandBurnDamagePlusPctFinalPerStage));
        more *= 1.0 + Math.Max(0, stages) * perStage / 100.0;
        double dotMult = Math.Max(0, 1.0 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ColdDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100.0);
        double dps = baseDps * Math.Max(0, 1 + increased / 100.0) * more * dotMult
            * Game.SupportedDotMore(DamageType.Cold, Get, lifetap: false);
        return new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Cold, dps, 1)).DamagePerSecond;
    }

    static void ActivateWintertideBrandLocked(Player player, BrandState state, ActiveBrand brand,
        IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (!brand.Attached || brand.AttachedMonster is not { } target) return;
        if (brand.Totem is not null) playerStats = TotemCasterStats(playerStats);
        int maxStages = Math.Max(1, BrandStat(brand.Gem.Stats, "winter_brand_max_number_of_stages")
            + BrandStat(playerStats, "winter_brand_max_number_of_stages_+"));
        brand.WintertideMaxStages = maxStages;
        if (brand.Stages < maxStages) brand.Stages++;

        brand.WintertidePrimaryDps = WintertideDpsFor(player, brand.Gem, playerStats, brand.Stages, now, brand.Placement, totem: brand.Totem is not null);

        // Inflict Chill on the attached enemy
        int chillEffect = BrandStat(playerStats, "winter_brand_chill_effect_+%") + BrandStat(brand.Gem.Stats, "winter_brand_chill_effect_+%");
        var merged = MergeSkillStats(playerStats, brand.Gem.Stats);
        int Raw(uint k) => merged.GetValueOrDefault(k) + (k == Stat.ChillEffectPlusPct ? chillEffect : 0);
        int Get(uint k) => PanelStats.Of(k, Raw);
        if (MonsterElementalAilments.CannotInflict("chill", Get)) return;
        WintertideChillLocked(player, brand, target, 2.0, now, Get, playerStats, brand.ChillSource ??= new object());
    }

    static void WintertideChillLocked(Player player, ActiveBrand brand, SpawnedMonster target, double duration,
        double now, Func<uint, int> get, IReadOnlyDictionary<uint, int> playerStats, object? attachment = null)
    {
        var chill = target.Ailments.WithoutDamage(Kind.Chill, duration, now, get, k => target.Effects[k], 1.0,
            stated: null, rules: default, attachment: attachment);
        if (chill is null) return;
        if (brand.Placement is null && brand.Totem is null)
            InflictedLocked(player, target, chill, countAsInflicted: true, playerStats);
        else
            InflictedLocked(player, target, AilmentType.Chill, chill.Until, countAsInflicted: false, playerStats);
    }

    static void TriggerWintertideEndLocked(Player player, BrandState state, ActiveBrand brand,
        (int X, int Y) at, IReadOnlyDictionary<uint, int> playerStats, double now, WorldRecordBuilder bytes)
    {
        if (brand.Totem is not null) playerStats = TotemCasterStats(playerStats);
        int radius = BrandEffectiveRadius(player, brand, playerStats);
        SpawnTempEffectLocked(player, state, at, WintertideNovaAo, now + 0.5, bytes, (float)Math.Clamp(radius / 22.0, 0.6, 3.0));

        double dps = brand.WintertidePrimaryDps;
        if (!(dps > 0)) return;
        int baseEndMs = BrandStat(brand.Gem.Stats, "base_tertiary_skill_effect_duration");
        if (baseEndMs <= 0) baseEndMs = 2000;
        double duration = Math.Max(0.2, SkillDurationModifiers.Seconds(baseEndMs,
            k => playerStats.GetValueOrDefault(k), k => brand.Gem.Stats.GetValueOrDefault(k),
            SkillDurationModifiers.Kinds.Brand | SkillDurationModifiers.Kinds.Tertiary));

        var merged = MergeSkillStats(playerStats, brand.Gem.Stats);
        int chillEffect = BrandStat(merged, "winter_brand_chill_effect_+%");
        int Raw(uint k) => merged.GetValueOrDefault(k) + (k == Stat.ChillEffectPlusPct ? chillEffect : 0);
        int Get(uint k) => PanelStats.Of(k, Raw);
        bool canChill = !MonsterElementalAilments.CannotInflict("chill", Get);

        foreach (var (id, m) in player.Area.MonstersNear(at, radius, now))
        {
            if (m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
                || m.OwnerId is not null || Dist(m.Walk.Position(now), at) > radius) continue;
            var end = WintertideEndsOf.GetValue(m, target => new(target, now));
            state.WintertideEnds[id] = end;
            end.Apply(now, now + duration / m.RecipientDebuffRate, dps, player);
            if (canChill)
                WintertideChillLocked(player, brand, m, duration, now, Get, playerStats);
        }
    }

    static void ApplyWintertidePrimaryLocked(Player player, BrandState state, double now)
    {
        foreach (var (id, vis) in state.MonsterVisuals)
        {
            double pending = vis.WintertidePending;
            if (!(pending > 0)) continue;
            vis.WintertidePending = 0;
            if (!player.Area.Monsters.TryGetValue(id, out var m) || !ReferenceEquals(m, vis.WintertideTarget)
                || m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, NonTargetable: false }) continue;
            double total = vis.WintertideCarry + pending;
            int damage = (int)Math.Min(int.MaxValue, Math.Floor(total));
            vis.WintertideCarry = total - damage;
            if (damage <= 0 || ApplyMonsterIndirectDamageLocked(player, m, damage,
                damageOverTimeType: DamageType.Cold) is not { } hit) continue;
            if (hit.StageStarts) { CommitBossStage(player, id, m, now); hit = hit with { StageStarts = false }; }
            CommitAcceptedHitLocked(player, id, m, hit, damage, now, "Wintertide Brand", playerKill: true, damageOverTime: true);
        }
    }

    static void AdvanceWintertideEndLocked(GameArea area, uint id, WintertideEndDot end, double now, Player? keepOwner = null)
    {
        var m = end.Monster;
        bool alive = area.Monsters.TryGetValue(id, out var live) && ReferenceEquals(live, m)
            && m is { Hostile: true, Dead: false, Life: > 0, NonTargetable: false };
        if (!alive || !end.NeedsAdvance(now)) return;
        end.RemoveUnavailableOwners(area, keepOwner);
        double factor = m.Invulnerable ? 0 : MonsterDotTaken(m, DamageType.Cold, now);
        end.Advance(now, factor, !m.Invulnerable && MaimDotTaken.TryGetValue(m, out _)
            ? (from, until) => MonsterDotTakenOver(m, DamageType.Cold, from, until, now)
            : null, (owner, damage) =>
        {
            if (owner is null || ApplyMonsterIndirectDamageLocked(owner, m, damage, damageOverTimeType: DamageType.Cold) is not { } hit) return;
            if (hit.StageStarts) { CommitBossStage(owner, id, m, now); hit = hit with { StageStarts = false }; }
            CommitAcceptedHitLocked(owner, id, m, hit, damage, now, "Wintertide's End", playerKill: true, damageOverTime: true);
        });
    }

    static void TickWintertideEndsLocked(Player player, BrandState state, double now)
    {
        foreach (var (id, end) in state.WintertideEnds.ToArray())
        {
            var m = end.Monster;
            AdvanceWintertideEndLocked(player.Area, id, end, now);
            bool alive = player.Area.Monsters.TryGetValue(id, out var live) && ReferenceEquals(live, m)
                && m is { Hostile: true, Dead: false, Life: > 0, NonTargetable: false };
            if (!alive || !end.HasOwner(player)) state.WintertideEnds.Remove(id);
            PresentWintertideEndLocked(player.Area, id, end, now);
        }
    }

    static void ClearWintertideEndsLocked(Player player, BrandState state, double now, bool settleBeforeRemove = false)
    {
        foreach (var (id, end) in state.WintertideEnds)
        {
            if (settleBeforeRemove) AdvanceWintertideEndLocked(player.Area, id, end, now, keepOwner: player);
            end.RemoveOwner(player);
            PresentWintertideEndLocked(player.Area, id, end, now);
        }
        state.WintertideEnds.Clear();
    }

    static void RetimeWintertideEnd(GameArea area, uint id, SpawnedMonster monster, double now, double previousRate, double rate)
    {
        if (!WintertideEndsOf.TryGetValue(monster, out var end) || end.Until <= now) return;
        end.Retime(now, previousRate, rate);
        PresentWintertideEndLocked(area, id, end, now);
    }

    static void PresentWintertideEndLocked(GameArea area, uint id, WintertideEndDot end, double now)
    {
        var m = end.Monster;
        if (!WintertideEndsOf.TryGetValue(m, out var current) || !ReferenceEquals(current, end)) return;
        if (!area.Monsters.TryGetValue(id, out var live) || !ReferenceEquals(live, m))
        {
            WintertideEndsOf.Remove(m);
            if (WintertidePresentedBuffs.TryGetValue(area, out var stale)) lock (stale) stale.Remove(id);
            return;
        }
        double until = end.Until;
        if (!m.Hostile || m.Dead || m.Life == 0 || m.NonTargetable || until <= now)
        {
            area.Buffs.Clear(id, WintertideSecondaryBuffRow);
            WintertideEndsOf.Remove(m);
            if (WintertidePresentedBuffs.TryGetValue(area, out var stale)) lock (stale) stale.Remove(id);
        }
        else if (end.ShownUntil != until)
        {
            end.ShownUntil = until;
            area.Buffs.Set(id, new(WintertideSecondaryBuffRow, U68: Buff.Seconds(until - now)));
            var presented = WintertidePresentedBuffs.GetOrCreateValue(area);
            lock (presented) presented.Add(id);
        }
    }

    // ---- 5. Arcanist Brand (Linked Spell Triggering) --------------------------------------------------------------------

    const string ArcanistBrandSupportEffect = "SupportBrandSupport";

    static List<(ushort Id, SupportedGem Gem)> ArcanistBrandLinkedSpellsLocked(Player player, ushort brandSkill, SupportedGem brand)
    {
        var result = new List<(ushort, SupportedGem)>();
        var sources = PlayerSkillSourcesLocked(player);
        int? brandSocket = sources.FirstOrDefault(s => s.Id == brandSkill && s.Active && s.SourceGem is not null)?.Identity.Socket;
        foreach (var source in sources.Where(s => s.Active && (s.SourceGem is not null || s.WornGrant is not null)
            && s.Identity.Host == brand.Host && s.Effect != brand.Effect).OrderBy(s => s.Identity.Socket))
        {
            var linked = SupportedSkill(player, source.Id);
            if (!linked.RequirementsMet || (source.WornGrant is null && linked.Group != brand.Group)) continue;
            // For a worn grant the real brand socket applies throughout the granting item.
            if (linked.Supports.Any(s => s.Effect.Id == ArcanistBrandSupportEffect
                    && (source.WornGrant is null || s.Gem.Socket == brandSocket))
                && TriggeredSpellExecutable(player, source.Id, linked))
                result.Add((source.Id, linked));
        }
        return result;
    }

    static void ActivateArcanistBrandLocked(Player player, ProjectileSession session,
        ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        var liveBrand = SupportedSkill(player, brand.SkillId);
        if (!liveBrand.RequirementsMet || !SameTriggerSource(brand.Gem, liveBrand)) return;
        var linked = ArcanistBrandLinkedSpellsLocked(player, brand.SkillId, liveBrand);
        if (linked.Count == 0) return;

        var catalog = SkillsFor(player);
        var aim = brand.At;
        var origin = brand.At;
        if (!brand.Attached)
        {
            SpawnedMonster? nearest = null;
            (int X, int Y) nearestAt = default;
            double bestDist = double.MaxValue;
            foreach (var (_, m) in player.Area.MonstersNear(origin, 60, now))
            {
                if (m is not { Hostile: true, Dead: false, Life: > 0, NonTargetable: false }) continue;
                var mAt = m.Walk.Position(now);
                double d = Dist(mAt, origin);
                if (d <= 60 && d < bestDist) { bestDist = d; nearest = m; nearestAt = mAt; }
            }
            aim = nearest is not null ? nearestAt : (origin.X + 20, origin.Y);
        }

        var triggerState = LinkedTriggersOf(player);
        var rules = CombatLifetime;
        for (int i = 0; i < linked.Count; i++)
        {
            int idx = (brand.TriggerRotation + i) % linked.Count;
            var (spellSkillId, spellGem) = linked[idx];
            if (now < triggerState.ReadyAt.GetValueOrDefault(spellGem.Effect)) continue;
            if (GemSkillInstanceDisabled(player, spellGem.Effect, spellSkillId, triggered: true) is not null) continue;
            var cooldown = CooldownForSkill(player, spellSkillId);
            if (cooldown is { } available && SingleUseState(player, spellGem.Effect, spellSkillId) is { } stored)
            {
                stored.Refresh(now, available.RecoveryRate);
                if (stored.SpentUses >= available.Uses) continue;
            }
            bool Current() => session.Active && CurrentGameRules && ReferenceEquals(CombatLifetime, rules)
                && !player.Closed && !player.LeavingArea && !player.Paused && player.PlayerLife > 0
                && SameTriggerSource(liveBrand, SupportedSkill(player, brand.SkillId))
                && SameTriggerSource(spellGem, SupportedSkill(player, spellSkillId));

            CooldownUseTicket? ticket = null;
            double brandRate = 0;
            long brandCdMs = 0;
            void StoreBrandReadyAt(double value) => triggerState.ReadyAt[spellGem.Effect] = value;
            var cascadeFrom = origin;
            if (brand.Attached && aim == origin)
            {
                cascadeFrom = brand.Home != aim ? brand.Home : player.Walk.Position(now);
                if (cascadeFrom == aim) cascadeFrom = (aim.X - 1, aim.Y);
            }
            var release = PrepareTriggeredPayload(player, session, spellSkillId, aim, Current, origin, brand.AttachedMonster,
                triggerbotsMayReplaceOrigin: true, options: new()
                {
                    CascadeOrigin = cascadeFrom,
                    FrostblinkRecovery = bonus =>
                    {
                        if (ticket is { } use)
                        {
                            ApplyFrostblinkCooldownRecovery(player, spellSkillId, use, bonus);
                            return;
                        }
                        if (brandCdMs > 0)
                            StoreBrandReadyAt(TriggeredReadyAt(now, (int)Math.Min(int.MaxValue, brandCdMs), brandRate,
                                reset: false, bonus));
                    },
                    UnnerveOnHit = liveBrand.Stats.GetValueOrDefault(Stat.ArcanistBrandUnnerveOnHit) != 0,
                });
            if (release is null) continue;
            int extraMs = TriggeredSpellCastTimeCooldown(player, spellSkillId, spellGem);
            uint mana, life;
            if (cooldown is { } plan)
            {
                plan = plan with { BaseMilliseconds = ActorScale.Saturate((long)plan.BaseMilliseconds + extraMs) };
                // On a delayed frame the brand still uses each scheduled activation time for recovery.
                if (!TryBeginCooldownUseCore(player, spellGem.Effect, plan, instant: true, () => { },
                        out ticket, null, true, null, spellSkillId, Current, reserveAttack: false, triggered: true, advanceProjectiles: true, cooldownAt: now))
                {
                    if (CanPaySkillCost(player, spellSkillId)) continue;
                    brand.TriggerRotation = (idx + 1) % linked.Count;
                    return;
                }
                if (ticket?.TryExecute(player, spellGem.Effect) != true) continue;
                // The brand casts without a player action packet, so publish the cooldown in both networking modes.
                ticket.CommitNativeUse(player, spellSkillId, synchronizeProgress: true);
                (mana, life) = ticket.Paid ?? (0u, 0u);
                session.Enqueue(() => SendNativeCooldownRefresh(player));
            }
            else
            {
                if (!PayMana(player, spellSkillId, out mana, out life, 100, triggered: true))
                {
                    brand.TriggerRotation = (idx + 1) % linked.Count;
                    return;
                }
                brandCdMs = (long)catalog.CooldownMs(spellGem.Effect, spellGem.Level) + extraMs;
                if (brandCdMs > 0)
                {
                    brandRate = Math.Max(0.05, 1 + (BrandStat(playerStats, "virtual_cooldown_speed_+%")
                        + BrandStat(playerStats, "base_spell_cooldown_speed_+%") + BrandStat(spellGem.Stats, "base_cooldown_speed_+%")) / 100.0);
                    StoreBrandReadyAt(now + SingleUseCooldown.EffectiveSeconds((int)Math.Min(int.MaxValue, brandCdMs), brandRate, uses: 1));
                }
            }
            brand.TriggerRotation = (idx + 1) % linked.Count;

            if (mana > 0 || life > 0)
                session.Enqueue(() => SendSkillCost(player, life, "Arcanist Brand trigger cost"));

            release();
            return;
        }
    }

    // ---- 6. Brandsurge Explosion ----------------------------------------------------------------------------------------

    static void TriggerBrandsurgeExplosionLocked(
        Player player, BrandState state, ActiveBrand brand, (int X, int Y) at,
        IReadOnlyDictionary<uint, int> playerStats, double now, WorldRecordBuilder bytes)
    {
        if (brand.OverchargeGem is not { } surgeGem) return;
        surgeGem = BrandsurgeDamageGem(player, brand.Gem, surgeGem);
        int radius = (int)Math.Round(SkillRadius(player, surgeGem.Stats, spell: true, surgeGem.Effect) * brand.OverchargeAreaMore);
        SpawnTempEffectLocked(player, state, at, PresentationOf(brand.Family).ExplosionAo, now + 0.55, bytes,
            (float)Math.Clamp(radius / 24.0, 0.7, 3.0));
        var multipliers = BrandHitMultipliers(player, playerStats, surgeGem);

        foreach (var (id, m) in player.Area.MonstersNear(at, radius, now).ToArray())
        {
            if (m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
                || m.OwnerId is not null || MonsterAsleep(player, id)
                || Dist(m.Walk.Position(now), at) > radius) continue;
            DealBrandSpellHitLocked(player, brand.OverchargeSkillId, surgeGem, playerStats, multipliers, id, m,
                now, brand.OverchargeDamageMore, brand.OverchargeDamageMore, label: "Brandsurge",
                placement: brand.OverchargePlacement, totem: brand.OverchargeTotem);
        }
    }

    static readonly (string Tag, uint Stat)[] BrandsurgeConversions =
    [
        ("lightning", Stat.SkillPhysicalDamagePctToConvertToLightning),
        ("cold", Stat.SkillPhysicalDamagePctToConvertToCold),
        ("fire", Stat.SkillPhysicalDamagePctToConvertToFire),
        ("chaos", Stat.SkillPhysicalDamagePctToConvertToChaos),
    ];

    static SupportedGem BrandsurgeDamageGem(Player player, SupportedGem brand, SupportedGem surge)
    {
        var items = ItemsFor(player);
        if (brand.SourceGem is not { } source || items.ByHash(source.TypeHash) is not { } type
            || items.Gem(type) is not { Variants.Count: > 0 } gem) return surge;
        int variant = gem.Variant(source.GemVariant).Index;
        var skills = SkillsFor(player);
        Span<uint> matched = stackalloc uint[BrandsurgeConversions.Length];
        int count = 0;
        foreach (var (tag, stat) in BrandsurgeConversions)
            if (skills.GemHasTag(type.Row, variant, tag)) matched[count++] = stat;
        if (count == 0) return surge;

        // Intrinsic conversion takes priority over equipment and support conversion and also feeds ailments.
        var stats = new Dictionary<uint, int>(surge.Stats);
        int remaining = 100;
        for (int i = 0; i < count; i++)
        {
            int percent = remaining / (count - i);
            stats[matched[i]] = percent;
            remaining -= percent;
        }
        return surge with { Stats = stats };
    }

    // ---- Shared Brand Spell Hit Executor --------------------------------------------------------------------------------

    static int PenanceRadius(Player player, ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats,
        int? baseRadius, int energy = 0)
    {
        var stats = BrandAreaStats(player, brand, playerStats);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int radius = baseRadius ?? SkillArea.BaseRadius(brand.EffectId, Get);
        return Math.Max(4, SkillArea.Radius(radius + energy, Get, spell: true));
    }

    static int BrandEffectiveRadius(Player player, ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats, int extraBaseRadius = 0)
    {
        var stats = BrandAreaStats(player, brand, playerStats);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int radius = SkillArea.Radius(SkillArea.BaseRadius(brand.EffectId, Get) + extraBaseRadius, Get, spell: true);
        return Math.Max(4, radius);
    }

    static Dictionary<uint, int> BrandAreaStats(Player player, ActiveBrand brand, IReadOnlyDictionary<uint, int> playerStats)
    {
        var own = brand.Gem.Stats;
        int extraAreaPct = AttachedFraction(brand) >= 0.5
            ? BrandStat(playerStats, "brand_area_of_effect_+%_if_50%_attached_duration_expired") : 0;
        if (brand.Family == BrandFamily.Magma)
            extraAreaPct += BrandStat(playerStats, "penance_brand_area_of_effect_+%");
        if (extraAreaPct != 0)
            own = new Dictionary<uint, int>(own) { [SkillArea.BaseIncreased] = own.GetValueOrDefault(SkillArea.BaseIncreased) + extraAreaPct };
        return SkillAreaStats(player, own, brand.Effect, brand.Totem is not null ? playerStats : null);
    }

    static (HitRollModifiers Ordinary, HitRollModifiers Critical) BrandHitMultipliers(
        Player player, IReadOnlyDictionary<uint, int> stats, SupportedGem gem)
    {
        var ordinary = HitRollsFor(stats).ForSkill(gem.Stats.GetValueOrDefault, spell: true,
            elementalSkill: IsElementalSkill(player, gem.Effect), area: SkillsFor(player).IsArea(gem.Effect));
        return (ordinary, ordinary.ForCriticalStrike(true, stats, gem.Stats));
    }

    static void DealBrandSpellHitLocked(
        Player player, ushort skillId, SupportedGem gem, IReadOnlyDictionary<uint, int> playerStats,
        in (HitRollModifiers Ordinary, HitRollModifiers Critical) multipliers,
        uint monsterId, SpawnedMonster m, double now, double hitMore, double ailmentMore,
        (DamageType Type, int Pct)? extraPenetrationType = null, string label = "Brand", PlacedAreaHit? placement = null,
        TotemState.Totem? totem = null)
    {
        if (m.Invulnerable) return;
        bool blocked = MonsterBlocks(m, AreaRng(player), spell: true, now, gem.Stats, playerStats, player.Id);
        if (blocked && MonsterBlockedDamagePct(m) == 0 && !HitReaction.CanStun(m, now, blocked: true)) return;
        bool playerHit = placement is null && totem is null;
        if (SupportedHitInputsFor(player, skillId, capturedGem: gem, totem: totem is not null) is not { } inputs) return;
        if (!playerHit) inputs = inputs with
            { Caster = totem is not null ? TotemCasterStats(inputs.Caster) : PlacedCasterStats(inputs.Caster) };
        var caster = inputs.Caster;
        if (placement is not null)
        {
            hitMore *= placement.DamageMore;
            ailmentMore *= placement.DamageMore;
        }

        bool blinded = Blinded(player, monsterId, now);
        long vsBlinded = blinded ? inputs.Get(PlayerHitDamage.VsBlindedDamageStat) : 0;
        if (blinded && inputs.Get(FireVsBlinded) != 0)
        {
            var source = inputs.Get;
            inputs = inputs with { Get = name => TypedTargetDamageStat(source, name, ignited: false, bleeding: false, blinded: true) };
        }
        long brandSpecific = BrandFamilyOf(SkillsFor(player).EffectId(gem.Effect)) switch
        {
            BrandFamily.Conduit => BrandStat(playerStats, "storm_brand_damage_+%"),
            BrandFamily.Cataclysm => BrandStat(playerStats, "armageddon_brand_damage_+%"),
            BrandFamily.Magma => BrandStat(playerStats, "penance_brand_damage_+%"),
            _ => 0,
        };
        if (SkillsFor(player).IsBrand(gem.Effect) && BrandMonsterMarks.TryGetValue(m, out var bm) && bm.AttachedCount > 0)
            brandSpecific += BrandStat(playerStats, "sigil_attached_target_damage_+%");
        var contact = ContactDamage(player, m, now, inputs.Caster);
        var targetState = TargetStateSnapshotLocked(player, monsterId, m, now, blinded: blinded);
        int igniteIncreased = TargetStateModifiers.Evaluate(in targetState, new(Spell: true), inputs.Caster, gem.Stats).IgniteIncreased;
        var hit = SupportedHitFrom(inputs, suppress: true, additionalIncreased: vsBlinded + brandSpecific + contact.HitIncrease,
            addedPhysical: PoachersAddedPhysical(m, now).Add(MasterOfMetalAddedPhysical(playerStats, m)), contact: contact);
        hitMore *= contact.HitMore;
        ailmentMore *= contact.AilmentMore;
        if (hitMore != 1.0) hit = hit.Scale(hitMore);

        var rolled = WithConditionalSupportDamageLocked(player, gem.Stats, attack: false, m,
            GameEvents.WithOutgoingDamage(player, playerStats, m, multipliers.Ordinary.RollBeforeDamageMultiplier(hit, AreaRng(player))), now);

        int Chance(long extra) => SupportedCriticalChanceFor(player, gem, release: false, extra, null, 0, caster);
        int blindedCrit = player.Pools.VsBlindedCriticalPct;
        int critChance = CriticalChanceOn(player, monsterId, Chance(0), blindedCrit != 0 ? Chance(blindedCrit) : null,
            SpellCriticalChanceVsGround(player, Chance, blindedCrit), applyTargetStateFactors: false);
        critChance = TargetStateCriticalChance(player, m, critChance, caster, gem.Stats, spell: true,
            includeFullLifeIncrease: true, at: now, targetId: monsterId);
        bool twiceCritical = false;
        bool critical = CanCritTarget(m, playerStats, now)
            && RollCriticalStrike(player, critChance, out twiceCritical, gem.Stats, attack: false, playerStats: playerStats);
        var hitRolls = (critical ? multipliers.Critical : multipliers.Ordinary).Against(m, now);
        rolled = hitRolls.ApplyDamageMultiplier(rolled, AreaRng(player));
        rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, playerStats);
        int critMult = CriticalMultiplierOn(m, SupportedCriticalMultiplier(player, gem, hitWeapon: null, playerStats),
            now, playerStats, gem.Stats, player);

        var pen = Penetration.Of(playerStats, Stats, attack: false, gem.Stats);
        if (extraPenetrationType is { } ep)
            pen = ep.Type switch
            {
                DamageType.Fire => pen with { Fire = pen.Fire + ep.Pct },
                DamageType.Cold => pen with { Cold = pen.Cold + ep.Pct },
                DamageType.Lightning => pen with { Lightning = pen.Lightning + ep.Pct },
                _ => pen,
            };
        var resistMods = HitResistMods(playerStats, gem.Stats);

        int witheredElemental = playerHit ? WitheredElementalHitTaken(m, player.Id, now, playerStats) : 0;
        var (damage, _, mitigated, takenRules) = ResolveMonsterHit(m, rolled, critical, attack: false, now, resistMods,
            PenetrationAgainst(player, monsterId, now, pen),
            hitRolls.InvertsResistance(AreaRng(player)), AreaRng(player), trapOrMine: placement is not null,
            additionalElementalTakenPct: playerHit ? witheredElemental : 0,
            cannotSuppress: TargetStateModifiers.CannotSuppressSpell(m, now, player.Id, playerStats, gem.Stats));
        if (critical) damage = DamageModel.CriticalDamage(damage, BifurcatedCriticalMultiplier(critMult, twiceCritical));
        if (damage <= 0) return;
        var cull = playerHit ? Cull.Of(playerStats, gem.Stats, critical, spell: true)
            : totem is not null ? Cull.Of(null, gem.Stats, critical, spell: true) with
            {
                RecoverLifePct = 0,
                OnlyKillsFrozen = caster.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0,
            }
            : Cull.Of(inputs.Caster, gem.Stats, critical, spell: true) with { RecoverLifePct = 0 };
        if (blocked)
        {
            var blockedStun = OwnerStun(player, gem.Effect, m, damage, mitigated, melee: false, spell: true, critical, playerStats, gem.Stats);
            TryBlockedMonsterFlinchLocked(player, monsterId, m, blockedStun, now, AreaRng(player));
            if (MonsterBlockedDamagePct(m) is > 0 and var pct)
                ApplyMonsterBlockedDamageLocked(player, m, pct, damage, MonsterHitChaosDamage(m, mitigated, true, now, damage, takenRules),
                    now, allyAt: totem?.At ?? placement?.Device.At, byMinion: !playerHit, byTotem: totem is not null,
                    cannotKill: cull.PreventsKill(m, now),
                    skillStats: gem.Stats);
            return;
        }

        double arctic = MonsterArcticArmourFactor(m, ProjectileWorldTime(player));
        DamagePacket? brandTaken = null;
        if (playerHit)
        {
            brandTaken = MonsterTakenComponents(m, mitigated, spell: true, now, takenRules);
            var leech = HitLeechSources(playerStats, attack: false, gem.Stats, null, melee: false);
            LeechOnHitLocked(player, m, MonsterArcticPacket(brandTaken, arctic), MonsterArcticInt(damage, arctic), leech, critical);
        }
        else if (placement?.Device.Mine == true)
            LeechPlacedMineHitLocked(player, m, mitigated, spell: true, MonsterArcticInt(damage, arctic), now, playerStats, critical,
                monsterId, takenRules);

        var stun = OwnerStun(player, gem.Effect, m, MonsterArcticInt(damage, arctic), mitigated, melee: false, spell: true, critical,
            playerStats, gem.Stats);
        // Not the player's stun: none of their on-stun gains, bleed aggravation or chill.
        if (!playerHit) stun = stun.NotThePlayers();
        cull = StunCullsLocked(ref stun, cull, m, playerStats, gem.Stats, now, AreaRng(player));
        int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: true, now, damage, takenRules);
        uint lifeBefore = m.Life;
        if (ApplyMonsterHitCoreLocked(player, m, damage, null, null, allyAt: totem?.At ?? placement?.Device.At,
                cull: cull, cullPlayer: playerHit ? playerStats : null,
                chaosDamage: chaosDamage, critical: critical, breakdown: mitigated, byTotem: totem is not null)
            is not { } applied) return;
        if (ElementalOverloadCritLocked(player, skillId, SkillsFor(player).EffectId(gem.Effect), playerStats, critical) is { } eoPacket)
            player.Minions.OutputQueue.Add(new(eoPacket, "Elemental Overload from brand crit", WorldId: player.Id));
        if (totem is not null && gem.Stats.GetValueOrDefault(Stat.DamageCannotBeReflectedOrLeechIfUsedByOtherObject) == 0)
        {
            LeechFromTotemHitLocked(player, m, MonsterArcticInt(damage, arctic), now, PlayerStatValues(player), critical);
            var taken = MonsterTakenComponents(m, mitigated, spell: true, now, takenRules);
            GrantTotemSelfLeechLocked(player, totem, m, MonsterArcticPacket(taken, arctic), MonsterArcticInt(damage, arctic),
                lifeBefore, critical, HitLeechSources(caster, attack: false, gem.Stats, null, melee: false), now);
        }
        if (applied.StageStarts) { CommitBossStage(player, monsterId, m, now); applied = applied with { StageStarts = false }; }

        if (playerHit)
        {
            ApplyMonsterReflectToPlayerLocked(player, monsterId, m, MonsterArcticPacket(brandTaken!, arctic),
                MonsterArcticInt(damage, arctic), critical, now, playerStats, gem.Stats, spell: true);
            player.RecentEvents.RecordCriticalOutcome(m.PlayerHitAt, critical, attack: false);
            ChargesOnHit(player, m, critical, spell: true, gem.Effect, gem.Level, gem.Quality, melee: false, primary: true, skillStats: gem.Stats);
            CrueltyOnHitLocked(player, skillId, MonsterArcticInt(damage, arctic),
                m.Life + (uint)MonsterArcticInt(damage, arctic), m.MaxLife, gem.Stats, now);
            ArcaneSurgeOnSpellHitLocked(player, playerStats, m);
            MasteryMechanics.OnHitChargeBuffsLocked(player, playerStats, gem.Stats, m, spell: true, attack: false, now, AreaRng(player));
        }
        else if (totem is not null) TotemKillLocked(m, applied.Life);
        else OwnedKillLocked(m, applied.Life);

        // A killing hit inflicts its ailments too (AilmentsOnHitLocked handles the corpse).
        var poison = SupportedPoison(player, skillId, spell: true, playerStats, additionalIncreased: vsBlinded + contact.AilmentIncrease, capturedInputs: inputs);
        if (ailmentMore != 1.0)
            poison = poison.ScaleDamage(ailmentMore);
        AilmentsOnHitLocked(player, monsterId, m, mitigated, spell: true, critical, critMult, playerStats, gem.Stats, now,
            AreaRng(player), sourceEffect: gem.Effect, poison: poison, sourceSkill: skillId,
            blind: BlindHitInput.Capture(playerStats, gem.Stats), playerHit: playerHit,
            decay: totem is not null ? new(DecayActor.Totem)
                : placement is null ? default : new(placement.Device.Mine ? DecayActor.Mine : DecayActor.Trap));
        var ignite = SupportedIgnite(player, skillId, spell: true, playerStats,
            additionalIncreased: vsBlinded + contact.AilmentIncrease + igniteIncreased, capturedInputs: inputs);
        if (ignite.Max > 0)
        {
            if (ailmentMore != 1.0)
                ignite = ignite.ScaleDamage(ailmentMore);
            foreach (var packet in IgniteOnHitLocked(player, monsterId, m, ignite, critical, now, playerIgnite: playerHit) ?? [])
                player.Minions.OutputQueue.Add(new(packet, $"{label} ignite", monsterId, m));
        }
        if (playerHit && applied.Life == 0)
        {
            uint previousLife = player.PlayerLife, previousMana = player.PlayerMana;
            DevourOnKill(player, m, gem.Stats);
            var leech = LeechOf(player);
            leech.InstantLifeChanged |= previousLife != player.PlayerLife;
            leech.InstantManaChanged |= previousMana != player.PlayerMana;
            m.KilledWithItemRarityPct = gem.Stats.GetValueOrDefault(Stat.BaseKilledMonsterDroppedItemRarityPlusPct);
            SetAcceptedKillSkill(player, gem.Stats);
        }
        try
        {
            CommitAcceptedHitLocked(player, monsterId, m, applied, damage, now, label, playerKill: playerHit, stun: stun,
                skill: gem.Stats);
            if (playerHit && applied.Life == 0 && ConsumeDevouredCorpseLocked(player, monsterId, m, now))
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(monsterId), "brand devours corpse",
                    WorldId: monsterId, RemovesObject: true));
        }
        finally { if (playerHit && applied.Life == 0) ClearAcceptedKillSkill(player); }
    }

    // ---- Client Presentation: Effects, Beams, Monster Buffs, HUD Counters -----------------------------------------------

    static void SpawnDetachedVisualLocked(Player player, ActiveBrand brand, WorldRecordBuilder bytes)
    {
        if (brand.GroundObjectId != 0) return;
        uint id = player.TakeObjectId();
        brand.GroundObjectId = id;
        bytes.Create(id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(brand.At.X, brand.At.Y, PresentationOf(brand.Family).GroundAo) { Flags0 = EffectObject.FixedRotation }.Blob()));
        bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
    }

    static void RemoveDetachedVisualLocked(ActiveBrand brand, WorldRecordBuilder bytes)
    {
        if (brand.GroundObjectId == 0) return;
        bytes.Remove(brand.GroundObjectId);
        brand.GroundObjectId = 0;
    }

    static uint SpawnTempEffectLocked(Player player, BrandState state, (int X, int Y) at, string ao,
        double removeAt, WorldRecordBuilder bytes, float scale = 1f)
    {
        uint id = player.TakeObjectId();
        bytes.Create(id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, ao) { Flags0 = EffectObject.FixedRotation, Scale = scale }.Blob()));
        bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
        state.TempObjects.Add((id, removeAt));
        return id;
    }

    static void SpawnBeamLocked(Player player, BrandState state, (int X, int Y) start, uint startObj,
        (int X, int Y) end, uint endObj, ushort beamRow, double removeAt, WorldRecordBuilder bytes)
    {
        uint id = player.TakeObjectId();
        bytes.Create(id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
            new BeamEffectObject(start.X, start.Y, startObj, end.X * BeamEffectObject.WorldPerCell,
                end.Y * BeamEffectObject.WorldPerCell, endObj, beamRow).Blob()));
        bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
        state.TempObjects.Add((id, removeAt));
    }

    static void ClearAllBrandVisualsLocked(BrandState state, WorldRecordBuilder bytes)
    {
        foreach (var (monsterId, vis) in state.MonsterVisuals)
        {
            foreach (var (_, entry) in vis.Attached)
                if (entry.Buff != 0) bytes.World(monsterId, InstanceEntities.RemoveBuff(monsterId, entry.Buff));
            if (vis.WintertidePrimaryBuff != 0) bytes.World(monsterId, InstanceEntities.RemoveBuff(monsterId, vis.WintertidePrimaryBuff));
        }
        state.MonsterVisuals.Clear();
    }

    static readonly uint[] PenanceEnergyLimit = [PenanceMaxEnergy];

    internal static Buff PenanceEnergyBuff(ushort energy) =>
        new(PenanceEnergyBuffRow, Stacks: energy, List: PenanceEnergyLimit);

    static void ReconcileBrandPresentationLocked(Player player, BrandState state, double now, WorldRecordBuilder bytes)
    {
        // 1. Recompute HUD counters
        Array.Clear(state.ActiveByFamily);
        Array.Clear(state.InactiveByFamily);
        int previousTotal = state.TotalBrands;
        state.TotalBrands = state.Brands.Count;
        if (state.TotalBrands != previousTotal) SkillDynamic.MarkChanged(player, SkillDynamicKey.BrandCount);

        // Per-monster desired attached brand buffs by family
        foreach (var vis in state.MonsterVisuals.Values)
            vis.Desired.Clear();
        foreach (var b in state.Brands)
        {
            int fi = (int)b.Family;
            if (b.Attached && player.Area.Monsters.TryGetValue(b.AttachedMonsterId, out var attachedTarget) && BrandTargetable(attachedTarget))
            {
                state.ActiveByFamily[fi]++;
                if (!state.MonsterVisuals.TryGetValue(b.AttachedMonsterId, out var vis))
                    state.MonsterVisuals[b.AttachedMonsterId] = vis = new();
                var map = vis.Desired;
                double rem = b.InfiniteAttachedDuration ? 0 : Math.Max(0.1, b.AttachedRemaining);
                // Removing a maximum-stage modifier can leave this brand with previously earned stages.
                int visualStages = Math.Min(b.Stages, b.WintertideMaxStages);
                if (map.TryGetValue(b.Family, out var prev))
                {
                    bool brighter = (long)visualStages * prev.MaxStages > (long)prev.Stages * b.WintertideMaxStages;
                    map[b.Family] = (prev.Count + 1, Math.Max(prev.MaxRemaining, rem), b.SkillId,
                        brighter ? visualStages : prev.Stages, brighter ? b.WintertideMaxStages : prev.MaxStages);
                }
                else
                    map[b.Family] = (1, rem, b.SkillId, visualStages, b.WintertideMaxStages);
            }
            else
            {
                state.InactiveByFamily[fi]++;
            }
        }

        // 2. Reconcile attachment and Wintertide visuals. Penance energy is shared as an area buff.
        foreach (var (mid, vis) in state.MonsterVisuals)
        {
            bool exists = player.Area.Monsters.TryGetValue(mid, out var monster)
                && monster is { Dead: false, Life: > 0, NonTargetable: false };
            var wantedFamilies = vis.Desired;
            // Remove ended attached family buffs
            foreach (var (fam, current) in vis.Attached)
            {
                if (!exists || !wantedFamilies.ContainsKey(fam))
                {
                    if (player.Area.Monsters.ContainsKey(mid))
                        bytes.World(mid, InstanceEntities.RemoveBuff(mid, current.Buff));
                    vis.Attached.Remove(fam);
                }
            }
            // Add or update active attached family buffs (with verified 2-entry list [MiscAnimatedRow, 0]!)
            if (exists)
            {
                foreach (var (fam, info) in wantedFamilies)
                {
                    var pres = PresentationOf(fam);
                    if (!vis.Attached.TryGetValue(fam, out var cur) || cur.Stacks != info.Count)
                    {
                        ushort buffId = cur.Buff != 0 ? cur.Buff : player.NextBuff++;
                        uint? dur = info.MaxRemaining > 0 ? BitConverter.SingleToUInt32Bits((float)info.MaxRemaining) : null;
                        bytes.World(mid, InstanceEntities.AddBuff(mid, buffId, pres.AttachedBuffRow, player.Id, info.SkillId,
                            u68: dur, stacks: (ushort)info.Count, list: [pres.AttachedMiscAnimatedRow, 0]));
                        vis.Attached[fam] = (buffId, info.Count, now + info.MaxRemaining);
                    }
                }
            }

            // Wintertide Brand primary DoT visual (BuffDefinitions 1550 immolation_brand_burn)
            bool hasWinterPrimary = wantedFamilies.TryGetValue(BrandFamily.Immolation, out var winter) && exists;
            if (!hasWinterPrimary && vis.WintertidePrimaryBuff != 0)
            {
                if (player.Area.Monsters.ContainsKey(mid)) bytes.World(mid, InstanceEntities.RemoveBuff(mid, vis.WintertidePrimaryBuff));
                vis.WintertidePrimaryBuff = 0;
                vis.WintertideIntensity = default;
                vis.WintertideTarget = null;
                vis.WintertideCarry = 0;
            }
            else if (hasWinterPrimary)
            {
                var intensity = (winter.Stages, winter.MaxStages);
                if (vis.WintertidePrimaryBuff == 0 || vis.WintertideIntensity != intensity)
                {
                    if (vis.WintertidePrimaryBuff == 0) vis.WintertidePrimaryBuff = player.NextBuff++;
                    vis.WintertideIntensity = intensity;
                    bytes.World(mid, new Buff(WintertidePrimaryBuffRow, player.Id,
                        List: [(uint)winter.Stages, (uint)winter.MaxStages]).Add(mid, vis.WintertidePrimaryBuff));
                }
            }

            if (vis.Attached.Count == 0 && vis.WintertidePrimaryBuff == 0)
                state.MonsterVisuals.Remove(mid);
        }

        // 3. Publish changed SigilDisplay HUD counter stats on player.Id via 0x1b3
        List<(uint, int)>? statDelta = null;
        for (int i = 0; i < BrandPresentations.Length; i++)
        {
            var p = BrandPresentations[i];
            if (state.ActiveByFamily[i] != state.PublishedActive[i])
            {
                state.PublishedActive[i] = state.ActiveByFamily[i];
                if (Stats.Key(p.ActiveCountStat) is uint k) (statDelta ??= []).Add((k, state.ActiveByFamily[i]));
            }
            if (state.InactiveByFamily[i] != state.PublishedInactive[i])
            {
                state.PublishedInactive[i] = state.InactiveByFamily[i];
                if (Stats.Key(p.InactiveCountStat) is uint k) (statDelta ??= []).Add((k, state.InactiveByFamily[i]));
            }
        }
        if (state.TotalBrands != state.PublishedTotal)
        {
            state.PublishedTotal = state.TotalBrands;
            if (Stats.Key("current_total_number_of_sigils") is uint tk) (statDelta ??= []).Add((tk, state.TotalBrands));
        }
        if (statDelta is { Count: > 0 })
            bytes.World(player.Id, InstanceEntities.StatsUpdate(player.Id, statDelta));
    }
}
