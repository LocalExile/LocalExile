using GameServer.Core.Protocol.Instance;

/// <summary>
/// An area's instances and when one is made again: a town keeps one live instance per league and a character's hideout
/// one per character (<see cref="GameServer.Core.World.InstanceRegistry"/>), an empty instance is gone six minutes after
/// its last player leaves, and a map's own instance is never remade. So the instance a map was entered from is often
/// gone by the time the player comes back, and Auth refuses a transfer to it ("instance N unavailable in this league"),
/// leaving the player where they are. Both the portal back (Portals) and the death screen's "Resurrect at Checkpoint"
/// (Game) ask here first.
/// </summary>
public static class AreaInstances
{
    /// <summary>Whether the area's instance is made again on the next entry: a town (one live instance per league) or a
    /// character's hideout (one per character). A map's own instance is not.</summary>
    public static bool RecreatedOnEntry(ushort area) =>
        WaypointCatalog.Areas.IsTown(area) || HideoutCatalog.ByArea(area) is not null;

    /// <summary>Asks Auth whether the specific instance is no longer live (independently of chooser visibility, so
    /// party members and map guests accurately detect live instances created by someone else).</summary>
    public static async Task<bool> Gone(Player player, ushort area, ulong instance) =>
        instance != 0 && Gone(await InstanceControl.CallAsync(new ControlRequest
        {
            Op = "exists",
            Ticket = player.Ticket,
            Area = area,
            Instance = instance,
        }), instance);

    /// <summary>Whether Auth's answer (<c>exists</c> or <c>list</c>) confirms the instance is no longer live (a transfer
    /// to it would be refused). Errors or incomplete replies return false so transient failures never drop a route.</summary>
    public static bool Gone(ControlResponse listed, ulong instance) =>
        listed.Ok && (listed.Exists is bool exists
            ? !exists
            : listed.Instances is { } available && available.All(i => i.Id != instance));
}
