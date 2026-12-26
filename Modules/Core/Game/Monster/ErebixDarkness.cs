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
    public const ushort DespairBuffRow = 868;          // despair_bear_buff (0x0364)
    public const ushort SilentEnvironmentRow = 504;    // EndGameCemeteryIndoorsSilent (0x01f8, no_music.env)
    public const string EnvironmentKey = "erebix_arena";

    public const int MaxStacks = 9;
    public const double ArenaRadius = 110;
    public const int ActionSpeedMinusPerStack = 2;
    public const int DamageTakenPlusPerStack = 5;
    public const int LightRadiusMinusPerStack = 5;

    static readonly Store<Player, PlayerState> Players = new();
    static readonly Store<GameArea, AreaState> Areas = new();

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
        return Math.Clamp(1 + (int)(lost * 10 / maxLife), 1, MaxStacks);
    }

    /// <summary>True when <paramref name="playerPos"/> is within <see cref="ArenaRadius"/> of <paramref name="bossPos"/>.</summary>
    public static bool IsInArena((int X, int Y) playerPos, (int X, int Y) bossPos)
    {
        double dx = playerPos.X - bossPos.X;
        double dy = playerPos.Y - bossPos.Y;
        return dx * dx + dy * dy <= ArenaRadius * ArenaRadius;
    }

    /// <summary>Current <c>despair_bear_buff</c> stack count tracked for <paramref name="player"/>.</summary>
    public static int StacksOf(Player player) =>
        Players.TryGetValue(player, out var state) ? state.Stacks : 0;

    /// <summary>True when <paramref name="monster"/> is a living hostile Erebix, Light's Bane (MV 6050).</summary>
    static bool IsLivingErebix(SpawnedMonster monster) =>
        monster.Hostile && monster.Variety?.Row == VarietyRow && !monster.Dead && monster.Life > 0;

    static (uint Id, SpawnedMonster Monster)? FindLivingErebix(GameArea area, AreaState areaState)
    {
        if (areaState.BossId != 0
            && area.Monsters.TryGetValue(areaState.BossId, out var cached)
            && IsLivingErebix(cached))
            return (areaState.BossId, cached);

        foreach (var (id, monster) in area.Monsters)
        {
            if (!IsLivingErebix(monster)) continue;
            areaState.BossId = id;
            return (id, monster);
        }
        return null;
    }

    /// <summary>GameEvents.AreaTick hook: updates Erebix darkness buff and clears on death/leave.</summary>
    public static async Task Tick(Player player, double now)
    {
        if (player.Closed || player.LeavingArea) return;
        var area = player.Area;
        bool hasPlayerState = Players.TryGetValue(player, out var state) && state.Stacks > 0;
        bool hasAreaState = Areas.TryGetValue(area, out var areaState) && areaState.BossSeen;
        if (!IsCemeteryArea(player.Layout?.Id) && !hasPlayerState && !hasAreaState) return;

        areaState ??= Areas.GetValue(area, _ => new());
        var found = FindLivingErebix(area, areaState);
        if (found is { } boss)
        {
            areaState.BossSeen = true;
            areaState.Cleared = false;
            if (player.PlayerLife > 0 && IsInArena(player.Walk.Position(now), boss.Monster.Walk.Position(now)))
            {
                int stacks = StacksForLife(boss.Monster.Life, boss.Monster.MaxLife);
                await ApplyStacks(player, area, boss.Id, stacks);
            }
            else
            {
                await ClearPlayer(player);
            }
            return;
        }

        if (hasPlayerState) await ClearPlayer(player);
        if (areaState.BossSeen && !areaState.Cleared)
            await CompleteEncounter(player, area, areaState);
    }

    /// <summary>GameEvents.MonsterKilled hook: clears darkness and silences arena immediately on Erebix death.</summary>
    public static async Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        var area = player.Area;
        if (!area.Monsters.TryGetValue(kill.Monster.ObjectId, out var monster)
            || monster.Variety?.Row != VarietyRow)
        {
            // Check cached area boss id in case the monster entry was already removed from the dictionary.
            if (!Areas.TryGetValue(area, out var existing) || existing.BossId != kill.Monster.ObjectId)
                return;
        }

        var areaState = Areas.GetValue(area, _ => new());
        areaState.BossSeen = true;
        if (areaState.Cleared) return;
        await CompleteEncounter(player, area, areaState);
    }

    /// <summary>GameEvents.PlayerLeaving hook: clears darkness only for the leaving player (co-op safe).</summary>
    public static Task Leaving(Player player) => ClearPlayer(player);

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
        var state = Players.GetValue(player, _ => new());
        bool sameTarget = state.Stacks == stacks && state.BossId == bossId && ReferenceEquals(state.Area, area);
        if (sameTarget) return;

        bool statsChanged = state.Stacks != stacks;
        state.Stacks = stacks;
        state.BossId = bossId;
        state.Area = area;
        area.Buffs.Set(player.Id, new(DespairBuffRow, bossId, Stacks: (ushort)stacks));
        if (statsChanged) await RefreshStats(player);
    }

    static async Task ClearPlayer(Player player)
    {
        if (!Players.TryGetValue(player, out var state)) return;
        bool hadStacks = state.Stacks != 0;
        var prevArea = state.Area;
        Players.Remove(player);

        if (prevArea is not null) prevArea.Buffs.ClearRow(player.Id, DespairBuffRow);
        if (!ReferenceEquals(prevArea, player.Area)) player.Area.Buffs.ClearRow(player.Id, DespairBuffRow);
        if (hadStacks && !player.Closed) await RefreshStats(player);
    }

    static async Task CompleteEncounter(Player player, GameArea area, AreaState areaState)
    {
        areaState.Cleared = true;
        areaState.BossId = 0;
        foreach (var peer in player.Frames.Players())
            await ClearPlayer(peer);
        if (!player.Closed)
            await AreaEnvironments.Set(player, EnvironmentKey, SilentEnvironmentRow, 0f,
                "0x00df Erebix defeated silence");
    }

    static async Task RefreshStats(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null);
    }
}
