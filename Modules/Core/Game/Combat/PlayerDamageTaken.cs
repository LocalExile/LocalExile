using GameServer.Core.World;

/// <summary>The player's own stats that change an incoming hit: the damage shift and avoidance before mitigation, then
/// after resistance and armour the flat damage taken, the increased damage taken and the share of a blocked hit (PoB
/// CalcDefence's TakenHit: max(damage after mitigation + flat, 0) × the taken multiplier), and last the share of its
/// Life damage that mana takes.</summary>
public static class PlayerDamageTaken
{
    const DamageType P = DamageType.Physical, F = DamageType.Fire, C = DamageType.Cold, L = DamageType.Lightning,
        X = DamageType.Chaos;

    static readonly (uint Stat, DamageType[] From, DamageType To)[] PurityShifts =
    [
        (Stat.ColdAndLightningHitAndDotDamagePctTakenAsFireWhileAffectedByPurityOfFire, [C, L], F),
        (Stat.FireAndLightningHitAndDotDamagePctTakenAsColdWhileAffectedByPurityOfIce, [F, L], C),
        (Stat.FireAndColdHitAndDotDamagePctTakenAsLightningWhileAffectedByPurityOfLightning, [F, C], L),
    ];

    static readonly (uint Stat, DamageType[] From, DamageType To)[] HitAndDotShifts =
    [
        (Stat.PhysicalHitAndDotDamagePctTakenAsFire, [P], F),
        (Stat.FireHitAndDotDamagePctTakenAsLightning, [F], L),
        (Stat.ColdHitAndDotDamagePctTakenAsFire, [C], F),
        (Stat.ColdHitAndDotDamagePctTakenAsLightning, [C], L),
        (Stat.LightningHitAndDotDamagePctTakenAsFire, [L], F),
        (Stat.ChaosHitAndDotDamagePctTakenAsFire, [X], F),
        (Stat.ChaosHitAndDotDamagePctTakenAsLightning, [X], L),
    ];

    static readonly (uint Stat, DamageType[] From, DamageType To)[] Shifts =
    [
        (Stat.PhysicalDamageTakenPctAsFire, [P], F),
        (Stat.PhysicalDamageTakenPctAsCold, [P], C),
        (Stat.PhysicalDamageTakenPctAsLightning, [P], L),
        (Stat.PhysicalDamageTakenPctAsChaos, [P], X),
        (Stat.FireDamageTakenPctAsCold, [F], C),
        (Stat.FireDamageTakenPctAsLightning, [F], L),
        (Stat.FireDamageTakenPctAsChaos, [F], X),
        (Stat.BaseFireHitDamageTakenPctAsPhysical, [F], P),
        (Stat.BaseFireHitDamageTakenPctAsPhysicalValueNegated, [F], P),
        (Stat.ColdDamageTakenPctAsFire, [C], F),
        (Stat.ColdDamageTakenPctAsLightning, [C], L),
        (Stat.ColdDamageTakenPctAsChaos, [C], X),
        (Stat.BaseColdHitDamageTakenPctAsPhysical, [C], P),
        (Stat.LightningDamageTakenPctAsFire, [L], F),
        (Stat.LightningDamageTakenPctAsCold, [L], C),
        (Stat.LightningDamageTakenPctAsChaos, [L], X),
        (Stat.BaseLightningHitDamageTakenPctAsPhysical, [L], P),
        (Stat.ColdAndLightningDamageTakenPctAsFire, [C, L], F),
        ..HitAndDotShifts,
        ..PurityShifts,
        (Stat.ElementalDamageTakenPctAsChaos, [F, C, L], X),
        (Stat.ElementalHitDamageTakenPctAsPhysical, [F, C, L], P),
    ];

