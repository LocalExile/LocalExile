using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

sealed partial class HeistTravel
{
    internal const string MissionPortal = "Metadata/Terrain/Leagues/Heist/Objects/MissionEntryPortal";
    const string OpenFlag = "HeistMissionPortalOpen";
    const double CloseSeconds = 1.433;
    sealed record Passage(uint Id, int X, int Y, PendingTransfer Visit, Route? Trip, string? Token);
    static int signings;

    // One Adiyah per Harbour view. Only an admitted, paid instance is
    // available to guests. A pending signature still belongs to its signer.
    // The stand (hub_1.arm's MissionEntryPortal) is in each viewer's harbour from arrival, closed (open = 0:
    // create_state_open_0 shows the legs, rig_legs_only.ao, under a spent portal, untargetable, no minimap icon). A
    // signature opens it and retiring closes it again; the object stays. Its id is kept in the instance's ContentState
    // so a module reload adopts it.
    static string PortalKey(Player p) => $"Heist.portal.{p.VitalsSessionId}";
    // Set while the viewer's stand is open, so a module reload closes only an open one.
    static string OpenKey(Player p) => PortalKey(p) + ".open";

    // The owner's prepared, not yet entered signature by character: its portal stands on every harbour arrival until a
    // newer signature or the first arrival (HeistSignature) ends it. Lost with the module or server; the kept signature
    // is then planned again (HeistTrip.Restore).
    static readonly ConcurrentDictionary<string, (string Token, PendingTransfer Visit)> Signatures = new(StringComparer.OrdinalIgnoreCase);

    public static bool Keeps(Player p, string token) =>
        Signatures.TryGetValue(CharacterName(p), out var kept) && kept.Token == token;

    // The owner's kept signature, if any; it retires their earlier paid routes (a new Heist closes the old one).
    static bool Signed(Player p, out (string Token, PendingTransfer Visit) signed)
    {
        if (!Signatures.TryGetValue(CharacterName(p), out signed)) return false;
        if (HeistSignature.Pending(p, signed.Token)) return true;
        Signatures.TryRemove(new(CharacterName(p), signed));
        return false;
    }

    // An unentered signature's portal stands while its contract is kept (HeistSignature).
    bool Valid(Player p, Passage passage) => passage.Trip is { } route ? Available(p, route) : HeistSignature.Pending(p, passage.Token);

    /// <summary>The first half of a signature, on the message loop: the standing portal starts closing at once and this
    /// signature becomes the latest, so an older one still being prepared drops. Returns the signature's number for
    /// <see cref="Sign"/> or <see cref="Abandon"/>.</summary>
    public static async Task<int> Retire(Player p)
    {
        var view = harbours.GetOrCreateValue(p);
        await view.Gate.WaitAsync();
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            // A new signature retires the standing portal: it closes, then the new one opens. The harbour has one
            // MissionEntryPortal (hub_1.arm, globals.mission_portal), so the opening follows the closing (Estimated:
            // retail's own timing unseen).
            if (view.Adiyah is not null && !p.Closed && !p.LeavingArea)
            {
                await Dismiss(p, view, replacing: true);
                view.ClosedAt = Environment.TickCount64;
            }
            // Numbered across views: a view is dropped when its player leaves the area, so a signing that finishes
            // after the player left never matches the view of a later harbour visit.
            return view.Signing = Interlocked.Increment(ref signings);
        }
        finally
        {
            Program.ViewOf.Value = previous;
            view.Gate.Release();
        }
    }

    /// <summary>Opens the portal of a prepared signature once the retired one has finished closing. Never travels: a
    /// signer who left the harbour, or a newer signature, drops it, and the kept signature's portal stands on the next
    /// harbour arrival (HeistTrip.Restore).</summary>
    public static async Task Sign(Player p, InstanceState instance, PendingTransfer transfer, int signing, string token,
        bool opening, IModuleLifetime lifetime)
    {
        if (!lifetime.IsActive || instance != p.Instance || !harbours.TryGetValue(p, out var view) || view.Signing != signing) return;
        double wait = CloseSeconds - (Environment.TickCount64 - Interlocked.Read(ref view.ClosedAt)) / 1000.0;
        if (wait > 0)
        {
            try { await AreaDelay(p, wait, lifetime.Stopping); }
            catch (OperationCanceledException) { }
        }
        if (!lifetime.IsActive) return;
        await view.Gate.WaitAsync();
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            if (!lifetime.IsActive || view.Signing != signing) return;
            view.Signed = signing;
            Signatures[CharacterName(p)] = (token, transfer);
            if (instance == p.Instance && !p.LeavingArea && !p.Closed && p.PendingTransfer is null && view.Adiyah is null
                && p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == MissionPortal) is { } tile)
                await Place(p, view, instance, tile, transfer, null, token, opening);
        }
        finally
        {
            Program.ViewOf.Value = previous;
            view.Gate.Release();
        }
    }

    /// <summary>Ends a signature that will not open (its layout could not be built).</summary>
    public static async Task Abandon(Player p, int signing)
    {
        if (!harbours.TryGetValue(p, out var view)) return;
        await view.Gate.WaitAsync();
        try
        {
            if (view.Signing == signing) view.Signed = signing;
        }
        finally { view.Gate.Release(); }
    }

    // A paid route or a kept signature offered again (return, relog, new harbour): it stands open.
    static async Task<bool> Offer(Player p, PendingTransfer transfer, Route? route, string? token = null)
    {
        if (p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == MissionPortal) is not { } tile) return false;
        var view = harbours.GetOrCreateValue(p);
        var instance = p.Instance;
        await view.Gate.WaitAsync();
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            if (instance != p.Instance || p.LeavingArea || p.Closed || p.PendingTransfer is not null) return true;
            if (view.Adiyah is not null || view.Placing)
                return view.Adiyah is not null && view.Adiyah.Trip == route && view.Adiyah.Token == token;
            return await Place(p, view, instance, tile, transfer, route, token, opening: false);
        }
        finally
        {
            Program.ViewOf.Value = previous;
            view.Gate.Release();
        }
    }

    // Under view.Gate and the viewer's ViewOf.
    static async Task<bool> Place(Player p, Harbour view, InstanceState instance,
        GameServer.Data.Terrain.Generation.PlacedTileObject tile, PendingTransfer transfer, Route? route, string? token, bool opening)
    {
        // MissionEntryPortal.ot drives the driver's local open_portal state
        // and the three client-only socket animations on the 0 -> 1 edge. The create sets open = 0 as the server's
        // (flags 0x02): unset, the client keeps its own value and the update makes no edge (no opening animation).
        // Only a new signature opens it; one offered again (return, relog, new harbour) stands open.
        // After a module reload the viewer's stand is still on screen: it is adopted, not created twice.
        if (view.Stand == 0 && uint.TryParse(instance.ContentState.GetValueOrDefault(PortalKey(p)), out var adopted))
            view.Stand = adopted;
        bool created = view.Stand == 0;
        if (created && !await CreateStand(p, view, instance, tile, opening ? 0 : 1)) return false;
        uint id = view.Stand;
        view.Adiyah = new(id, tile.X, tile.Y, transfer, route, token);
        instance.ContentState[OpenKey(p)] = "1";
        await SendPlayerQuestFlags(p, "Heist mission portal enabled");
        if (opening || !created) await SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, 3, OpenState(1)),
            $"Heist Adiyah opens portal 0x{id:x}");
        // Every arrival resets the harbour's ruleset, so each placement labels the portal with its Heist's area again.
        await HeistTrip.LabelPortal(p, transfer.Area);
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
