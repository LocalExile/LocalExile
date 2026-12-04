using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class Wave12PlayerState
    {
        public double NextArmourEvasionRegenAt = double.NegativeInfinity;
        public double NextLifeRegenPulseAt = double.NegativeInfinity;
        public double ChannelStartAt = double.NegativeInfinity;
        public int ChannelChargesGranted;
        public double AdrenalineUntil = double.NegativeInfinity;
        public readonly List<double> RetaliationUsesAt = [];
        public readonly List<double> SuppressedHitsAt = [];
        public double LastEsRechargeStartAt = double.NegativeInfinity;
    }

    static readonly Store<Player, Wave12PlayerState> Wave12Players = new();
    static Wave12PlayerState Wave12Of(Player player) => Wave12Players.GetValue(player, static _ => new());

    static readonly string[] Wave12RangedArmourInputs = ["armour", "defend_pct"],
        Wave12ArmEvaRegenInputs = ["armour", "evasion", "pct"],
        Wave12PhysHitEsInputs = ["phys_taken", "pct"],
        Wave12ChaosSelfLossInputs = ["pool", "pct"],
        Wave12FreezePermDmgInputs = ["per_sec", "seconds_frozen"],
        Wave12FortifyExpLifeInputs = ["per_stack", "stacks_lost"],
        Wave12MineTakenInputs = ["per_mine", "active_mines"],
        Wave12MineDealtInputs = ["per_mine", "active_mines"],
        Wave12StunAdrenInputs = ["stun_ms", "ms_per_100"],
        Wave12WarcryRageInputs = ["power", "per_5"];

    static (int Version, Formula? RangedArmour, Formula? ArmEvaRegen, Formula? PhysHitEs, Formula? ChaosSelfLoss,
        Formula? FreezePermDmg, Formula? FortifyExpLife, Formula? MineTaken, Formula? MineDealt,
        Formula? StunAdren, Formula? WarcryRage) _wave12Formulas =
        (-1, null, null, null, null, null, null, null, null, null, null);

    static (int Version, Formula? RangedArmour, Formula? ArmEvaRegen, Formula? PhysHitEs, Formula? ChaosSelfLoss,
        Formula? FreezePermDmg, Formula? FortifyExpLife, Formula? MineTaken, Formula? MineDealt,
        Formula? StunAdren, Formula? WarcryRage) Wave12Formulas()
    {
        var cached = _wave12Formulas;
        int v = Quantities.Version;
        if (cached.Version == v) return cached;
        cached = (v,
            Quantities.For("wave12_ranged_armour_effective", Wave12RangedArmourInputs, inDoubles: true),
            Quantities.For("wave12_armour_evasion_regen_life", Wave12ArmEvaRegenInputs, inDoubles: true),
            Quantities.For("wave12_phys_hit_es_recovery", Wave12PhysHitEsInputs, inDoubles: true),
            Quantities.For("wave12_chaos_skill_self_loss", Wave12ChaosSelfLossInputs),
            Quantities.For("wave12_freeze_permanent_damage_pct", Wave12FreezePermDmgInputs),
            Quantities.For("wave12_fortify_expire_life_recovery", Wave12FortifyExpLifeInputs),
            Quantities.For("wave12_mine_aura_damage_taken_pct", Wave12MineTakenInputs),
            Quantities.For("wave12_mine_aura_enemy_damage_pct", Wave12MineDealtInputs),
            Quantities.For("wave12_stun_adrenaline_seconds", Wave12StunAdrenInputs, inDoubles: true),
            Quantities.For("wave12_warcry_rage_from_power", Wave12WarcryRageInputs));
        _wave12Formulas = cached;
        return cached;
    }

    // ---- 10 Table-Driven Formulas (Formula Wave 14) ----

    public static double ComputeRangedArmourEffective(double armour, int defendPct)
    {
        double code = Math.Max(0d, armour) * Math.Max(0, defendPct) / 100d;
        return Wave12Formulas().RangedArmour is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [armour, defendPct])) : code;
    }

    public static double ComputeArmourEvasionRegenLife(double armour, double evasion, int pct)
    {
        double code = Math.Max(0d, armour + evasion) * Math.Max(0, pct) / 100d;
        return Wave12Formulas().ArmEvaRegen is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [armour, evasion, pct])) : code;
    }

    public static double ComputePhysHitEsRecovery(double physTaken, int pct)
    {
        double code = Math.Max(0d, physTaken) * Math.Max(0, pct) / 100d;
        return Wave12Formulas().PhysHitEs is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [physTaken, pct])) : code;
    }

    public static int ComputeChaosSkillSelfLoss(uint pool, int pct)
    {
        int code = (int)((long)pool * Math.Clamp(pct, 0, 100) / 100L);
        return Wave12Formulas().ChaosSelfLoss is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [pool, pct])), 0, int.MaxValue) : code;
    }

    public static int ComputeFreezePermanentDamagePct(int perSec, int secondsFrozen)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perSec) * Math.Max(0, secondsFrozen), 0, int.MaxValue);
        return Wave12Formulas().FreezePermDmg is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perSec, secondsFrozen])), 0, int.MaxValue) : code;
    }

    public static int ComputeFortifyExpireLifeRecovery(int perStack, int stacksLost)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perStack) * Math.Max(0, stacksLost), 0, int.MaxValue);
        return Wave12Formulas().FortifyExpLife is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perStack, stacksLost])), 0, int.MaxValue) : code;
    }

    public static int ComputeMineAuraDamageTakenPct(int perMine, int activeMines)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perMine) * Math.Max(0, activeMines), 0, 10);
        return Wave12Formulas().MineTaken is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perMine, activeMines])), 0, 10) : code;
    }

    public static int ComputeMineAuraEnemyDamagePct(int perMine, int activeMines)
    {
        int code = (int)Math.Clamp((long)Math.Min(0, perMine) * Math.Max(0, activeMines), -10, 0);
        return Wave12Formulas().MineDealt is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perMine, activeMines])), -10, 0) : code;
    }

    public static double ComputeStunAdrenalineSeconds(double stunMs, int msPer100)
    {
        double code = Math.Max(0d, stunMs) / 100d * Math.Max(0, msPer100) / 1000d;
        return Wave12Formulas().StunAdren is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [stunMs, msPer100])) : code;
    }

    public static int ComputeWarcryRageFromPower(int power, int per5)
    {
        int code = (Math.Max(0, power) / 5) * Math.Max(0, per5);
        return Wave12Formulas().WarcryRage is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [power, per5])), 0, int.MaxValue) : code;
    }

    // ---- Armour, Evasion, Energy Shield & Defence Masteries ----

    public static double EffectiveArmourAgainstRangedAttack(IReadOnlyDictionary<uint, int> stats, double armour, bool rangedAttack) =>
        rangedAttack && stats.GetValueOrDefault(Stat.DefendWithPctArmourAgainstRangedAttacks) is > 0 and int pct
            ? ComputeRangedArmourEffective(armour, pct) : armour;

    public static double StepArmourEvasionLifeRegenPulseLocked(Player player, IReadOnlyDictionary<uint, int> stats,
        double armour, double evasion, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.Every4SecondsRegeneratePctOfArmourAndEvasionAsLifeOver1Second);
        if (pct <= 0) return 0;
        var st = Wave12Of(player);
        if (now < st.NextArmourEvasionRegenAt) return 0;
        st.NextArmourEvasionRegenAt = now + 4.0;
        return ComputeArmourEvasionRegenLife(armour, evasion, pct);
    }

    public static int ArmourBonusIfNotHitRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool hitRecently) =>
        !hitRecently ? stats.GetValueOrDefault(Stat.ArmourPlusPctIfYouHaventBeenHitRecently) : 0;

    public static (bool PoisonImmune, bool BleedImmune) HelmetArmourEvasionImmunities(IReadOnlyDictionary<uint, int> stats,
        int helmetArmour, int helmetEvasion) =>
        (stats.GetValueOrDefault(Stat.ImmuneToPoisonIfHelmetGrantsHigherEvasionThanArmour) != 0 && helmetEvasion > helmetArmour,
         stats.GetValueOrDefault(Stat.ImmuneToBleedingIfHelmetGrantsHigherArmourThanEvasion) != 0 && helmetArmour > helmetEvasion);

    public static double EnergyShieldRecoveryFromPhysicalHit(IReadOnlyDictionary<uint, int> stats, double physicalTaken) =>
        stats.GetValueOrDefault(Stat.RecoverPctEnergyShieldOver1SecondWhenYouTakePhysicalDamageFromEnemyHits) is > 0 and int pct
            ? ComputePhysHitEsRecovery(physicalTaken, pct) : 0;

    public static int EvasionWhileHavingEnergyShieldPct(IReadOnlyDictionary<uint, int> stats, uint currentEs) =>
        currentEs > 0 ? stats.GetValueOrDefault(Stat.EvasionRatingPlusPctWhileYouHaveEnergyShield) : 0;

    public static int EsRecoveryRateIfNotHitRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool hitRecently) =>
        !hitRecently ? stats.GetValueOrDefault(Stat.EnergyShieldRecoveryRatePlusPctIfNotHitRecently) : 0;

    public static (int EsPct, int EsRechargePct) JewelleryEvasionModBonuses(IReadOnlyDictionary<uint, int> stats,
        bool bothRingsHaveEvasion, bool amuletHasEvasion) =>
        (bothRingsHaveEvasion ? stats.GetValueOrDefault(Stat.EnergyShieldPlusPctIfBothRingsHaveEvasionMod) : 0,
         amuletHasEvasion ? stats.GetValueOrDefault(Stat.EnergyShieldRechargePlusPctIfAmuletHasEvasionMod) : 0);

    public static void NoteEsRechargeStartedLocked(Player player, double now) =>
        Wave12Of(player).LastEsRechargeStartAt = now;

    public static int EvasionIfEsRechargeStartedRecentlyPct(Player player, IReadOnlyDictionary<uint, int> stats, double now) =>
        Wave12Players.TryGetValue(player, out var st) && now - st.LastEsRechargeStartAt <= 2.0
            ? stats.GetValueOrDefault(Stat.EvasionRatingPlusPctIfEnergyShieldRechargeStartedInPast2Seconds) : 0;

    public static int MaximumLifeIfNoLifeTagsOnBodyArmourPct(IReadOnlyDictionary<uint, int> stats, bool bodyArmourHasLifeMod) =>
        !bodyArmourHasLifeMod ? stats.GetValueOrDefault(Stat.MaximumLifePlusPctIfNoLifeTagsOnBodyArmour) : 0;

    // ---- Stance, Weapon, Dual Wield, Shield, Staff & Two-Hand Masteries ----

    public static (bool RemoveDamagingAilments, int CooldownBonusMs) StanceSwapMasteryParams(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.RemoveDamagingAilmentsOnSwappingStance) != 0,
         stats.GetValueOrDefault(Stat.StanceSwapCooldownModifierMs));

    public static int BloodStanceDamageIncreasePct(IReadOnlyDictionary<uint, int> stats, bool inBloodStance) =>
        inBloodStance ? stats.GetValueOrDefault(Stat.DamagePlusPctWhileInBloodStance) : 0;

    public static int ClawStealthIfHitRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool hitWithClawRecently) =>
        hitWithClawRecently ? stats.GetValueOrDefault(Stat.StealthPlusPctIfHaveHitWithClawRecently) : 0;

    public static int DaggerSuppressionChancePct(IReadOnlyDictionary<uint, int> stats, int equippedDaggers) =>
        Math.Max(0, equippedDaggers) * stats.GetValueOrDefault(Stat.SpellSuppressionChancePctPerEquippedDagger);

    public static bool RollDualWieldBlockElusive(IReadOnlyDictionary<uint, int> stats, bool dualWielding, Random rng) =>
        dualWielding && stats.GetValueOrDefault(Stat.ChanceToGainElusiveWhenYouBlockWhileDualWieldingPct) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng);

    public static int AttackBlockIfNotBlockedRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool blockedRecently) =>
        !blockedRecently ? stats.GetValueOrDefault(Stat.ChanceToBlockAttackDamageIfNotBlockedRecentlyPct) : 0;

    public static bool MaceAndSceptreHitsCrush(IReadOnlyDictionary<uint, int> stats, bool usingMaceOrSceptre) =>
        usingMaceOrSceptre && stats.GetValueOrDefault(Stat.HitsFromMacesAndSceptresCrushEnemies) != 0;

    public static int DoubleAttackDamageChanceSlowWeaponPct(IReadOnlyDictionary<uint, int> stats, double attackTimeSeconds) =>
        attackTimeSeconds > 1.0
            ? stats.GetValueOrDefault(Stat.ChanceToDealDoubleAttackDamagePctIfAttackTimeLongerThan1Second) : 0;

    public static bool StunsHaveCullingStrike(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.StunsHaveCullingStrike) != 0;

    public static int AreaOfEffectIfCritRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool critRecently) =>
        critRecently ? stats.GetValueOrDefault(Stat.AreaOfEffectPlusPctIfHaveCritRecently) : 0;

    public static (int AvoidStunPct, int AvoidAilmentsPct) ShieldAvoidanceMasteries(IReadOnlyDictionary<uint, int> stats, bool holdingShield) =>
        holdingShield
            ? (stats.GetValueOrDefault(Stat.AvoidStunPctWhileHoldingShield),
               stats.GetValueOrDefault(Stat.AvoidAilmentsPctWhileHoldingShield))
            : (0, 0);

    public static int StaffDefencesBonusPct(IReadOnlyDictionary<uint, int> stats, bool wieldingStaff) =>
        wieldingStaff ? stats.GetValueOrDefault(Stat.DefencesPlusPctWhileWieldingStaff) : 0;

    public static int BlockIfStunnedEnemyRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool stunnedEnemyRecently) =>
        stunnedEnemyRecently ? stats.GetValueOrDefault(Stat.ChanceToBlockAttackDamageIfStunnedAnEnemyRecentlyPlusPct) : 0;

    public static int StaffRedBlueSocketLifeManaPct(IReadOnlyDictionary<uint, int> stats, bool staffHasRedAndBlue) =>
        staffHasRedAndBlue ? stats.GetValueOrDefault(Stat.MaximumLifeAndManaPlusPctIfRedAndBlueSocketOnStaff) : 0;

    public static int SwordOffHandAccuracy(IReadOnlyDictionary<uint, int> stats, bool wieldingSword, int mainHandAccuracy, int offHandAccuracy) =>
        wieldingSword && stats.GetValueOrDefault(Stat.OffHandAccuracyEqualToMainHandAccuracyWhileWieldingSword) != 0
            ? mainHandAccuracy : offHandAccuracy;

    public static int TwoHandRedGreenArmourEvasionPct(IReadOnlyDictionary<uint, int> stats, bool mainHandHasRedAndGreen) =>
        mainHandHasRedAndGreen ? stats.GetValueOrDefault(Stat.ArmourAndEvasionPlusPctIfRedAndGreenSocketOnMainHandWeapon) : 0;

    // ---- Caster, Chaos, Cold, Elemental, Physical, DoT, Curse & Mark Masteries ----

    public static int StepChannelingPowerChargeMasteryLocked(Player player, IReadOnlyDictionary<uint, int> stats,
        bool channellingSpell, double now)
    {
        int perSec = stats.GetValueOrDefault(Stat.GainPowerChargeForEachSecondChannelingSpell);
        var st = Wave12Of(player);
        if (perSec <= 0 || !channellingSpell)
        {
            st.ChannelStartAt = double.NegativeInfinity;
            st.ChannelChargesGranted = 0;
            return 0;
        }
        if (!double.IsFinite(st.ChannelStartAt)) st.ChannelStartAt = now;
        int totalEarned = (int)Math.Floor(Math.Max(0, now - st.ChannelStartAt)) * perSec;
        int delta = Math.Max(0, totalEarned - st.ChannelChargesGranted);
        st.ChannelChargesGranted += delta;
        return delta;
    }

    public static bool RollOpenNearbyChestsOnCast(IReadOnlyDictionary<uint, int> stats, Random rng) =>
        stats.GetValueOrDefault(Stat.OpenNearbyChestsOnCastChancePct) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng);

    public static (int LifeLoss, int EsLoss) ChaosSkillSelfResourceLoss(IReadOnlyDictionary<uint, int> stats,
        bool isChaosSkill, uint maxLife, uint maxEs)
    {
        if (!isChaosSkill) return (0, 0);
        int pct = stats.GetValueOrDefault(Stat.LosePctOfLifeAndEnergyShieldWhenYouUseAChaosSkill);
        if (pct <= 0) return (0, 0);
        return (ComputeChaosSkillSelfLoss(maxLife, pct), ComputeChaosSkillSelfLoss(maxEs, pct));
    }

    public static int PermanentDamageTakenPerSecondFrozenPct(IReadOnlyDictionary<uint, int> stats, int wholeSecondsFrozen) =>
        ComputeFreezePermanentDamagePct(stats.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfFreeze), wholeSecondsFrozen);

    public static int ExtraCritDamageTakenFromCursedEnemyPct(IReadOnlyDictionary<uint, int> stats, bool attackerIsCursed) =>
        attackerIsCursed ? stats.GetValueOrDefault(Stat.ExtraDamageTakenFromCritPlusPctFromCursedEnemy) : 0;

    public static bool CursedEnemiesHave15PctHinder(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.EnemiesYouCurseHave15PctHinder) != 0;

    public static int DotMultiIfKilledRecently(IReadOnlyDictionary<uint, int> stats, bool killedRecently) =>
        killedRecently ? stats.GetValueOrDefault(Stat.DamageOverTimeMultiplierPlusIfEnemyKilledRecently) : 0;

    public static bool RollElemental300PctPhysAsRandomElement(IReadOnlyDictionary<uint, int> stats, Random rng) =>
        stats.GetValueOrDefault(Stat.Deal300PctOfPhysicalDamageAsRandomAilmentPctChance) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng);

    public static int PhysicalDamageIfSkillCostsLifePct(IReadOnlyDictionary<uint, int> stats, bool skillCostsLife) =>
        skillCostsLife ? stats.GetValueOrDefault(Stat.PhysicalDamagePlusPctIfSkillCostsLife) : 0;

    public static bool MarkedEnemyCannotRegenerateLife(IReadOnlyDictionary<uint, int> stats, bool enemyIsMarked) =>
        enemyIsMarked && stats.GetValueOrDefault(Stat.MarkedEnemiesCannotRegenerateLife) != 0;

    // ---- Charges, Flask, Fortify, Leech, Mana, Recovery, Link, Mine, Minion, Stun, Suppression, Retaliation, Rage ----

    public static (bool ChillImmune, bool ShockImmune) MaxChargeAilmentImmunities(IReadOnlyDictionary<uint, int> stats,
        bool atMaxFrenzy, bool atMaxPower) =>
        (atMaxFrenzy && stats.GetValueOrDefault(Stat.CannotBeChilledWhileAtMaximumFrenzyCharges) != 0,
         atMaxPower && stats.GetValueOrDefault(Stat.CannotBeShockedWhileAtMaximumPowerCharges) != 0);

    public static bool CannotBeStunnedIfNotHitRecently(IReadOnlyDictionary<uint, int> stats, bool hitRecently) =>
        !hitRecently && stats.GetValueOrDefault(Stat.CannotBeStunnedIfHaveNotBeenHitRecently) != 0;

    public static int AllEvasionEquipmentSuppressionPct(IReadOnlyDictionary<uint, int> stats, bool allArmourSlotsHaveEvasion) =>
        allArmourSlotsHaveEvasion ? stats.GetValueOrDefault(Stat.SpellSuppressionChancePctIfAllEquipmentGrantsEvasion) : 0;

    public static bool ManaFlaskRemovesRandomElementalAilment(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.RemoveRandomElementalAilmentOnManaFlaskUse) != 0;

    public static bool LifeFlaskRemovesRandomNonElementalAilment(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.RemoveRandomNonElementalAilmentOnLifeFlaskUse) != 0;

    public static int FortificationExpireLifeRecovery(IReadOnlyDictionary<uint, int> stats, int fortificationLost) =>
        ComputeFortifyExpireLifeRecovery(
            stats.GetValueOrDefault(Stat.RecoverXLifeWhenFortificationExpiresPerFortificationLost), fortificationLost);

    public static int Fortify20DotTakenDeltaPct(IReadOnlyDictionary<uint, int> stats, int currentFortification) =>
        currentFortification >= 20
            ? stats.GetValueOrDefault(Stat.DamageOverTimeTakenPlusPctWhileYouHaveAtLeast20Fortification) : 0;

    public static int ArmourEvasionWhileLeechingPct(IReadOnlyDictionary<uint, int> stats, bool isLeeching) =>
        isLeeching ? stats.GetValueOrDefault(Stat.ArmourEvasionPlusPctWhileLeeching) : 0;

    public static int RecoupIfLeechFilledRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool leechFilledRecently) =>
        leechFilledRecently ? stats.GetValueOrDefault(Stat.DamageRecoupedAsLifePctIfLeechRemovedByFillingRecently) : 0;

    public static (bool NearLinkExposure, bool ShareCharges, bool MatchHighestMoveSpeed) LinkMasteryFlags(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.EnemiesNearLinkSkillTargetHaveExposure) != 0,
         stats.GetValueOrDefault(Stat.LinkedTargetsShareEnduranceFrenzyPowerChargesWithYou) != 0,
         stats.GetValueOrDefault(Stat.MovementSpeedIsEqualToHighestLinkedPartyMember) != 0);

    public static double GuardSkillManaRecoveryOver1Sec(IReadOnlyDictionary<uint, int> stats, uint maxMana) =>
        stats.GetValueOrDefault(Stat.RecoverPctOfMaximumManaOver1SecondOnGuardSkillUse) is > 0 and int pct
            ? maxMana * pct / 100d : 0d;

    public static (int EnemyTakenPct, int EnemyDealtPct, bool MinesInvulnerable) MineMasteryAuraEffects(
        IReadOnlyDictionary<uint, int> stats, int activeMines) =>
        (ComputeMineAuraDamageTakenPct(stats.GetValueOrDefault(Stat.SabotuerMinesApplyDamageTakenPlusPctToNearbyEnemiesUpTo10Pct), activeMines),
         ComputeMineAuraEnemyDamagePct(stats.GetValueOrDefault(Stat.SabotuerMinesApplyDamagePlusPctToNearbyEnemiesUpToMinus10Pct), activeMines),
         stats.GetValueOrDefault(Stat.MinesInvulnerable) != 0);

    public static bool RollMinionIgnoresPhysReduction(IReadOnlyDictionary<uint, int> stats, Random rng) =>
        stats.GetValueOrDefault(Stat.MinionHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng);

    public static bool RollRecoverFullLifeOnKill(IReadOnlyDictionary<uint, int> stats, Random rng) =>
        stats.GetValueOrDefault(Stat.RecoverMaximumLifeOnEnemyKilledChancePct) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng);

    public static int StepLifeRegenPulseEvery4SecondsLocked(Player player, IReadOnlyDictionary<uint, int> stats,
        int lifeRegenPerMinute, double now)
    {
        int divisor = stats.GetValueOrDefault(Stat.Recover1LifePerXLifeRegenerationPerMinuteEvery4Seconds);
        if (divisor <= 0 || lifeRegenPerMinute <= 0) return 0;
        var st = Wave12Of(player);
        if (now < st.NextLifeRegenPulseAt) return 0;
        st.NextLifeRegenPulseAt = now + 4.0;
        return lifeRegenPerMinute / divisor;
    }

    public static bool CannotBeCritIfStunnedRecently(IReadOnlyDictionary<uint, int> stats, bool stunnedRecently) =>
        stunnedRecently && stats.GetValueOrDefault(Stat.CannotBeCritIfYouHaveBeenStunnedRecently) != 0;

    public static bool RollStunNearbyWhenStunned(IReadOnlyDictionary<uint, int> stats, Random rng) =>
        stats.GetValueOrDefault(Stat.StunNearbyEnemiesWhenStunnedChancePct) is > 0 and int pct
        && RandomRolls.Chance(pct, 100, rng);

    public static double ApplyStunAdrenalineLocked(Player player, IReadOnlyDictionary<uint, int> stats, double stunMs, double now)
    {
        int msPer100 = stats.GetValueOrDefault(Stat.GainAdrenalineForXMsPer100MsStunDurationOnYou);
        if (msPer100 <= 0 || stunMs <= 0) return 0;
        double seconds = ComputeStunAdrenalineSeconds(stunMs, msPer100);
        var st = Wave12Of(player);
        st.AdrenalineUntil = Math.Max(st.AdrenalineUntil, now + seconds);
        return seconds;
    }

    public static bool HasWave12StunAdrenaline(Player player, double now) =>
        Wave12Players.TryGetValue(player, out var st) && st.AdrenalineUntil > now;

    public static (bool InflictAllExposure, bool BlockElementalAilments) SuppressionOnSuppressMasteries(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.InflictAllExposureOnEnemiesWhenSuppressingTheirSpell) != 0,
         stats.GetValueOrDefault(Stat.SuppressedSpellDamageCannotInflictElementalAilments) != 0);

    public static void NoteSuppressedHitLocked(Player player, double now)
    {
        var list = Wave12Of(player).SuppressedHitsAt;
        list.RemoveAll(t => now - t > 4.0);
        list.Add(now);
    }

    public static (int ChanceDeltaPct, int PreventedDeltaPct) RecentSuppressedHitMasteryDeltas(
        Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!Wave12Players.TryGetValue(player, out var st)) return (0, 0);
        int recent = 0;
        for (int i = 0; i < st.SuppressedHitsAt.Count; i++)
            if (now - st.SuppressedHitsAt[i] <= 4.0) recent++;
        return (recent * stats.GetValueOrDefault(Stat.SpellSuppressionChancePctPerHitSuppressedRecently),
                recent * stats.GetValueOrDefault(Stat.SpellDamagePctSuppressedPerHitSuppressedRecently));
    }

    public static int SuppressionWhilePhasingPct(IReadOnlyDictionary<uint, int> stats, bool phasing) =>
        phasing ? stats.GetValueOrDefault(Stat.SpellSuppressionChancePctWhilePhasing) : 0;

    public static double RetaliationDebilitateSeconds(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, stats.GetValueOrDefault(Stat.RetaliationSkillsDebilitateOnHitMs)) / 1000d;

    public static void NoteRetaliationUsedLocked(Player player, double now)
    {
        var list = Wave12Of(player).RetaliationUsesAt;
        list.RemoveAll(t => now - t > 10.0);
        list.Add(now);
    }

    public static int ArmourPerRetaliationPast10sPct(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!Wave12Players.TryGetValue(player, out var st)) return 0;
        int count = 0;
        for (int i = 0; i < st.RetaliationUsesAt.Count; i++)
            if (now - st.RetaliationUsesAt[i] <= 10.0) count++;
        return count * stats.GetValueOrDefault(Stat.ArmourPlusPctPerRetaliationUsedInPast10Seconds);
    }

    public static int RetaliationCostEfficiencyPct(IReadOnlyDictionary<uint, int> stats, bool isRetaliationSkill) =>
        isRetaliationSkill ? stats.GetValueOrDefault(Stat.BaseCostEfficiencyPlusPctOfRetaliationSkills) : 0;

    public static int WarcryRageGainedFromPower(IReadOnlyDictionary<uint, int> stats, int warcryPower) =>
        ComputeWarcryRageFromPower(warcryPower, stats.GetValueOrDefault(Stat.WarcryGrantXRagePer5Power));

    public static int MaxLifeLeechRateAtMaxRagePct(IReadOnlyDictionary<uint, int> stats, bool atMaxRage) =>
        atMaxRage ? stats.GetValueOrDefault(Stat.MaximumTotalLifeRecoveryPerSecondFromLeechPlusPctWhileAtMaxRage) : 0;

    // ---- Remaining 12 Combat Passive / Ascendancy / Bloodline Stats ----

    public static bool LegacyGrandmasterFreeAura(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.OldGrandmasterFreeAuraFromOldMortalConviction) != 0;

    public static (bool ConvertDamageToFire, int AdditionalStrength) NgamahuJewelRadiusModifiers(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.DisplayAdditiveDamageModifiersInLargeRadiusOfNonUniqueJewelsInsteadApplyToFireDamage) != 0,
         stats.GetValueOrDefault(Stat.DisplayPassivesInLargeRadiusOfNonUniqueJewelsGrantAdditionalStrength));

    public static bool HasWardenTracker(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.WardenTracker) != 0;

    public static (bool GrantsQuieten, bool GrantsVoodooDoll) AlternateAscendancyGrantedSkills(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.LocalDisplayGrantsSkillQuieten) != 0,
         stats.GetValueOrDefault(Stat.LocalDisplayGrantsSkillVoodooDoll) != 0);

    public static (bool BrineTorrent, bool CrabArm, bool Barnacles, bool BrineRotAura) BrinerotBloodlineFlags(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.LocalDisplayTriggerBrineTorrent) != 0,
         stats.GetValueOrDefault(Stat.GrantsACrabArm) != 0,
         stats.GetValueOrDefault(Stat.LocalDisplayInflictBarnaclesOnNearbyEnemiesEverySecond) != 0,
         stats.GetValueOrDefault(Stat.LocalDisplayTriggerBrineRotAuraOnGainSkill) != 0);

    public static (int ActiveTotemDamageTakenFinalPct, bool CastsAbyssalConstructs) AbyssalBloodlineEffects(
        IReadOnlyDictionary<uint, int> stats, bool hasActiveAbyssTotem) =>
        (hasActiveAbyssTotem ? stats.GetValueOrDefault(Stat.DamageTakenPlusPctFinalIfYouHaveAnActiveTotemFromAbyssBloodline) : 0,
         stats.GetValueOrDefault(Stat.LocalDisplayCastAbyssalConstructsOnGainSkill) != 0);
}
