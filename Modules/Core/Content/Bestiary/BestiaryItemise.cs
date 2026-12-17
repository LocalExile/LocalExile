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

    /// <summary>Takes a stored beast out of the Menagerie as an Imprinted Bestiary Orb, paying one Bestiary Orb.</summary>
    public static Task<string?> TakeOut(Player player, ulong beastId) => TakeOut(player, beastId, payOrb: true);

    /// <summary>Takes a stored beast out of the Menagerie as an Imprinted Bestiary Orb, paying one Bestiary Orb when
    /// <paramref name="payOrb"/>. The orb goes to the first free cell of the main inventory (by item footprints), else to an
    /// empty cursor; with neither, nothing is spent. Returns a reason when it cannot.</summary>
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
        byte placedRow = PlayerInventories.MainInventory;
        ItemMoves.Price? paid = null;
        string? refusal = Saves.Atomically<string?>(() =>
        {
            if (payOrb && (orbHash is not uint h || items.Count(PlayerInventories.MainInventory, h) < 1))
                return "You need a Bestiary Orb in your inventory.";
            // Pre-check space before mutating so a full inventory never throws and rolls back caches/lifetimes.
            // PlayerInventories.Pay consumes the smallest unoffered stack first, so any 1-stack frees its cell.
            bool hasRoom = items.FreeCell(PlayerInventories.MainInventory, 1, 1, ShapeOf) is not null
                || (payOrb && orbHash is uint oh && items.Items(PlayerInventories.MainInventory)
                    .Any(i => i.Item.TypeHash == oh && !items.IsOffered(i.Id) && i.Item.StackSize == 1))
                || items.Items(PlayerInventories.Cursor).Count == 0;
            if (!hasRoom) return "Your inventory is full.";
            if (!BestiaryCaptures.Consume(world.AccountData, [beast.Id]))
                return "That beast is not in your Menagerie.";
            if (payOrb) paid = new(items.Pay(PlayerInventories.MainInventory, orbHash!.Value, 1), null);
            // After the payment, which may free the orb's own cell.
            if (items.FreeCell(PlayerInventories.MainInventory, 1, 1, ShapeOf) is { } cell)
                placed = items.Add(PlayerInventories.MainInventory, cell.X, cell.Y, orb);
            else if (items.Items(PlayerInventories.Cursor).Count == 0)
            {
                placedRow = PlayerInventories.Cursor;
                placed = items.Add(PlayerInventories.Cursor, 0, 0, orb);
            }
            return null;
        });
        if (refusal is not null) return refusal;
        if (paid?.Inventory is { } p)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory), [.. p.Removed, .. p.Changed.Select(c => c.Id)], p.Changed),
                "Bestiary Orb spent");
        if (placed is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(placedRow),
                items.NextRevision(placedRow), [], [placed]), $"Imprinted Bestiary Orb made (inventory row {placedRow})");
        await Send(player, InstanceBestiary.RemoveBeasts([BestiaryCaptures.WireId(beast.Id)]), $"0x021c beast {beast.Id} itemised");
        return null;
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
        IReadOnlyList<BestiaryCaptures.Beast> evicted = [];
        bool newSpecies = false;
        bool done = Saves.Atomically(() =>
        {
            if (items.Remove(row, used.Id) is null) return false;
            added = BestiaryCaptures.Restore(world.AccountData, beast, out evicted);
            newSpecies = BestiaryCaptures.RememberSpecies(player, added.Concat(evicted));
            return added.Count > 0;
        });
        if (!done) return true;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [used.Id], []),
            "Imprinted Bestiary Orb used");
        await BestiaryAltar.Captured(player, added, evicted, newSpecies);
        return true;
    }
}
