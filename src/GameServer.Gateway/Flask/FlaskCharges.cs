using GameServer.Core.Protocol.Instance;

/// <summary>
/// A flask's charges with its mods and the character's (Agents/docs/protocol/13-items.md §8b): how many a use takes and
/// how many it holds, and how flasks gain them. Path of Building Item.lua: charges used = floor(base × (1 + the flask's
/// local_charges_used_+%)), then the character's flask_charges_used_+% multiplies it; maximum = base +
/// local_extra_max_charges. Gains follow poewiki (Flask, "Flask charges"): kills by rarity, increased flask charges
/// gained and the flask's increased charge recovery multiplying, partial charges kept, crits with one shared cooldown.
/// </summary>
public static class FlaskCharges
{
    /// <summary>Game_FLASK_CHARGES=full: the old shortcut for local play, every kill fills every flask and a flask put on
    /// the bar keeps its charges. Otherwise (default) the game's rules.</summary>
    public static bool FullShortcut => Environment.GetEnvironmentVariable("Game_FLASK_CHARGES") == "full";

    /// <summary>A flask put on the flask bar: in a hostile area (not a town or a hideout) it has no charges (poewiki: "If a
    /// player equips a flask within a hostile area, the flask has zero active charges by default"); Game_FLASK_CHARGES=full
    /// keeps them.</summary>
    public static Item WhenEquipped(Item flask, bool safeArea) =>
        FullShortcut || safeArea || flask.Charges == 0 ? flask : flask with { Charges = 0 };

    /// <summary>A flask put on the flask bar: in a hostile area it starts at zero charges (unless
    /// <see cref="FullShortcut"/> is set); in a town or hideout with <paramref name="refillInSafeArea"/> enabled
    /// it refills up to <paramref name="maxCharges"/>.</summary>
    public static Item WhenEquipped(Item flask, bool safeArea, int maxCharges, bool refillInSafeArea) =>
        safeArea
            ? (refillInSafeArea && maxCharges > flask.Charges ? flask with { Charges = maxCharges } : flask)
            : WhenEquipped(flask, safeArea: false);

    /// <summary>What a normal monster's kill gives (poewiki: "a normal monster grants 1 charge").</summary>
    public const double KillBase = 1;

    /// <summary>The charges a kill gives every flask: <see cref="KillBase"/> × (1 + the monster rarity mod's
    /// monster_slain_flask_charges_granted_+%: Mods.dat MonsterMagic6 +250, MonsterRare6 +500, MonsterUnique6 +1000),
    /// 1 / 3.5 / 6 / 11 as poewiki gives them. Acts 6 to 10 and maps give fewer (poewiki), by an amount the tables do not
    /// have: not applied.</summary>
    public static double KillCharges(MonsterRarity rarity, ModCatalog mods) =>
        KillCharges(rarity, mods, 0);

    static readonly string[] s_flaskKillChargesInputs = ["kill_base", "rarity_increase", "granted_pct"];
    static readonly string[] s_flaskChargeGainMultiplierInputs = ["character_gained", "area_increase", "local_added"];
    static readonly string[] s_flaskMaxChargesInputs = ["base_max", "local_extra"];
    static readonly string[] s_flaskChargesPerUseInputs = ["base_used", "local_used", "character_used"];

    public static double KillCharges(MonsterRarity rarity, ModCatalog mods, int grantedPct) =>
        KillCharges(rarity, mods, grantedPct, 0);

    /// <param name="speciesPct">The monster variety's own <see cref="SpeciesKillIncrease"/>: the same stat as the
    /// rarity mod's, so the two add.</param>
    public static double KillCharges(MonsterRarity rarity, ModCatalog mods, int grantedPct, int speciesPct)
    {
        int rarityIncrease = (rarity == MonsterRarity.Normal ? 0 : RarityIncrease(rarity, mods)) + speciesPct;
        double code = KillBase * (100 + rarityIncrease) / 100.0 * Math.Max(0, 100.0 + grantedPct) / 100.0;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("flask_kill_charges", code, s_flaskKillChargesInputs, [KillBase, rarityIncrease, grantedPct]);
    }

