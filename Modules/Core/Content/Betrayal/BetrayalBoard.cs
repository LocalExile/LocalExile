using System.Text.Json;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

/// <summary>The character's Investigation. Relationships use target rows, independent of the client's slot ordering.</summary>
internal sealed class BetrayalBoard
{
    const string SaveKey = "Betrayal.board.v1";
    public const int Slots = 14, PrisonSize = 3;
    public sealed record Target(int Rank, Job Job, bool Known = false)
    {
        public int[] Equipment { get; init; } = [];
    }
    public sealed record Prisoner(int Row, Job Job, int Intelligence, int Turns, bool KeepRank);
    public enum Relationship { Rivals, Neutral, Trusted }
    // BetrayalChoiceActions, not BetrayalChoices (the latter only names the button).
    public enum Choice { Interrogate, Release, Execute, SwapLeader = 5, Befriend = 7, GainIntelligence = 9, StealRanks = 11, VeiledItems = 21, ExecuteSafehouse = 24 }
    public sealed record Offer(int Revision, int Row, Job Job, Choice Action, int Other = 0);

    public Dictionary<int, Target> Roster { get; init; } = [];
    public List<Prisoner> Prison { get; init; } = [];
    public Dictionary<Job, int> Intelligence { get; init; } = [];
    public Dictionary<Job, int> Leaders { get; init; } = [];
    public Dictionary<int, Relationship> Relationships { get; init; } = [];
    public int Revision { get; set; }
    public Guid? RaidToken { get; set; }

    public bool Finish(Safehouses.Raid raid)
    {
        if (RaidToken != raid.Token || !Free(raid.Leader) || Leaders.GetValueOrDefault(raid.Job) != raid.Leader
            || Intelligence.GetValueOrDefault(raid.Job) < 100) return false;
        RaidToken = null;
        Intelligence[raid.Job] = 0;
        foreach (var m in raid.Members) Roster[m.Row] = Roster[m.Row] with { Known = true };
        Roster[raid.Leader] = new(0, Job.Unassigned, true);
        ElectLeaders();
        return true;
    }

    // The three reserves have null BetrayalJobsKey. An old save may have one of them in prison as a reinforcement.
    sealed record Legacy(int Rank, int Turns = 0, bool KeepRank = false);

    internal static BetrayalBoard Read(string? saved, string? legacy)
    {
        if (saved != null && JsonSerializer.Deserialize<BetrayalBoard>(saved) is { } boardSave) return boardSave;
        var old = legacy == null ? [] : JsonSerializer.Deserialize<Dictionary<int, Legacy>>(legacy) ?? [];
        var board = new BetrayalBoard();
        foreach (var m in Targets.OrderByDescending(m => m.Job != Job.Unassigned)
                     .ThenByDescending(m => old.GetValueOrDefault(m.Row)?.Turns > 0)
                     .ThenByDescending(m => m.OnInitialBoard).Take(Slots))
        {
            var entry = old.GetValueOrDefault(m.Row);
            int rank = Math.Clamp(entry?.Rank ?? m.Rank, 0, 3);
            board.Roster[m.Row] = new(rank, rank == 0 ? Job.Unassigned : m.Job, entry != null);
            // No division or intelligence was recorded for unassigned members in the original rank save.
            if (entry is { Turns: > 0 } && board.Prison.Count < PrisonSize)
                board.Prison.Add(new(m.Row, m.Job, m.Job == Job.Unassigned ? 0 : BaseIntel(rank), entry.Turns, entry.KeepRank));
        }
        board.ElectLeaders();
        return board;
    }

    public static BetrayalBoard Load(Player owner)
    {
        var data = WorldOf(owner).CharacterData;
        string? saved = data.Get(SaveKey);
        return Read(saved, saved == null ? data.Get("Betrayal.ranks.v1") : null);
    }

