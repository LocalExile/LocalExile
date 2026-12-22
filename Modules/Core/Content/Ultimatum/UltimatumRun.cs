namespace GameServer.Modules.Ultimatum;

/// <summary>The instance owns one trial. A preview/vote is not acceptance, and only completed rounds can be paid out.</summary>
public sealed class UltimatumRun
{
    public enum Stage { Waiting, Choosing, Building, Fighting, Complete, Failed, Claimed }
    public sealed record Snapshot(int Version, int Seed, Stage Stage, int Completed, int Limit, bool Boss,
        ushort[] Active, ushort[] Offered, uint[] Living, CharacterSaves.SavedItem[] Rewards,
        UltimatumObjective.Snapshot? Objective = null)
    {
        // Extra final-loot state is init-only so the original positional constructor and Deconstruct keep their
        // binary signatures for already compiled callers and old saves remain readable.
        public uint PendingFinalLoot { get; init; }
        public string? PendingFinalLootKiller { get; init; }
        public bool PendingFinalLootAwaitingKill { get; init; }
        public uint[]? LateFinalLoot { get; init; }
        public uint[]? CapturedDrops { get; init; }
        public uint[]? SettledFinalLoot { get; init; }
        public string? PendingFinalLootProducer { get; init; }
        public const int MaxCapturedDrops = 4096;
    }

    public int Seed { get; }
    public Stage Current { get; private set; }
    public int Completed { get; private set; }
    public int Limit { get; }
    public bool HasBoss { get; }
    public bool BossRound => HasBoss && Completed + 1 == Limit;
    public UltimatumObjective? Objective { get; private set; }
    public bool Ready => Current == Stage.Fighting && (Objective?.Ready ?? living.Count == 0);
    readonly List<ushort> active = [];
    readonly List<ushort> offered = [];
    readonly HashSet<uint> living = [];
    readonly List<CharacterSaves.SavedItem> rewards = [];
    public IReadOnlyList<ushort> Active => active;
    public IReadOnlyList<ushort> Offered => offered;
    public IReadOnlySet<uint> Living => living;
    public IReadOnlyList<CharacterSaves.SavedItem> Rewards => rewards;

    public UltimatumRun(int seed, int limit = 10, bool boss = false)
    {
        Seed = seed; Limit = Math.Clamp(limit, 1, 13); HasBoss = boss;
    }

    public bool Open(byte encounter = 0, UltimatumTables.OfferRules rules = default)
    {
        if (Current != Stage.Waiting) return false;
        Current = Stage.Choosing;
        OfferRound(encounter, rules);
        return true;
    }

    void OfferRound(byte encounter, UltimatumTables.OfferRules rules) => offered.AddRange(UltimatumTables.Offers(active, Seed, Completed,
        BossRound ? UltimatumTables.BossEncounter : encounter, rules));

    public ushort? Accept(byte index, bool confirmed)
    {
        if (!confirmed || Current != Stage.Choosing || index >= offered.Count) return null;
        ushort chosen = offered[index];
        if (UltimatumTables.Find(chosen)?.Previous is int previous)
            active.RemoveAll(h => UltimatumTables.Find(h)?.Row == previous);
        active.Add(chosen); offered.Clear(); Objective = null; Current = Stage.Building;
        return chosen;
    }

    internal void BeginInscription(IReadOnlyList<ushort> modifiers)
    {
        if (Current != Stage.Waiting || Limit != 1 || HasBoss) throw new InvalidOperationException("Not a fixed trial");
        active.AddRange(modifiers);
        Current = Stage.Building;
    }

    public void Spawned(IEnumerable<uint> ids, UltimatumObjective? objective = null)
    {
        if (Current != Stage.Building || living.Count != 0) throw new InvalidOperationException("No new wave is pending");
        living.UnionWith(ids);
        if (living.Count == 0) throw new InvalidOperationException("A trial wave needs actual spawned monsters");
        Objective = objective; Current = Stage.Fighting;
    }

    public void Replenished(IEnumerable<uint> ids)
    {
        if (Current != Stage.Fighting || Objective?.Replenishes != true || Ready)
            throw new InvalidOperationException("This objective cannot replenish monsters");
        living.UnionWith(ids);
    }

    public bool Killed(uint id)
    {
        if (Current != Stage.Fighting || !living.Remove(id)) return false;
        Objective?.Kill();
        return Ready;
    }

    public void AddEnemies(IEnumerable<uint> ids)
    {
        if (Current != Stage.Fighting || Ready) return;
        living.UnionWith(ids);
    }

    public void CancelBuild()
    {
        if (Current != Stage.Building) return;
        Fail();
    }

