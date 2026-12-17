DELETE FROM unique_item_mods
WHERE name = 'Cinderswallow Urn' AND base_type = 'Metadata/Items/Flasks/FlaskUtility14'
  AND implicit = 0 AND mod = 'RecoverMaximumLifeOnKillFlaskEffectUnique__1';

INSERT INTO unique_item_roll_groups (name, base_type, grp, count, section) VALUES
('Cinderswallow Urn', 'Metadata/Items/Flasks/FlaskUtility14', 1, 1, 5);

INSERT INTO unique_item_roll_options (name, base_type, grp, ord, mod, weight) VALUES
('Cinderswallow Urn', 'Metadata/Items/Flasks/FlaskUtility14', 1, 0, 'RecoverMaximumLifeOnKillFlaskEffectUnique__1', 1000),
('Cinderswallow Urn', 'Metadata/Items/Flasks/FlaskUtility14', 1, 1, 'RecoverMaximumManaOnKillFlaskEffectUnique__1', 1000),
('Cinderswallow Urn', 'Metadata/Items/Flasks/FlaskUtility14', 1, 2, 'RecoverMaximumEnergyShieldOnKillFlaskEffectUnique__1', 1000);
