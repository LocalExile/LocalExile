/// <summary>Incoming monster hit stun / block recovery eligibility and bounded native TakeHit recovery.
/// Retail PoE / Monster.ot: melee hits get +25% stun multiplier, non-physical gets -25%, non-melee gets 25% less;
/// chance = 200 * effective damage / threshold, ignored at 20% or less; current Energy Shield > 0 grants a separate
/// multiplicative 50% chance to avoid stun. Monster.ot adds 20% more melee stun duration to the 350 ms base;
/// block recovery uses the 350 ms base scaled by virtual_block_recovery_+%; recovery rounds up to a 33 ms tick.</summary>
public sealed class PlayerHitRecovery
{
    public const byte TakeHitAnimation = 5;
    public double Until { get; private set; } = double.NegativeInfinity;
    /// <summary>Accepted recovery permanently invalidates older paid windups, independently of Move and expiry.</summary>
    public int Generation { get; private set; }
    public bool Active(double now) => now < Until;
    public bool BlocksInput(double requestedAt, double now) => Active(now) || requestedAt < Until;
    public void Clear() => Until = double.NegativeInfinity;

    public readonly record struct HitContext(bool Melee, double PhysicalShare,
        bool Attack = true, bool Spell = false, bool Suppressed = false, bool OnlyPhysical = true,
        bool Blocked = false, bool HasCurrentEnergyShield = false, bool AlwaysStun = false)
    {
        public uint MaximumEnergyShield { get; init; }
        public uint MaximumMana { get; init; }
        public int AttackerStunThresholdReductionPct { get; init; }
        public int ExtraAvoidStunPct { get; init; }
        public bool HitRecently { get; init; }

        public static readonly HitContext Default = new(Melee: true, PhysicalShare: 1.0);
        public HitContext() : this(Melee: true, PhysicalShare: 1.0) { }
    }

    public bool Begin(double now, float seconds)
    {
        if (Active(now) || !float.IsFinite(seconds) || seconds <= 0) return false;
        Until = now + seconds;
        Generation++;
        return true;
    }

    static readonly string[] StunThresholdInputs = ["max_life", "max_es", "es_pct", "threshold_inc"];
    static readonly string[] StunEffectiveDamageInputs = ["damage", "physical_share", "melee"];
    static readonly string[] StunRawChanceInputs = ["effective_damage", "threshold"];
    static readonly string[] StunFinalChanceInputs = ["raw_chance", "avoid_pct", "has_es"];
    static readonly string[] StunDurationInputs = ["duration_increased", "recovery_increased", "action_speed", "melee"];
    static readonly string[] BlockRecoveryInputs = ["recovery_increased", "action_speed"];

    public static double Chance(int damage, uint maximumLife, Func<uint, int> get) =>
        Chance(damage, maximumLife, get, HitContext.Default);

    public static double Chance(int damage, uint maximumLife, Func<uint, int> get, HitContext hit) =>
        Chance(damage, maximumLife, get, hit, applyEnergyShieldAvoidance: true);

