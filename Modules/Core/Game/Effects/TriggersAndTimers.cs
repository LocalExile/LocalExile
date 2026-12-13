using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>The player entered an area (trigger <c>area_enter</c>).</summary>
public sealed record AreaEnterEvent(string AreaId, int AreaLevel, bool IsTown, bool IsHideout, bool IsMap, bool IsLeagueArea) : CombatEvent;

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
        if (!EffectRules.Listens(player, EffectRules.What.AreaEnter)) return Task.CompletedTask;
        var (isTown, isHideout, isMap, isLeague) = RuleAreaInfo(player);
        int level = ServerLevels.AreaLevel(player.Layout.Id);
        EffectRules.Run(player, new AreaEnterEvent(player.Layout.Id, level, isTown, isHideout, isMap, isLeague));
        return Task.CompletedTask;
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

    /// <summary><c>during_flask</c>: <c>this_one</c>, <c>any</c>, <c>utility</c>, <c>life</c>, <c>mana</c>, or <c>hybrid</c>.</summary>
    public static bool PlayerDuringFlask(Player player, string which, EffectRules.Source? source)
    {
        double now = AreaTime(player);
        if (which == "this_one")
        {
            if (source is not { ItemId: not 0 }) return false;
            return player.UtilityFlaskEffects.Of(source.ItemId) is not null
                || player.MagebloodBuffs.ContainsKey(source.ItemId)
                || player.FlaskEffects.IsActive(source.ItemId, now);
        }
        var catalog = ItemsFor(player);
        foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
        {
            bool utilityActive = player.UtilityFlaskEffects.Of(flask.Id) is not null || player.MagebloodBuffs.ContainsKey(flask.Id);
            bool recoveryActive = player.FlaskEffects.IsActive(flask.Id, now);
            if (!utilityActive && !recoveryActive) continue;
            if (which == "any") return true;
            if (which == "utility" && utilityActive) return true;
            string? cls = catalog.ByHash(flask.Item.TypeHash)?.Class;
            if (cls is null) continue;
            if (which == "utility" && cls.Equals("UtilityFlask", StringComparison.OrdinalIgnoreCase)) return true;
            if (which == "life" && cls.Equals("LifeFlask", StringComparison.OrdinalIgnoreCase)) return true;
            if (which == "mana" && cls.Equals("ManaFlask", StringComparison.OrdinalIgnoreCase)) return true;
            if (which == "hybrid" && cls.Equals("HybridFlask", StringComparison.OrdinalIgnoreCase)) return true;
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
                if (KillOnslaughtOf(player).Until > now || player.UtilityFlaskEffects.ShowsOnslaught) return true;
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

    /// <summary>Validates a <c>worn_slot</c> slot name at rule parse time.</summary>
    public static bool IsValidWornSlot(string slot) => slot is
        "left_ring" or "right_ring" or "ring" or "body_armour" or "helmet" or "gloves" or "boots"
        or "belt" or "amulet" or "main_hand" or "off_hand" or "flask";

    /// <summary><c>worn_slot</c>: whether the rule's carrier item is equipped in the named equipment slot.</summary>
    public static bool MatchesWornSlot(Player player, EffectRules.Source? source, string slotName)
    {
        if (source is null) return false;
        byte slot = source.Slot;
        if (slot == 0 && source.ItemId != 0)
        {
            foreach (var (inv, worn) in ItemsOf(player).EquipmentSnapshot())
                if (worn.Id == source.ItemId) { slot = inv; break; }
            if (slot == 0)
            {
                foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
                    if (flask.Id == source.ItemId) { slot = PlayerInventories.Flask; break; }
            }
        }
        return slotName switch
        {
            "left_ring" => slot == PlayerInventories.Ring1,
            "right_ring" => slot == PlayerInventories.Ring2,
            "ring" => slot is PlayerInventories.Ring1 or PlayerInventories.Ring2,
            "body_armour" => slot == PlayerInventories.BodyArmour,
            "helmet" => slot == PlayerInventories.Helmet,
            "gloves" => slot == PlayerInventories.Gloves,
            "boots" => slot == PlayerInventories.Boots,
            "belt" => slot == PlayerInventories.Belt,
            "amulet" => slot == PlayerInventories.Amulet,
            "main_hand" => slot is PlayerInventories.Weapon1 or PlayerInventories.Weapon2,
            "off_hand" => slot is PlayerInventories.Offhand1 or PlayerInventories.Offhand2,
            "flask" => slot == PlayerInventories.Flask,
            _ => false,
        };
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

    /// <summary>Evaluates a named <c>fx_quantities</c> id for a rule value (<c>{"from":"quantity","id":"..."}</c>).</summary>
    public static double RuleQuantityValue(Player player, string quantityId, Func<uint, int> get)
    {
        if (string.IsNullOrWhiteSpace(quantityId)) return 0;
        switch (quantityId)
        {
            case "maximum_life": return player.Pools.Life;
            case "maximum_mana": return player.Pools.Mana;
            case "maximum_energy_shield": return player.EnergyShield.Maximum;
            case "area_level": return ServerLevels.AreaLevel(player.Layout.Id);
            case "level": return player.Pools.Level;
            case "movement_speed": return 100 + get(Stat.BaseMovementVelocityPlusPct);
            case "action_speed": return 100 + get(Stat.VirtualActionSpeedPlusPct);
            case "item_quantity": return get(Stat.ItemFoundQuantityPlusPct);
            case "item_rarity": return get(Stat.ItemFoundRarityPlusPct);
            case "armour": return get(Stat.PhysicalDamageReductionRating);
            case "evasion": return get(Stat.EvasionRating);
            case "fire_resistance": return get(Stat.BaseFireDamageResistancePct);
            case "cold_resistance": return get(Stat.BaseColdDamageResistancePct);
            case "lightning_resistance": return get(Stat.BaseLightningDamageResistancePct);
            case "chaos_resistance": return get(Stat.BaseChaosDamageResistancePct);
            case "block_chance": return get(Stat.MonsterBaseBlockPct) + get(Stat.AdditionalBlockPct);
            case "spell_block_chance": return get(Stat.BaseSpellBlockPct);
            case "critical_strike_chance": return get(Stat.CriticalStrikeChancePlusPct);
            case "critical_strike_multiplier": return 150 + get(Stat.BaseCriticalStrikeMultiplierPlus);
        }
        if (Quantities.Active(quantityId))
        {
            double constant = Quantities.Constant(quantityId, double.NaN);
            if (!double.IsNaN(constant)) return constant;
        }
        if (Program.Stats.Key(quantityId) is uint statKey) return get(statKey);
        return 0;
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
