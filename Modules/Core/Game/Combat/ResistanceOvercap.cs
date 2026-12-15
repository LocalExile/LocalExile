

/// <summary>
/// The generic consumers of the "increased by overcapped resistance" flags. Path of Building commit 16de4b8:
/// CalcDefence.lua computes <c>ResistOverCap = m_max(0, total - max)</c> per resistance (the uncapped value above
/// its maximum, whose absolute cap is 90) and, while the flag is set, adds it once as an increased modifier —
/// <c>EvasionRatingIncreasedByOvercappedColdRes</c> to Evasion (INC), <c>ArmourIncreasedByOvercappedFireRes</c> to
/// Armour (INC), CalcOffence.lua lines 745-748 add
/// <c>LightningResistOverCap</c> to CritChance (INC, attacks and spells alike). The flags are ordinary stats here
/// (Stats.dat rows 5319/5320, keys 5320/5321): any source that sets them — a passive node such as the Surfcaster's
/// Sea Legs (graph 61696, with its +40% cold_and_lightning_damage_resistance_%), an item mod or /set_stat — turns
/// the consumer on; /set_stat 0 turns it off again. This class is the derived source both the pools and the spell
/// consumers read, so nothing counts the modifier twice.
/// </summary>
public static class ResistanceOvercap
{
    /// <summary>evasion_rating_increased_by_overcapped_cold_resistance: +1% increased evasion per 1% cold overcap.</summary>
    public const uint ColdEvasionFlag = Stat.EvasionRatingIncreasedByOvercappedColdResistance;

    /// <summary>armour_increased_by_overcapped_fire_resistance: +1% increased armour per 1% fire overcap.</summary>
    public const uint FireArmourFlag = Stat.ArmourIncreasedByOvercappedFireResistance;

    /// <summary>critical_strike_chance_increased_by_overcapped_lightning_resistance: +1% increased critical strike
    /// chance (generic: attacks and spells) per 1% lightning overcap.</summary>
    public const uint LightningCritFlag = Stat.CriticalStrikeChanceIncreasedByOvercappedLightningResistance;

    /// <summary>cold_and_lightning_damage_resistance_%: the pair-resistance input stat Sea Legs also grants.</summary>
    public const uint ColdAndLightningResistance = Stat.ColdAndLightningDamageResistancePct;

    /// <summary>The increased values the flags grant while set, additive with the other increased modifiers (not a
    /// final multiplier): 1% per 1% of overcap. A missing flag leaves its value at 0.</summary>
    public readonly record struct Derived(int EvasionPct, int CriticalStrikeChancePct)
    {
        public int ArmourPct { get; init; }
        public static readonly Derived None = new();
    }

    /// <summary>The two flags' derived increases for these raw inputs (uncapped resistance after the campaign
    /// penalty, per-type maximum); <see cref="GameServer.Core.World.DamageModel.Overcap"/> caps the maximum at 90.</summary>
    public static Derived Increases(int coldUncapped, int coldMaximum, bool evasionFlag,
        int lightningUncapped, int lightningMaximum, bool criticalFlag) =>
        Increases(coldUncapped, coldMaximum, evasionFlag, lightningUncapped, lightningMaximum, criticalFlag,
            fireUncapped: 0, fireMaximum: 0, armourFlag: false);

    /// <summary>The three flags' derived increases for these raw inputs (uncapped resistance after the campaign
    /// penalty, per-type maximum); <see cref="GameServer.Core.World.DamageModel.Overcap"/> caps the maximum at 90.</summary>
    public static Derived Increases(int coldUncapped, int coldMaximum, bool evasionFlag,
        int lightningUncapped, int lightningMaximum, bool criticalFlag,
        int fireUncapped, int fireMaximum, bool armourFlag) => new(
        EvasionPct: evasionFlag ? GameServer.Core.World.DamageModel.Overcap(coldUncapped, coldMaximum) : 0,
        CriticalStrikeChancePct: criticalFlag ? GameServer.Core.World.DamageModel.Overcap(lightningUncapped, lightningMaximum) : 0)
    {
        ArmourPct = armourFlag ? GameServer.Core.World.DamageModel.Overcap(fireUncapped, fireMaximum) : 0,
    };

    static readonly string[] TemperedInputs = ["raw_res", "penalty", "tempered"],
        ManaIncreaseInputs = ["overcap", "divisor"];

    /// <summary>
    /// The one derived source for a pool build: the raw cold and lightning resistances and maxima from the aggregated
    /// bonus (passives, items and auras), with the flags' derived increases folded in. PoolsFor passes the Kitava
    /// penalty; CharacterStats.For stores the increases in Pools.</summary>
    internal static int? Fixed(IReadOnlyDictionary<uint, int> sources, uint key) =>
        sources.GetValueOrDefault(key) is int value and not 0 ? value : null;

