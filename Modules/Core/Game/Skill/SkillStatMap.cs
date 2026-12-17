using System.Collections;

public static partial class Game
{
    /// <summary>The player stat ids one granted skill's work read; a change to any other id leaves its local work untouched.</summary>
    internal sealed class SkillStatTracker
    {
        // Stat keys are dense row ids (Stats.dat + 1): a bitset is smaller and faster than a HashSet for the ~200-700
        // reads a skill makes.
        const int Words = 366;
        ulong[]? reads;
        HashSet<uint>? high;
        public bool ReadsAll;

        public void Read(uint key)
        {
            if (ReadsAll) return;
            int word = (int)(key >> 6);
            if (word < Words)
                (reads ??= new ulong[Words])[word] |= 1UL << (int)(key & 63);
            else
                (high ??= []).Add(key);
        }

        public void ReadAll() => ReadsAll = true;

        public bool Affected(HashSet<uint> changed)
        {
            if (ReadsAll) return true;
            var bits = reads;
            var extra = high;
            if (bits is null && extra is null) return false;
            foreach (uint key in changed)
            {
                int word = (int)(key >> 6);
                if (bits is not null && word < Words && (bits[word] & (1UL << (int)(key & 63))) != 0) return true;
                if (extra is not null && extra.Contains(key)) return true;
            }
            return false;
        }
    }

