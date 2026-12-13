using GameServer.Core.Protocol.Instance;

/// <summary>Connection-owned, nonpersistent souls. Caller serializes all access, including consumption, in the area's frame.</summary>
public sealed class VaalSoulState
{
    readonly SortedDictionary<uint, VaalSoulBudget> budgets = [];
    // Souls preserved within the same area instance for Vaal gems moved to the inactive weapon set or unsocketed/stashed.
    // Dormant entries never gain souls in Gain() and restore (capped to current capacity) when re-equipped.
    readonly Dictionary<uint, uint> dormant = [];
    uint? lastGranted;
    public VaalSoulBudget[] Read() => [.. budgets.Values];
    public bool HasSources => budgets.Count > 0;
    public bool CanGain => HasSources && budgets.Values.Any(budget => budget.Current < budget.Capacity);

    /// <summary>Bumped by every change a client can see (a gained or spent soul, a new capacity, a cleared balance), so
    /// a presentation can tell that there is nothing to send without walking the sources or the player's stats.</summary>
    public int Revision { get; private set; }
    int presentedRevision = int.MinValue;
    public bool Unpresented => Revision != presentedRevision;
    public void Presented() => presentedRevision = Revision;

    public void Reconcile(IEnumerable<(uint Row, uint Capacity)> sources)
    {
        // Distinct equipped instances share one row. Differing source capacities use the largest cap by policy.
        var wanted = sources.GroupBy(s => s.Row).ToDictionary(g => g.Key, g => g.Max(s => s.Capacity));
        var removed = budgets.Keys.Except(wanted.Keys).ToArray();
        foreach (uint row in removed)
        {
            if (budgets.TryGetValue(row, out var previous) && previous.Current > 0)
                dormant[row] = previous.Current;
            else
                dormant.Remove(row);
            budgets.Remove(row);
        }
        bool changed = removed.Length > 0;
        foreach (var (row, capacity) in wanted)
        {
            bool known = budgets.TryGetValue(row, out var old);
            uint current = known ? old.Current : dormant.Remove(row, out uint preserved) ? preserved : 0u;
            var budget = new VaalSoulBudget(row, capacity, Math.Min(capacity, current));
            if (known && old == budget) continue;
            budgets[row] = budget;
            changed = true;
        }
        if (changed) Revision++;
    }

    /// <summary>One soul per eligible kill, round-robin over sorted distinct nonfull rows, regardless of rarity.</summary>
    public bool Gain() => GainEligible(null);

    public bool GainEligible(IReadOnlySet<uint>? eligible)
    {
        uint? next = null, first = null;
        foreach (var (row, budget) in budgets)
        {
            if (budget.Current >= budget.Capacity || eligible is not null && !eligible.Contains(row)) continue;
            first ??= row;
            if (lastGranted is null || row > lastGranted.Value) { next = row; break; }
        }
        if ((next ??= first) is not uint chosen) return false;
        budgets[chosen] = budgets[chosen] with { Current = budgets[chosen].Current + 1 };
        lastGranted = chosen;
        Revision++;
        return true;
    }

    /// <summary>Later executors can atomically check and pay a source's effective requirement under the caller's lock.
    /// No currently unsupported Vaal cast calls this seam.</summary>
    public bool TryConsume(uint row, uint required)
        => TryConsume(row, required, refund: false);

    public bool TryConsume(uint row, uint required, bool refund)
    {
        if (!budgets.TryGetValue(row, out var budget) || budget.Current < required) return false;
        if (!refund)
        {
            budgets[row] = budget with { Current = budget.Current - required };
            Revision++;
        }
        return true;
    }

    public void ClearBalance()
    {
        bool hadDormant = dormant.Count > 0;
        dormant.Clear();
        if (budgets.Count == 0)
        {
            if (hadDormant) lastGranted = null;
            return;
        }
        foreach (var budget in Read()) budgets[budget.ActiveSkillsRow] = budget with { Current = 0 };
        lastGranted = null;
        Revision++;
    }

    public sealed record Carried(VaalSoulBudget[] Budgets, uint? LastGranted)
    {
        public KeyValuePair<uint, uint>[]? Dormant { get; init; }
    }
    public Carried Carry()
    {
        var result = new Carried(Read(), lastGranted) { Dormant = dormant.Count == 0 ? null : [.. dormant] };
        budgets.Clear(); dormant.Clear(); lastGranted = null;
        presentedRevision = Revision;
        return result;
    }

    public void Restore(Carried carried)
    {
        budgets.Clear();
        dormant.Clear();
        foreach (var budget in carried.Budgets)
            budgets.Add(budget.ActiveSkillsRow, budget with { Current = Math.Min(budget.Current, budget.Capacity) });
        if (carried.Dormant is { Length: > 0 } savedDormant)
            foreach (var (row, current) in savedDormant)
                if (current > 0 && !budgets.ContainsKey(row))
                    dormant[row] = current;
        lastGranted = carried.LastGranted;
        Revision++;
    }
}
