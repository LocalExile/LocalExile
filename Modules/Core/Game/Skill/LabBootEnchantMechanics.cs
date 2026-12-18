using GameServer.Core.World;

/// <summary>
/// Conditional Labyrinth Boot Enchants (17 stats across 6 recent-event windows) and the Labyrinth Belt Taunt Enchant
/// (<c>belt_enchant_enemies_you_taunt_have_area_damage_+%_final</c>).
/// Evaluated inside <c>PlayerStatStep.Sources</c> before <c>PanelDefaults</c> and <c>player.RecentEvents.NextExpiry(now)</c>,
/// so all 4-second windows re-evaluate automatically on event arrival and expiry with zero per-frame allocations.
/// </summary>
public static class LabBootEnchantMechanics
{
    public const string TakenCritRecently = "taken_critical_strike";

    public static bool HasTakenCriticalStrikeRecently(Player player, double now) =>
        player.RecentEvents.Happened(TakenCritRecently, now);

    /// <summary>Conditional on-kill attack speed from boots, folded into <c>MainHandAttackSpeedPlusPct</c> in the Rage
    /// step (matching <c>CorpsePactSpeed</c>) so both main-hand and off-hand speeds reflect it without pool rebuilds.</summary>
    public static int AttackSpeedOnKill(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int speedOnKill = stats.GetValueOrDefault(Stat.EnchantmentBootsAttackAndCastSpeedPlusPctFor4SecondsOnKill);
        return speedOnKill != 0 && player.RecentEvents.Happened(StatConditions.KilledEnemy, now) ? speedOnKill : 0;
    }

    public static void Apply(Player player, StatMap stats, double now)
    {
        // 1. Killed Recently (4s) & 2. Haven't Killed Recently (4s)
        int speedOnKill = stats.GetValueOrDefault(Stat.EnchantmentBootsAttackAndCastSpeedPlusPctFor4SecondsOnKill);
        int lifeLeechOnKill = stats.GetValueOrDefault(Stat.EnchantmentBootsLifeLeechOnKillPermyriad);
        int fireMinOnKill = stats.GetValueOrDefault(Stat.EnchantmentBootsMinimumAddedFireDamageOnKill4s);
        int fireMaxOnKill = stats.GetValueOrDefault(Stat.EnchantmentBootsMaximumAddedFireDamageOnKill4s);
        int stunAvoidOnKill = stats.GetValueOrDefault(Stat.EnchantmentBootsStunAvoidPctOnKill);
        int elePenNoKill = stats.GetValueOrDefault(Stat.EnchantmentBootsDamagePenetratesElementalResistancePctWhileYouHaventKilledFor4Seconds);
        int lightMinNoKill = stats.GetValueOrDefault(Stat.EnchantmentBootsMinimumAddedLightningDamageWhenYouHaventKilledFor4Seconds);
        int lightMaxNoKill = stats.GetValueOrDefault(Stat.EnchantmentBootsMaximumAddedLightningDamageWhenYouHaventKilledFor4Seconds);

        if ((speedOnKill | lifeLeechOnKill | fireMinOnKill | fireMaxOnKill | stunAvoidOnKill
            | elePenNoKill | lightMinNoKill | lightMaxNoKill) != 0)
        {
            if (player.RecentEvents.Happened(StatConditions.KilledEnemy, now))
            {
                if (speedOnKill != 0)
                {
                    AddTo(stats, Stat.AttackSpeedPlusPct, speedOnKill);
                    AddTo(stats, Stat.CastSpeedPlusPct, speedOnKill);
                }
                if (lifeLeechOnKill != 0) AddTo(stats, Stat.LifeLeechFromAnyDamagePermyriad, lifeLeechOnKill);
                if (fireMinOnKill != 0) AddTo(stats, Stat.GlobalMinimumAddedFireDamage, fireMinOnKill);
                if (fireMaxOnKill != 0) AddTo(stats, Stat.GlobalMaximumAddedFireDamage, fireMaxOnKill);
                if (stunAvoidOnKill != 0) AddTo(stats, Stat.BaseAvoidStunPct, stunAvoidOnKill);
            }
            else
            {
                if (elePenNoKill != 0) AddTo(stats, Stat.BasePenetrateElementalResistancesPct, elePenNoKill);
                if (lightMinNoKill != 0) AddTo(stats, Stat.GlobalMinimumAddedLightningDamage, lightMinNoKill);
                if (lightMaxNoKill != 0) AddTo(stats, Stat.GlobalMaximumAddedLightningDamage, lightMaxNoKill);
            }
        }

        // 3. Been Hit Recently (4s) & 4. Haven't Been Hit Recently (4s)
        int coldMinWhenHit = stats.GetValueOrDefault(Stat.EnchantmentBootsAddedColdDamageWhenHitMinimum);
        int coldMaxWhenHit = stats.GetValueOrDefault(Stat.EnchantmentBootsAddedColdDamageWhenHitMaximum);
        int lifeRegenWhenHit = stats.GetValueOrDefault(Stat.EnchantmentBootsLifeRegenPerMinutePctFor4SecondsWhenHit);
        int manaCostWhenHit = stats.GetValueOrDefault(Stat.EnchantmentBootsManaCostsWhenHitPlusPct);
        long moveSpeedNotHit = (long)stats.GetValueOrDefault(Stat.EnchantmentBootsMovementSpeedPlusPctWhenNotHitFor4Seconds)
            + stats.GetValueOrDefault(Stat.MovementVelocityWhileNotHitPlusPct);

        if ((coldMinWhenHit | coldMaxWhenHit | lifeRegenWhenHit | manaCostWhenHit) != 0 || moveSpeedNotHit != 0)
        {
            if (player.RecentEvents.Happened(StatConditions.BeenHit, now))
            {
                if (coldMinWhenHit != 0) AddTo(stats, Stat.GlobalMinimumAddedColdDamage, coldMinWhenHit);
                if (coldMaxWhenHit != 0) AddTo(stats, Stat.GlobalMaximumAddedColdDamage, coldMaxWhenHit);
                if (lifeRegenWhenHit != 0) AddTo(stats, Stat.LifeRegenerationRatePerMinutePct, lifeRegenWhenHit);
                if (manaCostWhenHit != 0) AddTo(stats, Stat.ManaCostPlusPct, manaCostWhenHit);
            }
            else if (moveSpeedNotHit != 0)
            {
                AddTo(stats, Stat.BaseMovementVelocityPlusPct, moveSpeedNotHit);
            }
        }

        // 5. Taken a Critical Strike Recently (4s)
        int chaosMinWhenCrit = stats.GetValueOrDefault(Stat.EnchantmentBootsMinimumAddedChaosDamageFor4SecondsWhenCrit4s);
        int chaosMaxWhenCrit = stats.GetValueOrDefault(Stat.EnchantmentBootsMaximumAddedChaosDamageFor4SecondsWhenCrit4s);
        int critReductionWhenCrit = stats.GetValueOrDefault(Stat.ExtraDamageTakenFromCritMinusPctIfTakenCriticalStrikeRecently);

        if ((chaosMinWhenCrit | chaosMaxWhenCrit | critReductionWhenCrit) != 0
            && HasTakenCriticalStrikeRecently(player, now))
        {
            if (chaosMinWhenCrit != 0) AddTo(stats, Stat.GlobalMinimumAddedChaosDamage, chaosMinWhenCrit);
            if (chaosMaxWhenCrit != 0) AddTo(stats, Stat.GlobalMaximumAddedChaosDamage, chaosMaxWhenCrit);
            if (critReductionWhenCrit != 0) AddTo(stats, Stat.BaseSelfCriticalStrikeMultiplierMinusPct, critReductionWhenCrit);
        }

        // 6. Haven't Crit Recently (4s)
        int ailmentChanceNoCrit = stats.GetValueOrDefault(Stat.EnchantmentBootsStatusAilmentChancePlusPctWhenHaventCritFor4Seconds);
        if (ailmentChanceNoCrit != 0 && !player.RecentEvents.Happened(StatConditions.Crit, now))
        {
            AddTo(stats, Stat.BaseChanceToFreezePct, ailmentChanceNoCrit);
            AddTo(stats, Stat.BaseChanceToShockPct, ailmentChanceNoCrit);
            AddTo(stats, Stat.BaseChanceToIgnitePct, ailmentChanceNoCrit);
        }
    }

