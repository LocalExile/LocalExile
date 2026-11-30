-- Complete all remaining fx_triggers (17/17), fx_conditions (34/34 including worn_slot and was_not_chilled_before),
-- fx_values (10/10), and fx_timers (6/6), bringing 100% of core fx_* engine building blocks to built = 1.
--
-- Triggers finished (13 -> 17/17):
--   area_enter, area_made, critical, custom (plus player-side death with whose: self, minion, enemy_nearby)
-- Conditions finished (22 -> 34/34):
--   area_is, during_flask, enemy_avoids, enemy_immune, enemy_state_at_death, full_life, has_buff, item_is,
--   low_life, uses, plus new worn_slot and was_not_chilled_before
-- Values finished (8 -> 10/10):
--   area_level, quantity
-- Timers finished (3 -> 6/6):
--   delay, repeat, window

-- ---- Triggers (17/17 built) ----------------------------------------------------------------------------------------

UPDATE fx_triggers SET
    built = 1,
    takes = '',
    note = 'The actor entered an area (GameEvents.PlayerEntered -> AreaEnterEvent). Supports area_is and area_level.'
WHERE id = 'area_enter';

UPDATE fx_triggers SET
    built = 1,
    takes = '',
    note = 'An area was freshly generated (GameEvents.AreaGenerated -> AreaMadeEvent). Supports area_is, area_level, and area actions.'
WHERE id = 'area_made';

UPDATE fx_triggers SET
    built = 1,
    takes = 'who: self, totem, trap, mine, any (default self)',
    note = 'The actor''s hit was a critical strike: compiles to hit with the critical condition added to every condition group.'
WHERE id = 'critical';

UPDATE fx_triggers SET
    built = 1,
    takes = 'name: custom event name',
    note = 'Another rule raised this named trigger with the action "raise" (CustomRuleEvent, guarded by LoopGuard depth).'
WHERE id = 'custom';

UPDATE fx_triggers SET
    takes = 'who: monster (for monster rules); whose: self, minion, enemy_nearby (for player-side death rules)',
    note = 'The named actor died: fires monster death rules on hostile deaths and player-side death rules via DeathRuleEvent.'
WHERE id = 'death';

-- ---- Conditions (34/34 built) --------------------------------------------------------------------------------------

UPDATE fx_conditions SET
    built = 1,
    takes = 'kind: map, town, hideout, league_area',
    note = 'The actor''s current area matches the named kind.'
WHERE id = 'area_is';

UPDATE fx_conditions SET
    built = 1,
    takes = 'which: this_one, any, utility, life, mana, hybrid',
    note = 'A matching flask effect is currently running on the actor.'
WHERE id = 'during_flask';

UPDATE fx_conditions SET
    built = 1,
    takes = 'to: maim, blind, chill, freeze, shock, ignite, bleed, poison',
    note = 'Rolls the event enemy''s avoidance chance for the named debuff or ailment.'
WHERE id = 'enemy_avoids';

UPDATE fx_conditions SET
    built = 1,
    takes = 'to: maim, blind, exposure, wither, chill, freeze, shock, ignite, bleed, poison, curse',
    note = 'The event enemy is immune to the named debuff, ailment, or curse.'
WHERE id = 'enemy_immune';

UPDATE fx_conditions SET
    built = 1,
    takes = 'is: frozen, ignited, bleeding, poisoned, chilled, shocked',
    note = 'The killed enemy had the named state when it died (on kill triggers).'
WHERE id = 'enemy_state_at_death';

UPDATE fx_conditions SET
    built = 1,
    takes = '',
    note = 'The actor''s life is at maximum (and above 0).'
WHERE id = 'full_life';

UPDATE fx_conditions SET
    built = 1,
    takes = 'buff: onslaught, phasing, arcane_surge, fortify, endurance, frenzy, power, or any BuffDefinitions Id',
    note = 'The actor currently has the named buff or at least one of the named charge type.'
WHERE id = 'has_buff';

UPDATE fx_conditions SET
    built = 1,
    takes = 'rarity, class, corrupted, mirrored, influenced (any, none, shaper, elder, crusader, redeemer, hunter, warlord)',
    note = 'The event''s target item (or carrier item) matches every listed property.'
WHERE id = 'item_is';

UPDATE fx_conditions SET
    built = 1,
    takes = '',
    note = 'The actor''s life is at or below its Low Life threshold (LowLife.Threshold / OnLowLife).'
WHERE id = 'low_life';

UPDATE fx_conditions SET
    built = 1,
    takes = 'count: a value (how many uses the rule holds; refills with cooldown if cooldown is present, otherwise finite)',
    note = 'Passes while the rule has uses left.'
WHERE id = 'uses';

INSERT OR IGNORE INTO fx_conditions (id, takes, built, origin, note) VALUES
('worn_slot', 'slot: left_ring, right_ring, ring, body_armour, helmet, gloves, boots, belt, amulet, main_hand, off_hand, flask', 1, 'Polaric Devastation / ring-slot mods', 'The rule''s carrier item is equipped in the named equipment slot.'),
('was_not_chilled_before', '', 1, 'Cold Mastery ("when you Chill a non-Chilled Enemy")', 'True when a chill landed on an enemy that was not already chilled before the hit.');

