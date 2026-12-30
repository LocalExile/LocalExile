using DamageType = GameServer.Core.World.DamageType;
using GameServer.Core.Protocol.Instance;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;

public static partial class Game
{
    // Grants: one actor's rule gives other actors a bundle of stats (Bundles.cs).
    //
    //   who gets it ("to")   how long
    //   enemies_area         while the rule stands, or for "seconds" from an event: every living enemy in the area
    //   enemies_near         while the rule stands, or for "seconds" from an event: enemies within "radius" cells
    //                        (around "of": self or enemy; optional "count" nearest cap; bundle's reach when 0)
    //   enemy                the enemy of the event (the one hit, or the one that hit the actor), for "seconds"
    //   self                 the actor: while the rule stands, or for "seconds" from an event
    //   players_area         while the rule stands, or for "seconds" from an event: every player in the area
    //   allies_near          while the rule stands, or for "seconds" from an event: players (and minions unless
    //                        players_only) within "radius" cells, including self unless exclude_self
    //   minions              while the rule stands, or for "seconds" from an event: the actor's living minions
    //                        (optional "kinds" filter and optional "radius")
    //
    // A player carries a bundle as stats of its own (standing stats, or a timed buff). A monster or minion carries it
    // as a SpawnedMonster temporary stat source (key "fx:<player id>:..."). Everything a player gave comes off when
    // they leave (ForgetGrants).

    /// <summary>How often the standing grants are checked against the area's actors, in milliseconds.</summary>
    const int GrantStepMs = 200;

    // Each grant owns one snapshot shared by its recipients. Keep the stat marker constant so
    // resistance changes need neither a monster stat rebuild nor a reference back to the player.
    sealed class SharedResistance : Dictionary<uint, int>
    {
        readonly DamageType[] types;
        readonly int?[] values = new int?[5];
        public SharedResistance(string type)
        {
            types = type == "elemental" ? [DamageType.Fire, DamageType.Cold, DamageType.Lightning]
                : [Enum.Parse<DamageType>(type, ignoreCase: true)];
            this[SharedResistanceMarker] = 1;
        }
        public int? For(DamageType type) => values[(int)type];
        public void Refresh(Player source)
        {
            foreach (var type in types)
                values[(int)type] = GameServer.Core.World.DamageModel.Capped(Resistance(source, type), MaxResistance(source, type));
        }
    }
    static readonly uint EyeOfMaliceMarker = Stat.Of("server_eye_of_malice");
    static readonly uint SharedResistanceMarker = Stat.Of("server_shared_resistance");

    sealed record StandingGrant(string Key, string Name, string To, IReadOnlyDictionary<uint, int> Stats, double Radius, Func<bool> On)
    {
        public bool Told;
        public volatile bool Ended;
        /// <summary>The buff its carriers are shown with; null for none.</summary>
        public ushort? Shows { get; init; }
        /// <summary>Stats formatted for players (for <c>players_area</c> and <c>allies_near</c>).</summary>
        public (uint Key, int Value)[]? ForPlayers { get; init; }
        /// <summary>Stats translated for monsters/minions (for <c>allies_near</c> when minions are included).</summary>
        public IReadOnlyDictionary<uint, int>? MonsterStats { get; init; }
        /// <summary>For <c>enemies_near</c>: max nearest enemies (0 = all within radius).</summary>
        public int Count { get; init; }
        /// <summary>For <c>allies_near</c>: skip minions when true.</summary>
        public bool PlayersOnly { get; init; }
        /// <summary>For <c>allies_near</c>: skip the giver itself when true.</summary>
        public bool ExcludeSelf { get; init; }
        /// <summary>The bundle granted (kept for projecting runtime <c>fx_rules</c> onto recipients).</summary>
        public StatBundle? Bundle { get; init; }
        /// <summary>For <c>minions</c>: optional kind/skill names to match (empty = all).</summary>
        public string[] Kinds { get; init; } = [];
        /// <summary>Per-player live range box for <c>players_area</c> / <c>allies_near</c>.</summary>
        public readonly Dictionary<Player, StrongBox<bool>> PlayerStates = [];
        /// <summary>Minions currently carrying this standing grant (tracked for clean removal on range exit or end).</summary>
        public readonly Dictionary<uint, SpawnedMonster> MinionGiven = [];
    }

    /// <summary>A timed buff without a buff of the client's to show.</summary>
    const ushort NoBuffRow = ushort.MaxValue;
    static readonly RuleTable<IReadOnlyDictionary<uint, int>, BuffSpec> GrantSpecs = new();
    sealed record MonsterGrantTable(IReadOnlyList<GameServer.Storage.GameDataStore.FxReadsAsRow> Rows, IReadOnlyDictionary<uint, int> Translated);
    static readonly RuleTable<IReadOnlyDictionary<uint, int>, MonsterGrantTable> GrantsForMonsters = new();

