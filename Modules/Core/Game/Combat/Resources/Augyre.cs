public static partial class Game
{
    static readonly RuleTable<Player, EquipmentRotation> AugyreRotations = new();

    static void AddAugyreStats(Player player, Dictionary<uint, int> sources)
    {
        const double interval = 16, duration = 8;
        if (ReconcileEquipmentRotation(player, sources, Stat.ElementalOverloadRotationActive, AugyreRotations) is { } rotation)
        {
            double now = ResourceEffectsTime(player), elapsed = rotation.Elapsed(now);
            double within = elapsed % interval;
            bool overload = elapsed >= interval && within < duration;
            if (overload) sources[Stat.KeystoneElementalOverload] = 1;
            StatsChangeAt(now + (overload ? duration : interval) - within, () => ResourceEffectsTime(player));
        }
        if (sources.GetValueOrDefault(Stat.GainResoluteTechniqueWhileDoNotHaveElementalOverload) != 0
            && !HasElementalOverload(sources))
        {
            sources[Stat.ResoluteTechnique] = 1;
            sources[Stat.GlobalCannotCrit] = 1;
        }
    }
}
