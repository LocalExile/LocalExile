-- Unified single-engine schema & vocabulary for fx rules, modifiers, quantities, skills, and stats ledger.
-- Drop main's fx_stats view before rebuilding fx_rule_sources (the view depends on fx_rule_sources).
DROP VIEW IF EXISTS fx_stats;

-- Widen fx_rule_sources to all 9 source kinds used by compiled fx rules.
CREATE TABLE fx_rule_sources_wide (
    rule TEXT NOT NULL REFERENCES fx_rules(id) ON DELETE CASCADE,
    ord INTEGER NOT NULL DEFAULT 0,
    kind TEXT NOT NULL CHECK (kind IN ('stat', 'item', 'currency', 'area', 'buff', 'skill', 'always', 'passive', 'monster')),
    key TEXT NOT NULL DEFAULT '',
    PRIMARY KEY (rule, ord)
) STRICT;

INSERT INTO fx_rule_sources_wide (rule, ord, kind, key)
SELECT rule, ord, kind, key FROM fx_rule_sources;

DROP TABLE fx_rule_sources;

ALTER TABLE fx_rule_sources_wide RENAME TO fx_rule_sources;

CREATE INDEX fx_rule_sources_key ON fx_rule_sources (kind, key);

-- Create the full game-wide stats coverage ledger table in place of the old view.
CREATE TABLE fx_stats (
    stat TEXT PRIMARY KEY,
    kind TEXT NOT NULL,
    handled TEXT NOT NULL CHECK (handled IN ('modifier', 'rule', 'item', 'code', 'display', 'deferred', 'none')),
    ref TEXT,
    code TEXT,
    mods INTEGER NOT NULL DEFAULT 0,
    text TEXT,
    why TEXT,
    fit TEXT,
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked IN (0, 1)),
    unscalable INTEGER NOT NULL DEFAULT 0 CHECK (unscalable IN (0, 1))
) STRICT;

CREATE INDEX fx_stats_handled ON fx_stats (handled);

CREATE TABLE fx_triggers (
    id TEXT PRIMARY KEY,
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
) STRICT;

CREATE TABLE fx_conditions (
    id TEXT PRIMARY KEY,
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
) STRICT;

CREATE TABLE fx_actions (
    id TEXT PRIMARY KEY,
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
) STRICT;

CREATE TABLE fx_targets (
    id TEXT PRIMARY KEY,
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
) STRICT;

CREATE TABLE fx_values (
    id TEXT PRIMARY KEY,
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
) STRICT;

CREATE TABLE fx_timers (
    id TEXT PRIMARY KEY,
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
) STRICT;

CREATE TABLE fx_givers (
    id TEXT PRIMARY KEY,
    key_is TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT NOT NULL DEFAULT '',
    note TEXT
) STRICT;

CREATE TABLE fx_limits (
    id TEXT PRIMARY KEY,
    action TEXT NOT NULL,
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
) STRICT;

CREATE TABLE fx_modifiers (
    stat TEXT NOT NULL,
    ord INTEGER NOT NULL DEFAULT 0,
    quantity TEXT NOT NULL,
    how TEXT NOT NULL CHECK (how IN ('flat', 'increased', 'more', 'override', 'minimum', 'maximum', 'flag')),
    scale REAL NOT NULL DEFAULT 1,
    conditions TEXT NOT NULL DEFAULT '[]',
    target TEXT NOT NULL DEFAULT 'self',
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked IN (0, 1)),
    note TEXT, counts_as TEXT, per TEXT,
    PRIMARY KEY (stat, ord)
) STRICT;

CREATE TABLE fx_skill_stats (
    stat TEXT NOT NULL,
    ord INTEGER NOT NULL DEFAULT 0,
    skill TEXT NOT NULL,
    gives TEXT NOT NULL,
    scale REAL NOT NULL DEFAULT 1,
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked IN (0, 1)),
    note TEXT,
    PRIMARY KEY (stat, ord)
) STRICT;

CREATE TABLE fx_lines (
    mod TEXT PRIMARY KEY,
    unscalable INTEGER NOT NULL DEFAULT 0 CHECK (unscalable IN (0, 1)),
    note TEXT
) STRICT;

CREATE TABLE fx_item_local (
  stat      TEXT NOT NULL,
  ord       INTEGER NOT NULL DEFAULT 0,
  slot      TEXT NOT NULL DEFAULT 'any',
  counts_as TEXT NOT NULL,
  scale     REAL NOT NULL DEFAULT 1,
  enabled   INTEGER NOT NULL DEFAULT 1,
  checked   INTEGER NOT NULL DEFAULT 0,
  note      TEXT,
  PRIMARY KEY (stat, ord)
);

CREATE TABLE fx_per_attribute (
    stat TEXT NOT NULL,
    ord INTEGER NOT NULL DEFAULT 0,
    counts_as TEXT NOT NULL,
    attribute TEXT NOT NULL CHECK (attribute IN ('strength', 'dexterity', 'intelligence')),
    every INTEGER NOT NULL CHECK (every > 0),
    scale REAL NOT NULL DEFAULT 1,
    enabled INTEGER NOT NULL DEFAULT 1,
    checked INTEGER NOT NULL DEFAULT 0,
    note TEXT,
    PRIMARY KEY (stat, ord)
) STRICT;

