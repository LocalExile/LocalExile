using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;


/// <summary>
/// Whether a stat's condition holds for a character right now (issue #504). Stats.dat carries the condition in the id
/// itself — <c>attack_speed_while_dual_wielding_+%</c>, <c>chance_to_evade_attacks_%_while_affected_by_grace</c> — and the
/// server previously ignored the suffix, so every such stat counted unconditionally.
/// <para>
/// This is the single place that decides. A caller builds a <see cref="Subject"/> from what it knows about the character
/// and passes it to the stat sum; <see cref="Of"/> then answers per stat id. When no subject is given every condition is
/// <see cref="State.NotModelled"/> and no stat changes, so a caller that cannot supply one keeps its old behaviour.
/// </para>
/// <para>
/// The scope is the conditions the server can already answer from state it keeps: the character's weapons and shield and
/// the auras it runs. A condition whose subject the server does not model yet (a shrine or
/// a league buff) is reported as <see cref="State.NotModelled"/> rather than as false, so those stats keep their previous
/// behaviour and can be listed instead of silently changing.
/// </para>
/// </summary>
public static class StatConditions
{
    public const string UsingPride = "using_pride";

    /// <summary>The subject flag a "while a Pinnacle Boss is in your Presence" mod is gated on: published by
    /// <see cref="Game.ItemConditionFlags"/> from <c>Game.CelestialBossInPresenceLocked</c> (the tree's existing
    /// <c>PresenceRadius</c> of 80; the predicate is the client's <c>PinnacleAtlasBoss</c> marker mod on the
    /// monster's variety). Absent from a subject, the mod counts as before; present and false, its effect stats
    /// do not count.</summary>
    public const string CelestialBossInPresence = "_while_celestial_boss_in_presence";

    /// <summary>The subject flag a "while a Unique Enemy is in your Presence" mod is gated on: published by
    /// <see cref="Game.ItemConditionFlags"/> from <c>Game.UniqueInPresenceForStatSnapshot</c>.</summary>
    public const string UniqueEnemyInPresence = "_while_unique_enemy_in_presence";


    /// <summary>What the server can say about a stat's condition.</summary>
    public enum State
    {
        /// <summary>The id carries no condition: always counted, as before.</summary>
        None,

        /// <summary>The condition holds for this character now.</summary>
        Holds,

        /// <summary>The condition does not hold for this character now.</summary>
        Fails,

        /// <summary>The condition's subject is not modelled yet: counted unconditionally, as before, and reported.</summary>
        NotModelled,
    }

    /// <summary>Whether a state means the stat's value counts (existing callers and tests rely on
    /// <see cref="State.NotModelled"/> counting when no live subject or dedicated consumer decides the condition).</summary>
    public static bool Counts(State state) => state is State.None or State.Holds or State.NotModelled;

    /// <summary>The weapon/shield condition of <see cref="Of"/>, as a suffix in the stat id.</summary>
    static readonly string[] WeaponSuffixes =
    [
        DualWield, WieldingShield, UsingShield, HoldingAShield, HoldingShield,
        TwoHanded + "_weapon", UsingTwoHanded + "_weapon", OneHanded + "_weapon", UsingOneHanded + "_weapon",
        TwoHanded, UsingTwoHanded, OneHanded, UsingOneHanded,
    ];

    /// <summary>
    /// The conditional ids that already have a consumer of their own, gating on the same state
    /// (<c>Progression</c>, <c>AccuracyRating</c>, <c>AttackBaseCriticalStrike</c>, <c>ChargeGains</c>,
    /// <c>ChargeEffects</c>). Folding one of these onto its plain name as well would count the same mod twice, so they
    /// are left as they are.
    /// <para>
    /// The <c>_per_&lt;type&gt;_charge</c> coefficients are listed by <see cref="NamesACharge"/> instead of by id:
    /// <c>ChargeEffects.PerCharge</c> names 75 of them and expands them against the charge counts already.
    /// </para>
    /// </summary>
    static readonly HashSet<string> DedicatedConsumers = new(StringComparer.Ordinal)
    {
        "accuracy_rating_while_dual_wielding_+%",
        "add_frenzy_charge_on_kill_%_chance_while_dual_wielding",
        "attack_speed_while_dual_wielding_+%",
        "off_hand_attack_speed_+%_while_dual_wielding",
        "consecrated_ground_enemy_damage_taken_+%_while_affected_by_zealotry",
        // Evil Eye's condition is on the recipient of a curse; the caster need not be cursed.
        "enemies_damage_taken_+%_while_cursed",
        "gain_arcane_surge_for_4_seconds_when_you_create_consecrated_ground_while_affected_by_zealotry",
        "block_while_dual_wielding_%",
        "block_while_dual_wielding_claws_%",
        "critical_strike_chance_while_dual_wielding_+%",
        "critical_strike_chance_while_wielding_shield_+%",
        "critical_strike_multiplier_while_dual_wielding_+",
        "global_critical_strike_chance_+%_while_holding_staff",
        "global_critical_strike_multiplier_+_while_holding_staff",
        "global_critical_strike_chance_+%_while_holding_bow",
        "global_critical_strike_multiplier_+_while_holding_bow",
        "area_of_effect_+%_while_wielding_bow",
        "additive_spell_damage_modifiers_apply_to_attack_damage_at_%_value_while_wielding_wand",
        "spell_block_while_dual_wielding_%",
        FullShieldSuppression,
        // Monster hits check the recent stun before deciding whether the hit can critically strike.
        "cannot_be_crit_if_you_have_been_stunned_recently",
        // PanelStats.WhileMoving consumes these live from player.Walk.Moving(now).
        "life_regeneration_per_minute_while_moving",
        "life_regeneration_rate_per_minute_%_while_moving",
        "life_regeneration_rate_per_minute_%_while_stationary",
        "mana_regeneration_rate_+%_while_moving",
        "mana_regeneration_rate_+%_while_stationary",
        // Heraldry exposure auras are consumed directly by EnemyDebuffs.Rules.
        "nearby_enemies_have_fire_exposure_while_you_are_affected_by_herald_of_ash",
        "nearby_enemies_have_cold_exposure_while_you_are_affected_by_herald_of_ice",
        "nearby_enemies_have_lightning_exposure_while_you_are_affected_by_herald_of_thunder",
        // The "_while_holding_shield" spelling (the shield/jewel mods) has its own consumers too: the two block stats in
        // Progression's shield block, the shield attack speed in its attack-speed block, and the endurance charge on
        // kill in ChargeGains. Left on their own id so those readers still find them and do not double count.
        "attack_speed_+%_while_holding_shield",
        "block_chance_%_while_holding_shield",
        "block_spells_chance_%_while_holding_shield",
        "endurance_charge_on_kill_percent_chance_while_holding_shield",
        // Doppelgänger Guise consumes these exact conditional finals in its own Unhinge owner.
        "critical_strike_chance_+%_final_while_unhinged",
        "physical_and_chaos_damage_taken_+%_final_while_not_unhinged",
        "enemies_explode_on_kill_while_unhinged",
        // Her Embrace integrates its own qualified source's Fire degeneration over the accepted buff interval.
        "%_maximum_es_and_life_taken_as_fire_damage_per_minute_per_level_while_in_her_embrace",
        // Per-Rage item coefficients are multiplied by the authoritative effective Rage in RageStats, not folded.
        "bleed_dot_multiplier_+_per_rage_if_equipped_axe",
        "you_count_as_low_life_while_affected_by_vulnerability",
        "you_count_as_full_life_while_affected_by_vulnerability",
        "lose_power_charge_each_second_if_not_detonated_mines_recently",
        // Evaluated per ailment type at infliction time against that ailment's own recent-application timestamp.
        "base_all_ailment_duration_+%_if_you_have_not_applied_that_ailment_recently",
        // These permanent Onslaught sources share the source-owned charge/state buff before final pool expansion.
        "gain_onslaught_while_on_low_life", "gain_onslaught_while_not_on_low_mana",
        "gain_onslaught_while_you_have_fortify",
        // TotemSummonedLocked reads this directly on pre-summon playerStats to grant Onslaught on summon.
        "has_onslaught_if_totem_summoned_recently",
        // The source-owned phasing producer gates these before publishing the pathing flag.
        "gain_phasing_while_you_have_low_life", "gain_phasing_if_enemy_killed_recently",
        "phasing_if_blocked_recently", "gain_phasing_while_you_have_onslaught",
        "gain_phasing_while_at_maximum_frenzy_charges", "gain_phasing_while_affected_by_haste",
        "gain_phasing_if_suppressed_spell_recently",
        // Progression counts physical slots after qualification, excluding additional stat sources.
        "damage_+%_per_equipped_magic_item",
        // Companion per-unique scaling is evaluated against the companion's own equipped uniques, never the player's.
        "permanenet_mercenary_damage_+%_final_and_minion_damage_+%_final_per_equipped_unique",
        "damage_+%_final_per_equipped_unique",
        "minion_damage_+%_final_per_equipped_unique",
        "maximum_life_+%_while_no_gems_in_gloves",
        "elemental_resistance_%_while_no_gems_in_helmet",
        "%_chance_to_gain_endurance_charge_each_second_while_channelling",
        "wither_area_of_effect_+%_every_second_while_channelling_up_to_+200%",
        "damage_+1%_per_X_strength_when_in_main_hand",
        "physical_damage_reduction_rating_+1%_per_X_strength_when_in_off_hand",
        // Focus-gated stats with custom or irregular effects evaluated directly by Focus/Fortification/Ailment logic.
        "immune_to_status_ailments_while_focused",
        "evasion_rating_%_as_life_regeneration_per_minute_during_focus",
        "max_fortification_while_focused_+1_per_5",
        "enemy_life_leech_from_any_damage_permyriad_while_focused",
        "enemy_mana_leech_from_any_damage_permyriad_while_focused",
        // Foulborn elemental luck: HitRollModifiers reads these ids; the lightning one's plain name is a stat of this
        // build, and folding onto it would leave the roll with nothing.
        "extra_damage_rolls_with_fire_damage_if_have_blocked_attack_recently",
        "extra_damage_rolls_with_cold_damage_if_have_suppressed_spell_damage_recently",
        "extra_damage_rolls_with_lightning_damage_if_have_blocked_spell_recently",
    };

    const string FullShieldSuppression = "spell_damage_%_suppressed_while_on_full_energy_shield";
    const string StaffCastSpeed = "cast_speed_+%_while_holding_staff";
    public const string DuringAnyFlaskEffect = "_during_any_flask_effect";

    static readonly string[] StateSuffixes =
    [
        "_while_on_full_energy_shield", "_while_es_full", "_on_full_energy_shield", "_while_no_energy_shield",
        "_when_currently_has_no_energy_shield", "_while_dead",
        "_while_on_full_life", "_while_on_low_life",
        "_while_not_low_life", "_while_not_on_low_life",
        "_while_on_full_mana", "_while_on_low_mana", "_while_not_low_mana", "_while_not_on_low_mana",
        "_while_no_life_is_reserved", "_while_no_mana_reserved",
        "_while_moving", "_while_stationary", "_while_not_moving", "_while_phasing", "_while_you_have_phasing", "_while_affected_by_elusive", "_while_elusive", "_while_you_have_elusive",
        "_while_not_ignited_frozen_shocked", "_while_ignited", "_while_chilled", "_while_frozen", "_while_shocked", "_while_fortified", "_while_you_have_fortify",
        "_while_blinded", "_while_you_are_ignited", "_while_chilled_or_frozen",
        "_while_do_not_have_iron_reflexes", "_while_two_highest_attributes_equal",
        "_while_unarmed", "_while_wielding_staff", "_while_holding_staff", "_while_wielding_sword",
        "_while_wielding_bow", "_while_holding_bow", "_while_wielding_wand", "_while_wielding_mace_sceptre_staff",
        "_while_life_leeching", "_while_mana_leeching", "_while_energy_shield_leeching", "_while_es_leeching",
        "_while_leeching_energy_shield", "_while_leeching",
        "_while_at_maximum_endurance_charges", "_while_at_maximum_frenzy_charges", "_while_at_maximum_power_charges",
        "_while_at_max_endurance_charges", "_while_at_max_frenzy_charges", "_while_at_max_power_charges",
        "_while_at_minimum_endurance_charges", "_while_at_minimum_frenzy_charges", "_while_at_minimum_power_charges",
        "_while_using_flask", "_during_flask_effect", DuringAnyFlaskEffect, "_if_affected_by_no_flasks",
        "_while_affected_by_a_mana_flask", "_while_affected_by_a_life_flask", "_while_under_effect_of_life_or_mana_flask",
        "_while_bleeding", "_while_poisoned", "_while_burning", "_while_you_are_burning", "_while_on_consecrated_ground",
        "_while_no_gems_in_body_armour", "_while_no_gems_in_boots", "_while_no_gems_in_gloves", "_while_no_gems_in_helmet",
        "_if_rare_or_unique_enemy_nearby",
        "_on_consecrated_ground",
        "_while_cursed", "_while_not_cursed",
        .. new[] { "frenzy", "power", "endurance" }.SelectMany(type => new[]
        {
            $"_while_no_{type}_charges", $"_while_you_have_no_{type}_charges", $"_while_have_any_{type}_charges",
        }),
        "_while_onslaught_is_active", "_while_have_onslaught", "_during_onslaught", "_while_channelling", "_while_not_channelling",
        "_while_you_have_active_physical_aegis", "_while_you_have_depleted_physical_aegis",
        "_while_unhinged", "_while_not_unhinged",
        "_while_you_have_avatar_of_fire", "_while_you_do_not_have_avatar_of_fire",
        "_if_you_have_beast_minion",
        "_if_golem_summoned_in_past_8_seconds", "_if_havent_summoned_totem_in_past_2_seconds",
        "_while_in_blood_stance", "_in_blood_stance", "_while_in_sand_stance", "_in_sand_stance",
        "_if_changed_stance_recently", "_while_changed_stance_recently",
        "_if_you_have_cat_aspect", "_while_you_have_cat_aspect", "_while_have_cat_aspect",
        "_if_you_have_cats_stealth", "_while_you_have_cats_stealth", "_while_have_cats_stealth",
        "_while_you_have_cat_stealth",
        "_if_you_have_cats_agility", "_while_you_have_cats_agility", "_while_have_cats_agility",
        // The item mods spell the same life/mana states with "when" rather than "while" (Lioneye's Paws, Daresso's
        // Salute, Infernal Mantle); ConditionalItemPools publishes both keys for the same state.
        "_when_on_full_life", "_when_on_low_life", "_when_not_on_low_life", "_when_on_full_mana", "_when_on_low_mana",
        "_while_you_have_energy_shield", "_while_you_have_arcane_surge", "_while_at_max_rage",
        "_while_tincture_active", "_while_unencumbered", "_while_wielding_two_different_weapon_types",
        "_while_focused", "_during_focus",
    ];

