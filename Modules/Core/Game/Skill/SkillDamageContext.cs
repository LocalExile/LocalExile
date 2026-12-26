using GameServer.Core.World;


public static partial class Game
{
    internal static readonly uint RingBurningDamageFactorDelta = Stat.Of("server_ring_burning_damage_factor_delta_per_million");
    internal static double RingBurningDamageFactor(int delta) => Math.Max(0, 1 + delta / 1_000_000d);

    // Use the caster snapshot, including standard (unconverted) Power Charges. Some persistent effects
    // integrate Lifetap separately over the elapsed interval, so their snapshot excludes just that factor.
    internal static double DotSupportMore(Func<uint, int> get, bool lifetap = true)
    {
        double more = 1;
        if (lifetap && get(Stat.HasLifetapBuff) != 0)
            more *= Math.Max(0, 1 + get(Lifetap.DamageStat) / 100d);
        if (get(Stat.SupportPowerChargeOnCritDamagePlusPctFinalPerPowerCharge) is int per and not 0)
            more *= Math.Max(0, 1 + per * (double)Math.Max(0, get(Stat.CurrentPowerCharges)) / 100);
        if (get(Stat.OnFullEnergyShield) != 0)
            more *= Math.Max(0, 1 + get(Stat.SupportEnergyShieldLeechDamagePlusPctOnFullEnergyShieldFinal) / 100d);
        if (get(Stat.IsEsLeeching) != 0)
            more *= Math.Max(0, 1 + get(Stat.SupportEnergyShieldLeechDamagePlusPctWhileLeechingEnergyShieldFinal) / 100d);
        return more;
    }

    internal static double SupportedDotMore(DamageType type, Func<uint, int> get, bool spell = false,
        bool includeCharges = true, bool lifetap = true) =>
        DamageStats.SkillDotMore(type, get, spell, includeCharges) * DotSupportMore(get, lifetap);

    static double LifetapDamageOverTimeMore(Player player, double now, Func<uint, int> own)
    {
        int more = own(Lifetap.DamageStat);
        return more != 0 && SkillDynamic.RecordBool(SkillDynamicKey.LifetapActive, Lifetap.ActiveAt(player, now))
            ? Math.Max(0, 1 + more / 100d) : 1;
    }

    static int ActiveInspirationCharges(Player player, double now) =>
        now < player.SupportGems.InspirationUntil ? player.SupportGems.InspirationCharges : 0;

    static double FireDotInspirationFactor(Player player, double now, IReadOnlyDictionary<uint, int> own)
    {
        int perCharge = own.GetValueOrDefault(InspirationElementalMore);
        if (perCharge == 0) return 1;
        int charges = SkillDynamic.RecordInt(SkillDynamicKey.FireDotInspiration, ActiveInspirationCharges(player, now));
        return 1 + (double)perCharge * charges / 100;
    }

    // Snapshot the current support state without advancing Righteous Fire's interval history.
    static double FireDotSupportFactor(Player player, double now, IReadOnlyDictionary<uint, int> own) =>
        LifetapDamageOverTimeMore(player, now, own.GetValueOrDefault) * FireDotInspirationFactor(player, now, own);
}

/// <summary>Outgoing skill damage from the actual caster's stats, never an implicit owner's stats.</summary>
public readonly record struct SkillDamageContext(SkillHitKind Kind, IReadOnlyDictionary<uint, int> ActualCaster)
{
    public bool Suppressed => Kind == SkillHitKind.Spell
        && ActualCaster.GetValueOrDefault(Stat.SpellSkillsDealNoDamage) != 0
        || Get(Stat.KeystoneAncestralBond) != 0 || Get(Stat.DealNoDamageYourself) != 0;

    int Get(uint key) => ActualCaster.GetValueOrDefault(key);

    public DamagePacket Hit(DamagePacket packet)
    {
        if (Suppressed) return DamagePacket.Empty;
        double factor = Game.HitRollsFor(ActualCaster).ResolvedHitDamageFactor;
        return factor == 1 ? packet : packet.Scale(factor);
    }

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
