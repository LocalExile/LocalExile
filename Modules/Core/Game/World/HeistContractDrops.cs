using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Regular contracts need a job and an objective before they can be sent or saved.
/// They deliberately stay out of generic item pools that create a bare base type.</summary>
public sealed class HeistContractDrops
{
    sealed record Contract(ItemCatalog.BaseType Type, int[] Jobs, IReadOnlyDictionary<int, int[]> Tiers, double Weight);

    readonly Contract[] contracts;
    readonly int level;
    readonly IReadOnlyDictionary<uint, int>? atlas;

    public int Count => contracts.Length;

    public HeistContractDrops(Player player, int level)
        : this(Game.ItemsFor(player), level, player.Instance?.KeptAreaStats ?? Game.AreaLeagueStats(player)) { }

    public HeistContractDrops(ItemCatalog catalog, int level, IReadOnlyDictionary<uint, int>? atlas)
        : this(catalog, level, atlas, belowFloor: false) { }

    /// <param name="belowFloor">Below the lowest contract's drop level (48), offer the contracts of that lowest level
    /// instead of none. The contract still takes <paramref name="level"/> as its own.</param>
    public HeistContractDrops(ItemCatalog catalog, int level, IReadOnlyDictionary<uint, int>? atlas, bool belowFloor)
    {
        this.level = Math.Clamp(level, 1, 100);
        this.atlas = atlas;
        if (atlas?.GetValueOrDefault(Stat.MapDisableHeistCoinContractBlueprintDrops) > 0) { contracts = []; return; }
        contracts = Eligible(catalog, this.level, this.level);
        if (contracts.Length == 0 && belowFloor && Floor(catalog) is int floor && floor > this.level)
            contracts = Eligible(catalog, this.level, floor);
    }

    /// <summary>The lowest drop level of a regular contract base (48: Bunker and Underbelly).</summary>
    static int? Floor(ItemCatalog catalog)
    {
        var areas = ClientTables.TableOrEmpty("HeistAreas");
        int? floor = null;
        foreach (var row in ClientTables.TableOrEmpty("HeistContracts"))
            if (areas.Row(row.Int("HeistAreasKey"))?.IntOrNull("Contract_BaseItemTypesKey") == row.Int("BaseItemTypesKey")
                && catalog.Row(row.Int("BaseItemTypesKey")) is { Class: "HeistContract" } type
                && (floor is null || type.DropLevel < floor)) floor = type.DropLevel;
        return floor;
    }

    /// <summary>The bases that drop at <paramref name="dropLevel"/>, with the jobs that have a tier at <paramref name="level"/>.</summary>
    static Contract[] Eligible(ItemCatalog catalog, int level, int dropLevel)
    {
        if (!ClientTables.Has("HeistObjectives") || !ClientTables.Has("HeistObjectiveValueDescriptions")) return [];
        var areas = ClientTables.TableOrEmpty("HeistAreas");
        var jobs = ClientTables.TableOrEmpty("HeistJobs");
        var tiers = HeistJobTiers.At(Math.Min(83, level));
        var weights = DropDataProvider.Default.Current.RewardPoolsOrEmpty.GetValueOrDefault("heist_contracts");
        List<Contract> result = [];
        foreach (var row in ClientTables.TableOrEmpty("HeistContracts"))
        {
            int item = row.Int("BaseItemTypesKey");
            if (areas.Row(row.Int("HeistAreasKey")) is not { } area
                || area.IntOrNull("Contract_BaseItemTypesKey") != item
                || catalog.Row(item) is not { Class: "HeistContract" } type
                || type.DropLevel > dropLevel || !Item.CanSerializeContract(type.Components)) continue;
            // The client sets the hard level floor. Older or partial snapshots
            // keep the published default for missing entries, including new areas.
            var entry = weights?.FirstOrDefault(r => r.EntryId == type.Id);
            if (entry is { Enabled: false } || entry?.MinLevel > dropLevel) continue;
            double weight = entry?.Weight ?? 20;
            if (weight <= 0 || !double.IsFinite(weight)) continue;
            var allowed = area.Ints("HeistJobsKeys").Where(j => j >= 0 && j < jobs.Count && j <= byte.MaxValue
                && tiers.ContainsKey(j)).ToArray();
            if (allowed.Length > 0) result.Add(new(type, allowed, tiers, weight));
        }
        return [.. result];
    }

    static readonly Lazy<int[]> Targets = new(() => [.. ClientTables.TableOrEmpty("HeistObjectives")
        .Where(o => o.Index <= byte.MaxValue && o.Real("ValueMulti") > 0 && !string.IsNullOrEmpty(o.TextOrNull("Client")))
        .Select(o => o.Index)]);

