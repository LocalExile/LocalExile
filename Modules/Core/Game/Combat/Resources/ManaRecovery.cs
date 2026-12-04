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
        decimal scaled = ScaledCost(supportedBase, player, channelled, more, focusedPercent);
        // Resource conversion precedes resource-specific efficiency. Mana efficiency cannot reduce a Life cost,
        // while generic/skill Cost Efficiency reduces both Mana and Life costs.
        if (!ConvertsManaToLife(player))
        {
            scaled = ApplyManaFinalMultipliers(scaled, player);
            long efficiency = (long)player(Stat.BaseSkillCostEfficiencyPlusPct)
                + (applyManaEfficiency ? player(ItemChargeCosts.ManaEfficiency) : 0);
            if (efficiency != 0)
                scaled = ApplyCostEfficiency(scaled, efficiency);
        }
        else
        {
            long efficiency = (long)player(Stat.BaseSkillCostEfficiencyPlusPct)
                + player(Stat.BaseLifeCostEfficiencyPlusPct);
            if (efficiency != 0)
                scaled = ApplyCostEfficiency(scaled, efficiency);
        }
        // Flat total-cost modifiers apply after support multipliers and percentage modifiers. The skill's type,
        // rather than whether the actor is presently channelling, selects the channel-specific term.
        return (int)Math.Clamp(scaled + FlatManaCost(player, channelled), 0m, int.MaxValue);
    }

    static decimal ScaledCost(int supportedBase, Func<uint, int> player, bool? channelled, double more, int focusedPercent)
    {
        // The published cost takes a floored reduction off the base, not a floored product: base 55 with 47% less and a
        // flat -14 publishes 16 (flooring the product gives 15), 50% less publishes 14 (13). Those samples carry no
        // increase, so a reduction together with an increased mana cost is not measured: the increase keeps its own floor.
        int reduction = player(Stat.BaseManaCostMinusPct);
        decimal reduced = ComputeReducedBase(supportedBase, reduction);
        decimal scaled = ComputeIncreasedScaled(reduced, player(Stat.ManaCostPlusPct) + player(Stat.BaseCostPlusPct));
        scaled = Math.Clamp(FanaticismCost(scaled, player), 0m, int.MaxValue);
        if (more != 1)
            scaled = ComputeMoreScaled(scaled, more);
        int inspiration = player(Stat.SupportInspirationManaCostPlusPctFinal);
        if (inspiration != 0)
            scaled = ComputeInspirationScaled(scaled, inspiration);
        if (channelled == true && player(Stat.CastingSpell) != 0
            && player(Stat.ChannellingSpellManaCostPlusPctFinalFromSpiritInfusion) is int spiritCost and not 0)
            scaled = decimal.Round(scaled * Math.Max(0m, 1m + spiritCost / 100m), 0, MidpointRounding.AwayFromZero);
        return ComputeFocusedScaled(scaled, focusedPercent);
    }

    static decimal ApplyManaFinalMultipliers(decimal scaled, Func<uint, int> player) =>
        ComputeFinalMultiplied(scaled, player(Stat.SkillManaCostPlusPctFinalFromManaInfusedStaff),
            player(Stat.SupportVertexManaCostPlusPctFinal));

    static readonly string[] CostEfficiencyInputs = ["scaled", "efficiency"], LifeSplitInputs = ["base_split", "attack_split"],
        ReducedBaseInputs = ["base_cost", "reduction"], IncreasedScaledInputs = ["reduced", "inc_pct"],
        FinalMultInputs = ["scaled", "staff", "vertex"],
        MoreScaledInputs = ["scaled", "more"], InspirationScaledInputs = ["scaled", "inspiration"],
        FocusedScaledInputs = ["scaled", "focused_pct"];
    static int _costFormulaVersion = -1;
    static Formula? _costEfficiencyFormula, _lifeSplitFormula, _reducedBaseFormula, _increasedScaledFormula, _finalMultFormula,
        _moreScaledFormula, _inspirationScaledFormula, _focusedScaledFormula;

    static void RefreshCostFormula()
    {
        int version = Quantities.Version;
        if (version == _costFormulaVersion) return;
        _costEfficiencyFormula = Quantities.For("cost_after_efficiency", CostEfficiencyInputs);
        _lifeSplitFormula = Quantities.For("mana_cost_life_split_pct", LifeSplitInputs);
        _reducedBaseFormula = Quantities.For("mana_cost_reduced_base", ReducedBaseInputs);
        _increasedScaledFormula = Quantities.For("mana_cost_scaled_increased", IncreasedScaledInputs);
        _finalMultFormula = Quantities.For("mana_cost_final_multiplied", FinalMultInputs);
        _moreScaledFormula = Quantities.For("mana_cost_more_scaled", MoreScaledInputs, inDoubles: true);
        _inspirationScaledFormula = Quantities.For("mana_cost_inspiration_scaled", InspirationScaledInputs);
        _focusedScaledFormula = Quantities.For("mana_cost_focused_scaled", FocusedScaledInputs);
        _costFormulaVersion = version;
    }

    public static decimal ComputeMoreScaled(decimal scaled, double more)
    {
        RefreshCostFormula();
        decimal code = (decimal)Math.Clamp(Math.Round((double)scaled * more), 0, int.MaxValue);
        return _moreScaledFormula is { } f ? (decimal)Math.Clamp(Quantities.RunDouble(f, (double)code, [(double)scaled, more]), 0, int.MaxValue) : code;
    }

    public static decimal ComputeInspirationScaled(decimal scaled, int inspiration)
    {
        RefreshCostFormula();
        decimal code = decimal.Round(scaled * Math.Max(0m, 1m + inspiration / 100m), 0, MidpointRounding.AwayFromZero);
        return _inspirationScaledFormula is { } f ? Quantities.Run(f, code, [scaled, inspiration]) : code;
    }

    public static decimal ComputeFocusedScaled(decimal scaled, int focusedPercent)
    {
        RefreshCostFormula();
        decimal code = focusedPercent == 100 ? scaled : decimal.Floor(scaled * focusedPercent / 100m);
        return _focusedScaledFormula is { } f ? Quantities.Run(f, code, [scaled, focusedPercent]) : code;
    }

    public static decimal ComputeReducedBase(int supportedBase, int reduction)
    {
        RefreshCostFormula();
        decimal baseCost = Math.Max(0, supportedBase);
        decimal code = reduction > 0
            ? baseCost - decimal.Floor(baseCost * Math.Min(100, reduction) / 100m)
            : baseCost * (100m - reduction) / 100m;
        return _reducedBaseFormula is { } f ? Quantities.Run(f, code, [supportedBase, reduction]) : code;
    }

    public static decimal ComputeIncreasedScaled(decimal reduced, int incPct)
    {
        RefreshCostFormula();
        decimal code = Math.Clamp(decimal.Floor(reduced * Math.Max(0m, 100m + incPct) / 100m), 0m, int.MaxValue);
        return _increasedScaledFormula is { } f ? Quantities.Run(f, code, [reduced, incPct]) : code;
    }

    public static decimal ComputeFinalMultiplied(decimal scaled, int staff, int vertex)
    {
        RefreshCostFormula();
        decimal code = staff == 0 && vertex == 0 ? scaled
            : decimal.Round(scaled * (Math.Max(0m, 100m + staff) / 100m * (Math.Max(0m, 100m + vertex) / 100m)), 0, MidpointRounding.AwayFromZero);
        return _finalMultFormula is { } f ? Quantities.Run(f, code, [scaled, staff, vertex]) : code;
    }

    public static decimal ApplyCostEfficiency(decimal scaled, long efficiency)
    {
        RefreshCostFormula();
        decimal code;
        if (efficiency == 0) code = scaled;
        else
        {
            decimal denominator = 100m + efficiency;
            code = denominator <= 0 ? scaled <= 0 ? 0 : int.MaxValue
                : decimal.Round(scaled * 100 / denominator, 0, MidpointRounding.AwayFromZero);
        }
        return _costEfficiencyFormula is { } f ? Quantities.Run(f, code, [scaled, efficiency]) : code;
    }

    /// <summary>Percentage of Mana cost paid as Life instead: Life6 Mastery's
    /// <c>base_skill_cost_life_instead_of_mana_%</c> for all skills plus Cannibalistic Rite's
    /// <c>base_attack_skill_cost_life_instead_of_mana_%</c> for attacks, clamped to 0..100.</summary>
    public static int ComputeLifeCostSplitPct(int baseSplit, int attackSplit)
    {
        RefreshCostFormula();
        int code = Math.Clamp(baseSplit + attackSplit, 0, 100);
        return _lifeSplitFormula is { } f ? (int)Math.Clamp(decimal.Round(Quantities.Run(f, code, [baseSplit, attackSplit]), MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue) : code;
    }

    public static int LifeCostSplitPct(Func<uint, int> player, bool isAttack) =>
        ComputeLifeCostSplitPct(player(Stat.BaseSkillCostLifeInsteadOfManaPct),
            isAttack ? player(Stat.BaseAttackSkillCostLifeInsteadOfManaPct) : 0);

    /// <summary>Splits a skill's effective post-modifier Mana cost into a Life share and remaining Mana share
    /// (Life6 Mastery's <c>base_skill_cost_life_instead_of_mana_%</c> and Cannibalistic Rite's
    /// <c>base_attack_skill_cost_life_instead_of_mana_%</c>). Negative flat cost modifiers can
    /// reduce the effective cost to zero (charging 0 Life and 0 Mana); otherwise the pre-efficiency effective cost is
    /// partitioned conservatively (life + pre-efficiency mana == total), with Life-specific cost multipliers and
    /// generic/Life cost efficiency applied to the Life share, and generic/Mana cost efficiency applied to the Mana share.</summary>
    public static (int ManaCost, int PreEfficiencyManaCost, int LifeCost) SplitCostToLife(
        int supportedBase, Func<uint, int> player, bool? channelled, double more, int splitPercent) =>
        SplitCostToLife(supportedBase, player, channelled, more, splitPercent, 100);

    internal static (int ManaCost, int PreEfficiencyManaCost, int LifeCost) SplitCostToLife(
        int supportedBase, Func<uint, int> player, bool? channelled, double more, int splitPercent, int focusedPercent)
    {
        int split = Math.Clamp(splitPercent, 0, 100);
        decimal scaled = ScaledCost(supportedBase, player, channelled, more, focusedPercent);
        long flat = FlatManaCost(player, channelled);
        int preEfficiencyTotal = (int)Math.Clamp(scaled + flat, 0m, int.MaxValue);
        if (preEfficiencyTotal <= 0) return (0, 0, 0);

        int rawLife = (int)decimal.Round(preEfficiencyTotal * (decimal)split / 100m, 0, MidpointRounding.AwayFromZero);
        int rawMana = preEfficiencyTotal - rawLife;
        decimal scaledLife = decimal.Round(scaled * split / 100m, 0, MidpointRounding.AwayFromZero);
        decimal scaledMana = scaled - scaledLife;
        long flatLife = (long)decimal.Round(flat * (decimal)split / 100m, 0, MidpointRounding.AwayFromZero);
        long flatMana = flat - flatLife;
        decimal reducedMana = ApplyManaFinalMultipliers(scaledMana, player);
        int preEfficiencyMana = rawMana == 0 ? 0 : (int)Math.Clamp(rawMana - (scaledMana - reducedMana), 0m, int.MaxValue);

        long skillEfficiency = player(Stat.BaseSkillCostEfficiencyPlusPct);
        long lifeEfficiency = skillEfficiency + player(Stat.BaseLifeCostEfficiencyPlusPct);
        long manaEfficiency = skillEfficiency + player(ItemChargeCosts.ManaEfficiency);

        // BaseCostPlusPct was already applied in ScaledCost; only Life-specific percentage modifiers rescale rawLife.
        int lifeSpecificPct = player(Stat.BaseLifeCostPlusPct) + player(Stat.LifeCostPlusPct);
        int lifeCost = lifeSpecificPct != 0
            ? (int)Math.Clamp(decimal.Floor(rawLife * Math.Max(0m, 100m + lifeSpecificPct) / 100m), 0m, int.MaxValue)
            : rawLife;
        if (lifeCost > 0 && lifeEfficiency != 0)
        {
            if (flat == 0)
                lifeCost = (int)Math.Clamp(ApplyCostEfficiency(lifeCost, lifeEfficiency), 0m, int.MaxValue);
            else
            {
                decimal rescaledLife = lifeSpecificPct != 0
                    ? Math.Clamp(decimal.Floor(scaledLife * Math.Max(0m, 100m + lifeSpecificPct) / 100m), 0m, int.MaxValue)
                    : scaledLife;
                lifeCost = (int)Math.Clamp(ApplyCostEfficiency(rescaledLife, lifeEfficiency) + flatLife, 0m, int.MaxValue);
            }
        }

        int manaCost = preEfficiencyMana;
        if (preEfficiencyMana > 0 && manaEfficiency != 0)
        {
            manaCost = flat == 0
                ? (int)Math.Clamp(ApplyCostEfficiency(preEfficiencyMana, manaEfficiency), 0m, int.MaxValue)
                : (int)Math.Clamp(ApplyCostEfficiency(reducedMana, manaEfficiency) + flatMana, 0m, int.MaxValue);
        }

        int lifeBasisMana = preEfficiencyMana;
        if (preEfficiencyMana > 0 && skillEfficiency != 0)
        {
            lifeBasisMana = flat == 0
                ? (int)Math.Clamp(ApplyCostEfficiency(preEfficiencyMana, skillEfficiency), 0m, int.MaxValue)
                : (int)Math.Clamp(ApplyCostEfficiency(reducedMana, skillEfficiency) + flatMana, 0m, int.MaxValue);
        }
        return (manaCost, lifeBasisMana, lifeCost);
    }

    public static long FlatManaCost(Func<uint, int> player, bool? channelled)
    {
        long flat = player(Stat.SkillManaCostPlus);
        if (channelled is bool channel)
            flat += channel
                ? player(Stat.SkillManaCostPlusWithChannellingSkills)
                : (long)player(Stat.SkillManaCostPlusWithNonChannellingSkills) + player(Stat.BaseManaCostPlusWithNonChannellingSkills);
        return flat;
    }

    public static bool ConvertsManaToLife(Func<uint, int> stat) => stat(Stat.KeystoneBloodMagic) != 0
        || stat(Lifetap.CostLifeStat) != 0 || stat(Lifetap.AlternateCostLifeStat) != 0;

    public static int ResourceCost(decimal scaled, long efficiency) =>
        (int)Math.Clamp(efficiency != 0 ? ApplyCostEfficiency(scaled, efficiency) : scaled, 0, int.MaxValue);

    public static int LifeCost(long nativeLife, Func<uint, int> stat) =>
        ResourceCost(FanaticismCost(decimal.Floor(nativeLife * Math.Max(0m, 100m + stat(Stat.BaseCostPlusPct)
            + stat(Stat.BaseLifeCostPlusPct) + stat(Stat.LifeCostPlusPct)) / 100m), stat),
            (long)stat(Stat.BaseSkillCostEfficiencyPlusPct) + stat(Stat.BaseLifeCostEfficiencyPlusPct));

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
    int rageRemainder, frenzyRemainder, powerRemainder;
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

    static readonly string[] RecoupTotalInputs = ["damage", "percent", "recovery_rate"], RecoupRateInputs = ["total", "seconds"];
    static int _recoupFormulaVersion = -1;
    static Formula? _recoupTotalFormula, _recoupRateFormula;

    static void RefreshRecoupFormulas()
    {
        int version = Quantities.Version;
        if (version == _recoupFormulaVersion) return;
        _recoupTotalFormula = Quantities.For("mana_recoup_total", RecoupTotalInputs);
        _recoupRateFormula = Quantities.For("mana_recoup_rate_per_sec", RecoupRateInputs);
        _recoupFormulaVersion = version;
    }

    public static decimal ComputeRecoupTotal(int damage, int percent, double recoveryRate)
    {
        RefreshRecoupFormulas();
        decimal code = damage * (decimal)percent / 100m * (decimal)recoveryRate;
        return _recoupTotalFormula is { } f ? Quantities.Run(f, code, [damage, percent, (decimal)recoveryRate]) : code;
    }

    public static decimal ComputeRecoupRatePerSec(decimal total, double seconds)
    {
        RefreshRecoupFormulas();
        decimal code = total / (decimal)seconds;
        return _recoupRateFormula is { } f ? Quantities.Run(f, code, [total, (decimal)seconds]) : code;
    }

    public void Hit(double now, int damage, int percent, double seconds, double recoveryRate)
    {
        Integrate(now);
        if (damage <= 0 || percent <= 0 || !(seconds > 0) || !double.IsFinite(seconds)
            || !(recoveryRate > 0) || !double.IsFinite(recoveryRate)) return;
        decimal total = ComputeRecoupTotal(damage, percent, recoveryRate);
        if (total > 0)
            recoup.Add(new(now + seconds, ComputeRecoupRatePerSec(total, seconds), total));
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
        recoup.RemoveAll(r => r.Until <= now);
    }
    // Keep sub-point recoup owned here in decimal. Handing repeated double fractions to another carry loses a point
    // at exact expiry; publishing whole earned points is the resource writer's existing visible granularity.
    public double Take(double now)
    {
        Integrate(now); decimal whole = decimal.Truncate(pending); pending -= whole; return (double)whole;
    }
    public void DiscardRecoveryFraction() => pending = 0;
    public void Clear() { rageRemainder = frenzyRemainder = powerRemainder = 0; recoup.Clear(); at = 0; pending = 0; }
    public sealed record Carried(int Spent, decimal Pending, (double Seconds, decimal Rate, decimal Remaining)[] Recoup)
    {
        public int FrenzySpent { get; init; }
        public int PowerSpent { get; init; }
    }
    public Carried Capture(double now)
    {
        Integrate(now);
        return new(SpentRemainder, pending, [.. recoup.Select(r => (r.Until - now, r.Rate, r.Remaining))])
            { FrenzySpent = frenzyRemainder, PowerSpent = powerRemainder };
    }
    public Carried Carry(double now) { var value = Capture(now); Clear(); return value; }
    public void Restore(Carried value, double now)
    {
        Clear(); rageRemainder = value.Spent; frenzyRemainder = value.FrenzySpent; powerRemainder = value.PowerSpent;
        pending = value.Pending; at = now;
        recoup.AddRange(value.Recoup.Select(r => new Grant(now + r.Seconds, r.Rate, r.Remaining)));
    }
}
