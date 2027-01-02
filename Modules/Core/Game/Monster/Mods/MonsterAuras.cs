using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Hostile monster allied auras and player-affecting monster aura mods:
//   - Allied buff auras (radius 50 cells from BuffTemplates.AuraRadius):
//       of Haste (MonsterModSpeedAura), of Damaging (MonsterModPhysicalDamageAura),
//       of Precision (MonsterModAccuracyAndCritAura), of Discipline (MonsterModEnergyShieldAura + MonsterImplicitAuraEnergyShield1),
//   - Consecrated Ground (MonsterModConsecratedGround): timed ground that heals monsters standing on it.
//   - Recovery (MonsterModHealingAura): charge, then pulse timed effects on nearby allies and players.
//   - Player-affecting aura mods:
//       of Hindering (MonsterModHinderAura, radius 30 -> -30% movement speed Hinder debuff)
//       Temporal (MonsterModTemporalAura, radius 32 -> Proximity Shield + -25% action speed bubble)
//       Siphoning (MonsterModManaSiphonAura, ring 12..35 cells -> lightning DoT + 10%/s mana drain)
//       Executioner's Presence (MonsterModPreventRecoveryAura, radius 30 -> cannot recover Life or ES above 50%)
// All state lives in RuleTables for hot-reload and multi-instance safety, with zero hot-path overhead when no aura
// carrier is present in the area.
public static partial class Game
{
    const string AlliedAuraStatsKey = "monster_allied_auras";
    const string EncounterProximityShieldKey = "encounter_proximity_shield";
    const ushort TemporalBubbleBuffRow = 2008; // archnemesis_time_bubble
    const double TemporalBubbleRadius = 32.0;
    const double AlliedAuraRadius = 50.0;
    const int UndyingTotemRow = 1079;
    // AltarHinderAuraRadius is an ESTIMATE: the client data gives the -40% movement stat but no radius.
    const double HinderAuraRadius = 30.0, AltarHinderAuraRadius = 28.0;
    const int HinderAuraMovementPct = -30;
    internal const int MercenarySpiderAspect = 9401;
    const ushort MonsterSpiderAspectBuff = 1042, MonsterSpiderWebBuff = 1043;
    const double ManaSiphonInnerRadius = 12.0;
    const double ManaSiphonOuterRadius = 35.0;
    const int EmpireBannerVariety = 4874;
    // LegionMonsterVarieties[13] is the Imperial Bannerman.
    static readonly Lazy<HashSet<int>> ImperialAllies = new(() =>
    {
        var rows = ClientTables.TableOrEmpty("LegionMonsterVarieties");
        int? faction = rows.Where(row => row.Int("MonsterVarietiesKey") == 7712)
            .Select(row => (int?)row.Int("LegionFactionsKey")).FirstOrDefault();
        if (faction is null) return [];
        return rows.Where(row => row.Int("LegionFactionsKey") == faction)
            .Select(row => row.Int("MonsterVarietiesKey")).ToHashSet();
    });
    const ushort EmpireBannerBuff = 1323;
    // shortcut: use the ordinary allied aura radius and provisional magnitudes until these are measured in the native encounter.
    static readonly IReadOnlyDictionary<uint, int> EmpireBannerStats = new Dictionary<uint, int>
    {
        [Stat.DamagePlusPct] = 30,
        [Stat.BaseActorScalePlusPct] = 10,
        [Stat.AttackAndCastSpeedPlusPct] = 20,
        [Stat.BaseDamageTakenPlusPct] = -20,
    };
    const double HatredBannerRadius = AuraCatalog.BaseRadius * 1.25;
    const int TemporalChainsTotemVariety = 2392;
    const int TemporalChainsTotemEffect = 1155;
    // The Labyrinth hazard pop-up totems of the Nightmare mod (MapLabyrinthTotems): 4786 casts GE 1162 PopupTrapTemporalChains,
    // 4781 carries GE 5961 AuraIncreasedDamageTaken (BuffDefinitions 714 aura_increased_damage_taken).
    const int PopupSlowTotemVariety = 4786, PopupSlowTotemEffect = 1162;
    const int PopupDamageTakenTotemVariety = 4781, PopupDamageTakenEffect = 5961;
    const ushort PopupDamageTakenBuffRow = 714;
    const int PopupHazardTotemVariety = 4782;
    const ushort PopupHazardBuffRow = 715; // aura_damage_on_movement_skill_use
    static bool HazardTotemRow(int? row) => MapLabyrinthTotems.BaseRow(row) is TemporalChainsTotemVariety or PopupSlowTotemVariety or PopupDamageTakenTotemVariety or PopupHazardTotemVariety;
    static int TemporalChainsEffectOf(SpawnedMonster m) =>
        MapLabyrinthTotems.BaseRow(m.Variety?.Row) == PopupSlowTotemVariety ? PopupSlowTotemEffect : TemporalChainsTotemEffect;

    [Flags]
    enum MonsterAuraFlags
    {
        None = 0,
        Speed = 1 << 0,            // of Haste: +40% atk/cast, +30% ms
        Damage = 1 << 1,           // of Damaging: +40% phys dmg
        AccuracyCrit = 1 << 2,     // of Precision: +100% acc, +300% crit
        EnergyShield40 = 1 << 3,   // of Discipline: +40% life as extra max ES
        EnergyShield35 = 1 << 4,   // MonsterImplicitAuraEnergyShield1: +35% life as extra max ES
        Hinder = 1 << 5,           // of Hindering: -30% ms to nearby players (r=30)
        Temporal = 1 << 6,         // Temporal: proximity shield (r=32) + -25% action speed to nearby players
        Recovery = 1 << 7,         // of Recovery: timed rejuvenation pulse
        Consecrated = 1 << 8,      // Creates or stands on hostile consecrated ground
        ManaSiphon = 1 << 9,       // Siphoning: ring 12..35 drains mana & lightning DoT
        TotemSlow = 1 << 10,
        TotemRegen = 1 << 11,
        TotemDamage = 1 << 12,
        TotemSpeed = 1 << 13,
        TotemUndying = 1 << 14,
        HatredBanner = 1 << 15,
        Pride = 1 << 16,           // Sevet Tetherein: rising physical damage taken on nearby players
        TemporalChains = 1 << 17,  // The Dreadstone's Temporal Chains totem
        Smothered = 1 << 18,       // Tormented Embezzler's recovery debuff
        DamageTaken = 1 << 19,     // Endless Pain pop-up totem: increased damage taken in its aura
        MovementHazard = 1 << 20,  // Endless Hazard pop-up totem: the icon of its movement-skill damage aura
        Executioner = 1 << 21,     // Executioner's Presence: nearby players cannot recover Life or ES above 50%
        AltarHinder = 1 << 22,
        EmpireBanner = 1 << 23,
        Spider = 1 << 24,
        MercenaryEnfeeble = 1 << 25,
    }

    sealed class MonsterAuraState
    {
        public bool Checked;
        public GameArea? BannerArea;
        public MonsterAuraFlags CarrierFlags;
        public MonsterAuraFlags AppliedAlliedFlags;
        public int AppliedConsecratedRegen;
        public bool AppliedConsecrationCurseImmunity;
        public bool HasTemporalShield;
        public bool HasEncounterShield;
        public double NextRecoveryChargeAt;
        public double? RecoveryPulseAt;
        public (double Start, double End, int PerMinute)? Rejuvenation;
        public double NextConsecrateAt;
        public double? ConsecrateAt;
        public MonsterSpiderAura? Spider;
        public MercenaryEnfeebleAura? Enfeeble;
    }

    internal const ushort MercenaryEnfeebleEffect = 1189;

    sealed record MercenaryEnfeebleAura(double End, double Radius, IReadOnlyDictionary<uint, int> Stats);

    internal static void StartMercenaryEnfeebleAuraLocked(Player player, SpawnedMonster source)
    {
        if (NativeMonsterSkillStats(SkillsFor(player), MercenaryEnfeebleEffect, source.Level) is not { } native
            || native.GetValueOrDefault(Stat.CurseApplyAsAura) == 0) return;
        double duration = SkillDurationModifiers.Seconds(native.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => source.Effects[key], native.GetValueOrDefault);
        if (duration <= 0) return;
        int Get(uint key) => native.GetValueOrDefault(key) + source.Effects[key];
        int AreaStat(uint key) => key == SkillArea.BaseIncreased
            ? Get(key) + Get(Stat.CurseAreaOfEffectPlusPct) + Get(Stat.CurseAuraSkillAreaOfEffectPlusPct)
            : Get(key);
        double radius = SkillArea.Radius(22, AreaStat, spell: true) * source.Effects.AreaScaleFactor;
        var stats = new Dictionary<uint, int>
        {
            [Stat.AccuracyRatingPlusPct] = native.GetValueOrDefault(Stat.AccuracyRatingPlusPct),
            [Stat.EnfeebleDamagePlusPctFinal] = native.GetValueOrDefault(Stat.EnfeebleDamagePlusPctFinal),
        };
        MonsterAuraStates.GetOrCreateValue(source).Enfeeble = new(AreaTime(player) + duration, radius, stats);
    }

    sealed record MonsterSpiderAura(double Radius, double Interval, double Duration, int MaxWebs,
        IReadOnlyDictionary<uint, int> WebStats)
    {
        public double NextPulse;
    }

