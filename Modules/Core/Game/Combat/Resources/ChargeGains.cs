using GameServer.Core.Protocol.Instance;


/// <summary>Something that can grant charges (issue #237): a hit, a kill, being hit, a block, a skill's own grant, or
/// the /charges command.</summary>
public abstract record ChargeEvent : CombatEvent
{
    /// <summary>For a monster's hit on the player (WhenHit, Block), what its site had: the player's stats as it read
    /// them, its own time for the hit, and the monster's id in the area. What an effect on the attacker (an ailment, a
    /// blind) is worked out from; null or 0 where the site gave none.</summary>
    public IReadOnlyDictionary<uint, int>? PlayerStats { get; init; }
    public double? HitAt { get; init; }
    public uint MonsterId { get; init; }

    /// <summary>For a monster's hit on the player (WhenHit, Block): it was a melee attack (an attack that is not a
    /// projectile), and the physical damage it dealt after the player's mitigation. What a "damage" action that
    /// returns damage to the attacker reads.</summary>
    public bool MeleeAttacker { get; init; }
    public int PhysicalTaken { get; init; }

    /// <summary>The player hit a monster (one per monster hit). <paramref name="Skill"/>: the stats of the skill used
    /// (its "on hit" chances, e.g. Flicker Strike's 15%); <paramref name="SkillEffect"/>: its GrantedEffects Id;
    /// <paramref name="Killed"/>: the hit killed it; <paramref name="Primary"/>: the use's first target (a skill's
    /// once-per-use grant). <paramref name="Melee"/> null: the weapon decides. The target's state at the hit:
    /// <paramref name="Frozen"/>, <paramref name="Bleeding"/>, <paramref name="Marked"/> (by this player's own Mark);
    /// the player's own: <paramref name="SelfBleeding"/>, <paramref name="SelfPoisoned"/>.</summary>
    public sealed record Hit(bool Critical, bool Spell, bool? Melee, MonsterRarity Rarity, string? SkillEffect = null,
        Func<uint, int>? Skill = null, bool Killed = false, bool Primary = true, bool Frozen = false,
        bool Bleeding = false, bool Marked = false, bool SelfBleeding = false, bool SelfPoisoned = false) : ChargeEvent
    {
        public bool NoArmour { get; init; }
        public bool NoEvasion { get; init; }
    }

    /// <summary>The player killed a hostile monster; <paramref name="Frozen"/>: it was frozen when it died, shattered
    /// included (MonsterElementalAilments.FrozenAtDeath); <paramref name="Poisons"/>: the poisons on it when it died;
    /// <paramref name="Skill"/>: the stats of the skill whose hit killed it (its supports' included), when the kill came
    /// from a hit that had them: a support's "on Kill" chance (Ice Bite's Frenzy Charge on Killing a Frozen Enemy) is
    /// its skill's stat, not the character's.</summary>
    public sealed record Kill(MonsterRarity Rarity, bool Frozen = false, int Poisons = 0, Func<uint, int>? Skill = null) : ChargeEvent
    {
        public bool Chilled { get; init; }
        public bool Shocked { get; init; }
        public bool Cursed { get; init; }
    }

    /// <summary>A monster's hit reached the player: it landed or was blocked, not evaded (blocking keeps the defender's
    /// when-hit effects, wiki Blocking). <paramref name="Critical"/>: the monster's hit was a critical strike.</summary>
    public sealed record WhenHit(bool Critical = false) : ChargeEvent
    {
        /// <summary>The hit was a spell's, and the player suppressed its damage.</summary>
        public bool Spell { get; init; }
        public bool Suppressed { get; init; }
    }

    /// <summary>The player inflicted something on a monster with a hit: <paramref name="What"/> is the ailment or effect
    /// ("ignite", "chill", "freeze", "shock", "bleed", "poison", "knockback"); <paramref name="Melee"/> and
    /// <paramref name="Spell"/> say what kind of hit it was. Raised where the hit's ailments and effects land, after
    /// the hit itself (an "on Hit" rule sees the monster as the hit found it).</summary>
    public sealed record Inflict(string What, bool Melee = false, bool Spell = false) : ChargeEvent
    {
        /// <summary>True when a chill landed on a monster that was not already chilled before this hit.</summary>
        public bool WasNotChilledBefore { get; init; }
    }

