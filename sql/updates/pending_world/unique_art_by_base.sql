-- Uniques with art per base: UniqueStashLayout has one row per art but no base, so by name alone every base got the last
-- row's art. Precursor's Emblem art is coloured by attribute (red Strength, green Dexterity, blue Intelligence), as on
-- Ahkeli's, Uzaza's and Putembo's rings. Grand Spectrum has three arts per colour; which variant has which is not known,
-- so each base uses one of its colour's third set (UniqueJewel168 red, 169 green, 170 blue).
INSERT INTO unique_item_identities (name,base_type,visual_identity) VALUES
('Precursor''s Emblem','Metadata/Items/Rings/Ring7','UniqueRing54a'),
('Precursor''s Emblem','Metadata/Items/Rings/Ring6','UniqueRing54b'),
('Precursor''s Emblem','Metadata/Items/Rings/Ring5','UniqueRing54c_'),
('Precursor''s Emblem','Metadata/Items/Rings/Ring14','UniqueRing54d'),
('Precursor''s Emblem','Metadata/Items/Rings/Ring13','UniqueRing54e'),
('Precursor''s Emblem','Metadata/Items/Rings/Ring12','UniqueRing54f'),
('Precursor''s Emblem','Metadata/Items/Rings/Ring8','UniqueRing54g'),
('Doryani''s Delusion','Metadata/Items/Armours/Boots/BootsStr11','UniqueBootsStr8'),
('Doryani''s Delusion','Metadata/Items/Armours/Boots/BootsDex11','UniqueBootsDex12'),
('Doryani''s Delusion','Metadata/Items/Armours/Boots/BootsInt11','UniqueBootsInt9'),
('Stormblood','Metadata/Items/Flasks/FlaskUtility3','UniqueFlask37a'),
('Stormblood','Metadata/Items/Flasks/FlaskUtility4','UniqueFlask37b'),
('Grand Spectrum','Metadata/Items/Jewels/JewelStr','UniqueJewel168'),
('Grand Spectrum','Metadata/Items/Jewels/JewelDex','UniqueJewel169'),
('Grand Spectrum','Metadata/Items/Jewels/JewelInt','UniqueJewel170');
