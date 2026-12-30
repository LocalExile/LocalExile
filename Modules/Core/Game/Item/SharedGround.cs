using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

// One ground per instance (InstanceGround): an item one player drops, or a monster drops for them, lies there for every
// client in the instance (its create is the area's record), and goes for all of them when someone picks it up. A client
// entering the area is given what lies there. Quest items and the start weapon can be picked up only by their player
// (InstanceGround.Add shared: false).
public static partial class Game
{
    // GameObjectTasks row 42 (HASH16 0x9c67 = 40039): attached to gold WorldItems on creation; S→C 0x2c3 UpdateTask
    // triggers AutoPickupWorldItem (0x14176f320), spawning coin_pickup.epk and playing SettlersLeague_GoldSpend.
    public const ushort AutoPickupWorldItemTask = 0x9c67;

    // 1-based WorldPopupIconTypes row for GoldCoin (row 3; 0x140cb1478 decrements the wire byte by 1).
    public const byte WorldPopupGoldCoin = 4;

    static readonly ushort[] GoldPickupTasks = [AutoPickupWorldItemTask];

    static IReadOnlyList<ushort>? GroundItemTasks(WorldItemObject item) => IsGold(item) ? GoldPickupTasks : null;

    // Evaluate at the cipher gate: a kill's delayed output may outlive the item's auto-pickup.
    // Creation and wake must stay together, before any competing pickup's removal can be sent.
    public static byte[]? GroundItemPresentation(Player player, uint id, bool justDropped,
        WorldItemObject? expected = null, bool includeWake = true)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !GameEvents.AllowsLoot(player)) return null;
        if (player.Instance.Ground.Get(id) is not { } item || expected is not null && !ReferenceEquals(item, expected)) return null;
        var (by, shared) = player.Instance.Ground.Origin(id);
        if (!shared && !ReferenceEquals(by, player)) return null;
        var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
            GroundBlob(player, id, item, justDropped));
        return includeWake ? [.. create, .. InstanceProtocol.EnterWakeZone(id)] : create;
    }

    // An item only its player may pick up (a quest item, the start weapon) is theirs alone to see.
    public static Task SendGroundItem(Player player,
        uint id, WorldItemObject item, string? log, bool justDropped = false) =>
        SendGroundItem(player, id, item, log, justDropped, still: null);

    public static Task SendGroundItem(Player player,
        uint id, WorldItemObject item, string? log, bool justDropped, Func<bool>? still)
    {
        if (still is not null && !still()) return Task.CompletedTask;
        if (!ReferenceEquals(player.Instance.Ground.Get(id), item)) return Task.CompletedTask;
        if (InAreaFrame(player) && player.Instance.Ground.Origin(id) is (var by, false))
        {
            if (by is Player owner
                && GroundItemPresentation(owner, id, justDropped, item, includeWake: false) is { } create)
                ShowGroundItemFor(owner, id, create, log);
            return Task.CompletedTask;
        }
        return SendWorldCreate(player, id,
            () => GroundItemPresentation(player, id, justDropped, item, includeWake: false),
            log, still: still, wake: true);
    }

    static void ShowGroundItemFor(Player viewer, uint id, byte[] create, string? log)
    {
        viewer.Area.Delta.Add(id, create, log, AreaDelta.Kind.Create, only: viewer);
        viewer.Area.Delta.Add(id, InstanceProtocol.EnterWakeZone(id), null, only: viewer);
    }

    static readonly Store<InstanceState, List<(uint Id, WorldItemObject Item, bool Show)>> GroundChanges = new();

    const int GroundItemViewCells = RelevanceTileRadius * TileSize + TileSize / 2;

    /// <summary>How far from the player, in cells along each axis, ground items stay on their client: receives the radius
    /// (<see cref="GroundItemViewCells"/>) and returns the one to use. Asked every frame; a change
    /// shows or hides what lies between the two at once. Null is the game's.</summary>
    public static Func<Player, int, int>? GroundItemViewCellsHook { get; set; }

    static int GroundItemViewCellsOf(Func<Player, int, int> hook, Player player)
    {
        try { return Math.Max(0, hook(player, GroundItemViewCells)); }
        catch (Exception ex)
        {
            GameServer.Core.Diagnostics.HookFailures.Report("Game.GroundItemViewCellsHook", null, ex.Message);
            return GroundItemViewCells;
        }
    }

    // LeaveWakeZone stops updates but leaves clickable labels behind. Retire only this client's copy.
    // The instance, other viewers and the shared entry replay keep the original ground object.
    internal static void StepGroundView(Player player, (int X, int Y) at)
    {
        // The wake pass can run before Joining replays this player's objects.
        if (!CurrentGameWork || player.Frames.WaitingFirstFrame(player)
            || (GameEvents.LootAllowed.Any && !GameEvents.AllowsLoot(player))) return;
        var area = player.Area;
        var ground = player.Instance.Ground;
        if (!GroundChanges.TryGetValue(player.Instance, out var changes))
            changes = GroundChanges.GetOrCreateValue(player.Instance);
        changes.Clear();
        var centre = (TileOf(at.X) * TileSize + TileSize / 2, TileOf(at.Y) * TileSize + TileSize / 2);
        int viewCells = GroundItemViewCellsHook is { } hook ? GroundItemViewCellsOf(hook, player) : GroundItemViewCells;
        ground.CollectViewChanges(player, centre, viewCells, changes);
        foreach (var (id, item, show) in changes)
        {
            // Chests can reserve a drop before the opening animation finishes. A viewer-only create
            // before the shared create would register this player as the item's sole recipient.
            if (!area.Objects.Has(id) && area.Delta.ViewerOf(id, player) is null)
                ground.DeferViewChange(player, id, show);
            else if (!show)
                area.Delta.HideFor(id, player, $"hide distant ground item 0x{id:x}");
            else if (!area.Delta.HasCreateFor(id, player))
            {
                if (GroundItemPresentation(player, id, justDropped: false, item, includeWake: false) is { } create)
                    ShowGroundItemFor(player, id, create, $"restore nearby ground item 0x{id:x}");
                else
                    ground.DeferViewChange(player, id, show);
            }
        }
    }

    // What lies on the instance's ground when a player enters: all of it for everyone when the player's entry generated the
    // area (a kept instance's items); a later player is given the area's items as the others have them (AreaObjectRecords),
    // and here only their own private ones.
    static void SyncGround(Player player, bool generated)
    {
        if (!GameEvents.AllowsLoot(player) || !CurrentGameWork || player.Closed || player.LeavingArea) return;
        var ground = player.Instance.Ground;
        ground.Observe(player);
        if (player.Character.Name is not null)
            ground.Reassign(by => (by is Player earlier
                && string.Equals(earlier.Character.Name, player.Character.Name, StringComparison.OrdinalIgnoreCase))
                || (by is string name && string.Equals(name, player.Character.Name, StringComparison.OrdinalIgnoreCase)), player);
        foreach (var (id, item) in ground.All())
        {
            var (by, shared) = ground.Origin(id);
            if (shared ? !generated || player.Area.Objects.Has(id)
                : !ReferenceEquals(by, player) || player.Area.Delta.ViewerOf(id, player) is not null) continue;
            var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
                GroundBlob(player, id, item, justDropped: false), headerU32: uint.MaxValue);
            if (!shared) ShowGroundItemFor(player, id, create, null);
            else
            {
                player.Area.Delta.Add(id, create, null, AreaDelta.Kind.Create);
                player.Area.Delta.Add(id, InstanceProtocol.EnterWakeZone(id));
            }
        }
    }
}
