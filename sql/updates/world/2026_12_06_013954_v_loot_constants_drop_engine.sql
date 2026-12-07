-- Loot constants of the drop engine: unique taper, flask and tincture unique density, Ruthless gemstone share, map tier spread,
-- Divine Vessel scale, pack cards, rare monster affix scaling and the core unique map default weight (see 8_loot_constants.sql).
-- Values are the literals the code used, unchanged; the code keeps them as the logged fallback.

INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('drop_engine.unique_taper.knee', 0.15, 'server estimate (no retail source)', 'unknown', 'Unique chance above which the taper applies (ItemDrops.TaperUnique); the codes current estimate'),
    ('drop_engine.unique_taper.slope', 0.35, 'server estimate (no retail source)', 'unknown', 'Slope of the unique chance taper above the knee (ItemDrops.TaperUnique); the codes current estimate'),
    ('drop_engine.unique_taper.half', 0.2, 'server estimate (no retail source)', 'unknown', 'Half-saturation of the unique chance taper (ItemDrops.TaperUnique); the codes current estimate'),
    ('drop_engine.unique_density.recovery_flask', 0.12, 'server estimate (no retail source)', 'unknown', 'Chance a unique roll on a life, mana or hybrid flask keeps the roll, so flask uniques stay a small share of all uniques (ItemDrops.UniqueFromCategory); the codes current estimate'),
    ('drop_engine.unique_density.utility_flask', 0.28, 'server estimate (no retail source)', 'unknown', 'Same density chance for utility flasks (ItemDrops.UniqueFromCategory); the codes current estimate'),
    ('drop_engine.unique_density.tincture', 0.12, 'server estimate (no retail source)', 'unknown', 'Same density chance for tinctures (ItemDrops.UniqueFromCategory); the codes current estimate'),
    ('drop_engine.ruthless_uncarved_gemstone_share', 0.35, 'server estimate (no retail source)', 'unknown', 'Share (0..1) of Ruthless gem drops that are Uncarved Gemstones (ItemDrops gem pick); the codes current estimate'),
    ('drop_engine.map_tier_spread.current_pct', 55, 'server estimate (no retail source)', 'unknown', 'Percent of map drops that keep the base tier (ItemDrops.Map); the codes current estimate'),
    ('drop_engine.map_tier_spread.minus1_pct', 25, 'server estimate (no retail source)', 'unknown', 'Percent of map drops one tier below the base tier; the rest (4 percent) drop four or more tiers (ItemDrops.Map); the codes current estimate'),
    ('drop_engine.map_tier_spread.minus2_pct', 11, 'server estimate (no retail source)', 'unknown', 'Percent of map drops two tiers below the base tier (ItemDrops.Map); the codes current estimate'),
    ('drop_engine.map_tier_spread.minus3_pct', 5, 'server estimate (no retail source)', 'unknown', 'Percent of map drops three tiers below the base tier (ItemDrops.Map); the codes current estimate'),
    ('drop_engine.divine_vessel.rarity_scale.normal', 0.025, 'server estimate (no retail source)', 'unknown', 'Divine Vessel chance scale for normal monsters (ItemDrops.DivineVessel); the codes current estimate'),
    ('drop_engine.divine_vessel.rarity_scale.magic', 0.08, 'server estimate (no retail source)', 'unknown', 'Divine Vessel chance scale for magic monsters (ItemDrops.DivineVessel); the codes current estimate'),
    ('drop_engine.divine_vessel.rarity_scale.rare', 0.25, 'server estimate (no retail source)', 'unknown', 'Divine Vessel chance scale for rare monsters (ItemDrops.DivineVessel); the codes current estimate'),
    ('drop_engine.divine_vessel.rarity_scale.unique', 1, 'server estimate (no retail source)', 'unknown', 'Divine Vessel chance scale for unique monsters (ItemDrops.DivineVessel); the codes current estimate'),
    ('drop_engine.pack_cards.share_base', 12, 'server estimate (no retail source)', 'unknown', 'Pack-card share is cards / (this + cards) (ItemDrops.FromMapMods, MapModApply); the codes current estimate'),
    ('drop_engine.pack_cards.chance_scale', 10, 'server estimate (no retail source)', 'unknown', 'Multiplier on the card drop chance for monsters in map packs that drop cards (ItemDrops.FromMapMods, MapModApply); the codes current estimate'),
    ('drop_engine.rare_monster.extra_affix_iiq_pct', 15, 'server estimate (no retail source)', 'unknown', 'Percent item quantity per rare monster affix beyond 2 (UtilityFlasks monster reward factors); the codes current estimate'),
    ('drop_engine.rare_monster.extra_affix_iir_pct', 30, 'server estimate (no retail source)', 'unknown', 'Percent item rarity per rare monster affix beyond 2 (UtilityFlasks monster reward factors); the codes current estimate'),
    ('drop_engine.core_unique_map.default_weight', 0.2, 'server estimate (no retail source)', 'unknown', 'Weight of a core unique map that has no unique_weights row (ItemDrops.BuildUniqueIndex); the codes current estimate');
