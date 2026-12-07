using GameServer.Core.World;


public static partial class Game
{
    internal static readonly uint RingBurningDamageFactorDelta = Stat.Of("server_ring_burning_damage_factor_delta_per_million");
    internal static readonly uint WeaponOnlyDamage = Stat.Of("server_active_weapon_only_damage");
    internal static double SpectralTotemDamageFactor(IReadOnlyDictionary<uint, int> caster) =>
        Math.Max(0, 1 + caster.GetValueOrDefault(Stat.SkillDamagePlusPctFinalFromGhostTotem) / 100d);
    internal static double RingBurningDamageFactor(int delta) => Math.Max(0, 1 + delta / 1_000_000d);

    static double LifetapDamageOverTimeMore(Player player, double now, Func<uint, int> own)
    {
        int more = own(Lifetap.DamageStat);
        return more != 0 && Lifetap.ActiveAt(player, now) ? Math.Max(0, 1 + more / 100d) : 1;
    }
}

/// <summary>Outgoing skill damage from the actual caster's stats, never an implicit owner's stats.</summary>
public readonly record struct SkillDamageContext(SkillHitKind Kind, IReadOnlyDictionary<uint, int> ActualCaster)
{
    public IReadOnlyDictionary<uint, int>? WeaponStats { get; init; }
    public bool OutsideWeapon => Get(Game.WeaponOnlyDamage) != 0 && (Kind != SkillHitKind.Attack
        || WeaponStats?.GetValueOrDefault(Stat.LocalCanOnlyDealDamageWithThisWeapon) is null or 0);

    public bool Suppressed => Kind == SkillHitKind.Spell
        && ActualCaster.GetValueOrDefault(Stat.SpellSkillsDealNoDamage) != 0
        || Get(Stat.KeystoneAncestralBond) != 0 || Get(Stat.DealNoDamageYourself) != 0;

    int Get(uint key) => ActualCaster.GetValueOrDefault(key);

    public DamagePacket Hit(DamagePacket packet) => OutsideWeapon ? DamagePacket.Empty : HitBeforeWeaponRestriction(packet);

    internal DamagePacket HitBeforeWeaponRestriction(DamagePacket packet) =>
        Suppressed ? DamagePacket.Empty : DamageFactor == 1 ? packet : packet.Scale(DamageFactor);

    // Outgoing skill damage only. RF's independent self-burn must not pass through this context.
    // The caster's damage-type prohibitions (DamageStats.Prohibited) also stop a DoT of that type (PoB canDeal).
    public DamageOverTime OverTime(DamageOverTime damage) =>
        damage with
        {
            DamagePerSecond = Suppressed || Get(Game.WeaponOnlyDamage) != 0 || Prohibits(damage.Type) ? 0 : damage.DamagePerSecond * DamageFactor
                * (damage.Type == DamageType.Fire ? Game.RingBurningDamageFactor(Get(Game.RingBurningDamageFactorDelta)) : 1),
        };

    bool Prohibits(DamageType type)
    {
        var caster = ActualCaster;
        int Get(uint key) => caster.GetValueOrDefault(key);
        return DamageStats.Prohibited(type, Get, attack: Kind == SkillHitKind.Attack);
    }

    double DamageFactor => Game.HitRollsFor(ActualCaster).DamageFactor * Game.SpectralTotemDamageFactor(ActualCaster);
}
