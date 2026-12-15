using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

static class HeistBlueprintPlan
{
    public static HeistContractPlan? Build(Item item, int baseRow)
    {
        if (item.HeistBlueprint is not { Confirmed: true } bp || Biome(bp, baseRow) is not { } biome) return null;
        var signed = new HeistLayout(bp.Seed, HeistLayout.Blueprint, byte.MaxValue, bp.Wings);
        return HeistLayout.Read(signed.State()) is null ? null : HeistContractPlan.Create(biome, bp.AreaLevel, signed);
    }

    // An unconfirmed blueprint can still have vacant jobs when moved into the table.
    internal static ClientRow? Biome(HeistBlueprintState bp, int baseRow)
    {
        if (bp.Format != 1 || bp.Seed == 0 || bp.AreaLevel is 0 or > 83
            || bp.Wings.Count is < 1 or > 4 || !bp.Wings[0].Revealed) return null;
        foreach (var biome in ClientTables.Table("HeistAreas").By("Blueprint_BaseItemTypesKey")[baseRow])
        {
            var jobs = biome.Ints("HeistJobsKeys");
            foreach (var wing in bp.Wings)
            {
                bool assigned = bp.Confirmed && wing.Revealed;
                if (wing.Jobs.Count is < 1 or > 3 || wing.Rooms.Count > byte.MaxValue
                    || wing.Crew.Count != wing.Jobs.Count && (assigned || wing.Crew.Count != 0)
                    || wing.Crew.Any(c => c >= InstanceHeist.RogueCount && (assigned || c != InstanceHeist.EmptyRogueSlot))
                    || wing.Jobs.Any(j => !jobs.Contains(j.Row) || j.Level is < 1 or > 5)
                    || wing.Jobs.DistinctBy(j => j.Row).Count() != wing.Jobs.Count
                    || wing.Rooms.Any(r => r.Row >= ClientTables.Table("HeistChestRewardTypes").Count)) return null;
            }
            return biome;
        }
        return null;
    }
}
