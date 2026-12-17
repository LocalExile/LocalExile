-- Cinderswallow Urn: replace the fixed Life-on-kill mod with its 1-of-3 Life/Mana/Energy Shield recovery roll group.
-- (grp = 0 already holds all 10 active 3.29 JunMasterVeiledLocalFlask* mods; mana cost during flask effect was removed
-- in 3.24.0 and has SpawnWeight = 0 in client.db.)
DELETE FROM unique_item_mods
WHERE name = 'Cinderswallow Urn' AND base_type = 'Metadata/Items/Flasks/FlaskUtility14'
  AND implicit = 0 AND mod = 'RecoverMaximumLifeOnKillFlaskEffectUnique__1';

INSERT OR IGNORE INTO unique_item_roll_groups (name, base_type, grp, count, section) VALUES
    ('Cinderswallow Urn', 'Metadata/Items/Flasks/FlaskUtility14', 1, 1, 5);

WITH options(grp, ord, mod) AS (VALUES
    (1, 0, 'RecoverMaximumLifeOnKillFlaskEffectUnique__1'),
    (1, 1, 'RecoverMaximumManaOnKillFlaskEffectUnique__1'),
    (1, 2, 'RecoverMaximumEnergyShieldOnKillFlaskEffectUnique__1')
)
INSERT OR IGNORE INTO unique_item_roll_options (name, base_type, grp, ord, mod)
SELECT 'Cinderswallow Urn', 'Metadata/Items/Flasks/FlaskUtility14', grp, ord, mod FROM options;

-- Rotmother's Mutiny: Amulet13 (Pearlescent Amulet) already grants AllResistancesImplicitAmulet1 as its base implicit,
-- so remove the duplicate explicit copy and replace the fixed Lightning chaos-res mod with its 1-of-3 element roll group.
DELETE FROM unique_item_mods
WHERE name = 'Rotmother''s Mutiny' AND base_type = 'Metadata/Items/Amulets/Amulet13'
  AND implicit = 0
  AND mod IN ('AllResistancesImplicitAmulet1', 'UniqueAmuletChaosResistancePerLightningResistance');

UPDATE unique_item_mods
SET ord = ord - 1
WHERE name = 'Rotmother''s Mutiny' AND base_type = 'Metadata/Items/Amulets/Amulet13'
  AND implicit = 0 AND ord > 0;

INSERT OR IGNORE INTO unique_item_roll_groups (name, base_type, grp, count, section) VALUES
    ('Rotmother''s Mutiny', 'Metadata/Items/Amulets/Amulet13', 0, 1, 5);

WITH options(grp, ord, mod) AS (VALUES
    (0, 0, 'UniqueAmuletChaosResistancePerColdResistance'),
    (0, 1, 'UniqueAmuletChaosResistancePerFireResistance'),
    (0, 2, 'UniqueAmuletChaosResistancePerLightningResistance')
)
INSERT OR IGNORE INTO unique_item_roll_options (name, base_type, grp, ord, mod)
SELECT 'Rotmother''s Mutiny', 'Metadata/Items/Amulets/Amulet13', grp, ord, mod FROM options;

-- Dissolution of the Flesh: remove the bogus Prismatic Jewel duplicate (only Crimson Jewel / JewelStr exists in retail),
-- and point Azyran's Reward divination card at JewelStr.
UPDATE divination_reward_members
SET base_type = 'Metadata/Items/Jewels/JewelStr'
WHERE member_kind = 'unique' AND member_id = 'Dissolution of the Flesh'
  AND base_type = 'Metadata/Items/Jewels/JewelPrismatic';

DELETE FROM unique_item_mods
WHERE name = 'Dissolution of the Flesh' AND base_type = 'Metadata/Items/Jewels/JewelPrismatic';

DELETE FROM unique_items
WHERE name = 'Dissolution of the Flesh' AND base_type = 'Metadata/Items/Jewels/JewelPrismatic';

-- Crown of Eyes: remove the bogus Steel Circlet (HelmetInt7) duplicate, keeping only Hubris Circlet (HelmetInt11).
DELETE FROM divination_reward_members
WHERE member_kind = 'unique' AND member_id = 'Crown of Eyes'
  AND base_type = 'Metadata/Items/Armours/Helmets/HelmetInt7';

DELETE FROM unique_item_mods
WHERE name = 'Crown of Eyes' AND base_type = 'Metadata/Items/Armours/Helmets/HelmetInt7';

DELETE FROM unique_items
WHERE name = 'Crown of Eyes' AND base_type = 'Metadata/Items/Armours/Helmets/HelmetInt7';

-- unique_item_foulborn_mods: align renamed uniques with canonical Words.Text names used by unique_items and
-- unique_item_mods (Words row 1479: Kitava's Hunger / Utula's Hunger; row 145: Ondar's Flight / Victario's Flight).
UPDATE unique_item_foulborn_mods
SET name = 'Kitava''s Hunger'
WHERE name = 'Utula''s Hunger';

UPDATE unique_item_foulborn_mods
SET name = 'Ondar''s Flight'
WHERE name = 'Victario''s Flight';

-- effect_skills: update stale DeathAura note (DeathsOath.cs scales DoT/chaos/aura/area/supports/DoT multi).
UPDATE effect_skills
SET note = 'Death Aura (Death''s Oath): chaos DoT aura within 30 cells, scaling with aura effect, chaos/DoT/area increases, supports and DoT multi (DeathsOath.cs).'
WHERE effect = 'DeathAura';
