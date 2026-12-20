using GameServer.Core.World;

public static partial class Game
{
    public static double ReservationHitTakenFactor(Player player, SpawnedMonster source, double now) =>
        ReservationHitTakenFactor(player, source, now, null);

    static double ReservationHitTakenFactor(Player player, SpawnedMonster source, double now, Func<uint, int>? stat)
    {
        var flesh = player.Auras.Values.FirstOrDefault(a => a.EffectId == "FleshAndStone" && a.Stance == "Sand" && a.AffectsSelf);
        if (flesh is null) return 1;
        int area = stat?.Invoke(Stat.FleshAndStoneAreaOfEffectPlusPct) ?? PlayerStat(player, Stat.FleshAndStoneAreaOfEffectPlusPct);
        double radius = FleshAndStoneRadius(player, flesh, area);
        int effect = stat?.Invoke(Stat.BuffEffectOnSelfPlusPct) ?? PlayerStat(player, Stat.BuffEffectOnSelfPlusPct);
        double reduction = AuraCatalog.FleshAndStoneDamageReduction(flesh, effect, SkillsFor(player), Stats);
        return Math.Max(0, 1 + reduction * AuraCatalog.DistanceEffect(
            Dist(source.Walk.Position(now), player.Walk.Position(now)), radius) / 100.0);
    }

    static int FleshAndStoneRadius(Player player, AuraCatalog.Aura flesh, int skillAreaPct) =>
        AuraRadius.Of(flesh, player.Pools.AuraAreaPct + skillAreaPct, SkillsFor(player), Stats);

    public static double ReservationTypedHitTakenFactor(Player player, DamageType type, double now) =>
        ReservationTypedHitTakenFactor(player, type, now, null);

    static double ReservationTypedHitTakenFactor(Player player, DamageType type, double now, Func<uint, int>? stat)
    {
        var arctic = player.Auras.Values.FirstOrDefault(a => a.EffectId == "ArcticArmour");
        if (arctic is null || player.Walk.Moving(now) || type is not (DamageType.Physical or DamageType.Fire)) return 1;
        uint name = type == DamageType.Physical ? Stat.NewArcticArmourPhysicalDamageTakenWhenHitPlusPctFinal
            : Stat.NewArcticArmourFireDamageTakenWhenHitPlusPctFinal;
        int value = SkillsFor(player).EffectStats(arctic.Effect, arctic.Level, arctic.Quality).FirstOrDefault(s => s.Item1 == name).Item2;
        int Get(uint key) => stat?.Invoke(key) ?? PlayerStat(player, key);
        long increased = (long)Get(Stat.ArcticArmourBuffEffectPlusPct) + Get(Stat.BuffEffectOnSelfPlusPct);
        double buffEffect = Math.Max(0, 1 + increased / 100d);
        return Math.Max(0, 1 + value * buffEffect / 100d);
    }
}
