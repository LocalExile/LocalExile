using GameServer.Core.World;

public static partial class Game
{
    internal readonly record struct CorruptingCryBlood(ushort Skill, int Stacks, double Dps, double Duration, KillLootSupport Loot);

    static CorruptingCryBlood? ReleaseCorruptingCryLocked(Player player, ushort skill, int effect, string effectId,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> playerStats,
        (int X, int Y) centre, int radius, double now)
    {
        int Own(uint key) => own.GetValueOrDefault(key);
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int baseDuration = Own(Stat.SupportCorruptingCryWarcryAndFirstExertedAttackAppliesCorruptedBloodForXMs);
        var cry = CryOf(player);
        if (baseDuration <= 0)
        {
            cry.CorruptingCries?.Remove(effectId);
            return null;
        }
        double dps = CorruptedBloodDps(player, playerStats, own,
            Own(Stat.SupportCorruptingCryCorruptedBloodBasePhysicalDamageToDealPerMinute), now);
        double duration = SkillDurationModifiers.Seconds(baseDuration, Player, Own, DurationKinds(player, effect))
            * SkillDurationModifiers.CallToArmsMore(Player);
        if (dps <= 0 || duration <= 0)
        {
            cry.CorruptingCries?.Remove(effectId);
            return null;
        }

        var loot = KillLootSupport.Read(own);
        int stacks = Own(Stat.SupportCorruptingCryWarcryAppliesXStacksOfCorruptedBlood);
        if (stacks > 0)
        {
            foreach (var (id, target) in player.Area.MonstersNear(centre, radius))
                if (CanInflictAreaCorruptedBlood(target) && Dist(centre, target.Walk.Position(now)) <= radius)
                    ApplyMonsterCorruptedBloodLocked(player, id, target, skill, stacks, dps, duration, now, loot);
        }

        int exertedStacks = Own(Stat.SupportCorruptingCryExertedAttackAppliesXStacksOfCorruptedBloodOnFirstHit);
        var firstHit = new CorruptingCryBlood(skill, exertedStacks, dps, duration, loot);
        if (exertedStacks > 0 && IsGeneralsCryEffect(effectId)) return firstHit;
        if (exertedStacks > 0 && CorruptingCryExerts(cry, effectId, strike: true, slam: true))
            (cry.CorruptingCries ??= new(StringComparer.Ordinal))[effectId] = firstHit;
        else
            cry.CorruptingCries?.Remove(effectId);
        return null;
    }

    static bool CorruptingCryExerts(CryRuntime cry, string effect, bool strike, bool slam) => effect switch
    {
        "IntimidatingCry" => cry.Exerts > 0,
        "SeismicCry" => slam && cry.SeismicExerts > 0,
        "AncestralCry" => strike && cry.AncestralExerts > 0,
        "RallyingCry" => cry.RallyingExerts > 0,
        "InfernalCry" => cry.InfernalExerts > 0,
        "BattlemagesCry" => cry.BattlemagesExerts > 0,
        _ => false,
    };

    static void CaptureCorruptingCryExertion(CryRuntime cry, SkillCriticalRoll attack, bool strike, bool slam)
    {
        if (cry.CorruptingCries is not { Count: > 0 } sources || attack.CorruptingCryExerts is not null) return;
        foreach (var (effect, source) in sources)
            if (CorruptingCryExerts(cry, effect, strike, slam))
                (attack.CorruptingCryExerts ??= []).Add(source);
    }

    static void ApplyCorruptingCryExertionLocked(Player player, SkillCriticalRoll? attack, uint id, SpawnedMonster target, double now)
    {
        if (attack?.CorruptingCryExerts is not { } sources || !target.Hostile) return;
        attack.CorruptingCryExerts = null;
        if (!CanInflictAreaCorruptedBlood(target)) return;
        foreach (var source in sources)
            ApplyMonsterCorruptedBloodLocked(player, id, target, source.Skill, source.Stacks, source.Dps, source.Duration, now, source.Loot);
    }
}
