using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>The player entered an area (trigger <c>area_enter</c>).</summary>
public sealed record AreaEnterEvent(string AreaId, int AreaLevel, bool IsTown, bool IsHideout, bool IsMap, bool IsLeagueArea) : CombatEvent;

/// <summary>A periodic timer elapsed for a player (trigger <c>interval</c>).</summary>
public sealed record IntervalEvent(double Seconds) : CombatEvent;

/// <summary>An area was freshly generated (trigger <c>area_made</c>).</summary>
public sealed record AreaMadeEvent(string AreaId, int AreaLevel, bool IsMap, bool IsLeagueArea) : CombatEvent;

/// <summary>A custom named trigger raised by another rule's <c>raise</c> action (trigger <c>custom</c>).</summary>
public sealed record CustomRuleEvent(string Name) : CombatEvent;

/// <summary>The player, a minion, or a nearby enemy died (trigger <c>death</c> with <c>whose</c>: <c>self</c>,
/// <c>minion</c>, or <c>enemy_nearby</c>).</summary>
public sealed record DeathRuleEvent(string Whose, SpawnedMonster? DeadMonster = null) : CombatEvent;

public static partial class Game
{
    // ---- 1. Area classification & area_enter / area_made / death triggers --------------------------------------------

    static FrozenSet<string>? _leagueAreaIds;

    static readonly string[] LeagueAreaPrefixes =
        ["Delve_", "Synthesis_", "Incursion_", "Heist", "Sanctum"];

