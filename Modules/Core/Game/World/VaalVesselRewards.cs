using GameServer.Core.Protocol.Instance;

public static partial class VaalSideAreas
{
    // MapCorruptedSideAreaVessel* and its companion suffixes (Mods 5380–5391).
    static void AddVesselRewards(List<ItemDrops.Drop> result, MapMods mods, ItemCatalog items,
        ItemRolls rolls, ItemDrops drops, UniqueCatalog uniques, int level, Random rng)
    {
        void Add(uint stat, Func<ItemDrops.Drop?> make)
        {
            int count = mods.Get(stat);
            for (int i = 0; i < count; i++)
                if (make() is { } drop) result.Add(drop);
        }

        ItemDrops.Drop? Base(string id) => items.ById(id) is { Supported: true } type
            ? new(ItemCatalog.Create(type, random: rng) with { ItemLevel = (byte)level }, type) : null;

        Add(Stat.MapVaalVesselDropXVaalOrbs, () => Base(CurrencyEffects.VaalOrb));
        Add(Stat.MapVaalVesselDropXTrialmasterFragments, () => Base("Metadata/Items/UniqueFragments/FragmentUniqueMap26_" + rng.Next(1, 5)));
        Add(Stat.MapVaalVesselDropXVaalTempleMaps, () => Base("Metadata/Items/Maps/MapKeyVaalTemple") is { } temple
            ? temple with { Item = temple.Item with { Corrupted = true } } : null);
        Add(Stat.MapVaalVesselDropXMapsWithVaalImplicits, () =>
        {
            if (Base("Metadata/Items/Maps/MapKeyTier" + Math.Clamp(level - 67, 1, 16)) is not { } map
                || items.Mods.ById("MapMonsterPacksVaalMapWorlds") is not { } vaal) return null;
            return map with { Item = map.Item with { Mods = [.. map.Item.Mods, vaal.Roll(ModSection.Implicit, rng)] } };
        });
        // Despite the old stat name, the client's stat description 9236 says "the Adorned".
        Add(Stat.MapVaalVesselDropXTowerOfOrdeals, () => uniques.Create("The Adorned", rng) is { } jewel
            && items.ByHash(jewel.TypeHash) is { Supported: true } type ? new(jewel, type) : null);
        StrongboxLoot.AddCards(items, level, rng, result, mods.Get(Stat.MapVaalVesselDropXDivinationCards), r => r.Corrupted);
        Add(Stat.MapVaalVesselDropXRareTempleItems, () => TempleRare(items, rolls, level, rng, fractured: false));
        Add(Stat.MapVaalVesselDropXDoubleImplicitCorruptedUniques, () => CorruptedUnique(2));
        Add(Stat.MapVaalVesselDropXSingleImplicitCorruptedUniques, () => CorruptedUnique(1));
        Add(Stat.MapVaalVesselDropXVaalGems, () => VaalGem(1));
        Add(Stat.MapVaalVesselDropXLevelledVaalGems, () => VaalGem(20));
        Add(Stat.MapVaalVesselDropXLevel21Gems, () => CorruptedGem(levelled: true));
        Add(Stat.MapVaalVesselDropXQuality23Gems, () => CorruptedGem(levelled: false));

        ItemDrops.Drop? CorruptedUnique(int count)
        {
            for (int i = 0; i < 12; i++)
            {
                var unique = drops.UniqueDrop(level, rng, t => t.CanBeCorrupted && t.CanBeMirrored && !t.Unmodifiable
                    && ItemDrops.EquipmentClasses.Contains(t.Class));
                if (unique is null || unique.Item.Corrupted || unique.Item.Vestigial) continue;
                var item = count == 2 ? VaalCorruption.TwoCorruptedImplicits(items, rolls, unique.Type, unique.Item, rng)
                    : VaalCorruption.CorruptEquipmentImplicit(items, rolls, unique.Type, unique.Item, rng);
                var implicits = item.Mods.Where(m => m.Section == ModSection.Implicit).ToList();
                if (implicits.Count == count && implicits.All(m => items.Mods.ByHash(m.Hash)?.GenerationType == 5))
                    return unique with { Item = item };
            }
            return null;
        }

        ItemDrops.Drop? VaalGem(int gemLevel)
        {
            var eligible = items.All.Where(t => t.Supported && t.DropLevel <= level && t.Id != VaalBreachGemId
                && t.Id.StartsWith(VaalGemPrefix, StringComparison.Ordinal) && items.Gem(t)?.MaxLevel >= gemLevel).ToArray();
            if (eligible.Length == 0) return null;
            var type = eligible[rng.Next(eligible.Length)];
            var item = ItemCatalog.Create(type) with { Corrupted = true, GemExperience = items.Gem(type)!.ExperienceFor(gemLevel) };
            return new(item, type);
        }

        ItemDrops.Drop? CorruptedGem(bool levelled)
        {
            for (int i = 0; i < 16; i++)
                if (drops.GemDrop(level, rng) is { } drop && items.Gem(drop.Type) is { MaxLevel: 20 })
                {
                    var gem = levelled ? drop.Item with { GemExperience = -1 } : drop.Item with { Quality = 23 };
                    return drop with { Item = gem with { Corrupted = true } };
                }
            return null;
        }
    }

    // EnhancedMod rows have zero spawn weights. Pick a compatible class and force the affix
    // before rolling the remaining prefixes and suffixes. Class weights are estimated.
    static readonly (string Class, string Mod)[] TempleMods =
    [
        ("Gloves", "FireResistEnhancedModAilments"), ("Gloves", "ColdResistEnhancedModAilments__"),
        ("Gloves", "LightningResistEnhancedModAilments"), ("Boots", "MovementVelocityEnhancedModSpeed"),
        ("Ring", "IncreasedManaEnhancedModCost"), ("Amulet", "IncreasedLifeEnhancedMod"),
        ("Body Armour", "IncreasedLifeEnhancedBodyMod___"), ("Wand", "MinionDamageOnWeaponEnhancedMod__"),
        ("Helmet", "LocalIncreaseSocketedMinionGemLevelEnhancedMod"), ("Staff", "SpellDamageOnTwoHandWeaponEnhancedMod"),
    ];

    static ItemDrops.Drop? TempleRare(ItemCatalog items, ItemRolls rolls, int level, Random rng, bool fractured)
    {
        var (kind, id) = TempleMods[rng.Next(TempleMods.Length)];
        if (items.Mods.ById(id) is not { } mod || level < mod.Level || level > mod.MaxLevel) return null;
        var bases = items.All.Where(t => t.Class == kind && t.DropLevel <= level && ItemDrops.Droppable(t)
            && (fractured ? t.CanBeFractured : t.CanBeCorrupted)).ToArray();
        if (bases.Length == 0) return null;
        var type = ItemDrops.PickLevelWeighted(bases, level, rng);
        var (sockets, links) = items.DropSockets(type, level, rng);
        var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)level };
        var rare = rolls.Roll(item, ItemRarity.Rare, rng, guaranteed: mod) with { Identified = false };
        var result = fractured ? ItemRolls.FractureDropped(rare, type, rng) : rare with { Corrupted = true };
        return result == null ? null : new(result, type);
    }
}
