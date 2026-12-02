using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// Itemised beasts: a captured beast taken out of the Menagerie becomes an Imprinted Bestiary Orb
/// (CurrencyItemisedCapturedMonster: its CapturedMonster component names the variety, its item level is the beast's). The beast itself rides in the item's ContentData, which the saves keep.
/// </summary>
public static class BestiaryItemise
{
    public const string OrbType = "Metadata/Items/Currency/CurrencyItemiseCapturedMonster";
    public const string ImprintedType = "Metadata/Items/Currency/CurrencyItemisedCapturedMonster";
    const string BeastKey = "Bestiary/Beast";

    /// <summary>An Imprinted Bestiary Orb holding <paramref name="beast"/>, or null when the base is missing.</summary>
    public static Item? Imprint(ItemCatalog catalog, BestiaryCaptures.Beast beast)
    {
        if (catalog.ById(ImprintedType) is not { Supported: true } type) return null;
        return ItemCatalog.Create(type) with
        {
            ItemLevel = beast.Level,
            ContentData = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Item.CapturedMonsterKey] = BestiaryRecipes.VarietyHash(beast.Variety).ToString(),
                [BeastKey] = JsonSerializer.Serialize(beast),
            },
        };
    }

    /// <summary>Takes a stored beast out of the Menagerie as an Imprinted Bestiary Orb in the main inventory, paying one
    /// Bestiary Orb when <paramref name="payOrb"/>. Returns a reason when it cannot.</summary>
    public static async Task<string?> TakeOut(Player player, ulong beastId, bool payOrb)
    {
        var world = WorldOf(PlayerOf(player));
        var catalog = ItemsFor(player);
        var beast = BestiaryCaptures.Load(world.AccountData).FirstOrDefault(b => b.Id == beastId);
        if (beast is null) return "That beast is not in your Menagerie.";
        if (Imprint(catalog, beast) is not { } orb) return "The Imprinted Bestiary Orb is not in the game data.";
        uint? orbHash = catalog.ById(OrbType)?.Hash;
        var items = ItemsOf(player);
        InventoryItem? placed = null;
        ItemMoves.Price? paid = null;
        bool done = Saves.Atomically(() =>
        {
            if (payOrb && (orbHash is not uint h || items.Count(PlayerInventories.MainInventory, h) < 1)) return false;
            if (!BestiaryCaptures.Consume(world.AccountData, [beast.Id])) return false;
            if (payOrb) paid = new(items.Pay(PlayerInventories.MainInventory, orbHash!.Value, 1), null);
            placed = Place(items, orb);
            return true;
        });
        if (!done) return payOrb ? "You need a Bestiary Orb in your inventory." : "That beast is not in your Menagerie.";
        if (paid?.Inventory is { } p)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory), [.. p.Removed, .. p.Changed.Select(c => c.Id)], p.Changed),
                "Bestiary Orb spent");
        if (placed is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory), [], [placed]), "Imprinted Bestiary Orb made");
        await Send(player, InstanceBestiary.RemoveBeasts([BestiaryCaptures.WireId(beast.Id)]), $"0x021c beast {beast.Id} itemised");
        return null;
    }

    /// <summary>The first free cell of the main inventory for a 1 × 1 item, or the cursor when it is full.</summary>
    static InventoryItem Place(PlayerInventories items, Item item)
    {
        var taken = items.Items(PlayerInventories.MainInventory).Select(i => (i.X, i.Y)).ToHashSet();
        for (byte y = 0; y < 5; y++)
            for (byte x = 0; x < 12; x++)
                if (!taken.Contains((x, y))) return items.Add(PlayerInventories.MainInventory, x, y, item);
        return items.Add(PlayerInventories.Cursor, 0, 0, item);
    }

    /// <summary>GameEvents.ItemUse: an Imprinted Bestiary Orb puts its beast back in the Menagerie (as a new capture).</summary>
    public static async Task<bool> Use(Player player, byte row, InventoryItem used, ItemCatalog.BaseType type)
    {
        if (type.Id != ImprintedType) return false;
        if (used.Item.ContentData?.GetValueOrDefault(BeastKey) is not { } text
            || JsonSerializer.Deserialize<BestiaryCaptures.Beast>(text) is not { } beast)
        {
            await PlayerOf(player).Tell("This Imprinted Bestiary Orb holds no beast.");
            return true;
        }
        var world = WorldOf(PlayerOf(player));
        var items = ItemsOf(player);
        IReadOnlyList<BestiaryCaptures.Beast> added = [];
        bool done = Saves.Atomically(() =>
        {
            if (items.Remove(row, used.Id) is null) return false;
            added = BestiaryCaptures.Restore(world.AccountData, beast);
            return added.Count > 0;
        });
        if (!done) return true;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [used.Id], []),
            "Imprinted Bestiary Orb used");
        await BestiaryAltar.Captured(player, added);
        return true;
    }
}
