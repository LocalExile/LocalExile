using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

internal sealed partial class BetrayalBoard
{
    // BetrayalChoiceActions and ClientStrings 4403–4422 define outcomes. Frequencies are estimates.
    // An execution needs a witness. Only the last two members can betray one another.
    public Offer? Propose(int row, Job job, IEnumerable<int> remaining, Random rng, int level, int itemChance = 0)
    {
        if (!Free(row)) return null;
        var member = Roster[row];
        if (member.Job != Job.Unassigned) job = member.Job;
        var others = remaining.Where(r => r != row && Free(r)).ToArray();
        var offers = new List<Offer>();
        void Add(Choice action, int other = 0) => offers.Add(new(Revision, row, job, action, other));
        if (others is [var other] && Link(row, other) == Relationship.Trusted)
        {
            var witness = Roster[other];
            if (Reserves().Any()) Add(Choice.RemoveOther, other);
            if (member.Job != Job.Unassigned)
            {
                if (Leaders.GetValueOrDefault(member.Job) == other) Add(Choice.SwapLeader, other);
                if (witness.Rank > 0 && witness.Rank + member.Rank <= 3) Add(Choice.StealRanks, other);
                if (witness.Job != Job.Unassigned && witness.Job != member.Job)
                {
                    Add(Choice.ChangeDivisionRanks, other);
                    if (HasEquipment(witness.Job)) Add(Choice.DestroyRivalEquipment, other);
                }
            }
            if (witness.Job != Job.Unassigned && Intelligence.GetValueOrDefault(witness.Job) < 100)
                Add(Choice.StealIntelligence, other);
            if (offers.Count > 0) return offers[rng.Next(offers.Count)];
        }
        // Execute at maximum rank still has its own native tooltip (ClientStrings 4401).
        if (others.Length > 0) return new(Revision, row, job, Choice.Execute);

        // Only the last captive bargains. Scarabs require area level 68, including in the campaign.
        if (rng.NextDouble() < (100L + itemChance) / 500d)
        {
            Choice[] items = [Choice.UniqueItem, Choice.Currency, Choice.VeiledItems, Choice.Map, Choice.Scarabs];
            return new(Revision, row, job, items[rng.Next(level < 68 ? items.Length - 1 : items.Length)]);
        }
        if (Prison.Count > 0) Add(Choice.FreePrisoners);
        if (member.Job != Job.Unassigned && HasEquipment(job)) Add(Choice.DestroyEquipment);
        if (member.Job != Job.Unassigned && Relationships.Any(p => p.Value == Relationship.Rivals
            && (Roster[p.Key & 255].Job == job || Roster[p.Key >> 8].Job == job))) Add(Choice.EndDivisionRivalries);
        if (Intelligence.GetValueOrDefault(job) < 100) Add(Choice.GainIntelligenceLarge);
        if (Reserves().Any()) Add(Choice.Leave);
        var available = Roster.Keys.Where(r => r != row && Free(r) && Roster[r].Known).ToArray();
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
            With(Choice.SwapJobs, r => Roster[r].Rank == member.Rank && Roster[r].Job != Job.Unassigned && Roster[r].Job != member.Job);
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
        EnsureSlotOrder();
        int replacement = pool[rng.Next(pool.Length)].Row;
        Roster.Remove(row);
        foreach (int key in Relationships.Keys.Where(k => (k & 255) == row || (k >> 8) == row).ToArray())
            Relationships.Remove(key);
        Roster.Add(replacement, new(0, Job.Unassigned));
        int slot = SlotOrder.IndexOf(row);
        if (slot >= 0) SlotOrder[slot] = replacement;
        else SlotOrder.Add(replacement);
        return true;
    }
}
