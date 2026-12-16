using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// The shared timed buff: any buff of the client's BuffDefinitions on the player for a time, with the stats it gives.
/// A gain starts the buff or lengthens it and never shortens the one running; death ends it; its stats count while the
/// buff runs. One buff per
/// BuffDefinitions Id: a later gain with other numbers replaces them when it lengthens the buff.
/// Effect rules use it through the "buff" kind; a mod can call <see cref="Game.GainTimedBuff"/>.
/// </summary>
public static partial class Game
{
    /// <summary>A buff and the stats it gives: its BuffDefinitions Id and row, and stat keys with their values.</summary>
    public sealed record BuffSpec(string Id, ushort Row, (uint Key, int Value)[] Stats)
    {
        public override string ToString() => $"buff={Id}";
    }

    sealed class TimedBuff
    {
        public BuffSpec Spec = null!;
        public Buff? Managed;
        public string? Owner, BuffId;
        public CombatSourceContext Source;
        public int Stacks = 1;
        public long AppliedOrder;
        public int DurationMs;
        public bool CancelOnDeath = true;
        public double Effect = 1;
        public double Until = double.NegativeInfinity, SentUntil = double.NegativeInfinity;
        public bool Applied => double.IsFinite(SentUntil);
    }
    static BuffLifecycleEvent SnapshotBuffGain(Player player, TimedBuff buff, bool refreshed, double now) =>
        new(player, buff.Owner ?? "Game", buff.BuffId ?? buff.Spec.Id, buff.Spec.Row,
            buff.Stacks, buff.DurationMs, refreshed, buff.Source, now);

    static void ReportBuffEnd(Player player, TimedBuff buff, string reason)
    {
        if (!GameEvents.BuffRemoved.Any) return;
        GameEvents.RunBuffRemoved(new(player, buff.Owner ?? "Game", buff.BuffId ?? buff.Spec.Id, buff.Spec.Row,
            buff.Stacks, buff.DurationMs, false, buff.Source, AreaTime(player), reason));
    }

    sealed class TimedBuffSet
    {
        public readonly Dictionary<string, TimedBuff> ById = new(StringComparer.Ordinal);
        public long NextOrder;
    }
    static readonly RuleTable<Player, TimedBuffSet> TimedBuffs = new();
    // A running buff is sent again only when its end moves by at least this, as the kill Onslaught's is.
    const double TimedBuffRepresentSeconds = 1;

    /// <summary>A buff with the values of one of the client's BuffTemplates rows ("SentinelAdrenaline": Adrenaline
    /// with 100% more damage, 25% speeds, 10% physical damage reduction).</summary>
    public static BuffSpec BuffFromTemplate(string template)
    {
        foreach (var row in ClientTables.Table("BuffTemplates"))
            if (row.Text("Id") == template)
                return ClientTables.Table("BuffDefinitions").Row((int)row.Long("BuffDefinitionsKey")) is { } definition
                    ? BuffWithValues(definition, row.Ints("Buff_StatValues"))
                    : throw new FormatException($"the buff template \"{template}\" names no buff");
        throw new FormatException($"unknown buff template \"{template}\"");
    }

    /// <summary>A buff by its BuffDefinitions Id, with one value for each of the stats that row lists, in its order.</summary>
    public static BuffSpec BuffWithValues(string buff, int[] values) =>
        BuffWithValues(BuffDefinitionById(buff) ?? throw new FormatException($"unknown buff \"{buff}\""), values);

    static ClientRow? BuffDefinitionById(string buff)
    {
        foreach (var row in ClientTables.Table("BuffDefinitions"))
            if (row.Text("Id") == buff) return row;
        return null;
    }

    static BuffSpec BuffWithValues(ClientRow definition, int[] values)
    {
        int[] statRows = definition.Ints("GrantedStats");
        if (values.Length != statRows.Length)
            throw new FormatException($"the buff \"{definition.Text("Id")}\" has {statRows.Length} stat(s), and {values.Length} value(s) were given");
        var names = ClientTables.Table("Stats");
        var stats = new List<(uint, int)>();
        for (int i = 0; i < statRows.Length; i++)
            if (values[i] != 0 && names.Row(statRows[i])?.Text("Id") is { } name && Program.Stats.Key(name) is uint key)
                stats.Add((key, values[i]));
        return new(definition.Text("Id") ?? "", (ushort)definition.Index, [.. stats]);
    }