    /// <summary>The player's hit stunned a monster (<see cref="HitReaction"/>): <paramref name="Melee"/> a melee hit,
    /// <paramref name="Skill"/> the stunning skill's own stats (its supports' included).</summary>
    public sealed record Stun(bool Melee = false, Func<uint, int>? Skill = null) : ChargeEvent
    {
        public string? SkillEffect { get; init; }
    }

    /// <summary>The player used a skill (after its cost): a Vaal skill, a curse spell or a trap throw.
    /// <paramref name="Effect"/>: its GrantedEffects row; <paramref name="At"/>: where it was aimed;
    /// <paramref name="SkillId"/>: its id among the character's skills.</summary>
    public sealed record SkillUse(bool Vaal, bool Curse, bool Trap, bool Spell = false, int Effect = -1,
        (int X, int Y)? At = null, ushort SkillId = 0) : ChargeEvent;

    /// <summary>The player used a flask and its charges were paid: the flask's item id, and what it is
    /// ("utility", "life", "mana" or "hybrid").</summary>
    public sealed record FlaskUse(uint ItemId, string Kind) : ChargeEvent;

    /// <summary>The player blocked a hit (an attack, or a spell with <paramref name="Spell"/>).</summary>
    public sealed record Block(bool Spell) : ChargeEvent;

    /// <summary>Charges a skill grants outright (Enduring Cry) or the /charges command adds.</summary>
    public sealed record Grant(ChargeType Type, int Count, string Why) : ChargeEvent
    {
        internal bool Shared { get; init; }
    }

    /// <summary>The /charges command sets a type's count; null type with 0 clears all.</summary>
    public sealed record Set(ChargeType? Type, int Count) : ChargeEvent;

    /// <summary>What an effect rule's "charge" does: one gain or loss, as a rule of <see cref="ChargeGains"/> gives it.</summary>
    public sealed record RuleGain(ChargeGains.Gain Gain) : ChargeEvent;

    /// <summary>A skill spends <paramref name="Count"/> charges of a type (Discharge): never below the minimum.</summary>
    public sealed record Spend(ChargeType Type, int Count, string Why) : ChargeEvent;
}

/// <summary>
/// Which charges an event grants (issue #237): the "chance to gain a … Charge on Kill / on Hit / on Critical Strike /
/// when Hit / when you Block" stats of passives, items and skills, as their stat descriptions word them
/// (Metadata/StatDescriptions), each its own roll; "Gain a … Charge …" flags count as 100%. A chance is rolled as
/// <c>rng.Next(100) &lt; chance</c>; 100 and above always gain without a roll.
/// Skill rules: the Frenzy gem gives a Frenzy Charge when it hits (ActiveSkills <c>frenzy</c>: "gives the character a
/// frenzy charge if it hits"), once per use. Power Siphon's 3.29 stats grant its Power Charge on hitting a rare or unique
/// enemy (the rule above); its ActiveSkills text still names a kill, which no stat carries. Gains that need mechanics the
/// server does not have (freeze, ignite or taunt as one attack's own result, mines, totems) are not here; 11-skills.md §15
/// lists them. A hit and a stun count the used skill's own stats with its supports' (Power Charge on Critical, Endurance
/// Charge on Melee Stun).
/// </summary>
public static class ChargeGains
{
    /// <summary>What a rule does when it rolls: gain one charge, gain up to the maximum, or lose every charge of the type
    /// (above the minimum).</summary>
    public enum Outcome { Gain, ToMaximum, LoseAll, LoseOne }

    /// <summary>One stat that grants (or takes) charges: the stat, the charge type (null: a random one of the three),
    /// when it applies, and what it does.</summary>
    public sealed record Rule(uint Stat, ChargeType? Type, Func<ChargeEvent, WeaponProfile, bool> When, bool Flag = false,
        Outcome Does = Outcome.Gain);

    internal static bool Melee(ChargeEvent.Hit h, WeaponProfile w) => h.Melee ?? (!h.Spell && !w.Bow && !w.Wand);

