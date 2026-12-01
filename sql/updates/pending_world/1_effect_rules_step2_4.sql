-- Step 2-4 effect rules: conditional/loss kill recovery, on-block recovery/buffs/debuffs,
-- remaining Onslaught/nearby-enemy kill buffs, hit debuffs, and Ceaseless Feast no-evasion hit charge.

INSERT INTO fx_rules (id, book, title, replaces, status, position)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 'charges',
        'Chance to gain a Frenzy Charge when you Hit an Enemy with no Evasion Rating',
        'frenzy_charge_on_hit_%_vs_no_evasion_rating', 'built',
        (SELECT position + 1 FROM fx_rules WHERE id = 'endurance_charge_on_hit_%_vs_no_armour'));

INSERT INTO fx_rule_sources (rule, kind, key)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 'stat', 'frenzy_charge_on_hit_%_vs_no_evasion_rating');

INSERT INTO fx_rule_when (rule, ord, trigger, args)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 0, 'hit', '{}');

INSERT INTO fx_rule_if (rule, ord, condition, args) VALUES
('frenzy_charge_on_hit_%_vs_no_evasion_rating', 0, 'chance', '{"percent":{"from":"roll"}}'),
('frenzy_charge_on_hit_%_vs_no_evasion_rating', 1, 'enemy_no_evasion', '{}');

INSERT INTO fx_rule_do (rule, ord, action, args)
VALUES ('frenzy_charge_on_hit_%_vs_no_evasion_rating', 0, 'charge', '{"charge":"frenzy"}');

-- Conditional recovery and pool losses on kill (Step 2; elemental ailment kill recovery lives in 2026_12_01_104242).
INSERT INTO fx_rules (id, book, title, replaces, status) VALUES
('percent_life_on_kill_poisoned', 'recovery', 'Recover % Maximum Life on Killing a Poisoned Enemy', 'recover_%_maximum_life_on_killing_poisoned_enemy', 'built'),
('permyriad_life_on_kill_per_poison', 'recovery', 'Recover Life per Poison on Enemy on Kill', 'recover_permyriad_maximum_life_per_poison_on_enemy_on_kill', 'built'),
('percent_life_on_kill_cursed', 'recovery', 'Recover % Maximum Life on Killing a Cursed Enemy', 'recover_%_maximum_life_on_killing_cursed_enemy', 'built'),
('percent_es_on_kill_cursed', 'recovery', 'Recover % Maximum Energy Shield on Killing a Cursed Enemy', 'recover_%_maximum_energy_shield_on_killing_cursed_enemy', 'built'),
('percent_life_on_kill_per_wither', 'recovery', 'Gain % Life on Kill per Wither Stack on Slain Enemy', 'life_gained_on_kill_per_wither_stack_on_slain_enemy_%', 'built'),
('percent_life_lost_on_kill', 'recovery', 'Lose % Maximum Life on Kill', 'maximum_life_%_lost_on_kill', 'built'),
('percent_es_lost_on_kill', 'recovery', 'Lose % Maximum Energy Shield on Kill', 'maximum_energy_shield_%_lost_on_kill', 'built');

INSERT INTO fx_rule_sources (rule, kind, key)
SELECT id, 'stat', replaces FROM fx_rules WHERE id IN (
    'percent_life_on_kill_poisoned', 'permyriad_life_on_kill_per_poison', 'percent_life_on_kill_cursed',
    'percent_es_on_kill_cursed', 'percent_life_on_kill_per_wither', 'percent_life_lost_on_kill', 'percent_es_lost_on_kill'
);

INSERT INTO fx_rule_when (rule, trigger) VALUES
('percent_life_on_kill_poisoned', 'kill'),
('permyriad_life_on_kill_per_poison', 'kill'),
('percent_life_on_kill_cursed', 'kill'),
('percent_es_on_kill_cursed', 'kill'),
('percent_life_on_kill_per_wither', 'kill'),
('percent_life_lost_on_kill', 'kill'),
('percent_es_lost_on_kill', 'kill');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('percent_life_on_kill_poisoned', 0, 0, 'enemy_poisoned_at_death', 0, '{}'),
('percent_life_on_kill_cursed', 0, 0, 'enemy_cursed_at_death', 0, '{}'),
('percent_es_on_kill_cursed', 0, 0, 'enemy_cursed_at_death', 0, '{}');

