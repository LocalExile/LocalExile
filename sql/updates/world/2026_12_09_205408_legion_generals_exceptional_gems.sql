-- 3.29.0 Legion: each General drops its own Exceptional support gem, in the Domain of Timeless Conflict or in a Legion encounter
-- (Marceus Lioneye/EternalEmpire: Greater Fork, Cardinal Sanctus Vox/Templar: Divine Sentinel, Aukuna/Maraketh: Companionship,
-- Queen Hyrri Ngamaku/Karui: Greater Chain, Viper Napuatzi/Vaal: Lethal Dose). Source: poewiki + project tracker (Generals' gems).
-- The percent chance is ESTIMATED (neither client data nor patch notes give a number). It is rolled for each General
-- killed in a Legion encounter, and once per slain General's faction in a Domain run (a reviving General counts once).
INSERT OR IGNORE INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('legion.general.exceptional_gem_chance_pct', 3, 'project tracker (3.29 Legion parity); chance ESTIMATED', 'estimated', 'Percent chance of a General''s Exceptional support gem: per kill in an encounter (LegionRewards.Drops), once per faction per Domain run (RollDomainRewards)');
-- The Domain Enshrouding Crystal roll was removed; its constant is unused.
DELETE FROM loot_constants WHERE key = 'legion.domain.crystal_chance_pct';
