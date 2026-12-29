using GameServer.Core.Protocol.Instance;


/// <summary>A client-only view of the personal stash's crafting currencies. Never saved or spendable as items.</summary>
public static class BenchBalance
{
    public static IReadOnlyList<InventoryItem> Snapshot(AccountStash stash, ItemCatalog catalog, BenchCrafting bench)
    {
        var hashes = bench.All.SelectMany(r => r.Costs).Select(c => c.Currency).ToHashSet();
        if (catalog.Find(CurrencyEffects.VaalOrb) is { } vaal) hashes.Add(vaal.Hash);
        return DisplayStacks(catalog, hashes.Select(hash => (hash, stash.CountOf(hash))));
    }

    public const int MaxDisplayStacks = 255 * 255;

    public static IReadOnlyList<InventoryItem> DisplayStacks(ItemCatalog catalog, IEnumerable<(uint Hash, int Count)> balances)
    {
        var items = new List<InventoryItem>();
        foreach (var (hash, amount) in balances.OrderBy(b => b.Hash))
        {
            if (catalog.ByHash(hash) is not { } type) continue;
            int count = amount;
            while (count > 0)
            {
                int index = items.Count;
                if (index >= MaxDisplayStacks) return items;
                int stack = Math.Min(count, ushort.MaxValue);
                items.Add(new(0xef000000u + (uint)index, (byte)(index % 255), (byte)(index / 255),
                    ItemCatalog.Create(type) with { StackSize = (ushort)stack }));
                count -= stack;
            }
        }
        return items;
    }
}
