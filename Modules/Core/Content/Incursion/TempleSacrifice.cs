using GameServer.Core;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Incursion;

/// <summary>0x142169dd0 case 0x19 → 0x140dd9910 (tier minus one). 0x1404e8000 builds a 2×4 grid
/// in IncursionSacrifice, plus (0,4) only in the Apex. The button sends just 0x224 (0x1404e7f90).</summary>
static class TempleSacrifice
{
    const byte Row = 32;
    const string Prefix = "Metadata/Terrain/Leagues/Incursion/Objects/SacrificeRoomDevice";
    sealed record Window(InstanceState Area, uint Id, PlacedTileObject At, int Tier, int Reach);
    static readonly ConditionalWeakTable<Player, Window> Windows = new();
    // IncursionUniqueUpgradeComponents binds BaseUnique (Words) to UpgradeCurrency. Result names
    // are the corresponding upgraded Temple uniques, not a random item from the same class.
    static readonly Dictionary<string, string> Upgrades = new()
    {
        ["Architect's Hand"] = "Slavedriver's Hand", ["Mask of the Spirit Drinker"] = "Mask of the Stitched Demon",
        ["Apep's Slumber"] = "Apep's Supremacy", ["Sacrificial Heart"] = "Zerphi's Heart",
        ["Tempered Flesh"] = "Transcendent Flesh", ["Tempered Spirit"] = "Transcendent Spirit",
        ["Tempered Mind"] = "Transcendent Mind", ["Soul Catcher"] = "Soul Ripper",
        ["Dance of the Offered"] = "Omeyocan", ["Coward's Chains"] = "Coward's Legacy",
        ["Story of the Vaal"] = "Fate of the Vaal",
    };
    static readonly Dictionary<string, int> Vials = new();

    public static void Load()
    {
        Vials.Clear();
        var words = ClientTables.TableOrEmpty("Words");
        foreach (var row in ClientTables.TableOrEmpty("IncursionUniqueUpgradeComponents"))
            if (row.IntOrNull("BaseUnique") is int word && words.Row(word)?.TextOrNull("Text") is { } name
                && row.IntOrNull("UpgradeCurrency") is int vial && Upgrades.ContainsKey(name)) Vials[name] = vial;
    }

    public static void Register(string owner)
    {
        GameEvents.InventoryPlacementRefusal.Add(owner, Refuse);
        GameEvents.Packet(0x224).Add(owner, async (player, bytes) =>
        {
            if (bytes.Length == 2 && Active(player) is { } window) await Submit(player, window);
            return true;
        });
        GameEvents.PlayerLeaving.Add(owner, (player, _) =>
        {
            if (Windows.Remove(player)) ReturnInputs(player);
            return Task.CompletedTask;
        });
    }

    public static bool Altar(string type) => type is Prefix + "1" or Prefix + "2" or Prefix + "3";

    public static async Task Open(Player player, uint id, PlacedTileObject at, int reach)
    {
        if (!TempleDevices.Owner(player) || player.Instance.ChestOpened(at.X, at.Y)) return;
        int tier = at.Type[^1] - '0';
        Windows.AddOrUpdate(player, new(player.Instance, id, at, tier, reach));
        await Send(player, InstanceWaypoints.OpenUi(0x19, (uint)(tier - 1)), $"0x007b Altar of Sacrifice tier {tier}");
    }

