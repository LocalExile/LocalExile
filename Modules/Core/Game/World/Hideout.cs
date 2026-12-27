using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

public static partial class Game
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, SemaphoreSlim> BenchBalanceGates = new();

    public static Task RefreshBenchBalance(Player player, bool clear = false) =>
        RefreshBenchBalance(player, clear, still: null);

    public static async Task RefreshBenchBalance(Player player, bool clear, Func<bool>? still)
    {
        clear |= !LeagueFor(player).Rules.CraftingBench;
        if (still is not null && !still()) return;
        var gate = BenchBalanceGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (still is not null && !still()) return;
            if (clear && (!player.BenchBalanceSent || player.BenchBalanceItems.Count == 0)) return;
            IReadOnlyList<InventoryItem> snapshot = clear ? [] : Saves.Atomically(() => BenchBalance.Snapshot(PersonalStashOf(player), Items, Bench));
            byte[] packet;
            bool added = false;
            if (!player.BenchBalanceSent)
            {
                packet = InstanceInventories.AddInventory(InstanceBench.BalanceInventoryId, InstanceBench.BalanceSlot, 0, snapshot);
                player.BenchBalanceSent = true;
                added = true;
            }
            else
                packet = InstanceItems.InventoryChange(InstanceBench.BalanceInventoryId, ++player.BenchBalanceRevision,
                    [.. player.BenchBalanceItems.Select(i => i.Id)], snapshot);
            player.BenchBalanceItems = snapshot;
            await Send(player, packet, $"bench stash balance: {snapshot.Count} currency stack(s), {snapshot.Sum(i => (long)i.Item.StackSize)} units");
            if (added)
                await Send(player, InstanceInventories.InventoryPermissions(InstanceBench.BalanceInventoryId, notWritable: true, skipScans: false),
                    "0x00c2 bench stash balance read-only");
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
        if (arrive > now) await AreaDelay(player, arrive - now);
        bool Current() => PlayerActionCurrent(player, action) && player.GuildStashObject == use.TargetId
            && player.GuildStashAt == at
            && PlayerWalk.InWalkUpRange(stop, at, Player.StashBlockerSize);
        NpcDialogue request;
        lock (player.Npcs)
        {
            if (!Current()) return;
            request = new(player, player.TalkingTo, player.NpcDialogueRevision, action);
            player.StashOpen = false;
            player.TradeStashOpen = false;
            player.BenchOpen = false;
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        await RefreshBenchBalance(player, clear: true, still: Current);
        if (!Current() || !Allowed()) return;
        if (await CloseNpcForOtherPanel(player, "0x0084 close NPC dialogue before opening guild stash",
            action, request) is not { } closed) return;
        if (!Allowed()) return;
        lock (player.Npcs)
        {
            if (!closed.Current() || !Current() || HasActiveNpcPanel(player)) return;
            player.GuildStashOpen = true;
        }
        bool Open()
        {
            lock (player.Npcs) return closed.Current() && Current() && player.GuildStashOpen && !HasActiveNpcPanel(player);
        }
        var guild = GuildStashOf(player);
        var tabs = guild.Records(null, SnapshotTabsSent(player, guild), ItemsFor(player));
        await Send(player, InstanceStash.TabList(tabs, InstanceStash.Guild), $"0x0136 guild stash tab list: {tabs.Count} tab(s)", still: Open);
        await Send(player, InstanceWaypoints.OpenUi(InstanceStash.OpenGuildStashUi, use.TargetId,
            InstanceStash.NoAffinity),
            "0x007b open the guild stash", still: Open);
    }

    // IsCraftingBench also marks lockers and map devices. Match the station families in HideoutDoodads.
    internal static string? HideoutStationSkin(string? type)
    {
        if (type is null) return null;
        if (type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.Ordinal))
            return type.Contains("Guild", StringComparison.Ordinal) ? "guild-stash" : "stash";
        if (type.StartsWith("Metadata/MiscellaneousObjects/Waypoints/", StringComparison.Ordinal)) return "waypoint";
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
            player.BenchOpen = false;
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
            new HideoutDoodad(bench.Hash, (byte)bench.Variation), [.. definition.SharedStates.Select(_ => 0)])
            { SharedTimers = HideoutCatalog.SharedTimers(bench.Type!) };
        if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(bench.Type!), obj.Blob()),
            $"0x02bb create crafting bench 0x{id:x} at ({bench.X}, {bench.Y})", wake: true, awaitBirth: false)) return;
        (player.CraftingBenchObject, player.CraftingBenchAt) = (id, (bench.X, bench.Y));
        SetAreaBench(player, id, (bench.X, bench.Y));
        await RegisterStationaryCollision(player, id, bench.Type!, bench.X, bench.Y, bench.Rotation,
            "bench", bench.Model);
    }
}
