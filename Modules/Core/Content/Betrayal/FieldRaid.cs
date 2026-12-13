using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Betrayal;

// A field raid is a child of the current map. Replacing the hideout's device run would strand the party.
internal static partial class Safehouses
{
    const string FieldKey = "Betrayal.field";
    const string InFlight = FieldKey + ".transfer";
    sealed record Gate(uint Id, int X, int Y);
    sealed record Field(Raid Raid, string Owner, Gate[] Gates, ulong Instance = 0);

    static Field? FieldOf(Player p) => p.Instance.ContentState.TryGetValue(FieldKey, out var text)
        ? JsonSerializer.Deserialize<Field>(text) : null;

    static Gate[] Positions(Player p)
    {
        var at = p.Walk.Position(AreaTime(p));
        var gates = new List<Gate>();
        bool Free(int x, int y) => p.Layout.WalkableFor(x, y, 2)
            && gates.All(t => double.Hypot(t.X - x, t.Y - y) >= 10);
        for (int i = 0; i < MapDevice.PortalCount; i++)
        {
            var target = MapDevice.PortalCell(at.X, at.Y, i, radius: 21);
            if (BetrayalPlan.Snap(Free, target, 12) is not { } cell) return [];
            gates.Add(new(p.Instance.World.TakeObjectId(), cell.X, cell.Y));
        }
        return [.. gates];
    }

