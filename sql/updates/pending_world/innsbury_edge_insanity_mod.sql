-- Innsbury Edge and Replica Innsbury Edge: the hidden "Randomly cause Insanity effects" mod (DamnedWeaponEffectsUnique__1,
-- stat unique_insanity_do_weird_things). Path of Building's export lists no hidden mod, so neither unique carried it.
INSERT OR IGNORE INTO unique_item_mods (name, base_type, implicit, ord, mod) VALUES
    ('Innsbury Edge', 'Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword13', 0, 5, 'DamnedWeaponEffectsUnique__1'),
    ('Replica Innsbury Edge', 'Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword13', 0, 4, 'DamnedWeaponEffectsUnique__1');
