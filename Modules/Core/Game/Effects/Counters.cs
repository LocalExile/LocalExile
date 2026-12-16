using System.Collections.Concurrent;

/// <summary>
/// What a rule can count: "for each" (a value's "per") and a check's number ("at_least"). A counter is read when the
/// character's stats are built (Build: stats, worn items, which only change with a stat build), or when the rule fires
/// (Live: the event's enemy, the character's life and charges now). A family answers every name with its prefix
/// ("stat:strength", "equipped:magic"). Modules and mods add their own with <see cref="RegisterCounter"/> and
/// <see cref="RegisterCounterFamily"/>; they reach the rules at the next table load.
/// </summary>
public static partial class EffectRules
{
    /// <summary>One thing to count. Events: the events a live counter answers (null: any).</summary>
    public sealed record Counter(string Name, Func<Player, Func<uint, int>, double>? Build, Func<Player, CombatEvent, double>? Live)
    {
        public What[]? Events { get; init; }
        public bool IsLive => Live is not null;
        internal Func<Player, CombatEvent?, Source?, double>? LiveWithSource { get; init; }
        internal bool CanBuild => Build is not null || LiveWithSource is not null;
        internal bool TryBuild(Player? player, Func<uint, int> get, out double value)
        {
            if (player is not null && Build is not null) { value = Build(player, get); return true; }
            if (player is not null && LiveWithSource is not null) { value = LiveWithSource(player, null, null); return true; }
            value = 0;
            return false;
        }
    }

    static readonly ConcurrentDictionary<string, Counter> Counters = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, Func<string, Counter?>> CounterFamilies = new(StringComparer.Ordinal);

    /// <summary>Registers a global counter usable in rule expressions until disposed.</summary>
    public static IDisposable RegisterCounter(Counter counter)
    {
        lock (Gate)
        {
            Counters[counter.Name] = counter;
            InvalidateLocked();
        }
        return new CounterHandle(() =>
        {
            lock (Gate)
            {
                if (Counters.TryGetValue(counter.Name, out var existing) && ReferenceEquals(existing, counter))
                {
                    Counters.TryRemove(counter.Name, out _);
                    InvalidateLocked();
                }
            }
        });
    }

    /// <summary>Registers a scoped counter owned by <paramref name="owner"/>; disposing or unloading
    /// <paramref name="owner"/> removes it cleanly and bumps rule table revisions.</summary>
    public static IDisposable RegisterCounter(string owner, Counter counter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentNullException.ThrowIfNull(counter);
        ArgumentException.ThrowIfNullOrWhiteSpace(counter.Name);
        return Own(owner, ApplyOverlay(owner, [], [], v => v.Values[counter.Name] = counter));
    }

    /// <summary>Every name that starts with <paramref name="prefix"/> (its own ":" included) is asked of
    /// <paramref name="make"/> with the rest of the name; null when that name means nothing.</summary>
    public static IDisposable RegisterCounterFamily(string prefix, Func<string, Counter?> make)
    {
        lock (Gate)
        {
            CounterFamilies[prefix] = make;
            InvalidateLocked();
        }
        return new CounterHandle(() =>
        {
            lock (Gate)
            {
                if (CounterFamilies.TryGetValue(prefix, out var existing) && ReferenceEquals(existing, make))
                {
                    CounterFamilies.TryRemove(prefix, out _);
                    InvalidateLocked();
                }
            }
        });
    }

