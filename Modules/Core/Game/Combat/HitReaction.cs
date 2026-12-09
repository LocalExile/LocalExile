using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>A hit's stun inputs: its stunning damage (<see cref="HitReaction.StunningDamage"/>), the attacker's stun
/// threshold reduction and stun duration increases, whether it is melee (the duration), the player whose "when you
/// stun" gains it feeds, the melee hit's raw fortification damage plus whether that same hit already fortified, and
/// whether a qualifying hit guarantees a stun, and the stunning skill's own stats (its "on stun" charge gains).
/// Minions, explosions and /kill pass their plain damage and no owner.</summary>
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
    public bool Blocked { get; init; }
    public bool MonsterAttacker { get; init; }
    public bool? HasEnergyShield { get; init; }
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
    public static double StunningDamage(double damage, double physicalShare, bool melee)
    {
        double inherent = melee ? 1.25 : 1;
        return damage * (physicalShare * inherent + (1 - physicalShare) * (inherent - .25)) * (melee ? 1 : .75);
    }

    public static double Chance(StunHit hit, double maxLife)
    {
        if (hit.Damage <= 0) return 0;
        if (hit.Guaranteed) return 100;
        double reduction = hit.ThresholdReductionPct;
        if (reduction > 75) reduction = 75 + 25 * (reduction - 75) / (reduction - 50);
        double chance = 200 * hit.Damage / (maxLife * (1 - reduction / 100));
        return chance <= 20 ? 0 : Math.Min(100, chance);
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
    internal static double Seconds(StunHit hit, SpawnedMonster m, double now) => (hit.BaseSeconds > 0 ? hit.BaseSeconds : BaseSeconds)
        * Math.Max(0, 1 + (hit.DurationPct + (long)Game.IntimidateStunDuration(m, now)) / 100.0)
        * Math.Max(0, 1 + hit.FinalDurationPct / 100.0)
        * (hit.Melee ? (hit.MonsterAttacker ? 1.2 : 1.5) : 1) / Math.Max(.01, 1 + m.Mods.Effects[Stat.BaseStunRecoveryPlusPct] / 100.0);

    internal static double BlockRecoverySeconds(SpawnedMonster m)
    {
        int total = m.Effects[Stat.VirtualBlockRecoveryPlusPct];
        if (total == 0)
        {
            int stun = m.Effects[Stat.StunRecoveryPlusPct];
            total = ActorScale.Saturate((long)m.Effects[Stat.BlockRecoveryPlusPct]
                + (stun != 0 ? stun : m.Effects[Stat.BaseStunRecoveryPlusPct]));
        }
        return BaseSeconds / Math.Max(.01, 1 + total / 100.0);
    }

    /// <summary>Rolls the stun; true when a new recovery started (<c>FlinchUntil</c>), to present. Call in the area's frame.</summary>
    public static bool TryFlinch(SpawnedMonster m, StunHit hit, double now, Random random)
    {
        if (m.Invulnerable || m.CannotBeStunned || m.Effects.CannotBeStunned || now < m.StunImmuneUntil) return false;
        if (hit.Blocked && m.Effects[Stat.CannotBeStunnedByBlockedHits] != 0) return false;
        // cannot_be_stunned_while_stunned (the Atlas Memory Incarnations): no stun lands, or extends one, during recovery.
        if (now < m.FlinchUntil && BossMods.NoStunWhileStunned(m.Variety)) return false;
        if (m.StunImmuneSwing == m.ActionGeneration && m.SwingGeneration == m.ActionGeneration
            && now >= m.SwingOrderedAt && now < m.BusyUntil) return false;
        uint baseMaxLife = m.MaxLifeWithoutParty ?? m.MaxLife;
        double threshold = baseMaxLife * Math.Max(.01, 1 + m.Effects[Stat.StunThresholdPlusPct] / 100d);
        bool hasEnergyShield = (hit.HasEnergyShield ?? Game.MonsterHasEnergyShieldForStunLocked(m, consumeDepleted: true))
            && m.Effects[Stat.KeystoneEldritchBattery] == 0;
        double chance = EffectiveChance(hit, threshold, hasEnergyShield);
        if (chance <= 0 || random.NextDouble() * 100 >= chance) return false;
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
                Func<uint, int>? own = hit.Skill is { } skill ? key => skill.GetValueOrDefault(key) : null;
                Game.RaiseCombatEvent(owner, new ChargeEvent.Stun(hit.Melee, own) { Monster = m, SkillEffect = hit.SkillEffect });
                if (hit.LifeGainedOnStun > 0) Game.GainLifeOnStunLocked(owner, hit.LifeGainedOnStun);
                if (m.Effects[Stat.EnemyGrantXRageOnStun] is > 0 and var rage)
                    Game.RageOnMarkedStunLocked(owner, rage, now);
            }
            // Bleeding Mastery ("X% chance to Aggravate Bleeding on targets you Stun with Attack Hits"):
            // settle elapsed bleed damage before aggravating, and only aggravate bleeds that existed before this hit.
            if (hit.AggravateBleedChance > 0 && !m.Dead && m.Life > 0 && m.Bleeds.Stacks == 1 && m.Bleeds.Burning)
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
                Game.FortificationFromMeleeStun(fortifier, hit.FortificationDamage, baseMaxLife, m.Rarity, random);
                if (Game.FortificationOf(fortifier).Revision != revBefore)
                    Game.AfterFortificationGainLocked(fortifier);
            }
            seconds = Seconds(hit, m, now);
            int doubleChance = ActorScale.Saturate((long)hit.DoubleDurationChance + m.Effects[Stat.EnemyChanceToDoubleStunDurationPctVsSelf]);
            if (RandomRolls.Chance(doubleChance, 100, random)) seconds *= 2;
            hit.OnStunDuration?.Invoke(seconds);
        }
        // Lethal hits or monsters without TakeHit clips skip flinch recovery and 0x01d1 presentation.
        if (m.Life == 0 || m.Dead || m.HitAnimations is not { Count: > 0 }) return false;
        double nextUntil = now + seconds;
        // A new qualifying stun whose recovery extends beyond an active recovery refreshes/extends the flinch,
        // rather than silently dropping consecutive hit reactions while the monster is still recovering.
        if (nextUntil <= m.FlinchUntil) return false;
        // A walker on frames walks on until its client has the 0x1d1: the stop is placed in the frame that is written in
        // (Game.TakeHitPacket), which is a later one when the hit was committed ahead of its output (a projectile's).
        if (!m.Walk.OnFrames(now)) m.Walk.Cancel(now);
        m.LastTarget = null;   // after recovery the chase must acquire a fresh path, even to the same target cell
        if (m.SwingGeneration == m.ActionGeneration && !m.StageRunning) m.BusyUntil = now;
        m.ActionGeneration++;
        // The marker goes even when no area resolves below: an ownerless stun with no target has no area to cancel by.
        m.SwingGeneration = null;
        // Minions/explosions pass no owner; the monster's target still names the area whose executor it used.
        if ((hit.Owner?.Area ?? m.Target?.Area) is { } stunArea) Game.CancelMonsterAction(stunArea, m);
        m.FlinchUntil = nextUntil;
        // An act boss's row states its own repeat immunity (2 s after the stun ends); a unique without one keeps the wiki's 4 s.
        double immunity = BossMods.StunImmunityMilliseconds(m.Variety) is int ms ? ms / 1000d
            : m.Rarity == MonsterRarity.Unique ? BossImmunitySeconds : 0;
        if (immunity > 0) m.StunImmuneUntil = m.FlinchUntil + immunity;
        return true;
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

    static StunHit OwnerStun(Player player, int effect, SpawnedMonster m, int damage, DamagePacket mitigated, bool melee,
        bool spell, bool critical, IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? own,
        uint? lifeBefore = null, int? localStunReduction = null, string? weaponClass = null)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0);
        var taken = MonsterTakenComponents(m, mitigated, spell);
        double total = taken.MaxTotal;
        bool coldCritical = critical && taken[DamageType.Cold].Max > 0
            && Get(Stat.CriticalStrikesDoNotAlwaysFreeze) == 0 && !MonsterElementalAilments.CannotInflict("freeze", Get)
            && m.Effects[Stat.CannotBeFrozen] == 0 && m.Effects[Stat.BaseCannotBeFrozen] == 0;
        double stunning = total <= 0 || coldCritical || Get(Stat.CannotStun) > 0 ? 0
            : HitReaction.StunningDamage(damage, taken[DamageType.Physical].Max / total, melee);
        int local = spell ? 0 : localStunReduction ?? MainHandLocalSources(player)?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0;
        // Sample before the caller applies this hit: a damaging hit can leave its previously full-life target injured.
        uint preLife = lifeBefore ?? m.Life;
        bool fullLife = preLife > 0 && preLife == m.MaxLife;
        bool tinctureWeapon = !spell && Get(Stat.TinctureApplied) != 0;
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
        if (!spell)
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
        bool attack = !spell && (effect < 0 || SkillsFor(player).IsAttack(effect));
        int aggravateBleedChance = attack && Get(Stat.KeystoneCrimsonDance) == 0
            ? Math.Clamp(Get(Stat.AggravateBleedingOnAttackStunChancePct), 0, 100) : 0;
        Action<double>? chillOnStun = null;
        if (attack && stunning > 0 && Get(Stat.AttackDamageThatStunsAlsoChills) != 0)
        {
            var attackDamage = taken.Scale(damage / total);
            int Player(uint stat) => playerStats.GetValueOrDefault(stat);
            int Skill(uint stat) => own?.GetValueOrDefault(stat) ?? 0;
            int Attacker(uint stat) => Player(stat) + PanelStats.Of(stat, Skill);
            double area = AilmentArea(Player, Skill, spell: false);
            chillOnStun = now =>
            {
                if (!m.Dead && m.Life > 0 && !m.Invulnerable)
                    InflictedLocked(player, m, m.Ailments.ChillFromHit(attackDamage, critical, AilmentThresholdOf(m),
                        now, Attacker, stat => m.Effects[stat], area, Player(Stat.KeystoneColdPurist) != 0
                            || Attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0,
                        includeAllDamage: true, source: player.Id));
            };
        }
        // When lifeBefore is null, OwnerStun runs pre-hit so Current ES is exact; when non-null, damage already ran.
        bool hasEnergyShield = lifeBefore is null
            ? MonsterEnergyShieldOf(m).Current > 0
            : MonsterHasEnergyShieldForStunLocked(m, consumeDepleted: false);
        return new(stunning, ActorScale.Saturate(thresholdReduction), ActorScale.Saturate(duration), melee, player,
            Guaranteed: guaranteed, Skill: own)
        {
            DoubleDurationChance = Get(Stat.ChanceToDoubleStunDurationPct),
            SkillEffect = effect >= 0 ? SkillsFor(player).EffectId(effect) : null,
            FinalDurationPct = finalDuration,
            OnStunAt = chillOnStun,
            LifeGainedOnStun = Get(Stat.GainXLifeOnStun),
            AggravateBleedChance = aggravateBleedChance,
            AggravateBleedsUpTo = aggravateBleedChance > 0 ? m.Bleeds.LatestAppliedId : null,
            HasEnergyShield = hasEnergyShield,
        };
    }

    sealed class PreHitEnergyShieldState
    {
        public bool DepletedByLastHit;
    }

    static readonly RuleTable<SpawnedMonster, PreHitEnergyShieldState> MonsterPreHitEsStates = new();

    internal static void RecordMonsterPreHitEsLocked(SpawnedMonster m, uint shieldBefore)
    {
        if (shieldBefore > 0 && MonsterEnergyShieldOf(m).Current == 0)
            MonsterPreHitEsStates.GetValue(m, static _ => new()).DepletedByLastHit = true;
        else if (MonsterPreHitEsStates.TryGetValue(m, out var state))
            state.DepletedByLastHit = false;
    }

    internal static bool MonsterHasEnergyShieldForStunLocked(SpawnedMonster m, bool consumeDepleted)
    {
        if (MonsterEnergyShieldOf(m).Current > 0) return true;
        if (!MonsterPreHitEsStates.TryGetValue(m, out var state) || !state.DepletedByLastHit) return false;
        if (consumeDepleted) state.DepletedByLastHit = false;
        return true;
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
