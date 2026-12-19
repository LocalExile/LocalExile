/// <summary>Qualified item coefficients whose inputs are this area's living owned entities.</summary>
public static class OwnedCountItemStats
{
    public const string Totems = "Item.ActiveTotems", Skeletons = "Item.ActiveSkeletons",
        RagingSpirits = "Item.ActiveRagingSpirits", Zombies = "Item.ActiveZombies", Spectres = "Item.ActiveSpectres",
        Phantasms = "Item.ActivePhantasms", TrapsAndMines = "Item.ActiveTrapsAndMines";
    public static readonly (uint Input, string Count, uint[] Outputs)[] Rules =
    [
        (Stat.XArmourPerActiveTotem, Totems, [Stat.BasePhysicalDamageReductionRating]),
        (Stat.MovementVelocityPlusPctPerTotem, Totems, [Stat.BaseMovementVelocityPlusPct]),
        (Stat.DamagePlusPctForEachTrapAndMineActive, TrapsAndMines, [Stat.DamagePlusPct]),
        (Stat.AdditionalAttackBlockPctPerSummonedSkeleton, Skeletons, [Stat.AdditionalBlockPct]),
        (Stat.AttackAndCastSpeedPlusPctPerSummonedRagingSpirit, RagingSpirits, [Stat.AttackSpeedPlusPct, Stat.BaseCastSpeedPlusPct]),
        (Stat.LifeRegenerationRatePerMinutePctPerRaisedZombie, Zombies, [Stat.LifeRegenerationRatePerMinutePct]),
        (Stat.ElementalDamageTakenPlusPctFinalPerRaisedZombie, Zombies, [Stat.ElementalDamageTakenPlusPctFinal]),
        (Stat.ManaRegenerationRatePlusPctPerRaisedSpectre, Spectres, [Stat.ManaRegenerationRatePlusPct]),
        (Stat.SpellDamagePlusPctPerSummonedSkeleton, Skeletons, [Stat.SpellDamagePlusPct]),
        (Stat.AttackDamagePlusPctPerRaisedZombie, Zombies, [Stat.AttackDamagePlusPct]),
        (Stat.GlobalDefencesPlusPctPerRaisedSpectre, Spectres, [Stat.GlobalDefencesPlusPct]),
        (Stat.MovementSpeedPlusPctPerSummonedPhantasm, Phantasms, [Stat.BaseMovementVelocityPlusPct]),
    ];

    public static bool IsCoefficient(uint stat) => Rules.Any(r => r.Input == stat);

    // Captured beside the other condition inputs; consumers reuse this view instead of counting again mid-build.
    public static void Capture(Player player, double totemNow, double minionNow, Dictionary<string, long> measured)
    {
        measured[Totems] = 0;
        measured[TrapsAndMines] = 0;
        measured[Skeletons] = 0;
        measured[RagingSpirits] = 0;
        measured[Zombies] = 0;
        measured[Spectres] = 0;
        measured[Phantasms] = 0;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        int totems = 0;
        foreach (var _ in player.Totems.Living(totemNow)) totems++;
        measured[Totems] = totems;
        measured[TrapsAndMines] = player.Placed.All.Count;
        var minions = player.Minions.All;
        if (minions.Count == 0) return;
        foreach (var minion in minions)
        {
            if (minion.Monster.Dead || minion.Monster.Life == 0 || minionNow >= minion.Until
                || !player.Area.Monsters.TryGetValue(minion.Id, out var held) || !ReferenceEquals(held, minion.Monster)) continue;
            string? key = minion.Kind switch
            {
                "Skeleton" => Skeletons, "RagingSpirit" => RagingSpirits, "Zombie" => Zombies, "Spectre" => Spectres,
                "Phantasm" => Phantasms, _ => null,
            };
            if (key is not null) measured[key]++;
        }
    }

    public static void Apply(Dictionary<uint, int> stats, StatCatalog catalog, IReadOnlyDictionary<string, long>? counts)
    {
        var additions = new Dictionary<uint, long>();
        foreach (var (input, count, outputs) in Rules)
        {
            // The count is read only for a coefficient the character has: an unread count cannot change the result
            // (Game.ReadAmounts).
            long coefficient = input is var key ? stats.GetValueOrDefault(key) : 0;
            if (coefficient == 0) continue;
            long amount = coefficient * Math.Max(0, counts?.GetValueOrDefault(count) ?? 0);
            if (amount == 0) continue;
            foreach (uint target in outputs)
                    additions[target] = additions.GetValueOrDefault(target) + amount;
        }
        foreach (var (key, amount) in additions)
            stats[key] = ActorScale.Saturate(stats.GetValueOrDefault(key) + amount);
    }
}
