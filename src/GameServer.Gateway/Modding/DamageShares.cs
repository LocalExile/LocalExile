/// <summary>What each application contributed to a damage-over-time set's ticks, so one tick's reported total can be
/// split
/// among the owners and skills whose applications actually dealt it (the strongest ignite, every live poison stack).
/// Weights
/// are raw damage (rate times seconds); they only matter relative to each other. Allocated by a set only once it tracks
/// them.
/// <para>The set rounds its damage to whole points and carries the fraction, so the weights recorded for damage still
/// in the
/// set's fraction stay until the tick that deals it (<see cref="Take"/> with nothing to take keeps them). Each owner
/// and skill
/// keeps its own rounding balance, so over many ticks every one is credited its share (two equal stacks dealing one
/// point
/// a tick get half the points each, not all of them to one). When the set drops its fraction (its last application
/// expired
/// without reaching a whole point) the weights go with it (<see cref="DiscardFraction"/>), unless whole damage the set
/// already returned is still waiting to be taken.</para></summary>
public sealed class DamageShares
{
    struct Entry
    {
        public Player? Owner;
        public string? Skill;
        public double Weight;   // raw damage recorded since the last take
        public double Balance;  // credit owed (positive) or advanced (negative), in points, carried across takes
    }

    readonly List<Entry> entries = [];
    long owed;
    int exponent;   // weights are kept scaled by 2^-exponent, raised when a sum would overflow a double

    public bool Empty
    {
        get
        {
            foreach (var e in entries) if (e.Weight > 0) return false;
            return true;
        }
    }

    public void Add(string? skill, double weight) => Add(null, skill, weight);

    /// <summary>Records <paramref name="weight"/> raw damage dealt by <paramref name="owner"/>'s <paramref
    /// name="skill"/>.
    /// A weight that is not finite and positive is ignored; a sum too large for a double scales every weight down (only
    /// their
    /// ratios matter).</summary>
    public void Add(Player? owner, string? skill, double weight)
    {
        if (!double.IsFinite(weight) || weight <= 0) return;
        AddScaled(owner, skill, Math.ScaleB(weight, -exponent), 0);
    }

