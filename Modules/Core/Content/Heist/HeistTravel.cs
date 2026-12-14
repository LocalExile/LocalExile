using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>One signed instance, reachable from the Harbour until its last open wing closes.
/// Keep the route on the instance so a reconnect, a new Harbour copy or a module reload can
/// recover it. An expired instance is never replaced by a new, already paid copy.</summary>
sealed partial class HeistTravel(HeistMissionController missions)
{
    const string Roster = "Heist.invited", League = "Heist.league", Number = "Heist.instance";

    sealed record Route(ulong Id, InstanceState Instance, MapDevice.Run Run, HeistContractPlan Plan, string[] Guests);
    sealed record Entrance(uint Id, Route Trip, int X, int Y)
    {
        public bool Listed;
    }
    sealed class Harbour
    {
        public readonly ConcurrentDictionary<uint, Entrance> Portals = new();
        public double NextCheck;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public volatile Passage? Adiyah;
        // The viewer's MissionEntryPortal (0 until created); written under Gate.
        public volatile uint Stand;
        // A signature whose portal waits for the retired one's closing; Signing names the latest, so an older wait drops.
        // Written under Gate, read by Tick outside it.
        public volatile int Signing, Signed;
        // When the retired portal started closing (Environment.TickCount64), for the next one's wait.
        public long ClosedAt;
        public bool Placing => Signing != Signed;
    }

    static readonly ConcurrentDictionary<InstanceState, Route> Routes = new();
    static readonly ConditionalWeakTable<Player, Harbour> harbours = new();
    readonly ConditionalWeakTable<Player, HeistContractPlan> entering = new();

