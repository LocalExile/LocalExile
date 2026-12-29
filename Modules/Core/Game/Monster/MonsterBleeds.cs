using System.Net.Sockets;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] BleedDurationInputs = ["base_seconds", "increased"],
        BleedFasterInputs = ["faster"];
    // A later hit can settle a bleed without a player argument. Keep the instance's roster and area, which
    // outlive the attacker changing area, so any wearer in that same area can affect the enemy.
    sealed record BleedPresence(GameArea Area, InstanceState? Instance, WeakReference<Player> Origin);
    static readonly RuleTable<SpawnedMonster, BleedPresence> BleedAreas = new();
    static bool Has(IReadOnlyDictionary<uint, int> player, uint stat) =>
        stat is var key && player.GetValueOrDefault(key) != 0;
    public static bool BleedReflected(IReadOnlyDictionary<uint, int> player) => Has(player, Stat.BleedingReflectedToSelf)
        && !Has(player, Stat.CannotGainBleeding) && !Has(player, Stat.VirtualImmuneToBleeding)
        && !Has(player, Stat.ImmuneToBleeding);

    /// <summary>The wiki's Bleeding: a moving enemy takes 200% more damage from it (the trial spike traps' bleed too).</summary>
    public const double BleedMovingMore = 3;
    static double MovingBleedMultiplier => !Quantities.HasOverrides ? BleedMovingMore
        : Math.Max(1, Quantities.Constant("bleed_moving_multiplier", BleedMovingMore));

    /// <summary>Crimson Dance: "You can inflict Bleeding on an Enemy up to 8 times" (ReminderTextKeystoneCrimsonDance).</summary>
    public const int CrimsonDanceStacks = 8;

    /// <summary>
    /// What an attack's hit can bleed with (wiki Bleeding), in the shape of an ignite (<see cref="MonsterIgnites.Settings"/>):
    /// the context's bleeding rows (<see cref="AilmentPanelStats"/>: 70% of the hit's physical damage per second through
    /// the ailment's buckets) and the chance from bleed_on_hit_with_attacks_% and the weapon's
    /// local_chance_to_bleed_on_hit_% and fixed 25% / 50% (the panel's virtual_total_main_hand_chance_to_bleed_on_hit_%),
    /// with bleed_on_melee_attack_chance_% for a melee and bleed_on_bow_attack_chance_% for a bow attack; global_bleed_on_hit
    /// or the weapon's local_bleed_on_hit always bleed. A critical strike adds the "on Critical Strike" chances (PoB
    /// BleedChanceOnCrit): bleed_on_crit_%_with_attacks, the weapon's local_bleed_on_critical_strike_chance_% and fixed
    /// 50%, and for a melee attack bleed_on_melee_crit_chance_% (bleed_on_melee_critical_strike: always). A hit aggravates
    /// the bleeds already on its target at base_aggravate_bleeding_on_attack_hit_chance_% (a critical strike adds
    /// aggravate_bleeding_on_attack_crit_chance_%), and aggravate_inflicted_bleeding aggravates the hit's own; Crimson
    /// Dance (keystone_crimson_dance) stacks 8 instead and cannot aggravate (ReminderTextKeystoneCrimsonDance). It lasts
    /// 5 s × (1 + bleed_duration_+%, base_bleed_duration_+% and
    /// base_all_ailment_duration_+% and, for a bow, status_ailments_you_inflict_duration_+%_with_bows);
    /// faster_bleed_% and damaging_ailments_deal_damage_+%_faster multiply its damage per
    /// second and divide its duration, as ignite's faster stats do. cannot_cause_bleeding and never_damaging_ailments stop
    /// it; a physical prohibition already leaves its rows empty.
    /// </summary>
    public static MonsterIgnites.Settings BleedSettings(IEnumerable<(uint Stat, int Value)> rows, string hand,
        Func<uint, int> get, IReadOnlyDictionary<uint, int>? local, bool melee, bool bow,
        bool projectileAttack = false, Player? player = null)
    {
        bool dance = get(Stat.KeystoneCrimsonDance) != 0;
        int rawAggravate = dance ? 0 : ActorScale.Saturate((long)get(Stat.BaseAggravateBleedingOnAttackHitChancePct)
            + get(Stat.AggravateBleedingOnAttackHitChancePct));
        int aggravate = Math.Clamp(rawAggravate, 0, 100);
        int criticalAggravate = dance ? 0 : (int)Math.Clamp((long)rawAggravate + get(Stat.AggravateBleedingOnAttackCritChancePct), 0, 100);
        int aggravateOlderMs = get(Stat.AggravateBleedingOlderThanMsOnHit);
        int stacks = Math.Max(dance ? CrimsonDanceStacks : 1, Math.Clamp(get(Stat.BleedingStacksUpToXTimes), 1, 100));
        bool neverFromCrit = get(Stat.KeystoneElementalOverload) != 0;
        MonsterIgnites.Settings AggravateOnlyOrNone() => aggravate > 0 || criticalAggravate > 0 || aggravateOlderMs > 0
            ? new(0, 0, 0, 0, 0, 0, Stacks: stacks, Aggravate: aggravate, CriticalAggravate: criticalAggravate,
                NeverFromCrit: neverFromCrit) { AggravateOlderThanMs = aggravateOlderMs }
            : MonsterIgnites.Settings.None;
        if (get(Stat.CannotCauseBleeding) != 0 || get(Stat.NeverAnyAilment) != 0 || get(Stat.NeverDamagingAilments) != 0
            || get(Stat.DealNoBleedDamageOverTime) != 0
            || DamageStats.ProhibitedOverTime(DamageType.Physical, get, attack: true)) return AggravateOnlyOrNone();
        double fasterInc = (double)get(Stat.FasterBleedPct) + get(Stat.DamagingAilmentsDealDamagePlusPctFaster);
        double faster = Math.Max(0, 1 + fasterInc / 100.0);
        if (Quantities.HasOverrides)
            faster = Quantities.OfDouble("bleed_faster_multiplier", faster, BleedFasterInputs, [fasterInc]);
        if (faster <= 0) return AggravateOnlyOrNone();
        var r = rows.ToDictionary(x => x.Stat, x => x.Value);
        double Row(string bound, string kind) =>
            r.GetValueOrDefault(Stat.Of($"{bound}_bleeding_damage_to_deal_per_minute_from_{kind}_{hand}_damage")) / 60.0 * faster;
        int Local(uint name) => local?.GetValueOrDefault(name) ?? 0;
        // The fixed chances are 1 on their mods: "25% chance to cause Bleeding on Hit" is local_chance_to_bleed_on_hit_25%.
        long projectile = projectileAttack
            ? get(Stat.ProjectileAttacksChanceToBleedOnHitPctIfYouHaveBeastMinion) : 0;
        bool guaranteed = get(Stat.GlobalBleedOnHit) != 0 || Local(Stat.LocalBleedOnHit) != 0
            || projectileAttack && get(Stat.KeystoneBarbedTips) != 0;
        long chance = guaranteed ? 100
            : (long)get(Stat.BleedOnHitWithAttacksPct) + Local(Stat.LocalChanceToBleedOnHitPct)
                + 25L * Local(Stat.LocalChanceToBleedOnHit25Pct) + 50L * Local(Stat.LocalChanceToBleedOnHit50Pct)
                + (melee ? get(Stat.BleedOnMeleeAttackChancePct) : 0) + (bow ? get(Stat.BleedOnBowAttackChancePct) : 0)
                + projectile;
        long critical = chance + get(Stat.BleedOnCritPctWithAttacks) + Local(Stat.LocalBleedOnCriticalStrikeChancePct)
            + 50L * Local(Stat.LocalChanceToBleedOnCrit50Pct)
            + (melee ? get(Stat.BleedOnMeleeCriticalStrike) != 0 ? 100 : get(Stat.BleedOnMeleeCritChancePct) : 0);
        // Puncture (bleed_duration_is_skill_duration): its bleed lasts the skill's duration, with the skill duration
        // modifiers (ActiveSkills puncture: "affected by modifiers to skill duration"), then the bleed's own.
        double baseSeconds = get(Stat.BleedDurationIsSkillDuration) != 0 && get(Stat.BaseSkillEffectDuration) > 0
            ? SkillDurationModifiers.Seconds(get(Stat.BaseSkillEffectDuration), _ => 0, get,
                bow ? SkillDurationModifiers.Kinds.Bow : SkillDurationModifiers.Kinds.None)
            : Ailments.BleedDurationSeconds;
        double durInc = (double)get(Stat.BleedDurationPlusPct)
            + get(Stat.BaseBleedDurationPlusPct) + get(Stat.BaseAllAilmentDurationPlusPct)
            + UnappliedAilmentDurationPct(player, StatConditions.BledEnemy, get)
            + (bow ? get(Stat.StatusAilmentsYouInflictDurationPlusPctWithBows) : 0);
        double scaledBase = baseSeconds * Math.Max(0, 1 + durInc / 100);
        if (Quantities.HasOverrides)
            scaledBase = Quantities.OfDouble("bleed_base_duration_seconds", scaledBase, BleedDurationInputs, [baseSeconds, durInc]);
        double seconds = scaledBase / faster * MonsterIgnites.DurationMultiplier(get);
        // Rupture Support: a critical strike of the supported skill that inflicts bleeding also ruptures the target.
        bool ruptures = get(Stat.CriticalStrikesThatInflictBleedingAlsoRupture) != 0;
        int rupture = ruptures ? Math.Max(0, get(Stat.SupportRuptureBleedingDamageTakenPlusPctFinal)) : 0;
        int ruptureTimePassed = ruptures ? Math.Max(0, get(Stat.SupportRuptureBleedingTimePassedPlusPctFinal)) : 0;
        return new((int)Math.Clamp(chance, 0, 100), Row("minimum", "non_critical"), Row("maximum", "non_critical"),
            Row("minimum", "critical"), Row("maximum", "critical"), seconds, (int)Math.Clamp(critical, 0, 100),
            stacks, aggravate, criticalAggravate,
            !dance && get(Stat.AggravateInflictedBleeding) != 0, rupture,
            NeverFromCrit: neverFromCrit,
            OnlyFromCrit: get(Stat.KeystoneAilmentCrit) != 0)
        {
            Loot = KillLootSupport.Read(get),
            AggravateOlderThanMs = aggravateOlderMs,
            DoubleDamageChance = (int)Math.Clamp((long)Local(Stat.LocalChanceForBleedingDamagePlus100PctFinalInflictedWithThisWeapon)
                + get(Stat.BleedingDamagePlus100PctFinalChance), 0, 100),
            RuptureTimePassedPercent = ruptureTimePassed,
        };
    }

    /// <summary>A skill's bleed, as <see cref="SupportedIgnite"/>: none for a spell; the swung weapon
    /// (<paramref name="weapon"/>: a shield skill's shield, a dual-wielded off hand) brings its own local chance.</summary>
    public static MonsterIgnites.Settings SupportedBleed(Player player, ushort skillId, bool spell,
        IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed? weapon = null, bool melee = false,
        long additionalIncreased = 0, SupportedHitInputs? capturedInputs = null)
    {
        if (spell) return MonsterIgnites.Settings.None;
        var get = SupportedAilmentStats(player, skillId, playerStats, capturedInputs);
        var rows = capturedInputs is null
            ? SupportedAilmentRows(player, skillId, "main_hand", weapon, additionalIncreased)
            : SupportedAilmentRowsFrom(capturedInputs, "main_hand", additionalIncreased);
        bool bow = capturedInputs?.WieldingBow ?? (weapon ?? WeaponFor(player)).Bow;
        return WithOverheat(player, skillId, BleedSettings(rows, "main_hand", get,
            weapon is null ? MainHandLocalSources(player) : weapon.LocalSources, melee, bow, player: player), capturedInputs);
    }

    /// <summary>The default melee attack's bleed, from the rows <see cref="DefaultAttackIgnite"/> reads.</summary>
    public static MonsterIgnites.Settings DefaultAttackBleed(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0, DamageConversion? conversion = null,
        int? accuracy = null, TargetStateEffects targetEffects = default)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        var sourceWeapon = weapon ?? WeaponFor(player);
        var raw = targetEffects.AddBaseTo(
            SupportedAttackDamage.Raw(sourceWeapon, Get, new(accuracy ?? PlayerAccuracy(player, playerStats)), melee: true),
            1.0, targetEffects.HasAddedBase ? AddedDamageTarget(Get) : null);
        var damageConversion = targetEffects.ApplyConversionGain(conversion ?? SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(playerStats, Stats, attack: true), sourceWeapon, Get));
        return BleedSettings(AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true)
            {
                WeaponStats = sourceWeapon.LocalSources,
                TargetIncreases = targetEffects.AilmentIncreases,
                BleedIncreased = targetEffects.BleedIncreased,
                BleedMorePct = targetEffects.BleedMorePct,
                BleedDotMultiplierPlus = targetEffects.BleedDotMultiplierPlus,
            },
            raw, damageConversion, Get, additionalIncreased),
            "main_hand", Get, sourceWeapon.LocalSources, melee: true, bow: false, player: player);
    }

    // Called under the combat lock at an accepted attack hit that left the monster alive (either dealing physical
    // damage or hitting an already-bleeding target that may be aggravated): the hit's bleed and the packets of the
    // monster's bleeding buff (BuffDefinitions "bleeding", its timer to the last bleed's end), or null. Unlike ignite a
    // critical strike rolls its chance too (Settings.CriticalChance), then bleeds with the critical rows (wiki
    // Bleeding). The target's avoid_bleed_% and base_avoid_bleed_% avoid it; immune_to_bleeding and
    // cannot_gain_bleeding stop it. First the hit aggravates the bleeds already on the target, whether or not it bleeds
    // or deals physical damage (wiki Bleeding, Aggravate): they deal damage as though it moved for the rest of their
    // durations.
    static bool CanAggravateBleed(MonsterIgnites.Settings settings) =>
        settings.Aggravate > 0 || settings.CriticalAggravate > 0 || settings.AggravateOlderThanMs > 0;

    static int BleedAggravationFromCurse(SpawnedMonster target, double now) =>
        ProjectileCurseStat(target, Stat.EnemyAggravateBleedingOnAttackHitChancePctAgainstSelf, now);

    static bool CanAggravateBleed(MonsterIgnites.Settings settings, SpawnedMonster target, double now, bool attackHit = true) =>
        CanAggravateBleed(settings) || attackHit && BleedAggravationFromCurse(target, now) > 0;

    public static List<byte[]>? BleedOnHitLocked(Player player, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, bool reflect = false, bool physicalHit = true) =>
        BleedOnHitLocked(player, id, target, settings, critical, now, reflect, playerOwned: true, physicalHit: physicalHit);

    static bool CannotGainBleeding(MonsterModEffects e) =>
        e[Stat.ImmuneToBleeding] != 0 || e[Stat.VirtualImmuneToBleeding] != 0
        || e[Stat.CannotGainBleeding] != 0 || e[Stat.BaseCannotGainBleeding] != 0;

    // A hit cannot satisfy its own "against Ignited Enemies" condition.
    static int IgnitedBleedChance(SpawnedMonster target, double now, IReadOnlyDictionary<uint, int>? local) =>
        local?.GetValueOrDefault(Stat.LocalChanceBleedOnHitPctVsIgnitedEnemies) is > 0 and var chance
            && target.Ignites.IgnitedAt(now) ? Math.Min(100, chance) : 0;

    internal static List<byte[]>? BleedOnHitLocked(Player player, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, bool reflect, bool physicalHit, bool attackHit) =>
        BleedOnHitLocked(player, id, target, settings, critical, now, reflect, playerOwned: true,
            physicalHit: physicalHit, attackHit: attackHit);

    internal static List<byte[]>? BleedOnHitLocked(Player player, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, bool reflect, bool playerOwned,
        IReadOnlyDictionary<uint, int>? playerStats = null, IReadOnlyDictionary<uint, int>? skillStats = null,
        bool? cursedBeforeHit = null, bool physicalHit = true, bool attackHit = false, bool exerted = false,
        bool? ownHit = null, ulong impaleToken = 0, int ignitedBleedChance = 0, Player? spreadOwner = null)
    {
        if (target.Invulnerable || target.NonTargetable || LabyrinthTrials.BleedingBuffRow is not ushort row) return null;
        // Elemental Overload: the ailment is not from a critical strike, so it rolls the hit's chance and aggravate.
        if (settings.NeverFromCrit) critical = false;
        SettleBleeding(target, now);
        if (target.Bleeds.Burning)
        {
            int aggravate = ActorScale.Saturate((long)(critical ? settings.CriticalAggravate : settings.Aggravate)
                + (attackHit ? BleedAggravationFromCurse(target, now) : 0));
            if (RandomRolls.Chance(aggravate, 100, player.IgniteRandom)) target.Bleeds.Aggravate();
            MasteryMechanics.ApplyMasteryBleedAggravateLocked(target, settings, exerted, playerStats, skillStats, now, player.IgniteRandom);
        }
        if (!physicalHit || settings.Seconds <= 0 || settings.OnlyFromCrit && !critical
            || (critical ? settings.CriticalMax : settings.Max) <= 0) return null;
        long extraChance = 0;
        if (playerOwned && (cursedBeforeHit ?? (target.HasCurses && target.Curses.HasActive(now))))
        {
            var stats = playerStats ?? StatSourceValues(player);
            if (stats.GetValueOrDefault(Stat.AttacksCauseBleedingVsCursedEnemies) != 0
                || (skillStats?.GetValueOrDefault(Stat.AttacksCauseBleedingVsCursedEnemies) ?? 0) != 0)
                extraChance = 100;
            else
                extraChance = 25L * ((long)stats.GetValueOrDefault(Stat.AttacksChanceToBleed25PctVsCursedEnemies)
                    + (skillStats?.GetValueOrDefault(Stat.AttacksChanceToBleed25PctVsCursedEnemies) ?? 0));
        }
        if (attackHit) extraChance += ignitedBleedChance;
        if (attackHit && playerOwned)
        {
            const uint key = Stat.AttacksChanceToBleedOnHitPctVsTauntedEnemies;
            long taunted = (long)(playerStats ?? StatSourceValues(player)).GetValueOrDefault(key)
                + (skillStats?.GetValueOrDefault(key) ?? 0);
            if (taunted != 0 && TauntedForHit(player, target, now)) extraChance += taunted;
        }
        int chance = ActorScale.Saturate((long)(critical ? settings.CriticalChance : settings.Chance)
            + extraChance + target.Effects[Stat.ReceiveBleedingChancePctWhenHitByAttack]);
        if (!RandomRolls.Chance(chance, 100, player.IgniteRandom)) return null;
        var e = target.Effects;
        double duration = settings.Seconds * IncomingDamagingAilments.SelfDuration(key => e[key], bleed: true);
        if (!target.Bleeds.TryApply(settings with
            { Chance = 100, Seconds = duration, KillCreditOnly = settings.KillCreditOnly || !playerOwned }, critical, now,
                ActorScale.Saturate(
                    CriticalAilmentAvoidance(e, critical) + e[Stat.AvoidBleedPct] + e[Stat.BaseAvoidBleedPct]),
                CannotGainBleeding(e), player.IgniteRandom, damageTakenPct: 0, out double perSecond,
                spreadOwner: playerOwned ? spreadOwner ?? player : spreadOwner)) return null;
        if (target.Hostile && !BleedAreas.TryGetValue(target, out _))
            BleedAreas.AddOrUpdate(target, new(player.Area, player.Instance, new(player)));
        player.Area.ActiveBleedMonsters.Add(id);
        if (playerOwned)
        {
            // The lethal damage recorded who bled it before this hit's own bleed ("Enemies you kill that are Bleeding").
            if (target.Life == 0 && target.BleedSourcesAtDeath is { } bled && !bled.Contains(player.Id))
                target.BleedSourcesAtDeath = [.. bled, player.Id];
            bool notChilledBefore = PreHitNotChilledLocked(target, now);
            InflictedLocked(player, target, AilmentType.Bleed, now + duration / target.Bleeds.ExpiryRate,
                countAsInflicted: true, playerStats: playerStats, wasNotChilledBefore: notChilledBefore);
            if (target.Hostile)
                player.RecentEvents.Record(StatConditions.BledEnemy, now);
            if (player.Pools.ChillsUnchilledEnemiesOnBleed
                && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) == 0)
            {
                var stats = CharacterPlayerStats(player);
                if (!MonsterElementalAilments.CannotInflict("chill", stats.GetValueOrDefault))
                    InflictedLocked(player, target, target.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 2, now,
                        stats.GetValueOrDefault, stat => target.Effects[stat]),
                        countAsInflicted: true, playerStats: stats, recoverOnNewChill: ownHit ?? playerOwned, wasNotChilledBefore: true);
                CountKillingHitChillLocked(target, now);
            }
        }
        if (impaleToken != 0 && target.Hostile)
            ApplyViciousSkeweringOnBleed(target, playerStats ?? StatSourceValues(player), impaleToken);
        // Rupture Support: the critical strike that inflicted this bleeding also ruptures the target.
        if (critical && settings.RupturePercent > 0)
        {
            target.Ruptures.SetExpiryRate(now, target.RecipientDebuffRate);
            target.Ruptures.Add(now, settings.RupturePercent, settings.RuptureTimePassedPercent);
            SetBleedingExpiryRate(target, now);
        }
        if (reflect)
        {
            var victimStats = playerStats ?? CharacterPlayerStats(player);
            int VictimStat(uint key) => victimStats.GetValueOrDefault(key);
            if (MasteryMechanics.AllowsPlayerDamagingAilment(player, VictimStat, now))
                player.IncomingAilments.ApplyBleed(now, perSecond, settings.Seconds, reflected: true,
                    victim: DamagingAilmentDefencesAt(player, now, VictimStat));
        }
        ShowDotBuffLocked(player, id, target.Bleeds, row, now);
        return PresentRupturesLocked(player, id, target, now);
    }

    /// <summary>A sure bleed of so much physical damage a second for so long, from no skill (a trap's hit that always
    /// bleeds: the Labyrinth's spikes), as an attack hit's bleed lands: the target's avoidance and immunity still apply.</summary>
    public static async Task BleedMonsterFor(Player player,
        uint id, SpawnedMonster m, double perSecond, double seconds)
    {
        List<byte[]>? packets;
        string log;
        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            if (m.Dead || m.Life == 0 || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m)) return;
            packets = BleedOnHitLocked(player, id, m, new(100, perSecond, perSecond, perSecond, perSecond, seconds, 100), false, now, reflect: false, playerOwned: false);
            log = BleedingLog(id, m, false, now);
        }
        await SendDotBuff(player, packets, log);
    }


    public static string BleedingLog(uint id, SpawnedMonster target, bool critical, double now) =>
        $"monster 0x{id:x} ({target.Label}) bleeding{(critical ? " from a critical hit" : "")} for {target.Bleeds.Until - now:0.##} s";

    public static void BleedOnHitLocked(ProjectileSession session, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, bool reflect = false) =>
        BleedOnHitLocked(session, id, target, settings, critical, now, reflect, playerOwned: true);

    static void BleedOnHitLocked(ProjectileSession session, uint id, SpawnedMonster target,
        MonsterIgnites.Settings settings, bool critical, double now, bool reflect, bool playerOwned,
        IReadOnlyDictionary<uint, int>? playerStats = null, IReadOnlyDictionary<uint, int>? skillStats = null,
        bool? cursedBeforeHit = null, bool physicalHit = true, bool attackHit = false, bool? ownHit = null,
        ulong impaleToken = 0, int ignitedBleedChance = 0, bool exerted = false, Player? spreadOwner = null)
    {
        if (BleedOnHitLocked(session.Player, id, target, settings, critical, now, reflect, playerOwned,
            playerStats, skillStats, cursedBeforeHit, physicalHit, attackHit, exerted, ownHit: ownHit,
            impaleToken: impaleToken, ignitedBleedChance: ignitedBleedChance, spreadOwner: spreadOwner)
            is { Count: > 0 } packets)
            QueueDotBuff(session, packets, BleedingLog(id, target, critical, now));
    }

    /// <summary>A bleeding monster's mitigation: its physical damage over time taken (resistance, damage taken, Pride;
    /// armour stops hits only), times <see cref="BleedMovingMore"/> while it moves, but not for Crimson Dance's
    /// stacks.</summary>
    public static double BleedTaken(SpawnedMonster m, double now) => BleedTaken(m, now, preventsMovingBonus: false);

    static double BleedTaken(SpawnedMonster m, double now, bool preventsMovingBonus) =>
        MonsterDotTaken(m, DamageType.Physical, now) * m.Ruptures.More(now)
        * (!preventsMovingBonus && m.Bleeds.StackLimitAt(now) == 1 && BleedCountsAsMoving(m, now) ? MovingBleedMultiplier : 1);

    /// <summary>Extra damage factor for an aggravated bleed on a standing, non-ensnared monster (total 3x base,
    /// competing as a single strongest bleed); moving or ensnared already deals 3x and does not stack (wiki Bleeding, Aggravate).</summary>
    public static double AggravatedExtra(SpawnedMonster m, double now) =>
        m.Bleeds.StackLimitAt(now) == 1 && !BleedCountsAsMoving(m, now)
            ? MovingBleedMultiplier - 1 : 0;

    static bool HasAlternateElementalAilment(RuleAilments ailments, double now) =>
        ailments.Magnitude((int)AlternateKind.Scorch, now) > 0
        || ailments.Magnitude((int)AlternateKind.Brittle, now) > 0
        || ailments.Magnitude((int)AlternateKind.Sap, now) > 0;

    static bool IsAlternateElementalAilment(int kind) =>
        (AlternateKind)kind is AlternateKind.Scorch or AlternateKind.Brittle or AlternateKind.Sap;

    static bool BleedCountsAsMoving(SpawnedMonster monster, double now)
    {
        if (monster.Walk.Moving(now)) return true;
        var ailments = monster.Ailments;
        if (!monster.Ignites.IgnitedAt(now)
            && ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) <= 0
            && ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) <= 0
            && ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) <= 0
            && !HasAlternateElementalAilment(monster.RuleAilments, now)) return false;

        if (monster.Effects[Stat.EnemiesInPresenceAndYouCountAsMovingWhenAffectedByElementalAilments] != 0) return true;
        if (!monster.Hostile || !BleedAreas.TryGetValue(monster, out var presence)) return false;
        var at = monster.Walk.Position(now);
        if (presence.Origin.TryGetTarget(out var origin) && WearsBootsHere(origin)) return true;
        if (presence.Instance is { } instance)
            foreach (var player in instance.PlayersSnapshot)
                if (!ReferenceEquals(player, origin) && InstancePresence.IsInGame(player) && WearsBootsHere(player)) return true;
        return false;

        bool WearsBootsHere(Player player) =>
            !player.Closed && !player.LeavingArea && player.Connection.PlayerSent && player.PlayerLife > 0
            && ReferenceEquals(player.Area, presence.Area) && Dist(at, player.Walk.Position(now)) <= PresenceRadius
            && PlayerStat(player, Stat.EnemiesInPresenceAndYouCountAsMovingWhenAffectedByElementalAilments) != 0;
    }

    static void SettleBleedingBeforeIgniteExpiry(SpawnedMonster target, double now)
    {
        if (target.Bleeds.Burning && target.Bleeds.StackLimitAt(now) == 1 && BleedAreas.TryGetValue(target, out _)
            && target.Ignites.NextChangeAt(target.Bleeds.AccruedThrough) <= now)
            SettleBleeding(target, now);
    }

    // Rupture changes the target's running bleed clocks, including the bleed from the hit that applied it.
    // GGG's mechanics Q&A: https://www.pathofexile.com/forum/view-thread/3123794
    public static double BleedingExpiryRate(SpawnedMonster target, double now) =>
        target.RecipientDebuffRate * target.Ruptures.TimePassedMultiplier(now)
        * (target.Walk.Moving(now) ? Math.Max(.25, 1 + target.Effects[Stat.BleedingOnSelfExpireSpeedPlusPctWhileMoving] / 100d) : 1);

    static void SetBleedingExpiryRate(SpawnedMonster target, double now)
    {
        double previous = target.Bleeds.ExpiryRate;
        double rate = BleedingExpiryRate(target, now);
        if (rate == previous) return;
        target.Bleeds.SetExpiryRate(now, rate);
        target.RetimeSourceMarks(InflictedKeys[(int)AilmentType.Bleed], now, previous, target.Bleeds.ExpiryRate);
    }

    // Settle at each stack's expiry, even if a delayed tick crosses several. Damage is committed by the normal DoT
    // tick; changing the rate or adding another bleed must not discard damage already earned by an expired instance.
    public static void SettleBleeding(SpawnedMonster target, double now)
    {
        if (!target.Bleeds.Burning)
        {
            SetBleedingExpiryRate(target, now);
            return;
        }
        // As the tick does: what is accrued here is reported later, with the skills of the bleeds that dealt it.
        target.Bleeds.TrackSkills = GameEvents.MonsterDamageOverTime.Any;
        bool movementRate = target.Effects[Stat.BleedingOnSelfExpireSpeedPlusPctWhileMoving] != 0;
        if (movementRate) SetBleedingExpiryRate(target, target.Bleeds.AccruedThrough);
        if (MonsterDotTakenBoundaries(target, target.Bleeds.AccruedThrough, now) is { } cuts)
        {
            foreach (double boundary in cuts)
            {
                SettleBleedingAcrossElementalAilments(target, boundary);
                if (movementRate) SetBleedingExpiryRate(target, boundary);
            }
        }
        SettleBleedingAcrossElementalAilments(target, now);
        if (movementRate) SetBleedingExpiryRate(target, now);
    }

    static void SettleBleedingAcrossElementalAilments(SpawnedMonster target, double now)
    {
        if ((target.Bleeds.StackLimitAt(now) == 1 || target.Bleeds.StackLimitAt(target.Bleeds.AccruedThrough) == 1)
            && BleedAreas.TryGetValue(target, out _))
        {
            for (double at = target.Bleeds.AccruedThrough; at < now;)
            {
                double next = Math.Min(target.Ignites.NextChangeAt(at), target.Ailments.NextChangeAt(at));
                if (next >= now) break;
                SettleBleedingUntil(target, next);
                at = next;
            }
        }
        SettleBleedingUntil(target, now);
    }

    static void SettleBleedingUntil(SpawnedMonster target, double now)
    {
        double maimEnd = target.MaimedPhysicalTakenUntil;
        while (true)
        {
            double accrued = target.Bleeds.AccruedThrough;
            double ruptureEnd = target.Ruptures.NextExpiry;
            double end = accrued < maimEnd ? Math.Min(ruptureEnd, maimEnd) : ruptureEnd;
            double limitChange = target.Bleeds.NextStackLimitChangeAt(accrued);
            if (limitChange > accrued && limitChange < end) end = limitChange;
            if (end > now || end <= accrued) break;
            Accrue(end);
            if (end == ruptureEnd) SetBleedingExpiryRate(target, end);
            if (end == maimEnd) maimEnd = double.PositiveInfinity;
            if (target.Bleeds.AccruedThrough <= accrued) break;
        }
        Accrue(now);

        void Accrue(double end)
        {
            double before = Math.BitDecrement(end);
            bool movementBonus = target.Bleeds.StackLimitAt(before) == 1;
            bool moving = movementBonus && BleedCountsAsMoving(target, before);
            double taken = MonsterDotTaken(target, DamageType.Physical, before) * target.Ruptures.More(before);
            double movingMult = MovingBleedMultiplier;
            target.Bleeds.Accrue(end, moving ? taken * movingMult : taken,
                movementBonus && !moving ? movingMult - 1 : 0);
        }
    }

    // One tick of the bleeding monsters (the area's monster damage over time), as BurnIgnited: only the strongest bleed deals damage (Crimson
    // Dance: the 8 strongest).
    public static Task BleedMonsters(Player player) =>
        TickStrongestDots(player, player.Area.ActiveBleedMonsters, m => m.Bleeds, BleedTaken, "bled to death",
            DamageType.Physical, AggravatedExtra, SettleBleeding, kind: "bleed");
}
