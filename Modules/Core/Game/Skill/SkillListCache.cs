using System.Collections;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>The immutable skill list currently in force, kept inside one stable list reference so an incremental stat
    /// update (same skills, changed records) does not look like a full list rebuild to callers holding the cache field.</summary>
    sealed class SkillListSnapshot : IReadOnlyList<GrantedSkill>
    {
        IReadOnlyList<GrantedSkill> current = [];
        public IReadOnlyList<GrantedSkill> Current => Volatile.Read(ref current);
        public void Set(IReadOnlyList<GrantedSkill> next) => Volatile.Write(ref current, next);
        public int Count => Current.Count;
        public GrantedSkill this[int index] => Current[index];
        public IEnumerator<GrantedSkill> GetEnumerator() => Current.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    enum SkillListEntryKind : byte { Default, Gem, Extra, Sentinel }

    /// <summary>One record in the cached list and, for a gem skill, its local stat work and player stat dependencies.</summary>
    sealed class SkillListEntry(SkillListEntryKind kind, GrantedSkill record)
    {
        public readonly SkillListEntryKind Kind = kind;
        public GrantedSkill Record = record;
        public GemSkillInfo Gem;
        public SkillStatTracker? Deps;
        public SkillStatOp[]? Log;
        public HashSet<uint>? LocalKeys;
        public SkillStatOverlay? Overlay;
        public SupportedGem? Supported;

        public SkillListEntry(GemSkillInfo gem, GrantedSkill record, SkillStatTracker deps, SkillStatOp[] log,
            HashSet<uint> localKeys, SkillStatOverlay? overlay, SupportedGem? supported) : this(SkillListEntryKind.Gem, record)
        {
            Gem = gem;
            Deps = deps;
            Log = log;
            LocalKeys = localKeys;
            Overlay = overlay;
            Supported = supported;
        }
    }

    sealed class PlayerSkillsState
    {
        public required SkillSnapshotInputs Inputs;
        public required SkillListSnapshot Container;
        public required Dictionary<uint, int> CharacterStats;
        public required Dictionary<uint, int> FinalStats;
        public required IReadOnlyList<(uint, int)> FinalList;
        public SkillBaseStats? BaseStats;
        public required List<SkillListEntry> Entries;
        public required long DynamicRevision;
        public void AdvanceDynamicRevision(long revision)
        {
            long current;
            while (revision > (current = Volatile.Read(ref DynamicRevision)))
                if (Interlocked.CompareExchange(ref DynamicRevision, revision, current) == current) break;
        }
        public required GemSkillInfo[] Gems;
        public required int DefaultCount;
        public required IReadOnlyList<GrantedSkill> ExtraSkills;
        public IReadOnlyDictionary<uint, int>? RawSources;
    }

    // A provider can return a new, equivalent record each time (or no skills outside its area).
    // SameSkillShape compares the wire fields other than the stat lists.
    static bool ExtraSkillsMatch(Player player, IReadOnlyList<GrantedSkill> previous)
    {
        if (!GameEvents.GrantedSkills.Any) return previous.Count == 0;
        var current = GameEvents.ExtraSkills(player);
        if (current.Count != previous.Count) return false;
        for (int i = 0; i < current.Count; i++)
        {
            var a = previous[i];
            var b = current[i];
            if (ReferenceEquals(a, b)) continue;
            if (!SameSkillShape(a, b) || !(a.Stats ?? []).SequenceEqual(b.Stats ?? [])) return false;
            for (int j = 0; j < a.ExtraStatSets.Count; j++)
                if (!a.ExtraStatSets[j].Stats.SequenceEqual(b.ExtraStatSets[j].Stats)) return false;
        }
        return true;
    }

    static IReadOnlyList<GrantedSkill>? CurrentPlayerSkills(Player player) =>
        player.PlayerSkillsCache is SkillListSnapshot snapshot ? snapshot.Current : player.PlayerSkillsCache;

    static void DiffPlayerStats(IReadOnlyDictionary<uint, int> before, IReadOnlyDictionary<uint, int> after, HashSet<uint> changed)
    {
        foreach (var (key, value) in after)
            if (!before.TryGetValue(key, out int old) || old != value) changed.Add(key);
        foreach (uint key in before.Keys)
            if (!after.ContainsKey(key)) changed.Add(key);
    }
}
