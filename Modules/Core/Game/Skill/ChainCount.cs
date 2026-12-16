public static partial class Game
{
    static (int Count, int Range) SpellChains(IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> caster,
        int radius, int additional = 0)
    {
        long Total(uint key) => (long)skill.GetValueOrDefault(key) + caster.GetValueOrDefault(key);
        int chains = FinalChainCount(Total(Stat.NumberOfChains) + additional,
            ActorScale.Saturate(Total(Stat.SupportChainCountPlusPctFinal)));
        return (Math.Min(256, chains), chains == 0 ? 0 : ArcChainRange(radius, Total(Stat.ChainingRangePlusPct)));
    }

    static readonly string[] SkillChainCountFinalInputs = ["chains", "more_pct"];

    public static int FinalChainCount(long chains, int more)
    {
        int code = (int)Math.Clamp(Math.Max(0, chains) * (100m + more) / 100m, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("skill_chain_count_final", code, SkillChainCountFinalInputs, [chains, more]), 0, int.MaxValue);
    }
}
