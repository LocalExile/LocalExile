-- Foulborn pairs whose original is another row of the same line than the generated unique carries: the pair names the
-- generated item's row, so the Foulborn mod finds its slot.
UPDATE unique_item_foulborn_mods SET original_mod = 'ReducedManaReservationsCostUniqueHelmetDex5'
WHERE name = 'Alpha''s Howl' AND original_mod = 'ManaReservationEfficiencyUniqueHelmetDex5_';
UPDATE unique_item_foulborn_mods SET original_mod = 'TemporalChainsOnHitUniqueGlovesInt3'
WHERE name = 'Asenath''s Gentle Touch' AND original_mod = 'CurseOnHitTemporalChainsUnique__1';
UPDATE unique_item_foulborn_mods SET original_mod = 'MaximumMinionCountUniqueWand2'
WHERE name = 'Midnight Bargain' AND original_mod = 'MaximumMinionCountUniqueWand2Updated';
UPDATE unique_item_foulborn_mods SET original_mod = 'CausesBleedingUnique__1'
WHERE name = 'Rive' AND original_mod = 'CausesBleedingUnique__2Updated';

-- The Squire: "All Sockets are White" (poewiki "The Squire"), the line its Foulborn "Socketed Gems have no Attribute
-- Requirements" replaces. Newly generated items only.
INSERT INTO unique_item_mods (name, base_type, implicit, ord, mod) VALUES
('The Squire', 'Metadata/Items/Armours/Shields/ShieldStrDex13', 0, 5, 'AllSocketsAreWhiteUniqueShieldStrDex7_');
