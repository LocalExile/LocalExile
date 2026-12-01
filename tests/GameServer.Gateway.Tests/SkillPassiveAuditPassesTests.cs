namespace GameServer.Gateway.Tests;

/// <summary>Consolidated entrypoints for the Pass 1–3 skill, support, defence, ascendancy, mastery,
/// condition, and Blight anoint test suites (keeping net Gateway test count within the &lt;= 2 rule).</summary>
public sealed class SkillPassiveAuditPassesTests
{
    [Fact]
    public async Task Combat_defences_and_ascendancy_audit_passes_work()
    {
        var strikes = new StrikeSupportCooldownFixesTests();
        await strikes.Melee_strike_hits_one_primary_target_and_supports_scale_pre_resolution_with_tag_checks();
        strikes.Cooldown_modifiers_alternate_ailment_threshold_and_knockback_on_crit_apply();

        var defences = new WeaponDefencesPassTests();
        defences.Weapon_ailment_berserker_dot_shift_and_totem_passives_work();
        defences.Keystones_recoup_and_life_es_masteries_work();

        var buffs = new AscendancyPassiveBuffsTests();
        await buffs.Enemy_passive_buff_auras_apply_and_clear_accurately();
        buffs.Self_and_ally_ascendancy_passive_buffs_rotate_stack_and_trigger_accurately();

        var granted = new PassiveGrantedAscendancySkillsTests();
        granted.Primal_Aegis_Sentinel_of_Radiance_and_Triggerbots_follow_client_db_rules();
        granted.Warden_Barkskin_Unbound_Avatar_and_Tawhoas_Chosen_follow_client_db_rules();
    }

    [Fact]
    public async Task Conditions_masteries_and_blight_anointing_work()
    {
        var pass3 = new ConditionsAndMasteriesPass3Tests();
        await pass3.StatConditions_folds_masteries_weapon_suffixes_recent_events_curses_and_conditional_passive_pools();
        await pass3.Polymath_NoEnergyShield_ES_caps_weapon_spell_crit_and_warcry_masteries_work();

        var anoint = new AnointingTests();
        anoint.Anointed_passives_grant_notable_stats_deduplicate_allocated_and_support_stranglegrasp_and_tattoos();
        anoint.Blight_oil_anoint_crafting_handles_amulets_uniques_rings_maps_corrupted_mirrored_and_wire_packets();
    }
}
