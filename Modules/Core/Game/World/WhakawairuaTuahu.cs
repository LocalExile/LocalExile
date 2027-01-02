using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;
using static Program;

internal static class WhakawairuaTuahu
{
    internal const string Area = "MapWorldsStrandUnique";
    const string Objects = "Metadata/Terrain/EndGame/MapShipGraveyardCagan/Objects/";
    const string PortalType = Objects + "Teleport";
    const string TelepadType = Objects + "Telepad";
    const string StateKey = "WhakawairuaTuahu.state";
    const string SceneKey = "WhakawairuaTuahu/Portal";
    const int Reach = 3;

    // Teleport.ot deserialized component order (0x141ec7c10 Positioned first, then 0x14247d050 file order:
    // BaseEvents, Animated, MinimapIcon, InteractionAction). Model and MinimapIcon stay at the .ot defaults
    // (Metadata/Effects/Environment/redportal/passive.ao and icon 4).
    static readonly string[] PortalComponents =
        ["Positioned", "BaseEvents", "Animated", "MinimapIcon", "InteractionAction"];

    static readonly Store<InstanceState, Encounter> Encounters = new();

    internal sealed record Room(PlacedTileObject Portal, PlacedTileObject[] Telepads);

    sealed class Encounter(Room room)
    {
        public readonly Room Room = room;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<Player, long> Travelling = new(ReferenceEqualityComparer.Instance);
        public long NextTravelToken;
        public uint PortalId;
        public bool Hydrated;
    }

    sealed record SavedState(uint PortalId);

    internal static Room? FindRoom(IReadOnlyList<PlacedTileObject>? objects)
    {
        if (objects is null) return null;
        var portal = objects.FirstOrDefault(o => o.Type.Equals(PortalType, StringComparison.OrdinalIgnoreCase));
        if (portal is null) return null;
        var telepads = objects.Where(o => o.Type.Equals(TelepadType, StringComparison.OrdinalIgnoreCase)).ToArray();
        return telepads.Length > 0 ? new(portal, telepads) : null;
    }

