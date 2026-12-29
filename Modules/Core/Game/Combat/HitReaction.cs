using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>A hit's stun inputs: its stunning damage (<see cref="HitReaction.StunningDamage"/>), the attacker's stun
/// threshold reduction and stun duration increases, whether it is melee (the duration), the player whose "when you
/// stun" gains it feeds, the melee hit's raw fortification damage plus whether that same hit already fortified, and
/// whether a qualifying hit guarantees a stun, and the stunning skill's own stats (its "on stun" charge gains).
/// Minions, /kill and some explosions pass their plain damage and no owner.</summary>
public readonly record struct StunHit(double Damage, int ThresholdReductionPct = 0, int DurationPct = 0, bool Melee = false,
    Player? Owner = null, decimal FortificationDamage = 0m, bool Fortified = false, bool Guaranteed = false,
    double BaseSeconds = 0, IReadOnlyDictionary<uint, int>? Skill = null)
{
    public int DoubleDurationChance { get; init; }
    public string? SkillEffect { get; init; }
    public int FinalDurationPct { get; init; }
    public int LifeGainedOnStun { get; init; }
    public int AggravateBleedChance { get; init; }
    public long? AggravateBleedsUpTo { get; init; }
    public Action? OnStun { get; init; }
    public Action<double>? OnStunAt { get; init; }
    public Action<double>? OnStunDuration { get; init; }
    public Func<uint, int>? SkillLookup { get; init; }
    // Owner-hit stun bookkeeping without a per-hit closure: HitReaction.TryFlinch calls the helper directly.
    public int OwnerStunEffect { get; init; }
    public double OwnerStunAt { get; init; }
    public bool OwnerStunTwoHanded { get; init; }
    public bool OwnerStunCrucible { get; init; }
    public bool OwnerStunNotify { get; init; }
    public bool Blocked { get; init; }
    public bool MonsterAttacker { get; init; }
    /// <summary>The area of a hit that <see cref="WithoutOwner"/> took its owner from: the stun still
    /// cancels the monster's action there when the monster names no target.</summary>
    public GameArea? ActionArea { get; init; }

    /// <summary>A stun that names no owner, so the player gains nothing from it; bleed aggravation and chill stay.</summary>
    public StunHit WithoutOwner() => this with { Owner = null, ActionArea = Owner?.Area ?? ActionArea };
    /// <summary>A stun that is not the player's: none of their on-stun gains, bleed aggravation or chill.</summary>
    public StunHit NotThePlayers() => WithoutOwner() with { AggravateBleedChance = 0, OnStunAt = null };
    public bool? HasEnergyShield { get; init; }
    /// <summary>The stun was already rolled for this hit and succeeded (see <see cref="Game.StunCullsLocked"/>),
    /// bypassing Energy Shield 50% avoidance a second time.</summary>
    public bool PreRolledWon { get; init; }
    /// <summary>The stun was already rolled for this hit and failed (see <see cref="Game.StunCullsLocked"/>).</summary>
    public bool Failed { get; init; }
    /// <summary>"Ignites from Stunning Melee Hits deal X% more Damage" (Concussive Force) for this melee hit: set, the
    /// stun is rolled ahead of the hit (<see cref="Game.StunCullsLocked"/>) so the hit's own ignite knows it stunned.</summary>
    public int StunningMeleeIgniteMorePct { get; init; }
}

/// <summary>
/// A monster's stun, presented as its hit reaction (native Actor TakeHit recovery, sent by <c>SendMonsterFlinch</c>).
/// wiki Stun: chance = 200 x stunning damage / threshold, ignored at 20% or less, certain at half the threshold; a
/// reduction above 75% diminishes; duration = 350 ms x attacker's increases / defender's recovery; a boss cannot be
/// stunned for 4 s after a stun, or for the 2 s its own row names (BossMods). Damage over time and reflect do not get here. An accepted stun stops the server's walk,
/// invalidates its ordinary attack and holds AI for that same recovery; the native ACT selects the TakeHit animation.
/// </summary>
public static class HitReaction
{
    const double BaseSeconds = .35;
    const double BossImmunitySeconds = 4;

    /// <summary>The hit's damage as the stun chance counts it, by Metadata/Characters/Character.ot:
    /// melee_hit_damage_stun_multiplier_+% 25, non_physical_hit_damage_stun_multiplier_+% -25 and
    /// non_melee_hit_damage_stun_multiplier_+%_final -25. The client reads none of them: the formula is the server's.</summary>
    public static double StunningDamage(double damage, double physicalShare, bool melee) =>
        StunningDamage(damage, physicalShare, melee, 0, 0);

    /// <summary><see cref="StunningDamage(double, double, bool)"/> with "Hits Stun as though dealing X% more Melee Fire
    /// Damage" (passive_skill_hits_stun_as_if_dealing_melee_fire_damage_+%_final): a melee hit's fire share counts X% more.</summary>
    public static double StunningDamage(double damage, double physicalShare, bool melee, double fireShare, int meleeFireMorePct)
    {
        double inherent = melee ? 1.25 : 1;
        double fireMore = melee ? Math.Max(0, 1 + meleeFireMorePct / 100d) : 1;
        double nonPhysical = 1 - physicalShare + fireShare * (fireMore - 1);
        return damage * (physicalShare * inherent + nonPhysical * (inherent - .25)) * (melee ? 1 : .75);
    }

