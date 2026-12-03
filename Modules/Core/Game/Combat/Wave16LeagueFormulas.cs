/// <summary>Wave 16 table-driven compiled Map, Delirium, Sanctum, Heist, Delve, Expedition, Blight, Breach, Legion, Ritual, Ultimatum, Harvest, and Endgame formulas.</summary>
public static class Wave16LeagueFormulas
{
    static int _version = -1;
    static Formula?[] _cache = new Formula?[78];
    static readonly string[][] InputNames =
    [
        ["base_iiq", "mod_eff_pct", "atlas_iiq"],
        ["base_iir", "mod_eff_pct", "atlas_iir"],
        ["base_pack", "mod_eff_pct", "atlas_pack"],
        ["tier"],
        ["quality"],
        ["fragments", "per_fragment"],
        ["tier_more_pct", "mod_more_pct"],
        ["tier_more_pct", "mod_inc_pct"],
        ["delirium_pct"],
        ["delirium_pct"],
        ["raw_loss", "mitigation_pct", "no_defences"],
        ["resolve_loss", "inspiration"],
        ["base_aureus", "inc_pct"],
        ["base_price", "discount_pct"],
        ["base_res", "bonus_res", "is_one_flag"],
        ["max_res", "pct", "recovery_inc"],
        ["aureus", "xp_per_coin"],
        ["base_dmg", "floor_idx", "relic_more_pct"],
        ["base_alert", "reduction_pct"],
        ["base_sec", "inc_pct"],
        ["base_sec", "job_speed_pct"],
        ["base_cost", "discount_pct"],
        ["base_val", "inc_pct"],
        ["brooch_pct", "rogue_pct"],
        ["base_xp", "inc_pct"],
        ["base_cases", "bonus_cases"],
        ["max_pool", "stacks", "dark_res_pct"],
        ["base_radius", "upgrade_pct"],
        ["base_sec", "upgrade_pct"],
        ["base_dmg", "upgrade_pct"],
        ["depth", "segments"],
        ["depth"],
        ["depth"],
        ["depth", "node_tier"],
        ["base_radius", "inc_pct"],
        ["base_range", "inc_pct"],
        ["base_count", "inc_pct", "big_boom"],
        ["base_stack", "area_level", "iiq_pct"],
        ["remnants", "per_remnant"],
        ["base_pct", "inc_pct"],
        ["base_price", "offer_pct"],
        ["base_count", "area_level"],
        ["base_cost", "discount_pct"],
        ["base_dmg", "inc_pct", "atlas_more_pct"],
        ["lanes", "chests_per_lane", "lucky_bonus"],
        ["base_sec", "speed_pct", "extra_sec"],
        ["base_qty", "inc_pct"],
        ["base_sec", "inc_pct"],
        ["base_qty", "inc_pct"],
        ["base_tribute", "inc_pct", "altar_idx"],
        ["item_cost", "fee_reduction_pct"],
        ["base_cost", "reduction_pct"],
        ["base_rounds", "gruelling_13"],
        ["base_sec", "time_inc_pct"],
        ["base_kills", "req_pct"],
        ["base_life", "inc_pct"],
        ["base_qty", "iiq_pct", "atlas_inc_pct"],
        ["base_pct", "atlas_pct"],
        ["base_pits", "extra_pits"],
        ["base_count", "per_chasm_pct", "chasms_closed"],
        ["base_intel", "bonus_intel", "inc_pct"],
        ["current_rank", "delta", "extra_rank"],
        ["base_sec", "bonus_sec", "inc_pct"],
        ["base_sec", "is_magic_or_rare"],
        ["base_mods", "atlas_extra"],
        ["base_tier", "upgrade_steps"],
        ["base_mods", "extra_mods"],
        ["base_sec", "inc_pct"],
        ["base_gold", "iiq_pct", "iir_pct"],
        ["base_wisps", "inc_pct"],
        ["base_radius", "inc_pct"],
        ["base_shards", "inc_pct"],
        ["touches", "per_touch_pct"],
        ["inc_pct", "anarchy_more_pct"],
        ["wave"],
        ["wave"],
        ["current", "extra", "cap"],
        ["base_upsides", "extra_upside"],
    ];
    static readonly (string Id, bool InDoubles)[] Entries =
    [
        ("wave16_map_effective_iiq", false),
        ("wave16_map_effective_iir", false),
        ("wave16_map_effective_pack_size", false),
        ("wave16_map_tier_area_level", false),
        ("wave16_map_quality_iiq", false),
        ("wave16_map_fragment_iiq", false),
        ("wave16_map_monster_life_scale", true),
        ("wave16_map_monster_dmg_scale", true),
        ("wave16_delirium_damage_reduction", false),
        ("wave16_delirium_monster_damage", false),
        ("wave16_sanctum_resolve_hit_loss", false),
        ("wave16_sanctum_inspiration_absorb", false),
        ("wave16_sanctum_aureus_gain", false),
        ("wave16_sanctum_merchant_price", false),
        ("wave16_sanctum_max_resolve", false),
        ("wave16_sanctum_fountain_recover", false),
        ("wave16_sanctum_lycia_xp", false),
        ("wave16_sanctum_guard_damage", true),
        ("wave16_heist_alert_gain", true),
        ("wave16_heist_lockdown_sec", true),
        ("wave16_heist_job_speed_sec", true),
        ("wave16_heist_reveal_cost", false),
        ("wave16_heist_marker_value", false),
        ("wave16_heist_chest_dup_chance", false),
        ("wave16_heist_rogue_xp_gain", false),
        ("wave16_heist_curio_cases", false),
        ("wave16_delve_darkness_dps", true),
        ("wave16_delve_flare_radius", true),
        ("wave16_delve_flare_duration", true),
        ("wave16_delve_dynamite_damage", false),
        ("wave16_delve_sulphite_cost", false),
        ("wave16_delve_depth_life_mult", true),
        ("wave16_delve_depth_dmg_mult", true),
        ("wave16_delve_azurite_reward", false),
        ("wave16_expedition_explosive_radius", true),
        ("wave16_expedition_placement_range", true),
        ("wave16_expedition_explosive_count", false),
        ("wave16_expedition_artifact_stack", false),
        ("wave16_expedition_remnant_life_pct", false),
        ("wave16_expedition_logbook_chance", false),
        ("wave16_expedition_haggle_price", false),
        ("wave16_expedition_reroll_stack", false),
        ("wave16_blight_tower_cost", false),
        ("wave16_blight_tower_damage", true),
        ("wave16_blight_lane_chests", false),
        ("wave16_breach_open_duration", true),
        ("wave16_breach_splinter_qty", false),
        ("wave16_legion_stasis_sec", true),
        ("wave16_legion_splinter_qty", false),
        ("wave16_ritual_tribute_gain", false),
        ("wave16_ritual_defer_fee", false),
        ("wave16_ritual_reroll_cost", false),
        ("wave16_ultimatum_max_rounds", false),
        ("wave16_ultimatum_survival_sec", true),
        ("wave16_ultimatum_exterminate_kills", false),
        ("wave16_ultimatum_altar_life", false),
        ("wave16_harvest_lifeforce_qty", false),
        ("wave16_harvest_plot_wilt_chance", false),
        ("wave16_abyss_pit_count", false),
        ("wave16_abyss_monster_spawn", false),
        ("wave16_betrayal_intel_gain", false),
        ("wave16_betrayal_rank_gain", false),
        ("wave16_incursion_timer_sec", true),
        ("wave16_incursion_kill_time_bonus", true),
        ("wave16_bestiary_extra_mods", false),
        ("wave16_essence_tier_upgrade", false),
        ("wave16_strongbox_mod_count", false),
        ("wave16_shrine_duration_sec", true),
        ("wave16_settlers_gold_drop", false),
        ("wave16_wildwood_wisp_qty", false),
        ("wave16_beyond_merge_radius", true),
        ("wave16_harbinger_shard_qty", false),
        ("wave16_torment_spirit_touch_iiq", false),
        ("wave16_rogue_exile_life_mult", true),
        ("wave16_simulacrum_wave_life", true),
        ("wave16_simulacrum_wave_dmg", true),
        ("wave16_maven_witness_progress", false),
        ("wave16_eldritch_altar_upsides", false),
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

    public static int ComputeMapEffectiveIiq(int base_iiq, int mod_eff_pct, int atlas_iiq)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_iiq) * Math.Max(0, 100 + mod_eff_pct) / 100L) + atlas_iiq);
        return Get(0) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_iiq, (decimal)mod_eff_pct, (decimal)atlas_iiq])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapEffectiveIir(int base_iir, int mod_eff_pct, int atlas_iir)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_iir) * Math.Max(0, 100 + mod_eff_pct) / 100L) + atlas_iir);
        return Get(1) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_iir, (decimal)mod_eff_pct, (decimal)atlas_iir])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapEffectivePackSize(int base_pack, int mod_eff_pct, int atlas_pack)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_pack) * Math.Max(0, 100 + mod_eff_pct) / 100L) + atlas_pack);
        return Get(2) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pack, (decimal)mod_eff_pct, (decimal)atlas_pack])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapAreaLevel(int tier)
    {
        int code = 67 + Math.Clamp(tier, 1, 17);
        return Get(3) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)tier])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapQualityIiq(int quality)
    {
        int code = Math.Clamp(quality, 0, 30);
        return Get(4) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)quality])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapFragmentIiq(int fragments, int per_fragment)
    {
        int code = Math.Clamp(fragments, 0, 5) * Math.Max(0, per_fragment);
        return Get(5) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)fragments, (decimal)per_fragment])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeMapMonsterLifeScale(int tier_more_pct, int mod_more_pct)
    {
        double code = Math.Max(0.1d, (100d + tier_more_pct) / 100d) * Math.Max(0.1d, (100d + mod_more_pct) / 100d);
        return Get(6) is { } f ? Quantities.RunDouble(f, code, [(double)tier_more_pct, (double)mod_more_pct]) : code;
    }

    public static double ComputeMapMonsterDamageScale(int tier_more_pct, int mod_inc_pct)
    {
        double code = Math.Max(0.1d, (100d + tier_more_pct) / 100d) * Math.Max(0.1d, (100d + mod_inc_pct) / 100d);
        return Get(7) is { } f ? Quantities.RunDouble(f, code, [(double)tier_more_pct, (double)mod_inc_pct]) : code;
    }

    public static int ComputeDeliriumDamageReduction(int delirium_pct)
    {
        int code = Math.Clamp(Math.Clamp(delirium_pct, 0, 100) * 96 / 100, 0, 96);
        return Get(8) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)delirium_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeDeliriumMonsterDamagePct(int delirium_pct)
    {
        int code = Math.Clamp(delirium_pct, 0, 100) * 30 / 100;
        return Get(9) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)delirium_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumResolveHitLoss(int raw_loss, int mitigation_pct, int no_defences)
    {
        int code = no_defences != 0 ? Math.Max(0, raw_loss) : Math.Max(0, (int)((long)Math.Max(0, raw_loss) * Math.Clamp(100 - mitigation_pct, 0, 100) / 100L));
        return Get(10) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)raw_loss, (decimal)mitigation_pct, (decimal)no_defences])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumInspirationAbsorb(int resolve_loss, int inspiration)
    {
        int code = Math.Min(Math.Max(0, resolve_loss), Math.Max(0, inspiration));
        return Get(11) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)resolve_loss, (decimal)inspiration])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumAureusGain(int base_aureus, int inc_pct)
    {
        int code = (int)((long)Math.Max(0, base_aureus) * Math.Max(0, 100 + inc_pct) / 100L);
        return Get(12) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_aureus, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumMerchantPrice(int base_price, int discount_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(0, base_price) * Math.Clamp(100 - discount_pct, 5, 200) / 100L));
        return Get(13) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_price, (decimal)discount_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumMaxResolve(int base_res, int bonus_res, int is_one_flag)
    {
        int code = is_one_flag != 0 ? 1 : Math.Max(1, base_res + bonus_res);
        return Get(14) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_res, (decimal)bonus_res, (decimal)is_one_flag])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumFountainRecover(int max_res, int pct, int recovery_inc)
    {
        int code = (int)((long)Math.Max(0, max_res) * Math.Clamp(pct, 0, 100) / 100L * Math.Max(0, 100 + recovery_inc) / 100L);
        return Get(15) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)max_res, (decimal)pct, (decimal)recovery_inc])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumAureusToXp(int aureus, int xp_per_coin)
    {
        int code = (int)Math.Clamp((long)Math.Max(0, aureus) * Math.Max(0, xp_per_coin), 0, int.MaxValue);
        return Get(16) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)aureus, (decimal)xp_per_coin])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeSanctumGuardDamage(double base_dmg, int floor_idx, int relic_more_pct)
    {
        double code = Math.Max(0d, base_dmg) * (1d + Math.Clamp(floor_idx, 0, 3) * 0.25d) * Math.Max(0, 100 + relic_more_pct) / 100d;
        return Get(17) is { } f ? Quantities.RunDouble(f, code, [(double)base_dmg, (double)floor_idx, (double)relic_more_pct]) : code;
    }

    public static double ComputeHeistAlertGain(double base_alert, int reduction_pct)
    {
        double code = Math.Max(0d, base_alert * Math.Clamp(100 - reduction_pct, 10, 200) / 100d);
        return Get(18) is { } f ? Quantities.RunDouble(f, code, [(double)base_alert, (double)reduction_pct]) : code;
    }

    public static double ComputeHeistLockdownSeconds(double base_sec, int inc_pct)
    {
        double code = Math.Max(5d, base_sec * Math.Max(0.25d, (100d + inc_pct) / 100d));
        return Get(19) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)inc_pct]) : code;
    }

    public static double ComputeHeistJobSeconds(double base_sec, int job_speed_pct)
    {
        double code = Math.Max(0.5d, base_sec / Math.Max(0.2d, (100d + job_speed_pct) / 100d));
        return Get(20) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)job_speed_pct]) : code;
    }

    public static int ComputeHeistRevealCost(int base_cost, int discount_pct)
    {
        int code = Math.Max(100, (int)((long)Math.Max(0, base_cost) * Math.Clamp(100 - discount_pct, 20, 150) / 100L));
        return Get(21) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_cost, (decimal)discount_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHeistTargetMarkerValue(int base_val, int inc_pct)
    {
        int code = (int)((long)Math.Max(0, base_val) * Math.Max(0, 100 + inc_pct) / 100L);
        return Get(22) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_val, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHeistChestDuplicateChance(int brooch_pct, int rogue_pct)
    {
        int code = Math.Clamp(Math.Max(0, brooch_pct) + Math.Max(0, rogue_pct), 0, 100);
        return Get(23) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)brooch_pct, (decimal)rogue_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHeistRogueXpGain(int base_xp, int inc_pct)
    {
        int code = (int)((long)Math.Max(0, base_xp) * Math.Max(0, 100 + inc_pct) / 100L);
        return Get(24) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_xp, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHeistCurioCaseCount(int base_cases, int bonus_cases)
    {
        int code = Math.Clamp(base_cases + bonus_cases, 1, 6);
        return Get(25) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_cases, (decimal)bonus_cases])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeDelveDarknessDps(double max_pool, int stacks, int dark_res_pct)
    {
        double code = Math.Max(0d, max_pool) * (0.02d * Math.Max(0, stacks)) * Math.Clamp(100 - dark_res_pct, 25, 175) / 100d;
        return Get(26) is { } f ? Quantities.RunDouble(f, code, [(double)max_pool, (double)stacks, (double)dark_res_pct]) : code;
    }

    public static double ComputeDelveFlareRadius(double base_radius, int upgrade_pct)
    {
        double code = Math.Max(5d, base_radius * Math.Max(0.5d, (100d + upgrade_pct) / 100d));
        return Get(27) is { } f ? Quantities.RunDouble(f, code, [(double)base_radius, (double)upgrade_pct]) : code;
    }

    public static double ComputeDelveFlareDuration(double base_sec, int upgrade_pct)
    {
        double code = Math.Max(3d, base_sec * Math.Max(0.5d, (100d + upgrade_pct) / 100d));
        return Get(28) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)upgrade_pct]) : code;
    }

    public static int ComputeDelveDynamiteDamage(int base_dmg, int upgrade_pct)
    {
        int code = (int)((long)Math.Max(0, base_dmg) * Math.Max(100, 100 + upgrade_pct) / 100L);
        return Get(29) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_dmg, (decimal)upgrade_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeDelveSulphiteCost(int depth, int segments)
    {
        int code = Math.Max(10, (20 + Math.Clamp(depth, 1, 6000) * 3) * Math.Max(1, segments));
        return Get(30) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)depth, (decimal)segments])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeDelveDepthLifeMult(int depth)
    {
        double code = 1d + Math.Max(0, depth - 150) * 0.012d;
        return Get(31) is { } f ? Quantities.RunDouble(f, code, [(double)depth]) : code;
    }

    public static double ComputeDelveDepthDamageMult(int depth)
    {
        double code = 1d + Math.Max(0, depth - 150) * 0.008d;
        return Get(32) is { } f ? Quantities.RunDouble(f, code, [(double)depth]) : code;
    }

    public static int ComputeDelveAzuriteReward(int depth, int node_tier)
    {
        int code = Math.Max(15, (30 + Math.Clamp(depth, 1, 3000) * 2) * Math.Clamp(node_tier, 1, 3));
        return Get(33) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)depth, (decimal)node_tier])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeExpeditionExplosiveRadius(double base_radius, int inc_pct)
    {
        double code = Math.Max(5d, base_radius * Math.Max(0.5d, (100d + inc_pct) / 100d));
        return Get(34) is { } f ? Quantities.RunDouble(f, code, [(double)base_radius, (double)inc_pct]) : code;
    }

    public static double ComputeExpeditionPlacementRange(double base_range, int inc_pct)
    {
        double code = Math.Max(10d, base_range * Math.Max(0.5d, (100d + inc_pct) / 100d));
        return Get(35) is { } f ? Quantities.RunDouble(f, code, [(double)base_range, (double)inc_pct]) : code;
    }

    public static int ComputeExpeditionExplosiveCount(int base_count, int inc_pct, int big_boom)
    {
        int code = big_boom != 0 ? 1 : Math.Max(1, Math.Max(1, base_count) * Math.Max(100, 100 + inc_pct) / 100);
        return Get(36) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_count, (decimal)inc_pct, (decimal)big_boom])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeExpeditionArtifactStack(int base_stack, int area_level, int iiq_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_stack) * (100 + Math.Max(0, area_level - 68) * 5) / 100L * Math.Max(100, 100 + iiq_pct) / 100L));
        return Get(37) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_stack, (decimal)area_level, (decimal)iiq_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeExpeditionRemnantLifePct(int remnants, int per_remnant)
    {
        int code = Math.Max(0, remnants) * Math.Max(0, per_remnant);
        return Get(38) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)remnants, (decimal)per_remnant])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeExpeditionLogbookChance(int base_pct, int inc_pct)
    {
        int code = Math.Clamp((int)((long)Math.Max(0, base_pct) * Math.Max(0, 100 + inc_pct) / 100L), 0, 100);
        return Get(39) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeExpeditionHagglePrice(int base_price, int offer_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_price) * Math.Clamp(offer_pct, 30, 100) / 100L));
        return Get(40) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_price, (decimal)offer_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeExpeditionRerollStack(int base_count, int area_level)
    {
        int code = Math.Max(1, Math.Max(1, base_count) + Math.Max(0, area_level - 75) / 4);
        return Get(41) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_count, (decimal)area_level])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBlightTowerCost(int base_cost, int discount_pct)
    {
        int code = Math.Max(25, (int)((long)Math.Max(0, base_cost) * Math.Clamp(100 - discount_pct, 25, 150) / 100L));
        return Get(42) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_cost, (decimal)discount_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeBlightTowerDamage(double base_dmg, int inc_pct, int atlas_more_pct)
    {
        double code = Math.Max(0d, base_dmg) * Math.Max(0, 100 + inc_pct) / 100d * Math.Max(0, 100 + atlas_more_pct) / 100d;
        return Get(43) is { } f ? Quantities.RunDouble(f, code, [(double)base_dmg, (double)inc_pct, (double)atlas_more_pct]) : code;
    }

    public static int ComputeBlightLaneChests(int lanes, int chests_per_lane, int lucky_bonus)
    {
        int code = Math.Max(1, Math.Max(1, lanes) * Math.Max(1, chests_per_lane) + Math.Max(0, lucky_bonus));
        return Get(44) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)lanes, (decimal)chests_per_lane, (decimal)lucky_bonus])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeBreachDurationSeconds(double base_sec, int speed_pct, int extra_sec)
    {
        double code = Math.Max(5d, base_sec / Math.Max(0.25d, (100d + speed_pct) / 100d) + Math.Max(0, extra_sec));
        return Get(45) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)speed_pct, (double)extra_sec]) : code;
    }

    public static int ComputeBreachSplinterQty(int base_qty, int inc_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_qty) * Math.Max(0, 100 + inc_pct) / 100L));
        return Get(46) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_qty, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeLegionStasisSeconds(double base_sec, int inc_pct)
    {
        double code = Math.Max(3d, base_sec * Math.Max(0.25d, (100d + inc_pct) / 100d));
        return Get(47) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)inc_pct]) : code;
    }

    public static int ComputeLegionSplinterQty(int base_qty, int inc_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_qty) * Math.Max(0, 100 + inc_pct) / 100L));
        return Get(48) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_qty, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualTributeGain(int base_tribute, int inc_pct, int altar_idx)
    {
        int code = (int)((long)Math.Max(0, base_tribute) * Math.Max(0, 100 + inc_pct) / 100L * (100 + Math.Clamp(altar_idx, 0, 4) * 15) / 100L);
        return Get(49) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_tribute, (decimal)inc_pct, (decimal)altar_idx])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualDeferFee(int item_cost, int fee_reduction_pct)
    {
        int code = Math.Max(50, (int)((long)Math.Max(0, item_cost) * 15L / 100L * Math.Clamp(100 - fee_reduction_pct, 10, 100) / 100L));
        return Get(50) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)item_cost, (decimal)fee_reduction_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualRerollCost(int base_cost, int reduction_pct)
    {
        int code = Math.Max(200, (int)((long)Math.Max(0, base_cost) * Math.Clamp(100 - reduction_pct, 10, 200) / 100L));
        return Get(51) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_cost, (decimal)reduction_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeUltimatumMaxRounds(int base_rounds, int gruelling_13)
    {
        int code = gruelling_13 != 0 ? 13 : Math.Clamp(base_rounds, 1, 10);
        return Get(52) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_rounds, (decimal)gruelling_13])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeUltimatumSurvivalSeconds(double base_sec, int time_inc_pct)
    {
        double code = Math.Max(10d, base_sec * Math.Max(0.3d, (100d + time_inc_pct) / 100d));
        return Get(53) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)time_inc_pct]) : code;
    }

    public static int ComputeUltimatumExterminateKills(int base_kills, int req_pct)
    {
        int code = Math.Max(5, (int)((long)Math.Max(1, base_kills) * Math.Clamp(100 + req_pct, 25, 200) / 100L));
        return Get(54) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_kills, (decimal)req_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeUltimatumAltarLife(int base_life, int inc_pct)
    {
        int code = Math.Max(100, (int)((long)Math.Max(1, base_life) * Math.Max(25, 100 + inc_pct) / 100L));
        return Get(55) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_life, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestLifeforceQty(int base_qty, int iiq_pct, int atlas_inc_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_qty) * Math.Max(100, 100 + iiq_pct) / 100L * Math.Max(100, 100 + atlas_inc_pct) / 100L));
        return Get(56) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_qty, (decimal)iiq_pct, (decimal)atlas_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestUnwiltedChance(int base_pct, int atlas_pct)
    {
        int code = Math.Clamp(Math.Max(0, base_pct) + Math.Max(0, atlas_pct), 0, 100);
        return Get(57) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)atlas_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeAbyssPitCount(int base_pits, int extra_pits)
    {
        int code = Math.Clamp(base_pits + extra_pits, 1, 6);
        return Get(58) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pits, (decimal)extra_pits])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeAbyssMonsterSpawnCount(int base_count, int per_chasm_pct, int chasms_closed)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_count) * (100 + Math.Max(0, per_chasm_pct) * Math.Max(0, chasms_closed)) / 100L));
        return Get(59) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_count, (decimal)per_chasm_pct, (decimal)chasms_closed])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBetrayalIntelGain(int base_intel, int bonus_intel, int inc_pct)
    {
        int code = Math.Max(1, (int)((long)(Math.Max(0, base_intel) + Math.Max(0, bonus_intel)) * Math.Max(100, 100 + inc_pct) / 100L));
        return Get(60) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_intel, (decimal)bonus_intel, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBetrayalRankGain(int current_rank, int delta, int extra_rank)
    {
        int code = Math.Clamp(current_rank + delta + Math.Max(0, extra_rank), 0, 3);
        return Get(61) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)current_rank, (decimal)delta, (decimal)extra_rank])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeIncursionTimerSeconds(double base_sec, int bonus_sec, int inc_pct)
    {
        double code = Math.Max(5d, (Math.Max(1d, base_sec) + Math.Max(0, bonus_sec)) * Math.Max(0.5d, (100d + inc_pct) / 100d));
        return Get(62) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)bonus_sec, (double)inc_pct]) : code;
    }

    public static double ComputeIncursionKillTimeBonus(double base_sec, int is_magic_or_rare)
    {
        double code = Math.Max(0d, base_sec) * (is_magic_or_rare != 0 ? 2d : 1d);
        return Get(63) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)is_magic_or_rare]) : code;
    }

    public static int ComputeBestiaryExtraMods(int base_mods, int atlas_extra)
    {
        int code = Math.Clamp(base_mods + Math.Max(0, atlas_extra), 0, 8);
        return Get(64) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_mods, (decimal)atlas_extra])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEssenceEffectiveTier(int base_tier, int upgrade_steps)
    {
        int code = Math.Clamp(base_tier + Math.Max(0, upgrade_steps), 1, 7);
        return Get(65) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_tier, (decimal)upgrade_steps])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeStrongboxModCount(int base_mods, int extra_mods)
    {
        int code = Math.Clamp(base_mods + Math.Max(0, extra_mods), 0, 8);
        return Get(66) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_mods, (decimal)extra_mods])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeShrineDurationSeconds(double base_sec, int inc_pct)
    {
        double code = Math.Max(5d, base_sec * Math.Max(0.25d, (100d + inc_pct) / 100d));
        return Get(67) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)inc_pct]) : code;
    }

    public static int ComputeSettlersGoldDrop(int base_gold, int iiq_pct, int iir_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_gold) * Math.Max(100, 100 + iiq_pct) / 100L * (100 + Math.Max(0, iir_pct) / 4) / 100L));
        return Get(68) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_gold, (decimal)iiq_pct, (decimal)iir_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeWildwoodWispQty(int base_wisps, int inc_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_wisps) * Math.Max(0, 100 + inc_pct) / 100L));
        return Get(69) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_wisps, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeBeyondMergeRadius(double base_radius, int inc_pct)
    {
        double code = Math.Max(5d, base_radius * Math.Max(0.5d, (100d + inc_pct) / 100d));
        return Get(70) is { } f ? Quantities.RunDouble(f, code, [(double)base_radius, (double)inc_pct]) : code;
    }

    public static int ComputeHarbingerShardQty(int base_shards, int inc_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_shards) * Math.Max(0, 100 + inc_pct) / 100L));
        return Get(71) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_shards, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeTormentTouchIiq(int touches, int per_touch_pct)
    {
        int code = Math.Clamp(Math.Max(0, touches) * Math.Max(0, per_touch_pct), 0, 500);
        return Get(72) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)touches, (decimal)per_touch_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeRogueExileLifeMult(int inc_pct, int anarchy_more_pct)
    {
        double code = Math.Max(0.25d, (100d + inc_pct) / 100d) * Math.Max(0.25d, (100d + anarchy_more_pct) / 100d);
        return Get(73) is { } f ? Quantities.RunDouble(f, code, [(double)inc_pct, (double)anarchy_more_pct]) : code;
    }

    public static double ComputeSimulacrumWaveLifeMult(int wave)
    {
        double code = 1d + Math.Clamp(wave - 1, 0, 29) * 0.12d;
        return Get(74) is { } f ? Quantities.RunDouble(f, code, [(double)wave]) : code;
    }

    public static double ComputeSimulacrumWaveDamageMult(int wave)
    {
        double code = 1d + Math.Clamp(wave - 1, 0, 29) * 0.05d;
        return Get(75) is { } f ? Quantities.RunDouble(f, code, [(double)wave]) : code;
    }

    public static int ComputeMavenWitnessCount(int current, int extra, int cap)
    {
        int code = Math.Min(Math.Max(1, cap), Math.Max(0, current) + 1 + Math.Max(0, extra));
        return Get(76) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)current, (decimal)extra, (decimal)cap])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEldritchAltarUpsideCount(int base_upsides, int extra_upside)
    {
        int code = Math.Clamp(Math.Max(1, base_upsides) + (extra_upside != 0 ? 1 : 0), 1, 3);
        return Get(77) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_upsides, (decimal)extra_upside])), int.MinValue, int.MaxValue) : code;
    }

}
