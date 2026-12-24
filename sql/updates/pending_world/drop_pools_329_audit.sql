-- Drop-pool audit of every mechanic (3.29.3): no source gives an item that 3.29 retired, disabled or never dropped.
-- Evidence: poewiki item pages and the 3.16.0-3.29.0 patch notes. Items that only 3.30.0 retired (scarabs, Incursion
-- vials, Sacrifice and Mortal fragments, Orb of Binding, ...) stay enabled.

-- 1. Category pools (Ultimatum, Simulacrum, Delirium mirrors, strongboxes, generic divination cards).
-- Breach Splinters, Blessings and Breachstones: 3.28.0 (a Breachstone is only a vendor swap for a Hivebrain Gland).
UPDATE drop_item_weights SET enabled = 0 WHERE enabled = 1 AND category = 'breachstone' AND item_id IN (
    'Metadata/Items/Currency/CurrencyBreachChaosShard', 'Metadata/Items/Currency/CurrencyBreachColdShard',
    'Metadata/Items/Currency/CurrencyBreachFireShard', 'Metadata/Items/Currency/CurrencyBreachLightningShard',
    'Metadata/Items/Currency/CurrencyBreachPhysicalShard', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueChaos',
    'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueCold', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueFire',
    'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueLightning', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniquePhysical',
    'Metadata/Items/MapFragments/CurrencyBreachFragmentChaos', 'Metadata/Items/MapFragments/CurrencyBreachFragmentChaos5',
    'Metadata/Items/MapFragments/CurrencyBreachFragmentCold', 'Metadata/Items/MapFragments/CurrencyBreachFragmentCold5',
    'Metadata/Items/MapFragments/CurrencyBreachFragmentFire', 'Metadata/Items/MapFragments/CurrencyBreachFragmentFire5',
    'Metadata/Items/MapFragments/CurrencyBreachFragmentLightning', 'Metadata/Items/MapFragments/CurrencyBreachFragmentLightning5',
    'Metadata/Items/MapFragments/CurrencyBreachFragmentPhysical', 'Metadata/Items/MapFragments/CurrencyBreachFragmentPhysical5');
-- Unrelenting Timeless Emblems: 3.29.0.
UPDATE drop_item_weights SET enabled = 0 WHERE enabled = 1 AND category = 'legion-splinter' AND item_id IN (
    'Metadata/Items/MapFragments/CurrencyLegionFragmentEternalUber', 'Metadata/Items/MapFragments/CurrencyLegionFragmentKaruiUber',
    'Metadata/Items/MapFragments/CurrencyLegionFragmentMarakethUber', 'Metadata/Items/MapFragments/CurrencyLegionFragmentTemplarUber',
    'Metadata/Items/MapFragments/CurrencyLegionFragmentVaalUber');
-- Runegraft of the Gauche was never in the game.
UPDATE drop_item_weights SET enabled = 0 WHERE enabled = 1 AND category = 'runegraft' AND item_id IN (
    'Metadata/Items/Currency/RunegraftOffhandInvert');
-- Deafening Essences come from the vendor upgrade or a corrupted monolith, the four corruption-only essences from a
-- corrupted monolith. Essence of Desolation left with the Mirage league (3.28.0l).
UPDATE drop_item_weights SET enabled = 0 WHERE enabled = 1 AND category = 'essence' AND item_id IN (
    'Metadata/Items/Currency/CurrencyEssenceAnger6', 'Metadata/Items/Currency/CurrencyEssenceAnguish4',
    'Metadata/Items/Currency/CurrencyEssenceContempt7', 'Metadata/Items/Currency/CurrencyEssenceDelirium1',
    'Metadata/Items/Currency/CurrencyEssenceDoubt5', 'Metadata/Items/Currency/CurrencyEssenceDread3',
    'Metadata/Items/Currency/CurrencyEssenceEnvy3', 'Metadata/Items/Currency/CurrencyEssenceFaridun1',
    'Metadata/Items/Currency/CurrencyEssenceFear6', 'Metadata/Items/Currency/CurrencyEssenceGreed7',
    'Metadata/Items/Currency/CurrencyEssenceHatred7', 'Metadata/Items/Currency/CurrencyEssenceHorror1',
    'Metadata/Items/Currency/CurrencyEssenceHysteria1', 'Metadata/Items/Currency/CurrencyEssenceInsanity1',
    'Metadata/Items/Currency/CurrencyEssenceLoathing4', 'Metadata/Items/Currency/CurrencyEssenceMisery3',
    'Metadata/Items/Currency/CurrencyEssenceRage5', 'Metadata/Items/Currency/CurrencyEssenceScorn3',
    'Metadata/Items/Currency/CurrencyEssenceSorrow6', 'Metadata/Items/Currency/CurrencyEssenceSpite4',
    'Metadata/Items/Currency/CurrencyEssenceSuffering5', 'Metadata/Items/Currency/CurrencyEssenceTorment6',
    'Metadata/Items/Currency/CurrencyEssenceWoe7', 'Metadata/Items/Currency/CurrencyEssenceWrath5',
    'Metadata/Items/Currency/CurrencyEssenceZeal4');
