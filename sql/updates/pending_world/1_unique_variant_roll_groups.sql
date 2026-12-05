-- Allow unique roll groups to specify their target ModSection (4 = Implicit, 5 = Explicit, 6 = Enchant).
ALTER TABLE unique_item_roll_groups ADD COLUMN section INTEGER NOT NULL DEFAULT 5;

-- Ralakesh's Impatience: rolls one of three CountAsHavingMax*ChargesUnique__1 variants equally (explicit, section = 5).
DELETE FROM unique_item_mods
WHERE name = 'Ralakesh''s Impatience' AND base_type = 'Metadata/Items/Armours/Boots/BootsStrInt4'
  AND mod = 'CountAsHavingMaxPowerChargesUnique__1';
INSERT INTO unique_item_roll_groups (name, base_type, grp, count, section) VALUES
('Ralakesh''s Impatience', 'Metadata/Items/Armours/Boots/BootsStrInt4', 0, 1, 5);
INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod, weight) VALUES
('Ralakesh''s Impatience', 'Metadata/Items/Armours/Boots/BootsStrInt4', 0, 0, 'CountAsHavingMaxEnduranceChargesUnique__1', 1000),
('Ralakesh''s Impatience', 'Metadata/Items/Armours/Boots/BootsStrInt4', 0, 1, 'CountAsHavingMaxFrenzyChargesUnique__1', 1000),
('Ralakesh''s Impatience', 'Metadata/Items/Armours/Boots/BootsStrInt4', 0, 2, 'CountAsHavingMaxPowerChargesUnique__1', 1000);

-- 3.29 Eyes of the Greatwolf: replaces pre-3.29 talisman implicits with two random TalismanEnchant* enchantments (section = 6).
DELETE FROM unique_item_mods
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4'
  AND implicit = 1;
UPDATE unique_items SET own_implicits = 0
WHERE name = 'Eyes of the Greatwolf' AND base_type = 'Metadata/Items/Amulets/Talismans/Talisman4';
INSERT INTO unique_item_roll_groups (name, base_type, grp, count, section) VALUES
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 2, 6);
INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod, weight) VALUES
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 0, 'TalismanEnchantActionSpeedReduction', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 1, 'TalismanEnchantAdditionalPierce', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 2, 'TalismanEnchantAdditionalProjectiles', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 3, 'TalismanEnchantAllDefences', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 4, 'TalismanEnchantAreaOfEffect', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 5, 'TalismanEnchantAvianAspectBuffEffect', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 6, 'TalismanEnchantCatAspectBuffEffect', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 7, 'TalismanEnchantColdAndLightningDamageTakenAsFire', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 8, 'TalismanEnchantColdResistancePenetration', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 9, 'TalismanEnchantCrabAspectBuffEffect', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 10, 'TalismanEnchantCriticalStrikeMultiplier', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 11, 'TalismanEnchantFireResistancePenetration', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 12, 'TalismanEnchantFreezeEnemiesWhenHitChance', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 13, 'TalismanEnchantGlobalCooldownRecovery', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 14, 'TalismanEnchantGlobalDamageOverTimeMultiplier', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 15, 'TalismanEnchantGlobalHeraldGemlevel', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 16, 'TalismanEnchantGlobalSkillGemLevel', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 17, 'TalismanEnchantGlobalSkillGemQuality', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 18, 'TalismanEnchantIgnoreEnemyArmour', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 19, 'TalismanEnchantIncreasedMaximumPowerCharges', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 20, 'TalismanEnchantLightningResistancePenetration', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 21, 'TalismanEnchantMarkEffect', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 22, 'TalismanEnchantMaximumColdResist', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 23, 'TalismanEnchantMaximumEnduranceCharges', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 24, 'TalismanEnchantMaximumFireResist', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 25, 'TalismanEnchantMaximumFrenzyCharges', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 26, 'TalismanEnchantMaximumLifeAddedAsArmour', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 27, 'TalismanEnchantMaximumLifeIncreasePercent', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 28, 'TalismanEnchantMaximumLightningResistance', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 29, 'TalismanEnchantMaximumManaIncreasePercent', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 30, 'TalismanEnchantMaximumSpectreCount', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 31, 'TalismanEnchantMinimumEndurancePowerFrenzyCharges', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 32, 'TalismanEnchantMinionDotMultiplier', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 33, 'TalismanEnchantMovementVelocity', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 34, 'TalismanEnchantPercentageAllAttributes', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 35, 'TalismanEnchantProjectileSpeed', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 36, 'TalismanEnchantSpiderAspectDebuffEffect', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 37, 'TalismanEnchantUnaffectedByIgnite', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 38, 'TalismanEnchantUtilityFlaskPassiveChargeGain', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 39, 'TalismanEnchantWarcriesExertAnAdditionalAttack', 1000),
('Eyes of the Greatwolf', 'Metadata/Items/Amulets/Talismans/Talisman4', 0, 40, 'TalismanEnchantWitheredEffect', 1000);
