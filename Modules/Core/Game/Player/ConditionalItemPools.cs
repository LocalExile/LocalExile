using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    public static void SetWeaponConditionFlags(Dictionary<string, bool> flags, WeaponProfile weapons)
    {
        flags["_while_unarmed"] = weapons.Unarmed;
        flags["_while_wielding_staff"] = weapons.Staff;
        flags["_while_holding_staff"] = weapons.Staff;
        flags["_while_wielding_sword"] = weapons.Sword;
        flags["_while_wielding_bow"] = weapons.Bow;
        flags["_while_holding_bow"] = weapons.Bow;
        flags["_while_wielding_wand"] = weapons.Wand;
        flags["_while_wielding_mace_sceptre_staff"] = weapons.Mace || weapons.Staff;
    }

    const string NearbyRareOrUniqueFlag = "_if_rare_or_unique_enemy_nearby";

    public readonly record struct LifeReservationConditionSnapshot(int MaximumLife, int EfficiencyPct,
        int? ItemPercentOverride, int AdditionalSkillReserved, AuraCatalog.Aura[] Auras)
    {
        public LifeReservation.Value WithItemPercent(int itemPercent) =>
            LifeReservation.FromInputs(MaximumLife, itemPercent, EfficiencyPct, Auras, AdditionalSkillReserved);
    }

    public static IReadOnlyDictionary<string, bool> ItemConditionFlags(Player player, double now,
        IEnumerable<Item>? activeItems = null) =>
        ItemConditionFlags(player, now, activeItems, out _);

    public static IReadOnlyDictionary<string, bool> ItemConditionFlags(Player player, double now,
        IEnumerable<Item>? activeItems, out LifeReservationConditionSnapshot reservationSnapshot) =>
        ItemConditionFlags(player, now, activeItems, out reservationSnapshot, now, null, out _);

    static IReadOnlyDictionary<string, bool> ItemConditionFlags(Player player, double now,
        IEnumerable<Item>? activeItems, out LifeReservationConditionSnapshot reservationSnapshot, double wardNow,
        IReadOnlySet<string>? recent, out ElusiveQualification? elusive)
    {
        // The active items are worked out once: every check below would otherwise ask each worn item again.
        var equipment = EquipmentForStats(player);
        var active = activeItems as Item[] ?? activeItems?.ToArray() ?? equipment
            .Where(e => !IsInactive(player, e.Item.Id)).Select(e => e.Item.Item).ToArray();
        activeItems = active;
        var ailments = player.ElementalAilments.Snapshot(now);
        bool frozen = ailments.Freeze || VaalArcticArmourActive(player, now);
        var leech = LeechOf(player).Active(now);
        bool moving = player.Walk.Moving(now), alive = player.PlayerLife > 0;
        var lifeReservation = LifeReservationForConditions(player, activeItems, out reservationSnapshot);
        long manaRequired = (long)AuraCatalog.RequiredMana(player.Pools, player.Auras.Values)
            + PetrifiedBlood.RequiredMana(player.Pools, player.PetrifiedBlood)
            + PlacedSkills.Reserved(player.Pools, player.Placed.All.Values, false)
            + CooldownTriggerReservation(player, life: false);
        int manaReserved = (int)Math.Min(player.Pools.Mana, Math.Min(int.MaxValue, manaRequired));
        recent ??= player.RecentEvents.SnapshotUntracked(now);
        var lowLifeSources = SelfCurseConditionInputs(player, activeItems, conditionTime: now, recent: recent);
        bool lowLife = alive && CriticalOnLowLife(player, lowLifeSources);
        var physicalAegis = PhysicalAegisStatus(player, now);
        string stance = StanceCatalog.Selected(player.Auras.Values);
        bool blood = stance == StanceCatalog.BloodSelection, sand = stance == StanceCatalog.SandSelection;
        bool changedStance = player.RecentEvents.Happened(StatConditions.ChangedStance, now);
        bool catAspect = CatAspectRootActiveLocked(player);
        bool catsStealth = catAspect && player.Reservations.Cat == ReservationState.CatPhase.Stealth;
        bool catsAgility = catAspect && player.Reservations.Cat == ReservationState.CatPhase.Agility;
        var fortification = EvaluateFortificationLocked(player, now, lowLifeSources).Value;
        var cache = ItemFlagsOf.GetOrCreateValue(player);
        var flags = cache.Rent();
        flags[RecentSavageHitItemFlag] = alive && !player.Closed && !player.LeavingArea
            && player.RecentEvents.Happened(StatConditions.TakenSavageHit, now);
        flags[RecentlyDamagedByHitItemFlag] = alive && !player.Closed && !player.LeavingArea
            && player.RecentEvents.Happened(DamagedByHitEvent, now);
        flags["_while_on_full_life"] = CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, lowLifeSources);
        flags["_while_on_low_life"] = lowLife;
        flags["_while_not_low_life"] = alive && !lowLife;
        flags["_while_not_on_low_life"] = alive && !lowLife;
        // Without a Mana pool (Blood Magic) the player is neither on full nor on low Mana.
        flags["_while_on_full_mana"] = alive && player.Pools.Mana > 0 && player.PlayerMana >= player.Pools.Mana;
        flags["_while_no_life_is_reserved"] = lifeReservation.Reserved == 0;
        flags["_while_no_mana_reserved"] = manaReserved == 0;
        flags["_while_on_low_mana"] = alive && player.Pools.Mana > 0 && (long)player.PlayerMana * 2 <= player.Pools.Mana;
        flags["_while_not_low_mana"] = alive && (player.Pools.Mana == 0 || (long)player.PlayerMana * 2 > player.Pools.Mana);
        flags["_while_not_on_low_mana"] = alive && (player.Pools.Mana == 0 || (long)player.PlayerMana * 2 > player.Pools.Mana);
        flags["_while_on_full_energy_shield"] = alive && player.EnergyShield.Full;
        flags["_while_es_full"] = alive && player.EnergyShield.Full;
        flags["_on_full_energy_shield"] = alive && player.EnergyShield.Full;
        flags["_while_no_energy_shield"] = player.EnergyShield.Current == 0;
        flags["_when_currently_has_no_energy_shield"] = player.EnergyShield.Current == 0;
        flags["_while_dead"] = !alive;
        flags[HaveEnergyShieldCondition] = alive && player.EnergyShield.Current > 0;
        flags["_while_moving"] = moving;
        flags["_while_stationary"] = !moving;
        flags["_while_not_moving"] = !moving;
        flags["_while_phasing"] = player.IsPhasing;
        flags[DuringSoulGainPrevention] = alive && player.VaalPreventionUntil > VaalResourceTime(player);
        flags["_while_affected_by_elusive"] = player.IsElusive;
        flags["_while_elusive"] = player.IsElusive;
        flags["_while_you_have_elusive"] = player.IsElusive;
        flags["_while_not_ignited_frozen_shocked"] = !ailments.Ignite && !frozen && ailments.Shock == 0;
        flags["_while_ignited"] = ailments.Ignite;
        flags["_while_you_are_ignited"] = ailments.Ignite;
        flags[BurningItemCondition] = alive && (ailments.Ignite
            || player.RighteousFire is { } rf && RighteousFireOwnerCurrentLocked(player, rf)
            || FlameTouchedActive(player));
        flags["_while_chilled"] = ailments.Chill > 0;
        flags["_while_chilled_or_frozen"] = ailments.Chill > 0 || frozen;
        flags["_while_frozen"] = frozen;
        flags["_while_shocked"] = ailments.Shock > 0;
        flags["_while_do_not_have_iron_reflexes"] = lowLifeSources.GetValueOrDefault(Stat.KeystoneIronReflexes) == 0;
        flags["_while_blinded"] = alive && player.ResourceEffectsState is ResourceEffectsState blindOwner
            && ResourceEffectsCurrent(player, blindOwner) && blindOwner.PlayerBlind.Read(now).Less > 0;
        flags["_while_fortified"] = fortification.Current > 0;
        flags[StatConditions.MaximumFortification] = fortification.Maximum > 0 && fortification.Current == fortification.Maximum;
        flags["_while_life_leeching"] = alive && leech.Life;
        flags["_while_mana_leeching"] = alive && leech.Mana;
        flags["_while_energy_shield_leeching"] = alive && leech.EnergyShield;
        flags["_while_leeching_energy_shield"] = alive && leech.EnergyShield;
        flags["_while_es_leeching"] = alive && leech.EnergyShield;
        flags["_while_leeching"] = alive && (leech.Life || leech.Mana || leech.EnergyShield);
        var gear = cache.EquipmentFlags(equipment, active, ItemsFor(player));
        foreach (var (key, value) in gear.Rings) flags[key] = value;
        flags["_while_you_have_fortify"] = flags["_while_fortified"];
        flags[StatConditions.UsingPride] = reservationSnapshot.Auras.Any(static aura => aura.EffectId == "Pride");
        int pStr = player.Pools.Strength, pDex = player.Pools.Dexterity, pInt = player.Pools.Intelligence;
        int topAttr = Math.Max(pStr, Math.Max(pDex, pInt));
        int secondAttr = pStr == topAttr ? Math.Max(pDex, pInt) : pDex == topAttr ? Math.Max(pStr, pInt) : Math.Max(pStr, pDex);
        flags["_while_two_highest_attributes_equal"] = topAttr > 0 && topAttr == secondAttr;
        // The uniques spell the life/mana states with "when"; the same state answers both keys.
        foreach (var (when, whileKey) in WhenFlags) flags[when] = flags[whileKey];
        SetWeaponConditionFlags(flags, WeaponProfileFor(player));
        bool utilityFlask = (player.UtilityFlaskEffects.ActiveAt(now)
                || HasMagebloodActiveFlask(player, lowLifeSources))
            && !UtilityFlasksDisabled(player, lowLifeSources);
        var recoveryFlasks = player.FlaskEffects.CategoriesAt(now);
        bool flask = recoveryFlasks.Any || utilityFlask;
        flags["_while_using_flask"] = flags["_during_flask_effect"] = flags[StatConditions.DuringAnyFlaskEffect] = flask;
        flags["_if_affected_by_no_flasks"] = !flask;
        flags["_while_affected_by_a_mana_flask"] = alive && recoveryFlasks.Mana;
        flags["_while_under_effect_of_life_or_mana_flask"] = alive && (recoveryFlasks.Life || recoveryFlasks.Mana);
        flags["_while_affected_by_a_life_flask"] = alive && recoveryFlasks.Life;
        // The raw gear snapshot already collected above retains each nearby modifier under its original id.
        if (lowLifeSources.ContainsKey(Stat.AttackSpeedPlusPctIfRareOrUniqueEnemyNearby)
            || lowLifeSources.ContainsKey(Stat.CriticalStrikeMultiplierPlusIfRareOrUniqueEnemyNearby)
            || lowLifeSources.ContainsKey(Stat.EnergyShieldRegenerationRatePerMinuteIfRareOrUniqueEnemyNearby))
            flags[NearbyRareOrUniqueFlag] = alive && RareOrUniqueForStatSnapshot(player, now);
        flags["_while_bleeding"] = player.IncomingAilments.Bleeding(now);
        flags["_while_poisoned"] = player.IncomingAilments.PoisonStacks(now) > 0;
        flags["_while_on_consecrated_ground"] = player.FlaskGrounds.Consecrated;
        bool hasWard = alive && player.Ward.Maximum > 0;
        bool brokenWard = player.Ward.Broken && wardNow < player.Ward.RestoresAt;
        flags[BrokenWardItemFlag] = hasWard && brokenWard;
        flags[UnbrokenWardItemFlag] = hasWard && !brokenWard;
        flags["_on_consecrated_ground"] = player.FlaskGrounds.Consecrated;
        bool onslaught = HasIndependentOnslaught(player);
        flags["independent_onslaught"] = onslaught;
        // "while a Pinnacle Boss is in your Presence": the monster scan behind this flag ran on every
        // item-stat lookup (~450 a second in a fight), so work it out only when a worn item carries a mod
        // with the condition stat (LocalInfluenceModRequiresCelestialBossPresence, Stats 15802). The
        // per-item answer is remembered by reference (ItemModStats.LocalValue), so repeat lookups pay
        // only a cache hit per worn item. Otherwise the flag stays absent, which ItemModStats reads as
        // the mod counting as before — and no such mod is worn anyway. The flag rides the stat-sum cache
        // key, so a pinnacle boss entering or leaving presence recomputes the sources.
        var (hasCelestialPresence, hasUniquePresence) = WornPresenceMods(player, activeItems);
        if (hasCelestialPresence)
            flags[StatConditions.CelestialBossInPresence] = alive && CelestialBossInPresenceLocked(player, now);
        if (hasUniquePresence)
            flags[StatConditions.UniqueEnemyInPresence] = alive && UniqueInPresenceForStatSnapshot(player, now);
        flags["_while_onslaught_is_active"] = onslaught;
        flags["_while_have_onslaught"] = onslaught;
        flags["_during_onslaught"] = onslaught;
        flags["_during_life_flask_effect"] = alive && recoveryFlasks.Life;
        // ChannelSkill also hands ordinary casts and placements to the action dispatcher.
        // The payment check here reads combat state only. Skill qualification itself builds item stats.
        bool channelling = player.PaidChannel is { } payment && ChannelPaymentActionCurrent(player, payment, now);
        flags["_while_channelling"] = channelling;
        flags["_while_not_channelling"] = !channelling;
        flags["_while_you_have_active_physical_aegis"] = physicalAegis.Active;
        flags["_while_you_have_depleted_physical_aegis"] = physicalAegis.Depleted;
        bool unhinged = alive && Unhinged(player);
        flags["_while_unhinged"] = unhinged;
        flags["_while_not_unhinged"] = alive && !unhinged;
        flags["_if_you_have_beast_minion"] = HasSourceValidBeastMinion(player);
        flags["_if_golem_summoned_in_past_8_seconds"] =
            GolemSummonedInPastEightSeconds(player, AreaTime(player));
        flags["_if_havent_summoned_totem_in_past_2_seconds"] =
            !player.RecentEvents.Happened(TotemSummonedInPastTwoSeconds, now);
        flags["_in_blood_stance"] = flags["_while_in_blood_stance"] = blood;
        flags["_in_sand_stance"] = flags["_while_in_sand_stance"] = sand;
        flags["_if_changed_stance_recently"] = flags["_while_changed_stance_recently"] = changedStance;
        flags["has_cat_aspect"] = catAspect;
        bool cursedByVulnerability = lowLifeSources.GetValueOrDefault(Stat.CursedByVulnerability) != 0;
        bool cursed = alive && PlayerIsCursed(player, lowLifeSources, now, cursedByVulnerability);
        flags["cursed_by_vulnerability"] = cursedByVulnerability;
        flags["_while_cursed"] = cursed;
        flags["_while_not_cursed"] = alive && !cursed;
        flags["has_cats_stealth"] = catsStealth;
        flags["has_cats_agility"] = catsAgility;
        bool focused = FocusActive(player);
        flags["_while_focused"] = focused;
        flags["_during_focus"] = focused;
        flags["_while_you_have_cat_aspect"] = catAspect;
        flags["_while_have_cat_aspect"] = catAspect;
        flags["_if_you_have_cat_aspect"] = catAspect;
        flags["_while_you_have_cats_stealth"] = catsStealth;
        flags["_while_have_cats_stealth"] = catsStealth;
        flags["_if_you_have_cats_stealth"] = catsStealth;
        flags["_while_you_have_cat_stealth"] = catsStealth;
        flags["_while_you_have_cats_agility"] = catsAgility;
        flags["_while_have_cats_agility"] = catsAgility;
        flags["_if_you_have_cats_agility"] = catsAgility;
        var charges = ChargesOf(player);
        Func<uint, int> observed = charges.ObservedStat;   // one delegate for the three types
        foreach (var type in Charges.Types)
        {
            var limits = charges.Limits(type);
            SetChargeConditionFlags(flags, type, charges.Effective(type), limits.Minimum, limits.Maximum,
                charges.Converted(type), alive, ChargeScaling.CountsAsMaximum(type, observed));
        }
        foreach (var (key, value) in gear.Conditions) flags[key] = value;
        var avatarFlags = RequalifyAvatarOfFire(player, RequalifyElusive(player,
            RequalifyHerEmbrace(player, flags, activeItems, lowLifeSources), lowLifeSources, activeItems, out elusive), lowLifeSources, activeItems);
        var result = RequalifySourcePhasing(player, avatarFlags, lowLifeSources, recent,
            StatConditions.AuraSet(AffectingAuras(player).Select(a => a.EffectId)), now);
        return result is ConditionFlags own ? cache.Seal(own) : result;
    }

    /// <summary>The flags one lookup builds (ItemConditionFlags): its requalifying steps set theirs in it while it is open,
    /// instead of each copying all ~170 (8 MB a second of a busy instance's 40, PerfBench busy 2026-11-20).</summary>
    static readonly (string When, string While)[] WhenFlags = [.. new[] { "_on_full_life", "_on_low_life", "_not_on_low_life",
        "_on_full_mana", "_on_low_mana" }.Select(state => ("_when" + state, "_while" + state))];

    static readonly RuleTable<Player, ItemFlagCache> ItemFlagsOf = new();

    sealed record EquipmentFlagsSnapshot(ItemCatalog Catalog, long Revision, (byte Row, Item Item)[] Equipment,
        Item[] Active, KeyValuePair<string, bool>[] Rings, KeyValuePair<string, bool>[] Conditions)
    {
        public bool Matches(IReadOnlyList<(byte Row, InventoryItem Item)> equipment, Item[] active, ItemCatalog catalog)
        {
            if (!ReferenceEquals(Catalog, catalog) || Revision != catalog.Revision
                || Equipment.Length != equipment.Count || Active.Length != active.Length) return false;
            for (int i = 0; i < active.Length; i++)
                if (!ReferenceEquals(Active[i], active[i])) return false;
            for (int i = 0; i < equipment.Count; i++)
                if (Equipment[i].Row != equipment[i].Row || !ReferenceEquals(Equipment[i].Item, equipment[i].Item.Item))
                    return false;
            return true;
        }
    }

    // Only pure equipment facts can skip evaluation. Timer, charge and resource checks still run on every lookup.
    sealed class ItemFlagCache
    {
        volatile EquipmentFlagsSnapshot? gear;
        volatile ConditionFlags? published;
        ConditionFlags? spare;

        public EquipmentFlagsSnapshot EquipmentFlags(IReadOnlyList<(byte Row, InventoryItem Item)> equipment,
            Item[] active, ItemCatalog catalog)
        {
            if (gear is { } previous && previous.Matches(equipment, active, catalog)) return previous;
            return gear = new(catalog, catalog.Revision, [.. equipment.Select(e => (e.Row, e.Item.Item))], [.. active],
                [.. ConditionalRings(equipment, active, catalog.Mods).Flags],
                [.. QualifiedEquipmentItemFlags(new ConditionFlags(), equipment, catalog, active)]);
        }

        public ConditionFlags Rent() => Interlocked.Exchange(ref spare, null) ?? new();

        // Published maps can outlive this lookup. Recycle only a duplicate that never escaped, even on reentry.
        public ConditionFlags Seal(ConditionFlags next)
        {
            if (published is { } previous && SameFlags(previous, next))
            {
                next.Clear();
                Interlocked.Exchange(ref spare, next);
                return previous;
            }
            next.Open = false;
            return published = next;
        }

        static bool SameFlags(ConditionFlags previous, ConditionFlags next)
        {
            if (previous.Count != next.Count) return false;
            var prior = previous.GetEnumerator();
            foreach (var pair in next)
                if (!prior.MoveNext() || pair.Key != prior.Current.Key || pair.Value != prior.Current.Value) return false;
            return true;
        }
    }

    sealed class ConditionFlags() : Dictionary<string, bool>(256)
    {
        public bool Open = true;
    }

    /// <summary>The flags with these values: the open map being built, set in place; any other the same map when it already
    /// has them, else a copy (a caller may keep the map it passed).</summary>
    static IReadOnlyDictionary<string, bool> WithFlags(IReadOnlyDictionary<string, bool> flags, params ReadOnlySpan<(string Key, bool Value)> changes)
    {
        if (flags is ConditionFlags { Open: true } building)
        {
            foreach (var (key, value) in changes) building[key] = value;
            return building;
        }
        var recorded = flags as ReadFlags;
        Dictionary<string, bool>? copy = null;
        foreach (var (key, value) in changes)
        {
            if (copy is not null) { copy[key] = value; continue; }
            bool same = recorded is not null
                ? recorded.TryGetValueUnrecorded(key, out bool had) && had == value
                : flags.TryGetValue(key, out had) && had == value;
            if (!same) (copy = recorded is not null ? recorded.CopyUnrecorded() : new(flags))[key] = value;
        }
        return copy ?? flags;
    }

    // Qualification can change the active item set after the coherent condition snapshot. Recompute only the
    // reservation predicate from that set and the captured pool/aura inputs; never re-read a timer or expiry owner.
    public static IReadOnlyDictionary<string, bool> RequalifyLifeReservation(
        IReadOnlyDictionary<string, bool> captured, Player player, IEnumerable<Item> activeItems,
        LifeReservationConditionSnapshot snapshot)
    {
        int itemPercent = snapshot.ItemPercentOverride
            ?? ItemReservationPercent(player, activeItems);
        var flags = new Dictionary<string, bool>(captured)
        {
            ["_while_no_life_is_reserved"] = snapshot.WithItemPercent(itemPercent).Reserved == 0,
        };
        return flags;
    }

    static LifeReservation.Value LifeReservationForConditions(Player player, IEnumerable<Item>? activeItems,
        out LifeReservationConditionSnapshot snapshot)
    {
        int? itemPercentOverride = null;
        int itemPercent = itemPercentOverride ?? ItemReservationPercent(player, activeItems);
        int maximumLife = (int)Math.Min(int.MaxValue, player.Pools.Life);
        int efficiency = player.Pools.LifeReservationEfficiencyPct;
        var auras = player.Auras.Values.ToArray();
        int additionalSkillReserved = AdditionalLifeReservation(player);
        snapshot = new(maximumLife, efficiency, itemPercentOverride, additionalSkillReserved, auras);
        return LifeReservation.FromInputs(maximumLife, itemPercent, efficiency, auras, additionalSkillReserved);
    }

    static int ItemReservationPercent(Player player, IEnumerable<Item>? activeItems)
    {
        var active = activeItems?.ToArray() ?? EquipmentForStats(player)
            .Where(e => !IsInactive(player, e.Item.Id)).Select(e => e.Item.Item).ToArray();
        return WornItemSum(player, active).GetValueOrDefault(LifeReservation.ItemPercentStat);
    }

    // A named event is answerable only when a production commit records it. Other mechanics retain their dedicated
    // stat id until their owning subsystem supplies the event; an absent unsupported event is not evidence of false.
    // Each entry needs a production Record call; the slice that adds an event's recorder adds it here, never earlier.
    public static readonly IReadOnlySet<string> TrackedItemRecentEvents = new LiveTrackedRecentEvents();

    sealed class LiveTrackedRecentEvents : IReadOnlySet<string>
    {
        public int Count => _trackedRecentEvents.Count;
        public bool Contains(string item) => _trackedRecentEvents.Contains(item) || EffectRules.HasRememberedEvent(item);
        public bool IsProperSubsetOf(IEnumerable<string> other) => _trackedRecentEvents.IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<string> other) => _trackedRecentEvents.IsProperSupersetOf(other);
        public bool IsSubsetOf(IEnumerable<string> other) => _trackedRecentEvents.IsSubsetOf(other);
        public bool IsSupersetOf(IEnumerable<string> other) => _trackedRecentEvents.IsSupersetOf(other);
        public bool Overlaps(IEnumerable<string> other) => _trackedRecentEvents.Overlaps(other);
        public bool SetEquals(IEnumerable<string> other) => _trackedRecentEvents.SetEquals(other);
        public IEnumerator<string> GetEnumerator() => _trackedRecentEvents.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    static readonly IReadOnlySet<string> _trackedRecentEvents = new HashSet<string>(TrackedCurseCastEvents())
    {
        StatConditions.HitEnemy, StatConditions.KilledEnemy, StatConditions.KilledCursedEnemy,
        StatConditions.Crit, StatConditions.BeenHit,
        StatConditions.Blocked, StatConditions.BlockedAttack, StatConditions.BlockedSpell, StatConditions.BlockedStun,
        StatConditions.SuppressedSpell, StatConditions.TakenSavageHit, StatConditions.BeenStunned,
        StatConditions.BeenFrozen,
        StatConditions.FrozeEnemy, StatConditions.ChilledEnemy, StatConditions.ShockedEnemy, StatConditions.IgnitedEnemy,
        StatConditions.PlacedTrapOrMine,
        StatConditions.ShatteredEnemy, StatConditions.UsedWarcry, StatConditions.ConsumedCorpse, StatConditions.TauntedEnemy,
        // Accepted-use, mana, flask, stance and charge recorders.
        StatConditions.SpentMana, StatConditions.UsedSkill, StatConditions.UsedAttack, StatConditions.CastSpell, StatConditions.LinkedTarget,
        StatConditions.UsedMovementSkill, StatConditions.UsedDash,
        StatConditions.UsedFireSkill, StatConditions.UsedColdSkill, StatConditions.UsedVaalSkill, StatConditions.UsedRetaliation,
        StatConditions.UsedRubyFlask, StatConditions.UsedSapphireFlask, StatConditions.UsedTopazFlask,
        StatConditions.UsedAmethystFlask, StatConditions.UsedLifeFlask, StatConditions.ChangedStance,
        StatConditions.GainedFrenzyCharge, StatConditions.GainedPowerCharge, StatConditions.GainedEnduranceCharge,
        // Hit outcomes (RecordHit/RecordCriticalOutcome), mine detonation; the curse casts come from the constructor.
        StatConditions.NonCrit, StatConditions.Crit8Seconds, StatConditions.DetonatedMine,
        StatConditions.OwnedMinionDied, StatConditions.UsedMinionSkill, StatConditions.SpentLife, StatConditions.CritWithHerald,
        StatConditions.SummonedTotem, StatConditions.TakenDamage, StatConditions.TakenSpellDamage,
        StatConditions.CastSpell, StatConditions.Attacked, StatConditions.Impaled,
        StatConditions.InflictedExposure, StatConditions.StunnedEnemy, StatConditions.CastMarkSpell,
        StatConditions.HitWithClaw, StatConditions.HitWithMainHandWeapon, StatConditions.HitWithOffHandWeapon,
        StatConditions.CritWithTwoHandedMeleeWeapon, StatConditions.StunnedWithTwoHandedMeleeWeapon,
        StatConditions.BeenIgnited, StatConditions.BeenShocked,
        StatConditions.EnergyShieldRechargeStarted, StatConditions.Culled,
        StatConditions.BledEnemy, StatConditions.PoisonedEnemy,
        StatConditions.ScorchedEnemy, StatConditions.BrittleEnemy, StatConditions.SappedEnemy,
    };

    internal static bool PlayerIsCursed(Player player, IReadOnlyDictionary<uint, int> curseInputs, double now,
        bool cursedByVulnerability)
    {
        if (player.PlayerLife == 0) return false;
        if (cursedByVulnerability) return true;
        if (DebuffsOf.TryGetValue(player, out var set))
        {
            lock (set)
            {
                if (ReferenceEquals(set.GameArea, player.Area) && set.Active.Count > 0)
                    foreach (var active in set.Active)
                        if (active.Until > now && IsPlayerCurseRow(active.Row)) return true;
            }
        }
        if (MapModsOf(player) is { } map && HasMapHexes(map)
            && !PlayerCurseImmunityAt(player, now, curseInputs.GetValueOrDefault)
            && !player.FlaskGrounds.CurseImmune
            && !WitchbaneImmunityActive(player, now))
            return true;
        return false;
    }
    sealed class ConditionalItemPoolState
    {
        public StatSourcesResult? Applied;
        public bool Building;
        public long Revision, Presented;
        public (int Movement, int Avoid) AppliedElusive;
        public int AppliedOnslaughtEffect;
        public bool AppliedTotemPlacementCritical;
        public bool HasBastionBlock;
        public bool AppliedBastionAttackedRecently;
        public bool AppliedBastionCastSpellRecently;
        public bool AppliedBlockLuckRecently;
        public bool AppliedAugyreCriticalWindow;
        public bool AppliedEverlastingSacrifice;
        // The poison count the pools were last built with (-1 before any build through PoolsFor).
        // The sources sum never reads the count, so the cached key keeps the count from the last sum
        // build; only this record can tell whether the pools still match the poison count now.
        public int AppliedPoisonStacks = -1;
        public int AppliedTauntedKill;
        public int AppliedStationaryArmour;
        public int AppliedRechargeEvasion;
        public int AppliedRetaliationArmour;
        public long CheckedInventoryMutations = -1;
        public int CheckedPassivesCount = -1;
        public int CheckedTattooRevision = -1;
        public ushort[]? CheckedNodes;
        public ushort[]? CheckedClusterPassives;
        public IReadOnlyDictionary<ushort, ushort>? CheckedMasteries;
        public int CheckedLevel;
        public bool CheckedGod;
        public bool HasConditionalWorn;
        public bool HasConditionalPools;
        public bool HasBeastCompanions;
        public long ItemStatRevision = GameEvents.ItemStatSources.Revision;
    }

    static readonly Store<Player, ConditionalItemPoolState> ConditionalItemPools = new();

    /// <summary>Whether any of the given items carries a mod with a nonzero
    /// <c>local_influence_mod_requires_celestial_boss_presence</c> (Stats 15802) or
    /// <c>local_influence_mod_requires_unique_monster_presence</c> (IsLocal): answered in a single pass per item
    /// from the local-sum cache (<see cref="ItemModStats.LocalValuePair"/>), never a fresh mod scan.</summary>
    static (bool Celestial, bool Unique) WornPresenceMods(Player player, IEnumerable<Item>? activeItems)
    {
        if (activeItems is null) return (false, false);
        bool celestial = false, unique = false;
        var mods = ItemsFor(player).Mods;
        foreach (var item in activeItems)
        {
            var (c, u) = ItemModStats.LocalValuePair(item, mods,
                Stat.LocalInfluenceModRequiresCelestialBossPresence,
                Stat.LocalInfluenceModRequiresUniqueMonsterPresence);
            if (c != 0) celestial = true;
            if (u != 0) unique = true;
            if (celestial && unique) break;
        }
        return (celestial, unique);
    }

    static bool IsConditionalPoolStat(uint id, string name) =>
        StatConditions.Of(id, name, default) != StatConditions.State.None
        || StatConditions.IsActiveNonVaalSkillMinionCoefficient(name)
        || OwnedCountItemStats.IsCoefficient(id)
        || IsFlaggedItemStat(id)
        || id == HerEmbraceGain
        || id == Stat.OnslaughtEffectPlusPct;

    static bool WornHasConditionalMods(Player player, IReadOnlyList<ItemModStats.Worn> worn)
    {
        var mods = ItemsFor(player).Mods;
        for (int i = 0; i < worn.Count; i++)
        {
            var item = worn[i].Item;
            for (int m = 0; m < item.Mods.Count; m++)
            {
                var def = mods.ByHash(item.Mods[m].Hash);
                if (def is null) continue;
                for (int s = 0; s < def.Stats.Count; s++)
                {
                    var st = def.Stats[s];
                    if (st.Local) continue;
                    if (IsConditionalPoolStat(st.Id, st.Name))
                        return true;
                }
            }
        }
        return false;
    }

    static bool HasMovingConditionalPools(Player player) =>
        player.StatSourcesCache?.Key.Flags is ReadFlags flags
        && (flags.WasRead("_while_stationary") || flags.WasRead("_while_moving") || flags.WasRead("_while_not_moving"));

    static bool HasAnyBeastCompanionState(Player player) =>
        player.Beasts.Active is not null
        || player.Beasts.Pending is not null
        || player.Beasts.SourceGenerations.Count > 0;

    static int StationaryArmour(Player player, IReadOnlyDictionary<uint, int>? sources, double now)
    {
        int perSecond = sources?.GetValueOrDefault(Stat.ArmourPlusPctPerSecondWhileStationaryUpTo100) ?? 0;
        if (perSecond <= 0 || player.PlayerLife == 0 || player.Walk.Moving(now)) return 0;
        double elapsed = now - player.Walk.ArrivesAt;
        return double.IsFinite(elapsed) ? (int)Math.Clamp(Math.Floor(elapsed) * perSecond, 0, 100) : 0;
    }

    const double RechargeEvasionSeconds = 2;

    // "Increased Evasion Rating if Energy Shield Recharge has started in the past 2 seconds" (Evasion and Energy Shield Mastery).
    static int RechargeEvasion(Player player, IReadOnlyDictionary<uint, int>? sources, double now) =>
        RechargeEvasionWindow(player, sources, now).Evasion;

    // The bonus and when its window ends. Every recharge start already marks Sources (EnergyShield.Recharging raises
    // ConditionsChanged), so only a holder needs a timed wake for the end.
    static (int Evasion, double? Expiry) RechargeEvasionWindow(Player player, IReadOnlyDictionary<uint, int>? sources, double now)
    {
        int pct = sources?.GetValueOrDefault(Stat.EvasionRatingPlusPctIfEnergyShieldRechargeStartedInPast2Seconds) ?? 0;
        if (pct == 0) return (0, null);
        // Allow small negative skew from the projectile clock without letting a future timestamp hold the buff forever.
        double started = player.EnergyShield.LastRechargeStartedAt;
        return double.IsFinite(started) && now - started >= -0.1 && now - started < RechargeEvasionSeconds
            ? (pct, started + RechargeEvasionSeconds) : (0, null);
    }

    static int RetaliationArmour(Player player, IReadOnlyDictionary<uint, int>? sources, double now) =>
        RetaliationArmourWindow(player, sources, now).Armour;

    // Retaliation Mastery's armour and when the oldest counted use leaves its window.
    static (int Armour, int Distinct, double? Expiry) RetaliationArmourWindow(Player player, IReadOnlyDictionary<uint, int>? sources, double now)
    {
        int pct = sources?.GetValueOrDefault(Stat.ArmourPlusPctPerRetaliationUsedInPast10Seconds) ?? 0;
        if (pct == 0 && sources?.GetValueOrDefault(Stat.TrackNumberOfRetaliationSkillsUsedInPast10Seconds) is null or 0)
            return (0, 0, null);
        var used = player.RecentEvents.CountIndexed(RetaliationUseHistory, now, RetaliationUseSeconds, 0);
        return (ActorScale.Saturate((long)pct * used.Distinct), used.Distinct, used.Expiry);
    }

    // Whether the pools hold another Evasion and Energy Shield or Retaliation Mastery bonus than the one due now.
    static bool MasteryWindowPoolsStale(Player player, int rechargeEvasion, int retaliationArmour) =>
        ConditionalItemPools.TryGetValue(player, out var state)
            ? state.AppliedRechargeEvasion != rechargeEvasion || state.AppliedRetaliationArmour != retaliationArmour
            : rechargeEvasion != 0 || retaliationArmour != 0;

    // A changed condition must reach the final pools as well as the raw stat dictionary. Compare effective sources:
    // another hit can extend the same four-second window without requiring another pool build.
    public static bool EnsureConditionalItemPools(Player player)
    {
        var state = ConditionalItemPools.GetOrCreateValue(player);
        if (state.Building || player.Closed || player.LeavingArea) return false;
        var items = ItemsOf(player);
        long invMutations = items.Mutations;
        int passivesCount = player.Character.Passives.Count
            + player.Character.MainAscendancy.Allocated.Count
            + player.Character.DescendancyNodes.Count
            + player.Character.ClusterPassives.Count;
        var masteries = player.Character.MasteryEffects;
        int tattooRevision = player.Character.TattooRevision;
        int level = player.Pools.Level;
        bool god = player.God;
        var cached = player.StatSourcesCache;
        // Read once for the fast path and both no-rebuild returns below: the cached key keeps the
        // poison count from the last sum build, which a cache hit never refreshes.
        double now = AreaTime(player);
        int poisonStacks = player.IncomingAilments.PoisonStacks(now);
        bool sameStationaryArmour = state.AppliedStationaryArmour == StationaryArmour(player, cached?.Sources, now)
            && state.AppliedRechargeEvasion == RechargeEvasion(player, cached?.Sources, now)
            && state.AppliedRetaliationArmour == RetaliationArmour(player, cached?.Sources, now)
            && state.AppliedTauntedKill == TauntedKillDefence(player, cached?.Sources, now);
        // -1: the pools were never built through PoolsFor, which as before this record means "no poison seen" (the old
        // first-build shortcut required a zero count), not a change: a rebuild here would reset a fresh player's pools.
        bool samePoison = state.AppliedPoisonStacks < 0 ? poisonStacks == 0 : poisonStacks == state.AppliedPoisonStacks;
        bool sameTotemCritical = state.AppliedTotemPlacementCritical
            == player.RecentEvents.Happened(TotemPlacementCriticalEvent, now);
        bool hasBastion = state.HasBastionBlock
            || cached is not null && (cached.Sources.GetValueOrDefault(Stat.YouAndAlliesAdditionalBlockPctIfHaveAttackedRecently) != 0
                || cached.Sources.GetValueOrDefault(Stat.YouAndAlliesAdditionalSpellBlockPctIfCastSpellRecently) != 0);
        bool sameBastion = !hasBastion
            || state.AppliedBastionAttackedRecently == player.RecentEvents.Happened(StatConditions.UsedAttack, now)
                && state.AppliedBastionCastSpellRecently == player.RecentEvents.Happened(StatConditions.CastSpell, now);

        bool blockLuckRecently = (cached?.Sources.GetValueOrDefault(Stat.SpellAndAttackBlockChanceIsLuckyIfBlockedRecently) ?? 0) != 0
            && player.RecentEvents.Happened(StatConditions.Blocked, now);
        bool sameBlockLuck = state.AppliedBlockLuckRecently == blockLuckRecently;

        // The equipment snapshot can remain unchanged while Augyre opens or closes its attack crit window.
        bool augyreActive = (cached?.Sources.GetValueOrDefault(Stat.ElementalOverloadRotationActive) ?? 0) != 0
            && AugyreCriticalWindowActive(player);
        bool sameAugyreCriticalWindow = state.AppliedAugyreCriticalWindow == augyreActive;
        var elusive = ElusivePanelState(player);
        long itemStatRevision = GameEvents.ItemStatSources.Revision
            + PassiveTree.StatsHookRevision + PassiveTree.MasteryStatsHookRevision + ClusterJewelStats.AlsoGrantHookRevision;
        bool providersChanged = state.ItemStatRevision != itemStatRevision;
        // Fast path: when equipment, passives, level, god mode, and StatSourcesCache are unchanged, and no worn item
        // or allocated passive carries a conditional pool modifier or beast companion, skip rebuilding EquipmentStatSources on every incoming hit.
        // The poison count is compared against the pools' own record (AppliedPoisonStacks), not the cached key:
        // a cache hit never refreshes the key, so the key would fail this check forever once poison is nonzero.
        if (!providersChanged && cached is not null && ReferenceEquals(state.Applied, cached)
            && WardFlagsCurrent(player, cached.Key.Flags)
            && state.CheckedInventoryMutations == invMutations
            && state.CheckedPassivesCount == passivesCount
            && state.CheckedTattooRevision == tattooRevision
            && ReferenceEquals(state.CheckedNodes, cached.Key.Nodes)
            && ReferenceEquals(state.CheckedClusterPassives, cached.Key.ClusterPassives)
            && ReferenceEquals(state.CheckedMasteries, cached.Key.Masteries)
            && ReferenceEquals(state.CheckedMasteries, masteries)
            && state.CheckedLevel == level
            && state.CheckedGod == god
            && !state.HasConditionalPools
            && !state.HasBeastCompanions
            && !HasAnyBeastCompanionState(player)
            && state.AppliedElusive == elusive
            && GameEvents.ExemptItems(player).Count == 0
            && samePoison && sameStationaryArmour && sameTotemCritical && sameAugyreCriticalWindow && sameBastion && sameBlockLuck)
            return false;
        state.ItemStatRevision = itemStatRevision;
        EquipmentStatSources(player, EquipmentForStats(player));
        ReconcileBeastCompanionsLocked(player);
        var current = player.StatSourcesCache;
        if (current is not null)
        {
            bool wornChanged = providersChanged || state.CheckedInventoryMutations != invMutations;
            bool nodesChanged = state.CheckedNodes is null
                || !ReferenceEquals(state.CheckedNodes, current.Key.Nodes)
                    && !state.CheckedNodes.AsSpan().SequenceEqual(current.Key.Nodes);
            bool clustersChanged = state.CheckedClusterPassives is null
                || !ReferenceEquals(state.CheckedClusterPassives, current.Key.ClusterPassives)
                    && !state.CheckedClusterPassives.AsSpan().SequenceEqual(current.Key.ClusterPassives);
            bool staticChanged = wornChanged
                || state.CheckedPassivesCount != passivesCount
                || state.CheckedTattooRevision != tattooRevision
                || nodesChanged
                || clustersChanged
                || !ReferenceEquals(state.CheckedMasteries, current.Key.Masteries)
                || !ReferenceEquals(state.CheckedMasteries, masteries)
                || state.CheckedLevel != level
                || state.CheckedGod != god
                || !ReferenceEquals(state.Applied, current);
            if (staticChanged)
            {
                if (wornChanged)
                {
                    state.HasConditionalWorn = WornHasConditionalMods(player, current.Worn);
                    state.HasBeastCompanions = HasAnyBeastCompanionState(player)
                        || AllWornGrantedSkillsOf(player).Any(g => BeastSourceEligible(player, g));
                }
                else if (HasAnyBeastCompanionState(player))
                    state.HasBeastCompanions = true;
                state.CheckedInventoryMutations = invMutations;
                state.CheckedPassivesCount = passivesCount;
                state.CheckedTattooRevision = tattooRevision;
                state.CheckedNodes = current.Key.Nodes;
                state.CheckedClusterPassives = current.Key.ClusterPassives;
                state.CheckedMasteries = current.Key.Masteries;
                state.CheckedLevel = level;
                state.CheckedGod = god;
                state.HasConditionalPools = current.HasConditionalPassives
                    || state.HasConditionalWorn
                    || current.Key.Flags?.ContainsKey(StatConditions.CelestialBossInPresence) == true
                    || current.Key.Flags?.ContainsKey(StatConditions.UniqueEnemyInPresence) == true
                    || current.Sources.GetValueOrDefault(Stat.MovementSpeedPlusPctWhileNotUsingFlask) != 0
                    || current.Sources.GetValueOrDefault(Stat.GainOnslaughtDuringLifeFlaskEffect) != 0
                    || current.Sources.GetValueOrDefault(Stat.GainOnslaughtDuringSoulGainPrevention) != 0
                    || current.Sources.GetValueOrDefault(Stat.PhysicalDamageReductionRatingDuringSoulGainPrevention) != 0
                    || current.Sources.GetValueOrDefault(Stat.BlockChancePlusPctPer100LifeSpentRecently) != 0
                    || current.Sources.GetValueOrDefault(Stat.MovementSpeedPlusPctPerChestOpenedRecently) != 0
                    || current.Sources.GetValueOrDefault(Stat.ItemFoundQuantityPlusPctPerChestOpenedRecently) != 0
                    || (MapModsOf(player)?.Get(Stat.MapPlayersGainOnslaughtDuringFlaskEffect) ?? 0) != 0;
            }
            else if (HasAnyBeastCompanionState(player))
                state.HasBeastCompanions = true;
        }
        else if (HasAnyBeastCompanionState(player)) state.HasBeastCompanions = true;
        var before = state.Applied;
        bool sameElusive = state.AppliedElusive == elusive;
        int onslaughtEffect = Stat.OnslaughtEffectPlusPct is var effectKey
            ? current?.Sources.GetValueOrDefault(effectKey) ?? 0 : 0;
        bool sameOnslaughtEffect = state.AppliedOnslaughtEffect == onslaughtEffect;
        sameStationaryArmour = state.AppliedStationaryArmour == StationaryArmour(player, current?.Sources, now)
            && state.AppliedRechargeEvasion == RechargeEvasion(player, current?.Sources, now)
            && state.AppliedRetaliationArmour == RetaliationArmour(player, current?.Sources, now)
            && state.AppliedTauntedKill == TauntedKillDefence(player, current?.Sources, now);
        sameBlockLuck = state.AppliedBlockLuckRecently
            == ((current?.Sources.GetValueOrDefault(Stat.SpellAndAttackBlockChanceIsLuckyIfBlockedRecently) ?? 0) != 0
                && player.RecentEvents.Happened(StatConditions.Blocked, now));
        // ReferenceEquals(before, current) alone cannot tell a poison change apart: a cache hit returns
        // the same result object, so the poison count has to be checked against the pools' own record.
        if (current is null || !providersChanged && ReferenceEquals(before, current) && sameElusive && sameOnslaughtEffect
            && samePoison && sameStationaryArmour && sameTotemCritical && sameAugyreCriticalWindow && sameBastion && sameBlockLuck) return false;
        state.Applied = current;
        state.AppliedElusive = elusive;
        state.AppliedOnslaughtEffect = onslaughtEffect;
        // After a Game-module reload the source marker is new but the connection's old final pools survive.
        // Rebuild conditional equipment and passives on first observation instead of accepting an already-expired old bonus.
        bool conditionalEquipment = before is null && state.HasConditionalPools;
        bool sameHerEmbrace = (before?.Key.Flags?.GetValueOrDefault("_while_in_her_embrace") == true)
            == (current.Key.Flags?.GetValueOrDefault("_while_in_her_embrace") == true);
        bool sameSourcePhasing = (before?.Key.Flags?.GetValueOrDefault("source_phasing") == true)
            == (current.Key.Flags?.GetValueOrDefault("source_phasing") == true);
        bool sameSourceOnslaught = (before?.Key.Flags?.GetValueOrDefault("source_onslaught") == true)
            == (current.Key.Flags?.GetValueOrDefault("source_onslaught") == true);
        if (!providersChanged && sameElusive && sameHerEmbrace && sameSourcePhasing && sameSourceOnslaught && sameOnslaughtEffect
            && samePoison && sameStationaryArmour && sameTotemCritical && sameAugyreCriticalWindow && sameBastion && sameBlockLuck
            && (before is null && !conditionalEquipment
            || before is not null && before.Attributes == current.Attributes
            && before.Inactive.SetEquals(current.Inactive)
            && before.Sources.Count == current.Sources.Count
            && before.Sources.All(p => current.Sources.TryGetValue(p.Key, out int value) && value == p.Value))) return false;
        var oldPools = player.Pools;
        var pools = PoolsFor(player, player.Pools.Level);
        bool poolsChanged = !oldPools.Equals(pools);
        if (poolsChanged) player.Pools = pools;
        player.ApplyMovementSpeed();
        player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
        if (poolsChanged)
        {
            // Inside the stat graph auras are repriced right after the step (PlayerStatsUpdated); only the pools' own
            // reservation total is needed here, not a synchronous own-aura reconciliation through stale skills.
            uint unreserved = StatGraph.InRule
                ? (uint)Math.Max(0, (int)pools.Mana - ReservedManaFor(player, pools))
                : (uint)UnreservedMana(player);
            player.PlayerMana = Math.Min(player.PlayerMana, unreserved);
        }
        state.Revision++;
        return true;
    }

    static async Task SendConditionalItemStats(Player player)
    {
        long revision;
        ConditionalItemPoolState state;
        EnsureConditionalItemPools(player);
        state = ConditionalItemPools.GetOrCreateValue(player);
        revision = state.Revision;
        if (revision == state.Presented) return;
        await SendCharacterStats(player, PlayerStatChange.Sources);
        await SendPlayerMana(player);
        // Remember the revision sampled before the await; a later change still needs its own publication.
        state.Presented = revision;
    }

    static bool WardFlagsCurrent(Player player, IReadOnlyDictionary<string, bool>? cached)
    {
        if (cached is not ReadFlags flags) return true;
        if (!flags.WasRead(BrokenWardItemFlag) && !flags.WasRead(UnbrokenWardItemFlag)) return true;
        bool hasWard = player.PlayerLife > 0 && player.Ward.Maximum > 0;
        bool broken = player.Ward.Broken && ResourceEffectsTime(player) < player.Ward.RestoresAt;
        return SameFlag(BrokenWardItemFlag, hasWard && broken) && SameFlag(UnbrokenWardItemFlag, hasWard && !broken);

        bool SameFlag(string key, bool value) =>
            !flags.WasRead(key) || flags.TryGetValueUnrecorded(key, out bool old) && old == value;
    }
}
