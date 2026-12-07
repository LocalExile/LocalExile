public static partial class Game
{
    public const uint MonsterToughness = Stat.MonsterDifficultyTankinessPlusPct;

    internal static MonsterModSet ApplyTitanicCombatModifiers(MonsterModSet mods, MapMods map)
    {
        const string source = "TitanicScarabCombat";
        if (mods.AppliedSources.Contains(source, StringComparer.Ordinal)) return mods;

        int packSize = Math.Max(0, map.PackSize);
        long damage = (long)map.Get(Stat.MapUniqueMonsterDamagePlusPctPerPackSize) * packSize;
        long toughness = map.Get(Stat.MapUniqueMonsterDifficultyTankinessPlusPct)
            + (long)map.Get(Stat.MapUniqueMonsterTankinessPlusPctPerPackSize) * packSize;
        if (damage == 0 && toughness == 0) return mods;

        return mods with
        {
            Effects = mods.Effects.Combine(new Dictionary<uint, int>
            {
                [Stat.DamagePlusPct] = ActorScale.Saturate(damage),
                [MonsterToughness] = ActorScale.Saturate(toughness),
            }),
            AppliedSources = [.. mods.AppliedSources, source],
        };
    }

    // Toughness changes damage taken, not maximum Life (3.25.0 Monster Balance). Its less-damage percentage is
    // rounded before damage: +100 takes 50%, +200 takes 33%. The pinned monster modifiers are all nonnegative.
    public static double MonsterToughnessFactor(MonsterModEffects effects) => MonsterToughnessFactor(effects, 0);

    static double MonsterToughnessFactor(MonsterModEffects effects, int extraToughness)
    {
        long toughness = (long)effects[MonsterToughness] + extraToughness;
        if (toughness == 0) return 1;
        double less = Math.Floor(100 - 10000 / (100d + Math.Max(-99, toughness)) + .5);
        return Math.Max(0, (100 - less) / 100);
    }
}