-- Birth of the Three (3.0.0), Blessing of God (3.15.0), and three cards that were never in the game. Only their drops
-- stop: a set that a player already holds can still be exchanged.
UPDATE drop_item_weights SET enabled = 0 WHERE enabled = 1 AND category = 'card' AND item_id IN (
    'Metadata/Items/DivinationCards/DivinationCardBirthOfTheThree', 'Metadata/Items/DivinationCards/DivinationCardBlessingOfGod',
    'Metadata/Items/DivinationCards/DivinationCardLuckOfTheVaal', 'Metadata/Items/DivinationCards/DivinationCardTheDevastator',
    'Metadata/Items/DivinationCards/DivinationCardTreasuresOfTheVaal');

-- 2. Currency. Cartographer's Chisel and Orb of Horizons: 3.28.0.
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'mercenary_rucksack' AND entry_id IN (
    'MapQuality');
DELETE FROM heist_curio_rewards WHERE name IN ('Cartographer''s Chisel', 'Orb of Horizons');
-- League and atlas source rows of the same families, and of the ones below.
-- Harbingers left the core game in 3.28.0, so nothing in that source can drop.
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Harbinger';
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Breach' AND currency_id IN (
    'Metadata/Items/Currency/CurrencyBreachChaosShard', 'Metadata/Items/Currency/CurrencyBreachColdShard',
    'Metadata/Items/Currency/CurrencyBreachFireShard', 'Metadata/Items/Currency/CurrencyBreachLightningShard',
    'Metadata/Items/Currency/CurrencyBreachPhysicalShard', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueChaos',
    'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueCold', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueFire',
    'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueLightning', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniquePhysical');
-- Omens of Resurgence, Bequeathal, Revenge and Acceleration: Trial of the Ancestors only (3.23.0).
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Ritual' AND currency_id IN (
    'Metadata/Items/Currency/AncestralOmenOnCriticalLifeRecoupLife', 'Metadata/Items/Currency/AncestralOmenOnDeathGemsGainExperience',
    'Metadata/Items/Currency/AncestralOmenOnDeathNearbyEnemiesMoreDamage', 'Metadata/Items/Currency/AncestralOmenOnLevelingUpSpawnAccelerationShrine');
-- Retired Delirium Orbs (3.16.0-3.29.0).
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Delirium' AND currency_id IN (
    'Metadata/Items/Currency/CurrencyAfflictionOrbAbyss', 'Metadata/Items/Currency/CurrencyAfflictionOrbBreach',
    'Metadata/Items/Currency/CurrencyAfflictionOrbFossils', 'Metadata/Items/Currency/CurrencyAfflictionOrbIncubators',
    'Metadata/Items/Currency/CurrencyAfflictionOrbLabyrinth', 'Metadata/Items/Currency/CurrencyAfflictionOrbMetamorphosis',
    'Metadata/Items/Currency/CurrencyAfflictionOrbPerandus', 'Metadata/Items/Currency/CurrencyAfflictionOrbTalismans');
-- Essence of Desolation: 3.28.0l.
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Essence' AND currency_id IN (
    'Metadata/Items/Currency/CurrencyEssenceFaridun1');
-- Oil Extractor: 3.25.0.
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Blight' AND currency_id IN (
    'Metadata/Items/Currency/CurrencyExtractOil');
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'blight_oils' AND entry_id IN (
    'Metadata/Items/Currency/CurrencyExtractOil');
-- Alchemical Resonators: 3.16.0.
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Delve' AND currency_id IN (
    'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade1', 'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade2',
    'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade3', 'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade4');
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'delve_resonators' AND entry_id IN (
    'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade1', 'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade2',
    'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade3', 'Metadata/Items/Delve/DelveStackableSocketableCurrencyUpgrade4');
-- Never in the game.
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Kalguur' AND currency_id IN (
    'Metadata/Items/Currency/RunegraftOffhandInvert');
