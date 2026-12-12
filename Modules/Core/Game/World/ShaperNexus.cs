using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// The Shaper's Realm Nexus (MapWorldsShapersRealm, mapatlas_shaper.dgr): the hub's four corner portals (teleport1-4)
/// lead to four boss arenas, each drawn by the generator from the realm's "BossArenas" FileGroup (16 themes, one per
/// arena). Each arena's boss.arm names its boss with a "mapboss-&lt;variety&gt;" point (the *Shaper map bosses);
/// the server's packs leave that point unused (MonsterPacks.BossPoint), so the bosses are placed here.
/// A boss arena's way back to the hub (teleport5-8) stands once its boss is dead, the hub's portal to the Shaper
/// (teleport9, ShaperBossPortal) once all four are, and each death plays the Shaper's warning (NPCTextAudio 1177-1180,
/// in kill order). Merveil comes back as Merveil, the Returned.
/// </summary>
internal static class ShaperNexus
{
    internal const string Area = "MapWorldsShapersRealm";
    internal const string AtlasArea = "MapAtlasShapersRealm";
    const string StateKey = "ShaperNexus.arenas";
    const string ShaperVariety = "Metadata/Monsters/AtlasBosses/TheShaperBoss";
    const ushort ShaperNpc = 181;
    const int FirstKillLine = 1177;        // ShaperMiniboss1Killed … ShaperMiniboss4Killed (1180)
    const int CentralPortal = 9;           // hub.arm's teleport9-Portal: ShaperBossPortal to the arena's telepad9
    const double FormSeconds = 2.5;        // the second form cannot be hurt while it takes shape
    const double FormDelay = 2.0;          // the first form's death plays out before the second appears
    const string ReturnPortalArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/shaper_portal/rig.ao";

