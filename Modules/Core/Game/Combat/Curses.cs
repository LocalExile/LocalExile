using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] CurseLimitInputs = ["extra_curses"];

    static readonly HashSet<uint> CurseRecipientStats = [
        Stat.BaseResistAllElementsPct, Stat.BaseFireDamageResistancePct, Stat.BaseColdDamageResistancePct,
        Stat.BaseLightningDamageResistancePct, Stat.BaseChaosDamageResistancePct, Stat.AccuracyRatingPlusPct,
        Stat.EnfeebleDamagePlusPctFinal, Stat.EnfeebleDamagePlusPctVsRareOrUniqueFinal, Stat.PhysicalDamageTakenPlusPct,
        Stat.DamageTakenPlusPctOnLowLife, Stat.DebilitateSelfForXMillisecondsOnHit,
        Stat.TemporalChainsActionSpeedPlusPctFinal, Stat.TemporalChainsActionSpeedPlusPctVsRareOrUniqueFinal,
        Stat.BuffTimePassedPlusPctOtherThanTemporalChains, Stat.ChanceToBeIgnitedPct, Stat.ChanceToBeFrozenPct, Stat.ChanceToBeShockedPct,
        Stat.SelfElementalStatusDurationMinusPct, Stat.BaseSelfIgniteDurationMinusPct, Stat.BaseSelfFreezeDurationMinusPct, Stat.BaseSelfShockDurationMinusPct,
        Stat.ReceiveBleedingChancePctWhenHitByAttack, Stat.EnemyAggravateBleedingOnAttackHitChancePctAgainstSelf,
        Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf, Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf,
        Stat.LifeGrantedWhenKilled, Stat.ManaGrantedWhenKilled, Stat.ChanceToGrantPowerChargeOnDeathPct,
        Stat.ChanceToGrantFrenzyChargeOnDeathPct, Stat.ChanceToGrantEnduranceChargeOnDeathPct,
        Stat.GrantAttackerPowerChargeWhenHitPctChance, Stat.GrantAttackerFrenzyChargeWhenHitPctChance, Stat.GrantAttackerEnduranceChargeWhenHitPctChance,
        Stat.ProjectilesHittingSelfSplitIntoX, Stat.ProjectileDamageTakenPlusPct, Stat.BaseAdditionalPhysicalDamageReductionPct,
        Stat.MinimumAddedPhysicalDamageTaken, Stat.MaximumAddedPhysicalDamageTaken, Stat.LifeGrantedWhenHitByAttacks, Stat.ManaGrantedWhenHitByAttacks,
        Stat.EnemyGrantXRageOnStun, Stat.EnemyChanceToDoubleStunDurationPctVsSelf,
        Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad, Stat.ManaLeechOnAnyDamageWhenHitByAttackPermyriad,
        Stat.PenanceMarkSummonPhantasmsWhenHit, Stat.AlchemistsMarkGrantAttackerXFlaskChargesWhenHitOncePer3s,
        Stat.AlchemistsMarkIgniterCreatesBurningGroundPctIgniteDamage, Stat.AlchemistsMarkPoisonerCreatesCausticGroundPctPoisonDamage
    ];

    const string PacifyEffect = "Pacify";

    public static bool MonsterDamageSuppressed(SpawnedMonster m, double now) =>
        m.HasCurses && m.Curses.DelayedStat(Stat.BaseDealNoDamage, now) > 0;

    static readonly RuleTable<SkillCatalog, IReadOnlyDictionary<uint, int>> TemporalChainsOnHitStats = new();

    // Untimed callers use positive infinity as the sentinel for the current aggregate.
    static int HitCurseStat(SpawnedMonster monster, uint stat, double at) =>
        monster.ExistingCurses is not { } curses || double.IsNaN(at) ? 0
            : double.IsPositiveInfinity(at) ? curses[stat] : curses.StatsAt(at).GetValueOrDefault(stat);

    static int ProjectileCurseStat(SpawnedMonster target, uint stat, double now)
    {
        if (target.ExistingCurses is not { } curses || double.IsNaN(now) || curses[stat] == 0) return 0;
        if (double.IsFinite(now)) curses.Expire(now, rewardSouls: target is { Hostile: true, Dead: false, Life: > 0 });
        return HitCurseStat(target, stat, now);
    }

    public static DamageRange PoachersAddedPhysical(SpawnedMonster target, double now)
    {
        if (target.ExistingCurses is not { } curses || double.IsNaN(now)
            || curses[Stat.MaximumAddedPhysicalDamageTaken] <= 0) return default;
        if (double.IsFinite(now)) curses.Expire(now, rewardSouls: target is { Hostile: true, Dead: false, Life: > 0 });
        var stats = double.IsPositiveInfinity(now) ? curses.Stats : curses.StatsAt(now);
        int max = stats.GetValueOrDefault(Stat.MaximumAddedPhysicalDamageTaken);
        return max <= 0 ? default : new(stats.GetValueOrDefault(Stat.MinimumAddedPhysicalDamageTaken), max);
    }

    static bool ExternalTemporalChains(Player player, string effect) => effect == "TemporalChains"
        && GameEvents.GrantedSkillExecutable.For(player).Any(accept => accept(player, effect));

    static readonly (ChargeType Type, uint Death, uint Hit)[] CurseChargeStats =
    [
        (ChargeType.Power, Stat.ChanceToGrantPowerChargeOnDeathPct, Stat.GrantAttackerPowerChargeWhenHitPctChance),
        (ChargeType.Frenzy, Stat.ChanceToGrantFrenzyChargeOnDeathPct, Stat.GrantAttackerFrenzyChargeWhenHitPctChance),
        (ChargeType.Endurance, Stat.ChanceToGrantEnduranceChargeOnDeathPct, Stat.GrantAttackerEnduranceChargeWhenHitPctChance),
    ];

    static void CaptureDeathCurseStats(SpawnedMonster target, double now)
    {
        if (target.CurseStatsAtDeath is not null || !target.HasCurses) return;
        target.Curses.Expire(now, rewardSouls: target.Hostile);
        // MonsterCurses replaces the composed stats when a curse transfers.
        target.CurseStatsAtDeath = target.Curses.StatsAt(now);
        target.MarkCastersAtDeath ??= target.Curses.All.Values.Where(c => c.Mark && c.IsActiveAt(now))
            .Select(c => c.Caster).ToHashSet();
    }

    static void CurseCharges(Player player, SpawnedMonster target, bool death, double now, GolemState.Golem? fighter = null)
    {
        IReadOnlyDictionary<uint, int>? stats;
        if (death)
        {
            CaptureDeathCurseStats(target, now);
            if (target.HasCurses) GrantHexSoulsLocked(player, target, now);
            stats = target.CurseStatsAtDeath;
        }
        else
        {
            if (!target.HasCurses) return;
            target.Curses.Expire(now, rewardSouls: target is { Hostile: true, Dead: false, Life: > 0 });
            GrantHexSoulsLocked(player, target, now);
            stats = target.Curses.StatsAt(now);
        }
        if (stats is not { Count: > 0 }) return;
        var random = AreaRng(player);
        foreach (var (type, onDeath, onHit) in CurseChargeStats)
            if (RandomRolls.Chance(stats.GetValueOrDefault(death ? onDeath : onHit), 100, random))
            {
                if (fighter is null) ChargesOf(player).Enqueue(new ChargeEvent.Grant(type, 1, "curse"));
                else GrantMinionChargeLocked(player, fighter, type, 1, now);
            }
    }

    static int CurseLimit(Player player, IReadOnlyDictionary<uint, int> playerStats)
    {
        int Get(uint n) => GolemStat(playerStats, n);
        // Anathema: the maximum Power Charges (Character.ot's 3 with the mods), not the raw +N stat.
        if (Get(Stat.HasCurseLimitEqualToMaximumPowerCharges) != 0) return ChargeMaxima.Of(ChargeType.Power, Get);
        int extra = Get(Stat.NumberOfAdditionalCursesAllowed);
        int code = (int)Math.Clamp(1L + extra, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("wave15_curse_limit", code, CurseLimitInputs, [extra], LeagueFor(player)), 0, int.MaxValue);
    }

    public static int CurseRadius(Player player, ushort skill, bool aura, SupportedGem? captured = null, IReadOnlyDictionary<uint, int>? sources = null)
    {
        var gem = captured ?? SupportedSkill(player, skill);
        var area = SkillAreaStats(player, gem.Stats, gem.Effect, sources ?? CharacterPlayerStats(player));
        int Get(uint n) => GolemStat(area, n);
        long increased = (long)Get(SkillArea.BaseIncreased) + Get(Stat.CurseAreaOfEffectPlusPct)
            + (aura ? Get(Stat.CurseAuraSkillAreaOfEffectPlusPct) : 0);
        // Hexes retain their own base radius when Blasphemy converts them to auras.
        return SkillArea.Radius(22,
            n => n == SkillArea.BaseIncreased ? ActorScale.Saturate(increased) : Get(n), spell: true);
    }

    public static bool ApplyCurseLocked(Player player, SpawnedMonster monster, ushort skill, double now, bool aura,
        SupportedGem? captured = null, IReadOnlyDictionary<uint, int>? sources = null)
        => ApplyCurseLocked(player, monster, skill, now, aura, captured, sources, 0, 1);

    static bool ApplyCurseLocked(Player player, SpawnedMonster monster, ushort skill, double now, bool aura,
        SupportedGem? captured, IReadOnlyDictionary<uint, int>? sources, int addedEffect, double effectMultiplier,
        bool fromPlacement = false, MonsterCurses.EndTrigger? endTrigger = null)
    {
        var gem = captured ?? SupportedSkill(player, skill);
        string effect = SkillsFor(player).EffectId(gem.Effect) ?? "";
        if (!gem.RequirementsMet || !ApplyCurseDataLocked(player, monster, skill, effect,
                gem.Stats, now, aura, sources, addedEffect, effectMultiplier, fromPlacement: fromPlacement, endTrigger: endTrigger))
            return false;
        // The item's Decay is separate from the Hex. A non-damaging Hex has base_deal_no_damage.
        if (!aura && !fromPlacement && !CurseCatalog.All[effect].Mark)
            ApplySkillDecayLocked(player, monster.ObjectId, monster, sources ?? CharacterPlayerStats(player), null,
                spell: false, now, new(DecayActor.Player), Stat.DealChaosDamagePerSecondFor8SecondsOnCurse);
        return true;
    }

    static uint HexproofBypass(string effect) => effect switch
    {
        "TemporalChains" => Stat.TemporalChainsIgnoresHexproof,
        "Punishment" => Stat.PunishmentIgnoresHexproof,
        "Enfeeble" => Stat.EnfeebleIgnoresHexproof,
        "Vulnerability" => Stat.VulnerabilityIgnoresHexproof,
        "ElementalWeakness" => Stat.ElementalWeaknessIgnoresHexproof,
        "Flammability" => Stat.FireWeaknessIgnoresHexproof,
        "Frostbite" => Stat.ColdWeaknessIgnoresHexproof,
        "Conductivity" => Stat.LightningWeaknessIgnoresHexproof,
        "Despair" => Stat.ChaosWeaknessIgnoresHexproof,
        _ => 0,
    };

    static bool ApplyCurseDataLocked(Player player, SpawnedMonster monster, ushort skill, string effect,
        IReadOnlyDictionary<uint, int> curseStats, double now, bool aura, IReadOnlyDictionary<uint, int>? sources,
        int addedEffect = 0, double effectMultiplier = 1, uint? casterId = null, int additionalCapacity = 0, uint? auraSource = null,
        bool fromPlacement = false, MonsterCurses.EndTrigger? endTrigger = null, uint? buffCaster = null,
        bool canReflect = true, MonsterCurses.Curse? transferred = null, int? curseLimit = null,
        bool ignoresLimit = false)
    {
        if (!CurseCatalog.All.TryGetValue(effect, out var definition) || casterId is null && ExternalTemporalChains(player, effect)
            || monster.Dead || monster.Life == 0 || !monster.Hostile) return false;
        effect = definition.Family ?? effect;
        var playerStats = sources ?? CharacterPlayerStats(player);
        int Own(uint n) => GolemStat(curseStats, n);
        int Get(uint n) => GolemStat(playerStats, n) + Own(n);
        bool hexMaster = Get(Stat.KeystoneHexMaster) != 0;
        if (monster.Effects[Stat.ImmuneToCurses] != 0 || MonsterConsecrationBlocksCurses(player.Area, monster, now)) return false;
        uint caster = casterId ?? auraSource ?? player.Id;
        MonsterCurses.Curse? existingAura = aura && monster.HasCurses
            && monster.Curses.FindApplication(caster, effect, ignoresLimit) is { Aura: true } foundAura
            ? foundAura : null;
        // Hexproof monsters still receive hexes with 0 effect (unless bypassed) so they remain cursed/hexed for
        // conditional stats (Hexblast, Bane, Culling Strike, etc.), matching UnaffectedByCurses.
        bool? hexproofIgnored = null;
        bool hexproofBlocked = false;
        if (!definition.Mark
            && (monster.Effects[Stat.Hexproof] != 0 || monster.Effects[Stat.VirtualHexproof] != 0)
            && Get(Stat.IgnoreHexproof) == 0 && Get(Stat.Of("hexes_ignore_hexproof")) == 0
            && !(HexproofBypass(effect) is > 0 and var bypass && Get(bypass) != 0))
        {
            int ignoreChance = Get(Stat.ChanceToIgnoreHexproofPct);
            if (ignoreChance >= 100) hexproofBlocked = false;
            else if (ignoreChance <= 0) hexproofBlocked = true;
            else if (existingAura?.HexproofIgnored is bool priorIgnored)
            {
                hexproofIgnored = priorIgnored;
                hexproofBlocked = !priorIgnored;
            }
            else
            {
                bool rolledIgnore = RandomRolls.Chance(ignoreChance, 100, AreaRng(player));
                hexproofIgnored = rolledIgnore;
                hexproofBlocked = !rolledIgnore;
            }
        }
        var recipientEffects = monster.Effects;
        int chillingAreaEffect = Get(Stat.ChillingAreasAlsoGrantCurseEffectPlusPct);
        if (chillingAreaEffect != 0 && !InOwnedChillingArea(player, monster, now)) chillingAreaEffect = 0;
        int casterIncreased = CasterCurseEffect(effect, definition.Mark, playerStats, curseStats) + addedEffect + chillingAreaEffect;
        if (definition.Mark && ElusiveFactor(player) > 0)
            casterIncreased += Get(Stat.MarkSkillsCurseEffectPlusPctWhileAffectedByElusive);
        int increased = casterIncreased + recipientEffects[Stat.CurseEffectOnSelfPlusPct]
            + (effect == "TemporalChains" ? recipientEffects[Stat.TemporalChainsEffecivenessPlusPct] : 0);
        // Doedre's Skin supplies this modifier globally or through its legacy socketed Hex support.
        double casterMore = CurseSupportEffect(curseStats)
            * Math.Max(0, 1 + Get(Stat.CursePillarCurseEffectPlusPctFinal) / 100d)
            * effectMultiplier * (hexMaster ? .8 : 1);
        double more = hexproofBlocked ? 0 : casterMore * CurseRecipientFactor(recipientEffects, definition.Mark);
        bool hexUnaffected = !definition.Mark && Get(Stat.TargetsAreUnaffectedByYourHexes) != 0;
        Dictionary<uint, int> RecipientStats(int extra) => hexUnaffected ? [] : curseStats.Where(p => CurseRecipientStats.Contains(p.Key))
            .ToDictionary(p => p.Key, p => (int)Math.Truncate(p.Value * Math.Max(0, 1 + ((long)increased + extra) / 100d) * more));
        double seconds = definition.Mark ? double.PositiveInfinity : SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            n => GolemStat(playerStats, n) + (n == SkillDurationModifiers.IncreasedDuration ? Get(Stat.CurseDurationPlusPct) + Get(Stat.CurseSkillEffectDurationPlusPct) : 0),
            n => Own(n) + (n == SkillDurationModifiers.IncreasedDuration ? Own(Stat.BaseCurseDurationPlusPct) : 0));
        bool temporalChains = effect == "TemporalChains";
        bool pacify = Own(Stat.CursePacifiesAfter60Pct) != 0;
        double rate = pacify ? 1 : RecipientEffectTime.Rate(5, n => recipientEffects[n], temporalChains);
        seconds *= Math.Max(0, 1 + Own(Stat.HextouchSupportCurseDurationPlusPctFinal) / 100d);
        bool preventsRecharge = transferred?.PreventsEnergyShieldRecharge
            ?? Get(Stat.EnemiesYouCurseCannotRechargeEnergyShield) != 0;
        bool ownPlayerCaster = casterId is null || casterId == player.Id;
        uint limitOwner = ownPlayerCaster || additionalCapacity > 0
            || casterId is uint cid && IsOwnedPlayerMinionEmitter(player, cid)
            ? player.Id : caster;
        uint ownerPlayerId = ownPlayerCaster && auraSource is null ? player.Id : 0;
        var skillSource = !aura && ownerPlayerId != 0 && skill != 0 && transferred is null
            ? CurrentPlayerSkillSourceLocked(player, skill)
            : null;
        var sourceLifetime = transferred?.SourceLifetime
            ?? (skillSource is { Active: true } ? CaptureGemSourceLifetimeLocked(player, skillSource) : null);
        int sourceEffect = transferred?.SkillEffect ?? (skillSource is { Active: true } ? skillSource.Effect : 0);
        int damageTaken = GolemStat(playerStats, Stat.EnemiesDamageTakenPlusPctWhileCursed);
        int markedDamageTaken = definition.Mark ? GolemStat(playerStats, Stat.MarkedEnemyDamageTakenPlusPct) : 0;
        int markedAccuracy = definition.Mark ? GolemStat(playerStats, Stat.MarkedEnemyAccuracyRatingPlusPct) : 0;
        int hinder = Get(Stat.EnemiesYouCurseHave15PctHinder) != 0 ? 15 : 0;
        int hinderRegeneration = Math.Clamp(-Get(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct), 0, 100);
        int hinderChaosTaken = Math.Max(0, Get(Stat.HinderEnemyChaosDamageTakenPlusPct));
        bool unnerves = casterId is null && Get(Stat.EnemiesYouCurseAreUnnerved) != 0;
        bool preventsCritical = Get(definition.Mark ? Stat.MarkedEnemiesCannotDealCriticalStrikes : Stat.HexedEnemiesCannotDealCriticalStrikes) != 0;
        int limit = curseLimit ?? CurseLimit(player, playerStats);
        int expandedCapacity = additionalCapacity > 0 ? ActorScale.Saturate((long)limit + additionalCapacity) : 0;
        double until = aura || hexMaster && !definition.Mark ? double.PositiveInfinity : now + seconds / rate;
        double soulAt = !definition.Mark && casterId is null && double.IsFinite(until) && until > now
            && Get(Stat.EatSoulAfterHex90PctCurseExpire) > 0 ? now + (until - now) * .9 : double.PositiveInfinity;
        int amplify = !hexUnaffected && more > 0 && double.IsFinite(until) ? Get(Stat.WhileCurseIs50PctExpiredCurseEffectPlusPct) : 0;
        double amplifiesAt = amplify == 0 ? double.PositiveInfinity : now + (until - now) / 2;
        double maledictionAt = !hexUnaffected && !definition.Mark && double.IsFinite(until) && Get(Stat.WhileCurseIs33PctExpiredMalediction) != 0
            ? now + (until - now) / 3 : double.PositiveInfinity;
        bool lateStages = !hexUnaffected && !definition.Mark && double.IsFinite(until) && until > now;
        int lateHinder = lateStages ? Get(Stat.WhileCurseIs25PctExpiredHinderEnemyPct) : 0;
        double lateHinderAt = lateHinder > 0 ? now + (until - now) / 4 : double.PositiveInfinity;
        int lateDamageTaken = lateStages ? Get(Stat.WhileCurseIs75PctExpiredEnemyDamageTakenPlusPct) : 0;
        double lateDamageTakenAt = lateDamageTaken > 0 ? now + (until - now) * .75 : double.PositiveInfinity;
        bool ownHex = !aura && !definition.Mark && !hexUnaffected && more > 0;
        double gainsAt = ownHex && Get(Stat.NonAuraHexesGain20PctEffectPerSecond) != 0 ? now + 1 : double.PositiveInfinity;
        int gained = 0;
        int endsAtEffect = ownHex && Get(Stat.HexesExpireOnReaching200PctEffect) != 0
            ? Math.Max(1, 200 + Get(Stat.HexRemoveAtEffectVariance)) : 0;
        bool amplified = false;
        if (transferred is not null)
        {
            until = RecipientEffectTime.RetimedDeadline(transferred.Until, now, transferred.Rate, rate);
            amplifiesAt = RecipientEffectTime.RetimedDeadline(transferred.AmplifiesAt, now, transferred.Rate, rate);
            maledictionAt = RecipientEffectTime.RetimedDeadline(transferred.MaledictionAt, now, transferred.Rate, rate);
            lateHinder = hexUnaffected ? 0 : transferred.LateHinderPct;
            lateHinderAt = lateHinder > 0
                ? RecipientEffectTime.RetimedDeadline(transferred.LateHinderAt, now, transferred.Rate, rate)
                : double.PositiveInfinity;
            lateDamageTaken = hexUnaffected ? 0 : transferred.LateDamageTaken;
            lateDamageTakenAt = lateDamageTaken > 0
                ? RecipientEffectTime.RetimedDeadline(transferred.LateDamageTakenAt, now, transferred.Rate, rate)
                : double.PositiveInfinity;
            gained = ownHex ? transferred.Gained : 0;
            gainsAt = ownHex ? transferred.GainsAt : double.PositiveInfinity;
            endsAtEffect = ownHex ? transferred.EndsAtEffect : 0;
            soulAt = transferred.SoulAt > now
                ? RecipientEffectTime.RetimedDeadline(transferred.SoulAt, now, transferred.Rate, rate)
                : double.PositiveInfinity;
            amplified = amplify != 0 && (amplifiesAt <= now || transferred.AmplifiedStats is null);
            if (monster.HasCurses && monster.Curses.FindApplication(caster, effect, ignoresLimit) is { } current
                && (current.Aura || current.Until >= until)) return false;
        }
        IReadOnlyDictionary<uint, int> stats = RecipientStats(amplified ? amplify : 0);
        var baseStats = stats.Keys.ToDictionary(key => key, key => curseStats[key]);
        var magnitude = new MonsterCurses.Magnitude(baseStats, increased, more, amplify);
        int received = DyingBreathCurseEffect(monster);
        monster.Curses.SetReceivedCurseEffect(received);
        int extraEffect = ActorScale.Saturate((long)received + gained);
        if (extraEffect != 0) stats = magnitude.Scale(extraEffect, amplified);
        bool preventsRegeneration = definition.Mark && Get(Stat.MarkedEnemiesCannotRegenerateLife) != 0;
        if (aura && monster.Curses.FindApplication(caster, effect, ignoresLimit) is { Aura: true } existing
            && existing.Skill == skill && existing.ExpandedCapacity == expandedCapacity && existing.CursedDamageTaken == damageTaken
            && existing.MarkedDamageTaken == markedDamageTaken && existing.MarkedAccuracyPct == markedAccuracy
            && existing.HinderPct == hinder
            && existing.HinderRegenerationReduction == hinderRegeneration && existing.HinderChaosTaken == hinderChaosTaken
            && existing.Unnerves == unnerves
            && existing.PreventsCriticalStrikes == preventsCritical && existing.IgnoresLimit == ignoresLimit
            && existing.PreventsEnergyShieldRecharge == preventsRecharge
            && existing.PreventsLifeRegeneration == preventsRegeneration
            && existing.LifeRegenerationPct == Get(Stat.EnemiesCursedByYouHaveLifeRegenerationRatePlusPct)
            && existing.EffectMagnitude is { } old && old.Increased == increased && old.More == more
            && old.BaseStats.Count == baseStats.Count && old.BaseStats.All(p => baseStats.GetValueOrDefault(p.Key) == p.Value)
            && existing.Stats.Count == stats.Count && existing.Stats.All(p => stats.GetValueOrDefault(p.Key) == p.Value)) return true;
        bool newlyCursed = !monster.HasCurses || !monster.Curses.HasActive(now);
        var transfer = transferred?.Transfer;
        if (transfer is null && !aura && !definition.Mark && Own(Stat.TransferHexesToXNearbyEnemiesOnKill) > 0)
        {
            const int baseRadius = 30;
            double radius = baseRadius * Math.Max(0, 1 + Own(Stat.HexTransferOnDeathRangePlusPct) / 100d);
            if (radius > 0)
                transfer = new(effect, radius, curseStats, playerStats, addedEffect, effectMultiplier);
        }
        var later = hexUnaffected ? null : transferred?.Delayed;
        if (!hexUnaffected && transferred is null && pacify && double.IsFinite(until) && until > now
            && Math.Max(0, 1 + increased / 100d) * more > 0)
        {
            const ushort pacifiedBuff = 2340;
            later = new(pacifiedBuff, now + (until - now) * .6, new Dictionary<uint, int>
            {
                [Stat.BaseDealNoDamage] = 1,
                [Stat.EnemiesPacifiedByYouTakePlusPctDamage] = Get(Stat.EnemiesPacifiedByYouTakePlusPctDamage),
            });
        }
        var curse = new MonsterCurses.Curse(caster, effect, skill, definition.Buff, player.NextBuff++, now, until, aura, definition.Mark, stats)
        {
            RemainsOnDeath = !aura && Get(Stat.CursesYouInflictRemainAfterDeath) != 0,
            ExpandedCapacity = expandedCapacity,
            IgnoresLimit = ignoresLimit,
            CursedDamageTaken = damageTaken,
            MarkedDamageTaken = markedDamageTaken,
            MarkedAccuracyPct = markedAccuracy,
            LifeRegenerationPct = Get(Stat.EnemiesCursedByYouHaveLifeRegenerationRatePlusPct),
            HinderPct = hinder,
            HinderRegenerationReduction = hinderRegeneration,
            HinderChaosTaken = hinderChaosTaken,
            Unnerves = unnerves,
            PreventsCriticalStrikes = preventsCritical,
            PreventsEnergyShieldRecharge = preventsRecharge,
            PreventsLifeRegeneration = preventsRegeneration,
            TransferChance = definition.Mark ? Get(Stat.YourMarksTransferToNearbyEnemiesOnDeathPctChance) : 0,
            TrackMarkDamageTimeline = definition.Mark && caster == player.Id
                && Get(Stat.DamageTakenPlusPctFinalFromEnemiesNearMarkedEnemy) != 0,
            TransferMarkMagnitude = definition.Mark ? new(baseStats, casterIncreased, casterMore, amplify) : null,
            Transfer = transfer,
            Rate = rate,
            UsesBaseExpiryRate = temporalChains,
            FixedExpiryRate = pacify,
            Delayed = later,
            AmplifiesAt = amplified ? double.PositiveInfinity : amplifiesAt,
            EffectMagnitude = magnitude,
            HasAmplified = amplified,
            AmplifiedStats = amplify == 0 || amplified ? null : magnitude.Scale(extraEffect, true),
            SkillEffectSeconds = effect == PenanceMarkEffect
                ? SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), n => GolemStat(playerStats, n), Own) : 0,
            MaledictionAt = maledictionAt,
            LateHinderPct = lateHinder,
            LateHinderAt = lateHinderAt,
            LateDamageTaken = lateDamageTaken,
            LateDamageTakenAt = lateDamageTakenAt,
            Gained = gained,
            GainsAt = gainsAt,
            EndsAtEffect = endsAtEffect,
            SoulAt = soulAt,
            AlchemistGround = effect == "AlchemistsMark" ? AlchemistGroundFor(player, curseStats, playerStats) : null,
            TriggerOnEnd = endTrigger,
            BuffCaster = buffCaster ?? caster,
            LimitOwner = limitOwner,
            OwnerPlayerId = ownerPlayerId,
            SkillEffect = sourceEffect,
            SourceLifetime = sourceLifetime,
            HexproofIgnored = hexproofIgnored,
        };
        monster.Curses.SettleSoulThresholds(now);
        GrantHexSoulsLocked(player, monster, now);
        monster.Curses.Put(curse, limit);
        if (!ReferenceEquals(monster.Curses.FindApplication(curse.Caster, curse.Effect, curse.IgnoresLimit), curse)) return false;
        if (!aura && !curse.Mark && !fromPlacement && caster == player.Id && transferred is null
            && Get(Stat.CursesReflectedToSelf) != 0)
            ReflectSocketedHexLocked(player, effect, definition.Buff, curseStats, now,
                hexMaster ? double.PositiveInfinity : seconds, casterIncreased, casterMore);
        if (canReflect && !curse.Mark && !aura && !fromPlacement && transferred is null && caster == player.Id && (recipientEffects[Stat.ReflectCurses] != 0
            || RandomRolls.Chance(recipientEffects[Stat.ReflectHexesChancePct], 100, AreaRng(player))))
        {
            uint source = monster.ObjectId;
            int epoch = player.IncomingHitEpoch;
            var area = player.Area;
            var reflectedStats = PlayerHexStats(effect, curseStats, 1);
            double effectiveMore = casterMore
                * Math.Max(0, 1 + curseStats.GetValueOrDefault(Stat.CurseEffectPlusPctFinalVsPlayers) / 100d);
            _ = AreaFrames.Start(() => ReferenceEquals(player.Area, area) && player.IncomingHitEpoch == epoch
                && area.Monsters.GetValueOrDefault(source) == monster
                ? ApplyPlayerDebuff(player, definition.Buff, source, reflectedStats,
                    hexMaster ? double.PositiveInfinity : seconds,
                    holder: null, casterIncreased: casterIncreased, casterMore: effectiveMore, canReflect: false)
                : Task.CompletedTask);
        }
        if (curse.Mark)
        {
            foreach (var m in player.Area.Monsters.Values.Where(m => !ReferenceEquals(m, monster) && m.HasCurses))
                foreach (var mark in m.Curses.All.Values.Where(c => c.Caster == caster && c.Mark).ToArray())
                { m.Curses.Remove(mark.Caster, mark.Effect, now); m.PresentationChanged?.Invoke(); }
            if (caster == player.Id) TrackMarkTarget(player, monster, curse.TrackMarkDamageTimeline, now);
        }
        if (!aura && !fromPlacement && casterId is null)
            player.RecentEvents.Record(CursedEnemyRecently, now);
        if (!fromPlacement && !aura && Get(Stat.RefreshDurationOfShockChillIgniteOnEnemyWhenCursingEnemy) != 0)
        {
            monster.Ailments.RefreshChillAndShock(now);
            RefreshGlacialCageChills(monster, now);
            RefreshMonsterIgnitesLocked(monster, now);
        }
        if (newlyCursed && !fromPlacement && !aura && casterId is null)
        {
            if (Get(Stat.NonCursedEnemiesYouCurseAreBlindedFor4Seconds) != 0)
                InflictMonsterBlind(player, monster.ObjectId, monster, now, 100, Get(Stat.BlindEffectPlusPct), BlindSeconds(Get), null, playerStats);
            RecoverOnFreshCurseLocked(player, Get);
        }
        if (!aura || casterId is not null) monster.PresentationChanged?.Invoke();
        return true;
    }

    /// <summary>Deadeye Focal Point: 25% less Damage taken from other Enemies near your Marked Enemy (60 cells).</summary>
    internal static double FocalPointNearMarkedFactor(Player player, SpawnedMonster attacker, double now, Func<uint, int> statOf)
    {
        int pct = statOf(Stat.DamageTakenPlusPctFinalFromEnemiesNearMarkedEnemy);
        if (pct == 0) return 1;
        var pos = attacker.Walk.Position(now);
        foreach (var (_, other) in player.Area.MonstersNear(pos, 60))
        {
            if (ReferenceEquals(other, attacker) || !other.Hostile || other.Dead || other.Life == 0 || !other.HasCurses) continue;
            if (Dist(pos, other.Walk.Position(now)) > 60) continue;
            foreach (var curse in other.Curses.All.Values)
                if (curse.Mark && curse.Caster == player.Id && curse.Until > now)
                    return Math.Max(0, 1 + pct / 100.0);
        }
        return 1;
    }

    static readonly ConcurrentDictionary<string, uint> CurseEffectStats = new();

    // Item curses and scripted allies can apply raw curse stats without going through a supported gem.
    // Read the named bonus here for both paths. Sniper's Mark retains its old Projectile Weakness input.
    static uint NamedCurseEffect(string effect) => effect switch
    {
        "WarlordsMark" => Stat.WarlordsMarkCurseEffectPlusPct,
        "AssassinsMark" => Stat.AssassinsMarkCurseEffectPlusPct,
        "SnipersMark" => Stat.ProjectileWeaknessCurseEffectPlusPct,
        "PoachersMark" => Stat.PoachersMarkCurseEffectPlusPct,
        "AlchemistsMark" => Stat.AlchemistsMarkCurseEffectPlusPct,
        _ => CurseEffectStats.GetOrAdd(effect, static key => Stat.Of(ReservationStatName(key) + "_curse_effect_+%")),
    };

    static int CasterCurseEffect(string effect, bool mark, IReadOnlyDictionary<uint, int> caster,
        IReadOnlyDictionary<uint, int> curse)
    {
        int Get(uint stat) => caster.GetValueOrDefault(stat) + curse.GetValueOrDefault(stat);
        return Get(Stat.CurseEffectPlusPct) + Get(Stat.Of(mark ? "mark_effect_+%" : "hex_effect_+%"))
            + (mark ? Get(Stat.MarkSkillsCurseEffectPlusPct) : 0)
            + Get(NamedCurseEffect(effect));
    }

    static double CurseSupportEffect(IReadOnlyDictionary<uint, int> curse) =>
        Math.Max(0, 1 + curse.GetValueOrDefault(Stat.SupportBlasphemyCurseEffectPlusPctFinal) / 100d)
        * Math.Max(0, 1 + curse.GetValueOrDefault(Stat.SupportHextouchCurseEffectPlusPctFinal) / 100d);

    static double PlayerHexMultiplier(string effect, IReadOnlyDictionary<uint, int> curse, IReadOnlyDictionary<uint, int> recipient,
        int casterIncreased, double casterMore) =>
        casterMore
        * Math.Max(0, 1 + (casterIncreased + (long)recipient.GetValueOrDefault(Stat.CurseEffectOnSelfPlusPct)
            + (effect == "TemporalChains" ? recipient.GetValueOrDefault(Stat.TemporalChainsEffecivenessPlusPct) : 0)) / 100d)
        * Math.Max(0, 1 + recipient.GetValueOrDefault(Stat.CurseEffectOnSelfPlusPctFinal) / 100d)
        * Math.Max(0, 1 + curse.GetValueOrDefault(Stat.CurseEffectPlusPctFinalVsPlayers) / 100d);

    static Dictionary<uint, int> PlayerHexStats(string effect, IReadOnlyDictionary<uint, int> curse, double factor)
    {
        var stats = curse.Where(pair => CurseRecipientStats.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => (int)Math.Truncate(pair.Value * factor));
        if (Stat.Of("you_are_cursed_with_" + ReservationStatName(effect)) is var flag && flag != 0) stats[flag] = 1;
        if (effect == "Vulnerability") stats[Stat.CursedByVulnerability] = 1;
        return stats;
    }

    static readonly RuleTable<Player, Dictionary<ushort, (GameArea Area, double At)>> ReflectedHexTimes = new();

    static void ReflectSocketedHexLocked(Player player, string effect, ushort row,
        IReadOnlyDictionary<uint, int> curseStats, double now, double seconds, int casterIncreased, double casterMore)
    {
        // One area cast or simultaneous set of hits can apply the same hex to several enemies at this instant.
        var area = player.Area;
        var times = ReflectedHexTimes.GetValue(player, static _ => new());
        if (times.TryGetValue(row, out var applied) && ReferenceEquals(applied.Area, area) && applied.At == now) return;
        times[row] = (area, now);

        var stats = PlayerHexStats(effect, curseStats, 1);
        double effectiveMore = casterMore * Math.Max(0, 1 + curseStats.GetValueOrDefault(Stat.CurseEffectPlusPctFinalVsPlayers) / 100d);

        var lifetime = CombatLifetime;
        _ = player.Frames.Run(() => CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && ReferenceEquals(area, player.Area)
            ? AddPlayerDebuff(player, row, player.Id, stats, seconds, endsOnDeath: true,
                casterIncreased: casterIncreased, casterMore: effectiveMore)
            : Task.CompletedTask);
    }

    const string CursedEnemyRecently = "cursed_enemy";

    static bool InOwnedChillingArea(Player player, SpawnedMonster monster, double now)
    {
        var at = monster.Walk.Position(now);
        return ProjectileSession.OnOwnedChillingDamageGround(player, at, now)
            || player.FlaskGrounds.Grounds.Any(ground => ground.Kind == FlaskGrounds.Kind.ChilledGround && now < ground.Ends
                && (ground.SourceAlive?.Invoke(now) ?? true) && Dist(at, (ground.X, ground.Y)) <= ground.Radius)
            || player.Reservations.Trail.Any(ground => now < ground.Until
                && (ground.Epoch is null || ground.Epoch == player.ProjectileEpoch) && Dist(at, ground.At) <= ground.Radius)
            || TryZoneSpellArea(player, out var zones) && zones.Shields.TryGetValue(player, out var shield)
                && shield.Active(now) && ReferenceEquals(shield.Area, player.Area) && shield.Contains(at);
    }

    static void RecoverOnFreshCurseLocked(Player player, Func<uint, int> get)
    {
        int lifePct = LifeRecovery.NonLeechBlocked(get) ? 0 : get(Stat.RecoverPctMaximumLifeWhenCursingNonCursedEnemy);
        int manaPct = get(Stat.RecoverPctMaximumManaWhenCursingNonCursedEnemy);
        if (player.PlayerLife == 0 || lifePct <= 0 && manaPct <= 0) return;
        var session = LeechOf(player);
        uint life = player.PlayerLife, mana = player.PlayerMana;
        if (lifePct > 0)
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, life,
                (long)player.PlayerMaxLife * lifePct / 100, ref session.LifeInstantCarry, minimum: 1);
        if (manaPct > 0 && !ManaRecoveryBlocked(player, ProjectileWorldTime(player)))
            player.PlayerMana = RecoveryPool.Advance(mana, (uint)UnreservedMana(player),
                (long)player.Pools.Mana * manaPct / 100, ref session.ManaInstantCarry);
        session.InstantLifeChanged |= life != player.PlayerLife;
        session.InstantManaChanged |= mana != player.PlayerMana;
    }

    static void TransferCursesOnDeathLocked(Player player, SpawnedMonster dead, double now)
    {
        if (!dead.Hostile || !dead.HasCurses || dead.Life != 0) return;
        CaptureDeathCurseStats(dead, now);
        GrantHexSoulsLocked(player, dead, now);
        TransferMarksOnDeathLocked(player, dead, now);
        if (dead.Curses.HexTransferResolved) return;
        dead.Curses.HexTransferResolved = true;
        var at = dead.Walk.Position(now);
        foreach (var hex in dead.Curses.Applications)
        {
            if (hex.Transfer is not { } transfer || hex.Until <= now) continue;
            var owner = CurseOwnerInArea(player, hex.Caster);
            if (owner is null) continue;
            var stats = CharacterPlayerStats(owner);
            int limit = CurseLimit(owner, stats);
            if (limit < 1) continue;
            foreach (var (_, target) in owner.Area.MonstersNear(at, transfer.Radius))
            {
                if (target is not { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                    || Dist(at, target.Walk.Position(now)) > transfer.Radius) continue;
                ApplyCurseDataLocked(owner, target, hex.Skill, transfer.Effect, transfer.SkillStats, now, aura: false,
                    sources: transfer.CasterStats, transfer.AddedEffect, transfer.EffectMultiplier,
                    fromPlacement: true, endTrigger: hex.TriggerOnEnd, transferred: hex, ignoresLimit: hex.IgnoresLimit, curseLimit: limit);
            }
        }
    }

    static Player? CurseOwnerInArea(Player player, uint caster)
    {
        var owner = player.Id == caster ? player : player.Instance?.Player(caster);
        return owner is { Closed: false, LeavingArea: false, PlayerLife: > 0 }
            && ReferenceEquals(player.Area, owner.Area) ? owner : null;
    }

    static void GrantHexSoulsLocked(Player player, SpawnedMonster monster, double now)
    {
        if (monster.Curses.DrainSoulRecipients() is not { } recipients) return;
        int power = WarcryPower(monster.Rarity);
        foreach (uint caster in recipients)
            if (CurseOwnerInArea(player, caster) is { } owner && PlayerStat(owner, Stat.EatSoulAfterHex90PctCurseExpire) > 0)
                owner.SoulEater.GainSouls(now, power);
    }

    static double CurseRecipientFactor(MonsterModEffects effects, bool mark = false) => effects[Stat.UnaffectedByCurses] != 0 ? 0
        : Math.Max(0, 1 + effects[Stat.CurseEffectOnSelfPlusPctFinal] / 100d)
            * Math.Max(0, 1 + effects[Stat.MapMonstersCurseEffectOnSelfPlusPctFinal] / 100d)
            * (mark ? 1d : Math.Max(0, 1 + effects[Stat.UniqueBossCurseEffectOnSelfPlusPctFinal] / 100d));

    static void TransferMarksOnDeathLocked(Player player, SpawnedMonster dead, double now)
    {
        dead.MarkCastersAtDeath ??= dead.Curses.All.Values.Where(c => c.Mark && c.IsActiveAt(now))
            .Select(c => c.Caster).ToHashSet();
        const int radius = 30;
        var at = dead.Walk.Position(now);
        foreach (var mark in dead.Curses.All.Values.Where(c => c.Mark && c.TransferChance > 0 && c.IsActiveAt(now)).ToArray())
        {
            var owner = CurseOwnerInArea(player, mark.Caster);
            if (owner is null || !RandomRolls.Chance(mark.TransferChance, 100, AreaRng(owner))) continue;
            int limit = CurseLimit(owner, CharacterPlayerStats(owner));
            if (limit < 1) continue;
            foreach (var target in owner.Area.MonstersNear(at, radius).Select(entry => entry.Value)
                .Where(m => m is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                    && m.Effects[Stat.ImmuneToCurses] == 0 && !MonsterConsecrationBlocksCurses(owner.Area, m, now))
                .Select(m => (Monster: m, Distance: Dist(at, m.Walk.Position(now))))
                .Where(candidate => candidate.Distance <= radius).OrderBy(candidate => candidate.Distance))
            {
                target.Monster.Curses.SetReceivedCurseEffect(DyingBreathCurseEffect(target.Monster));
                var transferred = mark with
                {
                    Applied = now,
                    Buff = owner.NextBuff++,
                    TrackMarkDamageTimeline = CharacterPlayerStats(owner).GetValueOrDefault(Stat.DamageTakenPlusPctFinalFromEnemiesNearMarkedEnemy) != 0,
                };
                if (mark.TransferMarkMagnitude is { } source)
                {
                    var recipient = target.Monster.Effects;
                    transferred = transferred with { EffectMagnitude = source with
                    {
                        Increased = ActorScale.Saturate((long)source.Increased + recipient[Stat.CurseEffectOnSelfPlusPct]),
                        More = source.More * CurseRecipientFactor(recipient, mark: true),
                    } };
                }
                transferred = target.Monster.Curses.WithReceivedEffect(transferred);
                target.Monster.Curses.Put(transferred, limit);
                if (!ReferenceEquals(target.Monster.Curses.All.GetValueOrDefault((mark.Caster, mark.Effect)), transferred)) continue;
                dead.Curses.Remove(mark.Caster, mark.Effect, now);
                TrackMarkTarget(owner, target.Monster, transferred.TrackMarkDamageTimeline, now);
                dead.PresentationChanged?.Invoke();
                target.Monster.PresentationChanged?.Invoke();
                break;
            }
        }
    }

    static void TemporalChainsOnSuccessfulHitLocked(Player owner, SpawnedMonster target, double now,
        IReadOnlyDictionary<uint, int> casterStats, int chance, Random random, uint? casterId = null)
    {
        if (!RandomRolls.Chance(chance, 100, random)) return;
        const string effect = "TemporalChains";
        var curse = TemporalChainsOnHitStats.GetValue(SkillsFor(owner), static catalog =>
            catalog.EffectStats(catalog.EffectRow(effect), 1).ToDictionary(p => p.Item1, p => p.Item2));
        if (curse.Count != 0) ApplyCurseDataLocked(owner, target, 0, effect, curse, now, false, casterStats, casterId: casterId);
    }

    static readonly string[] RandomHitHexes = [.. CurseCatalog.All
        .Where(entry => !entry.Value.Mark && entry.Value.Family is null && entry.Key != "Pacify")
        .Select(entry => entry.Key)];

    static void CursesOnHitLocked(Player player, SpawnedMonster target, ushort sourceSkill, bool spell, double now,
        IReadOnlyDictionary<uint, int>? sourceStats, IReadOnlyDictionary<uint, int> hitStats,
        bool playerHit, bool ownHit, Random random, bool meleeStrike = false, bool allowSecondaryHextouch = false,
        bool secondaryHit = false, SocketedHitHex[]? capturedHitHexes = null)
    {
        bool secondary = player.Reservations.Secondary;
        if (target.Dead || target.Life == 0 || secondary && !allowSecondaryHextouch) return;
        if (!secondary && playerHit)
        {
            int randomHex = hitStats.GetValueOrDefault(Stat.RandomCurseOnHitPctAgainstUncursedEnemies);
            if (randomHex > 0 && (!target.HasCurses || !target.Curses.HasActive(now))
                && RandomRolls.Chance(randomHex, 100, random))
                ApplyItemCurseLocked(player, target, RandomHitHexes[random.Next(RandomHitHexes.Length)], 1, now, hitStats);
            TemporalChainsOnSuccessfulHitLocked(player, target, now, hitStats,
                hitStats.GetValueOrDefault(Stat.CurseOnHitPctTemporalChains), random);
            ItemCursesOnHitLocked(player, target, hitStats, now, ownHit, random);
            if (meleeStrike)
                ApplyItemCurseLocked(player, target, "Flammability",
                    hitStats.GetValueOrDefault(Stat.CurseOnMeleeStrikeHitLevelFlammabilityIgnoringCurseLimit),
                    now, hitStats, ignoresLimit: true);
        }
        if (ownHit) ApplySocketedHitHexesLocked(player, target, now, hitStats, random, capturedHitHexes);
        bool markOnHit = !secondary && !secondaryHit && ownHit && !spell && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        bool mayHextouch = sourceSkill != 0
            && (sourceStats is null || GolemStat(sourceStats, Stat.ApplyLinkedCursesOnHitPct) > 0);
        if (!mayHextouch && !markOnHit) return;
        var source = mayHextouch ? SupportedSkill(player, sourceSkill) : null;
        bool hextouch = source is not null && GolemStat(source.Stats, Stat.ApplyLinkedCursesOnHitPct) is var chance
            && RandomRolls.Chance(chance, 100, AreaRng(player));
        if (!hextouch && !markOnHit) return;
        var playerStats = CharacterPlayerStats(player);
        foreach (var skill in GemSkillEffects(player))
        {
            string effect = SkillsFor(player).EffectId(skill.Effect) ?? "";
            if (!CurseCatalog.All.TryGetValue(effect, out var curse)) continue;
            var gem = SupportedSkill(player, skill.Id);
            if (!gem.RequirementsMet) continue;
            if (!curse.Mark && hextouch && source!.Host != 0 && gem.Host == source.Host && gem.Group == source.Group)
            {
                if (!CurrentGameWork || !TriggerPayloadExecutable(player, skill.Id, gem, TriggerSourceFamily.Hextouch)) continue;
                var release = PrepareTriggeredPayload(player, ProjectilesFor(player), skill.Id, target.Walk.Position(now),
                    () => true, triggerTarget: target.ObjectId,
                    options: new() { CurseTarget = target, CurseFromPlacement = !ownHit, At = now, WrapTriggerbots = false },
                    family: TriggerSourceFamily.Hextouch);
                release?.Invoke();
            }
            if (curse.Mark && markOnHit)
            {
                int markKey = CanonicalTriggerCooldownKey(player, gem.Effect, gem.Level);
                if (now < player.SkillReadyAt.GetValueOrDefault(markKey) - 1e-9) continue;
                if (!CurrentGameWork || !TriggerPayloadExecutable(player, skill.Id, gem, TriggerSourceFamily.MarkOnHit)) continue;
                var release = PrepareTriggeredPayload(player, ProjectilesFor(player), skill.Id, target.Walk.Position(now),
                    () => true, triggerTarget: target.ObjectId,
                    options: new() { CurseTarget = target, At = now, WrapTriggerbots = false },
                    family: TriggerSourceFamily.MarkOnHit);
                if (release is null) continue;
                if (!PayMana(player, skill.Id, out uint manaCost, out uint lifeCost, 100, triggered: true)) continue;
                if (lifeCost > 0 || manaCost > 0)
                {
                    player.Frames.Area?.Life.Resend(player);
                    if (player.ProjectileRuntime is { Active: true } runtime)
                        EnqueueSkillCost(runtime, player, lifeCost, "Mark on Hit cost");
                }
                player.SkillReadyAt[markKey] = now + MarkOnHitCooldownSeconds(player, gem, playerStats);
                release();
            }
        }
    }

    static void EnqueueSkillCost(ProjectileSession runtime, Player player, uint life, string label) =>
        runtime.Enqueue(() => SendSkillCost(player, life, label));

    internal static double MarkOnHitCooldownSeconds(Player player, SupportedGem gem, IReadOnlyDictionary<uint, int> playerStats)
    {
        var skills = SkillsFor(player);
        int baseMs = 0;
        for (int i = 0; i < gem.Supports.Count; i++)
        {
            var sup = gem.Supports[i];
            if (skills.EffectId(sup.Gem.Effect) == "SupportMarkOnHit")
            {
                baseMs = skills.CooldownMs(sup.Gem.Effect, sup.Gem.Level);
                break;
            }
        }
        if (baseMs <= 0) baseMs = 4000;
        return SingleUseCooldown.EffectiveSeconds(baseMs, TriggerCooldownRate(player, playerStats, gem), uses: 1);
    }

    static async Task<bool> CastCurse(Player player,
        ushort skill, (int X, int Y) aim, uint target, int recovery, Func<bool> current)
    {
        var gem = SupportedSkill(player, skill); string effect = SkillsFor(player).EffectId(gem.Effect)!;
        PlayerSkillSource? source;
        source = CurrentPlayerSkillSourceLocked(player, skill);
        if (source is not { Active: true }) return false;
        double release = AreaTime(player) + (CastMs(player, gem.Effect, skill) ?? 1000) / 1000d;
        var lifetime = CombatLifetime;
        TriggerGloveCurses(player, skill, aim, target, current);
        TriggerDarktongueKiss(player, skill, aim, target, current);
        while (true)
        {
            if (!CurrentGameWork || !ReferenceEquals(lifetime, CombatLifetime) || !current() || player.Closed || player.LeavingArea
                || player.PlayerLife == 0 || recovery != player.ActionInterruptionGeneration) return false;
            if (!player.Paused && AreaTime(player) >= release)
            {
                double now = AreaTime(player); var playerStats = CharacterPlayerStats(player);
                var currentSource = CurrentPlayerSkillSourceLocked(player, skill);
                var currentGem = SupportedSkill(player, skill);
                if (currentSource is not { Active: true } || currentSource.Identity != source.Identity
                    || currentGem.Effect != gem.Effect || !currentGem.RequirementsMet
                    || GemSkillInstanceDisabled(player, currentGem.Effect, skill) is not null) return false;
                var definition = CurseCatalog.All[effect];
                RecordCompletedCurseCast(player, definition.Family ?? effect, now);
                if (RandomRolls.Chance(playerStats.GetValueOrDefault(Stat.RemoveElementalAilmentsOnCurseCastPct), 100, AreaRng(player)))
                {
                    player.ElementalAilments.RemoveOrProtectChillFreeze(now, 0);
                    player.ElementalAilments.RemoveOrProtectIgnite(now, 0);
                    player.ElementalAilments.RemoveOrProtectShock(now, 0);
                    RemovePlayerAlternateElementalAilments(player, now);
                }
                ApplyCurseTargetsLocked(player, skill, currentGem, definition, aim, target, now, playerStats,
                    cascadeFrom: player.Walk.Position(now), extraAreas: CastingBeidatSpell(player, skill)?.ExtraAreas ?? 0);
                break;
            }
            await AreaWait(PlayerUpdateRole.Minions, 25);
        }
        await EnemyDebuffsTick(player, AreaTime(player));
        return true;
    }

    // A mark cast without a target (the cursor on a big boss's body but off its hover outline, or the boss moving
    // under it during the cast) goes to the living hostile monster whose body is at the aim, the nearest one first.
    static SpawnedMonster? MarkTargetAt(Player player, (int X, int Y) aim, double now)
    {
        SpawnedMonster? best = null;
        double bestGap = double.MaxValue;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (m.WorldHidden || !MinionMayTarget(m)) continue;
            double gap = Dist(m.Walk.Position(now), aim) - Math.Clamp((m.Variety?.ObjectSize ?? 1) - 1, 0, 127);
            if (gap <= 6 && gap < bestGap) { best = m; bestGap = gap; }
        }
        return best;
    }

    // Shared curse release entry used by the trigger registry's Curse route (Hextouch/Mark on Hit hit target and
    // Vixen's socketed curse cast/wave path); direct casts use the same ApplyCurse*/ApplyCurseTargetsLocked helpers.
    static void ReleaseCursePayloadLocked(Player player, ushort skill, SupportedGem gem, string effect,
        (int X, int Y) aim, uint targetId, SpawnedMonster? target, double now, bool fromPlacement,
        (int X, int Y)? cascadeFrom)
    {
        if (!CurseCatalog.All.TryGetValue(effect, out var curse)) return;
        var playerStats = CharacterPlayerStats(player);
        if (target is not null)
        {
            ApplyCurseLocked(player, target, skill, now, false, gem, playerStats, 0, 1, fromPlacement: fromPlacement);
            return;
        }
        ApplyCurseTargetsLocked(player, skill, gem, curse, aim, targetId, now, playerStats,
            cascadeFrom: cascadeFrom, fromPlacement: fromPlacement);
    }

    static void ApplyCurseTargetsLocked(Player player, ushort skill, SupportedGem gem, CurseCatalog.Definition curse,
        (int X, int Y) aim, uint target, double now, IReadOnlyDictionary<uint, int> playerStats,
        (int X, int Y)? cascadeFrom = null, int extraAreas = 0, bool fromPlacement = false)
    {
        if (curse.Mark)
        {
            if ((player.Area.Monsters.GetValueOrDefault(target) ?? MarkTargetAt(player, aim, now)) is { } marked)
                ApplyCurseLocked(player, marked, skill, now, false, gem, playerStats, 0, 1, fromPlacement: fromPlacement);
            return;
        }
        if (TryPlaceCursedGroundLocked(player, skill, gem, aim, now, playerStats)) return;
        var doomBlast = DoomBlastForCastLocked(player, gem);
        int radius = CurseRadius(player, skill, false, gem, playerStats);
        var cascadeAreas = cascadeFrom is { } from ? SpellCascadeAreas(player, gem.Effect, gem.Stats, from, aim, radius) : [];
        if (extraAreas > 0 && cascadeFrom is { } origin)
        {
            var centres = new List<(int X, int Y)>(cascadeAreas.Count + extraAreas + 1) { aim };
            centres.AddRange(cascadeAreas);
            AppendBeidatAreas(origin, aim, radius, extraAreas, centres);
            var applied = new HashSet<uint>();
            foreach (var centre in centres)
                foreach (var (id, monster) in player.Area.MonstersNear(centre, radius))
                    if (Dist(monster.Walk.Position(now), centre) <= radius && applied.Add(id))
                        ApplyCurseLocked(player, monster, skill, now, false, gem, playerStats, 0, 1, fromPlacement: fromPlacement, endTrigger: doomBlast);
            return;
        }

        void ApplyWave(IReadOnlyList<(int X, int Y)> centres, double at)
        {
            // A boss can teleport before the movement phase updates the grid. Ordinary hexes use its current position.
            foreach (var monster in player.Area.Monsters.Values)
            {
                if (monster.Dead || monster.Life == 0 || !monster.Hostile || monster.NonTargetable) continue;
                var position = monster.Walk.Position(at);
                foreach (var centre in centres)
                    if (Dist(position, centre) <= radius)
                    {
                        ApplyCurseLocked(player, monster, skill, at, false, gem, playerStats, 0, 1, fromPlacement: fromPlacement, endTrigger: doomBlast);
                        break;
                    }
            }
        }

        ApplyWave([aim], now);
        if (cascadeAreas.Count == 0) return;
        // Spell Cascade applies its flanking areas in staggered waves (0.10 s for forward/backward, 0.20 s for sideways)
        // so enemies in overlapping cascade zones receive each sequential wave (e.g. Vixen's Entrapment + manual curse).
        var session = player.ProjectileRuntime;
        if (session is not { Active: true })
        {
            ApplyWave(cascadeAreas, now);
            return;
        }
        var lifetime = CombatLifetime;
        int epoch = player.ProjectileEpoch;
        bool WaveCurrent() => CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && session.Active
            && player.ProjectileActive(epoch) && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;
        var primaryWave = cascadeAreas.Take(2).ToArray();
        var sidewaysWave = cascadeAreas.Count > 2 ? cascadeAreas.Skip(2).ToArray() : [];
        long baseTime = GameServer.Core.Projectiles.ProjectileRuntime.Time(now);
        void ScheduleWave((int X, int Y)[] wave, double delaySeconds)
        {
            if (wave.Length == 0) return;
            session.ScheduleContact(baseTime + GameServer.Core.Projectiles.ProjectileRuntime.Time(delaySeconds), WaveCurrent, () =>
            {
                double waveAt = ProjectileWorldTime(player);
                ApplyWave(wave, waveAt);
                session.Enqueue(() => EnemyDebuffsTick(player, waveAt));
            });
        }
        ScheduleWave(primaryWave, CascadeDelay(gem.Stats, 0));
        ScheduleWave(sidewaysWave, CascadeDelay(gem.Stats, 2));
    }

    static bool IsHexblastEffect(string? effect) => effect is "Hexblast" or "HexblastAltX" or "HexblastAltY";

    static MonsterCurses.Curse? HexblastHex(SpawnedMonster monster, double now)
    {
        MonsterCurses.Curse? chosen = null;
        foreach (var curse in monster.Curses.Applications)
            if (!curse.Mark && curse.Until > now && (chosen is null || curse.Until < chosen.Until))
                chosen = curse;
        return chosen;
    }

    static void TryConsumeHexblastHex(Player player, uint id, SpawnedMonster monster, MonsterCurses.Curse curse,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> skill, double now)
    {
        // Helmet enchantments belong to the caster. Placed skills and totems use their captured stats.
        const uint keepHex = Stat.HexblastPctChanceToNotConsumeHex;
        long chance = (long)caster.GetValueOrDefault(keepHex) + skill.GetValueOrDefault(keepHex);
        if (chance >= 100 || chance > 0 && RandomRolls.Chance((int)chance, 100, AreaRng(player))) return;
        RemoveMonsterCurseApplication(player, id, monster, curse, now);
    }

    static void RemoveMonsterCurseApplication(Player player, uint id, SpawnedMonster monster,
        MonsterCurses.Curse curse, double now)
    {
        if (monster.Curses.FindApplication(curse.Caster, curse.Effect, curse.IgnoresLimit)?.Buff != curse.Buff) return;
        if (monster is { Hostile: true, Dead: false, Life: > 0 }) monster.Curses.SettleSoulThresholds(now);
        GrantHexSoulsLocked(player, monster, now);
        if (!monster.Curses.RemoveApplication(curse, now)) return;
        var key = (curse.Caster, curse.Effect);
        if (monster.Curses.Presented.GetValueOrDefault(key) is { } presented && presented.Buff == curse.Buff)
        {
            monster.Curses.Presented.Remove(key);
            player.Area.Buffs.Clear(id, presented.Row, presented.BuffCaster, tag: presented.Buff);
        }
        if (curse.TriggerOnEnd is not null) monster.PresentationChanged?.Invoke();
    }

    /// <summary>Removes this player's owned curses from a single monster. When <paramref name="allOwned"/> is true
    /// (player death or area leave), removes every curse owned by the player (timed hexes, marks, and curse auras).
    /// When false (gem/equipment swap), removes non-aura hexes and marks whose captured skill source lifetime is no
    /// longer current.</summary>
    internal static void RemovePlayerCursesOnMonsterLocked(Player player, uint id, SpawnedMonster m, bool allOwned)
    {
        if (!m.HasCurses || m.Curses.All.Count == 0) return;
        List<MonsterCurses.Curse>? remove = null;
        foreach (var curse in m.Curses.Applications)
        {
            if (allOwned)
            {
                if (curse.OwnerPlayerId == player.Id || curse.Caster == player.Id && curse.Aura)
                    (remove ??= []).Add(curse);
            }
            else if (curse.OwnerPlayerId == player.Id && !curse.Aura && curse.SourceLifetime is { } lifetime
                && !GemSourceLifetimeCurrentLocked(player, curse.Skill, curse.SkillEffect, lifetime))
                (remove ??= []).Add(curse);
        }
        if (remove is null) return;
        bool activeMonster = ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m);
        double now = AreaTime(player);
        if (m is { Hostile: true, Dead: false, Life: > 0 }) m.Curses.SettleSoulThresholds(now);
        GrantHexSoulsLocked(player, m, now);
        foreach (var curse in remove)
        {
            if (!m.Curses.RemoveApplication(curse, now)) continue;
            var key = (curse.Caster, curse.Effect);
            if (m.Curses.Presented.GetValueOrDefault(key) is not { } presented || presented.Buff != curse.Buff) continue;
            m.Curses.Presented.Remove(key);
            if (activeMonster) player.Area.Buffs.Clear(id, presented.Row, presented.BuffCaster, tag: presented.Buff);
        }
        if (activeMonster) m.PresentationChanged?.Invoke();
    }

    /// <summary>Removes this player's owned curses across all monsters in the current area. Call on player death or
    /// area leave (<paramref name="allOwned"/>: true) or gem/equipment retirement (false).</summary>
    public static void RemovePlayerCursesLocked(Player player, bool allOwned)
    {
        if (player.Area is not { } area) return;
        foreach (var (id, m) in area.Monsters) RemovePlayerCursesOnMonsterLocked(player, id, m, allOwned);
        foreach (var (id, m) in area.DormantRoster) RemovePlayerCursesOnMonsterLocked(player, id, m, allOwned);
    }

    // Only Profane Proxy Skitterbots (Reservations.Fighters) share the player's curse limit;
    // Animate Guardian and Spectres (Summons.Fighters) have their own independent entity curse limits.
    static bool IsOwnedPlayerMinionEmitter(Player player, uint id) =>
        player.Reservations.Fighters.ContainsKey(id);

    static int RemoveMonsterCursesForNova(Player player, SpawnedMonster monster, double now)
    {
        if (!monster.HasCurses) return 0;
        var active = monster.Curses.Applications.Where(c => c.Until > now).ToArray();
        foreach (var curse in active) RemoveMonsterCurseApplication(player, monster.ObjectId, monster, curse, now);
        if (active.Length > 0) monster.PresentationChanged?.Invoke();
        return active.Select(c => c.Effect).Distinct(StringComparer.Ordinal).Count();
    }

    internal static void ClearMonsterCursesLocked(Player player, SpawnedMonster monster, bool includeMarks)
    {
        if (!monster.HasCurses) return;
        var removed = monster.Curses.Applications.Where(c => includeMarks || !c.Mark).ToArray();
        if (removed.Length == 0) return;
        uint id = monster.ObjectId != 0 ? monster.ObjectId
            : player.Area.Monsters.FirstOrDefault(p => ReferenceEquals(p.Value, monster)).Key;
        foreach (var curse in removed) RemoveMonsterCurseApplication(player, id, monster, curse, AreaTime(player));
        monster.PresentationChanged?.Invoke();
    }

    static bool WitchbaneImmunityActive(Player player, double now) =>
        player.PlayerLife > 0 && player.WitchbaneImmunityUntil > now;

    static void WitchbaneOnKill(Player player, SpawnedMonster target, double now)
    {
        double until = target.NonAuraHexUntilAtDeath;
        if (until <= Math.Max(now, player.WitchbaneImmunityUntil) || player.PlayerLife == 0
            || RawStatSourceValues(player).GetValueOrDefault(Stat.ImmuneToCursesOnKillingCursedEnemyForRemainingDurationOfCurse) == 0)
            return;
        player.WitchbaneImmunityUntil = until;
        if (HasMapHexes(MapModsOf(player))) RecomputePoolsAndSpeed(player);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
        player.AuraStatsDirty = true;
    }

    // A curse aura of the player (Blasphemy): its gem and radius, the zone's (EnemyDebuffs.Rules' CurseZone).
    record struct CurseAura(AuraCatalog.Aura Aura, SupportedGem Gem, int Radius, int MadnessSeconds);

    // The player's curse auras now, within the curse limit, and the stats their curses read.
    static CurseAura[] CurseAuras(Player player, out IReadOnlyDictionary<uint, int>? playerStats)
    {
        var active = player.Auras.Values.Where(a => CurseCatalog.Hex(a.EffectId) && !ExternalTemporalChains(player, a.EffectId)).ToArray();
        var stats = active.Length > 0 ? CharacterPlayerStats(player) : null;
        playerStats = stats;
        return [.. active.TakeLast(stats is null ? 0 : CurseLimit(player, stats))
            .Select(a => (Aura: a, Gem: SupportedSkill(player, a.SkillId)))
            .Select(a => new CurseAura(a.Aura, a.Gem, CurseRadius(player, a.Aura.SkillId, true, a.Gem, stats),
                a.Gem.Stats.GetValueOrDefault(Stat.SupportBlasphemyEnemiesGainMalignantMadnessIfInAuraForXSeconds)))];
    }

    static bool HasSelfCurseAura(Player player)
    {
        if (player.Auras.Count == 0 || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || InTown(player) || InGracePeriod(player)) return false;
        if (HasSkitterOwnerHex(player)) return true;
        foreach (var aura in player.Auras.Values)
            if (CurseCatalog.Hex(aura.EffectId) && !ExternalTemporalChains(player, aura.EffectId)
                && SupportedSkill(player, aura.SkillId).Stats.GetValueOrDefault(Stat.CurseAurasAlsoAffectYou) != 0)
                return true;
        return false;
    }

    // Whether one of the player's Skitterbots currently puts a Profane Proxy hex on them (optionally a specific skill).
    static bool HasSkitterOwnerHex(Player player, ushort? skill = null)
    {
        var fighters = player.Reservations.Fighters;
        if (fighters.Count == 0) return false;
        foreach (var fighter in fighters.Values)
            if (SkitterAuras.TryGetValue(fighter, out var state) && state.OwnerHex is { } hex
                && (skill is null || hex.Skill == skill))
                return true;
        return false;
    }

    sealed class SelfCurseAura(ushort skill, IReadOnlyDictionary<uint, int> source, double multiplier)
    {
        public readonly ushort Skill = skill;
        public IReadOnlyDictionary<uint, int> Source = source;
        public double Multiplier = multiplier;
    }

    static bool RemoveAllSelfCurseAuras(PlayerDebuffSet set)
    {
        bool removed = false;
        lock (set)
        {
            for (int i = set.Active.Count - 1; i >= 0; i--)
                if (set.Active[i].Holder is SelfCurseAura)
                {
                    set.Active.RemoveAt(i);
                    removed = true;
                }
            if (removed) set.Revision++;
        }
        return removed;
    }

    static bool StepSelfCurseAuras(Player player, PlayerDebuffSet set, double now, bool hasSource)
    {
        if (!hasSource) return RemoveAllSelfCurseAuras(set);
        var stats = PlayerStatValues(player);
        if (PlayerRejectsCurse(player, now, stats)) return RemoveAllSelfCurseAuras(set);

        bool changed = false;
        List<SelfCurseAura>? existingSources = null;
        lock (set)
        {
            for (int i = 0; i < set.Active.Count; i++)
                if (set.Active[i].Holder is SelfCurseAura source)
                    (existingSources ??= []).Add(source);
        }
        if (existingSources is not null)
        {
            HashSet<SelfCurseAura>? toRemove = null;
            for (int i = 0; i < existingSources.Count; i++)
            {
                var source = existingSources[i];
                if (HasSkitterOwnerHex(player, source.Skill)) continue;
                if (!player.Auras.TryGetValue(source.Skill, out var live)
                    || !CurseCatalog.Hex(live.EffectId) || ExternalTemporalChains(player, live.EffectId)
                    || SupportedSkill(player, live.SkillId).Stats
                        .GetValueOrDefault(Stat.CurseAurasAlsoAffectYou) == 0)
                    (toRemove ??= []).Add(source);
            }
            if (toRemove is not null)
            {
                lock (set)
                {
                    for (int i = set.Active.Count - 1; i >= 0; i--)
                        if (set.Active[i].Holder is SelfCurseAura source && toRemove.Contains(source))
                        {
                            set.Active.RemoveAt(i);
                            changed = true;
                        }
                    if (changed) set.Revision++;
                }
            }
        }
        foreach (var aura in player.Auras.Values)
        {
            if (!CurseCatalog.Hex(aura.EffectId) || ExternalTemporalChains(player, aura.EffectId)) continue;
            var curse = SupportedSkill(player, aura.SkillId).Stats;
            if (curse.GetValueOrDefault(Stat.CurseAurasAlsoAffectYou) == 0) continue;
            Hold(aura.SkillId, aura.EffectId, curse, aura.PerAuraEffectPct);
        }
        var fighters = player.Reservations.Fighters;
        foreach (var fighter in fighters.Values)
            if (SkitterAuras.TryGetValue(fighter, out var state) && state.OwnerHex is { } hex)
                Hold(hex.Skill, hex.Effect, hex.Gem.Stats, 0);
        return changed;

        void Hold(ushort skill, string effectId, IReadOnlyDictionary<uint, int> curse, int perAura)
        {
            if (!CurseCatalog.All.TryGetValue(effectId, out var definition)) return;
            string effect = definition.Family ?? effectId;
            int increased = CasterCurseEffect(effect, false, stats, curse) + perAura;
            double more = CurseSupportEffect(curse)
                * (stats.GetValueOrDefault(Stat.KeystoneHexMaster) + curse.GetValueOrDefault(Stat.KeystoneHexMaster) != 0 ? .8 : 1);
            double factor = PlayerHexMultiplier(effect, curse, stats, increased, more);
            bool matched = false;
            lock (set)
            {
                for (int i = 0; i < set.Active.Count; i++)
                    if (set.Active[i].Holder is SelfCurseAura existing && existing.Skill == skill)
                    {
                        matched = existing.Multiplier == factor && ReferenceEquals(existing.Source, curse);
                        break;
                    }
            }
            if (matched) return;
            var values = PlayerHexStats(effect, curse, factor);
            ushort instance = player.Area.Buffs.NextInstance();
            lock (set)
            {
                int oldIndex = -1;
                SelfCurseAura? held = null;
                for (int i = 0; i < set.Active.Count; i++)
                    if (set.Active[i].Holder is SelfCurseAura existing && existing.Skill == skill)
                    { oldIndex = i; held = existing; break; }
                if (held is not null && held.Multiplier == factor && ReferenceEquals(held.Source, curse)) return;
                if (oldIndex >= 0 && SameStats(set.Active[oldIndex].Stats, values))
                {
                    held!.Source = curse;
                    held.Multiplier = factor;
                    return;
                }
                if (oldIndex >= 0) set.Active.RemoveAt(oldIndex);
                set.Active.Add(new(instance, definition.Buff, player.Id, values, double.PositiveInfinity,
                    new SelfCurseAura(skill, curse, factor)) { EndsOnDeath = true });
                set.Revision++;
                changed = true;
            }
        }
    }

    const ushort MaledictionBuffRow = 1091;

    // One monster's curses: a mark ends with its monster or caster, a curse aura's with its zone (inAura), and what
    // changed is shown.
    static void PresentMaledictionLocked(Player player, uint id, SpawnedMonster monster, double now)
    {
        if (!monster.Dead && monster.Life > 0 && MaledictionPct(monster, now) != 0)
            player.Area.Buffs.Keep(id, new(MaledictionBuffRow, id));
        else if (player.Area.Buffs.Has(id, MaledictionBuffRow, id))
            player.Area.Buffs.Clear(id, MaledictionBuffRow, id);
    }

    static string CanonicalCurseEffect(string effect) =>
        CurseCatalog.All.TryGetValue(effect, out var def) ? def.Family ?? effect : effect;

    static void StepCursesLocked(Player player, CurseAura[] auras, FlaskCurseAura[] flaskAuras,
        IReadOnlyDictionary<uint, int>? playerStats, uint id, SpawnedMonster m,
        double now, Func<ushort, bool> inAura, Func<string, bool> inFlaskAura)
    {
        if (m.HasCurses && m.Curses.All.Count > 0 && MonsterConsecrationBlocksCurses(player.Area, m, now))
            RemoveMonsterCursesForNova(player, m, now);
        bool hasCurses = m.HasCurses;
        if (hasCurses || auras.Length > 0 || flaskAuras.Length > 0)
        {
            bool dead = m.Dead || m.Life == 0;
            if (hasCurses && !dead && m.Hostile) m.Curses.SettleSoulThresholds(now);
            bool canApplyAura = (auras.Length > 0 || flaskAuras.Length > 0) && player.PlayerLife > 0 && !dead && !InTown(player) && playerStats is not null;
            int selectedAuraCount = 0, selectedFlaskCount = 0;
            Span<int> selectedAuraIdx = !canApplyAura ? default
                : auras.Length <= 16 ? stackalloc int[auras.Length] : new int[auras.Length];
            Span<int> selectedFlaskIdx = !canApplyAura ? default
                : flaskAuras.Length <= 16 ? stackalloc int[flaskAuras.Length] : new int[flaskAuras.Length];
            if (canApplyAura)
            {
                int limit = CurseLimit(player, playerStats!);
                if (limit > 0)
                {
                    for (int i = 0; i < auras.Length && selectedAuraCount < limit; i++)
                    {
                        var aura = auras[i];
                        if (!inAura(aura.Aura.SkillId)) continue;
                        string family = CanonicalCurseEffect(aura.Aura.EffectId);
                        bool duplicate = false;
                        for (int j = 0; j < selectedAuraCount; j++)
                            if (string.Equals(CanonicalCurseEffect(auras[selectedAuraIdx[j]].Aura.EffectId), family, StringComparison.Ordinal))
                            { duplicate = true; break; }
                        if (!duplicate) selectedAuraIdx[selectedAuraCount++] = i;
                    }
                    for (int i = 0; i < flaskAuras.Length && selectedAuraCount + selectedFlaskCount < limit; i++)
                    {
                        var flask = flaskAuras[i];
                        if (!inFlaskAura(flask.Effect)) continue;
                        string family = CanonicalCurseEffect(flask.Effect);
                        bool duplicate = false;
                        for (int j = 0; j < selectedAuraCount; j++)
                            if (string.Equals(CanonicalCurseEffect(auras[selectedAuraIdx[j]].Aura.EffectId), family, StringComparison.Ordinal))
                            { duplicate = true; break; }
                        for (int j = 0; !duplicate && j < selectedFlaskCount; j++)
                            if (string.Equals(CanonicalCurseEffect(flaskAuras[selectedFlaskIdx[j]].Effect), family, StringComparison.Ordinal))
                            { duplicate = true; break; }
                        if (!duplicate) selectedFlaskIdx[selectedFlaskCount++] = i;
                    }
                }
            }
            if (hasCurses && m.Curses.All.Count > 0)
            {
                List<MonsterCurses.Curse>? remove = null;
                foreach (var curse in m.Curses.Applications)
                {
                    if (curse.Mark && (dead && !curse.RemainsOnDeath || curse.Caster == player.Id && player.PlayerLife == 0))
                        (remove ??= []).Add(curse);
                    else if (curse.Aura)
                    {
                        if (curse.Caster == player.Id)
                        {
                            bool keep = player.PlayerLife > 0 && !dead && !InTown(player);
                            if (keep)
                            {
                                keep = false;
                                if (curse.Skill == 0)
                                {
                                    for (int i = 0; i < selectedFlaskCount; i++)
                                        if (string.Equals(CanonicalCurseEffect(flaskAuras[selectedFlaskIdx[i]].Effect), curse.Effect, StringComparison.Ordinal))
                                        { keep = true; break; }
                                }
                                else
                                {
                                    for (int i = 0; i < selectedAuraCount; i++)
                                    {
                                        var aura = auras[selectedAuraIdx[i]];
                                        if (aura.Aura.SkillId == curse.Skill
                                            && string.Equals(CanonicalCurseEffect(aura.Aura.EffectId), curse.Effect, StringComparison.Ordinal))
                                        { keep = true; break; }
                                    }
                                }
                            }
                            if (!keep) (remove ??= []).Add(curse);
                        }
                        else if (curse.OwnerPlayerId != 0 && curse.OwnerPlayerId != player.Id
                            && CurseOwnerInArea(player, curse.OwnerPlayerId) is null)
                            (remove ??= []).Add(curse);
                    }
                    else if (curse.OwnerPlayerId != 0)
                    {
                        var owner = CurseOwnerInArea(player, curse.OwnerPlayerId);
                        if (owner is null
                            || curse.SourceLifetime is { } lifetime
                                && (ReferenceEquals(owner, player)
                                    ? !GemSourceLifetimeCurrentLocked(player, curse.Skill, curse.SkillEffect, lifetime)
                                    : lifetime.Retired))
                            (remove ??= []).Add(curse);
                    }
                }
                if (remove is not null)
                    for (int i = 0; i < remove.Count; i++)
                        m.Curses.RemoveApplication(remove[i], now);
            }
            for (int i = 0; i < selectedAuraCount; i++)
            {
                var aura = auras[selectedAuraIdx[i]];
                // A hex aura's own aura-effect term (The Sundered Will's chaos share, stamped by WithCasterAuraStamps)
                // adds to its curse effect: the line reads "Auras from Chaos Skills", not "Non-Curse Auras".
                ApplyCurseLocked(player, m, aura.Aura.SkillId, now, true, aura.Gem, playerStats,
                    aura.Aura.PerAuraEffectPct, 1);
            }
            for (int i = 0; i < selectedFlaskCount; i++)
            {
                var flask = flaskAuras[selectedFlaskIdx[i]];
                ApplyCurseDataLocked(player, m, 0, flask.Effect, flask.Stats, now, true, playerStats!);
            }
            if (m.HasCurses)
            {
                if (m.Curses.All.Count > 0) m.Curses.Expire(now, rewardSouls: !dead && m.Hostile);
                // A curse change can be the last wake before expiry. Read its new rate on this frame.
                if (m.StatsDirty && m.Curses.Version != m.Curses.PresentedVersion) m.RebuildStats();
                if (m.Curses.All.Count > 0)
                {
                    var effects = m.Effects;
                    bool unaffectedTc = effects[Stat.UnaffectedByTemporalChains] != 0
                        || effects[Stat.VirtualUnaffectedByTemporalChains] != 0;
                    int tcExpiry = unaffectedTc ? m.Curses[Stat.BuffTimePassedPlusPctOtherThanTemporalChains] : 0;
                    int Get(uint key) => effects[key]
                        - (key == Stat.BuffTimePassedPlusPctOtherThanTemporalChains ? tcExpiry : 0);
                    m.Curses.Retime(now, RecipientEffectTime.Rate(5, Get), RecipientEffectTime.Rate(5, Get, temporalChains: true));
                }
                MonsterCurses.Curse? Visible(uint caster, string effect) =>
                    m.Curses.ForPresentation(caster, effect, dead, m.CorpseConsumed);
                if (m.Curses.Presented.Count > 0)
                {
                    var changed = m.Curses.Presented.Values.Where(c => Visible(c.Caster, c.Effect) is not { } next
                        || next.Buff != c.Buff || next.Until != c.Until || next.VisibleRow(now) != c.Row).ToArray();
                    foreach (var old in changed)
                    { player.Area.Buffs.Clear(id, old.Row, old.BuffCaster, tag: old.Buff); m.Curses.Presented.Remove((old.Caster, old.Effect)); }
                }
                // A curse is its caster's; each application its own buff (its tag), so a renewed curse restarts its countdown.
                if (m.Curses.All.Count > 0)
                    foreach (var key in m.Curses.All.Keys)
                    {
                        if (m.Curses.Presented.ContainsKey(key) || Visible(key.Caster, key.Effect) is not { } curse) continue;
                        ushort row = curse.VisibleRow(now);
                        player.Area.Buffs.Set(id, new(row, curse.BuffCaster, curse.Skill, Tag: curse.Buff,
                            U68: double.IsFinite(curse.Until) ? Buff.Seconds(curse.Until - now) : null));
                        m.Curses.Presented[(curse.Caster, curse.Effect)] = row == curse.Row ? curse : curse with { Row = row };
                    }
                GrantHexSoulsLocked(player, m, now);
                ReleaseEndedDoomBlastsLocked(player, m, now);
            }
        }
        PresentMaledictionLocked(player, id, m, now);
        bool anyActiveCurse = m.HasCurses && m.Curses.All.Count > 0;
        if (anyActiveCurse) anyActiveCurse = m.Curses.HasActive(now);
        bool unaffectedByTemporalChains = m.Effects[Stat.UnaffectedByTemporalChains] != 0
            || m.Effects[Stat.VirtualUnaffectedByTemporalChains] != 0;
        double slow = !anyActiveCurse || unaffectedByTemporalChains ? 0
            : m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                ? m.Curses[Stat.TemporalChainsActionSpeedPlusPctVsRareOrUniqueFinal] : m.Curses[Stat.TemporalChainsActionSpeedPlusPctFinal];
        if (!ExternalTemporalChains(player, "TemporalChains"))
        {
            double oldRate = m.RecipientDebuffRate;
            int shapersPresence = m.Hostile ? 0 : ShapersPresenceForAlly(player.Area, id);
            double rate;
            if (shapersPresence == 0 && !anyActiveCurse && m.EncounterStats is null && m.BuffStats is null
                && m.TemporaryStats.Count == 0 && ReferenceEquals(m.Mods, MonsterModSet.None))
                rate = 1;
            else
            {
                var effects = m.Effects;
                int curseExpiry = unaffectedByTemporalChains && anyActiveCurse
                    ? m.Curses[Stat.BuffTimePassedPlusPctOtherThanTemporalChains] : 0;
                rate = RecipientEffectTime.Rate(2, n => effects[n]
                    + (n == Stat.BuffTimePassedPlusPct ? shapersPresence
                        : n == Stat.BuffTimePassedPlusPctOtherThanTemporalChains ? -curseExpiry : 0));
            }
            if (rate != oldRate)
            {
                SettleBleeding(m, now);
                double oldIgniteRate = m.Ignites.ExpiryRate, oldAilmentRate = m.Ailments.ExpiryRate;
                m.Ignites.SetExpiryRate(now, rate); m.Poisons.SetExpiryRate(now, rate); m.Ailments.SetExpiryRate(now, rate);
                m.RetimeSourceMarks(InflictedKeys[(int)AilmentType.Poison], now, oldRate, rate);
                RetimeAilmentMarksLocked(m, now, oldIgniteRate, oldAilmentRate);
                RetimeGlacialCageChills(m, now, oldRate, rate);
                RetimePetrification(player.Area, id, m, now, oldRate, rate);
                m.Decay.SetExpiryRate(now, rate);
                RetimeSearingBondBurns(m, now, rate);
                if (!m.Contagion.Idle) m.Contagion.SetExpiryRate(now, rate);
                m.Bane?.SetExpiryRate(now, rate);
                RetimeFrigidBondDamage(m, now, rate);
                if (LeechReflectionDots.TryGetValue(m, out var reflection)) reflection.SetExpiryRate(now, rate);
                m.EssenceDrain.SetExpiryRate(now, rate);
                m.RuleAilments.SetExpiryRate(now, rate);
                m.SpiderWebs.SetExpiryRate(now, rate);
                m.TauntedUntil = RecipientEffectTime.RetimedDeadline(m.TauntedUntil, now, oldRate, rate);
                RetimeMinionTaunt(player, id, m, now, oldRate, rate);
                m.IntimidatedUntil = RecipientEffectTime.RetimedDeadline(m.IntimidatedUntil, now, oldRate, rate);
                RetimeContactDebuffs(player, id, m, now, oldRate, rate);
                m.CoveredInFrostUntil = RecipientEffectTime.RetimedDeadline(m.CoveredInFrostUntil, now, oldRate, rate);
                if (m.CoveredInAshUntil > now)
                {
                    m.CoveredInAshUntil = RecipientEffectTime.RetimedDeadline(m.CoveredInAshUntil, now, oldRate, rate);
                    PresentCoveredInAshLocked(player.Area, id, m, now);
                }
                m.RecipientDebuffRate = rate;
                RetimePestilentStrike(player, id, m, now, oldRate, rate);
                RetimeSoulrendDamage(player.Area, id, m, now, oldRate, rate);
                RetimeDarktongueKissDamage(player.Area, id, m, now, oldRate, rate);
                RetimeBlight(m, now, oldRate, rate);
                RetimeScorchingRay(m, now, oldRate, rate);
                RetimeVoidGaze(m, now, oldRate, rate);
                RetimeMistyReflection(player, id, m, now, oldRate, rate);
                RetimeFleshrendDamage(m, now, oldRate, rate);
                TrackAttachedBrandExpiryRate(m, now, rate);
                RetimeWintertideEnd(player.Area, id, m, now, oldRate, rate);
                RetimeBloodSpells(player.Area, id, m, now, oldRate, rate);
                m.Ruptures.SetExpiryRate(now, rate);
                SetBleedingExpiryRate(m, now);
            }
            // SlowestActionFactor is <= 1, so when slow == 0 (no Temporal Chains), Max(floor, 1) is always 1.
            m.ReceivedActionFactor = slow == 0 ? 1 : Math.Max(BossMods.SlowestActionFactor(m.Variety), TemporalChainsActionFactor(slow));
            m.ReceivedActionUntil = slow != 0 ? double.PositiveInfinity : now;
        }
        if (m.HasCurses && m.Curses.PresentedVersion != m.Curses.Version)
        {
            var keys = m.Curses.PresentedStats.Concat(m.Curses.Stats.Keys).Distinct().ToArray();
            var effects = m.Effects;
            SetStats(player, id, keys.Where(StatCatalog.IsClientId)
                .Select(n => (n, effects[n] + SpiderRecipientStat(m, n, now))));
            m.Curses.PresentedStats.Clear(); m.Curses.PresentedStats.UnionWith(m.Curses.Stats.Keys);
            m.Curses.PresentedVersion = m.Curses.Version;
        }
    }
}
