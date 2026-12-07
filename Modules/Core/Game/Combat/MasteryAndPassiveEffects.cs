using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class MasteryPassivePlayerState
    {
        public double NextArmourEvasionRegenAt = double.NegativeInfinity;
        public double? ArmourEvasionRegenStart;
        public double NextLifeRegenPulseAt = double.NegativeInfinity;
        public double ChannelStartAt = double.NegativeInfinity;
        public int ChannelChargesGranted;
        public double AdrenalineUntil = double.NegativeInfinity;
        public readonly List<double> RetaliationUsesAt = [];
        public readonly List<double> SuppressedHitsAt = [];
        public double LastEsRechargeStartAt = double.NegativeInfinity;
        public readonly List<(double RatePerSec, double From, double Until)> TimedEsRecovery = [];
        public readonly List<(double RatePerSec, double From, double Until)> TimedManaRecovery = [];
    }

    sealed class MasteryPassiveMonsterState
    {
        public double FrozenSecondsAccumulated;
        public double LastFreezeSampleAt = double.NegativeInfinity;
    }

    static readonly RuleTable<SpawnedMonster, MasteryPassiveMonsterState> MasteryPassiveMonsters = new();

    static readonly Store<Player, MasteryPassivePlayerState> MasteryPassivePlayers = new();
    static MasteryPassivePlayerState MasteryPassiveStateOf(Player player) => MasteryPassivePlayers.GetValue(player, static _ => new());

    static readonly string[] MasteryPassiveRangedArmourInputs = ["armour", "defend_pct"],
        MasteryPassiveArmEvaRegenInputs = ["armour", "evasion", "pct"],
        MasteryPassivePhysHitEsInputs = ["phys_taken", "pct"],
        MasteryPassiveChaosSelfLossInputs = ["pool", "pct"],
        MasteryPassiveFreezePermDmgInputs = ["per_sec", "seconds_frozen"],
        MasteryPassiveFortifyExpLifeInputs = ["per_stack", "stacks_lost"],
        MasteryPassiveMineTakenInputs = ["per_mine", "active_mines"],
        MasteryPassiveMineDealtInputs = ["per_mine", "active_mines"],
        MasteryPassiveStunAdrenInputs = ["stun_ms", "ms_per_100"],
        MasteryPassiveWarcryRageInputs = ["power", "per_5"];

    static (int Version, Formula? RangedArmour, Formula? ArmEvaRegen, Formula? PhysHitEs, Formula? ChaosSelfLoss,
        Formula? FreezePermDmg, Formula? FortifyExpLife, Formula? MineTaken, Formula? MineDealt,
        Formula? StunAdren, Formula? WarcryRage) _wave12Formulas =
        (-1, null, null, null, null, null, null, null, null, null, null);

    static (int Version, Formula? RangedArmour, Formula? ArmEvaRegen, Formula? PhysHitEs, Formula? ChaosSelfLoss,
        Formula? FreezePermDmg, Formula? FortifyExpLife, Formula? MineTaken, Formula? MineDealt,
        Formula? StunAdren, Formula? WarcryRage) MasteryPassiveFormulas()
    {
        var cached = _wave12Formulas;
        int v = Quantities.Version;
        if (cached.Version == v) return cached;
        cached = (v,
            Quantities.For("wave12_ranged_armour_effective", MasteryPassiveRangedArmourInputs, inDoubles: true),
            Quantities.For("wave12_armour_evasion_regen_life", MasteryPassiveArmEvaRegenInputs, inDoubles: true),
            Quantities.For("wave12_phys_hit_es_recovery", MasteryPassivePhysHitEsInputs, inDoubles: true),
            Quantities.For("wave12_chaos_skill_self_loss", MasteryPassiveChaosSelfLossInputs),
            Quantities.For("wave12_freeze_permanent_damage_pct", MasteryPassiveFreezePermDmgInputs),
            Quantities.For("wave12_fortify_expire_life_recovery", MasteryPassiveFortifyExpLifeInputs),
            Quantities.For("wave12_mine_aura_damage_taken_pct", MasteryPassiveMineTakenInputs),
            Quantities.For("wave12_mine_aura_enemy_damage_pct", MasteryPassiveMineDealtInputs),
            Quantities.For("wave12_stun_adrenaline_seconds", MasteryPassiveStunAdrenInputs, inDoubles: true),
            Quantities.For("wave12_warcry_rage_from_power", MasteryPassiveWarcryRageInputs));
        _wave12Formulas = cached;
        return cached;
    }

    // ---- 10 Table-Driven Formulas (Formula Wave 14) ----

    public static double ComputeRangedArmourEffective(double armour, int defendPct)
    {
        double code = Math.Max(0d, armour) * Math.Max(0, defendPct) / 100d;
        return MasteryPassiveFormulas().RangedArmour is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [armour, defendPct])) : code;
    }

    public static double ComputeArmourEvasionRegenLife(double armour, double evasion, int pct)
    {
        double code = Math.Max(0d, armour + evasion) * Math.Max(0, pct) / 100d;
        return MasteryPassiveFormulas().ArmEvaRegen is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [armour, evasion, pct])) : code;
    }

    public static double ComputePhysHitEsRecovery(double physTaken, int pct)
    {
        double code = Math.Max(0d, physTaken) * Math.Max(0, pct) / 100d;
        return MasteryPassiveFormulas().PhysHitEs is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [physTaken, pct])) : code;
    }

    public static int ComputeChaosSkillSelfLoss(uint pool, int pct)
    {
        int code = (int)((long)pool * Math.Clamp(pct, 0, 100) / 100L);
        return MasteryPassiveFormulas().ChaosSelfLoss is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [pool, pct])), 0, int.MaxValue) : code;
    }

    public static int ComputeFreezePermanentDamagePct(int perSec, int secondsFrozen)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perSec) * Math.Max(0, secondsFrozen), 0, int.MaxValue);
        return MasteryPassiveFormulas().FreezePermDmg is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perSec, secondsFrozen])), 0, int.MaxValue) : code;
    }

    public static int ComputeFortifyExpireLifeRecovery(int perStack, int stacksLost)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perStack) * Math.Max(0, stacksLost), 0, int.MaxValue);
        return MasteryPassiveFormulas().FortifyExpLife is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perStack, stacksLost])), 0, int.MaxValue) : code;
    }

    public static int ComputeMineAuraDamageTakenPct(int perMine, int activeMines)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, perMine) * Math.Max(0, activeMines), 0, 10);
        return MasteryPassiveFormulas().MineTaken is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perMine, activeMines])), 0, 10) : code;
    }

    public static int ComputeMineAuraEnemyDamagePct(int perMine, int activeMines)
    {
        int code = (int)Math.Clamp((long)Math.Min(0, perMine) * Math.Max(0, activeMines), -10, 0);
        return MasteryPassiveFormulas().MineDealt is { } f
            ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [perMine, activeMines])), -10, 0) : code;
    }

    public static double ComputeStunAdrenalineSeconds(double stunMs, int msPer100)
    {
        double code = Math.Max(0d, stunMs) / 100d * Math.Max(0, msPer100) / 1000d;
        return MasteryPassiveFormulas().StunAdren is { } f
            ? Math.Max(0d, Quantities.RunDouble(f, code, [stunMs, msPer100])) : code;
    }

    public static int ComputeWarcryRageFromPower(int power, int per5)
    {
        int code = (Math.Max(0, power) / 5) * Math.Max(0, per5);
        return MasteryPassiveFormulas().WarcryRage is { } f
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
        var st = MasteryPassiveStateOf(player);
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

    public static void QueuePhysHitEsRecoveryLocked(Player player, IReadOnlyDictionary<uint, int> stats, double physicalTaken, double now)
    {
        double total = EnergyShieldRecoveryFromPhysicalHit(stats, physicalTaken);
        if (total <= 0) return;
        var list = MasteryPassiveStateOf(player).TimedEsRecovery;
        list.RemoveAll(e => e.Until <= now);
        list.Add((total, now, now + 1.0));
    }

    public static double TakeMasteryEsRecoveryLocked(Player player, double from, double now)
    {
        if (!MasteryPassivePlayers.TryGetValue(player, out var st) || st.TimedEsRecovery.Count == 0) return 0;
        double total = 0;
        for (int i = st.TimedEsRecovery.Count - 1; i >= 0; i--)
        {
            var e = st.TimedEsRecovery[i];
            double lo = Math.Max(from, e.From), hi = Math.Min(now, e.Until);
            if (hi > lo) total += e.RatePerSec * (hi - lo);
            if (e.Until <= now) st.TimedEsRecovery.RemoveAt(i);
        }
        return total;
    }

    public static void QueueGuardManaRecoveryLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        double total = GuardSkillManaRecoveryOver1Sec(stats, player.Pools.Mana);
        if (total <= 0) return;
        var list = MasteryPassiveStateOf(player).TimedManaRecovery;
        list.RemoveAll(e => e.Until <= now);
        list.Add((total, now, now + 1.0));
    }

    public static double TakeMasteryManaRecoveryLocked(Player player, double from, double now)
    {
        if (!MasteryPassivePlayers.TryGetValue(player, out var st) || st.TimedManaRecovery.Count == 0) return 0;
        double total = 0;
        for (int i = st.TimedManaRecovery.Count - 1; i >= 0; i--)
        {
            var e = st.TimedManaRecovery[i];
            double lo = Math.Max(from, e.From), hi = Math.Min(now, e.Until);
            if (hi > lo) total += e.RatePerSec * (hi - lo);
            if (e.Until <= now) st.TimedManaRecovery.RemoveAt(i);
        }
        return total;
    }

    public static double StepArmourEvasionLifeRegenOver1sLocked(Player player, IReadOnlyDictionary<uint, int> stats,
        double armour, double evasion, double from, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.Every4SecondsRegeneratePctOfArmourAndEvasionAsLifeOver1Second);
        var st = MasteryPassiveStateOf(player);
        if (pct <= 0 || player.PlayerLife == 0) { st.ArmourEvasionRegenStart = null; return 0; }
        double start = st.ArmourEvasionRegenStart ??= now;
        double window = PeriodicRegenSeconds(now - start) - PeriodicRegenSeconds(from - start);
        return window > 0 ? ComputeArmourEvasionRegenLife(armour, evasion, pct) * window : 0;
    }

    public static int StepCorpseRecoveryMasteryTickLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.ConsumeNearbyCorpseEvery3SecondsToRecoverPctMaximumLife);
        if (pct <= 0 || player.PlayerLife == 0 || LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault)) return 0;
        var st10 = MasteryEldritchStateOf(player);
        if (now < st10.NextCorpseRecoveryAt) return 0;
        var here = player.Walk.Position(now);
        SpawnedMonster? best = null;
        double bestDist = double.PositiveInfinity;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (!IsCorpse(m)) continue;
            double d = Dist(m.Walk.Position(now), here);
            if (d <= MasteryNearbyRadius && d < bestDist) { bestDist = d; best = m; }
        }
        if (best is null) return 0;
        best.CorpseConsumed = true;
        player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
        return StepCorpseRecoveryMasteryLocked(player, stats, now, corpseNearby: true);
    }

    public static void StepChannelingPowerChargeTickLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        bool channellingSpell = player.PlayerLife > 0
            && player.PaidChannel is { } paid
            && ChannelPaymentActionCurrent(player, paid, now)
            && CastingSpell(player, paid.Effect);
        int gained = StepChannelingPowerChargeMasteryLocked(player, stats, channellingSpell, now);
        if (gained > 0)
            ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Power, gained,
                Stats.Name(Stat.GainPowerChargeForEachSecondChannelingSpell)));
    }

    public static void ApplyAllExposureMasteryLocked(SpawnedMonster target, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!target.Hostile || target.Dead || target.Life == 0 || target.Effects[Stat.ImmuneToExposure] > 0) return;
        int Get(uint k) => stats.GetValueOrDefault(k);
        for (int i = 0; i < ExposureTypes.Length; i++)
            if (InflictedExposure(Get, ExposureTypes[i], DefaultExposure) is < 0 and var mag)
                Expose(target, i, mag, now);
    }

    public static void StunNearbyEnemiesMasteryLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!RollStunNearbyWhenStunned(stats, AreaRng(player))) return;
        var here = player.Walk.Position(now);
        var rng = AreaRng(player);
        foreach (var (_, enemy) in player.Area.MonstersNear(here, MasteryNearbyRadius))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.OwnerId is not null) continue;
            HitReaction.TryFlinch(enemy, new StunHit(0, Guaranteed: true) { Owner = player }, now, rng);
        }
    }

    public static void TrackMonsterFreezeSecondsLocked(SpawnedMonster m, double seconds, double now)
    {
        if (!m.Hostile || m.Dead || m.Life == 0 || seconds <= 0) return;
        if (!m.Ailments.FrozenAtDeath(now)) return;
        var ms = MasteryPassiveMonsters.GetOrCreateValue(m);
        ms.FrozenSecondsAccumulated += seconds;
        ms.LastFreezeSampleAt = now;
    }

    public static int FreezePermanentDamageTakenPctLocked(SpawnedMonster m, IReadOnlyDictionary<uint, int> stats)
    {
        int perSec = stats.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfFreeze);
        if (perSec <= 0 || !MasteryPassiveMonsters.TryGetValue(m, out var ms) || ms.FrozenSecondsAccumulated < 1.0) return 0;
        return ComputeFreezePermanentDamagePct(perSec, (int)Math.Floor(ms.FrozenSecondsAccumulated));
    }

    public static (int EnemyTakenPct, int EnemyDealtPct) MineAuraNearMonsterLocked(Player player, SpawnedMonster m,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        int takenStat = stats.GetValueOrDefault(Stat.SabotuerMinesApplyDamageTakenPlusPctToNearbyEnemiesUpTo10Pct);
        int dealtStat = stats.GetValueOrDefault(Stat.SabotuerMinesApplyDamagePlusPctToNearbyEnemiesUpToMinus10Pct);
        if (takenStat == 0 && dealtStat == 0 || player.Placed.All.Count == 0) return (0, 0);
        var mPos = m.Walk.Position(now);
        int active = 0;
        foreach (var placed in player.Placed.All.Values)
        {
            if (!placed.Mine || placed.Until <= now) continue;
            if (Dist(placed.At, mPos) <= MasteryNearbyRadius) active++;
        }
        if (active == 0) return (0, 0);
        var (taken, dealt, _) = MineMasteryAuraEffects(stats, active);
        return (taken, dealt);
    }

    public static bool EnemyInPlayerLinkBeamLocked(Player player, SpawnedMonster enemy, double now)
    {
        if (player.Links.Count == 0) return false;
        var a = player.Walk.Position(now);
        var p = enemy.Walk.Position(now);
        const double beamHalfWidthSq = 12.0 * 12.0;
        foreach (var link in player.Links.All)
        {
            if (now >= LinkEndAt(link) || LinkTargetPosition(player, link, now) is not { } b) continue;
            double vx = b.X - a.X, vy = b.Y - a.Y;
            double lenSq = vx * vx + vy * vy;
            double t = lenSq > 0 ? Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / lenSq, 0.0, 1.0) : 0.0;
            double dx = p.X - (a.X + t * vx), dy = p.Y - (a.Y + t * vy);
            if (dx * dx + dy * dy <= beamHalfWidthSq) return true;
        }
        return false;
    }

    public static void ApplyLinkMasteryTickLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (player.Links.Count == 0 || player.PlayerLife == 0) return;
        var (nearExposure, shareCharges, _) = LinkMasteryFlags(stats);
        if (!nearExposure && !shareCharges) return;
        var casterCharges = shareCharges ? ChargesOf(player) : null;
        foreach (var link in player.Links.All)
        {
            if (now >= LinkEndAt(link)) continue;
            if (nearExposure && LinkTargetPosition(player, link, now) is { } targetPos)
            {
                foreach (var (_, enemy) in player.Area.MonstersNear(targetPos, MasteryNearbyRadius))
                {
                    if (!enemy.Hostile || enemy.Dead || enemy.Life == 0) continue;
                    ApplyAllExposureMasteryLocked(enemy, stats, now);
                }
            }
            if (shareCharges && casterCharges is not null)
            {
                if (link.PlayerTarget is { } peer && peer.PlayerLife > 0 && LinkPeerPresent(player, peer))
                {
                    var peerCharges = ChargesOf(peer);
                    foreach (var ct in Charges.Types)
                    {
                        int missing = peerCharges.Effective(ct) - casterCharges.Effective(ct);
                        if (missing > 0)
                            casterCharges.Enqueue(new ChargeEvent.Grant(ct, missing,
                                Stats.Name(Stat.LinkedTargetsShareEnduranceFrenzyPowerChargesWithYou)));
                    }
                }
                else if (OwnedFighter(player, link.Target) is { CombatCharges: { } minionCharges })
                {
                    foreach (var ct in Charges.Types)
                    {
                        int missing = minionCharges.Held(ct) - casterCharges.Effective(ct);
                        if (missing > 0)
                            casterCharges.Enqueue(new ChargeEvent.Grant(ct, missing,
                                Stats.Name(Stat.LinkedTargetsShareEnduranceFrenzyPowerChargesWithYou)));
                    }
                }
            }
        }
    }

    public static int EvasionWhileHavingEnergyShieldPct(IReadOnlyDictionary<uint, int> stats, uint currentEs) =>
        currentEs > 0 ? stats.GetValueOrDefault(Stat.EvasionRatingPlusPctWhileYouHaveEnergyShield) : 0;

    public static int EsRecoveryRateIfNotHitRecentlyPct(IReadOnlyDictionary<uint, int> stats, bool hitRecently) =>
        !hitRecently ? stats.GetValueOrDefault(Stat.EnergyShieldRecoveryRatePlusPctIfNotHitRecently) : 0;

    public static (int EsPct, int EsRechargePct) JewelleryEvasionModBonuses(IReadOnlyDictionary<uint, int> stats,
        bool bothRingsHaveEvasion, bool amuletHasEvasion) =>
        (bothRingsHaveEvasion ? stats.GetValueOrDefault(Stat.EnergyShieldPlusPctIfBothRingsHaveEvasionMod) : 0,
         amuletHasEvasion ? stats.GetValueOrDefault(Stat.EnergyShieldRechargePlusPctIfAmuletHasEvasionMod) : 0);

    public static void NoteEsRechargeStartedLocked(Player player, double now) =>
        MasteryPassiveStateOf(player).LastEsRechargeStartAt = now;

    public static int EvasionIfEsRechargeStartedRecentlyPct(Player player, IReadOnlyDictionary<uint, int> stats, double now) =>
        MasteryPassivePlayers.TryGetValue(player, out var st) && now - st.LastEsRechargeStartAt <= 2.0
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
        var st = MasteryPassiveStateOf(player);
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
        var st = MasteryPassiveStateOf(player);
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
        var st = MasteryPassiveStateOf(player);
        st.AdrenalineUntil = Math.Max(st.AdrenalineUntil, now + seconds);
        return seconds;
    }

    public static bool HasMasteryStunAdrenaline(Player player, double now) =>
        MasteryPassivePlayers.TryGetValue(player, out var st) && st.AdrenalineUntil > now;

    public static (bool InflictAllExposure, bool BlockElementalAilments) SuppressionOnSuppressMasteries(IReadOnlyDictionary<uint, int> stats) =>
        (stats.GetValueOrDefault(Stat.InflictAllExposureOnEnemiesWhenSuppressingTheirSpell) != 0,
         stats.GetValueOrDefault(Stat.SuppressedSpellDamageCannotInflictElementalAilments) != 0);

    public static void NoteSuppressedHitLocked(Player player, double now)
    {
        var list = MasteryPassiveStateOf(player).SuppressedHitsAt;
        list.RemoveAll(t => now - t > 4.0);
        list.Add(now);
    }

    public static (int ChanceDeltaPct, int PreventedDeltaPct) RecentSuppressedHitMasteryDeltas(
        Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!MasteryPassivePlayers.TryGetValue(player, out var st)) return (0, 0);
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
        var list = MasteryPassiveStateOf(player).RetaliationUsesAt;
        list.RemoveAll(t => now - t > 10.0);
        list.Add(now);
    }

    public static int ArmourPerRetaliationPast10sPct(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!MasteryPassivePlayers.TryGetValue(player, out var st)) return 0;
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
