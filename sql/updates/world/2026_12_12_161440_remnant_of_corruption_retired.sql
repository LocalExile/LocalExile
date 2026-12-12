-- Remnants of Corruption are no longer obtainable since 3.27 (Vaal Orbs replaced them on imprisoned monsters):
-- Three Voices no longer offers one, and the Essence source row is off.
DELETE FROM divination_reward_members
WHERE card_id = 'Metadata/Items/DivinationCards/DivinationCardThreeVoices'
  AND member_kind = 'base'
  AND member_id = 'Metadata/Items/Currency/CurrencyCorruptMonolith';

UPDATE drop_currency_sources SET enabled = 0
WHERE currency_id = 'Metadata/Items/Currency/CurrencyCorruptMonolith';