    public static double Chance(int damage, uint maximumLife, Func<uint, int> get, HitContext hit,
        bool applyEnergyShieldAvoidance)
    {
        if ((damage <= 0 && !hit.AlwaysStun)
            || get(Stat.CannotBeStunned) != 0 || get(Stat.BaseCannotBeStunned) != 0
            || !hit.HitRecently && get(Stat.CannotBeStunnedIfHaveNotBeenHitRecently) != 0
            || hit.Attack && get(Stat.CannotBeStunnedByAttacks) != 0
            || hit.Spell && get(Stat.CannotBeStunnedBySpells) != 0
            || hit.Suppressed && get(Stat.CannotBeStunnedBySuppressedSpellDamage) != 0
            || hit.OnlyPhysical && get(Stat.CannotBeStunnedByHitsOfOnlyPhysicalDamage) != 0
            || hit.Blocked && get(Stat.CannotBeStunnedByBlockedHits) != 0
            || hit.HasCurrentEnergyShield && get(Stat.OccultistImmuneToStunWhileHasEnergyShield) != 0
            // Unwavering Stance: "Cannot be Stunned".
            || get(Stat.KeystoneUnwaveringStance) != 0) return 0;
        // Chaos Inoculation uses pre-CI maximum life (caller passes LifeBasedHitThreshold as maximumLife).
        // ES/Mana threshold substitution stats replace base life with the configured % of ES or Mana.
        int manaPct = get(Stat.StunThresholdBasedOnPctManaInsteadOfLife);
        int esPct = get(Stat.StunThresholdBasedOnPctEnergyShieldInsteadOfLife);
        if (get(Stat.StunThresholdBasedOnEnergyShieldInsteadOfLife) != 0
            || get(Stat.OccultistStunThresholdIsBasedOnEnergyShieldInsteadOfLife) != 0)
            esPct = Math.Max(esPct, 100);
        if (esPct <= 0 && manaPct <= 0 && maximumLife == 0) return 0;
        double chance;
        if (hit.AlwaysStun)
        {
            chance = 100;
        }
        else
        {
            uint maxEs = hit.MaximumEnergyShield > 0 ? hit.MaximumEnergyShield : (uint)Math.Max(0, get(Stat.MaximumEnergyShield));
            uint maxMana = hit.MaximumMana > 0 ? hit.MaximumMana : (uint)Math.Max(0, get(Stat.MaximumMana));
            double baseThreshold = esPct > 0 && manaPct > 0
                ? Math.Max(maxEs * (esPct / 100.0), maxMana * (manaPct / 100.0))
                : esPct > 0 ? maxEs * (esPct / 100.0)
                : manaPct > 0 ? maxMana * (manaPct / 100.0)
                : maximumLife;
            int addEsPct = get(Stat.AdditionalStunThresholdBasedOnPctOfEnergyShield);
            int flatThreshold = get(Stat.StunThresholdPlus);
            int thresholdInc = get(Stat.StunThresholdPlusPct);
            double threshold = (baseThreshold + flatThreshold + maxEs * (double)addEsPct / 100.0)
                * (1 + thresholdInc / 100.0);
            if (Quantities.HasOverrides)
                threshold = Quantities.OfDouble("player_stun_threshold", threshold, StunThresholdInputs,
                    [baseThreshold + flatThreshold, maxEs, addEsPct, thresholdInc]);
            if (hit.AttackerStunThresholdReductionPct != 0)
            {
                double reduction = hit.AttackerStunThresholdReductionPct;
                if (reduction > 75) reduction = 75 + 25 * (reduction - 75) / (reduction - 50);
                threshold *= 1.0 - reduction / 100.0;
            }
            double physShare = Math.Clamp(hit.PhysicalShare, 0.0, 1.0);
            double inherent = hit.Melee ? 1.25 : 1.0;
            double effectiveDamage = damage * (physShare * inherent + (1.0 - physShare) * (inherent - 0.25))
                * (hit.Melee ? 1.0 : 0.75);
            if (Quantities.HasOverrides)
                effectiveDamage = Quantities.OfDouble("stun_effective_damage", effectiveDamage, StunEffectiveDamageInputs,
                    [damage, physShare, hit.Melee ? 1 : 0]);
            if (effectiveDamage <= 0) return 0;
            chance = threshold <= 0 ? 100 : Math.Min(100, 200 * effectiveDamage / threshold) is var r && r <= 20 ? 0 : r;
            if (Quantities.HasOverrides && threshold > 0)
                chance = Quantities.OfDouble("player_stun_raw_chance", chance, StunRawChanceInputs, [effectiveDamage, threshold]);
            if (chance <= 0) return 0;
        }
        double rawChance = chance;
        int avoidPct = get(Stat.AvoidStunPct);
        if (avoidPct == 0) avoidPct = get(Stat.BaseAvoidStunPct);
        if (hit.ExtraAvoidStunPct != 0) avoidPct = ActorScale.Saturate((long)avoidPct + hit.ExtraAvoidStunPct);
        chance = rawChance * (100 - Math.Clamp(avoidPct, 0, 100)) / 100.0;
        // Retail PoE: having > 0 current Energy Shield when hit grants a multiplicative 50% chance to avoid stun.
        if (applyEnergyShieldAvoidance && ShieldAvoidsStun(hit, get)) chance *= 0.5;
        if (Quantities.HasOverrides)
            chance = Quantities.OfDouble("player_stun_final_chance", chance, StunFinalChanceInputs,
                [rawChance, avoidPct, ShieldAvoidsStun(hit, get) ? 1 : 0]);
        // Generic avoid_interruption_% rolls multiplicatively alongside avoid_stun_% and ES 50% avoid.
        int avoidInterruptPct = get(Stat.AvoidInterruptionPct);
        if (avoidInterruptPct > 0)
            chance = chance * (100 - Math.Clamp(avoidInterruptPct, 0, 100)) / 100.0;
        return chance;
    }