    public static bool IsAreaMonsterAttack(MonsterAttack attack) =>
        attack.AreaRadius > 0 || attack.Projectile is { AreaRadius: > 0 } || attack.Projectile is { Lobbed: true };

    public static double TauntedEnemyAreaDamageFactor(int percent) =>
        percent == 0 ? 1.0 : Math.Max(0, 1.0 + percent / 100.0);

    public static double TauntedEnemyAreaDamageFactor(Player victim, SpawnedMonster attacker, MonsterAttack attack,
        double now, IReadOnlyDictionary<uint, int> victimStats)
    {
        if (!IsAreaMonsterAttack(attack) || attacker.TauntedUntil <= now || attacker.TauntingPlayerId is not uint source)
            return 1.0;

        int pct;
        if (source == victim.Id)
        {
            if (victim.PlayerLife <= 0 || victim.Closed || victim.LeavingArea) return 1.0;
            pct = victimStats.GetValueOrDefault(Stat.BeltEnchantEnemiesYouTauntHaveAreaDamagePlusPctFinal);
        }
        else
        {
            var taunter = victim.Instance?.Player(source);
            if (taunter is not { PlayerLife: > 0, Closed: false, LeavingArea: false }
                || !ReferenceEquals(taunter.Area, victim.Area))
                return 1.0;
            pct = Game.PlayerStatValues(taunter).GetValueOrDefault(Stat.BeltEnchantEnemiesYouTauntHaveAreaDamagePlusPctFinal);
        }
        return TauntedEnemyAreaDamageFactor(pct);
    }

    static void AddTo(StatMap stats, uint key, long value) =>
        stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + value);
}