    internal static bool MonsterSpiderAspectActive(SpawnedMonster source) =>
        MonsterAuraStates.TryGetValue(source, out var state) && state.Spider is not null;

    internal static void StartMonsterSpiderAspectLocked(Player player, uint id, SpawnedMonster source, ushort skill,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (!source.Hostile || !MonsterPresent(player, id, source) || MonsterSpiderAspectActive(source)) return;
        int Caster(uint key) => source.Effects[key];
        int Own(uint key) => stats.GetValueOrDefault(key);
        int Get(uint key) => ActorScale.Saturate((long)Own(key) + Caster(key));
        int interval = Get(Stat.SpiderAspectWebIntervalMsOverride);
        if (interval <= 0) interval = Get(Stat.SpiderAspectWebIntervalMs);
        int maximum = Get(Stat.SpiderAspectMaxWebCount) + Get(Stat.AspectOfTheSpiderWebCountPlus);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            key => Caster(key) + (key == Stat.SkillEffectDurationPlusPct ? Get(Stat.SpiderAspectDebuffDurationPlusPct) : 0), Own);
        int taken = (int)Math.Round(Get(Stat.BaseDamageTakenPlusPct)
            * Math.Max(0, 1 + Get(Stat.AspectOfTheSpiderDebuffEffectPlusPct) / 100d));
        if (interval <= 0 || maximum <= 0 || taken <= 0 || duration <= 0) return;

