public static partial class Game
{
    const ushort PlayerGraspingVinesBuffRow = 981;
    const ushort NaturesPatienceBuffRow = 2033;
    internal static readonly uint NaturesPatienceDamageTaken = Stat.Of("server_natures_patience_damage_taken_+%_final");
    // ReminderTextGraspingVines: at most ten vines and 8% less movement speed per vine.
    const int PlayerGraspingVineLimit = 10;
    const int PlayerGraspingVineSlowPct = 8;

    class PlayerGraspingVines(Player player, double now)
    {
        public readonly GameArea Area = player.Area;
        public readonly int Epoch = player.IncomingHitEpoch;
        public int Stacks;
        (double Moving, int Teleports) observedTravel = player.Walk.ObserveTravel(now);
        double carriedMovement;

        public bool Current(Player player) =>
            ReferenceEquals(Area, player.Area) && Epoch == player.IncomingHitEpoch && player.PlayerLife > 0;

        public bool Advance(Player player, double now)
        {
            var travel = player.Walk.ObserveTravel(now);
            double moving = Math.Max(0, travel.Moving - observedTravel.Moving);
            bool moved = moving > 0 || travel.Teleports != observedTravel.Teleports;
            observedTravel = (Math.Max(observedTravel.Moving, travel.Moving), travel.Teleports);
            carriedMovement += moving;
            // The player reminder does not give an interval. Use the same walking cadence as monster vines.
            int broken = (int)Math.Min(Stacks, carriedMovement / GraspingVineBreakSeconds);
            Stacks -= broken;
            carriedMovement = Stacks > 0 ? carriedMovement - broken * GraspingVineBreakSeconds : 0;
            return moved;
        }
    }

    sealed class NaturesPatienceVines(Player player, double now) : PlayerGraspingVines(player, now)
    {
        public double NextGain = now + 1;
    }

    static readonly RuleTable<Player, PlayerGraspingVines> PlayerVines = new();
    static readonly RuleTable<Player, NaturesPatienceVines> NatureVines = new();

    static int PlayerGraspingVineStacks(Player player)
    {
        int stacks = PlayerVines.TryGetValue(player, out var boots) && boots.Current(player) ? boots.Stacks : 0;
        if (NatureVines.TryGetValue(player, out var nature) && nature.Current(player)) stacks += nature.Stacks;
        return Math.Min(PlayerGraspingVineLimit, stacks);
    }

    static int PlayerGraspingVinesMovementPct(Player player) =>
        -PlayerGraspingVineStacks(player) * PlayerGraspingVineSlowPct;

    internal static Task TickNaturesPatience(Player player, double elapsed)
    {
        bool active = player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && !InTown(player)
            && PlayerStat(player, Stat.KeystoneNaturesPresence) != 0;
        NaturesPatienceVines? vines = NatureVines.TryGetValue(player, out var found) ? found : null;
        if (vines is not null && (!active || !vines.Current(player)))
        {
            NatureVines.Remove(player);
            if (vines.Stacks > 0 && ReferenceEquals(vines.Area, player.Area))
            {
                vines.Stacks = 0;
                PublishPlayerGraspingVinesLocked(player, vines, NaturesPatienceBuffRow);
            }
            vines = null;
        }
        if (!active) return Task.CompletedTask;

        double now = AreaTime(player);
        if (vines is null) NatureVines.AddOrUpdate(player, vines = new(player, now));
        int previous = vines.Stacks;
        if (vines.Advance(player, now) || player.Walk.Moving(now)) vines.NextGain = now + 1;
        else if (now >= vines.NextGain)
        {
            // The keystone grants two vines for each complete stationary second.
            double seconds = 1 + Math.Floor(now - vines.NextGain);
            vines.Stacks += (int)Math.Min(PlayerGraspingVineLimit - vines.Stacks, 2 * seconds);
            vines.NextGain += seconds;
        }
        if (vines.Stacks != previous) PublishPlayerGraspingVinesLocked(player, vines, NaturesPatienceBuffRow);
        return Task.CompletedTask;
    }

    internal static Dictionary<uint, int> NaturesPatienceStats(Player player, Dictionary<uint, int> sources)
    {
        if (sources.GetValueOrDefault(Stat.KeystoneNaturesPresence) == 0) return sources;
        int stacks = PlayerGraspingVineStacks(player);
        if (stacks == 0) return sources;
        sources[Stat.GraspingVineCount] = stacks;
        sources[Stat.ChanceToDealDoubleDamagePct] = ActorScale.Saturate(
            (long)sources.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct) + 2 * stacks);
        sources[NaturesPatienceDamageTaken] = -stacks;
        return sources;
    }

    static void GainPlayerGraspingVinesLocked(Player player, double now)
    {
        if (player.PlayerLife == 0) return;
        int amount = PlayerStatValues(player).GetValueOrDefault(Stat.GainXGraspingVinesWhenYouTakeACriticalStrike);
        if (amount <= 0) return;
        if (!PlayerVines.TryGetValue(player, out var vines) || !vines.Current(player))
        {
            PlayerVines.AddOrUpdate(player, vines = new(player, now));
            EveryFrameAsPlayer(player, () => PlayerVines.TryGetValue(player, out var active) && ReferenceEquals(active, vines), _ =>
            {
                StepPlayerGraspingVinesLocked(player, vines);
                return Task.CompletedTask;
            });
        }
        int previous = vines.Stacks;
        vines.Advance(player, now);
        vines.Stacks = (int)Math.Min(PlayerGraspingVineLimit, (long)vines.Stacks + amount);
        if (vines.Stacks != previous) PublishPlayerGraspingVinesLocked(player, vines, PlayerGraspingVinesBuffRow);
    }

    static void StepPlayerGraspingVinesLocked(Player player, PlayerGraspingVines vines)
    {
        if (!vines.Current(player))
        {
            PlayerVines.Remove(player);
            if (ReferenceEquals(vines.Area, player.Area))
            {
                vines.Stacks = 0;
                PublishPlayerGraspingVinesLocked(player, vines, PlayerGraspingVinesBuffRow);
            }
            return;
        }
        int previous = vines.Stacks;
        vines.Advance(player, AreaTime(player));
        if (vines.Stacks == 0) PlayerVines.Remove(player);
        if (vines.Stacks != previous) PublishPlayerGraspingVinesLocked(player, vines, PlayerGraspingVinesBuffRow);
    }

    static void PublishPlayerGraspingVinesLocked(Player player, PlayerGraspingVines vines, ushort buffRow)
    {
        if (vines.Stacks == 0) player.Area.Buffs.Clear(player.Id, buffRow, player.Id);
        else
        {
            var stats = new Dictionary<uint, int>
            {
                [Stat.GraspingVinesMovementSpeedPlusPctFinal] = -vines.Stacks * PlayerGraspingVineSlowPct,
            };
            player.Area.Buffs.Set(player.Id, BuffRows.Spec(buffRow, player.Id, stats)
                with { Stacks = (ushort)vines.Stacks });
        }
        if (buffRow == NaturesPatienceBuffRow || PlayerStat(player, Stat.KeystoneNaturesPresence) != 0)
        {
            InvalidatePlayerStatSources(player);
            RecoveryRatesChanged(player);
        }
        RecomputePoolsAndSpeed(player);
    }
}
