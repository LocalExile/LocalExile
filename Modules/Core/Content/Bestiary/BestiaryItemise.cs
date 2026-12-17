using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// Itemised beasts: a captured beast taken out of the Menagerie becomes an Imprinted Bestiary Orb
/// (CurrencyItemisedCapturedMonster: its CapturedMonster component names the variety, its item level is the beast's). The beast itself rides in the item's ContentData, which the saves keep.
/// </summary>
public static class BestiaryItemise
{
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

    /// <summary>Itemises a stored beast into the main inventory or an empty cursor. Returns a reason if it cannot be moved.</summary>
    public static async Task<string?> TakeOut(Player player, ulong beastId)
    {
        var world = WorldOf(PlayerOf(player));
        var catalog = ItemsFor(player);
        var beast = BestiaryCaptures.Load(world.AccountData).FirstOrDefault(b => b.Id == beastId);
        if (beast is null) return "That beast is not in your Menagerie.";
        if (Imprint(catalog, beast) is not { } orb) return "The Imprinted Bestiary Orb is not in the game data.";
        var items = ItemsOf(player);
        InventoryItem? placed = null;
        byte placedRow = PlayerInventories.MainInventory;
        string? refusal = Saves.Atomically<string?>(() =>
        {
            var cell = items.FreeCell(PlayerInventories.MainInventory, 1, 1, ShapeOf);
            if (cell is null && items.Items(PlayerInventories.Cursor).Count != 0)
                return "Your inventory is full.";
            if (!BestiaryCaptures.Consume(world.AccountData, [beast.Id]))
                return "That beast is not in your Menagerie.";
            if (cell is { } free)
                placed = items.Add(PlayerInventories.MainInventory, free.X, free.Y, orb);
            else
            {
                placedRow = PlayerInventories.Cursor;
                placed = items.Add(PlayerInventories.Cursor, 0, 0, orb);
            }
            return null;
        });
        if (refusal is not null) return refusal;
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
            newSpecies = BestiaryCaptures.RememberSpecies(player, evicted);
            return added.Count > 0;
        });
        if (!done) return true;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [used.Id], []),
            "Imprinted Bestiary Orb used");
        await BestiaryAltar.Captured(player, added, evicted, newSpecies);
        return true;
    }
}