    static readonly (uint Stat, DamageType[] From, DamageType To)[] OverTimeShifts =
    [
        (Stat.PhysicalDamageOverTimePctTakenAsFire, [P], F),
        (Stat.PhysicalDamageOverTimePctTakenAsCold, [P], C),
        (Stat.PhysicalDamageOverTimePctTakenAsLightning, [P], L),
        (Stat.PhysicalDamageOverTimePctTakenAsChaos, [P], X),
        (Stat.BasePhysicalDamageOverTimePctTakenAsChaos, [P], X),
        (Stat.FireDamageOverTimePercentTakenAsCold, [F], C),
        (Stat.FireDamageOverTimePctTakenAsLightning, [F], L),
        (Stat.FireDamageOverTimePctTakenAsChaos, [F], X),
        (Stat.ColdDamageOverTimePctTakenAsFire, [C], F),
        (Stat.ColdDamageOverTimePctTakenAsLightning, [C], L),
        (Stat.ColdDamageOverTimePctTakenAsChaos, [C], X),
        (Stat.LightningDamageOverTimePctTakenAsFire, [L], F),
        (Stat.LightningDamageOverTimePercentTakenAsCold, [L], C),
        (Stat.LightningDamageOverTimePctTakenAsChaos, [L], X),
        (Stat.ElementalDamageOverTimePctTakenAsChaos, [F, C, L], X),
        (Stat.ChaosDamageOverTimePctTakenAsPhysical, [X], P),
        (Stat.BaseChaosDamageOverTimePctTakenAsPhysical, [X], P),
        (Stat.ChaosDamageOverTimePctTakenAsFire, [X], F),
        (Stat.ChaosDamageOverTimePctTakenAsLightning, [X], L),
        ..HitAndDotShifts,
        ..PurityShifts,
    ];

    internal static readonly uint[] OverTimeShiftStats = OverTimeShifts.Select(s => s.Stat)
        .Append(Stat.FireDamageTakenPctCausesAdditionalPhysicalDamage).Distinct().ToArray();

    const uint Increased = Stat.BaseDamageTakenPlusPct, ElementalIncreased = Stat.ElementalDamageTakenPlusPct,
        MeleeIncreased = Stat.MeleeDamageTakenPlusPct, SpellIncreased = Stat.BaseSpellDamageTakenPlusPct,
        FlatPhysicalFromAttacks = Stat.PhysicalAttackDamageTakenPlus,
        Blocked = Stat.BaseBlockPctDamageTaken, ElementalBlocked = Stat.BlockPctDamageTakenFromElemental;

    // Mind Over Matter's and Glancing Blows' flags have no value: their 40% and 65% are the keystones' own text (3.29 tree,
    // wiki Mind Over Matter and Glancing Blows).
    const uint ManaShield = Stat.KeystoneManaShield, ManaBeforeLife = Stat.BaseDamageRemovedFromManaBeforeLifePct,
        GlancingBlows = Stat.KeystoneGlancingBlows;
    const int ManaShieldPct = 40, GlancingBlowsBlockedPct = 65;

    // "X% chance to Avoid Damage of each Type from Hits" adds to each type's own chance; avoidance caps at 75% (wiki
    // Avoidance).
    const uint AvoidEach = Stat.AvoidDamagePct;
    const int AvoidCap = 75;

    static readonly uint[] TypedIncreasedStats = [.. Enum.GetValues<DamageType>().Select(t => Stat.Of($"{t.ToString().ToLowerInvariant()}_damage_taken_+%"))];
    static readonly uint[] TypedFlatStats = [.. Enum.GetValues<DamageType>().Select(t => Stat.Of($"{t.ToString().ToLowerInvariant()}_damage_taken_+"))];
    static readonly uint[] TypedAvoidStats = [.. Enum.GetValues<DamageType>().Select(t => Stat.Of($"avoid_{t.ToString().ToLowerInvariant()}_damage_%"))];
    static readonly string[] ShiftScaleInputs = ["shift_pct"];

    internal static uint TypedIncreased(DamageType type) => TypedIncreasedStats[(int)type];

    internal static uint TypedFlat(DamageType type) => TypedFlatStats[(int)type];