    /// <summary>Populates the set of league-area IDs from <c>WorldAreas</c> inside <c>LoadData</c>.</summary>
    internal static void LoadLeagueAreaIds()
    {
        if (!ClientTables.Has("WorldAreas")) return;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.Table("WorldAreas"))
        {
            if (row.Text("Id") is not { Length: > 0 } id) continue;
            if (row.Bool("IsTown") || row.Bool("IsHideout")) continue;
            bool league = row.Bool("IsVaalArea") || row.Bool("IsLabyrinthArea") || row.Bool("IsLabyrinthBossArea")
                || LeagueAreaPrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || id.Contains("Abyss", StringComparison.OrdinalIgnoreCase);
            if (league) set.Add(id);
        }
        Volatile.Write(ref _leagueAreaIds, set.ToFrozenSet(StringComparer.OrdinalIgnoreCase));
    }

    static FrozenSet<string> LeagueAreaIds() =>
        Volatile.Read(ref _leagueAreaIds) ?? FrozenSet<string>.Empty;

    /// <summary>Classifies the player's current area for <c>area_is</c>, <c>area_enter</c>, and <c>area_made</c>.</summary>
    public static (bool IsTown, bool IsHideout, bool IsMap, bool IsLeagueArea) RuleAreaInfo(Player player)
    {
        bool isTown = InTown(player);
        bool isHideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null;
        bool isMap = MapDevices.IsMapArea(player.Layout.Hash);
        bool isLeague = !isTown && !isHideout && LeagueAreaIds().Contains(player.Layout.Id);
        return (isTown, isHideout, isMap, isLeague);
    }

    /// <summary>Raises <see cref="AreaEnterEvent"/> for effect rules when a player finishes entering an area.</summary>
    public static Task RaiseAreaEnterRules(Player player)
    {
        if (!EffectRules.Enabled || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            return Task.CompletedTask;
        if (!EffectRules.Listens(player, EffectRules.What.AreaEnter))
            return Task.CompletedTask;
        if (!player.Area.Driven || player.Area.Owned) FireAreaEnterRules(player);
        else EnqueueAreaEnterRules(player);
        return Task.CompletedTask;
    }

    static void EnqueueAreaEnterRules(Player player) => InArea(player, _ => FireAreaEnterRules(player));

    static void FireAreaEnterRules(Player player)
    {
        bool stale = CombatLifetime is { IsActive: false } || (Program.GameLogicOrNull is not null && !CurrentGameWork);
        if (stale || !EffectRules.Enabled || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            return;
        using (ProjectileMutation(player, advance: false))
        {
            var (isTown, isHideout, isMap, isLeague) = RuleAreaInfo(player);
            int level = ServerLevels.AreaLevel(player.Layout.Id);
            EffectRules.Run(player, new AreaEnterEvent(player.Layout.Id, level, isTown, isHideout, isMap, isLeague) { Who = CombatActors.Self });
        }
    }

    sealed class IntervalRuleState
    {
        public object? Table;
        public int ConfigureVersion;
        public double[] Elapsed = [];
        public double LastNow = double.NaN;
        public bool Reset = true;
    }

    static readonly RuleTable<Player, IntervalRuleState> IntervalRuleStates = new();

    /// <summary>AreaTick callback for general <c>interval</c> effect rules, with a zero-allocation fast path when no
    /// active actor or table defines interval rules.</summary>
    public static Task StepIntervalRulesTick(Player player, double dt)
    {
        if (!EffectRules.Enabled || player.Closed || player.LeavingArea) return Task.CompletedTask;
        if (!EffectRules.HasAnyIntervalRulesFor(player)) return Task.CompletedTask;
        bool hasIntervalListener = EffectRules.HasTriggerListeners && EffectRules.HasTriggerListenerFor(player, "interval");
        if (!EffectRules.HasLiveRules(player, EffectRules.What.Interval) && !hasIntervalListener)
            return Task.CompletedTask;
        using (ProjectileMutation(player, advance: false))
            StepIntervalRulesLocked(player, dt);
        return Task.CompletedTask;
    }

    /// <summary>Steps general <c>interval</c> effect rules for <paramref name="player"/> by <paramref name="dt"/> seconds
    /// (called from <see cref="StepIntervalRulesTick"/> and tests inside area ownership).</summary>
    public static void StepIntervalRulesLocked(Player player, double dt, double? nowOverride = null)
    {
        if (!EffectRules.Enabled || player.Closed || player.LeavingArea) return;
        double now = nowOverride ?? AreaTime(player);
        var (rules, table, version) = EffectRules.LiveIntervalSnapshot(player);
        bool paused = player.PlayerLife == 0 || player.Paused || InTown(player);
        if (EffectRules.HasTriggerListeners && !paused && EffectRules.HasTriggerListenerFor(player, "interval"))
            EffectRules.NotifyTrigger(player, "interval", new IntervalEvent(dt) { Who = CombatActors.Self });
        if (rules.Length == 0)
        {
            if (IntervalRuleStates.TryGetValue(player, out var emptyState) && emptyState.Elapsed.Length != 0)
            {
                emptyState.Table = null;
                emptyState.ConfigureVersion = 0;
                emptyState.Elapsed = [];
                emptyState.Reset = true;
            }
            return;
        }
        var state = IntervalRuleStates.GetOrCreateValue(player);
        if (paused)
        {
            state.Reset = true;
            state.LastNow = now;
            return;
        }
        bool tableChanged = !ReferenceEquals(state.Table, table) || state.ConfigureVersion != version || state.Elapsed.Length != rules.Length;
        if (tableChanged || state.Reset)
        {
            if (state.Elapsed.Length != rules.Length)
                state.Elapsed = new double[rules.Length];
            else
                Array.Clear(state.Elapsed);
            state.Table = table;
            state.ConfigureVersion = version;
            state.Reset = false;
            state.LastNow = now;
        }
        double advance = dt > 0 ? dt : (!double.IsNaN(state.LastNow) ? Math.Max(0, now - state.LastNow) : 0);
        state.LastNow = now;
        if (advance <= 0 || !double.IsFinite(advance)) return;
        for (int i = 0; i < rules.Length; i++)
        {
            var rule = rules[i];
            double period = rule.IntervalSeconds;
            if (period <= 0) continue;
            double acc = state.Elapsed[i] + advance;
            int guard = 0;
            while (acc >= period && guard++ < 64)
            {
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused || InTown(player))
                {
                    acc = 0;
                    break;
                }
                acc -= period;
                EffectRules.RunIntervalRule(player, rule, rule.CachedIntervalEvent!, now);
                if (!EffectRules.IsIntervalSnapshotCurrent(player, table, version))
                {
                    state.Reset = true;
                    return;
                }
            }
            state.Elapsed[i] = acc >= period ? 0 : acc;
        }
    }

    internal static void ForgetIntervalRules(Player player)
    {
        if (IntervalRuleStates.TryGetValue(player, out var state))
        {
            state.Table = null;
            state.Elapsed = [];
            state.Reset = true;
        }
    }

    internal static IDisposable CleanupIntervalRulesOnUnload() => new IntervalRuleCleanup();

    sealed class IntervalRuleCleanup : IDisposable
    {
        public void Dispose()
        {
            IntervalRuleStates.Clear();
            EffectRules.ClearTransientState();
        }
    }

    /// <summary>Raises <see cref="AreaMadeEvent"/> for effect rules when an area is freshly generated.</summary>
    public static Task RaiseAreaMadeRules(Player player)
    {
        if (!EffectRules.Listens(player, EffectRules.What.AreaMade)) return Task.CompletedTask;
        var (_, _, isMap, isLeague) = RuleAreaInfo(player);
        int level = ServerLevels.AreaLevel(player.Layout.Id);
        EffectRules.Run(player, new AreaMadeEvent(player.Layout.Id, level, isMap, isLeague));
        return Task.CompletedTask;
    }

    /// <summary>Raises <see cref="DeathRuleEvent"/> for player-side <c>death</c> rules (<c>self</c>, <c>minion</c>,
    /// or <c>enemy_nearby</c>).</summary>
    public static void RaiseDeathRuleEvent(Player player, string whose, SpawnedMonster? dead = null)
    {
        if (!EffectRules.Listens(player, EffectRules.What.Death)) return;
        EffectRules.Run(player, new DeathRuleEvent(whose, dead) { Monster = dead });
    }

    // ---- 2. Condition evaluators (fx_conditions #7) ------------------------------------------------------------------

    /// <summary><c>low_life</c>: the player's life is at or below their Low Life threshold (or counts as Low Life).</summary>
    public static bool PlayerIsLowLife(Player player)
    {
        if (player.PlayerLife == 0) return false;
        var stats = CharacterPlayerStats(player);
        int Get(uint k) => stats.GetValueOrDefault(k);
        int threshold = LowLife.Threshold(
            Get(Stat.LowLifeThresholdPctOverride),
            Get(Stat.LowLifeThresholdPct));
        bool counts = Get(Stat.OnLowLife) != 0
            || (Get(Stat.YouCountAsLowLifeWhileNotOnFullLife) != 0 && !CountsAsFullLife(player.PlayerLife, player.Pools.Life, Get))
            || (Get(Stat.YouCountAsLowLifeWhileAffectedByVulnerability) != 0
                && (Get(Stat.CursedByVulnerability) != 0 || Get(Stat.YouAreCursedWithVulnerability) != 0));
        return LowLife.Is(player.PlayerLife, player.Pools.Life, threshold, counts);
    }

    /// <summary><c>full_life</c>: the player's life is at maximum (and above zero).</summary>
    public static bool PlayerIsFullLife(Player player) =>
        player.Pools.Life > 0 && player.PlayerLife >= player.Pools.Life;

    /// <summary><c>area_is</c>: <c>map</c>, <c>town</c>, <c>hideout</c>, or <c>league_area</c>.</summary>
    public static bool AreaMatchesKind(Player player, CombatEvent e, string kind)
    {
        var (isTown, isHideout, isMap, isLeague) = e switch
        {
            AreaEnterEvent enter => (enter.IsTown, enter.IsHideout, enter.IsMap, enter.IsLeagueArea),
            AreaMadeEvent made => (false, false, made.IsMap, made.IsLeagueArea),
            _ => RuleAreaInfo(player),
        };
        return kind switch
        {
            "map" => isMap,
            "town" => isTown,
            "hideout" => isHideout,
            "league_area" => isLeague,
            _ => false,
        };
    }

    static string NormalizeToken(string value) =>
        value.Trim().Replace(" ", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();

    static readonly FrozenSet<string> KnownFlaskClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "LifeFlask", "ManaFlask", "HybridFlask", "UtilityFlask", "UtilityFlaskCritical",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    static bool IsUtilityFlaskDisabledFast(Player player)
    {
        if (CurrentFrameStatSources(player) is { } current)
            return current.GetValueOrDefault(Stat.DisableUtilityFlasks) > 0;
        if (HasTreeOrEventStat(player, Stat.DisableUtilityFlasks)) return true;
        var mods = ItemsFor(player).Mods;
        foreach (var (_, worn) in EquipmentForStats(player))
            if (!IsInactive(player, worn.Id)
                && PlainItemSum(worn.Item, mods).GetValueOrDefault(Stat.DisableUtilityFlasks) > 0)
                return true;
        return false;
    }

    /// <summary>Validates a <c>during_flask</c> spec (<c>this_one</c>, <c>any</c>, <c>utility</c>, <c>life</c>,
    /// <c>mana</c>, <c>hybrid</c>, or a known flask base name/Id).</summary>
    public static bool IsValidDuringFlaskSpec(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return false;
        if (spec is "this_one" or "any" or "utility" or "life" or "mana" or "hybrid") return true;
        if (Program.Items is { } items)
        {
            if (items.ById(spec) is { } byId && KnownFlaskClasses.Contains(byId.Class)) return true;
            if (items.Find(spec) is { } byName && KnownFlaskClasses.Contains(byName.Class)) return true;
            string spaced = spec.Replace('_', ' ');
            if (!spaced.Equals(spec, StringComparison.Ordinal) && items.Find(spaced) is { } bySpaced && KnownFlaskClasses.Contains(bySpaced.Class))
                return true;
            return false;
        }
        return spec.StartsWith("Metadata/Items/Flasks/", StringComparison.OrdinalIgnoreCase)
            || spec.EndsWith("Flask", StringComparison.OrdinalIgnoreCase);
    }

    static bool MatchesFlaskBaseSpec(ItemCatalog.BaseType baseType, string spec)
    {
        if (baseType.Id.Equals(spec, StringComparison.OrdinalIgnoreCase)
            || baseType.Name.Equals(spec, StringComparison.OrdinalIgnoreCase))
            return true;
        return NormalizeToken(baseType.Name) == NormalizeToken(spec);
    }

    /// <summary><c>during_flask</c>: <c>this_one</c>, <c>any</c>, <c>utility</c>, <c>life</c>, <c>mana</c>,
    /// <c>hybrid</c>, or a specific flask base name/Id.</summary>
    public static bool PlayerDuringFlask(Player player, string which, EffectRules.Source? source)
    {
        double now = AreaTime(player);
        bool utilityDisabled = IsUtilityFlaskDisabledFast(player);
        if (which == "this_one")
        {
            if (source is not { ItemId: not 0 } || (source.Slot != 0 && PlayerInventories.IsMercenaryRow(source.Slot))
                || (source.Thing is Item srcItem && srcItem.MercenaryLocked))
                return false;
            if (utilityDisabled && source.Thing is Item uItem
                && ItemsFor(player).ByHash(uItem.TypeHash)?.Class is "UtilityFlask" or "UtilityFlaskCritical")
                return false;
            bool utilityOn = !utilityDisabled && (player.UtilityFlaskEffects.ActiveAt(source.ItemId, now)
                || player.MagebloodBuffs.ContainsKey(source.ItemId));
            return utilityOn || player.FlaskEffects.IsActive(source.ItemId, now);
        }
        var catalog = ItemsFor(player);
        foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
        {
            if (flask.Item.MercenaryLocked) continue;
            var bt = catalog.ByHash(flask.Item.TypeHash);
            string? cls = bt?.Class;
            if (utilityDisabled && cls is "UtilityFlask" or "UtilityFlaskCritical") continue;
            bool utilityActive = !utilityDisabled && (player.UtilityFlaskEffects.ActiveAt(flask.Id, now)
                || player.MagebloodBuffs.ContainsKey(flask.Id));
            bool recoveryActive = player.FlaskEffects.IsActive(flask.Id, now);
            if (!utilityActive && !recoveryActive) continue;
            if (which == "any") return true;
            if (which == "utility" && (utilityActive || (!utilityDisabled && cls is "UtilityFlask" or "UtilityFlaskCritical"))) return true;
            if (cls is null) continue;
            if (which == "life" && cls.Equals("LifeFlask", StringComparison.OrdinalIgnoreCase)) return true;
            if (which == "mana" && cls.Equals("ManaFlask", StringComparison.OrdinalIgnoreCase)) return true;
            if (which == "hybrid" && cls.Equals("HybridFlask", StringComparison.OrdinalIgnoreCase)) return true;
            if (bt is not null && MatchesFlaskBaseSpec(bt, which)) return true;
        }
        return false;
    }

    /// <summary><c>has_buff</c>: a named core buff (<c>onslaught</c>, <c>phasing</c>, <c>arcane_surge</c>, <c>fortify</c>),
    /// a charge type (<c>endurance</c>, <c>frenzy</c>, <c>power</c>), or any <c>BuffDefinitions</c> Id.</summary>
    public static bool PlayerHasBuff(Player player, string buffName)
    {
        if (string.IsNullOrWhiteSpace(buffName)) return false;
        string key = buffName.Trim();
        switch (key.ToLowerInvariant())
        {
            case "endurance" or "endurance_charge": return ChargesOf(player).Effective(ChargeType.Endurance) > 0;
            case "frenzy" or "frenzy_charge": return ChargesOf(player).Effective(ChargeType.Frenzy) > 0;
            case "power" or "power_charge": return ChargesOf(player).Effective(ChargeType.Power) > 0;
        }
        double now = AreaTime(player);
        switch (key.ToLowerInvariant())
        {
            case "onslaught":
                if (KillOnslaughtOf(player).Until > now || player.UtilityFlaskEffects.HasOnslaughtAt(now)) return true;
                break;
            case "phasing":
                if (player.Phasing || now < player.PhasingUntil || player.Reservations.CatPhasing) return true;
                break;
            case "arcane_surge":
                if (player.SupportGems.ArcaneSurgeActiveAt(now)) return true;
                break;
            case "fortify":
            {
                var fort = FortificationOf(player);
                fort.Read(now);
                if (fort.Value.Uncapped > 0) return true;
                break;
            }
        }
        foreach (var (id, _, _, _) in ActiveTimedBuffs(player, now))
            if (id.Equals(key, StringComparison.OrdinalIgnoreCase)) return true;
        return BuffMaps().ById.TryGetValue(key, out ushort row) && player.Area.Buffs.HasActiveRow(player.Id, row);
    }

    /// <summary><c>item_is</c>: checks one or more semicolon-separated property predicates (<c>rarity=...</c>,
    /// <c>corrupted=true|false</c>, <c>mirrored=true|false</c>, <c>class=...</c>,
    /// <c>influenced=any|shaper|elder|crusader|redeemer|hunter|warlord</c>) on the event's target item (or carrier item).</summary>
    public static bool ItemMatchesCheck(Player player, EffectRules.Source? source, CombatEvent e, string spec)
    {
        if ((e.TargetItem ?? (source?.Thing as Item)) is not { } item || string.IsNullOrEmpty(spec)) return false;
        int start = 0;
        while (start < spec.Length)
        {
            int next = spec.IndexOf(';', start);
            string part = next < 0 ? spec[start..] : spec[start..next];
            if (!ItemMatchesSingleProperty(player, item, part)) return false;
            if (next < 0) break;
            start = next + 1;
        }
        return true;
    }

    static bool ItemMatchesSingleProperty(Player player, Item item, string part)
    {
        int eq = part.IndexOf('=');
        if (eq <= 0 || eq >= part.Length - 1) return false;
        string prop = part[..eq];
        string val = part[(eq + 1)..];
        switch (prop)
        {
            case "rarity":
                return item.Rarity.ToString().Equals(val, StringComparison.OrdinalIgnoreCase);
            case "corrupted":
                return item.Corrupted == val.Equals("true", StringComparison.OrdinalIgnoreCase);
            case "mirrored":
                return item.Mirrored == val.Equals("true", StringComparison.OrdinalIgnoreCase);
            case "class":
            {
                string? cls = ItemsFor(player).ByHash(item.TypeHash)?.Class;
                if (cls is null) return false;
                string normActual = cls.Replace(" ", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
                string normWant = val.Replace(" ", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
                return normActual.Equals(normWant, StringComparison.OrdinalIgnoreCase);
            }
            case "influenced":
                if (val.Equals("any", StringComparison.OrdinalIgnoreCase)) return item.Influences != ItemInfluence.None;
                if (val.Equals("none", StringComparison.OrdinalIgnoreCase)) return item.Influences == ItemInfluence.None;
                return Enum.TryParse<ItemInfluence>(val, ignoreCase: true, out var flag) && flag != ItemInfluence.None
                    && (item.Influences & flag) != 0;
            default:
                return false;
        }
    }

    static readonly FrozenSet<string> SimpleWornSlots = new HashSet<string>(StringComparer.Ordinal)
    {
        "left_ring", "right_ring", "ring", "ring_3", "body_armour", "helmet", "gloves", "boots",
        "belt", "amulet", "main_hand", "off_hand", "flask", "jewel",
    }.ToFrozenSet(StringComparer.Ordinal);

    static readonly FrozenSet<string> ValidWornTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "weapon", "one_handed_weapon", "two_handed_weapon", "melee_weapon", "ranged_weapon",
        "sword", "axe", "mace", "sceptre", "dagger", "claw", "wand", "bow", "staff", "fishing_rod",
        "shield", "quiver", "armour", "evasion", "energy_shield", "ward",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Validates a <c>worn_slot</c> slot/class/type spec at rule parse time.</summary>
    public static bool IsValidWornSlot(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return false;
        if (!spec.Contains('=', StringComparison.Ordinal))
            return SimpleWornSlots.Contains(spec);
        int start = 0;
        bool any = false;
        while (start < spec.Length)
        {
            int next = spec.IndexOf(';', start);
            string part = next < 0 ? spec[start..] : spec[start..next];
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1) return false;
            string prop = part[..eq];
            string val = part[(eq + 1)..];
            switch (prop)
            {
                case "slot":
                    if (!SimpleWornSlots.Contains(val.Trim().ToLowerInvariant().Replace(' ', '_'))) return false;
                    break;
                case "class":
                    if (string.IsNullOrWhiteSpace(val)) return false;
                    break;
                case "type":
                    if (!ValidWornTypes.Contains(val.Trim().ToLowerInvariant().Replace(' ', '_'))) return false;
                    break;
                default:
                    return false;
            }
            any = true;
            if (next < 0) break;
            start = next + 1;
        }
        return any;
    }

    static bool SlotMatchesName(byte slot, string slotName) => slotName switch
    {
        "left_ring" => slot == PlayerInventories.Ring1,
        "right_ring" => slot == PlayerInventories.Ring2,
        "ring_3" => slot == PlayerInventories.Ring3,
        "ring" => slot is PlayerInventories.Ring1 or PlayerInventories.Ring2 or PlayerInventories.Ring3,
        "body_armour" => slot == PlayerInventories.BodyArmour,
        "helmet" => slot == PlayerInventories.Helmet,
        "gloves" => slot == PlayerInventories.Gloves,
        "boots" => slot == PlayerInventories.Boots,
        "belt" => slot == PlayerInventories.Belt,
        "amulet" => slot == PlayerInventories.Amulet,
        "main_hand" => slot == PlayerInventories.Weapon1,
        "off_hand" => slot == PlayerInventories.Offhand1,
        "flask" => slot == PlayerInventories.Flask,
        "jewel" => slot == PlayerInventories.PassiveJewels,
        _ => false,
    };

    static bool MatchesItemTypeCategory(ItemCatalog catalog, ItemCatalog.BaseType bt, string typeName)
    {
        string cls = bt.Class;
        switch (typeName.Trim().ToLowerInvariant().Replace(' ', '_'))
        {
            case "one_handed_weapon":
                return cls is "One Hand Sword" or "Thrusting One Hand Sword" or "One Hand Axe" or "One Hand Mace"
                    or "Sceptre" or "Dagger" or "Rune Dagger" or "Claw" or "Wand";
            case "two_handed_weapon":
                return cls is "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace" or "Staff" or "Warstaff"
                    or "Bow" or "FishingRod";
            case "weapon":
                return cls is "One Hand Sword" or "Thrusting One Hand Sword" or "One Hand Axe" or "One Hand Mace"
                    or "Sceptre" or "Dagger" or "Rune Dagger" or "Claw" or "Wand"
                    or "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace" or "Staff" or "Warstaff"
                    or "Bow" or "FishingRod";
            case "melee_weapon":
                return cls is "One Hand Sword" or "Thrusting One Hand Sword" or "One Hand Axe" or "One Hand Mace"
                    or "Sceptre" or "Dagger" or "Rune Dagger" or "Claw"
                    or "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace" or "Staff" or "Warstaff";
            case "ranged_weapon":
                return cls is "Bow" or "Wand";
            case "sword":
                return cls is "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword";
            case "axe":
                return cls is "One Hand Axe" or "Two Hand Axe";
            case "mace":
                return cls is "One Hand Mace" or "Two Hand Mace" or "Sceptre";
            case "sceptre":
                return cls == "Sceptre";
            case "dagger":
                return cls is "Dagger" or "Rune Dagger";
            case "claw":
                return cls == "Claw";
            case "wand":
                return cls == "Wand";
            case "bow":
                return cls == "Bow";
            case "staff":
                return cls is "Staff" or "Warstaff";
            case "fishing_rod":
                return cls == "FishingRod";
            case "shield":
                return cls == "Shield";
            case "quiver":
                return cls == "Quiver";
            case "armour":
                return catalog.Defences(bt) is { ArmourMax: > 0 }
                    || cls is "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield";
            case "evasion":
                return catalog.Defences(bt) is { EvasionMax: > 0 };
            case "energy_shield":
                return catalog.Defences(bt) is { EnergyShieldMax: > 0 };
            case "ward":
                return catalog.Defences(bt) is { WardMax: > 0 };
            default:
                return false;
        }
    }

    static bool ItemMatchesWornClause(ItemCatalog catalog, Item item, byte slot, string? wantSlot, string? wantClass, string? wantType)
    {
        if (item.MercenaryLocked || PlayerInventories.IsMercenaryRow(slot)) return false;
        if (wantSlot is not null && !SlotMatchesName(slot, wantSlot)) return false;
        if (wantClass is null && wantType is null) return true;
        if (catalog.ByHash(item.TypeHash) is not { } bt) return false;
        if (wantClass is not null && !NormalizeToken(bt.Class).Equals(NormalizeToken(wantClass), StringComparison.Ordinal))
            return false;
        if (wantType is not null && !MatchesItemTypeCategory(catalog, bt, wantType))
            return false;
        return true;
    }

    static byte ResolvePlayerItemSlot(Player player, EffectRules.Source source)
    {
        byte slot = source.Slot;
        if (slot != 0) return PlayerInventories.IsMercenaryRow(slot) ? (byte)0 : slot;
        if (source.ItemId == 0) return 0;
        foreach (var (inv, worn) in EquipmentForStats(player))
            if (worn.Id == source.ItemId && !worn.Item.MercenaryLocked && !IsInactive(player, worn.Id))
                return inv;
        foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
            if (flask.Id == source.ItemId && !flask.Item.MercenaryLocked)
                return PlayerInventories.Flask;
        return 0;
    }

    /// <summary><c>worn_slot</c>: whether the rule's carrier item (or the player's own active equipped gear when not
    /// item-bound) matches the equipped slot, item class, and/or weapon/armour type; strictly isolated from mercenaries.</summary>
    public static bool MatchesWornSlot(Player player, EffectRules.Source? source, string spec)
    {
        if (player is null || player.Closed || player.LeavingArea || string.IsNullOrWhiteSpace(spec))
            return false;
        if (source is not null && (PlayerInventories.IsMercenaryRow(source.Slot)
            || (source.Thing is Item mercCheck && mercCheck.MercenaryLocked)))
            return false;

        string? wantSlot = null, wantClass = null, wantType = null;
        if (!spec.Contains('=', StringComparison.Ordinal))
        {
            wantSlot = spec;
        }
        else
        {
            int start = 0;
            while (start < spec.Length)
            {
                int next = spec.IndexOf(';', start);
                string part = next < 0 ? spec[start..] : spec[start..next];
                int eq = part.IndexOf('=');
                if (eq <= 0 || eq >= part.Length - 1) return false;
                string prop = part[..eq];
                string val = part[(eq + 1)..];
                switch (prop)
                {
                    case "slot": wantSlot = val.Trim().ToLowerInvariant().Replace(' ', '_'); break;
                    case "class": wantClass = val; break;
                    case "type": wantType = val; break;
                    default: return false;
                }
                if (next < 0) break;
                start = next + 1;
            }
        }

        var catalog = ItemsFor(player);
        // Item-carrier rule: check that exact carrier item's active player slot, class, and type.
        if (source is { Carrier: ItemCarrier, Thing: Item carrierItem })
        {
            if (source.ItemId != 0 && IsInactive(player, source.ItemId)) return false;
            byte slot = ResolvePlayerItemSlot(player, source);
            if (slot == 0) return false;
            return ItemMatchesWornClause(catalog, carrierItem, slot, wantSlot, wantClass, wantType);
        }

        // Player-scoped rule (stat/passive/skill/always/buff/area): check player's own active equipped items.
        foreach (var (row, worn) in EquipmentForStats(player))
        {
            if (IsInactive(player, worn.Id)) continue;
            if (ItemMatchesWornClause(catalog, worn.Item, row, wantSlot, wantClass, wantType))
                return true;
        }
        if (wantSlot is null or "flask")
        {
            foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
                if (ItemMatchesWornClause(catalog, flask.Item, PlayerInventories.Flask, wantSlot, wantClass, wantType))
                    return true;
        }
        return false;
    }

    static readonly FrozenSet<string> ValidSourceKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "stat", "skill", "item", "flask", "jewel", "passive", "buff", "area", "always",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Validates a <c>source_is</c> predicate specification at rule parse/compile time.</summary>
    public static bool IsValidSourceSpec(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return false;
        int start = 0;
        bool any = false;
        while (start < spec.Length)
        {
            int next = spec.IndexOf(';', start);
            string part = next < 0 ? spec[start..] : spec[start..next];
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1) return false;
            string prop = part[..eq];
            string val = part[(eq + 1)..];
            switch (prop)
            {
                case "kind":
                    if (!ValidSourceKinds.Contains(val)) return false;
                    break;
                case "slot":
                    if (!SimpleWornSlots.Contains(val.Trim().ToLowerInvariant().Replace(' ', '_'))) return false;
                    break;
                case "name":
                case "class":
                    if (string.IsNullOrWhiteSpace(val)) return false;
                    break;
                default:
                    return false;
            }
            any = true;
            if (next < 0) break;
            start = next + 1;
        }
        return any;
    }

    /// <summary><c>source_is</c>: checks provenance (<c>kind</c>, <c>name</c>), <c>slot</c>, and/or <c>class</c> of
    /// the firing rule's carrier/source.</summary>
    public static bool MatchesSourceSpec(Player player, EffectRules.Source? source, EffectRules.Rule? rule, string spec)
    {
        if (player is null || string.IsNullOrWhiteSpace(spec)) return false;
        if (source is not null && (PlayerInventories.IsMercenaryRow(source.Slot)
            || (source.Thing is Item mercItem && mercItem.MercenaryLocked)))
            return false;
        int start = 0;
        while (start < spec.Length)
        {
            int next = spec.IndexOf(';', start);
            string part = next < 0 ? spec[start..] : spec[start..next];
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1) return false;
            string prop = part[..eq];
            string val = part[(eq + 1)..];
            if (!MatchesSingleSourceClause(player, source, rule, prop, val)) return false;
            if (next < 0) break;
            start = next + 1;
        }
        return true;
    }

    static bool MatchesSingleSourceClause(Player player, EffectRules.Source? source, EffectRules.Rule? rule, string prop, string val)
    {
        switch (prop)
        {
            case "kind":
            {
                string want = val.Trim().ToLowerInvariant();
                if (source is not null)
                {
                    if (want == "flask") return source.Carrier == ItemCarrier && source.Slot == PlayerInventories.Flask;
                    if (want == "jewel") return source.Carrier == ItemCarrier && source.Slot == PlayerInventories.PassiveJewels;
                    return source.Carrier.Equals(want, StringComparison.OrdinalIgnoreCase);
                }
                if (rule is null) return false;
                if (want == "always") return rule.Always;
                if (want == "stat") return rule.Carrier is null && !rule.Always;
                return string.Equals(rule.Carrier, want, StringComparison.OrdinalIgnoreCase);
            }
            case "slot":
            {
                if (source is null) return false;
                byte slot = ResolvePlayerItemSlot(player, source);
                return slot != 0 && SlotMatchesName(slot, val.Trim().ToLowerInvariant().Replace(' ', '_'));
            }
            case "class":
            {
                if (source?.Thing is not Item item) return false;
                string? cls = ItemsFor(player).ByHash(item.TypeHash)?.Class;
                return cls is not null && NormalizeToken(cls).Equals(NormalizeToken(val), StringComparison.Ordinal);
            }
            case "name":
            {
                if (source?.Name is { } sName && sName.Equals(val, StringComparison.OrdinalIgnoreCase)) return true;
                if (source?.Thing is Item item && ItemsFor(player).ByHash(item.TypeHash) is { } bt
                    && (bt.Name.Equals(val, StringComparison.OrdinalIgnoreCase) || bt.Id.Equals(val, StringComparison.OrdinalIgnoreCase)))
                    return true;
                if (rule is not null && (val.Equals(rule.SourceKey, StringComparison.OrdinalIgnoreCase) || val.Equals(rule.Stat, StringComparison.OrdinalIgnoreCase)))
                    return true;
                return false;
            }
            default:
                return false;
        }
    }

    // Modeled StatConditions player states (+ in_grace_period). Any unmodeled key is rejected at validation time.
    static readonly FrozenDictionary<string, string?> ModeledSelfStates = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["in_grace_period"] = null,
        ["low_life"] = null,
        ["on_low_life"] = null,
        ["not_low_life"] = null,
        ["not_on_low_life"] = null,
        ["full_life"] = null,
        ["on_full_life"] = null,
        ["no_life_is_reserved"] = "_while_no_life_is_reserved",
        ["no_life_reserved"] = "_while_no_life_is_reserved",
        ["on_low_mana"] = null,
        ["low_mana"] = null,
        ["not_low_mana"] = null,
        ["not_on_low_mana"] = null,
        ["on_full_mana"] = null,
        ["full_mana"] = null,
        ["no_mana_reserved"] = "_while_no_mana_reserved",
        ["on_full_energy_shield"] = null,
        ["full_energy_shield"] = null,
        ["es_full"] = null,
        ["no_energy_shield"] = null,
        ["have_energy_shield"] = null,
        ["has_energy_shield"] = null,
        ["active_physical_aegis"] = "_while_you_have_active_physical_aegis",
        ["depleted_physical_aegis"] = "_while_you_have_depleted_physical_aegis",
        ["moving"] = null,
        ["stationary"] = null,
        ["not_moving"] = null,
        ["phasing"] = null,
        ["have_phasing"] = null,
        ["elusive"] = null,
        ["affected_by_elusive"] = null,
        ["have_elusive"] = null,
        ["fortified"] = null,
        ["have_fortify"] = null,
        ["maximum_fortification"] = null,
        ["onslaught"] = null,
        ["onslaught_is_active"] = null,
        ["have_onslaught"] = null,
        ["arcane_surge"] = null,
        ["have_arcane_surge"] = null,
        ["channelling"] = null,
        ["not_channelling"] = null,
        ["focused"] = null,
        ["during_focus"] = null,
        ["ignited"] = null,
        ["chilled"] = null,
        ["frozen"] = null,
        ["shocked"] = null,
        ["chilled_or_frozen"] = null,
        ["not_ignited_frozen_shocked"] = null,
        ["bleeding"] = null,
        ["poisoned"] = null,
        ["burning"] = null,
        ["blinded"] = null,
        ["cursed"] = "_while_cursed",
        ["not_cursed"] = "_while_not_cursed",
        ["life_leeching"] = null,
        ["mana_leeching"] = null,
        ["energy_shield_leeching"] = null,
        ["es_leeching"] = null,
        ["leeching_energy_shield"] = null,
        ["leeching"] = null,
        ["using_flask"] = null,
        ["during_flask_effect"] = null,
        ["during_any_flask_effect"] = null,
        ["affected_by_no_flasks"] = null,
        ["affected_by_a_life_flask"] = null,
        ["during_life_flask_effect"] = null,
        ["affected_by_a_mana_flask"] = null,
        ["under_effect_of_life_or_mana_flask"] = null,
        ["on_consecrated_ground"] = null,
        ["unarmed"] = null,
        ["shield"] = null,
        ["holding_shield"] = null,
        ["dual_wielding"] = null,
        ["wielding_sword"] = null,
        ["wielding_bow"] = null,
        ["holding_bow"] = null,
        ["wielding_wand"] = null,
        ["wielding_staff"] = null,
        ["holding_staff"] = null,
        ["wielding_mace_sceptre_staff"] = null,
        ["unhinged"] = "_while_unhinged",
        ["not_unhinged"] = "_while_not_unhinged",
        ["unencumbered"] = null,
        ["tincture_active"] = null,
        ["at_max_rage"] = null,
        ["in_blood_stance"] = null,
        ["in_sand_stance"] = null,
        ["changed_stance_recently"] = "_if_changed_stance_recently",
        ["do_not_have_iron_reflexes"] = "_while_do_not_have_iron_reflexes",
        ["two_highest_attributes_equal"] = "_while_two_highest_attributes_equal",
        ["avatar_of_fire"] = "_while_you_have_avatar_of_fire",
        ["do_not_have_avatar_of_fire"] = "_while_you_do_not_have_avatar_of_fire",
        ["have_beast_minion"] = "_if_you_have_beast_minion",
        ["rare_or_unique_enemy_nearby"] = NearbyRareOrUniqueFlag,
        ["cat_aspect"] = "_if_you_have_cat_aspect",
        ["cats_stealth"] = "_if_you_have_cats_stealth",
        ["cat_stealth"] = "_while_you_have_cat_stealth",
        ["cats_agility"] = "_if_you_have_cats_agility",
        ["no_frenzy_charges"] = "_while_no_frenzy_charges",
        ["any_frenzy_charges"] = "_while_have_any_frenzy_charges",
        ["at_maximum_frenzy_charges"] = "_while_at_maximum_frenzy_charges",
        ["at_max_frenzy_charges"] = "_while_at_max_frenzy_charges",
        ["at_minimum_frenzy_charges"] = "_while_at_minimum_frenzy_charges",
        ["no_power_charges"] = "_while_no_power_charges",
        ["any_power_charges"] = "_while_have_any_power_charges",
        ["at_maximum_power_charges"] = "_while_at_maximum_power_charges",
        ["at_max_power_charges"] = "_while_at_max_power_charges",
        ["at_minimum_power_charges"] = "_while_at_minimum_power_charges",
        ["no_endurance_charges"] = "_while_no_endurance_charges",
        ["any_endurance_charges"] = "_while_have_any_endurance_charges",
        ["at_maximum_endurance_charges"] = "_while_at_maximum_endurance_charges",
        ["at_max_endurance_charges"] = "_while_at_max_endurance_charges",
        ["at_minimum_endurance_charges"] = "_while_at_minimum_endurance_charges",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Validates that <paramref name="state"/> is a modeled <see cref="StatConditions"/> state key.</summary>
    public static bool IsValidSelfState(string state) =>
        !string.IsNullOrWhiteSpace(state) && ModeledSelfStates.ContainsKey(state);

    static readonly FrozenSet<string> ModeledMonsterSelfStates = new HashSet<string>(StringComparer.Ordinal)
    {
        "low_life", "full_life", "chilled", "frozen", "shocked", "ignited", "bleeding", "poisoned", "cursed",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Validates a modeled monster <c>self_state</c> key at rule compile time.</summary>
    public static bool IsValidMonsterSelfState(string state) =>
        !string.IsNullOrWhiteSpace(state) && ModeledMonsterSelfStates.Contains(state);

    /// <summary>Evaluates a validated modeled <c>self_state</c> condition for <paramref name="player"/> without
    /// falling back to true/active for unmodeled states.</summary>
    public static bool PlayerSelfState(Player player, string state, CombatEvent? e = null)
    {
        if (player is null || !ModeledSelfStates.TryGetValue(state, out string? flagKey)) return false;
        double now = AreaTime(player);
        bool alive = player.PlayerLife > 0;
        switch (state)
        {
            case "in_grace_period": return InGracePeriod(player);
            case "low_life" or "on_low_life": return PlayerIsLowLife(player);
            case "not_low_life" or "not_on_low_life": return alive && !PlayerIsLowLife(player);
            case "full_life" or "on_full_life": return PlayerIsFullLife(player);
            case "low_mana" or "on_low_mana": return alive && player.Pools.Mana > 0 && (long)player.PlayerMana * 2 <= player.Pools.Mana;
            case "not_low_mana" or "not_on_low_mana": return alive && (player.Pools.Mana == 0 || (long)player.PlayerMana * 2 > player.Pools.Mana);
            case "full_mana" or "on_full_mana": return alive && player.Pools.Mana > 0 && player.PlayerMana >= player.Pools.Mana;
            case "on_full_energy_shield" or "full_energy_shield" or "es_full": return alive && player.EnergyShield.Full;
            case "no_energy_shield": return player.EnergyShield.Current == 0;
            case "have_energy_shield" or "has_energy_shield": return alive && player.EnergyShield.Current > 0;
            case "moving": return player.Walk.Moving(now);
            case "stationary" or "not_moving": return !player.Walk.Moving(now);
            case "phasing" or "have_phasing": return PlayerHasBuff(player, "phasing");
            case "elusive" or "affected_by_elusive" or "have_elusive": return player.IsElusive;
            case "fortified" or "have_fortify": return PlayerHasBuff(player, "fortify");
            case "maximum_fortification":
            {
                var fort = FortificationOf(player);
                fort.Read(now);
                return fort.Value.Maximum > 0 && fort.Value.Uncapped >= fort.Value.Maximum;
            }
            case "onslaught" or "onslaught_is_active" or "have_onslaught": return PlayerHasBuff(player, "onslaught");
            case "arcane_surge" or "have_arcane_surge": return player.SupportGems.ArcaneSurgeActiveAt(now);
            case "focused" or "during_focus": return FocusActive(player);
            case "channelling": return player.PaidChannel is { } channelPay && ChannelPaymentActionCurrent(player, channelPay, now);
            case "not_channelling": return !(player.PaidChannel is { } notChannelPay && ChannelPaymentActionCurrent(player, notChannelPay, now));
            case "ignited": return player.ElementalAilments.Snapshot(now).Ignite;
            case "chilled": return player.ElementalAilments.Snapshot(now).Chill > 0;
            case "frozen": return player.ElementalAilments.Snapshot(now).Freeze || VaalArcticArmourActive(player, now);
            case "chilled_or_frozen":
            {
                var a = player.ElementalAilments.Snapshot(now);
                return a.Chill > 0 || a.Freeze || VaalArcticArmourActive(player, now);
            }
            case "shocked": return player.ElementalAilments.Snapshot(now).Shock > 0;
            case "not_ignited_frozen_shocked":
            {
                var a = player.ElementalAilments.Snapshot(now);
                return !a.Ignite && !a.Freeze && !VaalArcticArmourActive(player, now) && a.Shock == 0;
            }
            case "bleeding": return e is ChargeEvent.Hit bleedHit ? bleedHit.SelfBleeding : player.IncomingAilments.Bleeding(now);
            case "poisoned": return e is ChargeEvent.Hit poisonHit ? poisonHit.SelfPoisoned : player.IncomingAilments.PoisonStacks(now) > 0;
            case "burning":
                return alive && (player.ElementalAilments.Snapshot(now).Ignite
                    || (player.RighteousFire is { } rf && RighteousFireOwnerCurrentLocked(player, rf))
                    || FlameTouchedActive(player));
            case "blinded":
                return alive && player.ResourceEffectsState is ResourceEffectsState bo
                    && ResourceEffectsCurrent(player, bo) && bo.PlayerBlind.Read(now).Less > 0;
            case "life_leeching": return alive && LeechOf(player).Active(now).Life;
            case "mana_leeching": return alive && LeechOf(player).Active(now).Mana;
            case "energy_shield_leeching" or "es_leeching" or "leeching_energy_shield": return alive && LeechOf(player).Active(now).EnergyShield;
            case "leeching": return alive && LeechOf(player).Active(now) is { Life: true } or { Mana: true } or { EnergyShield: true };
            case "using_flask" or "during_flask_effect" or "during_any_flask_effect": return PlayerDuringFlask(player, "any", null);
            case "affected_by_no_flasks": return !PlayerDuringFlask(player, "any", null);
            case "affected_by_a_life_flask" or "during_life_flask_effect": return alive && player.FlaskEffects.AnyLife;
            case "affected_by_a_mana_flask": return alive && player.FlaskEffects.AnyMana;
            case "under_effect_of_life_or_mana_flask": return alive && (player.FlaskEffects.AnyLife || player.FlaskEffects.AnyMana);
            case "on_consecrated_ground": return player.FlaskGrounds.Consecrated;
            case "unarmed": return WeaponProfileFor(player).Unarmed;
            case "shield" or "holding_shield": return WeaponProfileFor(player).Shield;
            case "dual_wielding": return WeaponProfileFor(player).DualWield;
            case "wielding_sword": return WeaponProfileFor(player).Sword;
            case "wielding_bow" or "holding_bow": return WeaponProfileFor(player).Bow;
            case "wielding_wand": return WeaponProfileFor(player).Wand;
            case "wielding_staff" or "holding_staff": return WeaponProfileFor(player).Staff;
            case "wielding_mace_sceptre_staff":
            {
                var w = WeaponProfileFor(player);
                return w.Mace || w.Staff;
            }
            case "unencumbered": return IsUnencumberedSlots(player);
            case "tincture_active": return alive && player.TinctureEffects.AnyEffective;
            case "at_max_rage":
            {
                if (!alive || player.RageRetired) return false;
                var src = CurrentFrameStatSources(player) ?? player.StatSourcesCache?.Sources
                    ?? (StatGraph.InRule ? null : PlayerStatValues(player));
                int GetRageStat(uint k) => src?.GetValueOrDefault(k) ?? 0;
                var inputs = RageStats.Inputs(GetRageStat);
                int swordBonus = GetRageStat(Stat.MaximumRagePerEquippedOneHandedSword);
                if (swordBonus != 0 && RageStats.WieldingSword(ActiveMainHand(player)?.Type?.Class, ActiveOffHand(player)?.Type?.Class))
                    inputs = inputs with { MaximumBonus = ActorScale.Saturate(inputs.MaximumBonus + (long)swordBonus) };
                var value = player.Rage.Read(ProjectileWorldTime(player), inputs);
                return inputs.Maximum > 0 && value.Effective >= inputs.Maximum;
            }
            case "in_blood_stance": return StanceCatalog.Selected(player.Auras.Values) == StanceCatalog.BloodSelection;
            case "in_sand_stance": return StanceCatalog.Selected(player.Auras.Values) == StanceCatalog.SandSelection;
            default:
                return flagKey is not null && ItemConditionFlags(player, now).GetValueOrDefault(flagKey);
        }
    }

    /// <summary>Validates an <c>enemy_immune</c> keyword at rule parse time.</summary>
    public static bool IsValidEnemyImmune(string what) => what is
        "maim" or "blind" or "exposure" or "wither" or "chill" or "freeze" or "shock" or "ignite"
        or "bleed" or "bleeding" or "poison" or "curse" or "hex";

    /// <summary><c>enemy_immune</c>: whether the event's monster is immune to <paramref name="what"/>.</summary>
    public static bool MonsterIsImmune(SpawnedMonster? m, string what)
    {
        if (m is null) return false;
        var fx = m.Effects;
        return what switch
        {
            "maim" => fx[Stat.ImmuneToMaim] != 0,
            "blind" => fx[Stat.CannotBeBlinded] != 0,
            "exposure" => fx[Stat.ImmuneToExposure] != 0,
            "wither" => fx[Stat.ImmuneToWither] != 0,
            "chill" => fx[Stat.ImmuneToChill] != 0 || fx[Stat.BaseImmuneToChill] != 0
                || fx[Stat.CannotBeChilled] != 0 || fx[Stat.BaseCannotBeChilled] != 0,
            "freeze" => fx[Stat.ImmuneToFreeze] != 0 || fx[Stat.BaseImmuneToFreeze] != 0
                || fx[Stat.CannotBeFrozen] != 0 || fx[Stat.BaseCannotBeFrozen] != 0,
            "shock" => fx[Stat.ImmuneToShock] != 0 || fx[Stat.BaseImmuneToShock] != 0
                || fx[Stat.CannotBeShocked] != 0 || fx[Stat.BaseCannotBeShocked] != 0,
            "ignite" => fx[Stat.ImmuneToIgnite] != 0 || fx[Stat.BaseImmuneToIgnite] != 0
                || fx[Stat.CannotBeIgnited] != 0 || fx[Stat.BaseCannotBeIgnited] != 0,
            "bleed" or "bleeding" => fx[Stat.ImmuneToBleeding] != 0 || fx[Stat.VirtualImmuneToBleeding] != 0,
            "poison" => fx[Stat.ImmuneToPoison] != 0 || fx[Stat.CannotBePoisoned] != 0,
            "curse" => fx[Stat.ImmuneToCurses] != 0,
            "hex" => fx[Stat.ImmuneToCurses] != 0,
            _ => false,
        };
    }

    /// <summary>Validates an <c>enemy_avoids</c> keyword at rule parse time.</summary>
    public static bool IsValidEnemyAvoids(string what) => what is
        "maim" or "blind" or "chill" or "freeze" or "shock" or "ignite" or "bleed" or "bleeding" or "poison";

    /// <summary><c>enemy_avoids</c>: rolls whether the event's monster avoids <paramref name="what"/> from its
    /// avoidance stats.</summary>
    public static bool MonsterAvoids(Player player, SpawnedMonster? m, string what)
    {
        if (m is null) return false;
        var fx = m.Effects;
        int pct = what switch
        {
            "maim" => fx[Stat.AvoidMaimPctChance],
            "blind" => fx[Stat.AvoidBlindPct],
            "chill" => fx[Stat.AvoidChillPct] + fx[Stat.BaseAvoidChillPct] + fx[Stat.AvoidAllElementalStatusPct]
                + fx[Stat.MapMonstersAvoidFreezeAndChillPct] + fx[Stat.MapMonstersAvoidElementalAilmentsPct],
            "freeze" => fx[Stat.AvoidFreezePct] + fx[Stat.BaseAvoidFreezePct] + fx[Stat.AvoidAllElementalStatusPct]
                + fx[Stat.MapMonstersAvoidFreezeAndChillPct] + fx[Stat.MapMonstersAvoidElementalAilmentsPct],
            "shock" => fx[Stat.AvoidShockPct] + fx[Stat.BaseAvoidShockPct] + fx[Stat.AvoidAllElementalStatusPct]
                + fx[Stat.MapMonstersAvoidShockPct] + fx[Stat.MapMonstersAvoidElementalAilmentsPct],
            "ignite" => fx[Stat.AvoidIgnitePct] + fx[Stat.BaseAvoidIgnitePct] + fx[Stat.AvoidAllElementalStatusPct]
                + fx[Stat.MapMonstersAvoidIgnitePct] + fx[Stat.MapMonstersAvoidElementalAilmentsPct],
            "bleed" or "bleeding" => fx[Stat.AvoidBleedPct] + fx[Stat.BaseAvoidBleedPct]
                + fx[Stat.MapMonstersAvoidPoisonBleedImpalePct],
            "poison" => fx[Stat.AvoidPoisonPct] + fx[Stat.BaseAvoidPoisonPct] + fx[Stat.MapMonstersAvoidPoisonBleedImpalePct],
            _ => 0,
        };
        return pct > 0 && RandomRolls.Chance(pct, 100, AreaRng(player));
    }

    /// <summary><c>recently</c> condition inside an effect rule (with optional custom <c>seconds</c> window,
    /// default 4 seconds).</summary>
    public static bool PlayerRecentEvent(Player player, string spec)
    {
        double now = ProjectileWorldTime(player);
        int sep = spec.IndexOf('@');
        if (sep < 0) return player.RecentEvents.Happened(spec, now);
        string eventName = spec[..sep];
        if (!double.TryParse(spec[(sep + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || seconds <= 0)
            return player.RecentEvents.Happened(eventName, now);
        if (player.RecentEvents.LastWindow(eventName) is not { } window) return false;
        return now < window.From + seconds && now - window.From < seconds;
    }

    // ---- 3. Delayed and repeating rule timers (fx_timers: delay, repeat) ---------------------------------------------

    sealed class ScheduledRuleEffect
    {
        public double NextAt;
        public readonly double RepeatSeconds;
        /// <summary>Remaining executions (&gt;0: finite count; -1: unlimited while <see cref="StandingOn"/> holds).</summary>
        public int Remaining;
        public readonly bool IsStanding;
        public readonly Func<bool>? StandingOn;
        public readonly Func<double, EffectRules.Fire> BuildFire;

        public ScheduledRuleEffect(double nextAt, double repeatSeconds, int remaining, bool isStanding, Func<bool>? standingOn,
            Func<double, EffectRules.Fire> buildFire)
        {
            NextAt = nextAt;
            RepeatSeconds = repeatSeconds;
            Remaining = remaining;
            IsStanding = isStanding;
            StandingOn = standingOn;
            BuildFire = buildFire;
        }
    }

    sealed class RuleTimerSet
    {
        public readonly List<ScheduledRuleEffect> Entries = [];
    }

    static readonly RuleTable<Player, RuleTimerSet> RuleTimers = new();

    internal static bool HasPendingRuleTimers(Player player)
    {
        if (!RuleTimers.TryGetValue(player, out var timers)) return false;
        lock (timers) return timers.Entries.Count > 0;
    }

    /// <summary>Schedules a delayed and/or repeating effect for <paramref name="player"/>, driven by the grant stepper
    /// (<see cref="StepGrantsLocked(Player, double)"/>).</summary>
    internal static void ScheduleRuleTimerLocked(Player player, double delaySeconds, double repeatSeconds, int repeatCount,
        Func<bool>? standingOn, Func<double, EffectRules.Fire> buildFire, double now, Func<bool>? current = null)
    {
        double firstAt = now + Math.Max(0, delaySeconds);
        bool isStanding = standingOn is not null;
        int remaining = repeatSeconds > 0
            ? (repeatCount > 0 ? repeatCount : (isStanding ? -1 : 1))
            : 1;
        var timers = RuleTimers.GetOrCreateValue(player);
        lock (timers)
            timers.Entries.Add(new(firstAt, Math.Max(0, repeatSeconds), remaining, isStanding, standingOn ?? current, buildFire));
        StartGrantSteps(player, GrantSets.GetOrCreateValue(player));
    }

    /// <summary>Runs all due delayed/repeating rule effects up to <paramref name="now"/>.</summary>
    public static void StepRuleTimersLocked(Player player, double now)
    {
        if (!RuleTimers.TryGetValue(player, out var timers)) return;
        List<ScheduledRuleEffect>? due = null;
        lock (timers)
        {
            for (int i = timers.Entries.Count - 1; i >= 0; i--)
            {
                var entry = timers.Entries[i];
                if (player.Closed || player.LeavingArea
                    || (entry.StandingOn is { } on && !on()))
                {
                    timers.Entries.RemoveAt(i);
                    continue;
                }
                if (player.PlayerLife == 0)
                {
                    if (!entry.IsStanding) { timers.Entries.RemoveAt(i); continue; }
                    if (entry.RepeatSeconds > 0 && now >= entry.NextAt) entry.NextAt = now + entry.RepeatSeconds;
                    continue;
                }
                if (InTown(player))
                {
                    if (entry.RepeatSeconds > 0 && now >= entry.NextAt) entry.NextAt = now + entry.RepeatSeconds;
                    continue;
                }
                if (now >= entry.NextAt) (due ??= []).Add(entry);
            }
        }
        if (due is null) return;
        foreach (var entry in due)
        {
            int guard = 0;
            while (now >= entry.NextAt && guard++ < 64)
            {
                if (player.Closed || player.LeavingArea
                    || (entry.StandingOn is { } on && !on()))
                {
                    entry.Remaining = 0;
                    break;
                }
                if (player.PlayerLife == 0)
                {
                    if (!entry.IsStanding) { entry.Remaining = 0; break; }
                    if (entry.RepeatSeconds > 0) entry.NextAt = now + entry.RepeatSeconds;
                    break;
                }
                if (InTown(player))
                {
                    if (entry.RepeatSeconds > 0) entry.NextAt = now + entry.RepeatSeconds;
                    break;
                }
                double fireTime = entry.NextAt;
                var fire = entry.BuildFire(fireTime);
                try { fire.Kind.Run(fire); }
                catch (Exception ex) { Console.WriteLine($"[rules] timed effect {fire.Kind.Name} failed: {ex.Message}"); }
                if (entry.Remaining > 0) entry.Remaining--;
                if (entry.Remaining == 0 || entry.RepeatSeconds <= 0)
                {
                    entry.Remaining = 0;
                    break;
                }
                entry.NextAt += entry.RepeatSeconds;
            }
        }
        lock (timers)
            timers.Entries.RemoveAll(e => e.Remaining == 0);
    }

    internal static void ForgetRuleTimers(Player player)
    {
        if (RuleTimers.TryGetValue(player, out var timers))
            lock (timers) timers.Entries.Clear();
    }
}
