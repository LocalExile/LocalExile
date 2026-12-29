using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

public static partial class Game
{
    const string BenchBalanceGatesKey = "bench.balance.gates";
    const string BenchBalanceReadOnlyKey = "bench.balance.ro";
    const string BenchOpenGenerationsKey = "bench.open.generations";

    // Stored on GameArea with runtime types so Core hot reload never splits gates or generation counters
    // across old and new module loads while in-flight async tasks are still running.
    // long[2]: [0] = open generation (BeginBenchOpen only), [1] = state generation (open, close, rollback).
    static ConditionalWeakTable<Player, long[]> BenchOpenGenerationTable(Player player) =>
        player.Area.Store<ConditionalWeakTable<Player, long[]>>(BenchOpenGenerationsKey)
            .GetOrAdd(default, static _ => new());

    static SemaphoreSlim BenchBalanceGateOf(Player player) =>
        player.Area.Store<ConditionalWeakTable<Player, SemaphoreSlim>>(BenchBalanceGatesKey)
            .GetOrAdd(default, static _ => new())
            .GetValue(player, static _ => new SemaphoreSlim(1, 1));

    static StrongBox<bool> BenchBalanceReadOnlyOf(Player player) =>
        player.Area.Store<ConditionalWeakTable<Player, StrongBox<bool>>>(BenchBalanceReadOnlyKey)
            .GetOrAdd(default, static _ => new())
            .GetOrCreateValue(player);

    /// <summary>Begins a crafting bench open attempt, clearing <see cref="Player.BenchOpen"/> so panel handoff
    /// checks see no competing bench until <c>0x007b</c> commits. Returns a state generation invalidated by any
    /// newer open or <see cref="CloseBenchState"/>.</summary>
    public static long BeginBenchOpen(Player player)
    {
        var state = BenchOpenGenerationTable(player).GetValue(player, static _ => new long[2]);
        lock (state)
        {
            Volatile.Write(ref player.BenchOpen, false);
            state[0]++;
            return ++state[1];
        }
    }

    /// <summary>Whether <paramref name="stateGen"/> is still the latest bench open/close transition.</summary>
    public static bool IsBenchStateGeneration(Player player, long stateGen)
    {
        if (!BenchOpenGenerationTable(player).TryGetValue(player, out var state)) return false;
        lock (state) return state[1] == stateGen;
    }

    /// <summary>Atomically verifies <paramref name="stateGen"/> and <paramref name="current"/>, then sets
    /// <see cref="Player.BenchOpen"/> to <c>true</c>. Call from the <c>0x007b</c> <c>still:</c> predicate.</summary>
    public static bool TryCommitBenchOpen(Player player, long stateGen, Func<bool> current)
    {
        var generations = BenchOpenGenerationTable(player);
        if (!generations.TryGetValue(player, out var state)) return false;
        lock (state)
        {
            if (state[1] != stateGen) return false;
        }
        if (!current()) return false;
        lock (state)
        {
            if (state[1] != stateGen) return false;
            Volatile.Write(ref player.BenchOpen, true);
            return true;
        }
    }

    /// <summary>Rolls back an aborted or throwing <c>OpenCraftingBench</c> attempt if <paramref name="stateGen"/> is
    /// still current. Returns <c>true</c> with <paramref name="openGenAtClose"/> when this call owned it.</summary>
    public static bool TryRollbackBenchOpen(Player player, long stateGen, out long openGenAtClose)
    {
        openGenAtClose = 0;
        if (!BenchOpenGenerationTable(player).TryGetValue(player, out var state)) return false;
        lock (state)
        {
            if (state[1] != stateGen) return false;
            Volatile.Write(ref player.BenchOpen, false);
            state[1]++;
            openGenAtClose = state[0];
            return true;
        }
    }

    /// <summary>Closes <see cref="Player.BenchOpen"/> with release semantics and advances the state generation so
    /// any in-flight <c>OpenCraftingBench</c> aborts before admitting <c>0x007b</c>. Returns the open generation
    /// for <see cref="NoBenchOpenSince"/> (not invalidated by sibling closes).</summary>
    public static long CloseBenchState(Player player)
    {
        var state = BenchOpenGenerationTable(player).GetValue(player, static _ => new long[2]);
        lock (state)
        {
            Volatile.Write(ref player.BenchOpen, false);
            state[1]++;
            return state[0];
        }
    }

