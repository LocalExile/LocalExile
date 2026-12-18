using GameServer.Core.World;


/// <summary>Current (3.25+) Rage inputs and derived native stats, independent of any class selection.</summary>
public static class RageStats
{
    internal static readonly uint PainshedTakenFinal = Stat.Of("server_painshed_damage_taken_+%_final");

    public const uint PhysicalAddedAsFirePerRage = Stat.PhysicalDamagePctToAddAsFirePerRage,
        BleedDotMultiplierPerRagePerEquippedAxe = Stat.BleedDotMultiplierPlusPerRageIfEquippedAxe,
        FireDotMultiplierPerRage = Stat.FireDotMultiplierPlusPerRage;

    public static RageState.Inputs Inputs(Func<uint, int> get) => new(
        MaximumBonus: get(Stat.MaximumRage), HalfMaximum: get(Stat.MaximumRageIsHalved) != 0,
        EffectPercent: get(Stat.RageEffectPlusPct), LossDelayMilliseconds: get(Stat.RageLossDelayMs),
        LossDelayRecoveryPercent: get(Stat.RageLossDelayRecoveryRatePlusPct),
        NoInherentLoss: get(Stat.NoInherentRageLoss) != 0 || get(Stat.ShouldNotLoseRage) != 0,
        CannotGain: get(Stat.CannotGainRage) != 0,
        CannotGainDuringSoulGainPrevention: get(Stat.CannotGainRageDuringSoulGainPrevention) != 0,
        MaximumOnHitGainChance: get(Stat.GainMaxRageOnRageGainFromHitPctChance),
        GainOnHit: get(Stat.GainXRageOnHit), GainOnAttackHit: get(Stat.GainXRageOnAttackHit),
        GainOnMeleeHit: get(Stat.GainXRageOnMeleeHit), GainOnAttackCritical: get(Stat.GainXRageOnAttackCrit),
        GainOnMeleeCritical: get(Stat.GainXRageOnMeleeCrit), GainWhenHit: get(Stat.GainXRageWhenHit),
        LossRatePercent: get(Stat.RageDecaySpeedPlusPct), RegenerationPerMinute: get(Stat.BaseRageRegenerationPerMinute))
    {
        MinimumBonus = get(Stat.MinimumRage),
        MaximumIncreasePercent = MaximumIncreasePercent(get),
        AdditionalLossPerMinute = get(Stat.ShouldNotLoseRage) == 0 ? Math.Max(0, get(Stat.AdditionalRageLossPerMinute)) : 0,
        ActiveDrainFractionPerUnitPerSecond = get(Stat.AffectedByBerserk) != 0 ? 0
            : Math.Max(0, get(Stat.LifeLossPctPerMinutePerRageWhileNotLosingRage)) / 6000d,
    };

    // Overwhelming Hate: "Increases and reductions to Maximum Life also apply to Maximum Rage at 20% Value".
    // Client 0x1428b39a0 truncates combined life +% / 5 to an integer percent before scaling base maximum Rage.
    static int MaximumIncreasePercent(Func<uint, int> get, int extraLifePct = 0)
    {
        if (get(Stat.KeystoneAbyssMurderous) == 0) return 0;
        int abyssalJewels = Math.Max(0, get(Stat.NumberOfAbyssJewels));
        long lifePct = (long)get(Stat.MaximumLifePlusPct) + get(Stat.MaximumLifeManaAndEnergyShieldPlusPct)
            + (long)get(Stat.MaximumLifePlusPctPerAbyssalJewelAffectingYou) * abyssalJewels + extraLifePct;
        return ActorScale.Saturate(lifePct / 5);
    }

    public static RageState.Inputs Inputs(Player player, Func<uint, int> get)
    {
        Game.ConfigureWildSavagery(player, get);
        var inputs = Inputs(get);
        if (get(Stat.KeystoneAbyssMurderous) != 0
            && get(Stat.MaximumLifePlusPctWhileNoGemsInGloves) is int glovesLife and not 0
            && Game.EquipmentSlotHasNoGems(player, PlayerInventories.Gloves))
            inputs = inputs with { MaximumIncreasePercent = MaximumIncreasePercent(get, glovesLife) };
        int swordBonus = get(Stat.MaximumRagePerEquippedOneHandedSword);
        if (swordBonus != 0 && WieldingSword(Game.ActiveMainHand(player)?.Type?.Class, Game.ActiveOffHand(player)?.Type?.Class))
            inputs = inputs with { MaximumBonus = ActorScale.Saturate(inputs.MaximumBonus + (long)swordBonus) };
        return inputs with { NonDelayingRegenerationPerMinute = ManaRegenerationPerMinute(player, get) };
    }

