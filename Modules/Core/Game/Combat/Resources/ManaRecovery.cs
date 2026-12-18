/// <summary>Stat-driven Mana costs.</summary>
public static class ManaRecoveryRules
{
    public const uint RagePer200 = Stat.GainXRagePer200ManaSpent;
    public static int Cost(int supportedBase, Func<uint, int> player, bool? channelled = null, double more = 1) =>
        Cost(supportedBase, player, channelled, more, applyManaEfficiency: true);

    public static int Cost(int supportedBase, Func<uint, int> player, bool? channelled, double more, bool applyManaEfficiency) =>
        Cost(supportedBase, player, channelled, more, applyManaEfficiency, 100);

    internal static int Cost(int supportedBase, Func<uint, int> player, bool? channelled, double more, bool applyManaEfficiency,
        int focusedPercent)
    {
        // Game.exe 3.29.3c/d cost order (FUN_1428a9940 / FUN_1428aa7c0 / FUN_1428ab210 / FUN_1428ad270):
        // 1. Base supported cost + increased/reduced cost
        // 2. Resource-specific %_final (0x377e/0x377f) -> generic CostPlusPctFinal (0x3780) -> Fanaticism/more/etc.
        // 3. Cost Efficiency (Skill + Mana/Life efficiency according to converted resource)
        // 4. Flat total cost (0x1ca5/0x3794, and fixed-cost overrides in callers)
        decimal scaled = ModifiedCost(IncreasedCost(supportedBase, player, channelled), player, channelled, more, applyManaEfficiency, focusedPercent);
        // Flat total-cost modifiers apply after support multipliers, percentage modifiers, and Cost Efficiency. The skill's
        // type, rather than whether the actor is presently channelling, selects the channel-specific term.
        return (int)Math.Clamp(scaled + FlatManaCost(player, channelled), 0m, int.MaxValue);
    }

    /// <summary>A cost per minute (Bladefall of Trarthus's share of maximum mana): the same increases, reductions,
    /// efficiency and final multipliers as a cost per use, without the flat per-use additions.</summary>
    public static int CostPerMinute(int basePerMinute, Func<uint, int> player)
    {
        if (basePerMinute <= 0) return 0;
        decimal scaled = ModifiedCost(IncreasedCost(basePerMinute, player), player, channelled: null, more: 1,
            applyManaEfficiency: true, focusedPercent: 100);
        return (int)Math.Clamp(scaled, 0m, int.MaxValue);
    }

    static readonly string[] s_manaCostReducedBaseInputs = ["base_cost", "reduction"];
    static readonly string[] s_manaCostScaledIncreasedInputs = ["reduced", "inc_pct"];
    static readonly string[] s_manaCostMoreScaledInputs = ["scaled", "more"];
    static readonly string[] s_manaCostInspirationScaledInputs = ["scaled", "inspiration"];
    static readonly string[] s_manaCostFocusedScaledInputs = ["scaled", "focused_pct"];
    static readonly string[] s_manaCostFinalMultipliedInputs = ["scaled", "staff", "vertex"];
    static readonly string[] s_costAfterEfficiencyInputs = ["scaled", "efficiency"];
    static readonly string[] s_manaCostLifeSplitPctInputs = ["base_split", "attack_split"];

    static decimal IncreasedCost(int supportedBase, Func<uint, int> player, bool? channelled = null)
    {
        // These are base changes, unlike the flat "Total Mana Cost" modifiers applied after efficiency.
        if (channelled is bool channel)
            supportedBase = ActorScale.Saturate((long)supportedBase + player(channel
                ? Stat.BaseManaCostPlusWithChannellingSkills : Stat.BaseManaCostPlusWithNonChannellingSkills));
        // The published cost takes a floored reduction off the base, not a floored product: base 55 with 47% less and a
        // flat -14 publishes 16 (flooring the product gives 15), 50% less publishes 14 (13). Those samples carry no
        // increase, so a reduction together with an increased mana cost is not measured: the increase keeps its own floor.
        bool hasOverrides = Quantities.HasOverrides;
        int reduction = player(Stat.BaseManaCostMinusPct);
        decimal baseCost = Math.Max(0, supportedBase);
        decimal reduced = reduction > 0
            ? baseCost - decimal.Floor(baseCost * Math.Min(100, reduction) / 100m)
            : baseCost * (100m - reduction) / 100m;
        if (hasOverrides)
            reduced = Quantities.Of("mana_cost_reduced_base", reduced, s_manaCostReducedBaseInputs, [supportedBase, reduction]);
        long costInc = (long)player(Stat.ManaCostPlusPct) + player(Stat.BaseCostPlusPct);
        decimal scaled = decimal.Floor(reduced * Math.Max(0m, 100m + costInc) / 100m);
        if (hasOverrides)
            scaled = Quantities.Of("mana_cost_scaled_increased", scaled, s_manaCostScaledIncreasedInputs, [reduced, costInc]);
        return scaled;
    }

