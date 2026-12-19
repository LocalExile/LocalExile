/// <summary>Commander of Darkness (Necromancer ascendancy): the three values the node's stats carry, read from the
/// caster's raw passive and gear sources (CharacterStatSources) so the aura reconciliation can stamp them onto each
/// running aura (AuraCatalog.Aura's Commander* fields), which is how the allies and minions the aura reaches learn
/// them. Stats.dat rows 3773, 4817, 4482 (PassiveSkills 1514, values 3/30/30); a stat key is its row + 1.</summary>
static partial class Game
{
    static readonly (string Tag, uint Ratio, uint Damage)[] DamageAuraModifiers =
    [
        ("Physical", Stat.AdditivePhysicalDamageModifiersApplyToPhysicalAuraEffectAtPctValue, Stat.PhysicalDamagePlusPct),
        ("Fire", Stat.AdditiveFireDamageModifiersApplyToFireAuraEffectAtPctValue, Stat.FireDamagePlusPct),
        ("Cold", Stat.AdditiveColdDamageModifiersApplyToColdAuraEffectAtPctValue, Stat.ColdDamagePlusPct),
        ("Lightning", Stat.AdditiveLightningDamageModifiersApplyToLightningAuraEffectAtPctValue, Stat.LightningDamagePlusPct),
    ];

    static int TypedAuraDamageEffect(SkillCatalog skills, int effect, IReadOnlyDictionary<uint, int> sources)
    {
        if (!skills.IsAura(effect)) return 0;
        int total = 0;
        foreach (var (tag, ratioKey, damageKey) in DamageAuraModifiers)
            if (sources.GetValueOrDefault(ratioKey) is > 0 and var ratio && skills.HasType(effect, tag))
                total = ActorScale.Saturate((long)total + Math.Clamp((long)sources.GetValueOrDefault(damageKey) * ratio / 100, -150, 150));
        return total;
    }

    /// <summary>The caster's Commander of Darkness values from its raw sources: the speed each of its auras grants,
    /// the elemental resistance and the damage for anyone its auras affect. 0 for a value the caster does not have
    /// (the node is not allocated, or the stat key is absent).</summary>
    internal static (int Speed, int Resistance, int Damage) CommanderOfDarkness(IReadOnlyDictionary<uint, int> sources)
    {
        return (sources.GetValueOrDefault(Stat.AurasGrantAttackAndCastSpeedPlusPctToYouAndYourAllies),
            sources.GetValueOrDefault(Stat.ElementalResistancesPlusPctForYouAndAlliesAffectedByYourAuras),
            sources.GetValueOrDefault(Stat.DamagePlusPctForYouAndAlliesAffectedByYourAuras));
    }

