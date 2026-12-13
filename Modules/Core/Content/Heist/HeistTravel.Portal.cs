using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

sealed partial class HeistTravel
{
    internal const string MissionPortal = "Metadata/Terrain/Leagues/Heist/Objects/MissionEntryPortal";
    const string OpenFlag = "HeistMissionPortalOpen";
    const double CloseSeconds = 1.433;
    sealed record Passage(uint Id, int X, int Y, PendingTransfer Visit, Route? Trip, byte Slot, uint Item, string? Payload);

    // One Adiyah per Harbour view. Only an admitted, paid instance is
    // available to guests. A pending signature still belongs to its signer.
    // The stand (hub_1.arm's MissionEntryPortal) is in each viewer's harbour from arrival, closed (open = 0:
    // create_state_open_0 shows the legs, rig_legs_only.ao, under a spent portal, untargetable, no minimap icon). A
    // signature opens it and retiring closes it again; the object stays. Its id is kept in the instance's ContentState
    // so a module reload adopts it.
    static string PortalKey(Player p) => $"Heist.portal.{p.VitalsSessionId}";
    // Set while the viewer's stand is open, so a module reload closes only an open one.
    static string OpenKey(Player p) => PortalKey(p) + ".open";

    bool Valid(Player p, Passage passage) => passage.Trip is { } route ? Available(p, route)
        : ItemsOf(p).Items(passage.Slot).FirstOrDefault() is { } item && item.Id == passage.Item
            && Convert.ToHexString(item.Item.Payload()) == passage.Payload;

    public static Task<bool> Sign(Player p, PendingTransfer transfer, byte slot, uint item, string payload) =>
        Offer(p, transfer, null, slot, item, payload);

