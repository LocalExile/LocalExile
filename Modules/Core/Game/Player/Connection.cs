using System.Diagnostics;
using System.Net.Sockets;
using GameServer.Core;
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

    sealed class PauseState
    {
        public long LastTick;
        public long LastTickTimestamp;
        public bool EscapePaused;
        public bool StallPaused;
        public readonly HashSet<string> PanelPauses = new(StringComparer.Ordinal);
    }

    static readonly RuleTable<Player, PauseState> PauseStates = new();
    static readonly TimeSpan ClientStallPauseThreshold = TimeSpan.FromSeconds(1);

    // Client 0x1421494b0 pause exclusions: WorldAreas IsTown, IsHideout, IsLabyrinthAirlock (+0x14e), PvP arenas,
    // __col51 == 0x33 (ChayulaLeague), plus hardcoded HASH16s HeistHub (0xb5be), HeistHubEndless (0x3064), and
    // KalguuranSettlersLeague / Kingsmarch (0x8f53). Combat hubs like Delve_Hub (Mine Encampment), Delve_Main,
    // Delve_Endless, and Menagerie_Hub are intentionally NOT excluded and allow pausing as on retail.
    static volatile HashSet<ushort> NonPausableAreaHashes = [0xb5be, 0x3064, 0x8f53, 0xcb44, 0xfe2f];

    public static void LoadPauseData()
    {
        HashSet<ushort> excluded = [0xb5be, 0x3064, 0x8f53, 0xcb44, 0xfe2f];
        if (ClientTables.TableOrNull("WorldAreas") is { } areas)
        {
            foreach (var r in areas)
            {
                if (r.IntOrNull("HASH16") is not (int h and > 0 and <= ushort.MaxValue)) continue;
                bool nonPausable = r.BoolOrNull("IsTown") == true
                    || r.BoolOrNull("IsHideout") == true
                    || r.BoolOrNull("IsLabyrinthAirlock") == true
                    || !r.IsNull("PVPType")
                    || r.IntOrNull("__col51") == 0x33;
                if (nonPausable) excluded.Add((ushort)h);
            }
        }
        NonPausableAreaHashes = excluded;
    }

    /// <summary>Whether the player's current area permits pausing (matching client <c>0x1421494b0</c>): combat areas
    /// plus combat hubs such as the Azurite Mine Encampment (<c>Delve_Hub</c>) and Menagerie (<c>Menagerie_Hub</c>),
    /// excluding towns, hideouts, PvP arenas, and social hubs (Rogue Harbour, Kingsmarch, Monastery of the Keepers,
    /// Aspirants' Plaza).</summary>
    public static bool CanPauseArea(Player player)
    {
        ushort here = player.Layout.Hash;
        if ((WaypointCatalog.Areas is { } areas && areas.IsTown(here)) || HideoutCatalog.ByArea(here) is not null)
            return false;
        return !NonPausableAreaHashes.Contains(here);
    }

    /// <summary>Whether <paramref name="player"/> is the only live human client in their instance (server-driven
    /// bot bodies with <see cref="Player.HasClient"/> == false never veto a human player's solo pause).</summary>
    public static bool IsSoloPausable(Player player) =>
        player.Instance is { } instance
        && !instance.Presence.PlayersExcept(player.Id).Any(p => p is { Closed: false, HasClient: true })
        && !instance.Presence.TransferInFlight(player.Id);

    static async Task SendPauseStateSafe(Player player, bool paused, string log)
    {
        if (!player.HasClient || !player.Connection.Connected || !player.Connection.PlayerSent
            || player.Closed || player.LeavingArea) return;
        try { await SendPausedWorldPacket(player, InstancePause.State(paused), log); }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
    }

    public static void RegisterPauseEvents(string owner)
    {
        GameEvents.PlayerEntered.Add(owner, OnPlayerEnteredPauseState);
        GameEvents.AreaTick.Add(owner, GameEvents.Always((player, _) => TickClientStallPause(player)));
        GameEvents.PausedTick.Add(owner, TickClientStallPause);
        GameEvents.PlayerLeaving.Add(owner, (player, _) => { EndEscapePause(player); PauseStates.Remove(player); return Task.CompletedTask; });
        GameEvents.TransientClosing.Add(owner, player => PauseStates.Remove(player));
    }

    /// <summary>Retail emits an initial <c>S→C 0x01d3 00</c> on entering any pausable combat area or combat hub
    /// (never in towns, hideouts, or non-pausable hubs) to initialize the client's world pause state.</summary>
    static async Task OnPlayerEnteredPauseState(Player player)
    {
        var state = PauseStates.GetValue(player, _ => new());
        state.LastTick = Volatile.Read(ref player.Ticks);
        state.LastTickTimestamp = Stopwatch.GetTimestamp();
        state.EscapePaused = false;
        state.StallPaused = false;
        state.PanelPauses.Clear();
        if (!CanPauseArea(player)) return;
        if (player.Paused || player.PauseHeld || player.Instance?.World.HasModulePause == true) return;
        await SendPauseStateSafe(player, false, $"0x01d3 initial unpaused state ({player.Layout.Id})");
    }

    /// <summary>Solo client-stall auto-pause: if a live client stops sending <c>C→S 0x001b</c> heartbeats for ~1 s
    /// while alone in a pausable area, freeze the world (<c>S→C 0x01d3 03</c>) until heartbeats resume, then wake
    /// cleanly (<c>S→C 0x01d3 00</c>) unless Escape or a module still holds the pause.</summary>
    static async Task TickClientStallPause(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.HasClient || !player.Connection.Connected
            || !player.Connection.PlayerSent || player.Instance is not { } instance || !CanPauseArea(player))
            return;
        long ticks = Volatile.Read(ref player.Ticks);
        // Arm only after the client has sent at least one 0x001b heartbeat (never triggers before load or in tests).
        if (ticks <= 0) return;
        long nowTs = Stopwatch.GetTimestamp();
        var state = PauseStates.GetValue(player, _ => new() { LastTick = ticks, LastTickTimestamp = nowTs });
        if (ticks != state.LastTick)
        {
            state.LastTick = ticks;
            state.LastTickTimestamp = nowTs;
            if (!state.StallPaused) return;
            state.StallPaused = false;
            var world = instance.World;
            if (state.EscapePaused || state.PanelPauses.Count > 0 || player.PauseHeld || world.HasModulePause
                || !ReferenceEquals(world.PausedBy, player) || world.Clock.IsRunning)
                return;
            using (ProjectileMutation(player))
            {
                foreach (var changed in GameEvents.PauseChanged.For(player)) changed(player, false);
                world.Clock.Start();
                world.PausedBy = null;
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} client heartbeats resumed (tick #{ticks}): resuming solo instance");
            await SendPauseStateSafe(player, false, "0x01d3 resumed (client heartbeat resumed after stall)");
            return;
        }

        if (state.StallPaused || state.EscapePaused || state.PanelPauses.Count > 0 || player.Paused || player.PauseHeld
            || instance.World.HasModulePause || !IsSoloPausable(player))
            return;
        var stalledFor = Stopwatch.GetElapsedTime(state.LastTickTimestamp, nowTs);
        if (stalledFor < ClientStallPauseThreshold) return;

        state.StallPaused = true;
        using (ProjectileMutation(player))
        {
            foreach (var changed in GameEvents.PauseChanged.For(player)) changed(player, true);
            instance.World.Clock.Stop();
            instance.World.PausedBy = player;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} client stalled ({stalledFor.TotalMilliseconds:0} ms since tick #{ticks}): auto-pausing solo instance");
        await SendPauseStateSafe(player, true, "0x01d3 paused (solo client stall auto-pause)");
    }

    // The Escape menu (C→S 0x1d4, 22-pause.md) pauses combat areas and combat hubs (including Mine Encampment and
    // Menagerie) outside towns, hideouts, and non-pausable social hubs: the Clock stops, the monster AI and the player
    // tick skip their steps, and S→C 0x1d3 pauses the client's world.
    public static async Task SetPaused(Player player, bool pause)
    {
        if (pause && !CanPauseArea(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01d4 pause: in non-pausable area {player.Layout.Id}, not paused");
            return;
        }
        // The clock is the instance's (InstanceWorld): with another player in it, it goes on. A member whose area change
        // is in flight is not in the presence list, but its monsters and the instance are still stepping.
        if (pause && !IsSoloPausable(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01d4 pause: another player is in the instance, not paused");
            return;
        }
        var state = PauseStates.GetValue(player, _ => new());
        state.LastTick = Volatile.Read(ref player.Ticks);
        state.LastTickTimestamp = Stopwatch.GetTimestamp();
        state.EscapePaused = pause;
        state.StallPaused = false;
        // Pause is a barrier: commit the preceding combat interval before freezing the world clock.
        // A module-owned pause (the Survivors reward window) must not be released by the client's own Escape-menu
        // unpause: the window's opening can close that menu, and restarting the clock under the open choice would let
        // the horde kill the player while they pick. Only the module that holds it resumes the clock.
        if (!pause && (state.PanelPauses.Count > 0 || player.PauseHeld || player.Instance.World.HasModulePause))
        {
            if (state.PanelPauses.Count == 0 && player.Instance?.World is { } held && ReferenceEquals(held.PausedBy, player))
                held.PausedBy = null;
            if (player.Connection.Connected)
                await SendPausedWorldPacket(player, InstancePause.State(true),
                    "0x01d3 still paused (C→S 0x01d4 0 ignored; an open panel or module holds the pause)");
            return;
        }
        using (ProjectileMutation(player))
        {
            bool changedState = pause ? player.Clock.IsRunning : !player.Clock.IsRunning;
            if (changedState)
                foreach (var changed in GameEvents.PauseChanged.For(player)) changed(player, pause);
            if (pause) player.Clock.Stop(); else player.Clock.Start();
            if (player.Instance?.World is { } world) world.PausedBy = pause ? player : null;
        }
        if (player.Connection.Connected)
            await SendPausedWorldPacket(player, InstancePause.State(pause), $"0x01d3 {(pause ? "paused" : "resumed")} (C→S 0x01d4 {(pause ? 1 : 0)})");
    }

    /// <summary>Pauses or resumes a solo human player's instance for a UI panel (such as a mod panel) using the exact
    /// same solo pause rules as Escape / Passive Tree: respects area pausability and real human co-op (never freezes
    /// when another live human client is in the instance, while ignoring server-driven bots).</summary>
    public static async Task SetSoloPanelPaused(Player player, string panelKey, bool pause)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelKey);
        if (!player.HasClient || player.Instance is not { } instance) return;
        var world = instance.World;
        var state = PauseStates.GetValue(player, _ => new());
        state.LastTick = Volatile.Read(ref player.Ticks);
        state.LastTickTimestamp = Stopwatch.GetTimestamp();

        if (pause)
        {
            if (player.Closed || player.LeavingArea || !CanPauseArea(player) || !IsSoloPausable(player))
                return;
            state.PanelPauses.Add(panelKey);
            state.StallPaused = false;
            using (ProjectileMutation(player))
            {
                bool changedState = player.Clock.IsRunning;
                if (changedState)
                    foreach (var changed in GameEvents.PauseChanged.For(player)) changed(player, true);
                player.Clock.Stop();
                world.PausedBy = player;
            }
            if (player.Connection.Connected && !player.Closed && !player.LeavingArea)
                await SendPausedWorldPacket(player, InstancePause.State(true), $"0x01d3 paused (panel {panelKey})");
            return;
        }

        if (!state.PanelPauses.Remove(panelKey))
            return;
        if (state.EscapePaused || state.StallPaused || state.PanelPauses.Count > 0 || player.PauseHeld || world.HasModulePause)
            return;
        using (ProjectileMutation(player))
        {
            if (ReferenceEquals(world.PausedBy, player)) world.PausedBy = null;
            if (!world.Clock.IsRunning)
            {
                foreach (var changed in GameEvents.PauseChanged.For(player)) changed(player, false);
                world.Clock.Start();
            }
        }
        if (player.Connection.Connected && !player.Closed && !player.LeavingArea)
            await SendPausedWorldPacket(player, InstancePause.State(false), $"0x01d3 resumed (panel {panelKey} closed)");
    }

    // The menu's "Exit to character selection" sends C→S 0x153 without a 0x1d4 0 first (issue #991): the pause ends with
    // the connection that asked for it, or the instance's clock stays stopped for whoever comes next. A module-held pause
    // (PauseHeld) is left to its module. In the area's frame; true when the clock started again.
    public static bool EndEscapePause(Player pauser)
    {
        if (PauseStates.TryGetValue(pauser, out var state))
        {
            state.EscapePaused = false;
            state.StallPaused = false;
            state.PanelPauses.Clear();
        }
        if (pauser.Instance?.World is not { } world || !ReferenceEquals(world.PausedBy, pauser)) return false;
        world.PausedBy = null;
        if (pauser.PauseHeld || world.HasModulePause || world.Clock.IsRunning) return false;
        foreach (var changed in GameEvents.PauseChanged.For(pauser)) changed(pauser, false);
        world.Clock.Start();
        return true;
    }

    // An arrival never finds the instance's clock stopped: a player pauses only alone (SetPaused), so another real
    // human player coming in ends that pause and resumes the pausing player's world, and a stop nobody holds any more
    // (its connection gone) ends too. Server-driven bots (!player.HasClient) arriving never break a live human's solo
    // pause. Only a module-held pause of a player still here (PauseHeld) stays.
    static void ResumeForArrival(Player player)
    {
        if (player.Instance is not { } instance) return;
        Player? resumed;
        var world = instance.World;
        if (world.Clock.IsRunning) return;
        var here = instance.Presence.PlayersExcept(player.Id)
            .Where(other => !other.Closed).ToList();
        if (world.HasModulePause || here.Any(other => other.PauseHeld)) return;
        if (!player.HasClient && world.PausedBy is { Closed: false, LeavingArea: false, HasClient: true } humanPauser
            && here.Contains(humanPauser))
            return;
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
