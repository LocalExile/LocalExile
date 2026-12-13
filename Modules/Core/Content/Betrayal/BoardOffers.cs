using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

internal sealed partial class BetrayalBoard
{
    // BetrayalChoiceActions and ClientStrings 4403–4422 define outcomes. Frequencies are estimates.
    // Removal is offered only for members without an outstanding choice after this one.
    public Offer? Propose(int row, Job job, IEnumerable<int> remaining, Random rng, int itemChance = 0)
    {
        if (!Free(row)) return null;
        var member = Roster[row];
        if (member.Job != Job.Unassigned) job = member.Job;
        var others = remaining.Where(r => r != row && Free(r)).ToArray();
        var betray = new List<Offer>();
        foreach (int other in others)
        {
            if (Link(row, other) != Relationship.Trusted || member.Job == Job.Unassigned) continue;
            if (Leaders.GetValueOrDefault(member.Job) == other)
                betray.Add(new(Revision, row, job, Choice.SwapLeader, other));
            if (Roster[other].Rank > 0 && Roster[other].Rank + member.Rank <= 3)
                betray.Add(new(Revision, row, job, Choice.StealRanks, other));
            if (Roster[other].Job is not Job.Unassigned && Roster[other].Job != member.Job)
            {
                betray.Add(new(Revision, row, job, Choice.ChangeDivisionRanks, other));
                if (HasEquipment(Roster[other].Job))
                    betray.Add(new(Revision, row, job, Choice.DestroyRivalEquipment, other));
            }
            if (Roster[other].Job != Job.Unassigned && Intelligence.GetValueOrDefault(Roster[other].Job) < 100)
                betray.Add(new(Revision, row, job, Choice.StealIntelligence, other));
        }
        if (betray.Count > 0) return betray[rng.Next(betray.Count)];
        if (others.Length == 0 && rng.NextDouble() < (100L + itemChance) / 500d)
        {
            Choice[] items = [Choice.UniqueItem, Choice.Currency, Choice.VeiledItems, Choice.Map, Choice.Scarabs];
            return new(Revision, row, job, items[rng.Next(items.Length)]);
        }
        if (member.Rank < 3 && (others.Length > 0 || member.Rank == 0 || rng.Next(2) == 0))
            return new(Revision, row, job, Choice.Execute);

        var offers = new List<Offer>();
        void Add(Choice action, int other = 0) => offers.Add(new(Revision, row, job, action, other));
        if (Prison.Count > 0) Add(Choice.FreePrisoners);
        if (member.Job != Job.Unassigned && HasEquipment(job)) Add(Choice.DestroyEquipment);
        if (Relationships.ContainsValue(Relationship.Rivals)) Add(Choice.EndRivalries);
        if (member.Job != Job.Unassigned && Relationships.Any(p => p.Value == Relationship.Rivals
            && (Roster[p.Key & 255].Job == job || Roster[p.Key >> 8].Job == job))) Add(Choice.EndDivisionRivalries);
        if (Intelligence.GetValueOrDefault(job) < 100) Add(Choice.GainIntelligenceLarge);
        if (Reserves().Any()) Add(Choice.Leave);
        var available = Roster.Keys.Where(r => r != row && Free(r) && Roster[r].Known && !others.Contains(r)).ToArray();
        void With(Choice action, Func<int, bool> eligible)
        {
            var pool = available.Where(eligible).ToArray();
            if (pool.Length > 0) Add(action, pool[rng.Next(pool.Length)]);
        }
        With(Choice.Befriend, r => Link(r, row) != Relationship.Trusted && Roster[r].Job != Job.Unassigned
            && Intelligence.GetValueOrDefault(Roster[r].Job) < 100);
        if (member.Job != Job.Unassigned)
        {
            With(Choice.Promote, r => Roster[r].Job == Job.Unassigned && Link(r, row) == Relationship.Neutral);
            With(Choice.SwapJobs, r => Roster[r].Job != Job.Unassigned && Roster[r].Job != member.Job);
            if (Reserves().Any()) With(Choice.RemoveOther, r => Link(r, row) == Relationship.Trusted);
        }
        if (offers.Count == 0 || Intelligence.GetValueOrDefault(job) < 100) Add(Choice.GainIntelligence);
        return offers[rng.Next(offers.Count)];
    }

    bool HasEquipment(Job job) => Roster.Values.Any(m => m.Job == job && m.Equipment.Length > 0);

    IEnumerable<Member> Reserves() => Targets.Where(m => !Roster.ContainsKey(m.Row) && Monsters.Find(m.Variety) is { Supported: true });

    bool Replace(int row, Random rng)
    {
        var pool = Reserves().ToArray();
        if (pool.Length == 0 || !Free(row)) return false;
        Roster.Remove(row);
        foreach (int key in Relationships.Keys.Where(k => (k & 255) == row || (k >> 8) == row).ToArray())
            Relationships.Remove(key);
        Roster.Add(pool[rng.Next(pool.Length)].Row, new(0, Job.Unassigned));
        return true;
    }
}
