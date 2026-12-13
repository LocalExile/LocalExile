/// <summary>Table-driven compiled combat, ailment, conversion, leech, proxy, minion, warcry, aura, and charge formulas.</summary>
public static class QuantityFormulaBridge
{
    static readonly string[][] InputNames =
    [
        ["damage", "pct"],
        ["base_dmg", "extra_pct"],
        ["res", "max_res", "pen"],
        ["effective_res", "invert_flag"],
        ["damage", "threshold", "effect_pct"],
        ["damage", "threshold", "effect_pct"],
        ["damage", "threshold", "effect_pct"],
        ["phys_hit", "moving", "aggravated"],
        ["inc_pct", "faster_pct"],
        ["base_hit", "inc_pct", "dot_multi"],
        ["phys_chaos_hit", "inc_pct", "dot_multi"],
        ["dot_multi"],
        ["max_pool", "rate_pct", "inc_per_inst_pct"],
        ["max_pool", "base_cap_pct", "max_recovery_inc_pct"],
        ["hit_dmg", "leech_pct", "inst_rate"],
        ["lgoh", "hits", "recovery_rate_pct"],
        ["base_cap", "extra_totems", "ancestral_bond"],
        ["base_sec", "speed_inc_pct"],
        ["base_cap", "extra_traps"],
        ["base_sec", "throw_speed_pct"],
        ["base_cap", "extra_mines"],
        ["base_sec", "det_speed_pct"],
        ["base_cap", "extra_brands"],
        ["base_sec", "freq_inc_pct"],
        ["base_life", "inc_pct", "more_pct"],
        ["base_dmg", "inc_pct", "more_pct"],
        ["base_res", "bonus_res", "max_res"],
        ["raw_power", "min_power"],
        ["power", "per_5_pct", "buff_eff_inc"],
        ["base_sec", "cdr_pct"],
        ["base_radius", "aoe_inc_pct"],
        ["base_val", "effect_inc_pct"],
        ["base_val", "effect_inc_pct", "boss_less_pct"],
        ["extra_curses"],
        ["base_proj", "extra_proj"],
        ["base_speed", "inc_pct", "more_pct"],
        ["base_chains", "extra_chains"],
        ["base_pierce", "extra_pierce"],
        ["base_cost", "cost_mult_pct", "inc_pct", "flat_delta"],
        ["initial_eff", "age_sec", "decay_per_sec"],
        ["stacks", "max_stacks"],
        ["charges", "per_charge"],
        ["charges", "per_charge"],
        ["charges", "per_charge"],
    ];
    static readonly (string Id, bool InDoubles)[] Entries =
    [
        ("wave15_conversion_portion", true),
        ("wave15_added_as_extra", true),
        ("wave15_penetrated_resistance", false),
        ("wave15_inverted_resistance", false),
        ("wave15_scorch_effect", true),
        ("wave15_brittle_effect", true),
        ("wave15_sap_effect", true),
        ("wave15_bleed_base_dps", true),
        ("wave15_bleed_duration_sec", true),
        ("wave15_ignite_base_dps", true),
        ("wave15_poison_base_dps", true),
        ("wave15_dot_multi_factor", true),
        ("wave15_leech_instance_rate", true),
        ("wave15_leech_total_cap", true),
        ("wave15_leech_instance_duration", true),
        ("wave15_life_gain_on_hit_total", false),
        ("wave15_totem_max_count", false),
        ("wave15_totem_placement_sec", true),
        ("wave15_trap_max_count", false),
        ("wave15_trap_throw_sec", true),
        ("wave15_mine_max_count", false),
        ("wave15_mine_detonation_speed", true),
        ("wave15_brand_max_count", false),
        ("wave15_brand_activation_sec", true),
        ("wave15_minion_effective_life", false),
        ("wave15_minion_effective_damage", true),
        ("wave15_minion_effective_res", false),
        ("wave15_warcry_effective_power", false),
        ("wave15_warcry_buff_effect", true),
        ("wave15_warcry_cooldown_sec", true),
        ("wave15_aura_effective_radius", true),
        ("wave15_aura_scaled_stat", false),
        ("wave15_curse_scaled_stat", false),
        ("wave15_curse_limit", false),
        ("wave15_projectile_count", false),
        ("wave15_projectile_speed", true),
        ("wave15_chain_remaining", false),
        ("wave15_pierce_targets", false),
        ("wave15_skill_mana_cost", false),
        ("wave15_elusive_effect_at_age", true),
        ("wave15_fortify_mitigation_pct", false),
        ("wave15_endurance_pdr_pct", false),
        ("wave15_frenzy_speed_pct", false),
        ("wave15_power_crit_pct", false),
    ];

