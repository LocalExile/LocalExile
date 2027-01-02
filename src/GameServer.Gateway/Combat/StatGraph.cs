using System.Diagnostics.CodeAnalysis;
using System.Numerics;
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

    // Dense bitmask table covers every client stat id (1..23362) with 1 array load and 0 hash lookups.
    const int DenseStatLimit = 24576;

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
        public Dictionary<uint, int?> SpareWrites = [];
        public readonly List<uint> DenseReads = [];
        public HashSet<uint>? HighReads;
        public readonly HashSet<int> Inputs = [];
        public bool ReadsAll, Queued;
        public volatile bool HasHighInputs;
        public int InputMask;
        // Mark and completion versions: a concurrent mark during a run stays pending until another run consumes it,
        // without a pending-bit CAS racing the mark. Running is its own flag for RulePending.
        public long MarkedVersion, CompletedVersion;
        public volatile bool Running;
    }

    // Compact sorted write chain per stat id: inline storage for the common 1-2 writer case (0 heap allocs),
    // spilling to a sorted small array only when >= 3 rules write the same stat id.
    struct WriteChain
    {
        public int Count;
        public int Rule0, Rule1;
        public int? Val0, Val1;
        public (int Rule, int? Val)[]? Overflow;

        public void Set(int rule, int? val)
        {
            if (Count == 0) { Rule0 = rule; Val0 = val; Count = 1; return; }
            if (Overflow is null)
            {
                if (Rule0 == rule) { Val0 = val; return; }
                if (Count == 1)
                {
                    if (rule > Rule0) { Rule1 = rule; Val1 = val; }
                    else { Rule1 = Rule0; Val1 = Val0; Rule0 = rule; Val0 = val; }
                    Count = 2;
                    return;
                }
                if (Rule1 == rule) { Val1 = val; return; }
                var arr = new (int Rule, int? Val)[4];
                if (rule < Rule0) { arr[0] = (rule, val); arr[1] = (Rule0, Val0); arr[2] = (Rule1, Val1); }
                else if (rule < Rule1) { arr[0] = (Rule0, Val0); arr[1] = (rule, val); arr[2] = (Rule1, Val1); }
                else { arr[0] = (Rule0, Val0); arr[1] = (Rule1, Val1); arr[2] = (rule, val); }
                Overflow = arr;
                Count = 3;
                return;
            }
            int lo = 0, hi = Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int k = Overflow[mid].Rule;
                if (k == rule) { Overflow[mid] = (rule, val); return; }
                if (k < rule) lo = mid + 1; else hi = mid - 1;
            }
            if (Count == Overflow.Length) Array.Resize(ref Overflow, Overflow.Length * 2);
            if (lo < Count) Array.Copy(Overflow, lo, Overflow, lo + 1, Count - lo);
            Overflow[lo] = (rule, val);
            Count++;
        }

        public bool Remove(int rule)
        {
            if (Count == 0) return false;
            if (Overflow is null)
            {
                if (Rule0 == rule)
                {
                    if (Count == 2) { Rule0 = Rule1; Val0 = Val1; }
                    Count--;
                    return true;
                }
                if (Count == 2 && Rule1 == rule) { Count = 1; return true; }
                return false;
            }
            int lo = 0, hi = Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int k = Overflow[mid].Rule;
                if (k == rule)
                {
                    if (mid + 1 < Count) Array.Copy(Overflow, mid + 1, Overflow, mid, Count - mid - 1);
                    Count--;
                    return true;
                }
                if (k < rule) lo = mid + 1; else hi = mid - 1;
            }
            return false;
        }

        public readonly bool TryVisible(int index, out int? written)
        {
            if (Count == 0) { written = null; return false; }
            if (Overflow is null)
            {
                if (Count == 2 && Rule1 < index) { written = Val1; return true; }
                if (Rule0 < index) { written = Val0; return true; }
                written = null;
                return false;
            }
            int lo = 0, hi = Count - 1, found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (Overflow[mid].Rule < index) { found = mid; lo = mid + 1; } else hi = mid - 1;
            }
            if (found >= 0) { written = Overflow[found].Val; return true; }
            written = null;
            return false;
        }
    }

    readonly List<Layer> layers = [];
    readonly List<Rule> rules = [];
    readonly Dictionary<uint, int> totals = [];          // the layers' sums
    readonly Dictionary<uint, int> layerWriters = [];    // how many layers write an id (0 = absent from the sums)
    readonly Dictionary<uint, WriteChain> writes = [];   // each id's rule writes, by rule index
    ulong[]? denseReaders;                               // lazily allocated only when a rule reads a dense client stat id
    Dictionary<uint, HashSet<Rule>>? highReaders;        // fallback for server ids >= DenseStatLimit or rule index >= 64
    readonly HashSet<Rule> allReaders = [];
    readonly Dictionary<int, HashSet<Rule>> inputReaders = [];
    readonly HashSet<uint> changed = [];
    readonly PriorityQueue<Rule, int> queue = new();
    volatile Dictionary<uint, int> values = [];
    long version;
    volatile bool dirtyLayers;
    int pendingLayerMarks;
    // Marks from any thread, taken by the next step: a mark never waits for a step (which holds the graph while its rules
    // take other locks), so a thread holding one of those can mark and read.
    readonly System.Collections.Concurrent.ConcurrentQueue<int> markedLayers = new(), markedRules = new(), markedInputs = new();
    readonly int[] pendingInputs = new int[32];
    int pendingHighInputs;
    // The view of the rule running on this thread, for ReadInput.
    [ThreadStatic] static StatView? reading;

    /// <summary>The values as of the last step. Never changed after a step published it: hold it as long as needed. Reading
    /// them takes no lock.</summary>
    public IReadOnlyDictionary<uint, int> Values => values;

    /// <summary>Monotonic revision incremented whenever <see cref="Values"/> changes.</summary>
    public long Version => Volatile.Read(ref version);

    /// <summary>Whether any rule currently subscribes to <paramref name="input"/>.</summary>
    public bool HasInputReader(int input)
    {
        lock (this)
            return inputReaders.TryGetValue(input, out var set) && set.Count > 0;
    }

    /// <summary>The values the rule <paramref name="rule"/> saw in the last step: the layers' sums with the earlier rules'
    /// writes (a panel's sources, the stats before its tail).</summary>
    public Dictionary<uint, int> ValuesBefore(int rule)
    {
        lock (this)
        {
            var before = new Dictionary<uint, int>(layerWriters.Count + writes.Count);
            foreach (uint id in VisibleIds(rule))
                if (Visible(rule, id, out int value)) before[id] = value;
            return before;
        }
    }

    /// <summary>The ids whose value the last step changed (added, removed or a new value).</summary>
    public IReadOnlyCollection<uint> Changed { get; private set; } = [];

    /// <summary>Steps that changed something, layer builds and rule runs, for Game_TRACE=budget.</summary>
    public long Steps, LayerBuilds, RuleRuns;

    /// <summary>A layer, built on the first step and then each time it is marked. Returns what marks it.</summary>
    public int AddLayer(LayerBuild build)
    {
        lock (this)
        {
            layers.Add(new() { Build = build });
            dirtyLayers = true;
            return layers.Count - 1;
        }
    }

    /// <summary>A rule after those added before it, run on the first step. Returns what marks it.</summary>
    public int AddRule(RuleRun run)
    {
        lock (this)
        {
            var rule = new Rule { Index = rules.Count, Run = run };
            rules.Add(rule);
            Interlocked.Increment(ref rule.MarkedVersion);
            Queue(rule);
            return rule.Index;
        }
    }

    /// <summary>The layer's source changed: it is built again in the next step.</summary>
    public void MarkLayer(int layer)
    {
        Interlocked.Increment(ref pendingLayerMarks);
        markedLayers.Enqueue(layer);
    }

    /// <summary>State the rule reads that is not a stat changed: it runs in the next step, or in this one when a rule
    /// before it changed that state while running.</summary>
    public void MarkRule(int rule)
    {
        var target = rules[rule];
        Interlocked.Increment(ref target.MarkedVersion);
        if (reading is { } view && view.Precedes(this, rule)) Queue(target);
        else markedRules.Enqueue(rule);
    }

    /// <summary>A mark is waiting for the next step (a change made after this one ran).</summary>
    public bool MarksPending =>
        Volatile.Read(ref pendingLayerMarks) > 0 || dirtyLayers || !markedRules.IsEmpty || !markedInputs.IsEmpty;

    /// <summary>Whether <paramref name="rule"/> has a mark waiting for the next step or is running/rebuilding, including
    /// an input it read.</summary>
    public bool RulePending(int rule)
    {
        if (Volatile.Read(ref pendingLayerMarks) > 0 || dirtyLayers) return true;
        var target = rules[rule];
        if (target.Running || Volatile.Read(ref target.MarkedVersion) != Volatile.Read(ref target.CompletedVersion)) return true;
        int mask = Volatile.Read(ref target.InputMask);
        for (int input = 0; input < pendingInputs.Length && mask != 0; input++)
            if ((mask & (1 << input)) != 0 && Volatile.Read(ref pendingInputs[input]) > 0) return true;
        return target.HasHighInputs && Volatile.Read(ref pendingHighInputs) > 0;
    }

    /// <summary>An input changed: the rules that read it run in the next step.</summary>
    public void MarkInput(int input)
    {
        if ((uint)input < (uint)pendingInputs.Length) Interlocked.Increment(ref pendingInputs[input]);
        else Interlocked.Increment(ref pendingHighInputs);
        markedInputs.Enqueue(input);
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
        lock (this)
        {
            while (markedLayers.TryDequeue(out int marked))
            {
                // Keep the layer-rebuild flag set before the mark count drops, so RulePending never sees both clear.
                dirtyLayers = true;
                layers[marked].Dirty = true;
                Interlocked.Decrement(ref pendingLayerMarks);
            }
            while (markedRules.TryDequeue(out int marked)) Queue(rules[marked]);
            while (markedInputs.TryDequeue(out int input))
            {
                // Queue the rules before the count drops so a reader sees either the count or the rule pending.
                if (inputReaders.TryGetValue(input, out var set)) foreach (var r in set) Queue(r);
                if ((uint)input < (uint)pendingInputs.Length) Interlocked.Decrement(ref pendingInputs[input]);
                else Interlocked.Decrement(ref pendingHighInputs);
            }
            if (!dirtyLayers && queue.Count == 0) { Changed = []; return false; }
            if (dirtyLayers)
            {
                // Keep dirtyLayers true through the rebuild: RulePending asks whether layers are being rebuilt too.
                foreach (var layer in layers)
                    if (layer.Dirty)
                    {
                        layer.Dirty = false;
                        LayerBuilds++;
                        var into = new StatWriter();
                        layer.Build(into);
                        ApplyLayer(layer, into.Adds);
                    }
                dirtyLayers = false;
            }
            while (queue.TryDequeue(out var rule, out _))
            {
                rule.Queued = false;
                long version = Volatile.Read(ref rule.MarkedVersion);
                rule.Running = true;
                RuleRuns++;
                ClearRuleReads(rule);
                foreach (int input in rule.Inputs) inputReaders[input].Remove(rule);
                rule.Inputs.Clear();
                rule.InputMask = 0;
                rule.HasHighInputs = false;
                if (rule.ReadsAll) { allReaders.Remove(rule); rule.ReadsAll = false; }
                var written = rule.SpareWrites;
                written.Clear();
                var view = new StatView(this, rule, written);
                var outer = reading;
                reading = view;
                try { rule.Run(view); }
                finally
                {
                    view.Done = true;
                    reading = outer;
                    int inputMask = 0;
                    bool high = false;
                    foreach (int input in rule.Inputs)
                    {
                        if ((uint)input < (uint)pendingInputs.Length) inputMask |= 1 << input;
                        else high = true;
                    }
                    Volatile.Write(ref rule.InputMask, inputMask);
                    rule.HasHighInputs = high;
                    // Marks arriving during the run incremented MarkedVersion past this completed version, so the
                    // rule stays pending for the next step without losing the mark.
                    Volatile.Write(ref rule.CompletedVersion, version);
                    rule.Running = false;
                }
                ApplyRule(rule, written);
            }
            return Publish();
        }
    }

    void ClearRuleReads(Rule rule)
    {
        if (rule.DenseReads.Count > 0 && denseReaders is { } dense)
        {
            ulong clearBit = ~(1UL << rule.Index);
            var list = rule.DenseReads;
            for (int i = 0; i < list.Count; i++) dense[list[i]] &= clearBit;
            list.Clear();
        }
        if (rule.HighReads is { Count: > 0 } high && highReaders is { } map)
        {
            foreach (uint id in high)
                if (map.TryGetValue(id, out var set)) set.Remove(rule);
            high.Clear();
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
        layer.Adds = adds;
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
        var previous = rule.Writes;
        foreach (var (id, _) in previous)
            if (!written.ContainsKey(id))
            {
                ref var chain = ref CollectionsMarshal.GetValueRefOrNullRef(writes, id);
                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref chain))
                {
                    chain.Remove(rule.Index);
                    if (chain.Count == 0) writes.Remove(id);
                }
                Touched(id, rule.Index);
            }
        foreach (var (id, value) in written)
        {
            if (previous.TryGetValue(id, out int? old) && old == value) continue;
            ref var chain = ref CollectionsMarshal.GetValueRefOrAddDefault(writes, id, out _);
            chain.Set(rule.Index, value);
            Touched(id, rule.Index);
        }
        rule.Writes = written;
        rule.SpareWrites = previous;
    }

    // An id changed for the rules after index `after` (-1: the layers' sums, every rule).
    void Touched(uint id, int after)
    {
        changed.Add(id);
        if (id < DenseStatLimit && denseReaders is { } dense)
        {
            ulong mask = dense[id];
            if (mask != 0)
            {
                if (after >= 63) mask = 0;
                else if (after >= 0) mask &= ~0UL << (after + 1);
                while (mask != 0)
                {
                    int idx = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    Queue(rules[idx]);
                }
            }
        }
        if (highReaders is { } map && map.TryGetValue(id, out var set))
            foreach (var r in set) if (r.Index > after) Queue(r);
        foreach (var r in allReaders) if (r.Index > after) Queue(r);
    }

    void Queue(Rule rule)
    {
        if (rule.Queued) return;
        rule.Queued = true;
        Interlocked.Increment(ref rule.MarkedVersion);
        queue.Enqueue(rule, rule.Index);
    }

    bool Publish()
    {
        if (changed.Count == 0) { Changed = []; return false; }
        Dictionary<uint, int>? next = null;
        List<uint>? differs = null;
        foreach (uint id in changed)
        {
            bool present = Visible(int.MaxValue, id, out int value);
            bool had = values.TryGetValue(id, out int old);
            if (present == had && (!present || old == value)) continue;
            next ??= new Dictionary<uint, int>(values);
            if (present) next[id] = value; else next.Remove(id);
            (differs ??= new(changed.Count)).Add(id);
        }
        changed.Clear();
        Changed = differs is null ? [] : differs;
        if (next is null) return false;
        values = next;
        Volatile.Write(ref version, version + 1);
        Steps++;
        return true;
    }

    // The id as a rule at `index` sees it: the last earlier rule's write, else the layers' sum.
    bool Visible(int index, uint id, out int value)
    {
        ref var chain = ref CollectionsMarshal.GetValueRefOrNullRef(writes, id);
        if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref chain)
            && chain.TryVisible(index, out int? written))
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
        readonly Rule rule;
        internal readonly Dictionary<uint, int?> Written;
        internal bool Done;

        internal StatView(StatGraph graph, Rule rule, Dictionary<uint, int?> written)
        {
            this.graph = graph;
            this.rule = rule;
            Written = written;
        }

        // The running rule of this graph comes before rule `index` (the step holds the graph's lock on this thread).
        internal bool Precedes(StatGraph g, int index) => !Done && ReferenceEquals(graph, g) && index > rule.Index;

        Rule Live => Done ? throw new InvalidOperationException("a stat rule's view was used after the rule returned") : rule;

        public override bool TryGetValue(uint id, [MaybeNullWhen(false)] out int value)
        {
            var r = Live;
            if (Written.TryGetValue(id, out int? own)) { value = own ?? 0; return own.HasValue; }
            if (id < DenseStatLimit && r.Index < 64)
            {
                var dense = graph.denseReaders ??= new ulong[DenseStatLimit];
                ulong bit = 1UL << r.Index;
                if ((dense[id] & bit) == 0)
                {
                    dense[id] |= bit;
                    r.DenseReads.Add(id);
                }
            }
            else
            {
                var high = r.HighReads ??= [];
                if (high.Add(id))
                {
                    var map = graph.highReaders ??= [];
                    if (!map.TryGetValue(id, out var set)) map[id] = set = [];
                    set.Add(r);
                }
            }
            return graph.Visible(r.Index, id, out value);
        }

        internal void ReadInput(int input)
        {
            var r = Live;
            if (!r.Inputs.Add(input)) return;
            if (!graph.inputReaders.TryGetValue(input, out var set)) graph.inputReaders[input] = set = [];
            set.Add(r);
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