    /// <summary>A fresh unsigned regular contract for a bare base (<c>GameEvents.NewItemContent</c>, e.g. a dev command),
    /// at the base's drop level: a job of its area that has a tier at that level, one of the job's tiers there, and a
    /// target with a client and value. The client tables give no weights, so each is equally likely.</summary>
    public static IReadOnlyDictionary<string, string>? Fresh(ItemCatalog.BaseType type, Random random)
    {
        if (type.ContractArea is not int areaRow) return null;
        byte level = (byte)Math.Clamp(type.DropLevel, 1, 83);
        var tiers = HeistJobTiers.At(level);
        int[] jobs = [.. ClientTables.Table("HeistAreas")[areaRow].Ints("HeistJobsKeys")
            .Where(j => j is >= 0 and <= byte.MaxValue && tiers.ContainsKey(j))];
        int[] targets = Targets.Value;
        if (jobs.Length == 0 || targets.Length == 0) return null;
        int job = jobs[random.Next(jobs.Length)];
        int tier = tiers[job][random.Next(tiers[job].Length)];
        uint seed = (uint)random.NextInt64(1, 1L << 32);
        var bytes = new BlobWriter().U32(seed).U8(level).U8((byte)targets[random.Next(targets.Length)])
            .U8(1).U8(0).U8((byte)job).U8((byte)tier);
        return new Dictionary<string, string> { [Item.HeistContractContentKey] = Convert.ToHexString(bytes.ToArray()) };
    }

    Contract Pick(Random rng)
    {
        // Retain the seeded cache sequence for equal weights.
        if (contracts.All(c => c.Weight == contracts[0].Weight)) return contracts[rng.Next(contracts.Length)];
        double roll = rng.NextDouble() * contracts.Sum(c => c.Weight);
        foreach (var choice in contracts)
            if ((roll -= choice.Weight) < 0) return choice;
        return contracts[^1];
    }

    public ItemDrops.Drop? Roll(Random rng)
    {
        if (contracts.Length == 0) return null;
        var contract = Pick(rng);
        // The client gives the eligible rows and value cutoffs, but no server drop weights.
        // Use equal weight per row before applying Atlas multipliers.
        int Draw(IEnumerable<int> rows, Func<int, uint> stat)
        {
            var weighted = rows.Select(row => (Row: row,
                Weight: Math.Max(0L, 100L + (atlas?.GetValueOrDefault(stat(row)) ?? 0)))).ToArray();
            long total = weighted.Sum(r => r.Weight);
            if (total == 0) return -1;
            long roll = rng.NextInt64(total);
            foreach (var r in weighted)
                if ((roll -= r.Weight) < 0) return r.Row;
            return -1;
        }

        var jobs = ClientTables.Table("HeistJobs");
        int job = Draw(contract.Jobs, j => jobs[j].Text("Id") switch
        {
            "Lockpicking" or "BruteForce" or "Perception" => Stat.MapHeistContractLockpickingBruteforcePerceptionJobChancePlusPctFinalFromAtlasPassive,
            "Demolition" or "CounterThaumaturge" or "TrapDisarmament" => Stat.MapHeistContractDemolitionCounterthaumaturgyTrapdisarmJobChancePlusPctFinalFromAtlasPassive,
            "Agility" or "Deception" or "Engineering" => Stat.MapHeistContractAgilityDeceptionEngineeringJobChancePlusPctFinalFromAtlasPassive,
            _ => 0,
        });
        byte areaLevel = (byte)Math.Clamp(level, 1, 83);
        if (job < 0) return null;
        int required = Draw(contract.Tiers[job], n => n switch
        {
            3 => Stat.MapHeistContractLevel3JobChancePlusPctFinalFromAtlasPassive,
            4 => Stat.MapHeistContractLevel4JobChancePlusPctFinalFromAtlasPassive,
            5 => Stat.MapHeistContractLevel5JobChancePlusPctFinalFromAtlasPassive,
            _ => 0,
        });
        var tiers = ClientTables.Table("HeistObjectiveValueDescriptions").OrderBy(r => r.Real("ValueMultiLessThan")).ToArray();
        var objectives = ClientTables.Table("HeistObjectives");
        // Ordinary contracts use named clients with nonzero value. Quest objectives have zero value.
        int target = Draw(objectives.Where(o => o.Index <= byte.MaxValue && o.Real("ValueMulti") > 0
            && !string.IsNullOrEmpty(o.TextOrNull("Client"))).Select(o => o.Index),
            i => tiers.First(t => objectives[i].Real("ValueMulti") < t.Real("ValueMultiLessThan")).Int("Tier") switch
            {
                2 => Stat.MapHeistContractHighValueTargetChancePlusPctFinalFromAtlasPassive,
                3 => Stat.MapHeistContractPreciousTargetChancePlusPctFinalFromAtlasPassive,
                _ => 0,
            });
        if (required < 0 || target < 0) return null;

        // The unsigned item carries one job and no assigned rogue.
        uint seed = (uint)rng.NextInt64(1, 1L << 32);
        var bytes = new BlobWriter().U32(seed).U8(areaLevel).U8((byte)target).U8(1).U8(0).U8((byte)job).U8((byte)required);
        var item = ItemCatalog.CreateWithoutContract(contract.Type, random: rng) with
        {
            ItemLevel = (byte)level,
            ContentData = new Dictionary<string, string> { [Item.HeistContractContentKey] = Convert.ToHexString(bytes.ToArray()) },
        };
        return new(item, contract.Type);
    }
}