    const string MagicRingCondition = "_if_magic_ring_equipped";
    const string MagicItemCondition = "_if_wearing_a_magic_item";
    const string NormalItemCondition = "_if_wearing_a_normal_item";
    const string EquippedAxeCondition = "_if_equipped_axe";
    const string WhenInMainHand = "_when_in_main_hand";
    const string WhenInOffHand = "_when_in_off_hand";
    const string WhileInMainHand = "_while_in_main_hand";
    const string WhileInOffHand = "_while_in_off_hand";
    static readonly string[] SlotConditionSuffixes =
    [
        "_while_off_hand_is_empty", "_while_off_hand_empty", MagicRingCondition, MagicItemCondition, NormalItemCondition,
        WhenInMainHand, WhenInOffHand, WhileInMainHand, WhileInOffHand,
    ];

    static readonly string[] TrailingUnits = ["_permyriad", "_%_chance", "_+%", "_-%", "_%", "_+"];

    static bool EndsWithCondition(string id, string condition) => id.EndsWith(condition, StringComparison.Ordinal)
        || TrailingUnits.Any(unit => id.EndsWith(condition + unit, StringComparison.Ordinal));

    static bool IsRecipientRule(string statId) =>
        // Damage, resource and ailment rules consume these stats at the point where they apply.
        statId is "energy_shield_leech_does_not_stop_on_full_energy_shield"
            or "energy_shield_leech_from_attacks_does_not_stop_on_full_energy_shield"
            or "minion_chance_to_deal_double_damage_while_on_full_life_%"
            or "minion_no_extra_bleed_damage_while_moving"
            or "extra_damage_taken_from_crit_while_no_power_charges_+%"
            or "no_extra_bleed_damage_while_moving";

    static string? StateSuffix(string statId) => statId switch
    {
        "damage_+%_on_consecrated_ground" => "_on_consecrated_ground",
        _ => IsRecipientRule(statId) ? null : StateSuffixes.FirstOrDefault(s => EndsWithCondition(statId, s)),
    };

    /// <summary>The plain stat a conditional id names: <c>spell_damage_+%_while_dual_wielding</c> →
    /// <c>spell_damage_+%</c>, and <c>damage_+%_if_you_have_frozen_enemy_recently</c> → <c>damage_+%</c>. Null when the
    /// id carries no condition this build can move.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> PlainNames = new(StringComparer.Ordinal);

    static readonly Func<Subject, State> AlwaysNone = static _ => State.None;
    const int FastStatIdLimit = 24576;
    sealed record PlainSlot(string Name, string? Plain);
    sealed record ConditionSlot(string Name, Func<Subject, State> Fn);
    static readonly PlainSlot?[] PlainById = new PlainSlot?[FastStatIdLimit];

    public static string? PlainOf(uint statId, string name)
    {
        if (statId > 0 && statId < FastStatIdLimit)
        {
            var slot = Volatile.Read(ref PlainById[statId]);
            if (slot is not null)
                return string.Equals(slot.Name, name, StringComparison.Ordinal) ? slot.Plain : PlainOf(name);
            string? parsed = PlainOf(name);
            Volatile.Write(ref PlainById[statId], new PlainSlot(name, parsed));
            return parsed;
        }
        return PlainOf(name);
    }

    public static string? PlainOf(string statId) =>
        PlainNames.GetOrAdd(statId, ParsePlainName);

    /// <summary>A module-supplied trailing named fact, recognized only when the subject explicitly carries it.</summary>
    public static string? PlainOf(string statId, in Subject subject)
    {
        if (PlainOf(statId) is { } known) return PlainOf(known, subject) ?? known;
        if (TrailingNamedState(statId) is not { } named || subject.NamedConditions?.Contains(named.Suffix) != true
            || subject.Flags?.ContainsKey(named.Suffix) != true) return null;
        string prefix = statId[..named.At];
        return PlainOf(prefix, subject) ?? prefix;
    }

    static (int At, string Suffix)? TrailingNamedState(string id)
    {
        if (IsRecipientRule(id)) return null;
        int at = Math.Max(id.LastIndexOf("_if_", StringComparison.Ordinal), id.LastIndexOf("_while_", StringComparison.Ordinal));
        if (at < 0) return null;
        string suffix = id[at..];
        string name = suffix[(suffix.StartsWith("_if_", StringComparison.Ordinal) ? 4 : 7)..];
        return name.Length > 0 && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_') ? (at, suffix) : null;
    }

    // These Watcher's Eye stat IDs encode the caster's active Pride, which is an aura on enemies.
    static string? PrideStat(string statId) => statId switch
    {
        "pride_chance_to_deal_double_damage_%" => "chance_to_deal_double_damage_%",
        "pride_intimidate_enemy_for_4_seconds_on_hit" => "intimidate_enemies_on_hit",
        "pride_physical_damage_+%" => "physical_damage_+%",
        "pride_chance_to_impale_with_attacks_%" => "attacks_impale_on_hit_%_chance",
        "pride_your_impaled_debuff_lasts_+_additional_hits" => "impaled_debuff_number_of_reflected_hits",
        _ => null,
    };

    static string? ParsePlainName(string statId)
    {
        if (statId == StaffCastSpeed) return "cast_speed_+%";
        if (statId == "curse_effect_on_self_+%_while_under_effect_of_life_or_mana_flask")
            return "curse_effect_on_self_+%";
        if (statId == "non_damaging_ailment_effect_+%_on_self_while_under_effect_of_life_or_mana_flask")
            return "non_damaging_ailment_effect_+%_on_self";
        if (PrideStat(statId) is { } pride) return pride;
        var property = EquipmentPropertyThresholdId.Match(statId);
        if (property.Success)
        {
            string prefix = statId[..property.Index];
            return PlainOf(prefix) ?? prefix;
        }
        var socketColor = SocketColorConditionId.Match(statId);
        if (socketColor.Success)
        {
            string prefix = statId[..socketColor.Index];
            return PlainOf(prefix) ?? prefix;
        }
        var ring = RingConditionId.Match(statId);
        if (ring.Success)
        {
            string prefix = statId[..ring.Index];
            return PlainOf(prefix) ?? prefix;
        }
        var difference = ResourceDifferenceId.Match(statId);
        if (difference.Success)
        {
            string prefix = statId[..difference.Index];
            return PlainOf(prefix) ?? prefix;
        }
        var below = BelowThresholdId.Match(statId);
        if (below.Success)
        {
            string prefix = statId[..below.Index];
            return PlainOf(prefix) ?? prefix;
        }
        var equipment = EquipmentThresholdId.Match(statId);
        if (equipment.Success)
        {
            string prefix = statId[..equipment.Index];
            return PlainOf(prefix) ?? prefix;
        }
        var collection = EquipmentCollectionId.Match(statId);
        if (collection.Success)
        {
            string prefix = statId[..collection.Index];
            return PlainOf(prefix) ?? prefix;
        }
        foreach (var expression in new[] { AttributeComparisonId, EquipmentAmountId })
        {
            var match = expression.Match(statId);
            if (match.Success)
            {
                string prefix = statId[..match.Index];
                return PlainOf(prefix) ?? prefix;
            }
        }
        foreach (string suffix in WeaponSuffixes)
        {
            int at = statId.IndexOf(suffix, StringComparison.Ordinal);
            if (at < 0) continue;
            return Trim(statId, at, at + suffix.Length);
        }
        foreach (string suffix in SlotConditionSuffixes)
        {
            int at = statId.IndexOf(suffix, StringComparison.Ordinal);
            if (at < 0) continue;
            return Trim(statId, at, at + suffix.Length);
        }
        // "…_recently": the whole condition sits at the end, so everything before it is the plain stat.
        var recent = RecentId.Match(statId);
        if (recent.Success) return Trim(statId, recent.Index, recent.Index + recent.Length);
        var cast = RecentCastId.Match(statId);
        if (TryRecentCast(statId, out _, out _)) return Trim(statId, cast.Index, cast.Index + cast.Length);
        var eightSecond = RecentEightSecondsId.Match(statId);
        if (eightSecond.Success) return Trim(statId, eightSecond.Index, eightSecond.Index + eightSecond.Length);
        foreach (var expression in new[] { RecentCountThreshold, RecentAmountId })
        {
            var match = expression.Match(statId);
            if (match.Success) return Trim(statId, match.Index, match.Index + match.Length);
        }
        // "…_if_you_have_at_least_N_<attribute>".
        var threshold = ThresholdId.Match(statId);
        if (threshold.Success) return Trim(statId, threshold.Index, threshold.Index + threshold.Length);
        if (StateSuffix(statId) is { } stateSuffix)
        {
            int at = statId.LastIndexOf(stateSuffix, StringComparison.Ordinal);
            return Trim(statId, at, at + stateSuffix.Length);
        }
        foreach (string prefix in AuraConditions)
        {
            int at = statId.IndexOf(prefix, StringComparison.Ordinal);
            if (at >= 0 && TryAuraName(statId, out string family) && IsModelledAura(family))
                return Trim(statId, at, at + prefix.Length + family.Length);
        }
        return null;

        static string? Trim(string id, int from, int to)
        {
            string plain = (id[..from] + id[to..]).Trim('_');
            return plain.Length > 0 && !string.Equals(plain, id, StringComparison.Ordinal) ? plain : null;
        }
    }

    /// <summary>
    /// Where a conditional stat goes once its condition holds (issue #504): onto its plain name, which is what the
    /// pools, the panels and the damage pipeline already read. Without this the condition is decided correctly but the
    /// value lands on an id nothing consumes, so a conditional mod still does nothing.
    /// <para>
    /// Null when the id carries no condition this build moves, when it has a consumer of its own, or when the plain
    /// name is not a stat of this build — a caller then keeps the id as it is, exactly as before.
    /// </para>
    /// </summary>
    public static string? Fold(string statId, Func<string, bool> exists) => FoldFromPlain(statId, exists, PlainOf(statId));

