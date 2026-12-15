-- Audited supporting fx table additions (origin/effect-rules-tables vs upstream/main):
-- - fx_aliases: unaffected_by_damaging_ailments expands cleanly to ignite/bleed/poison immunities.
-- - fx_skill_stats: canonicalised skill IDs (frost_bolt_nova -> vortex, lancing_steel -> lancing_steel_new)
--   with live or newly wired C# consumers for every included row and zero local/double-counted rows.
INSERT OR IGNORE INTO fx_aliases (stat, ord, counts_as, scale, enabled, checked, note) VALUES
    ('unaffected_by_damaging_ailments', 0, 'unaffected_by_ignite', 1, 1, 1, 'Covers ignite immunity; C# uses != 0 check (zero double-counting).'),
    ('unaffected_by_damaging_ailments', 1, 'base_unaffected_by_bleeding', 1, 1, 1, NULL),
    ('unaffected_by_damaging_ailments', 2, 'base_unaffected_by_poison', 1, 1, 1, NULL);

INSERT OR IGNORE INTO fx_skill_stats (stat, ord, skill, gives, scale, enabled, checked, note) VALUES
    ('arcanist_brand_unnerve_on_hit', 0, 'arcanist_brand', 'arcanist_brand_unnerve_on_hit', 1, 1, 1, 'Arcanist Brand sets UnnerveOnHit on triggered spell payloads.'),
    ('blade_vortex_critical_strike_multiplier_+_per_blade', 0, 'blade_vortex', 'critical_strike_multiplier_+_per_blade', 1, 1, 1, 'ActiveSkills.Output_StatKeys; BladeVortex scales per live blade.'),
    ('bladestorm_sandstorm_movement_speed_+%', 0, 'bladestorm', 'bladestorm_sandstorm_movement_speed_+%', 1, 1, 1, 'Bladestorm scales sandstorm wander pace.'),
    ('frost_bolt_nova_duration_+%', 0, 'vortex', 'skill_effect_duration_+%', 1, 1, 1, 'Canonicalised from frost_bolt to vortex; consumed by ColdDamageGround.'),
    ('frost_bolt_nova_radius_+%', 0, 'vortex', 'base_skill_area_of_effect_+%', 1, 1, 1, 'Canonicalised from frost_bolt to vortex; consumed by ColdDamageGround.'),
    ('incinerate_damage_+%_per_stage', 0, 'incinerate', 'incinerate_damage_+%_per_stage', 1, 1, 1, 'Incinerate adds stage * value as extraDamageIncreased on hits.'),
    ('lancing_steel_primary_proj_pierce_num', 0, 'lancing_steel_new', 'primary_projectile_base_targets_to_pierce_+', 1, 1, 1, 'Canonicalised to lancing_steel_new; GatewayProjectileSkillProfiles applies to primary.'),
    ('rallying_cry_buff_effect_1%_per_3_stat_value', 0, 'rallying_cry', 'skill_buff_effect_1%_per_3_stat_value', 1, 1, 1, 'ActiveSkills.Output_StatKeys; Charges scales warcry buff effect / 3.'),
    ('rallying_cry_buff_effect_1%_per_5_stat_value', 0, 'rallying_cry', 'skill_buff_effect_1%_per_5_stat_value', 1, 1, 1, 'ActiveSkills.Output_StatKeys; Charges scales warcry buff effect / 5.'),
    ('righteous_fire_spell_damage_+%', 0, 'righteous_fire', 'righteous_fire_spell_damage_+%', 1, 1, 1, 'RighteousFireState/VaalRF grant spell_damage_+%; dedicated key avoids leaking support spell_damage_+%.'),
    ('rune_blast_teleports_to_detonated_rune_with_100_ms_cooldown', 0, 'rune_blast', 'rune_blast_teleports_to_detonated_rune_with_100_ms_cooldown', 1, 1, 1, 'Stormbind Rune Blast teleports with 0.5s cooldown (stat_descriptions.txt).'),
    ('rune_blast_teleports_to_detonated_rune_with_150_ms_cooldown', 0, 'rune_blast', 'rune_blast_teleports_to_detonated_rune_with_150_ms_cooldown', 1, 1, 1, 'Stormbind Rune Blast teleports with 1.5s cooldown (stat_descriptions.txt).'),
    ('shattering_steel_fortify_on_hit_close_range', 0, 'shattering_steel', 'fortify_on_hit_close_range', 1, 1, 1, 'ActiveSkills.Output_StatKeys; Projectiles grants Fortify on close-range hit.'),
    ('shock_nova_ring_damage_+%', 0, 'shock_nova', 'shock_nova_ring_damage_+%', 1, 1, 1, 'ShockNova applies ring damage increase only on outer ring pulse.'),
    ('smite_chance_for_lighting_to_strike_extra_target_%', 0, 'smite', 'smite_chance_for_lighting_to_strike_extra_target_%', 1, 1, 1, 'Smite rolls extra lightning target count.'),
    ('soulrend_applies_hinder_movement_speed_+%', 0, 'soulrend', 'soulrend_applies_hinder_movement_speed_+%', 1, 1, 1, 'Soulrend applies variable-slow Hinder via WitherHinders.'),
    ('steelskin_damage_limit_+%', 0, 'steelskin', 'steelskin_damage_limit_+%', 1, 1, 1, 'TriggeredGuards scales QuickGuard absorb limit.'),
    ('summon_skeletons_additional_warrior_skeleton_%_chance', 0, 'summon_skeletons', 'summon_skeletons_additional_warrior_skeleton_%_chance', 1, 1, 1, 'Summons rolls additional skeleton spawn chance.'),
    ('summon_skeletons_additional_warrior_skeleton_one_twentieth_chance', 0, 'summon_skeletons', 'summon_skeletons_additional_warrior_skeleton_one_twentieth_chance', 1, 1, 1, 'Summons converts 1/20th increments (20% per point) to extra skeleton rolls.'),
    ('summon_skitterbots_area_of_effect_+%', 0, 'summon_skitterbots', 'base_skill_area_of_effect_+%', 1, 1, 1, 'ReservationMinions SkitterAuraRadius reads base_skill_area_of_effect_+%.'),
    ('vortex_area_of_effect_+%_when_cast_on_frostbolt', 0, 'vortex', 'vortex_area_of_effect_+%_when_cast_on_frostbolt', 1, 1, 1, 'ColdDamageGround scales hit and DoT radius when detonating Frostbolt.');
