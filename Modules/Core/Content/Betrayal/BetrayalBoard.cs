using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Accounts;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

/// <summary>The account's league Investigation. Relationships use target rows, independent of the client's slot ordering.</summary>
internal sealed partial class BetrayalBoard
{
    const string SaveKey = "Betrayal.board.v1";
    public const int Slots = 14, PrisonSize = 3;
    static readonly string[] BetrayalRankInputs = ["rank", "keep_rank"];
    public sealed record Target(int Rank, Job Job, bool Known = false)
    {
        public int[] Equipment { get; init; } = [];
    }
    public sealed record Prisoner(int Row, Job Job, int Intelligence, int Turns, bool KeepRank, int Started = 0);
    public enum Relationship { Rivals, Neutral, Trusted }
    // BetrayalChoiceActions, not BetrayalChoices (the latter only names the button).
    public enum Choice
    {
        Interrogate, Release, Execute, Promote, SwapJobs, SwapLeader, RemoveOther, Befriend, GainIntelligenceLarge,
        GainIntelligence, Leave, StealRanks, StealIntelligence, FreePrisoners, DestroyEquipment, EndRivalries,
        EndDivisionRivalries, DestroyRivalEquipment, ChangeDivisionRanks, UniqueItem, Currency, VeiledItems, Map,
        Scarabs, ExecuteSafehouse,
    }
    public sealed record Offer(int Revision, int Row, Job Job, Choice Action, int Other = 0);

    public Dictionary<int, Target> Roster { get; init; } = [];
    public List<int> SlotOrder { get; init; } = [];
    public List<Prisoner> Prison { get; init; } = [];
    public Dictionary<Job, int> Intelligence { get; init; } = [];
    public sealed record DivisionProgress(int Highest, long Total, int Count);
    public Dictionary<Job, DivisionProgress> Areas { get; init; } = [];
    public Dictionary<Job, int> Leaders { get; init; } = [];
    public Dictionary<int, Relationship> Relationships { get; init; } = [];
    public int Revision { get; set; }
    // Older boards have just one token. A field raid and a hideout raid of different divisions
    // can coexist, while reopening the same division invalidates its previous claim.
    public Guid? RaidToken { get; set; }
    public Dictionary<Job, Guid> RaidTokens { get; init; } = [];
    public Dictionary<Job, int> ActingLeaders { get; init; } = [];

    public bool Owns(Safehouses.Raid raid) => RaidTokens.TryGetValue(raid.Job, out var token)
        ? token == raid.Token : RaidToken == raid.Token;

    public bool Finish(Safehouses.Raid raid)
    {
        if (!Owns(raid) || Intelligence.GetValueOrDefault(raid.Job) < 100) return false;
        RaidTokens.Remove(raid.Job);
        RaidToken = null;
        Intelligence[raid.Job] = 0;
        Areas.Remove(raid.Job);
        foreach (var m in raid.Members)
            if (Roster.TryGetValue(m.Row, out var current)) Roster[m.Row] = current with { Known = true };
        // The raid freezes the roster at opening. A second field encounter can move, replace or
        // imprison its leader before entry. Spend only this claim and never demote the successor.
        bool executed = Free(raid.Leader) && Leaders.GetValueOrDefault(raid.Job) == raid.Leader;
        if (executed) Roster[raid.Leader] = new(0, Job.Unassigned, true);
        ElectLeaders();
        // In a two-member safehouse the survivor only leads until the next field encounter.
        // Record the actual survivor so a changed division cannot inherit this vacancy.
        if (executed && raid.Members.Length == 2 && Leaders[raid.Job] != 0
            && raid.Members.Any(m => m.Row == Leaders[raid.Job]) && Roster.Values.Count(m => m.Job == raid.Job) == 1)
            ActingLeaders[raid.Job] = Leaders[raid.Job];
        return true;
    }