    static uint TypedAvoid(DamageType type) => TypedAvoidStats[(int)type];

    static uint? TypedManaBeforeLife(DamageType type) => type switch
    {
        DamageType.Physical => Stat.PhysicalDamagePctTakenFromManaBeforeLife,
        DamageType.Lightning => Stat.LightningDamagePctTakenFromManaBeforeLife,
        DamageType.Chaos => Stat.ChaosDamagePctTakenFromManaBeforeLife,
        _ => null,
    };

    public static IEnumerable<uint> StatNames => Shifts.Select(s => s.Stat)
        .Concat(OverTimeShifts.Select(s => s.Stat))
        .Append(Stat.FireDamageTakenPctCausesAdditionalPhysicalDamage)
        .Concat(DamageTypes.ConversionOrder.Select(TypedIncreased))
        .Concat(DamageTypes.ConversionOrder.Select(TypedManaBeforeLife).OfType<uint>())
        .Concat(DamageTypes.ConversionOrder.Select(TypedAvoid))
        .Concat(DamageTypes.ConversionOrder.Select(TypedFlat))
        .Concat([Increased, ElementalIncreased, MeleeIncreased, SpellIncreased, FlatPhysicalFromAttacks, Blocked, ElementalBlocked,
            ManaShield, ManaBeforeLife, GlancingBlows, AvoidEach, ItemChargeDefences.ElementalHitTaken,
            Stat.ElementalDamageTakenPlusPctFinal]);

    internal static double ElementalFinalFactor(Func<uint, int> get) =>
        Math.Max(0, 1 + get(Stat.ElementalDamageTakenPlusPctFinal) / 100d);

    internal static double TypedFinalFactor(DamageType type, Func<uint, int> get) =>
        DamageTypes.IsElemental(type) ? ElementalFinalFactor(get) : 1;

    static readonly string[] AvoidInputs = ["typed_avoid", "avoid_each", "shared", "cap"],
        IncreasedInputs = ["generic_inc", "typed_inc", "elem_inc", "melee_inc", "spell_inc", "proj_inc", "leeching_inc"],
        BlockedInputs = ["base_blocked", "glancing_pct", "elem_blocked"],
        ManaBeforeInputs = ["shared_pct", "typed_pct"],
        FromManaInputs = ["non_chaos_life", "non_chaos_pct", "chaos_life", "chaos_pct", "mana"];

    /// <summary>"X% chance to Avoid Fire Damage from Hits" and the other types', plus "... Damage of each Type": this
    /// type's chance that a hit deals none of it, at most 75% (wiki Avoidance).</summary>
    public static int AvoidPct(DamageType type, Func<uint, int> get) => AvoidPct(type, get, 0);