    static decimal ModifiedCost(decimal scaled, Func<uint, int> player, bool? channelled, double more,
        bool applyManaEfficiency, int focusedPercent)
    {
        bool convertsToLife = ConvertsManaToLife(player);
        // Resource conversion precedes resource-specific %_final multipliers and Cost Efficiency.
        // Per Game.exe (FUN_1428a9940 / FUN_1428ab210), %_final cost multipliers run BEFORE Cost Efficiency,
        // and flat total-cost modifiers run AFTER Cost Efficiency.
        scaled = ApplyFinalCostMultipliers(scaled, player, isLife: convertsToLife, channelled, more, focusedPercent);
        long efficiency = convertsToLife
            ? (long)player(Stat.BaseSkillCostEfficiencyPlusPct) + player(Stat.BaseLifeCostEfficiencyPlusPct)
            : (long)player(Stat.BaseSkillCostEfficiencyPlusPct)
                + (applyManaEfficiency ? player(ItemChargeCosts.ManaEfficiency) : 0);
        return efficiency != 0 ? ApplyCostEfficiency(scaled, efficiency) : scaled;
    }

    static decimal ApplyTruncatedFinal(decimal scaled, int pct) =>
        pct == 0 ? scaled : Math.Max(0m, scaled + decimal.Truncate(scaled * pct / 100m));

    static decimal ApplyFinalCostMultipliers(decimal scaled, Func<uint, int> player, bool isLife,
        bool? channelled, double more, int focusedPercent)
    {
        bool hasOverrides = Quantities.HasOverrides;
        // Game.exe applies resource-specific %_final (0x377e/0x377f) before generic CostPlusPctFinal (0x3780),
        // each using integer truncation: cost + (pct * cost) / 100.
        scaled = ApplyTruncatedFinal(scaled, player(isLife ? Stat.LifeCostPlusPctFinal : Stat.ManaCostPlusPctFinal));
        scaled = ApplyTruncatedFinal(scaled, player(Stat.CostPlusPctFinal));
        scaled = Math.Clamp(FanaticismCost(scaled, player), 0m, int.MaxValue);
        if (more != 1)
        {
            double codeMore = Math.Clamp(Math.Round((double)scaled * more), 0, int.MaxValue);
            if (hasOverrides)
                codeMore = Math.Clamp(Quantities.OfDouble("mana_cost_more_scaled", codeMore, s_manaCostMoreScaledInputs, [(double)scaled, more]), 0, int.MaxValue);
            scaled = (decimal)codeMore;
        }
        int inspiration = player(Stat.SupportInspirationManaCostPlusPctFinal);
        if (!isLife && inspiration != 0)
        {
            decimal insp = decimal.Round(scaled * Math.Max(0m, 1m + inspiration / 100m), 0, MidpointRounding.AwayFromZero);
            scaled = !hasOverrides ? insp : Quantities.Of("mana_cost_inspiration_scaled", insp, s_manaCostInspirationScaledInputs, [scaled, inspiration]);
        }
        if (channelled == true && player(Stat.CastingSpell) != 0
            && player(Stat.ChannellingSpellManaCostPlusPctFinalFromSpiritInfusion) is int spiritCost and not 0)
        {
            decimal sc = decimal.Round(scaled * Math.Max(0m, 1m + spiritCost / 100m), 0, MidpointRounding.AwayFromZero);
            scaled = !hasOverrides ? sc : Quantities.Of("mana_cost_inspiration_scaled", sc, s_manaCostInspirationScaledInputs, [scaled, spiritCost]);
        }
        if (!isLife)
            scaled = ApplyManaFinalMultipliers(scaled, player);
        decimal focused = focusedPercent == 100 ? scaled : decimal.Floor(scaled * focusedPercent / 100m);
        return !hasOverrides ? focused
            : Quantities.Of("mana_cost_focused_scaled", focused, s_manaCostFocusedScaledInputs, [scaled, focusedPercent]);
    }

