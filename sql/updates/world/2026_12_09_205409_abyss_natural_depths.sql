-- Abyss: natural Abyssal Depths in area level 78+ (AbyssNaturalDepths.cs). Wiki (Abyss 3.29): a pit can "rarely" open into the Depths.
INSERT OR IGNORE INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('abyss.natural_depths.chance_pct', 10, 'server estimate (wiki says "rarely", no number)', 'estimated', 'Percent chance the final pit of a level 78+ area opens the Abyssal Depths without a scarab, AbyssEncounter.OpensDepths');
