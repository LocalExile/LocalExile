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
    public static readonly ConcurrentDictionary<uint, (DateTime At, List<Charges.Carried> Charges, int PreparedFrenzyArrows)> CarriedCharges = new();

    public static ChargeSession ChargesOf(Player player) => ChargeSessions.GetValue(player, _ => new ChargeSession(player.PlayerChargeState,
        (type, at) => player.RecentEvents.Record(type switch
        {
            ChargeType.Frenzy => StatConditions.GainedFrenzyCharge,
            ChargeType.Power => StatConditions.GainedPowerCharge,
            _ => StatConditions.GainedEnduranceCharge,
        }, at), () => ResourceEffectsTime(player), (from, until) => player.Walk.MovingSeconds(from, until))
        {
            DegenerationDamageTime = () => GuardDamageOverTime(player, DamageType.Fire),
            FireDegenerationTime = guard => BurningProtectionWindow(player, guard),
            ShareCharges = (type, count, at) => ShareConduitChargesLocked(player, type, count, at),
            ShareSupremeGrandstandingCharges = (type, count, at, conduit) =>
            {
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)) return;
                ShareSupremeGrandstandingChargesLocked(player.Area, player.Walk.Position(at), type, count, at,
                    source: player, conduitParty: conduit ? HumanPartyMembers(player) : null);
            },
            ShareLinkedCharges = (type, count, at) =>
            {
                if (player.Links.Incoming is { } incoming && ReferenceEquals(incoming.Link.PlayerTarget, player))
                    ShareLinkedChargeLocked(incoming.Source, incoming.Link.Target, type, count, at);
            },
            OnslaughtFromFrenzy = (at, seconds) =>
            {
                if (player.PlayerLife == 0 || !KillOnslaughtOf(player).Gain(at, seconds)) return;
                MarkPlayerStats(player, PlayerStatStep.Onslaught);
                PresentStats(player);
            }
        });

    const int ConduitRadius = 120;

    sealed class PartyEnduranceSource
    {
        // -1 denotes an absent source. An equipped source with a maximum of zero can still supply zero.
        public volatile int Maximum = -1;
    }

    static readonly Store<Player, PartyEnduranceSource> PartyEnduranceSources = new();

    static int PartyEnduranceOverride(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player) || HumanPartyMembers(player) is not { Count: > 1 } party) return 0;
        var at = player.Walk.Position(now);
        int maximum = -1;
        foreach (var member in party)
            if (!ReferenceEquals(member, player) && ReferenceEquals(member.Instance, player.Instance)
                && !member.Closed && !member.LeavingArea && member.Connection.PlayerSent && member.PlayerLife > 0
                && PartyEnduranceSources.TryGetValue(member, out var source) && source.Maximum is >= 0 and var shared
                && shared > maximum && Dist(at, member.Walk.Position(AreaTime(member))) <= ConduitRadius)
                maximum = shared;
        return maximum switch { -1 => 0, 0 => -1, _ => maximum };
    }

    static void ShareConduitChargesLocked(Player player, ChargeType type, int count, double now)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || HumanPartyMembers(player) is not { } party) return;
        var at = player.Walk.Position(now);
        foreach (var member in party)
            if (!ReferenceEquals(member, player) && ReferenceEquals(member.Instance, player.Instance)
                && !member.Closed && !member.LeavingArea && member.Connection.PlayerSent && member.PlayerLife > 0
                && Dist(at, member.Walk.Position(AreaTime(member))) <= ConduitRadius)
                ChargesOf(member).Enqueue(new ChargeEvent.Grant(type, count, "Conduit") { Shared = true });
    }

    static void ShareSupremeGrandstandingChargesLocked(GameArea area, (int X, int Y) sourcePosition,
        ChargeType type, int count, double now, Player? source = null, IReadOnlyList<Player>? conduitParty = null)
    {
        foreach (var recipient in area.PlayerMembers())
            if (!ReferenceEquals(recipient, source) && !recipient.Closed && !recipient.LeavingArea
                && recipient.Connection.PlayerSent && recipient.PlayerLife > 0 && conduitParty?.Contains(recipient) != true
                && Dist(sourcePosition, recipient.Walk.Position(now)) <= NearbyChargeRadius
                && PlayerStat(recipient, Stat.KeystoneMagneticCharge) != 0)
                ChargesOf(recipient).Enqueue(new ChargeEvent.Grant(type, count, "Supreme Grandstanding") { Shared = true });
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SkillCatalog, System.Collections.Concurrent.ConcurrentDictionary<(int Effect, int Level, int Quality), Func<uint, int>>> ChargeHitSkillStats = new();

    // A player hit on a monster that landed (Attack, AreaSkillHit, a projectile's impact): its "on hit", "on critical
    // strike" and "on non-critical strike" gains. effect: the gem skill's GrantedEffects row (-1: the default attack).
    // primary: the use's first target; once-per-use grants (the Frenzy gem) come only from it. skillStats: the used
    // skill's stats with its supports' (Power Charge on Critical); without them the gem's own.
    public static void ChargesOnHit(Player player, SpawnedMonster m, bool critical, bool spell, int effect = -1, int level = 1,
        int quality = 0, bool? melee = null, bool primary = true, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (critical)
            TryGainElusiveLocked(player, critical: true, kill: false, ProjectileWorldTime(player),
                random: null, skillStats: spell ? null : skillStats);
        if (m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique)
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.RareHit);
        Func<uint, int>? skill = null;
        if (skillStats is { Count: > 0 })
        {
            var own = skillStats;
            skill = key => own.GetValueOrDefault(key);
        }
        else if (effect >= 0)
        {
            var skills = SkillsFor(player);
            var cache = ChargeHitSkillStats.GetOrCreateValue(skills);
            skill = cache.GetOrAdd((effect, level, quality), key =>
            {
                var own = skills.EffectStats(key.Effect, key.Level, key.Quality).ToDictionary(kv => kv.Item1, kv => kv.Item2);
                return name => own.GetValueOrDefault(name);
            });
        }
        double now = ProjectileWorldTime(player);
        var facts = ChargeHitFacts(player, m, now);
        ChargesOf(player).Enqueue(new ChargeEvent.Hit(critical, spell, melee, m.Rarity, effect >= 0 ? SkillsFor(player).EffectId(effect) : null,
            skill, Killed: m.Dead || m.Life == 0, Primary: primary, Frozen: facts.Frozen, Bleeding: facts.Bleeding, Marked: facts.Marked,
            SelfBleeding: facts.SelfBleeding, SelfPoisoned: facts.SelfPoisoned)
        {
            NoArmour = facts.NoArmour,
            NoEvasion = facts.NoEvasion,
            Ignited = m.Ignites.Burning || m.Ignites.DiedBurning,
            Chilled = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
            Shocked = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0,
            Cursed = m.HasCurses && m.Curses.HasActive(now),
            Taunted = m.TauntedUntil > now,
        });
        CurseCharges(player, m, death: false, now);
        PlayerGrantsNearbyChargesLocked(player, kill: false, now);
    }

    // The player died (PlayerDied): every gained charge goes now, not at the ticker's next step, which a pause holds back.
    public static void ChargesOnDeath(Player player)
    {
        ChargesOf(player).Die(); ClearSiphoningOnDeath(player);
        ClearSpiritChargesOnDeath(player);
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
        var limits = session.Limits(type);
        // The two stats read directly: a method group here made a delegate on every call (twice per hit per target).
        if (limits.Maximum >= 0 && (session.ObservedStat(ChargeScaling.CountAsMaximumStat(type)) != 0
            || session.ObservedStat(ChargeScaling.AllCountAsMaximum) != 0))
            return limits.Maximum;
        return session.Converted(type) ? 0 : session.Effective(type);
    }

    // Expands per-charge stats residing on a skill/support gem (such as Ice Bite's cold damage and quality per Frenzy Charge),
    // using the player's current effective/counted charges and charge conversions without mutating ChargeSession.
    static Dictionary<uint, int>? ExpandSkillChargeStats(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> skillStats)
    {
        if (skillStats.Count == 0 || !ChargeEffects.HasAny(skillStats, ChargeScaling.RuleStats)) return null;
        var session = ChargesOf(player);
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

    // The target's and the player's state at a hit, as the "on hit" charge rules read it.
    internal static (bool Frozen, bool Bleeding, bool Marked, bool SelfBleeding, bool SelfPoisoned, bool NoArmour, bool NoEvasion) ChargeHitFacts(
        Player player, SpawnedMonster m, double now)
    {
        bool marked = false;
        // "your Marked Enemy": a Mark this player cast, not another player's on the same monster.
        foreach (var curse in m.Curses.All.Values)
            if (curse.Mark && curse.Caster == player.Id) { marked = true; break; }
        return (m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0, m.Bleeds.Burning, marked,
            player.IncomingAilments.Bleeding(now), player.IncomingAilments.PoisonStacks(now) > 0,
            m.Effects.Armour(Monsters.BaseArmour(m.Variety, m.Level) ?? 0) == 0,
            m.Effects.Evasion(Monsters?.BaseEvasion(m.Variety, m.Level) ?? 0) <= 0);
    }

    // A hostile monster the player killed (MonsterKilled): its "on kill" gains, "on Killing a Frozen Enemy" too when the
    // corpse kept a freeze (its killing hit's included) or shattered.
    public static void ChargesOnKill(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (player.PlayerLife == 0) return;
        bool frozen;
        double now = ProjectileWorldTime(player);
        frozen = m.Ailments.FrozenAtDeath(now);
        int poisons = m.Poisons.StacksAtDeath(now);
        RecordPlayerMonsterKill(player, m, now);
        if (player.TinctureEffects.BurnStacks > 0) TinctureOnKillLocked(player, CharacterPlayerStats(player));
        TryGainElusiveLocked(player, critical: false, kill: true, now);
        Func<uint, int>? skill = skillStats is { Count: > 0 } own ? key => own.GetValueOrDefault(key) : null;
        ChargesOf(player).Enqueue(new ChargeEvent.Kill(m.Rarity, frozen, poisons, skill)
        {
            Ignited = m.Ignites.Burning || m.Ignites.DiedBurning,
            Chilled = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
            Shocked = m.Ailments.ShockedAtDeath(now),
            Cursed = m.CursedAtDeath,
            WitherStacks = m.WitherStacksAtDeath,
            Taunted = m.TauntedUntil > now,
        });
        // Only an existing projectile session can hold Cold Snap grounds; a kill never starts one.
        if (player.ProjectileRuntime is { Active: true } projectiles) projectiles.ColdSnapFrenzyOnKill(m, now);
        SpiritChargeOnKill(player, AreaTime(player));
        SelfBuffsOnKill(player);
        var stats = PlayerStatValues(player);
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.EnergyShieldRechargesOnKillPct), 100, AreaRng(player)))
            player.EnergyShield.StartRecharge(AreaTime(player), stats.GetValueOrDefault);
        CurseCharges(player, m, death: true, now);
        PlayerGrantsNearbyChargesLocked(player, kill: true, now);
    }

    static void RecordPlayerMonsterKill(Player player, SpawnedMonster monster, double now)
    {
        player.RecentEvents.RecordAmount(StatConditions.KilledEnemy, now);
        if (monster.CursedAtDeath)
            player.RecentEvents.Record(StatConditions.KilledCursedEnemy, now);
        GrantEnemiesKillBuffsLocked(player, monster, now);
    }

    // A monster's hit on the player that landed or was blocked (when hit), and on block when blocked: "if you've been hit
    // recently" counts blocked hits too (wiki Blocking, fixed in 3.11.1c). critical: the monster's hit was a critical
    // strike. Daresso's Defiance's "You gain Onslaught for X seconds per Endurance Charge when Hit" counts the charges
    // held before its own "You lose all Endurance Charges when Hit" (a ChargeGains rule) takes them.
    public static void ChargesWhenHit(Player player, bool blocked, bool spell = false, bool critical = false)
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
        session.Enqueue(new ChargeEvent.WhenHit(critical));
        if (blocked) session.Enqueue(new ChargeEvent.Block(spell));
        if (onslaught) _ = AreaFrames.Start(() => SendKillOnslaught(player));
    }

    // A skill the player used, after its cost (CastGemSkill): the "when you use a Vaal Skill / Cast a Curse Spell /
    // Throw a Trap" gains.
    public static void ChargesOnSkillUse(Player player, int effect, bool vaal)
    {
        if (effect < 0) return;
        var skills = SkillsFor(player);
        bool curse = CurseCatalog.All.ContainsKey(skills.EffectId(effect) ?? "");
        ChargesOf(player).Enqueue(new ChargeEvent.SkillUse(vaal, curse, skills.HasType(effect, "Trapped"),
            Spell: skills.IsSpell(effect) && !skills.IsAttack(effect)));
    }

    // Transfer: the charges go with the player to the area of the new ticket.
    // Whether the official server keeps charges across areas is not documented (poewiki's Charge page says nothing about
    // it); this one call is the rule. A dead player carries nothing (Resurrect in Town changes area while dead).
    public static void CarryCharges(Player player, uint ticket)
    {
        var session = ChargesOf(player);
        if (player.PlayerLife == 0) session.Die();
        var carried = session.State.Carry(AreaTime(player));
        foreach (var (old, entry) in CarriedCharges)
            if (DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) CarriedCharges.TryRemove(old, out _);
        if (carried.Count > 0 || session.PreparedFrenzyArrows > 0)
            CarriedCharges[ticket] = (DateTime.UtcNow, carried, session.PreparedFrenzyArrows);
    }

    // The character's stat sources with its charges (CharacterStatSources): Character.ot's per-charge stats, what the
    // charges held add (ChargeEffects.Expand) and their counts for the panel and the buffs.
    public static Dictionary<uint, int> WithCharges(Player player, Dictionary<uint, int> sources)
    {
        var stats = new Dictionary<uint, int>(sources);
        // Publish the wearer's own cap before consuming received overrides so overlapping sources cannot form a feedback loop.
        if (sources.GetValueOrDefault(Stat.NearbyPartyMembersMaxEnduranceChargesIsEqualToYours) != 0)
            PartyEnduranceSources.GetValue(player, _ => new()).Maximum = ChargeMaxima.Of(ChargeType.Endurance, sources.GetValueOrDefault);
        else if (PartyEnduranceSources.TryGetValue(player, out var source))
            source.Maximum = -1;
        if (PartyEnduranceOverride(player, AreaTime(player)) is not 0 and var cap)
            stats[Stat.AmbusChargeMaxEnduranceChargeOverride] = cap;

        foreach (var (stat, value) in ChargeEffects.Inherent)
            if (stat is var key) stats[key] = stats.GetValueOrDefault(key) + value;
        int Get(uint k) => stats.GetValueOrDefault(k);
        var session = ChargesOf(player);
        var limits = new Dictionary<ChargeType, Charges.Limits>();
        var held = new Dictionary<ChargeType, int>();
        var converted = new Dictionary<ChargeType, bool>();
        var minimumConverted = new Dictionary<ChargeType, bool>();
        // The session's limits, periodic stats and conversion flags follow every change of the character's stats
        // from here, so the ticker never polls them.
        session.Observe(Get);
        foreach (var type in Charges.Types)
        {
            limits[type] = session.Limits(type);
            held[type] = session.Effective(type);
            converted[type] = session.Converted(type);
            minimumConverted[type] = session.MinimumConverted(type);
        }
        // "Count as having maximum number of … Charges": standard effects and item charge conditions see the maximum
        // even when charges are converted (Arn's Anguish / Olesya's Delight / Graven's Secret), while special charges
        // keep only the charges actually held.
        int countsAsMaxMask = 0;
        foreach (var type in Charges.Types)
            if (limits[type].Maximum >= 0
                && (Get(ChargeScaling.CountAsMaximumStat(type)) != 0 || Get(ChargeScaling.AllCountAsMaximum) != 0))
                countsAsMaxMask |= 1 << (int)type;
        bool CountsAsMax(ChargeType type) => (countsAsMaxMask & (1 << (int)type)) != 0;
        // The special per-charge coefficients (Character.ot's 3% triple damage and 10% stun threshold per Brutal Charge)
        // are PanelStatDefaults, which BaseStats adds to the published sources after this: count them here too.
        int Coefficient(uint name) => (int)Math.Clamp((long)Get(name) + PanelStatDefaults.Default(name), int.MinValue, int.MaxValue);
        // Expand is a pure function of the coefficients (the stats), the counts and the conversions: the last
        // expansion is reused while they are the same (every stat snapshot expands twice, idle or not).
        int[] heldNow = [.. Charges.Types.Select(t => held[t])];
        bool[] convertedNow = [.. Charges.Types.Select(t => converted[t])];
        var slot = ChargeExpansions.GetValue(player, _ => new());
        Dictionary<uint, int> added;
        if (slot.Last is { } last && last.Held.AsSpan().SequenceEqual(heldNow) && last.Converted.AsSpan().SequenceEqual(convertedNow)
            && last.CountsAsMaxMask == countsAsMaxMask && SameInOrder(last.Stats, stats))
            added = VerifyStatSnapshotTail ? Verified(last.Added) : last.Added;
        else
        {
            added = Expand();
            slot.Last = new(new(stats), heldNow, convertedNow, countsAsMaxMask, added);
        }
        Dictionary<uint, int> Expand() => ChargeEffects.Expand(Coefficient, t => held[t], t => converted[t],
            ChargeScaling.Rules, t => limits[t].Maximum, includePhysicalReduction: true, CountsAsMax);
        int StandardCount(ChargeType t) => CountsAsMax(t) ? limits[t].Maximum : (converted[t] ? 0 : held[t]);
        var finalAdded = new Dictionary<uint, int>(added);
        int brine = session.Effective(ChargeType.Brine);
        if (brine > 0 || Get(Stat.ChancePctToGainBrineChargeInsteadOfEnduranceCharge) > 0)
        {
            stats[Stat.CurrentBrineCharges] = brine;
            stats[Stat.VirtualMaximumBrineCharges] = session.Limits(ChargeType.Brine).Maximum;
            finalAdded[Stat.PhysicalDamagePctToAddAsCold] = ActorScale.Saturate(
                (long)finalAdded.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsCold)
                + (long)Coefficient(Stat.PhysicalDamagePctToAddAsColdPerBrineCharge) * brine);
            finalAdded[Stat.PhysicalDamagePctToAddAsLightning] = ActorScale.Saturate(
                (long)finalAdded.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsLightning)
                + (long)Coefficient(Stat.PhysicalDamagePctToAddAsLightningPerBrineCharge) * brine);
        }
        int maxFrenzy = limits[ChargeType.Frenzy].Maximum;
        if (maxFrenzy > 0 && StandardCount(ChargeType.Frenzy) >= maxFrenzy
            && Get(Stat.AttacksChanceToPoisonPctOnMaxFrenzyCharges) is int attackPoison && attackPoison != 0)
            finalAdded[Stat.ChanceToPoisonOnHitWithAttacksPct] = ActorScale.Saturate(
                (long)finalAdded.GetValueOrDefault(Stat.ChanceToPoisonOnHitWithAttacksPct) + attackPoison);
        bool AtMaximum(ChargeType t) =>
            StandardChargesAtMaximum(held[t], limits[t].Maximum, converted[t], CountsAsMax(t));
        if (AtMaximum(ChargeType.Endurance))
        {
            if (Get(Stat.CannotBeStunnedWhileAtMaxEnduranceCharges) != 0)
                finalAdded[Stat.BaseCannotBeStunned] = ActorScale.Saturate((long)finalAdded.GetValueOrDefault(Stat.BaseCannotBeStunned) + 1);
            if (Get(Stat.GainVaalPactWhileAtMaximumEnduranceCharges) != 0)
                finalAdded[Stat.KeystoneVaalPact] = ActorScale.Saturate((long)finalAdded.GetValueOrDefault(Stat.KeystoneVaalPact) + 1);
        }
        if (AtMaximum(ChargeType.Power) && Get(Stat.GainMindOverMatterWhileAtMaximumPowerCharges) != 0)
            finalAdded[Stat.KeystoneManaShield] = ActorScale.Saturate((long)finalAdded.GetValueOrDefault(Stat.KeystoneManaShield) + 1);
        foreach (var (stat, value) in ItemChargeDefences.Expand(Coefficient, StandardCount, _ => false))
            finalAdded[stat] = ActorScale.Saturate((long)finalAdded.GetValueOrDefault(stat) + value);
        foreach (var (stat, value) in ItemChargeDamage.Expand(Coefficient, StandardCount, _ => false))
            finalAdded[stat] = ActorScale.Saturate((long)finalAdded.GetValueOrDefault(stat) + value);
        foreach (var (stat, value) in ItemChargeCosts.Expand(Coefficient, StandardCount, _ => false))
            finalAdded[stat] = ActorScale.Saturate((long)finalAdded.GetValueOrDefault(stat) + value);
        int poisonStacks;
        poisonStacks = player.IncomingAilments.PoisonStacks(AreaTime(player));
        foreach (var (stat, value) in IncomingAilmentEffects.Expand(Coefficient, poisonStacks))
            finalAdded[stat] = finalAdded.GetValueOrDefault(stat) + value;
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
        foreach (var (stat, value) in finalAdded.Select(kv => (Stat: kv.Key, kv.Value))
            .Concat(ChargeEffects.Display(t => held[t], t => limits[t], t => converted[t], t => minimumConverted[t])))
            if (stat is var key) stats[key] = stats.GetValueOrDefault(key) + value;
        return stats;
    }

    // One per connection: the last charge expansion and what it was expanded from. Never changed after it is published.
    sealed record ChargeExpansion(Dictionary<uint, int> Stats, int[] Held, bool[] Converted,
        int CountsAsMaxMask, Dictionary<uint, int> Added);
    sealed class ChargeExpansionSlot { public volatile ChargeExpansion? Last; }
    static readonly Store<Player, ChargeExpansionSlot> ChargeExpansions = new();
    static long ChargeReuseMismatches;

    // The more multiplier of the charges on a hit (AttackHit, SpellDamage) or a burn, from the final stats.
    public static double ChargeDamageMore(IReadOnlyDictionary<uint, int> stats, bool spell = false) =>
        ChargeEffects.DamageMore(name => name is var key ? stats.GetValueOrDefault(key) : 0, spell);

    // The player's additional physical and elemental damage reduction (Endurance Charges, passives) for hits taken.
    public static (int Physical, int Elemental) PlayerDamageReduction(Player player,
        IReadOnlyDictionary<uint, int>? stats = null)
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
        return (ActorScale.Saturate((long)reduction.Physical + Get(SiphoningHitReduction)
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
        var armour = IncomingArmourLocked(player, relevant, priorContacts, stats);
        return MitigateTakenWithArmour(player, type, amount, resistance, maxResistance, armour.EffectiveArmour, stats);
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
        double hitMore)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int increased = ActorScale.Saturate((long)PlayerDamageTaken.IncreasedPct(type, melee: attack && !ranged, Get, spell: spell)
            + additionalIncreased);
        var reduction = PlayerDamageReduction(player, stats);
        int value = Math.Max(0, PlayerHitMitigation.AfterResistance(player.Pools, type, resisted,
            reduction.Physical, reduction.Elemental, effectiveArmour, PlayerHitMitigation.ArmourPercent(player.Pools, type, Get),
            imbalancedGuard: Get(Stat.KeystoneSacredBastion) != 0)
            + PlayerDamageTaken.Flat(type, attack, Get));
        if (type == DamageType.Physical) value = WardBreakEffects.RangedPhysical(value, attack && !spell && ranged, Get);
        double now = AreaTime(player);
        return (int)Math.Round(value * PlayerAilmentDamageTakenFactor(player, now, increased)
            * WindDancerHitFactor(player, attack, now, stats) * DivinityTakenFactor(type, Get) * hitMore);
    }

    // Release the accepted warcry on the area clock: taunt, any buffs or charges, then on-warcry effects.
    // True when the skill was a warcry.
    public static bool UseWarcryInstance(Player player,
        ushort skillId, int effect)
        => SkillsFor(player).IsWarcry(effect) && UseWarcry(player, effect, SupportedSkill(player, skillId).Stats, skillId);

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
        IReadOnlyDictionary<uint, int> own, ushort skillId = 0, bool triggered = false)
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
        double buffEffect = Math.Max(0, 1 + ((long)Player(Stat.WarcryBuffEffectPlusPct) + Own(Stat.WarcryBuffEffectPlusPct)) / 100d);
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
            ReleaseCorruptingCryLocked(player, skillId, effect, effectId, own, playerStats, here, radius, now);
            if (!triggered && Own(Stat.Of("consecrated_cry_consecrated_ground_duration_ms")) is int blessedMs and > 0)
            {
                double blessedDuration = SkillDurationModifiers.Seconds(blessedMs, Player, Own, DurationKinds(player, effect));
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
                ? GeneralsCryReleased(player, skillId, here, radius, epoch)
                : Task.CompletedTask;
            await Task.WhenAll(warriors, WarcryReleased(player, here, radius, epoch, effectId));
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
        if (CarriedCharges.TryRemove(player.Ticket, out var entry) && entry.Charges is var carried)
            {
                session.State.Restore(carried, updates.Schedule.Now(player));
                session.RestoreFrenzyArrows(entry.PreparedFrenzyArrows);
                Console.WriteLine($"[gateway] {player.Connection.Remote} charges carried from the last area: " +
                    string.Join(", ", carried.Select(c => $"{c.Held} {Charges.Name(c.Type)} ({c.Remaining:0.0} s left)")));
            }
        session.Woken = () => WakeCharges(player);
        WakeCharges(player);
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
                || ChargePresentationPending(session) || ChargePoolRefreshes.GetOrCreateValue(player).Pending)) return true;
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
                session.SettleDegeneration(now);
                // Idle charges have no deadline to retime; degeneration still settles on its own clock.
                if (session.TimesCharges)
                {
                    var recipient = CharacterPlayerStats(player);
                    session.State.SetExpiryRate(now, RecipientEffectTime.Rate(3,
                        name => name is var k ? recipient.GetValueOrDefault(k) : 0));
                }
                step = session.StepWithActiveRules(now, stats, () => weapon, alive: player.PlayerLife > 0, moving: player.Walk.Moving(now),
                    inTown: InTown(player), AreaRng(player),
                    mineDetonatedRecently: player.RecentEvents.Happened(StatConditions.DetonatedMine, AreaTime(player)),
                    channelling: player.PaidChannel is { } payment && ChannelPaymentActionCurrent(player, payment, now),
                    activeRules: PlayerActiveEffectRulesOf(player));
                bool held = session.AnyPresentationHeld(now);
                presentationPending = ChargePresentationPending(session, now);
                ChargeSideEffectsLocked(player, session, now);
                var refresh = ChargePoolRefreshes.GetOrCreateValue(player);
                if (refresh.Pending) step = step with { CountsChanged = true };
                refresh.Pending = held && step.CountsChanged;
                if (step.CountsChanged)
                {
                    if (PlayerStat(player, Stat.GainRampageWhileAtMaximumEnduranceCharges) != 0)
                    {
                        MarkPlayerStats(player, PlayerStatStep.Rampage);
                        ReconcileRampageSource(player, PlayerStatValues(player));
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
                await SendChargeStats(player,
                    string.Join(", ", Charges.Types.Select(t => $"{session.Effective(t)} {Charges.Label(t, session.Converted(t))}")));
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
        if (life > 0 && player.PlayerLife > 0)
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
        if (session.TakeSelfShock() && player.PlayerLife > 0 && !player.Immune)
        {
            var stats = PlayerStatValues(player);
            // This non-hit shock uses the native reminder's base magnitude and duration.
            ApplyPlayerAilmentsLocked(player, now, ailments =>
                ailments.Inflict(PlayerElementalAilments.Kind.Shock, 15, 2, now, stats.GetValueOrDefault, player.IncomingHitRandom), stats);
        }
        if (session.TakeEnduranceChargeLoss()) TriggerEnduranceLossWarcryLocked(player, now);
    }

    // The stats after a charge count changed: 0x1b3 and the skills' stats (the client swings and casts with the speed in
    // its skill records), without SendSkills' skill-bar work (no skill came or went). A changed skill set (a gem moved at
    // the same moment) takes the full SendCharacterStats.
    public static async Task SendChargeStats(Player player, string why)
    {
        if (StatsPublishedByFrame(player)) return;
        await PublishStatValues(player, $"charges {why}");
    }

    /// <summary>The stats after a change of their values: 0x1b3, the skills whose records changed and the Energy Shield
    /// (a changed skill set takes the full publication).</summary>
    public static async Task PublishStatValues(Player player,
        string why = "changed")
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return;
        var skills = PlayerSkills(player);
        if (!player.ClientSkillIds.SetEquals(skills.Select(s => s.Id)))
        {
            await PublishCharacterStats(player, PlayerStatChange.Sources);
            return;
        }
        await SendPlayerStatSnapshot(player,
            () => PublishPlayerStats(player), $"0x01b3 player stats ({why})");
        // PlayerSkillsBatchesIfChanged already calls RestoreSkillBarAfterActorUpdate whenever it sends the whole list
        // (0x1b4 records replace no skill record, so no skill-bar restore is due).
        await SendPlayerStatSnapshot(player,
            () => PlayerSkillsBatchesIfChanged(player, skills),
            $"0x02bc player Actor: {skills.Count} skill(s), charge stats");
        await SendPlayerEnergyShield(player);
    }
}