-- Veiled Scarab: only the 3.24.0 conversion of Sextants and old Scarabs gave it.
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'league' AND source_id = 'Betrayal' AND currency_id IN (
    'Metadata/Items/Currency/CurrencyStackedScarab');
-- Maven's Invitations: 3.24.0, Kirac opens them once the bosses are witnessed.
UPDATE drop_currency_sources SET enabled = 0 WHERE enabled = 1 AND source_kind = 'atlas' AND source_id = 'EndgameInvitation' AND currency_id IN (
    'Metadata/Items/MapFragments/Maven/MavenMapAtlas5New', 'Metadata/Items/MapFragments/Maven/MavenMapVoid1New',
    'Metadata/Items/MapFragments/Maven/MavenMapVoid2New', 'Metadata/Items/MapFragments/Maven/MavenMapVoid3New',
    'Metadata/Items/MapFragments/Maven/MavenMapVoid4New', 'Metadata/Items/MapFragments/Maven/MavenMapVoid5New',
    'Metadata/Items/MapFragments/Maven/MavenMapVoid6New');
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'maven_and_eldritch_invitations' AND entry_id IN (
    'Metadata/Items/MapFragments/Maven/MavenMapAtlas5New', 'Metadata/Items/MapFragments/Maven/MavenMapVoid1New',
    'Metadata/Items/MapFragments/Maven/MavenMapVoid2New', 'Metadata/Items/MapFragments/Maven/MavenMapVoid3New',
    'Metadata/Items/MapFragments/Maven/MavenMapVoid4New', 'Metadata/Items/MapFragments/Maven/MavenMapVoid5New',
    'Metadata/Items/MapFragments/Maven/MavenMapVoid6New');

-- 3. Reward pools.
-- Incubators: 3.29.0. Charged, Enriched and Pure Breachstones: 3.21.0 (a legacy policy belongs to the opt-in mod).
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id IN ('legion_incubators', 'breach_hive_legacy_breachstones');
-- Legion monoliths: Harbinger (8), Breach (9) and fossil (14) icons. Blight chests: Breach and Harbinger.
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'legion_reward_icons' AND entry_id IN (
    '14', '8', '9');
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'blight_chest_categories' AND entry_id IN (
    'Breach', 'Harbinger');
-- Memories of Alva, Einhar, Kirac and Niko: 3.26.0. The idols are from the Legacy of Phrecia event.
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'atlas_memories_and_idols' AND entry_id IN (
    'Metadata/Items/MemoryLines/MemoryLineAlva', 'Metadata/Items/MemoryLines/MemoryLineEinhar',
    'Metadata/Items/MemoryLines/MemoryLineKirac', 'Metadata/Items/MemoryLines/MemoryLineNiko',
    'Metadata/Items/Relics/AtlasRelic1x1', 'Metadata/Items/Relics/AtlasRelic1x2',
    'Metadata/Items/Relics/AtlasRelic1x3', 'Metadata/Items/Relics/AtlasRelic2x1',
    'Metadata/Items/Relics/AtlasRelic2x2', 'Metadata/Items/Relics/AtlasRelic3x1');
