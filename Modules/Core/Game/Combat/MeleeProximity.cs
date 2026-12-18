using GameServer.Core.World;

// "Deal up to X% more Melee Damage to Enemies, based on proximity" (stat descriptions): Slayer's Impact
// (slayer_damage_+%_final_from_distance), Close Combat (support_slashing_damage_+%_final_from_distance) and Shield Crush
// (shield_crush_damage_+%_final_from_distance), each its own more multiplier. The ramp is PoB ModStore's MeleeProximity
// {1,0}: all of it up to 15 units, falling linearly to none at 40. The distance is centre to centre at the hit, as for
// close range (TargetAccuracy).
public static partial class Game
{
    static readonly uint[] MeleeProximityStats = [Stat.SlayerDamagePlusPctFinalFromDistance,
        Stat.SupportSlashingDamagePlusPctFinalFromDistance, Stat.ShieldCrushDamagePlusPctFinalFromDistance];

    static int BurningWeaponMeleeModifier(SkillCatalog.Unarmed weapon) =>
        weapon.LocalSources?.GetValueOrDefault(Stat.GhostCutlassMeleeDamagePlusPctFinalWhileBurning) ?? 0;

    static int BurningWeaponMeleeBonus(Player player, SkillCatalog.Unarmed weapon, double now)
    {
        int bonus = BurningWeaponMeleeModifier(weapon);
        return bonus != 0 && PlayerBurningAt(player, now) ? bonus : 0;
    }

    static bool PlayerBurningAt(Player player, double now) =>
        player.OnBurningGround
            || player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now) > 0
            || player.RighteousFire is { } rf && RighteousFireOwnerCurrentLocked(player, rf)
            || FlameTouchedActive(player) || HerEmbraceOf(player).Until > now;

    public static double MeleeProximityMore(Func<uint, int> get, double distance)
    {
        double ramp = distance <= 15 ? 1 : distance >= 40 ? 0 : (40 - distance) / 25;
        return MeleeProximityStats.Aggregate(1.0, (more, name) => more * Math.Max(0, 1 + get(name) * ramp / 100.0));
    }

    static double MeleeProximityMore(IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skill,
        double distance) => MeleeProximityMore(key => playerStats.GetValueOrDefault(key) + (skill?.GetValueOrDefault(key) ?? 0), distance);

    // One melee hit on this target, with the player's and the skill's proximity stats. Call in the area's frame.
    public static DamagePacket WithMeleeProximityLocked(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, SpawnedMonster target, DamagePacket hit, double at) =>
        WithMeleeProximityLocked(player, playerStats, skill, target, hit, at, origin: null);

    public static DamagePacket WithMeleeProximityLocked(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, SpawnedMonster target, DamagePacket hit, double at, (int X, int Y)? origin)
    {
        double more = MeleeProximityMore(playerStats, skill, Dist(origin ?? player.Walk.Position(at), target.Walk.Position(at)));
        return more == 1 ? hit : hit.Scale(more);
    }
}