    public static void Invite(Player owner, Dictionary<string, string> ticket)
    {
        ticket[League] = LeagueFor(owner).Id;
        ticket[Roster] = JsonSerializer.Serialize(owner.Character.Ssf ? Array.Empty<string>()
            : GameEvents.ResolvePartyMembers(owner)
                .Where(m => !m.Character.Ssf && LeagueFor(m).Id == LeagueFor(owner).Id
                    && !Same(m, CharacterName(owner)))
                .Select(CharacterName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    static bool Same(Player player, string name) =>
        string.Equals(CharacterName(player), name, StringComparison.OrdinalIgnoreCase);

    static bool Invited(Player player, Route route)
    {
        if (route.Run.ContentData?.GetValueOrDefault(League) is { } league && league != LeagueFor(player).Id) return false;
        if (Same(player, route.Run.Owner)) return true;
        // The original roster bounds the invitation. Re-check the current party, as numeric
        // party ids can change on reconnect and an invitee may since have left or been kicked.
        return !player.Character.Ssf && route.Guests.Contains(CharacterName(player), StringComparer.OrdinalIgnoreCase)
            && GameEvents.ResolvePartyMembers(player).Any(m => Same(m, route.Run.Owner));
    }

    static Route? Read(InstanceState instance)
    {
        if (!instance.HasState(HeistTrip.Paid) || instance.Map is not { } run
            || !ulong.TryParse(instance.ContentState.GetValueOrDefault(Number), out ulong id) || id == 0
            || HeistTrip.Plan(run) is not { } plan) return null;
        string[] guests = [];
        if (run.ContentData?.GetValueOrDefault(Roster) is { } roster)
        {
            try { guests = JsonSerializer.Deserialize<string[]>(roster) ?? []; }
            catch (JsonException) { /* A damaged invitation must not exclude the paying owner. */ }
        }
        return new(id, instance, run, plan, guests);
    }

    // Publish as part of the owner's payment. Sending the inventory update or quest notification
    // may fail on disconnect, but the paid run must already be recoverable from the Harbour.
    public static void MarkPaid(Player player)
    {
        var instance = player.Instance;
        if (!HeistTrip.IsOwner(player) || !instance.SetState(HeistTrip.Paid)) return;
        // The mission item and Markers also return to the player if the save fails.
        // Retire both the live route and the snapshot used to rebuild it on reload.
        Saves.Db.OnRollback(() =>
        {
            instance.ClearState(HeistTrip.Paid);
            instance.ContentState.TryRemove(Number, out _);
            Routes.TryRemove(instance, out _);
        });
        instance.ContentState[Number] = player.InstanceNumber.ToString();
        if (Read(instance) is not { } route) return;
        Routes.TryAdd(instance, route);
        // A new contract replaces the owner's earlier one: its Harbour portal closes for good.
        foreach (var (other, old) in Routes)
            if (other != instance && string.Equals(old.Run.Owner, route.Run.Owner, StringComparison.OrdinalIgnoreCase)
                && Routes.TryRemove(other, out _))
                other.ContentState.TryRemove(Number, out _);
    }

    // While the owner's Adiyah offers a newly signed contract, none of their earlier ones stand beside it.
    static bool Replaced(Player p, Harbour view, Route route) =>
        (view.Placing || view.Adiyah is { Trip: null }) && Same(p, route.Run.Owner);

    bool Locked(InstanceState instance, HeistContractPlan plan) =>
        HeistExtraction.Taken(instance, plan) || missions.For(instance, plan).LockdownFinished;

    bool Available(Player player, Route route) =>
        Routes.ContainsKey(route.Instance) && Invited(player, route)
        && (route.Plan.Wings.Any(w => !Locked(route.Instance, w))
            || Same(player, route.Run.Owner) && HeistExtraction.NeedsExtraction(route.Instance, route.Plan));

    public bool Admit(Player player) =>
        Routes.TryGetValue(player.Instance, out var route) && route.Id == player.InstanceNumber && Available(player, route);

    static PendingTransfer Visit(Route route) => new(route.Run.Area.Hash16, route.Id, false, AtSpawn: true)
    {
        Map = route.Run, TransitionType = InstanceTransfer.TransitionMapPortal,
    };

    public void Register(string id)
    {
        InstanceEvents.InstanceClosing.Add(id, instance => Routes.TryRemove(instance, out _));
        foreach (var instance in Program.Instances.Snapshot())
            if (Read(instance) is { } route) Routes.TryAdd(instance, route);

        GameEvents.PartyTravelDestination.Add(id, (player, member) =>
            Routes.TryGetValue(member.Instance, out var route) && Available(player, route) ? Visit(route) : null);
        GameEvents.TravelRefusal.Add(id, (player, transfer) =>
        {
            if (!HeistTables.MissionAreaHashes.Contains(transfer.Area) || transfer.New) return null;
            if (transfer is { TransitionType: InstanceTransfer.TransitionMapPortal, Map: { } map }
                && transfer.Area == map.Area.Hash16 && HeistTrip.IsAnomaly(map)) return null;
            // Reject a generic party checkpoint or remembered instance, including after a
            // disband while a Harbour guest was walking to a portal.
            return transfer is { AtSpawn: true, AtWaypoint: false, ArriveAt: null, Map: { } run }
                && transfer.Area == run.Area.Hash16 && Routes.Values.Any(route =>
                    route.Id == transfer.Instance && ReferenceEquals(route.Run, run) && Available(player, route))
                ? null : "That Heist is no longer available to you.";
        });
        GameEvents.ResurrectDestination.Add(id, (p, _) => HeistTrip.Current(p) is not null
            && !HeistTrip.IsAnomaly(MapRunOf(p))
            && AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is { } hub
                ? new PendingTransfer(hub, 0, false, AtSpawn: true) : null);
        GameEvents.AreaQuestFlags.Add(id, p => harbours.TryGetValue(p, out var view) && view.Adiyah is not null
            && HeistTables.IsRogueHarbour(p.Layout.Id) ? [OpenFlag] : []);
        GameEvents.PlayerLeaving.Add(id, (p, reason) =>
        {
            // A module reload starts a new table, so the keys go even without a view.
            harbours.Remove(p);
            if (HeistTables.IsRogueHarbour(p.Layout.Id))
            {
                p.Instance.ContentState.TryRemove(PortalKey(p), out _);
                p.Instance.ContentState.TryRemove(OpenKey(p), out _);
            }
            return Task.CompletedTask;
        });
        GameEvents.AreaTick.Add(id, start => HeistTables.IsRogueHarbour(start.Layout.Id) ? Tick : null);
        GameEvents.ObjectUse.Add(id, Use);
        GameEvents.LocalGateUsed.Add(id, async p =>
        {
            // A different player can seal the wing during the walk to the gate. Recheck
            // before the wing's entry callback spawns crew or sends the mission timer.
            if (!EnteredClosedWing(p)) return;
            await FadeTeleportPlayer(p, p.Layout.Anchor, "Heist lockdown");
            await SendLockdownRefusal(p);
        });
    }

    bool EnteredClosedWing(Player p)
    {
        if (!entering.TryGetValue(p, out var wing)) return false;
        entering.Remove(p);
        return HeistTrip.WingAt(p)?.WingIndex == wing.WingIndex && Locked(p.Instance, wing);
    }

    async Task Tick(Player p, double dt)
    {
        if (!p.Connection.PlayerSent || p.LeavingArea || p.Closed) return;
        var view = harbours.GetOrCreateValue(p);
        double now = AreaTime(p);
        if (view.NextCheck > now) return;
        view.NextCheck = now + 1;
        if (view.Adiyah is { } active && !Valid(p, active)) await ClosePortal(p, view, active);
        foreach (var (id, portal) in view.Portals)
        {
            if (!Available(p, portal.Trip) || Replaced(p, view, portal.Trip)) await Remove(p, view, id);
            else if (!portal.Listed)
            {
                // The client's portal list can arrive before the queued world create is processed.
                await ListStandingPortal(p, id, portal.Trip.Run.Area.Hash16, "Heist entrance", portal.Trip.Run.Owner);
                portal.Listed = true;
            }
        }
        // The owner's signed, not yet entered Heist stands open again on every harbour arrival, and replaces their
        // earlier paid routes until it is entered (MarkPaid then retires them).
        bool signed = Signed(p, out var signature);
        if (signed && view.Adiyah is null && !view.Placing) await Offer(p, signature.Visit, null, signature.Token);
        foreach (var (_, route) in Routes)
        {
            if (signed && Same(p, route.Run.Owner)) continue;
            if (view.Placing || !Available(p, route) || Replaced(p, view, route) || view.Adiyah?.Trip == route
                || view.Portals.Values.Any(e => e.Trip == route)) continue;
            if (view.Adiyah is null && await Offer(p, Visit(route), route)) continue;
            // Harbour instances are public. The object, label and click handler belong only to this viewer.
            int i = 0;
            (int x, int y) at;
            do
            {
                double angle = i * 2.4;
                int radius = 12 + i++ / 6 * 8;
                at = p.Layout.Near((p.Layout.SpawnX + (int)(radius * Math.Cos(angle)),
                    p.Layout.SpawnY + (int)(radius * Math.Sin(angle))));
            } while (i < 24 && view.Portals.Values.Any(e => Math.Abs(at.x - e.X) < 8 && Math.Abs(at.y - e.Y) < 8));
            uint id = p.TakeObjectId();
            ushort area = route.Run.Area.Hash16;
            var previous = Program.ViewOf.Value;
            Program.ViewOf.Value = p;
            try
            {
                await ListStandingPortal(p, id, area, "Heist entrance", route.Run.Owner);
                if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
                    new MapPortalObject(at.x, at.y, -1, MapPortalType, Open: 1, Rotation: p.PortalRotationRadians).Blob()),
                    $"0x02bb Heist entrance portal 0x{id:x} at ({at.x}, {at.y}) to {route.Run.Area.Id} instance {route.Id}",
                    wake: true, awaitBirth: false)) continue;
                view.Portals[id] = new(id, route, at.x, at.y);
            }
            finally { Program.ViewOf.Value = previous; }
        }
        // After the routes, so a paid route's portal is created standing open rather than opening.
        if (view.Stand == 0) await ShowStand(p, view);
    }

