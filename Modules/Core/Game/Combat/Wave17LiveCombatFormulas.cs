/// <summary>Wave 17 live-wired compiled combat, mitigation, crit, ailment, defence, pool, and skill formulas.</summary>
public static class Wave17LiveCombatFormulas
{
    static int _version = -1;
    static Formula?[] _cache = new Formula?[80];
    static readonly string[][] InputNames =
    [
        ["armour", "raw_phys"],
        ["armour", "share_pct"],
        ["armour", "raw_dmg"],
        ["accuracy", "evasion"],
        ["bonus_pct"],
        ["damage", "prevent_pct"],
        ["raw_block", "max_block", "glancing"],
        ["damage", "taken_pct"],
        ["base_sec", "faster_pct"],
        ["damage", "ward"],
        ["uncapped", "max_res"],
        ["hit_taken", "recoup_pct", "recovery_rate_pct"],
        ["total_recoup", "duration_sec"],
        ["hit_dmg", "reflect_pct", "reduced_taken_pct"],
        ["raw_dmg", "shift_pct"],
        ["life_loss", "prevent_pct"],
        ["prevented", "loss_pct", "duration_sec"],
        ["damage", "mom_pct", "avail_mana"],
        ["max_es", "base_pct", "inc_rate_pct"],
        ["base_sec", "faster_start_pct"],
        ["base_bp", "flat_bp", "inc_pct"],
        ["bonus_multi", "enemy_crit_red_pct"],
        ["phys_hit", "impale_effect_pct"],
        ["extra_hits"],
        ["max_life", "cull_pct"],
        ["base_cells", "dist_inc_pct"],
        ["inc_pct", "min_pct"],
        ["inc_pct", "more_pct", "min_pct"],
        ["rage", "effect_inc_pct"],
        ["bonus_max"],
        ["base_sec", "cdr_pct"],
        ["base_pct", "eff_pct"],
        ["base_amt", "inc_pct", "more_pct"],
        ["base_sec", "inc_pct"],
        ["base_cost", "reduced_pct"],
        ["base_val", "effect_inc_pct"],
        ["damage", "threshold", "effect_pct", "max_chill"],
        ["damage", "threshold", "effect_pct", "max_shock"],
        ["damage", "threshold", "dur_inc_pct"],
        ["per_stack_dps", "stacks", "max_stacks"],
        ["stacks", "effect_inc_pct"],
        ["monster_max_life", "life_pct", "inc_pct"],
        ["repeat_idx", "per_repeat_more_pct"],
        ["base_radius", "aoe_inc_pct"],
        ["stacks"],
        ["stacks"],
        ["base_dps", "inc_pct", "more_pct"],
        ["max_life", "max_es", "pct", "inc_pct"],
        ["base_val", "delta_pct"],
        ["ailment_dps", "mark_pct", "mark_effect_pct"],
        ["max_life", "base_cap_pct", "max_inc_pct"],
        ["max_mana", "pct"],
        ["strength"],
        ["strength"],
        ["dexterity"],
        ["dexterity"],
        ["intelligence"],
        ["intelligence"],
        ["flat", "inc_pct", "more_pct"],
        ["player_lvl", "area_lvl"],
        ["base_xp", "inc_pct"],
        ["extra_members", "per_member_pct"],
        ["extra_members", "per_member_pct"],
        ["accuracy", "blind_effect_pct"],
        ["evasion", "blind_effect_pct"],
        ["base_dmg", "flat_add", "inc_pct", "quality"],
        ["base_aps", "local_as_pct"],
        ["base_def", "flat_add", "inc_pct", "quality"],
        ["base_lvl", "bonus_lvl"],
        ["base_qual", "bonus_qual"],
        ["base_threshold", "reduced_pct"],
        ["max_mana", "flat_regen", "inc_regen_pct", "rec_rate_pct"],
        ["max_life", "pct_regen", "flat_regen", "rec_rate_pct"],
        ["max_life", "red_threshold_pct"],
        ["stages", "per_stage_pct"],
        ["valour", "per_valour_pct", "inc_eff_pct"],
        ["base_val", "mark_eff_pct"],
        ["base_val", "buff_eff_pct"],
        ["base_range", "inc_pct"],
        ["base_life", "inc_pct", "more_pct"],
    ];
    static readonly (string Id, bool InDoubles)[] Entries =
    [
        ("wave17_monster_armour_pdr", true),
        ("wave17_armour_share_rating", false),
        ("wave17_player_armour_pdr", false),
        ("wave17_evasion_hit_chance", true),
        ("wave17_suppression_prevent_pct", false),
        ("wave17_suppressed_damage", false),
        ("wave17_block_effective_chance", false),
        ("wave17_glancing_block_taken", false),
        ("wave17_ward_restore_sec", true),
        ("wave17_ward_absorb", false),
        ("wave17_overcap_resistance", false),
        ("wave17_recoup_total", true),
        ("wave17_recoup_per_sec", true),
        ("wave17_reflected_damage", true),
        ("wave17_damage_shift_portion", true),
        ("wave17_petrified_prevented", false),
        ("wave17_petrified_dot_dps", true),
        ("wave17_mind_over_matter_split", false),
        ("wave17_es_recharge_rate", true),
        ("wave17_es_recharge_delay", true),
        ("wave17_crit_chance_bp", false),
        ("wave17_crit_multi_factor", true),
        ("wave17_impale_stored_hit", true),
        ("wave17_impale_max_hits", false),
        ("wave17_cull_life_threshold", false),
        ("wave17_knockback_cells", true),
        ("wave17_action_speed_factor", true),
        ("wave17_movement_speed_factor", true),
        ("wave17_rage_attack_more_pct", false),
        ("wave17_rage_max", false),
        ("wave17_cooldown_seconds", true),
        ("wave17_reservation_efficiency", false),
        ("wave17_flask_recovery_amount", false),
        ("wave17_flask_duration_sec", true),
        ("wave17_flask_charge_cost", false),
        ("wave17_flask_effect_scaled", false),
        ("wave17_chill_effect_pct", true),
        ("wave17_shock_effect_pct", true),
        ("wave17_freeze_duration_sec", true),
        ("wave17_corrupted_blood_dps", true),
        ("wave17_wither_taken_pct", false),
        ("wave17_kill_explosion_dmg", true),
        ("wave17_multistrike_repeat_mult", true),
        ("wave17_melee_splash_radius", true),
        ("wave17_rampage_damage_pct", false),
        ("wave17_rampage_speed_pct", false),
        ("wave17_deaths_oath_dps", true),
        ("wave17_rf_burn_dps", true),
        ("wave17_volatility_roll", true),
        ("wave17_alchemists_mark_ground", true),
        ("wave17_slayer_overleech_cap", true),
        ("wave17_hierophant_es_from_mana", false),
        ("wave17_str_life_bonus", false),
        ("wave17_str_melee_phys_pct", false),
        ("wave17_dex_accuracy_bonus", false),
        ("wave17_dex_evasion_pct", false),
        ("wave17_int_mana_bonus", false),
        ("wave17_int_es_pct", false),
        ("wave17_pool_final_value", false),
        ("wave17_xp_level_penalty", true),
        ("wave17_monster_pack_xp", false),
        ("wave17_party_iiq_bonus", false),
        ("wave17_party_monster_life", false),
        ("wave17_blind_accuracy_mult", false),
        ("wave17_blind_evasion_mult", false),
        ("wave17_weapon_local_phys", false),
        ("wave17_weapon_local_aps", true),
        ("wave17_armour_local_defence", false),
        ("wave17_gem_effective_level", false),
        ("wave17_gem_effective_quality", false),
        ("wave17_cwdt_threshold", false),
        ("wave17_mana_regen_per_sec", true),
        ("wave17_life_regen_per_sec", true),
        ("wave17_stun_threshold", true),
        ("wave17_channel_stage_more", false),
        ("wave17_banner_aura_effect", false),
        ("wave17_mark_effective_bonus", false),
        ("wave17_herald_scaled_stat", false),
        ("wave17_link_max_range", true),
        ("wave17_corpse_life_scaled", false),
    ];