    static string? FoldFromPlain(string statId, Func<string, bool> exists, string? candidate)
    {
        if (DedicatedConsumers.Contains(statId) || Program.Stats.Key(statId) is uint id
            && (ChargeEffects.Expands(id) || IncomingAilmentEffects.Expands(id))) return null;
        if (candidate is not { } plain) return null;
        if (statId == "additional_physical_damage_reduction_%_while_affected_by_determination")
            plain = "base_additional_physical_damage_reduction_%";
        if (statId == "physical_damage_while_dual_wielding_+%")
            plain = "physical_attack_damage_+%";
        // Table spellings shared by several conditional rolls, mapped to the existing unconditional consumer.
        plain = plain switch
        {
            "attack_skills_damage_+%" => "attack_damage_+%",
            "resist_all_elements_+%" => "base_resist_all_elements_%",
            "evasion_+%" => "evasion_rating_+%",
            // The tree spells the global one without "global" on its conditional rows (Staff Mastery's "30% increased
            // Defences while wielding a Staff"); the pools read global_defences_+% for armour, evasion, ES and ward.
            "defences_+%" => "global_defences_+%",
            "evasion_rating_plus" => "base_evasion_rating",
            "evasion_rating_+" => "base_evasion_rating",
            "armour_+%" => "physical_damage_reduction_rating_+%",
            "armour" or "armour_+" or "X_armour" or "you_and_nearby_allies_armour_+" => "base_physical_damage_reduction_rating",
            "local_chance_to_bleed_%" => "local_chance_to_bleed_on_hit_%",
            "physical_damage_reduction_rating_%" => "physical_damage_reduction_rating_+%",
            "chance_to_block_attack_damage_%" or "chance_to_block_attacks_%"
                or "chance_to_block_attack_damage_+%" or "you_and_allies_additional_block_%" => "additional_block_%",
            "chance_to_block_spells_%" or "you_and_allies_additional_spell_block_%" => "base_spell_block_%",
            "maximum_es_+%" or "energy_shield_+%" => "maximum_energy_shield_+%",
            "energy_shield_recharge_+%" => "energy_shield_recharge_rate_+%",
            "armour_and_evasion_+%" or "armour_evasion_+%" => "evasion_and_physical_damage_reduction_rating_+%",
            "life_+%" => "maximum_life_+%",
            "movement_speed_+%" or "movement_velocity_+%" => "base_movement_velocity_+%",
            "spell_damage_taken_+%" => "base_spell_damage_taken_+%",
            "life_regeneration_per_minute" => "base_life_regeneration_rate_per_minute",
            "life_regeneration_rate_per_minute" => "base_life_regeneration_rate_per_minute",
            "energy_shield_regeneration_rate_per_minute" when statId.EndsWith("_if_rare_or_unique_enemy_nearby", StringComparison.Ordinal)
                => "base_energy_shield_regeneration_rate_per_minute",
            "elemental_ailment_duration_on_self_+%" => "self_elemental_status_duration_-%",
            "life_regeneration_per_minute_%" or "life_regeneration_%_per_minute" => "life_regeneration_rate_per_minute_%",
            "energy_shield_regeneration_%_per_minute" or "energy_shield_regeneration_rate_per_minute_%"
                => "base_energy_shield_regeneration_rate_per_minute_%",
            // The historical "recharge" ids on equipment collection conditions describe flat regeneration.
            "energy_shield_recharge_rate_per_minute" when EquipmentCollectionId.IsMatch(statId)
                => "base_energy_shield_regeneration_rate_per_minute",
            "mana_recharge_rate_per_minute" when EquipmentCollectionId.IsMatch(statId)
                => "base_mana_regeneration_rate_per_minute",
            "life_gain_per_target" => "base_life_gain_per_target",
            "maximum_life_+" or "maximum_life" => "base_maximum_life",
            "damage_taken_+%" => "base_damage_taken_+%",
            "damage_taken_goes_to_mana_over_4_seconds_%" => "damage_taken_goes_to_mana_%",
            "your_ailments_deal_damage_faster_%" => "damaging_ailments_deal_damage_+%_faster",
            "maximum_mana_%_to_add_to_energy_shield" => "mana_%_to_add_as_energy_shield",
            "flask_life_recovery_+%" => "flask_life_to_recover_+%",
            "always_scorch" => "virtual_always_inflict_scorch",
            "always_frostburn" => "virtual_always_inflict_frostburn",
            "always_sap" => "virtual_always_inflict_sapped",
            "deal_no_damage" => "base_deal_no_damage",
            "critical_strike_multiplier_+" or "global_critical_strike_multiplier_+" => "base_critical_strike_multiplier_+",
            "critical_strike_multiplier_+%" => "base_critical_strike_multiplier_+",
            "global_critical_strike_chance_+%" => "critical_strike_chance_+%",
            "damage_over_time_multiplier_+" => "dot_multiplier_+",
            "enchantment_boots_mana_regeneration_rate_+%" => "mana_regeneration_rate_+%",
            "cooldown_recovery_+%" => "base_cooldown_speed_+%",
            "debuff_time_passed_-%" => "debuff_time_passed_+%",
            "recover_10%_mana_on_skill_use_%_chance" => "recover_10%_of_maximum_mana_on_skill_use_%",
            "gain_frenzy_charge_on_hit_%" => "add_frenzy_charge_on_skill_hit_%",
            "hits_ignore_enemy_fire_resistance" => "virtual_hits_ignore_enemy_fire_resistance",
            "hits_ignore_enemy_chaos_resistance" => "virtual_hits_ignore_enemy_chaos_resistance",
            "action_speed_cannot_be_slowed_below_base" => "action_speed_cannot_be_reduced_below_base",
            "take_no_extra_damage_from_critical_strikes" => "self_take_no_extra_damage_from_critical_strikes",
            "cannot_be_crit" => "never_take_critical_strike",
            "extra_damage_taken_from_crit_+%" => "base_self_critical_strike_multiplier_-%",
            "additional_critical_strike_chance_permyriad" => "additional_base_critical_strike_chance",
            "critical_strike_chance_+%_for_spells" => "spell_critical_strike_chance_+%",
            "critical_strike_multiplier_+_for_spells" => "spell_critical_strike_multiplier_+",
            "physical_damage_%_to_gain_as_chaos" => "physical_damage_%_to_add_as_chaos",
            "physical_damage_%_to_add_as_fire_damage" => "physical_damage_%_to_add_as_fire",
            "physical_damage_%_to_add_as_lightning_damage" => "physical_damage_%_to_add_as_lightning",
            "fire_penetration_%" or "reduce_enemy_fire_resistance_%" => "base_reduce_enemy_fire_resistance_%",
            "reduce_enemy_cold_resistance_%" => "base_reduce_enemy_cold_resistance_%",
            "reduce_enemy_lightning_resistance_%" => "base_reduce_enemy_lightning_resistance_%",
            "elemental_penetration_%" => "base_penetrate_elemental_resistances_%",
            "block_%" => "additional_block_%",
            "chance_to_deal_triple_damage_%" => "base_chance_to_deal_triple_damage_%",
            "double_damage_chance_%" or "double_damage_%_chance" => "chance_to_deal_double_damage_%",
            "chance_to_deal_double_damage_+%" => "chance_to_deal_double_damage_%",
            "intimidate_enemies_on_hit" => "chance_to_intimidate_on_hit_%",
            "inflict_withered_for_2_seconds_on_hit" => "withered_on_hit_for_2_seconds_%_chance",
            "inflict_fire_exposure" => "base_inflict_fire_exposure_on_hit_%_chance",
            "inflict_cold_exposure" => "base_inflict_cold_exposure_on_hit_%_chance",
            "inflict_lightning_exposure" => "base_inflict_lightning_exposure_on_hit_%_chance",
            "burning_damage_+%" => "burn_damage_+%",
            "attacks_bleed_on_hit" => "global_bleed_on_hit",
            "gain_crimson_dance" => "keystone_crimson_dance",
            "gain_vaal_pact" => "keystone_vaal_pact",
            "gain_iron_reflexes" => "keystone_iron_reflexes",
            "you_have_zealots_oath" => "keystone_zealots_oath",
            "life_leech_from_fire_damage_permyriad" => "base_life_leech_from_fire_damage_permyriad",
            "life_leech_from_spell_damage_permyriad" => "base_life_leech_from_spell_damage_permyriad",
            "energy_shield_leech_from_lightning_damage_permyriad" => "base_energy_shield_leech_from_lightning_damage_permyriad",
            "unaffected_by_bleeding" or "unaffected_by_bleed" => "base_unaffected_by_bleeding",
            "unaffected_by_poison" => "base_unaffected_by_poison",
            "damage_removed_from_mana_before_life_%" => "base_damage_removed_from_mana_before_life_%",
            "skills_cost_no_mana" => "no_mana_cost",
            "status_ailments_you_inflict_duration_+%" => "base_all_ailment_duration_+%",
            "physical_damage_reduction_%" or "additional_physical_damage_reduction_%" => "base_additional_physical_damage_reduction_%",
            "minimum_added_cold_damage" => "global_minimum_added_cold_damage",
            "maximum_added_cold_damage" => "global_maximum_added_cold_damage",
            "minimum_added_fire_damage" => "global_minimum_added_fire_damage",
            "maximum_added_fire_damage" => "global_maximum_added_fire_damage",
            "spell_and_attack_minimum_added_chaos_damage" => "global_minimum_added_chaos_damage",
            "spell_and_attack_maximum_added_chaos_damage" => "global_maximum_added_chaos_damage",
            "number_of_additional_chains_for_projectiles" => "number_of_chains",
            "projectiles_pierce_x_additional_targets" => "projectile_number_of_targets_to_pierce",
            "avoid_projectiles_%_chance" => "base_avoid_projectiles_%_chance",
            "avoid_elemental_ailments_%" or "avoid_ailments_%" => "avoid_all_elemental_status_%",
            "area_of_effect_+%" => "base_skill_area_of_effect_+%",
            "chaos_resistance_+" => "base_chaos_damage_resistance_%",
            "fire_damage_resistance_%" => "base_fire_damage_resistance_%",
            "cold_damage_resistance_%" => "base_cold_damage_resistance_%",
            "lightning_damage_resistance_%" => "base_lightning_damage_resistance_%",
            "chaos_damage_resistance_%" => "base_chaos_damage_resistance_%",
            "maximum_fire_damage_resistance_%" => "base_maximum_fire_damage_resistance_%",
            "maximum_cold_damage_resistance_%" => "base_maximum_cold_damage_resistance_%",
            "maximum_lightning_damage_resistance_%" => "base_maximum_lightning_damage_resistance_%",
            "spell_block_%" or "chance_to_block_spells_%" => "base_spell_block_%",
            "enemy_extra_damage_rolls" => "base_enemy_extra_damage_rolls",
            "spell_suppression_chance_%" => "base_spell_suppression_chance_%",
            "minimum_added_spell_fire_damage" => "spell_minimum_added_fire_damage",
            "maximum_added_spell_fire_damage" => "spell_maximum_added_fire_damage",
            "minimum_added_spell_cold_damage" => "spell_minimum_added_cold_damage",
            "maximum_added_spell_cold_damage" => "spell_maximum_added_cold_damage",
            "minimum_added_lightning_damage" => "global_minimum_added_lightning_damage",
            "maximum_added_lightning_damage" => "global_maximum_added_lightning_damage",
            "minimum_added_spell_lightning_damage" => "spell_minimum_added_lightning_damage",
            "maximum_added_spell_lightning_damage" => "spell_maximum_added_lightning_damage",
            "unique_local_minimum_added_fire_damage" => "local_minimum_added_fire_damage",
            "unique_local_maximum_added_fire_damage" => "local_maximum_added_fire_damage",
            "unique_local_minimum_added_cold_damage" => "local_minimum_added_cold_damage",
            "unique_local_maximum_added_cold_damage" => "local_maximum_added_cold_damage",
            "unique_local_minimum_added_chaos_damage" => "local_minimum_added_chaos_damage",
            "unique_local_maximum_added_chaos_damage" => "local_maximum_added_chaos_damage",
            "additional_block_chance_%" => "additional_block_%",
            "unique_spell_block_%" => "base_spell_block_%",
            "unique_ignite_chance_%" => "base_chance_to_ignite_%",
            "-%_of_your_elemental_damage_cannot_be_reflected" => "%_of_your_elemental_damage_cannot_be_reflected",
            "-%_of_your_physical_damage_cannot_be_reflected" => "%_of_your_physical_damage_cannot_be_reflected",
            "regenerate_%_life_over_1_second_when_hit" => "virtual_regenerate_%_life_over_1_second_when_hit",
            "unaffected_by_conductivity" => "virtual_unaffected_by_conductivity",
            "unaffected_by_elemental_weakness" => "virtual_unaffected_by_elemental_weakness",
            "unaffected_by_enfeeble" => "virtual_unaffected_by_enfeeble",
            "unaffected_by_flammability" => "virtual_unaffected_by_flammability",
            "unaffected_by_frostbite" => "virtual_unaffected_by_frostbite",
            "damage_over_time_taken_+%" => "degen_effect_+%",
            "maximum_total_life_recovery_per_second_from_leech_+%" => "maximum_life_leech_rate_+%",
            "regenerate_x_mana_per_minute" => "base_mana_regeneration_rate_per_minute",
            _ => plain,
        };
        return exists(plain) ? plain : null;
    }

    /// <summary>The real consumer names for a conditional stat that expands to more than one pool input.</summary>
    public static IReadOnlyList<string> FoldAll(string statId, Func<string, bool> exists) =>
        TableTargets(statId, exists) ?? FoldAllFromPlain(statId, exists, PlainOf(statId));

    public static IReadOnlyList<string> FoldAll(string statId, Func<string, bool> exists, in Subject subject) =>
        TableTargets(statId, exists) ?? FoldAllFromPlain(statId, exists, PlainOf(statId, subject));

    static IReadOnlyList<string>? TableTargets(string statId, Func<string, bool> exists)
    {
        if (DedicatedConsumers.Contains(statId)) return null;
        if (ActiveConditions().Table is not { } table || !table.TryGetValue(statId, out var entry)
            || entry.Targets.Length == 0) return null;
        foreach (string target in entry.Targets)
            if (!exists(target)) return [.. entry.Targets.Where(exists)];
        return entry.Targets;
    }

    /// <summary>What a stat that counts (<see cref="Counts"/>) adds, for items and passives alike (issue #504): when its
    /// condition holds it takes its recent amount and moves onto its plain names (<paramref name="targets"/>, with the
    /// returned value); otherwise <paramref name="targets"/> is null and the id keeps <paramref name="value"/>.</summary>
    public static int Counted(string statId, int value, State state, in Subject subject, Func<string, bool>? exists,
        out IReadOnlyList<string>? targets)
    {
        targets = null;
        if (state is not State.Holds || subject.DeferFold?.Invoke(statId) == true) return value;
        value = ApplyRecentAmount(statId, value, subject);
        if (exists is null || FoldAll(statId, exists, subject) is not { Count: > 0 } folded) return value;
        targets = folded;
        return ValueForFold(statId, value);
    }