    public static bool Change(Player owner, Func<BetrayalBoard, bool> apply)
    {
        var data = WorldOf(owner).CharacterData;
        string? legacy = data.Get("Betrayal.ranks.v1");
        return data.Change(SaveKey, old =>
        {
            var board = Read(old, legacy);
            if (board.Roster.Count != Slots || !apply(board)) return null;
            board.Revision++;
            return JsonSerializer.Serialize(board);
        });
    }

    public bool Free(int row) => Roster.ContainsKey(row) && Prison.All(p => p.Row != row);

    public IEnumerable<Member> Available() => Targets.Where(m => Free(m.Row))
        .Select(m => m with { Job = Roster[m.Row].Job, Rank = Roster[m.Row].Rank, Upgrades = Roster[m.Row].Equipment });

    public bool Equip(int row, int count, Random rng)
    {
        if (!Roster.TryGetValue(row, out var member)) return false;
        var equipped = member.Equipment.ToList();
        int? weapon = Targets.FirstOrDefault(m => m.Row == row)?.WeaponClass;
        foreach (var group in Upgrades.Where(u => u.WeaponClass == null || u.WeaponClass == weapon)
                     .GroupBy(u => u.Slot).OrderBy(_ => rng.Next()))
        {
            if (count <= 0) break;
            if (group.Any(u => equipped.Contains(u.Row))) continue;
            equipped.Add(group.ElementAt(rng.Next(group.Count())).Row);
            count--;
        }
        if (equipped.Count == member.Equipment.Length) return false;
        Roster[row] = member with { Equipment = [.. equipped] };
        return true;
    }

    static int Pair(int a, int b) => Math.Min(a, b) | Math.Max(a, b) << 8;
    public Relationship Link(int a, int b) => Relationships.GetValueOrDefault(Pair(a, b), Relationship.Neutral);

    void ElectLeaders()
    {
        foreach (Job job in Enum.GetValues<Job>().Skip(1))
        {
            int current = Leaders.GetValueOrDefault(job);
            if (Free(current) && Roster[current].Job == job) continue;
            Leaders[job] = Roster.Where(p => p.Value.Job == job && Free(p.Key))
                .OrderByDescending(p => p.Value.Rank).Select(p => p.Key).FirstOrDefault();
        }
    }

    public void AddIntel(Job job, int amount)
    {
        if (job != Job.Unassigned && amount > 0)
            Intelligence[job] = (int)Math.Min(100, (long)Intelligence.GetValueOrDefault(job) + amount);
    }

    void Release(Prisoner prisoner)
    {
        Prison.Remove(prisoner);
        var target = Roster[prisoner.Row];
        if (!prisoner.KeepRank && target.Rank > 0)
            Roster[prisoner.Row] = target with { Rank = target.Rank - 1, Job = target.Rank == 1 ? Job.Unassigned : target.Job };
    }

    public bool Advance(IReadOnlySet<int> eligible, IEnumerable<int> defeated)
    {
        foreach (int row in defeated)
            if (Roster.TryGetValue(row, out var target)) Roster[row] = target with { Known = true };
        foreach (var prisoner in Prison.ToArray())
        {
            if (!eligible.Contains(prisoner.Row)) continue;
            AddIntel(prisoner.Job, prisoner.Intelligence);
            if (prisoner.Turns == 1) Release(prisoner);
            else Prison[Prison.IndexOf(prisoner)] = prisoner with { Turns = prisoner.Turns - 1 };
        }
        ElectLeaders();
        return true;
    }

