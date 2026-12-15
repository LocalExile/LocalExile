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

    static int TauntedKillDefence(Player player, IReadOnlyDictionary<uint, int>? stats, double now) =>
        stats?.GetValueOrDefault(Stat.ArmourAndEvasionRatingPlusPctIfKilledATauntedEnemyRecently) is int bonus and not 0
            && player.RecentEvents.Happened(KilledTauntedEnemyEvent, now) ? bonus : 0;

    internal static void ApplyExtendedResistanceAndBlockStats(Player player, StatMap stats, int blockChance)
    {
        int fireAbove75 = stats.GetValueOrDefault(Stat.FireDamagePlusPctPerFireResistanceAbove75);
        int coldAbove75 = stats.GetValueOrDefault(Stat.ColdDamagePlusPctPerColdResistanceAbove75);

        int lightningAbove75 = stats.GetValueOrDefault(Stat.LightningDamagePlusPctPerLightningResistanceAbove75);
        int elementalAbove75 = stats.GetValueOrDefault(Stat.ElementalDamagePlusPctPerLightningColdFireResistanceAbove75);
        if (fireAbove75 != 0 || coldAbove75 != 0 || lightningAbove75 != 0 || elementalAbove75 != 0)
        {
            int Above75(DamageType type) => Math.Max(75, Math.Min(Resistance(player, type), MaxResistance(player, type))) - 75;
            int fire = Above75(DamageType.Fire), cold = Above75(DamageType.Cold), lightning = Above75(DamageType.Lightning);
            if (fireAbove75 != 0) AddTo(stats, Stat.FireDamagePlusPct, (long)fireAbove75 * fire);
            if (coldAbove75 != 0) AddTo(stats, Stat.ColdDamagePlusPct, (long)coldAbove75 * cold);
            if (lightningAbove75 != 0) AddTo(stats, Stat.LightningDamagePlusPct, (long)lightningAbove75 * lightning);
            if (elementalAbove75 != 0) AddTo(stats, Stat.ElementalDamagePlusPct, (long)elementalAbove75 * (fire + cold + lightning));
            double now = AreaTime(player);
            if (player.RuleAilments.NextExpiry((int)AlternateKind.Scorch, now) is double expiry) StatsChangeIn(expiry - now);
        }
        if (stats.GetValueOrDefault(Stat.ChaosDamageOverTimeMultiplierPlusPer4ChaosResistance) is int chaos and not 0)
        {
            int resistance = Math.Max(0, Math.Min(Resistance(player, DamageType.Chaos), MaxResistance(player, DamageType.Chaos)));
            AddTo(stats, Stat.ChaosDotMultiplierPlus, (long)chaos * (resistance / 4));
        }
        if (stats.GetValueOrDefault(Stat.AttackDamagePlusPctPer5PctBlockChance) is int attack and not 0)
            AddTo(stats, Stat.AttackDamagePlusPct, (long)attack * (blockChance / 5));
        if (stats.GetValueOrDefault(Stat.SpellDamagePlusPctPer5PctSpellBlockChance) is int spell and not 0)
            AddTo(stats, Stat.SpellDamagePlusPct, (long)spell * (Math.Max(0, player.Pools.SpellBlockChance) / 5));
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

    internal static decimal BannerManaFactor(string effect, Func<uint, int> get) =>
        effect is not ("WarBanner" or "DefianceBanner" or "DreadBanner") ? 1m
            : get(Stat.BannerSkillsReserveNoMana) != 0 ? 0m
            : Math.Max(0m, 1m + get(Stat.BannerManaReservationPlusPct) / 100m);

    internal static int ExtraDominatedLimit(SummonCatalog.Definition definition, IReadOnlyDictionary<uint, int> playerStats) =>
        definition.Family switch
        {
            "DominatingMagic" => Math.Max(0, playerStats.GetValueOrDefault(Stat.AdditionalMaxNumberOfDominatedMagicMonsters)),
            "DominatingRare" => Math.Max(0, playerStats.GetValueOrDefault(Stat.AdditionalMaxNumberOfDominatedRareMonsters)),
            _ => 0,
        };

    internal static int AncestorTotemEsLeechPermyriad(string? effectId, IReadOnlyDictionary<uint, int> ownerStats) =>
        effectId is "AncestralProtector" or "AncestralProtectorAltX" or "AncestralProtectorAltY"
            or "AncestralWarchief" or "AncestralWarchiefAltX" or "AncestralWarchiefAltY" or VaalAncestralWarchiefEffect
            ? Math.Max(0, ownerStats.GetValueOrDefault(Stat.AncestorTotemDamageLeechedAsEnergyShieldToYouPermyriad))
            : 0;

    internal static bool AlwaysCritShockedTarget(SpawnedMonster target, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, double now) =>
        (playerStats.GetValueOrDefault(Stat.AlwaysCritShockedEnemies) != 0
            || (skillStats?.GetValueOrDefault(Stat.AlwaysCritShockedEnemies) ?? 0) != 0)
        && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0;

    internal static MonsterIgnites.Settings ApplyPiercingArrowBleedChance(MonsterIgnites.Settings bleed,
        IReadOnlyDictionary<uint, int> playerStats, bool piercingArrow)
    {
        if (!piercingArrow) return bleed;
        int stacks = playerStats.GetValueOrDefault(Stat.ArrowsThatPierceChanceToBleed25Pct);
        if (stacks <= 0) return bleed;
        int bonus = Math.Min(stacks, 4) * 25;
        return bleed with
        {
            Chance = Math.Clamp(bleed.Chance + bonus, 0, 100),
            CriticalChance = Math.Clamp(bleed.CriticalChance + bonus, 0, 100),
        };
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
