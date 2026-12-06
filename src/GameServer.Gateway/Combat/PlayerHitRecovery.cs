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
        public bool HadRecentHit { get; init; }
        public HitContext(bool hadRecentHit, bool Melee, double PhysicalShare, bool Attack, bool Spell, bool Suppressed,
            bool OnlyPhysical, bool Blocked, bool HasCurrentEnergyShield, bool AlwaysStun)
            : this(Melee, PhysicalShare, Attack, Spell, Suppressed, OnlyPhysical, Blocked, HasCurrentEnergyShield, AlwaysStun)
        {
            HadRecentHit = hadRecentHit;
        }

        public uint MaximumEnergyShield { get; init; }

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

    public static double Chance(int damage, uint maximumLife, Func<uint, int> get) =>
        Chance(damage, maximumLife, get, HitContext.Default);

    public static double Chance(int damage, uint maximumLife, Func<uint, int> get, HitContext hit)
    {
        if ((damage <= 0 && !hit.AlwaysStun) || maximumLife == 0
            || get(Stat.CannotBeStunned) != 0 || get(Stat.BaseCannotBeStunned) != 0
            || !hit.HadRecentHit && get(Stat.CannotBeStunnedIfHaveNotBeenHitRecently) != 0
            || hit.Attack && get(Stat.CannotBeStunnedByAttacks) != 0
            || hit.Spell && get(Stat.CannotBeStunnedBySpells) != 0
            || hit.Suppressed && get(Stat.CannotBeStunnedBySuppressedSpellDamage) != 0
            || hit.OnlyPhysical && get(Stat.CannotBeStunnedByHitsOfOnlyPhysicalDamage) != 0
            || hit.Blocked && get(Stat.CannotBeStunnedByBlockedHits) != 0
            || hit.HasCurrentEnergyShield && get(Stat.OccultistImmuneToStunWhileHasEnergyShield) != 0
            // Unwavering Stance: "Cannot be Stunned".
            || get(Stat.KeystoneUnwaveringStance) != 0
            || get(Stat.MaximumLifeIsOne) != 0
            || get(Stat.AvoidInterruptionPct) != 0) return 0;
        // These need their own threshold calculation. Do not silently use life for a substituted threshold.
        if (get(Stat.StunThresholdBasedOnPctManaInsteadOfLife) != 0
            || get(Stat.StunThresholdBasedOnPctEnergyShieldInsteadOfLife) != 0
            || get(Stat.StunThresholdBasedOnEnergyShieldInsteadOfLife) != 0
            || get(Stat.OccultistStunThresholdIsBasedOnEnergyShieldInsteadOfLife) != 0) return 0;
        double chance;
        if (hit.AlwaysStun)
        {
            chance = 100;
        }
        else
        {
            double threshold = (maximumLife + hit.MaximumEnergyShield * (double)get(Stat.AdditionalStunThresholdBasedOnPctOfEnergyShield) / 100)
                * (1 + get(Stat.StunThresholdPlusPct) / 100.0);
            if (threshold <= 0) return 0;
            double physShare = Math.Clamp(hit.PhysicalShare, 0.0, 1.0);
            double inherent = hit.Melee ? 1.25 : 1.0;
            double effectiveDamage = damage * (physShare * inherent + (1.0 - physShare) * (inherent - 0.25))
                * (hit.Melee ? 1.0 : 0.75);
            chance = Math.Min(100, 200 * effectiveDamage / threshold);
            if (chance <= 20) return 0;
        }
        int avoidPct = get(Stat.AvoidStunPct);
        if (avoidPct == 0) avoidPct = get(Stat.BaseAvoidStunPct);
        chance = chance * (100 - Math.Clamp(avoidPct, 0, 100)) / 100.0;
        // Retail PoE: having > 0 current Energy Shield when hit grants a multiplicative 50% chance to avoid stun.
        if (hit.HasCurrentEnergyShield) chance *= 0.5;
        return chance;
    }

    public static bool EnergyShieldPresent(Func<uint, int> get, int equippedBase = 0) =>
        equippedBase > 0 || get(Stat.MaximumEnergyShield) > 0 || get(Stat.BaseMaximumEnergyShield) > 0;

    // cannot_be_stunned_while_leeching (Endless Hunger) is supported: the stats fold it into cannot_be_stunned while
    // is_leeching, which Chance reads.
    public static bool UnsupportedStat(uint id) => UnsupportedStat(Program.Stats.Name(id), id);

    static bool UnsupportedStat(string name, uint id) =>
        name.StartsWith("cannot_be_stunned_", StringComparison.Ordinal)
            && id is not (Stat.CannotBeStunnedByAttacks or Stat.CannotBeStunnedByHitsOfOnlyPhysicalDamage
                or Stat.CannotBeStunnedBySpells or Stat.CannotBeStunnedBySuppressedSpellDamage or Stat.CannotBeStunnedByBlockedHits
                or Stat.CannotBeStunnedIfHaveNotBeenHitRecently
                or Stat.CannotBeStunnedWhileLeeching or Stat.CannotBeStunnedWith25Rage
                or Stat.CannotBeStunnedWhileNoGemsInHelmet
                or Stat.CannotBeStunnedIfHaveBeenStunnedOrBlockedStunningHitInPast2Seconds
                or Stat.CannotBeStunnedWhileAtMaxEnduranceCharges)
        || name.StartsWith("base_cannot_be_stunned_", StringComparison.Ordinal)
        || name.Contains("avoid_stun", StringComparison.Ordinal)
            && id is not (Stat.AvoidStunPct or Stat.BaseAvoidStunPct or Stat.AvoidStun35PctPerActiveHerald)
        || name.Contains("stun_avoid", StringComparison.Ordinal)
        // The per-charge threshold and recovery stats ChargeEffects expands (Brutal's threshold, Frenzy's recovery) are
        // already in stun_threshold_+% / stun_recovery_+% with the charges held.
        || name.StartsWith("stun_threshold_+%_", StringComparison.Ordinal) && !ChargeEffects.Expands(id)
        || name.StartsWith("stun_recovery_+%_", StringComparison.Ordinal) && !ChargeEffects.Expands(id)
        || name.StartsWith("skill_cannot_be_stunned", StringComparison.Ordinal)
        || id is Stat.StunThresholdPlus or Stat.StunThresholdIncreasedByOvercappedFireResistance
            or Stat.LocalFlaskStunRecoveryPlusPctWhileHealing;

    public static float Duration(Func<uint, int> get, double actionSpeed = 1) =>
        Duration(get, actionSpeed, melee: true);

    public static float Duration(Func<uint, int> get, double actionSpeed, bool melee, double stunDurationIncrease = 0)
    {
        int stunRecovery = get(Stat.StunRecoveryPlusPct);
        if (stunRecovery == 0) stunRecovery = get(Stat.BaseStunRecoveryPlusPct);
        double recovery = 1 + stunRecovery / 100.0;
        double duration = 1 + (get(Stat.StunDurationOnSelfPlusPct) + stunDurationIncrease) / 100.0;
        if (recovery <= 0 || duration <= 0 || !double.IsFinite(actionSpeed) || actionSpeed <= 0) return 0;
        // Action speed also scales the recovery animation; stun_recovery_+% is the separate, additive stun stat.
        // Monster.ot adds 20% more melee stun duration (object_inherent_melee_hit_stun_duration_+%_final = 20).
        double seconds = Math.Ceiling(.35 * (melee ? 1.2 : 1.0) * duration / recovery / actionSpeed / .033) * .033;
        // Do not let malformed developer stats create an unrepresentable native time or an unbounded input lockout.
        return seconds is > 0 and <= 60 ? (float)seconds : 0;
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
        double recovery = 1 + BlockRecoveryPct(get) / 100.0;
        if (recovery <= 0 || !double.IsFinite(actionSpeed) || actionSpeed <= 0) return 0;
        // Retail PoE / PoB CalcDefence: base block recovery is 350 ms scaled by 1 / (1 + block_recovery_+% / 100)
        // and action speed, rounded up to a 33 ms tick.
        double seconds = Math.Ceiling(.35 / recovery / actionSpeed / .033) * .033;
        return seconds is > 0 and <= 60 ? (float)seconds : 0;
    }
}