CREATE TABLE fx_aliases (
    stat TEXT NOT NULL,
    ord INTEGER NOT NULL DEFAULT 0,
    counts_as TEXT NOT NULL,
    scale REAL NOT NULL DEFAULT 1,
    enabled INTEGER NOT NULL DEFAULT 1,
    checked INTEGER NOT NULL DEFAULT 0,
    note TEXT,
    PRIMARY KEY (stat, ord)
) STRICT;

CREATE TABLE fx_aura_effects (
    family TEXT NOT NULL,
    ord INTEGER NOT NULL DEFAULT 0,
    stat TEXT NOT NULL,
    note TEXT,
    PRIMARY KEY (family, ord)
) STRICT;

CREATE TABLE fx_reads_as (
    actor TEXT NOT NULL CHECK (actor IN ('monster', 'player')),
    stat TEXT NOT NULL,
    ord INTEGER NOT NULL DEFAULT 0,
    reads TEXT NOT NULL,
    scale REAL NOT NULL DEFAULT 1,
    note TEXT,
    PRIMARY KEY (actor, stat, ord)
) STRICT;

CREATE TABLE fx_quantities (
    id TEXT PRIMARY KEY,
    unit TEXT NOT NULL DEFAULT '',
    formula TEXT NOT NULL DEFAULT 'code' CHECK (formula IN ('code', 'table')),
    takes TEXT NOT NULL DEFAULT '',
    built INTEGER NOT NULL DEFAULT 0 CHECK (built IN (0, 1)),
    origin TEXT,
    note TEXT NOT NULL
, expression TEXT) STRICT;

CREATE TABLE effect_skills (
    effect TEXT NOT NULL PRIMARY KEY,
    how TEXT NOT NULL,
    art TEXT,
    scale REAL NOT NULL DEFAULT 1,
    seconds REAL NOT NULL DEFAULT 2,
    radius INTEGER,
    hits INTEGER NOT NULL DEFAULT 1 CHECK (hits >= 1),
    every REAL NOT NULL DEFAULT 0 CHECK (every >= 0),
    spread INTEGER NOT NULL DEFAULT 0 CHECK (spread >= 0),
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked IN (0, 1)),
    note TEXT
) STRICT;

CREATE TABLE effect_buffs (
    effect TEXT NOT NULL PRIMARY KEY,
    buff TEXT,
    routine TEXT,
    seconds REAL CHECK (seconds IS NULL OR seconds > 0),
    stats TEXT NOT NULL DEFAULT '{}',
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked IN (0, 1)),
    note TEXT,
    CHECK (buff IS NOT NULL OR routine IS NOT NULL)
) STRICT;

-- fx_triggers
INSERT INTO fx_triggers (id, takes, built, origin, note) VALUES
    ('active', '', 1, 'always-on rules (Death Aura''s Death''s Oath)', 'For as long as the rule''s source lasts: starts when the source appears on the actor (an item worn, a flask in effect, a buff, an area modifier) and stops when it goes. No chance, cooldown or use limit.'),
    ('area_enter', '', 1, 'map and league rules', 'The actor entered an area (GameEvents.PlayerEntered -> AreaEnterEvent). Supports area_is and area_level.'),
    ('area_made', '', 1, 'map mods that place things (burning ground patches)', 'An area was freshly generated (GameEvents.AreaGenerated -> AreaMadeEvent). Supports area_is, area_level, and area actions.'),
    ('block', '', 1, 'Shield Shatter on block (The Surrender family)', 'The actor blocked a hit. Gives the attacker and whether it was a spell.'),
    ('critical', 'who: self, totem, trap, mine, any (default self)', 1, '"on Critical Strike" mods', 'The actor''s hit was a critical strike: compiles to hit with the critical condition added to every condition group.'),
    ('custom', 'name: custom event name', 1, 'rule chains', 'Another rule raised this named trigger with the action "raise" (CustomRuleEvent, guarded by LoopGuard depth).'),
    ('death', 'who: monster (for monster rules); whose: self, minion, enemy_nearby (for player-side death rules)', 1, '"when you die", "when a minion dies" mods', 'The named actor died: fires monster death rules on hostile deaths and player-side death rules via DeathRuleEvent.'),
    ('flask_use', 'nothing; the condition "flask_kind" tells a utility, life, mana or hybrid flask', 1, 'flask suffixes "during Effect"', 'The actor used a flask and paid its charges. A rule a flask carries (source kind "item") runs for that flask''s own use; a rule from a character stat runs for every flask.'),
    ('hit', 'who: self, totem, trap, mine (default self)', 1, 'chance to gain Onslaught on hit', 'The actor''s hit landed on an enemy. Gives the enemy hit, whether it was critical, a spell or melee, and the skill. "who": "minion" makes it the hit of one of the actor''s minions; "any" is the actor and its totems, traps and mines, never its minions.'),
    ('inflict', '', 1, 'parts', 'The character put an ailment or effect on a monster (a hit, an aura, a spread, a rule), where it lands. Facts: what it was (inflicted), melee, spell, attack, the monster''s state once it is on (enemy_state: chilled, shocked, frozen, ignited, bleeding, poisoned) and rarity.'),
    ('interval', 'seconds: how often, fixed or the stat''s own value ({"from":"roll"}, with a "scale")', 1, '"every 4 seconds" mods', 'Every so many seconds of game time while the rule''s stat is there and its condition holds. Built for rules that give or take the actor''s charges: the charge system keeps the timers.'),
    ('item_use', '', 1, 'currency (Chaos Orb)', 'An item or currency was used on a target item (ItemUseEvent). Pairs with source kind "currency" and target "item_target".'),
    ('kill', '', 1, 'chance to gain Onslaught on kill', 'The actor killed an enemy. Gives the enemy killed and its rarity.'),
    ('skill_hit', '', 1, 'chance to gain a Power Charge on Critical Strike', 'A skill the actor used itself hit an enemy: once per enemy hit, as the charge rules count hits. It carries what the hit found: critical or not, spell or attack, melee, whether it killed, the enemy''s rarity and state (frozen, bleeding, marked) and the actor''s own (bleeding, poisoned). The trigger "hit" is every hit of the actor''s side, its totems, traps and mines included.'),
    ('skill_use', 'skill types to listen for (attack, spell, melee), or any', 1, 'trigger a skill when you attack (Storm Cascade)', 'The actor used a skill itself (not a triggered one). Gives the skill and where it was aimed.'),
    ('stun', '', 1, 'gain a charge on stun', 'The actor stunned an enemy.'),
    ('when_hit', '', 1, 'gain a charge when hit', 'An enemy''s hit landed on the actor. Gives the attacker, and whether it was blocked, a spell or critical.');

