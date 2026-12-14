public static partial class Game
{
    static readonly RuleTable<Player, EquipmentRotation> SingleConfluxRotations = new();

    // Scavenger's Leadership's Price: Scorching, Brittle and Sapping Conflux while the two highest Attributes are equal.
    static void AddAlternateConfluxStats(Player player, Dictionary<uint, int> sources)
    {
        if (sources.GetValueOrDefault(Stat.GainScorchingSappingBrittleConfluxesWhileTwoHighestAttributesEqual) == 0) return;
        int[] attributes = [player.Pools.Strength, player.Pools.Dexterity, player.Pools.Intelligence];
        Array.Sort(attributes);
        if (attributes[2] <= 0 || attributes[2] != attributes[1]) return;
        foreach (var ailment in AlternateAilments)
        {
            sources[Stat.Of($"all_damage_can_{ailment.Can}")] = 1;
            sources[ailment.Always] = 1;
        }
    }

    static void AddSingleConfluxStats(Player player, Dictionary<uint, int> sources)
    {
        const uint source = Stat.GainSingleConfluxFor3SecondsEvery8Seconds;
        if (ReconcileEquipmentRotation(player, sources, source, SingleConfluxRotations) is not { } rotation
            || !rotation.PeriodActive(player, interval: 8, duration: 3)) return;
        switch (sources.GetValueOrDefault(source))
        {
            case 1:
                sources[Stat.VirtualHasChillingConflux] = sources[Stat.AllDamageCanChill] = 1;
                break;
            case 2:
                sources[Stat.VirtualHasShockingConflux] = sources[Stat.AllDamageCanShock] = 1;
                sources[Stat.ChanceToShockPct] = Math.Max(100, sources.GetValueOrDefault(Stat.ChanceToShockPct));
                break;
            case 3:
                sources[Stat.VirtualHasIgnitingConflux] = sources[Stat.AllDamageCanIgnite] = 1;
                sources[Stat.BaseChanceToIgnitePct] = Math.Max(100, sources.GetValueOrDefault(Stat.BaseChanceToIgnitePct));
                break;
        }
    }
}
