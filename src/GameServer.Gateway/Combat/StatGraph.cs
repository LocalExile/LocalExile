using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// One entity's stats, kept current by what changes instead of built again whole.
/// <list type="bullet">
/// <item>A <b>layer</b> is what one source gives (an item set, the passives, a buff list). It is built alone when its owner
/// marks it (<see cref="MarkLayer"/>), and the layers' sums change only for the ids it changed.</item>
/// <item>A <b>rule</b> is a step after the layers, in the order rules were added: it sees the layers' sums with the earlier
/// rules' changes on top, and changes stats in place through a <see cref="StatView"/>, as code on a stat dictionary does.
/// The view records each id the rule read, and the rule runs again only when one of those changes for it (a layer's sum,
/// or an earlier rule's write), or when its owner marks it (<see cref="MarkRule"/>) for state it reads that is not a stat.
/// A run that writes what it wrote before changes nothing further.</item>
/// </list>
/// <item>An <b>input</b> is state a rule reads that is not a stat (a player's pools, items, passives). Its accessor calls
/// <see cref="ReadInput"/>, which records the read for the rule running on this thread; <see cref="MarkInput"/> then runs
/// again exactly the rules that read it.</item>
/// <see cref="Step"/> applies what was marked since the last one; the area's Stats phase calls it once a frame, and the
/// values read in between are the last step's (<see cref="Values"/>).
/// </summary>
public sealed class StatGraph
{
    public delegate void LayerBuild(StatWriter into);
    public delegate void RuleRun(StatView stats);

    sealed class Layer
    {
        public required LayerBuild Build;
        public Dictionary<uint, int> Adds = [];
        public bool Dirty = true;
    }

    internal sealed class Rule
    {
        public required int Index;
        public required RuleRun Run;
        public Dictionary<uint, int?> Writes = [];   // null: the rule removed the id
        public readonly HashSet<uint> Reads = [];
        public readonly HashSet<int> Inputs = [];
        public bool ReadsAll, Queued;
    }

    // Inline 2-entry fast path for per-stat rule writes: 98% of stats are written by 1–2 rules, eliminating
    // per-stat SortedList<int, int?> + key[] + value[] heap allocations.
    struct WriteEntry(int ruleIndex, int? value)
    {
        public int RuleIndex = ruleIndex;
        public int? Value = value;
    }

    struct WriteList
    {
        public int Count;
        public WriteEntry E0;
        public WriteEntry E1;
        public WriteEntry[]? Overflow; // sorted by RuleIndex when Count > 2

        public void Set(int ruleIndex, int? value)
        {
            if (Count == 0) { E0 = new(ruleIndex, value); Count = 1; return; }
            if (Overflow is null)
            {
                if (E0.RuleIndex == ruleIndex) { E0.Value = value; return; }
                if (Count == 1)
                {
                    if (ruleIndex < E0.RuleIndex) { E1 = E0; E0 = new(ruleIndex, value); }
                    else E1 = new(ruleIndex, value);
                    Count = 2;
                    return;
                }
                if (E1.RuleIndex == ruleIndex) { E1.Value = value; return; }
                Overflow = new WriteEntry[4];
                Overflow[0] = E0;
                Overflow[1] = E1;
            }
            var arr = Overflow;
            int lo = 0, hi = Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int k = arr[mid].RuleIndex;
                if (k < ruleIndex) lo = mid + 1;
                else if (k > ruleIndex) hi = mid;
                else { arr[mid].Value = value; return; }
            }
            if (Count == arr.Length)
            {
                var grown = new WriteEntry[arr.Length * 2];
                Array.Copy(arr, grown, Count);
                Overflow = arr = grown;
            }
            if (lo < Count) Array.Copy(arr, lo, arr, lo + 1, Count - lo);
            arr[lo] = new(ruleIndex, value);
            Count++;
        }