INSERT INTO fx_rule_do (rule, action, args, target, value) VALUES
('percent_life_on_kill_poisoned', 'recover', '{"pool":"life","of":"maximum"}', 'self', '{"from":"roll"}'),
('permyriad_life_on_kill_per_poison', 'recover', '{"pool":"life","of":"maximum"}', 'self', '{"from":"roll","per":"poison","scale":0.01}'),
('percent_life_on_kill_cursed', 'recover', '{"pool":"life","of":"maximum"}', 'self', '{"from":"roll"}'),
('percent_es_on_kill_cursed', 'recover', '{"pool":"energy shield","of":"maximum"}', 'self', '{"from":"roll"}'),
('percent_life_on_kill_per_wither', 'recover', '{"pool":"life","of":"maximum"}', 'self', '{"from":"roll","per":"wither"}'),
('percent_life_lost_on_kill', 'remove', '{"pool":"life","of":"maximum"}', 'self', '{"from":"roll"}'),
('percent_es_lost_on_kill', 'remove', '{"pool":"energy shield","of":"maximum"}', 'self', '{"from":"roll"}');

-- On-block recovery, recharge, ward restore, and mastery buffs/debuffs (Step 2).
INSERT INTO fx_rules (id, book, title, replaces, status) VALUES
('percent_life_on_block', 'recovery', 'Recover % of Maximum Life on Block', 'recover_%_of_maximum_life_on_block', 'built'),
('percent_mana_on_block', 'recovery', 'Recover % of Maximum Mana on Block', 'mana_%_gained_on_block', 'built'),
('percent_es_on_block', 'recovery', 'Recover % of Maximum Energy Shield on Block', 'energy_shield_%_gained_on_block', 'built'),
('percent_armour_es_on_block', 'recovery', 'Recover Energy Shield equal to % of Armour on Block', 'energy_shield_%_of_armour_rating_gained_on_block', 'built'),
('staff_attack_block_life', 'recovery', 'Recover % Life when you Block Attack Damage while wielding a Staff', 'recover_%_life_when_you_block_attack_damage_while_wielding_a_staff', 'built'),
('staff_spell_block_es', 'recovery', 'Recover % Energy Shield when you Block Spell Damage while wielding a Staff', 'recover_%_energy_shield_when_you_block_spell_damage_while_wielding_a_staff', 'built'),
('es_recharge_on_block', 'recovery', 'Energy Shield Recharge starts on Block', 'energy_shield_recharges_on_block_%', 'built'),
('restore_ward_on_block', 'recovery', 'Restore Broken Ward on Block', 'restore_ward_on_block_%', 'built'),
('unholy_might_on_block', 'masteries', 'Chance to gain Unholy Might on Block', 'chance_to_gain_unholy_might_on_block_%', 'built'),
('elusive_on_block_dual_wield', 'masteries', 'Chance to gain Elusive when you Block while Dual Wielding', 'chance_to_gain_elusive_when_you_block_while_dual_wielding_%', 'built'),
('intimidate_on_block_shield', 'masteries', 'Intimidate Enemies for 4 seconds on Block while holding a Shield', 'intimidate_enemies_for_4_seconds_on_block_while_holding_a_shield', 'built');

INSERT INTO fx_rule_sources (rule, kind, key)
SELECT id, 'stat', replaces FROM fx_rules WHERE id IN (
    'percent_life_on_block', 'percent_mana_on_block', 'percent_es_on_block', 'percent_armour_es_on_block',
    'staff_attack_block_life', 'staff_spell_block_es', 'es_recharge_on_block', 'restore_ward_on_block',
    'unholy_might_on_block', 'elusive_on_block_dual_wield', 'intimidate_on_block_shield'
);