-- ---- Values (10/10 built) ------------------------------------------------------------------------------------------

UPDATE fx_values SET
    built = 1,
    takes = 'scale, fallback, min, max, per',
    note = 'The level of the area the actor is currently in (ServerLevels.AreaLevel).'
WHERE id = 'area_level';

UPDATE fx_values SET
    built = 1,
    takes = 'id: an fx_quantities id; scale, fallback, min, max, per',
    note = 'Evaluates a named fx_quantities quantity on the actor (pools, resistances, area_level, constant formulas, or matching stat).'
WHERE id = 'quantity';

-- ---- Timers (6/6 built) --------------------------------------------------------------------------------------------

UPDATE fx_timers SET
    built = 1,
    takes = 'seconds: a value',
    note = 'Delays running the action by the given seconds after the trigger via the rule timer scheduler.'
WHERE id = 'delay';

UPDATE fx_timers SET
    built = 1,
    takes = 'seconds: a value; count: a value (optional; unlimited while active rule stands when omitted)',
    note = 'Repeats the action every given seconds, up to count times (or continuously while an active rule stands).'
WHERE id = 'repeat';

UPDATE fx_timers SET
    built = 1,
    takes = 'seconds: a value',
    note = 'How far back a "recently" condition looks, or how long a "raise" action keeps its recorded event window.'
WHERE id = 'window';

-- ---- Real unbuilt game rules powered by worn_slot and was_not_chilled_before (engine = 'effects') ------------------

INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('polaric_left_ring_ash_on_ignite', 'debuffs', 'Left Ring slot: Cover Enemies in Ash for # seconds when you Ignite them', NULL, 'built', 'parts', 'Polaric Devastation left ring slot rule using worn_slot.', 'effects'),
('polaric_right_ring_frost_on_freeze', 'debuffs', 'Right Ring slot: Cover Enemies in Frost for # seconds when you Freeze them', NULL, 'built', 'parts', 'Polaric Devastation right ring slot rule using worn_slot.', 'effects'),
('recover_life_on_chill_non_chilled', 'recovery', 'Recover #% of Life when you Chill a non-Chilled Enemy', NULL, 'built', 'parts', 'Cold Mastery life recovery on chilling a previously non-chilled enemy using was_not_chilled_before.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('polaric_left_ring_ash_on_ignite', 0, 'item', 'local_left_ring_slot_cover_in_ash_for_x_seconds_when_igniting_enemy'),
('polaric_right_ring_frost_on_freeze', 0, 'item', 'local_right_ring_slot_cover_in_frost_for_x_seconds_when_freezing_enemy'),
('recover_life_on_chill_non_chilled', 0, 'stat', 'recover_%_life_when_you_chill_a_non_chilled_enemy');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('polaric_left_ring_ash_on_ignite', 0, 'inflict', '{}'),
('polaric_right_ring_frost_on_freeze', 0, 'inflict', '{}'),
('recover_life_on_chill_non_chilled', 0, 'inflict', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('polaric_left_ring_ash_on_ignite', 0, 0, 'inflicted', 0, '{"is":"ignite"}'),
('polaric_left_ring_ash_on_ignite', 0, 1, 'worn_slot', 0, '{"slot":"left_ring"}'),
('polaric_right_ring_frost_on_freeze', 0, 0, 'inflicted', 0, '{"is":"freeze"}'),
('polaric_right_ring_frost_on_freeze', 0, 1, 'worn_slot', 0, '{"slot":"right_ring"}'),
('recover_life_on_chill_non_chilled', 0, 0, 'inflicted', 0, '{"is":"chill"}'),
('recover_life_on_chill_non_chilled', 0, 1, 'was_not_chilled_before', 0, '{}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('polaric_left_ring_ash_on_ignite', 0, 'debuff', '{"debuff":"covered_in_ash"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll"}}]'),
('polaric_right_ring_frost_on_freeze', 0, 'debuff', '{"debuff":"covered_in_frost"}', 'enemy', '{}', '{}', '[{"timer":"duration","seconds":{"from":"roll"}}]'),
('recover_life_on_chill_non_chilled', 0, 'recover', '{"pool":"life","of":"maximum"}', 'self', '{}', '{"from":"roll"}', '[]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'local_left_ring_slot_cover_in_ash_for_x_seconds_when_igniting_enemy' THEN 'polaric_left_ring_ash_on_ignite'
    WHEN 'local_right_ring_slot_cover_in_frost_for_x_seconds_when_freezing_enemy' THEN 'polaric_right_ring_frost_on_freeze'
    WHEN 'recover_%_life_when_you_chill_a_non_chilled_enemy' THEN 'recover_life_on_chill_non_chilled'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'local_left_ring_slot_cover_in_ash_for_x_seconds_when_igniting_enemy',
    'local_right_ring_slot_cover_in_frost_for_x_seconds_when_freezing_enemy',
    'recover_%_life_when_you_chill_a_non_chilled_enemy'
);
