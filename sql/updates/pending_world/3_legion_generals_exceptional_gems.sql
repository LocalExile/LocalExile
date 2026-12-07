-- 3.29.0 Legion: each General drops its own Exceptional support gem, in the Domain of Timeless Conflict or in a Legion encounter
-- (Marceus Lioneye/EternalEmpire: Greater Fork, Cardinal Sanctus Vox/Templar: Divine Sentinel, Aukuna/Maraketh: Companionship,
-- Queen Hyrri Ngamaku/Karui: Greater Chain, Viper Napuatzi/Vaal: Lethal Dose). Source: poewiki + project tracker (Generals' gems).
-- The percent chance per General kill is ESTIMATED: neither client data nor patch notes give a number.
INSERT OR IGNORE INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('legion.general.exceptional_gem_chance_pct', 3, 'project tracker (3.29 Legion parity); chance ESTIMATED', 'estimated', 'Percent chance per General kill of its Exceptional support gem, LegionRewards.Drops and RollDomainRewards');
-- The Domain Enshrouding Crystal roll was removed; its constant is unused.
DELETE FROM loot_constants WHERE key = 'legion.domain.crystal_chance_pct';