    /// <summary>A read-only player stat map whose reads are recorded for one skill's dependency set.</summary>
    internal sealed class TrackedStatMap : IReadOnlyDictionary<uint, int>
    {
        readonly IReadOnlyDictionary<uint, int> stats;
        readonly Dictionary<uint, int>? map;
        readonly SkillStatTracker tracker;
        public TrackedStatMap(IReadOnlyDictionary<uint, int> stats, SkillStatTracker tracker)
        {
            this.stats = stats;
            this.tracker = tracker;
            map = stats as Dictionary<uint, int>;
        }
        public IReadOnlyDictionary<uint, int> Inner => stats;
        public int this[uint key] { get { tracker.Read(key); return map is not null ? map[key] : stats[key]; } }
        public bool TryGetValue(uint key, out int value)
        {
            tracker.Read(key);
            return map is not null ? map.TryGetValue(key, out value) : stats.TryGetValue(key, out value);
        }
        public bool ContainsKey(uint key)
        {
            tracker.Read(key);
            return map is not null ? map.ContainsKey(key) : stats.ContainsKey(key);
        }
        public IEnumerable<uint> Keys { get { tracker.ReadAll(); return stats.Keys; } }
        public IEnumerable<int> Values { get { tracker.ReadAll(); return stats.Values; } }
        public int Count { get { tracker.ReadAll(); return stats.Count; } }
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator() { tracker.ReadAll(); return stats.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A stat write or removal in the order a skill's calculation applied it.</summary>
    internal readonly record struct SkillStatOp(uint Key, int Value, bool Remove);

    /// <summary>
    /// A skill's stats as its own writes over the player's final stats, without copying the player's dictionary. Reads of
    /// a key the skill has not written are recorded as dependencies of the skill; writes and removals are kept in order so
    /// the final ordered list can be produced directly (or replayed when a key was removed and written again).
    /// </summary>
    internal sealed class SkillStatMap : IReadOnlyDictionary<uint, int>
    {
        readonly IReadOnlyDictionary<uint, int> player;
        readonly Dictionary<uint, int>? baseMap;
        readonly SkillStatTracker? tracker;
        readonly Dictionary<uint, int> written = new(128);
        readonly HashSet<uint> removed = [];
        readonly List<SkillStatOp> log = new(128);
        bool reAdded;

        public SkillStatMap(IReadOnlyDictionary<uint, int> player, SkillStatTracker? tracker = null)
        {
            var source = player is TrackedStatMap tracked ? tracked.Inner : player;
            this.player = source;
            baseMap = source as Dictionary<uint, int>;
            this.tracker = tracker;
        }

        public SkillStatOp[] Log => [.. log];
        public HashSet<uint> LocalKeys
        {
            get
            {
                var keys = new HashSet<uint>(written.Keys);
                keys.UnionWith(removed);
                return keys;
            }
        }

        public void MarkReadsAll() => tracker?.ReadAll();

        public void Set(uint key, int value)
        {
            if (removed.Count > 0 && removed.Remove(key)) reAdded = true;
            written[key] = value;
            log.Add(new(key, value, false));
        }

        bool TryRead(uint key, out int value)
        {
            if (written.TryGetValue(key, out value)) return true;
            if (removed.Count > 0 && removed.Contains(key)) { value = 0; return false; }
            tracker?.Read(key);
            return baseMap is not null ? baseMap.TryGetValue(key, out value) : player.TryGetValue(key, out value);
        }

        public int this[uint key]
        {
            get => TryRead(key, out int value) ? value : throw new KeyNotFoundException();
            set => Set(key, value);
        }

        public int GetValueOrDefault(uint key) => TryRead(key, out int value) ? value : 0;
        public int GetValueOrDefault(uint key, int defaultValue) => TryRead(key, out int value) ? value : defaultValue;
        public bool TryGetValue(uint key, out int value) => TryRead(key, out value);
        public bool ContainsKey(uint key) => TryRead(key, out _);

        public bool Remove(uint key)
        {
            if (!TryRead(key, out _)) { log.Add(new(key, 0, true)); return false; }
            written.Remove(key);
            removed.Add(key);
            log.Add(new(key, 0, true));
            return true;
        }

        public IEnumerable<uint> Keys { get { tracker?.ReadAll(); return PairsUntracked().Select(p => p.Key); } }
        public IEnumerable<int> Values { get { tracker?.ReadAll(); return PairsUntracked().Select(p => p.Value); } }
        public int Count { get { tracker?.ReadAll(); return PairsUntracked().Length; } }
        public IEnumerator<KeyValuePair<uint, int>> GetEnumerator()
        {
            tracker?.ReadAll();
            return PairsUntracked().Select(p => new KeyValuePair<uint, int>(p.Key, p.Value)).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // The skill's final ordered (key, value) list, without recording reads: the record carries every player stat.
        public (uint Key, int Value)[] PairsUntracked() => !reAdded
            ? FastPairs()
            : Replay(player, Log);

        public Dictionary<uint, int> ToDictionaryUntracked()
        {
            if (reAdded) return ReplayDict(player, Log);
            var values = new Dictionary<uint, int>(player.Count + written.Count);
            foreach (var (key, value) in player)
            {
                if (removed.Count > 0 && removed.Contains(key)) continue;
                values[key] = written.TryGetValue(key, out int own) ? own : value;
            }
            foreach (var (key, value) in written)
                if (!player.ContainsKey(key)) values[key] = value;
            return values;
        }

        (uint Key, int Value)[] FastPairs()
        {
            int extra = 0, removedBase = 0;
            foreach (var (key, _) in written)
                if (!player.ContainsKey(key)) extra++;
            if (removed.Count > 0)
                foreach (uint key in removed)
                    if (player.ContainsKey(key)) removedBase++;
            int count = player.Count - removedBase + extra;
            var pairs = new (uint Key, int Value)[count];
            int i = 0;
            foreach (var (key, value) in player)
            {
                if (removed.Count > 0 && removed.Contains(key)) continue;
                pairs[i++] = (key, written.TryGetValue(key, out int own) ? own : value);
            }
            foreach (var (key, value) in written)
                if (!player.ContainsKey(key)) pairs[i++] = (key, value);
            return pairs;
        }

        static Dictionary<uint, int> ReplayDict(IReadOnlyDictionary<uint, int> player, SkillStatOp[] log)
        {
            var values = new Dictionary<uint, int>(player.Count);
            foreach (var (key, value) in player) values[key] = value;
            foreach (var op in log)
                if (op.Remove) values.Remove(op.Key);
                else values[op.Key] = op.Value;
            return values;
        }

        // Rebuild the ordered (key, value) list from another player snapshot with this skill's cached writes.
        public static (uint Key, int Value)[] Replay(IReadOnlyDictionary<uint, int> player, SkillStatOp[] log)
        {
            var values = ReplayDict(player, log);
            var pairs = new (uint Key, int Value)[values.Count];
            int i = 0;
            foreach (var (key, value) in values) pairs[i++] = (key, value);
            return pairs;
        }
    }
}
