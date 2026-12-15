using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using static Program;

static class UniqueBeltsFeature
{
    /// <summary>BuffDefinitions row of <c>stolen_mods_buff_experimented</c> ("Replica Headhunter": "You have taken the mods
    /// of a slain Magic Monster for yourself").</summary>
    const ushort MagicBuffRow = 1653;

    // Client BuffDefinitions / BuffVisuals rows for stolen monster auras (verified in BuffDefinitions.dat & BuffTemplates.dat).
    const ushort SpeedAuraBuffRow = 89;          // monster_aura_speed ("Speed Aura", of Haste)
    const ushort PhysicalDamageAuraBuffRow = 88; // monster_aura_large_physical_damage ("Large Physical Damage Aura", of Damaging)
    const ushort AccuracyCritAuraBuffRow = 94;   // monster_aura_accuracy_and_crits ("Accuracy and Crits Aura", of Precision)
    const ushort EnergyShieldAuraBuffRow = 92;   // monster_aura_energy_shield ("Energy Shield Aura", of Discipline)
    const ushort EnergyShieldBubbleBuffRow = 93; // monster_aura_energy_shield_bubble (of Arcane Energy)
    const ushort LifeRegenAuraBuffRow = 90;      // monster_aura_life_regen ("Life Regen Aura", of Recovery)
    const string MagmaBarrierShieldAo = "Metadata/Effects/Spells/monsters_effects/League_Archnemesis/mechanics/flameblood_volatile_shield.ao";
    const string MagmaBarrierExplodeAo = "Metadata/Effects/Spells/monsters_effects/League_Archnemesis/mechanics/flameblood_volatile_shield_explode.ao";
    const string ArcaneBufferBurstAo = "Metadata/Effects/Spells/monsters_effects/League_Archnemesis/mechanics/arcane_guarded_es_burst.ao";
    const ushort BenevolentAuraBuffRow = 135;    // monster_aura_cannot_die (Benevolent Guardian aura visual)
    const ushort BenevolentImmunityBuffRow = 1848; // damage_immune_while_owner_lives
    const ushort HinderAuraSourceBuffRow = 1521; // generic_buff_aura (BuffTemplates 382 MonsterModHinderAura)
    const ushort HinderAuraVisualRow = 1725;     // archnemesis_oppressor (aura_oppressor.epk)
    const ushort HinderDebuffRow = 505;          // hinder (applied to enemies in Hinder aura)
    const ushort TemporalBubbleBuffRow = 2008;   // archnemesis_time_bubble (time_bubble.epk / char_time_bubble.epk)
    const ushort ProximityShieldBuffRow = 236;   // proximity_shield_buff ("Proximity Shield" top-left icon)
    const ushort ManaDonutBuffRow = 2007;        // archnemesis_mana_donut (aura_manadonut.epk / char_aura_manadonut.epk)
    const ushort ExecutionerDebuffRow = 1995;    // archnemesis_executioner ("Executioner's Presence", aura_executioner.epk)
    const ushort DroughtAuraBuffRow = 2006;      // archnemesis_flask_drain ("Drought", aura_dryflask.epk)
    const ushort LivingCrystalsBuffRow = 2004;   // archnemesis_living_crystals ("Living Crystals")
    static readonly ushort[] CycleBuffRows = [2022, 2023, 2024, 2025, 2026]; // Fire, Cold, Lightning, Physical, Chaos Empowerment

    static readonly uint[] SpeedAuraValues = [40, 40, 30];
    static readonly uint[] PhysicalDamageAuraValues = [40];
    static readonly uint[] AccuracyCritAuraValues = [100, 300];
    static readonly uint[] EnergyShieldAuraValues = [40];
    static readonly uint[] LifeRegenAuraValues = [240];
    static readonly uint[] ProximityShieldValues = [32];

    const int ArcaneBufferBurstRadius = 30;       // GeometryAttack 891, Id 914
    const int ArcaneBufferStunDurationPct = 200;  // GrantedEffectStatSets row 7375
    const double ArcaneBufferBurstCooldown = 2.5; // GrantedEffectsPerLevel row 49255
    const int StolenHasteRadius = 50; // BuffTemplates row 63.
    static readonly object ReceivedStolenHaste = new();
    static readonly RuleTable<GameArea, HashSet<uint>> StolenHasteRecipients = new();
    static readonly IReadOnlyDictionary<uint, int> StolenHasteStats = new Dictionary<uint, int>
    {
        [Stat.AttackSpeedPlusPct] = (int)SpeedAuraValues[0],
        [Stat.BaseCastSpeedPlusPct] = (int)SpeedAuraValues[1],
        [Stat.BaseMovementVelocityPlusPct] = (int)SpeedAuraValues[2],
    };

    const string StolenAuraStatsKey = "player_stolen_auras";
    const double ChargePulseInterval = 3.0;
    const double ConsecratedGroundInterval = 4.0; // ArchnemesisConsecrate (GrantedEffects 4039)
    const double ConsecratedGroundDuration = 6.0; // base_skill_effect_duration = 6000 ms
    const int ConsecratedGroundRadius = 30;       // +30% more radius (~30 cells, matches ConsecratedAuraRadius)
    const double ShroudWalkerInterval = 4.0;      // Shroud Walker ("Ambushes"): blink + smoke cloud every ~4 s
    const double ShroudWalkerRadius = 60.0;
    const double ChilledTrailInterval = 1.5;      // Cold Walker trail patch cadence
    const double ExecutionerAuraRadius = 30.0;    // BuffTemplates 371 ArchnemesisExecutioner
    const double EnemyAuraTickInterval = 0.5;
    const double HinderAuraRadius = 30.0;
    const double TemporalAuraRadius = 32.0;
    const double ManaSiphonInnerRadius = 12.0;
    const double ManaSiphonOuterRadius = 35.0;
    const int BenevolentPulseRadius = 50;         // ExecuteGEAL row 109
    const double BenevolentPulseInterval = 6.0;  // GrantedEffectsPerLevel row 70141
    const double BenevolentImmunitySeconds = 5.0;

