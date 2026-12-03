using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class ChaoticMightState
    {
        public int Epoch;
        public double Until;
        public double ShownUntil;
    }

    static readonly Store<Player, ChaoticMightState> ChaoticMight = new();
    const int ChaoticMightPhysicalAsChaos = 30;

    static void GainChaoticMightOnKill(Player player, double now)
    {
        if (player.PlayerLife == 0) return;
        var stats = CharacterPlayerStats(player);
        var random = AreaRng(player);
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnKillFor3SecondsPct), 100, random))
            GrantTimedUnholyMightLocked(player, now, 3);
        if (!RandomRolls.Chance(stats.GetValueOrDefault(Stat.ChanceToGainOldUnholyMightOnKillFor10SecondsPct), 100, random))
            return;
        var state = ChaoticMight.GetOrCreateValue(player);
        state.Epoch = player.IncomingHitEpoch;
        state.Until = now + 10;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        PresentStats(player);
    }

    static double ChaoticMightRemaining(Player player, double now) =>
        player.PlayerLife > 0 && ChaoticMight.TryGetValue(player, out var state) && state.Epoch == player.IncomingHitEpoch
            ? Math.Max(0, state.Until - now) : 0;

    static Task SendChaoticMight(Player player)
    {
        if (!ChaoticMight.TryGetValue(player, out var state) || player.LeavingArea || player.Closed)
            return Task.CompletedTask;
        ushort row = BuffRows.Find("old_unholy_might");
        if (row == 0) return Task.CompletedTask;
        double remaining = ChaoticMightRemaining(player, AreaTime(player));
        if (remaining <= 0)
        {
            if (state.ShownUntil != 0) player.Area.Buffs.Clear(player.Id, row, player.Id);
            state.ShownUntil = 0;
        }
        else
        {
            if (state.ShownUntil != state.Until)
                player.Area.Buffs.Set(player.Id, BuffRows.Spec(row, player.Id,
                    new Dictionary<uint, int> { [Stat.PhysicalDamagePctToAddAsChaos] = ChaoticMightPhysicalAsChaos }, remaining));
            state.ShownUntil = state.Until;
            PresentIn(player, remaining);
        }
        return Task.CompletedTask;
    }
}
