using GameServer.Core.Protocol.Instance;

/// <summary>Each stolen affix contributes its stats once. The belt and jewel have independent buff timers.</summary>
public sealed class StolenMods
{
    /// <summary>BuffDefinitions row of <c>stolen_mods_buff</c> ("Headhunter", no stats of its own, cancelled on death).</summary>
    public const ushort BuffRow = 269;
    public const ushort InspiredLearningBuffRow = 874;

    /// <summary>On Headhunter's GainRareMonsterModsOnKillUniqueBelt7_: having it is what steals.</summary>
    public const uint SourceStat = Stat.GainRareMonsterModsOnKillMs;

    public const uint RandomSourceStat = Stat.GainXRandomRareMonsterModsOnKill;

    /// <summary>How long each Headhunter modifier lasts.</summary>
    public const double Seconds = 60;

    sealed record Stack(IReadOnlyList<(uint Stat, int Value)> Stats, double BeltEnd, double JewelEnd);
    public readonly record struct Buff(int Count, double Remaining);

    readonly Dictionary<ushort, Stack> _stacks = [];
    readonly Lock _lock = new();
    bool _changed;

    /// <summary>A slain monster's affixes: each one's stats by Stats.dat Id, by the affix's Mods.dat hash.</summary>
    public void Steal(MonsterModSet mods, ModCatalog catalog, double now) =>
        Steal(mods, catalog, now, Seconds);

    /// <summary>A slain monster's affixes for an explicit duration in seconds.</summary>
    public void Steal(MonsterModSet mods, ModCatalog catalog, double now, double seconds) =>
        Add(EligibleAffixes(mods, catalog), catalog, now + seconds, belt: true);

    /// <summary>Steals the randomly selected affixes and returns them for effects that have no direct stats.</summary>
    public IReadOnlyList<ItemMod> StealRandom(MonsterModSet mods, ModCatalog catalog, int count, double now, Random random, double seconds = 20)
    {
        if (count <= 0) return [];
        var eligible = EligibleAffixes(mods, catalog).ToArray();
        random.Shuffle(eligible);
        var selected = eligible[..Math.Min(count, eligible.Length)];
        Add(selected, catalog, now + seconds, belt: false);
        return selected;
    }

    /// <summary>The distinct explicit modifiers that a source can steal.</summary>
    public static IEnumerable<ItemMod> EligibleAffixes(MonsterModSet mods, ModCatalog catalog) =>
        mods.Affixes.Where(affix => catalog.ByHash(affix.Hash) is
            { Name: not ("Fractured" or "Inner Treasure" or "Soul Conduit") }).DistinctBy(affix => affix.Hash);

    void Add(IEnumerable<ItemMod> affixes, ModCatalog catalog, double ends, bool belt)
    {
        lock (_lock)
            foreach (var affix in affixes)
            {
                if (catalog.ByHash(affix.Hash) is not { } mod) continue;
                var old = _stacks.GetValueOrDefault(affix.Hash);
                double beltEnd = old?.BeltEnd ?? 0, jewelEnd = old?.JewelEnd ?? 0;
                var stats = old is not null && Math.Max(beltEnd, jewelEnd) > ends ? old.Stats
                    : mod.Stats.Zip(affix.Values, (stat, value) => (stat.Id, value)).ToArray();
                _stacks[affix.Hash] = new(stats, belt ? Math.Max(beltEnd, ends) : beltEnd,
                    belt ? jewelEnd : Math.Max(jewelEnd, ends));
                _changed = true;
            }
    }

    /// <summary>What the stacks add, sharing one contribution per affix across active steal sources.</summary>
    public IReadOnlyDictionary<uint, int> Stats(StolenMods? other = null)
    {
        if (other is null)
        {
            lock (_lock) return Sum(_stacks.Values);
        }

        Dictionary<ushort, Stack> combined;
        lock (_lock) combined = new(_stacks);
        lock (other._lock)
            foreach (var (hash, stack) in other._stacks)
                if (!combined.TryGetValue(hash, out var held)
                    || Math.Max(stack.BeltEnd, stack.JewelEnd) > Math.Max(held.BeltEnd, held.JewelEnd))
                    combined[hash] = stack;
        return Sum(combined.Values);

        static Dictionary<uint, int> Sum(IEnumerable<Stack> stacks) =>
            stacks.SelectMany(s => s.Stats).GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));
    }

    public int Count
    {
        get { lock (_lock) return _stacks.Count; }
    }

    public (int Stacks, double Remaining)? Step(double now, bool dead) => Step(now, dead, out _, out _);

    public (int Stacks, double Remaining)? Step(double now, bool dead, out Buff belt, out Buff jewel)
    {
        lock (_lock)
        {
            belt = jewel = default;
            foreach (var (hash, stack) in _stacks.ToArray())
            {
                double beltEnd = dead || stack.BeltEnd <= now ? 0 : stack.BeltEnd;
                double jewelEnd = dead || stack.JewelEnd <= now ? 0 : stack.JewelEnd;
                if (beltEnd != stack.BeltEnd || jewelEnd != stack.JewelEnd)
                {
                    if (beltEnd == 0 && jewelEnd == 0) _stacks.Remove(hash);
                    else _stacks[hash] = stack with { BeltEnd = beltEnd, JewelEnd = jewelEnd };
                    _changed = true;
                }
                if (beltEnd > 0) belt = new(belt.Count + 1, Math.Max(belt.Remaining, beltEnd - now));
                if (jewelEnd > 0) jewel = new(jewel.Count + 1, Math.Max(jewel.Remaining, jewelEnd - now));
            }
            if (!_changed) return null;
            _changed = false;
            return (_stacks.Count, Math.Max(belt.Remaining, jewel.Remaining));
        }
    }
}