    static IReadOnlyList<string> FoldAllFromPlain(string statId, Func<string, bool> exists, string? plainName)
    {
        if (statId == AllResistancesPerActiveNonVaalMinion)
            return [.. new[] { "base_resist_all_elements_%", "base_chaos_damage_resistance_%" }.Where(exists)];
        if (statId == GlobalDefencesPerActiveNonVaalMinion)
            return exists("global_defences_+%") ? ["global_defences_+%"] : [];
        if (statId == "attack_and_movement_speed_+%_if_you_have_beast_minion")
            return [.. new[] { "attack_speed_+%", "base_movement_velocity_+%" }.Where(exists)];
        if (statId == "avoid_freeze_and_chill_%_if_you_have_used_a_fire_skill_recently")
            return [.. new[] { "base_avoid_freeze_%", "base_avoid_chill_%" }.Where(exists)];
        if (plainName == "avoid_elemental_damage_%")
            return [.. new[] { "avoid_fire_damage_%", "avoid_cold_damage_%", "avoid_lightning_damage_%" }.Where(exists)];
        if (plainName == "all_resistances_%")
            return [.. new[] { "base_resist_all_elements_%", "base_chaos_damage_resistance_%" }.Where(exists)];
        if (plainName == "life_and_energy_shield_recovery_rate_+%")
            return [.. new[] { "life_recovery_rate_+%", "energy_shield_recovery_rate_+%" }.Where(exists)];
        if (plainName == "unaffected_by_ignite_and_shock")
            return [.. new[] { "unaffected_by_ignite", "unaffected_by_shock" }.Where(exists)];
        if (plainName == "immune_to_freeze_and_chill")
            return [.. new[] { "base_immune_to_freeze", "base_immune_to_chill" }.Where(exists)];
        if (plainName == "immune_to_elemental_ailments")
            return [.. new[] { "base_immune_to_freeze", "base_immune_to_chill", "base_immune_to_ignite", "base_immune_to_shock" }.Where(exists)];
        if (plainName == "cannot_be_chilled_or_frozen")
            return [.. new[] { "base_cannot_be_chilled", "base_cannot_be_frozen" }.Where(exists)];
        if (plainName == "cannot_be_shocked_or_ignited")
            return [.. new[] { "base_cannot_be_shocked", "base_cannot_be_ignited" }.Where(exists)];
        if (plainName == "maximum_life_and_mana_+%")
            return [.. new[] { "maximum_life_+%", "maximum_mana_+%" }.Where(exists)];
        if (plainName == "life_and_mana_leech_from_attack_damage_permyriad")
            return [.. new[] { "base_life_leech_from_attack_damage_permyriad", "base_mana_leech_from_attack_damage_permyriad" }.Where(exists)];
        if (plainName == "attack_cast_movement_speed_+%")
            return [.. new[] { "attack_speed_+%", "base_cast_speed_+%", "base_movement_velocity_+%" }.Where(exists)];
        if (plainName == "spell_and_attack_block_chance_is_lucky")
            return [.. new[] { "base_block_luck" }.Where(exists)];
        if (plainName == "gain_scorching_sapping_brittle_confluxes")
            return [.. new[]
            {
                "virtual_always_inflict_scorch", "virtual_always_inflict_frostburn", "virtual_always_inflict_sapped",
                "all_damage_can_scorch", "all_damage_can_inflict_brittle", "all_damage_can_sap",
            }.Where(exists)];
        return FoldFromPlain(statId, exists, plainName) is { } plain ? [plain] : [];
    }

    public static int ValueForFold(string statId, int value)
    {
        if (!DedicatedConsumers.Contains(statId)
            && ActiveConditions().Table is { } table && table.TryGetValue(statId, out var entry) && entry.Targets.Length > 0)
        {
            if (entry.Scale == 1) return value;
            if (entry.Scale == -1) return ActorScale.Saturate(-(long)value);
            return ActorScale.Saturate((long)Math.Round(value * entry.Scale, MidpointRounding.AwayFromZero));
        }
        return ValueFromId(statId, value);
    }

    static int ValueFromId(string statId, int value) => PlainOf(statId) switch
    {
        "extra_damage_taken_from_crit_+%" or "debuff_time_passed_-%"
            or "elemental_ailment_duration_on_self_+%"
            or "-%_of_your_elemental_damage_cannot_be_reflected"
            or "-%_of_your_physical_damage_cannot_be_reflected" => ActorScale.Saturate(-(long)value),
        "intimidate_enemies_on_hit" or "inflict_withered_for_2_seconds_on_hit" or "inflict_fire_exposure"
            or "inflict_cold_exposure" or "inflict_lightning_exposure" => value == 0 ? 0 : 100,
        _ => value,
    };

    // Suffixes that name a weapon/shield subject. Checked longest first so the specific one wins.
    const string DualWield = "_while_dual_wielding";
    const string WieldingShield = "_while_wielding_shield";
    const string UsingShield = "_while_using_a_shield";
    const string HoldingShield = "_while_holding_shield";
    const string HoldingAShield = "_while_holding_a_shield";
    const string TwoHanded = "_while_wielding_two_handed";
    const string UsingTwoHanded = "_while_using_two_handed";
    const string OneHanded = "_while_wielding_one_handed";
    const string UsingOneHanded = "_while_using_one_handed";

    const string WhileAffectedBy = "_while_affected_by_";
    const string IfAffectedBy = "_if_affected_by_";
    static readonly string[] AuraConditions = [WhileAffectedBy, IfAffectedBy, "_while_you_are_affected_by_"];

    /// <summary>
    /// The "recently" phrase a stat id uses, the event <see cref="Subject.Recent"/> answers it with, and whether the id
    /// asks for that event's <em>absence</em>. Several phrases name the same event, so they collapse to one key
    /// (<c>hit_an_enemy</c> / <c>enemy_hit</c> are <see cref="HitEnemy"/>, while bare <c>hit</c> is
    /// <see cref="BeenHit"/>); a "not"/"haven't" phrase
    /// names its event with <c>Negated</c> set, which the caller reads as "the event did not happen". Longest phrase
    /// first, so <c>enemy_not_killed</c> wins over <c>killed</c>.
    /// </summary>
    static readonly (string Phrase, string Key, bool Negated)[] RecentEvents =
    [
        ("enemy_not_killed", KilledEnemy, true), ("enemy_shattered", ShatteredEnemy, false),
        ("cursed_enemy_killed", KilledCursedEnemy, false),
        ("enemy_killed", KilledEnemy, false), ("killed_cursed_enemy", KilledCursedEnemy, false),
        ("havent_killed", KilledEnemy, true), ("killed", KilledEnemy, false),
        ("enemy_stunned_with_two_handed_melee_weapon", StunnedWithTwoHandedMeleeWeapon, false),
        ("crit_with_two_handed_melee_weapon", CritWithTwoHandedMeleeWeapon, false),
        ("enemy_hit_with_main_hand_weapon", HitWithMainHandWeapon, false),
        ("enemy_hit_with_off_hand_weapon", HitWithOffHandWeapon, false),
        ("hit_with_claw", HitWithClaw, false),
        ("have_crit", Crit, false), ("dealt_critical_strike", Crit, false), ("not_blocked", Blocked, true),
        ("blocked_an_attack", BlockedAttack, false), ("blocked_attack", BlockedAttack, false),
        ("blocked_a_spell", BlockedSpell, false), ("blocked_spell", BlockedSpell, false),
        ("blocked_a_stun", BlockedStun, false), ("have_blocked", Blocked, false),
        ("blocked", Blocked, false), ("suppressed_spell", SuppressedSpell, false),
        ("suppressed_spell_damage", SuppressedSpell, false), ("consumed_corpse", ConsumedCorpse, false),
        ("consumed_a_corpse", ConsumedCorpse, false), ("corpse_consumed", ConsumedCorpse, false),
        ("taken_a_savage_hit", TakenSavageHit, false), ("damaged_by_a_hit", TakenDamage, false),
        ("taken_spell_damage", TakenSpellDamage, false),
        ("not_hit", BeenHit, true), ("have_not_been_hit", BeenHit, true),
        ("have_been_hit", BeenHit, false), ("been_hit", BeenHit, false), ("hit_an_enemy", HitEnemy, false),
        ("enemy_hit", HitEnemy, false), ("been_stunned", BeenStunned, false), ("been_frozen", BeenFrozen, false),
        ("been_ignited", BeenIgnited, false), ("been_shocked", BeenShocked, false),
        ("energy_shield_recharge_started", EnergyShieldRechargeStarted, false), ("culled", Culled, false),
        ("used_a_fire_skill", UsedFireSkill, false), ("used_a_cold_skill", UsedColdSkill, false),
        ("used_a_warcry", UsedWarcry, false), ("warcried", UsedWarcry, false),
        ("used_movement_skill", UsedMovementSkill, false), ("used_retaliation", UsedRetaliation, false),
        ("used_a_vaal_skill", UsedVaalSkill, false),
        ("cast_dash", UsedDash, false), ("used_dash", UsedDash, false),
        ("used_ruby_flask", UsedRubyFlask, false), ("used_sapphire_flask", UsedSapphireFlask, false),
        ("used_topaz_flask", UsedTopazFlask, false), ("used_amethyst_flask", UsedAmethystFlask, false),
        ("used_life_flask", UsedLifeFlask, false),
        ("dealt_non_crit", NonCrit, false), ("dealt_non_critical_strike", NonCrit, false),
        ("taunted_an_enemy", TauntedEnemy, false), ("detonated_mines", DetonatedMine, false),
        ("detonated_mine", DetonatedMine, false),
        ("frozen_enemy", FrozeEnemy, false), ("enemy_frozen", FrozeEnemy, false),
        ("shocked", ShockedEnemy, false), ("ignited_an_enemy", IgnitedEnemy, false),
        ("enemy_chilled", ChilledEnemy, false), ("enemy_shocked", ShockedEnemy, false), ("enemy_ignited", IgnitedEnemy, false),
        ("placed_trap_or_mine", PlacedTrapOrMine, false),
        ("gained_frenzy_charge", GainedFrenzyCharge, false), ("gained_power_charge", GainedPowerCharge, false),
        ("gained_endurance_charge", GainedEnduranceCharge, false),
        ("used_a_skill", UsedSkill, false), ("spent_mana", SpentMana, false), ("spent_life", SpentLife, false),
        ("have_used_a_minion_skill", UsedMinionSkill, false), ("used_a_minion_skill", UsedMinionSkill, false),
        ("player_minion_died", OwnedMinionDied, false), ("crit_with_a_herald_skill", CritWithHerald, false),
        ("cast_a_mark_spell", CastMarkSpell, false), ("cast_a_spell", CastSpell, false), ("cast_spell", CastSpell, false),
        ("attacked", Attacked, false), ("impaled", Impaled, false), ("taken_damage", TakenDamage, false),
        ("inflicted_exposure", InflictedExposure, false), ("stunned_an_enemy", StunnedEnemy, false),
        ("enemy_frozen", FrozeEnemy, false),
        ("swapped_stance", ChangedStance, false), ("changed_stances", ChangedStance, false),
        ("summoned_a_totem", SummonedTotem, false), ("summoned_totem", SummonedTotem, false), ("totem_summoned", SummonedTotem, false),
        ("crit", Crit, false), ("hit", BeenHit, false),
    ];

    /// <summary>The recent-event keys <see cref="Subject.Recent"/> carries, as this class uses them.</summary>
    public const string TakenFireHitDamage = "fire_hit_damage_taken";
    public const string HitEnemyWithWeapon = "hit_enemy_with_weapon";
    public const string HitWithClaw = "hit_with_claw";
    public const string HitWithMainHandWeapon = "hit_with_main_hand_weapon";
    public const string HitWithOffHandWeapon = "hit_with_off_hand_weapon";
    public const string CritWithTwoHandedMeleeWeapon = "crit_with_two_handed_melee_weapon";
    public const string StunnedWithTwoHandedMeleeWeapon = "stunned_with_two_handed_melee_weapon";
    public const string HitUniqueEnemy = "hit_unique_enemy";
    public const string SummonedTotem = "summoned_totem";
    public const string CastSpell = "cast_spell", Attacked = "attacked", Impaled = "impaled",
        TakenDamage = "Item.DamagedByHit", TakenSpellDamage = "taken_spell_damage", InflictedExposure = "inflicted_exposure",
        StunnedEnemy = "stunned_an_enemy", CastMarkSpell = "cast_a_mark_spell";
    public const string OwnedMinionDied = "player_minion_died";
    public const string UsedMinionSkill = "used_minion_skill";
    public const string SpentLife = "spent_life";
    public const string CritWithHerald = "crit_with_a_herald_skill";
    public const string HitEnemy = "hit_enemy", KilledEnemy = "killed_enemy", KilledCursedEnemy = "killed_cursed_enemy",
        ShatteredEnemy = "shattered_enemy", FrozeEnemy = "froze_enemy", Crit = "crit", Blocked = "blocked",
        BlockedStun = "blocked_stun", TakenSavageHit = "taken_savage_hit", BeenHit = "been_hit", BeenStunned = "been_stunned",
        BeenFrozen = "been_frozen", BeenIgnited = "been_ignited", BeenShocked = "been_shocked",
        SuppressedSpell = "suppressed_spell", ConsumedCorpse = "consumed_corpse",
        EnergyShieldRechargeStarted = "energy_shield_recharge_started", Culled = "culled",
        BledEnemy = "bled_enemy", PoisonedEnemy = "poisoned_enemy",
        ScorchedEnemy = "scorched_enemy", BrittleEnemy = "brittle_enemy", SappedEnemy = "sapped_enemy",
        UsedFireSkill = "used_fire_skill", UsedColdSkill = "used_cold_skill", UsedWarcry = "used_warcry",
        UsedMovementSkill = "used_movement_skill", UsedRetaliation = "used_retaliation", TauntedEnemy = "taunted_enemy",
        UsedVaalSkill = "used_vaal_skill", UsedDash = "used_dash", UsedRubyFlask = "used_ruby_flask",
        UsedSapphireFlask = "used_sapphire_flask", UsedTopazFlask = "used_topaz_flask", UsedAmethystFlask = "used_amethyst_flask",
        UsedLifeFlask = "used_life_flask",
        UsedAttack = "used_attack", LinkedTarget = "linked_target",
        NonCrit = "non_crit", Crit8Seconds = "crit_8_seconds",
        DetonatedMine = "detonated_mine", UsedSkill = "used_skill", SpentMana = "spent_mana",
        ChangedStance = "changed_stance",
        GainedFrenzyCharge = "gained_frenzy_charge", GainedPowerCharge = "gained_power_charge",
        GainedEnduranceCharge = "gained_endurance_charge",
        BlockedAttack = "blocked_attack", BlockedSpell = "blocked_spell", ShockedEnemy = "shocked_enemy", IgnitedEnemy = "ignited_enemy";
    public const string ChilledEnemy = "chilled_enemy", PlacedTrapOrMine = "placed_trap_or_mine",
        TriggeredTrap = "triggered_trap";

