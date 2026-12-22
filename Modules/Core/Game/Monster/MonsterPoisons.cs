using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    // Assassin Toxic Delivery: poisons the player inflicted recently, counted in RecentEvents (pruned to its window and
    // cleared with the player's other recent events).
    const string PoisonsInflictedEvent = "poisons_inflicted";

    static int RecentPoisonDurationPct(Player player, int perPoison, double now)
    {
        if (perPoison == 0) return 0;
        long count = player.RecentEvents.Amount(PoisonsInflictedEvent, now);
        if (count <= 0) return 0;
        long pct = count * perPoison;
        // "up to a maximum of 100%" applies to the increase; the reduced form has no cap.
        return ActorScale.Saturate(perPoison > 0 ? Math.Min(100L, pct) : pct);
    }

    static readonly string[] BeastProjectileChanceInputs = ["raw_chance"];

    static MonsterPoisons.Settings PoisonSettingsFrom(IEnumerable<(uint Stat, int Value)> rows, string hand, Func<uint, int> get,
        IReadOnlyDictionary<uint, int>? local = null, bool projectileAttack = false,
        bool applyTriggeredSpellPoison = false, Player? player = null, bool melee = false, string? weaponClass = null)
    {
        long criticalChance = 0;
        if (hand is "main_hand" or "off_hand")
        {
            long dagger = get(Stat.ChanceToPoisonOnCriticalStrikeWithDaggerPct)
                + (get(Stat.PoisonOnCriticalStrikeWithDagger) != 0 ? 100L : 0);
            long bow = get(Stat.ChanceToPoisonOnCriticalStrikeWithBowPct)
                + (get(Stat.PoisonOnCriticalStrikeWithBow) != 0 ? 100L : 0);
            if (dagger != 0 || bow != 0)
            {
                if (weaponClass is null && player is not null)
                    weaponClass = HandWeapon(player, hand == "off_hand" ? AttackHand.Off : AttackHand.Main).ItemClass;
                if (weaponClass == "Bow") criticalChance = bow;
                else if (WeaponTypeDamage.FamilyOf(weaponClass) == "dagger" || WeaponIdentity.AllOneHandMelee(local))
                    criticalChance = dagger;
            }
        }
        var settings = MonsterPoisons.Settings.From(rows, hand, get, local, projectileAttack,
            UnappliedAilmentDurationPct(player, StatConditions.PoisonedEnemy, get));
        if (projectileAttack && settings.ProjectileChance > 0 && Quantities.HasOverrides)
        {
            int raw = get(Stat.ProjectileAttacksChanceToPoisonOnHitPctIfYouHaveBeastMinion);
            int chance = (int)Math.Clamp(Quantities.Of("poison_beast_projectile_chance_clamped",
                settings.ProjectileChance, BeastProjectileChanceInputs, [raw], player is null ? null : LeagueFor(player)), 0, 100);
            settings = settings with { ProjectileChance = chance };
        }
        double factor = Math.Max(0, 1 + get(Stat.UniqueVolkuursClutchPoisonDurationPlusPctFinal) / 100d);
        bool alwaysPoisons = applyTriggeredSpellPoison && get(Stat.TriggeredSpellsPoisonOnHit) != 0;
        var duration = settings.RecentDuration is { } recent ? recent with { VolkuurFactor = factor } : (MonsterPoisons.DurationInputs?)null;
        return settings with
        {
            Seconds = player is not null && duration is { } captured
                ? captured.Seconds(RecentPoisonDurationPct(player, captured.PerPoison, AreaTime(player)))
                : settings.Seconds * factor,
            RecentDuration = duration,
            MeleeAttack = melee && !projectileAttack,
            WeaponDoubleDamageChance = hand is "main_hand" or "off_hand"
                ? local?.GetValueOrDefault(Stat.LocalChanceForPoisonDamagePlus100PctFinalInflictedWithThisWeapon) ?? 0 : 0,
            WeaponChance = hand is "main_hand" or "off_hand" && local?.GetValueOrDefault(Stat.LocalPoisonOnHit) is not (null or 0)
                ? ActorScale.Saturate(100L + settings.WeaponChance) : settings.WeaponChance,
            WeaponCriticalChance = ActorScale.Saturate(settings.WeaponCriticalChance + criticalChance),
            Chance = alwaysPoisons ? 100 : settings.Chance,
            TriggeredSpellPoisonsOnHit = alwaysPoisons,
            AllDamageWithTriggeredSpell = applyTriggeredSpellPoison && get(Stat.TriggeredSpellsAllDamageCanPoison) != 0,
        };
    }

    /// <summary>BuffDefinitions row 10 <c>poison</c>.</summary>
    public const ushort PoisonBuffRow = 10;

    /// <summary>A skill's poison damage and duration, as <see cref="SupportedIgnite"/>: its panel poison rows.</summary>
    public static MonsterPoisons.Settings SupportedPoison(Player player, ushort skillId, bool spell,
        IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0,
        SupportedHitInputs? capturedInputs = null, int addedChaos = 0)
    {
        var get = SupportedAilmentStats(player, skillId, playerStats, capturedInputs);
        var inputs = capturedInputs ?? SupportedHitInputsFor(player, skillId, weapon: weapon, addedChaos: addedChaos);
        string hand = inputs?.Secondary == true ? "secondary" : spell ? "spell" : "main_hand";
        var rows = inputs is null ? [] : SupportedAilmentRowsFrom(inputs, hand, additionalIncreased, capturePoisonAgainstVines: true);
        return WithOverheat(player, skillId, PoisonSettingsFrom(rows, hand, get,
            spell ? null : weapon is null ? MainHandLocalSources(player) : weapon.LocalSources,
            applyTriggeredSpellPoison: inputs?.ApplyTriggeredSpellPoison == true, player: player,
            melee: inputs?.Melee == true, weaponClass: weapon?.ItemClass), inputs);
    }

    /// <summary>The default melee attack's poison, from the rows <see cref="DefaultAttackIgnite"/> reads.</summary>
    public static MonsterPoisons.Settings DefaultAttackPoison(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0, DamageConversion? conversion = null,
        int? accuracy = null, TargetStateEffects targetEffects = default) =>
        DefaultAttackPoisonForContact(player, playerStats, weapon, additionalIncreased, conversion, accuracy, targetEffects);

    static MonsterPoisons.Settings DefaultAttackPoisonForContact(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SkillCatalog.Unarmed? weapon, long additionalIncreased, DamageConversion? conversion, int? accuracy,
        TargetStateEffects targetEffects, int? freshTargetIncrease = null, int poisonDotMultiplierPlus = 0)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        var sourceWeapon = weapon ?? WeaponFor(player);
        var raw = targetEffects.AddBaseTo(
            SupportedAttackDamage.Raw(sourceWeapon, Get, new(accuracy ?? PlayerAccuracy(player, playerStats)), melee: true),
            1.0, targetEffects.HasAddedBase ? AddedDamageTarget(Get) : null);
        var damageConversion = targetEffects.ApplyConversionGain(conversion ?? SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(playerStats, Stats, attack: true), sourceWeapon, Get));
        return PoisonSettingsFrom(AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true)
            {
                WeaponStats = sourceWeapon.LocalSources,
                TargetIncreases = targetEffects.AilmentIncreases,
                CapturePoisonAgainstVines = true,
                PoisonTargetConditionsKnown = freshTargetIncrease.HasValue,
                PoisonOnlyIncrease = freshTargetIncrease.GetValueOrDefault(),
                PoisonDotMultiplierPlus = Get(Stat.KeystoneAilmentCrit) == 0 ? poisonDotMultiplierPlus : 0,
            },
            raw, damageConversion, Get, additionalIncreased),
            "main_hand", Get, sourceWeapon.LocalSources, player: player, melee: true, weaponClass: sourceWeapon.ItemClass) with { TargetConditionsApplied = freshTargetIncrease.HasValue };
    }

    // A landed hit's poison: the chance the panel shows (virtual_total_{hand}_chance_to_poison_on_hit_%: the caster's and
    // the skill's stats, and for an attack its weapon's own, Settings.WeaponChance), then the monster's avoidance. Its damage
    // per second (an independent roll in the non-critical or critical range) and duration come from the hit's panel poison
    // rows (<paramref name="settings"/>, captured with the hit as its ignite's are), so a poison deals what the panel shows:
    // the hit's own increases and the monster's resistance, already in <paramref name="mitigated"/>, must not reach it.
    // Kept for mods built against it; the game's own hits use TryPoisonOnHitLocked.
    public static void PoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, SkillPoisonStats poisonSkill = default) =>
        TryPoisonOnHitLocked(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
            poisonSkill, out _, out _);
    public static bool TryPoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, out double perSecond, out double seconds) =>
        TryPoisonOnHitLocked(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
            default, out perSecond, out seconds, playerOwned: true);

    public static bool TryPoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, SkillPoisonStats poisonSkill, out double perSecond, out double seconds,
        bool playerOwned = true, bool? cursedBeforeHit = null) =>
        TryPoisonOnHitLocked(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
            poisonSkill, out perSecond, out seconds, playerOwned, cursedBeforeHit, elementalSkillChance: 0, ownHit: playerOwned);

    /// <summary>The poison of a hit already dealt and accepted (<paramref name="accepted"/>, an item or trigger skill's).
    /// A killing hit poisons the corpse too, unless it shattered, and the death snapshot (CaptureLethalStateLocked, taken
    /// before this poison) is refreshed to count it, as AilmentsOnHitLocked does for skill hits.</summary>
    static bool AcceptedHitPoisonLocked(Player player, uint id, SpawnedMonster target, MonsterHit accepted, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random)
    {
        bool killingHit = accepted.Life == 0;
        if (killingHit && target.Ailments.Shattered) return false;
        if (!TryPoisonOnHitLocked(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
                default, out _, out _, playerOwned: true, cursedBeforeHit: null, elementalSkillChance: 0, ownHit: true,
                killingHit: killingHit, targetId: id))
            return false;
        if (killingHit) target.Poisons.RememberDeath(now);
        ShowPoisonBuff(player, id, target, PoisonBuffToShow(player, target, now));
        return true;
    }

    static bool TryPoisonOnHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        MonsterPoisons.Settings settings, double now, Random random, SkillPoisonStats poisonSkill,
        out double perSecond, out double seconds, bool playerOwned, bool? cursedBeforeHit, int elementalSkillChance, bool ownHit,
        bool? wasNotChilledBefore = null, List<double>? appliedPoisonDamage = null, bool scriptedAlly = false,
        bool killingHit = false, uint targetId = 0)
    {
        perSecond = seconds = 0;
        if (settings.NeverFromCrit) critical = false;
        // killingHit: the hit that killed it still poisons the corpse (AilmentsOnHitLocked).
        if (!killingHit && (target.Dead || target.Life == 0) || target.NonTargetable || settings.OnlyFromCrit && !critical) return false;
        if (settings.TargetConditions is not null)
            settings = settings.ForTarget(target.Poisons.Stacks(now) == 0, target.Bleeds.IgnitedAt(now));
        double duration = playerOwned && settings.RecentDuration is { } recent
            ? recent.Seconds(RecentPoisonDurationPct(player, recent.PerPoison, now)) : settings.Seconds;
        if (duration <= 0) return false;
        if (!TryPoisonOnHitLockedCore(player, target, mitigated, spell, critical, playerStats, skill, settings, now, random,
            poisonSkill, duration, out perSecond, out seconds, playerOwned, cursedBeforeHit, elementalSkillChance, ownHit,
            wasNotChilledBefore, appliedPoisonDamage, scriptedAlly)) return false;
        // Here for every hit: a poison whose monster is not listed never ticks (TickPoisons), nor is its corpse's cleared.
        if (MonsterIdOf(player, target, targetId) is > 0 and var id) player.Area.ActivePoisonMonsters.Add(id);
        return true;
    }

    static bool TryPoisonOnHitLockedCore(Player player, SpawnedMonster target, DamagePacket mitigated, bool spell, bool critical,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill, MonsterPoisons.Settings settings,
        double now, Random random, SkillPoisonStats poisonSkill, double duration, out double perSecond, out double seconds,
        bool playerOwned, bool? cursedBeforeHit, int elementalSkillChance, bool ownHit, bool? wasNotChilledBefore,
        List<double>? appliedPoisonDamage, bool scriptedAlly)
    {
        perSecond = seconds = 0;
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Skill(uint name) => skill is not null && name is var key ? skill.GetValueOrDefault(key) : 0;
        int Get(uint name) => Player(name) + Skill(name);
        bool poisonAgainstVines = settings.AllDamageAgainstVines is { } vineDamage
            && (critical ? vineDamage.CriticalMax : vineDamage.Max) > 0
            && HasMonsterGraspingVinesLocked(target, now, Player(Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines));
        bool allDamage = poisonSkill.AllDamage || settings.AllDamageWithTriggeredSpell
            || poisonAgainstVines || Get(Stat.AllDamageCanPoison) != 0
            || !spell && !settings.Secondary && (settings.AllDamageWithWeapon
                || Get(Stat.TinctureApplied) != 0 && Get(Stat.AllDamageWithTincturedWeaponsCanPoison) != 0);
        var limits = MonsterPoisons.SourceLimits.Read(Get);
        double phys = limits.Allows(DamageType.Physical) ? mitigated[DamageType.Physical].Min : 0;
        double chaos = limits.ChaosBlocked ? 0 : mitigated[DamageType.Chaos].Min;
        double elemental = limits.OnlyChaos ? 0
            : (allDamage || Get(Stat.BaseFireDamageCanPoison) != 0 ? mitigated[DamageType.Fire].Min : 0)
            + (allDamage || Get(Stat.BaseColdDamageCanPoison) != 0 ? mitigated[DamageType.Cold].Min : 0)
            + (allDamage || Get(Stat.BaseLightningDamageCanPoison) != 0 ? mitigated[DamageType.Lightning].Min : 0);
        if (phys + chaos + elemental <= 0) return false;

        if (MonsterPoisons.Prohibited(Get)) return false;
        if (Get(Stat.CannotPoisonPoisonedEnemies) != 0 && target.Poisons.Stacks(now) > 0) return false;

        int stackLimit = Get(Stat.CannotPoisonEnemiesWithXPoisons);
        if (stackLimit > 0 && target.Poisons.Stacks(now) >= stackLimit) return false;
        // Scripted allies already captured their global and attack or spell chance at release.
        long chance = scriptedAlly ? settings.Chance
            : (long)Get(Stat.BaseChanceToPoisonOnHitPct) + elementalSkillChance
                + (spell ? Get(Stat.SpellsChanceToPoisonOnHitPct)
                    : settings.Secondary ? 0 : Get(Stat.ChanceToPoisonOnHitWithAttacksPct));
        chance += settings.PlacedChance;
        if (!spell && !settings.Secondary) chance += (long)settings.WeaponChance + settings.ProjectileChance;
        if (scriptedAlly && (Get(Stat.GlobalPoisonOnHit) != 0 || !spell && !settings.Secondary && Get(Stat.BaseAttacksPoison) != 0))
            chance = Math.Max(100, chance);
        if (!spell && !settings.Secondary && settings.MeleeAttack)
        {
            chance += Get(Stat.ChanceToPoisonOnMeleeHitPct);
            if (critical) chance += Get(Stat.PoisonOnMeleeCriticalStrikePct);
        }
        if (!spell && !settings.Secondary && critical) chance += settings.WeaponCriticalChance;
        if (chaos > 0)
        {
            chance += Get(Stat.ChaosDamageChanceToPoisonPct);
            if (Get(Stat.ChaosDamagePoisons) != 0) chance = Math.Max(100, chance);
        }
        bool cursed = cursedBeforeHit ?? (target.HasCurses && target.Curses.HasActive(now));
        if (cursed)
            chance += (long)Get(Stat.ChanceToPoisonPctVsCursedEnemies)
                + Get(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies);

        if (!settings.TriggeredSpellPoisonsOnHit && !poisonAgainstVines && !(cursed && Get(Stat.PoisonCursedEnemiesOnHit) != 0)
            && (chance <= 0 || !RandomRolls.Chance((int)Math.Clamp(chance, 0, 100), 100, random))) return false;
        if (CannotBePoisoned(target.Effects)) return false;
        int avoid = AvoidPoisonPct(target.Effects, critical);
        if (avoid > 0 && RandomRolls.Chance(avoid, 100, random)) return false;

        var ranges = poisonAgainstVines && settings.AllDamageAgainstVines is { } vines
            ? vines : new(settings.Min, settings.Max, settings.CriticalMin, settings.CriticalMax);
        var (min, max) = critical ? (ranges.CriticalMin, ranges.CriticalMax) : (ranges.Min, ranges.Max);
        perSecond = min + (Math.Max(min, max) - min) * random.NextDouble();
        seconds = duration * MonsterPoisons.SelfDuration(name => target.Effects[name]);
        // Master Toxicist: "Poisons you inflict during any Flask Effect have N% chance to deal 100% more Damage", rolled for
        // each poison applied.
        int doubleChance = !scriptedAlly && Get(Stat.PathfinderPoisonDamagePlus100PctFinalChanceDuringFlaskEffect) is var finalChance and > 0 && AnyFlaskEffect(player)
            ? Math.Min(finalChance, 100) : 0;
        if (!spell && !settings.Secondary && settings.WeaponDoubleDamageChance > 0)
            doubleChance = (int)Math.Clamp((long)doubleChance + settings.WeaponDoubleDamageChance, 0, 100);
        bool additionalAllowed = Get(Stat.CannotInflictAdditionalPoisons) == 0;
        int extraOnFreshTarget = additionalAllowed ? Get(Stat.AdditionalPoisonsPlusToApplyVsNonPoisonedEnemies) : 0;
        int extraWithWeapon = additionalAllowed && !spell && !settings.Secondary ? settings.AdditionalWithWeapon : 0;
        int extraFromChance = additionalAllowed
            && RandomRolls.Chance(Get(Stat.AdditionalPoisonChancePctWhenInflictingPoison), 100, random) ? 1 : 0;
        poisonSkill = poisonSkill with
        {
            AppliedByPlayer = playerOwned && ownHit,
            QuadrupleChance = !spell && !settings.Secondary ? settings.WeaponQuadrupleDamageChance : 0,
            StackLimit = stackLimit,
        };
        if (!ApplyHitPoisonsLocked(target.Poisons, now, perSecond, seconds, extraOnFreshTarget, out double appliedDps, out int appliedCount, doubleChance, random,
            ActorScale.Saturate((long)extraWithWeapon + extraFromChance), poisonSkill, KillLootSupport.Read(skill), player,
            appliedPoisonDamage: appliedPoisonDamage, preventsLifeRegeneration: playerOwned && Player(Stat.EnemiesPoisonedByYouCannotRegenLife) != 0)) return false;
        if (playerOwned)
        {
            PlagueBearerOnPoisonInflictedLocked(player, appliedDps * seconds);
            bool notChilledBefore = wasNotChilledBefore ?? PreHitNotChilledLocked(target, now);
            InflictedLocked(player, target, AilmentType.Poison, now + seconds / target.RecipientDebuffRate,
                countAsInflicted: true, playerStats: playerStats, wasNotChilledBefore: notChilledBefore);
            if (target.Hostile)
            {
                player.RecentEvents.Record(StatConditions.PoisonedEnemy, now);
                if (ownHit && appliedCount > 0 && Get(Stat.PoisonDurationPlusPctPerPoisonAppliedRecently) != 0)
                    player.RecentEvents.RecordAmount(PoisonsInflictedEvent, now, appliedCount);
            }
            if (Get(Stat.NonChilledEnemiesYouPoisonAreChilled) != 0)
            {
                int ChillStat(uint name) => ActorScale.Saturate((long)Player(name) + PanelStats.Of(name, Skill));
                ApplyIcefangChillLocked(player, target, now, ChillStat, playerStats, recoverOnNewChill: ownHit);
            }
        }
        if (!scriptedAlly) ReservationPoisonLocked(player, now);
        return true;
    }

    static bool CannotBePoisoned(MonsterModEffects e) =>
        e[Stat.CannotBePoisoned] != 0 || e[Stat.VirtualCannotBePoisoned] != 0
        || e[Stat.ImmuneToPoison] != 0 || e[Stat.VirtualImmuneToPoison] != 0;

    static int AvoidPoisonPct(MonsterModEffects e, bool critical = false) =>
        ActorScale.Saturate(CriticalAilmentAvoidance(e, critical) + e[Stat.AvoidPoisonPct] + e[Stat.BaseAvoidPoisonPct]);

    static void ApplyIcefangChillLocked(Player player, SpawnedMonster target, double now, Func<uint, int> get,
        IReadOnlyDictionary<uint, int> playerStats, bool recoverOnNewChill)
    {
        const MonsterElementalAilments.Kind chill = MonsterElementalAilments.Kind.Chill;
        if (get(Stat.NonChilledEnemiesYouPoisonAreChilled) == 0 || !target.Hostile || target.Invulnerable
            || target.Ailments.Magnitude(chill, now) > 0 || MonsterElementalAilments.CannotInflict("chill", get)) return;
        InflictedLocked(player, target, target.Ailments.WithoutDamage(chill, 2, now, get, n => target.Effects[n], stated: 10),
            countAsInflicted: true, playerStats: playerStats, recoverOnNewChill: recoverOnNewChill);
        CountKillingHitChillLocked(target, now);
    }

    static bool ApplyHitPoisonsLocked(MonsterPoisons target, double now, double perSecond, double seconds, int additional, out double appliedDps,
        int doubleChance = 0, Random? random = null, int additionalAlways = 0, SkillPoisonStats poisonSkill = default,
        KillLootSupport loot = default, Player? owner = null) =>
        ApplyHitPoisonsLocked(target, now, perSecond, seconds, additional, out appliedDps, out _, doubleChance, random, additionalAlways, poisonSkill, loot, owner);

    static bool ApplyHitPoisonsLocked(MonsterPoisons target, double now, double perSecond, double seconds, int additional, out double appliedDps, out int appliedCount,
        int doubleChance = 0, Random? random = null, int additionalAlways = 0, SkillPoisonStats poisonSkill = default,
        KillLootSupport loot = default, Player? owner = null, bool preventsLifeRegeneration = false,
        List<double>? appliedPoisonDamage = null)
    {
        // Decide whether Lethal Dose applies before inserting any poisons from this hit.
        int extra = additional > 0 && target.Stacks(now) == 0 ? additional : 0;
        extra = ActorScale.Saturate((long)extra + Math.Max(0, additionalAlways));
        if (poisonSkill.StackLimit > 0)
        {
            int remaining = poisonSkill.StackLimit - target.Stacks(now);
            if (remaining <= 0)
            {
                appliedDps = appliedCount = 0;
                return false;
            }
            extra = Math.Min(extra, remaining - 1);
        }
        int totalDouble = Math.Clamp(doubleChance + poisonSkill.DoubleChance, 0, 100);
        double totalDps = 0;
        int count = 0;
        bool AddPoison()
        {
            double dps = totalDouble > 0 && random is not null && RandomRolls.Chance(totalDouble, 100, random)
                ? perSecond * 2 : perSecond;
            if (poisonSkill.QuadrupleChance > 0 && random is not null
                && RandomRolls.Chance(poisonSkill.QuadrupleChance, 100, random)) dps *= 4;
            if (!target.Add(now, dps, seconds, loot, owner, preventsLifeRegeneration, poisonSkill.AppliedByPlayer)) return false;
            appliedPoisonDamage?.Add(dps);
            totalDps += dps;
            count++;
            return true;
        }
        bool applied = AddPoison();
        for (int i = 0; i < extra; i++) applied |= AddPoison();
        appliedDps = totalDps;
        appliedCount = count;
        return applied;
    }

    /// <summary>The 0x1c1 for the poison on this monster now, built exactly as the tick builds it: the stacks and
    /// the countdown to the last poison's end, so a hit that shows it and the tick that follows agree on one record.
    /// Only call after a hit applied a poison (the stacks are what the hit added).</summary>
    public static Buff PoisonBuffToShow(Player player, SpawnedMonster m, double now) => new(PoisonBuffRow, player.Id,
        Stacks: (ushort)Math.Clamp(m.Poisons.Stacks(now), 1, ushort.MaxValue),
        U68: Buff.Seconds(m.Poisons.Until - now), Visual: AilmentArtVisual(player, "poison"));

    /// <summary>Stage a hit's poison buff in the area's frame under lock, with the same record the tick shows: the
    /// tick then finds the same buff already shown and sends nothing again. No stat is read here; the stacks and the
    /// countdown are the monster's own counters.</summary>
    public static void ShowPoisonBuff(Player player, uint id, SpawnedMonster m, Buff buff) =>
        ShowDot(player, id, ref m.Poisons.Buff, ref m.Poisons.BuffSource, buff);

    static readonly RuleTable<SpawnedMonster, MonsterPoisons> LeechReflectionDots = new();

    static double LeechReflectionTaken(SpawnedMonster target) =>
        target.Effects[Stat.ImmuneToReflectedDamage] != 0 ? 0
        : Math.Max(0, 1 + target.Effects[Stat.ReflectDamageTakenPlusPct] / 100d);

    static void ApplyLifeLeechReflectionLocked(Player player, SpawnedMonster target, uint id, double now, int percent,
        (double Instant, double Rate, double Seconds) reflection)
    {
        if (reflection.Instant <= 0 && reflection.Seconds <= 0) return;
        var area = player.Area;
        if (id == 0) id = area.Monsters.FirstOrDefault(pair => ReferenceEquals(pair.Value, target)).Key;
        if (id == 0) return;
        if (reflection.Seconds > 0)
        {
            // The same stacking integrator handles both effects, with independent stacks and no poison status.
            var dots = LeechReflectionDots.GetOrCreateValue(target);
            dots.SetExpiryRate(now, target.RecipientDebuffRate);
            if (dots.Add(now, reflection.Rate * percent / 100d, reflection.Seconds, default, player))
                area.ActiveLeechReflectionMonsters.Add(id);
        }

        int instant = (int)Math.Min(int.MaxValue, Math.Floor(reflection.Instant * percent / 100d));
        if (instant == 0) return;
        // The accepted-hit callback precedes application of its base damage.
        area.Defer(world =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, world)
                || !world.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(target, current)
                || target.Dead || target.Life == 0 || target.Invulnerable || target.Effects[Stat.BaseCannotBeDamaged] > 0
                || target.Effects[Stat.ImmuneToReflectedDamage] != 0 || AvoidsMonsterHit(target)) return;
            ApplyMeleeThornsDamageLocked(player, id, target, DamagePacket.Of(DamageType.Chaos, instant, instant),
                ProjectileWorldTime(player));
        });
    }

    public static Task TickPoisons(Player player) => TickPoisons(player, leechReflection: false);

    static async Task TickPoisons(Player player, bool leechReflection)
    {
        var active = leechReflection ? player.Area.ActiveLeechReflectionMonsters : player.Area.ActivePoisonMonsters;
        if (active.Count == 0) return;
        var hits = new List<(uint Id, SpawnedMonster M, uint Life, Player? PoisonOwner)>();
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || active.Count == 0) return;
            double now = ProjectileWorldTime(player);
            List<uint>? done = null;
            foreach (uint id in active)
            {
                if (!player.Area.Monsters.TryGetValue(id, out var m)) { (done ??= []).Add(id); continue; }
                if (OwnedGolemActor(player, id, m) || m.IsAlliedCompanion) { (done ??= []).Add(id); continue; }
                MonsterPoisons dots;
                if (leechReflection)
                {
                    if (!LeechReflectionDots.TryGetValue(m, out var reflected)) { (done ??= []).Add(id); continue; }
                    dots = reflected;
                }
                else dots = m.Poisons;
                if (dots.Idle) { (done ??= []).Add(id); continue; }
                if (m.NonTargetable || m.EntranceGrace || m.ScriptHeld)
                {
                    dots.Advance(now, 0);
                    if (!leechReflection && (m.NonTargetable || !m.Poisons.Poisoned))
                        EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource);
                    if (dots.Idle) (done ??= []).Add(id);
                    continue;
                }
                int damage = 0;
                if (m.Dead || m.Life == 0) dots.ClearAtDeath(now);
                else
                {
                    uint damageToKill = m.Life;
                    if (m.Effects[Stat.ChaosDamageDoesNotBypassEnergyShield] != 0
                        || m.Effects[Stat.VirtualChaosDamageDoesNotBypassEnergyShield] != 0)
                        damageToKill = (uint)Math.Min(uint.MaxValue, (long)m.Life + MonsterEnergyShieldOf(m).Current);
                    double reflectionTaken = leechReflection ? LeechReflectionTaken(m) : 1;
                    if (MaimDotTaken.TryGetValue(m, out var maim) && maim.Overlaps(dots.AccruedThrough, now))
                        damage = dots.Advance(now, maim.Boundaries(dots.AccruedThrough, now),
                            at => MonsterDotTaken(m, DamageType.Chaos, at) * reflectionTaken, damageToKill);
                    else damage = dots.Advance(now, MonsterDotTaken(m, DamageType.Chaos, now, maimTaken: 0) * reflectionTaken, damageToKill);
                }
                if (damage > 0)
                {
                    uint lifeBefore = m.Life;
                    uint shieldBefore = CaptureMonsterShieldForDotLocked(player.Area, m);
                    int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, m, damage, chaos: true, AreaTime(player));
                    bool stageStarts = false;
                    var source = dots.LethalPoisonOwner;
                    var credited = source is null ? player : DotOwner(player, source);
                    if (lifeDamage > 0)
                    {
                        using var _ = new FloorDamageScope(leechReflection
                            ? FloorDamageSource.Unowned
                            : FloorDamageSource.PoisonDot);
                        (m.Life, stageStarts) = credited is null ? TakeAreaDamageLocked(player.Area, m, lifeDamage, now)
                            : TakeOwnerDamageLocked(credited, m, lifeDamage, poisonDeath: !leechReflection);
                    }
                    if (m.Life > 0) dots.ClearAdvancedDeath();
                    if (!m.EntranceGrace && !m.NonTargetable) m.Aggro = m.Life > 0;
                    if (m.Life == 0)
                    {
                        if (credited is null) CaptureLootAilmentsAtDeath(m, now);
                        m.Dead = true;
                        CleanupDeadMonsterLocked(player.Area, id, m);
                        if (source is not null) m.LastHitBy = credited;
                        if (credited is not null) CollectVaalSoulAtDeathLocked(credited, m);
                        dots.ClearAtDeath(now, poisonDeath: !leechReflection);
                        RecordDegenLoot(player.Area, m, dots.DeathLootAt ?? now, dots.DeathLoot);
                        TryProliferateIgniteOnDotKillLocked(player, credited, m, now);
                    }
                    ReportMonsterDotLocked(credited ?? player, id, m, DamageType.Chaos, damage, lifeBefore, shieldBefore, now);
                    hits.Add((id, m, m.Life, source));
                    if (stageStarts) CommitBossStage(player, id, m, now);
                }
                if (leechReflection)
                {
                    if (dots.Idle) (done ??= []).Add(id);
                }
                else if (m.Dead || m.Life == 0 || !m.Poisons.Poisoned)
                {
                    EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource);
                    if (m.Poisons.Idle) (done ??= []).Add(id);
                }
                else
                {
                    // The stacks and the countdown to the last poison's end; a new poison moves both.
                    ShowDot(player, id, ref m.Poisons.Buff, ref m.Poisons.BuffSource, PoisonBuffToShow(player, m, now));
                }
            }
            if (done is not null) foreach (uint id in done) active.Remove(id);
        }
        string died = leechReflection ? "died of reflected leech" : "died of poison";
        foreach (var (id, m, life, source) in hits)
        {
            if (life == 0)
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            if (life == 0 && DotDeathKind(m, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                        orderKey: player.Connection.LockstepClient ? uint.MaxValue : 0u),
                    $"0x01b1 monster 0x{id:x} ({m.Label}) {died}");
            else
                Note(life == 0 ? $"0x01b1 monster 0x{id:x} ({m.Label}) {died}" : null);
            if (life == 0)
            {
                if (source is not null && DotOwner(player, source) is null)
                    await MonsterKilled(player, id, m, byMinion: true, byHit: false);
                else await DotKilled(player, id, m);
            }
        }
    }
}
