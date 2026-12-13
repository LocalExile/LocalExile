using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public sealed partial class PlayerInventories
{
    /// <summary>Replace a group of unchanged items with one result inside the first item's footprint.</summary>
    public InventoryItem? ExchangeGridItems(byte row, InventoryItem[] inputs, Item output, Func<Item, Shape?> shapeOf)
    {
        InventoryItem? result;
        lock (_lock)
        {
            if (row is not (MainInventory or ExpandedInventory) || !_items.TryGetValue(row, out var grid)
                || inputs.Any(input => _offered.ContainsKey(input.Id))) return null;
            result = ExchangeGridItems(grid, inputs, output, shapeOf, ref _nextItemId);
        }
        if (result is not null) Persist();
        return result;
    }

    internal static InventoryItem? ExchangeGridItems(List<InventoryItem> grid, InventoryItem[] inputs,
        Item output, Func<Item, Shape?> shapeOf, ref uint nextId)
    {
        if (inputs.Length < 2 || shapeOf(inputs[0].Item) is not { } space || shapeOf(output) is not { } size
            || size.Width > space.Width || size.Height > space.Height) return null;
        HashSet<uint> ids = [];
        foreach (var input in inputs)
            if (!ids.Add(input.Id) || input.Item is not { Reservation: null, Stolen: false, MercenaryLocked: false, StackSize: 1 }
                || !grid.Any(current => ReferenceEquals(current, input))) return null;

        var result = new InventoryItem(nextId++, inputs[0].X, inputs[0].Y, output);
        grid.RemoveAll(i => ids.Contains(i.Id));
        grid.Add(result);
        return result;
    }
}

public sealed partial class AccountStash
{
    public InventoryItem? ExchangeGridItems(int tab, InventoryItem[] inputs, Item output, Func<Item, PlayerInventories.Shape?> shapeOf)
    {
        InventoryItem? result;
        lock (_lock)
        {
            if ((uint)tab >= (uint)_tabs.Count || !StashRules.IsGrid(_tabs[tab].Saved.Type)) return null;
            result = PlayerInventories.ExchangeGridItems(_tabs[tab].Items, inputs, output, shapeOf, ref _nextItemId);
            if (result is null) return null;
            _itemNotesDirty = true;
        }
        Persist(tab);
        return result;
    }
}
