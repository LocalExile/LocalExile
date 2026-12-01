using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// The floor airlocks between rooms (WorldAreas <c>SanctumFoyer_{floor}_{1..3}</c>, named after the floor: "Sanctum
/// Archives" …; ruleset <c>SanctumAirlockRules</c> 134; <c>one_door</c> / <c>two_door</c> / <c>three_door.arm</c>).
/// A reward room's way on leads here. The room's map pedestal (<c>SanctumMapDevice</c>, lore_book model) opens the
/// Sanctum Map; picking a room readies that room's door (<c>SanctumAirlockTransition</c>, <c>sanctum_ready</c> 1, door
/// order from <c>SanctumAirlocks</c>), and walking through it enters the room. The return portal goes back to the Foyer.
/// </summary>
public sealed class SanctumAirlock(SanctumEncounter encounter)
{
    public sealed class State
    {
        public uint MapDeviceId;
        public (int X, int Y) MapDevicePos;
        public uint ReturnPortalId;
        public (int X, int Y) ReturnPortalPos;
        public readonly List<(uint Id, int X, int Y)> Doors = [];
        public uint OpenDoorId;
        public SanctumRun.RoomNode? Chosen;
        /// <summary>Set (under the state's lock) by the first player to start spawning the objects: a second player
        /// entering at the same time does not spawn a second set.</summary>
        public bool Spawning;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<InstanceState, State> _states = new();

    State? Of(Player player) => _states.TryGetValue(player.Instance, out var s) ? s : null;

    /// <summary>Module unload: the airlocks' object records go (a reload clears the objects it finds, see SpawnObjects).</summary>
    public void Clear() => _states.Clear();

    public async Task OnPlayerEntered(Player player)
    {
        if (!SanctumTables.IsSanctumAirlockArea(player.Layout.Hash)) return;
        var run = encounter.LoadRun(player);
        if (run is not { Active: true } || run.Failed)
        {
            await SanctumEncounter.ReturnToFoyer(player, "Sanctum airlock without an active run");
            return;
        }

        var state = _states.GetOrCreateValue(player.Instance);
        bool spawn;
        lock (state)
        {
            spawn = !state.Spawning;
            state.Spawning = true;
        }
        if (spawn) await SpawnObjects(player, state);
        if (state.Chosen is null)
            await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: false);
        await Send(player, InstanceChat.ChatLine(state.Chosen is null
            ? "[Sanctum] Use the Sanctum Map to choose the next room."
            : $"[Sanctum] The way to {state.Chosen.DisplayName} is open."), "Sanctum airlock");
    }

    async Task SpawnObjects(Player player, State state)
    {
        var level = player.Layout.Level;
        var roomObjects = level?.RoomObjects ?? [];
        var tileObjects = level?.TileQuestObjects ?? [];

        var device = roomObjects.FirstOrDefault(o => o.Type == SanctumTables.MapDeviceObjectId);
        var at = device is null ? player.Layout.Near((player.Layout.SpawnX + 15, player.Layout.SpawnY - 15)) : (device.X, device.Y);
        var portal = roomObjects.FirstOrDefault(o => o.Type.EndsWith("/SanctumReturnPortal", StringComparison.Ordinal));

        // A module reload forgets the objects it put in this instance, which keeps them: clear the pedestal, doors and
        // return portal already there so one set stands, not one per reload.
        uint deviceType = InstanceEntities.ObjectTypeHash(SanctumTables.MapDeviceObjectId),
            doorType = InstanceEntities.ObjectTypeHash(SanctumTables.AirlockTransitionObjectId),
            gateType = InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath);
        foreach (var (oldId, typeHash, blob) in player.Area.Objects.SnapshotCreates())
            if (typeHash == deviceType || typeHash == doorType
                || typeHash == gateType && portal is not null && SanctumEncounter.IsSanctumPortal(blob, (portal.X, portal.Y), portal.Rotation,
                    SanctumTables.FoyerAreaHash, SanctumTables.PortalLabelHash))
                await SendWorldRemoval(player, oldId, $"0x02bd Sanctum airlock object 0x{oldId:x} (left over)");
        state.MapDevicePos = at;
        state.MapDeviceId = await SanctumEncounter.SpawnSanctumObject(player, SanctumTables.MapDeviceObjectId, at.X, at.Y,
            device?.Rotation ?? 0, "Sanctum Map", model: SanctumTables.AirlockMapDeviceModel);

        if (portal is not null)
        {
            state.ReturnPortalPos = (portal.X, portal.Y);
            state.ReturnPortalId = await SanctumEncounter.SpawnSanctumPortal(player, (portal.X, portal.Y), portal.Rotation,
                SanctumTables.FoyerAreaHash, SanctumTables.PortalLabelHash, "Sanctum Return Portal");
        }

