

/// <summary>One action's critical roll, shared by all of its hits. Luck is captured when the action is admitted;
/// chance and prohibition are evaluated per hit. The caller serializes access under the connection's monster lock.
/// Random values are allocated lazily so cancelled/missed/prohibited contacts consume no critical randomness.
/// That allocation order is local policy, not a claim about the official server's random-number stream.</summary>
public sealed class SkillCriticalRoll(int extraRolls)
{
    int? value;
    internal CombatSourceContext Source { get; set; } = CombatSourceScope.Current;
    internal Game.CastLifecycle? Cast { get; set; }
    int? bifurcatedValue;
    internal bool Forced { get; set; }
    internal bool AmbushExerted { get; private set; }
    internal int AmbushBaseCrit { get; private set; }
    internal int AmbushCritMultiplier { get; private set; }
    internal bool GrantedPowerChargeOnCritical { get; set; }
    internal List<Game.CorruptingCryBlood>? CorruptingCryExerts { get; set; }

    internal void SetAmbush(int baseCrit, int multiplier)
    {
        AmbushExerted = true;
        AmbushBaseCrit = baseCrit;
        AmbushCritMultiplier = multiplier;
    }

    public bool Check(int chancePerMyriad, Random random)
    {
        return chancePerMyriad > 0 && (value ??= Draw(random)) < Math.Min(chancePerMyriad, 10_000);
    }

    public bool CheckSecond(int chancePerMyriad, Random random) =>
        chancePerMyriad > 0 && (bifurcatedValue ??= Draw(random)) < Math.Min(chancePerMyriad, 10_000);

    int Draw(Random random)
    {
        int first = random.Next(10_000);
        return extraRolls == 0 ? first : extraRolls > 0
            ? Math.Min(first, random.Next(10_000)) : Math.Max(first, random.Next(10_000));
    }
}