    static readonly string[] s_stunChanceInputs = ["damage", "threshold", "reduction", "guaranteed"];
    static readonly string[] s_monsterStunDurationSecondsInputs = ["base_seconds", "duration_increased", "final_duration_pct", "melee", "target_recovery"];

    public static double Chance(StunHit hit, double maxLife)
    {
        if (hit.Damage <= 0 || hit.Failed) return 0;
        double reduction = hit.ThresholdReductionPct;
        if (reduction > 75) reduction = 75 + 25 * (reduction - 75) / (reduction - 50);
        double chance = 200 * hit.Damage / (maxLife * (1 - reduction / 100));
        double code = hit.Guaranteed ? 100 : (chance <= 20 ? 0 : Math.Min(100, chance));
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("stun_chance", code, s_stunChanceInputs,
                [hit.Damage, maxLife, hit.ThresholdReductionPct, hit.Guaranteed ? 1 : 0]);
    }

    /// <summary>Effective stun chance after Energy Shield's 50% multiplicative stun avoidance (applied after the
    /// 20% minimum cutoff, matching <see cref="PlayerHitRecovery"/> and retail PoE).</summary>
    public static double EffectiveChance(StunHit hit, double maxLife, bool hasEnergyShield)
    {
        double chance = Chance(hit, maxLife);
        if (chance <= 0) return 0;
        return hasEnergyShield ? chance * 0.5 : chance;
    }

    // Character.ot's object_inherent_melee_hit_stun_duration_+%_final is 50; Monster.ot's is 20.
    internal static double Seconds(StunHit hit, SpawnedMonster m, double now)
    {
        long durationInc = hit.DurationPct + (long)Game.IntimidateStunDuration(m, now);
        int targetRecovery = m.Mods.Effects.BaseStunRecoveryPlusPct;
        double meleeFactor = hit.Melee ? (hit.MonsterAttacker ? 1.2 : 1.5) : 1;
        double code = (hit.BaseSeconds > 0 ? hit.BaseSeconds : BaseSeconds)
            * Math.Max(0, 1 + durationInc / 100.0)
            * Math.Max(0, 1 + hit.FinalDurationPct / 100.0)
            * meleeFactor / Math.Max(.01, 1 + targetRecovery / 100.0);
        if (!Quantities.HasOverrides) return code;
        double playerCode = hit.Melee && hit.MonsterAttacker ? code * (1.5 / 1.2) : code;
        double result = Quantities.OfDouble("monster_stun_duration_seconds", playerCode, s_monsterStunDurationSecondsInputs,
            [hit.BaseSeconds, durationInc, hit.FinalDurationPct, hit.Melee ? 1 : 0, targetRecovery]);
        return hit.Melee && hit.MonsterAttacker ? result * (1.2 / 1.5) : result;
    }

    internal static double BlockRecoverySeconds(SpawnedMonster m)
    {
        int total = m.Effects[Stat.VirtualBlockRecoveryPlusPct];
        if (total == 0)
        {
            int stun = m.Effects[Stat.StunRecoveryPlusPct];
            total = ActorScale.Saturate((long)m.Effects[Stat.BlockRecoveryPlusPct]
                + (stun != 0 ? stun : m.Effects.BaseStunRecoveryPlusPct));
        }
        return BaseSeconds / Math.Max(.01, 1 + total / 100.0);
    }

    /// <summary>True when <paramref name="m"/> can currently be stunned (or block-recovered).</summary>
    public static bool CanStun(SpawnedMonster m, double now) => CanStun(m, now, blocked: false);

    public static bool CanStun(SpawnedMonster m, double now, bool blocked)
    {
        if (m.Invulnerable || m.CannotBeStunned || m.Effects.CannotBeStunned || now < m.StunImmuneUntil) return false;
        if (blocked && m.Effects[Stat.CannotBeStunnedByBlockedHits] != 0) return false;
        // cannot_be_stunned_while_stunned (the Atlas Memory Incarnations): no stun lands, or extends one, during recovery.
        if (now < m.FlinchUntil && BossMods.NoStunWhileStunned(m.Variety)) return false;
        if (m.StunImmuneSwing == m.ActionGeneration && m.SwingGeneration == m.ActionGeneration
            && now >= m.SwingOrderedAt && now < m.BusyUntil) return false;
        return true;
    }

    public static double Threshold(SpawnedMonster m)
    {
        double basis = m.MaxLifeWithoutParty ?? m.MaxLife;
        // stun_threshold_based_on_energy_shield_instead_of_life, without the party's share as with life.
        if (m.LifeConvertedToShield && m.Effects[Stat.StunThresholdBasedOnEnergyShieldInsteadOfLife] != 0
            && Game.MonsterEnergyShieldOf(m).Max is > 0 and var shield)
            basis = Game.SoloMonsterShield(m, shield);
        return basis * Math.Max(.01, 1 + m.Effects.StunThresholdPlusPct / 100d);
    }

