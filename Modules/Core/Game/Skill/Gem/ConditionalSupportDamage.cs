using GameServer.Core.World;

// Support gems whose more damage depends on the target or the player at the hit (poedb): Hypothermia "more Damage with
// Hits and Ailments against Chilled Enemies", Behead "against Enemies on Low Life" (half its maximum Life or less, PoB
// LowPoolThreshold), Damage on Full Life "Supported Attack Skills deal more Damage while on Full Life", Vile Toxins
// "5% more Damage with Hits for each Poison on the Enemy, up to a maximum of 8 Poisons", Bloodlust "more Melee Physical
// Damage against Bleeding Enemies", Power Charge on Critical "more Damage per Power Charge" and Endurance Charge on Melee
// Stun "more Damage per Endurance Charge". GemSupportDamage builds
// the skill's hit without them, once per cast; these scale each target's roll.
public static partial class Game
{
    public static double ConditionalSupportMore(IReadOnlyDictionary<uint, int>? skill, bool attack, bool chilled,
        bool lowLife, bool fullLife, bool lifetap, int poisonStacks = 0, bool bleeding = false, int powerCharges = 0,
        bool arcaneSurge = false, int recentIgnites = 0, int enduranceCharges = 0)
    {
        int Get(uint name) => skill is not null && name is var k ? skill.GetValueOrDefault(k) : 0;
        double more = 1;
        void Apply(bool applies, uint name) { if (applies) more *= Math.Max(0, 1 + Get(name) / 100.0); }
        Apply(chilled, Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal);
        Apply(lowLife, Stat.SupportExecutionerDamageVsEnemiesOnLowLifePlusPctFinal);
        Apply(attack && fullLife, Stat.SupportDamageWhileOnFullLifePlusPctFinal);
        Apply(lifetap, Stat.SupportLifetapDamagePlusPctFinalWhileBuffed);
        // Existing scalar callers may request Bloodlust's factor for a pure melee physical contribution.
        Apply(attack && bleeding, Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies);
        Apply(arcaneSurge, Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge);
        // The per-stack share applies to the stacks that count (PoB: capped by the support's maximum).
        int counted = Math.Clamp(poisonStacks, 0, Math.Max(0, Get(Stat.SupportDebilitateHitDamageMaxPoisonStacks)));
        if (counted > 0) more *= Math.Max(0, 1 + Get(Stat.SupportDebilitateHitDamagePlusPctFinalPerPoisonStack) * counted / 100.0);
        if (powerCharges > 0)
            more *= Math.Max(0, 1 + Get(Stat.SupportPowerChargeOnCritDamagePlusPctFinalPerPowerCharge) * powerCharges / 100.0);
        // Endurance Charge on Melee Stun: "Supported Skills deal (4)% more Damage per Endurance Charge".
        if (enduranceCharges > 0)
            more *= Math.Max(0, 1 + Get(Stat.EnduranceChargeOnMeleeStunDamagePlusPctFinalPerEnduranceCharge) * enduranceCharges / 100.0);
        return more * ControlledBlazeDamageFactor(skill, recentIgnites);
    }

    static double ControlledBlazeDamageFactor(IReadOnlyDictionary<uint, int>? skill, int recentIgnites)
    {
        return skill is null ? 1 : ControlledBlazeDamageFactor(
            skill.GetValueOrDefault(Stat.SupportRecentIgnitesDamagePerRecentIgnitePlusPctFinal),
            skill.GetValueOrDefault(Stat.SupportRecentIgnitesDamagePerRecentIgnitePlusPctFinalMinimum), recentIgnites);
    }

    static double ControlledBlazeDamageFactor(int per, int floor, int recentIgnites) =>
        recentIgnites == 0 ? 1 : Math.Max(0, 1 + Math.Max(floor, (long)per * recentIgnites) / 100d);

    static double ControlledBlazeIgniteFactor(int per, int cap, int recentIgnites) =>
        per <= 0 ? 1 : 1 + Math.Min((long)per * recentIgnites, cap > 0 ? cap : long.MaxValue) / 100d;

    public static DamageRange ImmolateAddedFire(Player player, IReadOnlyDictionary<uint, int>? stats,
        SpawnedMonster target, double? now = null)
    {
        if (stats is null) return default;
        int min = stats.GetValueOrDefault(Stat.GlobalMinimumAddedFireDamageVsBurningEnemies);
        int max = stats.GetValueOrDefault(Stat.GlobalMaximumAddedFireDamageVsBurningEnemies);
        if (min <= 0 && max <= 0) return default;
        if (!BurningTarget(player, target, now)) return default;
        return new(min, Math.Max(min, max));
    }