    public static bool ShieldAvoidsStun(HitContext hit, Func<uint, int> get) =>
        hit.HasCurrentEnergyShield && get(Stat.KeystoneEldritchBattery) == 0
        && get(Stat.VirtualEnergyShieldProtectsMana) == 0;

    public static bool EnergyShieldPresent(Func<uint, int> get, int equippedBase = 0) =>
        equippedBase > 0 || get(Stat.MaximumEnergyShield) > 0 || get(Stat.BaseMaximumEnergyShield) > 0;

    /// <summary>Retained for caller compatibility; unknown conditional stun stats are ignored rather than granting
    /// blanket stun immunity.</summary>
    public static bool UnsupportedStat(uint id) => false;

    public static float Duration(Func<uint, int> get, double actionSpeed = 1) =>
        Duration(get, actionSpeed, melee: true);

    public static float Duration(Func<uint, int> get, double actionSpeed, bool melee, double stunDurationIncrease = 0)
    {
        int stunRecovery = get(Stat.StunRecoveryPlusPct);
        if (stunRecovery == 0) stunRecovery = get(Stat.BaseStunRecoveryPlusPct);
        double recovery = 1 + stunRecovery / 100.0;
        double durationInc = get(Stat.StunDurationOnSelfPlusPct) + stunDurationIncrease;
        double duration = 1 + durationInc / 100.0;
        double code = recovery <= 0 || duration <= 0 || !double.IsFinite(actionSpeed) || actionSpeed <= 0 ? 0
            : Math.Ceiling(.35 * (melee ? 1.2 : 1.0) * duration / recovery / actionSpeed / .033) * .033 is var s && s is > 0 and <= 60 ? s : 0;
        if (Quantities.HasOverrides && double.IsFinite(actionSpeed))
            code = Quantities.OfDouble("player_stun_duration_seconds", code, StunDurationInputs, [durationInc, stunRecovery, actionSpeed, melee ? 1 : 0]);
        // Do not let malformed developer stats create an unrepresentable native time or an unbounded input lockout.
        return code is > 0 and <= 60 ? (float)code : 0;
    }

    public static int BlockRecoveryPct(Func<uint, int> get)
    {
        int total = get(Stat.VirtualBlockRecoveryPlusPct);
        if (total != 0) return total;
        int stun = get(Stat.StunRecoveryPlusPct);
        return get(Stat.BlockRecoveryPlusPct) + (stun != 0 ? stun : get(Stat.BaseStunRecoveryPlusPct));
    }

    public static float BlockDuration(Func<uint, int> get, double actionSpeed = 1)
    {
        int recoveryPct = BlockRecoveryPct(get);
        double recovery = 1 + recoveryPct / 100.0;
        // Retail PoE / PoB CalcDefence: base block recovery is 350 ms scaled by 1 / (1 + block_recovery_+% / 100)
        // and action speed, rounded up to a 33 ms tick.
        double code = recovery <= 0 || !double.IsFinite(actionSpeed) || actionSpeed <= 0 ? 0
            : Math.Ceiling(.35 / recovery / actionSpeed / .033) * .033 is var s && s is > 0 and <= 60 ? s : 0;
        if (Quantities.HasOverrides && double.IsFinite(actionSpeed))
            code = Quantities.OfDouble("player_block_recovery_seconds", code, BlockRecoveryInputs, [recoveryPct, actionSpeed]);
        return code is > 0 and <= 60 ? (float)code : 0;
    }
}