        public bool Remove(int ruleIndex)
        {
            if (Count == 0) return false;
            if (Overflow is null)
            {
                if (E0.RuleIndex == ruleIndex)
                {
                    if (Count == 2) E0 = E1;
                    E1 = default;
                    Count--;
                    return true;
                }
                if (Count == 2 && E1.RuleIndex == ruleIndex)
                {
                    E1 = default;
                    Count = 1;
                    return true;
                }
                return false;
            }
            var arr = Overflow;
            int lo = 0, hi = Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int k = arr[mid].RuleIndex;
                if (k < ruleIndex) lo = mid + 1;
                else if (k > ruleIndex) hi = mid;
                else
                {
                    int tail = Count - mid - 1;
                    if (tail > 0) Array.Copy(arr, mid + 1, arr, mid, tail);
                    arr[--Count] = default;
                    if (Count <= 2)
                    {
                        E0 = Count > 0 ? arr[0] : default;
                        E1 = Count > 1 ? arr[1] : default;
                        Overflow = null;
                    }
                    return true;
                }
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryLastBefore(int index, out int? value)
        {
            if (Count == 0) { value = null; return false; }
            if (Overflow is null)
            {
                if (Count == 2 && E1.RuleIndex < index) { value = E1.Value; return true; }
                if (E0.RuleIndex < index) { value = E0.Value; return true; }
                value = null;
                return false;
            }
            var arr = Overflow;
            int lo = 0, hi = Count - 1, found = -1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (arr[mid].RuleIndex < index) { found = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            if (found >= 0) { value = arr[found].Value; return true; }
            value = null;
            return false;
        }
    }

    readonly Lock gate = new();
    volatile bool hasPendingWork;
    readonly List<Layer> layers = [];
    readonly List<Rule> rules = [];
    readonly Dictionary<uint, int> totals = [];          // the layers' sums
    readonly Dictionary<uint, int> layerWriters = [];    // how many layers write an id (0 = absent from the sums)
    readonly Dictionary<uint, WriteList> writes = [];    // each id's rule writes, by rule index
    readonly Dictionary<uint, List<Rule>> readers = [];
    readonly List<Rule> allReaders = [];
    readonly Dictionary<int, List<Rule>> inputReaders = [];
    readonly HashSet<uint> changed = [];
    readonly PriorityQueue<Rule, int> queue = new();
    readonly StatWriter layerWriter = new();
    readonly StatView reusableView;
    Dictionary<uint, int?> scratchWritten = [];
    readonly List<(uint Key, int? Value)> publishUpdates = [];
    volatile StatsMap values = StatsMap.Empty;
    bool dirtyLayers;
    long writeGeneration;
    long[] ruleWriteGenerations = [];
    int cachedBeforeRule = -1;
    long cachedBeforeGen = -1;
    StatsMap cachedBeforeTable = StatsMap.Empty;
    uint[] changedKeys = [];
    // Marks from any thread, taken by the next step: a mark never waits for a step (which holds the graph while its rules
    // take other locks), so a thread holding one of those can mark and read.
    readonly System.Collections.Concurrent.ConcurrentQueue<int> markedLayers = new(), markedRules = new(), markedInputs = new();
    // The view of the rule running on this thread, for ReadInput.
    [ThreadStatic] static StatView? reading;

    public StatGraph() => reusableView = new StatView(this);

    /// <summary>The values as of the last step. Never changed after a step published it: hold it as long as needed. Reading
    /// them takes no lock.</summary>
    public IReadOnlyDictionary<uint, int> Values => values;

    /// <summary>Direct access to the immutable sorted native <see cref="StatsMap"/> (0-alloc Span/binary-search).</summary>
    public StatsMap ValuesMap => values;

    /// <summary>The exact ascending-sorted stat keys whose values changed in the last <see cref="Step"/>.</summary>
    public ReadOnlySpan<uint> ChangedKeys => changedKeys;

    /// <summary>Cached immutable <see cref="StatsMap"/> of the values rule <paramref name="rule"/> saw in the last
    /// step: returns in O(1) with zero allocations whenever no layer or earlier rule wrote since the last call.</summary>
    public StatsMap ValuesBeforeMap(int rule)
    {
        lock (gate)
        {
            long maxGen = 0;
            int limit = Math.Min(rule, ruleWriteGenerations.Length);
            for (int i = 0; i < limit; i++)
                if (ruleWriteGenerations[i] > maxGen) maxGen = ruleWriteGenerations[i];
            if (cachedBeforeRule == rule && cachedBeforeGen == maxGen)
                return cachedBeforeTable;
            var entries = new List<StatsMap.Entry>(layerWriters.Count + writes.Count);
            foreach (uint id in layerWriters.Keys)
                if (Visible(rule, id, out int value)) entries.Add(new(id, value));
            foreach (uint id in writes.Keys)
                if (!layerWriters.ContainsKey(id) && Visible(rule, id, out int value)) entries.Add(new(id, value));
            var arr = entries.Count == 0 ? [] : entries.ToArray();
            if (arr.Length > 1) Array.Sort(arr, static (a, b) => a.Key.CompareTo(b.Key));
            cachedBeforeRule = rule;
            cachedBeforeGen = maxGen;
            cachedBeforeTable = arr.Length == 0 ? StatsMap.Empty : new StatsMap(arr, arr.Length, parent: null, isReadOnly: true);
            return cachedBeforeTable;
        }
    }

    /// <summary>The values the rule <paramref name="rule"/> saw in the last step: the layers' sums with the earlier rules'
    /// writes (a panel's sources, the stats before its tail).</summary>
    public Dictionary<uint, int> ValuesBefore(int rule)
    {
        var flat = ValuesBeforeMap(rule);
        var before = new Dictionary<uint, int>(flat.OwnCount);
        flat.CopyTo(before);
        return before;
    }

    /// <summary>The ids whose value the last step changed (added, removed or a new value).</summary>
    public IReadOnlyCollection<uint> Changed { get; private set; } = [];

    /// <summary>Steps that changed something, layer builds and rule runs, for Game_TRACE=budget.</summary>
    public long Steps, LayerBuilds, RuleRuns;

    /// <summary>A layer, built on the first step and then each time it is marked. Returns what marks it.</summary>
    public int AddLayer(LayerBuild build)
    {
        lock (gate)
        {
            layers.Add(new() { Build = build });
            dirtyLayers = true;
            hasPendingWork = true;
            return layers.Count - 1;
        }
    }

    /// <summary>A rule after those added before it, run on the first step. Returns what marks it.</summary>
    public int AddRule(RuleRun run)
    {
        lock (gate)
        {
            var rule = new Rule { Index = rules.Count, Run = run };
            rules.Add(rule);
            Queue(rule);
            hasPendingWork = true;
            return rule.Index;
        }
    }

    /// <summary>The layer's source changed: it is built again in the next step.</summary>
    public void MarkLayer(int layer) => markedLayers.Enqueue(layer);

    /// <summary>State the rule reads that is not a stat changed: it runs in the next step, or in this one when a rule
    /// before it changed that state while running.</summary>
    public void MarkRule(int rule)
    {
        if (reading is { } view && view.Precedes(this, rule)) Queue(rules[rule]);
        else markedRules.Enqueue(rule);
    }

    /// <summary>A mark is waiting for the next step (a change made after this one ran).</summary>
    public bool MarksPending => !markedLayers.IsEmpty || !markedRules.IsEmpty || !markedInputs.IsEmpty;

    /// <summary>An input changed: the rules that read it run in the next step.</summary>
    public void MarkInput(int input) => markedInputs.Enqueue(input);

    // A parent publication can affect many stats at once. Only queue dependent child
    // rules, once each. Concurrent/reentrant writes still belong to the next step.
    public void MarkInputs(List<uint> keys)
    {
        if (InRule || !gate.TryEnter())
        {
            foreach (uint key in keys) MarkInput((int)key);
            return;
        }
        try
        {
            foreach (uint key in keys)
                if (inputReaders.TryGetValue((int)key, out var readersForKey))
                    for (int i = 0; i < readersForKey.Count; i++) Queue(readersForKey[i]);
            if (queue.Count != 0) hasPendingWork = true;
        }
        finally { gate.Exit(); }
    }

    /// <summary>Whether a rule runs on this thread now (its reads are recorded).</summary>
    public static bool InRule => reading is not null;

    /// <summary>An input's accessor: the rule running on this thread (if any) reads it.</summary>
    public static void ReadInput(int input)
    {
        if (reading is { } view) view.ReadInput(input);
    }

    /// <summary>Applies what was marked since the last step. False when no value changed.</summary>
    public bool Step()
    {
        if (!hasPendingWork && !MarksPending) { changedKeys = []; Changed = changedKeys; return false; }
        lock (gate)
        {
            while (markedLayers.TryDequeue(out int marked)) { layers[marked].Dirty = true; dirtyLayers = true; }
            while (markedRules.TryDequeue(out int marked)) Queue(rules[marked]);
            while (markedInputs.TryDequeue(out int input))
                if (inputReaders.TryGetValue(input, out var list))
                    for (int i = 0; i < list.Count; i++) Queue(list[i]);
            if (!dirtyLayers && queue.Count == 0) { hasPendingWork = false; changedKeys = []; Changed = changedKeys; return false; }
            if (dirtyLayers)
            {
                dirtyLayers = false;
                for (int i = 0; i < layers.Count; i++)
                {
                    var layer = layers[i];
                    if (layer.Dirty)
                    {
                        layer.Dirty = false;
                        LayerBuilds++;
                        layerWriter.Adds.Clear();
                        layer.Build(layerWriter);
                        ApplyLayer(layer, layerWriter.Adds);
                    }
                }
            }
            while (queue.TryDequeue(out var rule, out _))
            {
                rule.Queued = false;
                RuleRuns++;
                if (rule.Reads.Count > 0)
                {
                    foreach (uint id in rule.Reads) RemoveReader(readers, id, rule);
                    rule.Reads.Clear();
                }
                if (rule.Inputs.Count > 0)
                {
                    foreach (int input in rule.Inputs) RemoveReader(inputReaders, input, rule);
                    rule.Inputs.Clear();
                }
                if (rule.ReadsAll) { allReaders.Remove(rule); rule.ReadsAll = false; }
                scratchWritten.Clear();
                reusableView.Begin(rule, scratchWritten);
                var outer = reading;
                reading = reusableView;
                try { rule.Run(reusableView); }
                finally { reusableView.End(); reading = outer; }
                ApplyRule(rule, scratchWritten);
                // Swap pooled dictionary with rule.Writes so neither allocates on repeat runs.
                var prevWrites = rule.Writes;
                rule.Writes = scratchWritten;
                scratchWritten = prevWrites;
            }
            hasPendingWork = false;
            return Publish();
        }
    }

    static void RemoveReader<TKey>(Dictionary<TKey, List<Rule>> map, TKey key, Rule rule) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list)) return;
        int idx = list.IndexOf(rule);
        if (idx >= 0)
        {
            list[idx] = list[^1];
            list.RemoveAt(list.Count - 1);
        }
    }

    void ApplyLayer(Layer layer, Dictionary<uint, int> adds)
    {
        foreach (var (id, old) in layer.Adds)
            if (!adds.ContainsKey(id))
            {
                int n = layerWriters[id] - 1;
                if (n > 0) layerWriters[id] = n; else layerWriters.Remove(id);
                AddTotal(id, -old, presence: true);
            }
        foreach (var (id, value) in adds)
        {
            bool had = layer.Adds.TryGetValue(id, out int old);
            if (!had) layerWriters[id] = layerWriters.GetValueOrDefault(id) + 1;
            AddTotal(id, value - old, presence: !had);
        }
        layer.Adds.Clear();
        foreach (var (id, value) in adds) layer.Adds[id] = value;
    }

    void AddTotal(uint id, int delta, bool presence)
    {
        if (delta != 0) totals[id] = (int)Math.Clamp((long)totals.GetValueOrDefault(id) + delta, int.MinValue, int.MaxValue);
        if (delta == 0 && !presence) return;
        if (!layerWriters.ContainsKey(id)) totals.Remove(id);
        Touched(id, after: -1);
    }

    void ApplyRule(Rule rule, Dictionary<uint, int?> written)
    {
        foreach (var (id, _) in rule.Writes)
            if (!written.ContainsKey(id))
            {
                ref var list = ref CollectionsMarshal.GetValueRefOrNullRef(writes, id);
                if (!Unsafe.IsNullRef(ref list))
                {
                    list.Remove(rule.Index);
                    if (list.Count == 0) writes.Remove(id);
                }
                Touched(id, rule.Index);
            }
        foreach (var (id, value) in written)
        {
            if (rule.Writes.TryGetValue(id, out int? old) && old == value) continue;
            ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(writes, id, out _);
            list.Set(rule.Index, value);
            Touched(id, rule.Index);
        }
    }

    // An id changed for the rules after index `after` (-1: the layers' sums, every rule).
    void Touched(uint id, int after)
    {
        writeGeneration++;
        int genIndex = after < 0 ? 0 : after;
        if (genIndex >= ruleWriteGenerations.Length)
            Array.Resize(ref ruleWriteGenerations, Math.Max(genIndex + 1, rules.Count));
        ruleWriteGenerations[genIndex] = writeGeneration;
        changed.Add(id);
        if (readers.TryGetValue(id, out var list))
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r.Index > after) Queue(r);
            }
        for (int i = 0; i < allReaders.Count; i++)
        {
            var r = allReaders[i];
            if (r.Index > after) Queue(r);
        }
    }

    void Queue(Rule rule)
    {
        if (rule.Queued) return;
        rule.Queued = true;
        queue.Enqueue(rule, rule.Index);
    }

    bool Publish()
    {
        if (changed.Count == 0) { changedKeys = []; Changed = changedKeys; return false; }
        publishUpdates.Clear();
        var current = values;
        foreach (uint id in changed)
        {
            bool present = Visible(int.MaxValue, id, out int value);
            bool had = current.TryGetValue(id, out int old);
            if (present == had && (!present || old == value)) continue;
            publishUpdates.Add((id, present ? value : null));
        }
        changed.Clear();
        if (publishUpdates.Count == 0) { changedKeys = []; Changed = changedKeys; return false; }
        if (publishUpdates.Count > 1)
            publishUpdates.Sort(static (a, b) => a.Key.CompareTo(b.Key));
        var differs = new uint[publishUpdates.Count];
        for (int i = 0; i < publishUpdates.Count; i++) differs[i] = publishUpdates[i].Key;
        changedKeys = differs;
        Changed = differs;
        values = current.WithUpdates(publishUpdates);
        publishUpdates.Clear();
        Steps++;
        return true;
    }

    // The id as a rule at `index` sees it: the last earlier rule's write, else the layers' sum.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool Visible(int index, uint id, out int value)
    {
        ref var list = ref CollectionsMarshal.GetValueRefOrNullRef(writes, id);
        if (!Unsafe.IsNullRef(ref list) && list.TryLastBefore(index, out int? written))
        {
            value = written ?? 0;
            return written.HasValue;
        }
        if (layerWriters.ContainsKey(id)) { value = totals.GetValueOrDefault(id); return true; }
        value = 0;
        return false;
    }

    // Every id present for a rule at `index`.
    IEnumerable<uint> VisibleIds(int index)
    {
        foreach (uint id in layerWriters.Keys) if (Visible(index, id, out _)) yield return id;
        foreach (uint id in writes.Keys) if (!layerWriters.ContainsKey(id) && Visible(index, id, out _)) yield return id;
    }

    /// <summary>
    /// A rule's stats while it runs: the stats as the rule sees them, changed in place. Every read is recorded (a read of all
    /// of them, as an enumeration or Count is, makes the rule run again on any change before it); every write is the rule's.
    /// </summary>
    public sealed class StatView : StatMap
    {
        readonly StatGraph graph;
        Rule? rule;
        internal Dictionary<uint, int?> Written = null!;
        internal bool Done = true;

        internal StatView(StatGraph graph) => this.graph = graph;

        internal void Begin(Rule activeRule, Dictionary<uint, int?> written)
        {
            rule = activeRule;
            Written = written;
            Done = false;
        }

        internal void End()
        {
            Done = true;
            rule = null;
        }

        // The running rule of this graph comes before rule `index` (the step holds the graph's lock on this thread).
        internal bool Precedes(StatGraph g, int index) => !Done && ReferenceEquals(graph, g) && index > rule!.Index;

        Rule Live => Done ? throw new InvalidOperationException("a stat rule's view was used after the rule returned") : rule!;

        public override bool TryGetValue(uint id, [MaybeNullWhen(false)] out int value)
        {
            var r = Live;
            if (Written.TryGetValue(id, out int? own)) { value = own ?? 0; return own.HasValue; }
            if (r.Reads.Add(id))
            {
                if (!graph.readers.TryGetValue(id, out var list)) graph.readers[id] = list = [];
                list.Add(r);
            }
            return graph.Visible(r.Index, id, out value);
        }

        internal void ReadInput(int input)
        {
            var r = Live;
            if (!r.Inputs.Add(input)) return;
            if (!graph.inputReaders.TryGetValue(input, out var list)) graph.inputReaders[input] = list = [];
            list.Add(r);
        }

        protected override void Set(uint id, int value) { _ = Live; Written[id] = value; }

        public override bool Remove(uint id)
        {
            bool had = ContainsKey(id);
            Written[id] = null;
            return had;
        }

        protected override List<KeyValuePair<uint, int>> Pairs()
        {
            var r = Live;
            if (!r.ReadsAll) { r.ReadsAll = true; graph.allReaders.Add(r); }
            var ids = new HashSet<uint>(graph.VisibleIds(r.Index));
            foreach (var (id, own) in Written) if (own.HasValue) ids.Add(id); else ids.Remove(id);
            var pairs = new List<KeyValuePair<uint, int>>(ids.Count);
            foreach (uint id in ids)
                pairs.Add(new(id, Written.TryGetValue(id, out int? own) ? own!.Value
                    : graph.Visible(r.Index, id, out int v) ? v : 0));
            return pairs;
        }
    }
}

/// <summary>What a layer gives: its sums, by id. A stat written as 0 is present at 0.</summary>
public sealed class StatWriter
{
    internal readonly Dictionary<uint, int> Adds = [];

    /// <summary>Adds to the id's sum (twice adds twice).</summary>
    public void Add(uint id, int value) =>
        Adds[id] = (int)Math.Clamp((long)Adds.GetValueOrDefault(id) + value, int.MinValue, int.MaxValue);
}
