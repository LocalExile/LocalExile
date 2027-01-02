using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Scorch, Brittle and Sap, the non-damaging elemental ailments a hit inflicts only from a source that says so (wiki
// Ailment; ReminderText ReminderTextScorch, ReminderTextBrittle, ReminderTextSapped). They are kept in the framework's
// RuleAilments store under the kinds below, the strongest of each applying whoever inflicted it, and act where their
// stats do: Scorch on the elemental resistances (MonsterHitResistance, every damage source that passes a time), Brittle
// on the critical strike chance of every hit against the target, Sap on the damage the sapped monster's hits deal.
public static partial class Game
{
    static readonly string[] AltEffectInputs = ["damage", "threshold", "cap", "base_value", "modifiers"],
        AltNonHitInputs = ["cap", "without_hit", "modifiers"];
    public enum AlternateKind { Scorch, Brittle, Sap }

    /// <summary>One alternate ailment's rules. <paramref name="Base"/>: its effect at a hit equal to the ailment
    /// threshold, <c>Base × (damage / threshold)^0.4</c> floored (PoB CalcOffence: 50 for Scorch, 10 for Brittle, 100/3
    /// for Sap), up to <paramref name="Cap"/> (ReminderText: up to 30%, +6% and 20%; PoB data.nonDamagingAilment),
    /// discarding hit values below <see cref="Minimum"/> (2% Scorch, 1% Brittle, 2% Sap). <paramref name="WithoutHit"/>:
    /// its effect from a source that is no hit (ReminderTextScorchNonHit: 10%,
    /// ReminderTextBrittleNonHit: +2%, ReminderTextSapNonHit: 6%). Brittle's numbers are in hundredths of a percent (PoB
    /// precision 2), the unit of the stat its buff grants. <paramref name="StatName"/> names it in the stats (Brittle is
    /// frostburn), <paramref name="Can"/> in all_damage_can_X. Its buff is BuffDefinitions <paramref name="BuffRow"/>
    /// on the fixed <paramref name="Instance"/>; <paramref name="Sign"/> turns the magnitude into its GrantedStats value.
    /// <paramref name="OnPlayer"/>: whether the player side models its effect.</summary>
    public sealed record AlternateAilment(AlternateKind Kind, string StatName, string Past, DamageType Element, string Can,
        uint Chance, uint OnCritical, uint OnBlock, double Base, int Cap, int WithoutHit, ushort BuffRow, ushort Instance,
        int Sign, uint? SelfEffect, uint? Threshold, uint? TakenCan, uint? WhenHit, bool OnPlayer)
    {
        public uint Always { get; init; }
        public int Minimum { get; init; }
        public uint VirtualEffect { get; } = Stat.Of($"virtual_{StatName}_effect_+%");
        public uint VirtualDuration { get; } = Stat.Of($"virtual_{StatName}_duration_+%");
        public uint Never { get; } = Stat.Of($"never_{StatName}");
        public uint VirtualNever { get; } = Stat.Of($"virtual_never_{StatName}");
        public uint Immune { get; } = Stat.Of($"immune_to_{StatName}");
        public uint CannotBe { get; } = Stat.Of($"cannot_be_{Past}");
        public uint BaseCannotBe { get; } = Stat.Of($"base_cannot_be_{Past}");
        public uint VirtualCannotBe { get; } = Stat.Of($"virtual_cannot_be_{Past}");
        public uint Avoid { get; } = Stat.Of($"avoid_{StatName}_%");
        public uint BaseAvoid { get; } = Stat.Of($"base_avoid_{StatName}_%");
    }

    public static readonly AlternateAilment[] AlternateAilments =
    [
        // scorched: base_resist_all_elements_% ("+X% to all Elemental Resistances"), negative.
        new(AlternateKind.Scorch, "scorch", "scorched", DamageType.Fire, "scorch", Stat.Of("chance_to_scorch_%"),
            Stat.Of("scorch_on_critical_strike"), Stat.Of("chance_to_inflict_scorch_on_enemy_on_block_%"), 50, 30, 10, 1243,
            Player.FixedBuffInstances, -1, Stat.Of("scorch_ailment_effect_on_self_+%"), null, Stat.Of("all_damage_taken_can_scorch"),
            Stat.Of("chance_to_be_scorched_when_hit_%"), OnPlayer: true) { Always = Stat.VirtualAlwaysInflictScorch, Minimum = 2 },
        // frostburn ("Brittle"): enemy_additional_critical_strike_chance_against_self, divided by 100 in its description.
        new(AlternateKind.Brittle, "frostburn", "frostburned", DamageType.Cold, "inflict_brittle", Stat.Of("chance_to_inflict_frostburn_%"),
            Stat.Of("frostburn_on_critical_strike"), Stat.Of("chance_to_inflict_brittle_on_enemy_on_block_%"), 1000, 600, 200, 1244,
            (ushort)(Player.FixedBuffInstances + 1), 1, null, Stat.Of("brittle_ailment_threshold_+%_final"), null, null, OnPlayer: true)
            { Always = Stat.VirtualAlwaysInflictFrostburn, Minimum = 100 },
        // sapped: sapped_damage_+%_final, negative.
        new(AlternateKind.Sap, "sap", "sapped", DamageType.Lightning, "sap", Stat.Of("chance_to_inflict_sapped_%"),
            Stat.Of("sap_on_critical_strike"), Stat.Of("chance_to_inflict_sap_on_enemy_on_block_%"), 100 / 3.0, 20, 6, 1245,
            (ushort)(Player.FixedBuffInstances + 2), -1, null, Stat.Of("sap_ailment_threshold_+%_final"), Stat.Of("all_damage_taken_can_sap"),
            Stat.Of("chance_to_be_sapped_when_hit_%"), OnPlayer: true) { Always = Stat.VirtualAlwaysInflictSapped, Minimum = 2 },
    ];

    /// <summary>Their base duration (ReminderText: "for 4 seconds"; PoB duration 4).</summary>
    public const double AlternateAilmentSeconds = 4;
    static double AlternateBaseSeconds => !Quantities.HasOverrides ? AlternateAilmentSeconds
        : Math.Max(0, Quantities.Constant("alternate_ailment_duration_seconds", AlternateAilmentSeconds));

    // "Critical Strikes inflict Scorch, Brittle and Sapped" (ReminderTextKeystoneSecretsOfSuffering), with "Cannot Ignite,
    // Chill, Freeze or Shock" (SecretsOfSufferingProhibitions, handed over in GameModule.Load). The cluster jewel's
    // keystone and Replica Malachai's Artifice's socketed gems (the skill's own stat) both carry it.
    public const uint SecretsOfSuffering = Stat.KeystoneSecretsOfSuffering;
    internal static readonly (uint Stat, string Ailment)[] SecretsOfSufferingProhibitions =
        [(SecretsOfSuffering, "ignite"), (SecretsOfSuffering, "chill"), (SecretsOfSuffering, "freeze"), (SecretsOfSuffering, "shock")];
    // Stormblood and its cold sibling: all damage from critical strikes can apply lightning (cold) ailments during the
    // effect, Sap (Brittle) among them; a source still has to inflict it.
    internal static readonly (uint Local, uint Stat)[] AlternateAilmentFlaskFlags =
    [
        (Stat.LocalUniqueFlaskAllDamageFromCriticalStrikesCanSapDuringEffect, Stat.AllDamageFromCriticalStrikesCanSap),
        (Stat.LocalUniqueFlaskAllDamageFromCriticalStrikesCanInflictBrittleDuringEffect,
            Stat.AllDamageFromCriticalStrikesCanInflictBrittle),
    ];
    const uint AnyAlternateChance = Stat.ChanceToInflictScorchBrittleSapPct;

    public static AlternateAilment AlternateAilmentOf(AlternateKind kind) => AlternateAilments[(int)kind];

    /// <summary>The effect a hit's <paramref name="damage"/> of the ailment gives against <paramref name="threshold"/>,
    /// through the effect <paramref name="modifiers"/>, floored and capped; 0 when it gives none.</summary>
    public static int AlternateMagnitude(AlternateAilment a, double damage, double threshold, double modifiers)
    {
        int code = damage <= 0 || threshold <= 0 ? 0
            : (int)Math.Min(a.Cap, Math.Floor(a.Base * Math.Pow(damage / threshold, .4) * Math.Max(0, modifiers)));
        if (code < a.Minimum) code = 0;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("alternate_ailment_effect", code, AltEffectInputs, [damage, threshold, a.Cap, a.Base, modifiers]), 0, int.MaxValue);
    }

    // The attacker's increased effect (the panel's virtual_X_effect_+%: the ailment's own, its element's and "Non-Damaging
    // Ailments") and the target's on itself.
    static double AlternateEffectModifier(AlternateAilment a, Func<uint, int> attacker, Func<uint, int> target) =>
        Math.Max(0, 1 + attacker(a.VirtualEffect) / 100.0)
        * Math.Max(0, 1 + attacker(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal) / 100.0)
        * ChargeEffects.NonDamagingAilmentEffect(attacker)
        * AlternateEffectOnSelf(a, target);

    static double AlternateEffectOnSelf(AlternateAilment a, Func<uint, int> target) =>
        Math.Max(0, 1 + ((long)target(Stat.NonDamagingAilmentEffectPlusPctOnSelf) + (a.SelfEffect is uint self ? target(self) : 0)
            + (a.Element == DamageType.Cold ? target(Stat.ColdAilmentEffectOnSelfPlusPct)
                : a.Element == DamageType.Lightning ? target(Stat.LightningAilmentEffectOnSelfPlusPct) : 0)) / 100.0);

    static double AlternateSelfDuration(Func<uint, int> get)
    {
        int reduction = ActorScale.Saturate((long)get(Stat.SelfElementalStatusDurationMinusPct)
            - get(Stat.BaseAllAilmentDurationOnSelfPlusPct));
        return PlayerElementalAilments.SelfDurationFactor(false, reduction, get);
    }

    static double AlternateSeconds(AlternateAilment a, Func<uint, int> attacker, Func<uint, int> target) =>
        AlternateBaseSeconds * Math.Max(0, 1 + attacker(a.VirtualDuration) / 100.0) * AlternateSelfDuration(target);

    // Elemental Focus's cannot_inflict_status_ailments and the never_X stats.
    static bool CannotInflictAlternate(AlternateAilment a, Func<uint, int> attacker) =>
        attacker(Stat.CannotInflictStatusAilments) != 0 || attacker(a.Never) != 0 || attacker(a.VirtualNever) != 0;

    // The target's immunities to it.
    static bool AlternateImmune(AlternateAilment a, Func<uint, int> target) =>
        target(a.Immune) != 0 || target(a.CannotBe) != 0 || target(a.BaseCannotBe) != 0
        || target(a.VirtualCannotBe) != 0
        || target(Stat.ImmuneToElementalAilments) != 0 || target(Stat.CannotReceiveElementalAilments) != 0
        || a.Kind == AlternateKind.Brittle && (target(Stat.CannotGainBrittle) != 0 || target(Stat.BaseImmuneToColdAilments) != 0);

    // The damage that can inflict it: its own element's, and another type's with all_damage_can_X, the type's
    // X_damage_can_X or, on a critical strike, all_damage_from_critical_strikes_can_X (Stormblood). Runs per hit with a
    // source: the stat ids are built once (AlternateCanNames), and no LINQ.
    static double AlternateInflicting(AlternateAilment a, DamagePacket damage, Func<uint, int> attacker, bool critical)
    {
        var names = AlternateCanNames[(int)a.Kind];
        bool all = attacker(names.All) != 0 || critical && attacker(names.FromCritical) != 0;
        double sum = 0;
        foreach (var c in damage.Components)
            if (c.Type == a.Element || all || attacker(names.PerType[(int)c.Type]) != 0) sum += c.Range.Min;
        return sum;
    }

    static readonly (uint All, uint FromCritical, uint[] PerType)[] AlternateCanNames = AlternateAilments
        .Select(a => (Stat.Of($"all_damage_can_{a.Can}"), Stat.Of($"all_damage_from_critical_strikes_can_{a.Can}"),
            Enum.GetValues<DamageType>().Select(t => Stat.Of($"{t.ToString().ToLowerInvariant()}_damage_can_{a.Can}")).ToArray()))
        .ToArray();

    static double IgniteReplacingScorchDamage(DamagePacket damage, bool critical, bool attack,
        Func<uint, int> attacker, Func<uint, int> target, Random random, int conditionalChance = 0)
    {
        if (attacker(Stat.ApplyScorchInsteadOfIgnite) == 0
            || MonsterElementalAilments.CannotInflict("ignite", attacker)
            || attacker(Stat.NeverDamagingAilments) != 0) return 0;
        if (attacker(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (attacker(Stat.KeystoneAilmentCrit) != 0 && !critical) return 0;
        bool tinctured = attack && attacker(Stat.TinctureApplied) != 0;
        bool all = MonsterElementalAilments.AllDamageCan("ignite", attacker)
            || target(Stat.AllDamageTakenCanIgnite) != 0
            || tinctured && attacker(Stat.AllDamageWithTincturedWeaponsCanIgnite) != 0;
        bool fireCanIgnite = MonsterIgnites.FireIgniteAllowed(attacker);
        bool coldCanIgnite = MonsterIgnites.ColdIgniteAllowed(attacker);
        bool lightningCanIgnite = MonsterIgnites.LightningIgniteAllowed(attacker);
        bool physicalCanIgnite = attacker(Stat.BasePhysicalDamageCanIgnite) != 0;
        bool chaosCanIgnite = attacker(Stat.ChaosDamageCanIgniteChillAndShock) != 0 || attacker(Stat.BaseChaosDamageCanIgnite) != 0;
        double amount = 0;
        foreach (var (type, range) in damage.Components)
        {
            if (type == DamageType.Fire ? fireCanIgnite
                : all || type == DamageType.Cold && coldCanIgnite
                || type == DamageType.Lightning && lightningCanIgnite
                || type == DamageType.Physical && physicalCanIgnite
                || type == DamageType.Chaos && chaosCanIgnite)
                amount += range.Min;
        }
        if (amount <= 0) return 0;
        long chance = (long)attacker(Stat.BaseChanceToIgnitePct) + attacker(Stat.ChanceToFreezeShockIgnitePct)
            + attacker(Stat.ChanceToIgnitePct) + target(Stat.ChanceToBeIgnitedPct)
            + target(Stat.ChanceToBeFrozenShockedIgnitedPct) + conditionalChance
            + (attack ? attacker(Stat.AttackIgniteChancePct) : 0)
            + (tinctured ? attacker(Stat.ChanceToIgnitePctWithTincturedWeapons) : 0);
        bool critInflicts = critical && attacker(Stat.CriticalStrikesDoNotAlwaysIgnite) == 0
            && attacker(Stat.CannotFreezeShockIgniteOnCritical) == 0
            && target(Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments) == 0;
        return critInflicts || attacker(Stat.AlwaysIgnite) != 0 || attacker(Stat.AlwaysCauseElementalStatusAilment) != 0
            || RandomRolls.Chance(ActorScale.Saturate(chance), 100, random)
            ? amount : 0;
    }

    /// <summary>
    /// The Scorch, Brittle and Sap one hit inflicts on <paramref name="target"/>'s store, from the damage it took per
    /// type (<paramref name="damage"/>, as chill and shock read it) against its ailment threshold (Brittle's and Sap's
    /// raised by the target's threshold stat): a critical strike with Secrets of Suffering or the X_on_critical_strike
    /// stat, else the chance (chance_to_scorch_% and the like, plus chance_to_inflict_scorch_brittle_sap_%), with damage
    /// that can inflict it. Each lasts 4 s through the duration modifiers and is kept beside the others of its kind (the
    /// strongest applies), so a weaker one from another player never replaces it. Returns the ones added. A chance
    /// rolls only when there is one, so a hit without a source draws nothing.
    /// </summary>
    public static List<(AlternateAilment A, RuleAilments.Instance Instance)> AlternateAilmentsOnHit(RuleAilments store,
        DamagePacket damage, bool critical, double threshold, double now, Func<uint, int> attacker, Func<uint, int> target,
        Random random, uint source = 0) => AlternateAilmentsOnHit(store, damage, critical, threshold, now, attacker, target, random, attack: false, source: source);

    internal static bool AlternateWhenHitPossible(SpawnedMonster m)
    {
        foreach (var ailment in AlternateAilments)
            if (ailment.WhenHit is uint whenHit && m.Effects[whenHit] > 0) return true;
        return false;
    }

    static List<(AlternateAilment A, RuleAilments.Instance Instance)> AlternateAilmentsOnHit(RuleAilments store,
        DamagePacket damage, bool critical, double threshold, double now, Func<uint, int> attacker, Func<uint, int> target,
        Random random, bool attack, uint source = 0)
    {
        var added = new List<(AlternateAilment, RuleAilments.Instance)>();
        if (threshold <= 0 || attacker(Stat.NeverAnyAilment) != 0) return added;
        if (attacker(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (!critical && attacker(Stat.KeystoneAilmentCrit) != 0) return added;
        bool secrets = critical && attacker(SecretsOfSuffering) != 0
            && target(Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments) == 0;
        int any = attacker(AnyAlternateChance);
        foreach (var a in AlternateAilments)
        {
            // Per hit (Hot paths): a hit without a source of this ailment stops here, before any other stat is read.
            bool sure = secrets || attacker(a.Always) != 0
                || critical && attacker(a.OnCritical) != 0
                    && target(Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments) == 0;
            int chance = ActorScale.Saturate((long)attacker(a.Chance) + any
                + (a.WhenHit is uint whenHit ? target(whenHit) : 0));
            bool scorch = a.Kind == AlternateKind.Scorch;
            bool replacing = scorch && attacker(Stat.ApplyScorchInsteadOfIgnite) != 0;
            if (!sure && chance <= 0 && !replacing) continue;
            double inflicting = 0;
            if (sure || chance > 0)
            {
                double ordinary = a.TakenCan is uint can && target(can) != 0
                    ? damage.MinTotal : AlternateInflicting(a, damage, attacker, critical);
                if (ordinary > 0 && (sure || RandomRolls.Chance(chance, 100, random)))
                    inflicting = ordinary;
            }
            if (replacing)
                inflicting = Math.Max(inflicting, IgniteReplacingScorchDamage(damage, critical, attack, attacker, target, random));
            if (inflicting <= 0 || CannotInflictAlternate(a, attacker) || AlternateImmune(a, target)) continue;
            // A replacement and a regular Scorch on the same hit share one avoidance roll.
            int critAvoid = critical ? Math.Max(0, target(Stat.AvoidAilmentsPctFromCrit)) : 0;
            if (RandomRolls.Chance(ActorScale.Saturate((long)target(a.Avoid) + target(a.BaseAvoid)
                + target(Stat.AvoidAllElementalStatusPct) + critAvoid), 100, random)) continue;
            double asThough = Math.Max(0, 1 + attacker(Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal) / 100.0);
            double scaled = threshold * (a.Threshold is uint stat ? Math.Max(0, 1 + target(stat) / 100.0) : 1);
            int magnitude = AlternateMagnitude(a, inflicting * asThough, scaled, AlternateEffectModifier(a, attacker, target));
            bool extraScorch = scorch && attacker(Stat.CanApplyAdditionalScorch) != 0;
            if (store.Add((int)a.Kind, now, AlternateSeconds(a, attacker, target), magnitude, extraScorch, source) is { } instance)
                added.Add((a, instance));
        }
        return added;
    }

    /// <summary>The Scorch, Brittle and Sap a player's hit inflicts on a monster (<see cref="AlternateAilmentsOnHit"/>),
    /// none during an encounter's grace (SpawnedMonster.EntranceGrace). Under the Monsters lock.</summary>
    public static List<(AlternateAilment A, RuleAilments.Instance Instance)> AlternateAilmentsOnHitLocked(SpawnedMonster m,
        DamagePacket damage, bool critical, double now, Func<uint, int> attacker, Random random, uint source = 0) =>
        AlternateAilmentsOnHitLocked(m, damage, critical, now, attacker, random, attack: false, source: source);

    static List<(AlternateAilment A, RuleAilments.Instance Instance)> AlternateAilmentsOnHitLocked(SpawnedMonster m,
        DamagePacket damage, bool critical, double now, Func<uint, int> attacker, Random random, bool attack, uint source = 0,
        Func<uint, int>? targetLookup = null)
    {
        if (m.EntranceGrace || m.NonTargetable) return [];
        var target = targetLookup;
        if (target is null) target = name => m.Effects[name];
        return AlternateAilmentsOnHit(m.RuleAilments, damage, critical, AilmentThresholdOf(m), now,
            attacker, target, random, attack, source);
    }

    /// <summary>A Scorch, Brittle or Sap from a source that is no hit ("Scorch Enemies when you Block their Damage"):
    /// the ailment's set effect (10%, +2%, 6%) through the effect modifiers, up to its cap, for 4 s.</summary>
    public static RuleAilments.Instance? AlternateAilmentWithoutHit(RuleAilments store, AlternateKind kind, double now,
        Func<uint, int> attacker, Func<uint, int> target, uint source = 0)
    {
        var a = AlternateAilmentOf(kind);
        if (attacker(Stat.NeverAnyAilment) != 0 || CannotInflictAlternate(a, attacker) || AlternateImmune(a, target)) return null;
        int magnitude = (int)Math.Min(a.Cap, Math.Floor(a.WithoutHit * AlternateEffectModifier(a, attacker, target)));
        return store.Add((int)kind, now, AlternateSeconds(a, attacker, target), magnitude,
            kind == AlternateKind.Scorch && attacker(Stat.CanApplyAdditionalScorch) != 0, source);
    }

    /// <summary>The player's "X% chance to Scorch Enemies when you Block their Damage" (and Brittle's, Sap's) on the
    /// monster whose hit was blocked, each on its own roll of Random.Shared. Under the Monsters lock.</summary>
    static void AlternateAilmentsOnBlockLocked(Player player, SpawnedMonster m, Func<uint, int> stats, double now)
    {
        foreach (var a in AlternateAilments)
            if (RandomRolls.Chance(stats(a.OnBlock), 100, Random.Shared) && !m.EntranceGrace
                && AlternateAilmentWithoutHit(m.RuleAilments, a.Kind, now, stats, name => m.Effects[name], player.Id) is not null)
                GainHeraldHivePressureLocked(player);
    }

    /// <summary>Scorch: the monster's fire, cold and lightning resistances lowered by its strongest scorch (a negative
    /// number; 0 without a time).</summary>
    public static int ScorchedResistance(SpawnedMonster m, DamageType type, double now) =>
        DamageTypes.IsElemental(type) ? -(int)m.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) : 0;

    /// <summary>Brittle: the critical strike chance (hundredths of a percent) every hit against the monster has in addition.</summary>
    public static int BrittleCriticalChance(SpawnedMonster m, double now) => (int)m.RuleAilments.Magnitude((int)AlternateKind.Brittle, now);

    /// <summary>Sap: the share of their damage the monster's hits still deal (ReminderTextSapped "deal up to 20% less
    /// Damage"; PoB Damage MORE).</summary>
    public static double SappedDamageFactor(SpawnedMonster m, double now) =>
        Math.Max(0, 1 - m.RuleAilments.Magnitude((int)AlternateKind.Sap, now) / 100.0);

    /// <summary>The buff of an alternate ailment (0x1c1), with its magnitude as its one GrantedStats value. The scorched,
    /// frostburn and sapped rows have the chilled and shocked rows' shape (IsRecovery, one value, the +0xff bool so
    /// +0x82 is read and sent 0); no duration, as the server ends it with 0x1c2.</summary>
    public static byte[] AlternateAilmentBuff(uint id, AlternateAilment a, int magnitude, uint source = 0) =>
        InstanceEntities.AddBuff(id, a.Instance, a.BuffRow, source, u82: 0, values: [unchecked((uint)(a.Sign * magnitude))]);

    /// <summary>A magnitude as the logs print it.</summary>
    public static string AlternateMagnitudeText(AlternateAilment a, int magnitude) =>
        a.Kind == AlternateKind.Brittle ? $"+{magnitude / 100.0:0.##}% critical strike chance" : $"{magnitude}%";

    /// <summary>The 0x1c2 and 0x1c1 that show what changed in a store at <paramref name="now"/> on object
    /// <paramref name="id"/> (a monster's, or the player's own).</summary>
    public static List<(byte[] Packet, string Log)> AlternateAilmentBuffs(uint id, string who, RuleAilments store, double now)
    {
        var packets = new List<(byte[], string)>();
        foreach (var (kind, was, magnitude) in store.Present(now))
        {
            if (kind < 0 || kind >= AlternateAilments.Length) continue;
            var a = AlternateAilments[kind];
            if (was > 0) packets.Add((InstanceEntities.RemoveBuff(id, a.Instance), $"0x01c2 {who} {a.Kind} ends"));
            if (magnitude > 0) packets.Add((AlternateAilmentBuff(id, a, magnitude), $"0x01c1 {who} {a.Kind} {AlternateMagnitudeText(a, magnitude)}"));
        }
        return packets;
    }

    // ---- On the player ----

    /// <summary>
    /// A monster hit that landed on the player inflicts an alternate ailment only from a source: the attack's skill's chance
    /// (<see cref="PlayerElementalAilments.HitSettings.SourceStats"/>), the monster's own (a Simulacrum wave's "Monsters
    /// have X% chance to inflict Scorch") or the player's "X% chance to be Scorched when Hit" (an altar's downside, with
    /// "All Damage taken from Hits can Scorch you": every type counts). The effect reads the damage taken of the
    /// ailment's element against the player's maximum life, through the player's effect on self; 4 s through the
    /// player's elemental ailment duration on self; avoided by avoid_X_% and Avoid Elemental Ailments
    /// (ReminderTextElementalAilments lists them). Under the Monsters lock.
    /// </summary>
    public static void AlternateAilmentsOnPlayerLocked(Player player, SpawnedMonster m, DamagePacket taken, bool blocked,
        double now, IReadOnlyDictionary<uint, int> stats, PlayerElementalAilments.HitSettings settings, bool critical = false) =>
        AlternateAilmentsOnPlayerLocked(player, m, taken, blocked, now, stats, settings, critical, attack: false,
            IncomingAlternateEffects(player, m, settings, now));

    // Snapshot the conditions before the regular ailments of this hit land.
    static (int Cold, int Lightning) IncomingAlternateEffects(Player player, SpawnedMonster m,
        PlayerElementalAilments.HitSettings settings, double now)
    {
        int Source(uint key) => ActorScale.Saturate((long)m.Effects[key] + (settings.SourceStats?.Invoke(key) ?? 0));
        int cold = Source(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies);
        int lightning = Source(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies);
        return (cold != 0 && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, now) > 0 ? cold : 0,
            lightning != 0 && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, now) > 0 ? lightning : 0);
    }

    static void AlternateAilmentsOnPlayerLocked(Player player, SpawnedMonster m, DamagePacket taken, bool blocked,
        double now, IReadOnlyDictionary<uint, int> stats, PlayerElementalAilments.HitSettings settings, bool critical, bool attack,
        (int Cold, int Lightning) conditional)
    {
        if (blocked || player.Immune || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InGracePeriod(player)
            || player.Pools.LifeBasedHitThreshold == 0) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        var effects = m.Effects;
        int Source(uint key) => ActorScale.Saturate((long)effects[key] + (settings.SourceStats?.Invoke(key) ?? 0));
        if (Source(Stat.CannotInflictStatusAilments) != 0 || Source(Stat.NeverAnyAilment) != 0) return;
        if (Source(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (!critical && Source(Stat.KeystoneAilmentCrit) != 0) return;
        int critAvoid = critical ? Math.Max(0, Get(Stat.AvoidAilmentsPctFromCrit)) : 0;
        bool onCrit = critical && Get(Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments) == 0
            && Source(Stat.CriticalStrikesDoNotAlwaysApplyNonDamagingAilments) == 0;
        bool secrets = onCrit && Source(SecretsOfSuffering) != 0;
        int any = Source(AnyAlternateChance);
        Func<uint, int>? raw = null;
        foreach (var a in AlternateAilments)
        {
            if (!a.OnPlayer) continue;
            bool sure = secrets || Source(a.Always) != 0 || onCrit && Source(a.OnCritical) != 0;
            int chance = ActorScale.Saturate((long)Source(a.Chance) + any + (a.WhenHit is uint whenHit ? Get(whenHit) : 0));
            bool replacing = a.Kind == AlternateKind.Scorch && !settings.NeverIgnite
                && Source(Stat.ApplyScorchInsteadOfIgnite) != 0;
            if ((!sure && chance <= 0 && !replacing) || Source(a.Never) != 0 || Source(a.VirtualNever) != 0) continue;
            raw ??= Source;
            double damage = 0;
            if (sure || chance > 0)
            {
                double ordinary = a.TakenCan is uint can && Get(can) != 0
                    ? taken.MinTotal : AlternateInflicting(a, taken, raw, critical);
                if (ordinary > 0 && (sure || RandomRolls.Chance(chance, 100, player.IncomingHitRandom)))
                    damage = ordinary;
            }
            if (replacing)
            {
                int againstCursed = Source(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies);
                if (againstCursed != 0 && !PlayerIsCursed(player, stats, now, Get(Stat.CursedByVulnerability) != 0))
                    againstCursed = 0;
                damage = Math.Max(damage, IgniteReplacingScorchDamage(taken, critical, attack, raw, Get, player.IncomingHitRandom, againstCursed));
            }
            if (damage <= 0) continue;
            double asThough = Math.Max(0, 1 + Source(Stat.NonDamagingAilmentsAsThoughDamagePlusPctFinal) / 100d);
            double threshold = player.Pools.LifeBasedHitThreshold
                * (a.Threshold is uint stat ? Math.Max(0, 1 + Get(stat) / 100d) : 1);
            long bonus = critical ? Source(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) : 0;
            bonus += a.Kind == AlternateKind.Brittle ? conditional.Cold : a.Kind == AlternateKind.Sap ? conditional.Lightning : 0;
            int Effect(uint key) => ActorScale.Saturate(PanelStats.Of(key, raw) + (key == a.VirtualEffect ? bonus : 0L));
            double effect = AlternateEffectModifier(a, Effect, Get)
                * Math.Max(0, 1 + Source(Stat.ActiveSkillNonDamagingAilmentEffectPlusPctFinal) / 100d);
            int magnitude = AlternateMagnitude(a, damage * asThough, threshold, effect);
            double duration = Math.Max(0, 1 + PanelStats.Of(a.VirtualDuration, raw) / 100d)
                * Math.Max(0, 1 + Source(Stat.ActiveSkillAilmentDurationPlusPctFinal) / 100d);
            bool extraScorch = a.Kind == AlternateKind.Scorch && Source(Stat.CanApplyAdditionalScorch) != 0;
            AlternateOnPlayerLocked(player, a, magnitude, now, Get, player.IncomingHitRandom, critAvoid, duration, extraScorch, m.ObjectId);
        }
    }

    // An alternate ailment on the player: its immunity, then the avoidance roll, then its duration on self.
    static void AlternateOnPlayerLocked(Player player, AlternateAilment a, double magnitude, double now, Func<uint, int> get,
        Random random, int critAvoid = 0, double durationFactor = 1, bool extraScorch = false, uint source = 0,
        double? reflectedSeconds = null)
    {
        if (!a.OnPlayer || magnitude <= 0 || AlternateImmune(a, get)
            || !MasteryMechanics.AllowsPlayerNonDamagingAilment(player, get, now)
            || RandomRolls.Chance(ActorScale.Saturate((long)get(a.Avoid) + get(a.BaseAvoid)
                + get(Stat.AvoidAllElementalStatusPct) + critAvoid), 100, random))
            return;
        double seconds = reflectedSeconds ?? AlternateBaseSeconds * durationFactor * LetheShadeAilmentDuration(get) * AlternateSelfDuration(get);
        if (player.RuleAilments.Add((int)a.Kind, now, seconds, magnitude, extraScorch, source) is not null)
            MarkPlayerAlternateAilmentStats(player, a.Kind);
    }

    static void MarkPlayerAlternateAilmentStats(Player player, AlternateKind kind)
    {
        if (kind == AlternateKind.Sap || player.StatSourcesCache?.Sources.GetValueOrDefault(Stat.LifeRegenerationPerMinutePctPerAilmentAffectingYou) is int regeneration and not 0)
            MarkPlayerStats(player, PlayerStatStep.Sources);
        if (kind == AlternateKind.Scorch)
        {
            MarkPlayerStats(player, PlayerStatStep.OvercapCrit);
            MarkPlayerStats(player, PlayerStatStep.ClassAttributes);   // the published resistances include Scorch
        }
    }

    /// <summary>Mirrored: the alternate ailments a hit added act on the player as well, the effect they landed with
    /// through the player's effect on self, up to the cap. Under the Monsters lock.</summary>
    static void ReflectAlternateAilmentsLocked(Player player, List<(AlternateAilment A, RuleAilments.Instance Instance)> added,
        double now, Func<uint, int> playerStats, Random random, bool individualOnly = false)
    {
        if (player.PlayerLife == 0) return;
        foreach (var (a, instance) in added)
        {
            if (individualOnly && playerStats(a.Kind switch
                {
                    AlternateKind.Scorch => Stat.ScorchReflectedToSelf,
                    AlternateKind.Brittle => Stat.FrostburnReflectedToSelf,
                    _ => Stat.SapReflectedToSelf,
                }) == 0) continue;
            double mods = AlternateEffectOnSelf(a, playerStats);
            double mag = Math.Min(a.Cap, Math.Floor(instance.Magnitude * mods));
            if (Quantities.HasOverrides)
                mag = Math.Clamp(Quantities.OfDouble("alternate_ailment_non_hit_effect", mag, AltNonHitInputs, [a.Cap, instance.Magnitude, mods]), 0, a.Cap);
            AlternateOnPlayerLocked(player, a, mag, now, playerStats, random, reflectedSeconds: instance.Until - instance.From);
        }
    }

    static void AddPlayerSapStats(Player player, Dictionary<uint, int> sources)
    {
        const int kind = (int)AlternateKind.Sap;
        double now = AreaTime(player);
        int magnitude = (int)player.RuleAilments.Magnitude(kind, now);
        if (magnitude <= 0) return;
        sources[Stat.SappedDamagePlusPctFinal] = -magnitude;
        if (player.RuleAilments.NextExpiry(kind, now) is double next)
            StatsChangeAt(next, () => AreaTime(player));
    }

    static void RemovePlayerAlternateElementalAilments(Player player, double now)
    {
        foreach (var ailment in AlternateAilments)
            if (player.RuleAilments.RemoveActive((int)ailment.Kind, now))
                MarkPlayerAlternateAilmentStats(player, ailment.Kind);
    }

    /// <summary>Scorch on the player: its fire, cold and lightning resistances lowered by its strongest scorch.</summary>
    public static int PlayerScorchedResistance(Player player, DamageType type) =>
        DamageTypes.IsElemental(type) ? -(int)player.RuleAilments.Magnitude((int)AlternateKind.Scorch, AreaTime(player)) : 0;

    /// <summary>Brittle on the player: the critical strike chance (hundredths) monster hits against it have in addition.</summary>
    public static int PlayerBrittleCriticalChance(Player player, double now) =>
        (int)player.RuleAilments.Magnitude((int)AlternateKind.Brittle, now);
}