-- fx_conditions
INSERT INTO fx_conditions (id, takes, built, origin, note) VALUES
    ('affected_by', 'aura: a_herald, anger, clarity, determination, discipline, grace, haste, hatred, herald_of_agony, herald_of_ash, herald_of_ice, herald_of_purity, herald_of_thunder, malevolence, precision, purity_of_elements, purity_of_fire, purity_of_ice, purity_of_lightning, vitality, vulnerability, wrath, zealotry', 1, 'chance_to_evade_attacks_%_while_affected_by_grace', 'The actor is under that aura or herald, its own or an ally''s.'),
    ('amount', 'of: active_non_vaal_skill_minion_count, killed_enemy, spent_mana, used_warcry', 1, 'stats per amount spent or taken recently', 'An amount the actor built up recently; the stat''s value is taken per step of it.'),
    ('area_is', 'kind: map, town, hideout, league_area', 1, 'map rules', 'The actor''s current area matches the named kind.'),
    ('chance', 'percent: a value', 1, 'chance to gain Onslaught on kill', 'Passes that often, rolled each time the rule fires.'),
    ('cooldown', 'seconds: a value; uses: a value (how many uses the cooldown holds)', 1, 'triggered spells (0.25 s on Storm Cascade)', 'Passes only if the rule has not fired for that long.'),
    ('count', 'of: dexterity, energy_shield, equipped_claw, equipped_corrupted, equipped_crusader, equipped_dagger, equipped_elder, equipped_hunter, equipped_item, equipped_item_from_supporter_map, equipped_magic, equipped_normal, equipped_one_handed_sword, equipped_redeemer, equipped_shaper, equipped_total, equipped_uncorrupted, equipped_unique, equipped_unique_influence_amoung_equipped_non_amulet, equipped_warlord, intelligence, left_ring_is_magic_item, life, magic_ring_equipped, mana, other_ring_is_elder_item, other_ring_is_shaper_item, rage, right_ring_is_magic_item, shield_block_chance, strength. In a rule: {"of": any count, "at_least", "at_most": values}', 1, 'stats "per" or "if" a number of something worn or summoned', 'A number of the actor is at least what the stat asks: items of a kind worn, minions out.'),
    ('critical', '', 1, 'Onslaught on critical strike', 'The trigger''s hit was a critical strike.'),
    ('damage_type', 'is: fire, cold, lightning', 1, 'chance to inflict Fire Exposure on Hit with Fire Damage', 'The trigger''s hit deals damage of that type, after the enemy''s mitigation. As a term''s "when" in a summed chance it is written deals_fire, deals_cold or deals_lightning.'),
    ('during_flask', 'which: this_one, any, utility, life, mana, hybrid', 1, '"during any Flask Effect" mods', 'A matching flask effect is currently running on the actor.'),
    ('enemy_avoids', 'to: maim, blind, chill, freeze, shock, ignite, bleed, poison', 1, 'avoid_maim_%_chance on a monster', 'Rolls the event enemy''s avoidance chance for the named debuff or ailment.'),
    ('enemy_immune', 'to: maim, blind, exposure, wither, chill, freeze, shock, ignite, bleed, poison, curse', 1, 'immune_to_maim on a monster', 'The event enemy is immune to the named debuff, ailment, or curse.'),
    ('enemy_poison_count', 'at_least, at_most: values (either or both); on a hit, the poisons on the target; on a kill, on the enemy at its death', 1, 'parts', 'A number of the event held against bounds. Negated: outside the bounds.'),
    ('enemy_rarity', 'is: normal, magic, rare, unique, rare_or_unique', 1, 'triggered marks ("when you hit a Rare or Unique Enemy")', 'The enemy of the trigger has one of the rarities. On when_hit and block it is the attacker''s rarity.'),
    ('enemy_state', 'is: frozen, ignited, bleeding, poisoned, chilled, shocked, marked, killed (five_poisons, kept for older rows: use enemy_poison_count)', 1, 'trigger on hit against a Frozen enemy', 'The trigger''s enemy is in that state as the hit found it, before the hit''s own ailments and debuffs (killed: the hit killed it).'),
    ('enemy_state_at_death', 'is: frozen, ignited, bleeding, poisoned, chilled, shocked', 1, 'Gain Life per Ignited Enemy Killed', 'The killed enemy had the named state when it died (on kill triggers).'),
    ('flask_kind', 'is: utility, life, mana, hybrid', 1, 'parts', 'What the used flask is, for a "flask_use" trigger. A hybrid flask is neither a life nor a mana flask.'),
    ('full_life', '', 1, '"while on Full Life" mods', 'The actor''s life is at maximum (and above 0).'),
    ('has_buff', 'buff: onslaught, phasing, arcane_surge, fortify, endurance, frenzy, power, or any BuffDefinitions Id', 1, '"while you have Onslaught" mods', 'The actor currently has the named buff or at least one of the named charge type.'),
    ('has_mark', '', 1, 'triggered marks ("and have no Mark")', 'The actor has a Mark on an enemy. Use with negate for "have no Mark".'),
    ('inflicted', 'is: ignite, chill, freeze, shock, bleed, poison or knockback', 1, 'parts', 'For the "inflict" trigger: what the hit put on the monster.'),
    ('item_is', 'rarity, class, corrupted, mirrored, influenced (any, none, shaper, elder, crusader, redeemer, hunter, warlord)', 1, 'currency (a Chaos Orb needs a rare, uncorrupted item)', 'The event''s target item (or carrier item) matches every listed property.'),
    ('low_life', '', 1, '"while on Low Life" mods', 'The actor''s life is at or below its Low Life threshold (LowLife.Threshold / OnLowLife).'),
    ('named', 'is: _while_stationary_radius', 1, NULL, 'A condition the game module names itself.'),
    ('recently', 'event: been_frozen, been_hit, been_stunned, blocked, blocked_attack, blocked_spell, blocked_stun, cast_conductivity, cast_dispair, cast_elemental_weakness, cast_enfeeble, cast_flammability, cast_frostbite, cast_punishment, cast_temporal_chains, cast_vulnerability (each with "seconds": 10), consumed_corpse, crit, detonated_mine, froze_enemy, gained_frenzy_charge, gained_power_charge, hit_enemy, ignited_enemy, killed_cursed_enemy, killed_enemy, non_crit, shattered_enemy, shocked_enemy, suppressed_spell, taken_savage_hit, taunted_enemy, used_amethyst_flask, used_cold_skill, used_dash, used_fire_skill, used_life_flask, used_movement_skill, used_retaliation, used_ruby_flask, used_sapphire_flask, used_skill, used_topaz_flask, used_vaal_skill, used_warcry; seconds: the window (4 unless said; crit is also kept for 8); a timed rule knows the events been_hit, lost_charge (of the rule''s charge type) and detonated_mines', 1, '"if you''ve Killed Recently" mods', 'The event happened to the actor within the last seconds.'),
    ('self_state', 'is: bleeding, poisoned; a timed rule knows: stationary, moving', 1, 'gain a Power Charge on Hit while Bleeding', 'The actor itself is in that state at the trigger.'),
    ('skill_type', 'is: attack, spell, melee, bow, vaal, curse, trap, travel, movement, warcry, strike, slam, channelled, brand, aura, guard', 1, '"when you use a melee skill"', 'The trigger''s skill has one of the types. On when_hit and block: melee = the monster''s hit was an attack that is not a projectile.'),
    ('source_is', 'name: the skill''s GrantedEffects Id', 1, 'Fiery Impact (a Heist mace implicit)', 'The rule is for the one granted skill of that name, when several skills share the source stat and each has its own trigger.'),
    ('stat_at_least', 'stat; min, max: values (either or both)', 1, '"if you have at least 200 Strength" mods', 'The actor''s stat is at least the amount.'),
    ('state', 'is: during_any_flask_effect, during_flask_effect, has_cat_aspect, has_cats_agility, has_cats_stealth, if_affected_by_no_flasks, if_changed_stance_recently, if_golem_summoned_in_past_8_seconds, if_you_have_beast_minion, in_blood_stance, in_sand_stance, on_full_energy_shield, using_pride, when_not_on_low_life, when_on_full_life, when_on_low_life, when_on_low_mana, while_affected_by_elusive, while_at_maximum_endurance_charges, while_at_maximum_frenzy_charges, while_at_maximum_power_charges, while_bleeding, while_blinded, while_channelling, while_chilled, while_cursed, while_es_full, while_es_leeching, while_fortified, while_frozen, while_have_any_frenzy_charges, while_have_onslaught, while_ignited, while_in_blood_stance, while_in_sand_stance, while_leeching, while_life_leeching, while_mana_leeching, while_moving, while_no_endurance_charges, while_no_energy_shield, while_no_frenzy_charges, while_no_life_is_reserved, while_no_mana_reserved, while_no_power_charges, while_not_channelling, while_not_cursed, while_not_ignited_frozen_shocked, while_not_low_life, while_not_moving, while_not_on_low_life, while_not_on_low_mana, while_not_unhinged, while_on_consecrated_ground, while_on_full_energy_shield, while_on_full_life, while_on_low_life, while_on_low_mana, while_onslaught_is_active, while_phasing, while_poisoned, while_shocked, while_stationary, while_unarmed, while_unhinged, while_using_flask, while_wielding_staff, while_wielding_sword, while_you_are_ignited, while_you_do_not_have_avatar_of_fire, while_you_have_active_physical_aegis, while_you_have_avatar_of_fire, while_you_have_depleted_physical_aegis, while_you_have_fortify, while_you_have_no_frenzy_charges, while_you_have_phasing', 1, 'damage_+%_when_on_low_life', 'A state of the actor the game module publishes each time its stats are built: on low or full life, moving, during a flask effect, a charge held, a curse on it and so on.'),
    ('suppressed', '', 1, 'parts', 'For "when_hit": the player suppressed the spell''s damage.'),
    ('uses', 'count: a value (how many uses the rule holds; refills with cooldown if cooldown is present, otherwise finite)', 1, 'triggered marks', 'Passes while the rule has uses left.'),
    ('was_not_chilled_before', '', 1, 'Cold Mastery ("when you Chill a non-Chilled Enemy")', 'True when a chill landed on an enemy that was not already chilled before the hit.'),
    ('weapon', 'is: axe, dual wielding, empty off hand, one-handed, shield, two-handed. In a rule: shield, dual wielding, wand, claw or dagger', 1, '"with Axes", "while holding a Shield" mods', 'The actor wields one of them.'),
    ('worn_slot', 'slot: left_ring, right_ring, ring, body_armour, helmet, gloves, boots, belt, amulet, main_hand, off_hand, flask', 1, 'Polaric Devastation / ring-slot mods', 'The rule''s carrier item is equipped in the named equipment slot.');