    /// <summary>Current <see cref="BeginBenchOpen"/> generation for <paramref name="player"/> (0 if never
    /// opened).</summary>
    public static long CurrentBenchOpenGeneration(Player player)
    {
        if (!BenchOpenGenerationTable(player).TryGetValue(player, out var state)) return 0;
        lock (state) return state[0];
    }

    /// <summary>Closes <see cref="Player.BenchOpen"/> under the player's <c>SendGate</c> (when connected and not
    /// already inside a send callback) so an already-admitted <c>0x007b OpenUi(0x33)</c> cannot reach the wire after
    /// <see cref="Player.BenchOpen"/> flips <c>false</c>.</summary>
    public static async Task<long> CloseBenchStateOnSendGate(Player player)
    {
        if (!player.Connection.Connected || Program.InSendCallback(player))
            return CloseBenchState(player);
        long closeGen = 0;
        bool closed = false;
        await Program.SendPrivateImmediate(player, () =>
        {
            closeGen = CloseBenchState(player);
            closed = true;
            return null;
        }, null);
        return closed ? closeGen : CloseBenchState(player);
    }

    /// <summary>Closes <see cref="Player.BenchOpen"/> under the player's <c>SendGate</c> only if no newer
    /// <see cref="BeginBenchOpen"/> started since <paramref name="expectedOpenGen"/>. Returns the open generation
    /// when closed, or <c>null</c> if a newer bench open superseded this close.</summary>
    public static async Task<long?> CloseBenchStateOnSendGateIf(Player player, long expectedOpenGen)
    {
        long? TryClose()
        {
            var state = BenchOpenGenerationTable(player).GetValue(player, static _ => new long[2]);
            lock (state)
            {
                if (state[0] != expectedOpenGen) return null;
                Volatile.Write(ref player.BenchOpen, false);
                state[1]++;
                return state[0];
            }
        }
        if (!player.Connection.Connected || Program.InSendCallback(player))
            return TryClose();
        long? closeGen = null;
        bool ran = false;
        await Program.SendPrivateImmediate(player, () =>
        {
            closeGen = TryClose();
            ran = true;
            return null;
        }, null);
        return ran ? closeGen : TryClose();
    }

    /// <summary>Whether no newer <see cref="BeginBenchOpen"/> has started since <paramref name="openGenAtClose"/>
    /// and <see cref="Player.BenchOpen"/> remains <c>false</c>.</summary>
    public static bool NoBenchOpenSince(Player player, long openGenAtClose)
    {
        if (Volatile.Read(ref player.BenchOpen)) return false;
        if (!BenchOpenGenerationTable(player).TryGetValue(player, out var state)) return openGenAtClose == 0;
        lock (state) return state[0] == openGenAtClose && !Volatile.Read(ref player.BenchOpen);
    }

    /// <summary>Closes the crafting bench state and clears the bench stash balance inventory unless a newer bench open
    /// starts before the clear is admitted.</summary>
    public static async Task CloseBenchAndClearBalance(Player player)
    {
        long closeGen = await CloseBenchStateOnSendGate(player);
        await RefreshBenchBalance(player, clear: true, still: () => NoBenchOpenSince(player, closeGen));
    }

    /// <summary>Refreshes or clears the client-only crafting bench stash balance inventory (<c>0xfffffe00</c>).
    /// Uses <see cref="Program.SendImmediate"/> so <paramref name="still"/> runs against the real send gate and
    /// state commits only after admission; must not be called inside <see cref="Program.SendBatched"/>.</summary>
    public static Task RefreshBenchBalance(Player player, bool clear = false) =>
        RefreshBenchBalance(player, clear, still: null);

    /// <inheritdoc cref="RefreshBenchBalance(Player, bool)"/>
    public static Task RefreshBenchBalance(Player player, bool clear, Func<bool>? still) =>
        TryRefreshBenchBalance(player, clear, still);