    static decimal ApplyManaFinalMultipliers(decimal scaled, Func<uint, int> player)
    {
        int staff = player(Stat.SkillManaCostPlusPctFinalFromManaInfusedStaff);
        int vertex = player(Stat.SupportVertexManaCostPlusPctFinal);
        decimal code = staff == 0 && vertex == 0 ? scaled
            : decimal.Round(scaled * (Math.Max(0m, 100m + staff) / 100m * (Math.Max(0m, 100m + vertex) / 100m)), 0, MidpointRounding.AwayFromZero);
        return !Quantities.HasOverrides ? code
            : Quantities.Of("mana_cost_final_multiplied", code, s_manaCostFinalMultipliedInputs, [scaled, staff, vertex]);
    }

    public static decimal ApplyCostEfficiency(decimal scaled, long efficiency)
    {
        decimal denominator = 100m + efficiency;
        decimal code = efficiency == 0 ? scaled
            : denominator <= 0 ? (scaled <= 0 ? 0 : int.MaxValue)
            : decimal.Round(scaled * 100 / denominator, 0, MidpointRounding.AwayFromZero);
        return !Quantities.HasOverrides ? code
            : Quantities.Of("cost_after_efficiency", code, s_costAfterEfficiencyInputs, [scaled, efficiency]);
    }

    /// <summary>Percentage of Mana cost paid as Life instead: Life6 Mastery's
    /// <c>base_skill_cost_life_instead_of_mana_%</c> for all skills plus Cannibalistic Rite's
    /// <c>base_attack_skill_cost_life_instead_of_mana_%</c> for attacks, clamped to 0..100.</summary>
    public static int LifeCostSplitPct(Func<uint, int> player, bool isAttack)
    {
        int baseSplit = player(Stat.BaseSkillCostLifeInsteadOfManaPct);
        int attackSplit = isAttack ? player(Stat.BaseAttackSkillCostLifeInsteadOfManaPct) : 0;
        int code = Math.Clamp(baseSplit + attackSplit, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("mana_cost_life_split_pct", code, s_manaCostLifeSplitPctInputs, [baseSplit, attackSplit]),
                0m, int.MaxValue);
    }

    /// <summary>Splits a skill's Mana cost into a Life share and remaining Mana share (Life6 Mastery's
    /// <c>base_skill_cost_life_instead_of_mana_%</c> and Cannibalistic Rite's
    /// <c>base_attack_skill_cost_life_instead_of_mana_%</c>), applying <c>%_final</c> cost multipliers before Cost Efficiency
    /// and flat total cost modifiers last (matching Game.exe 3.29.3c).</summary>
    public static (int ManaCost, int PreEfficiencyManaCost, int LifeCost) SplitCostToLife(
        int supportedBase, Func<uint, int> player, bool? channelled, double more, int splitPercent) =>
        SplitCostToLife(supportedBase, player, channelled, more, splitPercent, 100);

