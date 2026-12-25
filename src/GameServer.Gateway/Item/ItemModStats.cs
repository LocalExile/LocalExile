using GameServer.Core.Protocol.Instance;

/// <summary>
/// What equipped items' mods do (Agents/docs/protocol/13-items.md §2c). Every mod list counts (implicit, explicit,
/// enchant, scourge, hidden), identified or not, as in the game. A stat that Stats.dat marks IsLocal changes the item it
/// is on (<see cref="Local"/>: a weapon's critical chance, attack speed, accuracy …); every other stat is the
/// character's and is added to the passives' stats (<see cref="Global"/>), so it reaches the pools and the stats the
/// client shows the same way.
/// </summary>
public static class ItemModStats
{
    /// <summary>A rule's replacement for one modifier value, or null to use the existing effect calculation.</summary>
    public delegate int? ModifierValueRule(ItemMod mod, ModCatalog.Mod row, int statIndex, long ordinaryEffect);

    /// <summary>A stat an item gives beyond its modifiers' own values (<see cref="IGameLogic.ItemDerivedValues"/>).</summary>
    public readonly record struct DerivedValue(uint Id, int Value, bool Local);

    /// <summary>Zero-allocation view over an item's own <see cref="Item.Mods"/> followed by any
    /// <see cref="GameEvents.ItemExtraMods"/> derived for it.</summary>
    public readonly struct ItemModList(IReadOnlyList<ItemMod> primary, IReadOnlyList<ItemMod>? extra)
    {
        readonly IReadOnlyList<ItemMod> _primary = primary;
        readonly IReadOnlyList<ItemMod>? _extra = extra;

        public int Count => _primary.Count + (_extra?.Count ?? 0);
        public ItemMod this[int index] => index < _primary.Count ? _primary[index] : _extra![index - _primary.Count];
        public Enumerator GetEnumerator() => new(_primary, _extra);

        public struct Enumerator(IReadOnlyList<ItemMod> primary, IReadOnlyList<ItemMod>? extra)
        {
            readonly IReadOnlyList<ItemMod> _primary = primary;
            readonly IReadOnlyList<ItemMod>? _extra = extra;
            int _index = -1;

            public readonly ItemMod Current => _index < _primary.Count ? _primary[_index] : _extra![_index - _primary.Count];
            public bool MoveNext() => ++_index < _primary.Count + (_extra?.Count ?? 0);
        }
    }

    /// <summary>All modifiers that count for <paramref name="item"/>: its persisted <see cref="Item.Mods"/> plus any
    /// derived modifiers supplied by <see cref="GameEvents.ItemExtraMods"/>.</summary>
    public static ItemModList AllMods(Item item) => new(item.Mods, GameEvents.ResolveItemExtraMods(item));

