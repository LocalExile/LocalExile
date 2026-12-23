using System.Runtime.CompilerServices;
using GameServer.Data.Terrain.Generation;

static partial class QuestobjectsRules
{
    const string HelenaClaimNpc = "Metadata/NPC/Missions/HelenaClaim";
    const string TemplarLabArea = "2_11_lab";
    const string ShapersRealmArea = "MapWorldsShapersRealm";

    sealed class HideoutClaimState
    {
        public required HideoutCatalog.ClaimInfo Claim { get; init; }
        public required (int X0, int Y0, int X1, int Y1) Bounds { get; init; }
        public bool Entered;
        public bool Cleared;
    }

    static readonly ConditionalWeakTable<GameArea, HideoutClaimState> ClaimStates = new();

    static DoodadRecord? FindHideoutClaimRecord(ServerLevels.Level? level)
    {
        if (level?.Records is not { Count: > 1 } records) return null;
        for (int i = 1; i < records.Count; i++)
        {
            var rec = records[i];
            if (rec.FeatureWorldArea >= 0) continue;
            if (string.Equals(rec.SubAreaTag, "hideout", StringComparison.OrdinalIgnoreCase))
                return rec;
        }
        for (int i = 1; i < records.Count; i++)
        {
            var rec = records[i];
            if (rec.FeatureWorldArea >= 0) continue;
            if (rec.Rooms.Any(r => r.Room.Path.Contains("/Hideouts/", StringComparison.OrdinalIgnoreCase)
                || r.Room.Path.Contains("hideout", StringComparison.OrdinalIgnoreCase)))
                return rec;
        }
        return null;
    }

    static bool InsideBounds((int X, int Y) pos, (int X0, int Y0, int X1, int Y1) b) =>
        pos.X >= b.X0 && pos.X <= b.X1 && pos.Y >= b.Y0 && pos.Y <= b.Y1;

    static int LivingHostilesInBounds(Player player, (int X0, int Y0, int X1, int Y1) bounds)
    {
        double now = AreaTime(player);
        int count = 0;
        foreach (var monster in player.Area.Monsters.Values)
        {
            if (monster.Life == 0 || monster.Dead || !monster.Hostile) continue;
            var pos = monster.Walk.Position(now);
            if (InsideBounds(pos, bounds)) count++;
        }
        // The instance's monsters that are placed but not created yet (far from every player, InstanceWorld.HeldBackMonsters):
        // they are the area's, alive and hostile, standing where they rise. Counting only the created ones cleared a claim
        // whose whole population was still held back (QuestEngine.QuestChestReady counts both).
        foreach (var held in HeldBackLocked(player))
            if (held.Hostile && held.Life > 0 && InsideBounds((held.X, held.Y), bounds)) count++;
        return count;
    }

    static (int X, int Y) NearestWalkable(AreaLayout layout, (int X, int Y) anchor, (int X0, int Y0, int X1, int Y1) bounds)
    {
        if (layout.Walkable is not { } walkable) return layout.Near(anchor);
        bool Valid(int cx, int cy) => cx >= bounds.X0 && cx <= bounds.X1 && cy >= bounds.Y0 && cy <= bounds.Y1 && walkable(cx, cy);
        if (Valid(anchor.X, anchor.Y)) return anchor;
        int maxR = Math.Max(64, Math.Max(bounds.X1 - bounds.X0, bounds.Y1 - bounds.Y0));
        for (int r = 1; r <= maxR; r++)
        {
            bool found = false;
            int bestX = 0, bestY = 0;
            long bestDistSq = long.MaxValue;
            void Consider(int cx, int cy)
            {
                if (!Valid(cx, cy)) return;
                long dx = cx - anchor.X, dy = cy - anchor.Y;
                long d2 = dx * dx + dy * dy;
                if (d2 < bestDistSq) { bestDistSq = d2; bestX = cx; bestY = cy; found = true; }
            }
            for (int d = -r; d <= r; d++)
            {
                Consider(anchor.X + d, anchor.Y - r);
                Consider(anchor.X + d, anchor.Y + r);
            }
            for (int d = -r + 1; d <= r - 1; d++)
            {
                Consider(anchor.X - r, anchor.Y + d);
                Consider(anchor.X + r, anchor.Y + d);
            }
            if (found) return (bestX, bestY);
        }
        return layout.Near(anchor);
    }

