-- Base chances for a tier 14+ map boss to drop a Shaper Guardian, Elder Guardian or Conqueror map with no Atlas passives.

INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('map_boss.shaper_guardian_map_base_permyriad', 300, 'poewiki Guardians of the Void (3.29)', 'verified', 'Base permyriad (3%) for a tier 14+ map boss to drop a Shaper Guardian map; Remnants of the Past adds its permyriad, AtlasKeystoneMechanics.ApplyDrops'),
    ('map_boss.elder_guardian_map_base_permyriad', 300, 'poewiki Elder Guardians (3.29)', 'verified', 'Base permyriad (3%) for a tier 14+ map boss to drop an Elder Guardian map; Remnants of the Past adds its permyriad, AtlasKeystoneMechanics.ApplyDrops'),
    ('map_boss.conqueror_map_base_chance', 0.02, 'poewiki Conquered Conquerors (3.29)', 'verified', 'Base chance (0..1, 2%) for a tier 14+ map boss to drop a Conqueror map, scaled by Conquered Conquerors, AtlasKeystoneMechanics.ApplyDrops');
