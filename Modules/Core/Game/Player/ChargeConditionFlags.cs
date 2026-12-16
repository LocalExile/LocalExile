public static partial class Game
{
    // Each charge type's flag names, made once: built per lookup they were ~20 strings an item-stat lookup.
    static readonly Dictionary<ChargeType, (string None, string YouHaveNone, string Any, string AtMaximum, string AtMax, string AtMinimum)> ChargeFlagNames =
        Charges.Types.ToDictionary(type => type, type => Charges.Name(type) is var name
            ? ($"_while_no_{name}_charges", $"_while_you_have_no_{name}_charges", $"_while_have_any_{name}_charges",
                $"_while_at_maximum_{name}_charges", $"_while_at_max_{name}_charges", $"_while_at_minimum_{name}_charges")
            : default);

    static void SetChargeConditionFlags(Dictionary<string, bool> flags, ChargeType type,
        int effective, int minimum, int maximum, bool converted, bool alive, bool countsAsMaximum = false)
    {
        var names = ChargeFlagNames[type];
        int standard = countsAsMaximum && maximum >= 0 ? maximum : (converted ? 0 : effective);
        flags[names.None] = flags[names.YouHaveNone] = alive && standard == 0;
        flags[names.Any] = alive && standard > 0;
        bool atMax = alive && StandardChargesAtMaximum(effective, maximum, converted, countsAsMaximum);
        flags[names.AtMaximum] = flags[names.AtMax] = atMax;
        flags[names.AtMinimum] = alive && StandardChargesAtMinimum(standard, minimum, maximum, converted);
    }

    // The equipment sum keeps these rolls under their original keys until the wearer's charges are known.
    // Resolve the same condition and targets as player equipment, without borrowing the owner's limits.
    public static bool ApplyMaximumChargeGear(IReadOnlyDictionary<uint, int> gear, Dictionary<uint, int> values,
        Func<ChargeType, int> held, Func<ChargeType, int> maximum, bool guardian) =>
        ApplyMaximumChargeGear(gear, values, held, maximum, guardian, countsAsMaximum: null, mapTarget: null);

    public static bool ApplyMaximumChargeGear(IReadOnlyDictionary<uint, int> gear, Dictionary<uint, int> values,
        Func<ChargeType, int> held, Func<ChargeType, int> maximum, bool guardian,
        Func<ChargeType, bool>? countsAsMaximum, Func<uint, uint>? mapTarget = null)
    {
        Dictionary<string, bool>? flags = null;
        Dictionary<uint, int>? bonuses = null;
        bool watched = false;
        void EnsureFlags()
        {
            if (flags is not null) return;
            flags = new();
            foreach (var type in Charges.Types)
                SetChargeConditionFlags(flags, type, held(type), 0, maximum(type),
                    converted: !guardian && gear.GetValueOrDefault(Charges.ConversionFlag(type)) != 0, alive: true,
                    countsAsMaximum: countsAsMaximum?.Invoke(type) == true);
        }
        void AddBonus(uint stat, int amount)
        {
            if (amount == 0) return;
            uint target = mapTarget is null ? stat : mapTarget(stat);
            bonuses ??= new();
            bonuses[target] = ActorScale.Add(target, bonuses.GetValueOrDefault(target), amount);
        }
        foreach (var (key, raw) in gear)
        {
            if (raw == 0) continue;
            if (key == Stat.AttacksChanceToPoisonPctOnMaxFrenzyCharges)
            {
                watched = true;
                if (guardian) continue;
                int maxFrenzy = maximum(ChargeType.Frenzy);
                int effectiveFrenzy = countsAsMaximum?.Invoke(ChargeType.Frenzy) == true && maxFrenzy >= 0
                    ? maxFrenzy : held(ChargeType.Frenzy);
                if (maxFrenzy > 0 && effectiveFrenzy >= maxFrenzy)
                    AddBonus(Stat.ChanceToPoisonOnHitWithAttacksPct, raw);
                continue;
            }
            if (Stats.Name(key) is not { } name || !name.Contains("_while_at_max", StringComparison.Ordinal)
                || !name.Contains("_charges", StringComparison.Ordinal)) continue;
            // Guardian shock immunity already has dedicated handling in GolemModifiers.
            if (guardian && key == Stat.CannotBeShockedWhileAtMaximumEnduranceCharges)
                continue;
            watched = true;
            EnsureFlags();
            if (key == Stat.CannotBeStunnedWhileAtMaxEnduranceCharges)
            {
                if (flags![ChargeFlagNames[ChargeType.Endurance].AtMax]) AddBonus(Stat.BaseCannotBeStunned, 1);
                continue;
            }
            if (key == Stat.GainVaalPactWhileAtMaximumEnduranceCharges)
            {
                if (flags![ChargeFlagNames[ChargeType.Endurance].AtMax]) AddBonus(Stat.KeystoneVaalPact, 1);
                continue;
            }
            if (key == Stat.GainMindOverMatterWhileAtMaximumPowerCharges)
            {
                if (flags![ChargeFlagNames[ChargeType.Power].AtMax]) AddBonus(Stat.KeystoneManaShield, 1);
                continue;
            }
            var subject = new StatConditions.Subject(Flags: flags);
            var state = StatConditions.Of(name, subject);
            if (state != StatConditions.State.Holds) continue;
            int amount = StatConditions.Counted(name, raw, state, subject, Stats.Has, out var targets);
            if (targets is null) continue;
            foreach (string target in targets)
                if (Stats.Key(target) is uint stat && stat != key)
                    AddBonus(stat, amount);
        }
        // A mercenary reads and writes the same dictionary.
        if (bonuses is not null)
            foreach (var (key, amount) in bonuses)
                values[key] = ActorScale.Add(key, values.GetValueOrDefault(key), amount);
        return watched;
    }

    public static bool HasItemChargeEffects(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(ItemChargeDefences.ElementalAvoidPerFrenzy) != 0
        || stats.GetValueOrDefault(ItemChargeDefences.ElementalHitTakenPerEndurance) != 0
        || stats.GetValueOrDefault(ItemChargeDamage.TakenPerFrenzy) != 0
        || stats.GetValueOrDefault(ItemChargeDamage.AttackElementalPerPower) != 0;

    public static bool StandardChargesAtMaximum(int effective, int maximum, bool converted, bool countsAsMaximum) =>
        maximum >= 0 && (countsAsMaximum && maximum > 0 || !converted && effective >= maximum);

    static bool StandardChargesAtMinimum(int standard, int minimum, int maximum, bool converted) =>
        maximum >= 0 && standard <= (converted ? 0 : minimum);

    static Dictionary<string, bool> RequalifyChargeConditions(Player player,
        IReadOnlyDictionary<string, bool> captured, IReadOnlyDictionary<uint, int> sources)
    {
        // A copy to requalify, not a read: copying a recorded map would mark every flag read.
        var flags = captured is ReadFlags recorded ? recorded.CopyUnrecorded() : new Dictionary<string, bool>(captured);
        int Get(uint key) => sources.GetValueOrDefault(key);
        var state = ChargesOf(player).State;
        Func<uint, int> get = Get;   // one delegate for the three types: every stat lookup comes here
        foreach (var type in Charges.Types)
        {
            var limits = ChargeMaxima.LimitsOf(type, get, state.Held(type));
            SetChargeConditionFlags(flags, type, state.Effective(type, limits), limits.Minimum, limits.Maximum,
                Get(Charges.ConversionFlag(type)) != 0, player.PlayerLife > 0, ChargeScaling.CountsAsMaximum(type, get));
        }
        return flags;
    }
}