    /// <summary>A bundle's stats as a monster reads them: a stat the tables name another for (fx_reads_as, actor
    /// "monster": elemental damage taken is the three elements' on a monster) is given as that one, times its scale;
    /// every other stat as it is.</summary>
    static IReadOnlyDictionary<uint, int> ForMonsters(IReadOnlyDictionary<uint, int> stats, LeagueRuntime? league = null)
    {
        var rows = EffectRules.ReadsAsFor(league);
        if (GrantsForMonsters.TryGetValue(stats, out var cached) && ReferenceEquals(cached.Rows, rows))
            return cached.Translated;
        var reads = MonsterReadsAs(rows);
        IReadOnlyDictionary<uint, int> translated;
        if (reads.Count == 0 || !stats.Keys.Any(reads.ContainsKey)) translated = stats;
        else
        {
            var result = new Dictionary<uint, int>();
            foreach (var (stat, value) in stats)
                if (reads.TryGetValue(stat, out var others))
                    foreach (var (other, scale) in others)
                        result[other] = ActorScale.Saturate(result.GetValueOrDefault(other) + (long)Math.Round(value * scale, MidpointRounding.AwayFromZero));
                else result[stat] = ActorScale.Saturate((long)result.GetValueOrDefault(stat) + value);
            translated = result;
        }
        translated = translated.ToFrozenDictionary();
        GrantsForMonsters.AddOrUpdate(stats, new(rows, translated));
        return translated;
    }

    sealed record MonsterReadsCache(IReadOnlyList<GameServer.Storage.GameDataStore.FxReadsAsRow> Rows, Dictionary<uint, (uint Stat, double Scale)[]> Map);
    static MonsterReadsCache? _monsterReads;
    static Dictionary<uint, (uint Stat, double Scale)[]> MonsterReadsAs(IReadOnlyList<GameServer.Storage.GameDataStore.FxReadsAsRow> rows)
    {
        var known = Volatile.Read(ref _monsterReads);
        if (known is not null && ReferenceEquals(known.Rows, rows)) return known.Map;
        var map = rows.Where(r => r.Actor == "monster" && Program.Stats.Key(r.Stat) is not null && Program.Stats.Key(r.Reads) is not null)
            .GroupBy(r => Program.Stats.Key(r.Stat)!.Value)
            .ToDictionary(g => g.Key, g => g.Select(r => (Program.Stats.Key(r.Reads)!.Value, r.Scale)).ToArray());
        Volatile.Write(ref _monsterReads, new(rows, map));
        return map;
    }

    sealed class GrantSet
    {
        public StandingGrant[] Standing = [];
        public readonly Dictionary<(SpawnedMonster Monster, string Key), (uint Id, double Until, ushort? Shows)> Timed = [];
        public readonly Dictionary<string, double> TimedArea = new(StringComparer.Ordinal);
        public int Serial;
        public object? Stepper;
    }

    static readonly RuleTable<Player, GrantSet> GrantSets = new();
    static readonly RuleTable<SpawnedMonster, StrongBox<bool>> GrantLifeFollows = new();
    static readonly RuleTable<SpawnedMonster, Dictionary<string, (uint Source, ushort Row)>> GrantRows = new();
    // A bundle at one roll and effect, built once: an on-hit grant asks for the same one at every hit.
    static readonly RuleTable<StatBundle, System.Collections.Concurrent.ConcurrentDictionary<(double, double, double, int), IReadOnlyDictionary<uint, int>>> BundleRolls = new();

    static IReadOnlyDictionary<uint, int> BundleAt(StatBundle bundle, double roll, double effect, double own) =>
        BundleRolls.GetOrCreateValue(bundle).GetOrAdd((roll, effect, own, ModScaling.Version), key => bundle.At(key.Item1, key.Item2, key.Item3));

    static BuffSpec BuffSpecForGrant(StatBundle bundle, IReadOnlyDictionary<uint, int> stats) =>
        GrantSpecs.GetValue(stats, given => new($"grant:{bundle.Name}", bundle.Shows ?? NoBuffRow, [.. given.Select(s => (s.Key, s.Value))]));

