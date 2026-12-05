namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class SkillExecutionRegressionTests
{
    public enum SkillCase { TotemAndSummon, ItemTriggersAndVaal, MovementAndDebuffs, AffixesAndMirages }
    public enum CombatCase { SpellReplayAndContacts, ResourcesAndStatuses, MonsterEffects, CursesAndCorpses }

    [Theory]
    [InlineData(SkillCase.TotemAndSummon)]
    [InlineData(SkillCase.ItemTriggersAndVaal)]
    [InlineData(SkillCase.MovementAndDebuffs)]
    [InlineData(SkillCase.AffixesAndMirages)]
    public Task Skill_sources_admit_and_execute_their_effects(SkillCase scenario) => scenario switch
    {
        SkillCase.TotemAndSummon => Batch28TriggersTotemsAndSkillsTests.Batch28_earthbreaker_abberath_item_totem_scaling_and_mixed_golem_cap_work(),
        SkillCase.ItemTriggersAndVaal => Batch28TriggersTotemsAndSkillsTests.Batch28_molten_burst_vaal_flameblast_vaal_blight_and_channelled_totems_work(),
        SkillCase.MovementAndDebuffs => Batch29SkillsAndProxiesTests.Atomic_frostblink_gate_phase_run_timing_per_source_debuffs_ground_loot_and_placeholder_gem_filtering(),
        SkillCase.AffixesAndMirages => Batch29SkillsAndProxiesTests.Focus_affixes_volatile_dead_and_stormbind_totems_and_vaal_ice_shot_mirages(),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    [Theory]
    [InlineData(CombatCase.SpellReplayAndContacts)]
    [InlineData(CombatCase.ResourcesAndStatuses)]
    [InlineData(CombatCase.MonsterEffects)]
    [InlineData(CombatCase.CursesAndCorpses)]
    public async Task Combat_effects_follow_their_source_and_target_state(CombatCase scenario)
    {
        switch (scenario)
        {
            case CombatCase.SpellReplayAndContacts:
                await Batch30SuspendLeechAndSkillsTests.Suspend_in_time_flame_dash_segment_hexblast_priority_and_spell_cascade_waves();
                break;
            case CombatCase.ResourcesAndStatuses:
                Batch30SuspendLeechAndSkillsTests.Triumvirate_roll_pool_leech_display_floor_alchemists_mark_area_reset_and_shocked_kill_support();
                break;
            case CombatCase.MonsterEffects:
                Batch31MercenaryDeliriumAndParityTests.Affliction_split_demons_and_geometry_trigger_child_subskills_resolve_from_client_tables();
                break;
            case CombatCase.CursesAndCorpses:
                await Batch31MercenaryDeliriumAndParityTests.Cursed_ground_impending_doom_and_bodyswap_corpse_explosion_parity();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }
}