    internal static async Task SpawnHideoutClaim(Player player)
    {
        string areaId = player.Layout.Id;
        // Special non-ClaimSideArea hideouts: Templar Laboratory (Cartographer's Hideout).
        if (string.Equals(areaId, TemplarLabArea, StringComparison.OrdinalIgnoreCase))
        {
            if (!AccountUnlockedHideouts(player).Contains("HideoutTemplarLab"))
                await UnlockHideoutForPlayer(player, "HideoutTemplarLab", "entered Templar Laboratory");
            return;
        }

        var claim = HideoutCatalog.ClaimForClaimArea(areaId) ?? HideoutCatalog.ClaimForSpawnArea(areaId);
        if (claim is null) return;

        bool isStandaloneClaimArea = string.Equals(claim.ClaimAreaId, areaId, StringComparison.OrdinalIgnoreCase);
        (int X0, int Y0, int X1, int Y1) bounds;
        (int X, int Y) helenaAt;
        float helenaRot = 4.0f;
        if (isStandaloneClaimArea)
        {
            bounds = (0, 0, player.Layout.GridW - 1, player.Layout.GridH - 1);
            var placedHelena = player.Layout.Level?.RoomObjects.FirstOrDefault(o => string.Equals(o.Type, HelenaClaimNpc, StringComparison.OrdinalIgnoreCase));
            if (placedHelena is not null)
            {
                helenaAt = NearestWalkable(player.Layout, (placedHelena.X, placedHelena.Y), bounds);
                helenaRot = placedHelena.Rotation;
            }
            else
            {
                helenaAt = NearestWalkable(player.Layout, (player.Layout.SpawnX, player.Layout.SpawnY), bounds);
            }
        }
        else
        {
            var rec = FindHideoutClaimRecord(player.Layout.Level);
            if (rec is null) return;
            bounds = (rec.X * 23, rec.Y * 23, (rec.X + rec.W) * 23, (rec.Y + rec.H) * 23);
            var placedHelena = player.Layout.Level?.RoomObjects.FirstOrDefault(o =>
                string.Equals(o.Type, HelenaClaimNpc, StringComparison.OrdinalIgnoreCase) && InsideBounds((o.X, o.Y), bounds));
            if (placedHelena is not null)
            {
                helenaAt = NearestWalkable(player.Layout, (placedHelena.X, placedHelena.Y), bounds);
                helenaRot = placedHelena.Rotation;
            }
            else
            {
                var anchor = rec.Rooms.SelectMany(r => r.Room.Points.Where(p => p.Name is "default" or "telepad")
                        .Select(p => AreaObjects.Place(r, p.X, p.Y, p.Angle)))
                    .Select(p => (p.X, p.Y))
                    .FirstOrDefault();
                if (anchor == default) anchor = ((bounds.X0 + bounds.X1) / 2, (bounds.Y0 + bounds.Y1) / 2);
                helenaAt = NearestWalkable(player.Layout, anchor, bounds);
            }
        }

        var state = ClaimStates.GetValue(player.Area, _ => new HideoutClaimState { Claim = claim, Bounds = bounds });
        bool helenaForPlayer;
        lock (player.Npcs)
            helenaForPlayer = player.Npcs.Values.Any(n => string.Equals(n.Npc.Id, HelenaClaimNpc, StringComparison.OrdinalIgnoreCase));
        if (!helenaForPlayer && Npcs.Place(new NpcCatalog.Placement(HelenaClaimNpc, helenaAt.X, helenaAt.Y, helenaRot)) is { Supported: true } helena)
            await SpawnNpc(player, helena, helenaAt.X, helenaAt.Y, helenaRot);

        bool clearedBefore = state.Cleared;
        if (isStandaloneClaimArea)
        {
            state.Entered = true;
            if (!ClientHasQuestFlag(player, Quests.HideoutFound))
                await SetQuestFlags(player, [Quests.HideoutFound]);
            // Standalone Hideout*_Claim zones inherit scattered packs from their parent spawn area (PackCatalog.For),
            // and HideoutForest_Claim also spawns its WorldAreas Bosses (Nadia the Soothing and Aidan the Frenzied).
            // LivingHostilesInBounds counts both live monsters and HeldBackMonsters, and CheckHideoutClaimCleared waits
            // until PopulateArea has settled before clearing the claim.
            await CheckHideoutClaimCleared(player, state);
            if (!state.Cleared && !AccountUnlockedHideouts(player).Contains(state.Claim.AreaId))
                await MissionTrackers.SendHideoutTracker(player, (ushort)state.Claim.Row, Quests.HideoutFound, "HideoutMissionQuest");
        }
        if (clearedBefore)
        {
            if (!ClientHasQuestFlag(player, Quests.HideoutCleared))
                await SetQuestFlags(player, [Quests.HideoutCleared]);
            if (!AccountUnlockedHideouts(player).Contains(state.Claim.AreaId))
                await UnlockHideoutForPlayer(player, state.Claim.AreaId, $"cleared {state.Claim.Name}");
            await MissionTrackers.SendHideoutTracker(player, (ushort)state.Claim.Row, Quests.HideoutCleared, "HideoutMissionComplete",
                clearQuestFlagId: Quests.HideoutFound);
        }
    }

