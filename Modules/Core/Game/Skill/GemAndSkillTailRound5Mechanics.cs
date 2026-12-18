public static partial class Game
{
    // stat_descriptions.txt (3.29): _100_ms_cooldown is 0.5 seconds (RuneBlastAltX / Eternal Lab enchant),
    // _150_ms_cooldown is 1.5 seconds (Merciless Lab enchant).
    const double StormbindRuneBlastTeleportCooldownSeconds = 0.5;
    const double StormbindRuneBlastTeleportLongCooldownSeconds = 1.5;

    readonly record struct SupportedGemLevelRule(uint StatKey, string? Tag1, string? Tag2 = null, string? Tag3 = null);

    // Unified matcher for all supported_*_skill_gem_level_+ stats (Awakened & item-granted supports).
    // Tag1 == null marks the unconditional active-skill-gem bonus.
    static readonly SupportedGemLevelRule[] SupportedSkillGemLevelRules =
    [
        new(Stat.SupportedActiveSkillGemLevelPlus, null),
        new(Stat.SupportedElementalSkillGemLevelPlus, "fire", "cold", "lightning"),
        new(Stat.SupportedFireSkillGemLevelPlus, "fire"),
        new(Stat.SupportedColdSkillGemLevelPlus, "cold"),
        new(Stat.SupportedLightningSkillGemLevelPlus, "lightning"),
        new(Stat.SupportedAuraSkillGemLevelPlus, "aura"),
        new(Stat.SupportedCurseSkillGemLevelPlus, "curse", "hex"),
        new(Stat.SupportedStrikeSkillGemLevelPlus, "strike"),
        new(Stat.SupportedPhysicalSkillGemLevelPlus, "physical"),
        new(Stat.SupportedChaosSkillGemLevelPlus, "chaos"),
        new(Stat.SupportedMinionSkillGemLevelPlus, "minion"),
    ];

    static bool MatchesSupportedSkillGemLevelStat(uint statKey, SkillCatalog skills, int gemRow, int gemVariant)
    {
        for (int i = 0; i < SupportedSkillGemLevelRules.Length; i++)
        {
            var rule = SupportedSkillGemLevelRules[i];
            if (rule.StatKey != statKey) continue;
            if (rule.Tag1 is null) return true;
            if (gemRow < 0) return false;
            return skills.GemHasTag(gemRow, gemVariant, rule.Tag1)
                || (rule.Tag2 is not null && skills.GemHasTag(gemRow, gemVariant, rule.Tag2))
                || (rule.Tag3 is not null && skills.GemHasTag(gemRow, gemVariant, rule.Tag3));
        }
        return gemRow >= 0 && Stats.Name(statKey) is { } stat
            && stat.StartsWith("supported_", StringComparison.Ordinal)
            && stat.EndsWith("_skill_gem_level_+", StringComparison.Ordinal)
            && skills.GemHasTag(gemRow, gemVariant, stat["supported_".Length..^"_skill_gem_level_+".Length]);
    }

    /// <summary>Sums all matching <c>supported_*_skill_gem_level_+</c> bonuses across applied supports for an active gem.</summary>
    public static int ResolveSupportedSkillGemLevelBonus(IReadOnlyList<GemSupports.Applied> supports,
        SkillCatalog skills, int gemRow, int gemVariant)
    {
        long total = 0;
        for (int i = 0; i < supports.Count; i++)
        {
            var stats = supports[i].Stats;
            for (int j = 0; j < stats.Count; j++)
            {
                var (key, value) = stats[j];
                if (value != 0 && MatchesSupportedSkillGemLevelStat(key, skills, gemRow, gemVariant))
                    total += value;
            }
        }
        return ActorScale.Saturate(total);
    }

    /// <summary>Returns whether Rune Blast teleports to detonated runes via stat or native transfigured effect.</summary>
    public static bool StormbindRuneBlastTeleports(IReadOnlyDictionary<uint, int> skillStats, string? effectId) =>
        skillStats.GetValueOrDefault(Stat.RuneBlastTeleportsToDetonatedRuneWith100MsCooldown) != 0
        || skillStats.GetValueOrDefault(Stat.RuneBlastTeleportsToDetonatedRuneWith150MsCooldown) != 0
        || effectId == "RuneBlastAltX";

    /// <summary>Returns the teleport cooldown in seconds for Rune Blast (<c>0.5</c>s for the 100ms stat or <c>1.5</c>s for the 150ms stat, per 3.29 stat_descriptions.txt).</summary>
    public static double StormbindRuneBlastTeleportCooldown(IReadOnlyDictionary<uint, int> skillStats) =>
        skillStats.GetValueOrDefault(Stat.RuneBlastTeleportsToDetonatedRuneWith100MsCooldown) == 0
        && skillStats.GetValueOrDefault(Stat.RuneBlastTeleportsToDetonatedRuneWith150MsCooldown) != 0
            ? StormbindRuneBlastTeleportLongCooldownSeconds
            : StormbindRuneBlastTeleportCooldownSeconds;

    /// <summary>Checks the cooldown guard for Rune Blast teleportation with finite-time validation.</summary>
    public static bool CanStormbindRuneBlastTeleport(double now, double lastDetonationAt, bool teleports,
        double cooldownSeconds = StormbindRuneBlastTeleportCooldownSeconds) =>
        teleports && double.IsFinite(now)
        && (!double.IsFinite(lastDetonationAt) || now - lastDetonationAt >= cooldownSeconds);

    /// <summary>Returns whether an expired trap dissipates without triggering via <c>traps_do_not_explode_on_timeout</c>.</summary>
    public static bool TrapSkipsTimeoutExplosion(IReadOnlyDictionary<uint, int> ownStats, string? effectId) =>
        ownStats.GetValueOrDefault(Stat.TrapsDoNotExplodeOnTimeout) != 0
        || effectId is "ConversionTrap" or "BearTrap" or "BearTrapAltX" or "BearTrapAltY" or "BearTrapRoyale" or "BearTrapMercenary";

    /// <summary>Returns whether a minion is prevented from taunting enemies by <c>minions_cannot_taunt_enemies</c>.</summary>
    public static bool MinionCannotTauntEnemies(GolemState.Golem fighter, IReadOnlyDictionary<uint, int> ownStats) =>
        ownStats.GetValueOrDefault(Stat.MinionsCannotTauntEnemies) != 0
        || fighter.Own.GetValueOrDefault(Stat.MinionsCannotTauntEnemies) != 0
        || fighter.Monster.Effects[Stat.MinionsCannotTauntEnemies] != 0
        || GolemStat(fighter.Player, Stat.MinionsCannotTauntEnemies) != 0;

    /// <summary>Computes the Herald of Agony crawler cap from <c>base_number_of_herald_scorpions_allowed</c>.</summary>
    public static int HeraldOfAgonyScorpionLimit(IReadOnlyDictionary<uint, int> gemStats,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        bool hasGem = gemStats.TryGetValue(Stat.BaseNumberOfHeraldScorpionsAllowed, out int gemCap);
        bool hasPlayer = playerStats.TryGetValue(Stat.BaseNumberOfHeraldScorpionsAllowed, out int playerCap);
        long raw = !hasGem && !hasPlayer ? 1L : (long)gemCap + playerCap;
        return SupportedMinionLimit(DarkMonarchLimit("Agony", raw, playerStats), gemStats);
    }

    /// <summary>Returns whether the player may gain Valour, honouring <c>base_can_gain_banner_resource</c>.</summary>
    public static bool CanGainBannerValour(bool hasBannerSource, bool hasActiveBanner,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        bool baseCanGain = playerStats.GetValueOrDefault(Stat.BaseCanGainBannerResource) > 0;
        if (!hasBannerSource && !baseCanGain) return false;
        if (hasActiveBanner)
            return playerStats.GetValueOrDefault(Stat.CanGainBannerResourceWhileBannerIsPlaced) != 0;
        return true;
    }

    /// <summary>Returns additive AoE % from Light Radius when <c>light_radius_increases_apply_to_area_of_effect</c> is set.</summary>
    public static int LightRadiusAreaOfEffectBonusPct(Player player, IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.LightRadiusIncreasesApplyToAreaOfEffect) != 0
            ? AdditiveLightRadiusPct(player, stats)
            : 0;

    /// <summary>Returns the millisecond delta for <c>skill_cooldown_-%</c> (positive values reduce base cooldown).</summary>
    public static int SkillCooldownMinusPctDeltaMs(int currentBaseMs, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> ownStats)
    {
        if (currentBaseMs <= 0) return 0;
        long minusPct = (long)playerStats.GetValueOrDefault(Stat.SkillCooldownMinusPct)
            + ownStats.GetValueOrDefault(Stat.SkillCooldownMinusPct);
        if (minusPct == 0) return 0;
        double scale = Math.Max(0.0, 1.0 - minusPct / 100.0);
        int targetMs = (int)Math.Clamp(Math.Round(currentBaseMs * scale), 0, int.MaxValue);
        return targetMs - currentBaseMs;
    }

    /// <summary>Returns Physical-as-Extra-Fire % granted by a living in-range Ancestral Blademaster totem.</summary>
    public static int SlashAncestorTotemPhysicalAddedAsFirePct(Player player, IReadOnlyDictionary<uint, int> playerStats,
        double now)
    {
        if (!double.IsFinite(now) || player.PlayerLife == 0) return 0;
        int enchantBonus = playerStats.GetValueOrDefault(Stat.SlashAncestorTotemGrantOwnerPhysicalDamageAddedAsFirePlusPct);
        var ownerAt = player.Walk.Position(now);
        int best = 0;
        foreach (var totem in player.Totems.All)
        {
            if (!totem.Alive(now) || !TotemSources.TryGetValue(totem, out var source)) continue;
            int grant = GolemStat(source.Skill.Stats, Stat.SlashAncestorTotemGrantOwnerPhysicalDamageAddedAsFirePlusPct);
            if (grant <= 0) continue;
            int range = ResolveAncestorTotemActivationRange(source.Skill.Stats);
            if (range > 0 && Dist(totem.At, ownerAt) > range
                && !InZone(player, player.Id, TotemAuraZones, totem.Id, player.Id))
                continue;
            int total = ActorScale.Saturate((long)grant + enchantBonus);
            if (total > best) best = total;
            StatsChangeIn(totem.Until - now);
        }
        return best;
    }

    static double TauntedNonTargetDamageFactor(int statPct) =>
        statPct == 0 ? 1.0 : Math.Max(0.0, 1.0 + statPct / 100.0);

    /// <summary>Extra damage factor when a taunted monster hits a player who is not its taunter.</summary>
    public static double TauntedEnemyNonTauntTargetFactor(Player targetPlayer, SpawnedMonster attacker, double now)
    {
        if (!double.IsFinite(now)) return 1.0;
        int monsterStat = attacker.Effects[Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget];
        if (attacker.TauntedUntil > now && attacker.TauntingPlayerId is uint sourceId && sourceId != targetPlayer.Id
            && TauntingPlayer(targetPlayer, sourceId) is { } taunter)
        {
            int pct = ActorScale.Saturate((long)PlayerStat(taunter, Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget)
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        if (ActiveCompanionTaunter(targetPlayer, attacker, now) is { } companion)
        {
            int pct = ActorScale.Saturate((long)companion.Monster.Effects[Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget]
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        if (ActiveMinionTaunter(targetPlayer, attacker.ObjectId, attacker, now) is { } minion)
        {
            int pct = ActorScale.Saturate((long)minion.Monster.Effects[Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget]
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        if (DecoyTarget(attacker, now) is not null)
        {
            int pct = ActorScale.Saturate((long)PlayerStat(targetPlayer, Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget)
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        return 1.0;
    }

    /// <summary>Extra damage factor when a taunted monster hits a minion that is not its taunter.</summary>
    public static double TauntedEnemyNonTauntTargetFactorForMinion(Player owner, uint attackerId, SpawnedMonster attacker,
        GolemState.Golem targetMinion, double now)
    {
        if (!double.IsFinite(now)) return 1.0;
        int monsterStat = attacker.Effects[Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget];
        if (attacker.TauntedUntil > now && attacker.TauntingPlayerId is uint sourceId
            && TauntingPlayer(owner, sourceId) is { } taunter)
        {
            int pct = ActorScale.Saturate((long)PlayerStat(taunter, Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget)
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        if (ActiveCompanionTaunter(owner, attacker, now) is { } companion)
        {
            int pct = ActorScale.Saturate((long)companion.Monster.Effects[Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget]
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        if (DecoyTarget(attacker, now) is not null)
        {
            int pct = ActorScale.Saturate((long)PlayerStat(owner, Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget)
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        var minionTaunter = ActiveMinionTaunter(owner, attackerId, attacker, now);
        if (minionTaunter is not null && !ReferenceEquals(minionTaunter, targetMinion))
        {
            int pct = ActorScale.Saturate((long)minionTaunter.Monster.Effects[Stat.TauntedEnemiesDamagePlusPctFinalVsNonTauntTarget]
                + monsterStat);
            return TauntedNonTargetDamageFactor(pct);
        }
        return 1.0;
    }

    /// <summary>More Damage over Time multiplier from <c>trickster_damage_over_time_+%_final</c> (Pandemic).</summary>
    public static double TricksterDamageOverTimeMore(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.TricksterDamageOverTimePlusPctFinal) is int pct and not 0
            ? Math.Max(0.0, 1.0 + pct / 100.0) : 1.0;
}