    public static BetrayalBoard ForField(Player player, Random rng)
    {
        var board = ForInstance(player);
        if (board.ActingLeaders.Count == 0) return board;
        ChangeForInstance(player, b =>
        {
            if (b.ActingLeaders.Count == 0) return false;
            // Back-to-back raids can exchange leaders. Draw without replacement from the
            // unassigned members now available. Equal weights are an estimate.
            foreach (var (job, acting) in b.ActingLeaders)
            {
                if (b.Leaders.GetValueOrDefault(job) != acting || !b.Free(acting)
                    || b.Roster.Values.Count(m => m.Job == job) != 1) continue;
                var recruits = b.Roster.Keys.Where(r => b.Free(r) && b.Roster[r].Job == Job.Unassigned).ToArray();
                if (recruits.Length == 0) break;
                int leader = recruits[rng.Next(recruits.Length)];
                b.Roster[leader] = b.Roster[leader] with { Job = job, Rank = 1 };
                b.Leaders[job] = leader;
            }
            b.ActingLeaders.Clear();
            return true;
        });
        return ForInstance(player);
    }

    // The three reserves have null BetrayalJobsKey. An old save may have one of them in prison as a reinforcement.
    sealed record Legacy(int Rank, int Turns = 0, bool KeepRank = false);

    internal static BetrayalBoard Read(string? saved, string? legacy)
    {
        if (saved != null && JsonSerializer.Deserialize<BetrayalBoard>(saved) is { } boardSave)
        {
            boardSave.EnsureSlotOrder();
            boardSave.ElectLeaders();
            return boardSave;
        }
        var old = legacy == null ? [] : JsonSerializer.Deserialize<Dictionary<int, Legacy>>(legacy) ?? [];
        var board = new BetrayalBoard();
        foreach (var m in Targets.OrderByDescending(m => m.Job != Job.Unassigned)
                     .ThenByDescending(m => old.GetValueOrDefault(m.Row)?.Turns > 0)
                     .ThenByDescending(m => m.OnInitialBoard).Take(Slots))
        {
            var entry = old.GetValueOrDefault(m.Row);
            int rank = Math.Clamp(entry?.Rank ?? m.Rank, 0, 3);
            board.Roster[m.Row] = new(rank, rank == 0 ? Job.Unassigned : m.Job, entry != null);
            if (rank > 0 && m.Job != Job.Unassigned && ClientTables.Table("BetrayalTargets")[m.Row].Int("__col5") != 0)
                board.Leaders[m.Job] = m.Row;
            // No division or intelligence was recorded for unassigned members in the original rank save.
            if (entry is { Turns: > 0 } && board.Prison.Count < PrisonSize)
                board.Prison.Add(new(m.Row, m.Job, m.Job == Job.Unassigned ? 0 : BaseIntel(rank), entry.Turns, entry.KeepRank));
        }
        board.EnsureSlotOrder();
        board.ElectLeaders();
        return board;
    }

    /// <summary>Keeps 14 persistent wire slots so reserve replacements never shift unrelated members or relationships.
    /// Legacy saves without <see cref="SlotOrder"/> migrate deterministically from sorted roster rows.</summary>
    public void EnsureSlotOrder()
    {
        var seen = new HashSet<int>();
        for (int i = SlotOrder.Count - 1; i >= 0; i--)
            if (!Roster.ContainsKey(SlotOrder[i]) || !seen.Add(SlotOrder[i]))
                SlotOrder.RemoveAt(i);
        foreach (int row in Roster.Keys.Order())
            if (seen.Add(row)) SlotOrder.Add(row);
    }

    public int[] OrderedSlots()
    {
        EnsureSlotOrder();
        return [.. SlotOrder];
    }

    const string LegacyKey = "Betrayal.ranks.v1";

    static string InstanceOwner(Player player) => MapRunOf(player)?.Owner
        ?? player.Instance.ContentState.GetValueOrDefault("Betrayal.owner") ?? CharacterName(player);

    static AccountStash? LeagueStash(string owner)
    {
        if (CharacterSaves.LookupCharacter(owner) is not { } character || CharacterSaves.AccountOf(owner) is not { } account) return null;
        // AccountStash.For binds the first catalog to the cached stash key: a Ruthless/HardMode league must be opened
        // with the HardMode catalog (same rule as Game.ItemsFor and BetrayalModule.PlanTerrain's stash read).
        bool hardMode = LeagueCatalog.Startup.ResolveSavedLeague(character.League)?.DataSet == "HardMode";
        if (hardMode) LoadHardModeData();
        return AccountStash.For(AccountStash.Key(account, character.League), hardMode ? HardModeItems : Items);
    }