    /// <summary>A "worn" rule's grant starts: the bundle goes to whoever its "to" names for as long as the rule stands.</summary>
    static void StandGrant(EffectRules.Standing standing)
    {
        var player = standing.Conn;
        var bundle = (StatBundle)standing.Data!;
        double Number(string name) => standing.Values[Array.IndexOf(standing.Kind.Values, name)];
        string to = standing.Word("to") ?? "";
        if (to is "enemy" or "item_target") return;   // event-only targets
        if (bundle.OfLine)
        {
            // The giving line's own template: what it gives, how far and what it shows as come from the game's data.
            if (standing.Source?.Thing is not Item item || LineBundle(item, standing.Stat, ItemsFor(player).Mods) is not { } own)
            {
                Console.WriteLine($"[rules] a grant of \"the line's own\" found no line with a template for {Program.Stats.Name(standing.Stat)}");
                return;
            }
            bundle = own;
        }
        var stats = BundleAt(bundle, Number("roll"), Number("effect"), Number("own"));
        if (stats.Count == 0) return;

        if (to == "self")
        {
            GainStandingStats(player, [.. stats.Select(s => (s.Key, s.Value))], standing.On);
            Console.WriteLine($"[gateway] {player.Connection.Remote} has \"{bundle.Name}\" ({stats.Count} stat(s)) while its line is there");
            return;
        }
        if (to == "item_self")
        {
            if (ResolveItem(standing.Source, null, to) is not { } itemTarget) return;
            var itemSet = GrantSets.GetOrCreateValue(player);
            string key;
            lock (itemSet) key = $"fx:{player.Id}:{++itemSet.Serial}:{bundle.Name}";
            SetItemRuleGrant(itemTarget.Item, key, stats, standing.On);
            MarkPlayerStats(player, PlayerStatStep.Sources);
            return;
        }
        if (to == "area")
        {
            if (player.Area is null) return;
            var areaSet = GrantSets.GetOrCreateValue(player);
            string key;
            lock (areaSet) key = $"fx:{player.Id}:{++areaSet.Serial}:area:{bundle.Name}";
            SetAreaRuleGrant(player.Area, key, stats, () => standing.On() && !player.Closed && !player.LeavingArea);
            return;
        }
        if (to is not ("enemies_area" or "enemies_near" or "players_area" or "allies_near" or "minions")) return;

        double radius = to is "enemies_near" or "allies_near" or "minions"
            ? (Number("radius") > 0 ? Number("radius") : bundle.Radius)
            : 0;
        if (to is "enemies_near" or "allies_near" && radius <= 0)
        {
            Console.WriteLine($"[rules] a grant of \"{bundle.Name}\" to {to} has no radius: neither its row nor the bundle says one");
            return;
        }
        int count = to == "enemies_near" && Number("count") > 0 ? (int)Math.Floor(Number("count")) : 0;
        string? flags = standing.Word("flags");
        bool playersOnly = TargetFlag(flags, "players_only");
        bool excludeSelf = TargetFlag(flags, "exclude_self");
        string[] kinds = ParseTargetKinds(standing.Word("kinds"));

        var set = GrantSets.GetOrCreateValue(player);
        bool hasPlayers = to is "players_area" or "allies_near";
        var monsterStats = ForMonsters(stats, LeagueFor(player));
        // Keep Eye separate from unrelated resistance increases so overlapping helmets apply once.
        if (standing.Stat == Stat.LocalDisplayFireAndColdResistDebuff)
            monsterStats = new Dictionary<uint, int> { [EyeOfMaliceMarker] = monsterStats.GetValueOrDefault(Stat.FireDamageResistancePlusPct) };
        lock (set)
            set.Standing = [.. set.Standing, new($"fx:{player.Id}:{++set.Serial}:{bundle.Name}", bundle.Name, to,
                hasPlayers ? stats : monsterStats, radius, standing.On)
                {
                    Shows = bundle.Shows,
                    ForPlayers = hasPlayers ? [.. stats.Select(s => (s.Key, s.Value))] : null,
                    MonsterStats = monsterStats,
                    Bundle = bundle,
                    Count = count,
                    PlayersOnly = playersOnly,
                    ExcludeSelf = excludeSelf,
                    Kinds = kinds,
                }];
        string audience = to switch
        {
            "players_area" => "the players in the area",
            "allies_near" => $"allies within {radius:0} cells",
            "minions" => kinds.Length > 0 ? $"minions ({string.Join(", ", kinds)})" : "minions",
            "enemies_near" => $"enemies within {radius:0} cells",
            _ => "the enemies in the area",
        };
        Console.WriteLine($"[gateway] {player.Connection.Remote} gives \"{bundle.Name}\" ({stats.Count} stat(s)) to {audience} while its line is there");
        StartGrantSteps(player, set);
    }

    static void StandListedStats(Player player, EffectRules.Source? source, string to, (uint Key, int Value)[] scaled, Func<bool> on)
    {
        if (scaled.Length == 0) return;
        var map = new Dictionary<uint, int>(scaled.Length);
        foreach (var (statKey, statValue) in scaled)
            map[statKey] = ActorScale.Saturate((long)map.GetValueOrDefault(statKey) + statValue);
        if (to == "item_self")
        {
            if (ResolveItem(source, null, to) is not { } itemTarget) return;
            var set = GrantSets.GetOrCreateValue(player);
            string key;
            lock (set) key = $"fx:{player.Id}:{++set.Serial}:stats";
            SetItemRuleGrant(itemTarget.Item, key, map, on);
            MarkPlayerStats(player, PlayerStatStep.Sources);
            return;
        }
        if (to == "area" && player.Area is not null)
        {
            var set = GrantSets.GetOrCreateValue(player);
            string key;
            lock (set) key = $"fx:{player.Id}:{++set.Serial}:area_stats";
            SetAreaRuleGrant(player.Area, key, map, () => on() && !player.Closed && !player.LeavingArea);
        }
    }

