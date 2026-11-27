public static partial class Game
{
    static readonly RuleTable<Player, EquipmentRotation> MalachaiRotations = new();
    static readonly uint[] MalachaiHitChargeStats =
    [
        Stat.AddEnduranceChargeOnSkillHitPct, Stat.AddFrenzyChargeOnSkillHitPct, Stat.AddPowerChargeOnSkillHitPct,
    ];

    static void AddMalachaiMarkStats(Player player, Dictionary<uint, int> sources)
    {
        if (ReconcileEquipmentRotation(player, sources, Stat.ThaumaturgyRotationActive, MalachaiRotations) is not { } rotation)
            return;
        const double period = 6;
        double now = ResourceEffectsTime(player);
        double elapsed = rotation.Elapsed(now);
        int phase = (int)(elapsed / period % MalachaiHitChargeStats.Length);
        uint chance = MalachaiHitChargeStats[phase];
        sources[chance] = ActorScale.Saturate((long)sources.GetValueOrDefault(chance) + 10);
        StatsChangeAt(now + period - elapsed % period, () => ResourceEffectsTime(player));
    }
}
