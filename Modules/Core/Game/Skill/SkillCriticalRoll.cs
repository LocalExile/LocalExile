

/// <summary>One action's critical roll, shared by all of its hits. Luck is captured when the action is admitted;
/// chance and prohibition are evaluated per hit. The caller serializes access under the connection's monster lock.
/// Random values are allocated lazily so cancelled/missed/prohibited contacts consume no critical randomness.
/// That allocation order is local policy, not a claim about the official server's random-number stream.</summary>
public sealed class SkillCriticalRoll(int extraRolls, bool stable)
{
    public SkillCriticalRoll(int extraRolls) : this(extraRolls, stable: false) { }

    int? value;
    int? bifurcatedValue;
    internal bool Forced { get; set; }
    internal bool AmbushExerted { get; private set; }
    internal int AmbushBaseCrit { get; private set; }
    internal int AmbushCritMultiplier { get; private set; }
    internal bool GrantedPowerChargeOnCritical { get; set; }
    internal List<Game.CorruptingCryBlood>? CorruptingCryExerts { get; set; }
    internal bool MirageWarcryExerted { get; set; }

    internal void SetAmbush(int baseCrit, int multiplier)
    {
        AmbushExerted = true;
        AmbushBaseCrit = baseCrit;
        AmbushCritMultiplier = multiplier;
    }

    internal SkillCriticalRoll Independent() => new(extraRolls, stable);

    public bool Check(int chancePerMyriad, Random random) => Check(chancePerMyriad, random, stable: false);

    public bool Check(int chancePerMyriad, Random random, bool stable)
    {
        return chancePerMyriad > 0 && (value ??= Draw(random, stable)) < Math.Min(chancePerMyriad, 10_000);
    }

    public bool CheckSecond(int chancePerMyriad, Random random) => CheckSecond(chancePerMyriad, random, stable: false);

    public bool CheckSecond(int chancePerMyriad, Random random, bool stable) =>
        chancePerMyriad > 0 && (bifurcatedValue ??= Draw(random, stable)) < Math.Min(chancePerMyriad, 10_000);

    int Draw(Random random, bool stableOverride)
    {
        int first = random.Next(10_000);
        if (extraRolls == 0) return first;
        if (stable || stableOverride)
            return GameServer.Core.World.RandomRolls.Median(first, random.Next(10_000), random.Next(10_000));
        return extraRolls > 0 ? Math.Min(first, random.Next(10_000)) : Math.Max(first, random.Next(10_000));
    }
}