    // First-access migration order for the account+league board:
    // 1. the shared league stash's SaveKey (canonical once any character has used the new storage);
    // 2. the accessing character's legacy per-character SaveKey;
    // 3. another character of the same account in the same league with a legacy SaveKey, newest last-played first,
    //    so a fresh character cannot shadow existing progress by creating a default shared board;
    // 4. the legacy per-character rank save ("Betrayal.ranks.v1"), same character order.
    static string? LegacyModule(string owner, string key)
    {
        if (CharacterSaves.ModuleData(owner, key) is { } own) return own;
        if (CharacterSaves.LookupCharacter(owner) is not { } character || CharacterSaves.AccountOf(owner) is not { } account) return null;
        foreach (var other in CharacterSaves.GetLeagueCharacters(account, character.League, includeDead: true)
            .OrderByDescending(c => c.LastPlayedUtc).ThenBy(c => c.CreatedUtc).ThenBy(c => c.Name, StringComparer.Ordinal))
        {
            if (string.Equals(other.Name, owner, StringComparison.OrdinalIgnoreCase)) continue;
            if (CharacterSaves.ModuleData(other.Name, key) is { } saved) return saved;
        }
        return null;
    }

    static BetrayalBoard Load(string owner)
    {
        if (LeagueStash(owner)?.ModuleData(SaveKey) is { } saved) return Read(saved, null);
        string? legacy = LegacyModule(owner, SaveKey);
        return Read(legacy, legacy == null ? LegacyModule(owner, LegacyKey) : null);
    }

    public static BetrayalBoard Load(Player owner) => Load(CharacterName(owner));

    // A guest can enter first or trigger a fight while its opener is in town. Use the same
    // character and atomic save transaction for the roster and its Atlas equipment upgrades.
    public static BetrayalBoard ForInstance(Player player) => Load(InstanceOwner(player));
    public static bool ChangeForInstance(Player player, Func<BetrayalBoard, bool> apply) => Change(InstanceOwner(player), apply);
    public static bool Change(Player owner, Func<BetrayalBoard, bool> apply) => Change(CharacterName(owner), apply);

    // Safehouses follow the division's highest completed encounter. Ruthless
    // averages the areas contributing progress instead (3.24). Count one area
    // once per division even when a prisoner, several choices and map completion
    // pay into the same bar. Older saves without history keep the WorldAreas level.
    public int AreaLevel(Job job, bool ruthless)
    {
        if (Areas.GetValueOrDefault(job) is not { Count: > 0 } p) return 0;
        return (int)Math.Clamp(ruthless ? p.Total / p.Count : p.Highest, 1, 84);
    }

    // Called inside Change so an aborted board save also releases its per-area claims.
    public static bool ClaimProgress(Player owner, string key)
    {
        var state = owner.Instance.ContentState;
        if (!state.TryAdd(key, "1")) return false;
        Saves.Db.OnRollback(() => state.TryRemove(key, out _));
        return true;
    }

    public static bool RecordProgress(Player owner, int level, Job completed, Func<BetrayalBoard, bool> apply) =>
        RecordProgress(CharacterName(owner), level, completed, job => ClaimProgress(owner, $"Betrayal.progress.{job}"), apply);

    // claim: once per division and area. A recovered choice has no area left to hold the claim.
    public static bool RecordProgress(string owner, int level, Job completed, Func<Job, bool> claim, Func<BetrayalBoard, bool> apply) =>
        Change(owner, b =>
        {
            var previous = new Dictionary<Job, int>(b.Intelligence);
            if (!apply(b)) return false;
            if (level <= 0) return true;
            level = Math.Min(level, 84);
            for (var job = Job.Fortification; job <= Job.Research; job++)
            {
                int before = previous.GetValueOrDefault(job);
                if (before >= 100 || (job != completed && b.Intelligence.GetValueOrDefault(job) <= before)
                    || !claim(job)) continue;
                var p = b.Areas.GetValueOrDefault(job) ?? new(0, 0, 0);
                b.Areas[job] = new(Math.Max(level, p.Highest), p.Total + level, p.Count + 1);
            }
            return true;
        });

