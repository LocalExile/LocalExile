using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using PlayerWalk = GameServer.Core.World.PlayerWalk;
using static Program;

namespace GameServer.Modules.CraftingBench;

/// <summary>The crafting bench in the hideout and clickable world recipe unlock plaques.</summary>
public sealed class BenchModule : IModule
{
    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        GameEvents.HideoutReady.Add(module.Manifest.Id, player =>
        {
            return global::Game.SpawnHideoutBench(player);
        });
        GameEvents.AreaGenerated.Add(module.Manifest.Id, player =>
        {
            return BenchFeature.SpawnTownBench(player);
        });
        GameEvents.PlayerEntered.Add(module.Manifest.Id, player =>
        {
            return BenchFeature.SpawnAreaRecipePlaques(player);
        });
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) =>
        {
            BenchFeature.ClearPlaques(player);
            return Task.CompletedTask;
        });
        GameEvents.ObjectUse.Add(module.Manifest.Id, async (player, use, at) =>
        {
            bool switchedBench = false;
            if (player.CraftingBenchObject != 0 && (use.TargetId == player.CraftingBenchObject
                || (switchedBench = global::Game.SelectBenchSkin(player, use.TargetId))))
            {
                if (switchedBench)
                {
                    int action = player.ActionCount;
                    var area = player.Area;
                    var instance = player.Instance;
                    long switchCloseGen = await global::Game.CloseBenchStateOnSendGate(player);
                    await RefreshBenchBalance(player, clear: true,
                        still: () => global::Game.NoBenchOpenSince(player, switchCloseGen));
                    if (player.Closed || player.LeavingArea || player.PlayerLife == 0
                        || !PlayerActionCurrent(player, action)
                        || !ReferenceEquals(player.Area, area) || !ReferenceEquals(player.Instance, instance)
                        || !global::Game.NoBenchOpenSince(player, switchCloseGen)
                        || player.CraftingBenchObject != use.TargetId)
                        return true;
                }
                await BenchFeature.OpenCraftingBench(player, use.TargetId, at);
                return true;
            }
            return await BenchFeature.UseRecipePlaque(player, use, at);
        });
        GameEvents.Packet(InstanceBench.MoveId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            bool fromExpanded = bytes.Length > 6 && (bytes[6] & 0x40) != 0;
            await BenchFeature.MoveToBench(player, InstanceBench.ReadMove(bytes), fromExpanded);
            return true;
        });
        GameEvents.Packet(InstanceBench.CraftId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await BenchFeature.CraftBench(player, InstanceBench.ReadCraft(bytes));
            return true;
        });
        GameEvents.Packet(InstanceBench.CloseId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            return await BenchFeature.CloseBench(player, InstanceBench.ReadClose(bytes));
        });
    }
}

static class BenchFeature
{
    static bool IsDisconnectError(Exception ex) =>
        ex is IOException or ObjectDisposedException or SocketException or OperationCanceledException;