    internal static bool WieldingSword(string? main, string? off)
    {
        static bool Sword(string? name) => name is "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword";
        return Sword(main) || Sword(off);
    }

    static readonly string[] ManaRegenInputs = ["gross_mana_per_min", "divisor"],
        AttackDamageInputs = ["percent"];

    internal static double ManaRegenerationPerMinute(Player player, Func<uint, int> get)
    {
        int divisor = get(Stat.Regenerate1RagePerXManaRegeneration);
        if (divisor <= 0 || get(Stat.MapPlayersNoRegenerationIncludingEs) != 0 || get(Stat.CannotLeechOrRegenerateMana) != 0)
            return 0;
        double gross = PanelStats.GrossManaRegenerationPerMinute(get, player.Pools.Mana);
        double code = Math.Max(0, gross / divisor);
        return !Quantities.HasOverrides ? code
            : Math.Max(0, Quantities.OfDouble("rage_mana_regen_scaled", code, ManaRegenInputs, [gross, divisor]));
    }

    /// <summary>
    /// Expands the verified item coefficients once from the authoritative effective Rage into the exact stats their
    /// existing consumers read. The axe-qualified source is already removed by StatConditions when no active axe is
    /// equipped; it is not multiplied by the number of axes.
    /// </summary>
    public static void ExpandItems(StatMap stats, int effectiveRage)
    {
        if (effectiveRage <= 0) return;
        Add(PhysicalAddedAsFirePerRage, Stat.PhysicalDamagePctToAddAsFire);
        Add(BleedDotMultiplierPerRagePerEquippedAxe, Stat.BleedingDotMultiplierPlus);
        Add(FireDotMultiplierPerRage, Stat.FireDotMultiplierPlus);
        if (effectiveRage >= 10)
        {
            Add(Stat.AreaOfEffectPlusPctPer10Rage, Stat.BaseSkillAreaOfEffectPlusPct, 10);
            Add(Stat.PhysicalDamagePlusPctPer10Rage, Stat.PhysicalDamagePlusPct, 10);
        }
        return;

        void Add(uint coefficient, uint target, int step = 1)
        {
            int perRage = Game.RageStat(stats, coefficient);
            if (perRage == 0 || !(target is var key)) return;
            long contribution = (long)perRage * (effectiveRage / step);
            stats[key] = (int)Math.Clamp((long)stats.GetValueOrDefault(key) + contribution, int.MinValue, int.MaxValue);
        }
    }

    // Preserve fractional ranges, but multiply before dividing: 100 * (1 + 15 / 100.0) can fall below 115
    // and the native panel then floors it to 114. Promote before adding, including saturated effective Rage.
    public static DamagePacket ApplyAttack(DamagePacket hit, Func<uint, int> get)
    {
        int percent = get(Stat.AttackDamagePlusPctFinalFromRage);
        if (percent == 0) return hit;
        double numerator = Math.Max(0, 100.0 + percent);
        if (Quantities.HasOverrides)
            numerator = Math.Max(0, Quantities.OfDouble("rage_attack_damage_numerator", numerator, AttackDamageInputs, [percent]));
        if (numerator <= 0) return DamagePacket.Empty;
        return hit.Select((_, range) => new(range.Min * numerator / 100.0, range.Max * numerator / 100.0));
    }

    public static IEnumerable<(uint Name, int Value)> Display(RageState.Value value, RageState.Inputs inputs)
    {
        yield return (Stat.CurrentRage, value.Current);
        yield return (Stat.VirtualMaximumRage, value.Maximum);
        yield return (Stat.EffectiveRageForPerRageEffects, value.Effective);
        yield return (Stat.AttackDamagePlusPctFinalFromRage, value.Effective);
        yield return (Stat.IsAtMaximumRage, value.Maximum > 0 && value.Current == value.Maximum ? 1 : 0);
        yield return (Stat.VirtualRageLossDelayMs, (int)Math.Min(int.MaxValue, inputs.LossDelaySeconds * 1000));
    }
}
