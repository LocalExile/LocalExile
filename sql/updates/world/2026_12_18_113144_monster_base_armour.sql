UPDATE fx_quantities
SET takes = 'code; level_armour (monster armour at level from GameConstants MonsterDamageReductionImprovement), pct (MonsterTypes.Armour)',
    note = 'Monster base armour from the GameConstants MonsterDamageReductionImprovement curve, scaled by MonsterTypes.Armour %.',
    expression = 'pct <= 0 ? 0 : clamp(trunc(level_armour * pct / 100), 0, 2147483647)'
WHERE id = 'monster_base_armour';