    // A town's bench (TownBench): the room's own line places it, next to the stash. The hideout's comes from its decoration
    // (SpawnHideoutBench) and a hideout has no TownBench entry.
    internal static async Task SpawnTownBench(Player player)
    {
        if (!LeagueFor(player).Rules.CraftingBench || player.CurrentHideoutScene is not null) return;
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not null) return;
        if (TownBench.In(player.Layout) is not { } bench) return;
        byte[]? blob = TownBenchBlob(bench);
        if (blob is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} crafting bench: {bench.Type} has no serialisable components");
            return;
        }
        uint benchId = player.TakeObjectId();
        await global::Game.SendWorldCreate(player, benchId, InstanceEntities.CreateObject(benchId,
            InstanceEntities.ObjectTypeHash(bench.Type), blob),
            $"0x02bb create crafting bench 0x{benchId:x} at ({bench.X}, {bench.Y}) of {player.Layout.Id}");
        await global::Game.SendWorldRecord(player, benchId, InstanceProtocol.EnterWakeZone(benchId), $"0x01a9 crafting bench 0x{benchId:x} enters wake zone");
        player.CraftingBenchObject = benchId;
        player.CraftingBenchAt = (bench.X, bench.Y);
        global::Game.SetAreaBench(player, benchId, (bench.X, bench.Y));
        await RegisterStationaryCollision(player, benchId, bench.Type, bench.X, bench.Y, bench.Rotation, "bench", bench.Model);
    }

    static byte[]? TownBenchBlob(TownBench.Placement bench)
    {
        if (HideoutCatalog.TypeOf(bench.Type) is not { } definition) return null;
        var (townComponents, states) = definition;
        return HideoutObject.CanSerialize(townComponents)
            ? (new HideoutObject(bench.X, bench.Y, bench.Rotation, townComponents, States: [.. states.Select(_ => 0)], Model: bench.Model)
                { SharedTimers = HideoutCatalog.SharedTimers(bench.Type) }).Blob()
            : null;
    }

    // C→S 0x24: approach the bench before opening the ordinary crafting window (0x7b kind 0x33, bench type 0).
    internal static async Task OpenCraftingBench(Player player,
        uint use, double requestedAt)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (!LeagueFor(player).Rules.CraftingBench) return;
        if (player.CraftingBenchObject == 0 || player.CraftingBenchObject != use) return;
        if (!TryBeginObjectWalk(player, requestedAt, player.CraftingBenchAt.X, player.CraftingBenchAt.Y, player.StationaryInteractionSize(player.CraftingBenchObject), out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 crafting bench (0x{use:x}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        var area = player.Area;
        var instance = player.Instance;
        if (arrive > now) await AreaDelay(player, arrive - now);
        bool Current() => !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && player.Connection.Connected
            && LeagueFor(player).Rules.CraftingBench
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance)
            && PlayerActionCurrent(player, action) && player.CraftingBenchObject == use
            && PlayerWalk.InWalkUpRange(stop, player.CraftingBenchAt, player.StationaryInteractionSize(use));
        if (!Current()) return;
        if (await CloseNpcForOtherPanel(player, "0x0084 close NPC dialogue before opening crafting bench",
            action) is not { } closed) return;
        long myGen;
        lock (player.Npcs)
        {
            if (!closed.Current() || !Current() || HasActiveNpcPanel(player)) return;
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
            myGen = global::Game.BeginBenchOpen(player);
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
        }
        bool StillOpening() => closed.TryOpenPanel(
            () => Current() && global::Game.IsBenchStateGeneration(player, myGen));
        bool opened = false;
        try
        {
            if (!await global::Game.TryRefreshBenchBalance(player, clear: false, still: StillOpening))
            {
                if (global::Game.TryRollbackBenchOpen(player, myGen, out long skippedGen))
                    await RefreshBenchBalance(player, clear: true,
                        still: () => global::Game.NoBenchOpenSince(player, skippedGen));
                return;
            }
            await SendImmediate(player, InstanceWaypoints.OpenUi(InstanceWaypoints.CraftingBenchUi),
                "0x007b open the crafting bench window (type 0)",
                still: () =>
                {
                    opened = false;
                    if (!closed.TryOpenPanel(
                        () => global::Game.TryCommitBenchOpen(player, myGen, Current),
                        static () => { }))
                        return false;
                    opened = true;
                    return true;
                });
        }
        catch (Exception ex)
        {
            if (global::Game.TryRollbackBenchOpen(player, myGen, out long closeGen)
                && !IsDisconnectError(ex)
                && !player.Closed && !player.LeavingArea && player.Connection.Connected)
            {
                try
                {
                    await RefreshBenchBalance(player, clear: true,
                        still: () => global::Game.NoBenchOpenSince(player, closeGen));
                }
                catch (Exception clearEx) when (clearEx is not OutOfMemoryException) { }
            }
            throw;
        }
        if (!opened && global::Game.TryRollbackBenchOpen(player, myGen, out long rollbackGen))
            await RefreshBenchBalance(player, clear: true,
                still: () => global::Game.NoBenchOpenSince(player, rollbackGen));
    }

    internal static async Task<bool> CloseBench(Player player, (byte Flags, byte UiKind) request)
    {
        if (request.UiKind != InstanceWaypoints.CraftingBenchUi) return false;
        bool hadOpen = Volatile.Read(ref player.BenchOpen);
        await global::Game.CloseBenchAndClearBalance(player);
        if (hadOpen)
            Console.WriteLine(
                $"[gateway] {player.Connection.Remote} <= 0x02b1 crafting bench closed (flags 0x{request.Flags:x2})");
        return true;
    }

    internal static async Task MoveToBench(Player player, (uint ItemId, bool IntoBench) request, bool fromExpanded = false)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (!LeagueFor(player).Rules.CraftingBench || !Volatile.Read(ref player.BenchOpen)) return;
        var items = ItemsOf(player);
        if (ItemMoves.MoveToBench(items, request.ItemId, request.IntoBench, ShapeOf,
                fromExpanded, global::Game.ExpandedInventoryGranted(player)) is not { } move)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00e9 Ctrl + click item {request.ItemId} {(request.IntoBench ? "onto" : "off")} the crafting bench: refused (not there, slot taken or no room)");
            return;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(move.From),
            items.NextRevision(move.From), [request.ItemId], []), $"0x00e9 Ctrl + click: item {request.ItemId} leaves row {move.From}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(move.To),
            items.NextRevision(move.To), [], [move.Placed]), $"0x00e9 Ctrl + click: item {request.ItemId} into row {move.To} at ({move.Placed.X}, {move.Placed.Y})");
    }

    internal static async Task CraftBench(Player player, (int Recipe, bool Bound) request)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (!LeagueFor(player).Rules.CraftingBench || !Volatile.Read(ref player.BenchOpen)
            || player.CraftingBenchObject == 0) return;
        var area = player.Area;
        var instance = player.Instance;
        bool BenchStillOpen() => player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance)
            && Volatile.Read(ref player.BenchOpen) && player.CraftingBenchObject != 0;
        var recipe = Bench.Find(request.Recipe);
        if (recipe is { Unlocks.Count: > 0 } chosen)
        {
            bool unlocked;
            lock (player.Character.LeagueQuestFlags)
                unlocked = chosen.Unlocks.All(id => player.Character.LeagueQuestFlags.Contains(id));
            if (!unlocked)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x015d bench recipe {request.Recipe} ({chosen.Name}) refused: recipe not unlocked");
                await RefreshBenchBalance(player, clear: false, still: BenchStillOpen);
                await Send(player, InstanceChat.ChatLine("You have not unlocked this crafting recipe."), "bench craft locked");
                return;
            }
        }
        var items = ItemsOf(player);
        var stash = PersonalStashOf(player);
        Func<Item, Random, Item?>? chanceUnique = null;
        if (recipe is { Action: 7 })
        {
            var itemCatalog = ItemsFor(player);
            var uniqueCatalog = UniquesFor(player);
            var drops = DropsFor(player);
            OrbOfChanceUnique.PreparePools(itemCatalog, uniqueCatalog, drops);
            chanceUnique = (target, rng) => OrbOfChanceUnique.TryRollUnique(itemCatalog, uniqueCatalog, drops, target, rng);
        }
        var result = ItemMoves.CraftAtBench(items, stash, Bench, request.Recipe, AreaRng(player), chanceUnique);
        if (result is null)
        {
            var target = items.Items(PlayerInventories.CraftingBench).Select(i => i.Item).FirstOrDefault();
            string mods = target is null ? "" : string.Join(", ", target.Mods.Select(m => Items.Mods.ByHash(m.Hash)?.Id ?? $"0x{m.Hash:x4}"));
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x015d bench recipe {request.Recipe} ({Bench.Find(request.Recipe)?.Mod?.Id ?? Bench.Find(request.Recipe)?.Name}) refused on " +
                (target is null ? "no item" : $"{Items.ByHash(target.TypeHash)?.Id} {target.Rarity} ilvl {target.ItemLevel} [{mods}]"));
            await RefreshBenchBalance(player, clear: false, still: BenchStillOpen);
            await Send(player, InstanceChat.ChatLine("Craft refused: incompatible item or insufficient currency in inventory and stash."), "bench craft refused");
            return;
        }
        foreach (var payment in result.Payments)
        {
            if (payment.Inventory is { } paid)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    items.NextRevision(PlayerInventories.MainInventory), [.. paid.Removed, .. paid.Changed.Select(c => c.Id)], paid.Changed), "bench currency paid from inventory");
            await SendStashPayment(player, stash, payment.Stash);
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.CraftingBench),
            items.NextRevision(PlayerInventories.CraftingBench), [result.Changed.Id], [result.Changed]), $"bench recipe {request.Recipe}: crafted item {result.Changed.Id}");
        await RefreshBenchBalance(player, clear: false, still: BenchStillOpen);
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not null)
        {
            bool crafted;
            lock (player.Character.LeagueQuestFlags)
                crafted = player.Character.LeagueQuestFlags.Contains(Quests.League.CraftedItemAtBench);
            if (!crafted)
                await SetLeagueQuestFlags(player, [Quests.League.CraftedItemAtBench]);
        }
    }

    sealed class SpawnedPlaque
    {
        public required uint Id;
        public required int RecipeId;
        public required string ObjectType;
        public required int X;
        public required int Y;
        public required int Reach;
        public required int TransitionableIndex;
        public required int MinimapIconIndex;
        public bool Unlocked;
    }

    static readonly ConditionalWeakTable<Player, Dictionary<uint, SpawnedPlaque>> PlayerPlaques = new();

    internal static void ClearPlaques(Player player) => PlayerPlaques.Remove(player);

    const string CraftingUnlockPrefix = "Metadata/Terrain/Missions/CraftingUnlocks/";
    const string CraftRecipeUnlockMarker = "Metadata/MiscellaneousObjects/CraftRecipeUnlockMarker";

    internal static (int X, int Y, float Rotation) ResolvePlaquePlacement(
        AreaLayout layout, bool[]? reachable, bool isTown, int index, string objectType, int reach,
        IReadOnlyList<GameServer.Data.Terrain.Generation.PlacedTileObject> authored, HashSet<int> usedAuthored)
    {
        bool CanReachMarker(GameServer.Data.Terrain.Generation.PlacedTileObject m)
        {
            if (m.X < 0 || m.Y < 0 || m.X >= layout.GridW || m.Y >= layout.GridH) return false;
            if (layout.Level?.FeatureAreas is { Count: > 0 } features)
                foreach (var (x0, y0, x1, y1) in features)
                    if (m.X >= x0 && m.Y >= y0 && m.X < x1 && m.Y < y1) return false;
            if (layout.Walkable is not { } walk) return true;
            var approach = walk(m.X, m.Y) ? (m.X, m.Y) : layout.Near((m.X, m.Y));
            return PlayerWalk.InWalkUpRange(approach, (m.X, m.Y), reach);
        }

        int FindUnused(Func<GameServer.Data.Terrain.Generation.PlacedTileObject, bool> predicate)
        {
            for (int j = 0; j < authored.Count; j++)
                if (!usedAuthored.Contains(j) && predicate(authored[j]) && CanReachMarker(authored[j]))
                    return j;
            return -1;
        }

        int authoredIdx = FindUnused(m => string.Equals(m.Type, objectType, StringComparison.OrdinalIgnoreCase));
        if (authoredIdx < 0)
            authoredIdx = FindUnused(m => m.Type.StartsWith(CraftingUnlockPrefix, StringComparison.OrdinalIgnoreCase));
        if (authoredIdx < 0)
            authoredIdx = FindUnused(m => string.Equals(m.Type, CraftRecipeUnlockMarker, StringComparison.OrdinalIgnoreCase));

        if (authoredIdx >= 0)
        {
            usedAuthored.Add(authoredIdx);
            var placed = authored[authoredIdx];
            return (placed.X, placed.Y, placed.Rotation);
        }
        var fallback = PickPlaqueCell(layout, reachable, isTown, index);
        return (fallback.X, fallback.Y, 0f);
    }

    /// <summary>Spawns this area's clickable <c>RecipeUnlockObjects</c> plaque(s) for <paramref name="player"/> (view-scoped
    /// so each player sees their own unlocked vs glowing state). Clicking a locked plaque transitions it to state 2 and
    /// sets the recipe's league quest flag, which triggers the client's unlock banner.</summary>
    internal static async Task SpawnAreaRecipePlaques(Player player)
    {
        if (!LeagueFor(player).Rules.CraftingBench || player.Closed || player.LeavingArea) return;
        var objects = Bench.UnlockObjectsForArea(player.Layout.Id);
        if (objects.Count == 0) return;

        var layout = player.Layout;
        var map = PlayerPlaques.GetOrCreateValue(player);
        map.Clear();

        var authored = (layout.Level?.RoomObjects ?? [])
            .Where(o => o.Type.StartsWith(CraftingUnlockPrefix, StringComparison.OrdinalIgnoreCase)
                || string.Equals(o.Type, CraftRecipeUnlockMarker, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var usedAuthored = new HashSet<int>();
        bool[]? reachable = layout.Walkable is { } walk
            ? AreaPopulation.Reachable(layout.GridW, layout.GridH, walk, (layout.SpawnX, layout.SpawnY))
            : null;
        bool isTown = WaypointCatalog.Areas.IsTown(layout.Hash);

        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            for (int i = 0; i < objects.Count; i++)
            {
                var entry = objects[i];
                if (QuestObjectTypes.Find(entry.ObjectType) is not { } info
                    || !QuestObject.CanSerialize(info.Components))
                    continue;
                int trIndex = QuestObject.TransitionableIndex(info.Components);
                bool unlocked;
                lock (player.Character.LeagueQuestFlags)
                    unlocked = player.Character.LeagueQuestFlags.Contains(entry.RecipeId);
                int reach = Math.Max(3, info.Size);
                int minimapIconIndex = -1;
                for (int ci = 0; ci < info.Components.Count; ci++)
                    if (info.Components[ci] == "MinimapIcon") { minimapIconIndex = ci; break; }
                var (x, y, rotation) = ResolvePlaquePlacement(layout, reachable, isTown, i, entry.ObjectType, reach, authored, usedAuthored);

                uint id = player.TakeObjectId();
                var qobj = new QuestObject(x, y, info.Components, rotation,
                    Height: layout.GroundHeight(x, y),
                    TransitionState: unlocked ? (byte)2 : (byte)1)
                {
                    HideMinimapIcon = unlocked,
                };
                await global::Game.SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(entry.ObjectType), qobj.Blob()),
                    $"0x02bb crafting recipe plaque 0x{id:x} ({entry.ObjectType}, recipe {entry.RecipeId}, unlocked={unlocked}) at ({x}, {y})",
                    wake: true, awaitBirth: false);
                if (info.Blocking)
                    player.SetObjectBlocker(id, x, y, info.Size, info.ActorOrChest,
                        collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(entry.ObjectType));
                map[id] = new SpawnedPlaque
                {
                    Id = id,
                    RecipeId = entry.RecipeId,
                    ObjectType = entry.ObjectType,
                    X = x,
                    Y = y,
                    Reach = reach,
                    TransitionableIndex = trIndex,
                    MinimapIconIndex = minimapIconIndex,
                    Unlocked = unlocked,
                };
            }
        }
        finally
        {
            Program.ViewOf.Value = prevView;
        }
    }

    static (int X, int Y) PickPlaqueCell(AreaLayout layout, bool[]? reachable, bool isTown, int index)
    {
        bool IsReachable(int x, int y) =>
            x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH
            && layout.Walkable?.Invoke(x, y) != false
            && (reachable is null || reachable[y * layout.GridW + x]);

        // In combat areas, prefer a spot near the farthest exit transition (boss/end of zone); in towns, near spawn/waypoint.
        (int X, int Y) anchor = (layout.SpawnX, layout.SpawnY);
        if (!isTown && layout.AreaTransitions.Length > 0)
        {
            var farthest = layout.AreaTransitions
                .Select(t => (t.Transition.GridX, t.Transition.GridY))
                .OrderByDescending(p => double.Hypot(p.GridX - layout.SpawnX, p.GridY - layout.SpawnY))
                .First();
            if (double.Hypot(farthest.GridX - layout.SpawnX, farthest.GridY - layout.SpawnY) >= 20)
                anchor = farthest;
        }

        double baseAngle = index * 1.25;
        for (int radius = 8; radius <= 36; radius += 4)
            for (int step = 0; step < 12; step++)
            {
                double a = baseAngle + step * (Math.Tau / 12);
                int cx = (int)Math.Round(anchor.X + Math.Cos(a) * radius);
                int cy = (int)Math.Round(anchor.Y + Math.Sin(a) * radius);
                if (IsReachable(cx, cy)) return (cx, cy);
            }

        var near = layout.Near((layout.SpawnX + 6 + index * 4, layout.SpawnY + 6));
        return IsReachable(near.X, near.Y) ? near : (layout.SpawnX, layout.SpawnY);
    }

    static Task RejectRecipeAlreadyUnlocked(Player player, SpawnedPlaque plaque) =>
        Send(player, InstanceProtocol.GameMessage(
                InstanceProtocol.GameMessageSource.BackendError,
                InstanceProtocol.BackendErrorId.IncursionRecipeUnlockRejected),
            $"0x0018 crafting recipe {plaque.RecipeId} already unlocked");

    internal static async Task<bool> UseRecipePlaque(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!PlayerPlaques.TryGetValue(player, out var map) || !map.TryGetValue(use.TargetId, out var plaque))
            return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (plaque.Unlocked)
        {
            await RejectRecipeAlreadyUnlocked(player, plaque);
            return true;
        }

        if (!TryBeginObjectWalk(player, requestedAt, plaque.X, plaque.Y, plaque.Reach, out var walk))
            return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, plaque.X, plaque.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player reads recipe plaque 0x{plaque.Id:x} (recipe {plaque.RecipeId})",
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        try
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (plaque.X, plaque.Y), plaque.Reach))
                return true;
            if (HardcoreProgressBlocked(player)) return true;
            bool alreadyUnlocked;
            lock (plaque)
            {
                alreadyUnlocked = plaque.Unlocked;
                if (!alreadyUnlocked) plaque.Unlocked = true;
            }
            if (alreadyUnlocked)
            {
                await RejectRecipeAlreadyUnlocked(player, plaque);
                return true;
            }
            bool completed = false;
            try
            {
                await UnlockRecipes(player, [plaque.RecipeId]);
                if (plaque.MinimapIconIndex >= 0)
                    await SendWorldRecord(player, plaque.Id, InstanceEntities.HideMinimapIcon(plaque.Id, (byte)plaque.MinimapIconIndex),
                        $"0x02bc crafting recipe plaque 0x{plaque.Id:x} hide minimap icon");
                if (plaque.TransitionableIndex >= 0)
                    await SendWorldRecord(player, plaque.Id, InstanceEntities.TransitionableUpdate(plaque.Id, (byte)plaque.TransitionableIndex, 2),
                        $"0x02bc crafting recipe plaque 0x{plaque.Id:x} -> state 2");
                completed = true;
            }
            finally
            {
                if (!completed)
                {
                    bool persisted = false;
                    try { persisted = PersonalStashOf(player).LeagueQuestFlags.Contains(plaque.RecipeId); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Console.WriteLine($"[gateway] {player.Connection.Remote} crafting recipe plaque 0x{plaque.Id:x} rollback check failed: {ex.Message}");
                    }
                    if (!persisted)
                        lock (plaque) plaque.Unlocked = false;
                }
            }
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    internal static async Task<IReadOnlyList<int>> UnlockRecipes(Player player, IEnumerable<int> recipeIds)
    {
        if (HardcoreProgressBlocked(player)) return [];
        var stash = PersonalStashOf(player);
        var saved = stash.LeagueQuestFlags.ToHashSet();
        var fresh = recipeIds.Where(id => id > 0 && !saved.Contains(id)).Distinct().ToList();
        if (fresh.Count == 0) return [];
        await global::Game.SetLeagueQuestFlags(player, fresh);
        return fresh;
    }
}
