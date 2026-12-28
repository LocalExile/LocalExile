using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Core.Diagnostics;

public static partial class Game
{
    // Endurance, Frenzy and Power charges (issue #237, 11-skills.md §15). Each connection has a ChargeSession: the combat
    // code enqueues what may grant charges (ChargesOnHit, ChargesOnKill, ChargesWhenHit) and RunCharges rolls, times,
    // expires and presents them. The charges held count in the character's stats through WithCharges.
    public static readonly Store<Player, ChargeSession> ChargeSessions = new();

    // The charges an area change hands on, by the destination's ticket (Transfer): kept with the duration they had left.
    // A ticket nobody connects with (a failed load) is forgotten after a few minutes.
    public static readonly ConcurrentDictionary<uint, (DateTime At, List<Charges.Carried> Charges)> CarriedCharges = new();

    public static ChargeSession ChargesOf(Player player)
    {
        if (ChargeSessions.TryGetValue(player, out var session)) return session;
        return ChargeSessions.GetValue(player, static p => CreateChargeSession(p));
    }

    static ChargeSession CreateChargeSession(Player player) => new(player.PlayerChargeState,
        (type, at) => player.RecentEvents.Record(type switch
        {
            ChargeType.Frenzy => StatConditions.GainedFrenzyCharge,
            ChargeType.Power => StatConditions.GainedPowerCharge,
            _ => StatConditions.GainedEnduranceCharge,
        }, at), () => ResourceEffectsTime(player), (from, until) => player.Walk.MovingSeconds(from, until))
        {
            Owner = player,
            DegenerationDamageTime = type => GuardDamageOverTime(player, type),
            ShareCharges = (type, count, at) => SharePlayerChargesOnGainLocked(player, type, count, at),
            OnslaughtFromFrenzy = (at, seconds) =>
            {
                if (player.PlayerLife == 0 || !KillOnslaughtOf(player).Gain(at, seconds)) return;
                MarkPlayerStats(player, PlayerStatStep.Onslaught);
                PresentStats(player);
            }
        };

    const int ConduitRadius = 120;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SkillCatalog, System.Collections.Concurrent.ConcurrentDictionary<(int Effect, int Level, int Quality), Func<uint, int>>> ChargeHitSkillStats = new();

    // The stats of the skill whose hit killed a monster, kept from that hit until its kill is recorded (the hit comes
    // first on every path that has them).
    sealed class KillingSkill { public Func<uint, int>? Stats; }
    static readonly RuleTable<SpawnedMonster, KillingSkill> KillingSkills = new();

    // The one place a combat event of a player's is recorded: the charge rules take it, the effect rules run,
    // then the other modules and mods.
    public static void RaiseCombatEvent(Player player, ChargeEvent e)
    {
        ChargesOf(player).Enqueue(e);
        if (TriggerDepth != 0 && e.Depth == 0) e = e with { Depth = TriggerDepth };
        if (EffectRules.Enabled) EffectRules.Run(player, e);
        if (e is ChargeEvent.Hit) return;
        GameEvents.RaiseCombat(player, e);
    }

    // A player hit on a monster that landed (Attack, AreaSkillHit, a projectile's impact): its "on hit", "on critical
    // strike" and "on non-critical strike" gains. effect: the gem skill's GrantedEffects row (-1: the default attack).
    // primary: the use's first target; once-per-use grants (the Frenzy gem) come only from it. skillStats: the used
    // skill's stats with its supports' (Power Charge on Critical); without them the gem's own.
    public static void ChargesOnHit(Player player, SpawnedMonster m, bool critical, bool spell, int effect = -1, int level = 1,
        int quality = 0, bool? melee = null, bool primary = true, IReadOnlyDictionary<uint, int>? skillStats = null) =>
        ChargesOnHit(player, m, critical, spell, criticalUse: null, effect, level, quality, melee, primary, skillStats);