-- Loyalty, Makanga, Honoured and other Trial of the Ancestors Tattoos (3.23.0), Forbidden Tattoos (3.28 event).
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'karui_tattoos' AND entry_id IN (
    'Metadata/Items/Currency/AncestralTattooArohongui6', 'Metadata/Items/Currency/AncestralTattooArohongui7',
    'Metadata/Items/Currency/AncestralTattooHinekora6', 'Metadata/Items/Currency/AncestralTattooHinekora7',
    'Metadata/Items/Currency/AncestralTattooKitava6', 'Metadata/Items/Currency/AncestralTattooKitava7',
    'Metadata/Items/Currency/AncestralTattooNgamahu6', 'Metadata/Items/Currency/AncestralTattooNgamahu7',
    'Metadata/Items/Currency/AncestralTattooRamako6', 'Metadata/Items/Currency/AncestralTattooRamako7',
    'Metadata/Items/Currency/AncestralTattooRongokurai6', 'Metadata/Items/Currency/AncestralTattooRongokurai7',
    'Metadata/Items/Currency/AncestralTattooSpecialNotableDex1', 'Metadata/Items/Currency/AncestralTattooSpecialNotableDex2',
    'Metadata/Items/Currency/AncestralTattooSpecialNotableDex3', 'Metadata/Items/Currency/AncestralTattooSpecialNotableInt1',
    'Metadata/Items/Currency/AncestralTattooSpecialNotableInt2', 'Metadata/Items/Currency/AncestralTattooSpecialNotableInt3',
    'Metadata/Items/Currency/AncestralTattooSpecialNotableStr1', 'Metadata/Items/Currency/AncestralTattooSpecialNotableStr2',
    'Metadata/Items/Currency/AncestralTattooSpecialNotableStr3', 'Metadata/Items/Currency/AncestralTattooSpecialSmallNode1',
    'Metadata/Items/Currency/AncestralTattooSpecialSmallNode2', 'Metadata/Items/Currency/AncestralTattooSpecialSmallNode3',
    'Metadata/Items/Currency/AncestralTattooSpecialSmallNode4', 'Metadata/Items/Currency/AncestralTattooSpecialSmallNode5',
    'Metadata/Items/Currency/AncestralTattooSpecialSmallNode6', 'Metadata/Items/Currency/AncestralTattooSpecialSmallNode7',
    'Metadata/Items/Currency/AncestralTattooSpecialSmallNode8', 'Metadata/Items/Currency/AncestralTattooSpecialUnique1',
    'Metadata/Items/Currency/AncestralTattooSpecialUnique2', 'Metadata/Items/Currency/AncestralTattooSpecialUnique6',
    'Metadata/Items/Currency/AncestralTattooSpecialUnique7Duelist', 'Metadata/Items/Currency/AncestralTattooSpecialUnique7Marauder',
    'Metadata/Items/Currency/AncestralTattooSpecialUnique7Ranger', 'Metadata/Items/Currency/AncestralTattooSpecialUnique7Scion',
    'Metadata/Items/Currency/AncestralTattooSpecialUnique7Shadow', 'Metadata/Items/Currency/AncestralTattooSpecialUnique7Templar',
    'Metadata/Items/Currency/AncestralTattooSpecialUnique7Witch', 'Metadata/Items/Currency/AncestralTattooTasalio6',
    'Metadata/Items/Currency/AncestralTattooTasalio7', 'Metadata/Items/Currency/AncestralTattooTawhoa6',
    'Metadata/Items/Currency/AncestralTattooTawhoa7', 'Metadata/Items/Currency/AncestralTattooTukohama6',
    'Metadata/Items/Currency/AncestralTattooTukohama7', 'Metadata/Items/Currency/AncestralTattooValako6',
    'Metadata/Items/Currency/AncestralTattooValako7');
-- Sanctified Relics: Sanctum league only (3.20.0), not added back with the Forbidden Sanctum in 3.22.0.
UPDATE drop_reward_pools SET enabled = 0 WHERE enabled = 1 AND pool_id = 'sanctum_relics' AND entry_id IN (
    'Metadata/Items/Relics/SanctumSpecialRelic1', 'Metadata/Items/Relics/SanctumSpecialRelic2',
    'Metadata/Items/Relics/SanctumSpecialRelic3');
-- Port quotas of Riben Fell, Pondium and Kalguur: the random-unique cards of section 6 were the only source of Ynda's
-- Stand, and Cadigan's Authority had none. The rates are the wiki's 3.28 samples (11 of 165 and 7 of 144 quotas).
INSERT OR IGNORE INTO drop_reward_pools
    (pool_id, entry_id, weight, min_level, min_stack, max_stack, enabled, source, notes, confidence, entry_kind)
VALUES ('settlers_shipping_special_uniques', 'Ynda''s Stand', 6.6, 52, 1, 1, 1,
    'poewiki Ynda''s Stand: 11 of 165 completed quotas to Riben Fell, Pondium and Kalguur in 3.28',
    'ports=RibenFell,Pondium,Kalguuran' || char(59) || 'quota=1', 'estimated', 'unique');
INSERT OR IGNORE INTO drop_reward_pools
    (pool_id, entry_id, weight, min_level, min_stack, max_stack, enabled, source, notes, confidence, entry_kind)
VALUES ('settlers_shipping_special_uniques', 'Cadigan''s Authority', 5, 62, 1, 1, 1,
    'poewiki Cadigan''s Authority: 7 of 144 completed quotas to Riben Fell, Pondium and Kalguur in 3.28',
    'ports=RibenFell,Pondium,Kalguuran' || char(59) || 'quota=1', 'estimated', 'unique');

-- 4. Breachlords no longer drop Blessings (3.28.0).
UPDATE drop_boss_pools SET enabled = 0 WHERE enabled = 1 AND pool_group = 'guaranteed_currency' AND item_id IN (
    'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueChaos', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueCold',
    'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueFire', 'Metadata/Items/Currency/CurrencyBreachUpgradeUniqueLightning',
    'Metadata/Items/Currency/CurrencyBreachUpgradeUniquePhysical');