    static bool AttackSupportOnFullLife(Player player) =>
        player.PlayerLife > 0 && player.PlayerMaxLife > 0 && (player.PlayerLife >= player.PlayerMaxLife
            || CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, SelfCurseConditionInputs(player)));

    internal static bool HasConditionalSupportDamage(IReadOnlyDictionary<uint, int>? skill, bool attack,
        bool immolateResolved, MonsterIgnites.ControlledBlazeProfile? controlledBlaze)
    {
        if (controlledBlaze is not null) return true;
        if (skill is not { Count: > 0 }) return false;
        if (skill.GetValueOrDefault(Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal) != 0
            || skill.GetValueOrDefault(Stat.SupportExecutionerDamageVsEnemiesOnLowLifePlusPctFinal) != 0
            || (attack && skill.GetValueOrDefault(Stat.SupportDamageWhileOnFullLifePlusPctFinal) != 0)
            || skill.GetValueOrDefault(Stat.SupportLifetapDamagePlusPctFinalWhileBuffed) != 0
            || skill.GetValueOrDefault(Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge) != 0
            || skill.GetValueOrDefault(Stat.SupportDebilitateHitDamageMaxPoisonStacks) > 0
            || skill.GetValueOrDefault(Stat.SupportPowerChargeOnCritDamagePlusPctFinalPerPowerCharge) != 0
            || skill.GetValueOrDefault(Stat.EnduranceChargeOnMeleeStunDamagePlusPctFinalPerEnduranceCharge) != 0
            || (attack && skill.GetValueOrDefault(Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies) != 0)
            || skill.GetValueOrDefault(InspirationElementalMore) > 0)
            return true;
        if (!immolateResolved
            && (skill.GetValueOrDefault(Stat.GlobalMinimumAddedFireDamageVsBurningEnemies) > 0
                || skill.GetValueOrDefault(Stat.GlobalMaximumAddedFireDamageVsBurningEnemies) > 0))
            return true;
        return false;
    }

    // Call in the area's frame, after the per-target outgoing damage hooks.
    public static DamagePacket WithConditionalSupportDamageLocked(Player player, IReadOnlyDictionary<uint, int>? skill,
        bool attack, SpawnedMonster target, DamagePacket rolled, double now, bool immolateResolved = false) =>
        WithConditionalSupportDamageLocked(player, skill, attack, target, rolled, now, immolateResolved, null);

    public static DamagePacket WithConditionalSupportDamageLocked(Player player, IReadOnlyDictionary<uint, int>? skill,
        bool attack, SpawnedMonster target, DamagePacket rolled, double now, bool immolateResolved,
        MonsterIgnites.ControlledBlazeProfile? controlledBlaze)
    {
        int Get(uint name) => skill is not null && name is var k ? skill.GetValueOrDefault(k) : 0;
        bool fullLife = attack && Get(Stat.SupportDamageWhileOnFullLifePlusPctFinal) != 0
            && AttackSupportOnFullLife(player);
        int recentIgnites = controlledBlaze is not null
            ? ControlledBlazeIgnitesLocked(player, controlledBlaze, now)?.Count ?? 0 : 0;
        double more = ConditionalSupportMore(skill, attack, target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
            FlaskRecovery.LowLife(target.Life, target.MaxLife), fullLife,
            Lifetap.ActiveAt(player, now), target.Poisons.Stacks(now), powerCharges: StandardChargeCount(player, ChargeType.Power),
            arcaneSurge: Get(Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge) != 0
                && ArcaneSurgeActive(player, now), recentIgnites: recentIgnites,
            enduranceCharges: StandardChargeCount(player, ChargeType.Endurance));
        var packet = more == 1 ? rolled : rolled.Scale(more);
        if (attack && target.Bleeds.Burning && Get(Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies) is int bloodlust and not 0)
            packet = packet.ScalePhysicalOrigin(1 + bloodlust / 100.0);
        // Fallback for callers that have not resolved Immolate pre-resolution (Combat and Projectiles pass immolateResolved: true).
        if (!immolateResolved)
        {
            var immolate = ImmolateAddedFire(player, skill, target, now);
            if (!immolate.IsZero)
            {
                double roll = immolate.Min + AreaRng(player).NextDouble() * (immolate.Max - immolate.Min);
                packet = packet.Add(DamageType.Fire, new(roll, roll));
            }
        }

        // Inspiration: "Supported Skills deal (3-7)% more Elemental Damage per Inspiration Charge".
        double elemental = InspirationElementalDamageFactor(player, skill);
        if (elemental != 1)
            packet = packet.Select((type, range) => type is DamageType.Fire or DamageType.Cold or DamageType.Lightning
                ? range.Scale(elemental) : range);
        return packet;
    }

    static double InspirationElementalDamageFactor(Player player, IReadOnlyDictionary<uint, int>? skill)
    {
        int perCharge = skill?.GetValueOrDefault(InspirationElementalMore) ?? 0;
        return perCharge > 0 ? 1 + (double)perCharge * player.SupportGems.InspirationCharges / 100d : 1;
    }
}
