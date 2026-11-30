-- Goal Part B: Fan-Favorite Uniques & Remaining Standout Tree Notables
--   1. Newly wired fan-favorite unique & combat mechanics:
--      - Berek's Respite ignite spread on kill (MonsterAilments.cs, MonsterIgnites.cs)
--      - Mahuxotl's Machination Everlasting Sacrifice (Player.cs, PlayerStatSteps.cs, Progression.cs)
--      - Steal Power, Frenzy and Endurance Charges on Hit (MonsterCharges.cs, MonsterAilments.cs)
--      - Prevent #% of reflected damage (IncomingDamage.cs)
--      - Damage reflected to enemies leeched as Life (Monsters.cs)
--      - Weapon shocks as though dealing more damage (MonsterElementalAilments.cs, HitDebuffs.cs)
--      - Weapon ignores enemy physical damage reduction chance (Combat.cs, HitDebuffs.cs)
--      - Movement skill damage + Physical damage with Unholy Might (PlayerHitDamage.cs, Bundles.cs)
--      - Main-hand & off-hand attack damage (WeaponTypeDamage.cs)
--      - Corrupted item local bonuses (all 11 local_*_if_item_corrupted stats, ItemModStats.cs)
--      - Chance to gain skill cost as Mana when paid (Player.cs)
--   2. Newly wired standout tree notables:
--      - Oath of the Maji boots movement speed (Progression.cs)
--      - Longshot & Adjacent Animosity projectile distance damage (Projectiles.cs)
--      - Efficient Explosives & Expert Sabotage mine detonate twice chance (PlacedSkills.cs)
--      - Trap skill effect duration (SkillDurationModifiers.cs)
--      - Sword reduce enemy block chance (MonsterMods.cs)
--      - Victim Maker Malediction at 33% curse duration (Curses.cs, MonsterAilments.cs, Monsters.cs)
--   3. Audit-verified unique/notable stats already wired in C# (marking accurately in fx_stats).

-- Fan-Favorite Uniques & Combat Effects
UPDATE fx_stats SET handled = 'code', ref = 'MonsterAilments.cs', why = NULL, fit = NULL
WHERE stat = 'ignite_X_nearby_enemies_for_4_s_on_killing_ignited_enemy';

UPDATE fx_stats SET handled = 'code', ref = 'Player.cs', why = NULL, fit = NULL
WHERE stat IN (
    'keystone_everlasting_sacrifice',
    'keystone_everlasting_sacrifice_if_at_least_6_corrupted_items_equipped',
    'virtual_keystone_everlasting_sacrifice',
    'chance_to_gain_skill_cost_as_mana_when_paid_%'
);

UPDATE fx_stats SET handled = 'code', ref = 'MonsterCharges.cs', why = NULL, fit = NULL
WHERE stat = 'base_steal_power_frenzy_endurance_charges_on_hit_%';

UPDATE fx_stats SET handled = 'code', ref = 'IncomingDamage.cs', why = NULL, fit = NULL
WHERE stat IN (
    '%_of_your_damage_cannot_be_reflected',
    '-%_of_your_damage_cannot_be_reflected'
);

UPDATE fx_stats SET handled = 'code', ref = 'Monsters.cs', why = NULL, fit = NULL
WHERE stat = 'damage_reflected_to_enemies_%_gained_as_life';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterElementalAilments.cs', why = NULL, fit = NULL
WHERE stat = 'local_hits_with_this_weapon_shock_as_though_damage_+%_final';

UPDATE fx_stats SET handled = 'code', ref = 'Combat.cs', why = NULL, fit = NULL
WHERE stat = 'local_hits_ignore_enemy_monster_physical_damage_reduction_%_chance';

UPDATE fx_stats SET handled = 'code', ref = 'PlayerHitDamage.cs', why = NULL, fit = NULL
WHERE stat IN (
    'damage_+%_with_movement_skills',
    'physical_damage_+%_with_unholy_might'
);

UPDATE fx_stats SET handled = 'code', ref = 'WeaponTypeDamage.cs', why = NULL, fit = NULL
WHERE stat IN (
    'base_main_hand_damage_+%',
    'base_off_hand_damage_+%'
);

UPDATE fx_stats SET handled = 'code', ref = 'ItemModStats.cs', why = NULL, fit = NULL
WHERE stat IN (
    'local_movement_speed_+%_if_item_corrupted',
    'local_attack_and_cast_speed_+%_if_item_corrupted',
    'local_resist_all_elements_%_if_item_corrupted',
    'local_damage_taken_+%_if_item_corrupted',
    'local_maximum_life_+%_if_item_corrupted',
    'local_maximum_energy_shield_+%_if_item_corrupted',
    'local_damage_+%_if_item_corrupted',
    'local_critical_strike_chance_+%_if_item_corrupted',
    'local_immune_to_curses_if_item_corrupted',
    'local_attack_damage_+%_if_item_corrupted',
    'local_spell_damage_+%_if_item_corrupted'
);

-- Remaining Standout Tree Notables
UPDATE fx_stats SET handled = 'code', ref = 'Progression.cs', why = NULL, fit = NULL
WHERE stat = 'movement_velocity_+%_while_no_gems_in_boots';

UPDATE fx_stats SET handled = 'code', ref = 'Projectiles.cs', why = NULL, fit = NULL
WHERE stat IN (
    'projectile_damage_+%_max_before_distance_increase',
    'projectile_damage_+%_max_as_distance_travelled_increases'
);

UPDATE fx_stats SET handled = 'code', ref = 'PlacedSkills.cs', why = NULL, fit = NULL
WHERE stat = 'mine_%_chance_to_detonate_twice';

UPDATE fx_stats SET handled = 'code', ref = 'SkillDurationModifiers.cs', why = NULL, fit = NULL
WHERE stat = 'trap_skill_effect_duration_+%';

UPDATE fx_stats SET handled = 'code', ref = 'MonsterMods.cs', why = NULL, fit = NULL
WHERE stat = 'while_using_sword_reduce_enemy_block_%';

UPDATE fx_stats SET handled = 'code', ref = 'Curses.cs', why = NULL, fit = NULL
WHERE stat = 'while_curse_is_33%_expired_malediction';

-- Audit-verified already wired in C#
UPDATE fx_stats SET handled = 'code', ref = 'KillExplosions.cs', why = NULL, fit = NULL
WHERE stat = 'shocked_enemies_explode_for_%_life_as_lightning_damage';

UPDATE fx_stats SET handled = 'code', ref = 'DeathsOath.cs', why = NULL, fit = NULL
WHERE stat = 'local_display_aura_base_chaos_damage_to_deal_per_minute';

UPDATE fx_stats SET handled = 'code', ref = 'IntimidatingCry.cs', why = NULL, fit = NULL
WHERE stat IN (
    'empowered_attack_damage_+%',
    'warcry_empowers_next_x_melee_attacks'
);

UPDATE fx_stats SET handled = 'code', ref = 'MonsterPoisons.cs', why = NULL, fit = NULL
WHERE stat = 'unique_volkuurs_clutch_poison_duration_+%_final';

UPDATE fx_stats SET handled = 'code', ref = 'GemSupports.Rules.cs', why = NULL, fit = NULL
WHERE stat = 'attack_speed_+%_with_movement_skills';

UPDATE fx_stats SET handled = 'code', ref = 'AuraCatalog.cs', why = NULL, fit = NULL
WHERE stat = 'banner_aura_effect_+%';

UPDATE fx_stats SET handled = 'code', ref = 'KillRewards.cs', why = NULL, fit = NULL
WHERE stat = 'item_found_gold_+%';