    public bool Finish(CharacterSaves.SavedItem reward, byte encounter = 0, UltimatumTables.OfferRules rules = default)
    {
        if (!Ready) return false;
        living.Clear();
        rewards.Add(reward); Completed++;
        Current = Completed == Limit ? Stage.Complete : Stage.Choosing;
        if (Current == Stage.Choosing) OfferRound(encounter, rules);
        return true;
    }

    public IReadOnlyList<CharacterSaves.SavedItem>? Claim()
    {
        if (Current is not (Stage.Choosing or Stage.Complete)) return null;
        Current = Stage.Claimed; offered.Clear();
        var result = rewards.ToArray(); rewards.Clear();
        return result;
    }

    // The child instance now owns the pending wave. Close the parent without a local payout.
    internal void FinishTransfer()
    {
        if (Current != Stage.Building || !BossRound) throw new InvalidOperationException("No Trialmaster round to transfer");
        Current = Stage.Claimed;
        rewards.Clear();
    }

    public void Fail()
    {
        if (Current is Stage.Complete or Stage.Claimed or Stage.Failed) return;
        Current = Stage.Failed; rewards.Clear(); offered.Clear(); living.Clear();
    }

    public Snapshot Save() => new(1, Seed, Current, Completed, Limit, HasBoss,
        [.. active], [.. offered], [.. living], [.. rewards], Objective?.State);

    public Snapshot Save(uint pendingFinalLoot, string? pendingFinalLootKiller,
        bool pendingFinalLootAwaitingKill, uint[]? lateFinalLoot, uint[]? capturedDrops,
        uint[]? settledFinalLoot, string? pendingFinalLootProducer) => Save() with
    {
        PendingFinalLoot = pendingFinalLoot,
        PendingFinalLootKiller = pendingFinalLootKiller,
        PendingFinalLootAwaitingKill = pendingFinalLootAwaitingKill,
        LateFinalLoot = lateFinalLoot is { Length: > 0 } ? [.. lateFinalLoot.Take(64)] : null,
        CapturedDrops = capturedDrops is { Length: > Snapshot.MaxCapturedDrops }
            ? [.. capturedDrops.Take(Snapshot.MaxCapturedDrops)] : capturedDrops is { Length: > 0 } ? [.. capturedDrops] : null,
        SettledFinalLoot = settledFinalLoot is { Length: > 0 } ? [.. settledFinalLoot.Take(64)] : null,
        PendingFinalLootProducer = pendingFinalLootProducer,
    };

    public static UltimatumRun? Restore(Snapshot snapshot)
    {
        if (snapshot.Version != 1 || !Enum.IsDefined(snapshot.Stage) || snapshot.Limit is < 1 or > 13
            || snapshot.Completed < 0 || snapshot.Completed > snapshot.Limit
            || snapshot.Active is null || snapshot.Offered is null || snapshot.Living is null || snapshot.Rewards is null
            || snapshot.Active.Length > 13 || snapshot.Offered.Length > 3
            || snapshot.Rewards.Length != snapshot.Completed && snapshot.Stage is not (Stage.Failed or Stage.Claimed)
            || snapshot.Stage is Stage.Complete && snapshot.Completed != snapshot.Limit
            || snapshot.Stage is Stage.Fighting && snapshot.Living.Length == 0 && snapshot.Objective is null
            || snapshot.Objective is { } objective && UltimatumObjective.Restore(objective) is null
            || snapshot.Active.Distinct().Count() != snapshot.Active.Length
            || snapshot.Offered.Distinct().Count() != snapshot.Offered.Length
            || snapshot.Living.Any(id => id == 0) || snapshot.Living.Distinct().Count() != snapshot.Living.Length
            || snapshot.PendingFinalLoot != 0 && snapshot.Stage != Stage.Fighting
            || snapshot.LateFinalLoot is { } late && (late.Length > 64 || late.Any(id => id == 0)
                || late.Distinct().Count() != late.Length)
            || snapshot.CapturedDrops is { } captured && (captured.Length > Snapshot.MaxCapturedDrops || captured.Any(id => id == 0)
                || captured.Distinct().Count() != captured.Length)
            || snapshot.SettledFinalLoot is { } settled && (settled.Length > 64 || settled.Any(id => id == 0)
                || settled.Distinct().Count() != settled.Length)
            || snapshot.Active.Concat(snapshot.Offered).Any(h => UltimatumTables.Find(h) is null)) return null;
        var run = new UltimatumRun(snapshot.Seed, snapshot.Limit, snapshot.Boss)
            { Current = snapshot.Stage, Completed = snapshot.Completed,
                Objective = snapshot.Objective is { } progress ? UltimatumObjective.Restore(progress) : null };
        run.active.AddRange(snapshot.Active); run.offered.AddRange(snapshot.Offered);
        run.living.UnionWith(snapshot.Living); run.rewards.AddRange(snapshot.Rewards);
        return run;
    }
}
