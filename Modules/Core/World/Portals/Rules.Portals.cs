using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

static partial class PortalsRules
{
    internal static bool CanViewRun(Player player, MapDevice.OpenMap run, bool visiting = false, uint party = 0)
    {
        if (string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)) return true;
        if (player.Character.Ssf) return false;
        if ((run.Entrance ?? run.ReturnTo)?.Personal != true) return true;
        // Personal devices never broadcast on activation. Only an explicit party visit may borrow this view.
        return visiting && player.Layout.Id == MapDevice.EndgameTownArea
            && run.Entrance is { } at && at.Area == player.Layout.Hash && at.Instance == player.InstanceNumber
            && MapDevice.OpenOf(CharacterName(player)) is not { PortalsLeft: > 0, Entrance.Personal: true }
            && GameEvents.ResolvePartyMembers(player).Any(m => !m.Character.Ssf && (party == 0 || m.PartyId == party)
                && string.Equals(CharacterName(m), run.Owner, StringComparison.OrdinalIgnoreCase));
    }

    // A personal device can replace its owner's shared run while guests are still at the old device.
    internal static async Task ShowActivatedMap(Player player, MapDevice.OpenMap open)
    {
        foreach (var visitor in Program.InGame.Keys.Append(player).Distinct())
        {
            if (visitor.Closed || visitor.LeavingArea) continue;
            bool here = visitor.InstanceNumber == player.InstanceNumber && visitor.Layout.Hash == player.Layout.Hash
                && CanViewRun(visitor, open);
            var previous = visitor.MapPortalRun;
            if (!here && !string.Equals(previous?.Owner, open.Owner, StringComparison.OrdinalIgnoreCase)) continue;
            if (MapDevice.OpenOf(open.Owner)?.Run != open.Run) return;
            if (previous?.Run == open.Run) continue;
            try
            {
                if (previous is not null) await RemoveMapPortals(visitor, previous);
                if (here) await SpawnMapPortals(visitor, open, opening: true);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { } // Another visitor disconnected.
        }
    }

    internal static async Task RetireMapPortal(MapDevice.OpenMap run, int index)
    {
        foreach (var visitor in Program.InGame.Keys.Where(c => !c.Closed && c.MapPortalRun?.Run == run.Run))
        {
            uint[] ids;
            lock (visitor.MapPortals)
            {
                if (visitor.MapPortalRun?.Run != run.Run) continue;
                ids = [.. visitor.MapPortals.Where(p => p.Value.Index == index).Select(p => p.Key)];
                foreach (uint id in ids) visitor.MapPortals.Remove(id);
            }
            try
            {
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = visitor;
                try
                {
                    foreach (uint id in ids)
                    {
                        await SendMapPortals(visitor, MapDeviceHere(visitor)?.Id ?? 0, run.Area.Hash16, closed: id);
                        global::Game.RemoveAfterDelay(visitor, id, 0.5, $"map portal {index} used");
                    }
                }
                finally { Program.ViewOf.Value = previousView; }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { } // A departing observer cannot stop entry.
        }
        // A device that opens one portal at a time stands the next one, at the same place, once the last is taken.
        if (MapDevice.OpenOf(run.Owner) is not { PortalsLeft: > 0 } next || next.Run != run.Run) return;
        foreach (var visitor in Program.InGame.Keys.Where(c => !c.Closed && !c.LeavingArea && c.MapPortalRun?.Run == run.Run
            && MapDevice.AtEntrance(c.Layout.Hash, c.InstanceNumber)?.Run == run.Run))
            if (OneAtATime(visitor) is int delay)
            {
                // Each visitor's portals are their own view, as on entry: without it the creates go to the whole area.
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = visitor;
                try { await SpawnMapPortals(visitor, next, firstAfterMs: Math.Max(delay, MapPortalGapMs)); }
                finally { Program.ViewOf.Value = previousView; }
            }
    }

    // The hideout device here opens one portal at a time: the delay before the next one, else null.
    static int? OneAtATime(Player player)
    {
        if (MapDeviceHere(player) is not { Campaign: false } device) return null;
        lock (player.HideoutDoodads)
            return player.HideoutDoodads.GetValueOrDefault(device.Id) is { } d ? global::Game.HideoutNextPortalMs(d) : null;
    }

    // Each visitor has a separate device id. Pulse opening only for a new
    // activation, never on arrival or when replacing a single used portal.
    static async Task AnimateDevice(Player player, uint id, HideoutCatalog.Doodad device, int count, Func<bool> current)
    {
        if (HideoutCatalog.TypeOf(device.Type!) is not var (components, names)
            || !names.Contains("opening") || !names.Contains("active")) return;
        int index = Array.IndexOf(components.ToArray(), "StateMachine");
        if (index < 0) return;
        var idle = new StateMachineData(new int[names.Count], HideoutCatalog.SharedTimers(device.Type!), names)
            .Set("variation", device.Variation).Set("max_open_portals", count);
        // active can already be set by the player's MapDeviceActive flag.
        // Its rising edge while opening is set runs the OT's opening clip.
        foreach (var (opening, active) in new[] { (0, 0), (1, 1), (0, 1) })
        {
            if (!current()) return;
            var states = idle.Set("opening", opening).Set("active", active);
            await global::Game.SendWorldRecord(player, id,
                InstanceEntities.StateMachineUpdate(id, (byte)index, states), $"map device opening {opening}, active {active}");
        }
    }

    // The open map's portals that are left, at their places on a ring around the hideout's map device, one after another
    // (MapPortalGapMs apart). 0x8f only reaches portal objects the client has already created, and a create sent in the same
    // burst is not done yet (live 2026-10-20), so each portal is listed MapPortalListMs after its create; on entering the
    // area the objects also wait until the world is active (firstAfterMs). A newer Activate or the portals' removal stops
    // the sequence.
    // Standing portals (the player enters an area where they are open already) come up together and settled: the client
    // plays a portal's opening (townportalopen) whenever 0x8f lists it for the first time or changed, so their entries are
    // listed once before the creates, while the objects do not exist yet, and every later list leaves them idle
    // (21-hideouts.md §5).
    internal static Task SpawnMapPortals(Player player, MapDevice.OpenMap open, int firstAfterMs = 0, bool standing = false,
        CancellationToken stopping = default, bool opening = false)
    {
        if (MapDeviceHere(player) is not { } device) return Task.CompletedTask;
        uint deviceId = device.Id;
        var centre = (device.X, device.Y);
        if (device.Campaign && new QuestObjectTypes.AreaPlacements(player.Layout.Id, player.Seed, [])
            .Of(MapDevice.CampaignDeviceType + "_Main").FirstOrDefault() is { } orrery)
            centre = (orrery.X, orrery.Y);
        int generation;
        lock (player.MapPortals)
        {
            if (player.Closed || player.LeavingArea || !CanViewRun(player, open, visiting: standing)
                || MapDevice.OpenOf(open.Owner) is not { PortalsLeft: > 0 } live || live.Run != open.Run
                || (live.Entrance ?? live.ReturnTo) is not { } at
                || at.Area != player.Layout.Hash || at.Instance != player.InstanceNumber
                || (standing && player.MapPortalRun?.Run == open.Run)) return Task.CompletedTask;
            open = live;
            player.MapPortalRun = live;
            generation = Interlocked.Increment(ref player.MapPortalGeneration);
        }
        bool Current(int? index = null) => !player.Closed && !player.LeavingArea && player.MapPortalGeneration == generation
            && MapDevice.OpenOf(open.Owner) is { } live && live.Run == open.Run
            && (live.Entrance ?? live.ReturnTo) == (open.Entrance ?? open.ReturnTo)
            && CanViewRun(player, live, visiting: standing)
            && (index is null || live.Left.Contains(index.Value));
        uint type = InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath);
        HideoutCatalog.Doodad? hideoutDevice = null;
        if (!device.Campaign) lock (player.HideoutDoodads) hideoutDevice = player.HideoutDoodads.GetValueOrDefault(deviceId);
        int most = hideoutDevice is not null && global::Game.HideoutNextPortalMs(hideoutDevice) is not null ? 1 : int.MaxValue;
        ushort shuffleSeed = global::Game.MapPortalSeed(open.Run);
        var facing = new Dictionary<int, float>();
        (int X, int Y) Place(int index)
        {
            (int X, int Y) cell;
            if (hideoutDevice is not null)
            {
                var (x, y, rotation) = global::Game.HideoutPortalPlace(hideoutDevice, index, shuffleSeed);
                if (rotation is float r) lock (facing) facing[index] = r;
                cell = (x, y);
            }
            else cell = MapDevice.PortalCell(centre.X, centre.Y, index);
            return player.Layout.Walkable is { } walk && !walk(cell.X, cell.Y) ? player.Layout.Near(cell) : cell;
        }
        float PortalAngle(int x, int y, int index)
        {
            lock (facing)
                return (facing.TryGetValue(index, out float scripted) ? scripted : MapDevice.PortalRotation(centre.X, centre.Y, x, y, index))
                    + player.PortalRotationRadians;
        }
        Task Create(uint id, int x, int y, int index, string log) =>
            global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, type,
                new MapPortalObject(x, y, index, MapPortalType, Open: 1,
                    Rotation: PortalAngle(x, y, index)).Blob()), log, wake: true, awaitBirth: false);
        _ = AreaFrames.Start(async () =>
        {
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                if (firstAfterMs > 0) await AreaDelay(player, firstAfterMs / 1000.0, stopping);
                stopping.ThrowIfCancellationRequested();
                if (standing)
                {
                    if (!Current()) return;
                    var placed = new List<(uint Id, int X, int Y, int Index)>();
                    lock (player.MapPortals)
                        foreach (int index in open.Left.Where(i => Current(i)).Take(most))
                        {
                            var (px, py) = Place(index);
                            uint pid = player.TakeObjectId();
                            player.MapPortals[pid] = (px, py, index);
                            placed.Add((pid, px, py, index));
                        }
                    if (placed.Count == 0) return;
                    await SendMapPortals(player, deviceId, open.Area.Hash16);
                    foreach (var (pid, px, py, index) in placed)
                    {
                        lock (player.MapPortals) if (!player.MapPortals.ContainsKey(pid)) continue;   // taken meanwhile
                        await Create(pid, px, py, index,
                            $"0x02bb create map portal 0x{pid:x} (place {index}, standing) to {open.Area.Name} at ({px}, {py})");
                        bool kept;
                        lock (player.MapPortals) kept = player.MapPortals.ContainsKey(pid);
                        if (!kept) await global::Game.SendWorldRemoval(player, pid, null);
                    }
                    await AreaDelay(player, MapPortalListMs / 1000.0);
                    if (!Current()) return;
                    await SendMapPortals(player, deviceId, open.Area.Hash16);
                    foreach (var (pid, px, py, index) in placed)
                    {
                        lock (player.MapPortals) if (!player.MapPortals.ContainsKey(pid)) continue;
                        await global::Game.SendWorldRecord(player, pid,
                            InstanceHideoutEditing.Rotation(pid, PortalAngle(px, py, index)), null);
                    }
                    await AreaDelay(player, MapPortalRelistMs / 1000.0);
                    if (Current()) await SendMapPortals(player, deviceId, open.Area.Hash16);
                    return;
                }
                if (opening && hideoutDevice != null)
                    await AnimateDevice(player, deviceId, hideoutDevice, open.PortalsLeft, () => Current());
                int n = 0, made = 0;
                bool firstList = opening;
                int interPortalDelayMs = Math.Max(0, MapPortalGapMs - MapPortalListMs);
                foreach (int index in open.Left)
                {
                    if (!Current()) return;
                    if (made >= most) break;
                    if (n++ > 0 && interPortalDelayMs > 0) await AreaDelay(player, interPortalDelayMs / 1000.0);
                    if (!Current()) return;
                    if (!Current(index)) continue;
                    uint id = player.TakeObjectId();
                    var (x, y) = Place(index);
                    await Create(id, x, y, index,
                        $"0x02bb create map portal 0x{id:x} (place {index}, {n}/{open.PortalsLeft}) to {open.Area.Name} at ({x}, {y})");
                    bool keep;
                    lock (player.MapPortals)
                    {
                        keep = Current(index);
                        if (keep) { player.MapPortals[id] = (x, y, index); made++; }
                    }
                    if (!keep)
                    {
                        await global::Game.SendWorldRemoval(player, id, null);
                        continue;
                    }
                    await AreaDelay(player, MapPortalListMs / 1000.0);
                    if (!Current()) return;
                    await SendMapPortals(player, deviceId, open.Area.Hash16, closed: 0, justOpened: firstList);
                    firstList = false;
                    bool stillOpen;
                    lock (player.MapPortals) stillOpen = player.MapPortals.ContainsKey(id);
                    if (stillOpen)
                        await global::Game.SendWorldRecord(player, id,
                            InstanceHideoutEditing.Rotation(id, PortalAngle(x, y, index)), null);
                }
                // Every portal but the last was listed again with the next one; the last gets its second listing here
                // (Game.ListPortal says why one listing can be lost).
                if (n == 0) return;
                await AreaDelay(player, MapPortalRelistMs / 1000.0);
                if (Current()) await SendMapPortals(player, deviceId, open.Area.Hash16);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // The module stopped before the first create. A newer placement owns its own binding.
                lock (player.MapPortals)
                    if (player.MapPortalGeneration == generation) player.MapPortalRun = null;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { } // The visitor left during the sequence.
            finally { Program.ViewOf.Value = previousView; }
        });
        return Task.CompletedTask;
    }

    internal static Task RemoveMapPortals(Player player, MapDevice.OpenMap? run = null) => global::Game.RemoveMapPortals(player, run);

    // A hideout's instance is gone six minutes after its last player leaves (InstanceRegistry.Lifetime), and the device
    // and the portals standing at it go with it. The character comes back into a new instance of the same area: the run
    // follows them there, so the portals left come up at the new device instead of the run becoming unreachable (live
    // 2026-11-18: a disconnect inside the Simulacrum after the hideout had stood empty for six minutes came back to a
    // device with no portals, while the map's own instance was still alive).
    internal static async Task FollowDeviceToThisInstance(Player player, CancellationToken stopping = default)
    {
        if (stopping.IsCancellationRequested || player.Closed || player.LeavingArea
            || MapDevice.OpenOf(CharacterName(player)) is not { PortalsLeft: > 0 } open
            || (open.Entrance ?? open.ReturnTo) is not { } origin
            || origin.Area != player.Layout.Hash || origin.Instance == 0 || origin.Instance == player.InstanceNumber
            || player.InstanceOwner is not null && !OwnHideout(player)) return;
        // A live campaign device can be absent from the returning player's instance chooser.
        if (!await AreaInstances.Gone(player, origin.Area, origin.Instance)
            || stopping.IsCancellationRequested || player.Closed || player.LeavingArea
            || MapDevice.Rebind(open.Owner, origin.Area, player.InstanceNumber, open) is not { } moved) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} map run of {moved.Area.Id} follows the device into instance {player.InstanceNumber} " +
            $"(instance {origin.Instance} of {moved.Area.Name} is gone)");
    }
}
