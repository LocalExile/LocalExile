-- A Currency Exchange GoldFee of 0 is free in table mode too: the shipped formula's minimum of 1 charged for it.
-- Only the shipped expression changes; a customised one stays as it is.
UPDATE fx_quantities
SET expression = 'gold_fee == 0 ? 0 : max(1, round_even(items_per_gold != 0 ? base_fee / max(gold_fee, 0.01) : base_fee * gold_fee))'
WHERE id = 'currency_exchange_gold_fee'
  AND expression = 'max(1, round_even(items_per_gold != 0 ? base_fee / max(gold_fee, 0.01) : base_fee * gold_fee))';
