-- Original Sin only drops from Lycia, Herald of the Scourge with The Original Scripture on the Relic Altar
-- (its map_lycia2_drop_additional_special_unique mod; PoE Wiki "Lycia" drops), never from the general drop pool.
UPDATE unique_items SET encounter_only = 1 WHERE name = 'Original Sin';
