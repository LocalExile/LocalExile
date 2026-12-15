-- Audited fx_modifiers completion: genuine missing global modifiers not already handled by C# or plain folding.

INSERT OR IGNORE INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, note, counts_as, per) VALUES
    ('ailment_damage_+%_per_equipped_elder_item', 0, 'base_ailment_damage_+%', 'increased', 1, '[]', 'self', 1, 1, '#% increased Damage with Ailments per Elder Item Equipped', 'base_ailment_damage_+%', NULL),
    ('maximum_life_+_if_no_life_modifiers_on_equipment_except_body_armour', 0, 'base_maximum_life', 'flat', 1, '[{"if":"state","key":"_if_no_life_modifiers_on_equipment_except_body_armour"}]', 'self', 1, 1, '+# to Maximum Life if no Equipped Items other than Body Armour have Life Modifiers', 'base_maximum_life', NULL);