    public static double ComputeConversionPortion(double damage, int pct)
    {
        double code = Math.Max(0d, damage) * Math.Clamp(pct, 0, 100) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[0].Id, code, InputNames[0], [(double)damage, (double)pct]);
    }

    public static double ComputeAddedAsExtraDamage(double base_dmg, int extra_pct)
    {
        double code = Math.Max(0d, base_dmg) * Math.Max(0, extra_pct) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[1].Id, code, InputNames[1], [(double)base_dmg, (double)extra_pct]);
    }

    public static int ComputePenetratedResistance(int res, int max_res, int pen)
    {
        int code = Math.Min(res, max_res) - Math.Max(0, pen);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[2].Id, code, InputNames[2], [(decimal)res, (decimal)max_res, (decimal)pen])), int.MinValue, int.MaxValue);
    }

    public static int ComputeInvertedResistance(int effective_res, int invert_flag)
    {
        int code = invert_flag != 0 ? -effective_res : effective_res;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[3].Id, code, InputNames[3], [(decimal)effective_res, (decimal)invert_flag])), int.MinValue, int.MaxValue);
    }

    public static int ComputeScorchEffect(double damage, double threshold, int effect_pct)
    {
        int code = threshold <= 0 || damage <= 0 ? 0 : (int)Math.Clamp(Math.Truncate(50d * Math.Pow(damage / threshold, 0.4d) * Math.Max(0, 100 + effect_pct) / 100d), 0, 30);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Math.Truncate(Quantities.OfDouble(Entries[4].Id, code, InputNames[4], [(double)damage, (double)threshold, (double)effect_pct])), int.MinValue, int.MaxValue);
    }

    public static int ComputeBrittleEffect(double damage, double threshold, int effect_pct)
    {
        int code = threshold <= 0 || damage <= 0 ? 0 : (int)Math.Clamp(Math.Truncate(1000d * Math.Pow(damage / threshold, 0.4d) * Math.Max(0, 100 + effect_pct) / 100d), 0, 600);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Math.Truncate(Quantities.OfDouble(Entries[5].Id, code, InputNames[5], [(double)damage, (double)threshold, (double)effect_pct])), int.MinValue, int.MaxValue);
    }

    public static int ComputeSapEffect(double damage, double threshold, int effect_pct)
    {
        int code = threshold <= 0 || damage <= 0 ? 0 : (int)Math.Clamp(Math.Truncate(33d * Math.Pow(damage / threshold, 0.4d) * Math.Max(0, 100 + effect_pct) / 100d), 0, 20);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Math.Truncate(Quantities.OfDouble(Entries[6].Id, code, InputNames[6], [(double)damage, (double)threshold, (double)effect_pct])), int.MinValue, int.MaxValue);
    }

    public static double ComputeBleedBaseDps(double phys_hit, int moving, int aggravated)
    {
        double code = Math.Max(0d, phys_hit) * ((moving != 0 || aggravated != 0) ? 2.1d : 0.7d);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[7].Id, code, InputNames[7], [(double)phys_hit, (double)moving, (double)aggravated]);
    }

    public static double ComputeBleedDurationSeconds(int inc_pct, int faster_pct)
    {
        double code = 5d * Math.Max(0.05d, (100d + inc_pct) / 100d) / Math.Max(0.1d, (100d + faster_pct) / 100d);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[8].Id, code, InputNames[8], [(double)inc_pct, (double)faster_pct]);
    }

    public static double ComputeIgniteBaseDps(double base_hit, int inc_pct, int dot_multi)
    {
        double code = Math.Max(0d, base_hit) * 0.9d * Math.Max(0, 100 + inc_pct) / 100d * Math.Max(0, 100 + dot_multi) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[9].Id, code, InputNames[9], [(double)base_hit, (double)inc_pct, (double)dot_multi]);
    }

    public static double ComputePoisonBaseDps(double phys_chaos_hit, int inc_pct, int dot_multi)
    {
        double code = Math.Max(0d, phys_chaos_hit) * 0.3d * Math.Max(0, 100 + inc_pct) / 100d * Math.Max(0, 100 + dot_multi) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[10].Id, code, InputNames[10], [(double)phys_chaos_hit, (double)inc_pct, (double)dot_multi]);
    }

    public static double ComputeDotMultiplierFactor(int dot_multi)
    {
        double code = Math.Max(0, 100 + dot_multi) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[11].Id, code, InputNames[11], [(double)dot_multi]);
    }

    public static double ComputeLeechInstanceRate(double max_pool, int rate_pct, int inc_per_inst_pct)
    {
        double code = Math.Max(0d, max_pool) * Math.Max(0, rate_pct) / 100d * Math.Max(0, 100 + inc_per_inst_pct) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[12].Id, code, InputNames[12], [(double)max_pool, (double)rate_pct, (double)inc_per_inst_pct]);
    }

    public static double ComputeLeechTotalCap(double max_pool, int base_cap_pct, int max_recovery_inc_pct)
    {
        double code = Math.Max(0d, max_pool) * Math.Max(0, base_cap_pct) / 100d * Math.Max(0, 100 + max_recovery_inc_pct) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[13].Id, code, InputNames[13], [(double)max_pool, (double)base_cap_pct, (double)max_recovery_inc_pct]);
    }

    public static double ComputeLeechInstanceDuration(double hit_dmg, int leech_pct, double inst_rate)
    {
        double code = inst_rate <= 0 ? 0d : Math.Min(5d, Math.Max(0d, hit_dmg) * Math.Max(0, leech_pct) / 100d / inst_rate);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[14].Id, code, InputNames[14], [(double)hit_dmg, (double)leech_pct, (double)inst_rate]);
    }

    public static int ComputeLifeGainOnHitTotal(int lgoh, int hits, int recovery_rate_pct)
    {
        int code = (int)((long)Math.Max(0, lgoh) * Math.Max(0, hits) * Math.Max(0, 100 + recovery_rate_pct) / 100L);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[15].Id, code, InputNames[15], [(decimal)lgoh, (decimal)hits, (decimal)recovery_rate_pct])), int.MinValue, int.MaxValue);
    }

    public static int ComputeMaxTotems(int base_cap, int extra_totems, int ancestral_bond)
    {
        int code = Math.Max(1, base_cap + extra_totems + (ancestral_bond != 0 ? 1 : 0));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[16].Id, code, InputNames[16], [(decimal)base_cap, (decimal)extra_totems, (decimal)ancestral_bond])), int.MinValue, int.MaxValue);
    }

    public static double ComputeTotemPlacementSeconds(double base_sec, int speed_inc_pct)
    {
        double code = Math.Max(0.05d, base_sec / Math.Max(0.1d, (100d + speed_inc_pct) / 100d));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[17].Id, code, InputNames[17], [(double)base_sec, (double)speed_inc_pct]);
    }

    public static int ComputeMaxTraps(int base_cap, int extra_traps)
    {
        int code = Math.Max(1, base_cap + extra_traps);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[18].Id, code, InputNames[18], [(decimal)base_cap, (decimal)extra_traps])), int.MinValue, int.MaxValue);
    }

    public static double ComputeTrapThrowSeconds(double base_sec, int throw_speed_pct)
    {
        double code = Math.Max(0.05d, base_sec / Math.Max(0.1d, (100d + throw_speed_pct) / 100d));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[19].Id, code, InputNames[19], [(double)base_sec, (double)throw_speed_pct]);
    }

    public static int ComputeMaxMines(int base_cap, int extra_mines)
    {
        int code = Math.Max(1, base_cap + extra_mines);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[20].Id, code, InputNames[20], [(decimal)base_cap, (decimal)extra_mines])), int.MinValue, int.MaxValue);
    }

    public static double ComputeMineDetonationSeconds(double base_sec, int det_speed_pct)
    {
        double code = Math.Max(0.03d, base_sec / Math.Max(0.1d, (100d + det_speed_pct) / 100d));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[21].Id, code, InputNames[21], [(double)base_sec, (double)det_speed_pct]);
    }

    public static int ComputeMaxBrands(int base_cap, int extra_brands)
    {
        int code = Math.Max(1, base_cap + extra_brands);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[22].Id, code, InputNames[22], [(decimal)base_cap, (decimal)extra_brands])), int.MinValue, int.MaxValue);
    }

    public static double ComputeBrandActivationSeconds(double base_sec, int freq_inc_pct)
    {
        double code = Math.Max(0.05d, base_sec / Math.Max(0.1d, (100d + freq_inc_pct) / 100d));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[23].Id, code, InputNames[23], [(double)base_sec, (double)freq_inc_pct]);
    }

    public static int ComputeMinionEffectiveLife(int base_life, int inc_pct, int more_pct)
    {
        int code = base_life <= 0 ? 1 : (int)Math.Clamp((long)base_life * Math.Max(1, 100 + inc_pct) / 100L * Math.Max(1, 100 + more_pct) / 100L, 1, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[24].Id, code, InputNames[24], [(decimal)base_life, (decimal)inc_pct, (decimal)more_pct])), int.MinValue, int.MaxValue);
    }

    public static double ComputeMinionEffectiveDamage(double base_dmg, int inc_pct, int more_pct)
    {
        double code = Math.Max(0d, base_dmg) * Math.Max(0, 100 + inc_pct) / 100d * Math.Max(0, 100 + more_pct) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[25].Id, code, InputNames[25], [(double)base_dmg, (double)inc_pct, (double)more_pct]);
    }

    public static int ComputeMinionResistance(int base_res, int bonus_res, int max_res)
    {
        int code = Math.Clamp(base_res + bonus_res, -200, Math.Clamp(max_res, 0, 90));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[26].Id, code, InputNames[26], [(decimal)base_res, (decimal)bonus_res, (decimal)max_res])), int.MinValue, int.MaxValue);
    }

    public static int ComputeWarcryEffectivePower(int raw_power, int min_power)
    {
        int code = Math.Max(Math.Max(0, raw_power), Math.Max(0, min_power));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[27].Id, code, InputNames[27], [(decimal)raw_power, (decimal)min_power])), int.MinValue, int.MaxValue);
    }

    public static double ComputeWarcryBuffEffect(int power, int per_5_pct, int buff_eff_inc)
    {
        double code = (double)(Math.Max(0, power) / 5) * Math.Max(0, per_5_pct) * Math.Max(0, 100 + buff_eff_inc) / 100d;
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[28].Id, code, InputNames[28], [(double)power, (double)per_5_pct, (double)buff_eff_inc]);
    }

    public static double ComputeWarcryCooldownSeconds(double base_sec, int cdr_pct)
    {
        double code = Math.Max(0.25d, base_sec / Math.Max(0.1d, (100d + cdr_pct) / 100d));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[29].Id, code, InputNames[29], [(double)base_sec, (double)cdr_pct]);
    }

    public static double ComputeAuraEffectiveRadius(double base_radius, int aoe_inc_pct)
    {
        double code = Math.Max(1d, base_radius * Math.Sqrt(Math.Max(0.1d, (100d + aoe_inc_pct) / 100d)));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[30].Id, code, InputNames[30], [(double)base_radius, (double)aoe_inc_pct]);
    }

    public static int ComputeAuraScaledStat(int base_val, int effect_inc_pct)
    {
        int code = (int)((long)base_val * Math.Max(0, 100 + effect_inc_pct) / 100L);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[31].Id, code, InputNames[31], [(decimal)base_val, (decimal)effect_inc_pct])), int.MinValue, int.MaxValue);
    }

    public static int ComputeCurseScaledStat(int base_val, int effect_inc_pct, int boss_less_pct)
    {
        int code = (int)((long)base_val * Math.Max(0, 100 + effect_inc_pct) / 100L * Math.Clamp(100 - boss_less_pct, 0, 100) / 100L);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[32].Id, code, InputNames[32], [(decimal)base_val, (decimal)effect_inc_pct, (decimal)boss_less_pct])), int.MinValue, int.MaxValue);
    }

    public static int ComputeCurseLimit(int extra_curses)
    {
        int code = Math.Max(1, 1 + extra_curses);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[33].Id, code, InputNames[33], [(decimal)extra_curses])), int.MinValue, int.MaxValue);
    }

    public static int ComputeProjectileCount(int base_proj, int extra_proj)
    {
        int code = Math.Max(1, base_proj + extra_proj);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[34].Id, code, InputNames[34], [(decimal)base_proj, (decimal)extra_proj])), int.MinValue, int.MaxValue);
    }

    public static double ComputeProjectileSpeed(double base_speed, int inc_pct, int more_pct)
    {
        double code = Math.Max(1d, base_speed * Math.Max(0.1d, (100d + inc_pct) / 100d) * Math.Max(0.1d, (100d + more_pct) / 100d));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble(Entries[35].Id, code, InputNames[35], [(double)base_speed, (double)inc_pct, (double)more_pct]);
    }

    public static int ComputeChainCount(int base_chains, int extra_chains)
    {
        int code = Math.Max(0, base_chains + extra_chains);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[36].Id, code, InputNames[36], [(decimal)base_chains, (decimal)extra_chains])), int.MinValue, int.MaxValue);
    }

    public static int ComputePierceCount(int base_pierce, int extra_pierce)
    {
        int code = Math.Max(0, base_pierce + extra_pierce);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[37].Id, code, InputNames[37], [(decimal)base_pierce, (decimal)extra_pierce])), int.MinValue, int.MaxValue);
    }

    public static int ComputeSkillManaCost(int base_cost, int cost_mult_pct, int inc_pct, int flat_delta)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_cost) * Math.Max(0, cost_mult_pct) / 100L * Math.Max(0, 100 + inc_pct) / 100L) + flat_delta);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[38].Id, code, InputNames[38], [(decimal)base_cost, (decimal)cost_mult_pct, (decimal)inc_pct, (decimal)flat_delta])), int.MinValue, int.MaxValue);
    }

    public static int ComputeElusiveEffectAtAge(int initial_eff, double age_sec, int decay_per_sec)
    {
        int code = Math.Max(0, (int)Math.Truncate(Math.Max(0, initial_eff) - Math.Max(0d, age_sec) * Math.Max(1, decay_per_sec)));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Math.Truncate(Quantities.OfDouble(Entries[39].Id, code, InputNames[39], [(double)initial_eff, (double)age_sec, (double)decay_per_sec])), int.MinValue, int.MaxValue);
    }

    public static int ComputeFortifyMitigationPct(int stacks, int max_stacks)
    {
        int code = Math.Clamp(stacks, 0, Math.Clamp(max_stacks, 0, 100));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[40].Id, code, InputNames[40], [(decimal)stacks, (decimal)max_stacks])), int.MinValue, int.MaxValue);
    }

    public static int ComputeEndurancePdrPct(int charges, int per_charge)
    {
        int code = Math.Clamp(Math.Max(0, charges) * Math.Max(0, per_charge), 0, 90);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[41].Id, code, InputNames[41], [(decimal)charges, (decimal)per_charge])), int.MinValue, int.MaxValue);
    }

    public static int ComputeFrenzySpeedPct(int charges, int per_charge)
    {
        int code = Math.Max(0, charges) * Math.Max(0, per_charge);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[42].Id, code, InputNames[42], [(decimal)charges, (decimal)per_charge])), int.MinValue, int.MaxValue);
    }

    public static int ComputePowerCritPct(int charges, int per_charge)
    {
        int code = Math.Max(0, charges) * Math.Max(0, per_charge);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(decimal.Truncate(Quantities.Of(Entries[43].Id, code, InputNames[43], [(decimal)charges, (decimal)per_charge])), int.MinValue, int.MaxValue);
    }

}
