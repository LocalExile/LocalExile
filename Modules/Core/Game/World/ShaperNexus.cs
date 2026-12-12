using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// The Shaper's Realm Nexus (MapWorldsShapersRealm, mapatlas_shaper.dgr): the hub's four corner portals (teleport1-4)
/// lead to four boss arenas, each drawn by the generator from the realm's "BossArenas" FileGroup (16 themes, one per
/// arena). Each arena's boss.arm names its boss with a "mapboss-&lt;variety&gt;" point (the *Shaper map bosses);
/// the server's packs leave that point unused (MonsterPacks.BossPoint), so the bosses are placed here.
/// A boss arena's way back to the hub (teleport5-8) stands once its boss is dead, the hub's portal to the Shaper
/// (teleport9, ShaperBossPortal) once all four are, and each death plays the Shaper's warning (NPCTextAudio 1177-1180,
/// in kill order). Merveil and the Pope come back in their second form (Merveil, the Returned; The Hallowed Husk).
/// </summary>
internal static class ShaperNexus
{
    internal const string Area = "MapWorldsShapersRealm";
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
        public bool Spawned, Cleared;
        public (int X, int Y)? ExitTo;      // where the arena's way back lands (the hub's telepad)
        public uint ReturnFx;               // live: a portal back opens where the boss died
        public (int X, int Y) ReturnAt;
        public double FormAt, ReturnBusyUntil;
    }

    sealed class Plan
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built, Failed;
        public Arena[] Arenas = [];
        public int Kills;
    }

    static readonly RuleTable<InstanceState, Plan> Plans = new();

    static Plan PlanOf(Player player)
    {
        var plan = Plans.GetOrCreateValue(player.Instance);
        lock (plan) if (!plan.Built) Build(player, plan);
        return plan;
    }

    /// <summary>The four boss arenas of the instance's layout, their bosses, spots and exits (no spawning).</summary>
    static void Build(Player player, Plan plan)
    {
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
        plan.Failed = plan.Arenas.Length == 0;
        if (plan.Arenas.Length != 4)
            Console.WriteLine($"[gateway] [Shaper Nexus] {plan.Arenas.Length} boss arenas found ({rooms.Length} rooms)");
    }

    /// <summary>Hides an arena's way back until its boss is dead, and the hub's portal to the Shaper until all four are.
    /// Null outside the realm, for other exits, or when the arenas could not be planned (nothing is locked then).</summary>
    internal static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (player.Layout.Id != Area || transition.TeleportNumber is not int n || n is < 5 or > CentralPortal) return null;
        var plan = PlanOf(player);
        if (plan.Failed || !plan.Built) return null;
        lock (plan)
        {
            if (n == CentralPortal) return plan.Arenas.All(a => a.Cleared);
            return plan.Arenas.FirstOrDefault(a => a.Exit == n) is { } arena ? arena.Cleared : null;
        }
    }

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.PlayerLife == 0 || player.Paused
            || InGracePeriod(player)) return;
        var plan = PlanOf(player);
        if (!plan.Built || plan.Failed || !plan.Gate.Wait(0)) return;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        try
        {
            byte level = (byte)Math.Clamp(ServerLevels.AreaLevel(Area), 1, 100);
            using (ProjectileMutation(player))
                if (player.Area.Monsters.Values.FirstOrDefault(m => m.Variety?.Id == ShaperVariety) is { } shaper) level = shaper.Level;
            bool placed = false;
            foreach (var arena in plan.Arenas)
            {
                if (!Current()) return;
                if (arena.Cleared) { if (arena.ReturnFx != 0) ReturnTick(player, arena); continue; }
                if (!arena.Spawned)
                {
                    arena.Spawned = placed = true;
                    arena.BossId = await Spawn(player, arena.Variety, level, arena.Spot, Current);
                    if (arena.BossId == 0) await Clear(player, plan, arena, "could not be placed");
                    continue;
                }
                if (arena.Cleared) continue;
                bool alive;
                using (ProjectileMutation(player))
                {
                    alive = player.Area.Monsters.TryGetValue(arena.BossId, out var m) && !m.Dead && m.Life > 0;
                    if (alive) { var p = m!.Walk.Position(AreaTime(player)); arena.Last = ((int)p.X, (int)p.Y); }
                }
                if (alive) continue;
                if (NextForm.TryGetValue(arena.Variety, out var next))
                {
                    double t = AreaTime(player);
                    if (arena.FormAt == 0) { arena.FormAt = t + FormDelay; continue; }
                    if (t < arena.FormAt) continue;
                    arena.FormAt = 0;
                    arena.Variety = next;
                    arena.BossId = await Spawn(player, next, level, arena.Last, Current);
                    if (arena.BossId != 0)
                    {
                        using (ProjectileMutation(player))
                            if (player.Area.Monsters.TryGetValue(arena.BossId, out var formed))
                                BossForms.BeginIntro(player, arena.BossId, formed, FormSeconds);
                        continue;
                    }
                }
                await Clear(player, plan, arena, "is dead");
            }
            // The exits closed while the arenas' bosses live (in case they were sent before the layout was planned).
            if (placed)
                foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
                    await UpdateShownTransitions(peer, "Shaper Nexus: bosses placed");
        }
        finally { plan.Gate.Release(); }
    }

    static async Task<uint> Spawn(Player player, string varietyId, byte level, (int X, int Y) at, Func<bool> current)
    {
        if (Game.Monsters.Find(varietyId) is not { Supported: true } variety || variety.Id != varietyId)
        {
            Console.WriteLine($"[gateway] [Shaper Nexus] {varietyId} is not a supported monster");
            return 0;
        }
        var spot = player.Layout.Near(at);
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, spot.X, spot.Y, log: true,
            placement: Game.MonsterPlacement.Established, ownedCurrent: current);
        Console.WriteLine($"[gateway] [Shaper Nexus] {variety.Name} ({varietyId.Split('/')[^1]}) placed at ({spot.X}, {spot.Y}) level {level}: 0x{id:x}");
        return id;
    }

    /// <summary>Walking into an arena's return portal fades the player back to the hub.</summary>
    static void ReturnTick(Player player, Arena arena)
    {
        if (arena.ExitTo is not { } to) return;
        double now = AreaTime(player);
        if (now < arena.ReturnBusyUntil) return;
        foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
        {
            var p = peer.Walk.Position(now);
            double dx = p.X - arena.ReturnAt.X, dy = p.Y - arena.ReturnAt.Y;
            if (dx * dx + dy * dy > 5 * 5) continue;
            arena.ReturnBusyUntil = now + 2;
            var dest = peer.Layout.Near(to);
            Console.WriteLine($"[gateway] [Shaper Nexus] {arena.Theme} return portal: back to the hub at {dest}");
            _ = AreaFrames.Start(async () =>
            {
                try { await FadeTeleportPlayer(peer, dest, "Shaper Nexus return portal"); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
    }

    static async Task OpenReturnPortal(Player player, Arena arena)
    {
        if (arena.ExitTo is null) return;
        var at = player.Layout.Near(arena.Last);
        uint fx = player.NextObjectId++;
        var obj = new EffectObject(at.X, at.Y, ReturnPortalArt);
        var create = InstanceEntities.CreateObject(fx, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob());
        foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
        {
            await Send(peer, [.. create], $"[Shaper Nexus] {arena.Theme} return portal 0x{fx:x}");
            await Send(peer, InstanceProtocol.EnterWakeZone(fx), $"[Shaper Nexus] {arena.Theme} return portal wake");
        }
        arena.ReturnAt = at;
        arena.ReturnFx = fx;
        Console.WriteLine($"[gateway] [Shaper Nexus] {arena.Theme} return portal at {at} to {arena.ExitTo}");
    }

    static async Task Clear(Player player, Plan plan, Arena arena, string why)
    {
        int kill;
        lock (plan) { arena.Cleared = true; kill = ++plan.Kills; }
        Console.WriteLine($"[gateway] [Shaper Nexus] {arena.Theme} boss {why}: {kill}/{plan.Arenas.Length}, exit teleport{arena.Exit} opens"
            + (kill == plan.Arenas.Length ? ", the portal to the Shaper opens" : ""));
        int line = FirstKillLine + Math.Min(kill, 4) - 1;
        foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
        {
            await Send(peer, InstanceNpcs.TextAudio(0, ShaperNpc, (ushort)line), $"[Shaper Nexus] NPCTextAudio {line}");
            await UpdateShownTransitions(peer, $"Shaper Nexus: {arena.Theme} boss {why}");
        }
        if (why == "is dead") await OpenReturnPortal(player, arena);
    }
}
