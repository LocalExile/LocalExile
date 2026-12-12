using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.HeistCache;

static class HeistContracts
{
    internal sealed record Contract(ItemCatalog.BaseType Type, int[] Jobs, IReadOnlyDictionary<int, int[]> Tiers);

    public static Contract[] Eligible(ItemCatalog catalog, int level)
    {
        if (!ClientTables.Has("HeistObjectives") || !ClientTables.Has("HeistObjectiveValueDescriptions")) return [];
        var areas = ClientTables.TableOrEmpty("HeistAreas");
        var jobs = ClientTables.TableOrEmpty("HeistJobs");
        var tiers = HeistJobTiers.At(Math.Min(83, level));
        List<Contract> result = [];
        foreach (var row in ClientTables.TableOrEmpty("HeistContracts"))
        {
            int item = row.Int("BaseItemTypesKey");
            if (areas.Row(row.Int("HeistAreasKey")) is not { } area
                || area.IntOrNull("Contract_BaseItemTypesKey") != item
                || catalog.Row(item) is not { Class: "HeistContract" } type
                || type.DropLevel > level || !Item.CanSerializeContract(type.Components)) continue;
            var allowed = area.Ints("HeistJobsKeys").Where(j => j >= 0 && j < jobs.Count && j <= byte.MaxValue
                && tiers.ContainsKey(j)).ToArray();
            if (allowed.Length > 0) result.Add(new(type, allowed, tiers));
        }
        return [.. result];
    }

    public static Item? Roll(Contract contract, int level, IReadOnlyDictionary<uint, int>? atlas, Random rng)
    {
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
        return ItemCatalog.Create(contract.Type, random: rng) with
        {
            ItemLevel = (byte)level,
            ContentData = new Dictionary<string, string> { [Item.HeistContractContentKey] = Convert.ToHexString(bytes.ToArray()) },
        };
    }
}
