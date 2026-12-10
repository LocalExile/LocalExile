using System.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Accounts;
using GameServer.Storage;
using GameServer.Core.Diagnostics;
using WalkEstimator = GameServer.Core.World.WalkEstimator;

public static partial class Game
{
    // The real connection's admission path, shared with regression tests before any area packets are published.
    public static int PrepareCharacterForArea(Player player, int level)
    {
        player.Instance?.Ground.Observe(player);
        {
            PlayerInventories.SetClass(CharacterName(player), player.Character.ClassRow, player.Character.Id);   // before its items or save are first used
            using var availability = AscendancyPolicies.Enter(player,
                CharacterSaves.Load(CharacterName(player))?.MainAscendancy?.Selection);
            CheckAscendancyClientCompatibility(player);
            ValidateSavedProgress(player, CharacterSaves.Load(CharacterName(player)));
            // Existing items must load successfully before LoadProgress can migrate gold or normalize passives.
            // A new character's start kit is built and saved only after the read-only progress preflight above succeeds.
            var startItems = ItemsOf(player);
            level = LoadProgress(player, level);
            NormalizePassiveJewels(player);
            SettleAreaEntryFlasks(player, startItems);
            // A sale still open when the last connection ended (a disconnect, a crash) ended as a cancel: every offered
            // item is in its cell (it never left it).
            if (startItems.CancelOffers().Count is > 0 and var cancelled)
                Console.WriteLine($"[gateway] {player.Connection.Remote} {cancelled} item(s) offered in an unfinished sale are back in their cells");
        }
        ResumeForArrival(player);
        return level;
    }

    // The Escape menu (C→S 0x1d4, 22-pause.md) pauses the area outside towns and hideouts, where the client does not ask
    // anyway: the Clock stops, the monster AI and the player tick skip their steps, and S→C 0x1d3 pauses the client's world.
    public static async Task SetPaused(Player player, bool pause)
    {
        ushort here = player.Layout.Hash;
        if (pause && (WaypointCatalog.Areas.IsTown(here) || HideoutCatalog.Hideouts.Any(h => h.AreaHash16 == here)))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01d4 pause: in a town or hideout, not paused");
            return;
        }
        // The clock is the instance's (InstanceWorld): with another player in it, it goes on. A member whose area change
        // is in flight is not in the presence list, but its monsters and the instance are still stepping.
        if (pause && (player.Instance.Presence.PlayersExcept(player.Id).Any(p => p is { Closed: false })
            || player.Instance.Presence.TransferInFlight(player.Id)))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01d4 pause: another player is in the instance, not paused");
            return;
        }
        // Pause is a barrier: commit the preceding combat interval before freezing the world clock.
        // A module-owned pause (the Survivors reward window) must not be released by the client's own Escape-menu
        // unpause: the window's opening can close that menu, and restarting the clock under the open choice would let
        // the horde kill the player while they pick. Only the module that holds it resumes the clock.
        if (!pause && (player.PauseHeld || player.Instance.World.HasModulePause))
        {
            if (player.Instance?.World is { } held && ReferenceEquals(held.PausedBy, player)) held.PausedBy = null;
            await SendPausedWorldPacket(player, InstancePause.State(true),
                "0x01d3 still paused (C→S 0x01d4 0 ignored; a module holds the pause)");
            return;
        }
        using (ProjectileMutation(player))
        {
            foreach (var changed in GameEvents.PauseChanged.For(player)) changed(player, pause);
            if (pause) player.Clock.Stop(); else player.Clock.Start();
            if (player.Instance?.World is { } world) world.PausedBy = pause ? player : null;
        }
        await SendPausedWorldPacket(player, InstancePause.State(pause), $"0x01d3 {(pause ? "paused" : "resumed")} (C→S 0x01d4 {(pause ? 1 : 0)})");
    }

    // The menu's "Exit to character selection" sends C→S 0x153 without a 0x1d4 0 first (issue #991): the pause ends with
    // the connection that asked for it, or the instance's clock stays stopped for whoever comes next. A module-held pause
    // (PauseHeld) is left to its module. In the area's frame; true when the clock started again.
    public static bool EndEscapePause(Player pauser)
    {
        if (pauser.Instance?.World is not { } world || !ReferenceEquals(world.PausedBy, pauser)) return false;
        world.PausedBy = null;
        if (pauser.PauseHeld || world.HasModulePause || world.Clock.IsRunning) return false;
        foreach (var changed in GameEvents.PauseChanged.For(pauser)) changed(pauser, false);
        world.Clock.Start();
        return true;
    }

    // An arrival never finds the instance's clock stopped: a player pauses only alone (SetPaused), so another player coming
    // in ends that pause and resumes the pausing player's world, and a stop nobody holds any more (its connection gone) ends
    // too. Only a module-held pause of a player still here (PauseHeld) stays.
    static void ResumeForArrival(Player player)
    {
        if (player.Instance is not { } instance) return;
        Player? resumed;
        var world = instance.World;
        if (world.Clock.IsRunning) return;
        var here = instance.Presence.PlayersExcept(player.Id)
            .Where(other => !other.Closed).ToList();
        if (world.HasModulePause || here.Any(other => other.PauseHeld)) return;
        resumed = world.PausedBy is { } pauser && here.Contains(pauser) && EndEscapePause(pauser) ? pauser : null;
        world.PausedBy = null;
        if (!world.Clock.IsRunning) world.Clock.Start();
        Console.WriteLine($"[gateway] {player.Connection.Remote} the instance's clock was stopped" +
            (resumed is null ? " with nobody holding it: it runs again" : $": {CharacterName(resumed)}'s pause ended (another player came in)"));
        if (resumed?.Connection.Outbox is { } outbox) _ = Tell(outbox);

        static async Task Tell(Func<byte[], string?, Task> outbox)
        {
            try { await outbox(InstancePause.State(false), "0x01d3 resumed (another player came into the instance)"); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
    }

    /// <summary>A named module can freeze a shared instance, including parties, until its own hold is released.</summary>
    public static async Task SetModulePause(Player player, string owner, bool held)
    {
        if (player.Instance is not { } instance) return;
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var peers = instance.PlayersExcept(0).Where(p => !p.Closed && !p.LeavingArea).ToList();
        if (!peers.Contains(player) && !player.Closed && !player.LeavingArea) peers.Add(player);
        bool paused;
        using (ProjectileMutation(player))
        {
            var world = instance.World;
            world.SetModulePauseHold(owner, held);
            paused = world.HasModulePause || peers.Any(p => p.PauseHeld)
                || world.PausedBy is { Closed: false, LeavingArea: false };
            if (paused != !world.Clock.IsRunning)
            {
                foreach (var peer in peers)
                    foreach (var changed in GameEvents.PauseChanged.For(peer)) changed(peer, paused);
                if (paused) world.Clock.Stop(); else world.Clock.Start();
            }
        }
        string label = $"module clock hold {owner}: {(paused ? "paused" : "resumed")}";
        await Task.WhenAll(peers.Where(p => p.HasClient && p.Connection.PlayerSent)
            .Select(peer => Send(peer, InstancePause.State(paused), label)));

        static async Task Send(Player peer, byte[] packet, string why)
        {
            try { await SendPausedWorldPacket(peer, packet, why); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        }
    }
}