    internal static CharacterStats.ResistanceScaling Modifiers(IReadOnlyDictionary<uint, int> sources)
    {
        int Get(uint key) => sources.GetValueOrDefault(key);
        int all = Get(Stat.AllDamageResistancePlusPct);
        long elemental = (long)all + Get(Stat.ElementalDamageResistancePlusPct);
        int fire = Get(Stat.FireDamageResistancePlusPct);
        long shared = (long)fire * Get(Stat.ModifiersToFireResistanceAlsoApplyToColdLightningResistanceAtPctValue) / 100;
        return new(ActorScale.Saturate(elemental + fire),
            ActorScale.Saturate(elemental + shared + Get(Stat.ColdDamageResistancePlusPct)),
            ActorScale.Saturate(elemental + shared + Get(Stat.LightningDamageResistancePlusPct)),
            all, Get(Stat.ChaosDamageResistanceIsDoubled) != 0);
    }

    public static CharacterStats.Bonus Applied(CharacterStats.Bonus bonus, IReadOnlyDictionary<uint, int> sources,
        int penalty, StatCatalog stats)
    {
        int StatOf(uint name) => name is var key && sources.TryGetValue(key, out int value) ? value : 0;
        int coldRaw = bonus.ColdResistance;
        int lightningRaw = bonus.LightningResistance;
        int fireMax = Math.Min(GameServer.Core.World.DamageModel.MaxResistCap, GameServer.Core.World.DamageModel.DefaultMaxResistance
            + bonus.FireMaxResistance);
        int coldMax = Math.Min(GameServer.Core.World.DamageModel.MaxResistCap, GameServer.Core.World.DamageModel.DefaultMaxResistance
            + bonus.ColdMaxResistance);
        int lightningMax = Math.Min(GameServer.Core.World.DamageModel.MaxResistCap, GameServer.Core.World.DamageModel.DefaultMaxResistance
            + bonus.LightningMaxResistance);
        if (StatOf(Stat.ElementalResistancesAreLimitedByHighestMaximumElementalResistance) != 0)
            fireMax = coldMax = lightningMax = Math.Max(fireMax, Math.Max(coldMax, lightningMax));
        bool tempered = StatOf(Stat.KeystoneTemperedByWar) != 0;
        bool zeroElemental = StatOf(Stat.ZeroElementalResistance) != 0;
        var scaling = Modifiers(sources);
        int Adjust(GameServer.Core.World.DamageType type, int raw) =>
            scaling.Apply(type, ActorScale.Saturate((long)raw + penalty));
        int Tempered(GameServer.Core.World.DamageType type, int raw)
        {
            int adjusted = Adjust(type, raw);
            int code = tempered ? adjusted / 2 : adjusted;
            return !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.Of("overcap_tempered_resistance", code, TemperedInputs, [raw, penalty, tempered ? 1 : 0]), int.MinValue, int.MaxValue);
        }
        int coldForOvercap = Fixed(sources, Stat.ColdDamageResistanceIsPct)
            ?? Tempered(GameServer.Core.World.DamageType.Cold, coldRaw);
        int lightningForOvercap = Fixed(sources, Stat.LightningDamageResistanceIsPct)
            ?? Tempered(GameServer.Core.World.DamageType.Lightning, lightningRaw);
        // Tempered by War halves only Cold and Lightning resistance, never Fire.
        int fireForOvercap = Fixed(sources, Stat.FireDamageResistanceIsPct)
            ?? Adjust(GameServer.Core.World.DamageType.Fire, bonus.FireResistance);
        var derived = zeroElemental ? Derived.None : Increases(coldForOvercap, coldMax,
            Enabled(stats, sources, ColdEvasionFlag), lightningForOvercap, lightningMax,
            Enabled(stats, sources, LightningCritFlag), fireForOvercap, fireMax, Enabled(stats, sources, FireArmourFlag));
        // A forced zero overrides both the uncapped value and any fixed resistance.
        if (StatOf(Stat.ZeroColdResistance) != 0) derived = derived with { EvasionPct = 0 };
        if (StatOf(Stat.ZeroLightningResistance) != 0)
        {
            derived = derived with { CriticalStrikeChancePct = 0 };
            lightningForOvercap = 0;
        }
        if (StatOf(Stat.ZeroFireResistance) != 0) derived = derived with { ArmourPct = 0 };
        else if (!zeroElemental && StatOf(Stat.ArmourIncreasedByXPctOfOvercappedFireResistance) is > 0 and var armourScale)
        {
            int excess = GameServer.Core.World.DamageModel.Overcap(fireForOvercap, fireMax);
            derived = derived with { ArmourPct = ActorScale.Saturate(derived.ArmourPct + (long)excess * armourScale / 100) };
        }
        int manaDivisor = StatOf(Stat.ManaIncreasedPerXOvercappedLightningResistanceChoirOfTheStorm);
        int lightningOvercap = !zeroElemental && manaDivisor > 0
            ? GameServer.Core.World.DamageModel.Overcap(lightningForOvercap, lightningMax) : 0;
        int manaIncrease = !zeroElemental && manaDivisor > 0 ? lightningOvercap / manaDivisor : 0;
        if (Quantities.HasOverrides && !zeroElemental && manaDivisor > 0)
            manaIncrease = (int)Math.Clamp(Quantities.Of("overcap_mana_increase", manaIncrease, ManaIncreaseInputs, [lightningOvercap, manaDivisor]), int.MinValue, int.MaxValue);
        int chaosIncrease = StatOf(Stat.EnergyShieldIncreasedByChaosResistance) == 0
            || StatOf(Stat.ZeroChaosResistance) != 0 ? 0
            : GameServer.Core.World.DamageModel.Capped(Adjust(GameServer.Core.World.DamageType.Chaos, bonus.ChaosResistance),
                GameServer.Core.World.DamageModel.DefaultMaxResistance + bonus.ChaosMaxResistance);
        return bonus with
        {
            ManaPct = ActorScale.Saturate((long)bonus.ManaPct + manaIncrease),
            LightningOvercapManaPct = manaIncrease,
            EnergyShieldPct = ActorScale.Saturate((long)bonus.EnergyShieldPct + chaosIncrease),
            ColdResistance = coldRaw - CharacterStats.BaseResistance,
            LightningResistance = lightningRaw - CharacterStats.BaseResistance,
            FireMaxResistance = fireMax - GameServer.Core.World.DamageModel.DefaultMaxResistance,
            ColdMaxResistance = coldMax - GameServer.Core.World.DamageModel.DefaultMaxResistance,
            LightningMaxResistance = lightningMax - GameServer.Core.World.DamageModel.DefaultMaxResistance,
            ColdOvercapEvasionPct = derived.EvasionPct, LightningOvercapCritPct = derived.CriticalStrikeChancePct,
            FireOvercapArmourPct = derived.ArmourPct
        };
    }

    public static bool IsInput(uint name) => name is ColdEvasionFlag or LightningCritFlag or FireArmourFlag
        or Stat.ArmourIncreasedByXPctOfOvercappedFireResistance
        or Stat.ZeroFireResistance or Stat.ZeroColdResistance or Stat.ZeroLightningResistance
        or ColdAndLightningResistance
        or Stat.FireAndColdDamageResistancePct or Stat.FireAndLightningDamageResistancePct
        or Stat.BaseFireDamageResistancePct or Stat.FireDamageResistancePlusPct or Stat.FireAndChaosDamageResistancePct
        or Stat.BaseColdDamageResistancePct or Stat.BaseLightningDamageResistancePct or Stat.BaseResistAllElementsPct
        or Stat.BaseChaosDamageResistancePct or Stat.BaseMaximumChaosDamageResistancePct
        or Stat.ColdDamageResistancePlusPct or Stat.LightningDamageResistancePlusPct
        or Stat.AllDamageResistancePlusPct or Stat.ElementalDamageResistancePlusPct or Stat.ChaosDamageResistanceIsDoubled
        or Stat.ElementalResistancesAreLimitedByHighestMaximumElementalResistance or Stat.BaseMaximumFireDamageResistancePct
        or Stat.BaseMaximumColdDamageResistancePct or Stat.BaseMaximumLightningDamageResistancePct
        or Stat.AdditionalMaximumAllResistancesPct or Stat.AdditionalMaximumAllElementalResistancesPct
        or Stat.FireDamageResistanceIsPct or Stat.ColdDamageResistanceIsPct or Stat.LightningDamageResistanceIsPct
        or Stat.KeystoneTemperedByWar or Stat.ZeroElementalResistance or Stat.ManaIncreasedPerXOvercappedLightningResistanceChoirOfTheStorm
        or Stat.EnergyShieldIncreasedByChaosResistance or Stat.ZeroChaosResistance;

    /// <summary>Whether a flag stat is set in the passive and item sources.</summary>
    public static bool Enabled(StatCatalog stats, IReadOnlyDictionary<uint, int> sources, uint flag) =>
        sources.TryGetValue(flag, out int value) && value != 0;
}
