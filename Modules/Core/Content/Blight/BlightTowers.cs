using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Blight;

/// <summary>
/// Full 3.29.3c behaviour for all 30 buildable Blight towers, their exact Empowering (<c>_buff1..3</c>) scaling,
/// all 91 Ring Anoint stats (<c>BlightEnchantment*</c>), Cassia's Pride, Scarab of Invigoration (<c>Buff 2462</c>),
/// same-type <c>-99%</c> resistance (with Freezebolt/Shock Nova/Flamethrower full-damage anoint bypasses),
/// Meteor Burning Ground and Stone Gaze hit-breaking. What an attack looks like is in <see cref="BlightTowerVisuals"/>.
/// </summary>
public static class BlightTowers
{
    static readonly string[] BlightTowerMoreMultInputs = ["more_pct"];

    static double ComputeBlightTowerMoreMult(int morePct)
    {
        double code = Math.Max(0.1d, (100d + morePct) / 100d);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_blight_tower_more_mult", code, BlightTowerMoreMultInputs,
            [morePct]);
        return Math.Clamp(value, 0, int.MaxValue);
    }

    const string SentinelLeechStatsKey = "blight_sentinel_leech";
    public const string SmotheringStatsKey = "blight_smothering";
    public const string TemporalStatsKey = "blight_temporal";
    public const string PetrifiedStatsKey = "blight_petrified";
    const string StoneGazeSlowStatsKey = "blight_stone_gaze_slow";
    public const string GlacialCageStatsKey = "blight_glacial_cage";
    public const string StunStatsKey = "blight_seismic_stun";
    public const string InvigorationStatsKey = "blight_invigoration";
    public const string BrittleStatsKey = "blight_brittle";
    public const string SapStatsKey = "blight_sap";
    public const string ScorchStatsKey = "blight_scorch";
    const string ScoutMaledictionStatsKey = "blight_scout_malediction";

    // BuffDefinitions rows from BlightTowerAuras & BuffDefinitions.sql (3.29.3c).
    public const ushort EmpoweringBuffRow = 1406;    // blight_tower_aura_buff_towers
    public const ushort TemporalBuffRow = 1429;      // blight_tower_temporal_debuff
    public const ushort PetrifyBuffRow = 613;        // petrify / stone gaze
    public const ushort InvigorationBuffRow = 2462;  // blight_monster_enhanced (Scarab of Invigoration)
    public const ushort BlightreachBuffRow = 2512;   // blight_touched (Fungal Horizons)
    static readonly ushort[] ImbuingBuffRows = [1392, 1393, 1394, 1395]; // blight_tower_aura_buff_players*

    // GrantedEffectStatSets 10719–10730: rows are Empowering tiers, columns are Chilling Tower ranks.
    static readonly (int Targets, int Seconds)[,] ChillingBeamTiers =
    {
        { (9, 4), (12, 5), (15, 6) },
        { (11, 5), (13, 6), (16, 7) },
        { (13, 7), (16, 7), (19, 7) },
        { (16, 7), (19, 7), (22, 7) },
    };

    /// <summary>The cascades of a Seismic Tower's wave without Empowering Towers, the most bursts of one, the cells and
    /// the seconds between two, and how far a burst reaches. Reach and spacing are not in the client's tables: chosen
    /// so that a lane is hit about as often as by a ring around the tower.</summary>
    const int SeismicLines = 3, SeismicBurstsPerLine = 5;
    const double SeismicSpacing = 9, SeismicBurstSeconds = .06, SeismicRadius = 8, SeismicLastRadius = 12;
    /// <summary>From a Meteor Tower's cast to its meteor's hit: as long as the client's meteor falls.</summary>
    const double MeteorSeconds = 1;
    const double ShockGroundRadius = 8;
    const double ShockGroundSeconds = 1;
    const ushort ShockGroundRow = 47;
    const string ShockGroundArt = "Metadata/Effects/Spells/ground_effects/lightning/lightning_ground_01.ao";

    // Summoned minion varieties (MonsterVarieties rows 7942..7946).
    const string MinionRank1 = "Metadata/Monsters/LeagueBlight/BlightTowerSummonedMinionRank1";
    const string MinionRank2 = "Metadata/Monsters/LeagueBlight/BlightTowerSummonedMinionRank2";
    const string MinionRank3 = "Metadata/Monsters/LeagueBlight/BlightTowerSummonedMinionRank3";
    const string MinionScout = "Metadata/Monsters/LeagueBlight/BlightTowerSummonedAirSupportRank4";
    const string MinionSentinel = "Metadata/Monsters/LeagueBlight/BlightTowerSummonedTankRank4";

    // Per-player Imbuing/Temporal Tower aura state: empty outside active Blight aura towers so PlayerStatSources is O(1).
    sealed record PlayerAuraState(int Tier, ushort BuffInstance, ushort BuffRow, uint SourceTowerId,
        int EffectPct, int ExtraDamagePct, int ExtraCritPct, bool GrantsOnslaught, bool GrantsStunImmunity, int TemporalActionMinusPct);
    static readonly ConcurrentDictionary<Player, PlayerAuraState> _playerAuras = new();
    static readonly object ImbuingOnslaughtBuff = new();
    static readonly IReadOnlyDictionary<uint, int> ImbuingOnslaughtStats = new Dictionary<uint, int>
    {
        [Stat.BaseShouldHaveOnslaughtFromStat] = 1,
    };

    // Cached Temporal slow stat dictionaries + per-monster applied zone-aura state so SetTemporaryStats only runs on change.
    static readonly ConcurrentDictionary<int, IReadOnlyDictionary<uint, int>> TemporalStatsBySlow = new();
    sealed class MonsterZoneAuraState
    {
        public GameArea? Area;
        public int SmotheringTier = -1;
        public int SmotheringKey;
        public int TemporalSlow;
        public int TemporalFullSlow;
        public double TemporalDecaySeconds;
        public double? TemporalExitAt;
        public int Invigoration;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, MonsterZoneAuraState> MonsterZoneAuras = new();

    static readonly IReadOnlyDictionary<uint, int> ImmobilizedStats =
        new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 100 };
    static readonly IReadOnlyDictionary<uint, int> StoneGazeSlowStats =
        new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 20 };

    static readonly IReadOnlyDictionary<uint, int> InvigorationMonsterStats =
        new Dictionary<uint, int>
        {
            [Stat.DamagePlusPct] = 35,
            [Stat.BaseDamageTakenPlusPct] = -25,
            [Stat.BaseMovementVelocityPlusPct] = 15,
        };

    static readonly IReadOnlyDictionary<uint, int> BrittleDebuffStats =
        new Dictionary<uint, int> { [Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf] = 600 };

    static readonly IReadOnlyDictionary<uint, int> SapDebuffStats =
        new Dictionary<uint, int> { [Stat.DamagePlusPct] = -15 };

    static readonly IReadOnlyDictionary<uint, int> ScorchDebuffStats =
        new Dictionary<uint, int> { [Stat.BaseResistAllElementsPct] = -20 };

    static readonly IReadOnlyDictionary<uint, int> ScoutMaledictionStats =
        new Dictionary<uint, int> { [Stat.MaledictionOnHit] = 1 };

    static readonly Func<uint, int> ZeroStats = static _ => 0;
    static readonly Func<uint, int> TowerChillStats = static stat => stat == Stat.ElementalistChillMaximumMagnitudeOverride ? 100 : 0;
    static readonly IReadOnlyDictionary<uint, int> EmptyRingStats = new Dictionary<uint, int>();

    /// <summary>Tower family for a BlightTowers Id.</summary>
    public static TowerFamily FamilyOf(string towerId)
    {
        if (towerId.StartsWith("Chilling", StringComparison.Ordinal)
            || towerId.StartsWith("Freezing", StringComparison.Ordinal)
            || towerId.StartsWith("IcePrison", StringComparison.Ordinal)) return TowerFamily.Cold;
        if (towerId.StartsWith("Shocking", StringComparison.Ordinal)
            || towerId.StartsWith("LightningStorm", StringComparison.Ordinal)
            || towerId.StartsWith("Arcing", StringComparison.Ordinal)) return TowerFamily.Lightning;
        if (towerId.StartsWith("Buff", StringComparison.Ordinal)
            || towerId.StartsWith("Weaken", StringComparison.Ordinal)) return TowerFamily.Buff;
        if (towerId.StartsWith("Stunning", StringComparison.Ordinal)
            || towerId.StartsWith("Temporal", StringComparison.Ordinal)
            || towerId.StartsWith("Petrification", StringComparison.Ordinal)) return TowerFamily.Physical;
        if (towerId.StartsWith("Minion", StringComparison.Ordinal)
            || towerId.StartsWith("FlyingMinion", StringComparison.Ordinal)
            || towerId.StartsWith("TankyMinion", StringComparison.Ordinal)) return TowerFamily.Minion;
        if (towerId.StartsWith("Flame", StringComparison.Ordinal)
            || towerId.StartsWith("Meteor", StringComparison.Ordinal)) return TowerFamily.Fire;
        return TowerFamily.None;
    }

    /// <summary>Empowering tier (1..3) of a BuffTower, or 0 for any other tower.</summary>
    public static int EmpoweringTierOf(string towerId) => towerId switch
    {
        "BuffTower1" => 1,
        "BuffTower2" => 2,
        "BuffTower3" => 3,
        _ => 0,
    };

    /// <summary>Whether a tower is an Empowering Tower or one of its tier-4 upgrades (Imbuing/Smothering) for Scarab of Invigoration.</summary>
    public static bool IsEmpoweringOrUpgrade(string towerId) =>
        EmpoweringTierOf(towerId) > 0 || towerId is "BuffPlayersTower" or "WeakenEnemiesTower";

    /// <summary>Tower tier 1..4 from BlightTowers.Tier ("I".."IV") or Id suffix (used by Templar Ingenuity salvaged chests).</summary>
    public static int TierNumberOf(BlightTables.Tower tower) => tower.Tier switch
    {
        "I" or "1" => 1,
        "II" or "2" => 2,
        "III" or "3" => 3,
        "IV" or "4" => 4,
        _ => tower.Id.EndsWith('1') ? 1 : tower.Id.EndsWith('2') ? 2 : tower.Id.EndsWith('3') ? 3 : 4,
    };

    /// <summary>Whether a tower is a minion-summoning tower and its summoned variety + base squad size.</summary>
    public static bool TryGetMinionSpec(string towerId, out string varietyId, out int count)
    {
        switch (towerId)
        {
            case "MinionTower1": varietyId = MinionRank1; count = 3; return true;
            case "MinionTower2": varietyId = MinionRank2; count = 5; return true;
            case "MinionTower3": varietyId = MinionRank3; count = 7; return true;
            case "FlyingMinionTower": varietyId = MinionScout; count = 10; return true;
            case "TankyMinionTower": varietyId = MinionSentinel; count = 1; return true;
            default: varietyId = ""; count = 0; return false;
        }
    }

    /// <summary>Whether a defence monster resists a tower family (same elemental/physical/minion theme: -99% tower damage &amp; CC immune).</summary>
    public static bool IsImmune(Defence d, int lane, TowerFamily towerFamily)
    {
        if (towerFamily is TowerFamily.None or TowerFamily.Buff) return false;
        int encType = d.LaneEncounterTypes.GetValueOrDefault(lane, -1);
        var laneFamily = BlightWaves.ImmuneFamilyOf(encType);
        return laneFamily != TowerFamily.None && laneFamily == towerFamily;
    }

    static bool IsImmune(Defence d, int lane, SpawnedMonster monster, TowerFamily family)
    {
        bool cold = monster.Effects[Stat.IsBlightColdMonster] > 0;
        bool lightning = monster.Effects[Stat.IsBlightLightningMonster] > 0;
        bool physical = monster.Effects[Stat.IsBlightPhysicalMonster] > 0;
        bool fire = monster.Effects[Stat.IsBlightFireMonster] > 0;
        bool minion = monster.Effects[Stat.IsBlightChaosMonster] > 0;
        if (!cold && !lightning && !physical && !fire && !minion)
            return IsImmune(d, lane, family);
        return family switch
        {
            TowerFamily.Cold => cold,
            TowerFamily.Lightning => lightning,
            TowerFamily.Physical => physical,
            TowerFamily.Fire => fire,
            TowerFamily.Minion => minion,
            _ => false,
        };
    }

    internal static uint CounterOverrideStat(string towerId) => towerId switch
    {
        "FreezingTower" => Stat.BlightFreezeboltTowerFullDamageColdEnemies,
        "ShockingTower1" or "ShockingTower2" or "ShockingTower3" => Stat.BlightShocknovaTowerFullDamageLightningEnemies,
        "FlamethrowerTower" => Stat.BlightFlamethrowerTowerFullDamageFireEnemies,
        _ => 0,
    };

    /// <summary>Whether a ring anoint lets this tower deal full damage to monsters that resist its family.</summary>
    public static bool BypassesImmunity(string towerId, IReadOnlyDictionary<uint, int> ringStats)
    {
        uint key = CounterOverrideStat(towerId);
        return key != 0 && ringStats.GetValueOrDefault(key) > 0;
    }

    static readonly string[] BlightEmpowerBonusInputs = ["base_pct", "extra_pct", "effect_pct"];

    /// <summary>Exact 3.29.3c Empowering Tower damage bonus percent (+50/100/150%, scaled by Empowering ring anoints).</summary>
    public static int EmpoweringDamagePct(int empowerTier, IReadOnlyDictionary<uint, int>? ringStats = null)
    {
        if (empowerTier <= 0) return 0;
        int basePct = empowerTier switch { 1 => 50, 2 => 100, _ => 150 };
        int extra = ringStats?.GetValueOrDefault(Stat.BlightEmpoweringTowerGrantDamagePlusPct) ?? 0;
        int effect = ringStats?.GetValueOrDefault(Stat.BlightEmpoweringTowerBuffEffectPlusPct) ?? 0;
        int code = (int)Math.Round((basePct + extra) * (1.0 + effect / 100.0));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("blight_empower_aura_bonus", code, BlightEmpowerBonusInputs, [basePct, extra, effect]), int.MinValue, int.MaxValue);
    }

    /// <summary>Exact 3.29.3c Empowering Tower cast speed bonus percent (+20/30/40%, scaled by Empowering ring anoints).</summary>
    public static int EmpoweringCastSpeedPct(int empowerTier, IReadOnlyDictionary<uint, int>? ringStats = null)
    {
        if (empowerTier <= 0) return 0;
        int basePct = empowerTier switch { 1 => 20, 2 => 30, _ => 40 };
        int extra = ringStats?.GetValueOrDefault(Stat.BlightEmpoweringTowerGrantCastSpeedPlusPct) ?? 0;
        int effect = ringStats?.GetValueOrDefault(Stat.BlightEmpoweringTowerBuffEffectPlusPct) ?? 0;
        int code = (int)Math.Round((basePct + extra) * (1.0 + effect / 100.0));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("blight_empower_aura_bonus", code, BlightEmpowerBonusInputs, [basePct, extra, effect]), int.MinValue, int.MaxValue);
    }

    /// <summary>Computes the highest Empowering Tower tier (0..3) covering a given cell among finished towers (honoring Empowering range anoints).</summary>
    public static int EmpowerTierAt(IReadOnlyList<(Spot Spot, BlightTables.Tower Tower)> finished, int x, int y, uint excludeId,
        IReadOnlyDictionary<uint, int>? ringStats = null)
    {
        double rangeFactor = EmpowerRangeFactor(ringStats);
        int best = 0;
        foreach (var (s, t) in finished)
        {
            if (s.Id == excludeId) continue;
            int tier = EmpoweringTierOf(t.Id);
            if (tier <= best) continue;
            double r = t.Radius * rangeFactor;
            double dx = s.X - x, dy = s.Y - y;
            if (dx * dx + dy * dy <= r * r) best = tier;
        }
        return best;
    }

    static double EmpowerRangeFactor(IReadOnlyDictionary<uint, int>? ringStats) => Math.Max(0.25,
        1.0 + ((ringStats?.GetValueOrDefault(Stat.BlightTowerRangePlusPct) ?? 0)
            + (ringStats?.GetValueOrDefault(Stat.BlightEmpoweringTowerRangePlusPct) ?? 0)) / 100.0);

    /// <summary>Effective tower range in cells, combining generic BlightTowerRangePlusPct, tower-specific ring anoint (handling
    /// the LightningStormTower row 9 stat quirk), and Empowering radius scaling.</summary>
    public static double EffectiveRadius(BlightTables.Tower tower, int empower, IReadOnlyDictionary<uint, int> ringStats)
    {
        int genericPct = ringStats.GetValueOrDefault(Stat.BlightTowerRangePlusPct);
        int specificPct = tower.Id switch
        {
            "ChillingTower1" or "ChillingTower2" or "ChillingTower3" => ringStats.GetValueOrDefault(Stat.BlightChillingTowerRangePlusPct),
            "FreezingTower" => ringStats.GetValueOrDefault(Stat.BlightFreezeboltTowerRangePlusPct),
            "IcePrisonTower" => ringStats.GetValueOrDefault(Stat.BlightGlacialcageTowerRangePlusPct),
            "ShockingTower1" or "ShockingTower2" or "ShockingTower3" => ringStats.GetValueOrDefault(Stat.BlightShockingTowerRangePlusPct),
            // GGG BlightTowers row 9 quirk: ring mod 21529 grants Stat 10596 (BlightLightningstormTowerRangePlusPct).
            "LightningStormTower" => ringStats.GetValueOrDefault(Stat.BlightLightningstormTowerRangePlusPct),
            "ArcingTower" => ringStats.GetValueOrDefault(Stat.BlightArcTowerRangePlusPct),
            "BuffTower1" or "BuffTower2" or "BuffTower3" => ringStats.GetValueOrDefault(Stat.BlightEmpoweringTowerRangePlusPct),
            "BuffPlayersTower" => ringStats.GetValueOrDefault(Stat.BlightImbuingTowerRangePlusPct),
            "WeakenEnemiesTower" => ringStats.GetValueOrDefault(Stat.BlightSmotheringTowerRangePlusPct),
            "StunningTower1" or "StunningTower2" or "StunningTower3" => ringStats.GetValueOrDefault(Stat.BlightSeismicTowerRangePlusPct)
                + ringStats.GetValueOrDefault(Stat.BlightSeismicTowerCascadeRangePlusPct) / 2,
            "TemporalTower" => ringStats.GetValueOrDefault(Stat.BlightTemporalTowerRangePlusPct),
            "PetrificationTower" => ringStats.GetValueOrDefault(Stat.BlightStonegazeTowerRangePlusPct),
            "MinionTower1" or "MinionTower2" or "MinionTower3" => ringStats.GetValueOrDefault(Stat.BlightSummoningTowerRangePlusPct),
            "FlyingMinionTower" => ringStats.GetValueOrDefault(Stat.BlightScoutTowerRangePlusPct),
            "TankyMinionTower" => ringStats.GetValueOrDefault(Stat.BlightSentinelTowerRangePlusPct),
            "FlameTower1" or "FlameTower2" or "FlameTower3" => ringStats.GetValueOrDefault(Stat.BlightFireballTowerRangePlusPct),
            "FlamethrowerTower" => ringStats.GetValueOrDefault(Stat.BlightFlamethrowerTowerRangePlusPct),
            "MeteorTower" => ringStats.GetValueOrDefault(Stat.BlightMeteorTowerRangePlusPct),
            _ => 0,
        };
        double empowerRadius = empower switch { 1 => 1.10, 2 => 1.20, 3 => 1.30, _ => 1.0 };
        return Math.Max(10.0, tower.Radius * Math.Max(0.25, 1.0 + (genericPct + specificPct) / 100.0) * empowerRadius);
    }

    /// <summary>Base cast/cooldown interval in seconds: the 3.29.3c client's (with _buff1..3 cooldown
    /// reductions on Glacial Cage and Stone Gaze), except Chilling and Seismic, which pace on the server's
    /// own intervals, and Flamethrower, whose 0.35 s is the server's own tick (the client gives it a 1970 ms
    /// CastTime and no cooldown). The Scout and Sentinel towers pace on their summon cooldown (8 s / 10 s).
    /// Cast speed (the Empowering aura and the tower's anoints) only shortens a cast, so it never shortens the
    /// cooldown of a cooldown-gated tower; cooldown recovery does.</summary>
    public static double BaseInterval(string towerId, int empower, IReadOnlyDictionary<uint, int> ringStats)
    {
        if (towerId == "LightningStormTower") return 10.0;
        double interval = towerId switch
        {
            "ChillingTower1" or "ChillingTower2" or "ChillingTower3" => 1.00,
            "FreezingTower" => 1.50,
            "IcePrisonTower" => empower switch { 1 => 4.50, 2 => 4.00, 3 => 3.50, _ => 5.00 },
            "ShockingTower1" or "ShockingTower2" or "ShockingTower3" => 1.00,
            "ArcingTower" => 0.575,
            "StunningTower1" => 0.70,
            "StunningTower2" => 0.35,
            "StunningTower3" => 0.25,
            "PetrificationTower" => empower switch { 1 => 2.50, 2 => 2.00, 3 => 1.50, _ => 3.00 },
            // EmptyActionBlightFireballTower casts for 3 s before its volley (GrantedEffects CastTime 3000).
            "FlameTower1" or "FlameTower2" or "FlameTower3" => 3.00,
            "FlamethrowerTower" => 0.35,
            "MeteorTower" => 3.00,
            "MinionTower1" or "MinionTower2" or "MinionTower3" => 3.00,
            // The Scout and Sentinel towers pace on their summon cooldown, not on a cast
            // (GrantedEffectsPerLevel: AirSupport 8000 ms, Tank 10000 ms).
            "FlyingMinionTower" => 8.00,
            "TankyMinionTower" => 10.00,
            _ => 1.00,
        };
        // Chilling Beams and the Seismic waves have a client cooldown too (4 s). The server paces them on its own pulse
        // and cascade intervals, which cast speed leaves alone.
        if (towerId is "ChillingTower1" or "ChillingTower2" or "ChillingTower3"
            or "StunningTower1" or "StunningTower2" or "StunningTower3")
            return interval;
        // Cooldown-gated towers, with their GrantedEffects CastTime in seconds. Freezebolt's cooldown is on its
        // EmptyAction skill, and is as long as its cast.
        double? gatedCast = towerId switch
        {
            "IcePrisonTower" => 0.35,
            "PetrificationTower" or "FreezingTower" => 1.50,
            "MinionTower1" or "MinionTower2" or "MinionTower3" or "FlyingMinionTower" or "TankyMinionTower" => 1.50,
            _ => null,
        };
        int speedPct = EmpoweringCastSpeedPct(empower, ringStats) + towerId switch
        {
            "FlameTower1" or "FlameTower2" or "FlameTower3" => ringStats.GetValueOrDefault(Stat.BlightFireballTowerCastSpeedPlusPct),
            "FlamethrowerTower" => ringStats.GetValueOrDefault(Stat.BlightFlamethrowerTowerCastSpeedPlusPct),
            _ => 0,
        };
        if (gatedCast is not { } cast)
            return Math.Max(0.10, interval / Math.Max(0.25, 1.0 + speedPct / 100.0));
        int recoveryPct = towerId switch
        {
            "IcePrisonTower" => ringStats.GetValueOrDefault(Stat.BlightGlacialcageTowerCooldownRecoveryPlusPct),
            "PetrificationTower" => ringStats.GetValueOrDefault(Stat.BlightStonegazeTowerCooldownRecoveryPlusPct),
            _ => 0,
        };
        return Math.Max(0.10, Math.Max(interval / Math.Max(0.25, 1.0 + recoveryPct / 100.0),
            cast / Math.Max(0.25, 1.0 + speedPct / 100.0)));
    }

    static double TowerDamageBonusPct(string towerId, IReadOnlyDictionary<uint, int> ringStats) => towerId switch
    {
        "ChillingTower1" or "ChillingTower2" or "ChillingTower3" => ringStats.GetValueOrDefault(Stat.BlightChillingTowerDamagePlusPct),
        "FreezingTower" => ringStats.GetValueOrDefault(Stat.BlightFreezeboltTowerDamagePlusPct),
        "ShockingTower1" or "ShockingTower2" or "ShockingTower3" => ringStats.GetValueOrDefault(Stat.BlightShockingTowerDamagePlusPct),
        "LightningStormTower" => ringStats.GetValueOrDefault(Stat.BlightLightningstormTowerDamagePlusPct),
        "ArcingTower" => ringStats.GetValueOrDefault(Stat.BlightArcTowerDamagePlusPct) + ringStats.GetValueOrDefault(Stat.BlightTowerArcDamagePlusPct),
        "StunningTower1" or "StunningTower2" or "StunningTower3" => ringStats.GetValueOrDefault(Stat.BlightSeismicTowerDamagePlusPct),
        "FlameTower1" or "FlameTower2" or "FlameTower3" => ringStats.GetValueOrDefault(Stat.BlightFireballTowerDamagePlusPct),
        "FlamethrowerTower" => ringStats.GetValueOrDefault(Stat.BlightFlamethrowerTowerDamagePlusPct),
        "MeteorTower" => ringStats.GetValueOrDefault(Stat.BlightMeteorTowerDamagePlusPct),
        _ => 0,
    };

    /// <summary>The GrantedEffects row each damage tower deals its damage with. Its _buff1..3 rows for the Empowering
    /// tiers have the same damage. A Fireball Tower's damage is its fireballs' explosion, and a Lightning Storm's
    /// strikes are its triggered storm.</summary>
    static readonly Dictionary<string, string> DamageSkills = new(StringComparer.Ordinal)
    {
        ["ChillingTower1"] = "BlightTowerChillingBeams",
        ["ChillingTower2"] = "BlightTowerChillingBeams2",
        ["ChillingTower3"] = "BlightTowerChillingBeams3",
        ["FreezingTower"] = "BlightTowerFreezeProjectile",
        ["ShockingTower1"] = "BlightTowerShockNova1",
        ["ShockingTower2"] = "BlightTowerShockNova2",
        ["ShockingTower3"] = "BlightTowerShockNova3",
        ["LightningStormTower"] = "BlightTowerLightningStormTriggered",
        ["ArcingTower"] = "BlightTowerArc",
        ["StunningTower1"] = "BlightTowerStunning",
        ["StunningTower2"] = "BlightTowerStunning2",
        ["StunningTower3"] = "BlightTowerStunning3",
        ["FlameTower1"] = "GeometrySpellBlightTowerFireballExplode",
        ["FlameTower2"] = "GeometrySpellBlightTowerFireballExplode2",
        ["FlameTower3"] = "GeometrySpellBlightTowerFireballExplode3",
        ["FlamethrowerTower"] = "BlightTowerFlamethrowerLeftToRight",
        ["MeteorTower"] = "BlightTowerMeteor",
    };

    /// <summary>A damage tower's skill damage at a level: the hit's range, and its damage over time per second (the
    /// Chilling Tower's beams have only that; the Meteor's is its burning ground).</summary>
    sealed record TowerSkillDamage(double Min, double Max, double OverTime)
    {
        public bool Hits => Max > 0;
    }

    static readonly ConditionalWeakTable<SkillCatalog, ConcurrentDictionary<(string Tower, int Level), TowerSkillDamage?>>
        SkillDamages = new();

    /// <summary>A damage tower's skill damage at the area level, scaled as a monster skill's is
    /// (<c>GolemData.TrySkill</c>). Fireball Tower Mk III at level 68: 44,477 to 66,716 fire damage per explosion.
    /// Null when the skill data is missing.</summary>
    static TowerSkillDamage? SkillDamage(SkillCatalog skills, string towerId, int level) =>
        DamageSkills.TryGetValue(towerId, out var skillId)
            ? SkillDamages.GetOrCreateValue(skills).GetOrAdd((towerId, Math.Clamp(level, 1, 100)),
                key => ComputeSkillDamage(skills, skillId, key.Level))
            : null;

    static TowerSkillDamage? ComputeSkillDamage(SkillCatalog skills, string skillId, int level)
    {
        int effect = skills.EffectRow(skillId);
        if (effect < 0 || !GolemData.TrySkill(skills, effect, level, out var skill)) return null;
        int Sum(params uint[] keys) => keys.Sum(key => skill.Stats.GetValueOrDefault(key));
        int min = Sum(Stat.SpellMinimumBasePhysicalDamage, Stat.SpellMinimumBaseFireDamage,
            Stat.SpellMinimumBaseColdDamage, Stat.SpellMinimumBaseLightningDamage, Stat.SpellMinimumBaseChaosDamage);
        int max = Sum(Stat.SpellMaximumBasePhysicalDamage, Stat.SpellMaximumBaseFireDamage,
            Stat.SpellMaximumBaseColdDamage, Stat.SpellMaximumBaseLightningDamage, Stat.SpellMaximumBaseChaosDamage);
        int perMinute = Sum(Stat.BasePhysicalDamageToDealPerMinute, Stat.BaseFireDamageToDealPerMinute,
            Stat.BaseColdDamageToDealPerMinute, Stat.BaseLightningDamageToDealPerMinute,
            Stat.BaseChaosDamageToDealPerMinute);
        return max > 0 || perMinute > 0 ? new(min, Math.Max(min, max), perMinute / 60.0) : null;
    }

    /// <summary>A scalar on the tower monster's attack damage, for a tower without skill data.</summary>
    static double TowerSkillEffectiveness(string towerId) => towerId switch
    {
        "ChillingTower1" => 0.70,
        "ChillingTower2" => 1.25,
        "ChillingTower3" => 2.10,
        "FreezingTower" => 3.50,
        "ShockingTower1" => 0.85,
        "ShockingTower2" => 1.35,
        "ShockingTower3" => 1.90,
        "LightningStormTower" => 1.65,
        "ArcingTower" => 2.25,
        "StunningTower1" => 0.35,
        "StunningTower2" => 0.50,
        "StunningTower3" => 0.65,
        "FlameTower1" => 1.00,
        "FlameTower2" => 1.50,
        "FlameTower3" => 2.00,
        "FlamethrowerTower" => 1.30,
        "MeteorTower" => 5.50,
        _ => 1.00,
    };

    sealed record CachedRingAnoints(IReadOnlyDictionary<uint, int> Source, long StatsVersion, IReadOnlyDictionary<uint, int> Stats);

    static readonly RuleTable<Player, CachedRingAnoints> RingAnointCache = new();

    static IReadOnlyDictionary<uint, int> RingAnointStatsOf(Player member, IReadOnlySet<uint> ringIds)
    {
        var ps = PlayerStatValues(member);
        long statsVersion = PlayerStatVersion(member, ps);
        if (statsVersion >= 0 && RingAnointCache.TryGetValue(member, out var entry)
            && entry.StatsVersion == statsVersion && ReferenceEquals(entry.Source, ps))
            return entry.Stats;
        Dictionary<uint, int>? found = null;
        foreach (uint key in ringIds)
        {
            if (ps.TryGetValue(key, out int value) && value != 0)
                (found ??= new Dictionary<uint, int>())[key] = value;
        }
        var result = found ?? EmptyRingStats;
        if (statsVersion >= 0)
            RingAnointCache.AddOrUpdate(member, new CachedRingAnoints(ps, statsVersion, result));
        return result;
    }

    /// <summary>Aggregates all Blight Ring Anoint stats (<c>BlightEnchantment*</c>, dynamically loaded from all 91 recipes)
    /// from living players in the instance (zero-allocation empty dictionary when no player wears a ring anoint).</summary>
    public static IReadOnlyDictionary<uint, int> CollectRingAnointStats(IReadOnlyList<Player> members)
    {
        var ringIds = BlightTables.RingAnointStatIds;
        if (ringIds.Count == 0 || members.Count == 0) return EmptyRingStats;
        if (members.Count == 1)
        {
            var single = members[0];
            return single.Closed || single.LeavingArea ? EmptyRingStats : RingAnointStatsOf(single, ringIds);
        }
        Dictionary<uint, int>? merged = null;
        for (int i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (member.Closed || member.LeavingArea) continue;
            var own = RingAnointStatsOf(member, ringIds);
            if (own.Count == 0) continue;
            merged ??= new Dictionary<uint, int>();
            foreach (var (key, value) in own)
                if (!merged.TryGetValue(key, out int current) || value > current)
                    merged[key] = value;
        }
        return merged ?? EmptyRingStats;
    }

    /// <summary>GameEvents.PlayerStatSources: adds Imbuing &amp; Temporal Tower aura stats for players in range (O(1) no-op otherwise).</summary>
    public static void ApplyPlayerImbuement(Player player, Dictionary<uint, int> stats)
    {
        if (_playerAuras.IsEmpty || !_playerAuras.TryGetValue(player, out var state)) return;
        static void Add(Dictionary<uint, int> s, uint stat, int delta)
        {
            if (delta != 0) s[stat] = s.GetValueOrDefault(stat) + delta;
        }
        if (state.Tier >= 0)
        {
            double mult = Math.Max(0.25, 1.0 + state.EffectPct / 100.0);
            // Exact 3.29.3c BuffDefinitions 1392..1395: base +25% atk/cast, +30% MS; _buff1 +30% dmg; _buff2 +30% crit; _buff3 +600 (10%/s) life regen.
            Add(stats, Stat.AttackAndCastSpeedPlusPct, (int)Math.Round(25 * mult));
            Add(stats, Stat.BaseMovementVelocityPlusPct, (int)Math.Round(30 * mult));
            if (state.Tier >= 1 || state.ExtraDamagePct > 0)
                Add(stats, Stat.DamagePlusPct, (int)Math.Round(((state.Tier >= 1 ? 30 : 0) + state.ExtraDamagePct) * mult));
            if (state.Tier >= 2 || state.ExtraCritPct > 0)
                Add(stats, Stat.CriticalStrikeChancePlusPct, (int)Math.Round(((state.Tier >= 2 ? 30 : 0) + state.ExtraCritPct) * mult));
            if (state.Tier >= 3)
                Add(stats, Stat.LifeRegenerationRatePerMinutePct, (int)Math.Round(600 * mult));
        }
        if (state.GrantsStunImmunity) Add(stats, Stat.BaseCannotBeStunned, 1);

    }

    /// <summary>Clears a player's Imbuing/Temporal Tower aura (when leaving an area or on encounter finish / unload).</summary>
    static readonly object TemporalPlayerSpeed = new();

    public static async Task ClearPlayerImbuement(Player player)
    {
        if (!_playerAuras.TryRemove(player, out var prev)) return;
        if (prev.TemporalActionMinusPct != 0)
            player.Area?.RemoveStatBuff(new(player.Id), TemporalPlayerSpeed);
        if (prev.GrantsOnslaught)
            player.Area?.RemoveStatBuff(new EntityId(player.Id), ImbuingOnslaughtBuff);
        if (prev.BuffInstance != 0 && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            await SendWorldRecord(player, player.Id, InstanceEntities.RemoveBuff(player.Id, prev.BuffInstance), "0x01c2 remove Blight Imbuing aura");
        await RefreshPlayerAuraStats(player, "0x01b3 player stats (Blight tower aura cleared)");
    }

    static async Task RefreshPlayerAuraStats(Player player, string why)
    {
        if (player.Closed || player.LeavingArea) return;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, Math.Max(1, player.Pools.Level));
        player.ApplyMovementSpeed();
        if (player.Connection.PlayerSent)
            await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), why);
    }

    /// <summary>Clears all cached Imbuing and monster zone-aura states on module unload.</summary>
    public static void ClearAllImbuements()
    {
        Dictionary<GameArea, List<Player>>? playersByArea = null;
        foreach (var (player, _) in _playerAuras)
        {
            if (!_playerAuras.TryRemove(player, out var state)) continue;
            if (state.GrantsOnslaught) player.Area?.RemoveStatBuff(new EntityId(player.Id), ImbuingOnslaughtBuff);
            if (state.TemporalActionMinusPct != 0) player.Area?.RemoveStatBuff(new EntityId(player.Id), TemporalPlayerSpeed);
            if (player.Closed || player.LeavingArea) continue;
            if (player.Area is { } area)
                ((playersByArea ??= []).TryGetValue(area, out var list) ? list : playersByArea[area] = []).Add(player);
            else
                MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        if (playersByArea is not null)
        {
            foreach (var (area, players) in playersByArea)
            {
                var snapshot = players.ToArray();
                void Mark()
                {
                    foreach (var p in snapshot)
                        if (!p.Closed && !p.LeavingArea)
                            MarkPlayerStats(p, PlayerStatStep.Sources);
                }
                if (area.Owned || !area.Driven) Mark();
                else area.Defer(_ => Mark());
            }
        }
        Dictionary<GameArea, List<SpawnedMonster>>? monstersByArea = null;
        List<SpawnedMonster>? unownedMonsters = null;
        foreach (var (m, state) in MonsterZoneAuras)
        {
            bool hadAny = state.SmotheringTier >= 0 || state.TemporalSlow > 0 || state.Invigoration > 0;
            var area = state.Area;
            state.SmotheringTier = -1;
            state.TemporalSlow = 0;
            state.Invigoration = 0;
            state.Area = null;
            if (!hadAny) continue;
            if (area is not null)
                ((monstersByArea ??= []).TryGetValue(area, out var list) ? list : monstersByArea[area] = []).Add(m);
            else
                (unownedMonsters ??= []).Add(m);
        }
        if (unownedMonsters is not null)
        {
            foreach (var m in unownedMonsters)
            {
                m.RemoveTemporaryStats(SmotheringStatsKey);
                m.RemoveTemporaryStats(TemporalStatsKey);
                m.RemoveTemporaryStats(InvigorationStatsKey);
            }
        }
        if (monstersByArea is not null)
        {
            foreach (var (area, monsters) in monstersByArea)
            {
                var snapshot = monsters.ToArray();
                void Strip()
                {
                    foreach (var m in snapshot)
                    {
                        m.RemoveTemporaryStats(SmotheringStatsKey);
                        m.RemoveTemporaryStats(TemporalStatsKey);
                        m.RemoveTemporaryStats(InvigorationStatsKey);
                    }
                }
                if (area.Owned || !area.Driven) Strip();
                else area.Defer(_ => Strip());
            }
        }
        _playerAuras.Clear();
        MonsterZoneAuras.Clear();
        RingAnointCache.Clear();
    }

    // Aura visuals and zones use the party's strongest anoints. An attacking tower uses its
    // builder's own rings, or no rings if that player left. Neither depends on monster positions.
    internal sealed class TowerLayout
    {
        internal readonly List<(Spot Spot, BlightTables.Tower Tower, int Tier, double Radius)> Finished = [];
        internal readonly List<(Spot Spot, int Tier, double Radius)> Imbuing = [], Temporal = [], Smothering = [], Invigorating = [];
        /// <summary>The towers that work on an area, with the reach their auras have.</summary>
        internal readonly List<(Spot Spot, BlightTables.Tower Tower, double Radius)> Auras = [];
        internal bool RingsShown;
        internal readonly Dictionary<Spot, int> VisualTiers = [];
        internal readonly int Archetypes;
        readonly IReadOnlyDictionary<uint, int> rings;
        readonly Dictionary<string, IReadOnlyDictionary<uint, int>> builders;
        readonly bool invigorate;

        internal TowerLayout(Defence d, IReadOnlyDictionary<uint, int> rings,
            Dictionary<string, IReadOnlyDictionary<uint, int>> builders, bool invigorate)
        {
            this.rings = rings;
            this.builders = builders;
            this.invigorate = invigorate;
            List<(Spot Spot, BlightTables.Tower Tower)> built = [];
            foreach (var spot in d.Spots.Values)
                if (spot.Row > 0 && spot.Raising == 0 && spot.Row < BlightTables.Towers.Count)
                    built.Add((spot, BlightTables.Towers[spot.Row]));
            Archetypes = built.Select(x => x.Tower.Archetype).Where(a => a >= 0).Distinct().Count();
            foreach (var (spot, tower) in built)
            {
                int tier = EmpowerTierAt(built, spot.X, spot.Y, spot.Id, rings);
                VisualTiers.Add(spot, tier);
                var zone = (spot, tier, EffectiveRadius(tower, tier, rings));
                if (tower.Id == "BuffPlayersTower") Imbuing.Add(zone);
                if (tower.Id == "TemporalTower") Temporal.Add(zone);
                if (tower.Id == "WeakenEnemiesTower") Smothering.Add(zone);
                if (invigorate && IsEmpoweringOrUpgrade(tower.Id)) Invigorating.Add(zone);
                if (EmpoweringTierOf(tower.Id) > 0) Auras.Add((spot, tower, tower.Radius * EmpowerRangeFactor(rings)));
                else if (tower.Id is "BuffPlayersTower" or "TemporalTower" or "WeakenEnemiesTower")
                    Auras.Add((spot, tower, zone.Item3));
                var own = RingsOf(spot);
                int empower = ReferenceEquals(own, rings) ? tier : EmpowerTierAt(built, spot.X, spot.Y, spot.Id, own);
                Finished.Add((spot, tower, empower, EffectiveRadius(tower, empower, own)));
            }
        }

        internal IReadOnlyDictionary<uint, int> RingsOf(Spot spot) =>
            spot.Builder is { } name ? builders.GetValueOrDefault(name) ?? EmptyRingStats : rings;

        internal bool Matches(IReadOnlyDictionary<uint, int> party,
            Dictionary<string, IReadOnlyDictionary<uint, int>> current, bool enhance)
        {
            if (enhance != invigorate || !Same(party, rings) || builders.Count != current.Count) return false;
            foreach (var (name, stats) in current)
                if (!builders.TryGetValue(name, out var previous) || !Same(stats, previous)) return false;
            return true;
        }

        static bool Same(IReadOnlyDictionary<uint, int> a, IReadOnlyDictionary<uint, int> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Count != b.Count) return false;
            foreach (var (key, value) in a)
                if (!b.TryGetValue(key, out int other) || value != other) return false;
            return true;
        }
    }

    /// <summary>Steps all 30 tower types for one tick: Empowering buff visuals (1406), Scarab of Invigoration (2462),
    /// Imbuing/Smothering/Temporal auras, Meteor burning ground zones, timed controls, minion summoning, and damage towers.</summary>
    public static async Task StepTowers(Player player, Defence d, double now,
        Func<Player, IReadOnlyList<Player>> membersOf,
        Func<int, MonsterCatalog.Variety?> varietyOf,
        Func<Player, uint, Func<byte[]>, string, Task> update)
    {
        List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living = [];
        var members = membersOf(player);
        lock (d)
        {
            d.Viewers = members;
            foreach (uint id in d.ActiveMonsters)
                if (!d.Resolved.Contains(id) && player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0)
                {
                    m.EncounterObject = d.Pump;
                    living.Add((id, d.Monsters[id].Lane, m, m.Walk.Position(now)));
                }
        }

        // Index the same position snapshot once per tick and reuse across burning grounds, storms, shock grounds, zone auras, and damage towers.
        bool indexed = false;
        void EnsureIndexed()
        {
            if (indexed) return;
            for (int i = 0; i < living.Count; i++) d.TowerTargets.Set(new((uint)i), living[i].Pos);
            d.TowerTargets.EndPass();
            indexed = true;
        }

        // 1. Expire timed control debuffs (Stone Gaze, Glacial Cage, Seismic stun, Brittle/Sap/Scorch) and step Meteor burning ground.
        ExpireTimedControls(d, player, now);
        StepPendingPetrifications(d, player, now);
        await BlightTowerVisuals.Step(player, d, now);
        await StepBurningGrounds(player, d, living, now, EnsureIndexed);
        await StepMeteors(player, d, living, now);
        await StepSeismicBursts(player, d, living, now);
        await StepLightningStorms(player, d, living, now, update, EnsureIndexed);

        await StepShockGrounds(player, d, living, now, EnsureIndexed);
        var ringStats = CollectRingAnointStats(members);
        var areaStats = BlightEncounter.AreaStats(player);

        bool invigoration = areaStats.GetValueOrDefault(Stat.MapBlightEmpoweringTowersAndUpgradesEnhanceEnemies) > 0;
        var builders = members.ToDictionary(CharacterName,
            member => members.Count == 1 ? ringStats : CollectRingAnointStats([member]), StringComparer.OrdinalIgnoreCase);
        TowerLayout towers;
        lock (d)
        {
            if (d.Towers is null || !d.Towers.Matches(ringStats, builders, invigoration))
                d.Towers = new(d, ringStats, builders, invigoration);
            towers = d.Towers;
        }

        await BlightTowerVisuals.Rings(player, d, towers, now);
        if (towers.Finished.Count == 0)
        {
            await UpdatePlayerAuras(player, towers, ringStats, members);
            await ClearZoneDebuffs(player, d, living, now, update);
            return;
        }

        await UpdateEmpoweringVisuals(player, d, towers, update);
        await UpdatePlayerAuras(player, towers, ringStats, members);
        await UpdateEnemyZoneAuras(player, d, living, towers, ringStats, now, update, EnsureIndexed);

        // 4. Tower-wide damage multipliers: Sepia Oil, Cassia's Pride (+300% more from AtlasKeystoneCassiasPride or explicit stat),
        // Sturdy Construction (+% damage taken by Blight monsters), and Distinct Archetype Ring Anoint (Archetype >= 0 includes Fireball = 0!).
        double mapTowerMore = ComputeBlightTowerMoreMult(areaStats.GetValueOrDefault(Stat.BlightedMapTowerDamagePlusPctFinal));
        int atlasMorePct = areaStats.GetValueOrDefault(Stat.MapBlightTowerDamagePlusPctFinalFromAtlasPassive)
            + areaStats.GetValueOrDefault(Stat.BlightTowerDamagePlusPctFinalFromAtlasPassive);
        if (atlasMorePct == 0 && areaStats.GetValueOrDefault(Stat.AtlasKeystoneCassiasPride) > 0) atlasMorePct = 300;
        double atlasTowerMore = ComputeBlightTowerMoreMult(atlasMorePct);
        double sturdyTakeMore = ComputeBlightTowerMoreMult(areaStats.GetValueOrDefault(Stat.MapBlightMonstersTakePlusPctDamage));
        foreach (var (spot, tower, empower, effectiveRadius) in towers.Finished)
        {
            if (EmpoweringTierOf(tower.Id) > 0 || tower.Id is "BuffPlayersTower" or "WeakenEnemiesTower" or "TemporalTower")
                continue;

            var towerRingStats = towers.RingsOf(spot);
            int perTypeIncPct = towers.Archetypes * towerRingStats.GetValueOrDefault(Stat.BlightTowerDamagePerTowerTypePlusPct);

            // Minion towers: summon a full squad only when every previously summoned minion is dead.
            if (TryGetMinionSpec(tower.Id, out string minionVarietyId, out int baseMinionCount))
            {
                await StepMinionTower(player, d, spot, tower, minionVarietyId, baseMinionCount, empower, towerRingStats,
                    atlasTowerMore * mapTowerMore, now, update);
                continue;
            }

            StepSeismicCascade(player, d, spot, living, now);
            bool ready;
            lock (d) ready = now >= spot.NextFire && spot.Seismic is null;
            if (!ready)
            {
                if (!BlightTowerVisuals.Gathers(spot, tower.Id, now)) continue;
                EnsureIndexed();
                d.NearbyTargets.Clear();
                d.TowerTargets.Near((spot.X, spot.Y), (int)Math.Ceiling(effectiveRadius), d.NearbyTargets);
                if (d.NearbyTargets.Count > 0) await BlightTowerVisuals.Gather(player, d, spot, tower.Id, now);
                continue;
            }

            var family = FamilyOf(tower.Id);
            double interval = BaseInterval(tower.Id, empower, towerRingStats);
            bool bypasses = (spot.CounterOverride ?? BypassesImmunity(tower.Id, towerRingStats))
                || BypassesImmunity(tower.Id, areaStats);
            bool isPureControl = tower.Id is "IcePrisonTower" or "PetrificationTower";

            var inRange = new List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos, double Dist, bool Immune)>();
            EnsureIndexed();
            d.NearbyTargets.Clear();
            d.TowerTargets.Near((spot.X, spot.Y), (int)Math.Ceiling(effectiveRadius), d.NearbyTargets);
            d.NearbyTargets.Sort();
            foreach (var index in d.NearbyTargets)
            {
                var enemy = living[(int)index.Value];
                if (enemy.M.Dead || enemy.M.Life == 0) continue;
                bool immune = IsImmune(d, enemy.Lane, enemy.M, family);
                if (isPureControl && immune) continue;
                double dist = Dist(spot.X, spot.Y, enemy.Pos.X, enemy.Pos.Y);
                if (dist <= effectiveRadius) inRange.Add((enemy.Id, enemy.Lane, enemy.M, enemy.Pos, dist, immune && !bypasses));
            }
            if (inRange.Count == 0) continue;
            bool isLightningStorm = tower.Id == "LightningStormTower";
            if (isLightningStorm)
                inRange.Sort(static (a, b) => a.Dist == b.Dist ? a.Id.CompareTo(b.Id) : a.Dist.CompareTo(b.Dist));
            else
                inRange.Sort(static (a, b) => a.Dist.CompareTo(b.Dist));

            lock (d) spot.NextFire = now + interval;

            // Emit native tower cast animation for the exact Empowering tier (0..3), triggering EmptyAction* child projectiles via 0x01ce.
            var aim = isLightningStorm && towerRingStats.GetValueOrDefault(Stat.BlightLightningstormTowerStormsOnEnemies) <= 0
                ? (X: spot.X, Y: spot.Y) : inRange[0].Pos;
            await SendTowerCast(player, d, spot, empower, aim.X, aim.Y, update);

            // Pure control towers (no damage): Glacial Cage & Stone Gaze.
            if (tower.Id == "IcePrisonTower")
            {
                double dur = 3.0 * Math.Max(0.25, 1.0 + towerRingStats.GetValueOrDefault(Stat.BlightGlacialcageTowerDurationPlusPct) / 100.0);
                int takenPct = towerRingStats.GetValueOrDefault(Stat.BlightGlacialcageTowerEnemyDamageTakenPlusPct);
                var cageStats = takenPct > 0
                    ? new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 100, [Stat.BaseDamageTakenPlusPct] = takenPct }
                    : ImmobilizedStats;
                // The native skill gives 25% more radius. Its unscaled prison geometry is estimated at 12 cells.
                double radius = 12 * 1.25 * SkillArea.RadiusMultiplier(
                    towerRingStats.GetValueOrDefault(Stat.BlightGlacialcageTowerAreaOfEffectPlusPct));
                foreach (var e in living)
                    if (e.M is { Dead: false, Life: > 0 } && !IsImmune(d, e.Lane, family)
                        && Dist(aim.X, aim.Y, e.Pos.X, e.Pos.Y) <= radius)
                        ApplyTimedControl(d, e.Id, e.M, GlacialCageStatsKey, now + dur, cageStats);
                await BlightTowerVisuals.Cage(player, d, spot, aim, radius, dur, now);
                continue;
            }
            if (tower.Id == "PetrificationTower")
            {
                // GrantedEffectStatSets[10799–10802]: 2 seconds of slowing, then 5 seconds of petrification.
                int delayPct = towerRingStats.GetValueOrDefault(Stat.BlightStonegazeTowerPetrifyTickSpeedPlusPct);
                double startsAt = now + 2.0 * Math.Max(0.0, 1.0 + delayPct / 100.0);
                double dur = 5.0 * Math.Max(0.25, 1.0 + towerRingStats.GetValueOrDefault(Stat.BlightStonegazeTowerDurationPlusPct) / 100.0);
                int maxTargets = 10 + empower * 2;
                int hitsToBreak = 7 + empower;
                int takenPct = towerRingStats.GetValueOrDefault(Stat.BlightStonegazeTowerPetrifiedEnemiesTakeDamagePlusPct);
                var petrifyStats = takenPct > 0
                    ? new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 100, [Stat.BaseDamageTakenPlusPct] = takenPct }
                    : ImmobilizedStats;
                int count = 0;
                foreach (var e in inRange)
                {
                    if (count >= maxTargets) break;
                    if (e.M.CannotBeStunned || e.M.Effects.CannotBeStunned) continue;
                    lock (d)
                    {
                        if (d.TimedControls.GetValueOrDefault((e.Id, PetrifiedStatsKey)) > now
                            || !d.PendingPetrifications.TryAdd(e.Id, new(startsAt, dur, hitsToBreak, petrifyStats))) continue;
                        e.M.SetTemporaryStats(StoneGazeSlowStatsKey, StoneGazeSlowStats);
                    }
                    count++;
                }
                continue;
            }

            // Damage towers (all 17 variants): a hit in their skill's range, or its damage over time until the next
            // pulse.
            double baseDmg;
            bool isHit;
            if (SkillDamage(SkillsFor(player), tower.Id, d.Level) is { } skill)
            {
                isHit = skill.Hits;
                baseDmg = isHit ? skill.Min + AreaRng(player).NextDouble() * (skill.Max - skill.Min)
                    : skill.OverTime * interval;
            }
            else
            {
                isHit = true;
                var variety = varietyOf(spot.Row);
                int attack = variety is not null && Monsters.BaseDamage(variety, d.Level) is { } dmg
                    ? (dmg.Min + dmg.Max) / 2 : 0;
                if (attack <= 0) continue;
                baseDmg = attack * TowerSkillEffectiveness(tower.Id);
            }
            double incPct = EmpoweringDamagePct(empower, towerRingStats) + TowerDamageBonusPct(tower.Id, towerRingStats) + perTypeIncPct;
            double damageScale = Math.Max(0.1, 1.0 + incPct / 100.0) * mapTowerMore * atlasTowerMore * sturdyTakeMore;
            double scaled = baseDmg * damageScale;
            // Double damage applies to hits only, never damage over time (Chilling Beams, Meteor Burning Ground).
            int doubleDmgChance = isHit && empower > 0
                ? towerRingStats.GetValueOrDefault(Stat.BlightEmpoweringTowerGrantPctChanceToDealDoubleDamage) : 0;
            if (doubleDmgChance > 0 && AreaRng(player).Next(100) < doubleDmgChance) scaled *= 2.0;
            int scaledDmg = Math.Max(1, (int)Math.Round(scaled));

            if (tower.Id is "StunningTower1" or "StunningTower2" or "StunningTower3")
            {
                // "Repeats 3 / 5 / 7 times"; GrantedEffectStatSets[10740-10751]: 3 cascades each time, one more per
                // Empowering tier.
                int waves = 1 + 2 * TierNumberOf(tower);
                int lines = SeismicLines + empower
                    + Math.Max(0, towerRingStats.GetValueOrDefault(Stat.BlightSeismicTowerAdditionalCascadesPlus));
                int stunDuration = empower * 50 + towerRingStats.GetValueOrDefault(Stat.BlightSeismicTowerStunDurationPlusPct);
                double stunSeconds = .75 * Math.Max(.25, 1 + stunDuration / 100d);
                lock (d)
                {
                    spot.Seismic = new(waves, lines, interval, now, effectiveRadius, scaledDmg, stunSeconds,
                        tower.Name);
                    spot.NextFire = now + waves * interval;
                }
                StepSeismicCascade(player, d, spot, living, now);
                continue;
            }

            if (isLightningStorm)
            {
                StartLightningStorm(d, spot, aim, effectiveRadius, scaledDmg, empower, bypasses, towerRingStats, now);
                continue;
            }
            await FireDamageTower(player, d, spot, tower, inRange, living, scaledDmg, damageScale, empower, bypasses,
                towerRingStats, now, effectiveRadius);
        }
    }

    /// <summary>Starts the waves that are due. The tower's skill is a Seismic Trap: "each wave deals damage in a series
    /// of small bursts in a line, ending with a larger burst". One cascade of a wave ends at an enemy, the others
    /// anywhere in range.</summary>
    static void StepSeismicCascade(Player player, Defence d, Spot spot,
        IReadOnlyList<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living, double now)
    {
        var rng = AreaRng(player);
        while (true)
        {
            SeismicCascade wave;
            double start;
            lock (d)
            {
                if (spot.Seismic is not { } active || now < active.Start + active.Interval * active.Fired) return;
                wave = active;
                start = wave.Start + wave.Interval * wave.Fired++;
                if (wave.Fired == wave.Count) spot.Seismic = null;
            }
            var inRange = living.Where(enemy => !enemy.M.Dead && enemy.M.Life > 0
                && Dist(spot.X, spot.Y, enemy.Pos.X, enemy.Pos.Y) <= wave.Range).ToArray();
            var struck = new HashSet<uint>();
            for (int line = 0; line < wave.Lines; line++)
            {
                double angle = rng.NextDouble() * Math.Tau, reach = wave.Range * Math.Sqrt(.1 + .9 * rng.NextDouble());
                var end = line == 0 && inRange.Length > 0 ? inRange[rng.Next(inRange.Length)].Pos
                    : (X: spot.X + (int)Math.Round(reach * Math.Cos(angle)),
                        Y: spot.Y + (int)Math.Round(reach * Math.Sin(angle)));
                int steps = Math.Clamp((int)(Dist(spot.X, spot.Y, end.X, end.Y) / SeismicSpacing), 1,
                    SeismicBurstsPerLine);
                lock (d)
                    for (int step = 1; step <= steps; step++)
                        d.SeismicBursts.Add(new(spot, wave, (spot.X + (end.X - spot.X) * step / steps,
                            spot.Y + (end.Y - spot.Y) * step / steps), step, step == steps,
                            start + step * SeismicBurstSeconds, struck));
            }
        }
    }

    static async Task StepSeismicBursts(Player player, Defence d,
        IReadOnlyList<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living, double now)
    {
        SeismicBurst[] due;
        lock (d)
        {
            if (d.SeismicBursts.Count == 0) return;
            due = d.SeismicBursts.Where(burst => burst.Due <= now).ToArray();
            d.SeismicBursts.RemoveAll(burst => burst.Due <= now);
        }
        foreach (var burst in due)
        {
            var cascade = burst.Wave;
            double radius = burst.Last ? SeismicLastRadius : SeismicRadius;
            await BlightTowerVisuals.Quake(player, d, burst, radius, now);
            foreach (var target in living)
            {
                if (target.M.Dead || target.M.Life == 0
                    || Dist(burst.At.X, burst.At.Y, target.Pos.X, target.Pos.Y) > radius
                    || !burst.Struck.Add(target.Id)) continue;
                bool immune = IsImmune(d, target.Lane, target.M, TowerFamily.Physical);
                await HitBlightMonster(player, d, target.Id, target.M, immune ? Math.Max(1, cascade.Damage / 100) : cascade.Damage,
                    DamageType.Physical, now, cascade.Source, onContact: immune ? null : _ =>
                    {
                        if (!target.M.CannotBeStunned && !target.M.Effects.CannotBeStunned)
                            ApplyTimedControl(d, target.Id, target.M, StunStatsKey, now + cascade.StunSeconds, ImmobilizedStats);
                    });
            }
        }
    }

    static async Task FireDamageTower(Player player, Defence d, Spot spot, BlightTables.Tower tower,
        List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos, double Dist, bool Immune)> inRange,
        List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> allLiving,
        int damage, double damageScale, int empower, bool bypasses, IReadOnlyDictionary<uint, int> ringStats,
        double now, double effectiveRadius)
    {
        var rng = AreaRng(player);
        int EffectiveHit(int raw, bool immune) => immune ? Math.Max(1, raw / 100) : raw; // Exact -99% less vs matching lane.

        switch (tower.Id)
        {
            case "ChillingTower1":
            case "ChillingTower2":
            case "ChillingTower3":
            {
                int tier = tower.Id[^1] - '0';
                // The tower's chill starts at 30/50/75% and its ring anoint scales that magnitude.
                var (maxTargets, durationSeconds) = ChillingBeamTiers[empower, tier - 1];
                int baseChill = tier switch { 1 => 30, 2 => 50, _ => 75 };
                int chillPct = Math.Clamp((int)Math.Round(baseChill * (1.0 + ringStats.GetValueOrDefault(Stat.BlightChillingTowerChillEffectPlusPct) / 100.0),
                    MidpointRounding.AwayFromZero), 0, 100);
                double chillDur = durationSeconds * Math.Max(0.25, 1.0 + ringStats.GetValueOrDefault(Stat.BlightChillingTowerDurationPlusPct) / 100.0);
                int freezeMs = ringStats.GetValueOrDefault(Stat.BlightChillingTowerFreezeForMs);
                for (int i = 0; i < Math.Min(maxTargets, inRange.Count); i++)
                {
                    var t = inRange[i];
                    await BlightTowerVisuals.Chill(player, d, spot, t.Id, t.Pos, now);
                    await HitBlightMonster(player, d, t.Id, t.M, EffectiveHit(damage, t.Immune), DamageType.Cold, now, tower.Name,
                        countsAsHit: false, onContact: t.Immune ? null : _ =>
                        {
                            if (chillPct > 0)
                                t.M.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, chillDur, now,
                                    TowerChillStats, key => t.M.Effects[key], area: 1, stated: chillPct,
                                    rules: default, attachment: null, ownAilment: false);
                            if (freezeMs > 0)
                                t.M.Ailments.Freeze(freezeMs / 1000.0, now, ZeroStats, s => t.M.Effects[s],
                                    area: 1, new() { BypassHitDurationThreshold = true }, ownAilment: false);
                        });
                }
                break;
            }
            case "FreezingTower":
            {
                // Base 2 projectiles. Empowered versions fire a nova, and contact has a 100% chance to freeze.
                int projectiles = 2 + empower + ringStats.GetValueOrDefault(Stat.BlightFreezeboltTowerProjectilesPlus);
                bool nova = empower >= 1;
                int brittleChance = ringStats.GetValueOrDefault(Stat.BlightFreezeboltTowerChanceToBrittlePct);
                int maxHits = Math.Max(4, projectiles * 2);
                int hits = 0;
                var primary = inRange[0];
                double dx = primary.Pos.X - spot.X, dy = primary.Pos.Y - spot.Y;
                double len = Math.Max(1e-6, Math.Sqrt(dx * dx + dy * dy));
                double ux = dx / len, uy = dy / len;
                foreach (var t in inRange)
                {
                    if (!nova && t.Id != primary.Id)
                    {
                        double rx = t.Pos.X - spot.X, ry = t.Pos.Y - spot.Y;
                        double proj = rx * ux + ry * uy;
                        double perp = Math.Abs(rx * uy - ry * ux);
                        if (proj < 0 || perp > 10.0) continue;
                    }
                    if (hits < projectiles) await BlightTowerVisuals.Shot(player, d, spot, t.Pos, fire: false, now);
                    await HitBlightMonster(player, d, t.Id, t.M, EffectiveHit(damage, t.Immune), DamageType.Cold, now, tower.Name,
                        onContact: t.Immune ? null : taken =>
                        {
                            t.M.Ailments.Inflict(taken, critical: false, AilmentThresholdOf(t.M), now,
                                key => key == Stat.ChanceToFreezePct ? 100 : 0, key => t.M.Effects[key], rng);
                            if (brittleChance > 0 && rng.Next(100) < brittleChance)
                                ApplyTimedControl(d, t.Id, t.M, BrittleStatsKey, now + 4.0, BrittleDebuffStats);
                        });
                    if (++hits >= maxHits) break;
                }
                break;
            }
            case "ShockingTower1":
            case "ShockingTower2":
            case "ShockingTower3":
            {
                int tier = tower.Id[^1] - '0';
                int shockChance = tier * 10;
                int baseShock = empower > 0 ? 20 + empower * 5 : 15 + tier * 5;
                int shockEffect = (tier * 10) + empower * 10 + ringStats.GetValueOrDefault(Stat.BlightShocknovaTowerShockEffectPlusPct);
                int shockPct = Math.Clamp((int)Math.Round(baseShock * (1.0 + shockEffect / 100.0)), 1, 50);
                int repeats = 1 + ringStats.GetValueOrDefault(Stat.BlightShocknovaTowerShockAdditionalRepeats);
                int areaPerRepeat = ringStats.GetValueOrDefault(Stat.BlightShocknovaTowerShockRepeatsWithAreaEffectPlusPct);
                if (repeats > 1 && areaPerRepeat > 0)
                {
                    double lastRadius = effectiveRadius * SkillArea.RadiusMultiplier((repeats - 1) * areaPerRepeat);
                    foreach (var enemy in allLiving)
                    {
                        if (enemy.M.Dead || enemy.M.Life == 0) continue;
                        double dist = Dist(spot.X, spot.Y, enemy.Pos.X, enemy.Pos.Y);
                        if (dist <= effectiveRadius || dist > lastRadius) continue;
                        bool immune = IsImmune(d, enemy.Lane, enemy.M, TowerFamily.Lightning) && !bypasses;
                        inRange.Add((enemy.Id, enemy.Lane, enemy.M, enemy.Pos, dist, immune));
                    }
                }
                await BlightTowerVisuals.Instant(player, spot, empower, (spot.X, spot.Y));
                for (int r = 0; r < repeats; r++)
                {
                    double radius = effectiveRadius * SkillArea.RadiusMultiplier(r * areaPerRepeat);
                    foreach (var t in inRange)
                    {
                        if (t.Dist > radius || t.M.Dead || t.M.Life == 0) continue;
                        if (!t.Immune && rng.Next(100) < shockChance)
                            ApplyTowerAilment(t.M, MonsterElementalAilments.Kind.Shock, 4.0, shockPct, now);
                        await HitBlightMonster(player, d, t.Id, t.M, EffectiveHit(damage, t.Immune), DamageType.Lightning, now, tower.Name);
                    }
                }
                int groundBase = empower switch { 1 => 25, 2 => 30, >= 3 => 35, _ => 15 };
                int groundShockEffect = (empower switch { 1 => 20, 2 => 30, >= 3 => 40, _ => 0 })
                    + ringStats.GetValueOrDefault(Stat.BlightShocknovaTowerShockEffectPlusPct);
                await PlaceShockGrounds(player, d, spot, effectiveRadius, now, bypasses, groundBase, groundShockEffect);
                await StepShockGrounds(player, d, allLiving, now);
                break;
            }
            case "ArcingTower":
            {
                // Exact 3.29.3c chains: 6/8/10/12 (empower 0..3) + ring extra chains, repeats, 10% shock + optional Sap anoint.
                int chains = 6 + empower * 2 + ringStats.GetValueOrDefault(Stat.BlightArcTowerAdditionalChains);
                int repeats = 1 + ringStats.GetValueOrDefault(Stat.BlightArcTowerAdditionalRepeats);
                int sapChance = ringStats.GetValueOrDefault(Stat.BlightArcTowerChanceToSapPct);
                int shockPct = Math.Min(50, 20 + empower * 5);
                for (int rep = 0; rep < repeats; rep++)
                {
                    var hitIds = new HashSet<uint>();
                    var current = inRange[0];
                    var from = (spot.Id, At: (spot.X, spot.Y));
                    for (int chain = 0; chain <= chains; chain++)
                    {
                        if (current.M.Dead || current.M.Life == 0) break;
                        hitIds.Add(current.Id);
                        if (rep == 0)
                            await BlightTowerVisuals.Arc(player, d, spot, from.Id, from.At, current.Id, current.Pos,
                                now);
                        from = (current.Id, current.Pos);
                        if (!current.Immune)
                        {
                            if (rng.Next(100) < 10)
                                ApplyTowerAilment(current.M, MonsterElementalAilments.Kind.Shock, 3.5, shockPct, now);
                            if (sapChance > 0 && rng.Next(100) < sapChance)
                                ApplyTimedControl(d, current.Id, current.M, SapStatsKey, now + 4.0, SapDebuffStats);
                        }
                        await HitBlightMonster(player, d, current.Id, current.M, EffectiveHit(damage, current.Immune), DamageType.Lightning, now, tower.Name);
                        (uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos, double Dist, bool Immune)? next = null;
                        double bestChain = 28.0;
                        foreach (var cand in allLiving)
                        {
                            if (hitIds.Contains(cand.Id) || cand.M.Dead || cand.M.Life == 0) continue;
                            double cd = Dist(current.Pos.X, current.Pos.Y, cand.Pos.X, cand.Pos.Y);
                            if (cd <= bestChain)
                            {
                                bestChain = cd;
                                bool imm = IsImmune(d, cand.Lane, cand.M, TowerFamily.Lightning) && !bypasses;
                                next = (cand.Id, cand.Lane, cand.M, cand.Pos, cd, imm);
                            }
                        }
                        if (next is null) break;
                        current = next.Value;
                    }
                }
                break;
            }
            case "FlameTower1":
            case "FlameTower2":
            case "FlameTower3":
            {
                int tier = tower.Id[^1] - '0';
                int projectiles = (tier switch { 1 => 1, 2 => 3, _ => 5 })
                    + ringStats.GetValueOrDefault(Stat.BlightFireballTowerAdditionalProjectilesPlus)
                    + ringStats.GetValueOrDefault(Stat.BlightTowerFireballAdditionalProjectile);
                bool nova = ringStats.GetValueOrDefault(Stat.BlightFireballTowerProjectilesNova) > 0;
                double splashRadius = 12.0 * (1.0 + empower * 0.20);
                int volleyTargets = Math.Min(nova ? projectiles * 2 : projectiles, inRange.Count);
                for (int i = 0; i < volleyTargets; i++)
                {
                    var center = inRange[i];
                    await BlightTowerVisuals.Shot(player, d, spot, center.Pos, fire: true, now);
                    foreach (var enemy in allLiving)
                    {
                        if (enemy.M.Dead || enemy.M.Life == 0) continue;
                        if (Dist(center.Pos.X, center.Pos.Y, enemy.Pos.X, enemy.Pos.Y) <= splashRadius)
                        {
                            bool imm = IsImmune(d, enemy.Lane, enemy.M, TowerFamily.Fire) && !bypasses;
                            await HitBlightMonster(player, d, enemy.Id, enemy.M, EffectiveHit(damage, imm), DamageType.Fire, now, tower.Name);
                        }
                    }
                }
                break;
            }
            case "FlamethrowerTower":
            {
                int scorchChance = ringStats.GetValueOrDefault(Stat.BlightFlamethrowerTowerChanceToScorchPct);
                await BlightTowerVisuals.Flames(player, d, spot, inRange[0].Pos, now);
                for (int i = 0; i < Math.Min(5, inRange.Count); i++)
                {
                    var t = inRange[i];
                    if (!t.Immune && scorchChance > 0 && rng.Next(100) < scorchChance)
                        ApplyTimedControl(d, t.Id, t.M, ScorchStatsKey, now + 4.0, ScorchDebuffStats);
                    await HitBlightMonster(player, d, t.Id, t.M, EffectiveHit(damage, t.Immune), DamageType.Fire, now, tower.Name);
                }
                break;
            }
            case "MeteorTower":
            {
                // Exact 3.29.3c Meteor: +200/300/400/500% AoE scaling, optional +1 meteor, always-stun, & Burning Ground (damages fire-immune!).
                int meteors = 1 + ringStats.GetValueOrDefault(Stat.BlightMeteorTowerAdditionalMeteorPlus);
                bool alwaysStun = ringStats.GetValueOrDefault(Stat.BlightMeteorTowerAlwaysStun) > 0;
                int burningMs = ringStats.GetValueOrDefault(Stat.BlightMeteorTowerCreatesBurningGroundMs);
                double radius = 18.0 * (1.0 + empower * 0.25);
                var meteor = SkillDamage(SkillsFor(player), tower.Id, d.Level);
                int dps = meteor is { OverTime: > 0 }
                    ? Math.Max(1, (int)Math.Round(meteor.OverTime * damageScale))
                    : Math.Max(1, damage / 3);
                lock (d)
                    for (int index = 0; index < meteors; index++)
                    {
                        var centre = inRange[index % inRange.Count].Pos;
                        d.Meteors.Add(new(spot, centre, now + MeteorSeconds, radius, damage, bypasses, alwaysStun, dps,
                            burningMs, tower.Name));
                    }
                for (int index = 0; index < Math.Min(meteors, inRange.Count); index++)
                    await BlightTowerVisuals.Fall(player, d, spot, inRange[index].Pos, radius, now);
                break;
            }
            default:
                await HitBlightMonster(player, d, inRange[0].Id, inRange[0].M, EffectiveHit(damage, inRange[0].Immune), DamageType.Physical, now, tower.Name);
                break;
        }
    }

    static async Task StepMeteors(Player player, Defence d,
        List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living, double now)
    {
        TowerMeteor[] landed;
        lock (d)
        {
            if (d.Meteors.Count == 0) return;
            landed = d.Meteors.Where(meteor => meteor.Due <= now).ToArray();
            d.Meteors.RemoveAll(meteor => meteor.Due <= now);
        }
        var shown = new HashSet<(int X, int Y)>();
        foreach (var meteor in landed)
        {
            // Two on one target land as one.
            if (shown.Add(meteor.At)) await BlightTowerVisuals.Land(player, d, meteor, now);
            foreach (var enemy in living)
            {
                if (enemy.M.Dead || enemy.M.Life == 0 || Dist(meteor.At.X, meteor.At.Y, enemy.Pos.X, enemy.Pos.Y) > meteor.Radius) continue;
                bool immune = IsImmune(d, enemy.Lane, enemy.M, TowerFamily.Fire) && !meteor.BypassesImmunity;
                if (!immune && meteor.AlwaysStuns && !enemy.M.CannotBeStunned && !enemy.M.Effects.CannotBeStunned)
                    ApplyTimedControl(d, enemy.Id, enemy.M, StunStatsKey, now + 1.0, ImmobilizedStats);
                int damage = immune ? Math.Max(1, meteor.Damage / 100) : meteor.Damage;
                await HitBlightMonster(player, d, enemy.Id, enemy.M, damage, DamageType.Fire, now, meteor.TowerName);
            }
            if (meteor.BurningMs > 0)
                lock (d)
                    d.BurningGrounds.Add(new(meteor.At.X, meteor.At.Y, now + meteor.BurningMs / 1000.0,
                        meteor.BurningDps, now + 0.5));
        }
    }

    static async Task HitBlightMonster(Player player, Defence d, uint id, SpawnedMonster m, int damage, DamageType damageType,
        double now, string source, bool countsAsHit = true, Action<DamagePacket>? onContact = null)
    {
        if (m.Dead || m.Life == 0 || damage <= 0) return;
        // Mitigate through the monster's matching resistance and increased damage taken (Scorch, Smothering, Shock, Malediction, Stone Gaze, Glacial Cage).
        var (mitigated, _, taken) = MonsterHitDamage(m, DamagePacket.Of(damageType, damage, damage), critical: false, attack: false, now, default);
        if (mitigated <= 0) return;
        await HitMonsterFromSource(player, id, m, mitigated, source, playerSource: false, log: false,
            accepted: onContact is null && !(countsAsHit && m.TemporaryStats.ContainsKey(PetrifiedStatsKey)) ? null : () =>
            {
                if (m.Invulnerable || m.EntranceGrace) return;
                if (countsAsHit) RecordPetrifyHit(d, id, m, now);
                onContact?.Invoke(taken);
            });
    }

    internal static bool RecordPetrifyHit(Defence d, uint id, SpawnedMonster monster, double now)
    {
        lock (d)
        {
            var key = (id, PetrifiedStatsKey);
            if (!d.PetrifyHitsLeft.TryGetValue(id, out int left) || now >= d.TimedControls.GetValueOrDefault(key)) return false;
            if (left > 1)
                d.PetrifyHitsLeft[id] = left - 1;
            else
            {
                d.PetrifyHitsLeft.Remove(id);
                d.TimedControls.Remove(key);
                monster.RemoveTemporaryStats(PetrifiedStatsKey);
            }
            return true;
        }
    }

    static async Task PlaceShockGrounds(Player player, Defence d, Spot tower, double range, double now, bool bypasses,
        int baseMagnitude, int shockEffectPct)
    {
        if (player.Instance is not { } instance) return;
        const int patchCount = 5;
        double phase = AreaRng(player).NextDouble() * Math.Tau;
        Func<uint, int> attacker = shockEffectPct == 0
            ? ZeroStats
            : key => key == Stat.VirtualShockEffectPlusPct ? shockEffectPct : 0;
        for (int i = 0; i < patchCount; i++)
        {
            double angle = phase + i * Math.Tau / patchCount;
            var at = player.Layout.Near((tower.X + (int)Math.Round(range * .65 * Math.Cos(angle)),
                tower.Y + (int)Math.Round(range * .65 * Math.Sin(angle))));
            uint id = instance.World.TakeObjectId();
            lock (d) d.ShockGrounds.Add(new(id, at, now + ShockGroundSeconds, bypasses, baseMagnitude, attacker));
            var visual = new GroundEffectObject(at.X, at.Y, ShockGroundRow, ShockGroundArt, (float)ShockGroundSeconds)
            {
                Team = 0,
                Scale = 2,
            };
            await BlightEncounter.Shared(player, member => SendWorldCreate(member, id,
                () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), visual.Blob()),
                "Blight Shock Nova creates shocked ground", wake: true, awaitBirth: false));
        }
    }

    static async Task StepShockGrounds(Player player, Defence d,
        IReadOnlyList<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living, double now,
        Action? ensureIndexed = null)
    {
        lock (d)
            if (d.ShockGrounds.Count == 0) return;
        if (living.Count > 0) ensureIndexed?.Invoke();
        List<uint> expired = [];
        using (ProjectileMutation(player))
        {
            lock (d)
            {
                int searchRadius = (int)Math.Ceiling(ShockGroundRadius);
                for (int i = d.ShockGrounds.Count - 1; i >= 0; i--)
                {
                    var patch = d.ShockGrounds[i];
                    bool active = now < patch.Until;
                    var covered = new HashSet<uint>();
                    if (active && living.Count > 0)
                    {
                        if (ensureIndexed is not null)
                        {
                            d.NearbyTargets.Clear();
                            d.TowerTargets.Near(patch.Position, searchRadius, d.NearbyTargets);
                            for (int j = 0; j < d.NearbyTargets.Count; j++)
                            {
                                var enemy = living[(int)d.NearbyTargets[j].Value];
                                if (!enemy.M.Dead && !enemy.M.Invulnerable && !enemy.M.EntranceGrace && enemy.M.Life > 0
                                    && (patch.AffectsLightning || !IsImmune(d, enemy.Lane, enemy.M, TowerFamily.Lightning))
                                    && Dist(patch.Position.X, patch.Position.Y, enemy.Pos.X, enemy.Pos.Y) <= ShockGroundRadius
                                    && enemy.M.Ailments.KeepGroundAura(MonsterElementalAilments.Kind.Shock, patch.Id,
                                        patch.Until, now, patch.Attacker, key => enemy.M.Effects[key], patch.Id, default, patch.BaseMagnitude))
                                    covered.Add(enemy.Id);
                            }
                        }
                        else
                        {
                            foreach (var enemy in living)
                                if (!enemy.M.Dead && !enemy.M.Invulnerable && !enemy.M.EntranceGrace && enemy.M.Life > 0
                                    && (patch.AffectsLightning || !IsImmune(d, enemy.Lane, enemy.M, TowerFamily.Lightning))
                                    && Dist(patch.Position.X, patch.Position.Y, enemy.Pos.X, enemy.Pos.Y) <= ShockGroundRadius
                                    && enemy.M.Ailments.KeepGroundAura(MonsterElementalAilments.Kind.Shock, patch.Id,
                                        patch.Until, now, patch.Attacker, key => enemy.M.Effects[key], patch.Id, default, patch.BaseMagnitude))
                                    covered.Add(enemy.Id);
                        }
                    }
                    foreach (uint id in patch.Targets)
                        if (!covered.Contains(id) && player.Area.Monsters.TryGetValue(id, out var previous))
                            previous.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, patch.Id, now);
                    if (!active)
                    {
                        expired.Add(patch.Id);
                        d.ShockGrounds.RemoveAt(i);
                    }
                    else
                    {
                        patch.Targets.Clear();
                        patch.Targets.UnionWith(covered);
                    }
                }
            }
        }
        foreach (uint id in expired)
            await BlightEncounter.Shared(player, member => SendWorldRemoval(member, id, "Blight Shock Nova ground expired"));
    }

    static void StepPendingPetrifications(Defence d, Player player, double now)
    {
        lock (d)
        {
            List<uint>? completed = null;
            foreach (var (id, pending) in d.PendingPetrifications)
            {
                bool alive = player.Area.Monsters.TryGetValue(id, out var monster)
                    && !monster.Dead && monster.Life > 0 && !d.Resolved.Contains(id);
                if (alive && now < pending.StartsAt) continue;
                (completed ??= []).Add(id);
                if (monster is null) continue;
                monster.RemoveTemporaryStats(StoneGazeSlowStatsKey);
                double until = pending.StartsAt + pending.Duration;
                if (!alive || now >= until || monster.CannotBeStunned || monster.Effects.CannotBeStunned) continue;
                ApplyTimedControl(d, id, monster, PetrifiedStatsKey, until, pending.Stats);
                d.PetrifyHitsLeft[id] = pending.HitsToBreak;
            }
            if (completed is null) return;
            foreach (uint id in completed) d.PendingPetrifications.Remove(id);
        }
    }

    static void StartLightningStorm(Defence d, Spot spot, (int X, int Y) centre, double radius, int damage, int empower, bool bypasses,
        IReadOnlyDictionary<uint, int> ringStats, double now)
    {
        // GrantedEffects 1505–1508 and GrantedEffectStatSets 1516–1519: cast, then a 13-second storm.
        double castTime = 3.0 / Math.Max(0.25, 1.0 + EmpoweringCastSpeedPct(empower, ringStats) / 100.0);
        double interval = (0.200 - 0.030 * empower)
            * Math.Max(0.01, 1.0 + ringStats.GetValueOrDefault(Stat.BlightLightningstormTowerDelayPlusPct) / 100.0);
        // GrantedEffectStatSets[1520]: each triggered explosion has a base radius of 10 grid units.
        int impactArea = ringStats.GetValueOrDefault(Stat.BlightLightningstormTowerAreaOfEffectPlusPct);
        double impactRadius = 10 * SkillArea.RadiusMultiplier(impactArea);
        lock (d)
        {
            ushort impact = spot.TriggeredSkillIds.Length > empower ? spot.TriggeredSkillIds[empower] : (ushort)0;
            d.LightningStorms.Add(new(spot.Id, impact, centre.X, centre.Y, radius, impactRadius, now + castTime + 13.0, interval,
                now + castTime + interval, damage, 3 + empower, 20 + empower * 5, bypasses));
        }
    }

    static async Task StepLightningStorms(Player player, Defence d,
        List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living, double now,
        Func<Player, uint, Func<byte[]>, string, Task> update, Action ensureIndexed)
    {
        List<(LightningStormZone Storm, int Strikes)>? due = null;
        lock (d)
        {
            for (int i = d.LightningStorms.Count - 1; i >= 0; i--)
            {
                var storm = d.LightningStorms[i];
                if (now >= storm.Until) { d.LightningStorms.RemoveAt(i); continue; }
                if (now < storm.NextStrike) continue;
                int strikes = (int)Math.Floor((now - storm.NextStrike) / storm.Interval) + 1;
                d.LightningStorms[i] = storm with { NextStrike = storm.NextStrike + strikes * storm.Interval };
                (due ??= []).Add((storm, strikes));
            }
        }
        if (due is null || living.Count == 0) return;
        ensureIndexed();
        var targets = new List<((uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos) Enemy, double Distance)>();
        var centres = new List<(int X, int Y)>();
        foreach (var (storm, strikes) in due)
        {
            targets.Clear();
            d.NearbyTargets.Clear();
            double totalRadius = storm.Radius + storm.ImpactRadius;
            d.TowerTargets.Near((storm.X, storm.Y), (int)Math.Ceiling(totalRadius), d.NearbyTargets);
            for (int j = 0; j < d.NearbyTargets.Count; j++)
            {
                var enemy = living[(int)d.NearbyTargets[j].Value];
                double dist = Dist(storm.X, storm.Y, enemy.Pos.X, enemy.Pos.Y);
                if (dist <= totalRadius) targets.Add((enemy, dist));
            }
            if (targets.Count == 0) continue;
            targets.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Enemy.Id.CompareTo(b.Enemy.Id));
            for (int strike = 0; strike < strikes; strike++)
            {
                centres.Clear();
                foreach (var (enemy, distance) in targets)
                {
                    if (centres.Count == storm.TargetCount || distance > storm.Radius) break;
                    if (enemy.M.Dead || enemy.M.Life == 0) continue;
                    centres.Add(enemy.Pos);
                }
                foreach (var centre in centres)
                {
                    await BlightTowerVisuals.Strike(player, d, storm.Tower, centre, now);
                    if (storm.ImpactSkill != 0)
                        await update(player, storm.Tower,
                            () => InstanceProtocol.InstantAction(storm.Tower, storm.ImpactSkill, centre.X, centre.Y, triggered: true),
                            $"Blight Lightning Storm strike at ({centre.X}, {centre.Y})");
                    foreach (var (enemy, _) in targets)
                    {
                        if (enemy.M.Dead || enemy.M.Life == 0 || Dist(centre.X, centre.Y, enemy.Pos.X, enemy.Pos.Y) > storm.ImpactRadius) continue;
                        bool immune = !storm.BypassesImmunity && IsImmune(d, enemy.Lane, enemy.M, TowerFamily.Lightning);
                        if (!immune) ApplyTowerAilment(enemy.M, MonsterElementalAilments.Kind.Shock, 3.0, storm.Shock, now);
                        int damage = immune ? Math.Max(1, storm.Damage / 100) : storm.Damage;
                        await HitBlightMonster(player, d, enemy.Id, enemy.M, damage, DamageType.Lightning, now, "Lightning Storm Tower");
                    }
                }
            }
        }
    }

    static async Task StepBurningGrounds(Player player, Defence d,
        List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living, double now, Action ensureIndexed)
    {
        List<(int X, int Y, int Dps)>? active = null;
        lock (d)
        {
            for (int i = d.BurningGrounds.Count - 1; i >= 0; i--)
            {
                var bg = d.BurningGrounds[i];
                if (now >= bg.Until) { d.BurningGrounds.RemoveAt(i); continue; }
                if (now >= bg.NextTick)
                {
                    d.BurningGrounds[i] = bg with { NextTick = now + 0.5 };
                    (active ??= []).Add((bg.X, bg.Y, Math.Max(1, bg.Dps / 2)));
                }
            }
        }
        if (active is null || living.Count == 0) return;
        ensureIndexed();
        var hits = new List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)>();
        foreach (var (gx, gy, tickDmg) in active)
        {
            hits.Clear();
            try
            {
                d.NearbyTargets.Clear();
                d.TowerTargets.Near((gx, gy), 18, d.NearbyTargets);
                d.NearbyTargets.Sort();
                for (int j = 0; j < d.NearbyTargets.Count; j++)
                {
                    var enemy = living[(int)d.NearbyTargets[j].Value];
                    if (enemy.M.Dead || enemy.M.Life == 0) continue;
                    if (Dist(gx, gy, enemy.Pos.X, enemy.Pos.Y) <= 18.0)
                        hits.Add(enemy);
                }
            }
            finally
            {
                d.NearbyTargets.Clear();
            }
            for (int j = 0; j < hits.Count; j++)
            {
                var enemy = hits[j];
                if (enemy.M.Dead || enemy.M.Life == 0) continue;
                // Burning Ground is Fire DoT (bypasses Fire-lane tower immunity and does not break Stone Gaze petrification!).
                await HitBlightMonster(player, d, enemy.Id, enemy.M, tickDmg, DamageType.Fire, now, "Meteor Burning Ground", countsAsHit: false);
            }
        }
    }

    static async Task SendTowerCast(Player player, Defence d, Spot spot, int empower, int targetX, int targetY,
        Func<Player, uint, Func<byte[]>, string, Task> update)
    {
        int tier = Math.Clamp(empower, 0, 3);
        ushort primarySkillId, triggeredSkillId = 0, seq;
        lock (d)
        {
            if (spot.EmptyActionSkillId != 0 && spot.TriggeredSkillIds.Length > tier && spot.TriggeredSkillIds[tier] != 0)
            {
                // EmptyAction* towers (Fireball Mk I..III, Freezebolt): start parent clip (0x01cd) and trigger exact _buff0..3 child projectile (0x01ce, triggered: true).
                primarySkillId = spot.EmptyActionSkillId;
                triggeredSkillId = spot.TriggeredSkillIds[tier];
            }
            else
            {
                primarySkillId = spot.SkillIds.Length > tier ? spot.SkillIds[tier]
                    : spot.SkillIds.Length > 0 ? spot.SkillIds[0] : (ushort)0;
            }
            if (primarySkillId == 0) return;
            seq = spot.ActionSeq++;
            if (seq == 0 || seq == 0xffff) seq = spot.ActionSeq = 1;
        }
        await update(player, spot.Id,
            () => InstanceProtocol.ActionStarted(spot.Id, spot.X, spot.Y, targetX, targetY, primarySkillId, seq, 0x0400),
            $"Blight tower 0x{spot.Id:x} cast skill 0x{primarySkillId:x4} (empower {tier})");
        if (triggeredSkillId != 0)
            await update(player, spot.Id,
                () => InstanceProtocol.InstantAction(spot.Id, triggeredSkillId, targetX, targetY, triggered: true),
                $"0x01ce Blight tower 0x{spot.Id:x} triggered skill 0x{triggeredSkillId:x4} (empower {tier})");
    }

    static void ApplyTowerAilment(SpawnedMonster m, MonsterElementalAilments.Kind kind, double seconds, int magnitude, double now) =>
        m.Ailments.WithoutDamage(kind, seconds, now, ZeroStats, s => m.Effects[s], area: 1, stated: magnitude,
            rules: default, attachment: null, ownAilment: false);

    static async Task StepMinionTower(Player player, Defence d, Spot spot, BlightTables.Tower tower,
        string minionVarietyId, int baseCount, int empower, IReadOnlyDictionary<uint, int> ringStats,
        double moreDamageFactor, double now,
        Func<Player, uint, Func<byte[]>, string, Task> update)
    {
        bool isScout = tower.Id == "FlyingMinionTower";
        bool isSentinel = tower.Id == "TankyMinionTower";
        int sentinelLeech = isSentinel ? ringStats.GetValueOrDefault(Stat.BlightSentinelTowerMinionsLifeLeechPct) : 0;
        IReadOnlyDictionary<uint, int>? sentinelLeechStats = null;
        IReadOnlyDictionary<uint, int> LeechStats() => sentinelLeechStats ??= new Dictionary<uint, int>
        {
            [Stat.LifeLeechFromAnyDamagePermyriad] = sentinelLeech,
        };
        bool grantsMalediction = isScout && ringStats.GetValueOrDefault(Stat.BlightScoutTowerMinionsInflictMalediction) > 0;
        int extraCount = isScout ? ringStats.GetValueOrDefault(Stat.BlightScoutTowerAdditionalMinionsPlus)
            : isSentinel ? 0
            : empower + ringStats.GetValueOrDefault(Stat.BlightSummoningTowerMinionsSummonedPlus);
        int count = Math.Max(1, baseCount + extraCount);
        var engagement = (At: (spot.X, spot.Y), Radius: EffectiveRadius(tower, empower, ringStats));

        await BlightTowerVisuals.MinionShots(player, d, spot, isScout, isSentinel, now);
        bool needSpawn = false;
        lock (d)
        {
            for (int i = spot.Minions.Count - 1; i >= 0; i--)
            {
                uint mid = spot.Minions[i];
                if (!player.Area.Monsters.TryGetValue(mid, out var mm) || mm.Dead || mm.Life == 0)
                {
                    spot.Minions.RemoveAt(i);
                    d.MinionShots.Remove(mid);
                }
                else
                {
                    mm.AlliedCombatAnchor = engagement;
                    mm.EncounterObject = d.Pump;
                    if (isScout && grantsMalediction != mm.TemporaryStats.ContainsKey(ScoutMaledictionStatsKey))
                    {
                        if (grantsMalediction) mm.SetTemporaryStats(ScoutMaledictionStatsKey, ScoutMaledictionStats);
                        else mm.RemoveTemporaryStats(ScoutMaledictionStatsKey);
                    }
                    if (isSentinel)
                    {
                        int currentLeech = mm.TemporaryStats.GetValueOrDefault(SentinelLeechStatsKey)
                            ?.GetValueOrDefault(Stat.LifeLeechFromAnyDamagePermyriad) ?? 0;
                        if (sentinelLeech != currentLeech)
                        {
                            if (sentinelLeech > 0) mm.SetTemporaryStats(SentinelLeechStatsKey, LeechStats());
                            else mm.RemoveTemporaryStats(SentinelLeechStatsKey);
                        }
                    }
                }
            }
            // "Can only summon Minions when previous Minions are dead."
            if (spot.Minions.Count == 0 && now >= spot.NextFire)
            {
                spot.NextFire = now + BaseInterval(tower.Id, empower, ringStats);
                needSpawn = true;
            }
        }

        if (!needSpawn) return;
        if (Monsters.Find(minionVarietyId) is not { Supported: true } variety) return;

        await SendTowerCast(player, d, spot, empower, spot.X, spot.Y, update);

        // Empower + Ring Anoint minion life/MS/damage scaling + Cassia's Pride (+300% more).
        int lifePct = isSentinel ? empower * 40 + ringStats.GetValueOrDefault(Stat.BlightSentinelTowerMinionLifePlusPct)
            : isScout ? ringStats.GetValueOrDefault(Stat.BlightScoutTowerMinionLifePlusPct)
            : empower * 20 + ringStats.GetValueOrDefault(Stat.BlightSummoningTowerMinionLifePlusPct);
        int msPct = (isSentinel || isScout ? (empower > 0 ? 10 + empower * 10 : 0) : empower * 10)
            + (isSentinel ? ringStats.GetValueOrDefault(Stat.BlightSentinelTowerMinionMovementSpeedPlusPct)
                : isScout ? ringStats.GetValueOrDefault(Stat.BlightScoutTowerMinionMovementSpeedPlusPct)
                : ringStats.GetValueOrDefault(Stat.BlightSummoningTowerMinionMovementSpeedPlusPct));
        int dmgPct = EmpoweringDamagePct(empower, ringStats)
            + (isSentinel ? ringStats.GetValueOrDefault(Stat.BlightSentinelTowerMinionDamagePlusPct)
                : isScout ? ringStats.GetValueOrDefault(Stat.BlightScoutTowerMinionDamagePlusPct)
                : ringStats.GetValueOrDefault(Stat.BlightSummoningTowerMinionDamagePlusPct));

        uint baseLife = (uint)Math.Max(1, Monsters.BaseLife(variety, d.Level) ?? 100);
        uint scaledLife = (uint)Math.Clamp(Math.Round(baseLife * Math.Max(0.25, 1.0 + lifePct / 100.0)), 1, int.MaxValue);
        var minionTempStats = new Dictionary<uint, int>();
        if (msPct != 0) minionTempStats[Stat.BaseMovementVelocityPlusPct] = msPct;
        if (dmgPct != 0) minionTempStats[Stat.DamagePlusPct] = dmgPct;
        if (isScout && empower > 0) minionTempStats[Stat.BaseCastSpeedPlusPct] = EmpoweringCastSpeedPct(empower, ringStats);

        // BlightTowerSummonedHelicopter (Scout Tower minion) defaults to visible=0 (DisableRendering in .ot); set visible=1
        // so Scout minions render cleanly both on current main and alongside PR #1618 S5 MonsterStates.DefaultVisibleStates.
        Func<MonsterObject, MonsterObject>? minionShape = variety.StateMachine?.IndexOf("visible") >= 0
            ? m => m with { StateMachine = m.StateMachine?.Set("visible", 1) }
            : null;
        var spawned = new List<uint>(count);
        var cells = new List<(int X, int Y)>(count);
        for (int k = 0; k < count; k++)
        {
            double angle = k * (Math.Tau / Math.Max(1, count));
            var cell = player.Layout.Near((spot.X + (int)Math.Round(Math.Cos(angle) * 4), spot.Y + (int)Math.Round(Math.Sin(angle) * 4)));
            uint id = await SpawnMonster(player, variety, d.Level, MonsterRarity.Normal, cell.X, cell.Y,
                friendly: true, log: false, alone: false, instanceOwned: true, ownedMaximumLife: scaledLife,
                shape: minionShape,
                owned: (_, m) =>
                {
                    m.AlliedFighter = true;
                    m.AlliedCombatAnchor = engagement;
                    // Towers fight only the Blight's monsters.
                    m.EncounterObject = d.Pump;
                    m.Aggro = true;
                    m.NoRewards = true;
                    m.BlightTowerDamageMore = moreDamageFactor;
                    if (minionTempStats.Count > 0) m.SetTemporaryStats("blight_tower_minion", minionTempStats);
                    if (grantsMalediction) m.SetTemporaryStats(ScoutMaledictionStatsKey, ScoutMaledictionStats);
                    if (sentinelLeech > 0) m.SetTemporaryStats(SentinelLeechStatsKey, LeechStats());
                });
            if (id == 0) continue;
            spawned.Add(id);
            cells.Add(cell);
        }
        if (spawned.Count == 0) return;
        await BlightTowerVisuals.Summon(player, d, spot, tower.Id, cells, now);
        bool active;
        lock (d)
        {
            active = d.Phase is Phase.Building or Phase.Running && d.Spots.ContainsKey(spot.Id);
            if (active) spot.Minions.AddRange(spawned);
        }
        if (!active)
        {
            foreach (uint mid in spawned)
                if (player.Area.Monsters.TryGetValue(mid, out var mm))
                    await RemoveAlliedMinion(player, mid, mm);
        }
    }

    /// <summary>Removes all living summoned minions owned by a tower spot (called on tower upgrade or defence end).</summary>
    public static async Task DismissSpotMinions(Player player, Defence d, Spot spot)
    {
        List<uint> ids;
        lock (d)
        {
            if (spot.Minions.Count == 0) return;
            ids = [.. spot.Minions];
            spot.Minions.Clear();
            foreach (uint id in ids) d.MinionShots.Remove(id);
        }
        foreach (uint mid in ids)
            if (player.Area.Monsters.TryGetValue(mid, out var mm))
                await RemoveAlliedMinion(player, mid, mm);
    }

    /// <summary>Cleans up all minions, player Imbuing buffs, burning grounds, and enemy tower debuffs when a defence ends.</summary>
    public static async Task CleanupDefence(Player player, Defence d, Func<Player, IReadOnlyList<Player>> membersOf)
    {
        List<Spot> spots;
        List<uint> monsterIds;
        lock (d)
        {
            spots = [.. d.Spots.Values];
            foreach (var spot in spots) spot.Seismic = null;
            monsterIds = [.. d.Monsters.Keys];
            d.TimedControls.Clear();
            d.PetrifyHitsLeft.Clear();
            d.PendingPetrifications.Clear();
            d.LightningStorms.Clear();
            d.BurningGrounds.Clear();
            d.Meteors.Clear();
            d.SeismicBursts.Clear();
            d.MinionShots.Clear();
            d.Viewers = [];
            d.InvigoratedBuffInstances.Clear();
        }
        var members = membersOf(player);
        await StepShockGrounds(player, d, [], double.PositiveInfinity);
        await BlightTowerVisuals.Step(player, d, double.PositiveInfinity);
        await BlightTowerVisuals.Rings(player, d, null, 0);
        foreach (var spot in spots) await DismissSpotMinions(player, d, spot);
        foreach (var member in members) await ClearPlayerImbuement(member);
        foreach (uint id in monsterIds)
        {
            if (!player.Area.Monsters.TryGetValue(id, out var m)) continue;
            MonsterZoneAuras.Remove(m);
            m.RemoveTemporaryStats(SmotheringStatsKey);
            m.RemoveTemporaryStats(TemporalStatsKey);
            m.RemoveTemporaryStats(PetrifiedStatsKey);
            m.RemoveTemporaryStats(StoneGazeSlowStatsKey);
            m.RemoveTemporaryStats(GlacialCageStatsKey);
            m.RemoveTemporaryStats(StunStatsKey);
            m.RemoveTemporaryStats(InvigorationStatsKey);
            m.RemoveTemporaryStats(BrittleStatsKey);
            m.RemoveTemporaryStats(SapStatsKey);
            m.RemoveTemporaryStats(ScorchStatsKey);
        }
    }

    static async Task RemoveAlliedMinion(Player player, uint id, SpawnedMonster m)
    {
        using (ProjectileMutation(player))
        {
            if (!player.Area.Monsters.ContainsKey(id)) return;
            m.Dead = true;
            m.Aggro = false;
            m.Life = 0;
            m.ActionGeneration++;
            player.Area.Monsters.Remove(id);
        }
        player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
        await SendWorldRemoval(player, id, $"Blight tower minion 0x{id:x} dismissed");
    }

    static async Task UpdateEmpoweringVisuals(Player player, Defence d, TowerLayout towers,
        Func<Player, uint, Func<byte[]>, string, Task> update)
    {
        foreach (var (spot, tower, _, _) in towers.Finished)
        {
            if (EmpoweringTierOf(tower.Id) > 0) continue;
            int tier = towers.VisualTiers[spot];
            ushort prevInst = 0;
            ushort newInst = 0;
            bool needRemove = false, needAdd = false;
            lock (d)
            {
                if (tier == spot.EmpowerBuffTier) continue;
                if (spot.EmpowerBuffInstance != 0)
                {
                    prevInst = spot.EmpowerBuffInstance;
                    spot.EmpowerBuffInstance = 0;
                    needRemove = true;
                }
                spot.EmpowerBuffTier = tier;
                if (tier > 0)
                {
                    newInst = ++d.NextTowerBuffInstance;
                    if (newInst == 0) newInst = ++d.NextTowerBuffInstance;
                    spot.EmpowerBuffInstance = newInst;
                    needAdd = true;
                }
            }
            if (needRemove)
                await update(player, spot.Id, () => InstanceEntities.RemoveBuff(spot.Id, prevInst), $"0x01c2 remove Empowering aura on tower 0x{spot.Id:x}");
            if (needAdd)
                await update(player, spot.Id, () => InstanceEntities.AddBuff(spot.Id, newInst, EmpoweringBuffRow), $"0x01c1 add Empowering aura (tier {tier}) on tower 0x{spot.Id:x}");
        }
    }

    static async Task UpdatePlayerAuras(Player player, TowerLayout towers,
        IReadOnlyDictionary<uint, int> ringStats,
        IReadOnlyList<Player> members)
    {
        double now = AreaTime(player);
        int imbueEffect = ringStats.GetValueOrDefault(Stat.BlightImbuingTowerBuffEffectPlusPct);
        int imbueExtraDmg = ringStats.GetValueOrDefault(Stat.BlightImbuingTowerGrantDamagePlusPct);
        int imbueExtraCrit = ringStats.GetValueOrDefault(Stat.BlightImbuingTowerGrantCriticalStrikePlusPct);
        bool imbueOnslaught = ringStats.GetValueOrDefault(Stat.BlightImbuingTowerGrantsOnslaught) > 0;
        bool tempStunImmune = ringStats.GetValueOrDefault(Stat.BlightTemporalTowerGrantsStunImmunity) > 0;
        int tempSelfActionMinus = ringStats.GetValueOrDefault(Stat.BlightTemporalTowerGrantYouActionSpeedMinusPct);

        foreach (var member in members)
        {
            int bestImbue = -1;
            uint sourceId = 0;
            bool inTemporal = false;
            if (member.PlayerLife > 0)
            {
                var pos = member.Walk.Position(now);
                foreach (var (s, empower, radius) in towers.Imbuing)
                {
                    if (Dist(s.X, s.Y, pos.X, pos.Y) <= radius && empower > bestImbue)
                    {
                        bestImbue = empower;
                        sourceId = s.Id;
                    }
                }
                if (tempStunImmune || tempSelfActionMinus != 0)
                    foreach (var (s, empower, radius) in towers.Temporal)
                    {
                        if (Dist(s.X, s.Y, pos.X, pos.Y) <= radius)
                        {
                            inTemporal = true;
                            break;
                        }
                    }
            }

            if (bestImbue < 0 && !inTemporal)
            {
                await ClearPlayerImbuement(member);
                continue;
            }

            ushort row = bestImbue >= 0 ? ImbuingBuffRows[Math.Clamp(bestImbue, 0, ImbuingBuffRows.Length - 1)] : (ushort)0;
            bool grantOnslaught = bestImbue >= 0 && imbueOnslaught;
            bool grantStun = inTemporal && tempStunImmune;
            int actionMinus = inTemporal ? tempSelfActionMinus : 0;
            if (_playerAuras.TryGetValue(member, out var cur)
                && cur.Tier == bestImbue && cur.BuffRow == row && cur.EffectPct == imbueEffect
                && cur.ExtraDamagePct == imbueExtraDmg && cur.ExtraCritPct == imbueExtraCrit
                && cur.GrantsOnslaught == grantOnslaught && cur.GrantsStunImmunity == grantStun
                && cur.TemporalActionMinusPct == actionMinus)
                continue;

            ushort inst = cur?.BuffInstance ?? 0;
            if (cur is not null && cur.BuffRow != row)
            {
                if (cur.BuffInstance != 0)
                    await SendWorldRecord(member, member.Id, InstanceEntities.RemoveBuff(member.Id, cur.BuffInstance), "0x01c2 refresh Blight Imbuing aura");
                inst = 0;
            }
            if (row != 0 && inst == 0)
            {
                inst = member.NextBuff++;
                if (inst == 0) inst = member.NextBuff++;
                await SendWorldRecord(member, member.Id, InstanceEntities.AddBuff(member.Id, inst, row, sourceId), $"0x01c1 add Blight Imbuing aura (tier {bestImbue})");
            }
            if ((cur?.TemporalActionMinusPct ?? 0) != actionMinus)
            {
                if (actionMinus == 0) member.Area.RemoveStatBuff(new(member.Id), TemporalPlayerSpeed);
                else member.Area.SetStatBuff(new(member.Id), TemporalPlayerSpeed,
                    new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = actionMinus });
            }
            _playerAuras[member] = new PlayerAuraState(bestImbue, inst, row, sourceId, imbueEffect, imbueExtraDmg, imbueExtraCrit, grantOnslaught, grantStun, actionMinus);
            if (grantOnslaught != (cur?.GrantsOnslaught ?? false))
            {
                if (grantOnslaught) member.Area.SetStatBuff(new EntityId(member.Id), ImbuingOnslaughtBuff, ImbuingOnslaughtStats);
                else member.Area.RemoveStatBuff(new EntityId(member.Id), ImbuingOnslaughtBuff);
            }
            await RefreshPlayerAuraStats(member, "0x01b3 player stats (Blight tower aura updated)");
        }
    }

    static async Task UpdateEnemyZoneAuras(Player player, Defence d,
        List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living,
        TowerLayout towers,
        IReadOnlyDictionary<uint, int> ringStats, double now,
        Func<Player, uint, Func<byte[]>, string, Task> update, Action ensureIndexed)
    {
        if (living.Count == 0) return;
        double smothMult = Math.Max(0.25, 1.0 + ringStats.GetValueOrDefault(Stat.BlightSmotheringTowerBuffEffectPlusPct) / 100.0);
        int smothExtraDmg = ringStats.GetValueOrDefault(Stat.BlightSmotheringTowerGrantDamagePlusPct);
        int smothExtraMs = ringStats.GetValueOrDefault(Stat.BlightSmotheringTowerGrantMovementSpeedPlusPct);
        int smothAilment = ringStats.GetValueOrDefault(Stat.BlightSmotheringTowerFreezeShockIgnitePct);
        double tempMult = Math.Max(0.25, 1.0 + ringStats.GetValueOrDefault(Stat.BlightTemporalTowerBuffEffectPlusPct) / 100.0);
        // GrantedEffectStatSets[10736–10739] give a four-second Temporal Anomaly. The anoint modifies decay rate.
        double decayRate = Math.Max(0.01, 1.0 + ringStats.GetValueOrDefault(Stat.BlightTemporalTowerTickSpeedPlusPct) / 100.0);
        double decaySeconds = 4.0 / decayRate;
        int smothKey = HashCode.Combine(smothMult, smothExtraDmg, smothExtraMs, smothAilment);
        IReadOnlyDictionary<uint, int>?[]? smothByTier = null;

        int n = living.Count;
        int[]? smotherScores = null;
        int[]? temporalScores = null;
        int[]? invigCounts = null;
        if (towers.Smothering.Count > 0 || towers.Temporal.Count > 0 || towers.Invigorating.Count > 0)
        {
            ensureIndexed();
            if (towers.Smothering.Count > 0)
            {
                smotherScores = new int[n];
                Array.Fill(smotherScores, -1);
                foreach (var (s, empower, radius) in towers.Smothering)
                {
                    d.NearbyTargets.Clear();
                    d.TowerTargets.Near((s.X, s.Y), (int)Math.Ceiling(radius), d.NearbyTargets);
                    for (int j = 0; j < d.NearbyTargets.Count; j++)
                    {
                        int idx = (int)d.NearbyTargets[j].Value;
                        if (empower <= smotherScores[idx]) continue;
                        var pos = living[idx].Pos;
                        if (Dist(s.X, s.Y, pos.X, pos.Y) <= radius) smotherScores[idx] = empower;
                    }
                }
            }
            if (towers.Temporal.Count > 0)
            {
                temporalScores = new int[n];
                Array.Fill(temporalScores, -1);
                foreach (var (s, empower, radius) in towers.Temporal)
                {
                    d.NearbyTargets.Clear();
                    d.TowerTargets.Near((s.X, s.Y), (int)Math.Ceiling(radius), d.NearbyTargets);
                    for (int j = 0; j < d.NearbyTargets.Count; j++)
                    {
                        int idx = (int)d.NearbyTargets[j].Value;
                        if (empower <= temporalScores[idx]) continue;
                        var pos = living[idx].Pos;
                        if (Dist(s.X, s.Y, pos.X, pos.Y) <= radius) temporalScores[idx] = empower;
                    }
                }
            }
            if (towers.Invigorating.Count > 0)
            {
                invigCounts = new int[n];
                foreach (var (s, empower, radius) in towers.Invigorating)
                {
                    d.NearbyTargets.Clear();
                    d.TowerTargets.Near((s.X, s.Y), (int)Math.Ceiling(radius), d.NearbyTargets);
                    for (int j = 0; j < d.NearbyTargets.Count; j++)
                    {
                        int idx = (int)d.NearbyTargets[j].Value;
                        var pos = living[idx].Pos;
                        if (Dist(s.X, s.Y, pos.X, pos.Y) <= radius) invigCounts[idx]++;
                    }
                }
            }
        }

        for (int idx = 0; idx < n; idx++)
        {
            var (id, lane, m, _) = living[idx];
            int bestSmother = smotherScores is not null && smotherScores[idx] >= 0 && m.Effects[Stat.UnaffectedByWeakeningTower] == 0
                ? smotherScores[idx] : -1;

            // Temporal Tower has no effect on its immune lane type.
            MonsterZoneAuras.TryGetValue(m, out var state);
            int rawTemporal = temporalScores is not null ? temporalScores[idx] : -1;
            bool canBeSlowed = (rawTemporal >= 0 || state?.TemporalFullSlow > 0) && CanApplyTemporalSlow(d, lane, m);
            int wantTemporalSlow = 0;
            if (canBeSlowed && rawTemporal >= 0)
            {
                int baseSlow = rawTemporal switch { 0 => 70, 1 => 80, 2 => 90, _ => 100 };
                wantTemporalSlow = Math.Clamp((int)Math.Round(baseSlow * tempMult), 0, 100);
            }

            int invigoration = invigCounts is not null ? invigCounts[idx] : 0;

            if (state is null)
            {
                if (bestSmother < 0 && wantTemporalSlow == 0 && invigoration == 0) continue;
                state = MonsterZoneAuras.GetValue(m, _ => new MonsterZoneAuraState());
            }
            state.Area = player.Area;

            if (state.SmotheringTier != bestSmother || (bestSmother >= 0 && state.SmotheringKey != smothKey))
            {
                state.SmotheringTier = bestSmother;
                state.SmotheringKey = smothKey;
                if (bestSmother >= 0)
                {
                    int clampedTier = Math.Clamp(bestSmother, 0, 3);
                    smothByTier ??= new IReadOnlyDictionary<uint, int>?[4];
                    var sm = smothByTier[clampedTier];
                    if (sm is null)
                    {
                        // Smothering Tower aura (exact 3.29.3c BuffDefinitions 1396..1399: +25% dmg taken; _buff1 -20% dmg; _buff2 -20% all res; _buff3 15% action speed slow).
                        var dict = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = (int)Math.Round(25 * smothMult) };
                        int dmgRed = (clampedTier >= 1 ? -20 : 0) + smothExtraDmg;
                        if (dmgRed != 0) dict[Stat.DamagePlusPct] = (int)Math.Round(dmgRed * smothMult);
                        if (smothExtraMs != 0) dict[Stat.BaseMovementVelocityPlusPct] = (int)Math.Round(smothExtraMs * smothMult);
                        if (clampedTier >= 2) dict[Stat.BaseResistAllElementsPct] = (int)Math.Round(-20 * smothMult);
                        if (clampedTier >= 3) dict[Stat.ActionSpeedMinusPct] = (int)Math.Round(15 * smothMult);
                        if (smothAilment > 0)
                        {
                            dict[Stat.ChanceToBeFrozenPct] = smothAilment;
                            dict[Stat.ChanceToBeShockedPct] = smothAilment;
                            dict[Stat.ChanceToBeIgnitedPct] = smothAilment;
                        }
                        sm = smothByTier[clampedTier] = dict;
                    }
                    m.SetTemporaryStats(SmotheringStatsKey, sm);
                }
                else m.RemoveTemporaryStats(SmotheringStatsKey);
            }

            ApplyTemporalSlow(m, state, wantTemporalSlow, canBeSlowed, decaySeconds, now);

            if (invigoration != state.Invigoration)
            {
                state.Invigoration = invigoration;
                if (invigoration > 0)
                {
                    m.SetTemporaryStats(InvigorationStatsKey, InvigorationMonsterStats.ToDictionary(
                        stat => stat.Key, stat => ActorScale.Saturate((long)stat.Value * invigoration)));
                    ushort addedInst = 0;
                    lock (d)
                    {
                        d.EnhancedMonsters[id] = invigoration;
                        if (!d.InvigoratedBuffInstances.ContainsKey(id))
                        {
                            addedInst = ++d.NextTowerBuffInstance;
                            if (addedInst == 0) addedInst = ++d.NextTowerBuffInstance;
                            d.InvigoratedBuffInstances[id] = addedInst;
                        }
                    }
                    if (addedInst != 0)
                        await update(player, id, () => InstanceEntities.AddBuff(id, addedInst, InvigorationBuffRow),
                            $"0x01c1 Blight Invigoration buff 2462 on monster 0x{id:x}");
                }
                else
                {
                    m.RemoveTemporaryStats(InvigorationStatsKey);
                    ushort removedInst = 0;
                    lock (d)
                    {
                        d.EnhancedMonsters.Remove(id);
                        if (d.InvigoratedBuffInstances.Remove(id, out removedInst)) { }
                    }
                    if (removedInst != 0)
                        await update(player, id, () => InstanceEntities.RemoveBuff(id, removedInst),
                            $"0x01c2 remove Invigoration on monster 0x{id:x}");
                }
            }
        }
    }

    static bool CanApplyTemporalSlow(Defence d, int lane, SpawnedMonster monster) =>
        !IsImmune(d, lane, monster, TowerFamily.Physical) && monster.Effects[Stat.UnaffectedByTemporalTower] == 0;

    static void ApplyTemporalSlow(SpawnedMonster monster, MonsterZoneAuraState state, int slow, bool canBeSlowed,
        double decaySeconds, double now)
    {
        if (slow > 0)
        {
            state.TemporalFullSlow = slow;
            state.TemporalDecaySeconds = decaySeconds;
            state.TemporalExitAt = null;
        }
        else if (canBeSlowed && state.TemporalFullSlow > 0)
        {
            double exitAt = state.TemporalExitAt ??= now;
            double elapsed = now - exitAt;
            if (elapsed < state.TemporalDecaySeconds)
                slow = (int)Math.Ceiling(state.TemporalFullSlow * (1 - elapsed / state.TemporalDecaySeconds));
            else state.TemporalFullSlow = 0;
        }
        else state.TemporalFullSlow = 0;

        if (state.TemporalSlow == slow) return;
        state.TemporalSlow = slow;
        if (slow > 0)
        {
            var stats = TemporalStatsBySlow.GetOrAdd(slow,
                static value => new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = value });
            monster.SetTemporaryStats(TemporalStatsKey, stats);
        }
        else monster.RemoveTemporaryStats(TemporalStatsKey);
    }

    static async Task ClearZoneDebuffs(Player player, Defence d, List<(uint Id, int Lane, SpawnedMonster M, (int X, int Y) Pos)> living,
        double now, Func<Player, uint, Func<byte[]>, string, Task> update)
    {
        foreach (var (id, lane, m, _) in living)
        {
            if (MonsterZoneAuras.TryGetValue(m, out var state))
            {
                if (state.SmotheringTier >= 0) m.RemoveTemporaryStats(SmotheringStatsKey);
                if (state.TemporalFullSlow > 0)
                    ApplyTemporalSlow(m, state, 0, CanApplyTemporalSlow(d, lane, m), decaySeconds: 0, now);
                if (state.Invigoration > 0) m.RemoveTemporaryStats(InvigorationStatsKey);
                state.SmotheringTier = -1;
                state.Invigoration = 0;
            }
            ushort prev = 0;
            lock (d)
                if (d.InvigoratedBuffInstances.Remove(id, out prev)) { }
            if (prev != 0)
                await update(player, id, () => InstanceEntities.RemoveBuff(id, prev), $"0x01c2 remove Invigoration on 0x{id:x}");
        }
    }

    static void ApplyTimedControl(Defence d, uint monsterId, SpawnedMonster m, string statsKey, double until, IReadOnlyDictionary<uint, int> stats)
    {
        lock (d)
        {
            var key = (monsterId, statsKey);
            if (!d.TimedControls.TryGetValue(key, out double cur) || until > cur)
                d.TimedControls[key] = until;
        }
        m.SetTemporaryStats(statsKey, stats);
    }

    static void ExpireTimedControls(Defence d, Player player, double now)
    {
        List<(uint Id, string Key)> expired = [];
        lock (d)
        {
            foreach (var (k, until) in d.TimedControls)
                if (now >= until) expired.Add(k);
            foreach (var k in expired)
            {
                d.TimedControls.Remove(k);
                if (k.Key == PetrifiedStatsKey) d.PetrifyHitsLeft.Remove(k.Id);
            }
        }
        foreach (var (id, key) in expired)
            if (player.Area.Monsters.TryGetValue(id, out var m))
                m.RemoveTemporaryStats(key);
    }

    static double Dist(int ax, int ay, int bx, int by)
    {
        double dx = ax - bx, dy = ay - by;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