-- fx_actions
INSERT INTO fx_actions (id, takes, built, origin, note) VALUES
    ('ailment', 'ailment: chill, shock, freeze, scorch, brittle, sap; value: a chill''s own effect when its source states one', 1, 'Chance to Chill Attackers for 4 seconds on Block', 'An ailment without damage on the trigger''s enemy (the monster whose hit reached the actor), for the duration timer; Scorch, Brittle and Sap run their own length. Duration modifiers, immunity and spreading are the ailment code''s.'),
    ('area', 'what: add_stat, change_drops, add_patches, add_packs; stat/kind/variety/param; count/value; radius (value); duration timer', 1, 'map mods', 'Modifies the target area: adds area-level drop/pack stats, scatters walkable ground patches, or spawns monster packs.'),
    ('buff', 'buff: a BuffDefinitions Id or an effect_buffs row; stats; or buff: onslaught, phasing, arcane_surge (the game''s own buffs of those names); values: the buff''s stat values, each a number or a value', 1, 'Onslaught on kill, Blood Rage', 'Gives the target a buff for the timer''s length.'),
    ('charge', 'type: endurance, frenzy, power, random; does: gain (the default), to_maximum, lose_all, lose_one; the value is how many to gain; or type: spirit (one Spirit Charge, up to the limit)', 1, 'gain a Frenzy Charge on kill', 'Gives the target charges, or takes them: through the charge rules, with the maximum and the refresh they give any gain.'),
    ('convert_all', 'from: elemental|physical|chaos; to: fire|cold|lightning|chaos|physical', 1, NULL, 'Redirects all remaining damage of the source family to any target damage type (including reverse conversion order for Twisted Replicas).'),
    ('count', 'name, change: add (default), set, reset; max (value); value: delta/new value; duration timer (optional)', 1, 'stacking mods', 'Changes a named counter on the target actor (player or monster), readable via counter:<name> / enemy_counter:<name> or {"from":"counter","name":...}.'),
    ('curse', 'curse: the hex''s GrantedEffects Id; refresh_after: seconds a running curse is left alone for (1 unless given); value: the gem level it is applied at', 1, 'Curse Enemies with Despair on Hit', 'Puts a hex on the trigger''s enemy as a cast of it at that level would: the curse limit and hexproof apply. On when_hit and block the enemy is the attacker.'),
    ('damage', 'type, amount', 1, 'reflect, thorns', 'Damage to the monster whose hit reached the actor (when_hit, block): type; the value is the amount (to "maximum"), or with "of":"physical_taken" a percent of the physical damage that hit dealt. The monster mitigates it; not a hit of the actor''s.'),
    ('debuff', 'debuff: intimidated, unnerved, crushed, hindered, maimed, blinded, withered, fire/cold/lightning_exposure, covered_in_ash, covered_in_frost', 1, 'Intimidate Enemies for 4 seconds on Hit', 'Puts a debuff on the trigger''s enemy for the duration timer (its base duration), from the moment of the hit; a later one restarts it, and Withered adds a stack. The debuff''s own rules are the code''s: the enemy''s immunity and chance to avoid it, and the quantities that change its duration, effect or magnitude. On when_hit and block the enemy is the attacker (blinded works there).'),
    ('drop', 'what: BaseItemTypes Name or Id; count (value); stack (value)', 1, '"drops an additional Chaos Orb"', 'Creates and drops item(s) on walkable ground at self, enemy, or resolved ground point(s).'),
    ('grant', 'bundle: what is given (unique: an item''s name; mod: a Mods Id or a list; stats: stat name to a number, to [min, max] or to {"from":"roll"} for the giving line''s own value; name); roll: where in its ranges the bundle sits, 0 to 100 (100 unless said); effect: a percent of the whole bundle (100 unless said). roll and effect are values, so either can be the line''s roll. A bundle can also be template: a BuffTemplates Id, or "line" for the giving line''s own (its stats, its reach and the buff it shows as come from the game''s data), and shows: a BuffDefinitions Id its carrier is shown with. A bundle may also take buff: a named buff (onslaught, unholy_might, adrenaline, tailwind) or a BuffDefinitions Id with values.', 1, 'Nearby Enemies have -9% to Fire Resistance', 'Gives the target a bundle of stats as a layer of its own stats. To enemies_area or enemies_near it stands while the rule is active and follows who is there; to enemy (the trigger''s) it lasts for the duration timer. Stats that describe the item itself are left out of a bundle. A stat does on a monster what monster code reads it for; +# to maximum Life counts. To self it stands while the rule is active, or lasts for the duration timer from an event; to players_area every player in the area has it while the rule is active. Given to a monster, a stat that fx_reads_as names another for is given as that one. Supports buffs inside bundles.'),
    ('grant_mod_bundle', 'mod or mods (Mods id or string[]), optional stats ({stat: val}), roll (0-100), effect (%), include_rules (bool), exclude_stats (string[]), shows, name', 1, NULL, 'Projects one or more Mods (and optional explicit stats) plus their stat-bound fx_rules onto any target.'),
    ('grant_unique_bundle', 'unique (unique item name), optional variant, roll (0-100), effect (%), include_rules (bool), exclude_stats (string[]), shows (BuffDefinitions id)', 1, NULL, 'Projects a unique item''s full non-local stats and stat-bound fx_rules onto any target (enemies_area, enemies_near, allies_near, minions, players_area, self, area, item).'),
    ('ground', 'kind: consecrated_ground, chilled_ground, shocked_ground, profane_ground, smoke_cloud; radius (value)', 1, 'burning ground', 'Places ground patch(es) at the resolved ground, self, or enemy point(s) for the duration timer.'),
    ('item', 'what: set_sockets, set_quality, add_quality, corrupt, set_rarity, add_mod, remove_mod, clear_mods, reroll_mods, use_up; param/mod/rarity; value', 1, 'currency; "Has no Sockets"', 'Modifies item_self or item_target cleanly (respecting corrupted and unscalable guards).'),
    ('override_resistance', 'damage_type: fire|cold|lightning|chaos|elemental|physical; mode: zero|equal_to_source; target: self|enemies_near|enemies_area; radius (value)', 1, NULL, 'Overrides target resistance of any damage type to 0 or equal to the wearer''s capped resistance.'),
    ('projectile', 'which; pattern: aim, fan, nova; count (value); spread (degrees value); speed (value); range (value); damage_type; damage (value)', 1, '"fires an additional projectile"', 'Fires projectile(s) from the actor in aim, fan, or nova pattern and resolves hits along each ray when damage > 0.'),
    ('quantity', 'quantity: an fx_quantities id; how: flat, increased, more...; value: a percent of the listed numbers (100 unless given), so the line''s roll can set them', 1, 'every plain number mod; the "stats" kind of the first rules', 'Changes one of the target''s numbers by the value for the timer''s length. The long form of an fx_modifiers row.'),
    ('raise', 'event: a name for what happened; the duration timer says how long it counts as recent (4 seconds unless given)', 1, 'rule chains', 'Records that something happened to the actor, so a modifier row''s "recently" condition can ask for it by the same name. The rule''s sources are the stats that ask.'),
    ('recover', 'pool: life, mana, energy shield; does: gain (the default) or lose; of: maximum, to read the value as a percent of the pool''s maximum', 1, '"gain 20 Life on kill"', 'Gives the actor life, mana or energy shield at once, or takes it. A gain goes through the game''s own instant recovery; a loss is not damage and leaves 1 life.'),
    ('remove', 'what: bleeding, poison, chill_freeze, ignite, shock, corrupted_blood, elemental, ailments, curses, hexes, charges, endurance_charges, frenzy_charges, power_charges, buff, onslaught, phasing, arcane_surge, fortify; buff (optional BuffDefinitions Id); value: protection seconds', 1, 'parts', 'Removes ailments, curses/hexes, charges, or buffs from players, minions, or enemies.'),
    ('skill', 'skill: a GrantedEffects Id, or "granted" for the one the source item grants; level', 1, 'triggered marks and spells', 'Releases a skill at the target, carried out as effect_skills says.'),
    ('summon', 'which: MonsterVarieties Id or name; count (value); limit (value); duration timer (optional)', 1, 'spiders on kill (Arakaali''s Fang)', 'Summons friendly minion(s) for the actor at self, enemy, or resolved ground point(s), retiring oldest matching minions when over limit.');

