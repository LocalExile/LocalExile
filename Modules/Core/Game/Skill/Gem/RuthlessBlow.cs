using System.Runtime.CompilerServices;

// Ruthless Support (poedb): "Every third Attack with Supported Melee Attacks deals a Ruthless Blow", with 70% more melee
// damage at level 1 and 98% at 20 (support_ruthless_big_hit_damage_+%_final); the third is
// support_ruthless_big_hit_max_count (3). Each supported skill keeps its own count and a use counts whether or not it
// hits (the wiki), so commit at release even on a miss, after cancellation checks.
public static partial class Game
{
    static readonly Store<Player, Dictionary<ushort, int>> RuthlessCounts = new();

    internal readonly record struct RuthlessUse(double HitMore, double AilmentMore, double BaseStunSeconds)
    {
        public static readonly RuthlessUse None = new(1, 1, 0);
        internal Lazy<RuthlessUse>? Pending { get; init; }
        internal RuthlessUse Release() => Pending?.Value ?? this;
    }

    static bool IsRuthlessBlow(Dictionary<ushort, int> counts, ushort skillId, Func<uint, int> skill)
    {
        int max = skill(Stat.SupportRuthlessBigHitMaxCount);
        if (max <= 0) return false;
        int count = counts.GetValueOrDefault(skillId) + 1;
        bool blow = count >= max;
        counts[skillId] = blow ? 0 : count;
        return blow;
    }

    public static double RuthlessBlowMore(Dictionary<ushort, int> counts, ushort skillId, Func<uint, int> skill) =>
        IsRuthlessBlow(counts, skillId, skill) ? Math.Max(0, 1 + skill(Stat.SupportRuthlessBigHitDamagePlusPctFinal) / 100d) : 1;

    public static double RuthlessBlowMore(Player player, ushort skillId, Func<uint, int> skill) =>
        RuthlessBlowMore(RuthlessCounts.GetValue(player, _ => []), skillId, skill);

    // A use may schedule many contacts (Multistrike, Smite, secondary splashes). They share one
    // decision, and dropping every contact before release leaves the counter untouched.
    internal static RuthlessUse CaptureRuthlessUse(Player player, ushort skillId, Func<uint, int> skill) =>
        skill(Stat.SupportRuthlessBigHitMaxCount) <= 0 ? RuthlessUse.None : Defer(player, skillId, skill);

    static RuthlessUse Defer(Player player, ushort skillId, Func<uint, int> skill) => RuthlessUse.None with
    {
        Pending = new(() => CaptureRuthlessUse(RuthlessCounts.GetValue(player, _ => []), skillId, skill))
    };

    static RuthlessUse CaptureRuthlessUse(Dictionary<ushort, int> counts, ushort skillId, Func<uint, int> skill) =>
        IsRuthlessBlow(counts, skillId, skill)
            ? new(Math.Max(0, 1 + skill(Stat.SupportRuthlessBigHitDamagePlusPctFinal) / 100d),
                Math.Max(0, 1 + skill(Stat.SupportRuthlessBlowAilmentDamageFromMeleeHitsPlusPctFinal) / 100d),
                Math.Max(0, skill(Stat.SupportRuthlessBigHitStunBaseDurationOverrideMs)) / 1000d)
            : RuthlessUse.None;
}
