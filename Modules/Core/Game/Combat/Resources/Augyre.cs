public static partial class Game
{
    static readonly RuleTable<Player, EquipmentRotation> AugyreRotations = new();

    const double AugyreInterval = 16, AugyreDuration = 8;

    static bool AugyreCriticalWindowActive(Player player) =>
        AugyreRotations.TryGetValue(player, out var rotation) && rotation.Current(player)
            && rotation.PeriodActiveAt(ResourceEffectsTime(player), AugyreInterval, AugyreDuration);

    static void AddAugyreStats(Player player, Dictionary<uint, int> sources)
    {
        if (ReconcileEquipmentRotation(player, sources, Stat.ElementalOverloadRotationActive, AugyreRotations) is { } rotation
            && rotation.PeriodActive(player, AugyreInterval, AugyreDuration))
            sources[Stat.KeystoneElementalOverload] = 1;
        if (sources.GetValueOrDefault(Stat.GainResoluteTechniqueWhileDoNotHaveElementalOverload) != 0
            && !HasElementalOverload(sources))
        {
            sources[Stat.ResoluteTechnique] = 1;
            sources[Stat.GlobalCannotCrit] = 1;
        }
    }
}
