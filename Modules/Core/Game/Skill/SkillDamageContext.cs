using GameServer.Core.World;


public static partial class Game
{
    internal static readonly uint RingBurningDamageFactorDelta = Stat.Of("server_ring_burning_damage_factor_delta_per_million");
    internal static double RingBurningDamageFactor(int delta) => Math.Max(0, 1 + delta / 1_000_000d);

    // Use the caster snapshot, including standard (unconverted) Power Charges. Some persistent effects
    // integrate Lifetap separately over the elapsed interval, so their snapshot excludes just that factor.
    internal static double DotSupportMore(Func<uint, int> get, bool lifetap = true, bool powerSupport = true)
    {
        double more = 1;
        if (lifetap && get(Stat.HasLifetapBuff) != 0)
            more *= Math.Max(0, 1 + get(Lifetap.DamageStat) / 100d);
        if (powerSupport && get(Stat.SupportPowerChargeOnCritDamagePlusPctFinalPerPowerCharge) is int per and not 0)
            more *= Math.Max(0, 1 + per * (double)Math.Max(0, get(Stat.CurrentPowerCharges)) / 100);
        if (get(Stat.OnFullEnergyShield) != 0)
            more *= Math.Max(0, 1 + get(Stat.SupportEnergyShieldLeechDamagePlusPctOnFullEnergyShieldFinal) / 100d);
        if (get(Stat.IsEsLeeching) != 0)
            more *= Math.Max(0, 1 + get(Stat.SupportEnergyShieldLeechDamagePlusPctWhileLeechingEnergyShieldFinal) / 100d);
        return more;
    }

    internal static double SupportedDotMore(DamageType type, Func<uint, int> get, bool spell = false,
        bool includeCharges = true, bool lifetap = true, bool powerSupport = true) =>
        DamageStats.SkillDotMore(type, get, spell, includeCharges) * DotSupportMore(get, lifetap, powerSupport);

    static double LifetapDamageOverTimeMore(Player player, double now, Func<uint, int> own)
    {
        int more = own(Lifetap.DamageStat);
        return more != 0 && Lifetap.ActiveAt(player, now) ? Math.Max(0, 1 + more / 100d) : 1;
    }
}

/// <summary>Outgoing skill damage from the actual caster's stats, never an implicit owner's stats.</summary>
public readonly record struct SkillDamageContext(SkillHitKind Kind, IReadOnlyDictionary<uint, int> ActualCaster)
{
    public bool Suppressed => Kind == SkillHitKind.Spell
        && ActualCaster.GetValueOrDefault(Stat.SpellSkillsDealNoDamage) != 0
        || Get(Stat.KeystoneAncestralBond) != 0 || Get(Stat.DealNoDamageYourself) != 0;

    int Get(uint key) => ActualCaster.GetValueOrDefault(key);

    public DamagePacket Hit(DamagePacket packet) => Suppressed ? DamagePacket.Empty : DamageFactor == 1 ? packet : packet.Scale(DamageFactor);

    // Outgoing skill damage only. RF's independent self-burn must not pass through this context.
    // The caster's damage-type prohibitions (DamageStats.ProhibitedOverTime) also stop a DoT of that type (PoB canDeal).
    public DamageOverTime OverTime(DamageOverTime damage) => OverTime(damage, channellingSpellModifiers: false);

    public DamageOverTime OverTime(DamageOverTime damage, bool channellingSpellModifiers) =>
        damage with
        {
            DamagePerSecond = Suppressed || Prohibits(damage.Type) ? 0 : damage.DamagePerSecond * DamageFactor
                * (channellingSpellModifiers && Kind == SkillHitKind.Spell ? Game.SpiritInfusionDamageFactor(Get) : 1)
                * (damage.Type == DamageType.Fire ? Game.RingBurningDamageFactor(Get(Game.RingBurningDamageFactorDelta)) : 1),
        };

    bool Prohibits(DamageType type)
    {
        var caster = ActualCaster;
        int Get(uint key) => caster.GetValueOrDefault(key);
        return DamageStats.ProhibitedOverTime(type, Get, attack: Kind == SkillHitKind.Attack);
    }

    double DamageFactor => Game.HitRollsFor(ActualCaster).DamageFactor;
}