    internal static (int ManaCost, int PreEfficiencyManaCost, int LifeCost) SplitCostToLife(
        int supportedBase, Func<uint, int> player, bool? channelled, double more, int splitPercent, int focusedPercent)
    {
        int split = Math.Clamp(splitPercent, 0, 100);
        decimal increased = IncreasedCost(supportedBase, player, channelled);
        long flat = FlatManaCost(player, channelled);

        // Split base-increased cost conservatively before resource-specific efficiency and % total cost modifiers.
        decimal baseLife = decimal.Round(increased * split / 100m, 0, MidpointRounding.AwayFromZero);
        decimal baseMana = increased - baseLife;
        long flatLife = (long)decimal.Round(flat * (decimal)split / 100m, 0, MidpointRounding.AwayFromZero);
        long flatMana = flat - flatLife;

        long skillEfficiency = player(Stat.BaseSkillCostEfficiencyPlusPct);
        long lifeEfficiency = skillEfficiency + player(Stat.BaseLifeCostEfficiencyPlusPct);
        long manaEfficiency = skillEfficiency + player(ItemChargeCosts.ManaEfficiency);

        // Life share: Life-specific increases -> %_final multipliers -> Life Cost Efficiency -> flat share.
        int lifeSpecificPct = player(Stat.BaseLifeCostPlusPct) + player(Stat.LifeCostPlusPct);
        decimal lifeScaled = lifeSpecificPct != 0
            ? decimal.Floor(baseLife * Math.Max(0m, 100m + lifeSpecificPct) / 100m)
            : baseLife;
        lifeScaled = ApplyFinalCostMultipliers(lifeScaled, player, isLife: true, channelled, more, focusedPercent);
        if (lifeEfficiency != 0)
            lifeScaled = ApplyCostEfficiency(lifeScaled, lifeEfficiency);

        // Mana share: %_final multipliers -> Mana Cost Efficiency -> flat share.
        decimal manaPreEff = ApplyFinalCostMultipliers(baseMana, player, isLife: false, channelled, more, focusedPercent);
        decimal manaScaled = manaEfficiency != 0 ? ApplyCostEfficiency(manaPreEff, manaEfficiency) : manaPreEff;

        // Petrified Blood life-basis Mana share (without Mana-only efficiency).
        decimal basisScaled = skillEfficiency != 0 ? ApplyCostEfficiency(manaPreEff, skillEfficiency) : manaPreEff;

        // Negative flat cost modifiers can reduce the effective total cost to zero (charging 0 Life and 0 Mana).
        if (lifeScaled + manaScaled + flat <= 0m) return (0, 0, 0);

        int lifeCost = (int)Math.Clamp(lifeScaled + flatLife, 0m, int.MaxValue);
        int manaCost = (int)Math.Clamp(manaScaled + flatMana, 0m, int.MaxValue);
        int lifeBasisMana = (int)Math.Clamp(basisScaled + flatMana, 0m, int.MaxValue);
        return (manaCost, lifeBasisMana, lifeCost);
    }

    // Total Life cost is adjusted once, after native and converted costs have been combined.
    internal static int AdjustTotalLifeCost(int life, Func<uint, int> get, bool channelled)
    {
        if (life <= 0) return 0;
        long total = (long)life + get(Stat.SkillLifeCostPlus)
            + get(channelled ? Stat.SkillLifeCostPlusWithChannellingSkills : Stat.SkillLifeCostPlusWithNonChannellingSkills);
        return (int)Math.Clamp(total, 0, int.MaxValue);
    }

    public static long FlatManaCost(Func<uint, int> player, bool? channelled)
    {
        long flat = player(Stat.SkillManaCostPlus);
        if (channelled is bool channel)
            flat += player(channel ? Stat.SkillManaCostPlusWithChannellingSkills
                : Stat.SkillManaCostPlusWithNonChannellingSkills);
        return flat;
    }

    public static bool ConvertsManaToLife(Func<uint, int> stat) => stat(Stat.KeystoneBloodMagic) != 0
        || stat(Lifetap.CostLifeStat) != 0 || stat(Lifetap.AlternateCostLifeStat) != 0;

    public static int ResourceCost(decimal scaled, long efficiency) =>
        (int)Math.Clamp(efficiency != 0 ? ApplyCostEfficiency(scaled, efficiency) : scaled, 0, int.MaxValue);

    public static int LifeCost(long nativeLife, Func<uint, int> stat)
    {
        decimal scaled = decimal.Floor(Math.Max(0L, nativeLife) * Math.Max(0m, 100m + stat(Stat.BaseCostPlusPct)
            + stat(Stat.BaseLifeCostPlusPct) + stat(Stat.LifeCostPlusPct)) / 100m);
        scaled = ApplyTruncatedFinal(scaled, stat(Stat.LifeCostPlusPctFinal));
        scaled = ApplyTruncatedFinal(scaled, stat(Stat.CostPlusPctFinal));
        scaled = FanaticismCost(scaled, stat);
        long efficiency = (long)stat(Stat.BaseSkillCostEfficiencyPlusPct) + stat(Stat.BaseLifeCostEfficiencyPlusPct);
        if (efficiency != 0) scaled = ApplyCostEfficiency(scaled, efficiency);
        return (int)Math.Clamp(scaled, 0m, int.MaxValue);
    }

