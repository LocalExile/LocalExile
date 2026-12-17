static partial class Game
{
    static readonly string[] FarewellMoreInputs = ["reserved_pct", "per_1_pct"];

    static long ComputeFarewellHeraldMorePct(int reservedPct, int perPct)
    {
        long code = (long)reservedPct * perPct;
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("farewell_herald_reserved_more_pct", code, FarewellMoreInputs,
                [reservedPct, perPct]), long.MinValue, long.MaxValue);
    }

    /// <summary>"X% increased Effect of Herald Buffs on you" scales only the five herald auras. The client names
    /// them in the GrantedEffects id ("Herald of Ash" is HeraldOfAsh, ...); the rule stays here, in the game logic,
    /// and the started aura carries the answer to AuraCatalog.RawStats.</summary>
    internal static bool IsHeraldAura(string effectId) => effectId.StartsWith("Herald", StringComparison.Ordinal);

    static int ActiveHeraldCount(IEnumerable<AuraCatalog.Aura> auras) => auras
        .Where(a => a.IsHerald && a.AffectsSelf && a.ExternalEffectPct is null)
        .Select(a => a.EffectId).Distinct(StringComparer.Ordinal).Count();

    static bool AffectedByHeraldOfIce(IEnumerable<AuraCatalog.Aura> auras) => auras.Any(aura =>
        aura.IsHerald && aura.AffectsSelf && AuraCatalog.Family(aura.EffectId) == "HeraldOfIce");

    internal static int HeraldBuffEffectPct(AuraCatalog.Aura aura, StatMap stats) => !aura.IsHerald ? 0 : AuraCatalog.Family(aura.EffectId) switch
    {
        "HeraldOfAsh" => stats.GetValueOrDefault(Stat.HeraldOfAshBuffEffectPlusPct),
        "HeraldOfIce" => stats.GetValueOrDefault(Stat.HeraldOfIceBuffEffectPlusPct),
        "HeraldOfThunder" => stats.GetValueOrDefault(Stat.HeraldOfThunderBuffEffectPlusPct),
        "HeraldOfPurity" => stats.GetValueOrDefault(Stat.HeraldOfLightBuffEffectPlusPct),
        "HeraldOfAgony" => stats.GetValueOrDefault(Stat.HeraldOfAgonyBuffEffectPlusPct),
        _ => 0,
    };

    internal static int HeraldManaReservationPct(Player player, AuraCatalog.Aura aura) =>
        !aura.IsHerald || player.Pools.Mana == 0 ? 0
            : (int)Math.Clamp((long)AuraCatalog.RequiredMana(player.Pools, [aura]) * 100 / player.Pools.Mana, 0, 100);

    internal static int HeraldLifeReservationPct(Player player, AuraCatalog.Aura aura) =>
        !aura.IsHerald || player.Pools.Life == 0 ? 0
            : (int)Math.Clamp((long)AuraCatalog.RequiredLife(player.Pools, [aura]) * 100 / player.Pools.Life, 0, 100);

    internal static int HeraldBuffMoreEffectPct(Player player, AuraCatalog.Aura aura, IReadOnlyDictionary<uint, int> sources)
    {
        if (!aura.IsHerald) return 0;
        int perPct = sources.GetValueOrDefault(Stat.AlternateAscendancyHeraldBuffEffectPlusPctFinalPer1PctManaReserved);
        if (perPct == 0) return 0;
        return ActorScale.Saturate(ComputeFarewellHeraldMorePct(HeraldManaReservationPct(player, aura), perPct));
    }

    internal static double LoneMessengerHeraldHitMore(Func<uint, int> get)
    {
        int direct = get(Stat.KeystoneHeraldHitDamagePlusPctFinal);
        int pct = direct != 0 ? direct : get(Stat.KeystoneHeraldOfDoom) != 0 ? 100 : 0;
        return Math.Max(0, 1 + pct / 100d);
    }

    internal static double LoneMessengerHeraldDotMore(Func<uint, int> get)
    {
        int direct = get(Stat.KeystoneHeraldDamageOverTimePlusPctFinal);
        int pct = direct != 0 ? direct : get(Stat.KeystoneHeraldOfDoom) != 0 ? 50 : 0;
        return Math.Max(0, 1 + pct / 100d);
    }

    internal static double LoneMessengerHeraldMinionMore(IReadOnlyDictionary<uint, int> stats)
    {
        int direct = GolemStat(stats, Stat.KeystoneHeraldMinionDamagePlusPctFinal);
        int pct = direct != 0 ? direct : GolemStat(stats, Stat.KeystoneHeraldOfDoom) != 0 ? 25 : 0;
        return Math.Max(0, 1 + pct / 100d);
    }

    internal static int LoneMessengerHeraldBuffMorePct(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.KeystoneHeraldBuffEffectPlusPctFinalOnYou) is int direct and not 0
            ? direct : stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0 ? 50 : 0;

    internal static int LoneMessengerHeraldBuffMorePct(StatMap stats) =>
        stats.GetValueOrDefault(Stat.KeystoneHeraldBuffEffectPlusPctFinalOnYou) is int direct and not 0
            ? direct : stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0 ? 50 : 0;

    internal static double HeraldLifeReservationDamageMore(Player player, AuraCatalog.Aura? aura, IReadOnlyDictionary<uint, int> stats)
    {
        if (aura is null || !aura.IsHerald) return 1;
        int perPct = GolemStat(stats, Stat.AlternateAscendancyHeraldMinionAndHeraldDamagePlusPctFinalPer1PctLifeReserved);
        if (perPct == 0) return 1;
        int lifePct = HeraldLifeReservationPct(player, aura);
        return lifePct <= 0 ? 1 : Math.Max(0, 1 + ComputeFarewellHeraldMorePct(lifePct, perPct) / 100.0);
    }

    internal static AuraCatalog.Aura? HeraldAuraForMinion(Player player, GolemState.Golem golem)
    {
        if (!IsHeraldAura(golem.Definition.Id)) return null;
        if (player.Auras.TryGetValue(golem.Source, out var exact) && exact.IsHerald) return exact;
        string family = AuraCatalog.Family(golem.Definition.Id);
        foreach (var aura in player.Auras.Values)
            if (aura.IsHerald && AuraCatalog.Family(aura.EffectId) == family) return aura;
        return null;
    }

    static IEnumerable<AuraCatalog.Aura> WithHeraldScaledOwnAuras(IEnumerable<AuraCatalog.Aura> auras,
        SkillCatalog skills, int perHerald, int heralds)
    {
        int effect = ActorScale.Saturate(Math.Min(40, (long)perHerald * heralds));
        return effect == 0 ? auras : auras.Select(a => a.AffectsSelf && !a.IsHerald && a.ExternalEffectPct is null
            && skills.IsAura(a.Effect) ? a with { SupportEffectPct = ActorScale.Saturate((long)a.SupportEffectPct + effect) } : a);
    }
}