    // Adds a weight already at this set's scale and a rounding balance to the owner's and skill's entry (made for
    // either).
    void AddScaled(Player? owner, string? skill, double weight, double balance)
    {
        if (!(weight > 0) && balance == 0) return;
        int at = -1;
        for (int i = 0; i < entries.Count; i++)
            if (ReferenceEquals(entries[i].Owner, owner) && entries[i].Skill == skill) { at = i; break; }
        if (at < 0) { entries.Add(new Entry { Owner = owner, Skill = skill }); at = entries.Count - 1; }
        var entry = entries[at];
        entry.Balance += balance;
        if (!(weight > 0)) { entries[at] = entry; return; }
        while (!double.IsFinite(entry.Weight + weight))
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var other = entries[i];
                other.Weight = Math.ScaleB(other.Weight, -64);
                entries[i] = other;
            }
            entry.Weight = Math.ScaleB(entry.Weight, -64);
            weight = Math.ScaleB(weight, -64);
            exponent += 64;
        }
        entry.Weight += weight;
        entries[at] = entry;
    }

    /// <summary>The set returned <paramref name="whole"/> points that a later <see cref="Take"/> will split.</summary>
    public void Owe(int whole)
    {
        if (whole > 0) owed += whole;
    }

    /// <summary>The set dropped its fractional damage: the weights recorded for it go too, unless whole damage it
    /// returned is
    /// still to be taken (those weights describe that damage).</summary>
    public void DiscardFraction()
    {
        if (owed > 0) return;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            e.Weight = 0;
            entries[i] = e;
        }
        Prune();
    }

    /// <summary>The set kept only <paramref name="kept"/> of the <paramref name="raw"/> damage recorded since the last
    /// take (a cleanse dropped the rest): the weights shrink in proportion, counting whole damage still to be taken as
    /// kept, so an application that was cleansed before it reached a point takes none of a later one.</summary>
    public void Truncate(double kept, double raw)
    {
        if (!(raw > kept) || !(raw > 0)) return;
        double total = owed + raw;
        double keep = Math.Clamp((owed + Math.Max(0, kept)) / total, 0, 1);
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            e.Weight *= keep;
            entries[i] = e;
        }
        Prune();
    }

    public void Clear()
    {
        entries.Clear();
        owed = 0;
        exponent = 0;
    }

    /// <summary>Moves every weight, rounding balance and owed point into <paramref name="target"/> and clears this set.
    /// Both
    /// sets are brought to the larger of their scales, so a weight only ever shrinks (it never overflows back to
    /// infinity),
    /// and an entry with only a balance left keeps it.</summary>
    public void MoveTo(DamageShares target)
    {
        if (ReferenceEquals(target, this)) return;
        int common = Math.Max(exponent, target.exponent);
        target.Rescale(common);
        foreach (var e in entries)
            target.AddScaled(e.Owner, e.Skill, Math.ScaleB(e.Weight, exponent - common), e.Balance);
        target.owed += owed;
        Clear();
    }

    void Rescale(int to)
    {
        if (to == exponent) return;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            e.Weight = Math.ScaleB(e.Weight, exponent - to);
            entries[i] = e;
        }
        exponent = to;
    }

    /// <summary>Splits <paramref name="total"/> among the recorded skills (owners left out).</summary>
    public void Take(int total, List<(string? Skill, int Damage)> parts)
    {
        parts.Clear();
        var owned = new List<(Player? Owner, string? Skill, int Damage)>();
        Take(total, owned);
        foreach (var (_, skill, damage) in owned)
        {
            int i = parts.FindIndex(p => p.Skill == skill);
            if (i < 0) parts.Add((skill, damage));
            else parts[i] = (skill, parts[i].Damage + damage);
        }
    }

    /// <summary>Splits <paramref name="total"/> whole points among the recorded owners and skills in proportion to
    /// their
    /// weights, the parts summing to it exactly; each keeps the fraction it was not given (or was given ahead) for the
    /// next
    /// take. A total with no record is one part of no owner and unknown skill (null). A total of zero or less splits
    /// nothing
    /// and keeps the weights: their damage is still in the set's fraction.</summary>
    public void Take(int total, List<(Player? Owner, string? Skill, int Damage)> parts)
    {
        parts.Clear();
        if (total <= 0) return;
        owed = Math.Max(0, owed - total);
        double max = 0;
        foreach (var e in entries) if (e.Weight > max) max = e.Weight;
        if (!(max > 0)) { parts.Add((null, null, total)); return; }
        double sum = 0;
        foreach (var e in entries) sum += e.Weight / max;   // in (0, Count]: never overflows
        int given = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.Weight > 0) e.Balance += total * (e.Weight / max / sum);
            e.Weight = 0;
            int whole = e.Balance > 0 ? (int)Math.Min(total - given, Math.Floor(e.Balance + 1e-9)) : 0;
            e.Balance -= whole;
            given += whole;
            entries[i] = e;
            if (whole > 0) AddPart(parts, e.Owner, e.Skill, whole);
        }
        // The points the floors left go to the largest remaining balances, one each, then to the first if any remain.
        while (given < total)
        {
            int best = -1;
            for (int i = 0; i < entries.Count; i++)
                if (best < 0 || entries[i].Balance > entries[best].Balance) best = i;
            var e = entries[best];
            e.Balance -= 1;
            entries[best] = e;
            given++;
            AddPart(parts, e.Owner, e.Skill, 1);
        }
        Prune();
        void AddPart(List<(Player? Owner, string? Skill, int Damage)> list, Player? owner, string? skill, int damage)
        {
            for (int j = 0; j < list.Count; j++)
                if (ReferenceEquals(list[j].Owner, owner) && list[j].Skill == skill)
                {
                    list[j] = (owner, skill, list[j].Damage + damage);
                    return;
                }
            list.Add((owner, skill, damage));
        }
    }

    void Prune()
    {
        // A balance within a point of zero is a rounding remainder worth keeping; a skill with neither weight nor
        // balance goes.
        entries.RemoveAll(e => e.Weight <= 0 && Math.Abs(e.Balance) < 1e-9);
        if (Empty) exponent = 0;
    }
}