    /// <summary>
    /// The condition of one stat id against one subject.
    /// <para>
    /// The families are the ones issue #504 names. A weapon or shield condition follows the weapons held; a
    /// <c>while affected by</c> one follows the auras running; a <c>recently</c> one follows the events the Subject
    /// reports for the last four seconds, and reads "not X" as the absence of X; an "if you have at least N X" one
    /// compares the attribute the Subject reads. Every one of them is <see cref="State.NotModelled"/> when the subject
    /// cannot answer it, so a caller without that state keeps its old behaviour.
    /// </para>
    /// <para>
    /// Per-charge and on-kill-grant ids are deliberately not decided here: <c>ChargeEffects</c> expands the
    /// <c>_per_frenzy_charge</c> / <c>per_power_charge</c> / <c>per_endurance_charge</c> coefficients against the counts
    /// and <c>ChargeGains</c> hands the charges out, both already, and editing the same ids twice would count them
    /// twice.
    /// </para>
    /// </summary>
    /// <summary>One compiled <c>fx_modifiers</c> row group: optional table condition, plain target stat IDs, and scale.</summary>
    public sealed record TableEntry(Func<Subject, State>? Condition, string[] Targets, double Scale);

    static bool HasFixedKnownCondition(string statId) => statId is
        "curse_effect_on_self_+%_while_under_effect_of_life_or_mana_flask"
        or "non_damaging_ailment_effect_+%_on_self_while_under_effect_of_life_or_mana_flask";

    sealed class ConditionSet(IReadOnlyDictionary<string, TableEntry>? table)
    {
        public readonly IReadOnlyDictionary<string, TableEntry>? Table = table;
        public readonly ConcurrentDictionary<string, Func<Subject, State>> Parsed = new(StringComparer.Ordinal);
        public readonly ConditionSlot?[] ById = new ConditionSlot?[FastStatIdLimit];
        public Func<Subject, State> Resolve(string statId) =>
            !DedicatedConsumers.Contains(statId) && !HasFixedKnownCondition(statId)
                && Table is not null && Table.TryGetValue(statId, out var entry)
                && entry.Condition is { } condition
                ? WithNamedState(statId, condition) : ParseCondition(statId);
    }

    sealed record OverlayEntry(string? Owner, IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> Rows,
        (string Key, double Seconds)[] ExtraWindows);
    sealed record CachedLeagueConditions(long Revision, ConditionSet Set);

    static readonly object TableGate = new();
    static IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> _baseRows = [];
    static (string Key, double Seconds)[] _baseWindows = [];
    static readonly List<OverlayEntry> _overlays = [];
    static int _hasOverlays;
    static long _tableRevision;
    static ConditionSet _baseConditions = new(null);
    static CachedLeagueConditions? _globalConditions;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LeagueRuntime, CachedLeagueConditions> _leagueConditions = new();

    public static bool HasOverlays => Volatile.Read(ref _hasOverlays) != 0;
    public static long TableRevision => Volatile.Read(ref _tableRevision);

    /// <summary>How many stats the active table decides the condition of, and how many it gives plain target stats for.</summary>
    public static (int Conditions, int Targets) TableCounts
    {
        get
        {
            var table = ActiveConditions().Table;
            return table is null ? (0, 0) : (table.Values.Count(e => e.Condition is not null), table.Values.Count(e => e.Targets.Length > 0));
        }
    }

    static ConditionSet ActiveConditions()
    {
        if (Volatile.Read(ref _hasOverlays) == 0) return Volatile.Read(ref _baseConditions);
        var league = GameEvents.CurrentLeague();
        long rev = Volatile.Read(ref _tableRevision);
        if (league is null)
        {
            var cached = Volatile.Read(ref _globalConditions);
            if (cached is not null && cached.Revision == rev) return cached.Set;
        }
        else if (_leagueConditions.TryGetValue(league, out var cached) && cached.Revision == rev)
        {
            return cached.Set;
        }
        lock (TableGate)
        {
            rev = _tableRevision;
            if (_overlays.Count == 0) return _baseConditions;
            if (league is null)
            {
                if (_globalConditions is { } existing && existing.Revision == rev) return existing.Set;
                var built = new ConditionSet(CompileTable(MatchingLayersLocked(null), strict: false));
                Volatile.Write(ref _globalConditions, new(rev, built));
                return built;
            }
            if (_leagueConditions.TryGetValue(league, out var lExisting) && lExisting.Revision == rev)
                return lExisting.Set;
            var lBuilt = new ConditionSet(CompileTable(MatchingLayersLocked(league), strict: false));
            _leagueConditions.AddOrUpdate(league, new(rev, lBuilt));
            return lBuilt;
        }
    }

    static IEnumerable<IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow>> MatchingLayersLocked(LeagueRuntime? league)
    {
        if (_baseRows.Count > 0) yield return _baseRows;
        foreach (var entry in _overlays)
            if (string.IsNullOrEmpty(entry.Owner) || GameData.AppliesToOwner(entry.Owner, league))
                yield return entry.Rows;
    }

    /// <summary>Loads <c>fx_modifiers</c> rows from <c>world.db</c> and publishes the base condition table.</summary>
    public static void LoadTable(IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> rows)
    {
        var baseWindows = new List<(string Key, double Seconds)>();
        var compiled = rows.Count == 0 ? null : CompileTable([rows], strict: false, collectWindows: baseWindows);
        ApplyBaseTable(rows, compiled, baseWindows);
    }

    internal static (Dictionary<string, TableEntry>? Table, List<(string Key, double Seconds)> Windows) ValidateAndCompileBase(
        IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> rows)
    {
        var baseWindows = new List<(string Key, double Seconds)>();
        var compiled = rows.Count == 0 ? null : CompileTable([rows], strict: true, collectWindows: baseWindows);
        return (compiled, baseWindows);
    }

    internal static void ApplyBaseTable(
        IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> rows,
        Dictionary<string, TableEntry>? compiled,
        List<(string Key, double Seconds)> baseWindows)
    {
        var rowSnapshot = rows.Count == 0 ? [] : rows.ToArray();
        var winSnapshot = baseWindows.Count == 0 ? [] : baseWindows.ToArray();
        lock (TableGate)
        {
            _baseRows = rowSnapshot;
            _baseWindows = winSnapshot;
            Volatile.Write(ref _baseConditions, new(compiled));
            RebuildExtraWindowsLocked();
            Volatile.Write(ref _globalConditions, null);
            _leagueConditions.Clear();
            Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
        }
    }

    internal static void ResetOverlays()
    {
        lock (TableGate)
        {
            _baseRows = [];
            _baseWindows = [];
            _overlays.Clear();
            Volatile.Write(ref _baseConditions, new(null));
            Volatile.Write(ref _globalConditions, null);
            _leagueConditions.Clear();
            Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
            Volatile.Write(ref _hasOverlays, 0);
            global::RecentEvents.ReplaceTableExtraWindows([]);
        }
    }

    static void RebuildExtraWindowsLocked()
    {
        if (_baseWindows.Length == 0 && _overlays.Count == 0)
        {
            global::RecentEvents.ReplaceTableExtraWindows([]);
            return;
        }
        var windows = new List<(string Key, double Seconds)>(_baseWindows);
        foreach (var entry in _overlays)
            if (entry.ExtraWindows.Length > 0)
                windows.AddRange(entry.ExtraWindows);
        global::RecentEvents.ReplaceTableExtraWindows(windows);
    }

    /// <summary>Adds mod-provided <c>fx_modifiers</c> rows overriding base rows; disposing removes them cleanly.</summary>
    public static IDisposable AddOverlay(IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> rows) =>
        AddOverlay("", rows, ownHandle: true);

    /// <summary>Adds mod-provided <c>fx_modifiers</c> rows scoped to <paramref name="owner"/> via <see cref="GameEventOwners.Own"/>.</summary>
    public static IDisposable AddOverlay(string owner, IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> rows) =>
        AddOverlay(owner, rows, ownHandle: true);

    /// <summary>Adds mod-provided <c>fx_modifiers</c> rows with explicit lifetime ownership control.</summary>
    public static IDisposable AddOverlay(string owner, IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow> rows, bool ownHandle)
    {
        if (rows.Count == 0) return EmptyDisposable.Instance;
        var snapshot = rows.ToArray();
        var overlayWindows = new List<(string Key, double Seconds)>();
        _ = CompileTable([snapshot], strict: true, collectWindows: overlayWindows);
        var entry = new OverlayEntry(string.IsNullOrWhiteSpace(owner) ? null : owner, snapshot, [.. overlayWindows]);
        lock (TableGate)
        {
            _overlays.Add(entry);
            RebuildExtraWindowsLocked();
            Volatile.Write(ref _globalConditions, null);
            _leagueConditions.Clear();
            Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
            Volatile.Write(ref _hasOverlays, 1);
        }
        var handle = new OverlayHandle(entry);
        if (ownHandle && !string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, handle);
        return handle;
    }