    /// <summary>The equipment rows whose items count: body armour, the first weapon set, helmet, amulet, rings, gloves,
    /// boots and belt (Inventories.dat rows 1-10), and the third ring slot (row 102, Ring3, shown by The Unseen Hand's
    /// <c>enable_ring_slot_3</c>). The second weapon set (14, 15) and the flasks (11) do not.</summary>
    public static readonly byte[] EquipmentRows = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 102];

    /// <summary>The item-local stats that raise the effect of the item's own explicit modifiers: every explicit one,
    /// or only that side (Simplex and Focused Amulets, the Simplex ring bases, Subsume the Source).</summary>
    const uint ExplicitEffect = Stat.LocalExplicitModEffectPlusPct, PrefixEffect = Stat.LocalPrefixModEffectPlusPct,
        SuffixEffect = Stat.LocalSuffixModEffectPlusPct, UnveiledEffect = Stat.UnveiledModEffectPlusPct;

    /// <summary>The summed values of the stats on these items' mods, by Stats.dat Id: global ones, or with
    /// <paramref name="local"/> the item's own. An explicit modifier counts with the item's increased effect applied
    /// (<see cref="Effect"/>).
    /// <para>
    /// <paramref name="subject"/> is the character the stats are for, so a stat whose id carries a condition
    /// (<c>attack_speed_while_dual_wielding_+%</c>) only counts when that condition holds (issue #504). Without one
    /// every condition is unmodelled and every stat counts, exactly as before.
    /// </para>
    /// <para>
    /// <paramref name="statExists"/> says whether a stat id is one this build has. When it is given, a conditional stat
    /// that holds and has no consumer of its own is summed onto its plain name (<c>spell_damage_+%</c>), which the
    /// pools, panels and damage pipeline already read — otherwise the condition would be decided but nothing would read
    /// the value. A caller that does not give it (or gives none) keeps every id as it is.
    /// </para></summary>
    public static Dictionary<uint, int> Sum(IEnumerable<Item> items, ModCatalog mods, bool local = false,
        StatConditions.Subject subject = default, Func<string, bool>? statExists = null)
    {
        sums++;
        return SumValues(Values(items, mods, local, subject, statExists, Program.GameLogicOrNull));
    }

    /// <summary>How many times this thread has called <see cref="Sum"/>. A stat-sources lookup whose inputs did not
    /// change must add none (Agents/docs/dev/performance.md, "Hot paths"): a test reads this before and after one.</summary>
    public static long SumsOnThisThread => sums;
    [ThreadStatic] static long sums;

    static Dictionary<uint, int> SumValues(IEnumerable<(uint Id, int Value)> values)
    {
        var sum = new Dictionary<uint, int>();
        var attributes = new Dictionary<uint, long>();
        foreach (var (id, value) in values)
            if (AttributeModifiers.IsInput(id)) attributes[id] = attributes.GetValueOrDefault(id) + value;
            else sum[id] = ArcaneMight.Combine(id, sum.GetValueOrDefault(id), value);
        // This int API is a bounded view for existing stat consumers, not an attribute calculation source.
        foreach (var (id, value) in attributes) sum[id] = AttributeModifiers.Signed(value);
        return sum;
    }

    static IEnumerable<(uint Id, int Value)> Values(IEnumerable<Item> items, ModCatalog mods, bool local,
        StatConditions.Subject subject, Func<string, bool>? statExists, IGameLogic? game)
    {
        // Influence thresholds count the full active equipment set supplied by the caller.
        var equipment = items as IReadOnlyCollection<Item> ?? items.ToArray();
        var influencedPool = subject.InfluencedEquipment ?? equipment;
        foreach (var item in equipment)
            foreach (var value in Values(item, mods, local, subject, statExists, game))
            {
                if (!local && value.Id == Stat.GainPctOfPhysAsExtraChaosPerElderItemEquipped)
                {
                    int elder = influencedPool.Count(equipped => (equipped.Influences & ItemInfluence.Elder) != 0);
                    if (elder > 0)
                        yield return (Stat.PhysicalDamagePctToAddAsChaos, AttributeModifiers.Signed((long)value.Value * elder));
                }
                else if (local || !InfluencedItemConditions.Read(Program.Stats.Name(value.Id), out string target, out var influence, out int required))
                    yield return value;
                else if (influencedPool.Count(equipped => (equipped.Influences & influence) != 0) >= required)
                    foreach (uint stat in InfluencedItemConditions.Targets(target)) yield return (stat, value.Value);
            }
    }

    /// <summary>One item's stats by Stats.dat Id, local or global. An explicit modifier's values include the
    /// item's own increased effect for its list (all, prefix or suffix); the effect stats themselves stay raw, so
    /// they never scale each other. Implicits and enchants follow the module's ModifierValueRule (their own
    /// magnitude stats); the other lists are unchanged.
    /// <para>A stat whose id carries a condition only counts while that condition holds (issue #504); with no
    /// <paramref name="subject"/> every condition is unmodelled and no stat changes.</para></summary>
    public static IEnumerable<(uint Id, int Value)> Values(Item item, ModCatalog mods, bool local = false,
        StatConditions.Subject subject = default, Func<string, bool>? statExists = null)
        => Values(item, mods, local, subject, statExists, Program.GameLogicOrNull);

    static IEnumerable<(uint Id, int Value)> Values(Item item, ModCatalog mods, bool local,
        StatConditions.Subject subject, Func<string, bool>? statExists, IGameLogic? game)
    {
        bool sourceBound = subject.ItemValue is not null;
        if (subject.ItemValue is { } itemValue)
        {
            var characterValue = subject.Value;
            subject = subject with { Value = key => itemValue(item, key) ?? characterValue?.Invoke(key), ItemValue = null };
        }
        var effect = Effect(item, mods, out var taggedEffect);
        var rule = game?.ItemModifierValues(item, mods);
        bool skipImplicits = game?.IgnoreItemImplicits(item, mods) == true;
        foreach (var mod in AllMods(item))
            if ((!skipImplicits || mod.Section != ModSection.Implicit) && mods.ByHash(mod.Hash) is { } row)
            {
                // A mod that displays an aura for other creatures ("Nearby Enemies have 50% increased Fire and Cold
                // Resistances") carries that aura's stats in the same row; they belong to the nearby enemies or allies,
                // never to the wearer (Eye of Malice, The Admiral). No seeded unique mixes one with self stats.
                bool othersAura = row.Stats.Any(IsOthersAura);
                if (othersAura && !local) continue;
                long basePercent = EffectPercent(mod, row, effect);
                long taggedBonus = mod.Section == ModSection.Explicit ? ExplicitModTagScaling.BonusPercentFor(row, in taggedEffect) : 0;
                // Eldritch "while a Pinnacle Boss is in your Presence": a mod carrying the condition stat only
                // reaches the character while a Pinnacle Boss is in presence. The condition stat itself is local,
                // so it never reaches this global sum; the gate is on the mod, decided here — the one place every
                // global effect stat of the mod passes through. Its predicate is the client's PinnacleAtlasBoss
                // marker mod on the monster's variety (Game.CelestialBossInPresenceLocked). A subject that does
                // not answer presence leaves the mod as before. Local sums are not gated: Local() caches per item
                // and takes no subject.
                if (!local && BlockedByPresenceRequirement(row, mod, subject)) continue;
                for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                {
                    uint id = row.Stats[s].Id;
                    // The release reads these modifiers from the weapon that fired, never the character sum.
                    bool handProjectile = id is Stat.AttacksNumberOfAdditionalProjectilesWhenInOffHand
                        or Stat.AttacksNumOfAdditionalChainsWhenInMainHand;
                    if (row.Stats[s].Local != local
                        && (local || !sourceBound || handProjectile || !StatConditions.SourceLocalCondition(row.Stats[s].Name))) continue;
                    if (othersAura && !IsHelmetEnemyAuraDisplay(id)) continue;
                    string name = row.Stats[s].Name;
                    var state = StatConditions.Of(id, name, subject);
                    // Unknown source relationships retain the local view instead of leaking into a global one.
                    if (row.Stats[s].Local && !local && state is StatConditions.State.NotModelled) continue;
                    if (!StatConditions.Counts(state)) continue;
                    // The condition holds: a conditional stat with no consumer of its own moves onto its plain
                    // name, which is what the pools read (issue #504).
                    long percent = row.Stats[s].Scalable ? basePercent + taggedBonus : basePercent;
                    int value = IsEffectStat(row.Stats[s].Id) ? mod.Values[s]
                        : rule?.Invoke(mod, row, s, percent) ?? Scale(mod.Values[s], percent);
                    value = StatConditions.Counted(name, value, state, subject, handProjectile ? null : statExists, out var targets);
                    if (targets is null) yield return (id, value);
                    else foreach (string target in targets) yield return (Stat.Of(target), value);
                }
            }
        if (game?.ItemDerivedValues(item, mods) is { } derived)
            for (int i = 0; i < derived.Length; i++)
                if (derived[i].Local == local) yield return (derived[i].Id, derived[i].Value);
    }

    /// <summary>The item's own increased-effect stats, summed raw in one pass: explicit (every explicit modifier),
    /// prefix, suffix, unveiled explicit modifiers (Cane of Kulemak), and tagged explicit-mod scalers.</summary>
    static (long Explicit, long Prefix, long Suffix, long Unveiled) Effect(Item item, ModCatalog mods,
        out ExplicitModTagScaling.TaggedExplicitModEffects tagged)
    {
        long explicitAll = 0, prefix = 0, suffix = 0, unveiled = 0;
        tagged = default;
        foreach (var mod in AllMods(item))
            if (mods.ByHash(mod.Hash) is { } row)
                for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                {
                    uint id = row.Stats[s].Id;
                    int value = mod.Values[s];
                    switch (id)
                    {
                        case ExplicitEffect: explicitAll += value; break;
                        case PrefixEffect: prefix += value; break;
                        case SuffixEffect: suffix += value; break;
                        case UnveiledEffect: unveiled += value; break;
                        default: ExplicitModTagScaling.Accumulate(ref tagged, mod.Section, id, value); break;
                    }
                }
        return (explicitAll, prefix, suffix, unveiled);
    }

    static bool IsVeiledMod(ModCatalog.Mod row) =>
        row.Domain == 28
        || row.Tags.Contains("unveiled_mod")
        || row.Id.StartsWith("JunMasterVeiled", StringComparison.Ordinal);

    static bool IsHelmetEnemyAuraDisplay(uint id) => id is
        Stat.LocalDisplayNearbyEnemyPhysicalDamageTakenPlusPct or Stat.LocalDisplayNearbyEnemyElementalDamageTakenPlusPct
        or Stat.LocalDisplayNearbyEnemyFireDamageResistancePct or Stat.LocalDisplayNearbyEnemyColdDamageResistancePct
        or Stat.LocalDisplayNearbyEnemyLightningDamageResistancePct or Stat.LocalDisplayNearbyEnemyChaosDamageResistancePct;

    /// <summary>How much the item's untagged effect stats raise this modifier: only explicit affixes are affected, by
    /// the all-explicit stat, the stat for their own side, and unveiled modifier effect. Tagged explicit-mod scalers
    /// are added per stat only when <c>ModCatalog.ModStat.Scalable</c> holds.</summary>
    static long EffectPercent(ItemMod mod, ModCatalog.Mod row, (long Explicit, long Prefix, long Suffix, long Unveiled) effect) =>
        mod.Section != ModSection.Explicit ? 0
        : effect.Explicit
            + (row.GenerationType == ItemRolls.Prefix ? effect.Prefix
                : row.GenerationType == ItemRolls.Suffix ? effect.Suffix : 0)
            + (effect.Unveiled != 0 && IsVeiledMod(row) ? effect.Unveiled : 0);

    /// <summary>The rolled value of a native item modifier, including the item's explicit affix scaling.</summary>
    public static int ModifierStatValue(Item item, ModCatalog mods, uint stat)
    {
        var effect = Effect(item, mods, out var tagged);
        long value = 0;
        foreach (var mod in item.Mods)
            if (mods.ByHash(mod.Hash) is { } row)
            {
                long basePercent = EffectPercent(mod, row, effect);
                long taggedBonus = mod.Section == ModSection.Explicit ? ExplicitModTagScaling.BonusPercentFor(row, in tagged) : 0;
                for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                    if (row.Stats[i].Id == stat)
                    {
                        long percent = row.Stats[i].Scalable ? basePercent + taggedBonus : basePercent;
                        value += IsEffectStat(row.Stats[i].Id) ? mod.Values[i] : Scale(mod.Values[i], percent);
                    }
            }
        return AttributeModifiers.Signed(value);
    }

    /// <summary>Whether a stat marks its mod as an aura for other creatures. The marker is a display stat: "nearby"
    /// (enemies or allies) or a debuff the wearer puts on them.</summary>
    static bool IsOthersAura(ModCatalog.ModStat stat) => stat.Name is var id && id.StartsWith("local_display_", StringComparison.Ordinal)
        && stat.Id != Stat.LocalDisplayEnemiesKilledNearbyCountAsBeingKilledByYou
        && !StatConditions.SourceLocalCondition(id)
        && (id.Contains("nearby", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("_debuff", StringComparison.OrdinalIgnoreCase));

    static bool IsEffectStat(uint id) => id is ExplicitEffect or PrefixEffect or SuffixEffect or UnveiledEffect
        || ExplicitModTagScaling.IsTaggedExplicitEffectStat(id);

    /// <summary>Reads a local parameter on the item modifiers that grant an aura.</summary>
    public static int LocalAuraParameter(Item item, ModCatalog mods, int template, uint parameter)
    {
        int total = 0;
        var effect = Effect(item, mods, out var tagged);
        var rule = Program.GameLogicOrNull?.ItemModifierValues(item, mods);
        foreach (var mod in AllMods(item))
        {
            if (mods.ByHash(mod.Hash) is not { } row || row.BuffTemplate != template) continue;
            long basePercent = EffectPercent(mod, row, effect);
            long taggedBonus = mod.Section == ModSection.Explicit ? ExplicitModTagScaling.BonusPercentFor(row, in tagged) : 0;
            for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
            {
                if (!row.Stats[i].Local || row.Stats[i].Id != parameter) continue;
                long percent = row.Stats[i].Scalable ? basePercent + taggedBonus : basePercent;
                total = ActorScale.Saturate((long)total + (rule?.Invoke(mod, row, i, percent) ?? Scale(mod.Values[i], percent)));
            }
        }
        return total;
    }

    /// <summary>The Eldritch condition stat (Stats 15802, IsLocal): a mod carrying it with a nonzero value only
    /// applies while a Pinnacle Boss is in the wearer's presence (1,362 Mods rows, value 1).</summary>
    const uint RequiresCelestialBossPresence = Stat.LocalInfluenceModRequiresCelestialBossPresence;

    static bool BlockedByPresenceRequirement(ModCatalog.Mod row, ItemMod mod, StatConditions.Subject subject)
    {
        for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
        {
            if (mod.Values[s] == 0) continue;
            uint id = row.Stats[s].Id;
            if (id == RequiresCelestialBossPresence && !CelestialBossInPresence(subject)) return true;
            if (id == Stat.LocalInfluenceModRequiresUniqueMonsterPresence && !UniqueMonsterInPresence(subject)) return true;
        }
        return false;
    }

    /// <summary>Whether the subject says a Pinnacle Boss is in presence; true when the subject does not answer it.</summary>
    static bool CelestialBossInPresence(StatConditions.Subject subject) =>
        subject.Flags is null || !subject.Flags.TryGetValue(StatConditions.CelestialBossInPresence, out bool present) || present;

    static bool UniqueMonsterInPresence(StatConditions.Subject subject) =>
        subject.Flags is null || !subject.Flags.TryGetValue(StatConditions.UniqueEnemyInPresence, out bool present) || present;

    static readonly string[] s_itemModScaledValueInputs = ["value", "percent"];
    static readonly string[] s_itemShieldBlockChanceInputs = ["no_block", "base_block", "added_block", "inc_pct"];
    static readonly string[] s_itemAttributeRequirementScaledInputs = ["basis", "flat", "all_pct", "attr_pct"];
    static readonly string[] s_itemModLevelRequirementInputs = ["mod_level"];

    /// <summary>The game's increased-effect multiplication on one integer value, rounded down like the Adorned's
    /// jewel effect (Items.AdornedJewel).</summary>
    internal static int Scale(int value, long percent)
    {
        int code = percent == 0 ? value
            : (int)Math.Clamp(Math.Floor((decimal)value * (100 + percent) / 100), int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("item_mod_scaled_value", code, s_itemModScaledValueInputs, [value, percent]),
                int.MinValue, int.MaxValue);
    }

    /// <summary>Wide per-key attribute totals: retain them until complete raw-key replacement and bucket scaling.</summary>
    public static Dictionary<uint, long> RawAttributes(IEnumerable<Item> items, ModCatalog mods,
        StatConditions.Subject subject = default, Func<string, bool>? statExists = null)
    {
        var raw = new Dictionary<uint, long>();
        foreach (var (id, value) in Values(items, mods, false, subject, statExists, Program.GameLogicOrNull))
            if (AttributeModifiers.IsInput(id)) raw[id] = raw.GetValueOrDefault(id) + value;
        return raw;
    }

    /// <summary>The character's stats from these equipped items, by client stat key (Stats.dat row + 1).
    /// <paramref name="subject"/> gates the condition-carrying stats (issue #504); without one nothing changes. A
    /// conditional stat that holds moves onto its plain name (the catalog answers which names exist).</summary>
    public static Dictionary<uint, int> Global(IEnumerable<Item> equipped, ModCatalog mods, StatCatalog stats,
        StatConditions.Subject subject = default)
    {
        var items = equipped.ToArray();
        var game = Program.GameLogicOrNull;
        var result = new Dictionary<uint, int>();
        foreach (var (id, value) in SumValues(Values(items, mods, local: false,
            subject: subject, statExists: stats.Has, game: game)))
            if (StatCatalog.IsClientId(id)) result[id] = result.GetValueOrDefault(id) + value;
        // These synthesis implicits test their own item before contributing to the character.
        // Stats.dat marks them local, so the global pass above does not see them.
        foreach (var (id, value) in Values(items.Where(i => i.Corrupted), mods, local: true,
            subject: default, statExists: null, game: game))
        {
            uint target = id switch
            {
                Stat.LocalMovementSpeedPlusPctIfItemCorrupted => Stat.BaseMovementVelocityPlusPct,
                Stat.LocalAttackAndCastSpeedPlusPctIfItemCorrupted => Stat.AttackAndCastSpeedPlusPct,
                Stat.LocalResistAllElementsPctIfItemCorrupted => Stat.BaseResistAllElementsPct,
                Stat.LocalDamageTakenPlusPctIfItemCorrupted => Stat.BaseDamageTakenPlusPct,
                Stat.LocalMaximumLifePlusPctIfItemCorrupted => Stat.MaximumLifePlusPct,
                Stat.LocalMaximumEnergyShieldPlusPctIfItemCorrupted => Stat.MaximumEnergyShieldPlusPct,
                Stat.LocalDamagePlusPctIfItemCorrupted => Stat.DamagePlusPct,
                Stat.LocalCriticalStrikeChancePlusPctIfItemCorrupted => Stat.CriticalStrikeChancePlusPct,
                Stat.LocalImmuneToCursesIfItemCorrupted => Stat.ImmuneToCurses,
                Stat.LocalAttackDamagePlusPctIfItemCorrupted => Stat.AttackDamagePlusPct,
                Stat.LocalSpellDamagePlusPctIfItemCorrupted => Stat.SpellDamagePlusPct,
                _ => 0,
            };
            if (target != 0 && value != 0)
                result[target] = ArcaneMight.Combine(target, result.GetValueOrDefault(target), value);
        }
        return result;
    }

    /// <summary>One item's local stats by Stats.dat Id (local_critical_strike_chance_+% …).</summary>
    sealed record LocalValues(long Revision, long ExtraRevision, LeagueRuntime? League, Dictionary<uint, int> Stats);
    sealed class LocalItems
    {
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<Item, LocalValues> Items = new();
    }
    sealed class LocalRules
    {
        public readonly LocalItems Default = new();
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<IGameLogic, LocalItems> Games = new();
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModCatalog, LocalRules> LocalCatalogs = new();

    // Return a copy: callers merge their own values into these dictionaries.
    public static Dictionary<uint, int> Local(Item item, ModCatalog mods) => new(LocalCached(item, mods));

    /// <summary>One local stat without Local's copy, for read-only checks on hot paths.</summary>
    public static int LocalValue(Item item, ModCatalog mods, uint stat) => LocalCached(item, mods).GetValueOrDefault(stat);

    /// <summary>Two local stats from one cached lookup without copying, for hot-path presence checks.</summary>
    public static (int First, int Second) LocalValuePair(Item item, ModCatalog mods, uint first, uint second)
    {
        var stats = LocalCached(item, mods);
        return (stats.GetValueOrDefault(first), stats.GetValueOrDefault(second));
    }

    /// <summary>All cached local stats for <paramref name="item"/> without allocating a defensive copy.</summary>
    public static IReadOnlyDictionary<uint, int> LocalReadOnly(Item item, ModCatalog mods) => LocalCached(item, mods);

    static Dictionary<uint, int> LocalCached(Item item, ModCatalog mods)
    {
        // A replacement game supplies a new rule generation. Weak keys let its old load context be collected.
        var game = Program.GameLogicOrNull;
        var rules = LocalCatalogs.GetOrCreateValue(mods);
        var cache = (game is null ? rules.Default : rules.Games.GetOrCreateValue(game)).Items;
        long revision = mods.Revision;
        long extraRevision = GameEvents.ItemExtraMods.Revision;
        LeagueRuntime? extraLeague = GameEvents.ItemExtraMods.Any ? GameEvents.CurrentLeague() : null;
        if (cache.TryGetValue(item, out var existing) && existing.Revision == revision
            && existing.ExtraRevision == extraRevision && ReferenceEquals(existing.League, extraLeague))
            return existing.Stats;
        var stats = SumValues(Values(item, mods, local: true, subject: default, statExists: null, game: game));
        cache.AddOrUpdate(item, new LocalValues(revision, extraRevision, extraLeague, stats));
        return stats;
    }

    /// <summary>Local conditional rows need the current actor's subject and cannot use the immutable item cache.</summary>
    public static Dictionary<uint, int> Local(Item item, ModCatalog mods, StatConditions.Subject subject,
        Func<string, bool> statExists) => Sum([item], mods, local: true, subject: subject, statExists: statExists);

    /// <summary>A shield's block chance: the base type's from ShieldTypes.dat plus the shield's own local added block
    /// ("+X% Chance to Block" is a local modifier), that sum raised by the shield's own local increased block
    /// ("X% increased Chance to Block", the Adamant prefix's local_block_chance_+% ). Path of Building computes the
    /// same item value: Item.lua:2411 floors (base + local BASE) * (1 + local INC / 100). A local no-block modifier
    /// (Kongming's Stratagem) removes it.</summary>
    public static int ShieldBlock(ItemCatalog items, Item item, ItemCatalog.BaseType type)
    {
        var local = LocalCached(item, items.Mods);
        int noBlock = local.GetValueOrDefault(Stat.LocalNoBlockChance);
        int baseBlock = items.ShieldBlock(type);
        int addedBlock = local.GetValueOrDefault(Stat.LocalAdditionalBlockChancePct);
        int incPct = local.GetValueOrDefault(Stat.LocalBlockChancePlusPct);
        int code = noBlock != 0 ? 0 : (int)(Math.Max(0L, (long)baseBlock + addedBlock) * Math.Max(0, 100 + incPct) / 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("item_shield_block_chance", code, s_itemShieldBlockChanceInputs,
                [noBlock, baseBlock, addedBlock, incPct]), int.MinValue, int.MaxValue);
    }

    /// <summary>An item's attribute requirements after its own local modifiers: the base's requirement raised or lowered
    /// by <c>local_attribute_requirements_+%</c> and the per-attribute stats (Agnerod's 40% increased Strength
    /// Requirement, Chober Chaber's reduced one), or zero with a no-attribute-requirement modifier. A row that is both the
    /// base implicit and an explicit mod counts once (Queen's Escape).</summary>
    public static (int Str, int Dex, int Int) AttributeRequirements(ItemCatalog items, Item item, ItemCatalog.BaseType type)
    {
        var local = LocalCached(item, items.Mods);
        if (local.GetValueOrDefault(Stat.LocalNoAttributeRequirements) != 0
            || local.GetValueOrDefault(Stat.LocalUniqueTabulaRasaNoRequirementOrEnergyShield) != 0) return (0, 0, 0);
        var allMods = AllMods(item);
        int Value(uint id)
        {
            int total = 0;
            for (int i = 0; i < allMods.Count; i++)
            {
                var mod = allMods[i];
                bool seen = false;
                for (int j = 0; j < i; j++)
                    if (allMods[j].Hash == mod.Hash) { seen = true; break; }
                if (!seen) total += ValueOf(mod, id);
            }
            return total;
        }
        int ValueOf(ItemMod mod, uint id)
        {
            if (items.Mods.ByHash(mod.Hash) is not { } row) return 0;
            for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                if (row.Stats[s].Id == id) return mod.Values[s];
            return 0;
        }
        int all = Value(Stat.LocalAttributeRequirementsPlusPct);
        bool hasOverrides = Quantities.HasOverrides;
        int Scale(int basis, uint flat, uint percent, int shared = 0)
        {
            int flatVal = Value(flat) + shared, pctVal = Value(percent);
            int code = (int)Math.Clamp(Math.Floor((basis + (double)flatVal) * (100L + all + pctVal) / 100.0), 0, int.MaxValue);
            return !hasOverrides ? code
                : (int)Math.Clamp(Quantities.OfDouble("item_attribute_requirement_scaled", code, s_itemAttributeRequirementScaledInputs,
                    [basis, flatVal, all, pctVal]), 0, int.MaxValue);
        }
        var (str, dex, intel) = items.Requirements(type);
        // Garb of the Ephemeral: one stat raises both, also on a base that needs no Strength.
        int strengthAndIntelligence = Value(Stat.LocalStrengthAndIntelligenceRequirementPlus);
        return (Scale(str, Stat.LocalStrengthRequirementPlus, Stat.LocalStrengthRequirementPlusPct, strengthAndIntelligence),
            Scale(dex, Stat.LocalDexterityRequirementPlus, Stat.LocalDexterityRequirementPlusPct),
            Scale(intel, Stat.LocalIntelligenceRequirementPlus, Stat.LocalIntelligenceRequirementPlusPct, strengthAndIntelligence));
    }

    /// <summary>A worn item with what it needs: strength, dexterity, intelligence and character level.</summary>
    public sealed record Worn(uint Id, Item Item, int Strength, int Dexterity, int Intelligence, int Level)
    {
        public bool BaseRequirementsApplied { get; init; }
    }

    /// <summary>Apply clothing's attribute waiver before merging the socketed gems' requirements.</summary>
    public static Worn ApplyBaseRequirementOverrides(Worn worn, ModCatalog mods)
    {
        if (worn.BaseRequirementsApplied) return worn;
        var local = LocalCached(worn.Item, mods);
        bool waived = local.GetValueOrDefault(Stat.LocalNoAttributeRequirements) != 0
            || local.GetValueOrDefault(Stat.LocalUniqueTabulaRasaNoRequirementOrEnergyShield) != 0;
        return worn with { Strength = waived ? 0 : worn.Strength, Dexterity = waived ? 0 : worn.Dexterity,
            Intelligence = waived ? 0 : worn.Intelligence, BaseRequirementsApplied = true };
    }

    /// <summary>
    /// The worn items that are inactive (their requirements are not met), as in the game: an item stays equipped but its
    /// mods and socketed gems do nothing. It works step by step from <paramref name="previous"/> (the inactive items
    /// before this change; ids no longer worn are dropped):
    /// <list type="number">
    /// <item>An inactive item comes back when the character (<paramref name="baseAttributes"/>: class and passives), the
    /// active items and the level meet its requirement; its own attributes do not count while it is off.</item>
    /// <item>Then, with the attributes of every active item counted (its own too: the client only lets an item be put
    /// on when its requirements are met without it, so a worn active item has qualified), one item that falls short is
    /// switched off, the totals are counted again, and so on until every active item is satisfied.</item>
    /// </list>
    /// Taking off a +30 strength ring that another +30 strength item needed leaves that item on if the rest still
    /// reaches its requirement; an item it switches off can switch off more.
    /// </summary>
    public static (HashSet<uint> Inactive, IReadOnlyList<Item> Active) ResolveEquipment(
        IReadOnlyList<Worn> worn, (int Str, int Dex, int Int) baseAttributes, int level, ModCatalog mods,
        IReadOnlySet<uint>? previous = null)
        => ResolveEquipment(worn, level, active =>
        {
            var raw = RawAttributes(active.Select(w => w.Item), mods);
            return AttributeModifiers.FromWide(name => raw.GetValueOrDefault(name))
                .Apply(baseAttributes.Str, baseAttributes.Dex, baseAttributes.Int);
        }, previous, mods);

    /// <summary>Recalculate from active items using the same staged requirement policy.</summary>
    public static (HashSet<uint> Inactive, IReadOnlyList<Item> Active) ResolveEquipment(
        IReadOnlyList<Worn> worn, int level, ModCatalog mods,
        Func<IReadOnlyList<Item>, (int Str, int Dex, int Int)> totalsOfActive,
        IReadOnlySet<uint>? previous = null) => ResolveEquipment(worn, level,
            active => totalsOfActive(active.Select(w => w.Item).ToArray()), previous, mods);

    /// <summary>Resolve the same staged policy with final attributes recalculated from the active raw sources.</summary>
    public static (HashSet<uint> Inactive, IReadOnlyList<Item> Active) ResolveEquipment(
        IReadOnlyList<Worn> worn, int level, Func<IReadOnlyList<Worn>, (int Str, int Dex, int Int)> finalAttributes,
        IReadOnlySet<uint>? previous = null, ModCatalog? mods = null)
    {
        if (mods is not null) worn = worn.Select(w => ApplyBaseRequirementOverrides(w, mods)).ToArray();
        var inactive = Inactive(worn, level, finalAttributes, previous);
        return (inactive, worn.Where(w => !inactive.Contains(w.Id)).Select(w => w.Item).ToArray());
    }

    public static HashSet<uint> Inactive(IReadOnlyList<Worn> worn, (int Str, int Dex, int Int) baseAttributes, int level,
        Func<Item, (int Str, int Dex, int Int)> attributesOf, IReadOnlySet<uint>? previous = null)
    {
        var own = worn.ToDictionary(w => w.Id, w => attributesOf(w.Item));
        return Inactive(worn, level, active => new AttributeModifiers(
            active.Sum(w => (long)own[w.Id].Str),
            active.Sum(w => (long)own[w.Id].Dex),
            active.Sum(w => (long)own[w.Id].Int))
                .Apply(baseAttributes.Str, baseAttributes.Dex, baseAttributes.Int), previous);
    }

    public static HashSet<uint> Inactive(IReadOnlyList<Worn> worn, int level,
        Func<IReadOnlyList<Worn>, (int Str, int Dex, int Int)> finalAttributes, IReadOnlySet<uint>? previous = null)
    {
        var inactive = worn.Where(w => previous?.Contains(w.Id) == true).Select(w => w.Id).ToHashSet();
        (int, int, int) Totals() => finalAttributes(worn.Where(w => !inactive.Contains(w.Id)).ToArray());
        bool Meets(Worn w, (int Str, int Dex, int Int) t) => level >= w.Level && t.Str >= w.Strength && t.Dex >= w.Dexterity && t.Int >= w.Intelligence;
        // 1. Back on: met by the others (an inactive item is not in the totals).
        for (bool changed = true; changed;)
        {
            changed = false;
            if (worn.FirstOrDefault(w => inactive.Contains(w.Id) && Meets(w, Totals())) is { } back) { inactive.Remove(back.Id); changed = true; }
        }
        // 2. Off, one at a time, in equipment order, recounting after each.
        for (bool changed = true; changed;)
        {
            changed = false;
            var totals = Totals();
            if (worn.FirstOrDefault(w => !inactive.Contains(w.Id) && !Meets(w, totals)) is { } off) { inactive.Add(off.Id); changed = true; }
        }
        return inactive;
    }

    /// <summary>The attributes an item's global mods give (additional_strength, all attributes, the pairs …).</summary>
    public static (int Str, int Dex, int Int) Attributes(Item item, ModCatalog mods)
    {
        var raw = RawAttributes([item], mods);
        return AttributeModifiers.FromWide(name => raw.GetValueOrDefault(name)).Flat;
    }

    /// <summary>
    /// An item's character level requirement, as the client computes it (0x1421e5320 / 0x1421e6d40, stored in the Mods
    /// component +0x2bc; nothing is sent): a local_level_requirement_override wins outright; otherwise the base type's
    /// requirement (Armour/Weapon/SentinelDrone: 0 when DropLevel &lt; 5 else DropLevel; Flask/Tincture: DropLevel;
    /// jewellery/quivers/jewels/other: 0), raised to Mods.dat Level × 4 / 5 of every mod in all five lists, plus
    /// local_level_requirement_+, at least 0. The client shows it in the tooltip but does not refuse an equip below it,
    /// so the server does.
    /// </summary>
    public static int LevelRequirement(Item item, int dropLevel, ModCatalog mods)
    {
        if (item.RequiredLevel is int recorded) return recorded;
        var local = LocalCached(item, mods);
        if (local.GetValueOrDefault(Stat.LocalLevelRequirementOverride) is int over and not 0) return Math.Max(0, over);
        int required = BaseLevelRequirement(item, dropLevel);
        bool hasOverrides = Quantities.HasOverrides;
        foreach (var mod in AllMods(item))
            if (mods.ByHash(mod.Hash) is { } row)
            {
                int modReq = row.Level * 4 / 5;
                if (hasOverrides)
                    modReq = (int)Math.Clamp(Quantities.OfDouble("item_mod_level_requirement", modReq, s_itemModLevelRequirementInputs,
                        [row.Level]), int.MinValue, int.MaxValue);
                required = Math.Max(required, modReq);
            }
        return Math.Max(0, required + local.GetValueOrDefault(Stat.LocalLevelRequirementPlus));
    }

    // Native Base-level initialization (3.29.3c 0x1421e00f0 -> 0x1421e5320, Mods template +0xc8):
    // Armour/Weapon/SentinelDrone bases with DropLevel < 5 require level 0 (e.g. Stone Axe DropLevel 4 -> 0);
    // Flask/Tincture bases always use DropLevel; all other bases start at 0 and rely on implicit/explicit mods.
    static int BaseLevelRequirement(Item item, int dropLevel)
    {
        bool isFlaskOrTincture = false;
        var components = item.Components;
        for (int i = 0; i < components.Count; i++)
        {
            string component = components[i];
            if (component is "Armour" or "Weapon" or "SentinelDrone")
                return dropLevel < 5 ? 0 : dropLevel;
            if (component is "Flask" or "Tincture")
                isFlaskOrTincture = true;
        }
        return isFlaskOrTincture ? dropLevel : 0;
    }

    /// <summary>True when a local modifier permits ordinary crafting on a corrupted item.</summary>
    public static bool AllowsModificationWhileCorrupted(Item item, ModCatalog mods) =>
        LocalValue(item, mods, Stat.LocalItemAllowModificationWhileCorrupted) != 0;

    /// <summary>True when the item's corrupted state blocks ordinary modification.</summary>
    public static bool IsLockedByCorruption(Item item, ModCatalog mods) =>
        item.Corrupted && !AllowsModificationWhileCorrupted(item, mods);

    /// <summary>True when <paramref name="mod"/> is a Vestigial (<c>Divergent*</c>) implicit modifier.</summary>
    public static bool IsVestigialImplicit(ModCatalog.Mod? mod) =>
        mod is { Domain: 1, GenerationType: 3 } && mod.Id.StartsWith("Divergent", StringComparison.Ordinal);

    /// <summary>Local maximum implicit modifier count granted by an item's modifiers
    /// (<see cref="Stat.LocalItemImplicitModifierLimit"/>), or 0 when no override applies.</summary>
    public static int ImplicitModifierLimit(Item item, ModCatalog mods) =>
        LocalValue(item, mods, Stat.LocalItemImplicitModifierLimit);

    /// <summary>Two stat dictionaries added together (passives + items).</summary>
    public static Dictionary<uint, int> Plus(Dictionary<uint, int> a, Dictionary<uint, int> b)
    {
        var sum = new Dictionary<uint, int>(a);
        foreach (var (k, v) in b) sum[k] = ArcaneMight.Combine(k, sum.GetValueOrDefault(k), v);
        return sum;
    }
}