        double radius = SkillArea.Radius(SpiderSimulationRadius,
            key => key == Stat.BaseSkillAreaOfEffectPlusPct ? Get(key) + Get(Stat.SpiderAspectSkillAreaOfEffectPlusPct) : Get(key),
            spell: true);
        if (radius <= 0) return;
        var state = MonsterAuraStates.GetOrCreateValue(source);
        state.Spider = new(radius, Math.Max(.05, interval / 1000d), duration, maximum,
            new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = taken })
        {
            NextPulse = AreaTime(player) + Math.Max(.05, interval / 1000d),
        };
        player.Area.Buffs.Set(id, new(MonsterSpiderAspectBuff, id, skill));
    }

    static void PulseMonsterSpiderWebsLocked(GameArea area, Player[] players, uint id, SpawnedMonster source,
        (int X, int Y) at, double now)
    {
        if (!MonsterAuraStates.TryGetValue(source, out var state) || state.Spider is not { } spider
            || spider.NextPulse > now) return;
        spider.NextPulse += (1 + Math.Floor((now - spider.NextPulse) / spider.Interval)) * spider.Interval;
        foreach (var target in players)
        {
            if (!source.CanFight(target) || target.Closed || target.LeavingArea || target.PlayerLife == 0
                || InGracePeriod(target) || Dist(at, target.Walk.Position(now)) > spider.Radius) continue;
            _ = AreaFrames.Start(() => ReferenceEquals(target.Area, area)
                && MonsterAreaAlive(area, id, source) && !MonsterDamageSuppressed(source, AreaTime(target))
                ? ApplyPlayerDebuff(target, MonsterSpiderWebBuff, id, spider.WebStats,
                    spider.Duration, holder: null, endsOnDeath: true, stackLimit: spider.MaxWebs)
                : Task.FromResult(false));
        }
    }

    sealed class AreaTemporalCounter
    {
        public int Count;
    }

    sealed class PlayerAuraExposure
    {
        public int HinderPct;
        public bool Smothered;
        public readonly object SmotheredHolder = new();
        public uint DamageTakenCaster, HazardCaster;
        public readonly object HazardHolder = new();
        public readonly object DamageTakenHolder = new();
        public bool Executioner;
        public readonly object ExecutionerHolder = new();
        public bool Temporal;
        public bool TotemSlowed;
        public readonly object HinderHolder = new();
        public readonly object TemporalHolder = new();
        public readonly object TotemSlowHolder = new();
        public uint TemporalChainsCaster;
        public readonly object TemporalChainsHolder = new();
        public uint MercenaryEnfeebleCaster;
        public readonly object MercenaryEnfeebleHolder = new();
        public SpawnedMonster? SiphonSource;
        // Whether the published stats carry the siphon's mana recovery block (mana_recovery_per_minute 0, ClientStats).
        public bool SiphonBlockPublished;
        public double SiphonDps;
        public double SiphonManaCarry;
        public GameArea? PrideArea;
        public Dictionary<SpawnedMonster, (uint Id, double Entered, double Seen)>? PrideSources;
    }

    static readonly RuleTable<SpawnedMonster, MonsterAuraState> MonsterAuraStates = new();
    static readonly Store<GameArea, AreaTemporalCounter> AreaTemporalShieldCounts = new();
    static volatile bool AnyTemporalShields;
    static readonly RuleTable<GameArea, HashSet<SpawnedMonster>> AreaUndyingTotems = new();
    static readonly RuleTable<Player, PlayerAuraExposure> PlayerMonsterAuraExposures = new();

    static readonly IReadOnlyDictionary<uint, int> HinderAuraPlayerStats =
        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = HinderAuraMovementPct };
    static readonly IReadOnlyDictionary<uint, int> TemporalAuraPlayerStats =
        new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 25, [Stat.DebuffTimePassedPlusPct] = -40, [Stat.BaseCooldownSpeedPlusPct] = -60 };
    static readonly IReadOnlyDictionary<uint, int> TotemSlowPlayerStats =
        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -25 };

    /// <summary>A monster mod aura that holds its BuffTemplates debuff, with the mod's stats, on players within the
    /// template's AuraRadius.</summary>
    sealed record PlayerDebuffAura(ushort Hash, ushort Buff, int Radius, IReadOnlyDictionary<uint, int> Stats);
    static PlayerDebuffAura? EmbezzlerAura, ExecutionerAura;

    static ushort _auraSpeedHash, _auraDamageHash, _auraAccCritHash, _auraEsHash, _auraHinderHash,
        _auraTemporalHash, _auraHealHash, _auraConsecratedHash, _auraSiphonHash, _auraEsImplicitHash;

    /// <summary>Pre-resolves monster aura mod hashes once at startup (<see cref="LoadMonsterModsData"/>).</summary>
    public static void LoadMonsterAurasData()
    {
        ushort HashOf(string id) => MonsterModRolls.Mods.ById(id)?.Hash ?? 0;
        _auraSpeedHash = HashOf("MonsterModSpeedAura");
        _auraDamageHash = HashOf("MonsterModPhysicalDamageAura");
        _auraAccCritHash = HashOf("MonsterModAccuracyAndCritAura");
        _auraEsHash = HashOf("MonsterModEnergyShieldAura");
        _auraHinderHash = HashOf("MonsterModHinderAura");
        _auraTemporalHash = HashOf("MonsterModTemporalAura");
        _auraHealHash = HashOf("MonsterModHealingAura");
        _auraConsecratedHash = HashOf("MonsterModConsecratedGround");
        _auraSiphonHash = HashOf("MonsterModManaSiphonAura");
        _auraEsImplicitHash = HashOf("MonsterImplicitAuraEnergyShield1");
        EmbezzlerAura = DebuffAuraOf("TormentSpiritEmbezzler");
        // archnemesis_executioner (BuffDefinitions 1995), radius 30, archnemesis_cannot_recover_life_or_energy_shield_above_% 50.
        ExecutionerAura = DebuffAuraOf("MonsterModPreventRecoveryAura");
    }

    static PlayerDebuffAura? DebuffAuraOf(string modId)
    {
        if (MonsterModRolls.Mods.ById(modId) is { Hash: > 0, BuffTemplate: int row } mod
            && ClientTables.TableOrNull("BuffTemplates")?.Row(row) is { } template
            && template.IntOrNull("BuffDefinitionsKey") is int buff && template.Int("AuraRadius") is > 0 and var radius)
            return new(mod.Hash, checked((ushort)buff), radius, mod.Stats.ToDictionary(s => s.Id, s => s.Min));
        return null;
    }

    static MonsterAuraFlags DetectCarrierFlags(SpawnedMonster m)
    {
        var flags = MonsterAuraFlags.None;
        if (!m.Hostile) return flags;
        flags |= m.Variety?.Row switch
        {
            1063 => MonsterAuraFlags.TotemSlow,
            1064 => MonsterAuraFlags.TotemRegen,
            1065 => MonsterAuraFlags.TotemDamage,
            1066 => MonsterAuraFlags.TotemSpeed,
            UndyingTotemRow => MonsterAuraFlags.TotemUndying,
            4872 => MonsterAuraFlags.HatredBanner,
            EmpireBannerVariety => MonsterAuraFlags.EmpireBanner,
            _ => MonsterAuraFlags.None,
        };
        if (m.Effects[Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPct] > 0)
            flags |= MonsterAuraFlags.Pride;
        var totem = MapLabyrinthTotems.BaseRow(m.Variety?.Row);
        if (totem is TemporalChainsTotemVariety or PopupSlowTotemVariety)
            flags |= MonsterAuraFlags.TemporalChains;
        if (totem == PopupDamageTakenTotemVariety)
            flags |= MonsterAuraFlags.DamageTaken;
        if (totem == PopupHazardTotemVariety)
            flags |= MonsterAuraFlags.MovementHazard;
        if (m.Effects[Stat.CannotBeDamagedByThingsOutsideRadius] > 0
            && !m.TemporaryStats.ContainsKey(EncounterProximityShieldKey))
            flags |= MonsterAuraFlags.Temporal;

        var list = m.Mods.Mods;
        if (list.Count > 0)
        {
            for (int i = 0; i < list.Count; i++)
            {
                ushort h = list[i].Hash;
                if (h == 0) continue;
                if (h == _auraSpeedHash) flags |= MonsterAuraFlags.Speed;
                else if (h == _auraDamageHash) flags |= MonsterAuraFlags.Damage;
                else if (h == _auraAccCritHash) flags |= MonsterAuraFlags.AccuracyCrit;
                else if (h == _auraEsHash) flags |= MonsterAuraFlags.EnergyShield40;
                else if (h == _auraHinderHash) flags |= MonsterAuraFlags.Hinder;
                else if (h == _auraTemporalHash) flags |= MonsterAuraFlags.Temporal;
                else if (h == _auraHealHash) flags |= MonsterAuraFlags.Recovery;
                else if (h == _auraConsecratedHash) flags |= MonsterAuraFlags.Consecrated;
                else if (h == _auraSiphonHash) flags |= MonsterAuraFlags.ManaSiphon;
                else if (h == EmbezzlerAura?.Hash) flags |= MonsterAuraFlags.Smothered;
                else if (h == ExecutionerAura?.Hash) flags |= MonsterAuraFlags.Executioner;
            }
        }

        // Species implicit ES aura (MonsterImplicitAuraEnergyShield1).
        if (_auraEsImplicitHash != 0 && m.Variety is { } v && v.ActiveSpeciesModsOrEmpty.Count > 0)
        {
            var rows = v.ActiveSpeciesModsOrEmpty;
            for (int i = 0; i < rows.Count; i++)
                if (MonsterModRolls.Mods.Row(rows[i])?.Hash == _auraEsImplicitHash) { flags |= MonsterAuraFlags.EnergyShield35; break; }
        }
        return flags;
    }

    /// <summary>Registers a monster's proximity shield (Temporal Bubble, radius 32) on spawn so the hot-path check in
    /// <see cref="MonsterProximityShieldBlocksLocked"/> stays zero-cost when no Temporal rare exists in the area.</summary>
    public static void RegisterMonsterAuraCarrier(GameArea area, SpawnedMonster m)
    {
        if (!m.Hostile) return;
        var flags = DetectCarrierFlags(m);
        if (flags == MonsterAuraFlags.None) return;
        var state = MonsterAuraStates.GetValue(m, _ => new MonsterAuraState());
        state.Checked = true;
        state.CarrierFlags = flags;
        if ((flags & MonsterAuraFlags.TotemUndying) != 0)
            AreaUndyingTotems.GetOrCreateValue(area).Add(m);
        if ((flags & MonsterAuraFlags.Temporal) != 0 && !state.HasTemporalShield)
        {
            state.HasTemporalShield = true;
            AreaTemporalShieldCounts.GetValue(area, _ => new AreaTemporalCounter()).Count++; AnyTemporalShields = true;
        }
    }

    /// <summary>Zero-allocation hot-path check called from hit paths: blocks direct hits from attackers standing outside
    /// a Temporal Bubble monster's 32-cell proximity shield.</summary>
    public static bool MonsterProximityShieldBlocksLocked(Player player, SpawnedMonster m, (int X, int Y)? attackerAt,
        bool hitContact = true)
    {
        bool temporal = AnyTemporalShields && AreaTemporalShieldCounts.TryGetValue(player.Area, out var c) && c.Count > 0;
        Dictionary<uint, MonsterCastShield>? shields = null;
        bool cast = AnyMonsterCastShield && hitContact && MonsterCastShields.TryGetValue(player.Area, out shields) && shields.Count > 0;
        if (!temporal && !cast) return false;
        int radius = m.Effects[Stat.CannotBeDamagedByThingsOutsideRadius];
        double now = AreaTime(player);
        var from = attackerAt ?? player.Walk.Position(now);
        var to = m.Walk.Position(now);
        double dx = from.X - to.X, dy = from.Y - to.Y;
        if (temporal && radius > 0 && dx * dx + dy * dy > (double)radius * radius) return true;
        return cast && CanShareMonsterAura(m) && CastShieldBlocksLocked(player.Area, from, to, now, friendly: false);
    }

    static bool UndyingTotemProtectsLocked(GameArea area, SpawnedMonster target)
    {
        if (!target.Hostile || target.Variety?.Row == UndyingTotemRow || target.EntranceGrace
            || target.OnNonLethalZero is not null || !AreaUndyingTotems.TryGetValue(area, out var sources) || sources.Count == 0)
            return false;
        double now = area.Time;
        var at = target.Walk.Position(now);
        foreach (var source in sources)
        {
            if (!source.Hostile || source.Dead || source.Life == 0 || source.EntranceGrace || source.OnNonLethalZero is not null
                || !area.Monsters.TryGetValue(source.ObjectId, out var current) || !ReferenceEquals(current, source)) continue;
            var centre = source.Walk.Position(now);
            double dx = at.X - centre.X, dy = at.Y - centre.Y;
            if (dx * dx + dy * dy <= AlliedAuraRadius * AlliedAuraRadius) return true;
        }
        return false;
    }

    sealed class AlliedAuraCoverage
    {
        public readonly Dictionary<uint, MonsterAuraFlags> Received = [];
        public readonly List<EntityId> Near = [];
    }
    static readonly Store<GameArea, AlliedAuraCoverage> AuraCoverage = new();

    /// <summary>Steps allied monster auras and player-affecting monster aura debuffs/siphon once per recovery tick.</summary>
    public static void StepMonsterAurasLocked(GameArea area, AreaFrames frames, IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double seconds, double now) =>
        StepMonsterAurasForPlayersLocked(area, frames.Players(), living, seconds, now);

    internal static void StepMonsterAurasForPlayersLocked(GameArea area, Player[] players,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double seconds, double now)
    {
        StepMonsterCastShieldsLocked(area, players, now);
        StepMercenaryDecoyTotemsLocked(area, players, now);
        StepBenevolentGuardiansLocked(area, players.FirstOrDefault(), living, now);
        StepMonsterRejuvenationTotemsLocked(area, players, living, now);
        // 1. Gather living aura carriers (fast pass; avoids allocations when no carriers exist).
        List<(uint Id, SpawnedMonster Monster, (int X, int Y) At, MonsterAuraFlags Flags)>? carriers = null;
        for (int i = 0; i < living.Count; i++)
        {
            var (id, m) = living[i];
            if (!m.Hostile || m.Dead || m.Life == 0 || m.EntranceGrace || m.OnNonLethalZero is not null) continue;
            MonsterAuraFlags flags;
            if (MonsterAuraStates.TryGetValue(m, out var st) && st.Checked)
            {
                flags = st.CarrierFlags;
            }
            else if (m.Rarity is MonsterRarity.Magic or MonsterRarity.Rare || m.Variety?.Row is UndyingTotemRow or EmpireBannerVariety || m.Effects[Stat.CannotBeDamagedByThingsOutsideRadius] > 0
                || m is { Scripted: true, Rarity: MonsterRarity.Unique } && EmbezzlerAura is not null
                || m.Effects[Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPct] > 0
                || m.Effects[Stat.MaximumLifePctToAddAsMaximumEnergyShield] > 0 || HazardTotemRow(m.Variety?.Row))
            {
                flags = DetectCarrierFlags(m);
                var created = MonsterAuraStates.GetValue(m, _ => new MonsterAuraState());
                created.Checked = true;
                created.CarrierFlags = flags;
                if ((flags & MonsterAuraFlags.TotemUndying) != 0)
                    AreaUndyingTotems.GetOrCreateValue(area).Add(m);
                if ((flags & MonsterAuraFlags.Temporal) != 0 && !created.HasTemporalShield)
                {
                    created.HasTemporalShield = true;
                    AreaTemporalShieldCounts.GetValue(area, _ => new AreaTemporalCounter()).Count++; AnyTemporalShields = true;
                }
            }
            else
            {
                flags = MonsterAuraFlags.None;
            }

            // Altars may grant their aura after the monster's original carrier flags were cached.
            if (AltarHinderPct(m) < 0) flags |= MonsterAuraFlags.AltarHinder;
            if (st?.Spider is not null && !m.WorldHidden) flags |= MonsterAuraFlags.Spider;
            if (st?.Enfeeble is { } enfeeble)
            {
                if (now >= enfeeble.End) st.Enfeeble = null;
                else if (!m.WorldHidden) flags |= MonsterAuraFlags.MercenaryEnfeeble;
            }
            if (flags != MonsterAuraFlags.None)
                (carriers ??= []).Add((id, m, m.Walk.Position(now), flags));
        }

        MonsterConsecratedGrounds.TryGetValue(area, out var grounds);
        if (grounds is not null)
            for (int i = grounds.Count - 1; i >= 0; i--)
            {
                var ground = grounds[i];
                if (ground.Active(area, now)) continue;
                if (ground.Visual != 0)
                {
                    area.Delta.Add(ground.Visual, InstanceEntities.GroundEffectUpdate(ground.Visual, 0, 0f));
                    area.Delta.RemoveSharedObject(ground.Visual, InstanceProtocol.RemoveObject(ground.Visual));
                }
                grounds.RemoveAt(i);
            }
        if (carriers is not null)
            foreach (var carrier in carriers)
                if ((carrier.Flags & MonsterAuraFlags.Consecrated) != 0
                    && MonsterConsecratesLocked(carrier.Monster, now))
                {
                    grounds ??= MonsterConsecratedGrounds.GetValue(area, _ => []);
                    grounds.Add(CreateMonsterConsecrationLocked(area, players, carrier.At, now, ConsecratedGroundRadius, ConsecratedGroundDuration));
                }

        // 2. Apply/clear allied aura flags for every living hostile monster.
        const MonsterAuraFlags alliedMask = MonsterAuraFlags.Speed | MonsterAuraFlags.Damage | MonsterAuraFlags.AccuracyCrit
            | MonsterAuraFlags.EnergyShield40 | MonsterAuraFlags.EnergyShield35
            | MonsterAuraFlags.TotemSpeed | MonsterAuraFlags.TotemDamage | MonsterAuraFlags.TotemRegen
            | MonsterAuraFlags.TotemUndying | MonsterAuraFlags.HatredBanner | MonsterAuraFlags.EmpireBanner;
        var coverage = AuraCoverage.GetOrCreateValue(area);
        coverage.Received.Clear();
        if (carriers is not null)
            foreach (var carrier in carriers)
            {
                var cf = carrier.Flags & alliedMask;
                if (cf == MonsterAuraFlags.None) continue;
                coverage.Near.Clear();
                area.Grid.NearWalkers(carrier.At, (int)Math.Ceiling(Math.Max(60, HatredBannerRadius)) + GameArea.WalkSlack, coverage.Near);
                foreach (var key in coverage.Near)
                {
                    if (!area.Monsters.TryGetValue(key.Value, out var m) || ReferenceEquals(carrier.Monster, m)
                        || !m.Hostile || m.Dead || m.Life == 0 || m.EntranceGrace || m.OnNonLethalZero is not null) continue;
                    var at = m.Walk.Position(now);
                    var received = MonsterAuraFlags.None;
                    double dx = at.X - carrier.At.X, dy = at.Y - carrier.At.Y;
                    double d2 = dx * dx + dy * dy;
                    if (d2 <= AlliedAuraRadius * AlliedAuraRadius)
                        received |= cf & (MonsterAuraFlags.Speed | MonsterAuraFlags.Damage | MonsterAuraFlags.AccuracyCrit
                            | MonsterAuraFlags.EnergyShield40 | MonsterAuraFlags.EnergyShield35);
                    if (d2 <= 60 * 60)
                        received |= cf & (MonsterAuraFlags.TotemSpeed | MonsterAuraFlags.TotemDamage | MonsterAuraFlags.TotemRegen);
                    if (d2 <= AlliedAuraRadius * AlliedAuraRadius && m.Variety?.Row != UndyingTotemRow)
                        received |= cf & MonsterAuraFlags.TotemUndying;
                    if (d2 <= HatredBannerRadius * HatredBannerRadius)
                        received |= cf & MonsterAuraFlags.HatredBanner;
                    if ((cf & MonsterAuraFlags.EmpireBanner) != 0 && d2 <= AlliedAuraRadius * AlliedAuraRadius
                        && !carrier.Monster.ScriptHeld && !m.ScriptHeld
                        && m.Variety is { } recipient
                        && ImperialAllies.Value.Contains(recipient.Row))
                        received |= MonsterAuraFlags.EmpireBanner;
                    if (received != MonsterAuraFlags.None)
                        coverage.Received[key.Value] = coverage.Received.GetValueOrDefault(key.Value) | received;
                }
            }
        // Apply in the original living order, including everyone who lost their last carrier.
        for (int i = 0; i < living.Count; i++)
        {
            var (id, m) = living[i];
            if (!m.Hostile || m.Dead || m.Life == 0 || m.EntranceGrace || m.OnNonLethalZero is not null)
            {
                if (MonsterAuraStates.TryGetValue(m, out var inactive) && inactive.BannerArea is not null)
                    ClearEmpireBanner(area, m, inactive);
                continue;
            }
            var received = coverage.Received.GetValueOrDefault(id);
            int consecratedRegen = 0;
            bool consecrationCurseImmunity = false;
            if (grounds is { Count: > 0 })
            {
                var at = m.Walk.Position(now);
                foreach (var ground in grounds)
                {
                    if (!ground.Covers(at)) continue;
                    received |= MonsterAuraFlags.Consecrated;
                    consecratedRegen = Math.Max(consecratedRegen, ground.RegenPerMinute);
                    if (ground.GrantsCurseImmunity) consecrationCurseImmunity = true;
                }
            }

            bool hasState = MonsterAuraStates.TryGetValue(m, out var state);
            MonsterAuraFlags prev = hasState ? state!.AppliedAlliedFlags : MonsterAuraFlags.None;
            bool changedRegen = consecratedRegen != (state?.AppliedConsecratedRegen ?? 0);
            bool changedCurseImmunity = consecrationCurseImmunity != (state?.AppliedConsecrationCurseImmunity ?? false);
            if (received == prev && !changedRegen && !changedCurseImmunity) continue;
            state ??= MonsterAuraStates.GetValue(m, _ => new MonsterAuraState());
            state.AppliedAlliedFlags = received;
            state.AppliedConsecratedRegen = consecratedRegen;
            state.AppliedConsecrationCurseImmunity = consecrationCurseImmunity;
            ApplyAlliedAuraStatsLocked(area, id, m, received, consecratedRegen);
            if (changedCurseImmunity) m.PresentationChanged?.Invoke();
            if (((prev ^ received) & MonsterAuraFlags.EmpireBanner) != 0)
            {
                state.BannerArea = (received & MonsterAuraFlags.EmpireBanner) != 0 ? area : null;
                if (state.BannerArea is not null)
                    area.Buffs.Set(id, BuffRows.Spec(EmpireBannerBuff, 0, EmpireBannerStats));
                else
                    area.Buffs.Clear(id, EmpireBannerBuff);
                m.PresentationChanged?.Invoke();
            }
            if (changedRegen || ((prev ^ received) & MonsterAuraFlags.Consecrated) != 0)
            {
                if ((received & MonsterAuraFlags.Consecrated) != 0)
                    area.Buffs.Keep(id, BuffRows.Spec(FlaskGrounds.ConsecratedBuffRow, 0, consecratedRegen == ConsecratedGroundRegen
                        ? MonsterConsecratedGroundStats : new Dictionary<uint, int> { [Stat.LifeRegenerationRatePerMinutePct] = consecratedRegen }));
                else
                    area.Buffs.Clear(id, FlaskGrounds.ConsecratedBuffRow);
            }
        }

        // 3. Apply/release player-affecting auras (Hinder, Temporal Bubble, Mana Siphoner).
        if (carriers is not null)
            foreach (var carrier in carriers)
            {
                if ((carrier.Flags & MonsterAuraFlags.Recovery) != 0)
                    StepRejuvenationPulseLocked(area, players, living, carrier.Id, carrier.Monster, carrier.At, now);
                if ((carrier.Flags & MonsterAuraFlags.Spider) != 0)
                    PulseMonsterSpiderWebsLocked(area, players, carrier.Id, carrier.Monster, carrier.At, now);
            }
        for (int p = 0; p < players.Length; p++)
        {
            var player = players[p];
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InGracePeriod(player))
            {
                QueueClearPlayerMonsterAuras(player);
                continue;
            }
            var (hinderCaster, hinderPct) = MercenaryTornadoHinder(area, player, now);
            uint temporalCaster = 0, slowTotem = 0, temporalChainsCaster = 0, smotheredCaster = 0, damageTakenCaster = 0, hazardCaster = 0, executionerCaster = 0;
            int damageTakenPct = 0;
            uint enfeebleCaster = 0;
            MercenaryEnfeebleAura? enfeeble = null;
            IReadOnlyDictionary<uint, int>? hazardStats = null;
            IReadOnlyDictionary<uint, int>? temporalChainsStats = null;
            SpawnedMonster? siphonSource = null;
            PlayerMonsterAuraExposures.TryGetValue(player, out var exp);
            if (exp is not null && !ReferenceEquals(exp.PrideArea, area)) exp.PrideSources?.Clear();
            if (carriers is not null)
            {
                var pat = player.Walk.Position(now);
                for (int c = 0; c < carriers.Count; c++)
                {
                    var carrier = carriers[c];
                    if ((carrier.Flags & (MonsterAuraFlags.Hinder | MonsterAuraFlags.AltarHinder | MonsterAuraFlags.Temporal | MonsterAuraFlags.ManaSiphon
                        | MonsterAuraFlags.TotemSlow | MonsterAuraFlags.Pride | MonsterAuraFlags.TemporalChains | MonsterAuraFlags.Smothered | MonsterAuraFlags.DamageTaken | MonsterAuraFlags.MovementHazard
                        | MonsterAuraFlags.Executioner | MonsterAuraFlags.Spider | MonsterAuraFlags.MercenaryEnfeeble)) == 0) continue;
                    double dx = pat.X - carrier.At.X, dy = pat.Y - carrier.At.Y;
                    double d2 = dx * dx + dy * dy;
                    if ((carrier.Flags & MonsterAuraFlags.Hinder) != 0 && d2 <= HinderAuraRadius * HinderAuraRadius
                        && HinderAuraMovementPct < hinderPct)
                        (hinderCaster, hinderPct) = (carrier.Id, HinderAuraMovementPct);
                    if ((carrier.Flags & MonsterAuraFlags.AltarHinder) != 0 && d2 <= AltarHinderAuraRadius * AltarHinderAuraRadius
                        && AltarHinderPct(carrier.Monster) is int altarHinder && altarHinder < hinderPct)
                        (hinderCaster, hinderPct) = (carrier.Id, altarHinder);
                    if ((carrier.Flags & MonsterAuraFlags.Spider) != 0 && carrier.Monster.CanFight(player)
                        && MonsterAuraStates.TryGetValue(carrier.Monster, out var auraState) && auraState.Spider is { } spider
                        && d2 <= spider.Radius * spider.Radius && HasPlayerDebuff(player, MonsterSpiderWebBuff))
                    {
                        int spiderHinder = (int)Math.Round(HinderAuraMovementPct * Math.Max(0,
                            1 + PlayerStat(player, Stat.HinderEffectOnSelfPlusPct) / 100d));
                        if (spiderHinder < hinderPct) (hinderCaster, hinderPct) = (carrier.Id, spiderHinder);
                    }
                    if ((carrier.Flags & MonsterAuraFlags.MercenaryEnfeeble) != 0 && carrier.Monster.CanFight(player)
                        && MonsterAuraStates.TryGetValue(carrier.Monster, out var curseState) && curseState.Enfeeble is { } curse
                        && d2 <= curse.Radius * curse.Radius
                        && (enfeeble is null || curse.Stats.GetValueOrDefault(Stat.EnfeebleDamagePlusPctFinal)
                            < enfeeble.Stats.GetValueOrDefault(Stat.EnfeebleDamagePlusPctFinal)))
                        (enfeebleCaster, enfeeble) = (carrier.Id, curse);
                    if (smotheredCaster == 0 && (carrier.Flags & MonsterAuraFlags.Smothered) != 0
                        && !carrier.Monster.WorldHidden && EmbezzlerAura is { } smothered
                        && d2 <= (double)smothered.Radius * smothered.Radius)
                        smotheredCaster = carrier.Id;
                    if (executionerCaster == 0 && (carrier.Flags & MonsterAuraFlags.Executioner) != 0
                        && !carrier.Monster.WorldHidden && ExecutionerAura is { } executioner
                        && d2 <= (double)executioner.Radius * executioner.Radius)
                        executionerCaster = carrier.Id;
                    if (temporalCaster == 0 && (carrier.Flags & MonsterAuraFlags.Temporal) != 0 && d2 <= TemporalBubbleRadius * TemporalBubbleRadius)
                        temporalCaster = carrier.Id;
                    if (slowTotem == 0 && (carrier.Flags & MonsterAuraFlags.TotemSlow) != 0 && d2 <= 50 * 50)
                        slowTotem = carrier.Id;
                    if (temporalChainsCaster == 0 && (carrier.Flags & MonsterAuraFlags.TemporalChains) != 0
                        && NativeMonsterSkillStats(SkillsFor(player), TemporalChainsEffectOf(carrier.Monster), carrier.Monster.Level) is { } hex
                        && hex.GetValueOrDefault(Stat.CurseApplyAsAura) != 0)
                    {
                        int radius = SkillArea.Radius(22, hex.GetValueOrDefault, spell: true);
                        if (d2 <= (double)radius * radius)
                            (temporalChainsCaster, temporalChainsStats) = (carrier.Id, hex);
                    }
                    if (damageTakenCaster == 0 && (carrier.Flags & MonsterAuraFlags.DamageTaken) != 0
                        && NativeMonsterSkillStats(SkillsFor(player), PopupDamageTakenEffect, carrier.Monster.Level) is { } aura
                        && MapLabyrinthTotems.AuraRadius(aura) is var auraRadius && d2 <= (double)auraRadius * auraRadius)
                        (damageTakenCaster, damageTakenPct) = (carrier.Id, aura.GetValueOrDefault(Stat.BaseDamageTakenPlusPct));
                    if (hazardCaster == 0 && (carrier.Flags & MonsterAuraFlags.MovementHazard) != 0
                        && NativeMonsterSkillStats(SkillsFor(player), MapLabyrinthTotems.MovementEffect, carrier.Monster.Level) is { } daemon
                        && MapLabyrinthTotems.AuraRadius(daemon) is var daemonRadius && d2 <= (double)daemonRadius * daemonRadius)
                        (hazardCaster, hazardStats) = (carrier.Id, daemon);
                    if (siphonSource is null && (carrier.Flags & MonsterAuraFlags.ManaSiphon) != 0
                        && d2 >= ManaSiphonInnerRadius * ManaSiphonInnerRadius && d2 <= ManaSiphonOuterRadius * ManaSiphonOuterRadius)
                        siphonSource = carrier.Monster;
                    if ((carrier.Flags & MonsterAuraFlags.Pride) != 0 && InMonsterPrideRange(d2))
                    {
                        exp ??= PlayerMonsterAuraExposures.GetValue(player, _ => new PlayerAuraExposure());
                        exp.PrideArea = area;
                        var sources = exp.PrideSources ??= [];
                        double entered = sources.TryGetValue(carrier.Monster, out var contact) ? contact.Entered : now;
                        sources[carrier.Monster] = (carrier.Id, entered, now);
                    }
                }
            }
            if (exp?.PrideSources is { Count: > 0 } prideSources)
                foreach (var (source, contact) in prideSources)
                    if (contact.Seen != now) prideSources.Remove(source);
            if (hinderCaster == 0 && temporalCaster == 0 && slowTotem == 0 && temporalChainsCaster == 0 && enfeebleCaster == 0
                && smotheredCaster == 0 && damageTakenCaster == 0 && hazardCaster == 0 && executionerCaster == 0 && siphonSource is null && exp is null)
                continue;
            exp ??= PlayerMonsterAuraExposures.GetValue(player, _ => new PlayerAuraExposure());
            if (FlaskMovementImmune(player, HinderedBuffRow, now)) hinderPct = 0;
            if (hinderPct != exp.HinderPct)
            {
                exp.HinderPct = hinderPct;
                if (hinderPct == 0)
                    _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.HinderHolder));
                else
                {
                    var hinder = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = hinderPct };
                    _ = AreaFrames.Start(() => HoldPlayerDebuff(player, exp.HinderHolder, HinderedBuffRow, hinderCaster, hinder));
                }
            }
            if (temporalCaster != 0 && !exp.Temporal)
            {
                exp.Temporal = true;
                uint caster = temporalCaster;
                _ = AreaFrames.Start(() => HoldPlayerDebuff(player, exp.TemporalHolder, TemporalBubbleBuffRow, caster, TemporalAuraPlayerStats));
            }
            else if (temporalCaster == 0 && exp.Temporal)
            {
                exp.Temporal = false;
                _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.TemporalHolder));
            }
            if (slowTotem != 0 && !exp.TotemSlowed)
            {
                exp.TotemSlowed = true;
                uint caster = slowTotem;
                _ = AreaFrames.Start(() => HoldPlayerDebuff(player, exp.TotemSlowHolder, 136, caster, TotemSlowPlayerStats));
            }
            else if (slowTotem == 0 && exp.TotemSlowed)
            {
                exp.TotemSlowed = false;
                _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.TotemSlowHolder));
            }
            if (smotheredCaster != 0 && !exp.Smothered && EmbezzlerAura is { } smotheredAura)
            {
                exp.Smothered = true;
                _ = AreaFrames.Start(() => HoldPlayerDebuff(player, exp.SmotheredHolder, smotheredAura.Buff,
                    smotheredCaster, smotheredAura.Stats));
            }
            else if (smotheredCaster == 0 && exp.Smothered)
            {
                exp.Smothered = false;
                _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.SmotheredHolder));
            }
            if (damageTakenCaster != 0 && exp.DamageTakenCaster != damageTakenCaster)
            {
                bool replace = exp.DamageTakenCaster != 0;
                exp.DamageTakenCaster = damageTakenCaster;
                uint caster = damageTakenCaster;
                var taken = new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = damageTakenPct };
                _ = AreaFrames.Start(async () =>
                {
                    if (replace) await ReleasePlayerDebuff(player, exp.DamageTakenHolder);
                    if (exp.DamageTakenCaster == caster)
                        await HoldPlayerDebuff(player, exp.DamageTakenHolder, PopupDamageTakenBuffRow, caster, taken);
                });
            }
            else if (damageTakenCaster == 0 && exp.DamageTakenCaster != 0)
            {
                exp.DamageTakenCaster = 0;
                _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.DamageTakenHolder));
            }
            if (hazardCaster != 0 && exp.HazardCaster == 0)
            {
                exp.HazardCaster = hazardCaster;
                uint caster = hazardCaster;
                var shown = new Dictionary<uint, int>
                {
                    [Stat.PctOfLifeToTakeAsDamageOnUsingAMovementSkill] = (hazardStats ?? new Dictionary<uint, int>()).GetValueOrDefault(Stat.PctOfLifeToDealAsDamageOnUsingAMovementSkill),
                    [Stat.PctOfEnergyShieldToTakeAsDamageOnUsingAMovementSkill] = (hazardStats ?? new Dictionary<uint, int>()).GetValueOrDefault(Stat.PctOfEnergyShieldToDealAsDamageOnUsingAMovementSkill),
                };
                _ = AreaFrames.Start(() => HoldPlayerDebuff(player, exp.HazardHolder, PopupHazardBuffRow, caster, shown));
            }
            else if (hazardCaster == 0 && exp.HazardCaster != 0)
            {
                exp.HazardCaster = 0;
                _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.HazardHolder));
            }
            if (executionerCaster != 0 && !exp.Executioner && ExecutionerAura is { } executionerAura)
            {
                exp.Executioner = true;
                _ = AreaFrames.Start(() => HoldPlayerDebuff(player, exp.ExecutionerHolder, executionerAura.Buff,
                    executionerCaster, executionerAura.Stats));
            }
            else if (executionerCaster == 0 && exp.Executioner)
            {
                exp.Executioner = false;
                _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.ExecutionerHolder));
            }
            StepTemporalChainsTotem(player, exp, temporalChainsCaster, temporalChainsStats, now);
            StepMercenaryEnfeebleAura(player, exp, enfeebleCaster, enfeeble, now);
            exp.SiphonSource = player.Immune ? null : siphonSource;
            PublishManaSiphonBlock(player, exp);
            if (exp.SiphonSource is { } siphoner && seconds > 0)
            {
                StepManaSiphonLocked(player, siphoner, exp, seconds, now);
            }
            else if (exp.SiphonDps > 0 || exp.SiphonManaCarry > 0)
            {
                exp.SiphonDps = 0;
                exp.SiphonManaCarry = 0;
                player.Degens[exp] = 0;
            }
        }
    }

    static int AltarHinderPct(SpawnedMonster monster) =>
        monster.Effects[Stat.HinderAuraBehaviourVariation] > 0
            ? monster.Effects[Stat.LocalDisplayNearbyEnemiesMovementSpeedPlusPct] : 0;

    static void StepTemporalChainsTotem(Player player, PlayerAuraExposure exposure, uint caster,
        IReadOnlyDictionary<uint, int>? stats, double now)
    {
        if (caster != 0 && (player.FlaskGrounds.CurseImmune || WitchbaneImmunityActive(player, now)
            || PlayerCurseImmunityAt(player, now, PlayerStatValues(player).GetValueOrDefault)
            || IsGluttonyOfElementsActive(player)))
            caster = 0;
        uint previous = exposure.TemporalChainsCaster;
        bool held = false;
        if (previous == caster && caster != 0 && DebuffsOf.TryGetValue(player, out var debuffs))
            lock (debuffs)
                held = ReferenceEquals(debuffs.GameArea, player.Area)
                    && debuffs.Active.Any(debuff => ReferenceEquals(debuff.Holder, exposure.TemporalChainsHolder));
        if (previous == caster && (caster == 0 || held)) return;
        bool replace = previous != 0 && previous != caster;
        exposure.TemporalChainsCaster = caster;
        _ = AreaFrames.Start(async () =>
        {
            if (replace) await ReleasePlayerDebuff(player, exposure.TemporalChainsHolder);
            if (caster == 0 || stats is null || exposure.TemporalChainsCaster != caster) return;
            await HoldPlayerDebuff(player, exposure.TemporalChainsHolder, TemporalChainsPlayerBuffRow, caster,
                new Dictionary<uint, int>
                {
                    [Stat.TemporalChainsActionSpeedPlusPctFinal] = stats.GetValueOrDefault(Stat.TemporalChainsActionSpeedPlusPctFinal),
                    [Stat.TemporalChainsActionSpeedPlusPctVsRareOrUniqueFinal] = stats.GetValueOrDefault(Stat.TemporalChainsActionSpeedPlusPctVsRareOrUniqueFinal),
                    [Stat.BuffTimePassedPlusPctOtherThanTemporalChains] = stats.GetValueOrDefault(Stat.BuffTimePassedPlusPctOtherThanTemporalChains),
                });
        });
    }

    static void StepMercenaryEnfeebleAura(Player player, PlayerAuraExposure exposure, uint caster,
        MercenaryEnfeebleAura? aura, double now)
    {
        if (caster != 0 && (player.FlaskGrounds.CurseImmune || WitchbaneImmunityActive(player, now)
            || PlayerCurseImmunityAt(player, now, PlayerStatValues(player).GetValueOrDefault)
            || IsGluttonyOfElementsActive(player)))
            caster = 0;
        uint previous = exposure.MercenaryEnfeebleCaster;
        bool held = false;
        if (previous == caster && caster != 0 && DebuffsOf.TryGetValue(player, out var debuffs))
            lock (debuffs)
                held = ReferenceEquals(debuffs.GameArea, player.Area)
                    && debuffs.Active.Any(debuff => ReferenceEquals(debuff.Holder, exposure.MercenaryEnfeebleHolder));
        if (previous == caster && (caster == 0 || held)) return;
        exposure.MercenaryEnfeebleCaster = caster;
        _ = AreaFrames.Start(async () =>
        {
            if (previous != 0 && previous != caster) await ReleasePlayerDebuff(player, exposure.MercenaryEnfeebleHolder);
            if (caster != 0 && aura is not null && exposure.MercenaryEnfeebleCaster == caster)
                await HoldPlayerDebuff(player, exposure.MercenaryEnfeebleHolder, CurseCatalog.All["Enfeeble"].Buff, caster, aura.Stats);
        });
    }

    static bool InMonsterPrideRange(double distanceSquared) =>
        distanceSquared <= AuraCatalog.BaseRadius * AuraCatalog.BaseRadius;

    static double MonsterPrideTakenFactorLocked(Player player, double now) =>
        MonsterPrideTakenFactorLocked(player, player.Walk.Position(now), now);

    static double MonsterPrideTakenFactorLocked(Player player, (int X, int Y) at, double now)
    {
        if (!PlayerMonsterAuraExposures.TryGetValue(player, out var exposure)
            || !ReferenceEquals(exposure.PrideArea, player.Area) || exposure.PrideSources is not { Count: > 0 } sources)
            return 1;
        double more = 0;
        foreach (var (monster, contact) in sources)
        {
            var center = monster.Walk.Position(now);
            double dx = at.X - center.X, dy = at.Y - center.Y;
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.EntranceGrace
                || !InMonsterPrideRange(dx * dx + dy * dy)
                || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(contact.Id), monster))
            {
                sources.Remove(monster);
                continue;
            }
            int min = monster.Effects[Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPct];
            int max = monster.Effects[Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPctMax];
            more = Math.Max(more, AuraCatalog.PridePhysicalMore(min, max, now - contact.Entered));
        }
        return 1 + more / 100;
    }

    // ArchnemesisConsecrate (4039): radius 10 from GroundEffectTypes Consecration, with 30% more radius.
    const double ConsecratedGroundRadius = 13, ConsecratedGroundDuration = 6;
    const int ConsecratedGroundRegen = 120;
    static readonly IReadOnlyDictionary<uint, int> MonsterConsecratedGroundStats =
        new Dictionary<uint, int> { [Stat.LifeRegenerationRatePerMinutePct] = ConsecratedGroundRegen };
    readonly record struct MonsterConsecration((int X, int Y) At, double Ends, uint Visual, double Radius)

    {
        public SpawnedMonster? Source { get; init; }
        public bool GrantsCurseImmunity { get; init; }
        public int RegenPerMinute { get; init; } = ConsecratedGroundRegen;
        public bool Active(GameArea area, double now) => now < Ends && (Source is not { } source
            || source is { Hostile: true, Dead: false, Life: > 0 } && now < source.ExpiresAt
                && (ReferenceEquals(area.Monsters.GetValueOrDefault(source.ObjectId), source)
                    || ReferenceEquals(area.DormantRoster.GetValueOrDefault(source.ObjectId), source)));
        public bool Covers((int X, int Y) at) => Dist(At, at) <= Radius;
    }
    static readonly RuleTable<GameArea, List<MonsterConsecration>> MonsterConsecratedGrounds = new();

    static void PlaceMonsterHolyFlameGroundLocked(Player player, SpawnedMonster source)
    {
        double now = AreaTime(player);
        var stats = GolemData.Skill(SkillsFor(player), MercenaryHolyFlameTotem, source.Level).Stats;
        var effects = source.Effects;
        int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + effects[key]);
        int radius = HolyFlameTotemGroundRadius(Get);
        if (radius <= 0 || source.ExpiresAt <= now) return;
        var area = player.Area;
        var ground = CreateMonsterConsecrationLocked(area, [player], source.Walk.Position(now), now,
            radius, source.ExpiresAt - now);
        MonsterConsecratedGrounds.GetOrCreateValue(area).Add(ground with
        {
            Source = source, GrantsCurseImmunity = Get(Stat.ConsecratedGroundImmuneToCurses) != 0,
        });
    }

    static bool MonsterConsecrationBlocksCurses(GameArea area, SpawnedMonster target, double now)
    {
        if (!target.Hostile || !MonsterConsecratedGrounds.TryGetValue(area, out var grounds)) return false;
        var at = target.Walk.Position(now);
        return grounds.Any(ground => ground.GrantsCurseImmunity && ground.Active(area, now) && ground.Covers(at));
    }

    static bool MonsterConsecratesLocked(SpawnedMonster source, double now)
    {
        var state = MonsterAuraStates.GetValue(source, _ => new MonsterAuraState());
        if (state.ConsecrateAt is not double due)
        {
            if (!source.Aggro || now < state.NextConsecrateAt) return false;
            state.NextConsecrateAt = now + 6;
            state.ConsecrateAt = now + 1;
            return false;
        }
        if (now < due) return false;
        state.ConsecrateAt = null;
        return true;
    }

    static MonsterConsecration CreateMonsterConsecrationLocked(GameArea area, Player[] players, (int X, int Y) at, double now,
        double radius = ConsecratedGroundRadius, double seconds = ConsecratedGroundDuration)
    {
        uint visual = 0;
        if (area.Owned && players.FirstOrDefault(p => !p.Closed && !p.LeavingArea && p.Connection.PlayerSent) is { } viewer
            && GroundKindOf("Consecration") is { } kind)
        {
            visual = viewer.TakeObjectId();
            float scale = kind.ArtRadius > 0 ? (float)(radius * WorldPerCell / kind.ArtRadius) : 1f;
            var ground = new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds)
                { Team = 1, Scale = scale };
            var create = InstanceEntities.CreateObject(visual, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), ground.Blob());
            area.Delta.Add(visual, create, kind: AreaDelta.Kind.Create);
            area.Delta.Add(visual, InstanceProtocol.EnterWakeZone(visual));
        }
        return new(at, now + seconds, visual, radius);
    }

    internal static void SpawnMonsterConsecratedGroundLocked(GameArea area, Player? viewerHint, (int X, int Y) at,
        double radius, double seconds, double now)
    {
        if (radius <= 0 || seconds <= 0 || !double.IsFinite(now)) return;
        Player? viewer = viewerHint;
        if (viewer is null)
            foreach (var (liveArea, view) in AreaFrames.LiveAreas())
                if (ReferenceEquals(liveArea, area)) { viewer = view; break; }
        Player[] players = viewer is not null ? [.. RuleAreaPlayers(viewer)] : [];
        MonsterConsecratedGrounds.GetValue(area, static _ => [])
            .Add(CreateMonsterConsecrationLocked(area, players, at, now, radius, seconds));
    }

    const ushort RejuvenationBuff = 2015, VerdantSporesBuff = 2016;
    const double RejuvenationCharge = 2, RejuvenationCooldown = 8, RejuvenationRadius = 50, RejuvenationDuration = 2;
    const int UniqueRejuvenation = 300, OrdinaryRejuvenation = 1500;
    const string RejuvenationWaveArt = "Metadata/Effects/Spells/monsters_effects/League_Archnemesis/mechanics/rejuvenating_healing_wave.ao";
    static readonly IReadOnlyDictionary<uint, int> UniqueRejuvenationStats =
        new Dictionary<uint, int> { [Stat.LifeRegenerationRatePerMinutePct] = UniqueRejuvenation };
    static readonly IReadOnlyDictionary<uint, int> OrdinaryRejuvenationStats =
        new Dictionary<uint, int> { [Stat.LifeRegenerationRatePerMinutePct] = OrdinaryRejuvenation };
    static readonly IReadOnlyDictionary<uint, int> VerdantSporesStats =
        new Dictionary<uint, int> { [Stat.LifeAndEnergyShieldRecoveryRatePlusPct] = -60 };

    // ExecuteGEAL 126 and 127 release together. Use the daemon's two-second charge window.
    static void StepRejuvenationPulseLocked(GameArea area, Player[] players, IReadOnlyList<(uint Id, SpawnedMonster Monster)> living,
        uint owner, SpawnedMonster source, (int X, int Y) at, double now)
    {
        var state = MonsterAuraStates.GetValue(source, _ => new MonsterAuraState());
        if (state.RecoveryPulseAt is not double due)
        {
            if (!source.Aggro || now < state.NextRecoveryChargeAt) return;
            state.NextRecoveryChargeAt = now + RejuvenationCooldown;
            state.RecoveryPulseAt = now + RejuvenationCharge;
            return;
        }
        if (now < due) return;
        state.RecoveryPulseAt = null;
        if (players.FirstOrDefault(player => !player.Closed && !player.LeavingArea && player.Connection.PlayerSent) is { } viewer)
            _ = AreaFrames.Start(() => ShowContagionSpread(viewer, at, (int)RejuvenationRadius, RejuvenationWaveArt, "Rejuvenation"));
        Buff? uniqueBuff = null, ordinaryBuff = null;
        for (int i = 0; i < living.Count; i++)
        {
            var (id, target) = living[i];
            if (id == owner || !target.Hostile || target.Dead || target.Life == 0 || target.EntranceGrace
                || target.OnNonLethalZero is not null || !InRange(target.Walk.Position(now))) continue;
            bool unique = target.Rarity == MonsterRarity.Unique;
            int perMinute = unique ? UniqueRejuvenation : OrdinaryRejuvenation;
            var recipient = MonsterAuraStates.GetValue(target, _ => new MonsterAuraState());
            recipient.Rejuvenation = (now, now + RejuvenationDuration, perMinute);
            var buff = unique
                ? (uniqueBuff ??= BuffRows.Spec(RejuvenationBuff, 0, UniqueRejuvenationStats, RejuvenationDuration))
                : (ordinaryBuff ??= BuffRows.Spec(RejuvenationBuff, 0, OrdinaryRejuvenationStats, RejuvenationDuration));
            area.Buffs.Set(id, buff);
        }
        foreach (var player in players)
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InGracePeriod(player)
                || !InRange(player.Walk.Position(now))) continue;
            _ = AreaFrames.Start(() => AddPlayerDebuff(player, VerdantSporesBuff, owner, VerdantSporesStats,
                RejuvenationDuration, endsOnDeath: true));
        }

        bool InRange((int X, int Y) point)
        {
            double dx = (double)point.X - at.X, dy = (double)point.Y - at.Y;
            return dx * dx + dy * dy <= RejuvenationRadius * RejuvenationRadius;
        }
    }

    static void ClearEmpireBanner(GameArea area, SpawnedMonster monster, MonsterAuraState state)
    {
        if (!ReferenceEquals(state.BannerArea, area)) return;
        state.BannerArea = null;
        state.AppliedAlliedFlags &= ~MonsterAuraFlags.EmpireBanner;
        area.Buffs.Clear(monster.ObjectId, EmpireBannerBuff);
        ApplyAlliedAuraStatsLocked(area, monster.ObjectId, monster, state.AppliedAlliedFlags, state.AppliedConsecratedRegen);
        monster.PresentationChanged?.Invoke();
    }

    static void ApplyAlliedAuraStatsLocked(GameArea area, uint id, SpawnedMonster m, MonsterAuraFlags flags, int consecratedRegen)
    {
        if (flags == MonsterAuraFlags.None)
        {
            m.RemoveTemporaryStats(AlliedAuraStatsKey);
        }
        else
        {
            var stats = new Dictionary<uint, int>();
            if ((flags & MonsterAuraFlags.Speed) != 0)
            {
                stats[Stat.AttackSpeedPlusPct] = 40;
                stats[Stat.BaseCastSpeedPlusPct] = 40;
                stats[Stat.BaseMovementVelocityPlusPct] = 30;
            }
            if ((flags & MonsterAuraFlags.Damage) != 0)
                stats[Stat.PhysicalDamagePlusPct] = 40;
            if ((flags & MonsterAuraFlags.TotemDamage) != 0)
                stats[Stat.PhysicalDamagePlusPct] = stats.GetValueOrDefault(Stat.PhysicalDamagePlusPct) + 50;
            if ((flags & MonsterAuraFlags.TotemSpeed) != 0)
            {
                stats[Stat.AttackSpeedPlusPct] = stats.GetValueOrDefault(Stat.AttackSpeedPlusPct) + 35;
                stats[Stat.BaseCastSpeedPlusPct] = stats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + 35;
                stats[Stat.BaseMovementVelocityPlusPct] = stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + 75;
            }
            if ((flags & MonsterAuraFlags.EmpireBanner) != 0)
                foreach (var (stat, value) in EmpireBannerStats)
                    stats[stat] = stats.GetValueOrDefault(stat) + value;
            if ((flags & MonsterAuraFlags.HatredBanner) != 0)
                stats[Stat.PhysicalDamagePctToAddAsCold] = 30;
            if ((flags & MonsterAuraFlags.TotemUndying) != 0)
                stats[Stat.CannotDie] = 1;
            if ((flags & MonsterAuraFlags.AccuracyCrit) != 0)
            {
                stats[Stat.AccuracyRatingPlusPct] = 100;
                stats[Stat.CriticalStrikeChancePlusPct] = 300;
            }
            int esPct = (flags & MonsterAuraFlags.EnergyShield40) != 0 ? 40
                : (flags & MonsterAuraFlags.EnergyShield35) != 0 ? 35 : 0;
            if (esPct > 0)
                stats[Stat.MaximumLifePctToAddAsMaximumEnergyShield] = esPct;
            int regenPerMin = consecratedRegen;
            if ((flags & MonsterAuraFlags.TotemRegen) != 0) regenPerMin += 150;
            if (regenPerMin > 0)
                stats[Stat.LifeRegenerationRatePerMinutePct] = regenPerMin;
            m.SetTemporaryStats(AlliedAuraStatsKey, stats);
        }
        RefreshMonsterMaxEnergyShieldLocked(area, id, m);
    }

    static void StepManaSiphonLocked(Player player, SpawnedMonster source, PlayerAuraExposure exp, double seconds, double now)
    {
        // Drain 10% of max mana per second inside the Mana Siphoner ring.
        double manaDrain = player.Pools.Mana * 0.10 * seconds + exp.SiphonManaCarry;
        uint manaLoss = (uint)Math.Truncate(manaDrain);
        exp.SiphonManaCarry = manaDrain - manaLoss;
        if (manaLoss > 0 && player.PlayerMana > 0)
        {
            player.PlayerMana = manaLoss >= player.PlayerMana ? 0 : player.PlayerMana - manaLoss;
            player.Area.Life.Changed(player);
        }
        // Lightning degeneration routed through Player.Degens so recovery, ES, Petrified Blood and PlayerDied all apply.
        double baseDps = (Monsters.BaseDamage(source.Level) ?? 10) * 1.5;
        double mitigated = baseDps * DamageModel.Mitigate(1.0, DamageTakenResistance(player, DamageType.Lightning), MaxResistance(player, DamageType.Lightning))
            * PlayerAilmentDamageTakenFactor(player, now, 0);
        if (mitigated != exp.SiphonDps)
        {
            exp.SiphonDps = mitigated;
            player.Degens.Set(exp, DamageType.Lightning, mitigated);
        }
    }

    // The client steps its mana globe by mana_recovery_per_minute and reads no siphon: on a change the stats go out again,
    // with the rate 0 while the ring blocks mana recovery, and the pools once (ClientStats).
    static void PublishManaSiphonBlock(Player player, PlayerAuraExposure exp)
    {
        bool blocks = SiphonBlocksManaRecovery(player);
        if (blocks == exp.SiphonBlockPublished) return;
        exp.SiphonBlockPublished = blocks;
        if (player.Closed || player.LeavingArea) return;
        _ = AreaFrames.Start(() => SendCharacterStats(player, PlayerStatChange.Panel));
    }

    static void QueueClearPlayerMonsterAuras(Player player)
    {
        if (!PlayerMonsterAuraExposures.TryGetValue(player, out var exp)) return;
        exp.PrideSources?.Clear();
        exp.PrideArea = null;
        if (exp.HinderPct != 0) { exp.HinderPct = 0; _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.HinderHolder)); }
        if (exp.Temporal) { exp.Temporal = false; _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.TemporalHolder)); }
        if (exp.TotemSlowed) { exp.TotemSlowed = false; _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.TotemSlowHolder)); }
        if (exp.Smothered) { exp.Smothered = false; _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.SmotheredHolder)); }
        if (exp.DamageTakenCaster != 0) { exp.DamageTakenCaster = 0; _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.DamageTakenHolder)); }
        if (exp.HazardCaster != 0) { exp.HazardCaster = 0; _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.HazardHolder)); }
        if (exp.Executioner) { exp.Executioner = false; _ = AreaFrames.Start(() => ReleasePlayerDebuff(player, exp.ExecutionerHolder)); }
        StepTemporalChainsTotem(player, exp, 0, null, 0);
        StepMercenaryEnfeebleAura(player, exp, 0, null, 0);
        exp.SiphonSource = null;
        if (exp.SiphonDps > 0) { exp.SiphonDps = 0; player.Degens[exp] = 0; }
        exp.SiphonManaCarry = 0;
        PublishManaSiphonBlock(player, exp);
    }

    /// <summary>Awaited cleanup on <see cref="GameEvents.PlayerLeaving"/> so monster aura debuffs and Mana Siphoner
    /// degens never survive zone transitions or disconnects.</summary>
    public static async Task ClearPlayerMonsterAurasAsync(Player player)
    {
        if (!PlayerMonsterAuraExposures.TryGetValue(player, out var exp)) return;
        exp.PrideSources?.Clear();
        exp.PrideArea = null;
        bool releaseHinder = exp.HinderPct != 0;
        bool releaseSmothered = exp.Smothered;
        exp.Smothered = false;
        bool releaseHazard = exp.HazardCaster != 0;
        exp.HazardCaster = 0;
        bool releaseDamageTaken = exp.DamageTakenCaster != 0;
        exp.DamageTakenCaster = 0;
        bool releaseExecutioner = exp.Executioner;
        exp.Executioner = false;
        bool releaseTemporal = exp.Temporal;
        bool releaseTotemSlow = exp.TotemSlowed;
        bool releaseTemporalChains = exp.TemporalChainsCaster != 0;
        bool releaseEnfeeble = exp.MercenaryEnfeebleCaster != 0;
        exp.MercenaryEnfeebleCaster = 0;
        exp.HinderPct = 0;
        exp.Temporal = false;
        exp.TotemSlowed = false;
        exp.TemporalChainsCaster = 0;
        exp.SiphonSource = null;
        exp.SiphonBlockPublished = false;
        if (exp.SiphonDps > 0) { exp.SiphonDps = 0; player.Degens[exp] = 0; }
        exp.SiphonManaCarry = 0;
        if (releaseHinder) await ReleasePlayerDebuff(player, exp.HinderHolder);
        if (releaseSmothered) await ReleasePlayerDebuff(player, exp.SmotheredHolder);
        if (releaseHazard) await ReleasePlayerDebuff(player, exp.HazardHolder);
        if (releaseDamageTaken) await ReleasePlayerDebuff(player, exp.DamageTakenHolder);
        if (releaseExecutioner) await ReleasePlayerDebuff(player, exp.ExecutionerHolder);
        if (releaseTemporal) await ReleasePlayerDebuff(player, exp.TemporalHolder);
        if (releaseTotemSlow) await ReleasePlayerDebuff(player, exp.TotemSlowHolder);
        if (releaseTemporalChains) await ReleasePlayerDebuff(player, exp.TemporalChainsHolder);
        if (releaseEnfeeble) await ReleasePlayerDebuff(player, exp.MercenaryEnfeebleHolder);
    }

    /// <summary>Enables or clears an encounter-owned proximity shield (e.g. Dominus Ascendant Blood Rain safe bubble)
    /// without applying the Temporal Bubble action-speed slow to players inside the bubble.</summary>
    public static void SetEncounterProximityShield(GameArea area, SpawnedMonster m, int radius)
    {
        var state = MonsterAuraStates.GetValue(m, _ => new MonsterAuraState());
        if (!state.Checked)
        {
            state.CarrierFlags = DetectCarrierFlags(m);
            state.Checked = true;
            if ((state.CarrierFlags & MonsterAuraFlags.Temporal) != 0 && !state.HasTemporalShield)
            {
                state.HasTemporalShield = true;
                AreaTemporalShieldCounts.GetValue(area, _ => new AreaTemporalCounter()).Count++; AnyTemporalShields = true;
            }
        }
        if (radius > 0)
        {
            m.SetTemporaryStats(EncounterProximityShieldKey, new Dictionary<uint, int> { [Stat.CannotBeDamagedByThingsOutsideRadius] = radius });
            m.RebuildStats();
            if (!state.HasEncounterShield)
            {
                state.HasEncounterShield = true;
                AreaTemporalShieldCounts.GetValue(area, _ => new AreaTemporalCounter()).Count++; AnyTemporalShields = true;
            }
        }
        else
        {
            m.RemoveTemporaryStats(EncounterProximityShieldKey);
            m.RebuildStats();
            if (state.HasEncounterShield)
            {
                state.HasEncounterShield = false;
                if (AreaTemporalShieldCounts.TryGetValue(area, out var c) && c.Count > 0) c.Count--;
            }
        }
    }

    /// <summary>Removes the monster's aura sources from the area when it dies or retires.</summary>
    public static void ClearMonsterAuraCarrier(GameArea area, SpawnedMonster m)
    {
        ClearBenevolentGuardianLocked(area, m);
        if (MonsterCastShields.TryGetValue(area, out var shields) && shields.TryGetValue(m.ObjectId, out var shield)
            && ReferenceEquals(shield.Source, m) && shields.Remove(m.ObjectId))
            ClearCastShield(area, m.ObjectId, shield);
        if (!MonsterAuraStates.TryGetValue(m, out var state)) return;
        if (state.BannerArea is not null) ClearEmpireBanner(area, m, state);
        if (state.Spider is not null)
        {
            state.Spider = null;
            area.Buffs.Clear(m.ObjectId, MonsterSpiderAspectBuff, m.ObjectId);
        }
        if ((state.CarrierFlags & MonsterAuraFlags.TotemUndying) != 0 && AreaUndyingTotems.TryGetValue(area, out var sources))
            sources.Remove(m);
        if (state.HasTemporalShield)
        {
            state.HasTemporalShield = false;
            if (AreaTemporalShieldCounts.TryGetValue(area, out var c) && c.Count > 0) c.Count--;
        }
        if (state.HasEncounterShield)
        {
            state.HasEncounterShield = false;
            if (AreaTemporalShieldCounts.TryGetValue(area, out var c) && c.Count > 0) c.Count--;
        }
    }
}