    // The "buff" effect kind's own keys: "template", or "buff" with "values" (numbers), or "buff" with value_1 ...
    // value_8 (values, worked out for the actor: the buff is made for the numbers when it is given).
    static object BuffSpecOf(JsonElement effect)
    {
        if (effect.TryGetProperty("template", out var template)) return BuffFromTemplate(template.GetString() ?? "");
        if (effect.TryGetProperty("buff", out var buff) && effect.TryGetProperty("values", out var values))
            return BuffWithValues(buff.GetString() ?? "", [.. values.EnumerateArray().Select(v => v.GetInt32())]);
        if (effect.TryGetProperty("buff", out var named) && effect.TryGetProperty("value_1", out _))
        {
            string id = named.GetString() ?? "";
            var definition = BuffDefinitionById(id) ?? throw new FormatException($"unknown buff \"{id}\"");
            BuffWithValues(definition, new int[definition.Ints("GrantedStats").Length]);   // the buff must exist: refused at load, not when it is given
            return new BuffByValues(id);
        }
        throw new FormatException("the effect \"buff\" needs \"template\", or \"buff\" with \"values\" or \"value_1\"");
    }

    /// <summary>A buff whose stat values are the effect's value_1 ... value_8.</summary>
    sealed record BuffByValues(string Buff);
    public const int BuffValueSlots = 8;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), BuffSpec> BuffsByValues = new();

    static BuffSpec BuffFor(EffectRules.Fire fire)
    {
        if (fire.Data is BuffSpec fixedSpec) return fixedSpec;
        var by = (BuffByValues)fire.Data!;
        var numbers = new List<int>();
        for (int i = 1; i <= BuffValueSlots && fire.Number($"value_{i}") is var n && !double.IsNaN(n); i++) numbers.Add((int)Math.Round(n));
        string key = string.Join(",", numbers);
        return BuffsByValues.GetOrAdd((by.Buff, key), _ => BuffWithValues(by.Buff, [.. numbers]));
    }

    /// <summary>The player gains the buff for <paramref name="seconds"/>, its stats times <paramref name="effect"/>
    /// (1 = as given). Call it in the area's frame; the buff and the stats are presented after the next Stats phase.</summary>
    public static void GainTimedBuff(Player player, BuffSpec spec, double seconds, double effect = 1) =>
        GainTimedBuffLocked(player, spec, seconds, effect, AreaTime(player));

    static bool GainTimedBuffLocked(Player player, BuffSpec spec, double seconds, double effect, double now)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || player.PlayerLife == 0) return false;
        var set = TimedBuffs.GetOrCreateValue(player);
        bool statsDirty;
        bool present;
        BuffLifecycleEvent? applied = null;
        lock (set)
        {
            if (!set.ById.TryGetValue(spec.Id, out var buff)) set.ById[spec.Id] = buff = new();
            if (now + seconds <= buff.Until) return false;
            bool running = now < buff.Until;
            if (!running) buff.Source = CombatSourceScope.Current;
            else if (CombatSourceScope.Current is { ExecutionId: > 0 } source) buff.Source = source;
            buff.DurationMs = DurationMs(seconds);
            statsDirty = !running || !ReferenceEquals(buff.Spec, spec) || buff.Effect != effect;
            buff.Spec = spec;
            buff.Effect = effect;
            buff.Until = now + seconds;
            present = !running || buff.Until - buff.SentUntil >= TimedBuffRepresentSeconds;
            if (GameEvents.BuffApplied.Any) applied = SnapshotBuffGain(player, buff, running, now);
        }
        // Its stats start to count, or change, with this gain: the sources step reads them again.
        if (statsDirty) MarkPlayerStats(player, PlayerStatStep.Sources);
        if (applied is { } payload) GameEvents.RunBuffApplied(in payload);
        // The client is told when the buff starts or its end moved enough; a gain on every hit otherwise costs nothing.
        if (!present) return false;
        PresentStats(player);
        return true;
    }

    /// <summary>States the timed buffs the player has to the area's Buffs component (which writes what changed), and
    /// drops the ones that ran out or that death ended.</summary>
    public static Task SendTimedBuffs(Player player)
    {
        if (!TimedBuffs.TryGetValue(player, out var set)) return Task.CompletedTask;
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        double now = AreaTime(player);
        bool alive = player.PlayerLife > 0;
        List<(string Id, ushort Row, bool Started, double Remaining)>? updates = null;
        List<TimedBuff>? ended = null;
        lock (set)
        {
            if (set.ById.Count == 0) return Task.CompletedTask;
            foreach (var (id, buff) in set.ById)
            {
                if (!alive && buff.CancelOnDeath || now >= buff.Until)
                {
                    (ended ??= []).Add(buff);
                    continue;
                }
                if (buff.Applied && buff.Until - buff.SentUntil < TimedBuffRepresentSeconds) continue;
                bool started = !buff.Applied;
                buff.SentUntil = buff.Until;
                (updates ??= []).Add((id, buff.Spec.Row, started, buff.Until - now));
            }
            if (ended is not null)
                foreach (var buff in ended) set.ById.Remove(buff.Spec.Id);
        }
        if (ended is not null)
        {
            foreach (var buff in ended)
            {
                if (buff.Spec.Row != NoBuffRow)
                    player.Area.Buffs.Clear(player.Id, buff.Spec.Row, player.Id, tag: buff.Managed?.Tag ?? 0);
                ReportBuffEnd(player, buff, !alive && buff.CancelOnDeath ? "death" : "expired");
                Console.WriteLine($"[gateway] buff {buff.Spec.Id} ended (timed buff)");
            }
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        if (updates is not null)
        {
            foreach (var (id, row, started, remaining) in updates)
            {
                if (started) Console.WriteLine($"[gateway] buff {id} started (timed buff)");
                if (row != NoBuffRow) player.Area.Buffs.Set(player.Id, new(row, player.Id, U68: Buff.Seconds(remaining)));
                // Its end is a change of state nothing else announces: the presentations run again then.
                PresentIn(player, remaining);
            }
        }
        return Task.CompletedTask;
    }

    // The stats of the running timed buffs (CharacterStatSources). The step runs again when the first of them ends.
    // Stats an actor has while a rule/grant remains alive and active (the "stats" effect kind or StandingGrant).
    sealed class StandingStatSet { public ((uint Key, int Value)[] Stats, Func<bool> On, Func<bool> Alive)[] All = []; }
    static readonly RuleTable<Player, StandingStatSet> StandingStats = new();
    [ThreadStatic] static HashSet<Player>? _rebuildingStanding;

    /// <summary>The player has these stats while <paramref name="on"/> holds; the entry stays tracked while
    /// <paramref name="alive"/> remains true (defaulting to <paramref name="on"/>) so temporary range-exit does not
    /// discard stats before re-entry.</summary>
    public static void GainStandingStats(Player player, (uint Key, int Value)[] stats, Func<bool> on, Func<bool>? alive = null)
    {
        var isAlive = alive ?? on;
        var set = StandingStats.GetOrCreateValue(player);
        lock (set) set.All = [.. set.All.Where(s => s.Alive()), (stats, on, isAlive)];
        if (stats.Any(s => s.Value != 0 && AttributeModifiers.IsInput(s.Key)))
        {
            var active = _rebuildingStanding ??= [];
            if (active.Add(player))
            {
                try { PlayerStatBuffsChanged(player); }
                finally { active.Remove(player); }
            }
            else
                MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        else
            MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static Dictionary<uint, long>? StandingAttributeInputs(Player player)
    {
        if (!StandingStats.TryGetValue(player, out var standing)) return null;
        var entries = Volatile.Read(ref standing.All);
        Dictionary<uint, long>? result = null;
        foreach (var (stats, on, alive) in entries)
        {
            if (!alive() || !on()) continue;
            foreach (var (key, value) in stats)
            {
                if (value == 0 || !AttributeModifiers.IsInput(key)) continue;
                result ??= [];
                result[key] = result.GetValueOrDefault(key) + value;
            }
        }
        return result;
    }

    internal static List<(string Id, (uint Key, int Value)[] Stats, double Effect, double Remaining)> ActiveTimedBuffs(Player player, double now)
    {
        var result = new List<(string, (uint, int)[], double, double)>();
        if (!TimedBuffs.TryGetValue(player, out var set) || player.PlayerLife == 0) return result;
        lock (set)
        {
            foreach (var (id, buff) in set.ById)
                if (now < buff.Until)
                    result.Add((id, buff.Spec.Stats, buff.Effect, buff.Until - now));
        }
        return result;
    }

    /// <summary>Ends a named timed buff on <paramref name="player"/> immediately (used by the <c>remove</c> action).</summary>
    public static bool RemoveTimedBuffLocked(Player player, string buffId)
    {
        if (!TimedBuffs.TryGetValue(player, out var set)) return false;
        TimedBuff? removed;
        lock (set)
        {
            if (!set.ById.Remove(buffId, out removed)) return false;
        }
        if (removed.Spec.Row != NoBuffRow) player.Area.Buffs.Clear(player.Id, removed.Spec.Row, player.Id, tag: removed.Managed?.Tag ?? 0);
        ReportBuffEnd(player, removed, "removed");
        MarkPlayerStats(player, PlayerStatStep.Sources);
        return true;
    }

    /// <summary>Clears all active timed buffs when a player dies or leaves an area.</summary>
    internal static void ClearTimedBuffsOnDeath(Player player) => ClearTimedBuffs(player, death: true);

    internal static void ClearTimedBuffs(Player player, bool death, bool unload = false)
    {
        if (!TimedBuffs.TryGetValue(player, out var set)) return;
        TimedBuff[] ended;
        lock (set)
        {
            if (set.ById.Count == 0) return;
            ended = [.. set.ById.Values.Where(b => !death || b.CancelOnDeath)];
            foreach (var buff in ended) set.ById.Remove(buff.Spec.Id);
        }
        foreach (var buff in ended)
        {
            if (buff.Spec.Row != NoBuffRow && !player.Closed && !player.LeavingArea)
                player.Area.Buffs.Clear(player.Id, buff.Spec.Row, player.Id, tag: buff.Managed?.Tag ?? 0);
            ReportBuffEnd(player, buff, death ? "death" : unload ? "unload" : "area_change");
        }
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static IDisposable CleanupTimedBuffsOnUnload() => new TimedBuffCleanup();

    sealed class TimedBuffCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, _) in TimedBuffs) ClearTimedBuffs(player, death: false, unload: true);
            foreach (var (player, standing) in StandingStats)
            {
                lock (standing) standing.All = [];
                if (!player.Closed && !player.LeavingArea)
                    MarkPlayerStats(player, PlayerStatStep.Sources);
            }
        }
    }

    static Dictionary<uint, int> WithTimedBuffs(Player player, Dictionary<uint, int> sources)
    {
        AddAreaStatsForPlayer(player, sources);
        if (StandingStats.TryGetValue(player, out var standing))
        {
            var entries = Volatile.Read(ref standing.All);
            bool anyDead = false;
            foreach (var (stats, on, alive) in entries)
            {
                if (!alive()) { anyDead = true; continue; }
                if (!on()) continue;
                // RawAttributes already included standing inputs when qualifying equipment.
                foreach (var (key, value) in stats)
                    if (!AttributeModifiers.IsInput(key))
                        sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + value);
            }
            if (anyDead)
                lock (standing)
                    standing.All = [.. standing.All.Where(s => s.Alive())];
        }
        if (!TimedBuffs.TryGetValue(player, out var set) || player.PlayerLife == 0) return sources;
        double now = AreaTime(player);
        lock (set)
        {
            foreach (var buff in set.ById.Values)
            {
                if (now >= buff.Until) continue;
                StatsChangeIn(buff.Until - now);
                foreach (var (key, value) in buff.Spec.Stats)
                    sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + (long)Math.Round(value * buff.Effect));
            }
        }
        return sources;
    }
}