    static readonly IReadOnlyDictionary<uint, int> BenevolentImmunityStats =
        new Dictionary<uint, int> { [Stat.BaseCannotBeDamaged] = 1 };
    static readonly IReadOnlyDictionary<uint, int> HinderOnlyStats =
        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -30 };
    static readonly IReadOnlyDictionary<uint, int> TemporalOnlyStats =
        new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 25 };
    static readonly IReadOnlyDictionary<uint, int> HinderAndTemporalStats =
        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -30, [Stat.ActionSpeedMinusPct] = 25 };

    sealed class EnemyAuraSources
    {
        public int Hinder;
        public int Temporal;
        public int Executioner;
        public int Flags => (Hinder > 0 ? 1 : 0) | (Temporal > 0 ? 2 : 0) | (Executioner > 0 ? 8 : 0);
    }

    static readonly RuleTable<SpawnedMonster, EnemyAuraSources> EnemyAuras = new();

    /// <summary>A player's modifiers stolen from magic monsters: their own stacks and buff, beside Headhunter's.</summary>
    sealed class MagicStolen
    {
        public readonly StolenMods Mods = new();
        public ushort Buff;
    }
    static readonly RuleTable<Player, MagicStolen> Magic = new();

    /// <summary>Daemon/aura-backed rare/magic monster mods stolen by the player, with their expiration times,
    /// active client buff/visual state, and enemy aura targets.</summary>
    sealed class StolenSpecialState
    {
        public double SpeedAuraUntil;
        public double PhysicalDamageAuraUntil;
        public double AccuracyCritAuraUntil;
        public double EnergyShieldAuraUntil;
        public double EnragingUntil;
        public double ChargedUntil;
        public double RecoveryUntil;
        public double ConsecratedUntil;
        public double HinderUntil;
        public double TemporalUntil;
        public double ManaSiphonUntil;
        public double SoulEaterUntil;
        public double ShroudWalkerUntil;
        public double ExecutionerUntil;
        public double DroughtUntil;
        public double MagmaBarrierUntil;
        public double ArcaneBufferUntil;
        public double NextArcaneBufferBurstAt;
        public double BenevolentUntil;
        public double NextBenevolentPulseAt;
        public readonly List<GolemState.Golem> BenevolentRecipients = [];
        public double CyclingUntil;
        public double ChilledTrailUntil;
        public double LightningMirageUntil;
        public double InfernoBoltUntil;
        public double SnowBoltUntil;
        public double ExplodingCrystalsUntil;
        public double GraspingVinesUntil;
        public double CorruptedBloodUntil;
        public CorruptedBloodOnHit? CorruptingHit;
        public CorruptedBloodOnHit? CorruptingRetaliation;

        // Track last published expiration so buffs refresh on re-steal and clear on expiry without spamming 0x1c1.
        public double ShownSpeedAuraUntil;
        public double ShownPhysicalDamageAuraUntil;
        public double ShownAccuracyCritAuraUntil;
        public double ShownEnergyShieldAuraUntil;
        public double ShownRecoveryUntil;
        public double ShownHinderUntil;
        public double ShownTemporalUntil;
        public double ShownManaSiphonUntil;
        public double ShownExecutionerUntil;
        public double ShownDroughtUntil;
        public double ShownMagmaBarrierUntil;
        public uint MagmaBarrierShieldObject;
        public double ShownArcaneBufferUntil;
        public double ShownBenevolentUntil;
        public double ShownLivingCrystalsUntil;
        public int ShownCycleIndex = -1;

        public double LastChargePulseAt = double.NegativeInfinity;
        public double LastConsecratedPulseAt = double.NegativeInfinity;
        public double LastShroudWalkerAt = double.NegativeInfinity;
        public double LastChilledTrailAt = double.NegativeInfinity;
        public double LastLightningMirageAt = double.NegativeInfinity;
        public double LastInfernoBoltAt = double.NegativeInfinity;
        public double LastSnowBoltAt = double.NegativeInfinity;
        public double LastCrystalsAt = double.NegativeInfinity;
        public double LastMagmaBurstAt = double.NegativeInfinity;
        public double LastAuraTickAt = double.NegativeInfinity;
        public bool AppliedRecovery;
        public bool AppliedTemporal;
        public bool AppliedSoulEater;
        public readonly Dictionary<SpawnedMonster, byte> AffectedMonsters = [];
        public readonly Dictionary<SpawnedMonster, double> SiphonCarry = [];

        public void ClearAllTimers()
        {
            SpeedAuraUntil = PhysicalDamageAuraUntil = AccuracyCritAuraUntil = EnergyShieldAuraUntil = 0;
            EnragingUntil = ChargedUntil = RecoveryUntil = ConsecratedUntil = HinderUntil = TemporalUntil = ManaSiphonUntil = 0;
            SoulEaterUntil = ShroudWalkerUntil = ExecutionerUntil = DroughtUntil = MagmaBarrierUntil = ArcaneBufferUntil = BenevolentUntil = CyclingUntil = ChilledTrailUntil = 0;
            NextArcaneBufferBurstAt = 0;
            LightningMirageUntil = InfernoBoltUntil = SnowBoltUntil = ExplodingCrystalsUntil = GraspingVinesUntil = CorruptedBloodUntil = 0;
            CorruptingHit = CorruptingRetaliation = null;
        }
    }
    static readonly RuleTable<Player, StolenSpecialState> Specials = new();

    /// <summary>Headhunter's kill: the rare's affixes as stacks (StolenMods), when the killer has its stat. Replica
    /// Headhunter's: a magic monster's affixes, on its chance ("X% chance when you Kill a Magic Monster to gain its
    /// Modifiers for 60 seconds"), as 60 s stacks of their own, shown with their own buff.</summary>
    internal static void StealMonsterMods(Player player, SpawnedMonster m)
    {
        if (m.Rarity is not (MonsterRarity.Rare or MonsterRarity.Magic) || !m.Mods.Affixes.Any() || player.PlayerLife == 0) return;
        var stats = CharacterPlayerStats(player);
        var catalog = ItemsFor(player).Mods;
        double now = AreaTime(player);
        if (m.Rarity == MonsterRarity.Magic)
        {
            if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.GainMagicMonsterModsOnKillPctChance), 100, AreaRng(player)))
            {
                Magic.GetValue(player, _ => new()).Mods.Steal(m.Mods, catalog, now);
                RecordStolenSpecials(player, StolenMods.EligibleAffixes(m.Mods, catalog), catalog, now, StolenMods.Seconds);
            }
            return;
        }
        var random = AreaRng(player);
        var map = MapModsOf(player);
        if (stats.GetValueOrDefault(StolenMods.SourceStat) > 0)
        {
            player.StolenMods.Steal(m.Mods, catalog, now);
            RecordStolenSpecials(player, StolenMods.EligibleAffixes(m.Mods, catalog), catalog, now, StolenMods.Seconds);
        }
        // A timed grant applies even without the independent chance to steal for 20 seconds.
        else if (map is not null)
        {
            int ms = map.Get(Stat.MapPlayersGainRareMonsterModsOnKillMs);
            if (RandomRolls.Chance(map.Get(Stat.MapPlayersGainRareMonsterModsOnKillPctChance), 100, random))
                ms = Math.Max(ms, 20_000);
            if (ms > 0)
            {
                double seconds = ms / 1000.0;
                player.StolenMods.Steal(m.Mods, catalog, now, seconds);
                RecordStolenSpecials(player, StolenMods.EligibleAffixes(m.Mods, catalog), catalog, now, seconds);
            }
        }
        int randomCount = stats.GetValueOrDefault(StolenMods.RandomSourceStat);
        int randomMs = Math.Max(stats.GetValueOrDefault(Stat.Gain1RandomRareMonsterModOnKillMs),
            map?.Get(Stat.MapPlayersGain1RandomRareMonsterModOnKillMs) ?? 0);
        if (randomMs == 20_000) randomCount = ActorScale.Saturate((long)randomCount + 1);
        else if (randomMs > 0) StealRandomSpecials(1, randomMs / 1000d);
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.Gain1RareMonsterModsOnKillFor20SecondsPct), 100, random))
            randomCount = ActorScale.Saturate((long)randomCount + 1);
        StealRandomSpecials(randomCount, seconds: 20);
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.Gain1RareMonsterModOnKillFor10SecondsPctChance), 100, random))
            StealRandomSpecials(1, seconds: 10);

        void StealRandomSpecials(int count, double seconds)
        {
            var selected = player.StolenMods.StealRandom(m.Mods, catalog, count, now, random, seconds);
            RecordStolenSpecials(player, selected, catalog, now, seconds);
        }
    }

    static void RecordStolenSpecials(Player player, IEnumerable<ItemMod> affixes, ModCatalog catalog, double now, double seconds)
    {
        double until = now + seconds;
        StolenSpecialState? state = null;
        foreach (var affix in affixes)
        {
            if (catalog.ByHash(affix.Hash) is not { } row) continue;
            switch (row.Id)
            {
                case "MonsterModSpeedAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.SpeedAuraUntil = Math.Max(state.SpeedAuraUntil, until);
                    break;
                case "MonsterModPhysicalDamageAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.PhysicalDamageAuraUntil = Math.Max(state.PhysicalDamageAuraUntil, until);
                    break;
                case "MonsterModAccuracyAndCritAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.AccuracyCritAuraUntil = Math.Max(state.AccuracyCritAuraUntil, until);
                    break;
                case "MonsterModEnergyShieldAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.EnergyShieldAuraUntil = Math.Max(state.EnergyShieldAuraUntil, until);
                    break;
                case "MonsterModFrenzied":
                    state ??= Specials.GetValue(player, _ => new());
                    state.EnragingUntil = Math.Max(state.EnragingUntil, until);
                    break;
                case "MonsterModGainCharges":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ChargedUntil = Math.Max(state.ChargedUntil, until);
                    break;
                case "MonsterModHealingAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.RecoveryUntil = Math.Max(state.RecoveryUntil, until);
                    break;
                case "MonsterModConsecratedGround":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ConsecratedUntil = Math.Max(state.ConsecratedUntil, until);
                    break;
                case "MonsterModHinderAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.HinderUntil = Math.Max(state.HinderUntil, until);
                    break;
                case "MonsterModTemporalAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.TemporalUntil = Math.Max(state.TemporalUntil, until);
                    break;
                case "MonsterModManaSiphonAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ManaSiphonUntil = Math.Max(state.ManaSiphonUntil, until);
                    break;
                case "MonsterModSoulEater":
                    state ??= Specials.GetValue(player, _ => new());
                    state.SoulEaterUntil = Math.Max(state.SoulEaterUntil, until);
                    break;
                case "MonsterModShroudWalker":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ShroudWalkerUntil = Math.Max(state.ShroudWalkerUntil, until);
                    break;
                case "MonsterModPreventRecoveryAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ExecutionerUntil = Math.Max(state.ExecutionerUntil, until);
                    break;
                case "MonsterModRemoveFlaskChargeAura":
                    state ??= Specials.GetValue(player, _ => new());
                    state.DroughtUntil = Math.Max(state.DroughtUntil, until);
                    break;
                case "MonsterModMagmaBarrier":
                    state ??= Specials.GetValue(player, _ => new());
                    state.MagmaBarrierUntil = Math.Max(state.MagmaBarrierUntil, until);
                    global::Game.GrantStolenMagmaBarrier(player, now);
                    break;
                case "MonsterModEnergyShieldStunNova":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ArcaneBufferUntil = Math.Max(state.ArcaneBufferUntil, until);
                    break;
                case "MonsterModBenevolentGuardian":
                    state ??= Specials.GetValue(player, _ => new());
                    state.BenevolentUntil = Math.Max(state.BenevolentUntil, until);
                    break;
                case "MonsterModDamageTypeCycling":
                    state ??= Specials.GetValue(player, _ => new());
                    state.CyclingUntil = Math.Max(state.CyclingUntil, until);
                    break;
                case "MonsterModChilledGroundTrail":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ChilledTrailUntil = Math.Max(state.ChilledTrailUntil, until);
                    break;
                case "MonsterModLightningMirage":
                    state ??= Specials.GetValue(player, _ => new());
                    state.LightningMirageUntil = Math.Max(state.LightningMirageUntil, until);
                    break;
                case "MonsterModInfernoBolt":
                    state ??= Specials.GetValue(player, _ => new());
                    state.InfernoBoltUntil = Math.Max(state.InfernoBoltUntil, until);
                    break;
                case "MonsterModSnowBolt":
                    state ??= Specials.GetValue(player, _ => new());
                    state.SnowBoltUntil = Math.Max(state.SnowBoltUntil, until);
                    break;
                case "MonsterModExplodingCrystals":
                    state ??= Specials.GetValue(player, _ => new());
                    state.ExplodingCrystalsUntil = Math.Max(state.ExplodingCrystalsUntil, until);
                    break;
                case "MonsterModGraspingVines":
                    state ??= Specials.GetValue(player, _ => new());
                    state.GraspingVinesUntil = Math.Max(state.GraspingVinesUntil, until);
                    break;
                case "MonsterModCorruptedBlood":
                    state ??= Specials.GetValue(player, _ => new());
                    if (until < state.CorruptedBloodUntil) break;
                    var bloodStats = row.Stats.Zip(affix.Values).ToDictionary(stat => stat.First.Id, stat => stat.Second);
                    state.CorruptingHit = CorruptedBloodOnHit.From(stat => bloodStats.GetValueOrDefault(stat));
                    state.CorruptingRetaliation = state.CorruptingHit is { } hit ? hit with
                    {
                        AverageHitPercentPerMinute = bloodStats.GetValueOrDefault(Stat.BaseCorruptBloodWhenHitPctAverageDamageToDealPerMinutePerStack),
                    } : null;
                    state.CorruptedBloodUntil = until;
                    break;
            }
        }
    }

    /// <summary>The character's stat sources with the modifiers it stole (CharacterStatSources).</summary>
    internal static Dictionary<uint, int> WithStolenMods(Player player, Dictionary<uint, int> sources)
    {
        // Every player stat build passes here: an empty set of stacks returns before Stats() groups anything.
        bool rare = player.StolenMods.Count > 0;
        bool fromMagic = Magic.TryGetValue(player, out var stolenMagic) && stolenMagic.Mods.Count > 0;
        bool hasSpecial = Specials.TryGetValue(player, out var special);
        double now = hasSpecial ? AreaTime(player) : 0;
        bool recovery = hasSpecial && special!.RecoveryUntil > now;
        bool soulEater = hasSpecial && special!.SoulEaterUntil > now;
        if (!rare && !fromMagic && !recovery && !soulEater) return sources;

        var magic = fromMagic ? stolenMagic!.Mods : null;
        var stolen = rare ? player.StolenMods.Stats(magic) : magic?.Stats();
        int StolenVal(uint key) => stolen?.GetValueOrDefault(key) ?? 0;

        var stats = new Dictionary<uint, int>(sources);
        void Add(uint key, int value)
        {
            if (value != 0) stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
        }

        if (stolen is not null)
            foreach (var (stat, value) in stolen)
                Add(stat, value);

        // MonsterModTemporalAura's enemy debuff is present at most once in the merged stolen stats.
        if (StolenVal(Stat.CannotBeDamagedByThingsOutsideRadius) > 0)
        {
            Add(Stat.ActionSpeedMinusPct, -25);
            Add(Stat.DebuffTimePassedPlusPct, 40);
            Add(Stat.BaseCooldownSpeedPlusPct, 60);
        }

        // Daemon self-buffs: of Recovery (4%/s life regen), Soul Eater (activates native SoulEater.cs).
        if (recovery) Add(Stat.LifeRegenerationRatePerMinutePct, 240);
        if (soulEater) stats[Stat.MapPlayerConsumeNearbySouls] = 1;

        // Strip enemy-only aura penalties from MonsterModPreventRecoveryAura (Executioner's Presence) and
        // MonsterModRemoveFlaskChargeAura (of Drought) so stealing them never caps the player's recovery or drains flasks.
        if (StolenVal(Stat.ArchnemesisCannotRecoverLifeOrEnergyShieldAbovePct) is int capRecovery and not 0)
            Add(Stat.ArchnemesisCannotRecoverLifeOrEnergyShieldAbovePct, -capRecovery);
        if (StolenVal(Stat.FlaskChargesRecoveredPer3Seconds) is int flaskDrain and < 0)
            Add(Stat.FlaskChargesRecoveredPer3Seconds, -flaskDrain);

        // Enrages on Low Life conditional monster stats: fold onto their plain stats when the player is on Low Life.
        if (player.PlayerLife > 0 && player.PlayerLife * 2L <= player.Pools.Life)
        {
            Add(Stat.DamagePlusPct, StolenVal(Stat.DamagePlusPctWhenOnLowLife));
            Add(Stat.AttackSpeedPlusPct, StolenVal(Stat.AttackSpeedPlusPctWhenOnLowLife));
            Add(Stat.BaseCastSpeedPlusPct, StolenVal(Stat.CastSpeedPlusPctWhenOnLowLife));
            Add(Stat.BaseMovementVelocityPlusPct, StolenVal(Stat.MovementVelocityPlusPctWhenOnLowLife));
        }

        // Defensive elemental-resistant monster mods use base_self_*_duration_-% (MonsterModResistantToCold stores -80
        // for 80% reduced freeze duration; MonsterModResistantToFire stores +80 for 80% reduced ignite duration).
        // PlayerElementalAilments reads self_*_duration_-% (positive = reduced duration), so fold them here.
        if (StolenVal(Stat.BaseSelfFreezeDurationMinusPct) is int freezeDur and not 0)
            Add(Stat.SelfFreezeDurationMinusPct, Math.Abs(freezeDur));
        if (StolenVal(Stat.BaseSelfIgniteDurationMinusPct) is int igniteDur and not 0)
            Add(Stat.SelfIgniteDurationMinusPct, Math.Abs(igniteDur));
        if (StolenVal(Stat.BaseSelfChillDurationMinusPct) is int chillDur and not 0)
            Add(Stat.SelfChillDurationMinusPct, Math.Abs(chillDur));
        if (StolenVal(Stat.BaseSelfShockDurationMinusPct) is int shockDur and not 0)
            Add(Stat.SelfShockDurationMinusPct, Math.Abs(shockDur));

        return stats;
    }

    /// <summary>A rolled hit with Headhunter's "increased damage with hits against rare monsters" (Replica Headhunter's
    /// against magic monsters), plus stolen Executioner (<c>hit_damage_+%_per_10%_missing_enemy_life</c>). It joins the
    /// character's global increased damage; the hit's other increases (physical, spell …) are already in the roll and are
    /// not separated here, so with those it counts for a little more than the game's sum would.</summary>
    internal static DamagePacket WithDamageVsRarity(IReadOnlyDictionary<uint, int> player, SpawnedMonster m, DamagePacket rolled)
    {
        uint? key = m.Rarity switch
        {
            MonsterRarity.Rare => Stat.DamagePlusPctVsRareMonsters,
            MonsterRarity.Magic => Stat.DamagePlusPctVsMagicMonsters,
            _ => null,
        };
        long bonus = key is uint statKey && player.GetValueOrDefault(statKey) is > 0 and var against ? against : 0;
        if (player.GetValueOrDefault(Stat.HitDamagePlusPctPer10PctMissingEnemyLife) is > 0 and var per10 && m.MaxLife > 0)
        {
            int missingSteps = (int)((m.MaxLife - Math.Min(m.Life, m.MaxLife)) * 10 / m.MaxLife);
            bonus += (long)per10 * missingSteps;
        }
        if (bonus <= 0) return rolled;
        int increased = Math.Max(0, player.GetValueOrDefault(Stat.DamagePlusPct));
        return rolled.Scale((100.0 + increased + bonus) / (100.0 + increased));
    }

    /// <summary>Clears stolen aura visuals and monster temporary stats for every player on module unload.</summary>
    internal static void ClearAllStolenAuras()
    {
        var hasteByArea = StolenHasteRecipients.Select(kv =>
        {
            uint[] ids;
            lock (kv.Value) ids = [.. kv.Value];
            return (Area: kv.Key, Ids: ids);
        }).ToArray();
        var players = Specials.Select(kv => kv.Key).ToArray();

        foreach (var player in players)
        {
            global::Game.ClearStolenMagmaBarrier(player);
            ClearStolenAuras(player, unloading: true);
        }
        // RuleTable disposal clears StolenHasteRecipients on unload, so deferred per-player cleanup would see an
        // empty table. Release ReceivedStolenHaste directly so peers never retain the buff or pin this assembly.
        foreach (var (area, ids) in hasteByArea)
            foreach (uint id in ids)
                area.RemoveStatBuff(new EntityId(id), ReceivedStolenHaste);
    }

    /// <summary>Clears any player stolen aura buffs/visuals and monster temporary stats (on death, area leave, disconnect, or unload).</summary>
    internal static void ClearStolenAuras(Player player) => ClearStolenAuras(player, unloading: false);

    static void ClearStolenAuras(Player player, bool unloading)
    {
        if (!Specials.TryGetValue(player, out var state)) return;
        if (player.Area is not { } area)
        {
            state.ClearAllTimers();
            foreach (var (monster, flags) in state.AffectedMonsters)
            {
                if (unloading) ForceClearMonsterAuraStats(monster, flags);
                else UpdateMonsterAuraStats(monster, flags, 0);
            }
            state.AffectedMonsters.Clear();
            state.SiphonCarry.Clear();
            state.BenevolentRecipients.Clear();
            state.NextBenevolentPulseAt = 0;
            global::Game.ClearStolenMagmaBarrier(player);
            return;
        }
        if (!area.Owned && player.Frames.Running)
        {
            area.Defer(_ => ClearStolenAurasLocked(player, state, unloading));
            return;
        }
        ClearStolenAurasLocked(player, state, unloading);
    }

    static void ClearStolenAurasLocked(Player player, StolenSpecialState state, bool unloading)
    {
        using (global::Game.ProjectileMutation(player, advance: false))
        {
            state.ClearAllTimers();
            global::Game.ClearStolenMagmaBarrier(player);
            SyncStolenAuraBuffs(player, state, double.PositiveInfinity);
            state.AppliedRecovery = state.AppliedTemporal = state.AppliedSoulEater = false;
            state.LastConsecratedPulseAt = state.LastShroudWalkerAt = state.LastChilledTrailAt = double.NegativeInfinity;
            state.SiphonCarry.Clear();
            ClearBenevolentMinions(player, state);
            if (state.AffectedMonsters.Count == 0) return;
            foreach (var (monster, flags) in state.AffectedMonsters)
                ClearMonsterAura(player, monster, flags, unloading);
            state.AffectedMonsters.Clear();
        }
    }

    static void ClearMonsterAura(Player player, SpawnedMonster monster, byte flags, bool unloading = false)
    {
        if (unloading) ForceClearMonsterAuraStats(monster, flags);
        else UpdateMonsterAuraStats(monster, flags, 0);
        if (monster.ObjectId == 0) return;
        if ((flags & 1) != 0) player.Area.Buffs.Clear(monster.ObjectId, HinderDebuffRow, player.Id);
        if ((flags & 2) != 0) player.Area.Buffs.Clear(monster.ObjectId, TemporalBubbleBuffRow, player.Id);
        if ((flags & 4) != 0) player.Area.Buffs.Clear(monster.ObjectId, ManaDonutBuffRow, player.Id);
        if ((flags & 8) != 0) player.Area.Buffs.Clear(monster.ObjectId, ExecutionerDebuffRow, player.Id);
    }

    static void ForceClearMonsterAuraStats(SpawnedMonster monster, int flags)
    {
        EnemyAuras.Remove(monster);
        if ((flags & 8) != 0) global::Game.SetMonsterExecutionerLimited(monster, false);
        if ((flags & 3) != 0)
        {
            monster.RemoveTemporaryStats(StolenAuraStatsKey);
            monster.RebuildStats();
        }
    }

    static void UpdateMonsterAuraStats(SpawnedMonster monster, int previous, int current)
    {
        if (((previous ^ current) & 11) == 0) return;

        var sources = EnemyAuras.GetOrCreateValue(monster);
        int before = sources.Flags;
        if (((previous ^ current) & 1) != 0) sources.Hinder = Math.Max(0, sources.Hinder + ((current & 1) != 0 ? 1 : -1));
        if (((previous ^ current) & 2) != 0) sources.Temporal = Math.Max(0, sources.Temporal + ((current & 2) != 0 ? 1 : -1));
        if (((previous ^ current) & 8) != 0) sources.Executioner = Math.Max(0, sources.Executioner + ((current & 8) != 0 ? 1 : -1));

        int after = sources.Flags;
        if (((before ^ after) & 8) != 0) global::Game.SetMonsterExecutionerLimited(monster, (after & 8) != 0);
        if (after == 0) EnemyAuras.Remove(monster);

        if (((before ^ after) & 3) == 0) return;
        int speed = after & 3;
        if (speed == 0)
            monster.RemoveTemporaryStats(StolenAuraStatsKey);
        else
            monster.SetTemporaryStats(StolenAuraStatsKey, speed switch
            {
                1 => HinderOnlyStats,
                2 => TemporalOnlyStats,
                _ => HinderAndTemporalStats,
            });
        monster.RebuildStats();
    }

    /// <summary>Publishes and clears the top-left buff icons and character aura visuals for stolen monster auras.</summary>
    static void SyncStolenAuraBuffs(Player player, StolenSpecialState state, double now)
    {
        var buffs = player.Area.Buffs;
        uint id = player.Id;

        bool hasteWasShown = state.ShownSpeedAuraUntil > 0;
        SyncAlliedAura(SpeedAuraBuffRow, SpeedAuraValues, state.SpeedAuraUntil, ref state.ShownSpeedAuraUntil);
        bool hasteShown = state.ShownSpeedAuraUntil > 0;
        if (hasteShown != hasteWasShown) SyncStolenHasteZone(player, hasteShown);
        SyncAlliedAura(PhysicalDamageAuraBuffRow, PhysicalDamageAuraValues, state.PhysicalDamageAuraUntil, ref state.ShownPhysicalDamageAuraUntil);
        SyncAlliedAura(AccuracyCritAuraBuffRow, AccuracyCritAuraValues, state.AccuracyCritAuraUntil, ref state.ShownAccuracyCritAuraUntil);
        SyncAlliedAura(EnergyShieldAuraBuffRow, EnergyShieldAuraValues, state.EnergyShieldAuraUntil, ref state.ShownEnergyShieldAuraUntil);
        SyncAlliedAura(LifeRegenAuraBuffRow, LifeRegenAuraValues, state.RecoveryUntil, ref state.ShownRecoveryUntil);

        // of Hindering: aura ring around character (BuffTemplates 382: row 1521 with Visual 1725).
        SyncSingleBuff(HinderAuraSourceBuffRow, null, auraSource: true, visual: HinderAuraVisualRow,
            state.HinderUntil, ref state.ShownHinderUntil);

        // Temporal: time_bubble.epk dome around character (row 2008 AuraSource) + Proximity Shield top-left icon (row 236).
        bool temporalActive = state.TemporalUntil > now;
        if (temporalActive && state.TemporalUntil != state.ShownTemporalUntil)
        {
            uint u68 = Buff.Seconds(state.TemporalUntil - now);
            buffs.Set(id, new(TemporalBubbleBuffRow, id, U68: u68, AuraSource: true, DisplayState: 0));
            buffs.Set(id, new(ProximityShieldBuffRow, id, Values: ProximityShieldValues, U68: u68));
            state.ShownTemporalUntil = state.TemporalUntil;
        }
        else if (!temporalActive && state.ShownTemporalUntil > 0)
        {
            buffs.Clear(id, TemporalBubbleBuffRow, id, auraSource: true);
            buffs.Clear(id, ProximityShieldBuffRow, id);
            state.ShownTemporalUntil = 0;
        }

        // Siphoning (Mana Donut): aura_manadonut.epk ring around character (row 2007 AuraSource).
        SyncSingleBuff(ManaDonutBuffRow, null, auraSource: true, visual: null,
            state.ManaSiphonUntil, ref state.ShownManaSiphonUntil);

        // Executioner's Presence: aura_executioner.epk ring around character (row 1995 AuraSource).
        SyncSingleBuff(ExecutionerDebuffRow, null, auraSource: true, visual: null,
            state.ExecutionerUntil, ref state.ShownExecutionerUntil);

        // Drought Bringer: aura_dryflask.epk ring around character (row 2006 AuraSource).
        SyncSingleBuff(DroughtAuraBuffRow, null, auraSource: true, visual: null,
            state.DroughtUntil, ref state.ShownDroughtUntil);

        // Show the shield only until the borrowed guard is spent or expires. Row 2005 would collide with skill guards.
        double magmaUntil = global::Game.StolenMagmaBarrierUntil(player, now);
        if (magmaUntil > 0 && magmaUntil != state.ShownMagmaBarrierUntil)
        {
            state.ShownMagmaBarrierUntil = magmaUntil;
            if (state.MagmaBarrierShieldObject == 0)
            {
                uint shieldObj = player.TakeObjectId();
                state.MagmaBarrierShieldObject = shieldObj;
                var pat = player.Walk.Position(now);
                var fx = new EffectObject(pat.X, pat.Y, MagmaBarrierShieldAo) { Parent = id };
                _ = AreaFrames.Start(async () =>
                {
                    if (await global::Game.SendWorldCreate(player, shieldObj,
                        InstanceEntities.CreateObject(shieldObj, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), fx.Blob()),
                        "0x02bb Magma Barrier shield"))
                        await global::Game.SendWorldRecord(player, shieldObj, InstanceProtocol.EnterWakeZone(shieldObj), "Magma Barrier wake");
                });
            }
        }
        else if (magmaUntil == 0 && (state.ShownMagmaBarrierUntil > 0 || state.MagmaBarrierShieldObject != 0))
        {
            state.ShownMagmaBarrierUntil = 0;
            if (state.MagmaBarrierShieldObject is uint oldShield and not 0)
            {
                state.MagmaBarrierShieldObject = 0;
                _ = AreaFrames.Start(() => global::Game.SendWorldRemoval(player, oldShield, "remove Magma Barrier shield"));
            }
        }

        // Arcane Buffer ("of Arcane Energy"): Energy Shield bubble around character + icon (row 93).
        SyncAlliedAura(EnergyShieldBubbleBuffRow, EnergyShieldAuraValues, state.ArcaneBufferUntil, ref state.ShownArcaneBufferUntil);

        // Benevolent Guardian: golden aura ring around character (row 135 AuraSource).
        SyncSingleBuff(BenevolentAuraBuffRow, null, auraSource: true, visual: null,
            state.BenevolentUntil, ref state.ShownBenevolentUntil);

        // Living Crystals ("Crystalline"): top-left buff icon (row 2004).
        SyncSingleBuff(LivingCrystalsBuffRow, null, auraSource: false, visual: null,
            state.ExplodingCrystalsUntil, ref state.ShownLivingCrystalsUntil);

        // Cycling Damage Reduction ("of Cycling"): cycles Fire/Cold/Lightning/Physical/Chaos Empowerment every 5 s.
        int cycleIndex = state.CyclingUntil > now ? (int)(Math.Floor(now / 5.0) % CycleBuffRows.Length) : -1;
        if (cycleIndex != state.ShownCycleIndex)
        {
            if (state.ShownCycleIndex >= 0) buffs.Clear(id, CycleBuffRows[state.ShownCycleIndex], id);
            if (cycleIndex >= 0)
                buffs.Set(id, new(CycleBuffRows[cycleIndex], id, U68: Buff.Seconds(Math.Min(5.0, state.CyclingUntil - now))));
            state.ShownCycleIndex = cycleIndex;
        }

        void SyncAlliedAura(ushort row, uint[] values, double until, ref double shown)
        {
            bool active = until > now;
            if (active && until != shown)
            {
                uint u68 = Buff.Seconds(until - now);
                buffs.Set(id, new(row, id, Values: values, U68: u68, AuraSource: true, DisplayState: 0));
                buffs.Set(id, new(row, id, Values: values, U68: u68));
                shown = until;
            }
            else if (!active && shown > 0)
            {
                buffs.Clear(id, row, id, auraSource: true);
                buffs.Clear(id, row, id);
                shown = 0;
            }
        }

        void SyncSingleBuff(ushort row, uint[]? values, bool auraSource, ushort? visual, double until, ref double shown)
        {
            bool active = until > now;
            if (active && until != shown)
            {
                uint u68 = Buff.Seconds(until - now);
                buffs.Set(id, new(row, id, Values: values, U68: u68, Visual: visual, AuraSource: auraSource,
                    DisplayState: auraSource ? (byte)0 : null));
                shown = until;
            }
            else if (!active && shown > 0)
            {
                buffs.Clear(id, row, id, auraSource: auraSource);
                shown = 0;
            }
        }
    }

    static void SyncStolenHasteZone(Player source, bool active)
    {
        if (source.Area is not { } area) return;
        if (active && global::Game.InTown(source)) return;
        global::Game.SyncZones(source, source.Id, ZoneKind.StolenHaste,
            active ? [(SpeedAuraBuffRow, StolenHasteRadius, (0, 0))] : [],
            new(global::Game.ReachesPlayersBut(source.Id), new EntityId(source.Id), id =>
            {
                double now = AreaTime(source);
                bool inside = StolenHasteActive(source, now)
                    && global::Game.InZone(source, source.Id, ZoneKind.StolenHaste, SpeedAuraBuffRow, id.Value);
                if (inside) area.Buffs.Set(id.Value, new(SpeedAuraBuffRow, source.Id, Values: SpeedAuraValues));
                else area.Buffs.Clear(id.Value, SpeedAuraBuffRow, source.Id);
                RefreshStolenHasteRecipient(source, area, id.Value, now);
            }));
        RefreshStolenHasteRecipient(source, area, source.Id, AreaTime(source));
    }

    static bool StolenHasteActive(Player player, double now) => !player.Closed && !player.LeavingArea
        && player.PlayerLife > 0 && Specials.TryGetValue(player, out var state) && state.SpeedAuraUntil > now;

    static void RefreshStolenHasteRecipient(Player source, GameArea area, uint id, double now)
    {
        var peers = source.Frames.Players();
        var recipient = peers.FirstOrDefault(p => p.Id == id);
        // The wearer's own copy already comes from stolen mod stats. Overlapping monster auras add at most one copy.
        bool receives = recipient is { PlayerLife: > 0 } && !StolenHasteActive(recipient, now)
            && peers.Any(p => p.Id != id && StolenHasteActive(p, now)
                && global::Game.InZone(source, p.Id, ZoneKind.StolenHaste, SpeedAuraBuffRow, id));
        var applied = StolenHasteRecipients.GetValue(area, _ => []);
        var entity = new EntityId(id);
        bool changed;
        lock (applied)
            changed = receives ? applied.Add(id) : applied.Remove(id);
        if (!changed) return;
        if (receives) area.SetStatBuff(entity, ReceivedStolenHaste, StolenHasteStats);
        else area.RemoveStatBuff(entity, ReceivedStolenHaste);
    }

    // Every frame (GameEvents.AreaTick): Mageblood's flasks and the stolen modifiers of Headhunter, Replica
    // Headhunter and Inspired Learning. On the tick rather than a loop of the module's own, so a reload's new module steps them from its first tick
    // and the old one stops.
    internal static async Task StepUniqueBeltEffects(Player player)
    {
        try
        {
            foreach (var packet in StepMagebloodBuffs(player))
                await Send(player, packet, "0x01c1/0x01c2 Mageblood flask buff");
            double now = AreaTime(player);
            bool dead = player.PlayerLife == 0;
            bool rare = player.StolenMods.Step(now, dead, out var belt, out var jewel) is not null;
            var fromMagic = Magic.TryGetValue(player, out var m) ? m : null;
            StolenMods.Buff magic = default;
            bool magicChanged = fromMagic?.Mods.Step(now, dead, out magic, out _) is not null;
            bool specialStatChanged = await StepStolenSpecials(player, now, dead);
            if (!rare && !magicChanged && !specialStatChanged) return;
            List<byte[]> packets = [];
            RecomputePoolsAndSpeed(player);
            player.Area.Life.Changed(player);
            if (rare)
            {
                Update(ref player.StolenModsBuff, StolenMods.BuffRow, belt);
                Update(ref player.InspiredLearningBuff, StolenMods.InspiredLearningBuffRow, jewel);
            }
            if (magicChanged) Update(ref fromMagic!.Buff, MagicBuffRow, magic);
            foreach (var packet in packets)
                await global::Game.SendWorldRecord(player, player.Id, packet, "stolen modifier buff");
            await SendCharacterStats(player, PlayerStatChange.Build);

            void Update(ref ushort instance, ushort row, StolenMods.Buff state)
            {
                instance = (ushort)(state.Count > 0 ? 1 : 0);
                if (state.Count > 0)
                    player.Area.Buffs.Set(player.Id, new(row, player.Id, U68: Buff.Seconds(state.Remaining), Stacks: (ushort)state.Count));
                else player.Area.Buffs.Clear(player.Id, row, player.Id);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} unique belts: {ex.Message}");
        }
    }

    static async Task<bool> StepStolenSpecials(Player player, double now, bool dead)
    {
        // The map grants Shroud Walker without a prior kill. Recheck its scope without extending a stolen timer.
        bool mapShroud = !dead && MapModsOf(player)?.Get(Stat.MapPlayersHaveShroudWalker) > 0;
        if (!Specials.TryGetValue(player, out var state))
        {
            if (!mapShroud) return false;
            state = Specials.GetValue(player, _ => new());
        }
        if (dead)
        {
            bool hadStats = state.AppliedRecovery || state.AppliedTemporal || state.AppliedSoulEater;
            ClearStolenAuras(player);
            return hadStats;
        }

        SyncStolenAuraBuffs(player, state, now);
        StepBenevolentMinions(player, state, now);

        bool recovery = state.RecoveryUntil > now;
        bool temporal = state.TemporalUntil > now;
        bool soulEater = state.SoulEaterUntil > now;
        bool statChanged = recovery != state.AppliedRecovery || temporal != state.AppliedTemporal
            || soulEater != state.AppliedSoulEater;
        state.AppliedRecovery = recovery;
        state.AppliedTemporal = temporal;
        state.AppliedSoulEater = soulEater;

        // Consecrated Ground (MonsterModConsecratedGround / ConsecrateDaemon): drop a real 6 s, radius-30 patch every 4 s.
        if (state.ConsecratedUntil > now && now - state.LastConsecratedPulseAt >= ConsecratedGroundInterval)
        {
            state.LastConsecratedPulseAt = now;
            await global::Game.CreateConsecratedGround(player, player.Walk.Position(now),
                ConsecratedGroundRadius, ConsecratedGroundDuration);
        }

        // Shroud Walker ("Ambushes" / MonsterModShroudWalker): blink onto a nearby hostile enemy every ~4 s + Smoke Cloud.
        if ((mapShroud || state.ShroudWalkerUntil > now) && now - state.LastShroudWalkerAt >= ShroudWalkerInterval)
        {
            (int X, int Y)? ambushAt = null;
            using (global::Game.ProjectileMutation(player, advance: false))
            {
                var pat = player.Walk.Position(now);
                double bestD2 = ShroudWalkerRadius * ShroudWalkerRadius;
                foreach (var (_, monster) in player.Area.Monsters)
                {
                    if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.EntranceGrace
                        || monster.WorldHidden || monster.Invulnerable || monster.OwnerId is not null) continue;
                    var mat = monster.Walk.Position(now);
                    double dx = mat.X - pat.X, dy = mat.Y - pat.Y;
                    double d2 = dx * dx + dy * dy;
                    if (d2 >= 64 && d2 <= bestD2) { ambushAt = mat; bestD2 = d2; }
                }
                if (ambushAt is { } targetAt)
                {
                    state.LastShroudWalkerAt = now;
                    player.Walk.Teleport(targetAt.X, targetAt.Y, now);
                }
            }
            if (ambushAt is { } bestAt)
            {
                await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, bestAt.X, bestAt.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    $"0x01b7 Shroud Walker ambush to ({bestAt.X}, {bestAt.Y})");
                await global::Game.CreatePlayerGround(player, FlaskGrounds.Kind.SmokeCloud, bestAt, 18, 4.0);
            }
        }

        // Cold Walker (MonsterModChilledGroundTrail): drop a Chilled Ground patch behind you while moving.
        if (state.ChilledTrailUntil > now && player.Walk.Moving(now) && now - state.LastChilledTrailAt >= ChilledTrailInterval)
        {
            state.LastChilledTrailAt = now;
            await global::Game.CreatePlayerGround(player, FlaskGrounds.Kind.ChilledGround, player.Walk.Position(now), 14, 4.0);
        }

        // Enraging (MonsterModFrenzied) & Charged (MonsterModGainCharges): pulse charges every 3 s.
        bool enraging = state.EnragingUntil > now;
        bool charged = state.ChargedUntil > now;
        if ((enraging || charged) && now - state.LastChargePulseAt >= ChargePulseInterval)
        {
            state.LastChargePulseAt = now;
            var charges = global::Game.ChargesOf(player);
            if (enraging) charges.Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, 1, "Enraging"));
            if (charged) charges.Enqueue(new ChargeEvent.Grant((ChargeType)AreaRng(player).Next(3), 1, "Charged"));
        }

        // Enemy-affecting stolen auras: of Hindering, Temporal, Siphoning, Executioner (stepped every 0.5 s).
        bool hinder = state.HinderUntil > now;
        bool siphon = state.ManaSiphonUntil > now;
        bool executioner = state.ExecutionerUntil > now;
        if ((hinder || temporal || siphon || executioner || state.AffectedMonsters.Count > 0)
            && now - state.LastAuraTickAt >= EnemyAuraTickInterval)
        {
            double dt = double.IsNegativeInfinity(state.LastAuraTickAt)
                ? EnemyAuraTickInterval : Math.Clamp(now - state.LastAuraTickAt, 0.05, 1.0);
            state.LastAuraTickAt = now;
            await StepStolenEnemyAuras(player, state, now, dt, hinder, temporal, siphon, executioner);
        }

        return statChanged;
    }

    static void StepBenevolentMinions(Player player, StolenSpecialState state, double now)
    {
        bool active = state.BenevolentUntil > now;
        if (active ? now < state.NextBenevolentPulseAt : state.NextBenevolentPulseAt == 0) return;
        using var mutation = global::Game.ProjectileMutation(player, advance: false);
        ClearBenevolentMinions(player, state);
        if (!active) return;
        state.NextBenevolentPulseAt = now + BenevolentPulseInterval;
        double duration = Math.Min(BenevolentImmunitySeconds, state.BenevolentUntil - now);
        var origin = player.Walk.Position(now);
        foreach (var minion in player.Golems.All.Values.Concat(player.Summons.Fighters.Values).Concat(player.Reservations.Fighters.Values))
        {
            var target = minion.Monster;
            if (target.Dead || target.Life == 0 || target.Effects[Stat.MonsterAlliesCannotTakeDamagePulseOwner] != 0
                || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(minion.Id), target)) continue;
            var at = target.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            if (dx * dx + dy * dy > BenevolentPulseRadius * BenevolentPulseRadius) continue;
            global::Game.AddMinionStatBuff(player, minion, state, BenevolentImmunityBuffRow, player.Id,
                BenevolentImmunityStats, duration);
            state.BenevolentRecipients.Add(minion);
        }
    }

    static void ClearBenevolentMinions(Player player, StolenSpecialState state)
    {
        foreach (var minion in state.BenevolentRecipients)
            global::Game.RemoveMinionStatBuffs(player, minion, state);
        state.BenevolentRecipients.Clear();
        state.NextBenevolentPulseAt = 0;
    }

    static async Task StepStolenEnemyAuras(Player player, StolenSpecialState state, double now, double dt,
        bool hinder, bool temporal, bool siphon, bool executioner)
    {
        var pat = player.Walk.Position(now);
        const double h2 = HinderAuraRadius * HinderAuraRadius;
        const double t2 = TemporalAuraRadius * TemporalAuraRadius;
        const double e2 = ExecutionerAuraRadius * ExecutionerAuraRadius;
        const double sIn2 = ManaSiphonInnerRadius * ManaSiphonInnerRadius;
        const double sOut2 = ManaSiphonOuterRadius * ManaSiphonOuterRadius;

        List<(uint Id, SpawnedMonster Monster, int Damage)>? siphonTicks = null;
        double baseSiphonDps = siphon ? (Monsters.BaseDamage(player.Pools.Level) ?? 10) * 1.5 : 0;

        using (global::Game.ProjectileMutation(player, advance: false))
        {
            foreach (var (id, m) in player.Area.Monsters)
            {
                if (!m.Hostile || m.Dead || m.Life == 0 || m.EntranceGrace)
                {
                    if (state.AffectedMonsters.Remove(m, out byte oldFlags))
                        ClearMonsterAura(player, m, oldFlags);
                    state.SiphonCarry.Remove(m);
                    continue;
                }
                var at = m.Walk.Position(now);
                double dx = at.X - pat.X, dy = at.Y - pat.Y;
                double d2 = dx * dx + dy * dy;

                byte flags = 0;
                if (hinder && d2 <= h2) flags |= 1;
                if (temporal && d2 <= t2) flags |= 2;
                bool inSiphonRing = siphon && !m.Invulnerable && d2 >= sIn2 && d2 <= sOut2;
                if (inSiphonRing) flags |= 4;
                if (executioner && d2 <= e2) flags |= 8;

                byte prev = state.AffectedMonsters.GetValueOrDefault(m);
                if (flags != prev)
                {
                    UpdateMonsterAuraStats(m, prev, flags);

                    if (flags == 0) state.AffectedMonsters.Remove(m);
                    else state.AffectedMonsters[m] = flags;

                    // Sync debuff visuals on the monster entity.
                    if ((flags & 1) != (prev & 1))
                    {
                        if ((flags & 1) != 0) player.Area.Buffs.Set(id, new(HinderDebuffRow, player.Id));
                        else player.Area.Buffs.Clear(id, HinderDebuffRow, player.Id);
                    }
                    if ((flags & 2) != (prev & 2))
                    {
                        if ((flags & 2) != 0) player.Area.Buffs.Set(id, new(TemporalBubbleBuffRow, player.Id));
                        else player.Area.Buffs.Clear(id, TemporalBubbleBuffRow, player.Id);
                    }
                    if ((flags & 4) != (prev & 4))
                    {
                        if ((flags & 4) != 0) player.Area.Buffs.Set(id, new(ManaDonutBuffRow, player.Id));
                        else player.Area.Buffs.Clear(id, ManaDonutBuffRow, player.Id);
                    }
                    if ((flags & 8) != (prev & 8))
                    {
                        if ((flags & 8) != 0) player.Area.Buffs.Set(id, new(ExecutionerDebuffRow, player.Id));
                        else player.Area.Buffs.Clear(id, ExecutionerDebuffRow, player.Id);
                    }
                }

                if (inSiphonRing)
                {
                    double mitigated = baseSiphonDps * dt * global::Game.MonsterDotTaken(m, DamageType.Lightning, now);
                    double total = mitigated + state.SiphonCarry.GetValueOrDefault(m);
                    int whole = (int)Math.Truncate(total);
                    state.SiphonCarry[m] = total - whole;
                    if (whole > 0) (siphonTicks ??= []).Add((id, m, whole));
                }
                else if (state.SiphonCarry.Count > 0)
                {
                    state.SiphonCarry.Remove(m);
                }
            }

            if (!hinder && !temporal && !siphon && !executioner && state.AffectedMonsters.Count > 0)
            {
                foreach (var (monster, oldFlags) in state.AffectedMonsters)
                    ClearMonsterAura(player, monster, oldFlags);
                state.AffectedMonsters.Clear();
            }
            if (!siphon && state.SiphonCarry.Count > 0) state.SiphonCarry.Clear();
        }

        if (siphonTicks is not null)
            foreach (var (id, m, damage) in siphonTicks)
                await global::Game.ApplyPlayerAuraDot(player, id, m, damage, DamageType.Lightning);
    }

    /// <summary>Stolen on-hit monster mods triggered when the player hits a monster (Grasping Vines, Corrupted Blood).</summary>
    internal static void OnPlayerHitMonster(Player player, uint targetId, SpawnedMonster m, double now)
    {
        if (player.PlayerLife == 0 || !m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable) return;
        if (!Specials.TryGetValue(player, out var state)) return;
        if (state.GraspingVinesUntil > now)
            global::Game.AddMonsterGraspingVineLocked(m, now);
        if (state.CorruptedBloodUntil > now)
            global::Game.ApplyStolenCorruptedBloodLocked(player, targetId, m, state.CorruptingHit);
    }

    internal static void OnPlayerHitEnergyShieldDepleted(Player player, double now)
    {
        if (!Specials.TryGetValue(player, out var state) || state.ArcaneBufferUntil <= now
            || state.NextArcaneBufferBurstAt > now) return;

        state.NextArcaneBufferBurstAt = now + ArcaneBufferBurstCooldown;
        var area = player.Area;
        var origin = player.Walk.Position(now);

        _ = AreaFrames.Start(async () =>
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !ReferenceEquals(player.Area, area)) return;
            var targets = new List<(uint Id, SpawnedMonster Target)>();
            using (global::Game.ProjectileMutation(player, advance: false))
            {
                double knockbackAt = AreaTime(player);
                var stats = global::Game.PlayerStatValues(player);
                var random = AreaRng(player);
                foreach (var (id, target) in area.Monsters)
                {
                    if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.EntranceGrace) continue;
                    var at = target.Walk.Position(knockbackAt);
                    double dx = at.X - origin.X, dy = at.Y - origin.Y;
                    if (dx * dx + dy * dy > ArcaneBufferBurstRadius * ArcaneBufferBurstRadius) continue;
                    global::Game.KnockbackOnHitLocked(player, target, stats, null, knockbackAt, random, origin, guaranteed: true);
                    targets.Add((id, target));
                }
            }
            // A positive stun input selects the guaranteed recovery without applying life damage.
            var stun = new StunHit(1, DurationPct: ArcaneBufferStunDurationPct, Guaranteed: true);
            var effect = ShowStolenBurst(player, origin, ArcaneBufferBurstAo, "Stolen Arcane Energy", 0.35);
            await Task.WhenAll(targets.Select(t => global::Game.SendMonsterFlinch(player, t.Id, t.Target, stun, log: false)).Append(effect));
        });
    }

    /// <summary>Stolen when-hit retaliation mods triggered when an enemy hits the player (Lightning Mirage, Inferno Bolt,
    /// Snow Bolt, Living Crystals, Magma Barrier eruption, Corrupted Blood).</summary>
    internal static void OnMonsterHitPlayer(Player player, uint attackerId, SpawnedMonster attacker, double now)
    {
        if (player.PlayerLife == 0 || !attacker.Hostile || attacker.Dead || attacker.Life == 0 || attacker.Invulnerable) return;
        if (!Specials.TryGetValue(player, out var state)) return;
        double baseDmg = (Monsters.BaseDamage(player.Pools.Level) ?? 10) * 3.0;

        if (state.LightningMirageUntil > now && now - state.LastLightningMirageAt >= 1.5)
        {
            state.LastLightningMirageAt = now;
            var at = attacker.Walk.Position(now);
            _ = AreaFrames.Start(() => StolenRetaliationBurst(player, at, 18, DamageType.Lightning, baseDmg, "Stolen Lightning Mirage"));
        }
        if (state.InfernoBoltUntil > now && now - state.LastInfernoBoltAt >= 2.0)
        {
            state.LastInfernoBoltAt = now;
            var at = attacker.Walk.Position(now);
            _ = AreaFrames.Start(() => StolenRetaliationBurst(player, at, 16, DamageType.Fire, baseDmg, "Stolen Inferno Bolt"));
        }
        if (state.SnowBoltUntil > now && now - state.LastSnowBoltAt >= 2.0)
        {
            state.LastSnowBoltAt = now;
            var at = attacker.Walk.Position(now);
            _ = AreaFrames.Start(() => StolenRetaliationBurst(player, at, 16, DamageType.Cold, baseDmg, "Stolen Snow Bolt"));
        }
        if (state.ExplodingCrystalsUntil > now && now - state.LastCrystalsAt >= 2.0)
        {
            state.LastCrystalsAt = now;
            var at = attacker.Walk.Position(now);
            _ = AreaFrames.Start(() => StolenRetaliationBurst(player, at, 18, DamageType.Physical, baseDmg, "Stolen Living Crystals"));
        }
        if (state.MagmaBarrierUntil > now && now - state.LastMagmaBurstAt >= 2.5)
        {
            state.LastMagmaBurstAt = now;
            var at = player.Walk.Position(now);
            _ = AreaFrames.Start(() => StolenRetaliationBurst(player, at, 22, DamageType.Fire, baseDmg * 1.25, "Stolen Magma Barrier", MagmaBarrierExplodeAo));
        }
        if (state.CorruptedBloodUntil > now)
            global::Game.ApplyStolenCorruptedBloodLocked(player, attackerId, attacker, state.CorruptingRetaliation);
    }

    static async Task StolenRetaliationBurst(Player player, (int X, int Y) center, double radius, DamageType type, double rawDamage, string label, string? effectAo = null)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        double now = AreaTime(player);
        if (effectAo is not null)
            await ShowStolenBurst(player, center, effectAo, label, 1.5);
        double r2 = radius * radius;
        var hits = new List<(uint Id, SpawnedMonster Monster, int Damage)>();
        using (global::Game.ProjectileMutation(player, advance: false))
        {
            foreach (var (id, m) in player.Area.Monsters)
            {
                if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable || m.EntranceGrace) continue;
                var pos = m.Walk.Position(now);
                double dx = pos.X - center.X, dy = pos.Y - center.Y;
                if (dx * dx + dy * dy > r2) continue;
                double mitigated = rawDamage * DamageModel.Mitigate(1.0, m.Effects.Resistance(type), MonsterModEffects.MaxResistance);
                int whole = (int)Math.Round(mitigated);
                if (whole > 0) hits.Add((id, m, whole));
            }
        }
        foreach (var (id, m, dmg) in hits)
            if (!m.Dead && m.Life > 0)
                await HitMonster(player, id, m, dmg, label, log: false);
    }

    static async Task ShowStolenBurst(Player player, (int X, int Y) center, string effectAo, string label, double duration)
    {
        uint fxId = player.TakeObjectId();
        var fx = new EffectObject(center.X, center.Y, effectAo);
        if (!await global::Game.SendWorldCreate(player, fxId,
            InstanceEntities.CreateObject(fxId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), fx.Blob()),
            $"0x02bb {label} effect")) return;
        await global::Game.SendWorldRecord(player, fxId, InstanceProtocol.EnterWakeZone(fxId), $"{label} wake");
        global::Game.RemoveAfterDelay(player, fxId, duration, $"0x{InstanceProtocol.RemoveObjectId:x4} remove {label} effect");
    }
}
