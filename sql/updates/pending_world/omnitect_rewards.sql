-- The primary drop is one belt, flask, amulet, jewel or Vial. Room bonuses roll separately.
-- 3.29 observations 1439–1760 in "Roomba" (n = 322) agree with the rounded primary shares in
-- https://www.poewiki.net/wiki/The_Vaal_Omnitect for 3.24–3.28. Model the conditional Vial
-- split with Mods 16766–16792 at tier 3 (sum 9932) as in the log, including both rare Vials.
-- https://docs.google.com/spreadsheets/d/11R83C1Fe88CVMWLRjlfX_IyNcPLSrhkx9HAo6pO2EXU/edit#gid=69235479
DELETE FROM drop_boss_pools
WHERE boss_id = 'Metadata/Monsters/LeagueIncursion/VaalSaucerBoss'
  AND (pool_group = 'guaranteed_unique'
    OR (pool_group = 'independent' AND item_id LIKE 'Metadata/Items/Currency/CurrencyIncursionVial%'));

WITH prizes(item_id, kind, weight) AS (
    VALUES
        ('String of Servitude', 'unique', 46),
        ('Soul Catcher', 'unique', 20),
        ('Sacrificial Heart', 'unique', 4),
        ('Tempered Flesh', 'unique', 7),
        ('Tempered Spirit', 'unique', 7),
        ('Tempered Mind', 'unique', 7),
        ('Metadata/Items/Currency/CurrencyIncursionVialBossJewel', 'currency', 9.0 * 2815 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialHealing', 'currency', 9.0 * 1689 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialLightning', 'currency', 9.0 * 1689 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialFire', 'currency', 9.0 * 1689 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialTrap', 'currency', 9.0 * 804 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialMinion', 'currency', 9.0 * 1005 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialPoison', 'currency', 9.0 * 201 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialBossAmulet', 'currency', 9.0 * 20 / 9932),
        ('Metadata/Items/Currency/CurrencyIncursionVialBossFlask', 'currency', 9.0 * 20 / 9932)
)
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, confidence, source, notes)
SELECT 'Metadata/Monsters/LeagueIncursion/VaalSaucerBoss', 'guaranteed_unique', item_id, kind, weight,
       'estimated', 'poewiki-3.28 + Roomba-3.29', 'One primary Omnitect drop'
FROM prizes;

-- String of Servitude replaces the base implicit. Its hidden requirement reduction applies
-- even when the corrupted implicit would normally require a high-level character.
UPDATE unique_items SET roll_corrupted_implicit = 1
WHERE name = 'String of Servitude' AND base_type = 'Metadata/Items/Belts/Belt4';

DELETE FROM unique_item_ranges
WHERE name = 'String of Servitude' AND base_type = 'Metadata/Items/Belts/Belt4'
  AND mod = 'AllResistancesUniqueBelt10';

UPDATE unique_item_mods SET mod = 'ReducedLevelRequirementUnique__2_'
WHERE name = 'String of Servitude' AND base_type = 'Metadata/Items/Belts/Belt4'
  AND mod = 'AllResistancesUniqueBelt10';
