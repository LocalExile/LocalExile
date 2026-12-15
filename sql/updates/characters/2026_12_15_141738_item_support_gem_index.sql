-- An imbued support on a skill gem: its IndexableSupportGems index (SkillGem +0x40), 0 for none.
ALTER TABLE items ADD COLUMN support_gem_index INTEGER NOT NULL DEFAULT 0 CHECK (support_gem_index BETWEEN 0 AND 65535);
