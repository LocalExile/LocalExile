-- 3.29 Abyss Historic timeless jewels (AlternateTreeVersions 7..11: Zorath's four Abyss eye jewels and Reclaimed Malevolence).
INSERT INTO timeless_jewels (name, tree_version, faction, mod_id, min_seed, max_seed, display_multiplier, enabled) VALUES
    ('Festering Vengeance', 7, 'Abyss', 'UniqueJewelAlternateTreeAbyssMurderous', 100, 8000, 1, 1),
    ('Extinguishing Grasp', 8, 'Abyss', 'UniqueJewelAlternateTreeAbyssSearching', 100, 8000, 1, 1),
    ('Baleful Dominion', 9, 'Abyss', 'UniqueJewelAlternateTreeAbyssHypnotic', 100, 8000, 1, 1),
    ('Destructive Aspiration', 10, 'Abyss', 'UniqueJewelAlternateTreeAbyssGhastly', 100, 8000, 1, 1),
    ('Reclaimed Malevolence', 11, 'Abyss', 'UniqueJewelAlternateTreeAbyssSpecial', 100, 8000, 1, 1);

INSERT INTO timeless_jewel_conquerors (jewel, ord, name, conqueror_index, version) VALUES
    ('Festering Vengeance', 0, 'Overwhelming Hate', 1, 0),
    ('Extinguishing Grasp', 0, 'Weighted Exchange', 1, 0),
    ('Baleful Dominion', 0, 'Reconstructed Essence', 1, 0),
    ('Destructive Aspiration', 0, 'The Loyal Few', 1, 0),
    ('Reclaimed Malevolence', 0, '', 1, 0);
