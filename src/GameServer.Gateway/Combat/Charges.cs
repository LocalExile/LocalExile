/// <summary>The three standard charges every character can hold (issue #237).</summary>
public enum ChargeType { Endurance, Frenzy, Power }

/// <summary>
/// Endurance, Frenzy and Power charges: how many a character can hold, for how long, and how they are gained, refreshed,
/// expired and lost. The rules, from the Charge page of the wiki (Mark_GGG's base duration) and Path of Building's
/// CalcSetup/CalcPerform:
/// <list type="bullet">
/// <item>a charge lasts 10 seconds (<see cref="BaseDurationMs"/>), raised by the general and the type's own increased
/// charge duration (<see cref="LimitsOf"/>);</item>
/// <item>gaining a charge resets the duration of every charge of that type, also at the maximum, where no charge is
/// added; when the duration runs out all charges of the type expire together;</item>
/// <item>the maximum is <see cref="ChargePanelStats"/>' (3 from Character.ot plus the maximum-charge mods); minimum
/// charges are always held, and the maximum wins over the minimum (−2 maximum and +2 minimum leave 1);</item>
/// <item>death takes every charge (BuffDefinitions <c>CancelOnDeath</c> on <c>endurance_charge</c>,
/// <c>frenzy_charge</c>, <c>power_charge</c>).</item>
/// </list>
/// Times are the connection's game clock in seconds (it stops while the game is paused). The state is not thread-safe:
/// the Gateway keeps it in the area's frame.
/// </summary>
public static class Charges
{
    /// <summary>A charge's base duration: 10 seconds (wiki "Charge", Mark_GGG 2013; Path of Building CalcSetup's
    /// <c>ChargeDuration</c> BASE 10). No game table holds it.</summary>
    public const int BaseDurationMs = 10_000;

    public static readonly ChargeType[] Types = [ChargeType.Endurance, ChargeType.Frenzy, ChargeType.Power];