    /// <summary>An event's grant: the bundle goes to the resolved target(s) for "seconds"; a later one restarts the time.</summary>
    static void GrantOnEvent(EffectRules.Fire fire)
    {
        string to = fire.Word("to") ?? "";
        double seconds = fire.Number("seconds");
        if (seconds <= 0 && to is not ("item_self" or "item_target")) return;
        var player = fire.Conn;
        var bundle = (StatBundle)fire.Data!;
        if (bundle.OfLine)
        {
            if (fire.Source?.Thing is not Item item || LineBundle(item, fire.Stat, ItemsFor(player).Mods) is not { } own) return;
            bundle = own;
        }
        var stats = BundleAt(bundle, fire.Number("roll"), fire.Number("effect"), fire.Number("own"));
        if (stats.Count == 0) return;

        var hit = fire.Event as HitLanded;
        var taken = fire.Event as ChargeEvent;
        double now = hit?.At ?? taken?.HitAt ?? ProjectileWorldTime(player);
        var league = LeagueFor(player);

        if (to is "item_self" or "item_target")
        {
            if (ResolveItem(fire.Source, fire.Event, to) is not { } itemTarget) return;
            string key = $"fx:{player.Id}:hit:item:{bundle.Name}";
            double until = seconds > 0 ? now + seconds : double.PositiveInfinity;
            SetItemRuleGrant(itemTarget.Item, key, stats, null, until);
            MarkPlayerStats(player, PlayerStatStep.Sources);
            return;
        }

        if (to == "area")
        {
            if (player.Area is null) return;
            var set = GrantSets.GetOrCreateValue(player);
            string key = $"fx:{player.Id}:hit:area:{bundle.Name}";
            double until = now + seconds;
            SetAreaRuleGrant(player.Area, key, stats, null, until);
            lock (set) set.TimedArea[key] = until;
            StartGrantSteps(player, set);
            return;
        }

        if (to is "self" or "players_area" or "allies_near")
        {
            double radius = to == "allies_near" ? (fire.Number("radius") > 0 ? fire.Number("radius") : bundle.Radius) : 0;
            string? flags = fire.Word("flags");
            bool excludeSelf = TargetFlag(flags, "exclude_self");
            bool playersOnly = TargetFlag(flags, "players_only");
            var spec = BuffSpecForGrant(bundle, stats);
            foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                GainTimedBuffLocked(recipient, spec, seconds, 1, ReferenceEquals(recipient, player) ? fire.Now : AreaTime(recipient));
            if (to == "allies_near" && !playersOnly)
                ApplyTimedMonsterGrantsLocked(player, bundle, ForMonsters(stats, league),
                    ResolveMinionsLocked(player, to, [], radius, playersOnly: false, now).Select(m => (m.Minion.Id, m.Minion.Monster)),
                    now + seconds);
            return;
        }

        if (to == "minions")
        {
            double radius = fire.Number("radius");
            string[] kinds = ParseTargetKinds(fire.Word("kinds"));
            var minions = ResolveMinionsLocked(player, to, kinds, radius, playersOnly: false, now);
            if (minions.Count > 0)
                ApplyTimedMonsterGrantsLocked(player, bundle, ForMonsters(stats, league),
                    minions.Select(m => (m.Minion.Id, m.Minion.Monster)), now + seconds);
            return;
        }

        if (to is "enemy" or "enemies_near" or "enemies_area")
        {
            double radius = to == "enemies_near" ? (fire.Number("radius") > 0 ? fire.Number("radius") : bundle.Radius) : 0;
            double count = fire.Number("count");
            string of = fire.Word("of") ?? "self";
            var enemies = ResolveEnemiesLocked(player, fire.Event, to, of, radius, count, now);
            if (enemies.Count > 0)
                ApplyTimedMonsterGrantsLocked(player, bundle, ForMonsters(stats, league),
                    enemies.Select(e => (e.Id, e.Monster)), now + seconds);
        }
    }

    static void ApplyTimedMonsterGrantsLocked(Player player, StatBundle bundle, IReadOnlyDictionary<uint, int> monsterStats,
        IEnumerable<(uint Id, SpawnedMonster Monster)> targets, double until)
    {
        string key = $"fx:{player.Id}:hit:{bundle.Name}";
        var set = GrantSets.GetOrCreateValue(player);
        bool any = false;
        foreach (var (id, m) in targets)
        {
            if (id == 0 || m.Dead || m.Life == 0) continue;
            bool rowChanged;
            lock (set)
            {
                rowChanged = set.Timed.TryGetValue((m, key), out var old) && old.Shows != bundle.Shows;
                set.Timed[(m, key)] = (id, until, bundle.Shows);
            }
            if (rowChanged || !m.TemporaryStats.TryGetValue(key, out var has) || !ReferenceEquals(has, monsterStats))
                ChangeGrantLocked(player, id, m, key, monsterStats, bundle.Shows, bundle: bundle);
            any = true;
        }
        if (any) StartGrantSteps(player, set);
    }