    static async Task<bool> Offer(Player p, PendingTransfer transfer, Route? route, byte slot = 0, uint item = 0,
        string? payload = null)
    {
        if (p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == MissionPortal) is not { } tile) return false;
        var view = harbours.GetOrCreateValue(p);
        var instance = p.Instance;
        bool wait;
        int signing = 0;
        await view.Gate.WaitAsync();
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            if (instance != p.Instance || p.LeavingArea || p.Closed || p.PendingTransfer is not null) return true;
            if (route is not null && (view.Adiyah is not null || view.Placing))
                return view.Adiyah is not null && view.Adiyah.Trip == route;
            // A new signature retires the standing portal: it closes, then the new one is placed and opens. The harbour
            // has one MissionEntryPortal (hub_1.arm, globals.mission_portal), so the opening follows the closing
            // (Estimated: retail's own timing unseen). The wait runs off the player's message loop.
            wait = view.Placing;
            if (view.Adiyah is not null)
            {
                await Dismiss(p, view, replacing: true);
                wait = true;
            }
            if (!wait) return await Place(p, view, instance, tile, transfer, route, slot, item, payload);
            signing = ++view.Signing;
        }
        finally
        {
            Program.ViewOf.Value = previous;
            view.Gate.Release();
        }
        _ = AreaFrames.Start(async () =>
        {
            try { await AreaDelay(p, CloseSeconds); }
            catch (OperationCanceledException) { }
            await view.Gate.WaitAsync();
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = p;
            try
            {
                if (view.Signing != signing) return;
                view.Signed = signing;
                if (instance == p.Instance && !p.LeavingArea && !p.Closed && p.PendingTransfer is null)
                    await Place(p, view, instance, tile, transfer, route, slot, item, payload);
            }
            finally
            {
                Program.ViewOf.Value = previousView;
                view.Gate.Release();
            }
        });
        return true;
    }

    // Under view.Gate and the viewer's ViewOf.
    static async Task<bool> Place(Player p, Harbour view, InstanceState instance,
        GameServer.Data.Terrain.Generation.PlacedTileObject tile, PendingTransfer transfer, Route? route, byte slot, uint item, string? payload)
    {
        // MissionEntryPortal.ot drives the driver's local open_portal state
        // and the three client-only socket animations on the 0 -> 1 edge. The create sets open = 0 as the server's
        // (flags 0x02): unset, the client keeps its own value and the update makes no edge (no opening animation).
        // Only a signature opens it; a paid route offered again (return, relog, new harbour) stands open.
        bool opening = route is null;
        // After a module reload the viewer's stand is still on screen: it is adopted, not created twice.
        if (view.Stand == 0 && uint.TryParse(instance.ContentState.GetValueOrDefault(PortalKey(p)), out var adopted))
            view.Stand = adopted;
        bool created = view.Stand == 0;
        if (created && !await CreateStand(p, view, instance, tile, opening ? 0 : 1)) return false;
        uint id = view.Stand;
        view.Adiyah = new(id, tile.X, tile.Y, transfer, route, slot, item, payload);
        instance.ContentState[OpenKey(p)] = "1";
        await SendPlayerQuestFlags(p, "Heist mission portal enabled");
        if (opening || !created) await SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, 3, OpenState(1)),
            $"Heist Adiyah opens portal 0x{id:x}");
        return true;
    }

    static StateMachineData OpenState(int open) => new StateMachineData([0], 0, ["open"]).Set("open", open);

    // Under view.Gate and the viewer's ViewOf.
    static async Task<bool> CreateStand(Player p, Harbour view, InstanceState instance,
        GameServer.Data.Terrain.Generation.PlacedTileObject tile, int open)
    {
        var obj = new QuestObject(tile.X, tile.Y,
            ["Positioned", "BaseEvents", "Animated", "StateMachine", "MinimapIcon", "InteractionAction"],
            tile.Rotation, tile.Z) { StateMachine = OpenState(open), InteractionFlags = 1 };
        uint id = p.TakeObjectId();
        if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(MissionPortal), obj.Blob()),
            $"Heist Adiyah portal 0x{id:x} at ({tile.X}, {tile.Y}) open={open}", wake: true, awaitBirth: false)) return false;
        instance.ContentState[PortalKey(p)] = id.ToString();
        view.Stand = id;
        return true;
    }

    // The closed stand of a harbour view that has no portal offered yet; after a module reload, the earlier one is
    // adopted and closed.
    static async Task ShowStand(Player p, Harbour view)
    {
        if (p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == MissionPortal) is not { } tile) return;
        var instance = p.Instance;
        await view.Gate.WaitAsync();
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            if (view.Stand != 0 || view.Placing || instance != p.Instance || p.Closed || p.LeavingArea) return;
            if (uint.TryParse(instance.ContentState.GetValueOrDefault(PortalKey(p)), out var adopted))
            {
                view.Stand = adopted;
                if (view.Adiyah is null && instance.ContentState.ContainsKey(OpenKey(p))) await Dismiss(p, view);
            }
            else await CreateStand(p, view, instance, tile, 0);
        }
        finally
        {
            Program.ViewOf.Value = previous;
            view.Gate.Release();
        }
    }

    static async Task ClosePortal(Player p, Harbour view, Passage? stale)
    {
        await view.Gate.WaitAsync();
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            if (!p.Closed && !p.LeavingArea && ReferenceEquals(view.Adiyah, stale)) await Dismiss(p, view);
        }
        finally
        {
            Program.ViewOf.Value = previous;
            view.Gate.Release();
        }
    }

    // MissionEntryPortal.ot on_state_open_0 plays animation 1 (rig.amd townportalclose, once, 1433 ms), hides the minimap
    // icon and disables targeting; the stand stays.
    static async Task Dismiss(Player p, Harbour view, bool replacing = false)
    {
        view.Adiyah = null;
        p.Instance.ContentState.TryRemove(OpenKey(p), out _);
        if (view.Stand is var id and not 0)
            await SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, 3, OpenState(0)),
                $"Heist Adiyah closes portal 0x{id:x}");
        // The next signature's portal needs the flag at once.
        if (!replacing) await SendPlayerQuestFlags(p, "Heist mission portal disabled");
    }
}
