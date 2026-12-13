public static partial class Game
{
    [Flags]
    public enum GroundContact : byte { None = 0, Burning = 1, Chilled = 2, Shocked = 4 }

    public enum GroundContactSource { MonsterSkill, Essence, Strongbox }

    sealed class GroundContacts(GameArea area)
    {
        public GameArea Area { get; } = area;
        public GroundContact[] BySource { get; } = new GroundContact[3];
        public GroundContact Combined => BySource[0] | BySource[1] | BySource[2];
    }

    static readonly RuleTable<Player, GroundContacts> GroundContactsByPlayer = new();

    public static bool HasGroundContact(Player player, GroundContactSource source) =>
        GroundContactsByPlayer.TryGetValue(player, out var state) && ReferenceEquals(state.Area, player.Area)
        && state.BySource[(int)source] != GroundContact.None;

    public static void SetGroundContact(Player player, GroundContactSource source, GroundContact contact)
    {
        if (!GroundContactsByPlayer.TryGetValue(player, out var state) || !ReferenceEquals(state.Area, player.Area))
        {
            if (contact == GroundContact.None) return;
            GroundContactsByPlayer.Remove(player);
            state = GroundContactsByPlayer.GetValue(player, p => new(p.Area));
        }
        int index = (int)source;
        if (state.BySource[index] == contact) return;
        var previous = state.Combined;
        state.BySource[index] = contact;
        var changed = previous ^ state.Combined;
        if (changed == GroundContact.None) return;
        var stats = PlayerStatValues(player);
        if (((changed & GroundContact.Burning) != 0 && stats.GetValueOrDefault(Stat.DamagePlusPctWhenOnBurningGround) != 0)
            || ((changed & GroundContact.Chilled) != 0 && (stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePctWhenOnChilledGround) != 0
                || stats.GetValueOrDefault(Stat.ChillEffectIsReversedWhenOnChilledGround) != 0))
            || ((changed & GroundContact.Shocked) != 0 && stats.GetValueOrDefault(Stat.MovementVelocityPlusPctWhenOnShockedGround) != 0)
            || stats.GetValueOrDefault(Stat.MovementSpeedPlusPctWhileOnBurningChilledShockedGround) != 0)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            RecomputePoolsAndSpeed(player);
        }
    }

    static void AddGroundContactStats(Player player, Dictionary<uint, int> stats)
    {
        if (!GroundContactsByPlayer.TryGetValue(player, out var state) || !ReferenceEquals(state.Area, player.Area)) return;
        var contact = state.Combined;
        void Add(GroundContact kind, uint condition, uint target)
        {
            if ((contact & kind) != 0 && stats.GetValueOrDefault(condition) is int amount and not 0)
                stats[target] = ActorScale.Saturate((long)stats.GetValueOrDefault(target) + amount);
        }
        Add(GroundContact.Burning, Stat.DamagePlusPctWhenOnBurningGround, Stat.DamagePlusPct);
        Add(GroundContact.Chilled, Stat.LifeRegenerationRatePerMinutePctWhenOnChilledGround, Stat.LifeRegenerationRatePerMinutePct);
        Add(GroundContact.Shocked, Stat.MovementVelocityPlusPctWhenOnShockedGround, Stat.BaseMovementVelocityPlusPct);
        if (contact != GroundContact.None
            && stats.GetValueOrDefault(Stat.MovementSpeedPlusPctWhileOnBurningChilledShockedGround) is int eleGroundMove and not 0)
            stats[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + eleGroundMove);
        if ((contact & GroundContact.Chilled) != 0 && stats.GetValueOrDefault(Stat.ChillEffectIsReversedWhenOnChilledGround) != 0)
            stats[Stat.ChillEffectIsReversed] = 1;
    }
}
