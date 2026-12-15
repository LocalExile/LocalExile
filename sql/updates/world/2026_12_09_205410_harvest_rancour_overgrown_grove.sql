-- 3.29.0 Harvest: the Tier 4 Harvest bosses (Janaar, Namharim, Ersi) in the Overgrown Grove Atlas anomaly drop Crystallised
-- Rancour with a "very high chance". Source: poewiki Crystallised_Rancour / Overgrown_Grove + project tracker (Harvest).
-- The percent chance is ESTIMATED: the wiki gives no number.
INSERT OR IGNORE INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('harvest.overgrown_grove.rancour_chance_pct', 80, 'poewiki Crystallised Rancour ("very high chance"); value ESTIMATED', 'estimated', 'Percent chance per Tier 4 grove monster kill in the Overgrown Grove of a Crystallised Rancour, HarvestLifeforce.Drops');
