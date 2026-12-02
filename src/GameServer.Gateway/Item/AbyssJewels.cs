using GameServer.Core.Protocol.Instance;

public static class AbyssJewels
{
    public const string StygianVise = "Metadata/Items/Belts/BeltAbyss";

    public static bool Is(Item jewel, ItemCatalog catalog) => catalog.ByHash(jewel.TypeHash)?.Class == "AbyssJewel";

    public static Item StygianSockets(Item item, IReadOnlyDictionary<uint, int> local)
    {
        int count = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXAbyssSockets), 0, SocketLayout.MaximumSockets);
        return item with { Sockets = [.. Enumerable.Repeat(new ItemSocket(SocketColour.Abyss), count)], Links = null };
    }

    public static Item EquipmentSockets(Item item, ItemCatalog.BaseType type, ItemCatalog catalog,
        IReadOnlyDictionary<uint, int> local, Random random)
    {
        int capacity = CurrencyEffects.SocketCapacity(item, type);
        int eyes = Math.Clamp(local.GetValueOrDefault(Stat.LocalHasXAbyssSockets), 0, capacity);
        var sockets = new List<ItemSocket>();
        if (!local.ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets))
        {
            var ordinary = catalog.DefaultSockets(type, item.ItemLevel, item.Quality, random,
                local.ContainsKey(Stat.LocalSocketsCannotBeWhite)).Sockets;
            sockets.AddRange(ordinary.Take(Math.Max(0, Math.Min(capacity, ordinary.Count) - eyes)));
        }
        int normal = sockets.Count;
        sockets.AddRange(Enumerable.Repeat(new ItemSocket(SocketColour.Abyss), eyes));
        return item with { Sockets = sockets, Links = normal > 1 ? [(byte)normal, .. Enumerable.Repeat((byte)1, eyes)] : null };
    }

    // Equipment and its socket contents share activation. The projected rolls never change the saved jewel.
    public static IEnumerable<Item> Sources(IEnumerable<Item> active, ItemCatalog catalog)
    {
        foreach (var item in active)
        {
            yield return item;
            foreach (var socket in item.Sockets)
            {
                if (socket is not { Colour: SocketColour.Abyss, Gem: { } jewel } || !Is(jewel, catalog)) continue;
                int effect = ItemModStats.Local(item, catalog.Mods).GetValueOrDefault(Stat.LocalSocketedAbyssJewelEffectPlusPct);
                yield return effect == 0 ? jewel : jewel with
                {
                    Mods = [.. jewel.Mods.Select(mod => catalog.Mods.ByHash(mod.Hash) is { } row ? mod with
                    {
                        Values = [.. mod.Values.Select((value, n) => n < row.Stats.Count && !row.Stats[n].Local
                            ? RadiusJewelCatalogue.ScaleEffect(value, effect) : value)],
                    } : mod)],
                };
            }
        }
    }

    public static void Count(IReadOnlyList<Item> active, ItemCatalog catalog, StatCatalog stats, Dictionary<uint, int> sources)
    {
        var kinds = new HashSet<string>();
        void Add(uint stat, int amount = 1)
        {
            if (stat is var key && amount != 0) sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + amount);
        }
        foreach (var item in active)
        {
            int minionAcc = ItemModStats.Local(item, catalog.Mods).GetValueOrDefault(Stat.LocalMinionAccuracyRatingWithMinionAbyssJewelSocketed);
            if (minionAcc != 0 && item.Sockets.Any(s => s is { Colour: SocketColour.Abyss, Gem: { } j }
                && catalog.ByHash(j.TypeHash)?.Id == "Metadata/Items/Jewels/JewelAbyssSummoner"))
                Add(Stat.MinionAccuracyRating, minionAcc);
            if (catalog.ByHash(item.TypeHash) is not { Class: "AbyssJewel" } type) continue;
            Add(Stat.NumberOfAbyssJewels);
            if (item.Rarity is ItemRarity.Magic or ItemRarity.Rare or ItemRarity.Unique)
                Add(Stat.Of($"number_of_{item.Rarity.ToString().ToLowerInvariant()}_abyss_jewels"));
            string? kind = type.Id switch
            {
                "Metadata/Items/Jewels/JewelAbyssMelee" => "melee",
                "Metadata/Items/Jewels/JewelAbyssRanged" => "ranged",
                "Metadata/Items/Jewels/JewelAbyssCaster" => "caster",
                "Metadata/Items/Jewels/JewelAbyssSummoner" => "minion",
                _ => null,
            };
            if (kind is null) continue;
            Add(Stat.Of($"number_of_{kind}_abyss_jewels"));
            if (kinds.Add(kind)) Add(Stat.NumberOfAbyssJewelTypes);
        }
        int abyssCount = sources.GetValueOrDefault(Stat.NumberOfAbyssJewels);
        if (abyssCount > 0 && sources.GetValueOrDefault(Stat.PenetrateElementalResistancePctPerAbyssalJewelAffectingYou) is int penPerAbyss and not 0)
            Add(Stat.BasePenetrateElementalResistancesPct, ActorScale.Saturate((long)penPerAbyss * abyssCount));
        int abyssTypes = sources.GetValueOrDefault(Stat.NumberOfAbyssJewelTypes);
        if (abyssTypes > 0 && sources.GetValueOrDefault(Stat.DamagePlusPctPerAbyssJewelType) is int dmgPerType and not 0)
            Add(Stat.DamagePlusPct, ActorScale.Saturate((long)dmgPerType * abyssTypes));
        if (sources.GetValueOrDefault(Stat.NumberOfMagicAbyssJewels) > 0
            && sources.GetValueOrDefault(Stat.MovementVelocityPlusPctWithMagicAbyssJewelSocketed) is int magicMove and not 0)
            Add(Stat.BaseMovementVelocityPlusPct, magicMove);
        if (sources.GetValueOrDefault(Stat.NumberOfRareAbyssJewels) > 0
            && sources.GetValueOrDefault(Stat.ElementalAilmentOnSelfDurationPlusPctWithRareAbyssJewelSocketed) is int rareAilment and not 0)
            Add(Stat.BaseAllAilmentDurationOnSelfPlusPct, rareAilment);
        if (sources.GetValueOrDefault(Stat.NumberOfUniqueAbyssJewels) > 0
            && sources.GetValueOrDefault(Stat.ReservationEfficiencyPlusPctWithUniqueAbyssJewelSocketed) is int uniqueRes and not 0)
            Add(Stat.BaseReservationEfficiencyPlusPct, uniqueRes);
    }
}