    /// <summary>The type's word in stat ids: <c>endurance</c>, <c>frenzy</c>, <c>power</c>.</summary>
    public static string Name(ChargeType type) => type switch
    {
        ChargeType.Endurance => "endurance",
        ChargeType.Frenzy => "frenzy",
        ChargeType.Power => "power",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static ChargeType? Parse(string text) => text.ToLowerInvariant() switch
    {
        "endurance" or "e" or "str" or "brutal" => ChargeType.Endurance,
        "frenzy" or "f" or "dex" or "affliction" => ChargeType.Frenzy,
        "power" or "p" or "int" or "absorption" => ChargeType.Power,
        _ => null,
    };

    /// <summary>The special charge a type's charges become under its conversion flag: <c>brutal</c> for Endurance,
    /// <c>affliction</c> for Frenzy, <c>absorption</c> for Power (the three Domain 1 unique mods
    /// <c>Gain*ChargesInsteadOf*Unique__1</c>).</summary>
    public static string SpecialName(ChargeType type) => type switch
    {
        ChargeType.Endurance => "brutal",
        ChargeType.Frenzy => "affliction",
        ChargeType.Power => "absorption",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>"Gain Brutal Charges instead of Endurance Charges": <c>gain_brutal_charges_instead_of_endurance_charges</c>
    /// and the Frenzy and Power ones. While the flag is held, every charge of the type the character gains or holds is
    /// one of the special type (pinned PoB CalcPerform: the special count takes the standard count, which becomes 0), with
    /// the special type's effects and HUD buff instead of the standard ones; the held state, limits and gains are the
    /// standard type's.</summary>
    public static uint ConversionFlag(ChargeType type) => ConversionFlags[Index(type)];

    // The per-type stat names, built once: every stat snapshot asks for them (Agents/docs/dev/character-stat-lifecycle.md).
    static readonly uint[] ConversionFlags = [.. Types.Select(t => Stat.Of($"gain_{SpecialName(t)}_charges_instead_of_{Name(t)}_charges"))];
    static readonly uint[] MinimumConversionFlags =
        [.. Types.Select(t => Stat.Of($"modifiers_to_minimum_{Name(t)}_charges_instead_apply_to_{SpecialName(t)}_charges"))];
    static readonly uint[] VirtualMaximums = [.. Types.Select(t => Stat.Of($"virtual_maximum_{Name(t)}_charges"))];
    static readonly uint[] BaseMinimums = [.. Types.Select(t => Stat.Of($"base_minimum_{Name(t)}_charges"))];

    // Types[i] is the ChargeType i; anything else throws as Name does.
    static int Index(ChargeType type) => type is ChargeType.Endurance or ChargeType.Frenzy or ChargeType.Power
        ? (int)type : throw new ArgumentOutOfRangeException(nameof(type));

    /// <summary>"Modifiers to Minimum Endurance Charges instead apply to Brutal Charges":
    /// <c>modifiers_to_minimum_endurance_charges_instead_apply_to_brutal_charges</c> and the other two. The minimum then
    /// shows on the special type's row.</summary>
    public static uint MinimumConversionFlag(ChargeType type) => MinimumConversionFlags[Index(type)];

    /// <summary>Whether the type's charges are the special type's now (<paramref name="get"/>: the character's stats).</summary>
    public static bool Converted(ChargeType type, Func<uint, int> get) => get(ConversionFlag(type)) != 0;

    /// <summary>The word for the charges the character holds of a type: the special name under the conversion flag.</summary>
    public static string Label(ChargeType type, bool converted) => converted ? SpecialName(type) : Name(type);

    /// <summary>What a type allows now: its maximum, its minimum (already capped by the maximum) and how long a gained
    /// charge lasts, in milliseconds.</summary>
    public readonly record struct Limits(int Maximum, int Minimum, int DurationMs);

    /// <summary>
    /// The type's limits from the character's stats (<paramref name="get"/>: by Stats.dat Id, 0 when absent).
    /// Maximum: <see cref="ChargePanelStats.Compute"/>. Minimum: <c>base_minimum_*_charges</c> and
    /// <c>minimum_frenzy_power_endurance_charges</c>, at most the maximum. Duration: 10 s × (1 + increased / 100) ×
    /// (1 + more / 100), increased being <c>charge_duration_+%</c>, <c>base_charge_duration_+%</c> and the type's own
    /// stat (<c>endurance_charge_duration_+%</c>, <c>base_frenzy_charge_duration_+%</c>, <c>power_charge_duration_+%</c>:
    /// the stats the panel's duration rows sum, PanelStats) plus <c>frenzy_charge_duration_+%_per_frenzy_charge</c> ×
    /// the frenzy charges held after the gain (<paramref name="held"/>); more is <c>power_charge_duration_+%_final</c>.
    /// Path of Building floors the result to whole seconds for its display; the game counts milliseconds, so this
    /// floors to milliseconds. <paramref name="maximum"/>: the caller's maximum instead of the panel's (a module that
    /// completes the maxima further).
    /// </summary>
    static readonly string[] MinimumInputs = ["base_min", "all_min", "maximum"];
    static readonly string[] DurationInputs = ["increased", "more"];

    public static Limits LimitsOf(ChargeType type, Func<uint, int> get, int held = 0, int? maximum = null)
    {
        maximum ??= PanelMaximum(type, get);
        int baseMin = get(BaseMinimums[Index(type)]), allMin = get(Stat.MinimumFrenzyPowerEnduranceCharges);
        int minimum = Math.Clamp(baseMin + allMin, 0, maximum.Value);
        if (Quantities.HasOverrides)
            minimum = (int)Math.Clamp(Quantities.Of("charge_minimum_clamped", minimum, MinimumInputs, [baseMin, allMin, maximum.Value]), 0, maximum.Value);
        int increased = get(Stat.ChargeDurationPlusPct) + get(Stat.BaseChargeDurationPlusPct) + type switch
        {
            ChargeType.Endurance => get(Stat.EnduranceChargeDurationPlusPct),
            ChargeType.Frenzy => get(Stat.BaseFrenzyChargeDurationPlusPct) + get(Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge) * held,
            _ => get(Stat.PowerChargeDurationPlusPct),
        };
        int more = type == ChargeType.Power ? get(Stat.PowerChargeDurationPlusPctFinal) : 0;
        double ms = BaseDurationMs * Math.Max(0, 100 + increased) / 100.0 * Math.Max(0, 100 + more) / 100.0;
        if (Quantities.HasOverrides) ms = Quantities.OfDouble("charge_duration_ms", ms, DurationInputs, [increased, more]);
        return new(maximum.Value, minimum, (int)Math.Clamp(Math.Floor(ms), 0, int.MaxValue));
    }

    // The panel's maximum of one type, without a lambda: LimitsOf runs on every stat lookup's condition flags.
    static int PanelMaximum(ChargeType type, Func<uint, int> get)
    {
        uint virtualMaximum = VirtualMaximums[Index(type)];
        foreach (var (stat, value) in ChargePanelStats.Compute(get))
            if (stat == virtualMaximum) return value;
        throw new InvalidOperationException(virtualMaximum.ToString());
    }

    /// <summary>One type's charges as an area change hands them on: how many were held and how much of their duration was
    /// left (seconds). <paramref name="Brine"/>: the Brine Charges, held beside the Endurance ones.</summary>
    public readonly record struct Carried(ChargeType Type, int Held, double Remaining, bool Brine = false)
    {
        public Carried(ChargeType type, int held, double remaining) : this(type, held, remaining, false) { }
        public string Label => Brine ? "brine" : Name(Type);
    }

    /// <summary>A charge buff's count, original deadline, native instance and converted type.</summary>
    public readonly record struct Shown(int Count, double ExpiresAt, ushort Buff, bool Converted = false);

    /// <summary>
    /// The charges a character holds: per type the number gained (on top of nothing: the minimum is added by
    /// <see cref="Effective"/>, not stored) and when they expire. Gaining refreshes the expiry of the whole type;
    /// expiring removes every gained charge of the type at once.
    /// </summary>
    public sealed class State
    {
        public readonly Shown[] Presented = new Shown[3];
        public readonly BrineCharges Brine = new();
        private readonly int[] held = new int[3];
        private readonly double[] expiresAt = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
        double expiryRate = 1;
        public double ExpiryRate => expiryRate;
        public void SetExpiryRate(double now, double rate)
        {
            Expire(now);
            rate = Math.Max(.25, rate);
            for (int i = 0; i < expiresAt.Length; i++)
                expiresAt[i] = RecipientEffectTime.RetimedDeadline(expiresAt[i], now, expiryRate, rate);
            Brine.Retime(now, expiryRate, rate);
            expiryRate = rate;
        }

        /// <summary>The charges gained and not expired yet (without the minimum).</summary>
        public int Held(ChargeType type) => held[(int)type];

        /// <summary>When the type's charges expire (game clock seconds); −∞ when none are held.</summary>
        public double ExpiresAt(ChargeType type) => expiresAt[(int)type];

        /// <summary>The seconds left before the type expires, 0 when none are held.</summary>
        public double Remaining(ChargeType type, double now) => held[(int)type] > 0 ? Math.Max(0, expiresAt[(int)type] - now) : 0;

        public bool Extend(ChargeType type, double now, double seconds)
        {
            int i = (int)type;
            if (held[i] <= 0 || expiresAt[i] <= now || !(seconds > 0) || !double.IsFinite(seconds)) return false;
            expiresAt[i] += seconds / expiryRate;
            return true;
        }

        /// <summary>The charges the character has: the gained ones, at least the minimum, at most the maximum
        /// (Path of Building: max(charges, min(maximum, minimum))).</summary>
        public int Effective(ChargeType type, Limits limits) =>
            Math.Clamp(Math.Max(held[(int)type], limits.Minimum), 0, Math.Max(0, limits.Maximum));

        /// <summary>When a type's minimum decreases (e.g. swapping out or unequipping a minimum-charges item),
        /// converts the previously held minimum charges into timed held charges clamped to the new maximum.</summary>
        public bool PreserveDroppedMinimum(ChargeType type, Limits previous, Limits current, double now)
        {
            if (current.Minimum >= previous.Minimum) return false;
            int i = (int)type;
            int liveHeld = held[i] > 0 && now < expiresAt[i] ? held[i] : 0;
            int droppedMinimum = Math.Clamp(Math.Min(previous.Minimum, Math.Max(0, previous.Maximum)), 0, Math.Max(0, current.Maximum));
            // Charges still guaranteed by the new minimum (e.g. Max dropped 4->3 while base min >= 4) must not
            // become timed charges, and already-strictly-higher timed stacks are untouched.
            if (droppedMinimum <= current.Minimum || liveHeld > droppedMinimum) return false;
            double deadline = now + current.DurationMs / 1000.0 / expiryRate;
            if (liveHeld == droppedMinimum && double.IsFinite(expiresAt[i]) && expiresAt[i] >= deadline) return false;
            held[i] = droppedMinimum;
            expiresAt[i] = liveHeld > 0 && double.IsFinite(expiresAt[i]) ? Math.Max(expiresAt[i], deadline) : deadline;
            return true;
        }

        /// <summary>
        /// Gains <paramref name="count"/> charges of a type at <paramref name="now"/>: added on top of the charges the
        /// character has (the minimum ones count), up to the maximum, and the duration of all of them starts again, at the
        /// maximum too. With a maximum of 0 nothing is gained. <paramref name="toMaximum"/>: "you instead gain up to
        /// maximum" charges. Returns the effective count before and after.
        /// </summary>
        public (int Before, int After) Gain(ChargeType type, int count, double now, Limits limits, bool toMaximum = false)
        {
            int before = Effective(type, limits);
            if (count <= 0 || limits.Maximum <= 0) return (before, before);
            int i = (int)type;
            held[i] = toMaximum ? limits.Maximum : Math.Min(limits.Maximum, before + count);
            expiresAt[i] = now + limits.DurationMs / 1000.0 / expiryRate;
            return (before, Effective(type, limits));
        }

        /// <summary>
        /// Loses <paramref name="count"/> charges of a type (Replica Fragility, Replica Pacifism and Replica
        /// Powerlessness take one each second): the gained ones go first, never below the minimum the character keeps.
        /// The duration of what is left stays as it was. Returns the effective count before and after.
        /// </summary>
        public (int Before, int After) Lose(ChargeType type, int count, Limits limits)
        {
            int before = Effective(type, limits);
            // A raised minimum can exceed the timed count. Never turn that floor into held charges.
            int minimum = Math.Max(0, limits.Minimum);
            if (count <= 0 || before <= minimum) return (before, before);
            int i = (int)type;
            int after = Math.Max(minimum, before - count);
            held[i] = after > minimum ? after : 0;
            if (held[i] == 0) expiresAt[i] = double.NegativeInfinity;
            return (before, after);
        }

        /// <summary>Sets a type's charges directly (the /charges command): <paramref name="count"/> held, lasting their
        /// full duration from now. 0 removes them.</summary>
        public void Set(ChargeType type, int count, double now, Limits limits)
        {
            int i = (int)type;
            held[i] = Math.Clamp(count, 0, Math.Max(0, limits.Maximum));
            expiresAt[i] = held[i] > 0 ? now + limits.DurationMs / 1000.0 / expiryRate : double.NegativeInfinity;
        }

        /// <summary>The types whose duration ran out by <paramref name="now"/>: all their gained charges go at once (the
        /// minimum stays).</summary>
        public List<ChargeType> Expire(double now)
        {
            var expired = new List<ChargeType>();
            foreach (var type in Charges.Types)
            {
                int i = (int)type;
                if (held[i] > 0 && now >= expiresAt[i])
                {
                    held[i] = 0;
                    expiresAt[i] = double.NegativeInfinity;
                    expired.Add(type);
                }
            }
            return expired;
        }

        /// <summary>Keeps a type within a maximum that went down (an item taken off): the charges above it are lost.</summary>
        public bool Clamp(ChargeType type, Limits limits)
        {
            int i = (int)type;
            int cap = Math.Max(0, limits.Maximum);
            if (held[i] <= cap) return false;
            held[i] = cap;
            if (cap == 0) expiresAt[i] = double.NegativeInfinity;
            return true;
        }

        public void ForgetPresented()
        {
            Array.Clear(Presented);
            Brine.ForgetPresented();
        }

        /// <summary>Every gained charge goes (death). Returns whether any was held.</summary>
        public bool Clear()
        {
            bool any = held.Any(h => h > 0) | Brine.Clear();
            Array.Clear(held);
            Array.Fill(expiresAt, double.NegativeInfinity);
            return any;
        }

        /// <summary>What an area change carries on: each held type with the duration it has left.</summary>
        public List<Carried> Carry(double now) =>
            [.. Charges.Types.Where(t => held[(int)t] > 0 && expiresAt[(int)t] > now).Select(t => new Carried(t, held[(int)t], (expiresAt[(int)t] - now) * expiryRate))];

        /// <summary>The Brine Charges an area change carries on; null without any.</summary>
        public Carried? CarryBrine(double now) => Brine.Held > 0 && Brine.ExpiresAt > now
            ? new(ChargeType.Endurance, Brine.Held, (Brine.ExpiresAt - now) * expiryRate, Brine: true) : null;

        /// <summary>The charges carried from the last area, from <paramref name="now"/> on the new area's clock.</summary>
        public void Restore(IEnumerable<Carried> carried, double now)
        {
            foreach (var c in carried)
                if (c.Held > 0 && c.Remaining > 0)
                {
                    if (c.Brine)
                    {
                        Brine.Restore(c.Held, now + c.Remaining / expiryRate);
                        continue;
                    }
                    held[(int)c.Type] = c.Held;
                    expiresAt[(int)c.Type] = now + c.Remaining / expiryRate;
                }
        }
    }
}

// The charge values/deadlines are neutral data; replacement Game sessions keep accepted gains and expiry.
public sealed partial class Player
{
    public readonly Charges.State PlayerChargeState = new();
}
