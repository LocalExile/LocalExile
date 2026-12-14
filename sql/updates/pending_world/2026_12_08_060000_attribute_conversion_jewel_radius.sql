UPDATE unique_item_mods
SET mod = CASE mod
    WHEN 'JewelStrToInt' THEN 'JewelStrToIntUniqueJewel35'
    WHEN 'JewelIntToDex' THEN 'JewelIntToDexUniqueJewel36'
    WHEN 'JewelIntToStr' THEN 'JewelIntToStrUniqueJewel34'
    WHEN 'JewelDexToInt' THEN 'JewelDexToIntUniqueJewel11'
    WHEN 'JewelStrToDex' THEN 'JewelStrToDexUniqueJewel13'
    WHEN 'JewelDexToStr' THEN 'JewelDexToStrUniqueJewel37'
END
WHERE implicit = 0 AND (name, base_type, mod) IN (
    ('Brute Force Solution', 'Metadata/Items/Jewels/JewelInt', 'JewelStrToInt'),
    ('Careful Planning', 'Metadata/Items/Jewels/JewelDex', 'JewelIntToDex'),
    ('Efficient Training', 'Metadata/Items/Jewels/JewelStr', 'JewelIntToStr'),
    ('Fertile Mind', 'Metadata/Items/Jewels/JewelInt', 'JewelDexToInt'),
    ('Fluid Motion', 'Metadata/Items/Jewels/JewelDex', 'JewelStrToDex'),
    ('Inertia', 'Metadata/Items/Jewels/JewelStr', 'JewelDexToStr')
);