    /// <summary>Registers a scoped counter family owned by <paramref name="owner"/>; disposing or unloading
    /// <paramref name="owner"/> removes it cleanly and bumps rule table revisions.</summary>
    public static IDisposable RegisterCounterFamily(string owner, string prefix, Func<string, Counter?> make)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(make);
        return Own(owner, ApplyOverlay(owner, [], [], v => v.Families[prefix] = make));
    }

    sealed class CounterHandle(Action dispose) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) dispose();
        }
    }

    public static Counter? FindCounter(string name) => VocabularyFor(null).FindCounter(name);

    /// <summary>The counter a rule names, refused when it is not there or the event cannot answer it.</summary>
    static Counter CounterFor(string name, What when, string whenName, Vocabulary vocabulary)
    {
        var counter = vocabulary.FindCounter(name) ?? throw new FormatException($"nothing counts \"{name}\"");
        if (counter.IsLive && when == What.Worn) throw new FormatException($"\"{name}\" is read when a rule fires, and a \"worn\" rule does not fire");
        if (counter.Events is { } events && !events.Contains(when)) throw new FormatException($"the event \"{whenName}\" has no \"{name}\"");
        return counter;
    }

    // What the server counts itself. Live counts read the event's enemy at the event's own time where its site gave one.
    static readonly bool BuiltinCounters = AddBuiltinCounters();

    static bool AddBuiltinCounters()
    {
        void Live(string name, Func<Player, CombatEvent, double> read, params What[] events) =>
            Counters[name] = new(name, null, read) { Events = events.Length == 0 ? null : events };

        // The enemy of the event.
        Live("poisons", (p, e) => e switch
        {
            ChargeEvent.Kill k => k.Poisons,
            HitLanded { Monster: { } m } h => m.Poisons.Stacks(h.At ?? Game.ProjectileWorldTime(p)),
            _ => 0,
        }, What.Hit, What.Kill);
        Live("curses", (p, e) => e is HitLanded { Monster: { } m } h
            ? m.ExistingCurses?.CountActive(h.At ?? Game.ProjectileWorldTime(p), includeMarks: false) ?? 0 : 0, What.Hit);
        // The monster's hit that reached the actor.
        Live("physical_taken", (_, e) => e is ChargeEvent taken ? taken.PhysicalTaken : 0, What.WhenHit, What.Block);
        // The actor now.
        Live("life", (p, _) => p.PlayerLife);
        Live("mana", (p, _) => p.PlayerMana);
        Live("maximum_life", (p, _) => p.Pools.Life);
        Live("maximum_mana", (p, _) => p.Pools.Mana);
        Live("missing_life", (p, _) => Math.Max(0, (double)p.Pools.Life - p.PlayerLife));
        Live("missing_mana", (p, _) => Math.Max(0, (double)p.Pools.Mana - p.PlayerMana));
        foreach (var type in new[] { ChargeType.Endurance, ChargeType.Frenzy, ChargeType.Power })
            Live(Charges.Name(type) + "_charges", (p, _) => Game.ChargesOf(p).Effective(type));
        Live("charges", (p, _) => Game.ChargesOf(p) is var c ? c.Effective(ChargeType.Endurance) + c.Effective(ChargeType.Frenzy) + c.Effective(ChargeType.Power) : 0);
        Live("minions", (p, _) => Game.LivingMinions(p).Count);
        Live("rule_projectiles", (p, _) => Game.RuleProjectilesOf(p).Count);
        Live("nearby_enemies", (p, e) => Game.ResolveEnemiesLocked(p, e, "enemies_near", "self", 60, 0, Game.ProjectileWorldTime(p)).Count);
        Live("nearby_allies", (p, _) => Game.ResolvePlayersLocked(p, "allies_near", 60, excludeSelf: true, Game.ProjectileWorldTime(p)).Count
            + Game.ResolveMinionsLocked(p, "allies_near", [], 60, playersOnly: false, Game.ProjectileWorldTime(p)).Count);

        // The area's level (value: area_level).
        Counters["area_level"] = new("area_level", (p, _) => ServerLevels.AreaLevel(p.Layout.Id), null);
        // Any stat of the actor (a carrier's first, for a carrier's rule): "stat:strength".
        CounterFamilies["stat:"] = name => Program.Stats.Key(name) is uint key ? new("stat:" + name, (_, get) => get(key), null) : null;
        // Stored actor counters changed by the "count" action ("counter:stacks", "enemy_counter:stacks").
        CounterFamilies["counter:"] = name => string.IsNullOrEmpty(name) ? null
            : new("counter:" + name, null, (p, _) => Game.RuleCounterValue(p, name, Game.ProjectileWorldTime(p)));
        CounterFamilies["enemy_counter:"] = name => string.IsNullOrEmpty(name) ? null
            : new("enemy_counter:" + name, null, (p, e) => e.Monster is { } m ? Game.RuleCounterValue(m, name, Game.ProjectileWorldTime(p)) : 0);
        // Worn, active items: "equipped:total", "equipped:magic", "equipped:corrupted", "equipped:shaper",
        // "equipped:dagger" ... (EquipmentConditionValues' names without "equipped_").
        CounterFamilies["equipped:"] = name => EquipmentCounts.Contains(name)
            ? new("equipped:" + name, (p, _) => EquippedValues(p).GetValueOrDefault(name is "magic_ring_equipped" or "shield_block_chance" ? name : "equipped_" + name), null)
            : null;
        return true;
    }

    static readonly HashSet<string> EquipmentCounts = new(StringComparer.Ordinal)
    {
        "total", "normal", "magic", "rare", "unique", "corrupted", "uncorrupted", "dagger", "one_handed_sword",
        "shaper", "elder", "crusader", "redeemer", "hunter", "warlord", "unique_influence_amoung_equipped_non_amulet",
        "magic_ring_equipped", "shield_block_chance",
    };

    static Dictionary<string, int> EquippedValues(Player player)
    {
        var equipment = Game.EquipmentForStats(player);
        var active = equipment.Where(e => !Game.IsInactive(player, e.Item.Id)).Select(e => e.Item.Item).ToArray();
        return Game.EquipmentConditionValues(equipment, Game.ItemsFor(player), active);
    }
}