    static Encounter? GetEncounter(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance) return null;
        if (Encounters.TryGetValue(instance, out var existing)) return existing;
        if (FindRoom(player.Layout.Level?.RoomObjects) is not { } room) return null;
        return Encounters.GetValue(instance, _ => new Encounter(room));
    }

    static void HydrateLocked(InstanceState instance, Encounter encounter)
    {
        if (encounter.Hydrated) return;
        if (instance.ContentState.TryGetValue(StateKey, out var json))
        {
            try
            {
                if (JsonSerializer.Deserialize<SavedState>(json) is { PortalId: > 0 } saved)
                    Volatile.Write(ref encounter.PortalId, saved.PortalId);
            }
            catch (JsonException) { }
        }
        if (Volatile.Read(ref encounter.PortalId) == 0
            && instance.World.SceneObjects.TryGetValue(SceneKey, out var existing) && existing.Id != 0)
            Volatile.Write(ref encounter.PortalId, existing.Id);
        Volatile.Write(ref encounter.Hydrated, true);
    }

    static void Save(InstanceState instance, uint id, string json, QuestObject obj)
    {
        instance.ContentState[StateKey] = json;
        if (id != 0)
            instance.World.SceneObjects[SceneKey] = (id, PortalType, obj);
    }

    static void Save(InstanceState instance, Encounter encounter)
    {
        uint id = Volatile.Read(ref encounter.PortalId);
        Save(instance, id, JsonSerializer.Serialize(new SavedState(id)), PortalObject(encounter));
    }

    static QuestObject PortalObject(Encounter encounter)
    {
        var at = encounter.Room.Portal;
        float rotation = float.IsFinite(at.Rotation) ? at.Rotation : 0f;
        float? height = at.Z is float z && float.IsFinite(z) ? z : null;
        return new QuestObject(at.X, at.Y, PortalComponents, rotation, height)
        {
            Flipped = at.Flip,
            Scale = at.Scale > 0 && float.IsFinite(at.Scale) ? at.Scale : 1f,
            InteractionFlags = 1,
        };
    }

    static bool PlayerHasPortal(Player player, uint id) =>
        player.Connection.WorldOutput.Has(id)
        || player.Connection.IsAreaObjectPublished(id)
        || player.Area.Objects.HasDirectRecipient(id, player)
        || (player.Area.Owned && player.Area.Delta.HasCreateFor(id, player));

    internal static (int X, int Y) ResolveLanding(AreaLayout layout, (int X, int Y) pad)
    {
        if (layout.Walkable is null && layout.Clearance is null) return pad;
        if (layout.WalkableFor(pad.X, pad.Y, 1)) return pad;
        for (int r = 1; r <= 20; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int side = -1; side <= 1; side += 2)
                {
                    int dx = side * r;
                    if (layout.WalkableFor(pad.X + dx, pad.Y + dy, 1)) return (pad.X + dx, pad.Y + dy);
                    if (layout.WalkableFor(pad.X + dy, pad.Y + dx, 1)) return (pad.X + dy, pad.Y + dx);
                }
        return layout.Validated(pad);
    }

    static async Task RunDeferredEnter(Player player)
    {
        try
        {
            await AreaFrames.Start(() => Enter(player));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException
            or InvalidOperationException or System.Net.Sockets.SocketException)
        {
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] Whakawairua Tuahu deferred enter failed: {ex.Message}");
        }
    }

    public static Task Enter(Player player) => EnterCore(player, settled: false);

    static async Task EnterCore(Player player, bool settled)
    {
        if (player.Instance is not { } instance || GetEncounter(player) is not { } encounter) return;
        bool CanEnter() => CurrentGameWork && ReferenceEquals(instance, player.Instance)
            && !player.Closed && !player.LeavingArea;
        for (;;)
        {
            if (!CanEnter()) return;
            // Marshal onto the area frame and wait for Joining + first frame so AreaDelta/SceneObjects stay on-frame.
            if (player.Frames.Running)
            {
                if (!player.Area.Owned)
                {
                    await player.Frames.Run(() => EnterCore(player, settled));
                    return;
                }
                if (player.Frames.WaitingFirstFrame(player))
                {
                    player.Frames.AfterFirstFrame(player, () => _ = RunDeferredEnter(player));
                    return;
                }
            }
            bool waitNextFrame = false;
            await encounter.Gate.WaitAsync();
            try
            {
                if (!CanEnter()) return;
                HydrateLocked(instance, encounter);
                uint existingId = Volatile.Read(ref encounter.PortalId);
                if (existingId == 0)
                {
                    var obj = PortalObject(encounter);
                    byte[] blob = obj.Blob();
                    if (!CanEnter()) return;
                    uint id = instance.World.TakeObjectId();
                    string savedJson = JsonSerializer.Serialize(new SavedState(id));
                    byte[] createBytes = InstanceEntities.CreateObject(
                        id, InstanceEntities.ObjectTypeHash(PortalType), blob);
                    string log = $"0x02bb Whakawairua Tuahu portal 0x{id:x} at ({obj.GridX}, {obj.GridY})";
                    bool committed = false;
                    bool created = false;
                    var previousView = Program.ViewOf.Value;
                    Program.ViewOf.Value = null;
                    try
                    {
                        created = await SendWorldCreate(player, id, () =>
                        {
                            committed = true;
                            Volatile.Write(ref encounter.PortalId, id);
                            Save(instance, id, savedJson, obj);
                            return createBytes;
                        }, log, still: CanEnter, wake: true, awaitBirth: false);
                    }
                    finally
                    {
                        Program.ViewOf.Value = previousView;
                        if (!created && committed && !instance.World.Area.Objects.Has(id))
                        {
                            Volatile.Write(ref encounter.PortalId, 0);
                            instance.ContentState.TryRemove(StateKey, out _);
                            instance.World.SceneObjects.Remove(SceneKey);
                        }
                    }
                    return;
                }
                if (!instance.ContentState.ContainsKey(StateKey)
                    || !instance.World.SceneObjects.ContainsKey(SceneKey))
                    Save(instance, encounter);
                if (!PlayerHasPortal(player, existingId))
                {
                    // An EndWorldFrame write for this frame may still be in-flight across Pumping(). Yield one
                    // frame so PublishFrameViews() runs before deciding whether this player missed the create.
                    if (!settled && player.Frames.Running && player.Area.Objects.Has(existingId))
                    {
                        settled = true;
                        waitNextFrame = true;
                    }
                    else
                    {
                        var obj = PortalObject(encounter);
                        byte[] createBytes = InstanceEntities.CreateObject(
                            existingId, InstanceEntities.ObjectTypeHash(PortalType), obj.Blob());
                        string log = $"0x02bb Whakawairua Tuahu portal 0x{existingId:x} at ({obj.GridX}, {obj.GridY})";
                        await Private(player, () => SendWorldCreate(player, existingId,
                            () => createBytes, log, still: CanEnter, wake: true, awaitBirth: false));
                    }
                }
            }
            finally
            {
                encounter.Gate.Release();
            }
            if (!waitNextFrame) return;
            await Task.WhenAny(player.Frames.WaitNextFrameAsync(),
                player.Connection.WorldOutput.ClosedTask, player.Connection.Ended.Task);
        }
    }

    public static Task Leaving(Player player)
    {
        if (player.Instance is { } instance && Encounters.TryGetValue(instance, out var encounter))
            lock (encounter.Travelling)
                encounter.Travelling.Remove(player);
        return Task.CompletedTask;
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (use.SkillId is not (0x266 or 0) || player.Instance is not { } instance
            || GetEncounter(player) is not { } encounter)
            return false;
        if (!Volatile.Read(ref encounter.Hydrated))
        {
            await encounter.Gate.WaitAsync();
            try
            {
                if (!CurrentGameWork || !ReferenceEquals(player.Instance, instance)) return false;
                HydrateLocked(instance, encounter);
            }
            finally
            {
                encounter.Gate.Release();
            }
        }
        uint portalId = Volatile.Read(ref encounter.PortalId);
        if (portalId == 0 || portalId != use.TargetId) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        lock (encounter.Travelling)
            if (encounter.Travelling.ContainsKey(player)) return true;

        var portal = encounter.Room.Portal;
        if (!TryBeginObjectWalk(player, requestedAt, portal.X, portal.Y, Reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        bool ActionStill() => CurrentGameWork && ReferenceEquals(player.Instance, instance)
            && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && PlayerActionCurrent(player, action);
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, portal.X, portal.Y, use.SkillId,
                    use.Sequence, use.Flags, targetObjectId: portalId), null, still: ActionStill);
        if (!ActionStill()) return true;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!ActionStill()) return true;
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: ActionStill);
        if (!ActionStill()) return true;

        var hereNow = player.Walk.Position(AreaTime(player));
        var portalAt = (portal.X, portal.Y);
        if (!PlayerWalk.InWalkUpRange(hereNow, portalAt, Reach)
            && !PlayerWalk.InReach(hereNow, portalAt, Reach, player.Layout.Walkable))
            return true;

        long travelToken;
        lock (encounter.Travelling)
        {
            if (encounter.Travelling.ContainsKey(player)) return true;
            travelToken = ++encounter.NextTravelToken;
            encounter.Travelling[player] = travelToken;
        }
        try
        {
            var pads = encounter.Room.Telepads;
            var pad = pads[AreaRng(player).Next(pads.Length)];
            var to = ResolveLanding(player.Layout, (pad.X, pad.Y));
            bool StillInInstance() => CurrentGameWork && ReferenceEquals(player.Instance, instance)
                && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;
            if (await FadeTeleportPlayer(player, to, "Whakawairua Tuahu portal", still: StillInInstance)
                && StillInInstance())
                await GameEvents.RunLocalGateUsed(player);
        }
        finally
        {
            lock (encounter.Travelling)
                if (encounter.Travelling.TryGetValue(player, out long active) && active == travelToken)
                    encounter.Travelling.Remove(player);
        }
        return true;
    }
}
