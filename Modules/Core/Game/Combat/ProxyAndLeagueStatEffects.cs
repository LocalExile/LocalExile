using GameServer.Core.World;

/// <summary>
/// Audited extended combat, proxy, banner, totem, projectile, and warcry stat mechanics
/// wired directly into live stat steps and hit/skill pipelines.
/// </summary>
public static partial class Game
{
    const string KilledTauntedEnemyEvent = "killed_taunted_enemy";

    internal static void RecordTauntedKillLocked(Player player, double now) =>
        player.RecentEvents.Record(KilledTauntedEnemyEvent, now);

    internal static void ApplyExtendedCombatPlayerStats(Player player, StatMap stats, double now)
    {
        if (stats.GetValueOrDefault(Stat.ArmourAndEvasionRatingPlusPctIfKilledATauntedEnemyRecently) is int tauntDef and not 0
            && player.RecentEvents.Happened(KilledTauntedEnemyEvent, now))
            AddTo(stats, Stat.EvasionAndPhysicalDamageReductionRatingPlusPct, tauntDef);
    }

    internal static void ApplyExtendedResistanceAndBlockStats(Player player, StatMap stats, int blockChance)
    {
        int fireRes = Math.Max(0, Resistance(player, DamageType.Fire));
        int coldRes = Math.Max(0, Resistance(player, DamageType.Cold));

        if (stats.GetValueOrDefault(Stat.FireDamagePlusPctPerFireResistanceAbove75) is int fireAbove75 and not 0 && fireRes > 75)
            AddTo(stats, Stat.FireDamagePlusPct, (long)fireAbove75 * (fireRes - 75));
        if (stats.GetValueOrDefault(Stat.ColdDamagePlusPctPerColdResistanceAbove75) is int coldAbove75 and not 0 && coldRes > 75)
            AddTo(stats, Stat.ColdDamagePlusPct, (long)coldAbove75 * (coldRes - 75));
        if (stats.GetValueOrDefault(Stat.ChaosDamageResistancePctPer1PctFireResistance) is int chaosPerFire and not 0 && fireRes > 0)
            AddTo(stats, Stat.BaseChaosDamageResistancePct, (long)chaosPerFire * fireRes);
        if (stats.GetValueOrDefault(Stat.ChaosDamageResistancePctPer1PctColdResistance) is int chaosPerCold and not 0 && coldRes > 0)
            AddTo(stats, Stat.BaseChaosDamageResistancePct, (long)chaosPerCold * coldRes);
        if (stats.GetValueOrDefault(Stat.ColdDamagePlusPctPer1PctBlockChance) is int coldPerBlock and not 0 && blockChance > 0)
            AddTo(stats, Stat.ColdDamagePlusPct, (long)coldPerBlock * blockChance);
    }

    internal static void ApplyGreenSkillGemCooldownSpeed(Dictionary<uint, int> stats, int greenSkillGems)
    {
        if (greenSkillGems <= 0) return;
        int perGreen = stats.GetValueOrDefault(Stat.CooldownSpeedPlusPctPerGreenSkillGem);
        if (perGreen == 0) return;
        stats[Stat.BaseCooldownSpeedPlusPct] = ActorScale.Saturate(
            (long)stats.GetValueOrDefault(Stat.BaseCooldownSpeedPlusPct) + (long)perGreen * greenSkillGems);
    }

    internal static int ExtraBannerReservationEfficiency(string effect, Func<uint, int> get, bool life) =>
        !life && effect is "WarBanner" or "DefianceBanner" or "DreadBanner" or "BloodstainedBanner"
            ? -get(Stat.BannerManaReservationPlusPct)
            : 0;

    internal static bool BannerReservesNoMana(string effect, IReadOnlyDictionary<uint, int> stats) =>
        effect is "WarBanner" or "DefianceBanner" or "DreadBanner" or "BloodstainedBanner"
        && stats.GetValueOrDefault(Stat.BannerSkillsReserveNoMana) != 0;

    internal static int ExtraDominatedLimit(SummonCatalog.Definition definition, IReadOnlyDictionary<uint, int> playerStats) =>
        definition.Family switch
        {
            "DominatingMagic" => Math.Max(0, playerStats.GetValueOrDefault(Stat.AdditionalMaxNumberOfDominatedMagicMonsters)),
            "DominatingRare" => Math.Max(0, playerStats.GetValueOrDefault(Stat.AdditionalMaxNumberOfDominatedRareMonsters)),
            _ => 0,
        };

    internal static int AncestorTotemEsLeechPermyriad(string? effectId, IReadOnlyDictionary<uint, int> ownerStats) =>
        effectId is "AncestorTotemSlash" or "AncestorTotemSlam" or "VaalAncestorTotemSlam"
            ? Math.Max(0, ownerStats.GetValueOrDefault(Stat.AncestorTotemDamageLeechedAsEnergyShieldToYouPermyriad))
            : 0;

    internal static bool AlwaysCritShockedTarget(SpawnedMonster target, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, double now) =>
        (playerStats.GetValueOrDefault(Stat.AlwaysCritShockedEnemies) != 0
            || (skillStats?.GetValueOrDefault(Stat.AlwaysCritShockedEnemies) ?? 0) != 0)
        && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0;

    internal static MonsterIgnites.Settings ApplyPiercingArrowBleedChance(MonsterIgnites.Settings bleed,
        IReadOnlyDictionary<uint, int> playerStats, bool bowAttack, int enemiesPierced)
    {
        if (!bowAttack || enemiesPierced <= 0) return bleed;
        int stacks = playerStats.GetValueOrDefault(Stat.ArrowsThatPierceChanceToBleed25Pct);
        if (stacks <= 0) return bleed;
        int bonus = Math.Clamp(stacks * 25, 0, 100);
        return bleed with
        {
            Chance = Math.Clamp(bleed.Chance + bonus, 0, 100),
            CriticalChance = Math.Clamp(bleed.CriticalChance + bonus, 0, 100),
        };
    }

    internal static int AttachVinesOnHitCount(Func<uint, int> get, Random random)
    {
        int chance = Math.Clamp(get(Stat.AttachVinesToDefenderOnHitPctChance), 0, 100);
        return chance > 0 && RandomRolls.Chance(chance, 100, random) ? 1 : 0;
    }

    internal static int BerserkerWarcryRageGrant(int power, int currentRage, Func<uint, int> get)
    {
        int per5 = get(Stat.BerserkerWarcryGrantXRagePer5PowerWhileLessThan25Rage);
        if (per5 <= 0 || power < 5 || currentRage >= 25) return 0;
        return ActorScale.Saturate((long)(power / 5) * per5);
    }

    internal static void ApplyNonVaalDamageDuringSoulPrevention(SkillCatalog skills, SupportedGem gem, Dictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.HasSoulGainPrevention) == 0) return;
        int bonus = stats.GetValueOrDefault(Stat.DamagePlusPctWithNonVaalSkillsDuringSoulGainPrevention);
        if (bonus == 0) return;
        if (skills.HasType(gem.Effect, "Vaal") || skills.VaalBudget(gem.Effect, gem.Level) is not null) return;
        stats[Stat.DamagePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.DamagePlusPct) + bonus);
    }
}
