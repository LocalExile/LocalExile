/// <summary>Wave 18 live-wired compiled Sanctum, Ritual, Harvest, Blight, Expedition, Ultimatum, Delve, Incursion, Abyss, Delirium, Heist, Betrayal, Breach, Legion, Settlers, and Atlas formulas.</summary>
public static class Wave18LiveContentFormulas
{
    static int _version = -1;
    static Formula?[] _cache = new Formula?[80];
    static readonly string[][] InputNames =
    [
        ["armour", "bonus_pct"],
        ["evasion"],
        ["max_es"],
        ["base_dmg", "mit_pct"],
        ["current_aegis", "resolve_loss"],
        ["base_trap", "pct", "loss_mult"],
        ["amount", "loss_mult"],
        ["amount", "inc_pct", "pact_double"],
        ["base_amount", "mult"],
        ["base_cost", "mult"],
        ["relic_rooms", "boon_add", "affliction_sub"],
        ["max_resolve"],
        ["base_val", "revives", "first_less", "repeat_less"],
        ["base_cost", "cost_pct_final"],
        ["additional", "cannot_reroll"],
        ["orig_cost", "defer_cost_pct"],
        ["orig_cost"],
        ["dead", "tied"],
        ["splinters"],
        ["maya_radius"],
        ["base_amount", "doubled", "map_iiq", "lifeforce_inc"],
        ["base_xp", "exp_inc_pct"],
        ["base_chance", "map_iiq"],
        ["lifeforce"],
        ["base_plots", "extra_plots"],
        ["base_weight", "inc_pct"],
        ["base_pct", "inc_pct"],
        ["base_pct", "inc_pct", "flat_pct"],
        ["base_cost", "cost_pct", "doubled"],
        ["more_pct"],
        ["tier", "ring_inc_pct"],
        ["tower_tier", "extra_chance_pct"],
        ["base_radius", "extreme", "inc_pct"],
        ["base_range", "extreme", "inc_pct"],
        ["fuse_inc_pct"],
        ["time_inc_pct"],
        ["base_monster_life", "life_inc_pct"],
        ["radius_inc_pct"],
        ["depth"],
        ["elapsed", "duration", "wave_count"],
        ["kill_value", "divisor"],
        ["base_sec", "time_inc_pct"],
        ["base_chance", "increased", "add_league", "add_abyss"],
        ["tier_delta", "depth"],
        ["slow_pct"],
        ["current", "delta"],
        ["remaining", "dt"],
        ["rank", "keep_rank"],
        ["base_blood", "no_gold_override", "qty_inc_pct"],
        ["breaches_opened", "per_breach_pct"],
        ["base_ms", "inc_pct"],
        ["base_weight", "inc_pct"],
        ["base_rate", "worker_mult_pct", "plot_bonus_pct"],
        ["goods_value", "dust_bonus_pct"],
        ["base_risk", "crew_rank_sum"],
        ["base_wage", "workers", "discount_pct"],
        ["ore", "bonus_pct"],
        ["item_lvl", "rarity_mult", "quality_bonus"],
        ["raw_val", "explicit_eff_pct"],
        ["base_pct", "atlas_add_pct", "iiq_pct"],
        ["base_pct", "atlas_pct"],
        ["completed_bonus", "atlas_pct"],
        ["base_life", "is_red", "atlas_inc"],
        ["base_life", "essence_count"],
        ["base_packs", "extra_packs"],
        ["base_val", "shrine_eff_pct"],
        ["base_renown", "area_lvl"],
        ["area_lvl", "rarity_tier", "discount_pct"],
        ["max_life", "max_es", "pct_per_sec", "pdr_pct"],
        ["found", "max_shrines"],
        ["units", "fee_per_unit"],
        ["base_size", "pack_inc_pct"],
        ["base_iiq", "boss_count"],
        ["less_pct"],
        ["empty_slots", "per_slot_pct"],
        ["veins_mined", "per_vein_pct", "max_stacks"],
        ["base_drops", "dup_chance_pct", "roll"],
        ["base_iiq", "anarchy_inc_pct", "tormented"],
        ["base_pct", "atlas_inc_pct"],
        ["base_dps", "depth_tier"],
    ];
    static readonly (string Id, bool InDoubles)[] Entries =
    [
        ("wave18_sanctum_armour_mit_pct", true),
        ("wave18_sanctum_evasion_avoid_pct", true),
        ("wave18_sanctum_es_aegis", true),
        ("wave18_sanctum_hit_resolve_loss", true),
        ("wave18_sanctum_aegis_absorb", true),
        ("wave18_sanctum_trap_loss", true),
        ("wave18_sanctum_flat_loss", true),
        ("wave18_sanctum_restore_amount", true),
        ("wave18_sanctum_scaled_aureus", true),
        ("wave18_sanctum_scaled_merchant", true),
        ("wave18_sanctum_rooms_visible", false),
        ("wave18_sanctum_defy_death_resolve", true),
        ("wave18_ritual_tribute_of", true),
        ("wave18_ritual_reroll_cost_live", true),
        ("wave18_ritual_max_rerolls", false),
        ("wave18_ritual_defer_cost_live", true),
        ("wave18_ritual_defer_discount", true),
        ("wave18_ritual_light_scale", true),
        ("wave18_ritual_vessel_splinters", false),
        ("wave18_ritual_altar_radius", true),
        ("wave18_harvest_lifeforce_roll", true),
        ("wave18_harvest_grove_xp", true),
        ("wave18_harvest_blossom_chance", true),
        ("wave18_harvest_crop_bargain", false),
        ("wave18_harvest_plot_count", false),
        ("wave18_harvest_seed_weight", false),
        ("wave18_harvest_t3_chance", false),
        ("wave18_harvest_t4_chance", false),
        ("wave18_blight_tower_cost_live", false),
        ("wave18_blight_tower_more_mult", true),
        ("wave18_blight_empower_bonus", false),
        ("wave18_blight_salvage_chests", false),
        ("wave18_expedition_blast_radius_live", true),
        ("wave18_expedition_place_range_live", true),
        ("wave18_expedition_fuse_scale", true),
        ("wave18_ultimatum_survival_live", true),
        ("wave18_ultimatum_altar_life_live", false),
        ("wave18_ultimatum_conquer_radius", true),
        ("wave18_delve_pack_mult_live", true),
        ("wave18_delve_rail_finale_waves", true),
        ("wave18_incursion_kill_sec_live", true),
        ("wave18_incursion_start_sec_scaled", true),
        ("wave18_abyss_spawn_chance_live", false),
        ("wave18_delirium_splinter_gain_live", false),
        ("wave18_delirium_fog_pause_bonus", true),
        ("wave18_heist_alert_clamp_live", true),
        ("wave18_heist_lockdown_tick_live", true),
        ("wave18_betrayal_rank_after_release", false),
        ("wave18_breach_hiveblood_scaled", true),
        ("wave18_breach_monster_speed_stack", false),
        ("wave18_legion_timer_sec", true),
        ("wave18_legion_maraketh_weight", false),
        ("wave18_settlers_crop_yield", false),
        ("wave18_settlers_shipment_value", false),
        ("wave18_settlers_shipment_risk", false),
        ("wave18_settlers_town_wage_hour", false),
        ("wave18_settlers_smelt_output", false),
        ("wave18_settlers_disenchant_dust", false),
        ("wave18_map_mod_explicit_scale", false),
        ("wave18_map_boss_drop_chance", false),
        ("wave18_map_connected_drop_chance", false),
        ("wave18_map_tier_upgrade_chance", false),
        ("wave18_bestiary_beast_life", false),
        ("wave18_essence_monster_life", false),
        ("wave18_strongbox_guard_packs", false),
        ("wave18_shrine_effect_scaled", false),
        ("wave18_mercenary_renown_gain", false),
        ("wave18_mercenary_hire_cost", false),
        ("wave18_labyrinth_trap_dps", true),
        ("wave18_labyrinth_darkshrine_buff", false),
        ("wave18_exchange_gold_fee", false),
        ("wave18_eldritch_pack_size", false),
        ("wave18_maven_invitation_iiq", false),
        ("wave18_uber_boss_dmg_taken", true),
        ("wave18_scarab_empty_slot_iiq", false),
        ("wave18_sulphite_vein_buff_stack", false),
        ("wave18_shaper_guardian_witness", false),
        ("wave18_anarchy_exile_drop_iiq", false),
        ("wave18_torment_spirit_speed", false),
        ("wave18_deepwater_pressure_dps", true),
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

    public static double ComputeSanctumArmourMitPct(int armour, int bonus_pct)
    {
        double code = Math.Clamp((armour <= 0 ? 0d : Math.Min(40d, 40d * Math.Log10(1d + armour / 250d) / Math.Log10(1d + 3_000_000d / 250d))) + bonus_pct, 0d, 75d);
        return Get(0) is { } f ? Quantities.RunDouble(f, code, [(double)armour, (double)bonus_pct]) : code;
    }

    public static double ComputeSanctumEvasionAvoidPct(int evasion)
    {
        double code = evasion <= 0 ? 0d : Math.Clamp(40d * Math.Log10(1d + evasion / 250d) / Math.Log10(1d + 3_000_000d / 250d), 0d, 40d);
        return Get(1) is { } f ? Quantities.RunDouble(f, code, [(double)evasion]) : code;
    }

    public static int ComputeSanctumEsResolveAegis(int max_es)
    {
        int code = max_es <= 0 ? 0 : Math.Max(1, (int)Math.Round(65d * Math.Log10(1d + max_es / 80d) / Math.Log10(1d + 160_000d / 80d)));
        return Get(2) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)max_es])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumHitResolveLoss(double base_dmg, double mit_pct)
    {
        int code = Math.Max(1, (int)Math.Round(base_dmg * (1d - mit_pct / 100d)));
        return Get(3) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_dmg, (double)mit_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumAegisAbsorb(int current_aegis, int resolve_loss)
    {
        int code = Math.Min(Math.Max(0, current_aegis), (int)Math.Floor(Math.Max(0, resolve_loss) * 0.5d));
        return Get(4) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)current_aegis, (double)resolve_loss])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumTrapResolveLoss(double base_trap, double pct, double loss_mult)
    {
        int code = Math.Max(0, (int)Math.Round(base_trap * pct / 100d * loss_mult));
        return Get(5) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_trap, (double)pct, (double)loss_mult])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumFlatResolveLoss(double amount, double loss_mult)
    {
        int code = Math.Max(0, (int)Math.Round(amount * loss_mult));
        return Get(6) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)amount, (double)loss_mult])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumRestoreAmount(int amount, double inc_pct, int pact_double)
    {
        int code = (int)Math.Round(amount * Math.Max(0d, 1d + inc_pct / 100d) * (pact_double != 0 ? 2d : 1d));
        return Get(7) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)amount, (double)inc_pct, (double)pact_double])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumScaledAureus(int base_amount, double mult)
    {
        int code = Math.Max(1, (int)Math.Round(base_amount * mult));
        return Get(8) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_amount, (double)mult])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumScaledMerchantPrice(int base_cost, double mult)
    {
        int code = Math.Max(5, (int)Math.Round(base_cost * mult));
        return Get(9) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_cost, (double)mult])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumRoomsVisible(int relic_rooms, int boon_add, int affliction_sub)
    {
        int code = Math.Max(0, 1 + relic_rooms + boon_add - affliction_sub);
        return Get(10) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)relic_rooms, (decimal)boon_add, (decimal)affliction_sub])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSanctumDefyDeathResolve(int max_resolve)
    {
        int code = Math.Max(1, (int)Math.Round(max_resolve * 0.75d));
        return Get(11) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)max_resolve])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualTributeOf(double base_val, int revives, double first_less, double repeat_less)
    {
        int code = (int)(base_val * Math.Max(0d, 100d - (first_less + repeat_less * (Math.Max(1, revives) - 1))) / 100d);
        return Get(12) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_val, (double)revives, (double)first_less, (double)repeat_less])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualRerollCostLive(int base_cost, int cost_pct_final)
    {
        int code = Math.Max(0, (int)(base_cost * (1.0 + Math.Max(-100, cost_pct_final) * 0.01)));
        return Get(13) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_cost, (double)cost_pct_final])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualMaxRerolls(int additional, int cannot_reroll)
    {
        int code = cannot_reroll != 0 ? 0 : Math.Max(0, 1 + additional);
        return Get(14) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)additional, (decimal)cannot_reroll])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualDeferCostLive(int orig_cost, int defer_cost_pct)
    {
        int code = Math.Max(0, (int)Math.Ceiling(orig_cost * (0.15d + 0.0015d * defer_cost_pct)));
        return Get(15) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)orig_cost, (double)defer_cost_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualDeferDiscount(int orig_cost)
    {
        int code = Math.Max(1, (int)Math.Ceiling(orig_cost * 0.099d));
        return Get(16) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)orig_cost])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeRitualLightScale(int dead, int tied)
    {
        double code = tied <= 0 ? 1d : 1d + 8.46d * ((double)dead / tied);
        return Get(17) is { } f ? Quantities.RunDouble(f, code, [(double)dead, (double)tied]) : code;
    }

    public static int ComputeRitualSplintersToVessel(int splinters)
    {
        int code = Math.Max(0, splinters) / 100;
        return Get(18) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)splinters])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeRitualAltarRadiusCells(double maya_radius)
    {
        int code = (int)(maya_radius / (250d / 23d));
        return Get(19) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)maya_radius])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestLifeforceScaled(double base_amount, int doubled, int map_iiq, int lifeforce_inc)
    {
        int code = (int)Math.Round(base_amount * (doubled != 0 ? 2d : 1d) * Math.Max(0d, 1d + map_iiq / 200d + lifeforce_inc / 100d));
        return Get(20) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_amount, (double)doubled, (double)map_iiq, (double)lifeforce_inc])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestGroveExperience(double base_xp, int exp_inc_pct)
    {
        int code = (int)Math.Clamp(Math.Truncate(base_xp * (1d + exp_inc_pct / 100d)), 0, int.MaxValue);
        return Get(21) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_xp, (double)exp_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeHarvestBlossomChance(double base_chance, int map_iiq)
    {
        double code = Math.Max(0d, base_chance * Math.Max(0d, 1d + map_iiq / 100d));
        return Get(22) is { } f ? Quantities.RunDouble(f, code, [(double)base_chance, (double)map_iiq]) : code;
    }

    public static int ComputeHarvestRefinersBargainCrops(int lifeforce)
    {
        int code = (int)((long)Math.Max(0, lifeforce) * 250L / 100L);
        return Get(23) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)lifeforce])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestPlotCount(int base_plots, int extra_plots)
    {
        int code = Math.Clamp(base_plots + Math.Max(0, extra_plots), 1, 8);
        return Get(24) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_plots, (decimal)extra_plots])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestSeedWeight(int base_weight, int inc_pct)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_weight) * Math.Max(0, 100 + inc_pct) / 100L));
        return Get(25) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_weight, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestTier3Chance(int base_pct, int inc_pct)
    {
        int code = Math.Clamp((int)((long)Math.Max(0, base_pct) * Math.Max(0, 100 + inc_pct) / 100L), 0, 100);
        return Get(26) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeHarvestTier4Chance(int base_pct, int inc_pct, int flat_pct)
    {
        int code = Math.Clamp((int)((long)Math.Max(0, base_pct) * Math.Max(0, 100 + inc_pct) / 100L) + Math.Max(0, flat_pct), 0, 100);
        return Get(27) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)inc_pct, (decimal)flat_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBlightTowerCostLive(int base_cost, int cost_pct, int doubled)
    {
        int code = (int)((long)base_cost * Math.Max(0, 100 + cost_pct) / 100L * (doubled != 0 ? 2 : 1));
        return Get(28) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_cost, (decimal)cost_pct, (decimal)doubled])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeBlightTowerMoreMult(int more_pct)
    {
        double code = Math.Max(0.1d, (100d + more_pct) / 100d);
        return Get(29) is { } f ? Quantities.RunDouble(f, code, [(double)more_pct]) : code;
    }

    public static int ComputeBlightEmpowerBonusPct(int tier, int ring_inc_pct)
    {
        int code = (int)((long)Math.Clamp(tier, 0, 3) * 20L * Math.Max(0, 100 + ring_inc_pct) / 100L);
        return Get(30) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)tier, (decimal)ring_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBlightSalvageChestCount(int tower_tier, int extra_chance_pct)
    {
        int code = Math.Max(1, tower_tier) + (extra_chance_pct >= 100 ? 1 : 0);
        return Get(31) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)tower_tier, (decimal)extra_chance_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeExpeditionBlastRadiusLive(double base_radius, int extreme, int inc_pct)
    {
        int code = Math.Clamp((int)Math.Floor(base_radius * Math.Max(0d, 1d + ((extreme != 0 ? 200 : 0) + inc_pct) / 100d)), 1, 255);
        return Get(32) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_radius, (double)extreme, (double)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeExpeditionPlaceRangeLive(double base_range, int extreme, int inc_pct)
    {
        double code = base_range * Math.Max(0.1d, 1d + ((extreme != 0 ? 100 : 0) + inc_pct) / 100d);
        return Get(33) is { } f ? Quantities.RunDouble(f, code, [(double)base_range, (double)extreme, (double)inc_pct]) : code;
    }

    public static double ComputeExpeditionFuseScale(int fuse_inc_pct)
    {
        double code = Math.Clamp(Math.Max(0.1d, (100d + fuse_inc_pct) / 100d), 0.1d, 4d);
        return Get(34) is { } f ? Quantities.RunDouble(f, code, [(double)fuse_inc_pct]) : code;
    }

    public static double ComputeUltimatumSurvivalSecondsLive(int time_inc_pct)
    {
        double code = Math.Clamp(15d * (1d + time_inc_pct / 100d), 1d, 3600d);
        return Get(35) is { } f ? Quantities.RunDouble(f, code, [(double)time_inc_pct]) : code;
    }

    public static int ComputeUltimatumAltarLifeLive(int base_monster_life, int life_inc_pct)
    {
        int code = (int)Math.Clamp((long)base_monster_life * 50L * Math.Max(1L, 100L + life_inc_pct) / 100L, 1, int.MaxValue);
        return Get(36) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_monster_life, (decimal)life_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeUltimatumConquerRadiusLive(int radius_inc_pct)
    {
        double code = Math.Clamp(8d * (1d + radius_inc_pct / 100d), 1d, 30d);
        return Get(37) is { } f ? Quantities.RunDouble(f, code, [(double)radius_inc_pct]) : code;
    }

    public static double ComputeDelvePackMultiplierLive(int depth)
    {
        double code = 1d + Math.Max(0L, (long)depth - 1L) / 100d;
        return Get(38) is { } f ? Quantities.RunDouble(f, code, [(double)depth]) : code;
    }

    public static int ComputeDelveFinaleWavesDue(double elapsed, double duration, int wave_count)
    {
        int code = duration <= 0d ? wave_count : Math.Min(wave_count, 1 + (int)Math.Floor(elapsed * (wave_count - 1) / duration));
        return Get(39) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)elapsed, (double)duration, (double)wave_count])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeIncursionKillSecondsLive(double kill_value, double divisor)
    {
        double code = kill_value / (divisor == 0d ? 1d : divisor);
        return Get(40) is { } f ? Quantities.RunDouble(f, code, [(double)kill_value, (double)divisor]) : code;
    }

    public static double ComputeIncursionStartSecondsScaled(double base_sec, int time_inc_pct)
    {
        double code = Math.Max(3d, base_sec * Math.Max(0.25d, (100d + time_inc_pct) / 100d));
        return Get(41) is { } f ? Quantities.RunDouble(f, code, [(double)base_sec, (double)time_inc_pct]) : code;
    }

    public static int ComputeAbyssSpawnChanceLive(int base_chance, int increased, int add_league, int add_abyss)
    {
        int code = (int)Math.Clamp((long)base_chance * Math.Max(0, 100 + increased) / 100L + add_league + add_abyss, 0, 100);
        return Get(42) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_chance, (decimal)increased, (decimal)add_league, (decimal)add_abyss])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeDeliriumSplinterGainLive(int tier_delta, int depth)
    {
        int code = Math.Max(1, tier_delta * (1 + depth / 35));
        return Get(43) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)tier_delta, (decimal)depth])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeDeliriumFogSpeedFactor(int slow_pct)
    {
        double code = Math.Max(0.2d, (100d - Math.Clamp(slow_pct, -100, 80)) / 100d);
        return Get(44) is { } f ? Quantities.RunDouble(f, code, [(double)slow_pct]) : code;
    }

    public static double ComputeHeistAlertClampLive(double current, double delta)
    {
        double code = Math.Clamp(current + delta, 0d, 1d);
        return Get(45) is { } f ? Quantities.RunDouble(f, code, [(double)current, (double)delta]) : code;
    }

    public static double ComputeHeistLockdownRemaining(double remaining, double dt)
    {
        double code = Math.Max(0d, remaining - dt);
        return Get(46) is { } f ? Quantities.RunDouble(f, code, [(double)remaining, (double)dt]) : code;
    }

    public static int ComputeBetrayalRankAfterRelease(int rank, int keep_rank)
    {
        int code = keep_rank != 0 ? rank : Math.Max(0, rank - 1);
        return Get(47) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)rank, (decimal)keep_rank])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBreachHivebloodScaled(int base_blood, int no_gold_override, int qty_inc_pct)
    {
        int code = Math.Max(1, (int)Math.Round(base_blood * (no_gold_override != 0 ? 1.65d : 1d) * Math.Max(0.1d, (100d + qty_inc_pct) / 100d)));
        return Get(48) is { } f ? (int)Math.Clamp(Math.Truncate(Quantities.RunDouble(f, code, [(double)base_blood, (double)no_gold_override, (double)qty_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBreachStackBonusPct(int breaches_opened, int per_breach_pct)
    {
        int code = Math.Max(0, breaches_opened) * Math.Max(0, per_breach_pct);
        return Get(49) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)breaches_opened, (decimal)per_breach_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeLegionTimerSeconds(double base_ms, int inc_pct)
    {
        double code = Math.Max(3d, (base_ms / 1000d) * Math.Max(0.25d, (100d + inc_pct) / 100d));
        return Get(50) is { } f ? Quantities.RunDouble(f, code, [(double)base_ms, (double)inc_pct]) : code;
    }

    public static int ComputeLegionFactionWeight(int base_weight, int inc_pct)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_weight) * Math.Max(0, 100 + inc_pct) / 100L));
        return Get(51) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_weight, (decimal)inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSettlersCropYield(int base_rate, int worker_mult_pct, int plot_bonus_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_rate) * Math.Max(10, worker_mult_pct) / 100L * Math.Max(100, 100 + plot_bonus_pct) / 100L));
        return Get(52) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_rate, (decimal)worker_mult_pct, (decimal)plot_bonus_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSettlersShipmentValue(int goods_value, int dust_bonus_pct)
    {
        int code = (int)((long)Math.Max(0, goods_value) * Math.Max(100, 100 + dust_bonus_pct) / 100L);
        return Get(53) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)goods_value, (decimal)dust_bonus_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSettlersShipmentRiskPct(int base_risk, int crew_rank_sum)
    {
        int code = Math.Clamp(base_risk - Math.Max(0, crew_rank_sum) * 5, 0, 100);
        return Get(54) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_risk, (decimal)crew_rank_sum])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSettlersHourlyWage(int base_wage, int workers, int discount_pct)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, base_wage) * Math.Max(0, workers) * Math.Clamp(100 - discount_pct, 10, 200) / 100L));
        return Get(55) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_wage, (decimal)workers, (decimal)discount_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSettlersSmeltBars(int ore, int bonus_pct)
    {
        int code = Math.Max(0, (int)((long)Math.Max(0, ore) * Math.Max(100, 100 + bonus_pct) / 100L));
        return Get(56) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)ore, (decimal)bonus_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSettlersDisenchantDust(int item_lvl, int rarity_mult, int quality_bonus)
    {
        int code = Math.Max(10, (int)((long)Math.Max(1, item_lvl) * Math.Max(1, rarity_mult) * (100 + Math.Max(0, quality_bonus)) / 100L));
        return Get(57) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)item_lvl, (decimal)rarity_mult, (decimal)quality_bonus])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapExplicitModScaled(int raw_val, int explicit_eff_pct)
    {
        int code = (int)((long)raw_val * Math.Max(0, 100 + explicit_eff_pct) / 100L);
        return Get(58) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)raw_val, (decimal)explicit_eff_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapBossDropChancePct(int base_pct, int atlas_add_pct, int iiq_pct)
    {
        int code = Math.Clamp((int)((long)(Math.Max(0, base_pct) + Math.Max(0, atlas_add_pct)) * Math.Max(100, 100 + Math.Max(0, iiq_pct) / 2) / 100L), 0, 100);
        return Get(59) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)atlas_add_pct, (decimal)iiq_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeConnectedMapDropChance(int base_pct, int atlas_pct)
    {
        int code = Math.Clamp(Math.Max(0, base_pct) + Math.Max(0, atlas_pct), 0, 100);
        return Get(60) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)atlas_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMapTierUpgradeChance(int completed_bonus, int atlas_pct)
    {
        int code = Math.Max(0, completed_bonus + atlas_pct);
        return Get(61) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)completed_bonus, (decimal)atlas_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeBestiaryBeastLife(int base_life, int is_red, int atlas_inc)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_life) * (is_red != 0 ? 350 : 200) / 100L * Math.Max(50, 100 + atlas_inc) / 100L));
        return Get(62) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_life, (decimal)is_red, (decimal)atlas_inc])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEssenceMonsterLife(int base_life, int essence_count)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_life) * (100 + Math.Clamp(essence_count, 1, 10) * 60) / 100L));
        return Get(63) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_life, (decimal)essence_count])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeStrongboxGuardPacks(int base_packs, int extra_packs)
    {
        int code = Math.Clamp(Math.Max(1, base_packs) + Math.Max(0, extra_packs), 1, 8);
        return Get(64) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_packs, (decimal)extra_packs])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeShrineEffectScaled(int base_val, int shrine_eff_pct)
    {
        int code = (int)((long)base_val * Math.Max(0, 100 + shrine_eff_pct) / 100L);
        return Get(65) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_val, (decimal)shrine_eff_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMercenaryRenownGain(int base_renown, int area_lvl)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_renown) * (100 + Math.Max(0, area_lvl - 68) * 4) / 100L));
        return Get(66) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_renown, (decimal)area_lvl])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMercenaryHireCost(int area_lvl, int rarity_tier, int discount_pct)
    {
        int code = Math.Max(50, (int)((long)(100 + Math.Max(1, area_lvl) * 25) * Math.Max(1, rarity_tier) * Math.Clamp(100 - discount_pct, 25, 150) / 100L));
        return Get(67) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)area_lvl, (decimal)rarity_tier, (decimal)discount_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeLabyrinthTrapDps(double max_life, double max_es, int pct_per_sec, int pdr_pct)
    {
        double code = (Math.Max(0d, max_life) + Math.Max(0d, max_es) * 0.6d) * Math.Max(0, pct_per_sec) / 100d * Math.Clamp(100 - pdr_pct, 10, 100) / 100d;
        return Get(68) is { } f ? Quantities.RunDouble(f, code, [(double)max_life, (double)max_es, (double)pct_per_sec, (double)pdr_pct]) : code;
    }

    public static int ComputeLabyrinthDarkshrineCount(int found, int max_shrines)
    {
        int code = Math.Clamp(found, 0, Math.Max(1, max_shrines));
        return Get(69) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)found, (decimal)max_shrines])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeCurrencyExchangeGoldFee(int units, int fee_per_unit)
    {
        int code = Math.Max(10, Math.Max(1, units) * Math.Max(1, fee_per_unit));
        return Get(70) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)units, (decimal)fee_per_unit])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeEldritchPackSize(int base_size, int pack_inc_pct)
    {
        int code = Math.Max(1, (int)((long)Math.Max(1, base_size) * Math.Max(50, 100 + pack_inc_pct) / 100L));
        return Get(71) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_size, (decimal)pack_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeMavenInvitationIiq(int base_iiq, int boss_count)
    {
        int code = Math.Max(0, base_iiq) + Math.Clamp(boss_count, 0, 10) * 5;
        return Get(72) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_iiq, (decimal)boss_count])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeUberBossDamageTakenMult(int less_pct)
    {
        double code = Math.Max(0.05d, (100d - Math.Clamp(less_pct, 0, 95)) / 100d);
        return Get(73) is { } f ? Quantities.RunDouble(f, code, [(double)less_pct]) : code;
    }

    public static int ComputeScarabEmptySlotBonus(int empty_slots, int per_slot_pct)
    {
        int code = Math.Clamp(empty_slots, 0, 5) * Math.Max(0, per_slot_pct);
        return Get(74) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)empty_slots, (decimal)per_slot_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeSulphiteVeinStackBonus(int veins_mined, int per_vein_pct, int max_stacks)
    {
        int code = Math.Clamp(veins_mined, 0, Math.Max(1, max_stacks)) * Math.Max(0, per_vein_pct);
        return Get(75) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)veins_mined, (decimal)per_vein_pct, (decimal)max_stacks])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeGuardianFragmentDrops(int base_drops, int dup_chance_pct, int roll)
    {
        int code = Math.Max(1, base_drops) + (roll < Math.Clamp(dup_chance_pct, 0, 100) ? 1 : 0);
        return Get(76) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_drops, (decimal)dup_chance_pct, (decimal)roll])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeAnarchyExileIiqPct(int base_iiq, int anarchy_inc_pct, int tormented)
    {
        int code = Math.Max(0, base_iiq) + Math.Max(0, anarchy_inc_pct) + (tormented != 0 ? 50 : 0);
        return Get(77) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_iiq, (decimal)anarchy_inc_pct, (decimal)tormented])), int.MinValue, int.MaxValue) : code;
    }

    public static int ComputeTormentSpiritSpeedPct(int base_pct, int atlas_inc_pct)
    {
        int code = Math.Max(10, base_pct + atlas_inc_pct);
        return Get(78) is { } f ? (int)Math.Clamp(decimal.Truncate(Quantities.Run(f, code, [(decimal)base_pct, (decimal)atlas_inc_pct])), int.MinValue, int.MaxValue) : code;
    }

    public static double ComputeDeepwaterPressureDps(double base_dps, int depth_tier)
    {
        double code = Math.Max(0d, base_dps) * (1d + Math.Clamp(depth_tier, 0, 20) * 0.15d);
        return Get(79) is { } f ? Quantities.RunDouble(f, code, [(double)base_dps, (double)depth_tier]) : code;
    }

}