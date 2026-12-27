/// <summary>Item Quantity and Item Rarity support stats captured from the damage source.</summary>
public readonly record struct KillLootSupport(int Quantity, int Rarity)
{
    public static KillLootSupport Read(IReadOnlyDictionary<uint, int>? stats) => stats is null ? default :
        new(stats.GetValueOrDefault(Stat.BaseKilledMonsterDroppedItemQuantityPlusPct),
            stats.GetValueOrDefault(Stat.BaseKilledMonsterDroppedItemRarityPlusPct));

    public static KillLootSupport Read(Func<uint, int> get) =>
        new(get(Stat.BaseKilledMonsterDroppedItemQuantityPlusPct), get(Stat.BaseKilledMonsterDroppedItemRarityPlusPct));

    public void Record(SpawnedMonster monster)
    {
        monster.KilledWithItemQuantityPct = Quantity;
        monster.KilledWithItemRarityPct = Rarity;
    }
}

/// <summary>The originating loot modifiers of a degeneration effect and the time it started on this victim.</summary>
public readonly record struct DegenLootSource(double Started, KillLootSupport Loot)
{
    internal bool Precedes(DegenLootSource other) =>
        Started != other.Started ? Started < other.Started
        : Loot.Quantity != other.Loot.Quantity ? Loot.Quantity > other.Loot.Quantity
        : Loot.Rarity > other.Loot.Rarity;

    public static DegenLootSource? Earliest(DegenLootSource? first, DegenLootSource? other) =>
        other is { } source && (first is null || source.Precedes(first.Value)) ? source : first;

    public static DegenLootSource? Include(DegenLootSource? first, double start, double end, double sample, KillLootSupport loot) =>
        start <= sample && sample < end ? Earliest(first, new(start, loot)) : first;
}