    /// <summary>Rolls the stun; true when a new recovery started (<c>FlinchUntil</c>), to present. Call in the area's frame.</summary>
    public static bool TryFlinch(SpawnedMonster m, StunHit hit, double now, Random random) =>
        TryFlinch(m, hit, now, random, triggerOwnerEvents: true);

    internal static bool TryFlinch(SpawnedMonster m, StunHit hit, double now, Random random, bool triggerOwnerEvents)
    {
        bool depletedEs = !hit.Blocked && Game.MonsterHasEnergyShieldForStunLocked(m, consumeDepleted: true, at: now);
        if (hit.Failed || !CanStun(m, now, hit.Blocked)) { return false; }
        if (!hit.PreRolledWon)
        {
            bool hasEnergyShield = (hit.HasEnergyShield ?? (hit.Blocked ? Game.MonsterEnergyShieldOf(m).Current > 0 : depletedEs))
                && m.Effects[Stat.KeystoneEldritchBattery] == 0;
            double chance = EffectiveChance(hit, Threshold(m), hasEnergyShield);
            if (chance <= 0 || random.NextDouble() * 100 >= chance) { return false; }
        }
        double seconds;
        if (hit.Blocked)
        {
            seconds = BlockRecoverySeconds(m);
        }
        else
        {
            hit.OnStun?.Invoke();
            hit.OnStunAt?.Invoke(now);
            if (hit.Owner is { } owner)
            {
                if (triggerOwnerEvents)
                {
                    Func<uint, int>? own = hit.SkillLookup;
                    if (own is null && hit.Skill is { } skill) own = key => skill.GetValueOrDefault(key);
                    Game.RaiseCombatEvent(owner, new ChargeEvent.Stun(hit.Melee, own) { Monster = m, SkillEffect = hit.SkillEffect });
                }
                if (hit.LifeGainedOnStun > 0) Game.GainLifeOnStunLocked(owner, hit.LifeGainedOnStun);
                if (m.Effects.EnemyGrantXRageOnStunValue is > 0 and var rage)
                    Game.RageOnMarkedStunLocked(owner, rage, now);
            }
            // Bleeding Mastery ("X% chance to Aggravate Bleeding on targets you Stun with Attack Hits"):
            // settle elapsed bleed damage before aggravating, and only aggravate bleeds that existed before this hit.
            if (hit.AggravateBleedChance > 0 && !m.Dead && m.Life > 0 && m.Bleeds.StackLimitAt(now) == 1 && m.Bleeds.Burning)
            {
                Game.SettleBleeding(m, now);
                if (m.Bleeds.HasActiveUpTo(hit.AggravateBleedsUpTo)
                    && RandomRolls.Chance(hit.AggravateBleedChance, 100, random))
                    m.Bleeds.Aggravate(hit.AggravateBleedsUpTo);
            }
            // "Melee Hits which Stun have X% chance to Fortify" (wiki Fortification): a stun from a melee hit that did not
            // already Fortify it rolls the chance once and grants the hit's damage-based stacks. A stun during a running
            // recovery counts too, before the recovery shortcut below.
            if (hit.Melee && !hit.Fortified && hit.FortificationDamage > 0 && hit.Owner is { } fortifier)
            {
                long revBefore = Game.FortificationOf(fortifier).Revision;
                Game.FortificationFromMeleeStun(fortifier, hit.FortificationDamage, Game.AilmentThresholdOf(m), m.Rarity, random);
                if (Game.FortificationOf(fortifier).Revision != revBefore)
                    Game.AfterFortificationGainLocked(fortifier);
            }
            seconds = Seconds(hit, m, now);
            int doubleChance = ActorScale.Saturate((long)hit.DoubleDurationChance + m.Effects.EnemyDoubleStunDurationPct);
            if (RandomRolls.Chance(doubleChance, 100, random)) seconds *= 2;
            if (hit.OnStunDuration is { } onStunDuration) onStunDuration(seconds);
            else if (hit.OwnerStunNotify && hit.Owner is { } stunOwner)
                Game.OwnerStunDurationLocked(stunOwner, m, hit.OwnerStunEffect, hit.OwnerStunAt, hit.OwnerStunTwoHanded, hit.OwnerStunCrucible);
        }
        // Lethal hits or monsters without TakeHit clips skip flinch recovery and 0x01d1 presentation.
        if (m.Life == 0 || m.Dead || m.HitAnimations is not { Count: > 0 }) return false;
        double nextUntil = now + seconds;
        // A new qualifying stun whose recovery extends beyond an active recovery refreshes/extends the flinch,
        // rather than silently dropping consecutive hit reactions while the monster is still recovering.
        if (nextUntil <= m.FlinchUntil) return false;
        // A walker on frames walks on until its client has the 0x1d1: the stop is placed in the frame that is written in
        // (Game.TakeHitPacket), which is a later one when the hit was committed ahead of its output (a projectile's).
        if (!m.Walk.OnFrames(now)) Game.InterruptMonsterWalk(m, now);
        m.LastTarget = null;   // after recovery the chase must acquire a fresh path, even to the same target cell
        Game.ReleaseInterruptedAction(m, now);
        m.ActionGeneration++;
        // The marker goes even when no area resolves below: an ownerless stun with no target has no area to cancel by.
        m.SwingGeneration = null;
        m.QueuedActionGeneration = null;
        // Minions/explosions pass no owner; the monster's target still names the area whose executor it used.
        if ((hit.Owner?.Area ?? hit.ActionArea ?? m.Target?.Area) is { } stunArea) Game.CancelMonsterAction(stunArea, m);
        m.FlinchUntil = nextUntil;
        StartStunImmunity(m);
        return true;
    }

