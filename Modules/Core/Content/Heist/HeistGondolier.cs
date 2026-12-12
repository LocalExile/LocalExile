using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>The Rogue Harbour's second Gondolier (ClientStrings <c>HeistHubWaypoint</c>, "The Gondolier").</summary>
/// <remarks>hub_1.arm places two of them, both extending the Waypoint type with its components: <c>DogTraderHub</c> at room
/// cell (220, 110), which the Gateway makes the area's waypoint, and <c>DogTraderHub2</c> at (217, 209) at the south dock,
/// created here. Clicking either opens the World panel as a waypoint does.</remarks>
static class HeistGondolier
{
    const string Type = "Metadata/Terrain/Leagues/Heist/Hub/Objects/DogTraderHub2";
    static readonly uint TypeHash = InstanceEntities.ObjectTypeHash(Type);

    sealed record Placed(uint Id, WaypointObject Waypoint);
    sealed class Box { public Placed? Value; public readonly SemaphoreSlim Gate = new(1, 1); }
    static readonly ConditionalWeakTable<GameArea, Box> Areas = new();

    public static void Register(IModuleContext module)
    {
        string id = module.Manifest.Id;
        module.Lifetime.Own(new Cleanup(Areas.Clear));
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (HeistTables.IsRogueHarbour(player.Layout.Id)) await Spawn(player);
        });
        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if (!Areas.TryGetValue(player.Area, out var box) || box.Value is not { } placed || placed.Id != use.TargetId) return false;
            await UseWaypoint(player, use, placed.Waypoint, at);
            return true;
        });
    }

    static WaypointObject? Placement(Player player) =>
        player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == Type) is { } o
            ? new WaypointObject(o.X, o.Y, string.IsNullOrEmpty(o.Model) ? null : o.Model, o.Rotation,
                float.IsNaN(o.Z) ? null : o.Z, Active: 1, Type: Type)
            : null;

    static async Task Spawn(Player player)
    {
        var box = Areas.GetOrCreateValue(player.Area);
        await box.Gate.WaitAsync();
        try
        {
            if (box.Value is { } placed && player.Area.Objects.Has(placed.Id)) return;
            if (Placement(player) is not { } waypoint) return;
            // After a module reload the area still holds the one an earlier load created.
            var existing = player.Area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == TypeHash);
            if (existing.Id != 0) { box.Value = new(existing.Id, waypoint); return; }
            uint objectId = player.TakeObjectId();
            byte[] packet = InstanceEntities.CreateObject(objectId, TypeHash, waypoint.Blob());
            if (await SendWorldCreate(player, objectId, () => packet,
                    $"0x02bb Rogue Harbour Gondolier 0x{objectId:x} at ({waypoint.GridX}, {waypoint.GridY})", wake: true, awaitBirth: false))
                box.Value = new(objectId, waypoint);
        }
        finally { box.Gate.Release(); }
    }

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }
}
