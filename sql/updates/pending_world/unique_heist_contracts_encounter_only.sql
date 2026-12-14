-- The unique Heist contracts are encounter only: Smuggler's Caches (HeistQuest.Cache) drop them, not the general
-- unique pools.
UPDATE unique_items SET encounter_only = 1 WHERE name IN ('Contract: Jamanra''s Rest','Contract: Breaking the Unbreakable',
    'Contract: Heart of Glory','Contract: The Slaver King','Contract: Death to Darnaw','Contract: The Twins');
