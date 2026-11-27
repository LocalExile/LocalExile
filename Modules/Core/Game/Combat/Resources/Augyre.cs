public static partial class Game
{
    static readonly RuleTable<Player, EquipmentRotation> AugyreRotations = new();

    static void AddAugyreStats(Player player, Dictionary<uint, int> sources)
    {
        const double interval = 16, duration = 8;
        if (ReconcileEquipmentRotation(player, sources, Stat.ElementalOverloadRotationActive, AugyreRotations) is { } rotation
            && rotation.PeriodActive(player, interval, duration))
            sources[Stat.KeystoneElementalOverload] = 1;
        if (sources.GetValueOrDefault(Stat.GainResoluteTechniqueWhileDoNotHaveElementalOverload) != 0
            && !HasElementalOverload(sources))
        {
            sources[Stat.ResoluteTechnique] = 1;
            sources[Stat.GlobalCannotCrit] = 1;
        }
    }
}