    static bool Change(string owner, Func<BetrayalBoard, bool> apply)
    {
        if (LeagueStash(owner) is not { } stash) return false;
        bool shared = stash.ModuleData(SaveKey) is not null;
        string? legacyBoard = shared ? null : LegacyModule(owner, SaveKey);
        string? legacyRanks = !shared && legacyBoard == null ? LegacyModule(owner, LegacyKey) : null;
        return stash.ChangeModuleData(SaveKey, old =>
        {
            var board = Read(old ?? legacyBoard, old == null && legacyBoard == null ? legacyRanks : null);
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
            int successor = Roster.Where(p => p.Value.Job == job && Free(p.Key))
                .OrderByDescending(p => p.Value.Rank).Select(p => p.Key).FirstOrDefault();
            // Do not strand a full bar after the final member leaves or goes to prison.
            if (successor == 0 && Intelligence.GetValueOrDefault(job) >= 100)
            {
                successor = Roster.Keys.FirstOrDefault(r => Free(r) && Roster[r].Job == Job.Unassigned);
                if (successor != 0) Roster[successor] = Roster[successor] with { Rank = 1, Job = job };
                else if (!Roster.Values.Any(m => m.Job == job))
                {
                    // Atlas intelligence can fill a completely empty division. With no recruits left,
                    // transfer one subordinate from the largest free group, preserving rank and links.
                    // If this division has a prisoner instead, wait for their release.
                    var donors = Roster.Where(p => Free(p.Key)).GroupBy(p => p.Value.Job)
                        .Where(g => g.Count() > 1).OrderByDescending(g => g.Count()).FirstOrDefault();
                    successor = donors?.Where(p => p.Key != Leaders.GetValueOrDefault(p.Value.Job))
                        .OrderBy(p => p.Value.Rank).Select(p => p.Key).FirstOrDefault() ?? 0;
                    if (successor != 0) Roster[successor] = Roster[successor] with { Job = job };
                }
            }
            Leaders[job] = successor;
        }
    }

    public void AddIntel(Job job, int amount)
    {
        if (job == Job.Unassigned || amount <= 0) return;
        Intelligence[job] = (int)Math.Min(100, (long)Intelligence.GetValueOrDefault(job) + amount);
        if (Intelligence[job] == 100 && Leaders.GetValueOrDefault(job) == 0) ElectLeaders();
    }

    void Release(Prisoner prisoner)
    {
        Prison.Remove(prisoner);
        var target = Roster[prisoner.Row];
        int nextRank = prisoner.KeepRank ? target.Rank : Math.Max(0, target.Rank - 1);
        if (Quantities.HasOverrides)
            nextRank = (int)Math.Clamp(Quantities.Of("betrayal_rank_after_release", nextRank,
                BetrayalRankInputs, [target.Rank, prisoner.KeepRank ? 1 : 0]), 0, 3);
        if (nextRank != target.Rank)
            Roster[prisoner.Row] = target with { Rank = nextRank, Job = nextRank == 0 ? Job.Unassigned : target.Job };
    }

    // More than one map can be open. A prisoner's row can be released and interrogated
    // again while another instance is waiting. Count a turn only for the original term.
    public Dictionary<int, int> PrisonTerms() => Prison.ToDictionary(p => p.Row, p => p.Started);

    public bool Reveal(IEnumerable<int> rows)
    {
        bool changed = false;
        foreach (int row in rows)
            if (Roster.TryGetValue(row, out var target) && !target.Known)
            {
                Roster[row] = target with { Known = true };
                changed = true;
            }
        return changed;
    }

    public bool Advance(IReadOnlyDictionary<int, int> eligible, IEnumerable<int> defeated)
    {
        Reveal(defeated);
        foreach (var prisoner in Prison.ToArray())
        {
            if (!eligible.TryGetValue(prisoner.Row, out int started) || started != prisoner.Started) continue;
            AddIntel(prisoner.Job, prisoner.Intelligence);
            if (prisoner.Turns == 1) Release(prisoner);
            else Prison[Prison.IndexOf(prisoner)] = prisoner with { Turns = prisoner.Turns - 1 };
        }
        ElectLeaders();
        return true;
    }

    // The client calculates the two choice tooltips independently from the current board, including the leader bonus.
    static int BaseIntel(int rank) => rank == 0 ? 1 : rank * 2;

    public bool Apply(Offer offer, Choice choice, Func<uint, int> stat, Random rng)
    {
        int row = offer.Row, other = offer.Other;
        if (offer.Revision != Revision || !Free(row) || (other != 0 && !Free(other))
            || choice != offer.Action && choice is not (Choice.Release or Choice.Interrogate)) return false;
        if (choice == Choice.Release)
        {
            AddIntel(offer.Job, stat(Stat.MapBetrayalNonInterrogateOptionsGrantXIntelligence));
            return true;
        }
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
                    Roll(Stat.MapBetrayalInterrogatedTargetsPctChanceToNotLoseRankOnRelease), Revision + 1));
                break;
            case Choice.Execute:
                int ranks = Roll(Stat.MapBetrayalExecutedTargetsGainAnAdditionalRankChancePct) ? 2 : 1;
                Roster[row] = target with { Rank = Math.Min(3, target.Rank + ranks),
                    Job = target.Job == Job.Unassigned ? offer.Job : target.Job };
                AddIntel(offer.Job, stat(Stat.MapBetrayalExecutedTargetsGrantBonusIntelligence));
                break;
            case >= Choice.UniqueItem and <= Choice.Scarabs:
                break; // Delivered in the area after the choice is committed.
            case Choice.Promote:
                Roster[other] = Roster[other] with { Rank = 1, Job = target.Job };
                Equip(other, 1, rng);
                Relationships[Pair(row, other)] = Relationship.Trusted;
                break;
            case Choice.SwapJobs:
                Roster[row] = target with { Job = Roster[other].Job };
                Roster[other] = Roster[other] with { Job = target.Job };
                break;
            case Choice.RemoveOther or Choice.Leave:
                if (!Replace(choice == Choice.Leave ? row : other, rng)) return false;
                break;
            case Choice.FreePrisoners:
                // 0x1424b7550 action 13 shows the remaining payout for each division.
                foreach (var captive in Prison.ToArray())
                {
                    AddIntel(captive.Job, captive.Turns * captive.Intelligence);
                    Release(captive);
                }
                break;
            case Choice.DestroyEquipment or Choice.DestroyRivalEquipment:
                var division = choice == Choice.DestroyEquipment ? target.Job : Roster[other].Job;
                foreach (var (id, m) in Roster.ToArray())
                    if (m.Job == division) Roster[id] = m with { Equipment = [] };
                break;
            case Choice.EndDivisionRivalries:
                foreach (var (key, link) in Relationships.ToArray())
                    if (link == Relationship.Rivals && (Roster[key & 255].Job == target.Job
                        || Roster[key >> 8].Job == target.Job)) Relationships.Remove(key);
                break;
            case Choice.ChangeDivisionRanks:
                var rival = Roster[other].Job;
                foreach (var (id, m) in Roster.ToArray())
                {
                    if (m.Job == target.Job && m.Rank < 3)
                    {
                        Roster[id] = m with { Rank = m.Rank + 1 };
                        if (id != row) Equip(id, 1, rng);
                    }
                    if (m.Job == rival) Roster[id] = m.Rank <= 1 ? new(0, Job.Unassigned, m.Known) : m with { Rank = m.Rank - 1 };
                }
                break;
            case Choice.StealIntelligence:
                Relationships[Pair(row, other)] = Relationship.Rivals;
                // 0x1424b7430 uses the other member's rank, irrespective of leadership.
                var victim = Roster[other];
                AddIntel(victim.Job, Scale(victim.Rank switch { 3 => 10, 2 => 6, 1 => 4, _ => 2 }));
                break;
            case Choice.GainIntelligenceLarge:
                AddIntel(offer.Job, Scale(4 * (1 + target.Rank + (leader ? target.Rank : 0))));
                break;
            case Choice.GainIntelligence:
                AddIntel(offer.Job, Scale(2 * (1 + target.Rank + (leader ? target.Rank : 0))));
                break;
            case Choice.Befriend:
                Relationships[Pair(row, other)] = Link(row, other) + 1;
                AddIntel(Roster[other].Job, Scale(4));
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
        if (Roster.TryGetValue(row, out var promoted) && promoted.Rank > target.Rank)
            Equip(row, promoted.Rank - target.Rank, rng);
        if (choice != Choice.Interrogate)
            AddIntel(offer.Job, stat(Stat.MapBetrayalNonInterrogateOptionsGrantXIntelligence));
        ElectLeaders();
        return true;
    }
}
