public static partial class Game
{
    // The native Indigon description caps increased Spell Damage at 2000%; reductions and cost increases are uncapped.
    // Generic recent-amount folding already adds the contribution. Limit only that contribution, retaining other
    // Spell Damage. The qualified raw item sum and passive inputs are already available at this cache-miss boundary.
    static void ApplyRecentManaDamageCap(Dictionary<uint, int> stats, IReadOnlyDictionary<uint, int> items,
        IReadOnlyDictionary<uint, int> passives, IReadOnlyDictionary<string, long> amounts)
    {
        uint key = Stat.SpellDamagePlusPctPer200ManaSpentRecently;
        long coefficient = (long)items.GetValueOrDefault(key) + passives.GetValueOrDefault(key);
        if (coefficient <= 0) return;
        long spent = Math.Max(0, amounts.GetValueOrDefault(StatConditions.SpentMana));
        int contribution = (int)Int128.Clamp((Int128)coefficient * (spent / 200), 0, int.MaxValue);
        if (contribution > 2000)
            stats[Stat.SpellDamagePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.SpellDamagePlusPct)
                - (contribution - 2000));
    }
}
