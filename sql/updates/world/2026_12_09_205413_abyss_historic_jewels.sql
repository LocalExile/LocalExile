-- Zorath's Historic Abyss jewels had no mods. Each carries one client mod (Mods.dat
-- UniqueJewelAlternateTreeAbyss*, AlternateTreeVersions rows 7-11): Murderous = melee, Searching = ranged,
-- Hypnotic = caster, Ghastly = summoner, Special = Reclaimed Malevolence. The 100-8000 seed rolls from the mod row.
INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod) VALUES
('Festering Vengeance', 'Metadata/Items/Jewels/JewelAbyssMelee', 0, 0, 'UniqueJewelAlternateTreeAbyssMurderous'),
('Extinguishing Grasp', 'Metadata/Items/Jewels/JewelAbyssRanged', 0, 0, 'UniqueJewelAlternateTreeAbyssSearching'),
('Baleful Dominion', 'Metadata/Items/Jewels/JewelAbyssCaster', 0, 0, 'UniqueJewelAlternateTreeAbyssHypnotic'),
('Destructive Aspiration', 'Metadata/Items/Jewels/JewelAbyssSummoner', 0, 0, 'UniqueJewelAlternateTreeAbyssGhastly'),
('Reclaimed Malevolence', 'Metadata/Items/Jewels/JewelAbyssConglomerate', 0, 0, 'UniqueJewelAlternateTreeAbyssSpecial');