    sealed class EmptyDisposable : IDisposable
    {
        public static readonly EmptyDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class OverlayHandle(OverlayEntry entry) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (TableGate)
            {
                if (_overlays.Remove(entry))
                {
                    RebuildExtraWindowsLocked();
                    Volatile.Write(ref _globalConditions, null);
                    _leagueConditions.Clear();
                    Interlocked.Increment(ref _tableRevision);
            SourceRevisionClock.Bump();
                    Volatile.Write(ref _hasOverlays, _overlays.Count > 0 ? 1 : 0);
                }
            }
        }
    }

    static Dictionary<string, TableEntry> CompileTable(
        IEnumerable<IReadOnlyList<GameServer.Storage.GameDataStore.FxModifierRow>> layers,
        bool strict = false,
        List<(string Key, double Seconds)>? collectWindows = null)
    {
        var table = new Dictionary<string, TableEntry>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            foreach (var group in layer.GroupBy(r => r.Stat, StringComparer.Ordinal))
            {
                if (DedicatedConsumers.Contains(group.Key)) continue;
                var first = group.First();
                var groupWindows = collectWindows is null ? null : new List<(string Key, double Seconds)>();
                try
                {
                    foreach (var row in group)
                    {
                        if (!double.IsFinite(row.Scale))
                            throw new FormatException($"non-finite scale {row.Scale}");
                        if (row.Scale != first.Scale)
                            throw new FormatException("inconsistent scale across ord rows");
                        if (!string.Equals(row.Conditions, first.Conditions, StringComparison.Ordinal))
                            throw new FormatException("inconsistent conditions across ord rows");
                    }
                    Func<Subject, State>? condition = TableCondition(first.Conditions, groupWindows);
                    if (groupWindows is { Count: > 0 }) collectWindows!.AddRange(groupWindows);
                    // Later valid layers (mod overlays) overwrite base world.db entries for the same stat.
                    table[group.Key] = new(condition, [.. group.Where(r => r.CountsAs is not null).Select(r => r.CountsAs!)], first.Scale);
                }
                catch (Exception e) when (!strict && e is FormatException or System.Text.Json.JsonException
                    or InvalidOperationException or KeyNotFoundException or ArgumentOutOfRangeException)
                {
                    Console.WriteLine($"[rules] fx_modifiers {first.Stat}: {e.Message}; skipping invalid row group");
                }
            }
        }
        return table;
    }

    static Func<Subject, State>? TableCondition(string json, List<(string Key, double Seconds)>? collectWindows = null)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var parts = document.RootElement.EnumerateArray().ToArray();
        if (parts.Length == 0) return null;
        string Word(System.Text.Json.JsonElement part, string name) =>
            part.TryGetProperty(name, out var word) ? word.GetString() ?? "" : throw new FormatException($"a condition needs \"{name}\"");
        bool Not(System.Text.Json.JsonElement part) => part.TryGetProperty("not", out var not) && not.GetBoolean();
        if (parts.All(p => Word(p, "if") == "affected_by"))
        {
            if (parts.Any(Not))
            {
                if (parts.Length == 1) return TableConditionPart(parts[0]);
                return CompileAndParts(parts);
            }
            string family = string.Join("_and_", parts.Select(p => Word(p, "aura")));
            if (!IsModelledAura(family)) return static _ => State.NotModelled;
            return subject => subject.Auras is { } running ? AuraHolds(family, running) ? State.Holds : State.Fails : State.NotModelled;
        }
        return parts.Length == 1 ? TableConditionPart(parts[0]) : CompileAndParts(parts);

        Func<Subject, State> CompileAndParts(System.Text.Json.JsonElement[] items)
        {
            var predicates = new Func<Subject, State>[items.Length];
            for (int i = 0; i < items.Length; i++)
                predicates[i] = TableConditionPart(items[i]);
            return subject =>
            {
                var combined = State.None;
                for (int i = 0; i < predicates.Length; i++)
                {
                    var state = predicates[i](subject);
                    if (state is State.Fails) return State.Fails;
                    combined = And(combined, state);
                }
                return combined;
            };
        }

        Func<Subject, State> TableConditionPart(System.Text.Json.JsonElement part)
        {
            bool negated = Not(part);
            string kind = Word(part, "if");
            switch (kind)
            {
                case "state":
                    string key = part.TryGetProperty("key", out var exact) ? exact.GetString() ?? "" : "_" + Word(part, "is");
                    if (key is "_while_not_low_mana" or "_while_not_on_low_mana")
                    {
                        string alt = key == "_while_not_low_mana" ? "_while_not_on_low_mana" : "_while_not_low_mana";
                        return subject => subject.Flags is { } flags
                            && (flags.TryGetValue(key, out bool active) || flags.TryGetValue(alt, out active))
                            ? active != negated ? State.Holds : State.Fails : State.NotModelled;
                    }
                    return subject => subject.Flags is { } flags && flags.TryGetValue(key, out bool active)
                        ? active != negated ? State.Holds : State.Fails : State.NotModelled;
                case "recently":
                    double? within = null;
                    if (part.TryGetProperty("seconds", out var w))
                    {
                        if (w.ValueKind != System.Text.Json.JsonValueKind.Number)
                            throw new FormatException("condition \"seconds\" must be a number");
                        double parsedSeconds = w.GetDouble();
                        if (!double.IsFinite(parsedSeconds) || parsedSeconds <= 0)
                            throw new FormatException($"condition \"seconds\" must be finite and positive (got {parsedSeconds})");
                        within = parsedSeconds;
                    }
                    string happening = RecentKeyForTable(Word(part, "event"), within, out string recordedAs, collectWindows);
                    return subject =>
                    {
                        if (subject.Recent is not { } recent || subject.KnownRecent is { } known
                            && !known.Contains(happening) && !known.Contains(recordedAs)) return State.NotModelled;
                        return recent.Contains(happening) != negated ? State.Holds : State.Fails;
                    };
                case "affected_by":
                    string aura = Word(part, "aura");
                    if (!IsModelledAura(aura)) return static _ => State.NotModelled;
                    return subject => subject.Auras is { } running
                        ? (AuraHolds(aura, running) != negated) ? State.Holds : State.Fails : State.NotModelled;
                case "weapon":
                    string weapon = Word(part, "is");
                    return weapon switch
                    {
                        "dual wielding" => subject => subject.DualWield is bool d ? ((d != negated) ? State.Holds : State.Fails) : State.NotModelled,
                        "shield" => subject => subject.Shield is bool s ? ((s != negated) ? State.Holds : State.Fails) : State.NotModelled,
                        "two-handed" => subject => subject.TwoHanded is bool t ? ((t != negated) ? State.Holds : State.Fails) : State.NotModelled,
                        "one-handed" => subject => subject.OneHanded is bool o ? ((o != negated) ? State.Holds : State.Fails) : State.NotModelled,
                        "empty off hand" => subject => subject.OffHandEmpty is bool e ? ((e != negated) ? State.Holds : State.Fails) : State.NotModelled,
                        _ => throw new FormatException($"unknown weapon condition \"{weapon}\""),
                    };
                default:
                    throw new FormatException($"unknown condition type \"{kind}\"");
            }
        }
    }

    public static State Of(uint statId, string name, in Subject subject)
    {
        var set = ActiveConditions();
        if (statId > 0 && statId < FastStatIdLimit)
        {
            var slot = Volatile.Read(ref set.ById[statId]);
            Func<Subject, State> fn;
            if (slot is not null)
            {
                fn = string.Equals(slot.Name, name, StringComparison.Ordinal)
                    ? slot.Fn
                    : set.Parsed.GetOrAdd(name, static (id, from) => from.Resolve(id), set);
            }
            else
            {
                fn = set.Parsed.GetOrAdd(name, static (id, from) => from.Resolve(id), set);
                Volatile.Write(ref set.ById[statId], new ConditionSlot(name, fn));
            }
            return ReferenceEquals(fn, AlwaysNone) ? State.None : fn(subject);
        }
        var resolved = set.Parsed.GetOrAdd(name, static (id, from) => from.Resolve(id), set);
        return ReferenceEquals(resolved, AlwaysNone) ? State.None : resolved(subject);
    }

    public static State Of(string statId, in Subject subject)
    {
        var set = ActiveConditions();
        var fn = set.Parsed.GetOrAdd(statId, static (id, from) => from.Resolve(id), set);
        return ReferenceEquals(fn, AlwaysNone) ? State.None : fn(subject);
    }

    // Parse the immutable stat id once; the predicate still reads the live subject on every call.
    static Func<Subject, State> ParseCondition(string statId) => WithNamedState(statId, ParseKnownCondition(statId));

    static Func<Subject, State> WithNamedState(string statId, Func<Subject, State> legacy)
    {
        if (TrailingNamedState(statId) is not { } named) return legacy;
        string prefix = statId[..named.At];
        return subject =>
        {
            var known = legacy(subject);
            if (known is not State.NotModelled) return known;
            return subject.NamedConditions?.Contains(named.Suffix) == true
                && subject.Flags is { } flags && flags.TryGetValue(named.Suffix, out bool active)
                ? And(Of(prefix, subject), active ? State.Holds : State.Fails) : known;
        };
    }

    public const string MaximumFortification = "_while_at_maximum_fortification";

    static Func<Subject, State> ParseKnownCondition(string statId)
    {
        // Willowgift's native stat name uses the generic Fortify suffix, but requires maximum Fortification.
        if (statId == "attack_and_cast_speed_+%_while_you_have_fortify")
            return static subject => subject.Flags is { } flags && flags.TryGetValue(MaximumFortification, out bool active)
                ? active ? State.Holds : State.Fails : State.NotModelled;
        // Placed mines choose this modifier when they release their area damage. Keep the source available at placement.
        if (statId is "mine_area_damage_+%_if_detonated_mine_recently"
            or "local_display_trigger_level_x_smoke_cloud_on_trap_triggered"
            or "local_display_nearby_enemies_are_chilled"
            or "local_display_nearby_enemies_have_fire_exposure") return static _ => State.None;
        if (PrideStat(statId) is not null)
            return static subject => subject.Flags is { } flags && flags.TryGetValue(UsingPride, out bool active)
                ? active ? State.Holds : State.Fails : State.NotModelled;
        // Evil Eye tests the recipient of the curse; the caster need not be cursed.
        if (statId == "enemies_damage_taken_+%_while_cursed") return static _ => State.None;
        // Suppression reads this coefficient at hit time because an earlier hit can empty the shield in the same frame.
        if (statId is FullShieldSuppression or "spell_and_attack_block_chance_is_lucky_if_blocked_recently"
            || IsRecipientRule(statId)) return static _ => State.None;
        // Numbing Elixir shares an internal suffix, but per 3.29 stat_descriptions curse effect gates on any Mana Flask
        // and non-damaging ailment effect gates on any Life Flask.
        if (statId == "curse_effect_on_self_+%_while_under_effect_of_life_or_mana_flask")
            return static subject => subject.Flags is { } flags && flags.TryGetValue("_while_affected_by_a_mana_flask", out bool active)
                ? active ? State.Holds : State.Fails : State.NotModelled;
        if (statId == "non_damaging_ailment_effect_+%_on_self_while_under_effect_of_life_or_mana_flask")
            return static subject => subject.Flags is { } flags && flags.TryGetValue("_while_affected_by_a_life_flask", out bool active)
                ? active ? State.Holds : State.Fails : State.NotModelled;
        // PanelStats.WhileMoving evaluates these live against player.Walk.Moving(now); keep them intact on their own ids.
        // TotemSummonedLocked reads Sleepless Sentries on pre-summon playerStats before SummonedTotem is recorded.
        if (statId is "life_regeneration_per_minute_while_moving"
            or "life_regeneration_rate_per_minute_%_while_moving"
            or "life_regeneration_rate_per_minute_%_while_stationary"
            or "mana_regeneration_rate_+%_while_moving"
            or "mana_regeneration_rate_+%_while_stationary"
            or "has_onslaught_if_totem_summoned_recently"
            or "wither_area_of_effect_+%_every_second_while_channelling_up_to_+200%") return static _ => State.None;
        var property = EquipmentPropertyThresholdId.Match(statId);
        if (property.Success)
        {
            string prefix = statId[..property.Index];
            string propertyKey = property.Groups["slot"].Value + "_" + property.Groups["property"].Value;
            bool valid = int.TryParse(property.Groups["n"].Value, out int minimum);
            return subject => And(Of(prefix, subject), valid && subject.Value?.Invoke(propertyKey) is int actual
                ? actual >= minimum ? State.Holds : State.Fails : State.NotModelled);
        }
        var socketColor = SocketColorConditionId.Match(statId);
        if (socketColor.Success)
        {
            string prefix = statId[..socketColor.Index];
            string socketKey = $"socket_{socketColor.Groups["slot"].Value}_{socketColor.Groups["c1"].Value}_and_{socketColor.Groups["c2"].Value}";
            return subject => And(Of(prefix, subject), subject.Value?.Invoke(socketKey) is int matched
                ? matched != 0 ? State.Holds : State.Fails
                : subject.Flags is { } sFlags && sFlags.TryGetValue(socketColor.Value, out bool flagActive)
                    ? flagActive ? State.Holds : State.Fails : State.NotModelled);
        }
        var ring = RingConditionId.Match(statId);
        if (ring.Success)
        {
            string ringKey = ring.Value.StartsWith("_while_", StringComparison.Ordinal) ? ring.Value[7..] : ring.Value[4..];
            string prefix = statId[..ring.Index];
            return subject => And(Of(prefix, subject), subject.Value?.Invoke(ringKey) is int value
                ? value != 0 ? State.Holds : State.Fails : State.NotModelled);
        }
        var difference = ResourceDifferenceId.Match(statId);
        if (difference.Success)
        {
            string leftResource = difference.Groups["left"].Value, rightResource = difference.Groups["right"].Value;
            string prefix = statId[..difference.Index];
            bool valid = long.TryParse(difference.Groups["n"].Value, out long limit);
            return subject => And(Of(prefix, subject), valid
                && subject.Value?.Invoke(leftResource) is int left && subject.Value?.Invoke(rightResource) is int right
                    ? Math.Abs((long)left - right) <= limit ? State.Holds : State.Fails : State.NotModelled);
        }
        var below = BelowThresholdId.Match(statId);
        if (below.Success)
        {
            string belowAttribute = below.Groups["attr"].Value;
            string prefix = statId[..below.Index];
            bool valid = int.TryParse(below.Groups["n"].Value, out int limit);
            return subject => And(Of(prefix, subject), valid && subject.Value?.Invoke(belowAttribute) is int actual
                ? actual < limit ? State.Holds : State.Fails : State.NotModelled);
        }
        if (CandidateCatFlag(statId) is { } catFlag)
            return subject => subject.Flags is { } flags && flags.TryGetValue(catFlag, out bool active)
                ? active ? State.Holds : State.Fails : State.NotModelled;
        var collection = EquipmentCollectionId.Match(statId);
        if (collection.Success)
        {
            string prefix = statId[..collection.Index], countKey = "equipped_" + collection.Groups["kind"].Value;
            bool all = collection.Groups["mode"].Value == "all";
            return subject =>
            {
                State state = State.NotModelled;
                if (subject.Value?.Invoke(countKey) is int count)
                {
                    if (!all) state = count == 0 ? State.Holds : State.Fails;
                    else if (subject.Value("equipped_total") is int total)
                        state = total > 0 && count == total ? State.Holds : State.Fails;
                }
                return And(Of(prefix, subject), state);
            };
        }
        if (IsActiveNonVaalSkillMinionCoefficient(statId))
            return subject => subject.Amounts is { } amounts
                && amounts.ContainsKey(ActiveNonVaalSkillMinionCount) ? State.Holds : State.Fails;
        var equipment = EquipmentThresholdId.Match(statId);
        if (equipment.Success)
        {
            string prefixId = statId[..equipment.Index];
            string countKey = "equipped_" + equipment.Groups["kind"].Value;
            bool hasMinimum = int.TryParse(equipment.Groups["n"].Value, out int minimumItems);
            return subject =>
            {
                State count = hasMinimum && subject.Value?.Invoke(countKey) is int actual
                    ? actual >= minimumItems ? State.Holds : State.Fails : State.NotModelled;
                State prefix = Of(prefixId, subject);
                return And(prefix, count);
            };
        }
        var comparison = AttributeComparisonId.Match(statId);
        if (comparison.Success)
        {
            string leftKey = comparison.Groups["left"].Value;
            string rightKey = comparison.Groups["right"].Value;
            string comparisonOperator = comparison.Groups["op"].Value;
            return subject =>
            {
                int? left = subject.Value?.Invoke(leftKey);
                int? right = subject.Value?.Invoke(rightKey);
                if (left is null || right is null) return State.NotModelled;
                bool holds = comparisonOperator switch
                {
                    "higher" => left > right, "lower" => left < right, _ => left == right,
                };
                return holds ? State.Holds : State.Fails;
            };
        }
        var equippedAmount = DedicatedConsumers.Contains(statId) ? System.Text.RegularExpressions.Match.Empty : EquipmentAmountId.Match(statId);
        if (equippedAmount.Success)
        {
            string countKey = "equipped_" + equippedAmount.Groups["kind"].Value;
            string prefix = statId[..equippedAmount.Index];
            return subject => And(Of(prefix, subject),
                subject.Value?.Invoke(countKey) is not null ? State.Holds : State.NotModelled);
        }
        if (TryRecentAmount(statId, out string amountKey, out _, out _))
            return subject => subject.Amounts is { } amounts && amounts.ContainsKey(amountKey) ? State.Holds : State.NotModelled;
        if (SlotConditionSuffixes.Take(2).Any(s => statId.EndsWith(s, StringComparison.Ordinal)))
            return static subject => subject.OffHandEmpty is bool empty
                ? empty ? State.Holds : State.Fails : State.NotModelled;
        if (statId.EndsWith(MagicRingCondition, StringComparison.Ordinal))
            return static subject => subject.Value?.Invoke("magic_ring_equipped") is int rings
                ? rings > 0 ? State.Holds : State.Fails : State.NotModelled;
        if (statId.EndsWith(MagicItemCondition, StringComparison.Ordinal))
            return static subject => subject.Value?.Invoke("equipped_magic") is int magic
                ? magic > 0 ? State.Holds : State.Fails : State.NotModelled;
        if (statId.EndsWith(NormalItemCondition, StringComparison.Ordinal))
            return static subject => subject.Value?.Invoke("equipped_normal") is int normal
                ? normal > 0 ? State.Holds : State.Fails : State.NotModelled;
        if (statId.EndsWith(EquippedAxeCondition, StringComparison.Ordinal))
            return static subject => subject.Axe is bool axe
                ? axe ? State.Holds : State.Fails : State.NotModelled;
        if (statId.EndsWith(WhenInMainHand, StringComparison.Ordinal)
            || statId.EndsWith(WhileInMainHand, StringComparison.Ordinal))
            return static subject => HandSlotState(subject, "in_main_hand");
        if (statId.EndsWith(WhenInOffHand, StringComparison.Ordinal)
            || statId.EndsWith(WhileInOffHand, StringComparison.Ordinal))
            return static subject => HandSlotState(subject, "in_off_hand");
        var counted = RecentCountThreshold.Match(statId);
        if (counted.Success)
        {
            bool hasMinimum = long.TryParse(counted.Groups["n"].Value, out long minimum);
            string countKeyId = counted.Groups["mana"].Success ? SpentMana : KilledEnemy;
            return subject => hasMinimum && subject.Amounts is { } counts && counts.TryGetValue(countKeyId, out long amount)
                ? amount >= minimum ? State.Holds : State.Fails : State.NotModelled;
        }
        if (statId.Contains(DualWield, StringComparison.Ordinal))
            return static subject => subject.DualWield is bool d ? (d ? State.Holds : State.Fails) : State.NotModelled;
        if (statId.Contains(WieldingShield, StringComparison.Ordinal) ||
            statId.Contains(UsingShield, StringComparison.Ordinal) ||
            statId.Contains(HoldingShield, StringComparison.Ordinal) ||
            statId.Contains(HoldingAShield, StringComparison.Ordinal))
            return static subject => subject.Shield is bool s ? (s ? State.Holds : State.Fails) : State.NotModelled;
        if (statId.Contains(TwoHanded, StringComparison.Ordinal) ||
            statId.Contains(UsingTwoHanded, StringComparison.Ordinal))
            return static subject => subject.TwoHanded is bool t ? (t ? State.Holds : State.Fails) : State.NotModelled;
        if (statId.Contains(OneHanded, StringComparison.Ordinal) ||
            statId.Contains(UsingOneHanded, StringComparison.Ordinal))
            return static subject => subject.OneHanded is bool o ? (o ? State.Holds : State.Fails) : State.NotModelled;

        if (StateSuffix(statId) is { } stateSuffix)
        {
            string flag = stateSuffix == "_on_consecrated_ground" ? "_while_on_consecrated_ground" : stateSuffix;
            string? fallback = flag.StartsWith("_while_at_max_", StringComparison.Ordinal)
                ? "_while_at_maximum_" + flag["_while_at_max_".Length..]
                : flag == "_while_you_are_burning" ? "_while_burning" : null;
            return subject => subject.Flags is { } stateFlags
                && (stateFlags.TryGetValue(flag, out bool stateActive)
                    || fallback is not null && stateFlags.TryGetValue(fallback, out stateActive))
                ? stateActive ? State.Holds : State.Fails : State.NotModelled;
        }

        // "while affected by X": X is a buff the character may carry. Only an ordinary aura the server already runs can
        // be answered; a shrine or a league buff is a subject it does not model yet, so those stats keep their
        // previous behaviour rather than being treated as "the condition is false".
        if (TryAuraName(statId, out string family))
        {
            if (!IsModelledAura(family)) return static _ => State.NotModelled;
            return subject => subject.Auras is { } running
                ? AuraHolds(family, running) ? State.Holds : State.Fails : State.NotModelled;
        }

        // "recently": the event happened within the last four seconds. The subject carries the events that did.
        var eightSecond = RecentEightSecondsId.Match(statId);
        if (eightSecond.Success)
        {
            return subject =>
            {
                if (subject.Recent is not { } recentEight
                    || subject.KnownRecent is { } knownEight && !knownEight.Contains(Crit8Seconds)) return State.NotModelled;
                return recentEight.Contains(Crit8Seconds) ? State.Holds : State.Fails;
            };
        }
        if (TryRecentEvent(statId, out string key, out bool negated))
        {
            return subject =>
            {
                if (subject.Recent is not { } recent || subject.KnownRecent is { } known && !known.Contains(key)) return State.NotModelled;
                bool happened = recent.Contains(key);
                return (negated ? !happened : happened) ? State.Holds : State.Fails;
            };
        }

        // "if you have at least N <attribute>": compare the attribute the subject reads.
        if (TryThreshold(statId, out string attribute, out int needed))
        {
            string prefix = statId[..ThresholdId.Match(statId).Index];
            return subject => And(Of(prefix, subject), subject.Value is { } value && value(attribute) is int actual
                ? actual >= needed ? State.Holds : State.Fails : State.NotModelled);
        }

        // Per-charge coefficients and on-kill grants are ChargeEffects' and ChargeGains' already: an id naming a charge
        // type is left to them, not folded here, so the same value is not counted twice.
        if (NamesACharge(statId)) return static _ => State.NotModelled;

        // Anything else that still looks conditional is not modelled: keep it as it was, and let a caller list it.
        if (statId.Contains(WhileAffectedBy, StringComparison.Ordinal) ||
            statId.Contains(IfAffectedBy, StringComparison.Ordinal) ||
            statId.Contains("_while_", StringComparison.Ordinal) ||
            statId.Contains("_if_you_have_", StringComparison.Ordinal) ||
            statId.Contains("_if_", StringComparison.Ordinal))
            return static _ => State.NotModelled;

        return AlwaysNone;
    }

    /// <summary>Whether an id is one ChargeEffects (<c>_per_&lt;type&gt;_charge</c>) or ChargeGains
    /// (<c>add_&lt;type&gt;_charge_on_kill</c>) already owns.</summary>
    public static bool NamesACharge(string statId) =>
        PerChargeType.IsMatch(statId) || AddChargeOnKill.IsMatch(statId);

    static readonly System.Text.RegularExpressions.Regex PerChargeType =
        new(@"^(?:.*_)?(?:per|current|minimum|maximum)_(?:frenzy|power|endurance|inspiration|challenger|siphoning|brutal|absorption|affliction)_charges?", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex AddChargeOnKill =
        new(@"^add_(?:frenzy|power|endurance|inspiration|challenger|brutal|absorption)_charge_on_kill(?:_|$)", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex RecentId =
        new(@"_if_(?:you_)?(?:have_)?(?<negation>havent_|not_)?(?<phrase>[a-z_]+?)_recently(?=$|_final$|_\+%$|_%$)", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex RecentEightSecondsId =
        new(@"_if_(?:you_)?(?:have_)?crit_in_past_8_seconds$", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex RecentCountThreshold =
        new(@"_if_(?:you_have_)?(?:killed_at_least_(?<n>\d+)_enemies|(?<n>\d+)_(?<mana>mana_spent))_recently$", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex EquipmentPropertyThresholdId =
        new(@"_if_(?<slot>shield)_has_(?<n>\d+)%_(?<property>block_chance)$", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex EquipmentThresholdId =
        new(@"_if_(?<n>\d+)_(?<kind>[a-z_]+)_items$", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex EquipmentAmountId =
        new(@"_(?:(?:per|for_each)_equipped_(?<kind>[a-z_]+?)(?:_item)?|per_(?<kind>shaper)_item_equipped)$", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex EquipmentCollectionId =
        new(@"(?:_with_(?<mode>no|all)_(?<kind>[a-z_]+?)_equipped_items|_if_(?<mode>all)_(?<kind>[a-z_]+?)_items_equipped)$", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex AttributeComparisonId =
        new(@"_if_(?<left>strength|dexterity|intelligence)_(?<op>higher|lower|equal)_than_(?<right>strength|dexterity|intelligence)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex SocketColorConditionId =
        new(@"_if_(?<c1>red|green|blue|white)_and_(?<c2>red|green|blue|white)_socket_on_(?<slot>staff|main_hand_weapon|off_hand_weapon|body_armour|helmet|gloves|boots)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex RingConditionId =
        new(@"(?:_if_(?:other_ring_is_(?:shaper|elder)_item|(?:left|right)_ring_is_magic_item|in_(?:left|right)_ring_slot)|_while_in_(?:left|right)_ring_slot)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    // These table-local values describe a relationship to the source, then project onto the recipient's stats.
    public static bool SourceLocalCondition(string id) => id is "spell_chance_to_shock_frozen_enemies_%"
        or "local_display_gain_power_charge_on_spending_mana"
        or "local_display_trigger_level_x_smoke_cloud_on_trap_triggered"
        or "local_display_nearby_enemies_are_chilled"
        or "local_display_nearby_enemies_have_fire_exposure"
        || RingConditionId.IsMatch(id)
        && id.Contains("_if_other_ring_", StringComparison.Ordinal)
        || !id.StartsWith("unique_local_", StringComparison.Ordinal)
        && !id.StartsWith("local_", StringComparison.Ordinal)
        && (id.EndsWith(WhenInMainHand, StringComparison.Ordinal)
            || id.EndsWith(WhenInOffHand, StringComparison.Ordinal)
            || id.EndsWith(WhileInMainHand, StringComparison.Ordinal)
            || id.EndsWith(WhileInOffHand, StringComparison.Ordinal));

    static State HandSlotState(Subject subject, string key) =>
        subject.Value?.Invoke(key) is int active
            ? active != 0 ? State.Holds : State.Fails
            : State.NotModelled;

    static State And(State left, State right) => left is State.Fails || right is State.Fails ? State.Fails
        : left is State.NotModelled || right is State.NotModelled ? State.NotModelled
        : left is State.Holds || right is State.Holds ? State.Holds : State.None;

    static readonly System.Text.RegularExpressions.Regex RecentAmountId =
        new(@"_per_(?:(?<unit>\d+)_)?(?<event>enemy_killed|mana_spent|warcry_used|fire_hit_damage_taken)_recently(?:_up_to_(?<cap>\d+)%)?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool TryRecentAmount(string id, out string key, out long unit, out int? cap)
    {
        key = ""; unit = 1; cap = null;
        var match = RecentAmountId.Match(id);
        if (!match.Success) return false;
        if (match.Groups["unit"].Success && (!long.TryParse(match.Groups["unit"].Value, out unit) || unit <= 0)) return false;
        if (match.Groups["cap"].Success)
        {
            if (!int.TryParse(match.Groups["cap"].Value, out int maximum)) return false;
            cap = maximum;
        }
        key = match.Groups["event"].Value switch
        {
            "enemy_killed" => KilledEnemy,
            "warcry_used" => UsedWarcry,
            "fire_hit_damage_taken" => TakenFireHitDamage,
            _ => SpentMana,
        };
        return true;
    }

    public static int ApplyRecentAmount(string id, int value, in Subject subject)
    {
        if (IsActiveNonVaalSkillMinionCoefficient(id))
        {
            long minions = subject.Amounts?.GetValueOrDefault(ActiveNonVaalSkillMinionCount) ?? 0;
            return (int)Int128.Clamp((Int128)value * Math.Max(0, minions), int.MinValue, int.MaxValue);
        }
        var equipment = DedicatedConsumers.Contains(id) ? System.Text.RegularExpressions.Match.Empty : EquipmentAmountId.Match(id);
        if (equipment.Success && subject.Value?.Invoke("equipped_" + equipment.Groups["kind"].Value) is int count)
            return (int)Math.Clamp((long)value * Math.Max(0, count), int.MinValue, int.MaxValue);
        if (!TryRecentAmount(id, out string key, out long unit, out int? cap)
            || subject.Amounts is not { } amounts || !amounts.TryGetValue(key, out long total)) return value;
        Int128 scaled = (Int128)value * (Math.Max(0, total) / unit);
        if (cap is int maximum && scaled > maximum) scaled = maximum;
        return (int)Int128.Clamp(scaled, int.MinValue, int.MaxValue);
    }

    /// <summary>The event a <c>recently</c> id names, and whether the id asks for the event's absence.</summary>
    public static bool TryRecentEvent(string statId, out string key, out bool negated)
    {
        key = ""; negated = false;
        if (TryRecentCast(statId, out string spell, out int seconds))
        {
            key = CastEventKey(spell, seconds);
            return true;
        }
        var m = RecentId.Match(statId);
        if (!m.Success) return false;
        string phrase = m.Groups["phrase"].Value;
        // A "not"/"haven't" prefix negates whatever event the rest of the phrase names.
        bool phraseNegated = phrase.StartsWith("not_", StringComparison.Ordinal)
            || phrase.StartsWith("havent_", StringComparison.Ordinal);
        bool writtenNegated = m.Groups["negation"].Success ^ phraseNegated;
        string bare = phraseNegated ? phrase[(phrase.IndexOf('_') + 1)..] : phrase;
        foreach (var (p, k, tableNegated) in RecentEvents)
            if (bare == p)
            {
                key = k;
                negated = writtenNegated ^ tableNegated;
                return true;
            }
        return false;
    }

    static readonly System.Text.RegularExpressions.Regex RecentCastId =
        new(@"_if_cast_(?<spell>[a-z_]+)_in_past_(?<seconds>\d+)_seconds$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string CastEventKey(string spell, int seconds) => $"cast_{spell}_past_{seconds}_seconds";

    /// <summary>The key a "recently" condition reads for an event and a window (null or 4: the event's own key). Windows
    /// beyond 4s register through <see cref="RecentEvents.AlsoWithin"/> so future event records populate them.</summary>
    public static string RecentKey(string happening, double? seconds, out string recordedAs) =>
        RecentKeyForTable(happening, seconds, out recordedAs, collectWindows: null);

    static string RecentKeyForTable(string happening, double? seconds, out string recordedAs,
        List<(string Key, double Seconds)>? collectWindows)
    {
        recordedAs = happening;
        if (seconds is not double within || within == global::RecentEvents.WindowSeconds) return happening;
        if (happening == "crit" && within == global::RecentEvents.EightSecondWindow) return recordedAs = Crit8Seconds;
        if (happening.StartsWith("cast_", StringComparison.Ordinal) && within == Math.Round(within)
            && within is > 0 and <= int.MaxValue)
            return recordedAs = CastEventKey(happening["cast_".Length..], (int)within);
        if (collectWindows is null)
            return global::RecentEvents.AlsoWithin(happening, within);
        string derived = global::RecentEvents.WithinKey(happening, within);
        collectWindows.Add((happening, within));
        return derived;
    }

    public static bool TryRecentCast(string statId, out string spell, out int seconds)
    {
        var match = RecentCastId.Match(statId);
        spell = match.Success ? match.Groups["spell"].Value : "";
        seconds = 0;
        return match.Success && int.TryParse(match.Groups["seconds"].Value, out seconds) && seconds > 0;
    }

    static readonly System.Text.RegularExpressions.Regex ThresholdId =
        new(@"_(?:if_you_have|while(?:_you_have)?)_at_least_(?<n>\d+)_(?<attr>maximum_energy_shield|maximum_life|maximum_mana|strength|dexterity|intelligence|fortification|rage|mana|life)(?=$|_final$|_\+%$|_%$)", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex ResourceDifferenceId =
        new(@"_while_max_(?<left>life|mana|energy_shield)_(?<right>life|mana|energy_shield)_within_(?<n>\d+)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex BelowThresholdId =
        new(@"_if_below_(?<n>\d+)_(?<attr>strength|dexterity|intelligence)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The attribute and the minimum an "if you have at least N X" id asks for.</summary>
    public static bool TryThreshold(string statId, out string attribute, out int needed)
    {
        attribute = ""; needed = 0;
        var m = ThresholdId.Match(statId);
        if (!m.Success || !int.TryParse(m.Groups["n"].Value, out needed)) return false;
        attribute = m.Groups["attr"].Value switch
        {
            "strength" => "strength", "dexterity" => "dexterity", "intelligence" => "intelligence",
            "fortification" => "fortification",
            "rage" => "rage", "mana" or "maximum_mana" => "mana", "life" or "maximum_life" => "life",
            "maximum_energy_shield" => "energy_shield",
            _ => "",
        };
        return attribute.Length > 0;
    }

    /// <summary>The subject a <c>while_affected_by_X</c> / <c>if_affected_by_X</c> stat names, without its qualifiers.</summary>
    public static bool TryAuraName(string statId, out string family)
    {
        family = "";
        int at = -1, skip = 0;
        foreach (string prefix in AuraConditions)
        {
            at = statId.IndexOf(prefix, StringComparison.Ordinal);
            if (at < 0) continue;
            skip = prefix.Length;
            break;
        }
        if (at < 0) return false;
        family = statId[(at + skip)..];
        foreach (string unit in TrailingUnits)
            if (family.EndsWith(unit, StringComparison.Ordinal))
            {
                family = family[..^unit.Length];
                break;
            }
        return family.Length > 0;
    }

    /// <summary>Whether the named family holds: an exact name, or an <c>X_and_Y</c> list where all must hold.</summary>
    public static bool AuraHolds(string family, IReadOnlySet<string> running)
    {
        var parts = family.Split("_and_", StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        foreach (var part in parts) if (!running.Contains(part)) return false;
        return true;
    }

    /// <summary>Every aura family name the given client state is running, as the stat ids spell them.</summary>
    public static readonly ConcurrentDictionary<string, IReadOnlySet<string>> Cache = new();

    /// <summary>The ordinary auras a stat id can name, lower-cased as the ids spell them. This is the server's own
    /// ordinary aura set (<c>AuraCatalog</c>), so a name outside it is a subject nothing models yet.</summary>
    static readonly HashSet<string> ModelledAuras = new(StringComparer.Ordinal)
    {
        "clarity", "vitality", "precision", "haste", "determination", "grace", "discipline",
        "anger", "hatred", "wrath", "zealotry", "malevolence", "envy", "pride",
        "cat_aspect",
        "vulnerability",
        "purity_of_elements", "purity_of_fire", "purity_of_ice", "purity_of_lightning",
        "a_herald", "herald_of_ash", "herald_of_ice", "herald_of_thunder", "herald_of_purity", "herald_of_agony",
        "herald_of_the_breach",
    };

    /// <summary>Whether every name in a <c>X_and_Y</c> family is an aura the server runs.</summary>
    public static bool IsModelledAura(string family) =>
        family.Split("_and_", StringSplitOptions.RemoveEmptyEntries).All(p => ModelledAuras.Contains(p));

    static readonly Dictionary<string, uint> ModelledAuraBits = new(StringComparer.Ordinal)
    {
        ["clarity"] = 1u << 0, ["vitality"] = 1u << 1, ["precision"] = 1u << 2, ["haste"] = 1u << 3,
        ["determination"] = 1u << 4, ["grace"] = 1u << 5, ["discipline"] = 1u << 6,
        ["anger"] = 1u << 7, ["hatred"] = 1u << 8, ["wrath"] = 1u << 9, ["zealotry"] = 1u << 10,
        ["malevolence"] = 1u << 11, ["envy"] = 1u << 12, ["pride"] = 1u << 13,
        ["cat_aspect"] = 1u << 14,
        ["vulnerability"] = 1u << 15,
        ["purity_of_elements"] = 1u << 16, ["purity_of_fire"] = 1u << 17, ["purity_of_ice"] = 1u << 18, ["purity_of_lightning"] = 1u << 19,
        ["a_herald"] = 1u << 20, ["herald_of_ash"] = 1u << 21, ["herald_of_ice"] = 1u << 22,
        ["herald_of_thunder"] = 1u << 23, ["herald_of_purity"] = 1u << 24, ["herald_of_agony"] = 1u << 25,
        ["herald_of_the_breach"] = 1u << 26,
    };
    const uint AHeraldBit = 1u << 20;
    public const uint VulnerabilityAuraBit = 1u << 15;
    static readonly ConcurrentDictionary<string, string?> StatNamesByEffectId = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, uint> AuraBitsByEffectId = new(StringComparer.Ordinal);

    /// <summary>Bitmask of modelled aura names contributed by <paramref name="effectId"/> (including <c>a_herald</c> for heralds).</summary>
    public static uint AuraBitOfEffect(string effectId)
    {
        if (string.IsNullOrEmpty(effectId)) return 0;
        if (AuraBitsByEffectId.TryGetValue(effectId, out uint bits)) return bits;
        string? name = StatNameOf(effectId);
        uint computed = name is not null && ModelledAuraBits.TryGetValue(name, out uint b)
            ? (name.StartsWith("herald_of_", StringComparison.Ordinal) ? b | AHeraldBit : b)
            : 0u;
        return AuraBitsByEffectId.GetOrAdd(effectId, computed);
    }

    public static uint AuraMaskOf(IReadOnlySet<string> auras)
    {
        uint mask = 0;
        foreach (string name in auras)
            if (ModelledAuraBits.TryGetValue(name, out uint bit)) mask |= bit;
        return mask;
    }

    /// <summary>The stat-id spelling of an aura the server runs, from an <c>AuraCatalog</c> effect id ("Grace" → "grace").
    /// Null when it is not an ordinary aura this build knows.</summary>
    public static string? StatNameOf(string effectId)
    {
        if (string.IsNullOrEmpty(effectId)) return null;
        if (StatNamesByEffectId.TryGetValue(effectId, out string? cached)) return cached;
        string family = AuraCatalog.Family(effectId);
        var snake = new System.Text.StringBuilder(family.Length + 4);
        foreach (char c in family)
        {
            if (char.IsUpper(c) && snake.Length > 0) snake.Append('_');
            snake.Append(char.ToLowerInvariant(c));
        }
        string name = snake.ToString();
        string? resolved = ModelledAuras.Contains(name) ? name : null;
        return StatNamesByEffectId.GetOrAdd(effectId, resolved);
    }

    static string? CandidateCatFlag(string statId)
    {
        foreach (var (flag, tokens) in new[]
        {
            ("has_cat_aspect", new[] { "_while_you_have_cat_aspect", "_while_have_cat_aspect",
                "_if_you_have_cat_aspect", "_while_affected_by_cat_aspect", "_if_affected_by_cat_aspect" }),
            ("has_cats_stealth", new[] { "_while_you_have_cats_stealth", "_while_have_cats_stealth",
                "_if_you_have_cats_stealth", "_while_affected_by_cats_stealth", "_if_affected_by_cats_stealth",
                "_while_you_have_cat_stealth" }),
            ("has_cats_agility", new[] { "_while_you_have_cats_agility", "_while_have_cats_agility",
                "_if_you_have_cats_agility", "_while_affected_by_cats_agility", "_if_affected_by_cats_agility" }),
        })
            if (statId == flag || tokens.Any(token => EndsWithCondition(statId, token)))
                return flag;
        return null;
    }

    /// <summary>Builds the aura set a stat's <c>while_affected_by_X</c> is answered from: every ordinary aura the given
    /// names cover, in stat-id spelling.</summary>
    public static IReadOnlySet<string> AuraSet(IEnumerable<string> effectIds)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in effectIds)
            if (StatNameOf(id) is { } name)
            {
                set.Add(name);
                if (name.StartsWith("herald_of_", StringComparison.Ordinal)) set.Add("a_herald");
            }
        return set;
    }

    public const string ActiveNonVaalSkillMinionCount = "active_non_vaal_skill_minion_count";
    const string AllResistancesPerActiveNonVaalMinion =
        "all_resistances_%_per_active_minion_not_from_vaal_skills";
    const string GlobalDefencesPerActiveNonVaalMinion =
        "global_defences_+%_per_active_minion_not_from_vaal_skills";

    public static bool IsActiveNonVaalSkillMinionCoefficient(string id) =>
        id is AllResistancesPerActiveNonVaalMinion or GlobalDefencesPerActiveNonVaalMinion;

    /// <summary>What a caller can answer about the character a stat is being summed for. Null fields are unknown.</summary>
    public readonly record struct Subject(
        bool? DualWield = null, bool? Shield = null, bool? TwoHanded = null, bool? OneHanded = null,
        bool? OffHandEmpty = null, bool? Axe = null,
        IReadOnlySet<string>? Auras = null,
        IReadOnlySet<string>? Recent = null,
        Func<string, int?>? Value = null,
        IReadOnlySet<string>? KnownRecent = null,
        IReadOnlyDictionary<string, bool>? Flags = null,
        IReadOnlyDictionary<string, long>? Amounts = null,
        Func<Item, string, int?>? ItemValue = null,
        IReadOnlySet<string>? NamedConditions = null,
        IReadOnlyCollection<Item>? InfluencedEquipment = null,
        Func<string, bool>? DeferFold = null)
    {
        /// <summary>Nothing known: every condition is NotModelled and no stat changes.</summary>
        public static Subject Unknown => new();
    }
}