-- 5. Unique items.
-- Cloak of Tawm'r Isley drops only in Riker's Transportation reward room, Coruscating Elixir comes only from The Dragon,
-- and Combat Focus is a vendor recipe since 3.20.0 (its other two bases are encounter-only already).
UPDATE unique_items SET encounter_only = 1 WHERE encounter_only = 0 AND name IN (
    'Cloak of Tawm''r Isley', 'Combat Focus', 'Coruscating Elixir');
-- Drillneck is a Penetrating Arrow Quiver of the current bases since 3.17.0.
INSERT OR IGNORE INTO unique_items
    (name, base_type, item_level, corrupted, own_implicits, mirrored, influences, fractured,
    encounter_only, jewel_limit, enabled, encounter_item_level_bonus, roll_corrupted_implicit)
SELECT name, 'Metadata/Items/Quivers/QuiverNew5', item_level, corrupted, own_implicits, mirrored, influences, fractured,
    encounter_only, jewel_limit, enabled, encounter_item_level_bonus, roll_corrupted_implicit
FROM unique_items WHERE name = 'Drillneck' AND base_type = 'Metadata/Items/Quivers/Quiver12';
UPDATE unique_item_mods SET base_type = 'Metadata/Items/Quivers/QuiverNew5' WHERE name = 'Drillneck' AND base_type = 'Metadata/Items/Quivers/Quiver12';
DELETE FROM unique_items WHERE name = 'Drillneck' AND base_type = 'Metadata/Items/Quivers/Quiver12';
UPDATE divination_reward_members SET base_type = 'Metadata/Items/Quivers/QuiverNew5'
    WHERE member_id = 'Drillneck' AND base_type = 'Metadata/Items/Quivers/Quiver12';
-- Replicas removed from the game: Heist replica rewards skip a Replica with no weight.
UPDATE unique_weights SET weight = 0, ruthless_weight = 0, source = 'retired by 3.29', confidence = 'verified' WHERE name IN (
    'Replica Blood Sacrifice', 'Replica Cheap Construction', 'Replica Conqueror''s Efficiency',
    'Replica Forbidden Shako', 'Replica Fragile Bloom', 'Replica Hotheaded',
    'Replica Pure Talent', 'Replica Soul Taker', 'Replica Unstable Payload');
-- The Shroud of the Lightless with one Abyssal Socket: 3.21.0.
UPDATE unique_item_variants SET weight = 0 WHERE name = 'Shroud of the Lightless' AND variant = 'One Abyssal Socket';

-- 6. Divination card rewards: members that are not on the card's outcome list and that 3.29 cannot give.
-- The random-reward cards were generated before the unique audits made these names encounter-only.
-- One rule for the cards that give a random unique or influenced item: 434 of the 583 members this section
-- removes. Squirming Terror stays where the card page lists it.
DELETE FROM divination_reward_members WHERE member_kind = 'unique' AND member_id <> 'Squirming Terror' AND card_id IN (
    'Metadata/Items/DivinationCards/DivinationCardArroganceOfTheVaal', 'Metadata/Items/DivinationCards/DivinationCardAtzirisArsenal',
    'Metadata/Items/DivinationCards/DivinationCardBlindVenture', 'Metadata/Items/DivinationCards/DivinationCardCostlyCurio',
    'Metadata/Items/DivinationCards/DivinationCardFatefulMeeting', 'Metadata/Items/DivinationCards/DivinationCardGlimmerOfHope',
    'Metadata/Items/DivinationCards/DivinationCardHeterochromia', 'Metadata/Items/DivinationCards/DivinationCardHope',
    'Metadata/Items/DivinationCards/DivinationCardHubris', 'Metadata/Items/DivinationCards/DivinationCardJackInTheBox',
    'Metadata/Items/DivinationCards/DivinationCardMatryoshka', 'Metadata/Items/DivinationCards/DivinationCardPrejudice',
    'Metadata/Items/DivinationCards/DivinationCardTheBody', 'Metadata/Items/DivinationCards/DivinationCardTheCache',
    'Metadata/Items/DivinationCards/DivinationCardTheDungeonMaster', 'Metadata/Items/DivinationCards/DivinationCardTheEyeOfTheDragon',
    'Metadata/Items/DivinationCards/DivinationCardTheForgottenTreasure', 'Metadata/Items/DivinationCards/DivinationCardTheGarishPower',
    'Metadata/Items/DivinationCards/DivinationCardTheGentleman', 'Metadata/Items/DivinationCards/DivinationCardThePenitent',
    'Metadata/Items/DivinationCards/DivinationCardTheShepherdsSandals', 'Metadata/Items/DivinationCards/DivinationCardTheWretched',
    'Metadata/Items/DivinationCards/DivinationCardTimeLostRelic')
    AND EXISTS (SELECT 1 FROM unique_items u WHERE u.name = divination_reward_members.member_id
        AND u.base_type = divination_reward_members.base_type AND u.encounter_only = 1);
