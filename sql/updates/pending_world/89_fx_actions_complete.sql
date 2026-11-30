-- Complete all 19 fx_actions (19/19 built), add "buff" inside stat bundles, expand "remove", and add "counter" value.
--
-- Remaining actions finished here:
--   count       adds, sets, or resets a named actor counter (readable via counter:<name> or {"from":"counter","name":...})
--   summon      summons friendly minion(s) at self, enemy, or ground point(s), enforcing an optional limit
--   drop        creates and drops item(s) on walkable ground at self, enemy, or ground point(s)
--   projectile  fires projectile(s) in aim, fan, or nova pattern with optional damage along each ray
--   item        modifies item_self or item_target (sockets, quality, corrupt, rarity, mods, use_up)
--   area        modifies the target area (add_stat / change_drops, add_patches, add_packs)
-- Upgraded actions:
--   remove      now removes ailments, curses/hexes, charges, and buffs (timed or core) on allies, minions, or enemies
--   grant       bundles now accept "buff" (named buffs such as onslaught/unholy_might/adrenaline/tailwind, or any
--               BuffDefinitions Id with "values")

UPDATE fx_actions SET
    built = 1,
    takes = 'name, change: add (default), set, reset; max (value); value: delta/new value; duration timer (optional)',
    note = 'Changes a named counter on the target actor (player or monster), readable via counter:<name> / enemy_counter:<name> or {"from":"counter","name":...}.'
WHERE id = 'count';

UPDATE fx_actions SET
    built = 1,
    takes = 'which: MonsterVarieties Id or name; count (value); limit (value); duration timer (optional)',
    note = 'Summons friendly minion(s) for the actor at self, enemy, or resolved ground point(s), retiring oldest matching minions when over limit.'
WHERE id = 'summon';

UPDATE fx_actions SET
    built = 1,
    takes = 'what: BaseItemTypes Name or Id; count (value); stack (value)',
    note = 'Creates and drops item(s) on walkable ground at self, enemy, or resolved ground point(s).'
WHERE id = 'drop';

UPDATE fx_actions SET
    built = 1,
    takes = 'which; pattern: aim, fan, nova; count (value); spread (degrees value); speed (value); range (value); damage_type; damage (value)',
    note = 'Fires projectile(s) from the actor in aim, fan, or nova pattern and resolves hits along each ray when damage > 0.'
WHERE id = 'projectile';

UPDATE fx_actions SET
    built = 1,
    takes = 'what: set_sockets, set_quality, add_quality, corrupt, set_rarity, add_mod, remove_mod, clear_mods, reroll_mods, use_up; param/mod/rarity; value',
    note = 'Modifies item_self or item_target cleanly (respecting corrupted and unscalable guards).'
WHERE id = 'item';

UPDATE fx_actions SET
    built = 1,
    takes = 'what: add_stat, change_drops, add_patches, add_packs; stat/kind/variety/param; count/value; radius (value); duration timer',
    note = 'Modifies the target area: adds area-level drop/pack stats, scatters walkable ground patches, or spawns monster packs.'
WHERE id = 'area';

UPDATE fx_actions SET
    takes = 'what: bleeding, poison, chill_freeze, ignite, shock, corrupted_blood, elemental, ailments, curses, hexes, charges, endurance_charges, frenzy_charges, power_charges, buff, onslaught, phasing, arcane_surge, fortify; buff (optional BuffDefinitions Id); value: protection seconds',
    note = 'Removes ailments, curses/hexes, charges, or buffs from players, minions, or enemies.'
WHERE id = 'remove';

UPDATE fx_actions SET
    takes = takes || ' A bundle may also take buff: a named buff (onslaught, unholy_might, adrenaline, tailwind) or a BuffDefinitions Id with values.',
    note = note || ' Supports buffs inside bundles.'
WHERE id = 'grant' AND takes NOT LIKE '%buff:%';

UPDATE fx_values SET
    built = 1,
    note = 'A number stored on the actor under the name by the action "count" ({"from":"counter","name":...} or counter:<name>).'
WHERE id = 'counter';