    /// <summary>Starts the repeat-stun immunity of a stun just applied, counted from the end of its recovery.</summary>
    internal static void StartStunImmunity(SpawnedMonster m)
    {
        // An act boss's row states its own repeat immunity (2 s after the stun ends); a unique without one keeps the wiki's 4 s.
        double immunity = BossMods.StunImmunityMilliseconds(m.Variety) is int ms ? ms / 1000d
            : m.Rarity == MonsterRarity.Unique ? BossImmunitySeconds : 0;
        if (immunity > 0) m.StunImmuneUntil = m.FlinchUntil + immunity;
    }
}

public static partial class Game
{
    internal static void GainLifeOnStunLocked(Player player, int amount)
    {
        uint before = player.PlayerLife;
        if (before == 0 || before >= LifeCap(player) || LifeRecovery.NonLeechBlocked(PlayerStatValues(player).GetValueOrDefault))
            return;
        var leech = LeechOf(player);
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, amount, ref leech.LifeInstantCarry, minimum: 1);
        if (player.PlayerLife != before) player.Frames.Area?.Life.Changed(player);
    }

    /// <summary>The stun of the player's own hit that dealt <paramref name="damage"/>. A critical strike with cold damage
    /// taken cannot stun while the critical strike can inherently freeze. Call under the Monsters lock.</summary>
    public static StunHit OwnerStun(Player player, SpawnedMonster m, int damage, DamagePacket mitigated, bool melee, bool spell,
        bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own, uint? lifeBefore = null,
        int? localStunReduction = null, string? weaponClass = null) =>
        OwnerStun(player, -1, m, damage, mitigated, melee, spell, critical, playerStats, own, lifeBefore,
            localStunReduction, weaponClass);

    /// <summary>The damage a hit's stun is built from: what is left of it after the monster's Arctic Armour.</summary>
    static int StunDamage(Player player, SpawnedMonster m, int damage) =>
        MonsterArcticInt(damage, MonsterArcticArmourFactor(m, ProjectileWorldTime(player)));

    /// <summary>"Hits that Stun Enemies have Culling Strike": the stun is rolled here, ahead of the hit's damage, so the
    /// same hit can cull. A success makes the stun certain and lifts the cull threshold to 10%; a failure cancels it.
    /// A melee hit with <see cref="StunHit.StunningMeleeIgniteMorePct"/> is rolled here too, for its ignite
    /// (<see cref="StunningMeleeIgnite"/>). Returns the cull to apply. Call under the Monsters lock.</summary>
    public static Cull StunCullsLocked(ref StunHit stun, Cull cull, SpawnedMonster m, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? own, double now, Random random)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0);
        // Not every caller's cull carries "cannot kill", so the stats are read here as well.
        var kills = cull with
        {
            CannotKill = cull.CannotKill || Get(Stat.HitsCannotKillEnemies) != 0,
            OnlyKillsFrozen = cull.OnlyKillsFrozen || Get(Stat.HitsCanOnlyKillFrozenEnemies) > 0,
        };
        bool culls = Get(Stat.StunsHaveCullingStrike) > 0 && !kills.PreventsKill(m, now);
        if ((!culls && stun.StunningMeleeIgniteMorePct == 0) || stun.Damage <= 0 || stun.Failed || stun.Blocked)
            return cull;
        bool hasEnergyShield = (stun.HasEnergyShield ?? MonsterHasEnergyShieldForStunLocked(m, consumeDepleted: false, at: now))
            && m.Effects[Stat.KeystoneEldritchBattery] == 0;
        // A monster that cannot be stunned now is not stunned by this hit later either, so the pre-roll and the stun agree.
        if (!HitReaction.CanStun(m, now, stun.Blocked)
            || (!stun.PreRolledWon && random.NextDouble() * 100 >= HitReaction.EffectiveChance(stun, HitReaction.Threshold(m), hasEnergyShield)))
        {
            stun = stun with { Failed = true };
            return cull;
        }
        stun = stun with { PreRolledWon = true };
        return culls ? cull with { Threshold = Math.Max(cull.Threshold, 10) } : cull;
    }

    /// <summary>The hit's ignite, X% more when <paramref name="stun"/> is a melee hit's that already won its stun roll
    /// (<see cref="StunCullsLocked"/>): "Ignites from Stunning Melee Hits deal X% more Damage".</summary>
    internal static MonsterIgnites.Settings StunningMeleeIgnite(MonsterIgnites.Settings ignite, in StunHit stun) =>
        stun.PreRolledWon && stun.StunningMeleeIgniteMorePct != 0
            ? RepeatAilment(ignite, Math.Max(0, 1 + stun.StunningMeleeIgniteMorePct / 100d)) : ignite;

    internal sealed class SweepStun
    {
        public bool Melee, Spell, TinctureWeapon, Attack, CannotStun, AlwaysStun, AlwaysStunFullLife,
            CanFreezeOnCrit, AttackStunsChill;
        public int FireStunMorePct, BaseDuration, TinctureDuration, FullLifeDuration, CriticalDuration,
            WeaponDuration, WeaponThresholdReduction, TraumaStunPerStack, BaseThresholdReduction, TinctureThresholdReduction,
            LightningThresholdReduction, LocalStunReduction, DoubleDurationChance, LifeGainedOnStun,
            AggravateBleedChance, FinalDurationPct, StunningMeleeIgniteMore;
        public string? SkillEffect;
        public Func<uint, int> SkillLookup = null!;
    }

    internal static SweepStun CaptureSweepStun(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? own, int effect, bool melee, bool spell, string? weaponClass,
        Func<uint, int> ownLookup)
        => CaptureSweepStun(player, playerStats, own, effect, melee, spell, weaponClass, ownLookup, null);

    internal static SweepStun CaptureSweepStun(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? own, int effect, bool melee, bool spell, string? weaponClass,
        Func<uint, int> ownLookup, IReadOnlyDictionary<uint, int>? localSources)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0);
        bool tinctureWeapon = !spell && Get(Stat.TinctureApplied) != 0;
        int fullLifeDuration = Get(Stat.StunDurationPlusPctVsEnemiesThatAreOnFullLife);
        int criticalDuration = Get(Stat.StunDurationOnCriticalStrikePlusPct);
        int weaponDuration = 0, weaponThreshold = 0, finalDuration = 0;
        if (!spell)
        {
            weaponClass ??= WeaponFor(player).ItemClass;
            bool twoHandedMelee = IsTwoHandMeleeClass(weaponClass);
            if (melee && twoHandedMelee) weaponDuration += Get(Stat.TwoHandedMeleeStunDurationPlusPct);
            if (weaponClass == "Bow")
            {
                weaponDuration += Get(Stat.BowStunDurationPlusPct);
                weaponThreshold += Get(Stat.BowStunThresholdReductionPlusPct);
            }
            else
            {
                string? family = WeaponTypeDamage.FamilyOf(weaponClass);
                if (family == "mace") weaponThreshold += Get(Stat.WhileUsingMaceStunThresholdReductionPlusPct);
                else if (family == "staff") weaponDuration += Get(Stat.StaffStunDurationPlusPct);
            }
            if (twoHandedMelee || weaponClass == "Bow")
                finalDuration = Get(Stat.PassiveMasteryStunDurationPlusPctFinalWithTwoHandWeapon);
        }
        int lightningReduction = effect >= 0 && SkillsFor(player).HasType(effect, "Lightning")
            ? Get(Stat.LightningSkillStunThresholdPlusPct) : 0;
        bool attack = !spell && (effect < 0 || SkillsFor(player).IsAttack(effect));
        int aggravate = attack && Get(Stat.KeystoneCrimsonDance) == 0
            ? Math.Clamp(Get(Stat.AggravateBleedingOnAttackStunChancePct), 0, 100) : 0;
        return new SweepStun
        {
            Melee = melee,
            Spell = spell,
            TinctureWeapon = tinctureWeapon,
            Attack = attack,
            CannotStun = Get(Stat.CannotStun) > 0,
            AlwaysStun = Get(Stat.AlwaysStun) > 0,
            AlwaysStunFullLife = Get(Stat.AlwaysStunEnemiesThatAreOnFullLife) > 0
                || tinctureWeapon && Get(Stat.AlwaysStunEnemiesThatAreOnFullLifeWithTincturedWeapons) > 0,
            CanFreezeOnCrit = Get(Stat.CriticalStrikesDoNotAlwaysFreeze) == 0
                && !MonsterElementalAilments.CannotInflict("freeze", Get),
            AttackStunsChill = attack && Get(Stat.AttackDamageThatStunsAlsoChills) != 0,
            FireStunMorePct = Get(Stat.PassiveSkillHitsStunAsIfDealingMeleeFireDamagePlusPctFinal),
            BaseDuration = Get(Stat.BaseStunDurationPlusPct),
            TinctureDuration = Get(Stat.StunDurationPlusPctWithTincturedWeapons),
            FullLifeDuration = fullLifeDuration,
            CriticalDuration = criticalDuration,
            WeaponDuration = weaponDuration,
            WeaponThresholdReduction = weaponThreshold,
            TraumaStunPerStack = own?.GetValueOrDefault(Stat.SupportTraumaStunDurationPlusPctPerTrauma) ?? 0,
            BaseThresholdReduction = Get(Stat.BaseStunThresholdReductionPlusPct),
            TinctureThresholdReduction = Get(Stat.StunThresholdReductionPlusPctWithTincturedWeapons),
            LightningThresholdReduction = lightningReduction,
            LocalStunReduction = spell ? 0 : localSources is not null
                ? localSources.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct)
                : MainHandLocalSources(player)?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0,
            DoubleDurationChance = Get(Stat.ChanceToDoubleStunDurationPct),
            LifeGainedOnStun = Get(Stat.GainXLifeOnStun),
            AggravateBleedChance = aggravate,
            FinalDurationPct = finalDuration,
            StunningMeleeIgniteMore = Get(Stat.PassiveSkillIgnitesFromStunningMeleeHitsDealDamagePlusPctFinal),
            SkillEffect = effect >= 0 ? SkillsFor(player).EffectId(effect) : null,
            SkillLookup = ownLookup,
        };
    }

    static StunHit OwnerStunSweep(Player player, SpawnedMonster m, int damage, DamagePacket mitigated, bool critical,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own, SweepStun s,
        int? localStunReduction, DamagePacket? takenOverride)
    {
        var taken = takenOverride ?? MonsterTakenComponents(m, mitigated, s.Spell);
        double total = taken.MaxTotal;
        bool coldCritical = critical && taken[DamageType.Cold].Max > 0 && s.CanFreezeOnCrit
            && !m.Effects.CannotBeFrozenValue;
        double stunning = total <= 0 || coldCritical || s.CannotStun ? 0
            : HitReaction.StunningDamage(damage, taken[DamageType.Physical].Max / total, s.Melee,
                taken[DamageType.Fire].Max / total, s.FireStunMorePct);
        int local = s.Spell ? 0 : localStunReduction ?? s.LocalStunReduction;
        uint preLife = m.Life;
        bool fullLife = preLife > 0 && preLife == m.MaxLife;
        long duration = (long)s.BaseDuration + (s.TinctureWeapon ? s.TinctureDuration : 0)
            + (fullLife ? s.FullLifeDuration : 0) + (critical ? s.CriticalDuration : 0) + s.WeaponDuration;
        if (s.TraumaStunPerStack != 0)
        {
            int traumaStacks = CurrentTraumaCount(player, ProjectileWorldTime(player));
            if (traumaStacks > 0) duration += (long)s.TraumaStunPerStack * traumaStacks;
        }
        long thresholdReduction = (long)s.BaseThresholdReduction + local
            + (s.TinctureWeapon ? s.TinctureThresholdReduction : 0) + s.WeaponThresholdReduction
            + s.LightningThresholdReduction;
        bool guaranteed = stunning > 0 && (s.AlwaysStun || fullLife && s.AlwaysStunFullLife);
        Action<double>? chillOnStun = s.AttackStunsChill && stunning > 0
            ? MakeChillOnStun(player, m, taken.Scale(damage / total), critical, playerStats, own) : null;
        bool hasEnergyShield = MonsterEnergyShieldOf(m).Current > 0;
        return new(stunning, ActorScale.Saturate(thresholdReduction), ActorScale.Saturate(duration), s.Melee, player,
            Guaranteed: guaranteed, Skill: own)
        {
            SkillLookup = s.SkillLookup,
            DoubleDurationChance = s.DoubleDurationChance,
            SkillEffect = s.SkillEffect,
            FinalDurationPct = s.FinalDurationPct,
            OnStunAt = chillOnStun,
            LifeGainedOnStun = s.LifeGainedOnStun,
            AggravateBleedChance = s.AggravateBleedChance,
            AggravateBleedsUpTo = s.AggravateBleedChance > 0 ? m.Bleeds.LatestAppliedId : null,
            HasEnergyShield = hasEnergyShield,
            StunningMeleeIgniteMorePct = s.Melee && stunning > 0 ? s.StunningMeleeIgniteMore : 0,
        };
    }

    static StunHit OwnerStun(Player player, int effect, SpawnedMonster m, int damage, DamagePacket mitigated, bool melee,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own,
        uint? lifeBefore = null, int? localStunReduction = null, string? weaponClass = null,
        Func<uint, int>? ownLookup = null, DamagePacket? takenOverride = null, bool secondary = false)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0);
        var taken = takenOverride ?? MonsterTakenComponents(m, mitigated, spell);
        double total = taken.MaxTotal;
        bool coldCritical = critical && taken[DamageType.Cold].Max > 0
            && Get(Stat.CriticalStrikesDoNotAlwaysFreeze) == 0 && !MonsterElementalAilments.CannotInflict("freeze", Get)
            && !m.Effects.CannotBeFrozenValue;
        double stunning = total <= 0 || coldCritical || Get(Stat.CannotStun) > 0 ? 0
            : HitReaction.StunningDamage(damage, taken[DamageType.Physical].Max / total, melee,
                taken[DamageType.Fire].Max / total, Get(Stat.PassiveSkillHitsStunAsIfDealingMeleeFireDamagePlusPctFinal));
        int local = spell || secondary ? 0 : localStunReduction ?? MainHandLocalSources(player)?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0;
        // Sample before the caller applies this hit: a damaging hit can leave its previously full-life target injured.
        uint preLife = lifeBefore ?? m.Life;
        bool fullLife = preLife > 0 && preLife == m.MaxLife;
        bool tinctureWeapon = !spell && !secondary && Get(Stat.TinctureApplied) != 0;
        long duration = (long)Get(Stat.BaseStunDurationPlusPct)
            + (tinctureWeapon ? Get(Stat.StunDurationPlusPctWithTincturedWeapons) : 0)
            + (fullLife ? Get(Stat.StunDurationPlusPctVsEnemiesThatAreOnFullLife) : 0)
            + (critical ? Get(Stat.StunDurationOnCriticalStrikePlusPct) : 0);
        if (own?.GetValueOrDefault(Stat.SupportTraumaStunDurationPlusPctPerTrauma) is int traumaStun and not 0)
        {
            int traumaStacks = CurrentTraumaCount(player, ProjectileWorldTime(player));
            if (traumaStacks > 0) duration += (long)traumaStun * traumaStacks;
        }
        long thresholdReduction = (long)Get(Stat.BaseStunThresholdReductionPlusPct) + local
            + (tinctureWeapon ? Get(Stat.StunThresholdReductionPlusPctWithTincturedWeapons) : 0);
        int lightningReduction = Get(Stat.LightningSkillStunThresholdPlusPct);
        if (effect >= 0 && lightningReduction != 0 && SkillsFor(player).HasType(effect, "Lightning"))
            thresholdReduction += lightningReduction;
        int finalDuration = 0;
        if (!spell && !secondary)
        {
            weaponClass ??= WeaponFor(player).ItemClass;
            bool twoHandedMelee = IsTwoHandMeleeClass(weaponClass);
            if (melee && twoHandedMelee) duration += Get(Stat.TwoHandedMeleeStunDurationPlusPct);
            if (weaponClass == "Bow")
            {
                duration += Get(Stat.BowStunDurationPlusPct);
                thresholdReduction += Get(Stat.BowStunThresholdReductionPlusPct);
            }
            else
            {
                string? family = WeaponTypeDamage.FamilyOf(weaponClass);
                if (family == "mace") thresholdReduction += Get(Stat.WhileUsingMaceStunThresholdReductionPlusPct);
                else if (family == "staff") duration += Get(Stat.StaffStunDurationPlusPct);
            }
            if (twoHandedMelee || weaponClass == "Bow")
                finalDuration = Get(Stat.PassiveMasteryStunDurationPlusPctFinalWithTwoHandWeapon);
        }
        bool guaranteed = stunning > 0 && (Get(Stat.AlwaysStun) > 0
            || fullLife && (Get(Stat.AlwaysStunEnemiesThatAreOnFullLife) > 0
                || tinctureWeapon && Get(Stat.AlwaysStunEnemiesThatAreOnFullLifeWithTincturedWeapons) > 0));
        bool attack = !spell && !secondary && (effect < 0 || SkillsFor(player).IsAttack(effect));
        int aggravateBleedChance = attack && Get(Stat.KeystoneCrimsonDance) == 0
            ? Math.Clamp(Get(Stat.AggravateBleedingOnAttackStunChancePct), 0, 100) : 0;
        Action<double>? chillOnStun = null;
        if (attack && stunning > 0 && Get(Stat.AttackDamageThatStunsAlsoChills) != 0)
            chillOnStun = MakeChillOnStun(player, m, taken.Scale(damage / total), critical, playerStats, own);
        // When lifeBefore is null, OwnerStun runs pre-hit so Current ES is exact; when non-null, damage already ran.
        bool hasEnergyShield = lifeBefore is null
            ? MonsterEnergyShieldOf(m).Current > 0
            : MonsterHasEnergyShieldForStunLocked(m, consumeDepleted: false);
        return new(stunning, ActorScale.Saturate(thresholdReduction), ActorScale.Saturate(duration), melee, player,
            Guaranteed: guaranteed, Skill: own)
        {
            SkillLookup = ownLookup,
            DoubleDurationChance = Get(Stat.ChanceToDoubleStunDurationPct),
            SkillEffect = effect >= 0 ? SkillsFor(player).EffectId(effect) : null,
            FinalDurationPct = finalDuration,
            OnStunAt = chillOnStun,
            LifeGainedOnStun = Get(Stat.GainXLifeOnStun),
            AggravateBleedChance = aggravateBleedChance,
            AggravateBleedsUpTo = aggravateBleedChance > 0 ? m.Bleeds.LatestAppliedId : null,
            HasEnergyShield = hasEnergyShield,
            StunningMeleeIgniteMorePct = melee && stunning > 0
                ? Get(Stat.PassiveSkillIgnitesFromStunningMeleeHitsDealDamagePlusPctFinal) : 0,
        };
    }

    static Action<double> MakeChillOnStun(Player player, SpawnedMonster m, DamagePacket attackDamage, bool critical,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own)
    {
        int Player(uint stat) => playerStats.GetValueOrDefault(stat);
        int Skill(uint stat) => own?.GetValueOrDefault(stat) ?? 0;
        int Attacker(uint stat) => Player(stat) + PanelStats.Of(stat, Skill);
        double area = AilmentArea(Player, Skill, spell: false);
        return now =>
        {
            if (!m.Dead && m.Life > 0 && !m.Invulnerable)
                InflictedLocked(player, m, m.Ailments.ChillFromHit(attackDamage, critical, AilmentThresholdOf(m),
                    now, Attacker, stat => m.Effects[stat], area, Player(Stat.KeystoneColdPurist) != 0
                        || Attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0,
                    includeAllDamage: true, source: player.Id));
        };
    }

    sealed class PreHitEnergyShieldState
    {
        public bool DepletedByLastHit;
        public double DepletedAt;
    }

    static readonly RuleTable<SpawnedMonster, PreHitEnergyShieldState> MonsterPreHitEsStates = new();
    static volatile bool AnyPreHitEsState;

    internal static void RecordMonsterPreHitEsLocked(SpawnedMonster m, uint shieldBefore, double now = double.NaN)
    {
        if (shieldBefore > 0 && MonsterEnergyShieldOf(m).Current == 0)
        {
            AnyPreHitEsState = true;
            var state = MonsterPreHitEsStates.GetValue(m, static _ => new());
            state.DepletedByLastHit = true;
            state.DepletedAt = now;
        }
        else if (AnyPreHitEsState && MonsterPreHitEsStates.TryGetValue(m, out var state))
            state.DepletedByLastHit = false;
    }

    internal static bool MonsterHasEnergyShieldForStunLocked(SpawnedMonster m, bool consumeDepleted, double? at = null)
    {
        if (MonsterEnergyShieldOf(m).Current > 0)
        {
            if (consumeDepleted && MonsterPreHitEsStates.TryGetValue(m, out var existing))
                existing.DepletedByLastHit = false;
            return true;
        }
        if (!AnyPreHitEsState || !MonsterPreHitEsStates.TryGetValue(m, out var state) || !state.DepletedByLastHit) return false;
        bool fresh = at is null || double.IsNaN(state.DepletedAt) || Math.Abs(at.Value - state.DepletedAt) <= 0.05;
        if (consumeDepleted || !fresh) state.DepletedByLastHit = false;
        return fresh;
    }

    /// <summary>Rolls monster stun or block recovery for an <c>S→C 0x01af ActionHit</c> that drives the client's
    /// native directional TakeHit (<c>0x141e9cda0</c>, <see cref="InstanceProtocol.ActionHitStun"/>) or Block
    /// (<c>0x141e9ced0</c>, <see cref="InstanceProtocol.ActionHitBlocked"/> | <see cref="InstanceProtocol.ActionHitStun"/>)
    /// reaction via <c>u34</c> (ms), without emitting a duplicate <c>0x01d1</c> TakeHit.</summary>
    internal static ushort RollActionHitRecoveryLocked(Player player, uint id, SpawnedMonster m, StunHit stun,
        double now, Random random, bool log = false, bool triggerStunEvents = true)
    {
        if (stun.Damage <= 0 || stun.Failed) { return 0; }
        if (m.Life == 0 || m.Dead || m.HitAnimations is not { Count: > 0 })
        {
            // Still run TryFlinch so lethal hits / clip-less monsters grant on-stun charges, Fortify, life on stun, etc.
            if (CurrentGameWork && !player.Closed && !player.LeavingArea && !player.RageRetired
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m))
                HitReaction.TryFlinch(m, stun, now, random, triggerStunEvents);
            return 0;
        }
        if (!MonsterPresent(player, id, m)) { return 0; }
        if (!HitReaction.TryFlinch(m, stun, now, random, triggerStunEvents)) { return 0; }
        float seconds = (float)Math.Max(0, m.FlinchUntil - now);
        if (m.Walk.OnFrames(now)) InterruptMonsterWalk(m, now);
        if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame)
            m.FlinchUntil = LockstepRecoveryEnds(frame, seconds);
        ushort ms = (ushort)Math.Clamp((int)Math.Round(seconds * 1000f, MidpointRounding.AwayFromZero), 1, ushort.MaxValue);
        if (log && GameServer.Core.Diagnostics.ServerTrace.Hits)
            Console.WriteLine($"[gateway] {player.Connection.Remote} => 0x01af monster 0x{id:x} {(stun.Blocked ? "block" : "stun")} recovery {ms} ms, " +
                $"action {m.ActionGeneration}, recovery until {m.FlinchUntil:0.000}");
        return ms;
    }

    internal static bool TryBlockedMonsterFlinchLocked(Player player, uint id, SpawnedMonster monster, StunHit stun,
        double now, Random random)
    {
        if (stun.Damage <= 0 || !HitReaction.TryFlinch(monster, stun with { Blocked = true }, now, random)) return false;
        player.Minions.OutputQueue.Add(new([], $"0x01d1 monster 0x{id:x} block recovery", id, monster,
            PlayerMinions.OutputKind.Flinch, monster.FlinchUntil, monster.ActionGeneration));
        return true;
    }
}
