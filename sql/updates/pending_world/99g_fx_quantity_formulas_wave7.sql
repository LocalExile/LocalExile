-- Formulas into tables, seventh set (Wave 7 — clears the final 6 non-table C# file-origin rows in fx_quantities!):
-- All 6 KillRecovery.cs on-kill recovery quantities (Life, Mana, Energy Shield flat & %).
-- Every formula is parity-verified against the code it replaces on 200,000 random cases.

UPDATE fx_quantities SET
  formula = 'table',
  expression = 'allowed > 0 ? clamp(base + per_level * level, -2147483648, 2147483647) : min(0, clamp(base + per_level * level, -2147483648, 2147483647))',
  takes = 'code; base (base_life_gained_on_enemy_death), per_level (life_gained_on_enemy_death_per_level), level (character level), allowed (1 when non-leech life recovery is allowed)'
WHERE id = 'life_gained_on_kill';

UPDATE fx_quantities SET
  formula = 'table',
  expression = 'allowed > 0 ? percent : 0',
  takes = 'code; percent (recover_%_maximum_life_on_kill), allowed (1 when non-leech life recovery is allowed)'
WHERE id = 'life_%_recovered_on_kill';

UPDATE fx_quantities SET
  formula = 'table',
  expression = 'clamp(base + per_level * level, -2147483648, 2147483647)',
  takes = 'code; base (base_mana_gained_on_enemy_death), per_level (mana_gained_on_enemy_death_per_level), level (character level)'
WHERE id = 'mana_gained_on_kill';

UPDATE fx_quantities SET
  formula = 'table',
  expression = 'clamp(recover_pct + max_mana_pct, -2147483648, 2147483647)',
  takes = 'code; recover_pct (recover_%_maximum_mana_on_kill), max_mana_pct (maximum_mana_%_gained_on_kill)'
WHERE id = 'mana_%_recovered_on_kill';

UPDATE fx_quantities SET
  formula = 'table',
  expression = 'allowed > 0 ? clamp(base + per_level * level, -2147483648, 2147483647) : 0',
  takes = 'code; base (base_energy_shield_gained_on_enemy_death), per_level (energy_shield_gained_on_enemy_death_per_level), level (character level), allowed (1 when cannot_recover_energy_shield is 0)'
WHERE id = 'energy_shield_gained_on_kill';

UPDATE fx_quantities SET
  formula = 'table',
  expression = 'allowed > 0 ? percent : 0',
  takes = 'code; percent (recover_energy_shield_%_on_kill), allowed (1 when cannot_recover_energy_shield is 0)'
WHERE id = 'energy_shield_%_recovered_on_kill';