    internal static async Task TickHideoutClaim(Player player)
    {
        if (!ClaimStates.TryGetValue(player.Area, out var state)) return;
        if (state.Cleared) return;
        var pos = player.Walk.Position(AreaTime(player));
        if (!state.Entered && InsideBounds(pos, state.Bounds))
        {
            state.Entered = true;
            if (!ClientHasQuestFlag(player, Quests.HideoutFound))
                await SetQuestFlags(player, [Quests.HideoutFound]);
            if (!AccountUnlockedHideouts(player).Contains(state.Claim.AreaId))
                await MissionTrackers.SendHideoutTracker(player, (ushort)state.Claim.Row, Quests.HideoutFound, "HideoutMissionQuest");
        }
        if (state.Entered)
            await CheckHideoutClaimCleared(player, state);
    }

    static async Task CheckHideoutClaimCleared(Player player, HideoutClaimState state)
    {
        if (state.Cleared) return;
        // While a connection is placing the instance's packs (PopulateArea → ClaimMonsterHost) the area has no monsters to
        // count yet: an empty count then says nothing about it, and the claim would be won before any fighting. The test is
        // ClaimMonsterHost's own (a pass that died or left is not one), so a claim is never held for good; the tick after
        // the pass settles evaluates it again.
        if (player.Instance is { World: var world } && !world.Populated && world.Populating is { } placing
            && !placing.Closed && !placing.LeavingArea && InGame.ContainsKey(placing)) return;
        if (LivingHostilesInBounds(player, state.Bounds) > 0) return;
        lock (state)
        {
            if (state.Cleared) return;
            state.Cleared = true;
        }
        var peers = player.Instance is { } inst
            ? inst.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray()
            : [player];
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea) continue;
            if (!ClientHasQuestFlag(peer, Quests.HideoutCleared))
                await SetQuestFlags(peer, [Quests.HideoutCleared]);
            await UnlockHideoutForPlayer(peer, state.Claim.AreaId, $"cleared {state.Claim.Name}");
            await MissionTrackers.SendHideoutTracker(peer, (ushort)state.Claim.Row, Quests.HideoutCleared, "HideoutMissionComplete",
                clearQuestFlagId: Quests.HideoutFound);
        }
    }

    internal static void OnHideoutClaimKill(KillContext kill)
    {
        if (string.Equals(kill.Player.Layout.Id, ShapersRealmArea, StringComparison.OrdinalIgnoreCase)
            && kill.Monster.Variety?.Id.Contains("AtlasBoss", StringComparison.OrdinalIgnoreCase) == true)
        {
            var player = kill.Player;
            kill.Later(async () =>
            {
                if (!AccountUnlockedHideouts(player).Contains("HideoutShapersRealm"))
                    await UnlockHideoutForPlayer(player, "HideoutShapersRealm", "defeated The Shaper");
            });
            return;
        }
        if (!ClaimStates.TryGetValue(kill.Player.Area, out var state) || state.Cleared || !state.Entered) return;
        if (!InsideBounds(kill.At, state.Bounds)) return;
        var p = kill.Player;
        kill.Later(() => CheckHideoutClaimCleared(p, state));
    }
}