    static void StartGrantSteps(Player player, GrantSet set)
    {
        object lease;
        lock (set)
        {
            if (set.Stepper is not null || !Pending()) return;
            set.Stepper = lease = new object();
        }
        EveryAsPlayer(player, GrantStepMs, () =>
        {
            lock (set)
            {
                if (set.Stepper != lease) return false;
                if (Pending()) return true;
                set.Stepper = null;
                return false;
            }
        }, StepGrants, stopped: () =>
        {
            // Cancellation on absence skips the keep predicate. A fresh grant may
            // already have acquired the next lease when an idle timer stops.
            lock (set)
                if (set.Stepper == lease) set.Stepper = null;
        });

        bool Pending() => set.Standing.Length > 0 || set.Timed.Count > 0
            || set.TimedArea.Count > 0 || HasPendingRuleTimers(player);
    }

    // One step: each standing grant is on exactly the living actors it names, and timed ones that ran out come off.
    static Task StepGrants(Player player)
    {
        if (!CurrentGameWork || !GrantSets.TryGetValue(player, out var set)) return Task.CompletedTask;
        using (ProjectileMutation(player))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return Task.CompletedTask;
            StepGrantsLocked(player, set, ProjectileWorldTime(player), AreaTime(player));
        }
        return Task.CompletedTask;
    }

    /// <summary>One step now, for a caller that is already inside the area's work (and for tests).</summary>
    public static void StepGrantsLocked(Player player, double now) =>
        StepGrantsLocked(player, now, now);

    static void StepGrantsLocked(Player player, double now, double timerNow)
    {
        if (GrantSets.TryGetValue(player, out var set)) StepGrantsLocked(player, set, now, timerNow);
        else StepRuleTimersLocked(player, timerNow);
    }

    static void StepGrantsLocked(Player player, GrantSet set, double now, double? timerNow = null)
    {
        StandingGrant[] all;
        lock (set) all = set.Standing;
        if (all.Length > 0)
        {
            var ruleOn = new bool[all.Length];
            var on = new bool[all.Length];
            bool paused = player.PlayerLife == 0 || InTown(player);
            bool ended = false, near = false, hasEnemyGrants = false;
            for (int i = 0; i < all.Length; i++)
            {
                ruleOn[i] = all[i].On();
                on[i] = !paused && ruleOn[i];
                ended |= !ruleOn[i];
                near |= on[i] && all[i].Radius > 0;
                hasEnemyGrants |= all[i].To is "enemies_area" or "enemies_near";
            }
            var at = near ? player.Walk.Position(now) : default;
            var gained = new int[all.Length];

            // 1. Player grants: players_area and allies_near (with live range tracking and optional aura buff).
            for (int i = 0; i < all.Length; i++)
            {
                var grant = all[i];
                if (grant.ForPlayers is not { } forPlayers) continue;
                var wanted = new HashSet<Player>();
                if (on[i])
                {
                    foreach (var other in ResolvePlayersLocked(player, grant.To, grant.Radius, grant.ExcludeSelf, now))
                        if (other.PlayerLife > 0 && !InTown(other))
                            wanted.Add(other);
                }
                foreach (var other in wanted)
                {
                    if (!grant.PlayerStates.TryGetValue(other, out var box))
                    {
                        box = new StrongBox<bool>(true);
                        grant.PlayerStates[other] = box;
                        var capturedBox = box;
                        GainStandingStats(other, forPlayers,
                            () => capturedBox.Value && player.PlayerLife > 0 && !InTown(player)
                                && other.PlayerLife > 0 && !InTown(other),
                            alive: () => !grant.Ended && grant.On()
                                && !player.Closed && !player.LeavingArea && !other.Closed && !other.LeavingArea);
                        if (grant.Shows is ushort row) player.Area.Buffs.Set(other.Id, new(row, player.Id));
                        gained[i]++;
                    }
                    else if (!box.Value)
                    {
                        box.Value = true;
                        if (grant.Shows is ushort row) player.Area.Buffs.Set(other.Id, new(row, player.Id));
                        MarkPlayerStats(other, PlayerStatStep.Sources);
                        gained[i]++;
                    }
                }
                foreach (var (other, box) in grant.PlayerStates.ToArray())
                {
                    bool departed = other.Closed || other.LeavingArea;
                    if (!departed && (!box.Value || wanted.Contains(other))) continue;
                    if (departed) grant.PlayerStates.Remove(other);
                    if (!box.Value) continue;
                    box.Value = false;
                    if (grant.Shows is ushort row && !departed)
                        player.Area.Buffs.Clear(other.Id, row, player.Id);
                    if (!departed) MarkPlayerStats(other, PlayerStatStep.Sources);
                }
            }

            // 2. Minion grants: minions (with kinds/radius) and allies_near (when !PlayersOnly).
            for (int i = 0; i < all.Length; i++)
            {
                var grant = all[i];
                if (grant.To != "minions" && !(grant.To == "allies_near" && !grant.PlayersOnly)) continue;
                var monsterStats = grant.MonsterStats ?? grant.Stats;
                var wantedIds = new HashSet<uint>();
                if (on[i])
                {
                    foreach (var (_, minion) in ResolveMinionsLocked(player, grant.To, grant.Kinds, grant.Radius, playersOnly: false, now))
                    {
                        wantedIds.Add(minion.Id);
                        if (!minion.Monster.TemporaryStats.ContainsKey(grant.Key))
                        {
                            ChangeGrantLocked(player, minion.Id, minion.Monster, grant.Key, monsterStats, grant.Shows, bundle: grant.Bundle);
                            gained[i]++;
                        }
                        grant.MinionGiven[minion.Id] = minion.Monster;
                    }
                }
                if (grant.MinionGiven.Count > 0)
                {
                    List<uint>? remove = null;
                    foreach (var (id, monster) in grant.MinionGiven)
                    {
                        if (wantedIds.Contains(id)) continue;
                        DetachProjectedBundleRules(monster, grant.Key);
                        if (!monster.Dead && monster.TemporaryStats.ContainsKey(grant.Key))
                            ChangeGrantLocked(player, id, monster, grant.Key, null, grant.Shows);
                        (remove ??= []).Add(id);
                    }
                    if (remove is not null)
                        foreach (uint id in remove) grant.MinionGiven.Remove(id);
                }
            }

            // 3. Enemy grants: enemies_area and enemies_near (supporting optional nearest count cap).
            if (hasEnemyGrants)
            {
                HashSet<SpawnedMonster>?[]? cappedSets = null;
                bool hinders = Array.Exists(all, g => g.To is "enemies_area" or "enemies_near" && Hinders(g.Stats));
                var hinderModifiers = hinders ? HinderModifiers.Of(CharacterPlayerStats(player)) : default;
                for (int i = 0; i < all.Length; i++)
                {
                    var grant = all[i];
                    if (on[i] && grant.Stats is SharedResistance shared) shared.Refresh(player);
                    if (on[i] && grant.To == "enemies_near" && grant.Count > 0)
                    {
                        cappedSets ??= new HashSet<SpawnedMonster>?[all.Length];
                        var picked = ResolveEnemiesLocked(player, DummyAreaEvent, "enemies_near", "self", grant.Radius, grant.Count, now);
                        cappedSets[i] = [.. picked.Select(e => e.Monster)];
                    }
                }
                foreach (var (id, m) in player.Area.Monsters)
                {
                    if (m.Dead) continue;   // a corpse keeps what it had
                    bool enemy = m.Hostile && m.Life > 0 && !m.EntranceGrace && !BanditChoices.IsProtectedLeader(player, m);
                    double away = -1;   // worked out once, for the first grant that has a radius
                    bool hindered = false;
                    for (int i = 0; i < all.Length; i++)
                    {
                        var grant = all[i];
                        if (grant.To is not ("enemies_area" or "enemies_near")) continue;
                        bool want = on[i] && enemy && (cappedSets?[i] is { } capped
                            ? capped.Contains(m)
                            : grant.Radius <= 0 || (away < 0 ? away = Dist(at, m.Walk.Position(now)) : away) <= grant.Radius);
                        if (want && hinders && Hinders(grant.Stats)) hindered |= want = !CannotBeHindered(m);
                        if (want == m.TemporaryStats.ContainsKey(grant.Key)) continue;
                        ChangeGrantLocked(player, id, m, grant.Key, want ? grant.Stats : null, grant.Shows, bundle: want ? grant.Bundle : null);
                        if (want) gained[i]++;
                    }
                    if (hinders)
                        HoldHinderModifiersLocked(m, now, GrantedHinderHold, hindered ? hinderModifiers : default, GrantedHinderSource(player.Id));
                }
            }

            for (int i = 0; i < all.Length; i++)
                if (on[i] && !all[i].Told && gained[i] > 0)
                {
                    all[i].Told = true;
                    string noun = all[i].To switch
                    {
                        "players_area" => "player",
                        "allies_near" => "ally",
                        "minions" => "minion",
                        _ => "monster",
                    };
                    Console.WriteLine($"[gateway] {player.Connection.Remote} \"{all[i].Name}\" is on {gained[i]} {noun}(s)");
                }
            // A grant whose rule is gone has been taken off above: it leaves the list (paused rules remain).
            if (ended)
            {
                List<StandingGrant>? stopped = null;
                lock (set)
                {
                    for (int i = 0; i < all.Length; i++)
                        if (!ruleOn[i]) (stopped ??= []).Add(all[i]);
                    set.Standing = [.. set.Standing.Where(g => Array.IndexOf(all, g) is var i && (i < 0 || ruleOn[i]))];
                }
                if (stopped is not null)
                    foreach (var grant in stopped)
                    {
                        grant.Ended = true;
                        grant.PlayerStates.Clear();
                        grant.MinionGiven.Clear();
                    }
            }
        }
        List<string>? expiredArea = null;
        lock (set)
        {
            if (set.Timed.Count > 0)
            {
                foreach (var (key, (id, until, shows)) in set.Timed.ToArray())
                {
                    if (now < until && !key.Monster.Dead) continue;
                    set.Timed.Remove(key);
                    DetachProjectedBundleRules(key.Monster, key.Key);
                    if (!key.Monster.Dead) ChangeGrantLocked(player, id, key.Monster, key.Key, null, shows);
                }
            }
            if (set.TimedArea.Count > 0)
            {
                foreach (var (areaKey, until) in set.TimedArea.ToArray())
                {
                    if (now < until) continue;
                    set.TimedArea.Remove(areaKey);
                    (expiredArea ??= []).Add(areaKey);
                }
            }
        }
        if (expiredArea is not null && player.Area is not null)
            foreach (string areaKey in expiredArea) SetAreaRuleGrant(player.Area, areaKey, null);
        StepRuleTimersLocked(player, timerNow ?? now);
    }

    sealed record AreaStepEvent : CombatEvent;
    static readonly AreaStepEvent DummyAreaEvent = new();

    // All callbacks of one stat rebuild see the same before/after pair. Use the maximum
    // captured before the rebuild, never a maximum another callback has already scaled.
    public static uint RebuiltMonsterMaximum(uint baseline, MonsterModEffects was, MonsterModEffects effects) =>
        RebuiltMonsterMaximum(baseline, was, effects, converted: false);

    /// <summary>As above; <paramref name="converted"/> for a <see cref="SpawnedMonster.LifeConvertedToShield"/>
    /// monster.</summary>
    public static uint RebuiltMonsterMaximum(uint baseline, MonsterModEffects was, MonsterModEffects effects,
        bool converted)
    {
        int before = Math.Max(1, was.MaxLife(100000)), after = effects.MaxLife(100000);
        long flat = (long)effects[Stat.BaseMaximumLife] - was[Stat.BaseMaximumLife];
        if (flat == 0) return (uint)Math.Clamp((long)baseline * after / before, 1, uint.MaxValue);
        // A monster whose life was converted to Energy Shield keeps only its share of flat life too.
        if (converted)
            flat = flat
                * (100 - Math.Clamp(effects[Stat.MaximumLifePctToConvertToMaximumEnergyShield], 0, 100)) / 100;
        double own = baseline * 100000.0 / before;
        return (uint)Math.Clamp(Math.Round((own + flat) * after / 100000.0), 1, uint.MaxValue);
    }

    /// <summary>Puts a granted layer on a monster or minion (or takes it off: <paramref name="stats"/> null). Its maximum
    /// life follows from the frame its stats are built in, as a shrine's aura does it (MonsterAuraEffect), and flat life
    /// ("+# to maximum Life") counts here: it is added before the monster's own percent modifiers.</summary>
    static void ChangeGrantLocked(Player player, uint id, SpawnedMonster m, string key, IReadOnlyDictionary<uint, int>? stats,
        ushort? shows = null, bool tell = true, bool followLife = true, StatBundle? bundle = null)
    {
        var area = player.Area;
        bool current = !m.Dead && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);
        // Several grants of one source can own the same buff. Retire the row only with its last owner.
        if (GrantRows.TryGetValue(m, out var rows) && rows.TryGetValue(key, out var old)
            && (stats is null || old.Row != shows))
        {
            rows.Remove(key);
            if (current && !rows.ContainsValue(old)) area.Buffs.Clear(id, old.Row, old.Source);
        }
        if (current && tell && stats is not null && shows is ushort row)
        {
            rows ??= GrantRows.GetOrCreateValue(m);
            if (!rows.ContainsValue((player.Id, row))) area.Buffs.Set(id, new(row, player.Id));
            rows[key] = (player.Id, row);
        }
        ChangeGrantLayer(area, id, m, key, stats, bundle, LeagueFor(player), tell, followLife);
    }

    static void ChangeGrantLayer(GameArea area, uint id, SpawnedMonster m, string key,
        IReadOnlyDictionary<uint, int>? stats, StatBundle? bundle, LeagueRuntime? league, bool tell = true, bool followLife = true)
    {
        bool hinder = Hinders(stats ?? m.TemporaryStats.GetValueOrDefault(key));
        // One follow-up per build, from the stats as they were before the first change of the frame: two layers
        // changed in one frame are one step from before to after.
        var follows = followLife ? GrantLifeFollows.GetOrCreateValue(m) : null;
        bool removing = stats is null;
        var was = follows is null || follows.Value || m.Dead && !removing ? null : m.Effects;
        if (stats is null)
        {
            DetachProjectedBundleRules(m, key);
            if (!m.RemoveTemporaryStats(key)) return;
        }
        else
        {
            m.SetTemporaryStats(key, stats);
            AttachProjectedBundleRules(area, m, key, bundle, league);
        }
        if (hinder) m.PresentationChanged?.Invoke();
        if (was is null) return;
        follows!.Value = true;
        uint baseline = m.MaxLife;
        m.AfterStatsRebuild((_, effects) =>
        {
            follows.Value = false;
            if (m.Dead && !removing || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), m)) return;
            uint oldLife = m.MaxLife;
            uint maximum = RebuiltMonsterMaximum(baseline, was, effects, m.LifeConvertedToShield);
            if (maximum == oldLife) return;
            m.MaxLife = maximum;
            if (m.Life > 0) m.Life = (uint)Math.Clamp(Math.Ceiling(m.Life * (double)maximum / Math.Max(1, oldLife)), 1, maximum);
            if (tell && !m.Dead) area.Stats.Set(id, Stat.MaximumLife, (int)Math.Min(int.MaxValue, maximum));
        });
    }

    /// <summary>A leaving player's grants come off the instance's monsters, allied players, minions, and the area.</summary>
    public static void ForgetGrants(Player player)
    {
        ForgetRuleTimers(player);
        var showsByKey = new Dictionary<string, ushort>(StringComparer.Ordinal);
        bool hadHinderGrant = false;
        if (GrantSets.TryGetValue(player, out var set))
        {
            StandingGrant[] standing;
            lock (set)
            {
                standing = set.Standing;
                foreach (var grant in standing)
                {
                    if (grant.Shows is ushort row) showsByKey[grant.Key] = row;
                    if (grant.To is "enemies_area" or "enemies_near" && Hinders(grant.Stats)) hadHinderGrant = true;
                }
                foreach (var (key, entry) in set.Timed)
                    if (entry.Shows is ushort row) showsByKey[key.Key] = row;
                set.Standing = [];
                set.Timed.Clear();
                set.TimedArea.Clear();
            }
            foreach (var grant in standing)
            {
                grant.Ended = true;
                foreach (var (other, box) in grant.PlayerStates)
                {
                    if (!box.Value) continue;
                    box.Value = false;
                    if (grant.Shows is ushort row && !other.Closed && !other.LeavingArea)
                        player.Area.Buffs.Clear(other.Id, row, player.Id);
                    if (!other.Closed && !other.LeavingArea) MarkPlayerStats(other, PlayerStatStep.Sources);
                }
                grant.PlayerStates.Clear();
                grant.MinionGiven.Clear();
            }
            GrantSets.Remove(player);
        }
        string prefix = $"fx:{player.Id}:";
        ushort? ShowsOf(string key) => showsByKey.TryGetValue(key, out var row) ? row : null;
        void Forget(IEnumerable<KeyValuePair<uint, SpawnedMonster>> monsters, bool followLife, double? endHinderAt = null)
        {
            uint hinderSource = GrantedHinderSource(player.Id);
            foreach (var (id, m) in monsters)
            {
                DetachProjectedBundleRulesByPrefix(m, prefix);
                bool endedHinder = false;
                if (m.TemporaryStats.Count > 0)
                    foreach (string key in m.TemporaryStats.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                    {
                        if (Hinders(m.TemporaryStats.GetValueOrDefault(key))) endedHinder = true;
                        ChangeGrantLocked(player, id, m, key, null, ShowsOf(key), tell: !player.Closed && !player.LeavingArea, followLife: followLife);
                    }
                if (endHinderAt is double at && (hadHinderGrant || endedHinder))
                    EndHinderModifiersLocked(m, at, hinderSource);
            }
        }
        ClearItemRuleGrantsByPrefix(prefix);
        if (player.Area is { } area)
        {
            double forgetNow = Math.Max(ProjectileWorldTime(player), area.Time);
            ClearAreaRuleGrantsByPrefix(area, prefix);
            Forget(area.Monsters, followLife: true, endHinderAt: forgetNow);
            Forget(area.DormantRoster, followLife: false, endHinderAt: forgetNow);
        }
        foreach (var minion in LivingMinions(player))
        {
            DetachProjectedBundleRulesByPrefix(minion.Monster, prefix);
            if (minion.Monster.TemporaryStats.Count == 0) continue;
            foreach (string key in minion.Monster.TemporaryStats.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                ChangeGrantLocked(player, minion.Id, minion.Monster, key, null, ShowsOf(key), tell: !player.Closed && !player.LeavingArea, followLife: false);
        }
    }

    internal static IDisposable CleanupGrantsOnUnload() => new GrantsCleanup();

    sealed class GrantsCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, _) in GrantSets.ToArray())
            {
                var area = player.Area;
                void RunCleanup() => ForgetGrants(player);
                if (area is null || area.Owned || !area.Driven) RunCleanup();
                else area.Defer(_ => RunCleanup());
            }
        }
    }
}