    static async Task Remove(Player player, Harbour view, uint id)
    {
        if (!view.Portals.TryRemove(id, out _)) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await Send(player, InstanceMapDevice.Portals(0, [new(id, 0)]), null);
            await SendWorldRemoval(player, id, $"0x02bd close Heist entrance 0x{id:x}");
        }
        finally { Program.ViewOf.Value = previous; }
    }

    async Task<bool> Use(Player p, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (harbours.TryGetValue(p, out var view) && view.Adiyah is { } native && native.Id == use.TargetId)
        {
            if (!await WorldOf(p).WalkUpTo(native.X, native.Y, 10, at)) return true;
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || p.PendingTransfer is not null || view.Adiyah != native)
                return true;
            if (native.Trip is { } route && await AreaInstances.Gone(p, route.Run.Area.Hash16, route.Id))
                Routes.TryRemove(route.Instance, out _);
            if (view.Adiyah != native || !Valid(p, native))
            {
                await ClosePortal(p, view, native);
                await PlayerOf(p).Tell("That Heist is no longer available to you.");
                return true;
            }
            await ChangeArea(p, native.Visit, "Heist entrance");
            return true;
        }
        if (view is not null && view.Portals.TryGetValue(use.TargetId, out var portal))
        {
            if (!await WorldOf(p).WalkUpTo(portal.X, portal.Y, 10, at)) return true;
            var trip = portal.Trip;
            if (await AreaInstances.Gone(p, trip.Run.Area.Hash16, trip.Id))
                Routes.TryRemove(trip.Instance, out _);
            if (!Available(p, trip))
            {
                await Remove(p, view, portal.Id);
                await PlayerOf(p).Tell("That Heist is no longer available to you.");
                return true;
            }
            if (!p.Closed && !p.LeavingArea && p.PlayerLife > 0 && p.PendingTransfer is null)
                await ChangeArea(p, Visit(trip), "Heist entrance");
            return true;
        }
        // Lockdown seals the entrance, never the return or the boss gates inside a wing.
        if (!HeistTables.MissionAreaHashes.Contains(p.Layout.Hash) || HeistTrip.Current(p) is not { } run) return false;
        entering.Remove(p);
        if (HeistTrip.WingAt(p) is not null
            || p.Layout.AreaTransitions.FirstOrDefault(t => t.Id == use.TargetId).Transition is not { TeleportTo: { } target } gate
            || HeistTrip.WingAt(p, target) is not { } wing) return false;
        if (!Locked(p.Instance, wing))
        {
            entering.AddOrUpdate(p, wing);
            return false;
        }
        // A revealed escape corridor has a one-way link to the adjacent wing. If a party
        // member has sealed that wing, send the escapee back to the common entrance.
        if (!HeistTrip.AtEntrance(p, run) && await WorldOf(p).WalkUpTo(gate.GridX, gate.GridY, 10, at))
            await FadeTeleportPlayer(p, p.Layout.Anchor, "Heist escape corridor");
        await SendLockdownRefusal(p);
        return true;
    }

    // BackendErrors HeistAlarmError (0-based row 545, 1-based id 546): "Error: cannot join a Heist area that is in
    // Lockdown". Estimated: no retail capture of a refused wing entry; this is the client's only lockdown refusal text.
    const ushort HeistAlarmError = 546;

    static Task SendLockdownRefusal(Player p) =>
        PlayerOf(p).Send(InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError, HeistAlarmError),
            "0x0018 HeistAlarmError (wing in lockdown)");
}