    static Formula? Get(int index)
    {
        int v = Quantities.Version;
        if (_version != v)
        {
            var next = new Formula?[Entries.Length];
            for (int i = 0; i < Entries.Length; i++)
                next[i] = Quantities.For(Entries[i].Id, InputNames[i], Entries[i].InDoubles);
            _cache = next;
            _version = v;
        }
        return _cache[index];
    }

    public static double ComputeMonsterArmourPdr(int armour, double raw_phys)
    {
        double code = armour <= 0 || raw_phys <= 0 ? 0d : 100d * armour / (armour + 5d * raw_phys);
        return Get(0) is { } f ? Quantities.RunDouble(f, code, [(double)armour, (double)raw_phys]) : code;
    }

    public static int ComputeArmourShareRating(int armour, int share_pct)
    {
        int code = (int)((long)armour * share_pct / 100L);
        return Get(1) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)armour, (decimal)share_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputePlayerArmourPdr(int armour, int raw_dmg)
    {
        int code = armour <= 0 || raw_dmg <= 0 ? 0 : (int)Math.Clamp((long)100 * armour / (armour + 5L * raw_dmg), 0, 90);
        return Get(2) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)armour, (decimal)raw_dmg])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEvasionHitChancePct(double accuracy, double evasion)
    {
        int code = accuracy <= 0 ? 5 : (int)Math.Clamp(Math.Round(125d * accuracy / (accuracy + Math.Pow(Math.Max(0d, evasion) * 0.2d, 0.9d)), MidpointRounding.AwayFromZero), 5, 100);
        return Get(3) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)accuracy, (double)evasion])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSpellSuppressionPreventPct(int bonus_pct)
    {
        int code = Math.Clamp(50 + bonus_pct, 0, 100);
        return Get(4) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)bonus_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSuppressedDamage(int damage, int prevent_pct)
    {
        int code = damage <= 0 ? 0 : (int)((long)damage * Math.Clamp(100 - prevent_pct, 0, 100) / 100L);
        return Get(5) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)damage, (decimal)prevent_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEffectiveBlockChance(int raw_block, int max_block, int glancing)
    {
        int code = Math.Clamp(glancing != 0 ? raw_block * 2 : raw_block, 0, Math.Clamp(max_block, 0, 90));
        return Get(6) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)raw_block, (decimal)max_block, (decimal)glancing])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeGlancingBlockedDamage(int damage, int taken_pct)
    {
        int code = damage <= 0 ? 0 : (int)((long)damage * Math.Clamp(taken_pct, 0, 100) / 100L);
        return Get(7) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)damage, (decimal)taken_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeWardRestoreSeconds(double base_sec, int faster_pct)
    {
        double code = Math.Max(0.1d, base_sec / Math.Max(0.1d, (100d + faster_pct) / 100d));
        return Get(8) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)faster_pct]) : code;
    }

    public static int ComputeWardAbsorb(int damage, int ward)
    {
        int code = Math.Min(Math.Max(0, damage), Math.Max(0, ward));
        return Get(9) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)damage, (decimal)ward])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeResistanceOvercap(int uncapped, int max_res)
    {
        int code = Math.Max(0, uncapped - Math.Min(90, max_res));
        return Get(10) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)uncapped, (decimal)max_res])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeRecoupTotal(double hit_taken, int recoup_pct, int recovery_rate_pct)
    {
        double code = Math.Max(0d, hit_taken) * Math.Max(0, recoup_pct) / 100d * Math.Max(0, 100 + recovery_rate_pct) / 100d;
        return Get(11) is { } f ? Quantities.RunDouble(f, code, [(double)hit_taken, (double)recoup_pct, (double)recovery_rate_pct]) : code;
    }

    public static double ComputeRecoupPerSecond(double total_recoup, double duration_sec)
    {
        double code = duration_sec <= 0d ? 0d : Math.Max(0d, total_recoup) / duration_sec;
        return Get(12) is { } f ? Quantities.RunDouble(f, code, [(double)total_recoup, (double)duration_sec]) : code;
    }

    public static double ComputeReflectedDamage(double hit_dmg, int reflect_pct, int reduced_taken_pct)
    {
        double code = Math.Max(0d, hit_dmg) * Math.Max(0, reflect_pct) / 100d * Math.Max(0, 100 + reduced_taken_pct) / 100d;
        return Get(13) is { } f ? Quantities.RunDouble(f, code, [(double)hit_dmg, (double)reflect_pct, (double)reduced_taken_pct]) : code;
    }

    public static double ComputeDamageShiftPortion(double raw_dmg, int shift_pct)
    {
        double code = Math.Max(0d, raw_dmg) * Math.Clamp(shift_pct, 0, 100) / 100d;
        return Get(14) is { } f ? Quantities.RunDouble(f, code, [(double)raw_dmg, (double)shift_pct]) : code;
    }

    public static int ComputePetrifiedPreventedHit(int life_loss, int prevent_pct)
    {
        int code = life_loss <= 0 ? 0 : (int)((long)life_loss * Math.Clamp(prevent_pct, 0, 80) / 100L);
        return Get(15) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)life_loss, (decimal)prevent_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputePetrifiedDotDps(double prevented, int loss_pct, double duration_sec)
    {
        double code = duration_sec <= 0d ? 0d : Math.Max(0d, prevented) * Math.Max(0, loss_pct) / 100d / duration_sec;
        return Get(16) is { } f ? Quantities.RunDouble(f, code, [(double)prevented, (double)loss_pct, (double)duration_sec]) : code;
    }

    public static int ComputeMindOverMatterSplit(int damage, int mom_pct, int avail_mana)
    {
        int code = Math.Min(Math.Max(0, avail_mana), (int)((long)Math.Max(0, damage) * Math.Clamp(mom_pct, 0, 100) / 100L));
        return Get(17) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)damage, (decimal)mom_pct, (decimal)avail_mana])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeEsRechargePerSecond(double max_es, int base_pct, int inc_rate_pct)
    {
        double code = Math.Max(0d, max_es) * Math.Max(0, base_pct) / 100d * Math.Max(0, 100 + inc_rate_pct) / 100d;
        return Get(18) is { } f ? Quantities.RunDouble(f, code, [(double)max_es, (double)base_pct, (double)inc_rate_pct]) : code;
    }

    public static double ComputeEsRechargeDelaySeconds(double base_sec, int faster_start_pct)
    {
        double code = Math.Max(0.2d, base_sec / Math.Max(0.1d, (100d + faster_start_pct) / 100d));
        return Get(19) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)faster_start_pct]) : code;
    }

    public static int ComputeCritChanceBasisPoints(int base_bp, int flat_bp, int inc_pct)
    {
        int code = Math.Clamp((int)((long)(Math.Max(0, base_bp) + flat_bp) * Math.Max(0, 100 + inc_pct) / 100L), 0, 10000);
        return Get(20) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_bp, (decimal)flat_bp, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeCritMultiplierFactor(int bonus_multi, int enemy_crit_red_pct)
    {
        double code = 1d + Math.Max(0d, (50d + bonus_multi) * Math.Clamp(100 - enemy_crit_red_pct, 0, 100) / 100d) / 100d;
        return Get(21) is { } f ? Quantities.RunDouble(f, code, [(double)bonus_multi, (double)enemy_crit_red_pct]) : code;
    }

    public static double ComputeImpaleStoredDamage(double phys_hit, int impale_effect_pct)
    {
        double code = Math.Max(0d, phys_hit) * 0.1d * Math.Max(0, 100 + impale_effect_pct) / 100d;
        return Get(22) is { } f ? Quantities.RunDouble(f, code, [(double)phys_hit, (double)impale_effect_pct]) : code;
    }

    public static int ComputeImpaleMaxHits(int extra_hits)
    {
        int code = Math.Max(1, 5 + extra_hits);
        return Get(23) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)extra_hits])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeCullLifeThreshold(int max_life, int cull_pct)
    {
        int code = max_life <= 0 || cull_pct <= 0 ? 0 : (int)((long)max_life * Math.Clamp(cull_pct, 0, 100) / 100L);
        return Get(24) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)max_life, (decimal)cull_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeKnockbackCells(double base_cells, int dist_inc_pct)
    {
        double code = Math.Max(1d, base_cells * Math.Max(0.1d, (100d + dist_inc_pct) / 100d));
        return Get(25) is { } f ? Quantities.RunDouble(f, code, [(double)base_cells, (double)dist_inc_pct]) : code;
    }

    public static double ComputeActionSpeedFactor(int inc_pct, int min_pct)
    {
        double code = Math.Max(Math.Max(0, min_pct) / 100d, (100d + inc_pct) / 100d);
        return Get(26) is { } f ? Quantities.RunDouble(f, code, [(double)inc_pct, (double)min_pct]) : code;
    }

    public static double ComputeMovementSpeedFactor(int inc_pct, int more_pct, int min_pct)
    {
        double code = Math.Max(Math.Max(0, min_pct) / 100d, Math.Max(0d, (100d + inc_pct) / 100d) * Math.Max(0d, (100d + more_pct) / 100d));
        return Get(27) is { } f ? Quantities.RunDouble(f, code, [(double)inc_pct, (double)more_pct, (double)min_pct]) : code;
    }

    public static int ComputeRageAttackMorePct(int rage, int effect_inc_pct)
    {
        int code = (int)((long)Math.Max(0, rage) * Math.Max(0, 100 + effect_inc_pct) / 100L);
        return Get(28) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)rage, (decimal)effect_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRageMaximum(int bonus_max)
    {
        int code = Math.Max(0, 30 + bonus_max);
        return Get(29) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)bonus_max])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeCooldownSeconds(double base_sec, int cdr_pct)
    {
        double code = base_sec <= 0d ? 0d : Math.Max(0.033d, base_sec / Math.Max(0.1d, (100d + cdr_pct) / 100d));
        return Get(30) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)cdr_pct]) : code;
    }

    public static int ComputeEffectiveReservationPct(int base_pct, int eff_pct)
    {
        int code = base_pct <= 0 ? 0 : (int)Math.Ceiling(base_pct * 100m / Math.Max(1, 100 + eff_pct));
        return Get(31) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)eff_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeFlaskRecoveryAmount(int base_amt, int inc_pct, int more_pct)
    {
        int code = (int)((long)Math.Max(0, base_amt) * Math.Max(0, 100 + inc_pct) / 100L * Math.Max(0, 100 + more_pct) / 100L);
        return Get(32) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_amt, (decimal)inc_pct, (decimal)more_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeFlaskDurationSeconds(double base_sec, int inc_pct)
    {
        double code = Math.Max(0.5d, base_sec * Math.Max(0.1d, (100d + inc_pct) / 100d));
        return Get(33) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)inc_pct]) : code;
    }

    public static int ComputeFlaskChargeCost(int base_cost, int reduced_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_cost) * Math.Max(1, 100 + reduced_pct) / 100L));
        return Get(34) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_cost, (decimal)reduced_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeFlaskEffectScaledStat(int base_val, int effect_inc_pct)
    {
        int code = (int)((long)base_val * Math.Max(0, 100 + effect_inc_pct) / 100L);
        return Get(35) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_val, (decimal)effect_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeChillEffectPct(double damage, double threshold, int effect_pct, int max_chill)
    {
        int code = threshold <= 0d || damage <= 0d ? 0 : (int)Math.Clamp(Math.Truncate(50d * Math.Pow(damage / threshold, 0.4d) * Math.Max(0, 100 + effect_pct) / 100d), 0, Math.Clamp(max_chill, 0, 40));
        return Get(36) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)damage, (double)threshold, (double)effect_pct, (double)max_chill])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeShockEffectPct(double damage, double threshold, int effect_pct, int max_shock)
    {
        int code = threshold <= 0d || damage <= 0d ? 0 : (int)Math.Clamp(Math.Truncate(50d * Math.Pow(damage / threshold, 0.4d) * Math.Max(0, 100 + effect_pct) / 100d), 0, Math.Clamp(max_shock, 0, 100));
        return Get(37) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)damage, (double)threshold, (double)effect_pct, (double)max_shock])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeFreezeDurationSeconds(double damage, double threshold, int dur_inc_pct)
    {
        double code = threshold <= 0d || damage <= 0d ? 0d : Math.Min(3d, 6d * (damage / threshold) * Math.Max(0, 100 + dur_inc_pct) / 100d);
        return Get(38) is { } f ? Quantities.RunDouble(f, code, [(double)damage, (double)threshold, (double)dur_inc_pct]) : code;
    }

    public static double ComputeCorruptedBloodDps(double per_stack_dps, int stacks, int max_stacks)
    {
        double code = Math.Max(0d, per_stack_dps) * Math.Clamp(stacks, 0, Math.Clamp(max_stacks, 1, 20));
        return Get(39) is { } f ? Quantities.RunDouble(f, code, [(double)per_stack_dps, (double)stacks, (double)max_stacks]) : code;
    }

    public static int ComputeWitherChaosTakenPct(int stacks, int effect_inc_pct)
    {
        int code = (int)((long)Math.Clamp(stacks, 0, 15) * 6L * Math.Max(0, 100 + effect_inc_pct) / 100L);
        return Get(40) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)stacks, (decimal)effect_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeKillExplosionDamage(double monster_max_life, int life_pct, int inc_pct)
    {
        double code = Math.Max(0d, monster_max_life) * Math.Max(0, life_pct) / 100d * Math.Max(0, 100 + inc_pct) / 100d;
        return Get(41) is { } f ? Quantities.RunDouble(f, code, [(double)monster_max_life, (double)life_pct, (double)inc_pct]) : code;
    }

    public static double ComputeMultistrikeRepeatMult(int repeat_idx, int per_repeat_more_pct)
    {
        double code = 1d + Math.Max(0, repeat_idx) * Math.Max(0, per_repeat_more_pct) / 100d;
        return Get(42) is { } f ? Quantities.RunDouble(f, code, [(double)repeat_idx, (double)per_repeat_more_pct]) : code;
    }

    public static double ComputeMeleeSplashRadius(double base_radius, int aoe_inc_pct)
    {
        double code = Math.Max(1d, base_radius * Math.Sqrt(Math.Max(0.1d, (100d + aoe_inc_pct) / 100d)));
        return Get(43) is { } f ? Quantities.RunDouble(f, code, [(double)base_radius, (double)aoe_inc_pct]) : code;
    }

    public static int ComputeRampageDamagePct(int stacks)
    {
        int code = (Math.Clamp(stacks, 0, 1000) / 10) * 2;
        return Get(44) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)stacks])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRampageSpeedPct(int stacks)
    {
        int code = Math.Clamp(stacks, 0, 1000) / 10;
        return Get(45) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)stacks])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeDeathsOathChaosDps(double base_dps, int inc_pct, int more_pct)
    {
        double code = Math.Max(0d, base_dps) * Math.Max(0, 100 + inc_pct) / 100d * Math.Max(0, 100 + more_pct) / 100d;
        return Get(46) is { } f ? Quantities.RunDouble(f, code, [(double)base_dps, (double)inc_pct, (double)more_pct]) : code;
    }

    public static double ComputeRighteousFireBurnDps(double max_life, double max_es, int pct, int inc_pct)
    {
        double code = (Math.Max(0d, max_life) + Math.Max(0d, max_es)) * Math.Max(0, pct) / 100d * Math.Max(0, 100 + inc_pct) / 100d;
        return Get(47) is { } f ? Quantities.RunDouble(f, code, [(double)max_life, (double)max_es, (double)pct, (double)inc_pct]) : code;
    }

    public static double ComputeVolatilityRangeFactor(double base_val, int delta_pct)
    {
        double code = Math.Max(0d, base_val * Math.Max(0, 100 + delta_pct) / 100d);
        return Get(48) is { } f ? Quantities.RunDouble(f, code, [(double)base_val, (double)delta_pct]) : code;
    }

    public static double ComputeAlchemistsMarkGroundDps(double ailment_dps, int mark_pct, int mark_effect_pct)
    {
        double code = Math.Max(0d, ailment_dps) * Math.Max(0, mark_pct) / 100d * Math.Max(0, 100 + mark_effect_pct) / 100d;
        return Get(49) is { } f ? Quantities.RunDouble(f, code, [(double)ailment_dps, (double)mark_pct, (double)mark_effect_pct]) : code;
    }

    public static double ComputeSlayerOverleechRate(double max_life, int base_cap_pct, int max_inc_pct)
    {
        double code = Math.Max(0d, max_life) * Math.Max(0, base_cap_pct) / 100d * Math.Max(0, 100 + max_inc_pct) / 100d;
        return Get(50) is { } f ? Quantities.RunDouble(f, code, [(double)max_life, (double)base_cap_pct, (double)max_inc_pct]) : code;
    }

    public static int ComputeHierophantEsFromMana(int max_mana, int pct)
    {
        int code = (int)((long)Math.Max(0, max_mana) * Math.Max(0, pct) / 100L);
        return Get(51) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)max_mana, (decimal)pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeStrengthLifeBonus(int strength)
    {
        int code = Math.Max(0, strength) / 2;
        return Get(52) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)strength])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeStrengthMeleePhysPct(int strength)
    {
        int code = Math.Max(0, strength) / 5;
        return Get(53) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)strength])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeDexterityAccuracyBonus(int dexterity)
    {
        int code = Math.Max(0, dexterity) * 2;
        return Get(54) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)dexterity])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeDexterityEvasionPct(int dexterity)
    {
        int code = Math.Max(0, dexterity) / 5;
        return Get(55) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)dexterity])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeIntelligenceManaBonus(int intelligence)
    {
        int code = Math.Max(0, intelligence) / 2;
        return Get(56) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)intelligence])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeIntelligenceEsPct(int intelligence)
    {
        int code = Math.Max(0, intelligence) / 5;
        return Get(57) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)intelligence])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeScaledPoolValue(int flat, int inc_pct, int more_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(0, flat) * Math.Max(1, 100 + inc_pct) / 100L * Math.Max(1, 100 + more_pct) / 100L));
        return Get(58) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)flat, (decimal)inc_pct, (decimal)more_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeXpLevelPenaltyFactor(int player_lvl, int area_lvl)
    {
        double code = Math.Abs(player_lvl - area_lvl) <= (3 + player_lvl / 16) ? 1d : Math.Max(0.01d, Math.Pow((player_lvl + 5d) / (player_lvl + 5d + Math.Pow(Math.Abs(player_lvl - area_lvl) - (3 + player_lvl / 16), 2.5d)), 1.5d));
        return Get(59) is { } f ? Quantities.RunDouble(f, code, [(double)player_lvl, (double)area_lvl]) : code;
    }

    public static int ComputeMonsterXpScaled(int base_xp, int inc_pct)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_xp) * Math.Max(0, 100 + inc_pct) / 100L));
        return Get(60) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_xp, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputePartyIiqBonusPct(int extra_members, int per_member_pct)
    {
        int code = Math.Max(0, extra_members) * Math.Max(0, per_member_pct);
        return Get(61) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)extra_members, (decimal)per_member_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputePartyMonsterLifeMorePct(int extra_members, int per_member_pct)
    {
        int code = Math.Max(0, extra_members) * Math.Max(0, per_member_pct);
        return Get(62) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)extra_members, (decimal)per_member_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBlindedAccuracy(int accuracy, int blind_effect_pct)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, accuracy) * Math.Max(0, 100 - (int)(20L * Math.Max(0, 100 + blind_effect_pct) / 100L)) / 100L));
        return Get(63) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)accuracy, (decimal)blind_effect_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBlindedEvasion(int evasion, int blind_effect_pct)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, evasion) * Math.Max(0, 100 - (int)(20L * Math.Max(0, 100 + blind_effect_pct) / 100L)) / 100L));
        return Get(64) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)evasion, (decimal)blind_effect_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeLocalWeaponPhysDamage(int base_dmg, int flat_add, int inc_pct, int quality)
    {
        int code = (int)((long)(Math.Max(0, base_dmg) + Math.Max(0, flat_add)) * Math.Max(100, 100 + inc_pct + Math.Max(0, quality)) / 100L);
        return Get(65) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_dmg, (decimal)flat_add, (decimal)inc_pct, (decimal)quality])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeLocalWeaponAps(double base_aps, int local_as_pct)
    {
        double code = Math.Max(0.1d, base_aps * Math.Max(0.1d, (100d + local_as_pct) / 100d));
        return Get(66) is { } f ? Quantities.RunDouble(f, code, [(double)base_aps, (double)local_as_pct]) : code;
    }

    public static int ComputeLocalArmourDefence(int base_def, int flat_add, int inc_pct, int quality)
    {
        int code = (int)((long)(Math.Max(0, base_def) + Math.Max(0, flat_add)) * Math.Max(100, 100 + inc_pct) / 100L * (100 + Math.Max(0, quality)) / 100L);
        return Get(67) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_def, (decimal)flat_add, (decimal)inc_pct, (decimal)quality])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEffectiveGemLevel(int base_lvl, int bonus_lvl)
    {
        int code = Math.Clamp(base_lvl + bonus_lvl, 1, 40);
        return Get(68) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_lvl, (decimal)bonus_lvl])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEffectiveGemQuality(int base_qual, int bonus_qual)
    {
        int code = Math.Clamp(base_qual + bonus_qual, 0, 100);
        return Get(69) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_qual, (decimal)bonus_qual])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeCwdtDamageThreshold(int base_threshold, int reduced_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_threshold) * Math.Max(10, 100 - reduced_pct) / 100L));
        return Get(70) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_threshold, (decimal)reduced_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeManaRegenPerSecond(double max_mana, double flat_regen, int inc_regen_pct, int rec_rate_pct)
    {
        double code = (Math.Max(0d, max_mana) * 0.0175d + Math.Max(0d, flat_regen)) * Math.Max(0, 100 + inc_regen_pct) / 100d * Math.Max(0, 100 + rec_rate_pct) / 100d;
        return Get(71) is { } f ? Quantities.RunDouble(f, code, [(double)max_mana, (double)flat_regen, (double)inc_regen_pct, (double)rec_rate_pct]) : code;
    }

    public static double ComputeLifeRegenPerSecond(double max_life, double pct_regen, double flat_regen, int rec_rate_pct)
    {
        double code = (Math.Max(0d, max_life) * Math.Max(0d, pct_regen) / 100d + Math.Max(0d, flat_regen)) * Math.Max(0, 100 + rec_rate_pct) / 100d;
        return Get(72) is { } f ? Quantities.RunDouble(f, code, [(double)max_life, (double)pct_regen, (double)flat_regen, (double)rec_rate_pct]) : code;
    }

    public static double ComputeStunThreshold(double max_life, int red_threshold_pct)
    {
        double code = Math.Max(1d, max_life * Math.Max(0.25d, (100d - red_threshold_pct) / 100d));
        return Get(73) is { } f ? Quantities.RunDouble(f, code, [(double)max_life, (double)red_threshold_pct]) : code;
    }

    public static int ComputeChannelStageDamageMorePct(int stages, int per_stage_pct)
    {
        int code = Math.Max(0, stages) * Math.Max(0, per_stage_pct);
        return Get(74) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)stages, (decimal)per_stage_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBannerAuraEffectPct(int valour, int per_valour_pct, int inc_eff_pct)
    {
        int code = (int)((long)Math.Max(0, valour) * Math.Max(0, per_valour_pct) * Math.Max(0, 100 + inc_eff_pct) / 100L);
        return Get(75) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)valour, (decimal)per_valour_pct, (decimal)inc_eff_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMarkScaledStat(int base_val, int mark_eff_pct)
    {
        int code = (int)((long)base_val * Math.Max(0, 100 + mark_eff_pct) / 100L);
        return Get(76) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_val, (decimal)mark_eff_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHeraldScaledStat(int base_val, int buff_eff_pct)
    {
        int code = (int)((long)base_val * Math.Max(0, 100 + buff_eff_pct) / 100L);
        return Get(77) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_val, (decimal)buff_eff_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeLinkMaxRange(double base_range, int inc_pct)
    {
        double code = Math.Max(10d, base_range * Math.Max(0.25d, (100d + inc_pct) / 100d));
        return Get(78) is { } f ? Quantities.RunDouble(f, code, [(double)base_range, (double)inc_pct]) : code;
    }

    public static int ComputeCorpseLifeScaled(int base_life, int inc_pct, int more_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_life) * Math.Max(1, 100 + inc_pct) / 100L * Math.Max(1, 100 + more_pct) / 100L));
        return Get(79) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_life, (decimal)inc_pct, (decimal)more_pct])), int.MinValue, int.MaxValue) : code;
    }

}