    static void ChargesOnHit(Player player, SpawnedMonster m, bool critical, bool spell, SkillCriticalRoll? criticalUse,
        int effect = -1, int level = 1, int quality = 0, bool? melee = null, bool primary = true,
        IReadOnlyDictionary<uint, int>? skillStats = null, Func<uint, int>? skillLookup = null,
        bool skipHitEvent = false, bool skipNearbyCharges = false)
    {
        if (critical)
            TryGainElusiveLocked(player, critical: true, kill: false, ProjectileWorldTime(player),
                random: null, skillStats: spell ? null : skillStats);
        if (m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique)
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.RareHit);
        Func<uint, int>? skill = null;
        if (skillLookup is not null) skill = skillLookup;
        else if (skillStats is { Count: > 0 })
        {
            var own = skillStats;
            skill = key => own.GetValueOrDefault(key);
        }
        else if (effect >= 0)
        {
            var skills = SkillsFor(player);
            var cache = ChargeHitSkillStats.GetOrCreateValue(skills);
            skill = cache.GetOrAdd((effect, level, quality), static (key, catalog) =>
            {
                var own = catalog.EffectStats(key.Effect, key.Level, key.Quality).ToDictionary(kv => kv.Item1, kv => kv.Item2);
                return name => own.GetValueOrDefault(name);
            }, skills);
        }
        double now = double.NaN;
        double Now() => double.IsNaN(now) ? now = ProjectileWorldTime(player) : now;
        if (skill is not null && (m.Dead || m.Life == 0))
        {
            KillingSkills.GetOrCreateValue(m).Stats = skill;
            if (player.PlayerLife > 0 && m.Hostile && m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                && RandomRolls.Chance(skill(Stat.GainSoulEaterFor20SecondsOnRareOrUniqueKillChancePct), 100, AreaRng(player)))
                player.SoulEater.GrantNearbyUntil(Now() + 20);
        }
        if (m.Hostile && player.VaalSouls.HasSources) VaalKeystoneHit(player, spell, effect, Now());
        if (!skipHitEvent)
        {
            var facts = ChargeHitFacts(player, m, Now());
            RaiseCombatEvent(player, new ChargeEvent.Hit(critical, spell, melee, m.Rarity, effect >= 0 ? SkillsFor(player).EffectId(effect) : null,
                skill, Killed: m.Dead || m.Life == 0, Primary: primary, Frozen: facts.Frozen, Bleeding: facts.Bleeding, Marked: facts.Marked,
                SelfBleeding: facts.SelfBleeding, SelfPoisoned: facts.SelfPoisoned)
            {
                Monster = m,
                NoArmour = facts.NoArmour,
                CriticalUse = criticalUse,
                NoEvasion = facts.NoEvasion,
                Ignited = m.Ignites.Burning || m.Ignites.DiedBurning,
                Chilled = m.Life == 0 && m.ChilledAtDeath == true || m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, Now()) > 0,
                Shocked = m.Life == 0 && m.ShockedAtDeath == true || m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, Now()) > 0,
                Cursed = m.HasCurses && m.Curses.HasActive(Now()),
                Taunted = m.TauntedUntil > Now(),
            });
        }
        if (m.HasCurses) CurseCharges(player, m, death: false, Now());
        if (!skipNearbyCharges) PlayerGrantsNearbyChargesLocked(player, kill: false, Now());
    }

    // The player died (PlayerDied): every gained charge goes now, not at the ticker's next step, which a pause holds back.
    public static void ChargesOnDeath(Player player)
    {
        ChargesOf(player).Die(); ClearSiphoningOnDeath(player);
        if (SpiritCharges.TryGetValue(player, out var spirit)) ChangeSpiritCharges(player, spirit, 0, AreaTime(player));
    }

    static readonly Store<Player, IReadOnlyDictionary<uint, int>> PendingAcceptedKillSkills = new();

    static void SetAcceptedKillSkill(Player player, IReadOnlyDictionary<uint, int> skillStats) =>
        PendingAcceptedKillSkills.AddOrUpdate(player, skillStats);

    static void ClearAcceptedKillSkill(Player player) => PendingAcceptedKillSkills.Remove(player);

    static IReadOnlyDictionary<uint, int>? TakeAcceptedKillSkill(Player player)
    {
        if (!PendingAcceptedKillSkills.TryGetValue(player, out var skill)) return null;
        PendingAcceptedKillSkills.Remove(player);
        return skill;
    }

    public static int StandardChargeCount(Player player, ChargeType type)
    {
        var session = ChargesOf(player);
        int count = StandardChargeCountValue(session, type);
        if (SkillDynamic.Tracker is not null)
            SkillDynamic.Record(ChargeDynamicKey(type), ChargeDynamicValue(session, type, count));
        return count;
    }

    static int StandardChargeCountValue(ChargeSession session, ChargeType type)
    {
        var limits = session.Limits(type);
        // The two stats read directly: a method group here made a delegate on every call (twice per hit per target).
        if (limits.Maximum >= 0 && (session.ObservedStat(ChargeScaling.CountAsMaximumStat(type)) != 0
            || session.ObservedStat(ChargeScaling.AllCountAsMaximum) != 0))
            return limits.Maximum;
        return session.Converted(type) ? 0 : session.Effective(type);
    }

    static SkillDynamicKey ChargeDynamicKey(ChargeType type) => type switch
    {
        ChargeType.Endurance => SkillDynamicKey.ChargeEndurance,
        ChargeType.Frenzy => SkillDynamicKey.ChargeFrenzy,
        _ => SkillDynamicKey.ChargePower,
    };

    internal static void MarkChargeDynamicChanged(Player player, ChargeType type) =>
        SkillDynamic.MarkChanged(player, ChargeDynamicKey(type));

    static long ChargeDynamicValue(ChargeSession session, ChargeType type, int standard) =>
        ((long)session.State.Held(type) & 0x1FFFFFL)
        | (((long)session.Effective(type) & 0x1FFFFFL) << 21)
        | (((long)standard & 0x1FFFFFL) << 42);

    internal static long ChargeSnapshotValue(Player player, ChargeType type)
    {
        var session = ChargesOf(player);
        return ChargeDynamicValue(session, type, StandardChargeCountValue(session, type));
    }

    // Effective charge count for a skill calculation that reads it directly rather than through the standard count.
    internal static int EffectiveChargeCount(Player player, ChargeType type)
    {
        var session = ChargesOf(player);
        int count = session.Effective(type);
        if (SkillDynamic.Tracker is not null)
            SkillDynamic.Record(ChargeDynamicKey(type), ChargeDynamicValue(session, type, StandardChargeCountValue(session, type)));
        return count;
    }

    // Expands per-charge stats residing on a skill/support gem (such as Ice Bite's cold damage and quality per Frenzy Charge),
    // using the player's current effective/counted charges and charge conversions without mutating ChargeSession.
    static Dictionary<uint, int>? ExpandSkillChargeStats(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> skillStats)
    {
        if (skillStats.Count == 0) return null;
        using var leagueScope = new GameEvents.ItemLeagueScope(player);
        if (!ChargeEffects.HasAny(skillStats, ChargeScaling.RuleStats)) return null;
        var session = ChargesOf(player);
        if (SkillDynamic.Tracker is not null)
            foreach (var type in Charges.Types)
                SkillDynamic.Record(ChargeDynamicKey(type), ChargeDynamicValue(session, type, StandardChargeCountValue(session, type)));
        int PlayerStat(uint k) => playerStats.GetValueOrDefault(k);
        int MaxOf(ChargeType type) => ChargeMaxima.Of(type, PlayerStat);
        int HeldOf(ChargeType type) =>
            session.State.Effective(type, ChargeMaxima.LimitsOf(type, PlayerStat, session.State.Held(type)));
        bool CountsAsMax(ChargeType type) =>
            ChargeMaxima.LimitsOf(type, PlayerStat, session.State.Held(type)).Maximum >= 0
            && ChargeScaling.CountsAsMaximum(type, PlayerStat);
        return ChargeEffects.Expand(key => skillStats.GetValueOrDefault(key), HeldOf,
            type => Charges.Converted(type, PlayerStat), ChargeScaling.Rules, MaxOf,
            includePhysicalReduction: false, CountsAsMax);
    }

    // The target's and the player's state at a hit, as the "on hit" charge rules read it. A hit that shattered its target
    // cleared the ailments already: they are those at its death.
    internal static (bool Frozen, bool Bleeding, bool Marked, bool SelfBleeding, bool SelfPoisoned, bool NoArmour, bool NoEvasion) ChargeHitFacts(
        Player player, SpawnedMonster m, double now)
    {
        bool marked = m.HasCurses && m.Curses.HasMark(player.Id, now);
        return (m.Life == 0 && m.FrozenAtDeath == true || m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0, m.Bleeds.BurningAt(now), marked,
            player.IncomingAilments.Bleeding(now), player.IncomingAilments.PoisonStacks(now) > 0,
            HasNoArmour(m, now),
            HasNoEvasion(m, now, player));
    }

    // A hostile monster the player killed (MonsterKilled): its "on kill" gains, "on Killing a Frozen Enemy" too when the
    // corpse kept a freeze (its killing hit's included) or shattered.
    public static void ChargesOnKill(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skillStats = null) =>
        _ = ChargesOnKillEvent(player, m, skillStats);

    internal static ChargeEvent.Kill? ChargesOnKillEvent(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (player.PlayerLife == 0) return null;
        bool frozen;
        double now = ProjectileWorldTime(player);
        frozen = m.Ailments.FrozenAtDeath(now);
        int poisons = m.Poisons.StacksAtDeath(now);
        RecordPlayerMonsterKill(player, m, now);
        if (player.TinctureEffects.BurnStacks > 0) TinctureOnKillLocked(player, CharacterPlayerStats(player));
        TryGainElusiveLocked(player, critical: false, kill: true, now);
        Func<uint, int>? skill = skillStats is { Count: > 0 } own ? key => own.GetValueOrDefault(key) : null;
        skill ??= KillingSkills.TryGetValue(m, out var by) ? by.Stats : null;
        var kill = new ChargeEvent.Kill(m.Rarity, frozen, poisons, skill)
        {
            Monster = m,
            Depth = TriggerDepth,
            Ignited = m.Ignites.Burning || m.Ignites.DiedBurning,
            Chilled = m.ChilledAtDeath ?? m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
            Shocked = m.ShockedAtDeath ?? m.Ailments.ShockedAtDeath(now),
            Cursed = m.CursedAtDeath,
            WitherStacks = m.WitherStacksAtDeath,
            Taunted = m.TauntedUntil > now,
        };
        RaiseCombatEvent(player, kill);
        // Only an existing projectile session can hold Cold Snap grounds; a kill never starts one.
        if (player.ProjectileRuntime is { Active: true } projectiles) projectiles.ColdSnapFrenzyOnKill(m, now);
        SpiritChargeOnKill(player, AreaTime(player));
        SelfBuffsOnKill(player);
        var stats = PlayerStatValues(player);
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.EnergyShieldRechargesOnKillPct), 100, AreaRng(player)))
            player.EnergyShield.StartRecharge(AreaTime(player), stats.GetValueOrDefault);
        CurseCharges(player, m, death: true, now);
        PlayerGrantsNearbyChargesLocked(player, kill: true, now);
        return kill;
    }

    const string KilledShockedEnemyRecently = "killed_shocked_enemy";

    static void RecordPlayerMonsterKill(Player player, SpawnedMonster monster, double now)
    {
        player.RecentEvents.RecordAmount(StatConditions.KilledEnemy, now);
        if (monster.ShockedAtDeath ?? monster.Ailments.ShockedAtDeath(now))
            player.RecentEvents.RecordAmount(KilledShockedEnemyRecently, now);
        if (monster.CursedAtDeath)
            player.RecentEvents.Record(StatConditions.KilledCursedEnemy, now);
        GrantEnemiesKillBuffsLocked(player, monster, now);
        if (player.PlayerLife > 0)
        {
            var stats = PlayerStatValues(player);
            if (monster.Rarity == MonsterRarity.Rare)
            {
                int duration = Math.Max(stats.GetValueOrDefault(Stat.SoulEaterOnRareKillMs),
                    MapModsOf(player)?.Get(Stat.MapPlayersGainSoulEaterOnRareKillMs) ?? 0);
                if (duration > 0)
                {
                    player.SoulEater.GrantNearbyUntil(now + duration / 1000d);
                    ConfigureSoulEater(player, stats);
                }
            }
            SoulEaterOnKill(player, stats, now);
        }
    }

    // A monster's hit on the player that landed or was blocked (when hit), and on block when blocked: "if you've been hit
    // recently" counts blocked hits too (wiki Blocking, fixed in 3.11.1c). critical: the monster's hit was a critical
    // strike. Daresso's Defiance's "You gain Onslaught for X seconds per Endurance Charge when Hit" counts the charges
    // held before its own "You lose all Endurance Charges when Hit" (a ChargeGains rule) takes them.
    public static void ChargesWhenHit(Player player, bool blocked, bool spell = false, bool critical = false) =>
        ChargesWhenHit(player, blocked, spell, critical, null, null, null, 0, false, 0, false);

    public static void ChargesWhenHit(Player player, bool blocked, bool spell, bool critical, SpawnedMonster? by,
        IReadOnlyDictionary<uint, int>? stats = null, double? at = null, uint byId = 0, bool melee = false, int physicalTaken = 0,
        bool suppressed = false)
    {
        bool onslaught = false;
        var session = ChargesOf(player);
        int perCharge = session.ObservedStat(ChargeTriggers.OnslaughtPerEnduranceWhenHit);
        int held = StandardChargeCount(player, ChargeType.Endurance);
        double until = AreaTime(player) + perCharge / 1000.0 * held;
        if (perCharge > 0 && held > 0 && player.PlayerLife > 0 && until > KillOnslaughtOf(player).Until)
        {
            KillOnslaughtOf(player).Until = until;
            onslaught = true;
        }
        RaiseCombatEvent(player, new ChargeEvent.WhenHit(critical)
        {
            Monster = by, PlayerStats = stats, HitAt = at, MonsterId = byId, MeleeAttacker = melee,
            PhysicalTaken = physicalTaken, Spell = spell, Suppressed = suppressed,
        });
        if (blocked)
            RaiseCombatEvent(player, new ChargeEvent.Block(spell)
            {
                Monster = by, PlayerStats = stats, HitAt = at, MonsterId = byId, MeleeAttacker = melee,
                PhysicalTaken = physicalTaken,
            });
        if (onslaught) _ = AreaFrames.Start(() => SendKillOnslaught(player));
    }

    // A skill the player used, after its cost (CastGemSkill): the "when you use a Vaal Skill / Cast a Curse Spell /
    // Throw a Trap" gains.
    public static void ChargesOnSkillUse(Player player, int effect, bool vaal) =>
        ChargesOnSkillUse(player, effect, vaal, null, 0);

    public static void ChargesOnSkillUse(Player player, int effect, bool vaal, (int X, int Y)? at, ushort skillId = 0)
    {
        if (effect < 0) return;
        var skills = SkillsFor(player);
        bool curse = CurseCatalog.All.ContainsKey(skills.EffectId(effect) ?? "");
        RaiseCombatEvent(player, new ChargeEvent.SkillUse(vaal, curse, skills.HasType(effect, "Trapped"),
            Spell: skills.IsSpell(effect) && !skills.IsAttack(effect)) { Effect = effect, At = at, SkillId = skillId });
    }

    // Transfer: the charges go with the player to the area of the new ticket.
    // Whether the official server keeps charges across areas is not documented (poewiki's Charge page says nothing about
    // it); this one call is the rule. A dead player carries nothing (Resurrect in Town changes area while dead).
    public static void CarryCharges(Player player, uint ticket)
    {
        var session = ChargesOf(player);
        if (player.PlayerLife == 0) session.Die();
        double now = AreaTime(player);
        List<Charges.Carried> carried;
        lock (session.StateGate)
        {
            carried = session.State.Carry(now);
            if (session.State.CarryBrine(now) is { } brine) carried.Add(brine);
        }
        foreach (var (old, entry) in CarriedCharges)
            if (DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) CarriedCharges.TryRemove(old, out _);
        if (carried.Count > 0) CarriedCharges[ticket] = (DateTime.UtcNow, carried);
    }

    // The character's stat sources with its charges (CharacterStatSources): Character.ot's per-charge stats, what the
    // charges held add (ChargeEffects.Expand) and their counts for the panel and the buffs.
    public static Dictionary<uint, int> WithCharges(Player player, Dictionary<uint, int> sources) =>
        WithChargesInPlace(player, new Dictionary<uint, int>(sources));

    internal static Dictionary<uint, int> WithChargesInPlace(Player player, Dictionary<uint, int> stats)
    {
        foreach (var (stat, value) in ChargeEffects.Inherent)
            if (stat is var key) stats[key] = stats.GetValueOrDefault(key) + value;
        if (player.PartyMaximumEnduranceCharges is >= 0 and var ofParty)
        {
            stats[Stat.AmbusChargeMaxEnduranceChargeOverride] = ofParty;
            stats[ChargeMaxima.EnduranceOfPartyPresent] = 1;
        }
        int Get(uint k) => stats.GetValueOrDefault(k);
        var session = ChargesOf(player);
        // The session's limits, periodic stats and conversion flags follow every change of the character's stats
        // from here, so the ticker never polls them.
        var (lim0, lim1, lim2, held0, held1, held2, brine) = session.ObserveProjection(Get);
        int convertedMask = 0, minConvertedMask = 0;
        foreach (var type in Charges.Types)
        {
            if (Get(Charges.ConversionFlag(type)) != 0) convertedMask |= 1 << (int)type;
            if (Get(Charges.MinimumConversionFlag(type)) != 0) minConvertedMask |= 1 << (int)type;
        }
        Charges.Limits LimitOf(ChargeType t) => t == ChargeType.Endurance ? lim0 : t == ChargeType.Frenzy ? lim1 : lim2;
        int HeldOf(ChargeType t) => t == ChargeType.Endurance ? held0 : t == ChargeType.Frenzy ? held1 : held2;
        bool ConvertedOf(ChargeType t) => (convertedMask & (1 << (int)t)) != 0;
        bool MinConvertedOf(ChargeType t) => (minConvertedMask & (1 << (int)t)) != 0;
        // "Count as having maximum number of … Charges": standard effects and item charge conditions see the maximum
        // even when charges are converted (Arn's Anguish / Olesya's Delight / Graven's Secret), while special charges
        // keep only the charges actually held.
        bool allMax = Get(ChargeScaling.AllCountAsMaximum) != 0;
        int countsAsMaxMask = 0;
        if (lim0.Maximum >= 0 && (allMax || Get(ChargeScaling.CountAsMaximumStat(ChargeType.Endurance)) != 0)) countsAsMaxMask |= 1;
        if (lim1.Maximum >= 0 && (allMax || Get(ChargeScaling.CountAsMaximumStat(ChargeType.Frenzy)) != 0)) countsAsMaxMask |= 2;
        if (lim2.Maximum >= 0 && (allMax || Get(ChargeScaling.CountAsMaximumStat(ChargeType.Power)) != 0)) countsAsMaxMask |= 4;
        bool CountsAsMax(ChargeType type) => (countsAsMaxMask & (1 << (int)type)) != 0;
        // The special per-charge coefficients (Character.ot's 3% triple damage and 10% stun threshold per Brutal Charge)
        // are PanelStatDefaults, which BaseStats adds to the published sources after this: count them here too.
        int Coefficient(uint name) => (int)Math.Clamp((long)Get(name) + PanelStatDefaults.Default(name), int.MinValue, int.MaxValue);
        // Expand is a pure function of the coefficients (the stats), the counts and the conversions: the last
        // expansion is reused while they are the same (every stat snapshot expands twice, idle or not).
        var slot = ChargeExpansions.GetValue(player, _ => new());
        var maxima = (lim0.Maximum, lim1.Maximum, lim2.Maximum);
        long chargeRev = ChargeEffects.TableRevision;
        var league = ChargeEffects.HasOverlays ? LeagueFor(player) : null;
        Dictionary<uint, int> added;
        if (slot.Last is { } last && last.ChargeTableRevision == chargeRev
            && (!ChargeEffects.HasOverlays || ReferenceEquals(last.League, league))
            && last.Maxima == maxima
            && last.Held0 == held0 && last.Held1 == held1 && last.Held2 == held2
            && last.ConvertedMask == convertedMask && last.CountsAsMaxMask == countsAsMaxMask
            && SameInOrder(last.Stats, stats))
            added = VerifyStatSnapshotTail ? Verified(last.Added) : last.Added;
        else
        {
            added = Expand();
            slot.Last = new(chargeRev, league, new(stats), maxima, held0, held1, held2,
                convertedMask, countsAsMaxMask, added);
        }
        Dictionary<uint, int> Expand()
        {
            using var leagueScope = new GameEvents.ItemLeagueScope(player);
            return ChargeEffects.Expand(Coefficient, HeldOf, ConvertedOf,
                ChargeScaling.Rules, t => LimitOf(t).Maximum, includePhysicalReduction: true, CountsAsMax);
        }
        int StandardCount(ChargeType t) => CountsAsMax(t) ? LimitOf(t).Maximum : (ConvertedOf(t) ? 0 : HeldOf(t));
        // Game_STAT_SNAPSHOT_VERIFY: a reused expansion must be the one computed now, in order.
        Dictionary<uint, int> Verified(Dictionary<uint, int> reused)
        {
            var fresh = Expand();
            if (!SameInOrder(fresh, reused))
            {
                Interlocked.Increment(ref ChargeReuseMismatches);
                throw new InvalidOperationException("[gateway] stat snapshot: a reused charge expansion differs from a fresh one");
            }
            return reused;
        }
        // Snapshot the coefficient inputs before mutating stats (the extra expansions below read Coefficient on pre-added stats).
        int attackPoison = lim1.Maximum > 0 && StandardCount(ChargeType.Frenzy) >= lim1.Maximum
            ? Get(Stat.AttacksChanceToPoisonPctOnMaxFrenzyCharges) : 0;
        bool atMaxEnd = StandardChargesAtMaximum(held0, lim0.Maximum, (convertedMask & 1) != 0, (countsAsMaxMask & 1) != 0);
        bool atMaxPow = StandardChargesAtMaximum(held2, lim2.Maximum, (convertedMask & 4) != 0, (countsAsMaxMask & 4) != 0);
        bool maxEndStun = atMaxEnd && Get(Stat.CannotBeStunnedWhileAtMaxEnduranceCharges) != 0;
        bool maxEndVaalPact = atMaxEnd && Get(Stat.GainVaalPactWhileAtMaximumEnduranceCharges) != 0;
        bool maxPowMom = atMaxPow && Get(Stat.GainMindOverMatterWhileAtMaximumPowerCharges) != 0;
        List<(uint Stat, int Value)>? extra = null;
        if (brine > 0)
        {
            extra ??= new(8);
            extra.Add((Stat.CurrentBrineCharges, brine));
            foreach (var (perCharge, total) in BrineCharges.Gains)
            {
                int val = ActorScale.Saturate((long)Coefficient(perCharge) * brine);
                if (val != 0) extra.Add((total, val));
            }
        }
        if (HasItemChargeEffects(stats) || Quantities.HasOverrides)
        {
            foreach (var (stat, value) in ItemChargeDefences.Expand(Coefficient, StandardCount, _ => false))
                (extra ??= new(8)).Add((stat, value));
            foreach (var (stat, value) in ItemChargeDamage.Expand(Coefficient, StandardCount, _ => false))
                (extra ??= new(8)).Add((stat, value));
        }
        if (Get(ItemChargeCosts.ManaEfficiencyPerEndurance) != 0 || Quantities.HasOverrides)
        {
            foreach (var (stat, value) in ItemChargeCosts.Expand(Coefficient, StandardCount, _ => false))
                (extra ??= new(8)).Add((stat, value));
        }
        int poisonStacks = player.IncomingAilments.PoisonStacks(AreaTime(player));
        if (poisonStacks > 0)
        {
            foreach (var (stat, value) in IncomingAilmentEffects.Expand(Coefficient, poisonStacks))
                (extra ??= new(8)).Add((stat, value));
        }
        foreach (var (stat, value) in added)
            stats[stat] = stats.GetValueOrDefault(stat) + value;
        if (attackPoison != 0)
            stats[Stat.ChanceToPoisonOnHitWithAttacksPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.ChanceToPoisonOnHitWithAttacksPct) + attackPoison);
        if (maxEndStun) stats[Stat.BaseCannotBeStunned] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseCannotBeStunned) + 1);
        if (maxEndVaalPact) stats[Stat.KeystoneVaalPact] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.KeystoneVaalPact) + 1);
        if (maxPowMom) stats[Stat.KeystoneManaShield] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.KeystoneManaShield) + 1);
        if (extra is not null)
            for (int i = 0; i < extra.Count; i++)
                stats[extra[i].Stat] = ActorScale.Saturate((long)stats.GetValueOrDefault(extra[i].Stat) + extra[i].Value);
        foreach (var (stat, value) in ChargeEffects.Display(HeldOf, LimitOf, ConvertedOf,
            MinConvertedOf, countsAsMaxMask == 0 ? null : CountsAsMax))
            stats[stat] = stats.GetValueOrDefault(stat) + value;
        return stats;
    }

    // One per connection: the last charge expansion and what it was expanded from. Never changed after it is published.
    sealed record ChargeExpansion(long ChargeTableRevision, LeagueRuntime? League,
        Dictionary<uint, int> Stats, (int, int, int) Maxima, int Held0, int Held1, int Held2,
        int ConvertedMask, int CountsAsMaxMask, Dictionary<uint, int> Added);
    sealed class ChargeExpansionSlot { public volatile ChargeExpansion? Last; }
    static readonly Store<Player, ChargeExpansionSlot> ChargeExpansions = new();
    static long ChargeReuseMismatches;

    // The more multiplier of the charges on a hit (AttackHit, SpellDamage) or a burn, from the final stats.
    public static double ChargeDamageMore(IReadOnlyDictionary<uint, int> stats, bool spell = false) =>
        ChargeEffects.DamageMore(name => name is var key ? stats.GetValueOrDefault(key) : 0, spell);

    // The player's additional physical and elemental damage reduction (Endurance Charges, passives) for hits taken.
    public static (int Physical, int Elemental) PlayerDamageReduction(Player player,
        IReadOnlyDictionary<uint, int>? stats = null) =>
        PlayerDamageReduction(player, stats, hit: true);

    internal static (int Physical, int Elemental) PlayerDamageReduction(Player player,
        IReadOnlyDictionary<uint, int>? stats, bool hit)
    {
        stats ??= CharacterPlayerStats(player);
        int Get(uint key) => stats.GetValueOrDefault(key);
        var reduction = ChargeEffects.Reduction(Get);
        int elemental = reduction.Elemental;
        if (Get(Stat.AdditionalElementalDamageReductionAsHalfOfChaosResistance) != 0)
        {
            int chaos = DamageModel.Capped(Resistance(player, DamageType.Chaos), MaxResistance(player, DamageType.Chaos));
            elemental = (int)Math.Clamp((long)Get(Stat.AdditionalElementalDamageReductionPct) + chaos / 2,
                0, DamageModel.DamageReductionCap);
        }
        if (Get(Stat.NoPhysicalDamageReduction) != 0)
            return (0, elemental);
        int perMinion = Get(Stat.AdditionalPhysicalDamageReductionPctPerMinionUpTo10Pct);
        long minionReduction = perMinion <= 0 ? 0 : Math.Min(10,
            (long)perMinion * player.Minions.All.Count(minion => !minion.Monster.Dead && minion.Monster.Life > 0
                && player.Area.Monsters.GetValueOrDefault(minion.Id) == minion.Monster));
        double now = AreaTime(player);
        int nearby = Slayer.Of(player).Nearby;
        long pantheonPhysical = 0;
        if (nearby == 1) pantheonPhysical += Get(Stat.PhysicalDamageReductionPctIfOnlyOneEnemyNearby);
        int perNearby = Get(Stat.PhysicalDamageReductionPctPerNearbyEnemy);
        if (perNearby != 0 && nearby > 0) pantheonPhysical += (long)Math.Min(8, nearby) * perNearby;
        int perRecentHit = Get(Stat.PhysicalDamageReductionPctPerHitYouHaveTakenRecently);
        if (perRecentHit != 0) pantheonPhysical += (long)Math.Min(5, player.RecentEnemyHits.Count(now)) * perRecentHit;
        int tukohamaPerSec = Get(Stat.WhileStationaryGainAdditionalPhysicalDamageReductionPct);
        if (tukohamaPerSec > 0 && !player.Walk.Moving(now) && double.IsFinite(player.StationarySince))
            pantheonPhysical += Math.Min(9L, (long)Math.Min(3, (int)Math.Floor(Math.Max(0, now - player.StationarySince))) * tukohamaPerSec);
        int leechReduction = Get(Stat.KeystoneStrengthOfBlood) != 0
            ? LeechOf(player).StrengthOfBloodReduction(ProjectileWorldTime(player)) : 0;
        return (ActorScale.Saturate((long)reduction.Physical + (hit ? Get(SiphoningHitReduction) : 0)
            + minionReduction + pantheonPhysical + leechReduction), elemental);
    }

    // A hit's damage taken after the player's mitigation (the dev /hit commands, MonsterSwing's rules): physical through
    // armour plus additional physical reduction; the other types take resistance before the shared hit-only pass.
    public static int MitigateTaken(Player player, DamageType type, int amount, int resistance, int maxResistance)
    {
        int priorContacts = player.RecentEnemyHits.Count(AreaTime(player));
        var stats = CharacterPlayerStats(player);
        bool relevant = amount > 0
            && PlayerHitMitigation.ArmourPercent(player.Pools, type, stats.GetValueOrDefault) > 0
            && (type == DamageType.Physical || DamageModel.Mitigate(amount, resistance, maxResistance) > 0);
        var armour = IncomingArmourLocked(player, relevant, priorContacts, stats,
            nonPhysicalRelevant: relevant && type != DamageType.Physical);
        return MitigateTakenWithArmour(player, type, amount, resistance, maxResistance, armour.ArmourFor(type), stats);
    }

    // Then, as a monster's hit: the flat damage taken, a ranged attack's physical (Turtle Shell) and the increased damage
    // taken with the shock's (PlayerDamageTaken). An attack that is not ranged is melee.
    public static int MitigateTakenWithArmour(Player player, DamageType type, int amount, int resistance, int maxResistance,
        int effectiveArmour, IReadOnlyDictionary<uint, int> stats, bool attack = true, bool ranged = false) =>
        MitigateTakenWithArmour(player, type, amount, resistance, maxResistance, effectiveArmour, stats, attack, ranged, spell: false);

    public static int MitigateTakenWithArmour(Player player, DamageType type, int amount, int resistance, int maxResistance,
        int effectiveArmour, IReadOnlyDictionary<uint, int> stats, bool attack, bool ranged, bool spell) =>
        FortificationDamageTaken(player, TakenAfterResistance(player, type,
            type == DamageType.Physical ? amount : DamageModel.Mitigate(amount, resistance, maxResistance),
            effectiveArmour, stats, attack, ranged, spell));

    // A part of a hit after its resistance: armour and damage reduction, the flat damage taken, a ranged attack's physical
    // and the increased damage taken with the shock's. Fortification is the caller's, so a hit with several parts can
    // apply it once to its totals as a monster's hit does.
    public static int TakenAfterResistance(Player player, DamageType type, int resisted, int effectiveArmour,
        IReadOnlyDictionary<uint, int> stats, bool attack, bool ranged, bool spell) =>
        TakenAfterResistance(player, type, resisted, effectiveArmour, stats, attack, ranged, spell, additionalIncreased: 0,
            hitMore: InfusedChannellingHitFactor(player, AreaTime(player)));

    static int TakenAfterResistance(Player player, DamageType type, int resisted, int effectiveArmour,
        IReadOnlyDictionary<uint, int> stats, bool attack, bool ranged, bool spell, int additionalIncreased,
        double hitMore, int additionalFlat = 0, bool projectile = false, int overwhelm = 0)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int increased = ActorScale.Saturate((long)PlayerDamageTaken.IncreasedPct(type, melee: attack && !ranged, Get, spell: spell,
            projectile: projectile) + additionalIncreased);
        var reduction = PlayerDamageReduction(player, stats);
        int value = Math.Max(0, PlayerHitMitigation.AfterResistance(player.Pools, type, resisted,
            reduction.Physical, reduction.Elemental, effectiveArmour, PlayerHitMitigation.ArmourPercent(player.Pools, type, Get),
            imbalancedGuard: Get(Stat.KeystoneSacredBastion) != 0, overwhelm: overwhelm)
            + PlayerDamageTaken.Flat(type, attack, Get) + additionalFlat);
        if (type == DamageType.Physical) value = WardBreakEffects.RangedPhysical(value, attack && !spell && ranged, Get);
        double now = AreaTime(player);
        return (int)Math.Round(value * PlayerAilmentDamageTakenFactor(player, now, increased)
            * WindDancerHitFactor(player, attack, now, stats) * hitMore * PlayerDamageTaken.TypedFinalFactor(type, Get));
    }

    // Release the accepted warcry on the area clock: taunt, any buffs or charges, then on-warcry effects.
    // True when the skill was a warcry.
    public static bool UseWarcryInstance(Player player,
        ushort skillId, int effect) =>
        UseWarcryInstance(player, skillId, effect, aim: null);

    public static bool UseWarcryInstance(Player player,
        ushort skillId, int effect, (int X, int Y)? aim)
        => SkillsFor(player).IsWarcry(effect) && UseWarcry(player, effect, SupportedSkill(player, skillId).Stats, skillId, triggered: false, aim: aim);

    const int InfiniteWarcryPower = 999999;

    // A warcry's use time (PoB CalcOffence calcWarcryCastTime): its cast time over warcry speed (the player's and the
    // gem's) and action speed, at least a server tick. The client times the cry from the same warcry_speed_+% (0x141abf4b0).
    public static double WarcryCastSeconds(Player player, int effect, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own)
    {
        long speed = (long)playerStats.GetValueOrDefault(Stat.WarcrySpeedPlusPct) + own.GetValueOrDefault(Stat.WarcrySpeedPlusPct)
            + (Supports.Of(effect)?.Types.Contains(120) == true
                ? (long)playerStats.GetValueOrDefault(Stat.RetaliationSkillSpeedPlusPct) + own.GetValueOrDefault(Stat.RetaliationSkillSpeedPlusPct) : 0);
        return Math.Max(TickSeconds, SkillsFor(player).CastTimeMs(effect) / 1000.0 / Math.Max(0.01, 1 + speed / 100.0) / PlayerActionFactor(player));
    }

    public static bool UseWarcry(Player player, int effect,
        IReadOnlyDictionary<uint, int> own, ushort skillId = 0, bool triggered = false) =>
        UseWarcry(player, effect, own, skillId, triggered, aim: null);

    public static bool UseWarcry(Player player, int effect,
        IReadOnlyDictionary<uint, int> own, ushort skillId, bool triggered, (int X, int Y)? aim)
    {
        if (!SkillsFor(player).IsWarcry(effect)) return false;
        string effectId = SkillsFor(player).EffectId(effect) ?? "";
        int Own(uint key) => own.GetValueOrDefault(key);
        // The warcry cannot be cancelled before its contact point (cannot_cancel_skill_before_contact_point), so a later
        // action does not stop it. Admission checks the actor restriction before this accepted release is scheduled;
        // changing its source later does not cancel this continuation. Warcry and action speed are taken at the use.
        var playerStats = AreaPlayerStats(player);
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        double castSeconds = WarcryCastSeconds(player, effect, playerStats, own);
        double started = AreaTime(player);
        double until = started + castSeconds;
        Task? releaseFrame = null;
        if (!triggered && skillId != 0 && player.Connection.LockstepFrame is not null)
        {
            // A buffered attack takes its exertions when admitted. Hold it to the frame that grants them:
            // a fractional deadline lets Lockstep admit the attack in the preceding frame.
            player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, started + AreaDelayFrames(castSeconds) * FrameSeconds);
            releaseFrame = AreaDelay(player, castSeconds);
        }
        int epoch = player.ProjectileEpoch;
        var bonespire = !triggered && skillId != 0 && Own(Stat.SupportTriggerSeizeTheFleshOnWarcryChancePct) > 0
            ? SupportedSkill(player, skillId) : null;
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own, DurationKinds(player, effect))
            * SkillDurationModifiers.CallToArmsMore(Player);
        bool suppressBuffs = Own(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) != 0
            || Player(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) != 0;
        double buffEffect = Math.Max(0, 1 + ((long)Player(Stat.WarcryBuffEffectPlusPct) + Own(Stat.WarcryBuffEffectPlusPct)
            + Own(Stat.SkillBuffEffectPlusPct)
            + Own(Stat.SkillBuffEffect1PctPer3StatValue) / 3
            + Own(Stat.SkillBuffEffect1PctPer5StatValue) / 5) / 100d);
        _ = AreaFrames.Start(async () =>
        {
            // A triggered warcry has no cast windup. Ordinary casts still release on the area clock.
            if (releaseFrame is not null)
                await releaseFrame;
            else
                while (!triggered && !player.Closed && AreaTime(player) < until) await AreaDelay(player, 0.016);
            if (!player.ProjectileActive(epoch) || player.PlayerLife == 0) return;
            int Combined(uint key) => ActorScale.Saturate((long)Player(key) + Own(key));
            double taunt = TauntSeconds(Combined);
            int radius = SkillRadius(player, WarcryRadius, own, spell: false, effect);
            double now = AreaTime(player);
            var here = player.Walk.Position(now);
            bool intimidating = effectId == "IntimidatingCry";
            int taunted = intimidating
                ? ApplyIntimidatingCryLocked(player, own, CharacterPlayerStats(player), now, !suppressBuffs, skillId, radius)
                : TauntLocked(player, here, radius, now, taunt, fromWarcry: true);
            Console.WriteLine($"[gateway] {effectId}: taunts {taunted} monster(s) within {radius} cells for {taunt:0.##} s");
            int affectedAllies = 0;
            if (!intimidating && !suppressBuffs)
                affectedAllies = GrantWarcryBuffLocked(player, effectId, own, playerStats, here, radius, now, duration, buffEffect);
            else if (effectId == "RallyingCry")
                affectedAllies = RallyingCryNearbyAlliesLocked(player, here, radius, now);
            if (effectId == "SeismicCry")
                GrantSeismicCryExertsLocked(player, own, playerStats, skillId);
            else if (effectId == "AncestralCry")
                GrantAncestralCryExertsLocked(player, own, playerStats, skillId);
            else if (effectId == "RallyingCry")
                GrantRallyingCryExertsLocked(player, own, playerStats, affectedAllies, skillId);
            else if (effectId == "InfernalCry")
            {
                GrantInfernalCryExertsLocked(player, skillId, own, playerStats);
                ApplyInfernalCryDebuffLocked(player, skillId, effect, own, here, radius, now);
            }
            else if (effectId == "BattlemagesCry")
                GrantBattlemagesCryExertsLocked(player, skillId, own, playerStats);
            var mirageBlood = ReleaseCorruptingCryLocked(player, skillId, effect, effectId, own, playerStats, here, radius, now);
            if (!triggered && Own(Stat.Of("consecrated_cry_consecrated_ground_duration_ms")) is int blessedMs and > 0)
            {
                double blessedDuration = SkillDurationModifiers.Seconds(blessedMs, Player, Own, DurationKinds(player, effect))
                    * SkillDurationModifiers.CallToArmsMore(Player);
                if (blessedDuration > 0)
                {
                    player.FlaskGrounds.Add(CreateOwnConsecratedGroundLocked(player, here, 10, now + blessedDuration, playerStats));
                    SyncFlaskGroundZones(player);
                    PresentNearby(player);
                    foreach (var ally in AreaPlayers(player))
                        if (!ReferenceEquals(ally, player) && !ally.Closed && !ally.LeavingArea)
                            PresentNearby(ally);
                }
            }
            if (bonespire is not null)
                TriggerBonespireLocked(player, skillId, bonespire, here, now);
            var warriors = skillId != 0 && IsGeneralsCry(player, effect)
                ? GeneralsCryReleased(player, skillId, here, radius, epoch, mirageBlood, aim)
                : Task.CompletedTask;
            await Task.WhenAll(warriors, WarcryReleased(player, here, radius, epoch, effectId, own));
        });
        return true;
    }

    // A warcry's radius: the wiki's base 6 m, Path of Building's EnduringCry skill("radius", 60); one unit is one cell.
    public const int WarcryRadius = 60;

    // A monster's warcry power (Path of Building's ConfigOptions): normal 1, magic 2, rare 10, unique 20.
    public static int WarcryPower(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => 2,
        MonsterRarity.Rare => 10,
        MonsterRarity.Unique => 20,
        _ => 1,
    };

    // The charges ticker of one connection: every frame of the area (a pause stops them) it
    // steps the session and sends what changed, the charge buffs (ChargeBuffs) and, when the counts the stats use changed,
    // the pools, the walk speed and the stats (SendChargeStats). It runs while the session has work (a charge held, an
    // event queued, a periodic gain's stat, a presentation or refresh pending) and stops otherwise; a queued event
    // (ChargeSession.Woken), a stat update or a pool refresh starts it again (WakeCharges). The character's stats are
    // worked out outside the area's frame, and only while events wait (their gain chances); the limits come with every
    // stats change (ChargeSession.Observe through WithCharges).
    static void StartCharges(Player player, PlayerUpdatesState updates)
    {
        var session = ChargesOf(player);
        if (CarriedCharges.TryRemove(player.Ticket, out var entry) && entry.Charges is { Count: > 0 } carried)
        {
            // A town takes the charges: the client clears its buff bar there, so charges kept on the server went on giving
            // their stats (a Frenzy Charge's speed) and orbited the character with nothing on the bar until they ran out.
            if (InTown(player))
                Console.WriteLine($"[gateway] {player.Connection.Remote} charges carried from the last area dropped in town: " +
                    string.Join(", ", carried.Select(c => $"{c.Held} {c.Label}")));
            else
            {
                double now = updates.Schedule.Now(player);
                lock (session.StateGate) session.State.Restore(carried, now);
                Console.WriteLine($"[gateway] {player.Connection.Remote} charges carried from the last area: " +
                    string.Join(", ", carried.Select(c => $"{c.Held} {c.Label} ({c.Remaining:0.0} s left)")));
            }
        }
        if (player.PlayerLife > 0)
        {
            // A hot-reload retired the previous session and cleared Buffs on the player; re-state any surviving charges
            // against current limits before the first step clamps them to the default maximum of 3.
            session.ForgetShown();
            if (player.Connection.PlayerSent
                && (session.State.Brine.Held > 0 || Charges.Types.Any(t => session.State.Held(t) > 0)))
                session.Observe(PlayerStatValues(player).GetValueOrDefault);
        }
        session.Woken = () => WakeCharges(player);
        WakeCharges(player);
    }

    static int PendingBowArrows(Player player) =>
        ChargeSessions.TryGetValue(player, out var charges) ? charges.BowArrows : 0;

    /// <summary>The additional arrows waiting for the player's next bow attack (The Gluttonous Tide,
    /// <see cref="ChargeSession.BowArrows"/>). 0 for another attack and for a spell.</summary>
    static int BowArrowsFor(Player player, int effect) =>
        BowVolleyFor(player, effect).Arrows;

    static (int Arrows, int Gains) BowVolleyFor(Player player, int effect)
    {
        if (!ChargeSessions.TryGetValue(player, out var session)) return default;
        var volley = session.ReadBowArrows();
        return volley.Arrows != 0 && WeaponProfileFor(player, activeSet: true).Bow && SkillsFor(player).IsAttack(effect)
            ? volley : default;
    }

    /// <summary>The additional arrows of the player's next bow attack, whatever its skill: the skill records count them.</summary>
    static int NextBowArrows(Player player, IReadOnlyDictionary<uint, int> stats) =>
        PendingBowArrows(player) + MinionArrows(player, stats);

    /// <summary>The same arrows, for the bow attack the player releases now: the attack after it has none. With them those of a
    /// sacrificed minion (<see cref="TakeMinionArrows"/>).</summary>
    static int TakeBowArrows(Player player, int effect) =>
        (BowArrowsFor(player, effect) == 0 ? 0 : ChargesOf(player).TakeBowArrows())
            + TakeMinionArrows(player, MinionArrowsFor(player, effect));

    /// <summary>The arrows a Barrage counted when it started, after <paramref name="gains"/> gains. Arrows gained since then wait for
    /// the next attack. <paramref name="minionArrows"/> of them are for a sacrificed minion: the volley's length is settled, so it
    /// fires them also when that minion has died since.</summary>
    static int TakeBarrageArrows(Player player, int counted, int gains, int minionArrows)
    {
        TakeMinionArrows(player, minionArrows);
        if (counted == minionArrows) return counted;
        return ChargesOf(player).TakeCurrentArrows(gains, counted - minionArrows) + minionArrows;
    }

    static readonly RuleTable<PlayerUpdatesState, object> ChargeTickers = new();

    public static void WakeCharges(Player player)
    {
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)) return;
        if (ChargeTickers.TryGetValue(updates, out _)) return;
        ChargeTickers.AddOrUpdate(updates, new());
        EveryFrameAsPlayer(player, () =>
        {
            var session = ChargesOf(player);
            if (PlayerUpdatesCurrent(player, updates) && (session.TimesCharges || session.AnyPresentationHeld(updates.Schedule.Now(player))
                || ChargePresentationPending(session) || session.BowArrowsChanged || session.BrineChanged
                || ChargePoolRefreshes.GetOrCreateValue(player).Pending)) return true;
            ChargeTickers.Remove(updates);
            return false;
        }, player => StepCharges(player, updates));
    }

    static async Task StepCharges(Player player, PlayerUpdatesState updates)
    {
        var session = ChargesOf(player);
        try
        {
            Func<uint, int>? stats = null;
            WeaponProfile weapon = default;
            if (session.Pending)
            {
                var final = CharacterPlayerStats(player);
                stats = name => name is var key ? final.GetValueOrDefault(key) : 0;
                weapon = WeaponProfileFor(player);
            }
            double now = updates.Schedule.Now(player);
            ChargeSession.StepResult step;
            bool presentationPending;
            using (ProjectileMutation(player))
            {
                if (!PlayerUpdatesCurrent(player, updates)) return;
                if (player.LeavingArea) return;
                now = ProjectileWorldTime(player);
                if (!double.IsFinite(now))
                {
                    if (player.PlayerLife == 0) session.Die();
                    return;
                }
                session.SettleDegeneration(now);
                // Idle charges have no deadline to retime; degeneration still settles on its own clock.
                if (session.TimesCharges)
                {
                    var recipient = CharacterPlayerStats(player);
                    var rate = RecipientEffectTime.Rate(3, recipient.GetValueOrDefault);
                    lock (session.StateGate) session.State.SetExpiryRate(now, rate);
                }
                step = session.StepWithActiveRules(now, stats, () => weapon, alive: player.PlayerLife > 0, moving: player.Walk.Moving(now),
                    inTown: InTown(player), AreaRng(player),
                    mineDetonatedRecently: player.RecentEvents.Happened(StatConditions.DetonatedMine, AreaTime(player)),
                    channelling: player.PaidChannel is { } payment && ChannelPaymentActionCurrent(player, payment, now),
                    activeRules: PlayerActiveEffectRulesOf(player),
                    channellingSpell: player.PaidChannel is { } spellPayment && CastingSpell(player, spellPayment.Effect)
                        && ChannelPaymentActionCurrent(player, spellPayment, now));
                bool held = session.AnyPresentationHeld(now);
                presentationPending = ChargePresentationPending(session, now);
                ChargeSideEffectsLocked(player, session, now);
                var refresh = ChargePoolRefreshes.GetOrCreateValue(player);
                if (refresh.Pending) step = step with { CountsChanged = true };
                refresh.Pending = held && step.CountsChanged;
                if (step.CountsChanged)
                {
                    // FoldPassiveConditions resolves Legacy of the King's six stats to plain aura effects.
                    // Rebuild the sources and active auras when its owner's charges change.
                    if (player.Character.DescendancyNodes.Contains((ushort)10696))
                    {
                        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
                        Game.MarkPlayerStats(player, PlayerStatStep.Auras);
                        player.AuraStatsDirty = true;
                    }
                    player.Pools = PoolsFor(player, player.Pools.Level);
                    player.ApplyMovementSpeed();
                }
                if (held) step = step with { CountsChanged = false };
            }
            foreach (string line in step.Log) Console.WriteLine($"[gateway] {player.Connection.Remote} {line} (t={now:0.000})");
            bool countsChanged = step.CountsChanged;
            if (presentationPending)
                await Send(player, [], null, atGate: () =>
                {
                    if (!PlayerUpdatesCurrent(player, updates) || player.LeavingArea) return null;
                    var (packet, changed) = CurrentChargePresentationLocked(player, player.Connection.Remote);
                    countsChanged |= changed;
                    return packet;
                });
            if (!PlayerUpdatesCurrent(player, updates)) return;
            if (countsChanged)
            {
                string summary = string.Join(", ", Charges.Types.Select(t => $"{session.Effective(t)} {Charges.Label(t, session.Converted(t))}"));
                if (session.Brine > 0) summary += $", {session.Brine} brine";
                await SendChargeStats(player, summary);
            }
        }
        catch (OperationCanceledException) when (updates.Stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not (IOException or ObjectDisposedException))
        {
            if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} charges: {ServerLog.Describe(ex)}");
        }
        catch (Exception) { }   // the connection has gone
    }

    // Resolve real charge-loss effects after the session has settled its counts, under the Monsters lock.
    internal static void ChargeSideEffectsLocked(Player player, ChargeSession session, double now)
    {
        int life = session.TakeLifeGained();
        if (life > 0 && player.PlayerLife > 0 && !LifeRecovery.NonLeechBlocked(PlayerStatValues(player).GetValueOrDefault))
        {
            var leech = LeechOf(player);
            uint before = player.PlayerLife;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, life, ref leech.LifeInstantCarry, minimum: 1);
            leech.InstantLifeChanged |= before != player.PlayerLife;
        }
        int selfCold = session.TakeSelfColdDamage();
        if (selfCold > 0 && player.PlayerLife > 0)
            ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Cold, selfCold, selfCold), now,
                "death from Replica Tulfall self-damage");
        if (session.TakeSelfShockOnMaximumPower() && player.PlayerLife > 0)
        {
            var shockStats = CharacterPlayerStats(player);
            int ShockGet(uint key) => shockStats.GetValueOrDefault(key);
            ApplyPlayerAilmentsLocked(player, now, ailments =>
                ailments.Inflict(PlayerElementalAilments.Kind.Shock, 15, 4, now, ShockGet, AreaRng(player)), shockStats);
        }
        if (session.TakeEnduranceChargeLoss()) TriggerEnduranceLossWarcryLocked(player, now);
    }

    // The stats after a charge count changed: 0x1b3 and the skills' stats (the client swings and casts with the speed in
    // its skill records), without SendSkills' skill-bar work (no skill came or went). A changed skill set (a gem moved at
    // the same moment) takes the full SendCharacterStats.
    public static async Task SendChargeStats(Player player, string why)
    {
        if (PublishByFrame(player, PlayerStatChange.Panel)) return;
        await PublishStatValues(player, $"charges {why}");
    }

    /// <summary>The stats after a change of their values: 0x1b3, the skills whose records changed and the Energy Shield
    /// (a changed skill set takes the full publication).</summary>
    public static async Task PublishStatValues(Player player,
        string why = "changed")
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return;
        bool membershipChanged = false;
        await SendSkillSnapshot(player, () =>
        {
            // Another refresh can change membership while this one waits. A stat-only presenter can
            // also add a skill to the wire that gameplay never acquired and therefore cannot revoke.
            var skills = PlayerSkills(player);
            if (!player.ClientSkillIds.SetEquals(skills.Select(s => s.Id))
                || !player.SkillListPending && player.PublishedSkillIds is { } sent && !sent.IsSubsetOf(player.ClientSkillIds))
            {
                membershipChanged = true;
                return [];
            }
            byte[] statsPacket = PublishPlayerStats(player);
            byte[][] skillPackets = PlayerSkillsBatchesIfChanged(player, skills);
            if (!player.HasClient && VaalSoulPresentation(player) is { } souls)
                skillPackets = [.. skillPackets, souls];
            if (statsPacket.Length == 0) return skillPackets;
            if (skillPackets.Length == 0) return [statsPacket];
            var combined = new byte[1 + skillPackets.Length][];
            combined[0] = statsPacket;
            Array.Copy(skillPackets, 0, combined, 1, skillPackets.Length);
            return combined;
        }, $"0x01b3 player stats + skills ({why})");
        if (membershipChanged) await PublishCharacterStats(player, PlayerStatChange.Sources);
        else await SendPlayerEnergyShield(player);
    }
}