INSERT INTO fx_rule_when (rule, trigger) VALUES
('percent_life_on_block', 'block'),
('percent_mana_on_block', 'block'),
('percent_es_on_block', 'block'),
('percent_armour_es_on_block', 'block'),
('staff_attack_block_life', 'block'),
('staff_spell_block_es', 'block'),
('es_recharge_on_block', 'block'),
('restore_ward_on_block', 'block'),
('unholy_might_on_block', 'block'),
('elusive_on_block_dual_wield', 'block'),
('intimidate_on_block_shield', 'block');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('staff_attack_block_life', 0, 0, 'skill_type', 0, '{"is":"attack"}'),
('staff_attack_block_life', 0, 1, 'equipment', 0, '{"is":"staff"}'),
('staff_spell_block_es', 0, 0, 'skill_type', 0, '{"is":"spell"}'),
('staff_spell_block_es', 0, 1, 'equipment', 0, '{"is":"staff"}'),
('es_recharge_on_block', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('restore_ward_on_block', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('unholy_might_on_block', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('elusive_on_block_dual_wield', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('elusive_on_block_dual_wield', 0, 1, 'equipment', 0, '{"is":"dual_wielding"}'),
('intimidate_on_block_shield', 0, 0, 'equipment', 0, '{"is":"holding_shield"}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('percent_life_on_block', 0, 'recover', '{"pool":"life","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]'),
('percent_mana_on_block', 0, 'recover', '{"pool":"mana","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]'),
('percent_es_on_block', 0, 'recover', '{"pool":"energy shield","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]'),
('percent_armour_es_on_block', 0, 'recover', '{"pool":"energy shield","of":"armour"}', 'self', '{}', '{"from":"roll"}', '[]'),
('staff_attack_block_life', 0, 'recover', '{"pool":"life","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]'),
('staff_spell_block_es', 0, 'recover', '{"pool":"energy shield","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]'),
('es_recharge_on_block', 0, 'recover', '{"pool":"energy shield","does":"start_recharge"}', 'self', '{}', '{}', '[]'),
('restore_ward_on_block', 0, 'recover', '{"pool":"ward","does":"restore"}', 'self', '{}', '{}', '[]'),
('unholy_might_on_block', 0, 'buff', '{"buff":"unholy_might"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":{"from":"stat","stat":"chance_to_gain_unholy_might_on_block_ms","scale":0.001,"fallback":4}}]'),
('elusive_on_block_dual_wield', 0, 'buff', '{"buff":"elusive"}', 'self', '{}', '{}', '[]'),
('intimidate_on_block_shield', 0, 'debuff', '{"debuff":"intimidate"}', 'attacker', '{}', '{}', '[{"timer":"duration","seconds":{"fixed":4}}]');

-- Remaining Onslaught & nearby-enemy kill buffs, plus hit debuff rules (Step 2).
INSERT INTO fx_rules (id, book, title, replaces, status) VALUES
('onslaught_on_hit_duration', 'items', 'Gain Onslaught for X seconds on Hit', 'gain_onslaught_on_hit_duration_ms', 'built'),
('onslaught_on_taunted_kill', 'items', 'Gain Onslaught for X seconds on Killing a Taunted Enemy', 'onslaught_buff_duration_on_killing_taunted_enemy_ms', 'built'),
('nearby_enemies_onslaught_on_kill', 'items', 'Chance to grant nearby Enemies Onslaught on Kill', 'chance_to_grant_nearby_enemies_onslaught_on_kill_%', 'built'),
('nearby_enemies_chaotic_might_on_kill', 'items', 'Chance to grant nearby Enemies Unholy Might on Kill', 'chance_to_grant_nearby_enemies_old_unholy_might_on_kill_%', 'built'),
('polaric_ash_on_ignite', 'items', 'Cover Enemies in Ash when you Ignite them', 'cover_in_ash_for_x_seconds_when_igniting_enemy', 'built'),
('polaric_frost_on_freeze', 'items', 'Cover Enemies in Frost when you Freeze them', 'cover_in_frost_for_x_seconds_when_freezing_enemy', 'built');

INSERT INTO fx_rule_sources (rule, kind, key)
SELECT id, 'stat', replaces FROM fx_rules WHERE id IN (
    'onslaught_on_hit_duration', 'onslaught_on_taunted_kill', 'nearby_enemies_onslaught_on_kill',
    'nearby_enemies_chaotic_might_on_kill', 'polaric_ash_on_ignite', 'polaric_frost_on_freeze'
);

INSERT INTO fx_rule_when (rule, trigger) VALUES
('onslaught_on_hit_duration', 'hit'),
('onslaught_on_taunted_kill', 'kill'),
('nearby_enemies_onslaught_on_kill', 'kill'),
('nearby_enemies_chaotic_might_on_kill', 'kill'),
('polaric_ash_on_ignite', 'hit'),
('polaric_frost_on_freeze', 'hit');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('onslaught_on_taunted_kill', 0, 0, 'enemy_taunted', 0, '{}'),
('nearby_enemies_onslaught_on_kill', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('nearby_enemies_chaotic_might_on_kill', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('polaric_ash_on_ignite', 0, 0, 'inflicted_ignite', 0, '{}'),
('polaric_frost_on_freeze', 0, 0, 'inflicted_freeze', 0, '{}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('onslaught_on_hit_duration', 0, 'buff', '{"buff":"onslaught"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll","scale":0.001}}]'),
('onslaught_on_taunted_kill', 0, 'buff', '{"buff":"onslaught"}', 'self', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll","scale":0.001}}]'),
('nearby_enemies_onslaught_on_kill', 0, 'buff', '{"buff":"onslaught"}', 'nearby_enemies', '{}', '{}', '[{"timer":"duration","seconds":{"fixed":4}}]'),
('nearby_enemies_chaotic_might_on_kill', 0, 'buff', '{"buff":"chaotic_might"}', 'nearby_enemies', '{}', '{}', '[{"timer":"duration","seconds":{"fixed":4}}]'),
('polaric_ash_on_ignite', 0, 'debuff', '{"debuff":"ash"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll"}}]'),
('polaric_frost_on_freeze', 0, 'debuff', '{"debuff":"frost"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll"}}]');
