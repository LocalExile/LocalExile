using static Game;

/// <summary>
/// The one scaling rule for ordinary chests and strongboxes (poewiki Drop rate; client
/// <c>map_disable_chest_drop_scaling</c>): the area's quantity and rarity (map mods, Eldritch altars, Meticulous
/// Appraiser, as <see cref="Game.LootModifiersOf"/> builds them) and the party's bonus apply; the player's own
/// quantity and rarity never do. A party-exempt container (Cartographer's, Diviner's, fixed contents, or an area with
/// the disable stat) gets no party bonus. League rewards, boss drops and natural maps do not use this.
/// </summary>
public readonly record struct ContainerLoot(LootModifiers Area, PartyFactors Party)
{
    /// <param name="area">The area loot when the caller already built it (a strongbox's own map stats); else
    /// <see cref="Game.LootModifiersOf"/>.</param>
    /// <param name="partyExempt">The container itself takes no party bonus.</param>
    public static ContainerLoot Of(Player player, LootModifiers? area = null, bool partyExempt = false, int? areaLevel = null)
    {
        var loot = area ?? LootModifiersOf(player, areaLevel: areaLevel);
        bool off = partyExempt || (MapModsOf(player)?.Get(global::Stat.MapDisableChestDropScaling) ?? 0) != 0;
        return new(loot, off ? PartyFactors.Solo : PartyFactorsOf(player));
    }

    /// <summary>Area quantity (and the container's own) times the party's quantity; the league multiplier is the caller's.</summary>
    public double Quantity(int containerIiqPct = 0) => Area.ContainerQuantityFactor(containerIiqPct) * Party.Quantity;

    /// <summary>Area increased rarity (and the container's own); the party adds none.</summary>
    public int IncreasedRarity(int containerIirPct = 0) => Area.ContainerIncreasedRarityPct(containerIirPct);

    /// <summary>Area quantity alone, for gold, maps and other piles that take the area but not the party's item bonus.</summary>
    public double AreaQuantity => Area.AreaQuantityFactor;

    /// <summary>The party's gold and currency factor (+100% per additional player).</summary>
    public double GoldQuantity => Area.AreaQuantityFactor * Party.Currency;

    /// <summary>For <see cref="ItemDrops.Roll"/>: the party's currency, unique and quantity split, so the classes the
    /// party bonus does not cover stay at the solo rate there.</summary>
    public DropCategoryMultipliers Categories => Party.Quantity > 1.0
        ? new(PartyCurrencyRatio: Party.Currency / Party.Quantity, PartyUniqueMultiplier: Party.Unique, PartyQuantityFactor: Party.Quantity)
        : DropCategoryMultipliers.Neutral;

    /// <summary>Drops the unlisted item classes again with probability 1 - 1/party factor (as <see cref="ItemDrops.Roll"/>
    /// does), for containers that scale a flat item count by the party factor.</summary>
    public void KeepSoloRate(List<ItemDrops.Drop> drops, Random rng)
    {
        if (Party.Quantity <= 1.0) return;
        double keep = 1.0 / Party.Quantity;
        for (int i = drops.Count - 1; i >= 0; i--)
            if (!ItemDrops.IsPartyScaled(drops[i]) && rng.NextDouble() >= keep) drops.RemoveAt(i);
    }
}
