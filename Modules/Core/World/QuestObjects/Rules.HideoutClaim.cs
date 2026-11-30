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
        return count;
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
        if (isStandaloneClaimArea)
        {
            bounds = (0, 0, player.Layout.GridW - 1, player.Layout.GridH - 1);
            helenaAt = player.Layout.Near((player.Layout.SpawnX, player.Layout.SpawnY));
        }
        else
        {
            var rec = FindHideoutClaimRecord(player.Layout.Level);
            if (rec is null) return;
            bounds = (rec.X * 23, rec.Y * 23, (rec.X + rec.W) * 23, (rec.Y + rec.H) * 23);
            var anchor = rec.Rooms.SelectMany(r => r.Room.Points.Where(p => p.Name == "default")
                    .Select(p => AreaObjects.Place(r, p.X, p.Y, p.Angle)))
                .Select(p => (p.X, p.Y))
                .FirstOrDefault();
            if (anchor == default) anchor = ((bounds.X0 + bounds.X1) / 2, (bounds.Y0 + bounds.Y1) / 2);
            helenaAt = player.Layout.Near(anchor);
        }

        var state = ClaimStates.GetValue(player.Area, _ => new HideoutClaimState { Claim = claim, Bounds = bounds });
        bool helenaForPlayer;
        lock (player.Npcs)
            helenaForPlayer = player.Npcs.Values.Any(n => string.Equals(n.Npc.Id, HelenaClaimNpc, StringComparison.OrdinalIgnoreCase));
        if (!helenaForPlayer && Npcs.Place(new NpcCatalog.Placement(HelenaClaimNpc, helenaAt.X, helenaAt.Y, 4.0f)) is { Supported: true } helena)
            await SpawnNpc(player, helena, helenaAt.X, helenaAt.Y, 4.0f);

        if (isStandaloneClaimArea)
        {
            state.Entered = true;
            if (!ClientHasQuestFlag(player, Quests.HideoutFound))
                await SetQuestFlags(player, [Quests.HideoutFound]);
            await CheckHideoutClaimCleared(player, state);
        }
        if (state.Cleared && !ClientHasQuestFlag(player, Quests.HideoutCleared))
        {
            await SetQuestFlags(player, [Quests.HideoutCleared]);
            await UnlockHideoutForPlayer(player, state.Claim.AreaId, $"cleared {state.Claim.Name}");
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
        }
        if (state.Entered)
            await CheckHideoutClaimCleared(player, state);
    }

    static async Task CheckHideoutClaimCleared(Player player, HideoutClaimState state)
    {
        if (state.Cleared) return;
        if (LivingHostilesInBounds(player, state.Bounds) > 0) return;
        state.Cleared = true;
        var peers = player.Instance is { } inst
            ? inst.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray()
            : [player];
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea) continue;
            if (!ClientHasQuestFlag(peer, Quests.HideoutCleared))
                await SetQuestFlags(peer, [Quests.HideoutCleared]);
            await UnlockHideoutForPlayer(peer, state.Claim.AreaId, $"cleared {state.Claim.Name}");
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
