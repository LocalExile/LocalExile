using System.Net.Sockets;
using GameServer.Core.World;
using static Game;

/// <summary>
/// Cemetery map boss Erebix, Light's Bane (<c>Metadata/Monsters/DespairBear/DespairBearMap</c>, variety row 6050)
/// darkness arena and expanding light-ring bubble (<c>despair_bear_buff</c>, row 868).
/// Retail 3.29/3.30 (<c>capture-20261210-204414-part5.jsonl</c>, <c>seq=871950..873096</c>):
/// <list type="bullet">
/// <item>While Erebix is alive and a player is inside the arena, <c>despair_bear_buff</c> (868, visual
/// <c>BuffVisuals</c> 725 <c>despair.epk</c>) is applied from Erebix onto the player, stacking up to 9 as boss
/// life drops (1 stack at engagement, +1 per 10% life lost).</item>
/// <item>Each stack grants <c>action_speed_-%</c> +2, <c>base_damage_taken_+%</c> +5, and <c>light_radius_+%</c> -5;
/// <c>StatSnapshotCache</c> derives <c>virtual_light_radius_+%</c> from <c>light_radius_+%</c>, shrinking the
/// player's light bubble during the fight and snapping it back open when the buff clears.</item>
/// <item>On Erebix death, the buff is cleared from every player in the area (removing the darkness and expanding
/// the light ring) and environment row 504 (<c>EndGameCemeteryIndoorsSilent</c>, <c>no_music.env</c>) is set.</item>
/// </list>
/// </summary>
public static class ErebixDarkness
{
    public const int VarietyRow = 6050;
    public const string VarietyId = "Metadata/Monsters/DespairBear/DespairBearMap";
    public const ushort DespairBuffRow = 868;          // despair_bear_buff (0x0364)
    public const ushort SilentEnvironmentRow = 504;    // EndGameCemeteryIndoorsSilent (0x01f8, no_music.env)
    public const string EnvironmentKey = "erebix_arena";

    public const int MaxStacks = 9;
    public const double ArenaRadius = 110;
    public const int ActionSpeedMinusPerStack = 2;
    public const int DamageTakenPlusPerStack = 5;
    public const int LightRadiusMinusPerStack = 5;

    private static readonly Lock StateGate = new();
    static readonly Store<Player, PlayerState> Players = new();
    static readonly Store<GameArea, AreaState> Areas = new();
    static volatile bool unloaded;

    sealed class PlayerState
    {
        public int Stacks;
        public uint BossId;
        public GameArea? Area;
    }

    sealed class AreaState
    {
        public uint BossId;
        public bool BossSeen;
        public bool Cleared;
    }

    /// <summary>True for the two Cemetery map layouts that host Erebix, Light's Bane.</summary>
    public static bool IsCemeteryArea(string? areaId) =>
        areaId is "MapWorldsCemetery" or "MapAtlasCemetery";

    /// <summary>Stack count of <c>despair_bear_buff</c> (1..9) for Erebix's current/max life, or 0 when dead.</summary>
    public static int StacksForLife(long life, long maxLife)
    {
        if (maxLife <= 0 || life <= 0) return 0;
        long lost = Math.Clamp(maxLife - life, 0, maxLife);
        return Math.Clamp(1 + (int)((Int128)lost * 10 / maxLife), 1, MaxStacks);
    }

    /// <summary>Current <c>despair_bear_buff</c> stack count tracked for <paramref name="player"/>.</summary>
    public static int StacksOf(Player player)
    {
        lock (StateGate)
            return Players.TryGetValue(player, out var state) ? state.Stacks : 0;
    }

    static bool IsBoundToBoss(Player player, uint bossId)
    {
        lock (StateGate)
            return Players.TryGetValue(player, out var state) && state.BossId == bossId;
    }

    /// <summary>True when <paramref name="monster"/> is a living hostile Erebix, Light's Bane (MV 6050).</summary>
    static bool IsLivingErebix(SpawnedMonster monster) =>
        monster.Hostile && monster.Variety?.Row == VarietyRow && !monster.Dead
        && monster.Life > 0 && monster.MaxLife > 0;

    /// <summary>Selects the nearest living Erebix within <see cref="ArenaRadius"/> of
    /// <paramref name="playerPos"/>.</summary>
    public static uint? SelectNearestInArena(
        IEnumerable<(uint Id, (int X, int Y) Pos)> candidates, (int X, int Y) playerPos)
    {
        uint? bestId = null;
        double bestDistSq = ArenaRadius * ArenaRadius;
        foreach (var (id, pos) in candidates)
        {
            double dx = (double)playerPos.X - pos.X;
            double dy = (double)playerPos.Y - pos.Y;
            double distSq = dx * dx + dy * dy;
            if (!double.IsFinite(distSq) || distSq > bestDistSq) continue;
            bestDistSq = distSq;
            bestId = id;
        }
        return bestId;
    }

