-- Uber Uber Elder can drop Sublime Vision alongside Watcher's Eye.
-- Estimated 1% from reported drops, distinct from Uber Shaper's 2%.
UPDATE drop_boss_pools
   SET enabled = 1, weight_or_chance = 0.01, notes = 'Uber Uber Elder, independent (estimated) https://www.poewiki.net/wiki/Sublime_Vision'
 WHERE boss_id = 'Metadata/Monsters/AtlasBosses/TheElder/TheElderUber'
   AND item_id = 'Sublime Vision' AND pool_group = 'uber_independent' AND uber_only = 1;
