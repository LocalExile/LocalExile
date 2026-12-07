public static partial class Game
{
    const ushort PlayerGraspingVinesBuffRow = 981;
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

    static readonly RuleTable<Player, PlayerGraspingVines> PlayerVines = new();

    static void ClearAllPlayerGraspingVines()
    {
        foreach (var (player, vines) in PlayerVines)
        {
            if (!PlayerVines.Remove(player)) continue;
            var area = vines.Area;
            if (area.Driven && !area.Owned) area.Defer(Clear);
            else Clear(area);

            void Clear(GameArea owner)
            {
                if (ReferenceEquals(owner, player.Area) && !player.Closed)
                {
                    vines.Stacks = 0;
                    PublishPlayerGraspingVinesLocked(player, vines, PlayerGraspingVinesBuffRow);
                }
                else owner.Buffs.Clear(player.Id, PlayerGraspingVinesBuffRow, player.Id);
            }
        }
    }

    static int EquipmentGraspingVines(Player player) =>
        PlayerVines.TryGetValue(player, out var vines) && vines.Current(player) ? vines.Stacks : 0;

    static int CombinedGraspingVinesMovementPct(Player player, int keystoneSlow) =>
        Math.Max(-PlayerGraspingVineLimit * PlayerGraspingVineSlowPct,
            keystoneSlow - EquipmentGraspingVines(player) * PlayerGraspingVineSlowPct);

    static void GainPlayerGraspingVinesLocked(Player player, double now, int amount)
    {
        if (player.PlayerLife == 0 || amount <= 0) return;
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
        if (PlayerStat(player, Stat.KeystoneNaturesPresence) != 0)
        {
            InvalidatePlayerStatSources(player);
            RecoveryRatesChanged(player);
        }
        RecomputePoolsAndSpeed(player);
    }
}