-- Old Quivers (3.17.0), Carved, Engraved and Imbued Wand (3.27.0) and the Mechalarm Belt (3.24.0) of every card.
DELETE FROM divination_reward_members WHERE member_kind = 'base' AND member_id IN (
    'Metadata/Items/Belts/BeltE2', 'Metadata/Items/Quivers/Quiver1',
    'Metadata/Items/Quivers/Quiver10', 'Metadata/Items/Quivers/Quiver11',
    'Metadata/Items/Quivers/Quiver12', 'Metadata/Items/Quivers/Quiver13',
    'Metadata/Items/Quivers/Quiver2', 'Metadata/Items/Quivers/Quiver3',
    'Metadata/Items/Quivers/Quiver4', 'Metadata/Items/Quivers/Quiver5',
    'Metadata/Items/Quivers/Quiver6', 'Metadata/Items/Quivers/Quiver7',
    'Metadata/Items/Quivers/Quiver8', 'Metadata/Items/Quivers/Quiver9',
    'Metadata/Items/Weapons/OneHandWeapons/Wands/Wand13', 'Metadata/Items/Weapons/OneHandWeapons/Wands/Wand3',
    'Metadata/Items/Weapons/OneHandWeapons/Wands/Wand8');
-- The retired cards out of The Gambler and The Void.
DELETE FROM divination_reward_members WHERE member_id IN (
    'Metadata/Items/DivinationCards/DivinationCardBirthOfTheThree', 'Metadata/Items/DivinationCards/DivinationCardBlessingOfGod',
    'Metadata/Items/DivinationCards/DivinationCardLuckOfTheVaal', 'Metadata/Items/DivinationCards/DivinationCardTheDevastator',
    'Metadata/Items/DivinationCards/DivinationCardTreasuresOfTheVaal');
-- Auspicious Ambitions.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardAuspiciousAmbitions' AND member_kind = 'base' AND member_id IN (
    'Metadata/Items/Armours/Shields/ShieldDexE1', 'Metadata/Items/Armours/Shields/ShieldIntE1',
    'Metadata/Items/Armours/Shields/ShieldStrE1', 'Metadata/Items/Weapons/OneHandWeapons/Claws/ClawE1',
    'Metadata/Items/Weapons/OneHandWeapons/Daggers/DaggerE1', 'Metadata/Items/Weapons/OneHandWeapons/Daggers/RuneDaggerE1',
    'Metadata/Items/Weapons/OneHandWeapons/OneHandAxes/OneHandAxeE1', 'Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/OneHandMaceE1',
    'Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSwordE1', 'Metadata/Items/Weapons/OneHandWeapons/Wands/WandE1',
    'Metadata/Items/Weapons/TwoHandWeapons/Bows/BowE1', 'Metadata/Items/Weapons/TwoHandWeapons/Staves/StaffE1',
    'Metadata/Items/Weapons/TwoHandWeapons/Staves/WarstaffE1', 'Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxeE1',
    'Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMaceE1', 'Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSwordE1');
-- Azyran's Reward.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardAzyransReward' AND member_kind = 'unique' AND member_id IN (
    'Bound By Destiny', 'Dissolution of the Flesh', 'Emperor''s Mastery', 'Sublime Vision',
    'The Light of Meaning', 'The Perandus Pact');
-- Doedre's Madness.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardDoedresMadness' AND member_kind = 'unique' AND member_id IN (
    'Doedre''s Malevolence');
-- Emperor's Luck.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardEmperorsLuck' AND member_kind = 'base' AND member_id IN (
    'Metadata/Items/Currency/CurrencyAddModToRareShard', 'Metadata/Items/Currency/CurrencyBreachChaosShard',
    'Metadata/Items/Currency/CurrencyBreachColdShard', 'Metadata/Items/Currency/CurrencyBreachFireShard',
    'Metadata/Items/Currency/CurrencyBreachLightningShard', 'Metadata/Items/Currency/CurrencyBreachPhysicalShard',
    'Metadata/Items/Currency/CurrencyLegionEternalEmpireShard', 'Metadata/Items/Currency/CurrencyLegionKaruiShard',
    'Metadata/Items/Currency/CurrencyLegionMarakethShard', 'Metadata/Items/Currency/CurrencyLegionTemplarShard',
    'Metadata/Items/Currency/CurrencyLegionVaalShard', 'Metadata/Items/Currency/CurrencyRemoveModShard',
    'Metadata/Items/Currency/CurrencyRerollMapType', 'Metadata/Items/Currency/CurrencyRerollMapTypeShard',
    'Metadata/Items/Currency/CurrencyRerollRareShard', 'Metadata/Items/Currency/CurrencyRerollUniqueShard',
    'Metadata/Items/Currency/CurrencyStrongboxQualityShard', 'Metadata/Items/Currency/CurrencyUpgradeMagicToRareShard',
    'Metadata/Items/Currency/CurrencyUpgradeMapTierShard', 'Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSocketsShard');
