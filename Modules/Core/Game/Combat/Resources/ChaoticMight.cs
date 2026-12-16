using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class ChaoticMightState
    {
        public int Epoch;
        public double Until;
        public double ShownUntil;
        public bool FromGround;
        public bool ShownFromGround;
    }

    static readonly Store<Player, ChaoticMightState> ChaoticMight = new();
    const int ChaoticMightPhysicalAsChaos = 30;

    static readonly IReadOnlyDictionary<uint, int> GuardianChaoticMight =
        new Dictionary<uint, int> { [Stat.PhysicalDamagePctToAddAsChaos] = ChaoticMightPhysicalAsChaos };

    static void GainChaoticMightOnKill(Player player, double now)
    {
        if (player.PlayerLife == 0) return;
        var stats = CharacterPlayerStats(player);
        TryGrantUnholyMight3SecondsOnKillLocked(player, stats, now);
        if (!RandomRolls.Chance(stats.GetValueOrDefault(Stat.ChanceToGainOldUnholyMightOnKillFor10SecondsPct), 100, AreaRng(player)))
            return;
        GrantChaoticMight(player, now, 10);
    }

    static void GrantChaoticMight(Player player, double now, double seconds)
    {
        var state = ChaoticMight.GetOrCreateValue(player);
        if (state.Epoch == player.IncomingHitEpoch && state.Until >= now + seconds) return;
        state.Epoch = player.IncomingHitEpoch;
        state.Until = now + seconds;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        PresentStats(player);
    }

    static void SetGroundChaoticMight(Player player, bool active)
    {
        if (!active && !ChaoticMight.TryGetValue(player, out _)) return;
        var state = ChaoticMight.GetOrCreateValue(player);
        state.Epoch = player.IncomingHitEpoch;
        state.FromGround = active;
    }

    static double ChaoticMightRemaining(Player player, double now) =>
        player.PlayerLife > 0 && ChaoticMight.TryGetValue(player, out var state) && state.Epoch == player.IncomingHitEpoch
            ? Math.Max(0, state.Until - now) : 0;

    static bool HasChaoticMight(Player player, double now, out double timedRemaining)
    {
        timedRemaining = 0;
        if (player.PlayerLife == 0 || !ChaoticMight.TryGetValue(player, out var state) || state.Epoch != player.IncomingHitEpoch)
            return false;
        timedRemaining = Math.Max(0, state.Until - now);
        return timedRemaining > 0 || state.FromGround;
    }

    static Task SendChaoticMight(Player player)
    {
        if (!ChaoticMight.TryGetValue(player, out var state) || player.LeavingArea || player.Closed)
            return Task.CompletedTask;
        ushort row = BuffRows.Find("old_unholy_might");
        if (row == 0) return Task.CompletedTask;
        double remaining = ChaoticMightRemaining(player, AreaTime(player));
        bool fromGround = player.PlayerLife > 0 && state.Epoch == player.IncomingHitEpoch && state.FromGround;
        if (remaining <= 0 && !fromGround)
        {
            if (state.ShownUntil != 0 || state.ShownFromGround) player.Area.Buffs.Clear(player.Id, row, player.Id);
            state.ShownUntil = 0;
            state.ShownFromGround = false;
        }
        else if (remaining > 0)
        {
            if (state.ShownUntil != state.Until || state.ShownFromGround)
                player.Area.Buffs.Set(player.Id, BuffRows.Spec(row, player.Id,
                    new Dictionary<uint, int> { [Stat.PhysicalDamagePctToAddAsChaos] = ChaoticMightPhysicalAsChaos }, remaining));
            state.ShownUntil = state.Until;
            state.ShownFromGround = false;
            PresentIn(player, remaining);
        }
        else
        {
            if (!state.ShownFromGround || state.ShownUntil != 0)
                player.Area.Buffs.Set(player.Id, BuffRows.Spec(row, player.Id,
                    new Dictionary<uint, int> { [Stat.PhysicalDamagePctToAddAsChaos] = ChaoticMightPhysicalAsChaos }, null));
            state.ShownUntil = 0;
            state.ShownFromGround = true;
        }
        return Task.CompletedTask;
    }
}
