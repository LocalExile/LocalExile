namespace GameServer.Modules.Ultimatum;

/// <summary>Each challenger owns their entitlement; votes choose one shared modifier without pooling rewards.</summary>
public sealed class UltimatumParty
{
    public enum Status { Active, Withdrawn, Failed }
    public sealed record Member(string Name, Status Status, byte? Vote, bool Confirmed,
        CharacterSaves.SavedItem Preview, CharacterSaves.SavedItem[] Rewards, int Ruin = 0, long ChargeTicks = 0);
    readonly Dictionary<string, Member> members = new(StringComparer.Ordinal);
    public IReadOnlyCollection<Member> Members => members.Values;
    public IEnumerable<Member> Active => members.Values.Where(m => m.Status == Status.Active);
    public Member? Find(string name) => members.GetValueOrDefault(name);
    public bool Any => Active.Any();
    public bool Decided => Any && Active.All(m => m.Confirmed);

    public bool Join(string name, CharacterSaves.SavedItem preview, IEnumerable<CharacterSaves.SavedItem>? banked = null)
        => !string.IsNullOrWhiteSpace(name) && members.Count < 6
            && members.TryAdd(name, new(name, Status.Active, null, false, preview, banked?.ToArray() ?? []));

    public bool Vote(string name, byte index, bool confirmed, int count)
    {
        if (index >= count || Find(name) is not { Status: Status.Active } member) return false;
        members[name] = member with { Vote = index, Confirmed = confirmed };
        return true;
    }

    public byte? Resolve(int seed, int choices, bool expired = false)
    {
        if (choices == 0 || !Any || !Decided && !expired) return null;
        var votes = Active.Where(m => m.Confirmed && m.Vote < choices).GroupBy(m => m.Vote!.Value)
            .Select(g => (Choice: g.Key, Count: g.Count())).ToArray();
        var tied = votes.Length == 0 ? Enumerable.Range(0, choices).Select(i => (byte)i).ToArray()
            : votes.Where(v => v.Count == votes.Max(x => x.Count)).Select(v => v.Choice).Order().ToArray();
        return tied[new Random(seed).Next(tied.Length)];
    }

    public void Bank(Func<string, bool>? duplicate = null)
    {
        foreach (var m in Active.ToArray()) members[m.Name] = m with
            { Rewards = duplicate?.Invoke(m.Name) == true ? [.. m.Rewards, m.Preview, m.Preview] : [.. m.Rewards, m.Preview] };
        ClearVotes();
    }

    public void Preview(string name, CharacterSaves.SavedItem preview)
    {
        if (Find(name) is { Status: Status.Active } m) members[name] = m with { Preview = preview };
    }

    public CharacterSaves.SavedItem[]? Withdraw(string name)
    {
        if (Find(name) is not { Status: Status.Active } m) return null;
        members[name] = m with { Status = Status.Withdrawn, Rewards = [], Vote = null, Confirmed = false };
        return m.Rewards;
    }

    public bool Fail(string name)
    {
        if (Find(name) is not { Status: Status.Active } m) return false;
        members[name] = m with { Status = Status.Failed, Rewards = [], Vote = null, Confirmed = false };
        return true;
    }

    public bool AddRuin(string name, int count)
    {
        if (Find(name) is not { Status: Status.Active } m) return false;
        members[name] = m with { Ruin = Math.Clamp(m.Ruin + Math.Max(0, count), 0, 7) };
        return members[name].Ruin >= 7;
    }

    public void ClearVotes()
    {
        foreach (var m in Active.ToArray()) members[m.Name] = m with { Vote = null, Confirmed = false };
    }

    public int TakeChargeLosses(string name, double elapsed)
    {
        if (Find(name) is not { Status: Status.Active } m || !double.IsFinite(elapsed) || elapsed < 0) return 0;
        long ticks = (long)Math.Min(long.MaxValue, Math.Floor(elapsed));
        int lost = (int)Math.Clamp(ticks - m.ChargeTicks, 0, int.MaxValue);
        if (lost > 0) members[name] = m with { ChargeTicks = ticks };
        return lost;
    }

    public Member[] Save() => [.. members.Values];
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