    // Offer weights are server calibration. A betrayal needs a trusted partner still awaiting their choice.
    public Offer? Propose(int row, Job job, IEnumerable<int> remaining, Random rng, int itemChance = 0)
    {
        if (!Free(row)) return null;
        var member = Roster[row];
        var others = remaining.Where(r => r != row && Free(r)).ToArray();
        foreach (int other in others)
        {
            if (Link(row, other) != Relationship.Trusted || member.Job == Job.Unassigned) continue;
            if (Leaders.GetValueOrDefault(member.Job) == other)
                return new(Revision, row, job, Choice.SwapLeader, other);
            if (Roster[other].Rank > 0 && Roster[other].Rank + member.Rank <= 3)
                return new(Revision, row, job, Choice.StealRanks, other);
        }
        if (others.Length == 0 && rng.NextDouble() < (100L + itemChance) / 500d)
            return new(Revision, row, job, Choice.VeiledItems);
        if (member.Rank < 3 && (others.Length > 0 || member.Rank == 0 || rng.Next(2) == 0))
            return new(Revision, row, job, Choice.Execute);
        var partners = Roster.Keys.Where(r => r != row && Free(r) && Roster[r].Known && Link(r, row) != Relationship.Trusted).ToArray();
        return partners.Length > 0 ? new(Revision, row, job, Choice.Befriend, partners[rng.Next(partners.Length)])
            : new(Revision, row, job, Choice.GainIntelligence);
    }

    // The client calculates the two choice tooltips independently from the current board, including the leader bonus.
    static int BaseIntel(int rank) => rank == 0 ? 1 : rank * 2;

    public bool Apply(Offer offer, Choice choice, Func<uint, int> stat, Random rng)
    {
        int row = offer.Row, other = offer.Other;
        if (offer.Revision != Revision || !Free(row) || (other != 0 && !Free(other))
            || choice != offer.Action && choice is not (Choice.Release or Choice.Interrogate)) return false;
        if (choice == Choice.Release) return true;
        var target = Roster[row];
        bool leader = Leaders.GetValueOrDefault(target.Job) == row;
        bool Roll(uint id) => rng.Next(100) < stat(id);
        int Scale(int value) => (int)Math.Clamp(value * (100L + stat(Stat.MapBetrayalIntelligencePlusPct)) / 100, 0, 100);
        switch (choice)
        {
            case Choice.Interrogate:
                int amount = Scale(BaseIntel(target.Rank) + (leader ? target.Rank : 0));
                if (Prison.Count == PrisonSize) Release(Prison[0]);
                Prison.Add(new(row, offer.Job, Math.Min(amount, 31), 3,
                    Roll(Stat.MapBetrayalInterrogatedTargetsPctChanceToNotLoseRankOnRelease)));
                break;
            case Choice.Execute:
                int ranks = Roll(Stat.MapBetrayalExecutedTargetsGainAnAdditionalRankChancePct) ? 2 : 1;
                Roster[row] = target with { Rank = Math.Min(3, target.Rank + ranks),
                    Job = target.Job == Job.Unassigned ? offer.Job : target.Job };
                AddIntel(offer.Job, stat(Stat.MapBetrayalExecutedTargetsGrantBonusIntelligence));
                break;
            case Choice.VeiledItems:
                break; // Delivered in the area after the choice is committed.
            case Choice.GainIntelligence:
                AddIntel(offer.Job, Scale(2 * (1 + target.Rank + (leader ? target.Rank : 0))));
                break;
            case Choice.Befriend:
                Relationships[Pair(row, other)] = Link(row, other) + 1;
                AddIntel(offer.Job, Scale(4));
                break;
            case Choice.SwapLeader:
                Leaders[target.Job] = row;
                Relationships[Pair(row, other)] = Relationship.Rivals;
                break;
            case Choice.StealRanks:
                Roster[row] = target with { Rank = target.Rank + Roster[other].Rank };
                Roster[other] = new(0, Job.Unassigned, true);
                Relationships[Pair(row, other)] = Relationship.Rivals;
                break;
            default: return false;
        }
        if (Roster[row].Rank > target.Rank) Equip(row, Roster[row].Rank - target.Rank, rng);
        if (choice != Choice.Interrogate)
            AddIntel(offer.Job, stat(Stat.MapBetrayalNonInterrogateOptionsGrantXIntelligence));
        ElectLeaders();
        return true;
    }
}
