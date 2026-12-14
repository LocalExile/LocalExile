static class BetrayalVines
{
    public const ushort Buff = 981;
    public const int Cast = 8002;
    public const double ContactFraction = .514486 / 1.5;
    public const double Radius = 100 * 23.0 / 250;
    public const int Stacks = 10, SlowPerStack = -5;

    public static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 7397 && effect == Cast;
}

public static partial class Game
{
    static async Task ReleaseBetrayalVines(Player player, uint id, SpawnedMonster member, int action,
        (int X, int Y) target, double contactAt)
    {
        if (!await WaitMonsterActionTime(player, id, member, action, contactAt)) return;
        var area = player.Area;
        foreach (var peer in AreaPlayers(player))
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || !ReferenceEquals(peer.Area, area)
                || InGracePeriod(peer) || Dist(peer.Walk.Position(AreaTime(peer)), target) > BetrayalVines.Radius)
                continue;
            SendAfter(peer, 0, () => BindBetrayalVines(peer, area, id));
        }
    }

    static async Task BindBetrayalVines(Player player, GameArea area, uint source)
    {
        if (!ReferenceEquals(player.Area, area) || HasPlayerDebuff(player, BetrayalVines.Buff)) return;
        var holder = new object();
        double startMoving = player.Walk.ObserveTravel(AreaTime(player)).Moving;
        try
        {
            int shown = 0;
            while (CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
                && ReferenceEquals(player.Area, area))
            {
                double moving = Math.Max(0, player.Walk.ObserveTravel(AreaTime(player)).Moving - startMoving);
                int stacks = Math.Max(0, BetrayalVines.Stacks - (int)(moving / GraspingVineBreakSeconds));
                if (stacks == 0) break;
                if (stacks != shown)
                {
                    await HoldPlayerDebuff(player, holder, BetrayalVines.Buff, source, new Dictionary<uint, int>
                    {
                        [Stat.GraspingVinesMovementSpeedPlusPctFinal] = stacks * BetrayalVines.SlowPerStack,
                    });
                    shown = stacks;
                }
                await AreaDelay(player, .05);
            }
        }
        finally
        {
            await ReleasePlayerDebuff(player, holder);
        }
    }
}
