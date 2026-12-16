-- Audited opt-in fx_quantities rows for remaining Core and Gateway formulas.
-- All rows keep formula = 'code' by default so retail hot paths pay only Quantities.HasOverrides.

INSERT OR IGNORE INTO fx_quantities (id, unit, formula, takes, built, origin, note, expression) VALUES
    ('player_ailment_cold_threshold', 'pool', 'code', 'code; max_life, max_es, es_pct', 1, 'PlayerElementalAilments.cs', 'Cold ailment threshold on player (Life or Auxium ES share).', 'es_pct > 0 ? max(1, max_es * es_pct / 100) : max_life'),
    ('poison_dps_from_per_minute', 'dps', 'code', 'code; per_minute, faster', 1, 'MonsterPoisons.cs', 'Poison damage per second from per-minute panel stat and faster multiplier.', 'per_minute / 60 * faster'),
    ('unlight_silhouette_added_chaos', 'damage', 'code', 'code; life_cost, pct', 1, 'GemSupports.Rules.cs', 'Unlight Silhouette flat added chaos damage from payable life cost.', 'clamp(trunc(max(0, life_cost) * max(0, pct) / 100), 0, 2147483647)'),
    ('wave11_abyss_jewel_scaled_stat', 'stat', 'code', 'code; base_value, effect_pct', 1, 'AbyssJewels.cs', 'Abyssal socket jewel stat value scaled by socketed abyss jewel effect.', 'clamp(trunc(base_value * (100 + effect_pct) / 100), -2147483648, 2147483647)'),
    ('wave13_abyss_chance_from_pack_size', 'percent', 'code', 'code; pack_size, per_2_pack', 1, 'AbyssEncounter.cs', 'Additional Abyss spawn chance per 2% map pack size.', 'trunc(max(0, pack_size) / 2) * per_2_pack'),
    ('wave13_azmeri_boss_dust_active', 'flag', 'code', 'code; remaining_monsters, threshold', 1, 'AtlasKeystoneMechanics.cs', 'Whether Thorough Exploration boss empowerment threshold is met.', 'threshold > 0 && remaining_monsters < threshold ? 1 : 0'),
    ('wave13_link_mana_cost', 'mana', 'code', 'code; base_cost, efficiency_pct', 1, 'LinkSkills.cs', 'Effective per-minute mana cost of Link skills with mana cost efficiency.', 'base_cost <= 0 ? 0 : (100 + efficiency_pct <= 0 ? 2147483647 : clamp(trunc(base_cost * 100 / (100 + efficiency_pct)), 0, 2147483647))'),
    ('wave13_percent_chance_clamped', 'percent', 'code', 'code; raw_pct', 1, 'MavenWitnessing.cs', 'Clamped percentage chance 0..100%.', 'clamp(raw_pct, 0, 100)'),
    ('wave13_permillage_chance', 'chance', 'code', 'code; permillage', 1, 'AtlasKeystoneMechanics.cs', 'Convert permillage (1/1000) Atlas drop stat to expected probability.', 'max(0, permillage) / 1000'),
    ('wave13_permyriad_chance', 'chance', 'code', 'code; permyriad', 1, 'AtlasKeystoneMechanics.cs', 'Convert permyriad (1/10000) Atlas drop stat to expected probability.', 'max(0, permyriad) / 10000'),
    ('wave13_scarab_drop_weight', 'weight', 'code', 'code; base_weight, more_likely_pct', 1, 'AtlasKeystoneMechanics.cs', 'Scarab drop weight adjusted by Atlas bonus or rarity boost percentage.', 'max(0, base_weight) * max(0, 100 + more_likely_pct) / 100'),
    ('wave13_ultimatum_round_radius', 'units', 'code', 'code; base_radius, per_round_pct, round_index', 1, 'UltimatumModule.cs', 'Ultimatum arena radius scaling per round.', 'clamp(base_radius + trunc(per_round_pct * round_index * base_radius / 100), 20, 150)'),
    ('wave13_ultimatum_ruin_damage', 'damage', 'code', 'code; damage, more_pct', 1, 'UltimatumHazards.cs', 'Ultimatum monster and hazard damage multiplier from Atlas scaling.', 'max(0, damage) * max(0, 100 + more_pct) / 100'),
    ('wave13_vaal_souls_per_sec', 'souls/s', 'code', 'code; per_minute', 1, 'VaalSouls.cs', 'Passive Vaal souls gained per second from per-minute stat.', 'max(0, per_minute) / 60');

-- #2086 parity: preserve +20% curse effect on curse_flammability_on_block via data-driven curse "effect" arg.
UPDATE fx_rule_do
   SET args = '{"curse":"Flammability","effect":20}'
 WHERE rule = 'curse_flammability_on_block' AND ord = 0;
