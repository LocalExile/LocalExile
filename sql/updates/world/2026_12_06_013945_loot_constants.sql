-- Loot constants: numbers that were literals in module code, each with where it comes from (source) and how far it can
-- be trusted (confidence). Keys are `<area>.<thing>`, lowercase and dotted. A key missing from the table makes the
-- reader log once and use its code fallback, so the table can grow without breaking an older build.

CREATE TABLE loot_constants (
    key        TEXT PRIMARY KEY,
    value      REAL NOT NULL,
    source     TEXT NOT NULL,
    confidence TEXT NOT NULL CHECK (confidence IN ('verified', 'estimated', 'unknown')),
    notes      TEXT
) STRICT;

-- First-kill bonus loot of campaign bosses (ItemDrops.RollBossFirstKillBonus): the counts the code used to hard-code.
INSERT INTO loot_constants (key, value, source, confidence, notes) VALUES
    ('boss_first_kill.act.rares',      3, 'server rule (no retail source)', 'unknown', 'Guaranteed rare items for an act boss first kill'),
    ('boss_first_kill.act.currency',   2, 'server rule (no retail source)', 'unknown', 'Currency drops for an act boss first kill'),
    ('boss_first_kill.quest.rares',    2, 'server rule (no retail source)', 'unknown', 'Guaranteed rare items for a quest boss first kill'),
    ('boss_first_kill.quest.currency', 1, 'server rule (no retail source)', 'unknown', 'Currency drops for a quest boss first kill');
