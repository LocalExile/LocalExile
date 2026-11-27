public static partial class Game
{
    // Both Necromancer notables check six metres around the caster and count a maximum of ten corpses.
    const int NecromancerCorpseRadius = 60, NecromancerCorpseLimit = 10;

    sealed class CorpseAuraSample
    {
        public GameArea? Area;
        public double At = double.NegativeInfinity;
        public (int X, int Y) Position;
        public int Count;
    }

    static readonly RuleTable<Player, CorpseAuraSample> CorpseAuraSamples = new();

    static int NearbyNecromancerCorpses(Player caster, (int X, int Y) position, double now)
    {
        var sample = CorpseAuraSamples.GetOrCreateValue(caster);
        if (sample.Area == caster.Area && sample.At == now && sample.Position == position) return sample.Count;
        // Corpses stop blocking movement and can be absent from the living-monster grid.
        int count = 0;
        foreach (var corpse in caster.Area.Monsters.Values)
            if (IsCorpse(corpse) && !corpse.Ailments.Shattered
                && Dist(corpse.Walk.Position(now), position) <= NecromancerCorpseRadius && ++count == NecromancerCorpseLimit)
                break;
        sample.Area = caster.Area;
        sample.At = now;
        sample.Position = position;
        return sample.Count = count;
    }

    sealed class CorpsewalkerCount
    {
        public GameArea? Area;
        public int Nearby;
    }

    static readonly RuleTable<Player, CorpsewalkerCount> CorpsewalkerCounts = new();

    public static async Task TickCorpsewalker(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        var stats = player.StatSourcesCache?.Sources;
        int count = 0;
        if (stats is not null && player.PlayerLife > 0 && !InTown(player)
            && (stats.GetValueOrDefault(Stat.MovementSpeedPlusPctPerNearbyCorpse) != 0
                || stats.GetValueOrDefault(Stat.LifeRegenerationPerMinutePerNearbyCorpse) != 0))
        {
            double now = AreaTime(player);
            var here = player.Walk.Position(now);
            foreach (var corpse in player.Area.Monsters.Values)
                if (IsCorpse(corpse) && !corpse.Ailments.Shattered && Dist(corpse.Walk.Position(now), here) <= NecromancerCorpseRadius)
                    count++;
        }
        if (count == 0 && !CorpsewalkerCounts.TryGetValue(player, out _)) return;
        var state = CorpsewalkerCounts.GetOrCreateValue(player);
        if (state.Area == player.Area && state.Nearby == count) return;
        state.Area = player.Area;
        state.Nearby = count;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
        await SendCharacterStats(player, PlayerStatChange.Sources);
    }

    static void AddCorpsewalkerStats(Player player, Dictionary<uint, int> stats)
    {
        if (!CorpsewalkerCounts.TryGetValue(player, out var state) || state.Area != player.Area || state.Nearby == 0) return;
        Add(Stat.MovementSpeedPlusPctPerNearbyCorpse, Stat.BaseMovementVelocityPlusPct);
        Add(Stat.LifeRegenerationPerMinutePerNearbyCorpse, Stat.BaseLifeRegenerationRatePerMinute);

        void Add(uint input, uint output)
        {
            if (stats.GetValueOrDefault(input) is var perCorpse and not 0)
                stats[output] = ActorScale.Saturate((long)stats.GetValueOrDefault(output) + (long)perCorpse * state.Nearby);
        }
    }

    static void AddMinionNecromancerCorpseAuras(Player owner, GolemState.Golem minion,
        Dictionary<uint, int> received, double now)
    {
        var position = minion.Monster.Walk.Position(now);
        int damage = 0, energyShield = 0, mana = 0;
        Apply(owner);
        foreach (var peer in owner.Instance.PlayersExcept(owner.Id)) Apply(peer);
        Add(Stat.DamagePlusPctFinalFromNecromancerAura, damage);
        Add(Stat.BaseEnergyShieldRegenerationRatePerMinutePct, energyShield);
        Add(Stat.BaseManaRegenerationRatePerMinute, mana);

        void Apply(Player caster)
        {
            if (caster.Closed || caster.LeavingArea || caster.PlayerLife == 0 || InTown(caster)) return;
            var from = caster.Walk.Position(now);
            if (Dist(from, position) > NecromancerCorpseRadius) return;
            var stats = StatSourceValues(caster);
            int more = stats.GetValueOrDefault(Stat.NecromancerDamagePlusPctFinalForYouAndAlliesWithNearbyCorpse);
            int perCorpse = stats.GetValueOrDefault(Stat.DamagePlusPctFinalToYouAndNearbyAlliesPerNearbyCorpsesUpTo10Pct);
            int shield = stats.GetValueOrDefault(Stat.NecromancerEnergyShieldRegenerationRatePerMinutePctForYouAndAlliesPerNearbyCorpse);
            int manaRate = stats.GetValueOrDefault(Stat.NecromancerManaRegenerationRatePerMinuteForYouAndAlliesPerNearbyCorpse);
            if (more == 0 && perCorpse == 0 && shield == 0 && manaRate == 0) return;
            int count = NearbyNecromancerCorpses(caster, from, now);
            if (count == 0) return;
            damage = Math.Max(damage, Math.Max(more, (int)Math.Clamp((long)perCorpse * count, 0, 10)));
            energyShield = Math.Max(energyShield, ActorScale.Saturate((long)shield * count));
            mana = Math.Max(mana, ActorScale.Saturate((long)manaRate * count));
        }

        void Add(uint stat, int value)
        {
            if (value > 0) received[stat] = ActorScale.Saturate((long)received.GetValueOrDefault(stat) + value);
        }
    }

    static double MinionNecromancerCorpseDamage(MonsterModEffects effects) =>
        Math.Max(0, 1 + effects[Stat.DamagePlusPctFinalFromNecromancerAura] / 100d);
}