    /// <summary>Like <see cref="RefreshBenchBalance(Player, bool, Func{bool}?)"/>, returning <c>true</c> when the
    /// primary packet was admitted (or skipped as an already-empty clear) and <c>false</c> if gated off.</summary>
    public static async Task<bool> TryRefreshBenchBalance(Player player, bool clear, Func<bool>? still)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.Connected) return false;
        bool Allowed() => !player.Closed && !player.LeavingArea && player.Connection.Connected
            && (still is null || still());
        if (!Allowed()) return false;

        var gate = BenchBalanceGateOf(player);
        await gate.WaitAsync();
        try
        {
            if (!Allowed()) return false;
            var roSent = BenchBalanceReadOnlyOf(player);
            bool effectiveClear = clear || !LeagueFor(player).Rules.CraftingBench;
            bool skipPrimary = effectiveClear && (!player.BenchBalanceSent || player.BenchBalanceItems.Count == 0);
            if (skipPrimary && (!player.BenchBalanceSent || roSent.Value)) return true;

            if (!skipPrimary)
            {
                IReadOnlyList<InventoryItem> snapshot = effectiveClear
                    ? []
                    : Saves.Atomically(() => BenchBalance.Snapshot(PersonalStashOf(player), Items, Bench));
                if (!Allowed()) return false;

                bool added = !player.BenchBalanceSent;
                uint nextRevision = added ? player.BenchBalanceRevision : unchecked(player.BenchBalanceRevision + 1);
                byte[] packet = added
                    ? InstanceInventories.AddInventory(
                        InstanceBench.BalanceInventoryId, InstanceBench.BalanceSlot, 0, snapshot)
                    : InstanceItems.InventoryChange(InstanceBench.BalanceInventoryId, nextRevision,
                        [.. player.BenchBalanceItems.Select(i => i.Id)], snapshot);

                long totalUnits = 0;
                for (int i = 0; i < snapshot.Count; i++) totalUnits += snapshot[i].Item.StackSize;

                bool admitted = false;
                await SendImmediate(player, packet,
                    $"bench stash balance: {snapshot.Count} currency stack(s), {totalUnits} units",
                    still: () =>
                    {
                        admitted = false;
                        if (!Allowed()) return false;
                        admitted = true;
                        return true;
                    });
                if (!admitted) return false;

                player.BenchBalanceSent = true;
                if (!added) player.BenchBalanceRevision = nextRevision;
                player.BenchBalanceItems = snapshot;
            }

            if (player.BenchBalanceSent && !roSent.Value)
            {
                bool roAdmitted = false;
                await SendImmediate(player,
                    InstanceInventories.InventoryPermissions(
                        InstanceBench.BalanceInventoryId, notWritable: true, skipScans: false),
                    "0x00c2 bench stash balance read-only",
                    still: () =>
                    {
                        roAdmitted = false;
                        if (player.Closed || player.LeavingArea || !player.Connection.Connected) return false;
                        roAdmitted = true;
                        return true;
                    });
                if (roAdmitted) roSent.Value = true;
            }
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    // A click on the guild stash (C→S 0x24): walk there, then its tab list (S→C 0x136 kind 1) and its panel (0x7b kind 2).
    // While it is open the stash messages (0xc7, 0x28, 0x2a, Ctrl + click …) act on it (StashOf); the personal stash's open
    // switches back.
    public static async Task OpenGuildStash(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        bool Allowed() => !player.Character.Ssf && (HideoutCatalog.ByArea(player.Layout.Hash) is null
            || GameEvents.ResolveGuildStorageKey(player) is not null);
        if (use.TargetId == 0 || player.GuildStashObject != use.TargetId || !Allowed()) return;
        var at = player.GuildStashAt;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, Player.StashBlockerSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 guild stash ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        var area = player.Area;
        var instance = player.Instance;
        if (arrive > now) await AreaDelay(player, arrive - now);
        bool Current() => !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance)
            && PlayerActionCurrent(player, action) && player.GuildStashObject == use.TargetId
            && player.GuildStashAt == at
            && PlayerWalk.InWalkUpRange(stop, at, Player.StashBlockerSize);
        NpcDialogue request;
        lock (player.Npcs)
        {
            if (!Current()) return;
            request = new(player, player.TalkingTo, player.NpcDialogueRevision, action);
            player.StashOpen = false;
            player.TradeStashOpen = false;
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        long closeGen = await CloseBenchStateOnSendGate(player);
        if (!Current() || !Allowed()) return;
        if (await CloseNpcForOtherPanel(player, "0x0084 close NPC dialogue before opening guild stash",
            action, request) is not { } closed) return;
        await RefreshBenchBalance(player, clear: true,
            still: () => closed.Current() && Current() && NoBenchOpenSince(player, closeGen));
        if (!Allowed()) return;
        lock (player.Npcs)
        {
            if (!closed.Current() || !Current() || HasActiveNpcPanel(player)) return;
            player.GuildStashOpen = false;
        }
        var guild = GuildStashOf(player);
        var tabs = guild.Records(null, SnapshotTabsSent(player, guild), ItemsFor(player));
        await Send(player, InstanceStash.TabList(tabs, InstanceStash.Guild),
            $"0x0136 guild stash tab list: {tabs.Count} tab(s)",
            still: () => closed.TryOpenPanel(Current));
        await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenGuildStashUi, use.TargetId,
            InstanceStash.NoAffinity),
            "0x007b open the guild stash",
            still: () => closed.TryOpenPanel(Current, () => player.GuildStashOpen = true));
    }

    // IsCraftingBench also marks lockers and map devices. Match the station families in HideoutDoodads.
    internal static string? HideoutStationSkin(string? type)
    {
        if (type is null) return null;
        if (type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.Ordinal))
            return type.Contains("Guild", StringComparison.Ordinal) ? "guild-stash" : "stash";
        if (type.StartsWith("Metadata/MiscellaneousObjects/Waypoints/", StringComparison.Ordinal)) return "waypoint";
        if (type == "Metadata/MiscellaneousObjects/Harvest/Mtx/TreeHorticraftingStation") return "harvest";
        const string bench = HideoutCatalog.CraftingBenchType;
        const string mektul = "Metadata/Terrain/HideoutDecorations/Microtransactions/MektulSalvageBench/";
        return type.Length > bench.Length && type.StartsWith(bench, StringComparison.Ordinal)
            || type.StartsWith(mektul, StringComparison.Ordinal) ? "bench" : null;
    }

    internal static bool SelectBenchSkin(Player player, uint id)
    {
        lock (player.HideoutDoodads)
        {
            if (!player.HideoutDoodads.TryGetValue(id, out var d) || HideoutStationSkin(d.Type) != "bench")
                return false;
            (player.CraftingBenchObject, player.CraftingBenchAt) = (id, (d.X, d.Y));
            return true;
        }
    }

    internal static async Task SpawnHideoutBench(Player player)
    {
        if (!LeagueFor(player).Rules.CraftingBench || HideoutFurniture(player)?.Bench is not { } bench
            || HideoutCatalog.TypeOf(bench.Type!) is not { } definition
            || !HideoutObject.CanSerialize(definition.Components)) return;
        uint id = player.TakeObjectId();
        var obj = new HideoutObject(bench.X, bench.Y, bench.Rotation, definition.Components,
            new HideoutDoodad(bench.Hash, (byte)bench.Variation), [.. definition.SharedStates.Select(_ => 0)],
            bench.Model)
            { SharedTimers = HideoutCatalog.SharedTimers(bench.Type!), Mirrored = bench.Mirrored };
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(bench.Type!), obj.Blob()),
            $"0x02bb create crafting bench 0x{id:x} at ({bench.X}, {bench.Y})", wake: true, awaitBirth: false)) return;
        (player.CraftingBenchObject, player.CraftingBenchAt) = (id, (bench.X, bench.Y));
        SetAreaBench(player, id, (bench.X, bench.Y));
        await RegisterStationaryCollision(player, id, bench.Type!, bench.X, bench.Y, bench.Rotation,
            "bench", bench.Model, mirrored: bench.Mirrored);
    }
}