    static Window? Active(Player player) =>
        Windows.TryGetValue(player, out var w) && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
        && player.Instance == w.Area && TempleDevices.Owner(player) && player.Area.Objects.Has(w.Id)
        && !w.Area.ChestOpened(w.At.X, w.At.Y)
        && PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (w.At.X, w.At.Y), w.Reach) ? w : null;

    static bool Equipment(Item item, ItemCatalog.BaseType type) =>
        item.Rarity == ItemRarity.Unique && !item.MercenaryLocked && item.SkinTransferSource is null
        && !item.Mirrored && !item.Vestigial && item.Sockets.All(s => s.Gem is null)
        && (type.Tags.Contains("weapon") || type.Tags.Contains("armour") || type.Class is "Ring" or "Belt" or "Amulet"
            or "Quiver" or "Jewel" or "AbyssJewel" || item.Components.Contains("Flask"));

    static string? Refuse(InventoryPlacement p)
    {
        if (p.Row != Row) return null;
        if (Active(p.Player) is not { } w || ItemsFor(p.Player).ByHash(p.Item.TypeHash) is not { } type)
            return "no active sacrifice altar";
        if (p.Y == 4) return w.Tier == 3 && p.X == 0 && Vials.ContainsValue(type.Row) && p.Item.StackSize == 1
            ? null : "place a single Temple vial in the Apex";
        return p.Y + type.Height <= 4 && Equipment(p.Item, type)
            && !ItemsOf(p.Player).Items(Row).Any(i => i.Y < 4 && i.Id != p.Replaced?.Id) ? null : "one unique equipment item";
    }

    // Return any untouched inputs on departure. If the backpack is full, the saved altar row
    // keeps the item for retrieval on the next visit, including across disconnects.
    static void ReturnInputs(Player player) => Saves.Atomically(() =>
    {
        var items = ItemsOf(player);
        foreach (var held in items.Items(Row))
            if (!items.IsOffered(held.Id) && ShapeOf(held.Item) is { } shape
                && items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf) is { } at
                && items.Remove(Row, held.Id) is { } item)
                items.Add(PlayerInventories.MainInventory, at.X, at.Y, item.Item);
    });

    static async Task Submit(Player player, Window w)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var uniques = UniquesFor(player);
        var random = AreaRng(player);
        List<uint> gone = [];
        var result = Saves.Atomically<InventoryItem?>(() =>
        {
            var inputs = items.Items(Row);
            if (inputs.Count is < 1 or > 2 || items.Items(PlayerInventories.Cursor).Count > 0
                || inputs.Any(i => items.IsOffered(i.Id)) || inputs.FirstOrDefault(i => i.Y < 4) is not { } target
                || catalog.ByHash(target.Item.TypeHash) is not { } type || !Equipment(target.Item, type)) return null;
            Item? next;
            if (inputs.Count == 2)
            {
                if (w.Tier != 3 || inputs.FirstOrDefault(i => i.Y == 4 && i.X == 0) is not { } vial
                    || vial.Item.StackSize != 1 || uniques.NameOf(target.Item) is not { } name
                    || !Vials.TryGetValue(name, out int row) || catalog.ByHash(vial.Item.TypeHash)?.Row != row) return null;
                next = uniques.Create(Upgrades[name], random);
                if (next is not null) next = next with { ItemLevel = target.Item.ItemLevel };
            }
            else
            {
                // ClientStrings 3979–81. [ESTIMATE] Use the area's normal unique drop weights.
                int level = MapRunOf(player)!.Area.Level;
                next = DropsFor(player).UniqueDrop(level, random, t => w.Tier == 1 || t.Class == type.Class)?.Item;
            }
            if (next is null || Active(player) != w || !w.Area.OpenChest(w.At.X, w.At.Y)) return null;
            foreach (var input in inputs)
            {
                if (items.Remove(Row, input.Id) is null) throw new InvalidOperationException("Sacrifice input disappeared");
                gone.Add(input.Id);
            }
            return items.Add(PlayerInventories.Cursor, 0, 0, next);
        });
        if (result is null)
        {
            await PlayerOf(player).Tell("Check the unique item and vial, and clear your cursor before sacrificing.");
            return;
        }
        Windows.Remove(player);
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(Row), items.NextRevision(Row), gone, []), "Sacrifice inputs spent");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [], [result]), "Altar of Sacrifice reward");
        await SendWorldRecord(player, w.Id, InstanceEntities.TransitionableUpdate(w.Id, 4, 2), "Sacrifice altar spent");
    }
}
