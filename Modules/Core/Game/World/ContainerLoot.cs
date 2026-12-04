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

    /// <summary>The unique-chance ratio on top of <see cref="Quantity"/> (which already scales unique rolls by the
    /// party's quantity): the party's unique factor in total.</summary>
    public double UniqueChanceRatio => Party.Quantity > 0 ? Party.Unique / Party.Quantity : 1.0;

    /// <summary>For <see cref="ItemDrops.Roll"/>: the party's currency, unique and quantity split, so the classes the
    /// party bonus does not cover stay at the solo rate there. Scarabs take no party bonus, so their ratio undoes the
    /// party part of the pile's quantity.</summary>
    public DropCategoryMultipliers Categories => Party.Currency > 1.0 || Party.Quantity > 1.0
        ? new(PartyCurrencyRatio: Party.Currency / Party.Quantity, PartyUniqueMultiplier: UniqueChanceRatio,
            ScarabQuantityRatio: 1.0 / Party.Quantity, PartyQuantityFactor: Party.Quantity, PartyScaled: PartyScaledRule)
        : DropCategoryMultipliers.Neutral;

    /// <summary>Drops the unlisted item classes again with probability 1 - 1/party factor (as <see cref="ItemDrops.Roll"/>
    /// does), for containers that scale a flat item count by the party factor; currency then gets the extra rolls up to
    /// the party's currency factor (never a type that ignores quantity bonuses). Items that ignore quantity bonuses
    /// (Cartographer's Chisel, Orb of Horizons) are not party-scaled.</summary>
    public void KeepSoloRate(List<ItemDrops.Drop> drops, Random rng, ItemDrops source, int level, DropContext? context)
    {
        if (Party.Quantity <= 1.0 && Party.Currency <= 1.0) return;
        double keep = 1.0 / Party.Quantity;
        for (int i = drops.Count - 1; i >= 0; i--)
            if ((drops[i].Type.IgnoreQuantBonus || !IsPartyScaled(drops[i])) && keep < 1.0 && rng.NextDouble() >= keep)
                drops.RemoveAt(i);
        double extra = Party.Currency / Party.Quantity - 1.0;
        if (extra <= 0) return;
        int count = drops.Count;
        for (int i = 0; i < count; i++)
        {
            if (drops[i].Type.Class != "StackableCurrency" || drops[i].Type.IgnoreQuantBonus) continue;
            int rolls = (int)Math.Floor(extra) + (rng.NextDouble() < extra - Math.Floor(extra) ? 1 : 0);
            for (int r = 0; r < rolls; r++)
                if (source.CurrencyDrop(level, rng, weights: null, context: context) is { } more && !more.Type.IgnoreQuantBonus)
                    drops.Add(more);
        }
    }
}