-- fx_targets
INSERT INTO fx_targets (id, takes, built, origin, note) VALUES
    ('allies_near', 'radius, players_only, exclude_self', 1, 'auras', 'Allies within the radius (players and living minions unless players_only; includes self unless exclude_self). Supports standing grants with live range tracking and event actions (grant, buff, onslaught, phasing, arcane_surge, recover, charge, remove).'),
    ('area', '', 1, 'map mods', 'The area itself. Supports area-source grants (FxRules.AreaGrants) as well as standing/timed grants and quantity stats stored on the area.'),
    ('enemies_area', '', 1, 'map mods on monsters', 'Every living enemy of the actor in the area. Supports area modifiers, standing grants, and event actions (grant, debuff, curse, ailment, damage).'),
    ('enemies_near', 'radius, of: self or enemy, count', 1, 'area skills on kill, Death Aura', 'Enemies within the radius (10 cells are 1 metre). Supports standing grants (with optional template reach and count cap) and event actions (grant, debuff, curse, ailment, damage) around self or the trigger''s enemy.'),
    ('enemy', '', 1, 'curse on hit', 'The enemy of the trigger: the one hit, killed, or that hit the actor.'),
    ('ground', 'at: self, enemy, random; of: self, enemy; count; radius', 1, 'burning ground, caustic ground', 'One or more walkable points on the ground. Supports ground patches (action "ground") and triggered skills (action "skill") placed at the resolved point(s).'),
    ('item_self', '', 1, '"Has no Sockets", local mods', 'The item the rule comes from (item carrier). Supports standing and timed grants and quantity stats attached to the giving item.'),
    ('item_target', '', 1, 'currency', 'The item an event acted on (CombatEvent.TargetItem / item_use). Supports timed or permanent grants attached to the target item.'),
    ('minions', 'kinds, radius', 1, 'minion mods', 'The actor''s living minions (optional kinds filter matching kind/skill/variety and optional radius). Supports standing and timed grants, recover, charge, and onslaught.'),
    ('players_area', '', 1, 'map mods on players', 'Every active player in the area, the actor included. Supports area modifiers, standing grants, and event actions (grant, buff, recover, charge, remove).'),
    ('self', '', 1, 'every mod', 'The actor the rule belongs to.');