    static bool HasLivingErebix(GameArea area, uint excludeId = 0)
    {
        foreach (var (id, monster) in area.Monsters)
        {
            if (id != excludeId && IsLivingErebix(monster)) return true;
        }
        return false;
    }

    static (bool HasLiving, (uint Id, SpawnedMonster Monster)? NearestInArena) ScanArenaErebix(
        GameArea area, (int X, int Y) playerPos, double now, bool findNearest)
    {
        bool hasLiving = false;
        uint? bestId = null;
        SpawnedMonster? bestMonster = null;
        double bestDistSq = ArenaRadius * ArenaRadius;
        foreach (var (id, monster) in area.Monsters)
        {
            if (!IsLivingErebix(monster)) continue;
            hasLiving = true;
            if (!findNearest) return (true, null);
            var pos = monster.Walk.Position(now);
            double dx = (double)playerPos.X - pos.X;
            double dy = (double)playerPos.Y - pos.Y;
            double distSq = dx * dx + dy * dy;
            if (!double.IsFinite(distSq) || distSq > bestDistSq) continue;
            bestDistSq = distSq;
            bestId = id;
            bestMonster = monster;
        }
        (uint Id, SpawnedMonster Monster)? nearest = bestId is { } idFound && bestMonster is not null
            ? (idFound, bestMonster)
            : null;
        return (hasLiving, nearest);
    }

    /// <summary>GameEvents.AreaTick hook: updates Erebix darkness buff and clears on death/leave.</summary>
    public static async Task Tick(Player player, double now)
    {
        if (unloaded || player.Closed || player.LeavingArea) return;
        var area = player.Area;
        bool hasPlayerState = StacksOf(player) > 0;
        bool hasAreaState = Areas.TryGetValue(area, out var areaState) && areaState.BossSeen;
        if (!IsCemeteryArea(player.Layout?.Id) && !hasPlayerState && !hasAreaState) return;

        areaState ??= Areas.GetValue(area, _ => new());
        bool alive = player.PlayerLife > 0;
        var (hasLiving, nearestBoss) = ScanArenaErebix(area, alive ? player.Walk.Position(now) : default, now, alive);
        if (hasLiving)
        {
            areaState.BossSeen = true;
            areaState.Cleared = false;
            if (nearestBoss is { } boss)
            {
                areaState.BossId = boss.Id;
                int stacks = StacksForLife(boss.Monster.Life, boss.Monster.MaxLife);
                if (stacks > 0) await ApplyStacks(player, area, boss.Id, stacks);
            }
            else if (hasPlayerState)
            {
                await ClearPlayer(player);
            }
            return;
        }

        if (hasPlayerState) await ClearPlayer(player);
        if (unloaded) return;
        if (areaState.BossSeen && !areaState.Cleared)
            await CompleteEncounter(player, area, areaState);
    }

    /// <summary>GameEvents.MonsterKilled / Kill hook: clears darkness and silences arena on Erebix death.</summary>
    public static async Task OnMonsterKilled(MonsterKill kill)
    {
        if (unloaded) return;
        var player = kill.Player;
        if (!IsCemeteryArea(player.Layout?.Id)) return;
        var area = player.Area;
        var instance = player.Instance;
        uint killedId = kill.Monster.ObjectId;
        bool isErebix = string.Equals(kill.Monster.VarietyId, VarietyId, StringComparison.Ordinal)
            || (area.Monsters.TryGetValue(killedId, out var monster) && monster.Variety?.Row == VarietyRow)
            || (Areas.TryGetValue(area, out var existing) && existing.BossId == killedId);
        if (!isErebix) return;

        var areaState = Areas.GetValue(area, _ => new());
        areaState.BossSeen = true;
        if (HasLivingErebix(area, excludeId: killedId))
        {
            // Another Erebix is alive (e.g. /spawn_mob duplicate); clear only players bound to the killed one.
            var peers = SnapshotPeers(player, instance);
            foreach (var peer in peers)
            {
                if (unloaded) return;
                if (ReferenceEquals(peer.Instance, instance) && IsBoundToBoss(peer, killedId))
                {
                    await ClearPlayer(peer);
                    if (unloaded) return;
                }
            }
            if (areaState.BossId == killedId) areaState.BossId = 0;
            return;
        }
        if (areaState.Cleared) return;
        await CompleteEncounter(player, area, areaState);
    }

    /// <summary>GameEvents.PlayerLeaving hook: clears darkness only for the leaving player (co-op safe).</summary>
    public static Task Leaving(Player player) => ClearPlayer(player);

