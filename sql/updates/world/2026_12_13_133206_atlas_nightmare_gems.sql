-- Each Nightmare boss has its own exceptional support. Sanctuary also has Pact of Lycia.
-- Item 2452 is now Communion Support but still uses SupportGemMinionPact.
-- The 3.29 Sanctuary community estimate (202 kills) also supplies the proxy for the
-- other maps. The Atlas module checks the opener's Originator Voidstone for both gem types.
INSERT INTO drop_boss_pools (boss_id, pool_group, item_id, item_kind, weight_or_chance, confidence, source, notes)
VALUES
('Metadata/Monsters/LeagueSanctum/Boss/Lycia2BossMap', 'independent', 'Metadata/Items/Gems/SupportGemScornfulHerald', 'gem', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701190', 'Sanctuary'),
('Metadata/Monsters/LeagueSanctum/Boss/Lycia2BossMap', 'independent', 'Metadata/Items/Gems/SkillGemPactOfLycia', 'gem', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701190', 'Sanctuary'),
('Metadata/Monsters/LeagueExpedition/ApparitionBoss/ApparitionExpeditionMap', 'independent', 'Metadata/Items/Gems/SupportGemCastOnWardBreak', 'gem', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701149', 'Citadel'),
('Metadata/Monsters/LeagueHeist/Boss/UnbreakableMk1Map', 'independent', 'Metadata/Items/Gems/SupportGemOverloadedIntensity', 'gem', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701151', 'Fortress'),
('Metadata/Monsters/UnholyTrio/UnholyTrioMapUber', 'independent', 'Metadata/Items/Gems/SupportGemUnholyTrinity', 'gem', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701150', 'Abomination'),
('Metadata/Monsters/LeagueBetrayal/BetrayalCatarinaMapBoss', 'independent', 'Metadata/Items/Gems/SupportGemMinionPact', 'gem', 0.05, 'estimated', 'https://www.poewiki.net/index.php?oldid=1701147', 'Ziggurat');