-- fx_values
INSERT INTO fx_values (id, takes, built, origin, note) VALUES
    ('area_level', 'scale, fallback, min, max, per', 1, 'map and monster rules', 'The level of the area the actor is currently in (ServerLevels.AreaLevel).'),
    ('counter', 'name: any count (EffectRules.Counters: the live ones of event, stat:<stat>, equipped:<kind>); a mod can add its own', 1, 'stacking mods', 'A number stored on the actor under the name by the action "count" ({"from":"counter","name":...} or counter:<name>).'),
    ('event', 'name: a count read when the rule fires (poisons, curses, physical_taken, life, mana, missing_life, charges ...); see counter', 1, '"% of Damage dealt" mods', 'A number the trigger carries.'),
    ('fixed', 'number', 1, 'Onslaught for 4 seconds', 'A number written in the rule.'),
    ('per', 'of: endurance_charge, frenzy_charge, power_charge, charge (all three); special: the type''s converted charges; maximum: the type''s maximum; cap: the most the total can be; when: none or any. On any value of a rule: "per": a count, or {"of": a count, "every": whole steps of this many, "max": at most this many steps} ("for each")', 1, '"per 10 Strength", "per Endurance Charge"', 'The value counts once for each of something the actor has. Built for charges: a modifier row''s "per" column, read by the charge code.'),
    ('quantity', 'id: an fx_quantities id; scale, fallback, min, max, per', 1, 'recovery on kill', 'Evaluates a named fx_quantities quantity on the actor (pools, resistances, area_level, constant formulas, or matching stat).'),
    ('roll', 'skill: true to add what the trigger''s own skill has of the same stat (a support''s chance with the character''s)', 1, 'every mod', 'The value the rule''s source stat has on the actor: the mod''s roll, summed over everything that gives the stat.'),
    ('source', 'name: cooldown, uses, level', 1, 'a triggered skill''s own duration', 'A number of the rule''s own source by name: a granted skill''s cooldown, its stored uses or its level.'),
    ('stat', 'stat, scale, fallback', 1, 'onslaught_time_granted_on_kill_ms', 'Another stat of the actor, times the scale; the fallback when the actor does not have it.'),
    ('sum', 'of: a list of {stat, when}; skill: true to add the trigger''s skill''s own share of each', 1, 'chance to Intimidate on Hit plus the attacks-only chance', 'Several stats added up, for one roll. A term with "when" counts only for an event with that fact (attack, spell, critical). The rule is live while any of the stats is there; its sources list them, the first being the rule''s own.');

