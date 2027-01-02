namespace GameServer.Modules.Ultimatum;

/// <summary>Each challenger owns their entitlement; votes choose one shared modifier without pooling rewards.</summary>
public sealed class UltimatumParty
{
    public enum Status { Active, Withdrawn, Failed }
    public sealed record Member(string Name, Status Status, byte? Vote, bool Confirmed,
        CharacterSaves.SavedItem Preview, CharacterSaves.SavedItem[] Rewards, int Ruin = 0, long ChargeTicks = 0);
    readonly object gate = new();
    readonly Dictionary<string, Member> members = new(StringComparer.Ordinal);
    public IReadOnlyCollection<Member> Members { get { lock (gate) return [.. members.Values]; } }
    public IEnumerable<Member> Active { get { lock (gate) return [.. members.Values.Where(m => m.Status == Status.Active)]; } }
    public Member? Find(string name) { lock (gate) return members.GetValueOrDefault(name); }
    public bool Any
    {
        get
        {
            lock (gate)
            {
                foreach (var m in members.Values) if (m.Status == Status.Active) return true;
                return false;
            }
        }
    }
    public int ActiveCount
    {
        get
        {
            lock (gate)
            {
                int count = 0;
                foreach (var m in members.Values) if (m.Status == Status.Active) count++;
                return count;
            }
        }
    }
    public bool Decided
    {
        get
        {
            lock (gate)
            {
                bool any = false;
                foreach (var m in members.Values)
                {
                    if (m.Status != Status.Active) continue;
                    any = true;
                    if (!m.Confirmed) return false;
                }
                return any;
            }
        }
    }

    public bool Join(string name, CharacterSaves.SavedItem preview, IEnumerable<CharacterSaves.SavedItem>? banked = null)
    {
        lock (gate) return !string.IsNullOrWhiteSpace(name) && members.Count < 6
            && members.TryAdd(name, new(name, Status.Active, null, false, preview, banked?.ToArray() ?? []));
    }

    public bool Vote(string name, byte index, bool confirmed, int count)
    {
        lock (gate)
        {
            if (index >= count || members.GetValueOrDefault(name) is not { Status: Status.Active } member) return false;
            members[name] = member with { Vote = index, Confirmed = confirmed };
            return true;
        }
    }

    public byte? Resolve(int seed, int choices, bool expired = false)
    {
        lock (gate)
        {
            var active = members.Values.Where(m => m.Status == Status.Active).ToArray();
            if (choices == 0 || active.Length == 0 || !active.All(m => m.Confirmed) && !expired) return null;
            var votes = active.Where(m => m.Confirmed && m.Vote < choices).GroupBy(m => m.Vote!.Value)
                .Select(g => (Choice: g.Key, Count: g.Count())).ToArray();
            var tied = votes.Length == 0 ? Enumerable.Range(0, choices).Select(i => (byte)i).ToArray()
                : votes.Where(v => v.Count == votes.Max(x => x.Count)).Select(v => v.Choice).Order().ToArray();
            return tied[new Random(seed).Next(tied.Length)];
        }
    }

    public void Bank(Func<string, bool>? duplicate = null)
    {
        string[] names;
        lock (gate) names = [.. members.Values.Where(m => m.Status == Status.Active).Select(m => m.Name)];
        // Run external callbacks outside the party monitor, then revalidate the member: a callback that withdraws
        // itself must not be reinstated with the old active copy.
        var duplicated = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (duplicate is not null)
            foreach (string name in names) duplicated[name] = duplicate(name);
        lock (gate)
        {
            foreach (string name in names)
            {
                if (members.GetValueOrDefault(name) is not { Status: Status.Active } m) continue;
                members[name] = m with
                {
                    Rewards = duplicated.GetValueOrDefault(name) ? [.. m.Rewards, m.Preview, m.Preview] : [.. m.Rewards, m.Preview],
                    Vote = null, Confirmed = false,
                };
            }
        }
    }

    public void Preview(string name, CharacterSaves.SavedItem preview)
    {
        lock (gate)
            if (members.GetValueOrDefault(name) is { Status: Status.Active } m) members[name] = m with { Preview = preview };
    }

    public CharacterSaves.SavedItem[]? Withdraw(string name)
    {
        lock (gate)
        {
            if (members.GetValueOrDefault(name) is not { Status: Status.Active } m) return null;
            members[name] = m with { Status = Status.Withdrawn, Rewards = [], Vote = null, Confirmed = false };
            return m.Rewards;
        }
    }

    public bool Fail(string name)
    {
        lock (gate)
        {
            if (members.GetValueOrDefault(name) is not { Status: Status.Active } m) return false;
            members[name] = m with { Status = Status.Failed, Rewards = [], Vote = null, Confirmed = false };
            return true;
        }
    }

    public bool AddRuin(string name, int count)
    {
        lock (gate)
        {
            if (members.GetValueOrDefault(name) is not { Status: Status.Active } m) return false;
            members[name] = m with { Ruin = Math.Clamp(m.Ruin + Math.Max(0, count), 0, 7) };
            return members[name].Ruin >= 7;
        }
    }

    public void ClearVotes()
    {
        lock (gate)
            foreach (var m in members.Values.Where(m => m.Status == Status.Active).ToArray())
                members[m.Name] = m with { Vote = null, Confirmed = false };
    }

    public int TakeChargeLosses(string name, double elapsed)
    {
        lock (gate)
        {
            if (members.GetValueOrDefault(name) is not { Status: Status.Active } m || !double.IsFinite(elapsed) || elapsed < 0) return 0;
            long ticks = (long)Math.Min(long.MaxValue, Math.Floor(elapsed));
            int lost = (int)Math.Clamp(ticks - m.ChargeTicks, 0, int.MaxValue);
            if (lost > 0) members[name] = m with { ChargeTicks = ticks };
            return lost;
        }
    }

    public Member[] Save() { lock (gate) return [.. members.Values]; }
    public static UltimatumParty? Restore(Member[] saved)
    {
        if (saved.Length > 6 || saved.Any(m => m is null || string.IsNullOrWhiteSpace(m.Name) || !Enum.IsDefined(m.Status)
            || m.Preview is null || m.Rewards is null || m.Rewards.Length > 26 || m.Rewards.Any(r => r is null)
            || m.Ruin is < 0 or > 7 || m.ChargeTicks < 0 || m.Vote is > 2 || m.Confirmed && m.Vote is null
            || m.Status != Status.Active && m.Rewards.Length != 0)
            || saved.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count() != saved.Length) return null;
        var result = new UltimatumParty();
        foreach (var m in saved) result.members.Add(m.Name, m with { Rewards = m.Rewards.ToArray() });
        return result;
    }
}