    // The board reply can precede the lockstep frame that creates the portal objects. List them
    // after that frame and repeat for late clients, using only the entrances still available.
    static void ListField(Player p, Field field, ushort area)
    {
        var instance = p.Instance;
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                foreach (int delay in new[] { MapPortalListMs, MapPortalRelistMs })
                {
                    await AreaDelay(p, delay / 1000.0);
                    if (p.Closed || p.LeavingArea || p.Instance != instance || FieldOf(p) is not { } active
                        || active.Raid.Token != field.Raid.Token || active.Gates.Length == 0) return;
                    await Send(p, InstanceMapDevice.Portals(0, [.. active.Gates.Select(g => new InstanceMapDevice.Portal(
                        g.Id, area, active.Owner, Variation: PortalVariationForOwner(p, active.Owner, g.Id)))]),
                        $"0x008f {active.Raid.Job} field raid, {active.Gates.Length} portals to 0x{area:x4}");
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        });
    }

    static async Task<bool> OpenField(Player p, Raid raid, ushort area, Gate[] positions)
    {
        var instance = p.Instance;
        var state = instance.ContentState;
        var field = new Field(raid, CharacterName(p), positions);
        // Reserve the slot without advertising usable entrances until all six creates
        // are admitted. A failed opening returns the previous raid claim to the board.
        if (!state.TryAdd(FieldKey, JsonSerializer.Serialize(field with { Gates = [] }))) return false;
        int created = 0;
        try
        {
            foreach (var g in positions)
            {
                var obj = new MapPortalObject(g.X, g.Y, -1, MapPortalType, Open: 1, Rotation: p.PortalRotationRadians);
                if (!await SendWorldCreate(p, g.Id, () => BetrayalWire.Create(g.Id, MapPortalObject.MetadataPath, obj.Blob()),
                    $"0x02bb {raid.Job} portal at ({g.X}, {g.Y})", wake: true, awaitBirth: false)) break;
                created++;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        if (created != positions.Length)
        {
            await RetireField(p, instance, positions);
            return false;
        }
        state[FieldKey] = JsonSerializer.Serialize(field);
        foreach (var peer in instance.PlayersExcept(p.Id).Prepend(p).Where(c => !c.Closed && !c.LeavingArea)) ListField(peer, field, area);
        return true;
    }

    internal static async Task EnterField(Player p)
    {
        await ClearSpent(p);
        if (FieldOf(p) is { } field && Area(field.Raid.Job) is { } area && field.Gates.Length > 0)
            ListField(p, field, area.Hash16);
    }

    const string Spent = FieldKey + ".spent.";
    static async Task RetireField(Player p, InstanceState instance, Gate[] gates)
    {
        instance.ContentState.TryRemove(FieldKey, out _);
        foreach (var g in gates) instance.ContentState[Spent + g.Id] = "1";
        if (LiveAreaPlayer(p, instance) is { } viewer) await ClearSpent(viewer);
    }

    static async Task ClearSpent(Player p)
    {
        var state = p.Instance.ContentState;
        foreach (var key in state.Keys.Where(k => k.StartsWith(Spent, StringComparison.Ordinal)))
            if (uint.TryParse(key[Spent.Length..], out uint id) && state.TryRemove(key, out _))
            {
                if (p.Area.Owned && p.Area.Delta.HasCreateFor(id, p))
                    p.Area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
                else if (p.Area.Objects.Has(id))
                {
                    try { await SendWorldRemoval(p, id, "0x02bd spent safehouse portal"); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                    if (p.Area.Objects.Has(id)) state[key] = "1"; // retry on the next entry
                }
            }
    }

    // Done is invoked after Auth answers. Keep the entrance on refusal, and bind every remaining
    // portal to the first accepted instance. Even simultaneous guests cannot create two copies.
    internal static async Task<bool> UseField(Player p, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (FieldOf(p) is not { } field || field.Gates.FirstOrDefault(g => g.Id == use.TargetId) is not { } gate)
            return false;
        if (p.PlayerLife == 0 || p.LeavingArea || p.Closed || !TryBeginObjectWalk(p, requestedAt, gate.X, gate.Y,
            AreaTransitionObjectSize, out var walk)) return true;
        if (walk.Arrive > walk.Now) await AreaDelay(p, walk.Arrive - walk.Now);
        if (!PlayerActionCurrent(p, walk.Action) || p.Closed || p.LeavingArea || p.PlayerLife == 0
            || !PlayerWalk.InWalkUpRange(p.Walk.Position(AreaTime(p)), (gate.X, gate.Y), AreaTransitionObjectSize))
            return true;
        if (!ReachedHighgate(p))
        {
            await PlayerOf(p).Tell(HighgateRequired);
            return true;
        }
        var instance = p.Instance;
        var state = instance.ContentState;
        var claim = $"{p.Id}:{Guid.NewGuid():N}";
        if (!state.TryAdd(InFlight, claim))
        {
            // Disconnecting before the travel ACK drops the player's fallback timer.
            // The connection remains in InGame throughout a live transfer even though
            // it has left area presence. Replace only an abandoned claim, atomically.
            if (!state.TryGetValue(InFlight, out var previous)) return true;
            int split = previous.IndexOf(':');
            bool live = split > 0 && uint.TryParse(previous.AsSpan(0, split), out uint id)
                ? InGame.Keys.Any(c => c.Id == id && c.Instance == instance && !c.Closed)
                : instance.Presence.TransferInFlight(0); // pre-reload GUID without a connection id
            if (live || !state.TryUpdate(InFlight, claim, previous)) return true;
        }
        bool OwnsClaim() => state.GetValueOrDefault(InFlight) == claim;
        bool queued = false;
        void Release() => state.TryRemove(new KeyValuePair<string, string>(InFlight, claim));
        try
        {
            if (FieldOf(p) is not { } current || !current.Gates.Contains(gate) || Area(current.Raid.Job, current.Raid.Level) is not { } area) return true;
            bool expired = current.Instance != 0 && await AreaInstances.Gone(p, area.Hash16, current.Instance);
            if (!OwnsClaim() || p.Closed || p.LeavingArea || p.Instance != instance) return true;
            if (expired)
            {
                await RetireField(p, instance, current.Gates);
                await PlayerOf(p).Tell("The instance does not exist.");
                return true;
            }
            if (!PlayerActionCurrent(p, walk.Action) || p.PendingTransfer != null) return true;
            var run = new MapDevice.Run(current.Owner, area, MapMods.None,
                ReturnTo: new(p.Layout.Hash, p.InstanceNumber, gate.X, gate.Y))
            {
                Atlas = false,
                ContentData = new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(current.Raid) },
            };
            var transfer = new PendingTransfer(area.Hash16, current.Instance, current.Instance == 0, AtSpawn: true)
            {
                Map = run, TransitionType = InstanceTransfer.TransitionMapPortal,
                Done = response =>
                {
                    try
                    {
                        if (!response.Ok || response.Instance == 0 || response.Area != area.Hash16 || !OwnsClaim()) return;
                        var remaining = current with { Instance = response.Instance, Gates = [.. current.Gates.Where(g => g != gate)] };
                        state[Spent + gate.Id] = "1";
                        if (remaining.Gates.Length == 0) state.TryRemove(FieldKey, out _);
                        else state[FieldKey] = JsonSerializer.Serialize(remaining);
                        if (LiveAreaPlayer(p, instance) is { } peer) _ = ClearSpent(peer);
                    }
                    finally { Release(); }
                },
            };
            await ChangeArea(p, transfer, "Jun's safehouse portal");
            queued = ReferenceEquals(p.PendingTransfer, transfer);
        }
        finally { if (!queued) Release(); }
        return true;
    }
}