        var doors = tileObjects.Concat(roomObjects)
            .Where(o => o.Type == SanctumTables.AirlockTransitionObjectId)
            .DistinctBy(o => (o.X, o.Y))
            .OrderBy(o => o.Y).ThenBy(o => o.X)
            .ToList();
        foreach (var door in doors)
        {
            uint id = await SanctumEncounter.SpawnSanctumObject(player, SanctumTables.AirlockTransitionObjectId,
                door.X, door.Y, door.Rotation, "Sanctum airlock door", model: string.IsNullOrEmpty(door.Model) ? null : door.Model);
            if (id != 0) state.Doors.Add((id, door.X, door.Y));
        }
        Console.WriteLine($"[sanctum] airlock {player.Layout.Id}: map device at ({at.X}, {at.Y}){(device is null ? " (fallback)" : "")}, " +
            $"{state.Doors.Count} door(s) [{string.Join(", ", doors.Select(d => $"({d.X}, {d.Y}) {d.Model}"))}], " +
            $"return portal {(state.ReturnPortalId != 0 ? $"({state.ReturnPortalPos.X}, {state.ReturnPortalPos.Y})" : "none")}");
    }

    /// <summary>A room picked on the airlock's Sanctum Map: readies its door (once; retail refuses a second pick).</summary>
    public async Task OnRoomChosen(Player player, SanctumRun run, SanctumRun.RoomNode node, int choiceIndex)
    {
        if (Of(player) is not { } state) return;
        if (state.Chosen is not null)
        {
            await Send(player, InstanceChat.ChatLine("[Sanctum] The next room has already been opened."), "Sanctum airlock already chosen");
            return;
        }
        state.Chosen = node;

        if (state.Doors.Count == 0)
        {
            // No door in the layout: a doorway beside the pedestal.
            var spot = player.Layout.Near((state.MapDevicePos.X + 20, state.MapDevicePos.Y));
            uint id = await SanctumEncounter.SpawnSanctumObject(player, SanctumTables.AirlockTransitionObjectId,
                spot.X, spot.Y, 0, "Sanctum airlock door");
            if (id != 0) state.Doors.Add((id, spot.X, spot.Y));
        }
        if (state.Doors.Count > 0)
        {
            int index = Math.Clamp(SanctumTables.DoorForChoice(run.CurrentFloor, state.Doors.Count, Math.Max(0, choiceIndex)), 0, state.Doors.Count - 1);
            state.OpenDoorId = state.Doors[index].Id;
            await SanctumEncounter.SetObjectState(player, state.OpenDoorId, "sanctum_ready", 1);
        }
        await SanctumWire.SyncCombatHud(player, run);
        await Send(player, InstanceChat.ChatLine($"[Sanctum] The way to {node.DisplayName} opens."), "Sanctum airlock door open");
    }

    public async Task<bool> OnObjectUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!SanctumTables.IsSanctumAirlockArea(player.Layout.Hash) || Of(player) is not { } state) return false;
        var run = encounter.LoadRun(player);
        if (run is not { Active: true })
        {
            await SanctumEncounter.ReturnToFoyer(player, "Sanctum airlock without an active run");
            return true;
        }

        if (use.TargetId == state.MapDeviceId && state.MapDeviceId != 0)
        {
            if (!await SanctumEncounter.WalkUpToSanctumObject(player, use, requestedAt, state.MapDevicePos)) return true;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            if (state.Chosen is not null)
            {
                await Send(player, InstanceChat.ChatLine($"[Sanctum] The way to {state.Chosen.DisplayName} is already open."), "Sanctum airlock chosen");
                return true;
            }
            await SanctumWire.SyncCombatHud(player, run, includeFloorMap: true, canChooseNextRoom: true);
            await SanctumWire.OpenSanctumMap(player, state.MapDeviceId);
            return true;
        }

        if (use.TargetId == state.ReturnPortalId && state.ReturnPortalId != 0)
        {
            if (!await SanctumEncounter.WalkUpToSanctumObject(player, use, requestedAt, state.ReturnPortalPos)) return true;
            await SanctumEncounter.ReturnToFoyer(player, "Sanctum airlock return portal");
            return true;
        }

        var door = state.Doors.FirstOrDefault(d => d.Id == use.TargetId);
        if (door.Id == 0) return false;
        if (door.Id != state.OpenDoorId || state.Chosen is not { } chosen)
        {
            await Send(player, InstanceChat.ChatLine("[Sanctum] Choose a room on the Sanctum Map first."), "Sanctum airlock door closed");
            return true;
        }
        if (!await SanctumEncounter.WalkUpToSanctumObject(player, use, requestedAt, (door.X, door.Y))) return true;
        await encounter.EnterRoom(player, run, chosen, newInstance: true);
        return true;
    }
}