    public static int EnergyShieldCost(long baseEs, Func<uint, int> stat)
    {
        decimal scaled = decimal.Floor(Math.Max(0L, baseEs) * Math.Max(0m, 100m + stat(Stat.BaseCostPlusPct)) / 100m);
        scaled = ApplyTruncatedFinal(scaled, stat(Stat.CostPlusPctFinal));
        scaled = FanaticismCost(scaled, stat);
        long efficiency = stat(Stat.BaseSkillCostEfficiencyPlusPct);
        if (efficiency != 0) scaled = ApplyCostEfficiency(scaled, efficiency);
        return (int)Math.Clamp(scaled, 0m, int.MaxValue);
    }

    // Fanaticism multiplies each resource cost of a self-cast spell after its increases (ReminderText 229).
    internal static decimal FanaticismCost(decimal scaled, Func<uint, int> stat) =>
        stat(Stat.CastingSpell) != 0 && stat(Stat.IsNotHandCast) == 0
            && stat(Stat.FanaticismHandCastManaCostPlusPct) is int fanaticismCost and not 0
            ? decimal.Round(scaled * Math.Max(0m, 1m + fanaticismCost / 100m), 0, MidpointRounding.AwayFromZero)
            : scaled;
}

/// <summary>Owned mana-spend progress and exact hit recoup. ReminderTextRecoup pins four game seconds, which "Recoup
/// Effects instead occur over 3 seconds" shortens to three.</summary>
public sealed class ManaRecoupState(UtilityFlasks.Effects? manaRestrictions)
{
    public ManaRecoupState() : this(null) { }

    public const double RecoupSeconds = 4;
    int rageRemainder, frenzyRemainder, powerRemainder, onslaughtRemainder, surgeRemainder;
    public int SpentRemainder => rageRemainder;
    readonly record struct Grant(double Until, decimal Rate, decimal Remaining);
    readonly List<Grant> recoup = [];
    double at;
    decimal pending;

    public void Observe(int ragePer200) { if (ragePer200 <= 0) rageRemainder = 0; }

    public void Observe(int ragePer200, int frenzyPer200, int powerPer200)
    {
        Observe(ragePer200);
        if (frenzyPer200 <= 0) frenzyRemainder = 0;
        if (powerPer200 <= 0) powerRemainder = 0;
    }

    internal void ObserveSpendBuffs(int onslaught, int surge)
    {
        if (onslaught <= 0) onslaughtRemainder = 0;
        if (surge <= 0) surgeRemainder = 0;
    }

    internal bool ManaForOnslaught(uint amount, int enabled) => Spend(amount, enabled, ref onslaughtRemainder) > 0;
    internal bool LifeForArcaneSurge(uint amount, int enabled) => Spend(amount, enabled, ref surgeRemainder) > 0;

    static long Spend(uint amount, int per200, ref int remainder)
    {
        if (per200 <= 0) { remainder = 0; return 0; }
        long total = remainder + (long)amount;
        remainder = (int)(total % 200);
        return total / 200 * per200;
    }

    public long Spent(uint amount, int ragePer200) => Spend(amount, ragePer200, ref rageRemainder);

    public (int Frenzy, int Power) SpentForCharges(uint amount, int frenzyPer200, int powerPer200) =>
        ((int)Math.Min(int.MaxValue, Spend(amount, frenzyPer200, ref frenzyRemainder)),
            (int)Math.Min(int.MaxValue, Spend(amount, powerPer200, ref powerRemainder)));
    /// <param name="seconds">The window the hit's recoup is paid over: <see cref="RecoupSeconds"/>, or three with
    /// "Recoup Effects instead occur over 3 seconds" (<see cref="Game.ManaRecoupSeconds"/>). The total is the same;
    /// only the rate changes.</param>
    public void Hit(double now, int damage, int percent, double seconds) => Hit(now, damage, percent, seconds, 1);

    static readonly string[] s_manaRecoupTotalInputs = ["damage", "percent", "recovery_rate"];
    static readonly string[] s_manaRecoupRatePerSecInputs = ["total", "seconds"];