    /// <summary>Removes tracked <c>despair_bear_buff</c> rows from surviving areas on module unload.</summary>
    public static void CleanupOnUnload()
    {
        lock (StateGate)
        {
            unloaded = true;
            List<(Player Player, GameArea? Area)> tracked = [];
            foreach (var (player, state) in Players)
                tracked.Add((player, state.Area));
            foreach (var (player, prevArea) in tracked)
            {
                Players.Remove(player);
                if (prevArea is not null) ClearBuffRow(prevArea, player.Id);
                if (!ReferenceEquals(prevArea, player.Area)) ClearBuffRow(player.Area, player.Id);
            }
            Areas.Clear();
        }
    }

    /// <summary>GameEvents.PlayerStatSources hook: applies per-stack despair_bear_buff stats.</summary>
    public static Dictionary<uint, int> PlayerStats(Player player, Dictionary<uint, int> stats)
    {
        int stacks = StacksOf(player);
        if (stacks <= 0) return stats;
        AddStat(stats, Stat.ActionSpeedMinusPct, stacks * ActionSpeedMinusPerStack);
        AddStat(stats, Stat.BaseDamageTakenPlusPct, stacks * DamageTakenPlusPerStack);
        AddStat(stats, Stat.LightRadiusPlusPct, -stacks * LightRadiusMinusPerStack);
        return stats;
    }

    static void AddStat(Dictionary<uint, int> stats, uint key, int delta) =>
        stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + delta);

    static async Task ApplyStacks(Player player, GameArea area, uint bossId, int stacks)
    {
        bool statsChanged;
        lock (StateGate)
        {
            if (unloaded) return;
            var state = Players.GetValue(player, _ => new());
            bool sameTarget = state.Stacks == stacks && state.BossId == bossId && ReferenceEquals(state.Area, area);
            if (sameTarget) return;

            statsChanged = state.Stacks != stacks;
            if (state.Area is not null && (state.BossId != bossId || !ReferenceEquals(state.Area, area)))
                ClearBuffRow(state.Area, player.Id);
            state.Stacks = stacks;
            state.BossId = bossId;
            state.Area = area;
            area.Buffs.Set(player.Id, new(DespairBuffRow, bossId, Stacks: (ushort)stacks));
        }
        if (statsChanged) await RefreshStats(player);
    }

    static async Task ClearPlayer(Player player)
    {
        bool hadStacks;
        lock (StateGate)
        {
            if (!Players.TryGetValue(player, out var state)) return;
            hadStacks = state.Stacks != 0;
            var prevArea = state.Area;
            Players.Remove(player);

            if (prevArea is not null) ClearBuffRow(prevArea, player.Id);
            if (!ReferenceEquals(prevArea, player.Area)) ClearBuffRow(player.Area, player.Id);
        }
        if (hadStacks) await RefreshStats(player);
    }

    static void ClearBuffRow(GameArea area, uint playerId) =>
        area.Buffs.ClearRow(playerId, DespairBuffRow);

    static List<Player> SnapshotPeers(Player player, InstanceState? instance)
    {
        List<Player> peers = [];
        if (instance is not null)
        {
            foreach (var p in instance.PlayersExcept(0))
            {
                if (ReferenceEquals(p.Instance, instance) && !peers.Contains(p))
                    peers.Add(p);
            }
        }
        if (ReferenceEquals(player.Instance, instance) && !peers.Contains(player))
            peers.Add(player);
        return peers;
    }

    static async Task CompleteEncounter(Player player, GameArea area, AreaState areaState)
    {
        if (unloaded) return;
        areaState.Cleared = true;
        areaState.BossId = 0;
        var instance = player.Instance;
        var peers = SnapshotPeers(player, instance);
        foreach (var peer in peers)
        {
            if (unloaded) return;
            if (ReferenceEquals(peer.Instance, instance))
            {
                await ClearPlayer(peer);
                if (unloaded) return;
            }
        }
        if (unloaded) return;
        Player? envTarget = !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance)
            ? player
            : peers.FirstOrDefault(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance));
        if (envTarget is not null)
            await AreaEnvironments.Set(envTarget, EnvironmentKey, SilentEnvironmentRow, 0f,
                "0x00df Erebix defeated silence");
    }

    static bool IsOutputFailure(Player player, Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException
        || ((ex is OperationCanceledException or InvalidOperationException) && Program.OutputEnded(player));

    static async Task RefreshStats(Player player)
    {
        if (unloaded) return;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        if (player.Closed || player.LeavingArea || Program.OutputEnded(player)) return;
        try { await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null); }
        catch (Exception ex) when (IsOutputFailure(player, ex)) { }
    }
}
