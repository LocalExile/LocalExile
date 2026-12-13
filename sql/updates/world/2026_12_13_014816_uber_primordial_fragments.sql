-- The four Primordial Fragments share a display base name, not a base type.
INSERT INTO unique_items (name, base_type, encounter_only) VALUES
    ('Curio of Absorption',  'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_1', 1),
    ('Curio of Consumption', 'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_2', 1),
    ('Curio of Potential',   'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_3', 1),
    ('Curio of Decay',       'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_4', 1)
ON CONFLICT (name, base_type) DO NOTHING;

-- No UniqueStashLayout rows. Use the ItemVisualIdentity IDs of the four bases.
INSERT INTO unique_item_identities (name, base_type, visual_identity) VALUES
    ('Curio of Absorption',  'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_1', 'FragmentUniqueAmulet1_1'),
    ('Curio of Consumption', 'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_2', 'FragmentUniqueAmulet1_2_'),
    ('Curio of Potential',   'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_3', 'FragmentUniqueAmulet1_3'),
    ('Curio of Decay',       'Metadata/Items/UniqueFragments/FragmentUniqueAmulet1_4', 'FragmentUniqueAmulet1_4')
ON CONFLICT (name, base_type) DO NOTHING;