    public void Hit(double now, int damage, int percent, double seconds, double recoveryRate)
    {
        if (damage <= 0 || percent <= 0) { Integrate(now); return; }
        if (Quantities.HasOverrides)
        {
            Integrate(now);
            if (!(seconds > 0) || !double.IsFinite(seconds) || !(recoveryRate > 0) || !double.IsFinite(recoveryRate)) return;
            decimal total = damage * (decimal)percent / 100m * (decimal)recoveryRate;
            total = Quantities.Of("mana_recoup_total", total, s_manaRecoupTotalInputs, [damage, percent, (decimal)recoveryRate]);
            if (total > 0)
            {
                decimal rate = Quantities.Of("mana_recoup_rate_per_sec", total / (decimal)seconds, s_manaRecoupRatePerSecInputs,
                    [total, (decimal)seconds]);
                if (rate > 0) recoup.Add(new(now + seconds, rate, total));
            }
            return;
        }
        RecoverOver(now, damage * (decimal)percent / 100m, seconds, recoveryRate);
    }

    internal void RecoverOver(double now, decimal amount, double seconds, double recoveryRate)
    {
        Integrate(now);
        if (amount <= 0 || !(seconds > 0) || !double.IsFinite(seconds)
            || !(recoveryRate > 0) || !double.IsFinite(recoveryRate)) return;
        decimal total = amount * (decimal)recoveryRate;
        if (total > 0)
        {
            decimal rate = total / (decimal)seconds;
            if (Quantities.HasOverrides)
                rate = Quantities.Of("mana_recoup_rate_per_sec", rate, s_manaRecoupRatePerSecInputs, [total, (decimal)seconds]);
            if (rate > 0) recoup.Add(new(now + seconds, rate, total));
        }
    }
    void Integrate(double now)
    {
        for (int i = 0; i < recoup.Count; i++)
        {
            var r = recoup[i];
            // Settle the exact remaining amount at expiry, instead of losing an integer boundary to double time.
            decimal earned = now >= r.Until ? r.Remaining
                : Math.Min(r.Remaining, (decimal)Math.Max(0, now - at) * r.Rate);
            if (manaRestrictions is { TracksManaRecoveryRestrictions: true } && earned > 0)
            {
                double end = Math.Min(now, r.Until);
                double allowed = manaRestrictions.ManaRecoverySeconds(at, end);
                if (allowed >= end - at) pending += earned;
                else if (allowed > 0) pending += Math.Min(earned, (decimal)allowed * r.Rate);
            }
            else pending += earned;
            recoup[i] = r with { Remaining = r.Remaining - earned };
        }
        at = Math.Max(now, at);
        for (int i = recoup.Count - 1; i >= 0; i--)
            if (recoup[i].Until <= now) recoup.RemoveAt(i);
    }
    // Keep sub-point recoup owned here in decimal. Handing repeated double fractions to another carry loses a point
    // at exact expiry; publishing whole earned points is the resource writer's existing visible granularity.
    public double Take(double now)
    {
        Integrate(now); decimal whole = decimal.Truncate(pending); pending -= whole; return (double)whole;
    }
    public void DiscardRecoveryFraction() => pending = 0;
    public void Clear() { rageRemainder = frenzyRemainder = powerRemainder = onslaughtRemainder = surgeRemainder = 0; recoup.Clear(); at = 0; pending = 0; }
    public sealed record Carried(int Spent, decimal Pending, (double Seconds, decimal Rate, decimal Remaining)[] Recoup)
    {
        public int FrenzySpent { get; init; }
        public int PowerSpent { get; init; }
        public int OnslaughtSpent { get; init; }
        public int SurgeSpent { get; init; }
    }
    public Carried Capture(double now)
    {
        Integrate(now);
        return new(SpentRemainder, pending, [.. recoup.Select(r => (r.Until - now, r.Rate, r.Remaining))])
            { FrenzySpent = frenzyRemainder, PowerSpent = powerRemainder,
                OnslaughtSpent = onslaughtRemainder, SurgeSpent = surgeRemainder };
    }
    public Carried Carry(double now) { var value = Capture(now); Clear(); return value; }
    public void Restore(Carried value, double now)
    {
        Clear(); rageRemainder = value.Spent; frenzyRemainder = value.FrenzySpent; powerRemainder = value.PowerSpent;
        onslaughtRemainder = value.OnslaughtSpent; surgeRemainder = value.SurgeSpent;
        pending = value.Pending; at = now;
        recoup.AddRange(value.Recoup.Select(r => new Grant(now + r.Seconds, r.Rate, r.Remaining)));
    }
}