-- Real game rules powered by buffs-in-bundles and expanded remove (engine = 'effects').
INSERT INTO fx_rules (id, book, title, replaces, status, origin, note, engine) VALUES
('nearby_allies_have_onslaught', 'nearby', 'Nearby Allies have Onslaught', NULL, 'built', 'parts', 'Standing grant of the onslaught buff bundle to nearby allies (excluding self).', 'effects'),
('nearby_enemies_onslaught_on_kill', 'nearby', '#% chance to grant Nearby Enemies Onslaught on Kill', NULL, 'built', 'parts', 'Timed grant of the onslaught buff bundle to nearby enemies on kill.', 'effects'),
('nearby_enemies_unholy_might_on_kill', 'nearby', '#% chance to grant Nearby Enemies Unholy Might on Kill', NULL, 'built', 'parts', 'Timed grant of the unholy_might buff bundle to nearby enemies on kill.', 'effects'),
('flask_remove_curses_on_use', 'flasks', 'Removes Curses on use', NULL, 'built', 'parts', 'Flask-use rule removing active curses from the character.', 'effects');

INSERT INTO fx_rule_sources (rule, ord, kind, key) VALUES
('nearby_allies_have_onslaught', 0, 'stat', 'nearby_allies_have_onslaught'),
('nearby_enemies_onslaught_on_kill', 0, 'stat', 'chance_to_grant_nearby_enemies_onslaught_on_kill_%'),
('nearby_enemies_unholy_might_on_kill', 0, 'stat', 'chance_to_grant_nearby_enemies_unholy_might_on_kill_%'),
('flask_remove_curses_on_use', 0, 'item', 'local_flask_remove_curses_on_use');

INSERT INTO fx_rule_when (rule, ord, trigger, args) VALUES
('nearby_allies_have_onslaught', 0, 'active', '{}'),
('nearby_enemies_onslaught_on_kill', 0, 'kill', '{}'),
('nearby_enemies_unholy_might_on_kill', 0, 'kill', '{}'),
('flask_remove_curses_on_use', 0, 'flask_use', '{}');

INSERT INTO fx_rule_if (rule, grp, ord, condition, negate, args) VALUES
('nearby_enemies_onslaught_on_kill', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}'),
('nearby_enemies_unholy_might_on_kill', 0, 0, 'chance', 0, '{"percent":{"from":"roll"}}');

INSERT INTO fx_rule_do (rule, ord, action, args, target, target_args, value, timers) VALUES
('nearby_allies_have_onslaught', 0, 'grant', '{"bundle":{"buff":"onslaught"}}', 'allies_near', '{"radius":60,"exclude_self":true}', '{}', '[{"timer":"source"}]'),
('nearby_enemies_onslaught_on_kill', 0, 'grant', '{"bundle":{"buff":"onslaught"}}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"duration","seconds":4}]'),
('nearby_enemies_unholy_might_on_kill', 0, 'grant', '{"bundle":{"buff":"unholy_might"}}', 'enemies_near', '{"radius":60}', '{}', '[{"timer":"duration","seconds":4}]'),
('flask_remove_curses_on_use', 0, 'remove', '{"what":"curses"}', 'self', '{}', '{}', '[]');

UPDATE fx_stats SET handled = 'rule', ref = CASE stat
    WHEN 'nearby_allies_have_onslaught' THEN 'nearby_allies_have_onslaught'
    WHEN 'chance_to_grant_nearby_enemies_onslaught_on_kill_%' THEN 'nearby_enemies_onslaught_on_kill'
    WHEN 'chance_to_grant_nearby_enemies_unholy_might_on_kill_%' THEN 'nearby_enemies_unholy_might_on_kill'
    WHEN 'local_flask_remove_curses_on_use' THEN 'flask_remove_curses_on_use'
    END, why = NULL, fit = NULL
WHERE stat IN (
    'nearby_allies_have_onslaught',
    'chance_to_grant_nearby_enemies_onslaught_on_kill_%',
    'chance_to_grant_nearby_enemies_unholy_might_on_kill_%',
    'local_flask_remove_curses_on_use'
);
