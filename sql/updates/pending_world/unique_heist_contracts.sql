-- The six unique Heist contracts: each rogue's last quest contract (Quest.dat heist_quest_<rogue>3/kurai4 names it),
-- on that rogue's repeatable contract base, whose HeistQuestContracts row gives the fixed target, job and crew.
-- Art from UniqueStashLayout's ItemVisualIdentity. Item level 81: the Naval and Vengeful contracts' HeistContracts
-- AreaLevel; the other four take their area level from the item level. Encounter-only: Smuggler's Caches
-- (HeistQuest.Cache) drop them, not the general unique pools.
INSERT INTO unique_items (name,base_type,item_level,encounter_only,own_implicits) VALUES ('Contract: Jamanra''s Rest','Metadata/Items/Heist/QuestContracts/HeistContractQuestNenetRepeatable',81,1,0);
INSERT INTO unique_item_identities VALUES ('Contract: Jamanra''s Rest','Metadata/Items/Heist/QuestContracts/HeistContractQuestNenetRepeatable','HeistQuestContractUniqueNenet__');
INSERT INTO unique_items (name,base_type,item_level,encounter_only,own_implicits) VALUES ('Contract: Breaking the Unbreakable','Metadata/Items/Heist/QuestContracts/HeistContractQuestIslaRepeatable',81,1,0);
INSERT INTO unique_item_identities VALUES ('Contract: Breaking the Unbreakable','Metadata/Items/Heist/QuestContracts/HeistContractQuestIslaRepeatable','HeistQuestContractUniqueIsla');
INSERT INTO unique_items (name,base_type,item_level,encounter_only,own_implicits) VALUES ('Contract: Heart of Glory','Metadata/Items/Heist/QuestContracts/HeistContractQuestAdiyahRepeatable',81,1,0);
INSERT INTO unique_item_identities VALUES ('Contract: Heart of Glory','Metadata/Items/Heist/QuestContracts/HeistContractQuestAdiyahRepeatable','HeistQuestContractUniqueAdiyah');
INSERT INTO unique_items (name,base_type,item_level,encounter_only,own_implicits) VALUES ('Contract: The Slaver King','Metadata/Items/Heist/QuestContracts/HeistContractQuestWhakanoRepeatable',81,1,0);
INSERT INTO unique_item_identities VALUES ('Contract: The Slaver King','Metadata/Items/Heist/QuestContracts/HeistContractQuestWhakanoRepeatable','HeistQuestContractUniqueWhakano');
INSERT INTO unique_items (name,base_type,item_level,encounter_only,own_implicits) VALUES ('Contract: Death to Darnaw','Metadata/Items/Heist/QuestContracts/HeistContractQuestFaustusRepeatable',81,1,0);
INSERT INTO unique_item_identities VALUES ('Contract: Death to Darnaw','Metadata/Items/Heist/QuestContracts/HeistContractQuestFaustusRepeatable','HeistQuestContractUniqueFaustus');
INSERT INTO unique_items (name,base_type,item_level,encounter_only,own_implicits) VALUES ('Contract: The Twins','Metadata/Items/Heist/QuestContracts/HeistContractQuestKuraiRepeatable',81,1,0);
INSERT INTO unique_item_identities VALUES ('Contract: The Twins','Metadata/Items/Heist/QuestContracts/HeistContractQuestKuraiRepeatable','HeistQuestContractUniqueKurai');