-- Lysah's Respite.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardLysahsRespite' AND member_kind = 'unique' AND member_id IN (
    'Eternal Damnation');
-- Matryoshka.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardMatryoshka' AND member_kind = 'unique' AND member_id IN (
    'Squirming Terror');
-- Mitts.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardMitts' AND member_kind = 'unique' AND member_id IN (
    'Demigod''s Touch');
-- The Admirer.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheAdmirer' AND member_kind = 'unique' AND member_id IN (
    'Atziri''s Mirror', 'Atziri''s Reign', 'Doryani''s Catalyst', 'Doryani''s Invitation');
-- The Aesthete.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheAesthete' AND member_kind = 'unique' AND member_id IN (
    'Shavronne''s Gambit');
-- The Breach.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheBreach' AND member_kind = 'unique' AND member_id IN (
    'The Hidden Blade');
-- The Calling.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheCalling' AND member_kind = 'unique' AND member_id IN (
    'The Dark Seer');
-- The Encroaching Darkness.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheEncroachingDarkness' AND member_kind = 'map' AND member_id IN (
    'Altered Distant Memory', 'Augmented Distant Memory', 'Cortex', 'Doryani''s Machinarium',
    'Infused Beachhead', 'Rewritten Distant Memory', 'The Beachhead', 'The Perandus Manor',
    'The Tower of Ordeals', 'The Vinktar Square', 'Twisted Distant Memory');
-- The Forward Gaze.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheForwardGaze' AND member_kind = 'unique' AND member_id IN (
    'Replica Blood Sacrifice', 'Replica Cheap Construction', 'Replica Conqueror''s Efficiency', 'Replica Forbidden Shako',
    'Replica Fragile Bloom', 'Replica Hotheaded', 'Replica Pure Talent', 'Replica Soul Taker',
    'Replica Unstable Payload');
-- The Journey.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheJourney' AND member_kind = 'base' AND member_id IN (
    'Metadata/Items/Currency/AncestralTattooSpecialUnique6');
-- The Leviathan.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheLeviathan' AND member_kind = 'unique' AND member_id IN (
    'Grace of the Goddess');
-- The Mercenary.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheMercenary' AND member_kind = 'unique' AND member_id IN (
    'Demigod''s Beacon');
-- The Standoff.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheStandoff' AND member_kind = 'unique' AND member_id IN (
    'The Retch');
-- The Tower.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardTheTower' AND member_kind = 'unique' AND member_id IN (
    'The Burden of Shadows');
-- Three Voices.
DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardThreeVoices' AND member_kind = 'base' AND member_id IN (
    'Metadata/Items/Currency/CurrencyEssenceFaridun1');

-- 7. Loot constants nothing reads any more.
DELETE FROM loot_constants WHERE key IN (
    'breach.legacy_breachstone.chance', 'harbinger.shard.ancient.max_stack',
    'harbinger.shard.ancient.min_stack', 'harbinger.shard.ancient.weight',
    'harbinger.shard.binding.max_stack', 'harbinger.shard.binding.min_stack',
    'harbinger.shard.binding.weight', 'legion.breach_pool.weight.blessing',
    'legion.breach_pool.weight.flesh_of_xesht', 'legion.breach_pool.weight.splinter',
    'legion.fossil.weight.common', 'legion.fossil.weight.rare',
    'legion.fossil.weight.uncommon', 'legion.harbinger.weight.addmodtorareshard',
    'legion.harbinger.weight.duplicateshard', 'legion.harbinger.weight.fracturerareshard',
    'legion.harbinger.weight.removemod', 'legion.harbinger.weight.removemodshard',
    'legion.harbinger.weight.rerollrareshard', 'legion.harbinger.weight.rerollunique',
    'legion.harbinger.weight.rerolluniqueshard', 'legion.harbinger.weight.upgrademagictorareshard',
    'legion.harbinger.weight.upgrademaptier', 'legion.harbinger.weight.upgrademaptiershard',
    'legion.harbinger.weight.upgradetorareandsetsockets', 'legion.harbinger.weight.upgradetorareandsetsocketsshard',
    'ritual.favour.unit_price.currencymapquality');

