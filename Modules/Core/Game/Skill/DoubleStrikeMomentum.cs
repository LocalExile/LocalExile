using GameServer.Core.World;

public static partial class Game
{
    const ushort DoubleStrikeStagesBuffRow = 2325;
    static readonly RuleTable<Player, DoubleStrikeMomentumState> DoubleStrikeMomentum = new();

    sealed class DoubleStrikeMomentumState(Player owner, double now)
    {
        public readonly GameArea Area = owner.Area;
        public readonly PlayerWalk Walk = owner.Walk;
        public readonly int Epoch = owner.ProjectileEpoch;
        public readonly (double Moving, int Teleports) Travel = owner.Walk.ObserveTravel(now);
        public int Stages;
    }

    sealed record DoubleStrikePairs(double Start, double[] Durations, int Maximum);

    static void ShowDoubleStrikeStages(Player player, int stages)
    {
        if (stages > 0)
            player.Area.Buffs.Set(player.Id, new(DoubleStrikeStagesBuffRow, player.Id,
                Stacks: (ushort)stages, KeepInstance: true));
        else
            player.Area.Buffs.Clear(player.Id, DoubleStrikeStagesBuffRow, player.Id);
        player.PlayerSkillsCache = null;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.DoubleStrikeStages);
        if (!PublishByFrame(player, PlayerStatChange.Panel)) PresentStats(player);
    }

    // Read-only: the current momentum state's stages, or null when the state no longer applies. Clearing belongs to
    // the frame/use paths (RefreshDoubleStrikeMomentum/BeginDoubleStrikePair, Player death/area change).
    static DoubleStrikeMomentumState? CurrentDoubleStrikeMomentum(Player player, double now)
    {
        if (!DoubleStrikeMomentum.TryGetValue(player, out var state)) return null;
        if (state.Area != player.Area || state.Epoch != player.ProjectileEpoch || state.Walk != player.Walk
            || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || state.Travel != player.Walk.ObserveTravel(now) || player.Walk.Moving(now))
            return null;
        return state;
    }

    static DoubleStrikeMomentumState? RefreshDoubleStrikeMomentum(Player player, double now)
    {
        if (!DoubleStrikeMomentum.TryGetValue(player, out var state)) return null;
        if (CurrentDoubleStrikeMomentum(player, now) is null)
        {
            ClearDoubleStrikeMomentum(player);
            return null;
        }
        return state;
    }

    static void ClearDoubleStrikeMomentum(Player player)
    {
        if (!DoubleStrikeMomentum.TryGetValue(player, out var state)) return;
        DoubleStrikeMomentum.Remove(player);
        if (state.Stages > 0)
        {
            if (state.Area == player.Area) ShowDoubleStrikeStages(player, 0);
            else
            {
                player.PlayerSkillsCache = null;
                SkillDynamic.MarkChanged(player, SkillDynamicKey.DoubleStrikeStages);
            }
        }
    }

    internal static long DoubleStrikeStagesToken(Player player, double now) => CurrentDoubleStrikeMomentum(player, now)?.Stages ?? 0;

    static int DoubleStrikeStageCount(Player player, double now)
    {
        int stages = CurrentDoubleStrikeMomentum(player, now)?.Stages ?? 0;
        if (SkillDynamic.Tracker is not null) SkillDynamic.Record(SkillDynamicKey.DoubleStrikeStages, stages);
        return stages;
    }

    static void BeginDoubleStrikePair(Player player, int maximum, double now)
    {
        var state = RefreshDoubleStrikeMomentum(player, now) ?? DoubleStrikeMomentum.GetValue(player, owner => new(owner, now));
        int next = Math.Min(maximum, state.Stages + 1);
        if (state.Stages == next) return;
        state.Stages = next;
        ShowDoubleStrikeStages(player, next);
    }

    static DoubleStrikePairs? BeginDoubleStrikeUse(Player player, ushort skillId, SupportedGem gem,
        ushort sequence, double swingAt, double previousDeadline)
    {
        int maximum = gem.Stats.GetValueOrDefault(Stat.DoubleStrikeMaxStages);
        if (maximum <= 0 || gem.Stats.GetValueOrDefault(Stat.DoubleStrikeAttackSpeedPlusPctFinalPerStage) == 0)
            return null;
        maximum = Math.Min(ushort.MaxValue, maximum);
        double now = AreaTime(player);
        int stages = DoubleStrikeStageCount(player, now);
        var hand = AttackHandFor(player, skillId, sequence);
        var durations = new double[1 + MeleeAttackRepeats(player, skillId)];
        for (int pair = 0; pair < durations.Length; pair++)
        {
            int paidStages = Math.Min(maximum, stages + pair + 1);
            durations[pair] = pair > 0 && paidStages == Math.Min(maximum, stages + pair) ? durations[pair - 1]
                : AttackSecondsForHand(player, skillId, hand, startingPair: false, doubleStrikeStages: paidStages);
        }
        BeginDoubleStrikePair(player, maximum, now);
        ReserveVariableMeleeRepeats(player, Math.Max(swingAt, previousDeadline), durations);
        return new(swingAt, durations, maximum);
    }
}
