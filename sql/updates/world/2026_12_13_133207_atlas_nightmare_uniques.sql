-- 3.29 Nightmare boss exclusives. Replace only the mismatched independent rows.
-- The 5% estimates for the other maps use Sanctuary's community sample as a proxy.
DELETE FROM drop_boss_pools
WHERE pool_group = 'independent' AND item_kind = 'unique'
  AND (boss_id, item_id) IN (
    ('Metadata/Monsters/LeagueSanctum/Boss/Lycia2BossMap', 'Ynda''s Stand'),
    ('Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpeditionMap', 'The Arkhon''s Tools'),
    ('Metadata/Monsters/LeagueHeist/Boss/UnbreakableMk1Map', 'Squirming Terror'),
    ('Metadata/Monsters/UnholyTrio/UnholyTrioMapUber', 'The Arkhon''s Tools'),
    ('Metadata/Monsters/LeagueBetrayal/BetrayalCatarinaMapBoss', 'Ynda''s Stand')
  );

INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, confidence, source, notes)
VALUES
('Metadata/Monsters/LeagueSanctum/Boss/Lycia2BossMap', 'independent', 'The Dark Seer', 'unique', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701190', 'Sanctuary'),
('Metadata/Monsters/LeagueSanctum/Boss/Lycia2BossMap', 'independent', 'Unholy Accomplice', 'unique', 0.005, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701190', 'Sanctuary. Estimate within the reported <1%. Also has non-Nightmare sources.'),
('Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpeditionMap', 'independent', 'Manastorm', 'unique', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701149', 'Citadel'),
('Metadata/Monsters/LeagueHeist/Boss/UnbreakableMk1Map', 'independent', 'Yoke of Suffering', 'unique', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701151', 'Fortress'),
('Metadata/Monsters/UnholyTrio/UnholyTrioMapUber', 'independent', 'Malachai''s Mark', 'unique', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701150', 'Abomination'),
('Metadata/Monsters/LeagueBetrayal/BetrayalCatarinaMapBoss', 'independent', 'Wraithlord', 'unique', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701147', 'Ziggurat');

-- Keep direct card and foil rewards. Only exclude the five from natural rolls and chancing.
UPDATE unique_items SET encounter_only = 1
WHERE name IN ('The Dark Seer', 'Manastorm', 'Yoke of Suffering', 'Malachai''s Mark', 'Wraithlord');

-- Client Mods 14152-14154. Each variant has two of the three per-level mods.
-- The three variants share a base and item identity. Equal shares are an estimate.
INSERT INTO unique_item_variants (name, base_type, variant, weight)
SELECT name, base_type, variant, 1 FROM unique_items
CROSS JOIN (SELECT 'Life Mana' AS variant UNION ALL SELECT 'Life ES' UNION ALL SELECT 'Mana ES')
WHERE name = 'The Dark Seer';

INSERT INTO unique_item_variant_mods (name, base_type, variant, ord, mod)
SELECT name, base_type, variant, ord, mod
FROM unique_item_variants JOIN (
  SELECT 'Life Mana' AS variant, 0 AS ord, 'LifePerLevelUnique__1' AS mod
  UNION ALL SELECT 'Life Mana', 1, 'ManaPerLevelUnique__1'
  UNION ALL SELECT 'Life ES', 0, 'LifePerLevelUnique__1'
  UNION ALL SELECT 'Life ES', 1, 'EnergyShieldPerLevelUnique__1'
  UNION ALL SELECT 'Mana ES', 0, 'ManaPerLevelUnique__1'
  UNION ALL SELECT 'Mana ES', 1, 'EnergyShieldPerLevelUnique__1'
) USING (variant)
WHERE name = 'The Dark Seer';