    /// <summary>One gain: a charge type, how many (negative: a loss; <see cref="All"/>: every charge above the
    /// minimum), and the stat or rule that granted it (for the log). <paramref name="ToMaximum"/>: up to the maximum.</summary>
    public readonly record struct Gain(ChargeType Type, int Count, string Source, bool ToMaximum = false)
    {
        public const int All = -int.MaxValue;
        internal bool Shared { get; init; }
    }

    /// <summary>Whether a chance (percent) succeeds: never at 0 or below, always at 100 or above, otherwise one
    /// <c>rng.Next(100)</c>.</summary>
    public static bool Rolls(int chance, Random rng) => chance >= 100 || (chance > 0 && rng.Next(100) < chance);

    /// <summary>
    /// The charges an event grants. <paramref name="get"/>: the character's stats (passives, items, auras); a hit adds
    /// the used skill's own stats to its "on hit" chances. Each rule rolls once; a random type is drawn with
    /// <c>rng.Next(3)</c> in the order Endurance, Frenzy, Power.
    /// </summary>
    public static List<Gain> Roll(ChargeEvent e, Func<uint, int> get, WeaponProfile weapon, Random rng) =>
        Roll(e, get, weapon, rng, RulesFor(e, null));

    internal static IReadOnlyList<Rule> RulesFor(ChargeEvent e, Player? owner) =>
        EffectRules.Enabled ? EffectRules.FastFor(owner).PlayerCharges(e) : LegacyChargeRules.For(e);

    internal static List<Gain> Roll(ChargeEvent e, Func<uint, int> get, WeaponProfile weapon, Random rng, IReadOnlyList<Rule> rules)
    {
        var gains = new List<Gain>();
        switch (e)
        {
            case ChargeEvent.RuleGain rule:
                gains.Add(rule.Gain);
                return gains;
            case ChargeEvent.Grant g:
                if (g.Count > 0) gains.Add(new(g.Type, g.Count, g.Why) { Shared = g.Shared });
                return gains;
            case ChargeEvent.Set:
                return gains;
            case ChargeEvent.Spend spend:
                if (spend.Count > 0) gains.Add(new(spend.Type, -spend.Count, spend.Why));
                return gains;
        }
        var skill = SkillOf(e);
        foreach (var rule in rules)
        {
            if (!Applies(rule, e, weapon)) continue;
            int chance = Chance(rule, get(rule.Stat) + (skill?.Invoke(rule.Stat) ?? 0));
            if (Rolls(chance, rng)) gains.Add(Rolled(rule, rng));
        }
        if (SkillGain(e, e is ChargeEvent.SkillUse { Spell: true } ? get(Stat.GainXPowerChargesOnCastingASpell) : 0) is { } extra)
            gains.Add(extra);
        return gains;
    }

    static Func<uint, int>? SkillOf(ChargeEvent e) => e switch
    {
        ChargeEvent.Hit h => h.Skill, ChargeEvent.Stun s => s.Skill, ChargeEvent.Kill k => k.Skill, _ => null
    };

    static bool Applies(Rule rule, ChargeEvent e, WeaponProfile weapon) =>
        rule.When(e, weapon) && !(e is ChargeEvent.Hit { Primary: false } && rule.Stat == Stat.AddFrenzyChargeOnSkillHitPct);

    static int Chance(Rule rule, int value) => rule.Flag && value != 0 ? 100 : value;

    static Gain Rolled(Rule rule, Random rng)
    {
        var type = rule.Type ?? Charges.Types[rng.Next(Charges.Types.Length)];
        return new(type, rule.Does switch { Outcome.LoseAll => Gain.All, Outcome.LoseOne => -1, _ => 1 },
            Stats.Name(rule.Stat), rule.Does == Outcome.ToMaximum);
    }

    static Gain? SkillGain(ChargeEvent e, int spellPower) => e switch
    {
        ChargeEvent.Hit { SkillEffect: "Frenzy", Primary: true } => new(ChargeType.Frenzy, 1, "Frenzy hit"),
        ChargeEvent.SkillUse { Spell: true } when spellPower > 0 =>
            new(ChargeType.Power, spellPower, Stats.Name(Stat.GainXPowerChargesOnCastingASpell)),
        _ => null
    };