-- fx_timers
INSERT INTO fx_timers (id, takes, built, origin, note) VALUES
    ('cooldown', 'seconds: a value', 1, 'triggered spells', 'How long before the rule can fire again (the condition "cooldown" names it).'),
    ('delay', 'seconds: a value', 1, 'delayed blasts', 'Delays running the action by the given seconds after the trigger via the rule timer scheduler.'),
    ('duration', 'seconds: a value', 1, 'Onslaught for 4 seconds', 'How long the action''s result lasts.'),
    ('repeat', 'seconds: a value; count: a value (optional; unlimited while active rule stands when omitted)', 1, 'pulses (Abberath''s Fury)', 'Repeats the action every given seconds, up to count times (or continuously while an active rule stands).'),
    ('source', '', 1, 'flask suffixes "during Effect"', 'For as long as the rule''s source lasts, and no longer: a flask''s effect, a buff, an item worn.'),
    ('window', 'seconds: a value', 1, '"Recently" (4 seconds)', 'How far back a "recently" condition looks, or how long a "raise" action keeps its recorded event window.');

-- fx_givers
INSERT INTO fx_givers (id, key_is, built, origin, note) VALUES
    ('always', 'empty', 1, 'always-on actor rules', 'Always live for the actor without needing a source stat, gated by its conditions and needs.'),
    ('area', 'Stats.Id on map/area/scarab/atlas', 1, 'map mods, scarabs, fragments, atlas passives', 'Area-level stats from MapMods and KeptAreaStats: unconditional active grants go through AreaGrants, and event or conditional rules run through the area carrier.'),
    ('buff', 'BuffDefinitions.Id (or onslaught/phasing/arcane_surge/fortify)', 1, 'active player buffs', 'Active timed buffs, core player buffs, and AreaBuffs currently on the actor.'),
    ('currency', 'BaseItemTypes.Name or Metadata path', 1, 'crafting currencies', 'Currency items used on a target item via the item_use trigger.'),
    ('item', 'Stats.Id (local item/flask stat)', 1, 'worn items, utility and recovery flasks', 'Local stats on worn items and on flasks in the flask bar. Standing ("active") flask rules hold while either a utility flask or a recovery (life/mana/hybrid) flask is active, scaled by flask effect.'),
    ('monster', 'Stats.Id, variety:<prefix>, or always', 1, 'monster mods, map monster mods', 'Monster-owned rules compiled into MonsterRules and executed on active, hit, when_hit, and death.'),
    ('passive', 'PassiveSkills.Id or PassiveSkillGraphId', 1, 'passive tree, ascendancies, anoints, cluster jewels', 'Allocated passive nodes across the main tree, ascendancy, descendancy, anoints, and cluster jewel notables.'),
    ('skill', 'Stats.Id on granted skill', 1, 'item-granted skills', 'Stats on an item-granted skill carrier (cooldown, uses, level exposed as source data).'),
    ('stat', 'Stats.Id (global actor stat)', 1, 'gear, passives, buffs', 'The actor''s summed global stats from equipment, passives, ascendancies, buffs, and area modifiers.');

-- fx_limits
INSERT INTO fx_limits (id, action, built, origin, note) VALUES
    ('buff_stacks', 'buff', 0, 'stacking buffs with a maximum number of stacks', 'A stack is added above the buff''s own maximum.'),
    ('cooldown', 'skill', 0, '"ignores cooldown" triggers', 'The triggered skill is released whether or not its cooldown has a use left.'),
    ('curse_limit', 'curse', 1, 'Ylfeban''s Trickery ("ignoring Curse Limit")', 'The hex takes a place of its own on the enemy beyond the actor''s curse limit.'),
    ('maximum_charges', 'charge', 0, '"can gain charges beyond the maximum" lines', 'A gained charge is kept above the actor''s maximum for that charge.'),
    ('maximum_resistance', 'modifier', 0, '"ignoring maximum resistances" lines', 'A resistance granted this way is not held to the maximum resistance.');
