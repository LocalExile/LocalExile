using GameServer.Core.World;

/// <summary>
/// The chill, freeze and shock the player's hits put on one monster (wiki Chill, Freeze and Shock; PoB CalcOffence's
/// non-damaging ailments). Each inflicted ailment keeps its own magnitude and duration; only the strongest of a kind
/// applies unless the shocks can stack. They stay on a corpse until they run out. Owned by the area's frame, on the connection's pauseable clock.
/// </summary>
public sealed class MonsterElementalAilments
{
    public enum Kind { Chill, Freeze, Shock }
    public sealed record Effect(Kind Kind, double From, double Until, double Magnitude)
    {
        // Glacial Wave: a chill from a hit of a player with enemies_chilled_by_hits_take_damage_increased_by_chill_effect
        // / ..._deal_damage_lessened_by_chill_effect, as the player had them when it landed.
        public bool MoreTaken { get; init; }
        public bool ColdTaken { get; init; }
        public int FreezeDamageTakenPct { get; init; }
        public bool LessDealt { get; init; }
        public bool StartsChill { get; init; }
        public int CastSpeedPct { get; init; }
        public int MovementSpeedPct { get; init; }
        internal double ThawChillMagnitude { get; init; }
        internal double ThawChillSeconds { get; init; }
        // Its proliferation radius in cells when it landed; 0 for one that does not spread, as a spread copy.
        public int Spread { get; init; }
        // Within the Tempest's shock on the corpse, which came after the death (a spread copy of it did not).
        public bool OnKill { get; init; }
        // The player who caused it, by their PeerId (Program.ActingPlayer when it landed); 0 when no player did. A spread
        // copy keeps its source's.
        public uint Source { get; init; }
        internal ulong? AuraSource { get; init; }
        internal bool FixedGroundExpiry { get; init; }
        internal int ShockStackLimit { get; init; }
        internal int PhysicalToLightning { get; init; }
        public double Duration { get; init; }
    }
    public readonly record struct ShockRules(int MagnitudeLimit, int StackLimit)
    {
        internal double ClampMagnitude(double value) => MagnitudeLimit > 0 ? Math.Min(MagnitudeLimit, value) : value;
    }

    public readonly record struct FreezeRules(int BuildupDurationIncrease, double BuildupSeconds, int ThawChillMagnitude)
    {
        public int DamageTakenPct { get; init; }
    }

    public readonly record struct HitRules(ShockRules Shock, FreezeRules Freeze);
    readonly List<Effect> effects = [];
    List<(object Owner, Kind Kind, double From, Func<double, bool> Current)>? expiryHolds;
    double expiryRate = 1;
    int freezeBuildupStacks;
    double freezeBuildupUntil, shownFreezeBuildupUntil;
    int freezeBuildupDurationIncrease;
    int shownFreezeBuildupStacks;

    public bool FreezeBuildupChanged(double now, out double remaining)
    {
        if (freezeBuildupUntil != 0 && freezeBuildupUntil <= now)
        {
            freezeBuildupStacks = 0;
            freezeBuildupUntil = 0;
        }
        remaining = freezeBuildupUntil > now ? freezeBuildupUntil - now : 0;
        if (shownFreezeBuildupUntil == freezeBuildupUntil && shownFreezeBuildupStacks == freezeBuildupStacks) return false;
        (shownFreezeBuildupUntil, shownFreezeBuildupStacks) = (freezeBuildupUntil, freezeBuildupStacks);
        return true;
    }

    public void HoldExpiry(object owner, Kind kind, double now, Func<double, bool> current)
    {
        expiryHolds ??= [];
        double from = now;
        foreach (var hold in expiryHolds)
            if (hold.Kind == kind && hold.Current(now)) from = Math.Min(from, hold.From);
        expiryHolds.Add((owner, kind, from, current));
    }

    public void ReleaseExpiry(object owner) => expiryHolds?.RemoveAll(hold => ReferenceEquals(hold.Owner, owner));

