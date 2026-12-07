-- Abyssal Lich fights (AbyssLich.cs), 3.29.1 patch notes: the Liches have more life and drop three reward chests.
INSERT OR IGNORE INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('abyss.lich.more_life_pct', 25, '3.29.1 patch notes', 'verified', 'Percent more life of the Abyssal Liches'),
    ('abyss.lich.chest_count', 3, '3.29.1 patch notes', 'verified', 'Reward chests of an Abyssal Lich fight');