    internal static (int Speed, int Resistance, int Damage, int AllyFlatSpeed) CommanderAndAllyAuraBonuses(
        Player player, IReadOnlyDictionary<uint, int> sources, double now)
    {
        var (speed, resistance, damage) = CommanderOfDarkness(sources);
        int divDamage = DivinationBuffStatValue(player, Stat.DamagePlusPctForYouAndAlliesAffectedByYourAuras, now);
        int divRes = DivinationBuffStatValue(player, Stat.ElementalResistancesPlusPctForYouAndAlliesAffectedByYourAuras, now);
        int allySpeed = ActorScale.Saturate(
            (long)sources.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPctForYouAndAlliesAffectedByYourAuras)
            + DivinationBuffStatValue(player, Stat.AttackAndCastSpeedPlusPctForYouAndAlliesAffectedByYourAuras, now));
        return (speed, ActorScale.Saturate((long)resistance + divRes),
            ActorScale.Saturate((long)damage + divDamage), allySpeed);
    }

    // The Sundered Will: increases and reductions to chaos damage (chaos_damage_+%) also apply to the effect of auras
    // from chaos skills at additive_chaos_damage_modifiers_apply_to_chaos_aura_effect_at_%_value of their value (two
    // rings add), the result capped at 150% (and at -150% for reductions).
    internal static int ChaosDamageAuraEffectPct(IReadOnlyDictionary<uint, int> sources)
    {
        int share = sources.GetValueOrDefault(Stat.AdditiveChaosDamageModifiersApplyToChaosAuraEffectAtPctValue);
        if (share == 0) return 0;
        long value = (long)sources.GetValueOrDefault(Stat.ChaosDamagePlusPct) * share / 100;
        return (int)Math.Clamp(value, -150, 150);
    }

    static int ChaosDamageAuraEffectPct(Player player, AuraCatalog.Aura aura, IReadOnlyDictionary<uint, int> sources) =>
        SkillsFor(player).HasType(aura.Effect, "Chaos")
            && (SkillsFor(player).IsAura(aura.Effect) || CurseCatalog.Hex(aura.EffectId))
            ? ChaosDamageAuraEffectPct(sources) : 0;

    internal static AuraCatalog.Aura WithCasterAuraStamps(Player player, AuraCatalog.Aura aura, IReadOnlyDictionary<uint, int> sources)
    {
        var commander = CommanderAndAllyAuraBonuses(player, sources, AreaTime(player));
        int grantedDamage = SkillsFor(player).IsAura(aura.Effect)
            ? sources.GetValueOrDefault(Stat.AurasGrantDamagePlusPctToYouAndYourAllies) : 0;
        bool supreme = sources.GetValueOrDefault(Stat.KeystoneSupremeEgo) != 0 && SkillsFor(player).IsAura(aura.Effect);
        int more = supreme && player.Pools.Mana > 0
            ? (int)Math.Min(50, (long)AuraCatalog.RequiredMana(player.Pools, [aura]) * 50 / player.Pools.Mana)
            : aura.IsHerald ? LoneMessengerHeraldBuffMorePct(sources) : 0;
        int secondaryMore = HeraldBuffMoreEffectPct(player, aura, sources);
        // The charge flags come from the character's stat build, as every other charge-conditional stat reads them
        // (Progression keeps them on sourcesKey.Flags): a charge move marks the Sources step dirty, so the next
        // Stats phase requalifies the flags before this stamp reads them. No fresh build here: the stamp runs on
        // every aura-record build (toggle, reconcile, temporary), and a whole stat build per aura per stamp was
        // both costly and the reason the ChargeSession.Observe map was mutated concurrently.
        int perAura = AuraCatalog.PerAuraEffectPctFor(aura, sources, player.StatSourcesCache?.Key.Flags)
            + ChaosDamageAuraEffectPct(player, aura, sources)
            + TypedAuraDamageEffect(SkillsFor(player), aura.Effect, sources);
        if (sources.GetValueOrDefault(Stat.VaalSkillsAuraEffectPlusPct) is int vaal and not 0
            && SkillsFor(player).IsVaal(aura.Effect))
            perAura = ActorScale.Saturate((long)perAura + vaal);
        if (aura.SelfOnly == supreme && aura.MoreEffectPct == more && aura.SecondaryMoreEffectPct == secondaryMore
            && aura.PerAuraEffectPct == perAura
            && aura.GrantedDamagePct == grantedDamage
            && aura.CommanderAttackCastSpeedPct == commander.Speed
            && aura.CommanderElementalResistancePct == commander.Resistance && aura.CommanderDamagePct == commander.Damage
            && aura.AllyAuraAttackCastSpeedPct == commander.AllyFlatSpeed)
            return aura;
        if (GameServer.Core.Diagnostics.ServerTrace.Skills && aura.PerAuraEffectPct != perAura)
            Console.WriteLine($"[gateway] aura {aura.EffectId}: per-aura effect {perAura}% (chaos damage share {ChaosDamageAuraEffectPct(player, aura, sources)}%)");
        return aura with
        {
            SelfOnly = supreme,
            MoreEffectPct = more,
            SecondaryMoreEffectPct = secondaryMore,
            PerAuraEffectPct = perAura,
            CommanderAttackCastSpeedPct = commander.Speed,
            CommanderElementalResistancePct = commander.Resistance,
            CommanderDamagePct = commander.Damage,
            AllyAuraAttackCastSpeedPct = commander.AllyFlatSpeed,
            GrantedDamagePct = grantedDamage,
        };
    }
}