    // The boss of each arena theme (BossArenas/<theme>/Rooms/boss.arm "mapboss-" points; Weaver's arena has a spawner).
    static readonly Dictionary<string, string> ThemeBoss = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AxisGeneral"] = "Metadata/Monsters/Axis/MapAxisGeneralBoss2Shaper",
        ["BeastPiety"] = "Metadata/Monsters/Axis/PietyBeastMapBossShaper",
        ["Belly"] = "Metadata/Monsters/Malachai/MalachaiMapBoss2Shaper",
        ["Daresso"] = "Metadata/Monsters/Daresso/DaressoMapBossShaper",
        ["Dungeon"] = "Metadata/Monsters/IncaShadowBoss/MapBossIncaShadowShaper",
        ["ElegantHouse"] = "Metadata/Monsters/Labyrinth/GoddessOfJusticeMapBossShaper",
        ["Forest"] = "Metadata/Monsters/Talisman/TalismanWolfKingMapBossShaper",
        ["Kaom"] = "Metadata/Monsters/Kaom/KaomMapBossShaper",
        ["LunarisPiety"] = "Metadata/Monsters/Axis/MapPietyBossShaper",
        ["Merveil"] = "Metadata/Monsters/seawitchillusion/MapBossMerveilShaper",
        ["Pits"] = "Metadata/Monsters/Viking/VikingMapBoss2Shaper",
        ["Prison"] = "Metadata/Monsters/Brute/MapBossBruteShaper",
        ["Sceptre"] = "Metadata/Monsters/Pope/PopeMapBoss2Shaper",
        ["SeaWitchFire"] = "Metadata/Monsters/Seawitch/MapSeaWitchBossFirestormShaper",
        ["SeaWitchSpark"] = "Metadata/Monsters/Seawitch/MapSeaWitchBossSparkShaper",
        ["Weaver"] = "Metadata/Monsters/Spiders/MapSpiderBossWeaverShaper",
    };

    // Arenas whose boss is held off: God's Chosen / The Hallowed Husk (Sceptre) phases wrong and never dies,
    // so its exit and the Shaper portal never open. The arena still generates; it gets a boss of an arena not in this realm.
    static readonly HashSet<string> HeldThemes = new(StringComparer.OrdinalIgnoreCase) { "Sceptre" };

    static readonly Dictionary<string, string> NextForm = new(StringComparer.Ordinal)
    {
        ["Metadata/Monsters/seawitchillusion/MapBossMerveilShaper"] = "Metadata/Monsters/Seawitch/MapBossMerveil2Shaper",
        ["Metadata/Monsters/Pope/PopeMapBoss2Shaper"] = "Metadata/Monsters/Dominusdemon/DominusDemonMapBossShaper",
    };

    sealed class Arena
    {
        public string Theme = "";
        public string Variety = "";
        public (int X, int Y) Spot, Last;
        public int Exit;                    // the arena's way back to the hub (teleport5-8), 0 when not found
        public uint BossId;
        public bool Cleared;
        public (int X, int Y)? ExitTo;      // where the arena's way back lands (the hub's telepad)
        public uint ReturnFx;               // live: a portal back opens where the boss died
        public (int X, int Y) ReturnAt;
        public double FormAt;
    }

    sealed class Plan
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built, Failed;
        public Arena[] Arenas = [];
        public bool Refresh;
        public byte Level;
    }

    static readonly RuleTable<InstanceState, Plan> Plans = new();

    // The instance keeps its monsters and shared effects across a rules reload. Keep their ids, the Sceptre
    // replacement and any pending form change with them. Only encounter changes write a snapshot.
    static readonly JsonSerializerOptions Snapshot = new() { IncludeFields = true };

    static void Save(InstanceState instance, Plan plan) =>
        instance.ContentState[StateKey] = JsonSerializer.Serialize(plan.Arenas, Snapshot);

    static Plan PlanOf(Player player)
    {
        var plan = Plans.GetOrCreateValue(player.Instance);
        lock (plan) if (!plan.Built) Build(player, plan);
        return plan;
    }

    /// <summary>The four boss arenas of the instance's layout, their bosses, spots and exits (no spawning).</summary>
    static void Build(Player player, Plan plan)
    {
        if (player.Instance.ContentState.TryGetValue(StateKey, out var json)
            && JsonSerializer.Deserialize<Arena[]>(json, Snapshot) is { Length: 4 } saved)
        {
            plan.Arenas = saved;
            plan.Built = plan.Refresh = true;
            return;
        }
        if (player.Layout.Level is not { } level) return;     // not generated yet: planned on a later call
        plan.Built = true;
        var rooms = level.Records.SelectMany(r => r.Rooms)
            .Where(r => r.Room.Path.Contains("/MapAtlasShaper/BossArenas/", StringComparison.Ordinal)
                && r.Room.Path.EndsWith("/boss.arm", StringComparison.Ordinal)).ToArray();
        List<Arena> arenas = [];
        foreach (var r in rooms)
        {
            string path = r.Room.Path;
            int at = path.IndexOf("/BossArenas/", StringComparison.Ordinal) + 12;
            string theme = path[at..path.IndexOf('/', at)];
            var marker = r.Room.Points.FirstOrDefault(p => p.Name.StartsWith("mapboss-", StringComparison.Ordinal));
            string? variety = marker is not null ? marker.Name[8..] : ThemeBoss.GetValueOrDefault(theme);
            if (variety is null) { Console.WriteLine($"[gateway] [Shaper Nexus] arena {theme}: no boss known"); continue; }
            var point = marker ?? r.Room.Points.FirstOrDefault(p => p.Name == "boss");
            (int X, int Y) spot = (r.X * 23 + r.Width * 23 / 2, r.Y * 23 + r.Height * 23 / 2);
            if (point is not null)
            {
                var (x, y) = Orientation.Map(r.Orientation, (int)point.X, (int)point.Y, r.Room.Width * 23, r.Room.Height * 23);
                spot = (r.X * 23 + x, r.Y * 23 + y);
            }
            int x0 = r.X * 23, y0 = r.Y * 23, x1 = (r.X + r.Width) * 23, y1 = (r.Y + r.Height) * 23;
            var exitT = player.Layout.AreaTransitions
                .Where(t => t.Transition.TeleportNumber is >= 5 and <= 8
                    && t.Transition.GridX >= x0 && t.Transition.GridX < x1 && t.Transition.GridY >= y0 && t.Transition.GridY < y1)
                .Select(t => t.Transition).FirstOrDefault();
            int exit = exitT?.TeleportNumber ?? 0;
            arenas.Add(new() { Theme = theme, Variety = variety, Spot = spot, Last = spot, Exit = exit, ExitTo = exitT?.TeleportTo });
            Console.WriteLine($"[gateway] [Shaper Nexus] arena {theme}: {variety.Split('/')[^1]} at {spot}"
                + $" ({(point is null ? "room centre" : point.Name.Split('/')[0])}), exit teleport{exit}");
        }
        foreach (var arena in arenas.Where(a => HeldThemes.Contains(a.Theme)))
        {
            var used = arenas.Select(a => a.Variety).ToHashSet(StringComparer.Ordinal);
            var pool = ThemeBoss.Where(t => !HeldThemes.Contains(t.Key) && !used.Contains(t.Value)).Select(t => t.Value).ToArray();
            if (pool.Length == 0) continue;
            string held = arena.Variety;
            arena.Variety = pool[Random.Shared.Next(pool.Length)];
            Console.WriteLine($"[gateway] [Shaper Nexus] arena {arena.Theme}: {held.Split('/')[^1]} held off, {arena.Variety.Split('/')[^1]} instead");
        }
        plan.Arenas = [.. arenas.OrderBy(a => a.Exit)];
        plan.Failed = plan.Arenas.Length != 4 || !plan.Arenas.Select(a => a.Exit).SequenceEqual([5, 6, 7, 8])
            || plan.Arenas.Any(a => a.ExitTo is null);
        if (!plan.Failed)
        {
            plan.Refresh = true;
            Save(player.Instance, plan);
        }
        else
            Console.WriteLine($"[gateway] [Shaper Nexus] incomplete layout, leaving exits open ({rooms.Length} rooms)");
    }

    /// <summary>Hides an arena's way back until its boss is dead, and the hub's portal to the Shaper until all four are.
    /// Null outside the realm, for other exits, or when the arenas could not be planned (nothing is locked then).</summary>
    internal static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (player.Layout.Id is not (Area or AtlasArea) || transition.TeleportNumber is not int n || n is < 5 or > CentralPortal) return null;
        var plan = PlanOf(player);
        if (plan.Failed || !plan.Built) return null;
        lock (plan)
        {
            if (n == CentralPortal) return plan.Arenas.All(a => a.Cleared);
            return plan.Arenas[n - 5].Cleared;
        }
    }

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.PlayerLife == 0 || player.Paused
            || player.Closed || player.LeavingArea || InGracePeriod(player)) return;
        var plan = PlanOf(player);
        if (!plan.Built || plan.Failed || !plan.Gate.Wait(0)) return;
        var instance = player.Instance;
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance);
        try
        {
            var visit = Visits.GetOrCreateValue(player);
            foreach (var arena in plan.Arenas)
            {
                if (!Current()) return;
                if (arena.Cleared)
                {
                    if (arena.ReturnFx != 0) ReturnTick(player, arena, visit);
                    continue;
                }
                if (arena.BossId == 0)
                {
                    await Spawn(player, plan, arena, arena.Variety, arena.Spot, Current);
                    continue;
                }
                // AreaTick already owns this frame. Read the final walk position even on the death tick.
                if (player.Area.Monsters.TryGetValue(arena.BossId, out var boss))
                {
                    arena.Last = boss.Walk.Position(AreaTime(player));
                    if (!boss.Dead && boss.Life > 0) continue;
                }
                else if (player.Area.DormantMonsters.ContainsKey(arena.BossId)) continue;
                if (NextForm.TryGetValue(arena.Variety, out var next))
                {
                    double now = AreaTime(player);
                    if (arena.FormAt == 0)
                    {
                        arena.FormAt = now + FormDelay;
                        Save(instance, plan);
                    }
                    else if (now >= arena.FormAt)
                        await Spawn(player, plan, arena, next, arena.Last, Current);
                    continue;
                }
                await Clear(player, plan, arena, killed: true);
            }
            if (plan.Refresh && Current())
            {
                foreach (var arena in plan.Arenas)
                    if (arena.ReturnFx != 0 && !player.Area.Objects.Has(arena.ReturnFx)
                        && !await OpenReturnPortal(player, arena, Current)) return;
                foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
                {
                    if (!Current()) return;
                    await UpdateShownTransitions(peer, "Shaper Nexus");
                    Visits.GetOrCreateValue(peer).Synced = true;
                }
                if (Current()) plan.Refresh = false;
            }
            // A gate can open between a visitor's initial transition list and their first area frame.
            if (!visit.Synced && Current())
            {
                await UpdateShownTransitions(player, "Shaper Nexus entry");
                visit.Synced = true;
            }
        }
        finally { plan.Gate.Release(); }
    }

    static async Task Spawn(Player player, Plan plan, Arena arena, string varietyId, (int X, int Y) at, Func<bool> current)
    {
        if (Game.Monsters.Find(varietyId) is not { Supported: true } variety || variety.Id != varietyId)
        {
            Console.WriteLine($"[gateway] [Shaper Nexus] {varietyId} is not a supported monster");
            await Clear(player, plan, arena, killed: false);
            return;
        }
        if (plan.Level == 0)
        {
            plan.Level = player.Area.Monsters.Values.FirstOrDefault(m => m.Variety?.Id == ShaperVariety)?.Level
                ?? (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } run
                    ? run.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        }
        var spot = CampaignBossHelpers.WalkableNear(player, at);
        // Commit at admission, before any awaited output. A departed runner must leave an unadmitted spawn
        // pending for the next player, never count it as a kill.
        await SpawnEncounterMonster(player, variety, plan.Level, MonsterRarity.Unique, spot.X, spot.Y,
            MonsterModSet.None, current, id =>
            {
                bool second = arena.FormAt != 0;
                arena.FormAt = 0;
                arena.Variety = varietyId;
                arena.BossId = id;
                Save(player.Instance, plan);
                if (second) BossForms.BeginIntro(player, id, player.Area.Monsters[id], FormSeconds);
            });
    }

    sealed class Visit
    {
        public readonly HashSet<uint> Outside = [];
        public bool Busy, Synced;
    }
    static readonly Store<Player, Visit> Visits = new();

    // AreaTick runs for each player. One player's fade must not transport or block another party member.
    static void ReturnTick(Player player, Arena arena, Visit state)
    {
        if (arena.ExitTo is not { } to) return;
        var p = player.Walk.Position(AreaTime(player));
        double dx = p.X - arena.ReturnAt.X, dy = p.Y - arena.ReturnAt.Y;
        // The portal may open under a melee player. Require walking in, including after a cancelled fade.
        if (dx * dx + dy * dy > 5 * 5) { state.Outside.Add(arena.ReturnFx); return; }
        if (state.Busy || !state.Outside.Remove(arena.ReturnFx)) return;
        state.Busy = true;
        var instance = player.Instance;
        int action = player.ActionCount, epoch = player.ProjectileEpoch;
        bool Current() => CurrentGameWork && player.ProjectileActive(epoch) && PlayerActionCurrent(player, action)
            && ReferenceEquals(player.Instance, instance) && !InGracePeriod(player);
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                if (Current()) await FadeTeleportPlayer(player, player.Layout.Near(to), "Shaper Nexus return portal", Current);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            finally { state.Busy = false; }
        });
    }

    // A single shared, awake create. Area.Objects replays it on entry, including after a rules reload.
    static Task<bool> OpenReturnPortal(Player player, Arena arena, Func<bool> current)
    {
        var obj = new EffectObject(arena.ReturnAt.X, arena.ReturnAt.Y, ReturnPortalArt);
        return SendWorldCreate(player, arena.ReturnFx,
            () => InstanceEntities.CreateObject(arena.ReturnFx, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()),
            $"[Shaper Nexus] {arena.Theme} return portal 0x{arena.ReturnFx:x}", still: current, wake: true, awaitBirth: false);
    }

    static async Task Clear(Player player, Plan plan, Arena arena, bool killed)
    {
        if (!killed) arena.BossId = 0;
        lock (plan) arena.Cleared = true;
        if (killed && arena.ExitTo is not null)
        {
            arena.ReturnAt = CampaignBossHelpers.WalkableNear(player, arena.Last);
            arena.ReturnFx = player.TakeObjectId();
        }
        plan.Refresh = true;
        Save(player.Instance, plan);
        if (!killed) return;
        int kill = plan.Arenas.Count(a => a.Cleared && a.BossId != 0);
        int line = FirstKillLine + kill - 1;
        Console.WriteLine($"[gateway] [Shaper Nexus] {arena.Theme} boss is dead: {kill}/4, exit teleport{arena.Exit} opens");
        foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
        {
            if (!CurrentGameWork) return;
            try { await Send(peer, InstanceNpcs.TextAudio(0, ShaperNpc, (ushort)line), $"[Shaper Nexus] NPCTextAudio {line}"); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
        }
    }
}
