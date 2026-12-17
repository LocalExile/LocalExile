-- Call to the First Ones now awards a rare modern talisman with its native enchantment.
-- Equal weights are a server estimate. The two corruption-only talismans are excluded.
UPDATE divination_card_rewards
SET corrupted = 0, source = 'PoE 3.29 and BaseItemTypes.TalismanEnchants',
    notes = 'Modern rare talisman, equal server weights, no retail pool weights published.'
WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardCallToTheFirstOnes';

DELETE FROM divination_reward_members WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardCallToTheFirstOnes';

WITH talismans(base_name) AS (VALUES
    ('TalismanChieftain'),
    ('TalismanBeast'),
    ('TalismanSpiker'),
    ('TalismanRhoa'),
    ('TalismanSandSnake'),
    ('TalismanIguana'),
    ('TalismanSirenSpawn'),
    ('TalismanSandSpitter'),
    ('TalismanShieldCrab'),
    ('TalismanGoatman'),
    ('TalismanDevourer'),
    ('TalismanPlagueSpider'),
    ('TalismanSquid'),
    ('TalismanCrab'),
    ('TalismanHellionFire'),
    ('TalismanHellionIce'),
    ('TalismanLynx'),
    ('TalismanMonkey'),
    ('TalismanWolf'),
    ('TalismanHound'),
    ('TalismanPitbull'),
    ('TalismanUrsa'),
    ('TalismanBull'),
    ('TalismanKiweth'),
    ('TalismanForestSnake'),
    ('TalismanCarrionQueen'),
    ('TalismanSandLeaper'),
    ('TalismanSpider'),
    ('TalismanScorpion'),
    ('TalismanTiger'),
    ('TalismanVulture'),
    ('TalismanRhex'),
    ('TalismanPlatedSpider'),
    ('TalismanParasiticSquid'),
    ('TalismanCrab2'),
    ('TalismanFrog'),
    ('TalismanGemFrog'),
    ('TalismanBossCrab'),
    ('TalismanBossSpider'),
    ('TalismanBossBird'),
    ('TalismanBossTiger')
)
INSERT INTO divination_reward_members
SELECT 'Metadata/Items/DivinationCards/DivinationCardCallToTheFirstOnes', 'base',
       'Metadata/Items/Amulets/Talismans/' || base_name, '', 1
FROM talismans;