    static int AvoidPct(DamageType type, Func<uint, int> get, int shared)
    {
        int typedAvoid = get(TypedAvoid(type)), avoidEach = get(AvoidEach);
        int code = (int)Math.Clamp((long)typedAvoid + avoidEach + shared, 0, Math.Max(shared, AvoidCap));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("player_taken_avoid_pct", code, AvoidInputs, [typedAvoid, avoidEach, shared, AvoidCap]), 0, Math.Max(shared, AvoidCap));
    }

    /// <summary>One roll of this type's avoidance; a type without a chance draws nothing.</summary>
    public static bool Avoids(DamageType type, Func<uint, int> get, Random random) =>
        RandomRolls.Chance(AvoidPct(type, get), 100, random);

    /// <summary>"X% chance to Avoid All Damage from Hits" (Elusive): one roll for the whole hit, all its types.</summary>
    public static bool AvoidsAll(int chance, Random random) => RandomRolls.Chance(chance, 100, random);

    /// <summary>"X% chance to Avoid Projectiles" (e.g. Soul of Lunaris, Mistwall): capped at 75% (<see cref="AvoidCap"/>).
    /// Avoiding a projectile prevents the hit completely (no damage, ailments, on-hit, or when-hit effects).</summary>
    public static int AvoidProjectilePct(Func<uint, int> get, bool recentlyDamagedByProjectile = false) =>
        (int)Math.Clamp((long)get(Stat.BaseAvoidProjectilesPctChance)
            + get(Stat.AvoidProjectilesPctChance)
            + (recentlyDamagedByProjectile ? get(Stat.AvoidProjectilesPctChanceIfTakenProjectileDamageRecently) : 0),
            0, AvoidCap);

    /// <summary>Rolls projectile avoidance once; true means the projectile hit is prevented completely.</summary>
    public static bool AvoidsProjectile(Func<uint, int> get, Random random, bool recentlyDamagedByProjectile = false) =>
        RandomRolls.Chance(AvoidProjectilePct(get, recentlyDamagedByProjectile), 100, random);

    /// <summary>The hit without the types it avoids, each rolled once in the packet's order (physical, lightning, cold,
    /// fire, chaos), after the shift (the types taken). Avoiding damage does not stop the hit: when-hit effects still
    /// happen (wiki Avoidance). <paramref name="avoidAllPct"/> adds to each type's chance and shares one threshold roll
    /// across the packet when present. Returns the same packet when nothing is avoided.</summary>
    public static DamagePacket Avoid(DamagePacket hit, Func<uint, int> get, Random random, out DamageType[] avoided,
        int avoidAllPct = 0, bool projectile = false) =>
        Avoid(hit, get, random, out avoided, avoidAllPct, projectile, recentlyDamagedByProjectile: false);

    internal static DamagePacket Avoid(DamagePacket hit, Func<uint, int> get, Random random, out DamageType[] avoided,
        int avoidAllPct, bool projectile, bool recentlyDamagedByProjectile)
    {
        if (projectile && AvoidsProjectile(get, random, recentlyDamagedByProjectile))
        {
            var all = new List<DamageType>();
            foreach (var (type, _) in hit.Components) all.Add(type);
            avoided = [.. all];
            return DamagePacket.Empty;
        }
        var kept = DamagePacket.Empty;
        List<DamageType>? dropped = null;
        int sharedPct = Math.Clamp(avoidAllPct, 0, 100);
        int sharedRoll = sharedPct is > 0 and < 100 ? random.Next(0, 100) : 0;
        foreach (var (type, range) in hit.Components)
            if (sharedPct == 0 ? Avoids(type, get, random) : sharedRoll < AvoidPct(type, get, sharedPct)) (dropped ??= []).Add(type);
            else kept = kept.Add(type, range);
        if (dropped is null)
        {
            avoided = [];
            return hit;
        }
        avoided = [.. dropped];
        return kept;
    }

    /// <summary>The damage dealt that lands: each type keeps the share of it that the shift sends to types not avoided.
    /// Ignite reads the damage dealt, but an avoided part deals nothing, and an ailment needs damage of a type that can
    /// inflict it, so avoided fire cannot ignite. The same packet when nothing is avoided.</summary>
    public static DamagePacket Landed(DamagePacket dealt, Func<uint, int> get, IReadOnlyCollection<DamageType> avoided)
    {
        if (avoided.Count == 0) return dealt;
        return dealt.Select((type, range) =>
        {
            var spread = Shift(DamagePacket.Of(type, 1, 1), get);
            double lands = spread.Components.Where(c => !avoided.Contains(c.Type)).Sum(c => c.Range.Min);
            return range.Scale(lands / spread.MinTotal);
        });
    }

    /// <summary>"X% increased Damage taken", "X% increased Lightning Damage taken", "X% increased Elemental Damage taken"
    /// and, for a melee hit, "X% increased Damage taken from Melee Attacks": one increased value for this type, which adds
    /// to the shock's (PlayerElementalAilments.DamageTakenFactor), as PoB adds them to its takenInc. "X% reduced Damage
    /// taken while Leeching" (Brutal Fervour) joins it while is_leeching, as the client's damage taken sum does
    /// (0x1427d25c0). Spell-only increases need an explicit Spell hit context; secondary hits and damage over time omit it.</summary>
    public static int IncreasedPct(DamageType type, bool melee, Func<uint, int> get) =>
        IncreasedPct(type, melee, get, spell: false);

    public static int IncreasedPct(DamageType type, bool melee, Func<uint, int> get, bool spell) =>
        IncreasedPct(type, melee, get, spell, projectile: false);

    internal static int IncreasedPct(DamageType type, bool melee, Func<uint, int> get, bool spell, bool projectile)
    {
        int genericInc = get(Increased), typedInc = get(TypedIncreased(type));
        long elemInc = DamageTypes.IsElemental(type) ? (long)get(ElementalIncreased) + get(ItemChargeDefences.ElementalHitTaken) : 0;
        int meleeInc = melee ? get(MeleeIncreased) : 0, spellInc = spell ? get(SpellIncreased) : 0,
            projInc = projectile ? get(Stat.ProjectileDamageTakenPlusPct) : 0,
            leechInc = IncomingResourceDefences.IncreasedWhileLeeching(get);
        int code = ActorScale.Saturate((long)genericInc + typedInc + elemInc + meleeInc + spellInc + projInc + leechInc);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("player_taken_increased_pct", code, IncreasedInputs,
                [genericInc, typedInc, elemInc, meleeInc, spellInc, projInc, leechInc]), int.MinValue, int.MaxValue);
    }

    /// <summary>"+X Physical Damage taken from Hits" and the other types' (PoB's takenFlat), plus "... Physical Damage taken
    /// from Attack Hits" for an attack, added to the type's damage after resistance and armour.</summary>
    public static int Flat(DamageType type, bool attack, Func<uint, int> get) =>
        get(TypedFlat(type)) + (type == DamageType.Physical && attack ? get(FlatPhysicalFromAttacks) : 0);

    /// <summary>"You take X% of Damage from Blocked Hits" (Glancing Blows' 65% too, added as PoB adds its BlockEffect) and
    /// "... of Elemental Damage from Blocked Hits": the share of the type's damage a blocked hit still deals, 0 by default
    /// and over 100% allowed (wiki Blocking). A blocked hit still applies no ailments or other on-hit effects.</summary>
    public static int BlockedPct(DamageType type, Func<uint, int> get)
    {
        int baseBlocked = get(Blocked), glancingPct = get(GlancingBlows) != 0 ? GlancingBlowsBlockedPct : 0,
            elemBlocked = DamageTypes.IsElemental(type) ? get(ElementalBlocked) : 0;
        int code = (int)Math.Clamp(Math.Max(0L, (long)baseBlocked + glancingPct + elemBlocked), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("player_taken_blocked_pct", code, BlockedInputs, [baseBlocked, glancingPct, elemBlocked]), 0, int.MaxValue);
    }

    public static int BlockedPct(DamageType type, IReadOnlyDictionary<uint, int> stats)
    {
        int baseBlocked = stats.GetValueOrDefault(Blocked),
            glancingPct = stats.GetValueOrDefault(GlancingBlows) != 0 ? GlancingBlowsBlockedPct : 0,
            elemBlocked = DamageTypes.IsElemental(type) ? stats.GetValueOrDefault(ElementalBlocked) : 0;
        int code = (int)Math.Clamp(Math.Max(0L, (long)baseBlocked + glancingPct + elemBlocked), 0, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("player_taken_blocked_pct", code, BlockedInputs, [baseBlocked, glancingPct, elemBlocked]), 0, int.MaxValue);
    }

    static int SharedManaBeforeLife(Func<uint, int> get) => (get(ManaShield) != 0 ? ManaShieldPct : 0) + get(ManaBeforeLife);

    /// <summary>"X% of Damage is taken from Mana before Life", Mind Over Matter's 40% and the typed forms ("30% of
    /// Lightning Damage is taken from Mana before Life"): the share of this type's Life damage that mana takes first, at
    /// most 100% (wiki Mana before Life; PoB CalcDefence adds the typed share to the shared one).</summary>
    public static int ManaBeforeLifePct(DamageType type, Func<uint, int> get)
    {
        int shared = SharedManaBeforeLife(get), typed = TypedManaBeforeLife(type) is uint t ? get(t) : 0;
        int code = (int)Math.Clamp((long)shared + typed, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("player_taken_mana_before_life_pct", code, ManaBeforeInputs, [shared, typed]), 0, 100);
    }

    /// <summary>The mana a hit takes from what reaches Life (after ward and energy shield), rounded up as PoB does; what
    /// mana cannot pay stays on Life. <paramref name="types"/>: the hit's damage by type, whose proportions weigh the typed
    /// shares of the non-chaos part.</summary>
    public static int FromMana(int nonChaosLife, int chaosLife, DamagePacket types, int mana, Func<uint, int> get)
    {
        var nonChaos = types.Components.Where(c => c.Type != DamageType.Chaos && c.Range.Min > 0).ToList();
        double total = nonChaos.Sum(c => c.Range.Min);
        double nonChaosPct = total > 0 ? nonChaos.Sum(c => c.Range.Min * ManaBeforeLifePct(c.Type, get)) / total
            : Math.Clamp(SharedManaBeforeLife(get), 0, 100);
        int chaosPct = ManaBeforeLifePct(DamageType.Chaos, get);
        double share = (nonChaosLife * nonChaosPct + chaosLife * chaosPct) / 100;
        int code = (int)Math.Clamp(Math.Ceiling(share - 1e-9), 0, Math.Max(0, mana));
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("player_taken_from_mana", code, FromManaInputs,
                [nonChaosLife, nonChaosPct, chaosLife, chaosPct, mana]), 0, Math.Max(0, mana));
    }

    /// <summary>"X% of Physical Damage from Hits taken as Fire Damage" and the other damage shifts (wiki Damage taken as):
    /// before any mitigation, each type moves each destination's percentage of its original amount at once, so damage
    /// shifts only once, in any direction. The source keeps max(100 - total, 0)%, so a total over 100% raises the damage
    /// taken (PoB CalcDefence damageShiftTable). The same packet when no shift applies.</summary>
    public static DamagePacket Shift(DamagePacket hit, Func<uint, int> get) => Shift(hit, get, Shifts);

    public static DamagePacket ShiftOverTime(DamagePacket damage, Func<uint, int> get) => Shift(damage, get, OverTimeShifts);

    // Monster effects are snapshots. Check for relevant stats once per snapshot so ordinary hits
    // don't scan every shift rule or allocate a stat reader.
    sealed record MonsterShifts(bool Hit, bool OverTime);
    static readonly RuleTable<MonsterModEffects, MonsterShifts> MonsterShiftRules = new();

    static MonsterShifts ReadShifts(MonsterModEffects effects)
    {
        bool extra = effects[Stat.FireDamageTakenPctCausesAdditionalPhysicalDamage] > 0;
        return new(extra || Shifts.Any(rule => effects[rule.Stat] != 0),
            extra || OverTimeShifts.Any(rule => effects[rule.Stat] != 0));
    }

    internal static DamagePacket ShiftMonsterHit(MonsterModEffects effects, DamagePacket damage) =>
        effects.Stats.Count != 0 && MonsterShiftRules.GetValue(effects, ReadShifts).Hit
            ? Shift(damage, effects.Stats.GetValueOrDefault) : damage;

    internal static DamagePacket ShiftMonsterDot(MonsterModEffects effects, DamagePacket damage) =>
        effects.Stats.Count != 0 && MonsterShiftRules.GetValue(effects, ReadShifts).OverTime
            ? ShiftOverTime(damage, effects.Stats.GetValueOrDefault) : damage;

    static DamagePacket Shift(DamagePacket damage, Func<uint, int> get, (uint Stat, DamageType[] From, DamageType To)[] shifts)
    {
        int[,]? percent = null;
        foreach (var (stat, from, to) in shifts)
        {
            // The negated stat is stored as -10 and shown as "10% of Fire Damage from Hits taken as Physical Damage".
            int value = Stats.Name(stat).EndsWith("_value_negated") ? -get(stat) : get(stat);
            if (value <= 0) continue;
            percent ??= new int[5, 5]; // [from, to], by DamageType
            foreach (var source in from) percent[(int)source, (int)to] += value;
        }
        // Extra physical damage copies the original fire component without consuming it.
        // Neither this copy nor fire shifted from another type goes through the conversion table again.
        int extra = get(Stat.FireDamageTakenPctCausesAdditionalPhysicalDamage);
        bool copyFire = extra > 0 && damage[F].Max > 0;
        if (percent is null) return copyFire ? damage.Add(P, damage[F].Scale(extra / 100d)) : damage;
        var taken = copyFire ? DamagePacket.Empty.Add(P, damage[F].Scale(extra / 100d)) : DamagePacket.Empty;
        foreach (var (type, range) in damage.Components)
        {
            double moved = 0;
            for (int to = 0; to < 5; to++)
            {
                int shiftPct = percent[(int)type, to];
                if (shiftPct == 0) continue;
                double code = shiftPct / 100.0;
                double factor = !Quantities.HasOverrides ? code
                    : Math.Max(0, Quantities.OfDouble("damage_taken_shift_scale", code, ShiftScaleInputs, [shiftPct]));
                taken = taken.Add((DamageType)to, range.Scale(factor));
                moved += factor == code ? shiftPct : factor * 100;
            }
            taken = taken.Add(type, range.Scale(Math.Max(100 - moved, 0) / 100.0));
        }
        return taken;
    }

    /// <summary>Tainted Pact (<c>chaos_damage_over_time_heals_while_leeching_life</c>): whether incoming Chaos DoT
    /// currently converts to Life healing because the player has an active Life Leech instance.</summary>
    public static bool IsHealingChaosOverTime(Player player, double now, IReadOnlyDictionary<uint, int> playerStats) =>
        playerStats.GetValueOrDefault(Stat.ChaosDamageOverTimeHealsWhileLeechingLife) != 0 && Game.LeechOf(player).Active(now).Life;

    public static bool IsHealingChaosOverTime(Player player, double now, Func<uint, int> get) =>
        get(Stat.ChaosDamageOverTimeHealsWhileLeechingLife) != 0 && Game.LeechOf(player).Active(now).Life;

    /// <summary>Converts incoming whole-point Chaos DoT into Life recovery (clamped to unreserved MaxLife and any active
    /// recovery ceiling) instead of damaging Energy Shield, Mana, or Life while actively Life Leeching.</summary>
    public static bool TryHealChaosOverTime(Player player, int chaosDamage, double now, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (!IsHealingChaosOverTime(player, now, playerStats)) return false;
        if (chaosDamage <= 0 || player.PlayerLife == 0 || player.Immune
            || playerStats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0
            || LifeRecovery.NonLeechBlocked(playerStats.GetValueOrDefault))
            return true;
        double carry = 0;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, chaosDamage, ref carry,
            minimum: 1, ceilingPct: PetrifiedBlood.RecoveryCeilingPct(playerStats.GetValueOrDefault));
        return true;
    }

    /// <summary>Redirects Life damage into Dissolution of the Flesh reservation when active.</summary>
    public static int ApplyDissolutionLifeDamage(Player player, int lifeDamage, double now,
        IReadOnlyDictionary<uint, int> stats, bool leaveOneLife = false) =>
        DissolutionOfTheFlesh.ApplyLifeDamage(player, lifeDamage, now, stats, leaveOneLife);

    public static int ApplyDissolutionLifeDamage(Player player, int lifeDamage, double now,
        Func<uint, int> get, bool leaveOneLife = false) =>
        DissolutionOfTheFlesh.ApplyLifeDamage(player, lifeDamage, now, get, leaveOneLife);
}
