public static partial class Game
{
    const ushort LifetapSpentRow = 1845; // BuffDefinitions.lifetap_life_spent
    static readonly RuleTable<GolemState.Golem, LifetapState> MinionLifetaps = new();

    static void PresentLifeSpent(Player player, uint actor, int spent)
    {
        if (spent <= 0) player.Area.Buffs.Clear(actor, LifetapSpentRow, actor);
        else player.Area.Buffs.Set(actor, new(LifetapSpentRow, actor, Stacks: (ushort)Math.Min(spent, ushort.MaxValue),
            KeepInstance: true));
    }

    // Pay only for the original action. An echo, a repeat or a hit with no resource cost spends nothing.
    static bool PayMinionLifetap(Player player, GolemState.Golem fighter, GolemState.Ability ability, double now)
    {
        var body = fighter.Monster;
        int mana = ability.Stats.GetValueOrDefault(Stat.BaseManaCost);
        int life = ability.Stats.GetValueOrDefault(Stat.BaseLifeCost);
        if (mana <= 0 && life <= 0) return true;
        var source = SupportedSkill(player, fighter.Source);
        double multiplier = 1;
        foreach (var support in source.Supports)
            multiplier *= support.CostMultiplier / 100d;
        int cost = (int)Math.Clamp(Math.Floor((mana + (double)life) * multiplier), 0, int.MaxValue);
        if (cost == 0) return true;
        if (body.Life <= cost) return false;
        body.Life -= (uint)cost;
        player.Minions.OutputQueue.Add(new([], null, fighter.Id, body, PlayerMinions.OutputKind.Life));
        var state = MinionLifetaps.GetOrCreateValue(fighter);
        int threshold = fighter.Own.GetValueOrDefault(Lifetap.ThresholdStat);
        if (RecordMinionLifeSpent(state, cost, threshold, now, Lifetap.DurationSeconds(fighter.Own)))
            player.Area.Buffs.Set(fighter.Id, new(Lifetap.BuffRow, fighter.Id, U68: Buff.Seconds(state.Until - now)));
        PresentLifeSpent(player, fighter.Id, state.Spent);
        return true;
    }

    internal static bool RecordMinionLifeSpent(LifetapState state, int cost, int threshold, double now, double duration)
    {
        if (cost <= 0 || threshold <= 0) return false;
        state.Spent = ActorScale.Saturate((long)state.Spent + cost);
        if (state.Spent < threshold) return false;
        state.Spent -= threshold;
        state.Gain(now, duration);
        return true;
    }

    static bool ExpireMinionLifetap(Player player, GolemState.Golem fighter, double now)
    {
        if (!MinionLifetaps.TryGetValue(fighter, out var state)) return false;
        if (!Lifetap.Supported(fighter.Own))
        {
            MinionLifetaps.Remove(fighter);
            PresentLifeSpent(player, fighter.Id, 0);
        }
        else if (state.Until == 0 || state.ActiveAt(now)) return false;
        state.Until = 0;
        player.Area.Buffs.Clear(fighter.Id, Lifetap.BuffRow, fighter.Id);
        return true;
    }
}