    bool Expired(Effect effect, double now)
    {
        if (effect.Until > now) return false;
        if (effect.FixedGroundExpiry || expiryHolds is null) return true;
        foreach (var hold in expiryHolds)
            if (hold.Kind == effect.Kind && hold.From < effect.Until && hold.Current(now))
                return false;
        return true;
    }

    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        for (int i = 0; i < effects.Count; i++)
            if (!effects[i].FixedGroundExpiry)
                effects[i] = effects[i] with { Until = RecipientEffectTime.RetimedDeadline(effects[i].Until, now, expiryRate, rate) };
        expiryRate = rate;
    }
    // The strongest of each kind another enemy's proliferation puts on this one, set again on every AI tick.
    readonly Dictionary<Kind, Effect> spread = [];
    Effect? coldTakenSpread;
    // What the client was last sent: each kind's magnitude, the action speed stat and the factor its walk speed carries.
    readonly Dictionary<Kind, int> shown = [];
    public int SentActionSpeed;
    public double WalkFactor = 1;

    /// <summary>The next start or scheduled expiry of a timed elemental ailment after this time.</summary>
    public double NextChangeAt(double now)
    {
        double next = double.PositiveInfinity;
        foreach (var effect in effects) Check(effect);
        foreach (var effect in spread.Values) Check(effect);
        return next;

        void Check(Effect effect)
        {
            if (effect.From > now) next = Math.Min(next, effect.From);
            else if (effect.Until > now) next = Math.Min(next, effect.Until);
        }
    }

    /// <summary>Moves the active elemental ailments without carrying their old presentation identities.</summary>
    public void MoveTo(MonsterElementalAilments target)
    {
        if (ReferenceEquals(this, target)) return;
        target.effects.AddRange(effects);
        target.spread.Clear();
        foreach (var (kind, effect) in spread) target.spread[kind] = effect;
        target.coldTakenSpread = coldTakenSpread;
        target.expiryRate = expiryRate;
        (target.freezeBuildupStacks, target.freezeBuildupUntil) = (freezeBuildupStacks, freezeBuildupUntil);
        target.freezeBuildupDurationIncrease = freezeBuildupDurationIncrease;
        (target.shownFreezeBuildupStacks, target.shownFreezeBuildupUntil) = (0, 0);
        target.Shattered = Shattered;
        target.shown.Clear();
        target.SentActionSpeed = 0;
        target.WalkFactor = 1;

        effects.Clear();
        spread.Clear();
        coldTakenSpread = null;
        expiryRate = 1;
        (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
        (shownFreezeBuildupStacks, shownFreezeBuildupUntil) = (0, 0);
        Shattered = false;
        shown.Clear();
        SentActionSpeed = 0;
        WalkFactor = 1;
    }

    public bool Idle => effects.Count == 0 && spread.Count == 0 && shown.Count == 0 && SentActionSpeed == 0 && WalkFactor == 1;

    IEnumerable<Effect> Active(Kind kind, double now) => effects.Count == 0 && spread.Count == 0
        ? []
        : (spread.Count == 0 ? effects : effects.Concat(spread.Values))
            .Where(e => e.Kind == kind && e.From <= now && !Expired(e, now));

    // The AI asks every living monster each tick; keep zero-allocation even when ailments are active.
    public double Magnitude(Kind kind, double now)
    {
        if (effects.Count == 0 && spread.Count == 0) return 0;
        if (kind == Kind.Shock) return ShockMagnitude(now);

        double max = 0;
        foreach (var effect in effects)
            if (effect.Kind == kind && effect.From <= now && !Expired(effect, now) && effect.Magnitude > max)
                max = effect.Magnitude;
        if (spread.TryGetValue(kind, out var shared) && shared.From <= now && !Expired(shared, now))
            max = Math.Max(max, shared.Magnitude);
        return max;
    }

    public int ShockPhysicalConversion(double now)
    {
        int percent = 0;
        foreach (var shock in effects)
            if (shock.Kind == Kind.Shock && shock.PhysicalToLightning > percent
                && shock.From <= now && !Expired(shock, now))
                percent = shock.PhysicalToLightning;
        if (spread.TryGetValue(Kind.Shock, out var shared) && shared.From <= now && !Expired(shared, now))
            percent = Math.Max(percent, shared.PhysicalToLightning);
        return percent;
    }

    double ShockMagnitude(double now)
    {
        double strongest = 0, stacked = 0, weakestStack = double.PositiveInfinity;
        int stacks = 0, limit = 0;
        foreach (var effect in effects)
            Accumulate(effect);
        if (spread.TryGetValue(Kind.Shock, out var shared)) Accumulate(shared);
        if (strongest > 0 && limit > 0 && stacks >= limit) stacked -= weakestStack;
        return strongest + stacked;

        void Accumulate(Effect effect)
        {
            if (effect.Kind != Kind.Shock || effect.From > now || Expired(effect, now)) return;
            if (effect.ShockStackLimit == 0)
            {
                strongest = Math.Max(strongest, effect.Magnitude);
                return;
            }
            stacked += effect.Magnitude;
            weakestStack = Math.Min(weakestStack, effect.Magnitude);
            limit = Math.Max(limit, effect.ShockStackLimit);
            stacks++;
        }
    }

    public (int Cast, int Movement) ShockSpeedModifiers(double now)
    {
        if (effects.Count == 0 && spread.Count == 0) return default;
        int cast = 0, move = 0;
        foreach (var effect in effects)
            Accumulate(effect);
        if (spread.TryGetValue(Kind.Shock, out var shared)) Accumulate(shared);
        return (cast, move);

        void Accumulate(Effect effect)
        {
            if (effect.Kind != Kind.Shock || effect.From > now || Expired(effect, now)) return;
            cast = Math.Min(cast, effect.CastSpeedPct);
            move = Math.Min(move, effect.MovementSpeedPct);
        }
    }

    /// <summary>Removes the selected active ailment, including weaker sources under the strongest one.</summary>
    public bool RemoveActive(Kind kind, double now)
    {
        if (Magnitude(kind, now) <= 0) return false;
        effects.RemoveAll(e => e.Kind == kind && e.From <= now);
        spread.Remove(kind);
        if (kind == Kind.Chill) coldTakenSpread = null;
        return true;
    }

    /// <summary>Whether it was frozen when it died: a shattered one was, though its freeze is gone.</summary>
    public bool FrozenAtDeath(double now) => Shattered || Magnitude(Kind.Freeze, now) > 0;

    /// <summary>Whether it was shocked when it died: Within the Tempest's shock on its corpse does not count.</summary>
    public bool ShockedAtDeath(double now) => ShockAtDeath(now) is not null;

    /// <summary>The strongest shock it had when it died, or null: Within the Tempest's on its corpse does not count.</summary>
    public Effect? ShockAtDeath(double now) =>
        Active(Kind.Shock, now).Where(e => !e.OnKill && e.Magnitude > 0).MaxBy(e => e.Magnitude);

    /// <summary>Berek's Respite: a new shock equivalent to a killed monster's, its effect and remaining duration (wiki
    /// Berek's Respite), so no modifier changes it; only this monster's immunity counts. The remaining duration moves from
    /// <paramref name="source"/>'s expiry rate to this monster's. It does not spread.</summary>
    public void Equivalent(MonsterElementalAilments source, Effect shock, double now, Func<uint, int> target)
    {
        if (!Immune(shock.Kind, target))
        {
            double duration = Math.Max(0, shock.Until - now) * source.expiryRate;
            effects.Add(shock with { From = now, Until = now + duration / expiryRate, Duration = duration, Spread = 0, OnKill = false,
                ShockStackLimit = 0 });
            Interlocked.Increment(ref anyAdded);
        }
    }

    /// <summary>Seconds until the last active effect of <paramref name="kind"/> ends (0 when none).</summary>
    public double Remaining(Kind kind, double now) => Active(kind, now).Select(e => Math.Max(0, e.Until - now) * expiryRate).DefaultIfEmpty().Max();

    public double AppliedUntil(Kind kind, uint source, double now) => effects
        .Where(effect => effect.Kind == kind && effect.AuraSource is null && effect.Source == source
            && effect.From <= now && now < effect.Until)
        .Select(effect => effect.Until).DefaultIfEmpty(now).Max();

    public void RefreshChillAndShock(double now)
    {
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (!effect.FixedGroundExpiry && (effect.Kind is Kind.Chill or Kind.Shock)
                && effect.From <= now && now < effect.Until && effect.Duration > 0)
                effects[i] = effect with { From = now, Until = now + effect.Duration / expiryRate };
        }
    }

    /// <summary>Action speed: 0 while frozen, else less by the chill's effect.</summary>
    public bool HasAny => effects.Count > 0 || spread.Count > 0;

    public double ActionFactor(double now) => !HasAny ? 1 : Magnitude(Kind.Freeze, now) > 0 ? 0 : 1 - Magnitude(Kind.Chill, now) / 100;

    /// <summary>Glacial Wave: while a chill from such a hit lasts, the monster takes increased damage by its strongest
    /// chill's effect (from any source, wiki Glacial Wave; PoB CalcPerform DamageTaken INC).</summary>
    public double ChillDamageTakenPct(double now)
    {
        if (!HasAny) return 0;
        bool moreTaken = false;
        for (int i = 0; i < effects.Count; i++)
        {
            var e = effects[i];
            if (e.Kind == Kind.Chill && e.MoreTaken && e.From <= now && !Expired(e, now)) { moreTaken = true; break; }
        }
        if (!moreTaken && spread.TryGetValue(Kind.Chill, out var shared) && shared.MoreTaken && shared.From <= now && !Expired(shared, now))
            moreTaken = true;
        return moreTaken ? Magnitude(Kind.Chill, now) : 0;
    }

    public int FrozenDamageTakenPct(double now)
    {
        if (!HasAny) return 0;
        int strongest = 0;
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Kind == Kind.Freeze && effect.FreezeDamageTakenPct > strongest
                && effect.From <= now && !Expired(effect, now))
                strongest = effect.FreezeDamageTakenPct;
        }
        if (spread.TryGetValue(Kind.Freeze, out var copy) && copy.From <= now && !Expired(copy, now))
            strongest = Math.Max(strongest, copy.FreezeDamageTakenPct);
        return strongest;
    }

    public double ColdDamageTakenFromChillPct(double now)
    {
        if (effects.Count == 0 && coldTakenSpread is null) return 0;
        double strongest = 0;
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Kind == Kind.Chill && effect.ColdTaken && effect.From <= now && now < effect.Until)
                strongest = Math.Max(strongest, effect.Magnitude);
        }
        if (coldTakenSpread is { } copy && copy.From <= now && now < copy.Until)
            strongest = Math.Max(strongest, copy.Magnitude);
        return strongest;
    }

    /// <summary>Glacial Wave: and deals less damage by half that effect (PoB CalcPerform Damage MORE −effect / 2).</summary>
    public double ChillDamageDealtFactor(double now)
    {
        if (!HasAny) return 1;
        bool lessDealt = false;
        for (int i = 0; i < effects.Count; i++)
        {
            var e = effects[i];
            if (e.Kind == Kind.Chill && e.LessDealt && e.From <= now && !Expired(e, now)) { lessDealt = true; break; }
        }
        if (!lessDealt && spread.TryGetValue(Kind.Chill, out var shared) && shared.LessDealt && shared.From <= now && !Expired(shared, now))
            lessDealt = true;
        return lessDealt ? 1 - Magnitude(Kind.Chill, now) / 200 : 1;
    }

    /// <summary>
    /// virtual_{kind}_proliferation_radius as the client's calculators build it, the largest of its sources. Shock
    /// (0x14282eef0): the gloves', Elemental Proliferation's (virtual_elemental_status_effect_aura_radius, itself the larger
    /// of its two sources), Vinktar's flask's, the ascendancy's and the mastery's radius, and 15 with
    /// shock_proliferation_radius_is_at_least_15 (Within the Tempest). Freeze (0x14282f3c0): Elemental Proliferation's, 12
    /// with spread_freeze_to_nearby_enemies, the gloves', the ascendancy's and the amulet's. Chill (0x14282f7b0): Elemental
    /// Proliferation's and the ascendancy's. The calculators scale none of them by area of effect; <see cref="SpreadRadius"/>
    /// does.
    /// </summary>
    public static int ProliferationRadius(Kind kind, Func<uint, int> get)
    {
        int elemental = Math.Max(get(Stat.ElementalStatusEffectAuraRadius), get(Stat.ElementalistElementalStatusEffectAuraRadius));
        int ascendancy = get(Stat.AscendancyNonDamagingElementalAilmentProliferationRadius);
        int radius = kind switch
        {
            Kind.Chill => Math.Max(elemental, ascendancy),
            Kind.Freeze => new[]
            {
                elemental, get(Stat.SpreadFreezeToNearbyEnemies) != 0 ? 12 : 0, get(Stat.GlovesFreezeProliferationRadius),
                ascendancy, get(Stat.AmuletFreezeProliferationRadius),
            }.Max(),
            _ => new[]
            {
                get(Stat.GlovesShockProliferationRadius), elemental, get(Stat.UniqueVinktarsFlaskShockProliferationRadius),
                ascendancy, get(Stat.PassiveMasteryShockProliferationRadius),
                get(Stat.ShockProliferationRadiusIsAtLeast15) != 0 ? 15 : 0,
            }.Max(),
        };
        return Math.Max(0, radius);
    }

    /// <summary>The cells an ailment spreads: that radius grown by the area of effect modifier <paramref name="area"/>
    /// (SkillArea.Modifier) like a skill's area, × its square root truncated to two places (wiki Elemental proliferation:
    /// the area of proliferation is affected by modifiers to area of effect).</summary>
    public static int SpreadRadius(Kind kind, Func<uint, int> attacker, double area) =>
        (int)Math.Floor(ProliferationRadius(kind, attacker) * Math.Floor(100 * Math.Sqrt(Math.Max(0, area))) / 100);

    /// <summary>This monster's own chills, freezes and shocks that spread, alive or a corpse. Each is an aura of its own
    /// radius (wiki Elemental proliferation), so a weaker one with a wider radius still reaches the enemies beyond a
    /// stronger one's.</summary>
    public IEnumerable<Effect> Spreading(double now) => effects.Count == 0 ? [] : effects
        .Where(e => e.Spread > 0 && e.From <= now && !Expired(e, now));

    /// <summary>Proliferation (wiki Elemental proliferation): the strongest spreading ailment of a kind whose radius
    /// reaches this monster affects it at the same effect until that one ends, like an aura; the copy does not spread
    /// again and is not a new ailment. Null, or a monster immune to the kind, takes it off.</summary>
    public void Proliferated(Kind kind, Effect? source, Func<uint, int> target) =>
        Proliferated(kind, source, target, source is { ColdTaken: true } ? source : null);

    public void Proliferated(Kind kind, Effect? source, Func<uint, int> target, Effect? coldTaken)
    {
        bool applies = source is not null && !Immune(kind, target);
        if (applies) spread[kind] = source! with { Spread = 0, OnKill = false, ShockStackLimit = 0 };
        else spread.Remove(kind);
        if (kind == Kind.Chill) coldTakenSpread = applies ? coldTaken : null;
    }

    internal static double ChillBaseSeconds => !Quantities.HasOverrides ? 2 : Math.Max(0, Quantities.Constant("chill_duration_seconds", 2));
    internal static double ShockBaseSeconds => !Quantities.HasOverrides ? 2 : Math.Max(0, Quantities.Constant("shock_duration_seconds", 2));

    static readonly string[] ChillShockEffectInputs = ["damage", "threshold", "modifiers", "cap", "minimum"];
    static readonly string[] FreezeDurationInputs = ["damage", "as_though", "multiplier", "threshold"];

    /// <summary>Chill and shock effect: floor(50 × (damage / threshold)^0.4 × effect modifiers), up to the cap, and none
    /// below 5% (the modifiers count before both limits). A <paramref name="minimum"/> ("Shocks from your Hits always
    /// increase Damage taken by at least X%") raises the base before the modifiers (wiki Shock), so a hit that deals the
    /// ailment's damage gets at least it.</summary>
    public static int Effectiveness(double damage, double threshold, double modifiers, int cap, int minimum = 0)
    {
        if (damage <= 0 || threshold <= 0) return 0;
        int effect = (int)Math.Min(cap, Math.Floor(Math.Max(50 * Math.Pow(damage / threshold, .4), minimum) * modifiers));
        int code = effect >= 5 ? effect : 0;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("chill_shock_effect", code, ChillShockEffectInputs,
                [damage, threshold, modifiers, cap, minimum]), 0, Math.Max(0, cap));
    }

    // Cache only the ids. Server-only names acquire an id on first use, so avoid
    // registering every possible damage/ailment pair when a monster is created.
    sealed class AilmentStats(string name, string past)
    {
        static Lazy<uint> Key(string id) => new(() => Stat.Of(id));

        public readonly string Name = name;
        public readonly Lazy<uint> Immune = Key($"immune_to_{name}");
        public readonly Lazy<uint> Cannot = Key($"cannot_be_{past}");
        public readonly Lazy<uint> BaseCannot = Key($"base_cannot_be_{past}");
        public readonly Lazy<uint> Effect = Key($"virtual_{name}_effect_+%");
        public readonly Lazy<uint> Duration = Key($"virtual_{name}_duration_+%");
        public readonly Lazy<uint> SelfDuration = Key($"base_self_{name}_duration_-%");
        public readonly Lazy<uint> Critical = Key($"all_damage_from_critical_strikes_can_{name}");
        public readonly (Lazy<uint> Can, Lazy<uint> Cannot)[] Damage = Enum.GetValues<DamageType>().Select(type =>
        {
            string element = type.ToString().ToLowerInvariant();
            return (Key($"{element}_damage_can_{name}"), Key($"{element}_damage_cannot_{name}"));
        }).ToArray();
    }

    static readonly AilmentStats[] Stats = [new("chill", "chilled"), new("freeze", "frozen"), new("shock", "shocked")];

    static bool Immune(Kind kind, Func<uint, int> get)
    {
        var stats = Stats[(int)kind];
        return get(stats.Immune.Value) != 0 || get(stats.Cannot.Value) != 0 || get(stats.BaseCannot.Value) != 0;
    }

    /// <summary>
    /// One hit's ailments from the damage the monster took per type (<paramref name="damage"/>, critical multiplier
    /// included) against its ailment threshold. Chill: every hit with chilling damage, 2 s. Freeze: a critical strike or
    /// chance_to_freeze_% with freezing damage, 0.06 s per 1% of the threshold up to 3 s, then duration modifiers,
    /// discarded under 0.3 s. Shock: a critical strike, chance_to_shock_% or always_shock ("Hits always Shock") with
    /// shocking damage, 2 s. Which types chill, freeze or shock is <see cref="Inflicting"/>; the effect reads their total
    /// (wiki Shock). <paramref name="attacker"/> gives the player's and the skill's
    /// summed stats, <paramref name="target"/> the monster's own; the attacker's prohibitions (<see cref="CannotInflict"/>) stop
    /// each ailment. The damage the chill, freeze and shock read takes the attacker's as-though multipliers (Overcharge).
    /// The effects added are returned. A chill carries the
    /// attacker's Glacial Wave stats, and each its proliferation radius grown by the hit's area modifier <paramref name="area"/>.
    /// </summary>
    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area = 1) =>
        Inflict(damage, critical, threshold, now, attacker, target, random, area, coldTakenFromChill: false, freezeDamageMultiplier: 1);

    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill = false, double freezeDamageMultiplier = 1) =>
        Inflict(damage, critical, threshold, now, attacker, target, random, area, coldTakenFromChill,
            freezeDamageMultiplier, default);

    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill, double freezeDamageMultiplier, HitRules rules) =>
        Inflict(damage, critical, threshold, now, attacker, target, random, area, coldTakenFromChill,
            freezeDamageMultiplier, rules, null);

    /// <summary>Precomputed attacker elemental-ailment snapshot (built once per volley/frame) so per-hit Inflict
    /// reads flat struct fields instead of invoking delegate + PanelStats.Of 45+ times per contact.</summary>
    public readonly struct AttackerSnapshot
    {
        public readonly bool ElementalOverload;
        public readonly bool AilmentCrit;
        public readonly bool CritDoesNotApplyNonDamaging;
        public readonly bool CritDoesNotFreeze;
        public readonly bool CannotChill, CannotFreeze, CannotShock;
        public readonly byte ChillMask, ChillCritMask;
        public readonly byte FreezeMask, FreezeCritMask;
        public readonly byte ShockMask, ShockCritMask;
        public readonly bool SupportChillsGrantColdTaken;
        public readonly bool ChillMoreTaken, ChillLessDealt;
        public readonly int FreezeChance, FreezeChilledChance, FreezeChilledAsThoughPct;
        public readonly int ShockChance, ShockChilledChance;
        public readonly bool AlwaysShock;
        public readonly double ChillAsThough, FreezeAsThough, ShockAsThough;
        public readonly int ChillEffectVirt, FreezeEffectVirt, ShockEffectVirt;
        public readonly int RangerMoreEffect;
        public readonly int ChillCapVal, ShockCapVal;
        public readonly int ChillMinSlow, ShockMinTaken;
        public readonly int ChillDurInc, FreezeDurInc, ShockDurInc;
        public readonly double FreezeMinDurationSec;
        public readonly int ShockPhysToLightning;
        public readonly int ShockCastSpeedPct;
        public readonly int ShockMovementSpeedPct;
        public readonly int ChillSpread, FreezeSpread, ShockSpread;
        public readonly bool EquivalentShockOnChill, EquivalentChillOnShock;

        static byte BuildMask(Kind kind, DamageType own, Func<uint, int> attacker, bool critical)
        {
            var stats = Stats[(int)kind];
            string ailment = stats.Name;
            bool all = AllDamageCan(ailment, attacker);
            bool critAll = critical && attacker(stats.Critical.Value) != 0;
            bool elemCanShock = kind == Kind.Shock && attacker(Stat.ElementalDamageCanShock) != 0;
            byte mask = 0;
            for (int i = 0; i < 5; i++)
            {
                var type = (DamageType)i;
                var keys = stats.Damage[i];
                bool reassigned = (type == DamageType.Cold && kind is Kind.Freeze or Kind.Chill && attacker(Stat.UniqueColdDamageIgnites) != 0)
                    || (type == DamageType.Lightning && kind == Kind.Shock && attacker(Stat.UniqueLightningDamageFreezes) != 0);
                if (reassigned || attacker(keys.Cannot.Value) != 0) continue;
                bool enabled = (type == DamageType.Fire && kind == Kind.Shock && attacker(Stat.UniqueFireDamageShocks) != 0)
                    || (type == DamageType.Lightning && kind == Kind.Freeze && attacker(Stat.UniqueLightningDamageFreezes) != 0);
                if (type == own || enabled || all || critAll
                    || (elemCanShock && DamageTypes.IsElemental(type))
                    || attacker(keys.Can.Value) != 0)
                    mask |= (byte)(1 << i);
            }
            return mask;
        }

        public AttackerSnapshot(Func<uint, int> attacker, double area)
        {
            ElementalOverload = attacker(Stat.KeystoneElementalOverload) != 0;
            AilmentCrit = attacker(Stat.KeystoneAilmentCrit) != 0;
            CritDoesNotApplyNonDamaging = attacker(Stat.CriticalStrikesDoNotAlwaysApplyNonDamagingAilments) != 0;
            CritDoesNotFreeze = attacker(Stat.CriticalStrikesDoNotAlwaysFreeze) != 0;
            CannotChill = CannotInflict("chill", attacker);
            CannotFreeze = CannotInflict("freeze", attacker);
            CannotShock = CannotInflict("shock", attacker);
            ChillMask = CannotChill ? (byte)0 : BuildMask(Kind.Chill, DamageType.Cold, attacker, false);
            ChillCritMask = CannotChill ? (byte)0 : BuildMask(Kind.Chill, DamageType.Cold, attacker, true);
            FreezeMask = BuildMask(Kind.Freeze, DamageType.Cold, attacker, false);
            FreezeCritMask = BuildMask(Kind.Freeze, DamageType.Cold, attacker, true);
            ShockMask = BuildMask(Kind.Shock, DamageType.Lightning, attacker, false);
            ShockCritMask = BuildMask(Kind.Shock, DamageType.Lightning, attacker, true);
            SupportChillsGrantColdTaken = attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
            ChillMoreTaken = attacker(Stat.EnemiesChilledByHitsTakeDamageIncreasedByChillEffect) != 0;
            ChillLessDealt = attacker(Stat.EnemiesChilledByHitsDealDamageLessenedByChillEffect) != 0;
            FreezeChance = attacker(Stat.ChanceToFreezePct);
            FreezeChilledChance = attacker(Stat.AdditionalChanceToFreezeChilledEnemiesPct);
            FreezeChilledAsThoughPct = attacker(Stat.FreezeChilledEnemiesAsThoughDealtDamagePlusPct);
            ShockChance = attacker(Stat.ChanceToShockPct);
            ShockChilledChance = attacker(Stat.ChanceToShockChilledEnemiesPct);
            AlwaysShock = attacker(Stat.AlwaysShock) != 0;
            ChillAsThough = AsThough(Kind.Chill, attacker);
            FreezeAsThough = AsThough(Kind.Freeze, attacker);
            ShockAsThough = AsThough(Kind.Shock, attacker);
            ChillEffectVirt = attacker(Stats[(int)Kind.Chill].Effect.Value);
            FreezeEffectVirt = attacker(Stats[(int)Kind.Freeze].Effect.Value);
            ShockEffectVirt = attacker(Stats[(int)Kind.Shock].Effect.Value);
            RangerMoreEffect = attacker(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal);
            ChillCapVal = ChillCap(attacker);
            ShockCapVal = ShockCap(attacker);
            ChillMinSlow = attacker(Stat.ChillMinimumSlowPct);
            ShockMinTaken = attacker(Stat.ShockMinimumDamageTakenIncreasePct);
            ChillDurInc = attacker(Stats[(int)Kind.Chill].Duration.Value);
            FreezeDurInc = attacker(Stats[(int)Kind.Freeze].Duration.Value);
            ShockDurInc = attacker(Stats[(int)Kind.Shock].Duration.Value);
            FreezeMinDurationSec = attacker(Stat.FreezeMinimumDurationXMs) / 1000.0;
            ShockPhysToLightning = attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning);
            ShockCastSpeedPct = attacker(Stat.EnemiesYouShockCastSpeedPlusPct);
            ShockMovementSpeedPct = attacker(Stat.EnemiesYouShockMovementSpeedPlusPct);
            ChillSpread = SpreadRadius(Kind.Chill, attacker, area);
            FreezeSpread = SpreadRadius(Kind.Freeze, attacker, area);
            ShockSpread = SpreadRadius(Kind.Shock, attacker, area);
            EquivalentShockOnChill = attacker(Stat.InflictEquivalentShockOnInflictingChillWithHits) != 0;
            EquivalentChillOnShock = attacker(Stat.InflictEquivalentChillOnInflictingShockWithHits) != 0;
        }

        public bool MayInflict(DamagePacket damage, bool critical)
        {
            if (damage.IsZero) return false;
            if (ElementalOverload) critical = false;
            if (AilmentCrit && !critical) return false;
            byte combined = critical
                ? (byte)(ChillCritMask | FreezeCritMask | ShockCritMask)
                : (byte)(ChillMask | FreezeMask | ShockMask);
            if (combined == 0) return false;
            return MaskedDamage(damage, combined) > 0;
        }
    }

    static double MaskedDamage(DamagePacket damage, byte mask)
    {
        if (mask == 0) return 0;
        double total = 0;
        for (int i = 0; i < 5; i++)
            if ((mask & (1 << i)) != 0) total += damage[(DamageType)i].Min;
        return total;
    }

    static bool TargetImmune(Kind kind, MonsterModEffects effects) => kind switch
    {
        Kind.Chill => effects[Stat.ImmuneToChill] != 0 || effects[Stat.CannotBeChilled] != 0 || effects[Stat.BaseCannotBeChilled] != 0,
        Kind.Freeze => effects[Stat.ImmuneToFreeze] != 0 || effects[Stat.CannotBeFrozen] != 0 || effects[Stat.BaseCannotBeFrozen] != 0,
        _ => effects[Stat.ImmuneToShock] != 0 || effects[Stat.CannotBeShocked] != 0 || effects[Stat.BaseCannotBeShocked] != 0,
    };

    static int TargetSelfDuration(Kind kind, MonsterModEffects effects) => kind switch
    {
        Kind.Chill => effects[Stat.BaseSelfChillDurationMinusPct],
        Kind.Freeze => effects[Stat.BaseSelfFreezeDurationMinusPct],
        _ => effects[Stat.BaseSelfShockDurationMinusPct],
    };

    /// <summary>Zero-delegate fast path of <see cref="Inflict"/> using a precomputed <see cref="AttackerSnapshot"/>.</summary>
    public List<Effect> InflictFast(DamagePacket damage, bool critical, double threshold, double now,
        in AttackerSnapshot a, MonsterModEffects targetEffects, Random random,
        bool coldTakenFromChill, double freezeDamageMultiplier, HitRules rules)
    {
        if (Grace || threshold <= 0 || damage.IsZero) return EmptyEffects;
        if (a.ElementalOverload) critical = false;
        if (a.AilmentCrit && !critical) return EmptyEffects;

        double chilling = MaskedDamage(damage, critical ? a.ChillCritMask : a.ChillMask);
        double freezing = MaskedDamage(damage, critical ? a.FreezeCritMask : a.FreezeMask);
        double shocking = MaskedDamage(damage, critical ? a.ShockCritMask : a.ShockMask);
        if (chilling <= 0 && freezing <= 0 && shocking <= 0) return EmptyEffects;

        bool chillIncreasesColdTaken = coldTakenFromChill || a.SupportChillsGrantColdTaken;
        bool guaranteedByCritical = critical && !a.CritDoesNotApplyNonDamaging;
        bool wasChilled = (freezing > 0 || shocking > 0) && Magnitude(Kind.Chill, now) > 0;
        int avoidAll = targetEffects[Stat.AvoidAllElementalStatusPct];
        List<Effect>? added = null;

        Effect? ApplySnap(Effect effect, in AttackerSnapshot s)
        {
            var kind = effect.Kind;
            if (effect.Magnitude <= 0 || TargetImmune(kind, targetEffects)) return null;
            double seconds = effect.Until - now;
            int buildup = kind == Kind.Freeze && now < freezeBuildupUntil ? freezeBuildupStacks : 0;
            if (!effect.FixedGroundExpiry && !double.IsPositiveInfinity(seconds))
            {
                int attInc = kind == Kind.Chill ? s.ChillDurInc : kind == Kind.Freeze ? s.FreezeDurInc : s.ShockDurInc;
                int selfMinus = TargetSelfDuration(kind, targetEffects);
                seconds = seconds * Math.Max(0, 1 + (attInc - (double)selfMinus + (double)freezeBuildupDurationIncrease * buildup) / 100);
            }
            if (kind == Kind.Freeze)
            {
                bool canBuildUp = rules.Freeze.BuildupDurationIncrease > 0 && rules.Freeze.BuildupSeconds > 0;
                if (seconds < .3 || canBuildUp && seconds <= .3)
                {
                    if (canBuildUp && seconds >= .001)
                    {
                        freezeBuildupStacks = buildup < int.MaxValue ? buildup + 1 : buildup;
                        freezeBuildupUntil = now + rules.Freeze.BuildupSeconds;
                        freezeBuildupDurationIncrease = rules.Freeze.BuildupDurationIncrease;
                        Interlocked.Increment(ref anyAdded);
                    }
                    return null;
                }
                (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
                seconds = Math.Max(seconds, s.FreezeMinDurationSec);
                effect = effect with { FreezeDamageTakenPct = rules.Freeze.DamageTakenPct };
                if (rules.Freeze.ThawChillMagnitude > 0 && !s.CannotChill && !TargetImmune(Kind.Chill, targetEffects))
                {
                    int chillSelf = targetEffects[Stat.BaseSelfChillDurationMinusPct];
                    double thawSec = ChillBaseSeconds * Math.Max(0, 1 + (s.ChillDurInc - (double)chillSelf) / 100);
                    double effMod = Math.Max(0, 1 + s.ChillEffectVirt / 100.0) * Math.Max(0, 1 + s.RangerMoreEffect / 100.0)
                        * Math.Max(0, 1 + ((long)targetEffects[Stat.ChillEffectivenessOnSelfPlusPct] + targetEffects[Stat.ColdAilmentEffectOnSelfPlusPct]) / 100.0);
                    effect = effect with
                    {
                        ThawChillMagnitude = Math.Min(s.ChillCapVal, Math.Floor(rules.Freeze.ThawChillMagnitude * effMod)),
                        ThawChillSeconds = thawSec,
                    };
                }
            }
            if (seconds <= 0) return null;
            if (kind == Kind.Shock)
                effect = effect with
                {
                    Magnitude = rules.Shock.ClampMagnitude(effect.Magnitude),
                    ShockStackLimit = rules.Shock.StackLimit,
                    PhysicalToLightning = s.ShockPhysToLightning,
                    CastSpeedPct = s.ShockCastSpeedPct,
                    MovementSpeedPct = s.ShockMovementSpeedPct,
                };
            effect = effect with
            {
                Until = effect.FixedGroundExpiry ? effect.Until : now + seconds / expiryRate,
                Duration = seconds,
                Source = effect.Source != 0 ? effect.Source : Program.ActingPlayer.Value?.Id ?? 0,
            };
            ExpireEffects(now);
            if (kind == Kind.Chill)
                effect = effect with { StartsChill = Magnitude(Kind.Chill, now) <= 0 };
            if (effect.ShockStackLimit == 0)
            {
                for (int ri = effects.Count - 1; ri >= 0; ri--)
                {
                    var e = effects[ri];
                    if (e.ShockStackLimit == 0
                        && e.FreezeDamageTakenPct == effect.FreezeDamageTakenPct
                        && e.Kind == kind && e.Magnitude <= effect.Magnitude && e.Until <= effect.Until
                        && e.ColdTaken == effect.ColdTaken && e.PhysicalToLightning == effect.PhysicalToLightning
                        && e.MoreTaken == effect.MoreTaken && e.LessDealt == effect.LessDealt && e.Spread == effect.Spread
                        && e.CastSpeedPct == effect.CastSpeedPct && e.MovementSpeedPct == effect.MovementSpeedPct
                        && e.ThawChillMagnitude == effect.ThawChillMagnitude && e.ThawChillSeconds == effect.ThawChillSeconds
                        && (kind != Kind.Chill || e.Source == effect.Source)
                        && e.AuraSource == effect.AuraSource)
                        effects.RemoveAt(ri);
                }
            }
            else ReplaceOldestStackingShockAtCap(effect.ShockStackLimit);
            effects.Add(effect);
            if (effect.Spread > 0) Interlocked.Increment(ref spreadsAdded);
            Interlocked.Increment(ref anyAdded);
            return effect;
        }

        if (chilling > 0 && !a.CannotChill)
        {
            int avoidChill = ActorScale.Saturate((long)targetEffects[Stat.BaseAvoidChillPct] + targetEffects[Stat.AvoidChillPct] + avoidAll);
            if (avoidChill <= 0 || !RandomRolls.Chance(avoidChill, 100, random))
            {
                long targetSelf = (long)targetEffects[Stat.ChillEffectivenessOnSelfPlusPct] + targetEffects[Stat.ColdAilmentEffectOnSelfPlusPct];
                double effMod = Math.Max(0, 1 + a.ChillEffectVirt / 100.0) * Math.Max(0, 1 + a.RangerMoreEffect / 100.0) * Math.Max(0, 1 + targetSelf / 100.0);
                int mag = Effectiveness(chilling * a.ChillAsThough, threshold, effMod, a.ChillCapVal, a.ChillMinSlow);
                if (mag > 0 && ApplySnap(new(Kind.Chill, now, now + ChillBaseSeconds, mag)
                {
                    MoreTaken = a.ChillMoreTaken,
                    ColdTaken = chillIncreasesColdTaken,
                    LessDealt = a.ChillLessDealt,
                    Spread = a.ChillSpread,
                }, in a) is { } chilled)
                    (added ??= new List<Effect>(2)).Add(chilled);
            }
        }
        if (freezing > 0)
        {
            int freezeChance = (int)Math.Clamp((long)a.FreezeChance + (wasChilled ? a.FreezeChilledChance : 0) + targetEffects[Stat.ChanceToBeFrozenPct], int.MinValue, int.MaxValue);
            if ((guaranteedByCritical && !a.CritDoesNotFreeze || RandomRolls.Chance(freezeChance, 100, random)) && !a.CannotFreeze)
            {
                if (wasChilled)
                    freezeDamageMultiplier *= Math.Max(0, 1 + a.FreezeChilledAsThoughPct / 100d);
                double duration = Math.Min(3, 6 * freezing * a.FreezeAsThough * freezeDamageMultiplier / threshold);
                int avoidFreeze = ActorScale.Saturate((long)targetEffects[Stat.BaseAvoidFreezePct] + targetEffects[Stat.AvoidFreezePct] + avoidAll);
                if ((avoidFreeze <= 0 || !RandomRolls.Chance(avoidFreeze, 100, random))
                    && ApplySnap(new(Kind.Freeze, now, now + duration, 100) { Spread = a.FreezeSpread }, in a) is { } frozen)
                    (added ??= new List<Effect>(2)).Add(frozen);
            }
        }
        if (shocking > 0)
        {
            int shockChance = (int)Math.Clamp((long)a.ShockChance + targetEffects[Stat.ChanceToBeShockedPct] + (wasChilled ? a.ShockChilledChance : 0), int.MinValue, int.MaxValue);
            if ((guaranteedByCritical || a.AlwaysShock || RandomRolls.Chance(shockChance, 100, random)) && !a.CannotShock)
            {
                long targetSelf = (long)targetEffects[Stat.ShockedEffectOnSelfPlusPct] + targetEffects[Stat.LightningAilmentEffectOnSelfPlusPct];
                double effMod = Math.Max(0, 1 + a.ShockEffectVirt / 100.0) * Math.Max(0, 1 + a.RangerMoreEffect / 100.0) * Math.Max(0, 1 + targetSelf / 100.0);
                int mag = Effectiveness(shocking * a.ShockAsThough, threshold, effMod, rules.Shock.MagnitudeLimit > 0 ? int.MaxValue : a.ShockCapVal, a.ShockMinTaken);
                if (mag > 0)
                {
                    int avoidShock = ActorScale.Saturate((long)targetEffects[Stat.BaseAvoidShockPct] + targetEffects[Stat.AvoidShockPct] + avoidAll);
                    if ((avoidShock <= 0 || !RandomRolls.Chance(avoidShock, 100, random))
                        && ApplySnap(new(Kind.Shock, now, now + ShockBaseSeconds, mag) { Spread = a.ShockSpread }, in a) is { } shocked)
                        (added ??= new List<Effect>(2)).Add(shocked);
                }
            }
        }
        if (added is { Count: > 0 } && (a.EquivalentShockOnChill || a.EquivalentChillOnShock))
        {
            Effect? naturalShock = null, naturalChill = null;
            for (int i = added.Count - 1; i >= 0; i--)
            {
                var e = added[i];
                if (naturalShock is null && e.Kind == Kind.Shock) naturalShock = e;
                else if (naturalChill is null && e.Kind == Kind.Chill) naturalChill = e;
            }
            if (naturalChill is { } chill && a.EquivalentShockOnChill && !a.CannotShock)
            {
                int avoidShock = ActorScale.Saturate((long)targetEffects[Stat.BaseAvoidShockPct] + targetEffects[Stat.AvoidShockPct] + avoidAll);
                if ((avoidShock <= 0 || !RandomRolls.Chance(avoidShock, 100, random))
                    && ApplySnap(new(Kind.Shock, now, now + ShockBaseSeconds, chill.Magnitude) { Spread = a.ShockSpread }, in a) is { } eqShock)
                    added.Add(eqShock);
            }
            if (naturalShock is { } shock && a.EquivalentChillOnShock && !a.CannotChill)
            {
                int avoidChill = ActorScale.Saturate((long)targetEffects[Stat.BaseAvoidChillPct] + targetEffects[Stat.AvoidChillPct] + avoidAll);
                if ((avoidChill <= 0 || !RandomRolls.Chance(avoidChill, 100, random))
                    && ApplySnap(new(Kind.Chill, now, now + ChillBaseSeconds, shock.Magnitude) { ColdTaken = chillIncreasesColdTaken, Spread = a.ChillSpread }, in a) is { } eqChill)
                    added.Add(eqChill);
            }
        }
        return added ?? EmptyEffects;
    }

    static readonly List<Effect> EmptyEffects = [];

    public List<Effect> Inflict(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, Random random, double area,
        bool coldTakenFromChill, double freezeDamageMultiplier, HitRules rules, DamagePacket? maceChillDamage)
    {
        if (threshold <= 0) return EmptyEffects;
        if (damage.IsZero && maceChillDamage is null) return EmptyEffects;
        // Fast path for pure non-elemental hits (e.g. Caustic Arrow physical+chaos) when attacker has no conversion-to-ailment stat.
        if (maceChillDamage is null
            && damage[DamageType.Fire].IsZero && damage[DamageType.Cold].IsZero && damage[DamageType.Lightning].IsZero
            && attacker(Stat.AllDamageCanChill) == 0 && attacker(Stat.AllDamageCanFreeze) == 0 && attacker(Stat.AllDamageCanShock) == 0
            && (damage[DamageType.Chaos].IsZero || (attacker(Stat.ChaosDamageCanChill) == 0 && attacker(Stat.ChaosDamageCanShock) == 0 && attacker(Stat.ChaosDamageCanFreeze) == 0))
            && (damage[DamageType.Physical].IsZero || (attacker(Stat.PhysicalDamageCanShock) == 0 && attacker(Stat.PhysicalDamageCanChill) == 0)))
            return EmptyEffects;
        // Elemental Overload: ailments never count as being from critical strikes. Perfect Agony: non-critical strikes
        // cannot inflict ailments, damaging or not; with Elemental Overload every hit counts as non-critical, so the two
        // together stop hits inflicting any ailment (poewiki /wiki/Perfect_Agony).
        if (attacker(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (attacker(Stat.KeystoneAilmentCrit) != 0 && !critical) return EmptyEffects;
        List<Effect>? added = null;
        void Add(Effect effect)
        {
            int avoidance = effect.Kind switch
            {
                Kind.Chill => ActorScale.Saturate((long)target(Stat.BaseAvoidChillPct) + target(Stat.AvoidChillPct) + target(Stat.AvoidAllElementalStatusPct)),
                Kind.Freeze => ActorScale.Saturate((long)target(Stat.BaseAvoidFreezePct) + target(Stat.AvoidFreezePct) + target(Stat.AvoidAllElementalStatusPct)),
                Kind.Shock => ActorScale.Saturate((long)target(Stat.BaseAvoidShockPct) + target(Stat.AvoidShockPct) + target(Stat.AvoidAllElementalStatusPct)),
                _ => 0,
            };
            if (effect.Magnitude <= 0 || RandomRolls.Chance(avoidance, 100, random)) return;
            if (Apply(effect, attacker, target, rules) is { } e) (added ??= new List<Effect>(2)).Add(e);
        }
        bool guaranteedByCritical = critical && attacker(Stat.CriticalStrikesDoNotAlwaysApplyNonDamagingAilments) == 0;
        double freezing = Inflicting(Kind.Freeze, DamageType.Cold, damage, attacker, critical);
        double shocking = Inflicting(Kind.Shock, DamageType.Lightning, damage, attacker, critical);
        bool chillIncreasesColdTaken = coldTakenFromChill || attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        // "X% chance to Freeze Enemies which are Chilled" (Hypothermia) counts the target's chill from earlier hits, not
        // the one this hit is about to add.
        bool wasChilled = (freezing > 0 || shocking > 0) && Magnitude(Kind.Chill, now) > 0;
        // The chill of the hit itself is not rolled in Add, so its avoidance rolls here, before the chill is applied.
        int avoidChill = ActorScale.Saturate((long)target(Stat.BaseAvoidChillPct) + target(Stat.AvoidChillPct)
            + target(Stat.AvoidAllElementalStatusPct));
        if ((avoidChill <= 0 || !RandomRolls.Chance(avoidChill, 100, random))
            && ChillFromHit(damage, critical, threshold, now, attacker, target, area, chillIncreasesColdTaken,
                includeAllDamage: false, source: 0, maceChillDamage) is { } chilled)
            (added ??= new List<Effect>(2)).Add(chilled);
        // The chance rolls first, so a prohibition leaves the random sequence of the hits after it unchanged.
        if (freezing > 0)
        {
            int freezeChance = (int)Math.Clamp((long)attacker(Stat.ChanceToFreezePct)
                + (wasChilled ? attacker(Stat.AdditionalChanceToFreezeChilledEnemiesPct) : 0)
                + target(Stat.ChanceToBeFrozenPct), int.MinValue, int.MaxValue);
            if ((guaranteedByCritical && attacker(Stat.CriticalStrikesDoNotAlwaysFreeze) == 0
                    || RandomRolls.Chance(freezeChance, 100, random))
                && !CannotInflict("freeze", attacker))
            {
                if (wasChilled)
                    freezeDamageMultiplier *= Math.Max(0, 1 + attacker(Stat.FreezeChilledEnemiesAsThoughDealtDamagePlusPct) / 100d);
                double asThough = AsThough(Kind.Freeze, attacker);
                double duration = Math.Min(3, 6 * freezing * asThough * freezeDamageMultiplier / threshold);
                if (Quantities.HasOverrides)
                    duration = Quantities.OfDouble("freeze_duration_seconds", duration, FreezeDurationInputs,
                        [freezing, asThough, freezeDamageMultiplier, threshold]);
                Add(new(Kind.Freeze, now, now + duration, 100)
                    { Spread = SpreadRadius(Kind.Freeze, attacker, area) });
            }
        }
        if (shocking > 0)
        {
            int shockChance = (int)Math.Clamp((long)attacker(Stat.ChanceToShockPct) + target(Stat.ChanceToBeShockedPct)
                + (wasChilled ? attacker(Stat.ChanceToShockChilledEnemiesPct) : 0),
                int.MinValue, int.MaxValue);
            if ((guaranteedByCritical || attacker(Stat.AlwaysShock) != 0
                    || RandomRolls.Chance(shockChance, 100, random))
                && !CannotInflict("shock", attacker))
                Add(new(Kind.Shock, now, now + ShockBaseSeconds, Effectiveness(shocking * AsThough(Kind.Shock, attacker), threshold,
                    EffectModifier(Kind.Shock, attacker, target), rules.Shock.MagnitudeLimit > 0 ? int.MaxValue : ShockCap(attacker),
                    attacker(Stat.ShockMinimumDamageTakenIncreasePct)))
                    { Spread = SpreadRadius(Kind.Shock, attacker, area) });
        }
        // Coursing Current: "inflict the equivalent Shock on inflicting Chill with Hits" and the reverse; the same
        // magnitude, on the same hit. Take both inputs before adding either derived ailment.
        if (added is { Count: > 0 })
        {
            Effect? naturalShock = null, naturalChill = null;
            for (int i = added.Count - 1; i >= 0; i--)
            {
                var e = added[i];
                if (naturalShock is null && e.Kind == Kind.Shock) naturalShock = e;
                else if (naturalChill is null && e.Kind == Kind.Chill) naturalChill = e;
            }
            if (naturalChill is { } chill
                && attacker(Stat.InflictEquivalentShockOnInflictingChillWithHits) != 0
                && !CannotInflict("shock", attacker))
                Add(new(Kind.Shock, now, now + ShockBaseSeconds, chill.Magnitude) { Spread = SpreadRadius(Kind.Shock, attacker, area) });
            if (naturalShock is { } shock
                && attacker(Stat.InflictEquivalentChillOnInflictingShockWithHits) != 0
                && !CannotInflict("chill", attacker))
                Add(new(Kind.Chill, now, now + ChillBaseSeconds, shock.Magnitude)
                    { ColdTaken = chillIncreasesColdTaken, Spread = SpreadRadius(Kind.Chill, attacker, area) });
        }
        return added ?? EmptyEffects;
    }

    public Effect? ChillFromHit(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, double area, bool coldTakenFromChill,
        bool includeAllDamage = false, uint source = 0) =>
        ChillFromHit(damage, critical, threshold, now, attacker, target, area, coldTakenFromChill, includeAllDamage, source, null);

    Effect? ChillFromHit(DamagePacket damage, bool critical, double threshold, double now,
        Func<uint, int> attacker, Func<uint, int> target, double area, bool coldTakenFromChill,
        bool includeAllDamage, uint source, DamagePacket? maceChillDamage)
    {
        if (threshold <= 0 || CannotInflict("chill", attacker)) return null;
        if (attacker(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (attacker(Stat.KeystoneAilmentCrit) != 0 && !critical) return null;
        double chilling = Inflicting(Kind.Chill, DamageType.Cold, damage, attacker, critical, maceChillDamage);
        if (includeAllDamage)
        {
            double combined = Inflicting(Kind.Chill, DamageType.Cold, damage,
                name => name == Stat.AllDamageCanChill ? 1 : attacker(name), critical);
            if (combined <= chilling) return null; // The normal hit already evaluated the same cold share.
            chilling = combined;
        }
        if (chilling <= 0) return null;
        return Apply(new(Kind.Chill, now, now + ChillBaseSeconds, Effectiveness(chilling * AsThough(Kind.Chill, attacker), threshold,
            EffectModifier(Kind.Chill, attacker, target), ChillCap(attacker), attacker(Stat.ChillMinimumSlowPct)))
        {
            MoreTaken = attacker(Stat.EnemiesChilledByHitsTakeDamageIncreasedByChillEffect) != 0,
            ColdTaken = coldTakenFromChill,
            LessDealt = attacker(Stat.EnemiesChilledByHitsDealDamageLessenedByChillEffect) != 0,
            Spread = SpreadRadius(Kind.Chill, attacker, area), Source = source,
        }, attacker, target);
    }

    /// <summary>The damage that counts for an ailment: its own element's, and another type's with "All Damage with Hits can
    /// Shock" (all_damage_can_*), "Your Chaos Damage can Shock" (one type's, Stormy Seas' cold among them) or, for shock,
    /// "Your Elemental Damage can Shock". Each type counts once. "Your Cold Damage cannot Freeze" (Replica Tasalio's
    /// Sign) keeps a type out whatever lets it, as a cannot does. A critical strike also lets every type with "All Damage
    /// from Critical Strikes can Shock" (all_damage_from_critical_strikes_can_*: Stormblood during its effect).</summary>
    static double Inflicting(Kind kind, DamageType own, DamagePacket damage, Func<uint, int> attacker,
        bool critical = false, DamagePacket? additionalEligible = null)
    {
        if (damage.IsZero && additionalEligible is null) return 0;
        var stats = Stats[(int)kind];
        string ailment = stats.Name;
        bool all = AllDamageCan(ailment, attacker);
        bool critAll = critical && attacker(stats.Critical.Value) != 0;
        bool elemCanShock = kind == Kind.Shock && attacker(Stat.ElementalDamageCanShock) != 0;
        double total = 0;
        for (int i = 0; i < 5; i++)
        {
            var type = (DamageType)i;
            var range = damage[type];
            if (range.IsZero) continue;
            var keys = stats.Damage[i];
            bool reassigned = (type == DamageType.Cold && kind is Kind.Freeze or Kind.Chill && attacker(Stat.UniqueColdDamageIgnites) != 0)
                || (type == DamageType.Lightning && kind == Kind.Shock && attacker(Stat.UniqueLightningDamageFreezes) != 0);
            if (reassigned || attacker(keys.Cannot.Value) != 0) continue;
            bool enabled = (type == DamageType.Fire && kind == Kind.Shock && attacker(Stat.UniqueFireDamageShocks) != 0)
                || (type == DamageType.Lightning && kind == Kind.Freeze && attacker(Stat.UniqueLightningDamageFreezes) != 0);
            if (type == own || enabled || all || critAll
                || (elemCanShock && DamageTypes.IsElemental(type))
                || attacker(keys.Can.Value) != 0)
                total += range.Min;
            else if (additionalEligible is not null)
                total += additionalEligible[type].Min;
        }
        return total;
    }

    /// <summary>"All Damage can Ignite/Freeze/Shock/Chill" (all_damage_can_*) for this ailment; Hexblast's and Hexblast of
    /// Contradiction's all_damage_can_ignite_freeze_shock counts for ignite, freeze and shock.</summary>
    public static bool AllDamageCan(string ailment, Func<uint, int> attacker) => ailment switch
    {
        "ignite" => attacker(Stat.AllDamageCanIgnite) != 0 || attacker(Stat.AllDamageCanIgniteFreezeShock) != 0,
        "freeze" => attacker(Stat.AllDamageCanFreeze) != 0 || attacker(Stat.AllDamageCanIgniteFreezeShock) != 0,
        "shock" => attacker(Stat.AllDamageCanShock) != 0 || attacker(Stat.AllDamageCanIgniteFreezeShock) != 0,
        "chill" => attacker(Stat.AllDamageCanChill) != 0,
        _ => attacker(Stat.Of($"all_damage_can_{ailment}")) != 0,
    };

    /// <summary>Whether the attacker's hits cannot inflict this elemental ailment ("ignite", "chill", "freeze" or
    /// "shock"): Elemental Focus's cannot_inflict_status_ailments ("Supported Skills cannot inflict Elemental Ailments"),
    /// never_ignite_chill_freeze_shock, and the per-ailment never_* stats; never_freeze_or_chill covers both cold
    /// ailments.</summary>
    public static bool CannotInflict(string ailment, Func<uint, int> attacker) =>
        attacker(Stat.CannotInflictStatusAilments) != 0 || attacker(Stat.NeverIgniteChillFreezeShock) != 0
        || attacker(ailment switch
        {
            "ignite" => Stat.NeverIgnite,
            "chill" => Stat.NeverChill,
            "freeze" => Stat.NeverFreeze,
            "shock" => Stat.NeverShock,
            _ => Stat.Of($"never_{ailment}"),
        }) != 0
        || ailment is "chill" or "freeze" && attacker(Stat.NeverFreezeOrChill) != 0
        || HandedProhibitions(ailment, attacker);

    // The (stat, ailment) prohibitions modules handed over, in the order they were handed over.
    static volatile (uint Stat, string Ailment)[] _prohibitions = [];
    static readonly object ProhibitionLock = new();

    static bool HandedProhibitions(string ailment, Func<uint, int> attacker)
    {
        foreach (var (stat, prohibited) in _prohibitions)
            if (prohibited == ailment && attacker(stat) != 0) return true;
        return false;
    }

    /// <summary>A hand-over for modules: an attacker with the stat of a pair cannot inflict that pair's ailment (the
    /// name <see cref="CannotInflict"/> is asked with). The framework names none; disposing the result (the module's
    /// lifetime) takes back the pairs it added.</summary>
    public static IDisposable HandOverInflictProhibitions(IReadOnlyCollection<(uint Stat, string Ailment)> pairs)
    {
        (uint, string)[] added;
        lock (ProhibitionLock)
        {
            added = [.. pairs.Distinct().Except(_prohibitions)];
            _prohibitions = [.. _prohibitions, .. added];
        }
        return new ProhibitionHandOver(added);
    }

    sealed class ProhibitionHandOver((uint, string)[] added) : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (ProhibitionLock) _prohibitions = [.. _prohibitions.Except(added)];
        }
    }

    /// <summary>Brine Bound (chance_to_freeze_enemies_for_1_second_when_hit_%): a freeze of a set base duration, through
    /// the same duration modifiers, threshold, minimum and immunity as a hit's, spreading by the player's area modifier
    /// <paramref name="area"/>.</summary>
    public Effect? Freeze(double seconds, double now, Func<uint, int> attacker, Func<uint, int> target, double area = 1) =>
        Freeze(seconds, now, attacker, target, area, default);

    public Effect? Freeze(double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area, FreezeRules rules) =>
        Apply(new(Kind.Freeze, now, now + seconds, 100) { Spread = SpreadRadius(Kind.Freeze, attacker, area) },
            attacker, target, new(default, rules));

    /// <summary>Shatter: the monster left no corpse, so its ailments end with it (the next presentation takes their buffs
    /// off) and none spreads.</summary>
    public void Shatter()
    {
        effects.Clear();
        spread.Clear();
        (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
        coldTakenSpread = null;
        Shattered = true;
    }

    /// <summary>A chill or shock that deals no damage ("Chill Attackers for 4 seconds on Block"), for <paramref name="seconds"/>
    /// through a hit's duration modifiers and immunity, from the <paramref name="stated"/> effect when its source gives one
    /// ("reducing their Action Speed by 30%"). It spreads by the player's area modifier <paramref name="area"/>.</summary>
    public Effect? WithoutDamage(Kind kind, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area = 1, int? stated = null) =>
        WithoutDamage(kind, seconds, now, attacker, target, area, stated, default);

    public Effect? WithoutDamage(Kind kind, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        double area, int? stated, ShockRules rules) =>
        Apply(new(kind, now, now + seconds, BaseWithoutDamage(kind, attacker, target, stated, rules))
            {
                Spread = SpreadRadius(kind, attacker, area),
                ColdTaken = kind == Kind.Chill && attacker(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0,
            }, attacker, target, new(rules, default));

    public void ApplyAura(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated = null) => ApplyAura(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill: false);

    public void ApplyAura(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated, bool coldTakenFromChill) =>
        ApplyAuraEffect(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill, 0);

    public void ApplyAura(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated, bool coldTakenFromChill, ShockRules rules) =>
        ApplyAuraEffect(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill, 0, rules);

    public Effect? ApplyAuraEffect(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker,
        Func<uint, int> target, int? stated, bool coldTakenFromChill, uint owner) =>
        ApplyAuraEffect(kind, source, seconds, now, attacker, target, stated, coldTakenFromChill, owner, default);

    Effect? ApplyAuraEffect(Kind kind, ulong source, double seconds, double now, Func<uint, int> attacker,
        Func<uint, int> target, int? stated, bool coldTakenFromChill, uint owner, ShockRules rules)
    {
        var effect = Apply(new(kind, now, now + seconds, BaseWithoutDamage(kind, attacker, target, stated, rules))
            { AuraSource = source, Source = owner, ColdTaken = kind == Kind.Chill && coldTakenFromChill },
            attacker, target, new(rules, default));
        if (effect is null) RemoveAura(kind, source);
        return effect;
    }

    /// <summary>Keep a permanent aura at its current magnitude while its source covers the target.</summary>
    public bool KeepPermanentAura(Kind kind, ulong source, double now, Func<uint, int> attacker, Func<uint, int> target) =>
        KeepPermanentAura(kind, source, now, attacker, target, stated: null, rules: default);

    public bool KeepPermanentAura(Kind kind, ulong source, double now, Func<uint, int> attacker, Func<uint, int> target,
        int? stated, ShockRules rules = default)
    {
        double magnitude = Grace || Immune(kind, target) ? 0 : BaseWithoutDamage(kind, attacker, target, stated, rules);
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Kind != kind || effect.AuraSource != source) continue;
            if (magnitude > 0 && effect.Magnitude == magnitude
                && (kind != Kind.Shock || effect.PhysicalToLightning == attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning))
                && double.IsPositiveInfinity(effect.Until)) return true;
            RemoveAura(kind, source);
            break;
        }
        return magnitude > 0 && Apply(new(kind, now, double.PositiveInfinity, magnitude) { AuraSource = source },
            attacker, target, new(rules, default)) is not null;
    }

    /// <summary>The ground owns its expiry. Its ailment only applies while it still covers the target.</summary>
    public bool KeepGroundAura(Kind kind, ulong source, double until, double now, Func<uint, int> attacker,
        Func<uint, int> target, uint owner, ShockRules rules) =>
        KeepGroundAura(kind, source, until, now, attacker, target, owner, rules, stated: null);

    /// <summary>The ground owns its expiry with an optional explicit base magnitude (e.g. shocked_ground_base_magnitude_override).</summary>
    public bool KeepGroundAura(Kind kind, ulong source, double until, double now, Func<uint, int> attacker,
        Func<uint, int> target, uint owner, ShockRules rules, int? stated)
    {
        double magnitude = now >= until || Grace || Immune(kind, target) ? 0 : BaseWithoutDamage(kind, attacker, target, stated, rules);
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Kind != kind || effect.AuraSource != source) continue;
            if (magnitude > 0 && effect.Magnitude == magnitude
                && (kind != Kind.Shock || effect.PhysicalToLightning == attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning))
                && effect.Until == until) return true;
            RemoveAura(kind, source);
            break;
        }
        return magnitude > 0 && Apply(new(kind, now, until, magnitude)
            { AuraSource = source, FixedGroundExpiry = true, Source = owner }, attacker, target, new(rules, default)) is not null;
    }

    public void RemoveAura(Kind kind, ulong source) => effects.RemoveAll(e => e.Kind == kind && e.AuraSource == source);

    // Chill and shock without damage: 10% and 15% base unless the source states its own (wiki Chill and Shock), through
    // the effect modifiers, up to the cap.
    static double BaseWithoutDamage(Kind kind, Func<uint, int> attacker, Func<uint, int> target, int? stated = null,
        ShockRules shock = default)
    {
        int cap = kind == Kind.Chill ? ChillCap(attacker) : shock.MagnitudeLimit > 0 ? shock.MagnitudeLimit : ShockCap(attacker);
        int baseVal = stated ?? (kind == Kind.Chill ? 10 : 15);
        double effMod = EffectModifier(kind, attacker, target);
        double code = Math.Min(cap, Math.Floor(baseVal * effMod));
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ailment_without_damage_magnitude", code, WithoutDamageInputs, [cap, baseVal, effMod]);
    }

    /// <summary>A hit killed it while frozen and it shattered: its freeze is gone, but the kill was of a frozen enemy.</summary>
    public bool Shattered { get; private set; }

    /// <summary>Within the Tempest (enemy_shock_on_kill): the shock a killed monster's corpse gets, 15% base for 2 s
    /// through the shock effect and duration modifiers (wiki Within the Tempest; the 15% of shocks without damage, wiki
    /// Shock), up to the shock cap. It spreads like any shock the player inflicts, by the player's area modifier <paramref name="area"/>.</summary>
    public Effect? ShockOnKill(double now, Func<uint, int> attacker, Func<uint, int> target, double area = 1) =>
        ShockOnKill(now, attacker, target, area, default);

    public Effect? ShockOnKill(double now, Func<uint, int> attacker, Func<uint, int> target, double area, ShockRules rules) =>
        Apply(new(Kind.Shock, now, now + ShockBaseSeconds, BaseWithoutDamage(Kind.Shock, attacker, target, shock: rules))
            { Spread = SpreadRadius(Kind.Shock, attacker, area), OnKill = true }, attacker, target, new(rules, default));

    // "Shock/Chill/Freeze Enemies as though dealing X% more Damage" (PoB CalcOffence: the ailment's damage times each
    // <Ailment>AsThoughDealing more): the damage the magnitude or the freeze duration reads, not the hit's, nor the chance.
    // Weapon-local, per-hand and skill-named ones (Manabond, Stormbind, graft skills) are not read.
    static readonly Dictionary<Kind, uint[]> AsThoughStats = new()
    {
        [Kind.Chill] = [Stat.ActiveSkillChillAsThoughDamagePlusPctFinal, Stat.UniqueQuiverChillAsThoughDamagePlusPctFinal,
            Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal],
        [Kind.Freeze] = [Stat.FreezeAsThoughDealtDamagePlusPct, Stat.HelmetModFreezeAsThoughDamagePlusPctFinal,
            Stat.IceNovaFreezeAsThoughDamagePlusPctFinal, Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal],
        [Kind.Shock] = [Stat.SupportPureShockShockAsThoughDamagePlusPctFinal, Stat.ActiveSkillShockAsThoughDamagePlusPctFinal,
            Stat.HelmetModShockAsThoughDamagePlusPctFinal, Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal,
            Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal],
    };

    static double AsThough(Kind kind, Func<uint, int> attacker)
    {
        double more = 1;
        foreach (uint name in AsThoughStats[kind]) more *= Math.Max(0, 1 + attacker(name) / 100.0);
        return more;
    }

    static readonly string[] ChillCapInputs = ["override_cap"];
    static readonly string[] ShockCapInputs = ["voltaxic", "bonus"];
    static readonly string[] EffectModInputs = ["attacker_virt", "ranger_more", "target_self"];
    static readonly string[] ScaledDurationInputs = ["base_sec", "att_inc", "self_minus", "buildup_inc", "buildup_stacks"];
    static readonly string[] ThawChillInputs = ["att_inc", "self_minus"];
    static readonly string[] WithoutDamageInputs = ["cap", "base_val", "eff_mod"];

    // Shaper of Winter can override the 30% chill cap. Shock's 50% cap has additive bonuses.
    // Voltaxic Rift's +40% is carried by the legacy override stat, whose stored value is 100.
    static int ChillCap(Func<uint, int> attacker)
    {
        int overrideCap = attacker(Stat.ElementalistChillMaximumMagnitudeOverride);
        int code = overrideCap > 0 ? overrideCap : 30;
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("ailment_chill_cap", code, ChillCapInputs, [overrideCap]), 0, int.MaxValue);
    }

    static int ShockCap(Func<uint, int> attacker)
    {
        int voltaxic = attacker(Stat.UniqueVoltaxicRiftShockMaximumMagnitudeOverride) != 0 ? 1 : 0;
        int bonus = attacker(Stat.ShockMaximumMagnitudePlus);
        int code = (int)Math.Clamp(50L + (voltaxic != 0 ? 40 : 0) + bonus, 0, int.MaxValue);
        return !Quantities.HasOverrides ? code : (int)Math.Clamp(Quantities.Of("ailment_shock_cap", code, ShockCapInputs, [voltaxic, bonus]), 0, int.MaxValue);
    }

    static double EffectModifier(Kind kind, Func<uint, int> attacker, Func<uint, int> target)
    {
        int attVirt = attacker(Stats[(int)kind].Effect.Value);
        int rangerMore = attacker(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal);
        long targetSelf = kind == Kind.Chill
            ? (long)target(Stat.ChillEffectivenessOnSelfPlusPct) + target(Stat.ColdAilmentEffectOnSelfPlusPct)
            : (long)target(Stat.ShockedEffectOnSelfPlusPct) + target(Stat.LightningAilmentEffectOnSelfPlusPct);
        double code = Math.Max(0, 1 + attVirt / 100.0) * Math.Max(0, 1 + rangerMore / 100.0) * Math.Max(0, 1 + targetSelf / 100.0);
        return !Quantities.HasOverrides ? code : Quantities.OfDouble("ailment_effect_modifier", code, EffectModInputs, [attVirt, rangerMore, targetSelf]);
    }

    /// <summary>One inflicted ailment with its base duration: the attacker's and target's duration modifiers, a freeze
    /// under 0.3 s discarded, the target's immunity. Null when it does not apply. The attacker's increase and the
    /// target's increase on itself add up (PoB CalcOffence: Enemy…Duration INC + Self…Duration INC); a positive
    /// base_self_*_duration_-% is a reduction.</summary>
    /// <summary>No chill, freeze or shock lands while set (an encounter's grace: SpawnedMonster.EntranceGrace).</summary>
    static long spreadsAdded;
    static long anyAdded;
    /// <summary>True once any spreading elemental ailment has been applied anywhere in the process.</summary>
    public static bool AnySpreadAdded => Volatile.Read(ref spreadsAdded) > 0;
    /// <summary>True once any elemental ailment has been applied anywhere in the process.</summary>
    public static bool AnyApplied => Volatile.Read(ref anyAdded) > 0;

    public bool Grace { get; set; }

    Effect? Apply(Effect effect, Func<uint, int> attacker, Func<uint, int> target, HitRules rules = default)
    {
        if (Grace) return null;
        var (kind, now) = (effect.Kind, effect.From);
        double seconds = effect.Until - now;
        int buildup = kind == Kind.Freeze && now < freezeBuildupUntil ? freezeBuildupStacks : 0;
        if (!effect.FixedGroundExpiry && !double.IsPositiveInfinity(seconds))
        {
            double baseSec = seconds;
            int attInc = attacker(Stats[(int)kind].Duration.Value);
            int selfMinus = target(Stats[(int)kind].SelfDuration.Value);
            seconds = baseSec * Math.Max(0, 1 + (attInc - (double)selfMinus + (double)freezeBuildupDurationIncrease * buildup) / 100);
            if (Quantities.HasOverrides)
                seconds = Quantities.OfDouble("ailment_scaled_duration", seconds, ScaledDurationInputs, [baseSec, attInc, selfMinus, freezeBuildupDurationIncrease, buildup]);
        }
        if (effect.Magnitude <= 0 || Immune(kind, target)) return null;
        if (kind == Kind.Freeze)
        {
            bool canBuildUp = rules.Freeze.BuildupDurationIncrease > 0 && rules.Freeze.BuildupSeconds > 0;
            if (seconds < .3 || canBuildUp && seconds <= .3)
            {
                if (canBuildUp && seconds >= .001)
                {
                    freezeBuildupStacks = buildup < int.MaxValue ? buildup + 1 : buildup;
                    freezeBuildupUntil = now + rules.Freeze.BuildupSeconds;
                    freezeBuildupDurationIncrease = rules.Freeze.BuildupDurationIncrease;
                    Interlocked.Increment(ref anyAdded);
                }
                return null;
            }
            // The minimum applies to the successful freeze's final duration, after consuming every stack.
            (freezeBuildupStacks, freezeBuildupUntil) = (0, 0);
            seconds = Math.Max(seconds, attacker(Stat.FreezeMinimumDurationXMs) / 1000.0);
            effect = effect with { FreezeDamageTakenPct = rules.Freeze.DamageTakenPct };
            if (rules.Freeze.ThawChillMagnitude > 0 && !CannotInflict("chill", attacker) && !Immune(Kind.Chill, target))
            {
                int chillInc = attacker(Stat.VirtualChillDurationPlusPct), chillSelf = target(Stat.BaseSelfChillDurationMinusPct);
                double thawSec = ChillBaseSeconds * Math.Max(0, 1 + (chillInc - (double)chillSelf) / 100);
                if (Quantities.HasOverrides) thawSec = Quantities.OfDouble("ailment_thaw_chill_duration", thawSec, ThawChillInputs, [chillInc, chillSelf]);
                effect = effect with
                {
                    ThawChillMagnitude = BaseWithoutDamage(Kind.Chill, attacker, target, rules.Freeze.ThawChillMagnitude),
                    ThawChillSeconds = thawSec,
                };
            }
        }
        if (seconds <= 0) return null;
        if (kind == Kind.Shock)
        {
            effect = effect with
            {
                Magnitude = rules.Shock.ClampMagnitude(effect.Magnitude),
                ShockStackLimit = rules.Shock.StackLimit,
                PhysicalToLightning = attacker(Stat.EnemiesShockedByYouHavePhysicalDamagePctConvertedToLightning),
                CastSpeedPct = attacker(Stat.EnemiesYouShockCastSpeedPlusPct),
                MovementSpeedPct = attacker(Stat.EnemiesYouShockMovementSpeedPlusPct),
            };
        }
        effect = effect with { Until = effect.FixedGroundExpiry ? effect.Until : now + seconds / expiryRate, Duration = seconds,
            Source = effect.Source != 0 ? effect.Source : Program.ActingPlayer.Value?.Id ?? 0 };
        // Keep independent stacks and source-specific chills when removing weaker effects.
        ExpireEffects(now);
        if (kind == Kind.Chill)
            effect = effect with { StartsChill = Magnitude(Kind.Chill, now) <= 0 };
        effects.RemoveAll(e => e.ShockStackLimit == 0 && effect.ShockStackLimit == 0
            && e.FreezeDamageTakenPct == effect.FreezeDamageTakenPct
            && e.Kind == kind && e.Magnitude <= effect.Magnitude && e.Until <= effect.Until
            && e.ColdTaken == effect.ColdTaken && e.PhysicalToLightning == effect.PhysicalToLightning
            && (e.MoreTaken, e.LessDealt, e.Spread) == (effect.MoreTaken, effect.LessDealt, effect.Spread)
            && e.CastSpeedPct == effect.CastSpeedPct && e.MovementSpeedPct == effect.MovementSpeedPct
            && e.ThawChillMagnitude == effect.ThawChillMagnitude && e.ThawChillSeconds == effect.ThawChillSeconds
            && (kind != Kind.Chill || e.Source == effect.Source)
            && e.AuraSource == effect.AuraSource);
        if (effect.ShockStackLimit > 0) ReplaceOldestStackingShockAtCap(effect.ShockStackLimit);
        effects.Add(effect);
        Interlocked.Increment(ref anyAdded);
        if (effect.Spread > 0) Interlocked.Increment(ref spreadsAdded);
        return effect;
    }

    void ExpireEffects(double now)
    {
        Effect? lastFreeze = null;
        foreach (var effect in effects)
            if (effect.Kind == Kind.Freeze && (lastFreeze is null || effect.Until >= lastFreeze.Until))
                lastFreeze = effect;
        effects.RemoveAll(e => Expired(e, now));
        if (lastFreeze is not { ThawChillMagnitude: >= 5, ThawChillSeconds: > 0 } freeze
            || !Expired(freeze, now) || effects.Any(e => e.Kind == Kind.Freeze && e.From <= now)
            || spread.TryGetValue(Kind.Freeze, out var other) && (other.Until > freeze.Until || !Expired(other, now))) return;
        double until = freeze.Until + freeze.ThawChillSeconds / expiryRate;
        if (until > now && !Grace)
            effects.Add(new(Kind.Chill, freeze.Until, until, freeze.ThawChillMagnitude)
                { Source = freeze.Source, Duration = freeze.ThawChillSeconds });
    }

    void ReplaceOldestStackingShockAtCap(int limit)
    {
        int stacks = 0, oldest = -1;
        for (int i = 0; i < effects.Count; i++)
        {
            if (effects[i].ShockStackLimit == 0) continue;
            if (oldest < 0 || effects[i].Until < effects[oldest].Until) oldest = i;
            stacks++;
        }
        if (stacks >= limit && oldest >= 0) effects.RemoveAt(oldest);
    }

    /// <summary>The buff instance each kind always has on its monster: the top of the range, which
    /// <see cref="Player.NextBuff"/> never hands out, so a monster's frequent ailment changes take nothing from the
    /// connection's counter and never meet another buff's instance on the same object.</summary>
    public static ushort Instance(Kind kind) => (ushort)(FirstInstance + (int)kind);
    public const ushort FirstInstance = ushort.MaxValue - 2;

    /// <summary>The buffs to take off and put on so the client shows what applies at <paramref name="now"/>: a kind
    /// whose strongest magnitude changed is sent again (the old one removed first, on the same instance); expired effects
    /// are dropped.</summary>
    public List<(Kind Kind, ushort? Removed, ushort? Added, int Magnitude)> Present(double now) =>
        [.. PresentWithSource(now).Select(c => (c.Kind, c.Removed, c.Added, c.Magnitude))];

    /// <summary><see cref="Present"/>, with the source (<see cref="Effect.Source"/>) of each kind's strongest effect.</summary>
    public List<(Kind Kind, ushort? Removed, ushort? Added, int Magnitude, uint Source)> PresentWithSource(double now)
    {
        ExpireEffects(now);
        for (var kind = Kind.Chill; kind <= Kind.Shock; kind++)
            if (spread.TryGetValue(kind, out var copy) && Expired(copy, now)) spread.Remove(kind);
        var changes = new List<(Kind, ushort?, ushort?, int, uint)>();
        foreach (var kind in Enum.GetValues<Kind>())
        {
            int magnitude = (int)Magnitude(kind, now);
            bool had = shown.TryGetValue(kind, out int old);
            if (had ? old == magnitude : magnitude == 0) continue;
            if (magnitude > 0) shown[kind] = magnitude;
            else shown.Remove(kind);
            uint source = magnitude > 0 ? Active(kind, now).MaxBy(e => e.Magnitude)?.Source ?? 0 : 0;
            changes.Add((kind, had ? Instance(kind) : null, magnitude > 0 ? Instance(kind) : null, magnitude, source));
        }
        return changes;
    }
}
