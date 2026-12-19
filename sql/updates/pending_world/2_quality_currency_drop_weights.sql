-- Halve Armourer's Scrap and Blacksmith's Whetstone drop weights: both drop far too often compared to the
-- other basic currencies (owner balance report, 2026-12-19). No retail 3.29 weight is published; the existing
-- values were estimates, so these remain estimates.
UPDATE drop_currency_weights
SET weight = 110.0,
    notes = COALESCE(notes || ' - ', '') || 'halved from 220 (2026-12-19 balance)'
WHERE currency_id = 'Metadata/Items/Currency/CurrencyArmourQuality';

UPDATE drop_currency_weights
SET weight = 90.0,
    notes = COALESCE(notes || ' - ', '') || 'halved from 180 (2026-12-19 balance)'
WHERE currency_id = 'Metadata/Items/Currency/CurrencyWeaponQuality';
