using GameServer.Core.World;
using GameServer.Modding;

public static partial class Game
{
    static double TypedGroundDegenSeconds(DamageTakenWindow guard, DamageTakenWindow lethe, double from, double until) =>
        guard.Seconds(from, until) + (lethe.Multiplier - 1)
            * guard.Seconds(Math.Max(from, lethe.Start), Math.Min(until, lethe.End));

    internal static int ApplyGroundDegenOverTime(Player player, double recoveryFrom, double now, double seconds,
        double trapTakenFactor, DamageTakenWindow elementalWindow, bool healsElemental, Func<uint, int> incomingStat,
        ref double trapCarry, ref double physicalTrapCarry, ref double legacyChaosCarry,
        out double elementalGroundDamage, out double chaosGroundDamage, IReadOnlyDictionary<uint, int>? stats) =>
        AdvanceTypedGroundDamage(player, recoveryFrom, now, seconds, trapTakenFactor, elementalWindow, healsElemental,
            incomingStat, ref trapCarry, ref physicalTrapCarry, ref legacyChaosCarry, out elementalGroundDamage,
            out chaosGroundDamage, stats);

    static int AdvanceTypedGroundDamage(Player player, double recoveryFrom, double now, double seconds,
        double trapTakenFactor, DamageTakenWindow elementalWindow, bool healsElemental, Func<uint, int> incomingStat,
        ref double trapCarry, ref double physicalTrapCarry, ref double legacyChaosCarry,
        out double elementalGroundDamage, out double chaosGroundDamage,
        IReadOnlyDictionary<uint, int>? stats = null, DamageTakenWindow lethe = default)
    {
        double chaosFactor = Math.Max(0, 1 + IncomingResourceDefences.ChaosOverTimeSpecificPct(incomingStat, player.InCausticCloud) / 100d);
        double elementalFactor = Math.Max(0, 1 + incomingStat(Stat.ElementalDamageTakenPlusPctFinal) / 100d);
        using var factors = player.Degens.GroundDamageFactors(elementalFactor, chaosFactor);
        uint shieldBefore = player.EnergyShield.Current;
        uint manaBefore = player.PlayerMana;
        bool healsChaos = PlayerDamageTaken.IsHealingChaosOverTime(player, now, incomingStat);
        double effectSeconds = lethe.Seconds(recoveryFrom, now);
        double groundSeconds = lethe.Seconds(now - seconds, now);
        double elementalEffectSeconds = TypedGroundDegenSeconds(elementalWindow, lethe, recoveryFrom, now);
        bool observe = GameEvents.PlayerDamageOverTime.Any && !player.Immune && trapTakenFactor > 0
            && (player.Degens.Elemental > 0 || player.Degens.Other > 0);
        bool typedLightning = player.Degens.Elemental > 0
            && incomingStat(Stat.LightningDamagePctTakenFromManaBeforeLife) != 0;
        Span<double> amounts = stackalloc double[6]; // five types and the legacy unattributed share
        if (observe || typedLightning) player.Degens.GetTypedRates(amounts);
        double legacyChaos = player.Degens.Other * groundSeconds * trapTakenFactor;
        chaosGroundDamage = healsChaos ? legacyChaos : 0;
        elementalGroundDamage = player.Degens.Elemental * elementalEffectSeconds;
        double elementalDamage = healsElemental ? 0 : elementalGroundDamage * trapTakenFactor;
        double legacyChaosDamage = healsChaos ? 0 : legacyChaos;
        // Only Lightning has a distinct elemental Mana-before-Life stat. Keep the normal shared carry otherwise.
        double lightningDamage = typedLightning && !healsElemental
            ? amounts[(int)DamageType.Lightning] * elementalEffectSeconds * trapTakenFactor : 0;
        if (!typedLightning)
        {
            trapCarry += player.LightningGroundDotCarry;
            player.LightningGroundDotCarry = 0;
        }
        player.LightningGroundDotCarry += lightningDamage;
        trapCarry += Math.Max(0, elementalDamage - lightningDamage);
        legacyChaosCarry += legacyChaosDamage;
        double priorPhysicalTrapCarry = physicalTrapCarry;
        int trapWhole = (int)Math.Truncate(trapCarry); trapCarry -= trapWhole;
        int lightningWhole = (int)Math.Truncate(player.LightningGroundDotCarry);
        player.LightningGroundDotCarry -= lightningWhole;
        int legacyChaosWhole = (int)Math.Truncate(legacyChaosCarry); legacyChaosCarry -= legacyChaosWhole;
        int groundWhole = ActorScale.Saturate((long)trapWhole + lightningWhole + legacyChaosWhole);
        if (observe && (elementalDamage > 0 || legacyChaosDamage > 0))
        {
            amounts[(int)DamageType.Physical] = 0; // paid separately below
            double elementalSeconds = healsElemental ? 0 : elementalEffectSeconds;
            double known = 0;
            for (int i = 0; i < 5; i++)
            {
                amounts[i] *= (i == (int)DamageType.Chaos ? (healsChaos ? 0 : groundSeconds) : elementalSeconds) * trapTakenFactor;
                known += amounts[i];
            }
            amounts[5] = Math.Max(0, elementalDamage + legacyChaosDamage - known);
            ReportDotShares(player, DotShares.Ground, amounts, groundWhole, now);
        }
        int lifeTrap = DamagePlayerNonChaosOverTime(player, DamageType.Fire, trapWhole, now, incomingStat,
            ref player.NonChaosDotBypassCarry, reportDamage: false);
        if (lightningWhole > 0)
            lifeTrap = ActorScale.Saturate((long)lifeTrap + DamagePlayerNonChaosOverTime(player, DamageType.Lightning,
                lightningWhole, now, incomingStat, ref player.NonChaosDotBypassCarry, reportDamage: false));
        if (legacyChaosWhole > 0 && !player.Immune)
        {
            stats ??= CharacterPlayerStats(player);
            lifeTrap = ActorScale.Saturate((long)lifeTrap
                + DamagePlayerChaosOverTime(player, legacyChaosWhole, now, stats, null, reportDamage: false, allowHealing: false));
        }
        if (player.Degens.RawChaos > 0 && !player.Immune && incomingStat(Stat.BaseCannotBeDamaged) == 0)
        {
            stats ??= CharacterPlayerStats(player);
            int chaosLife = ApplyShiftedOverTimeDamageLocked(player, DamageType.Chaos, player.Degens.RawChaos * effectSeconds,
                recoveryFrom, now, stats, PlayerImmunities(player, stats), out _, out int rawChaosHealing,
                deferChaosHealing: healsChaos);
            chaosGroundDamage += rawChaosHealing;
            lifeTrap = ActorScale.Saturate((long)lifeTrap + chaosLife);
        }
        if (player.Degens.Physical > 0)
        {
            double bloodRage = BloodRageDegen(player);
            double physicalRate = player.Degens.Physical;
            if (bloodRage > 0)
                physicalRate -= bloodRage * Math.Clamp(PlayerDamageReduction(player, stats).Physical,
                    0, DamageModel.DamageReductionCap) / 100d;
            physicalTrapCarry += physicalRate * TypedGroundDegenSeconds(GuardDamageOverTime(player, DamageType.Physical), lethe, recoveryFrom, now)
                * trapTakenFactor;
        }
        if (physicalTrapCarry != priorPhysicalTrapCarry)
            physicalTrapCarry = priorPhysicalTrapCarry + (physicalTrapCarry - priorPhysicalTrapCarry)
                * MonsterPrideTakenFactorLocked(player, now);
        int physicalWhole = (int)Math.Truncate(physicalTrapCarry); physicalTrapCarry -= physicalWhole;
        if (physicalWhole > 0)
            lifeTrap = (int)Math.Min(int.MaxValue,
                (long)lifeTrap + DamagePlayerNonChaosOverTime(player, DamageType.Physical, physicalWhole, now, incomingStat));
        if (lifeTrap > 0 || player.EnergyShield.Current < shieldBefore || player.PlayerMana < manaBefore)
            player.RecentEvents.Record(StatConditions.TakenAnyDamage, now);
        return lifeTrap;
    }
}