    // The queue owns only values. Conditions and skill lookups run before the producer returns. Random
    // draws stay at settlement, with all the event's rules rolled before applying its first award.
    internal sealed record PendingRolls(List<(Rule Rule, int Chance)>? Rolls, Gain? SkillGain,
        int OnslaughtPerCharge, bool WasHit, bool CriticalHit, int QuietMight, int Conduit, int EnduranceConduit) : ChargeEvent
    {
        internal static readonly PendingRolls NoAward = new(null, null, 0, false, false, 0, 0, 0);

        internal List<Gain> Resolve(Random rng)
        {
            var gains = new List<Gain>();
            if (Rolls is not null)
                foreach (var (rule, chance) in Rolls)
                    if (ChargeGains.Rolls(chance, rng)) gains.Add(Rolled(rule, rng));
            if (SkillGain is { } extra) gains.Add(extra);
            return gains;
        }
    }

    internal static PendingRolls Capture(Player player, ChargeEvent e)
    {
        if (e is not (ChargeEvent.Hit or ChargeEvent.Kill or ChargeEvent.WhenHit or ChargeEvent.Block
            or ChargeEvent.Stun or ChargeEvent.SkillUse)) return PendingRolls.NoAward;
        var rules = RulesFor(e, player);
        // Incoming hit/block rules use the site's stats and have no weapon predicates.
        var contact = e.PlayerStats is null || e is ChargeEvent.Hit or ChargeEvent.Kill
            ? Game.ChargeInputsAtContact(player) : default;
        var actor = e.PlayerStats ?? contact.Values;
        var skill = SkillOf(e);
        List<(Rule, int)>? rolls = null;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            int chance = Chance(rule, actor.GetValueOrDefault(rule.Stat) + (skill?.Invoke(rule.Stat) ?? 0));
            if (chance > 0 && Applies(rule, e, contact.Weapon))
                (rolls ??= []).Add((rule, chance));
        }
        var extra = SkillGain(e, actor.GetValueOrDefault(Stat.GainXPowerChargesOnCastingASpell));
        int onslaught = e is ChargeEvent.Hit { Primary: true } ? skill?.Invoke(Stat.FrenzyConsumeChargesToOnslaughtForMsPerCharge) ?? 0 : 0;
        bool hit = e is ChargeEvent.WhenHit, crit = e is ChargeEvent.Hit { Critical: true };
        if (rolls is null && extra is null && onslaught <= 0 && !hit && !crit) return PendingRolls.NoAward;
        return new(rolls, extra, onslaught, hit, crit, actor.GetValueOrDefault(Stat.KeystoneQuietMight),
            actor.GetValueOrDefault(Stat.KeystoneConduit), actor.GetValueOrDefault(Stat.EnduranceOnlyConduit));
    }

    /// <summary>"% chance that if you would gain … Charges, you instead gain up to maximum … Charges".</summary>
    public static uint ToMaximumStat(ChargeType type) => ToMaximumStats[(int)type is >= 0 and < 3 ? (int)type : throw new ArgumentOutOfRangeException(nameof(type))];

    // Built once: every stat snapshot observes them (ChargeSession.Observe).
    static readonly uint[] ToMaximumStats =
        [.. Charges.Types.Select(t => Stat.Of($"gain_maximum_{Charges.Name(t)}_charges_on_{Charges.Name(t)}_charge_gained_%_chance"))];

    /// <summary>A charge granted over time, while its condition holds: every <c>Period</c> seconds, <c>Count</c>
    /// charges.</summary>
    public sealed record Periodic(uint Stat, ChargeType? Type, PeriodicCondition Condition, Func<int, (double Period, int Count)> Rate,
        bool Chance = false)
    {
        /// <summary>Further conditions that must all hold with <see cref="Condition"/> (a timed rule's other rows).</summary>
        public PeriodicCondition[] Also { get; init; } = [];
    }

    public enum PeriodicCondition { Always, HitRecently, Stationary, Moving, NoMineDetonatedRecently, NotLostRecently, NotHitRecently, Channelling }

    /// <summary>
    /// The "gain a … Charge every …" stats the server can time (game clock, alive, outside towns): each second, every
    /// x milliseconds (the body armour implicits), every 4 seconds while stationary, each second if hit recently (the
    /// last 4 seconds, PoE's "recently"), every X seconds while stationary or moving (the walk estimate). The timer of
    /// a conditional one starts again when its condition stops holding.
    /// </summary>
    public static readonly IReadOnlyList<Periodic> Periodics =
    [
        new(Stat.GainXEnduranceChargesPerSecond, ChargeType.Endurance, PeriodicCondition.Always, EachSecond),
        new(Stat.GainXFrenzyChargesPerSecond, ChargeType.Frenzy, PeriodicCondition.Always, EachSecond),
        new(Stat.GainXPowerChargesPerSecond, ChargeType.Power, PeriodicCondition.Always, EachSecond),
        new(Stat.BodyArmourImplicitGainEnduranceChargeEveryXMs, ChargeType.Endurance, PeriodicCondition.Always, v => (v / 1000.0, 1)),
        new(Stat.BodyArmourImplicitGainFrenzyChargeEveryXMs, ChargeType.Frenzy, PeriodicCondition.Always, v => (v / 1000.0, 1)),
        new(Stat.BodyArmourImplicitGainPowerChargeEveryXMs, ChargeType.Power, PeriodicCondition.Always, v => (v / 1000.0, 1)),
        new(Stat.GainXRandomChargesEvery6Seconds, null, PeriodicCondition.Always, v => (6, v)),
        new(Stat.GainEnduranceChargePerSecondIfHaveBeenHitRecently, ChargeType.Endurance, PeriodicCondition.HitRecently, v => (1, v)),
        new(Stat.NumberOfEnduranceChargesToGainEvery4SecondsWhileStationary, ChargeType.Endurance, PeriodicCondition.Stationary, v => (4, v)),
        new(Stat.GainAEnduranceChargeEveryXSecondsWhileStationary, ChargeType.Endurance, PeriodicCondition.Stationary, v => (v, 1)),
        new(Stat.GainRandomChargePerSecondWhileStationary, null, PeriodicCondition.Stationary, v => (1, v)),
        new(Stat.GainAFrenzyChargeEveryXSecondsWhileMoving, ChargeType.Frenzy, PeriodicCondition.Moving, v => (v, 1)),
        // "Gain a Power Charge every Second if you haven't lost Power Charges Recently" (Willclash).
        new(Stat.GainPowerChargePerSecondIfHaveNotLostPowerChargeRecently, ChargeType.Power,
            PeriodicCondition.NotLostRecently, v => (1, v)),
        new(Stat.LosePowerChargeEachSecondIfNotDetonatedMinesRecently, ChargeType.Power,
            PeriodicCondition.NoMineDetonatedRecently, _ => (1, -1)),
        new(Stat.PctChanceToGainEnduranceChargeEachSecondWhileChannelling, ChargeType.Endurance,
            PeriodicCondition.Channelling, _ => (1, 1), Chance: true),
    ];

    /// <summary>
    /// The "gain X ... Charges per second" jewels: Replica Fragility, Replica Pacifism and Replica
    /// Powerlessness store <c>-1</c>, and the tooltip has no number ("Lose an Endurance Charge each
    /// second"): the value is the count, one charge each second, negative for the loss. Live 2026-10-27
    /// no charge was gained or lost, because a timer only ran for a value above zero.
    /// </summary>
    static (double Period, int Count) EachSecond(int value) => (1, value);

    public static IReadOnlyList<Periodic> ActivePeriodics => PeriodicsFor(null);
    public static IReadOnlyList<Periodic> KnownPeriodics => ActivePeriodics;

    internal static IReadOnlyList<Periodic> PeriodicsFor(Player? player) =>
        EffectRules.Enabled && GameData.Current.Revision != 0 ? EffectRules.PeriodicsFor(player) : Periodics;

    internal static IReadOnlyList<Periodic> MergePeriodics(IReadOnlyList<Periodic> fromTables)
    {
        // Preserve the original roll order. Only the Channelling chance is still implemented solely in C#.
        var enabled = fromTables.Select(p => p.Stat).ToHashSet();
        var merged = Periodics.Where(p => p.Stat == Stat.PctChanceToGainEnduranceChargeEachSecondWhileChannelling
            || enabled.Contains(p.Stat)).ToList();
        foreach (var periodic in fromTables)
        {
            int at = merged.FindIndex(p => p.Stat == periodic.Stat);
            if (at >= 0) merged[at] = periodic;
            else merged.Add(periodic);
        }
        return merged;
    }

    /// <summary>The timers of the <see cref="Periodics"/> of one character.</summary>
    public sealed class Timers
    {
        private double[] elapsed = new double[Periodics.Count];
        IReadOnlyList<Periodic> previous = Periodics;

        /// <summary>Advances every timer by <paramref name="seconds"/> of game time and returns the charges that came due.
        /// A timer whose stat is absent or whose condition does not hold is reset. <paramref name="lostRecently"/>: whether
        /// a charge of the type was lost in the last 4 seconds (null: never).</summary>
        public List<Gain> Advance(double seconds, Func<uint, int> get, bool hitRecently, bool moving, Random rng) =>
            Advance(seconds, get, hitRecently, moving, rng, mineDetonatedRecently: false);

        public List<Gain> Advance(double seconds, Func<uint, int> get, bool hitRecently, bool moving, Random rng,
            bool mineDetonatedRecently, Func<ChargeType, bool>? lostRecently = null, bool channelling = false) =>
            Advance(seconds, get, hitRecently, moving, rng, mineDetonatedRecently, lostRecently, channelling, ActivePeriodics);

        internal List<Gain> Advance(double seconds, Func<uint, int> get, bool hitRecently, bool moving, Random rng,
            bool mineDetonatedRecently, Func<ChargeType, bool>? lostRecently, bool channelling, IReadOnlyList<Periodic> periodics)
        {
            var gains = new List<Gain>();
            if (!ReferenceEquals(previous, periodics))
            {
                var next = new double[periodics.Count];
                for (int i = 0; i < next.Length; i++)
                    for (int j = 0; j < previous.Count; j++)
                        if (previous[j].Stat == periodics[i].Stat) { next[i] = elapsed[j]; break; }
                previous = periodics;
                elapsed = next;
            }
            for (int i = 0; i < periodics.Count; i++)
            {
                var p = periodics[i];
                int value = get(p.Stat);
                // Not zero rather than above zero: the per-second jewel stats store -1 for their one charge.
                bool Holds(PeriodicCondition condition) => condition switch
                {
                    PeriodicCondition.HitRecently => hitRecently,
                    PeriodicCondition.NotHitRecently => !hitRecently,
                    PeriodicCondition.Stationary => !moving,
                    PeriodicCondition.Moving => moving,
                    PeriodicCondition.NoMineDetonatedRecently => !mineDetonatedRecently,
                    PeriodicCondition.NotLostRecently => p.Type is { } lost && lostRecently?.Invoke(lost) != true,
                    PeriodicCondition.Channelling => channelling,
                    _ => true,
                };
                bool holds = value != 0 && Holds(p.Condition) && Array.TrueForAll(p.Also, Holds);
                var (period, count) = value != 0 ? p.Rate(value) : (0, 0);
                // A negative count takes charges away (Replica Fragility and its two siblings); a random type
                // ("gain X random charges") only ever adds them.
                if (!holds || period <= 0 || count == 0 || (p.Type is null && count < 0)) { elapsed[i] = 0; continue; }
                elapsed[i] += Math.Max(0, seconds);
                while (elapsed[i] >= period)
                {
                    elapsed[i] -= period;
                    if (p.Chance && rng.Next(100) >= Math.Clamp(value, 0, 100)) continue;
                    if (p.Type is { } type) gains.Add(new(type, count, Stats.Name(p.Stat)));
                    else for (int n = 0; n < count; n++) gains.Add(new(Charges.Types[rng.Next(Charges.Types.Length)], 1, Stats.Name(p.Stat)));
                }
            }
            return gains;
        }

        /// <summary>Every timer starts again (death).</summary>
        public void Reset() => Array.Clear(elapsed);
    }
}