-- 8. Items the client still holds and nothing gives any more. Pools that a module picks from the client's item ids skip
-- them (ItemDrops.IsRetired), and so does the divination card generator.
INSERT OR IGNORE INTO retired_items (item_id, reason) VALUES
    ('Metadata/Items/Weapons/OneHandWeapons/Wands/Wand3', 'Carved, Engraved and Imbued Wand: 3.27.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/Wands/Wand8', 'Carved, Engraved and Imbued Wand: 3.27.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/Wands/Wand13', 'Carved, Engraved and Imbued Wand: 3.27.0'),
    ('Metadata/Items/Quivers/Quiver1', 'Replaced by the current Quivers: 1.2.0'),
    ('Metadata/Items/Quivers/Quiver2', 'Replaced by the current Quivers: 1.2.0'),
    ('Metadata/Items/Quivers/Quiver3', 'Replaced by the current Quivers: 1.2.0'),
    ('Metadata/Items/Quivers/Quiver4', 'Replaced by the current Quivers: 1.2.0'),
    ('Metadata/Items/Quivers/Quiver5', 'Replaced by the current Quivers: 1.2.0'),
    ('Metadata/Items/Quivers/Quiver6', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Quivers/Quiver7', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Quivers/Quiver8', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Quivers/Quiver9', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Quivers/Quiver10', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Quivers/Quiver11', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Quivers/Quiver12', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Quivers/Quiver13', 'Replaced by the current Quivers: 3.17.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/Claws/ClawE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/Daggers/DaggerE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/Daggers/RuneDaggerE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/OneHandAxes/OneHandAxeE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/OneHandMaces/OneHandMaceE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSwordE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/OneHandWeapons/Wands/WandE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/TwoHandWeapons/Bows/BowE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/TwoHandWeapons/Staves/StaffE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/TwoHandWeapons/Staves/WarstaffE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxeE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMaceE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSwordE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Armours/Shields/ShieldDexE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Armours/Shields/ShieldIntE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Armours/Shields/ShieldStrE1', 'First experimented bases of Heist: 3.23.0'),
    ('Metadata/Items/Belts/BeltE2', 'Mechalarm Belt: 3.24.0'),
    ('Metadata/Items/MapFragments/CurrencyProphecyFragment1', 'Pale Council key: 3.17.0'),
    ('Metadata/Items/MapFragments/CurrencyProphecyFragment2', 'Pale Council key: 3.17.0'),
    ('Metadata/Items/MapFragments/CurrencyProphecyFragment3', 'Pale Council key: 3.17.0'),
    ('Metadata/Items/MapFragments/CurrencyProphecyFragment4', 'Pale Council key: 3.17.0'),
    ('Metadata/Items/Gems/SkillGemVaalPortal', 'Vaal Breach: 3.28.0'),
    ('Metadata/Items/Currency/AncestralOmenOnCriticalLifeRecoupLife', 'Trial of the Ancestors only: 3.23.0'),
    ('Metadata/Items/Currency/AncestralOmenOnDeathGemsGainExperience', 'Trial of the Ancestors only: 3.23.0'),
    ('Metadata/Items/Currency/AncestralOmenOnDeathNearbyEnemiesMoreDamage', 'Trial of the Ancestors only: 3.23.0'),
    ('Metadata/Items/Currency/AncestralOmenOnLevelingUpSpawnAccelerationShrine', 'Trial of the Ancestors only: 3.23.0'),
    ('Metadata/Items/Currency/RunegraftOffhandInvert', 'Runegraft of the Gauche: never released'),
    ('Metadata/Items/Currency/CurrencyEssenceFaridun1', 'Essence of Desolation: 3.28.0l'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_1', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_10', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_11', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_12', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_2', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_3', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_4', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_5', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_6', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_7', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_8', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman1_9', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_1', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_2', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_3', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_4', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_5', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_6_1', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_6_2', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_6_3', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_6_4', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_6_5', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_6_6', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_7', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman2_8', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_1', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_2', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_3', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_4', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_5', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_6_1', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_6_2', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_6_3', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman3_7', 'Replaced by the current Talismans: 3.29.0'),
    ('Metadata/Items/Amulets/Talismans/Talisman4', 'Replaced by the current Talismans: 3.29.0');