    /// <summary>A variety's own increase from monster_slain_flask_charges_granted_+% on its Mods.dat rows
    /// (KaomArcherEmerge +200, the Elder guardians' minions +100 and +150). The two negative rows (TalismanT2Rat -95,
    /// ElderGuardian3Clone -700) are not applied.</summary>
    public static int SpeciesKillIncrease(IReadOnlyList<int> rows, ModCatalog mods)
    {
        int pct = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            if (mods.Row(rows[i]) is not { } mod) continue;
            for (int s = 0; s < mod.Stats.Count; s++)
                if (mod.Stats[s].Id == Stat.MonsterSlainFlaskChargesGrantedPlusPct)
                    pct += Math.Max(0, mod.Stats[s].Min);
        }
        return pct;
    }

    static int RarityIncrease(MonsterRarity rarity, ModCatalog mods) =>
        mods.ById($"Monster{rarity}6")?.Stats.FirstOrDefault(s => s.Id == Stat.MonsterSlainFlaskChargesGrantedPlusPct)?.Min ?? 0;

    /// <summary>The native raw increased-charge source, including the current ordinary belt/passive modifiers, resolved
    /// into the virtual value the refill calculation reads. Call once on raw character sources, before final developer
    /// replacements: an explicitly set virtual zero must remain zero.</summary>
    public static List<(uint Stat, int Value)> GainStats(Func<uint, int> character) =>
        [(Stat.FlaskChargesGainedPlusPct, (int)Math.Clamp((long)character(Stat.FlaskChargesGainedPlusPct)
            + character(Stat.ChargesGainedPlusPct), int.MinValue, int.MaxValue))];

    /// <summary>How much more a flask gains from any source: (1 + the character's flask_charges_gained_+%) × (1 + the
    /// flask's local_charges_added_+%, "increased Charge Recovery"); poewiki: these "stack multiplicatively".</summary>
    public static double GainMultiplier(IReadOnlyDictionary<uint, int> local, Func<uint, int> character, int areaIncrease = 0)
    {
        int charGained = character(Stat.FlaskChargesGainedPlusPct);
        int localAdded = local.GetValueOrDefault(Stat.LocalChargesAddedPlusPct);
        double code = Math.Max(0, 100.0 + charGained + areaIncrease) / 100.0 * Math.Max(0, 100.0 + localAdded) / 100.0;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("flask_charge_gain_multiplier", code, s_flaskChargeGainMultiplierInputs,
                [charGained, areaIncrease, localAdded]);
    }

    /// <summary>The cooldown shared by every "gain a flask charge on critical strike" effect: 0.1 s, which the game's
    /// 0.033 s server frames make 0.132 s (poewiki); not affected by cooldown recovery.</summary>
    public const double CritCooldown = 0.132;

    /// <summary>The character's charges for dealing a critical strike: <paramref name="Chance"/>, "#% chance to gain a
    /// Flask Charge when you deal a Critical Strike" (gain_flask_chance_on_crit_%), and <paramref name="Sure"/>, "Gain #
    /// Flask Charges when you deal a Critical Strike" (recharge_flasks_on_crit, and
    /// recharge_flasks_on_crit_while_affected_by_precision while Precision runs). Charge gains for taking a critical strike
    /// are resolved by the incoming hit handler.</summary>
    public static (int Chance, int Sure) CritSources(Func<uint, int> character, bool precision) =>
        (character(Stat.GainFlaskChanceOnCritPct),
         ActorScale.Saturate((long)character(Stat.RechargeFlasksOnCrit) + (precision ? character(Stat.RechargeFlasksOnCritWhileAffectedByPrecision) : 0)));

    /// <summary>What a critical strike the player deals gives the flasks (<paramref name="flasks"/>: each flask's id, its
    /// own "#% chance to gain a Flask Charge when you deal a Critical Strike" and whether it is full).
    /// One eligible flask receives the local charge and any charges from <see cref="CritSources"/>.
    /// Nothing while
    /// the shared cooldown runs (<see cref="Carry.TryCrit"/>, which starts it only when some source exists).
    /// <paramref name="roll"/>: a number below its argument.</summary>
    public static Dictionary<uint, double> OnCrit(IReadOnlyList<(uint Id, int Chance, bool Full)> flasks,
        (int Chance, int Sure) character, Carry carry, double now, Func<int, int> roll)
    {
        bool charSource = character.Chance > 0 || character.Sure > 0;
        bool hasEligible = false;
        for (int i = 0; i < flasks.Count; i++)
        {
            var f = flasks[i];
            if (!f.Full && (charSource || f.Chance > 0)) { hasEligible = true; break; }
        }
        if (!hasEligible || !carry.TryCrit(now)) return [];
        uint? localRecipient = null, firstEligible = null;
        long localCharges = 0;
        for (int i = 0; i < flasks.Count; i++)
        {
            var f = flasks[i];
            if (f.Full) continue;
            firstEligible ??= f.Id;
            if (f.Chance > 0 && roll(100) < f.Chance)
            {
                localRecipient = f.Id;
                localCharges = 1;
                break;
            }
        }
        return FinishCrit(localRecipient, localCharges, firstEligible, character, roll);
    }

    public static Dictionary<uint, double> OnCrit(
        IReadOnlyList<(uint Id, int Chance, int Sure, bool Full, bool TriggerFull)> flasks,
        (int Chance, int Sure) character, Carry carry, double now, Func<int, int> roll)
    {
        bool charSource = character.Chance > 0 || character.Sure > 0;
        bool hasNonFull = false, hasTriggerFull = false;
        for (int i = 0; i < flasks.Count; i++)
        {
            var f = flasks[i];
            if (!charSource && f.Chance <= 0 && f.Sure <= 0) continue;
            if (!f.Full) { hasNonFull = true; break; }
            if (f.TriggerFull) hasTriggerFull = true;
        }
        if ((!hasNonFull && !hasTriggerFull) || !carry.TryCrit(now)) return [];
        uint? localRecipient = null, firstEligible = null;
        long localCharges = 0;
        if (hasNonFull)
        {
            for (int i = 0; i < flasks.Count; i++)
            {
                var f = flasks[i];
                if (f.Full) continue;
                firstEligible ??= f.Id;
                long gain = (f.Chance > 0 && roll(100) < f.Chance ? 1L : 0) + Math.Max(0, f.Sure);
                if (gain > 0)
                {
                    localRecipient = f.Id;
                    localCharges = gain;
                    break;
                }
            }
        }
        if (localRecipient is uint nonFullId)
            return FinishCrit(nonFullId, localCharges, firstEligible, character, roll);
        long charCharges = (character.Chance > 0 && roll(100) < character.Chance ? 1L : 0)
            + Math.Max(0, character.Sure);
        if (charCharges > 0 && firstEligible is uint nonFullFallback)
            return new Dictionary<uint, double> { [nonFullFallback] = charCharges };
        for (int i = 0; i < flasks.Count; i++)
        {
            var f = flasks[i];
            if (!f.Full || !f.TriggerFull) continue;
            firstEligible ??= f.Id;
            long gain = (f.Chance > 0 && roll(100) < f.Chance ? 1L : 0) + Math.Max(0, f.Sure);
            if (gain > 0)
                return new Dictionary<uint, double> { [f.Id] = gain + charCharges };
        }
        return charCharges > 0 && firstEligible is uint fullFallback
            ? new Dictionary<uint, double> { [fullFallback] = charCharges }
            : [];
    }

    public static Dictionary<uint, double> OnCrit(IReadOnlyList<(uint Id, int Chance, int Sure, bool Full)> flasks,
        (int Chance, int Sure) character, Carry carry, double now, Func<int, int> roll)
    {
        bool charSource = character.Chance > 0 || character.Sure > 0;
        bool hasEligible = false;
        for (int i = 0; i < flasks.Count; i++)
        {
            var f = flasks[i];
            if (!f.Full && (charSource || f.Chance > 0 || f.Sure > 0)) { hasEligible = true; break; }
        }
        if (!hasEligible || !carry.TryCrit(now)) return [];
        uint? localRecipient = null, firstEligible = null;
        long localCharges = 0;
        for (int i = 0; i < flasks.Count; i++)
        {
            var f = flasks[i];
            if (f.Full) continue;
            firstEligible ??= f.Id;
            long gain = (f.Chance > 0 && roll(100) < f.Chance ? 1L : 0) + Math.Max(0, f.Sure);
            if (gain > 0)
            {
                localRecipient = f.Id;
                localCharges = gain;
                break;
            }
        }
        return FinishCrit(localRecipient, localCharges, firstEligible, character, roll);
    }

    static Dictionary<uint, double> FinishCrit(uint? localRecipient, long localCharges, uint? firstEligible,
        (int Chance, int Sure) character, Func<int, int> roll)
    {
        var gains = new Dictionary<uint, double>();
        long charges = (character.Chance > 0 && roll(100) < character.Chance ? 1L : 0) + Math.Max(0, character.Sure);
        if (localRecipient is uint localId) gains[localId] = localCharges + charges;
        else if (charges > 0 && firstEligible is uint id) gains[id] = charges;
        return gains;
    }

    /// <summary>What a flask gains every 3 seconds from the character's stats: flask_charges_recovered_per_3_seconds (every
    /// flask), utility_flask_charges_recovered_per_3_seconds, life_flask_charges_recovered_per_3_seconds (and
    /// life_flask_charges_recovered_per_3_seconds_on_low_life on low life), mana_flasks_gain_X_charges_every_3_seconds.</summary>
    public static int PerThreeSeconds(Func<uint, int> character, bool life, bool mana, bool utility, bool lowLife) =>
        ActorScale.Saturate((long)character(Stat.FlaskChargesRecoveredPer3Seconds)
        + (utility ? character(Stat.UtilityFlaskChargesRecoveredPer3Seconds) : 0)
        + (life ? (long)character(Stat.LifeFlaskChargesRecoveredPer3Seconds) + (lowLife ? character(Stat.LifeFlaskChargesRecoveredPer3SecondsOnLowLife) : 0) : 0)
        + (mana ? character(Stat.ManaFlasksGainXChargesEvery3Seconds) : 0));

    /// <summary>The partial charges of one connection's flasks (poewiki: "tracked with at least two decimals") and when a
    /// crit last gave a charge.</summary>
    public sealed class Carry
    {
        readonly Dictionary<uint, double> _partial = [];
        readonly Lock _lock = new();
        double _lastCrit = double.NegativeInfinity;

        /// <summary>Adds <paramref name="charges"/> to the flask's partial charges: the whole charges to give it now (the
        /// rest, to two decimals, is kept for the next gain).</summary>
        public int Take(uint flask, double charges)
        {
            lock (_lock)
            {
                double total = Math.Round(_partial.GetValueOrDefault(flask) + charges, 2);
                double whole = Math.Floor(total);
                _partial[flask] = Math.Round(total - whole, 2);
                return (int)Math.Min(whole, int.MaxValue);
            }
        }

        public void ClearPartial(uint flask)
        {
            lock (_lock) _partial.Remove(flask);
        }

        /// <summary>The partial charges a flask holds.</summary>
        public double Partial(uint flask)
        {
            lock (_lock) return _partial.GetValueOrDefault(flask);
        }

        /// <summary>Whether the shared cooldown is over at <paramref name="now"/> (a cheap look before the character's stats
        /// are worked out; <see cref="TryCrit"/> starts it).</summary>
        public bool CritReady(double now)
        {
            lock (_lock) return now - _lastCrit >= CritCooldown - 1e-9;
        }

        /// <summary>Whether a crit at <paramref name="now"/> may give a charge (the shared cooldown is over); if so, the
        /// cooldown starts.</summary>
        public bool TryCrit(double now)
        {
            lock (_lock)
            {
                if (now - _lastCrit < CritCooldown - 1e-9) return false;   // clock seconds are doubles
                _lastCrit = now;
                return true;
            }
        }
    }

    /// <summary>Whether a flask use consumes its charges (<c>flasks_%_chance_to_not_consume_charges</c>).</summary>
    public static bool ShouldConsumeCharges(Func<uint, int> character, Random random) =>
        !GameServer.Core.World.RandomRolls.Chance(character(Stat.FlasksPctChanceToNotConsumeCharges), 100, random);

    /// <summary>The flask's charges per use and maximum with its local mods (<paramref name="local"/>, by Stats.dat Id)
    /// and the character's stats (<paramref name="character"/>; null: none, e.g. for refills, which only need the
    /// maximum).</summary>
    public static Flasks.Flask Of(Flasks.Flask type, IReadOnlyDictionary<uint, int> local, Func<uint, int>? character = null)
    {
        bool hasOverrides = Quantities.HasOverrides;
        int localExtra = local.GetValueOrDefault(Stat.LocalExtraMaxCharges);
        int maxCharges = Math.Max(1, ActorScale.Saturate((long)type.MaxCharges + localExtra));
        if (hasOverrides)
            maxCharges = (int)Math.Clamp(Quantities.OfDouble("flask_max_charges", maxCharges, s_flaskMaxChargesInputs,
                [type.MaxCharges, localExtra]), 1, int.MaxValue);
        int perUse;
        if (local.GetValueOrDefault(Stat.LocalFlaskConsumesMaxChargesOnUse) != 0)
            perUse = maxCharges;
        else
        {
            int localUsed = local.GetValueOrDefault(Stat.LocalChargesUsedPlusPct);
            int charUsed = character?.Invoke(Stat.FlaskChargesUsedPlusPct) ?? 0;
            double localCost = Math.Floor(type.ChargesPerUse * Math.Max(0, 100d + localUsed) / 100);
            perUse = (int)Math.Clamp(Math.Floor(localCost * Math.Max(0, 100d + charUsed) / 100), 0, int.MaxValue);
            if (hasOverrides)
                perUse = (int)Math.Clamp(Quantities.OfDouble("flask_charges_per_use", perUse, s_flaskChargesPerUseInputs,
                    [type.ChargesPerUse, localUsed, charUsed]), 0, int.MaxValue);
        }
        return type with
        {
            ChargesPerUse = Math.Max(0, perUse),
            MaxCharges = maxCharges,
        };
    }
}
