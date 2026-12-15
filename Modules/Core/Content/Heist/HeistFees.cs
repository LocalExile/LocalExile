using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

// The planner (0x141eb32c0) bills travel once per distinct rogue, hiring once
// per assigned job and the Ring's cut once across the whole operation.
readonly record struct HeistFees(int Travel, int Hiring, int Ring, int Total)
{
    public static HeistFees Quote(Player player, HeistContractPlan plan, IReadOnlyDictionary<uint, int> stats)
    {
        var equipment = new Dictionary<byte, Dictionary<uint, int>>();
        int Equipped(byte rogue, uint stat)
        {
            if (rogue >= InstanceHeist.RogueCount) return 0;
            if (!equipment.TryGetValue(rogue, out var values))
            {
                var gear = ItemsOf(player).Items((byte)(HeistTables.FirstNpcEquipmentRow + rogue));
                equipment[rogue] = values = ItemModStats.Sum(gear.Select(i => i.Item), ItemsFor(player).Mods);
            }
            return values.GetValueOrDefault(stat);
        }
        return Calculate(plan.Seed, plan.AreaLevel, plan.Blueprint, plan.Wings.Select(w => w.Wing), stats, Equipped);
    }

    internal static HeistFees Calculate(uint seed, byte level, bool blueprint, IEnumerable<HeistWing> wings,
        IReadOnlyDictionary<uint, int> stats, Func<byte, uint, int> equipped)
    {
        var balance = ClientTables.Table("HeistBalancePerLevel")[level - 1];
        var scale = ClientTables.Table("HeistValueScaling");
        float Pow(int index, float factor)
        {
            var row = scale[balance.Int("HeistValueScalingKey" + index)];
            return MathF.Pow(factor * (float)row.Real("__col1"), (float)row.Real("__col2"));
        }
        int StatOf(uint id) => stats.GetValueOrDefault(id);
        static int Charge(float amount, int pct) => (int)MathF.Max(0, amount * ((100 + pct) / 100f));

        float each = Pow(1, level * (float)balance.Real("__col5"));
        int share = (int)Pow(1, level * (float)balance.Real("__col6"));
        float baseFee = level * Pow(blueprint ? 4 : 2, 1) * (float)balance.Real(blueprint ? "__col2" : "__col1");
        float perRank = Pow(blueprint ? 5 : 3, 1);
        var hired = new HashSet<byte>();
        int hiring = 0, travel = 0, cut = StatOf(Stat.HeistContractGangCostPlusPct);
        foreach (var wing in wings)
        {
            if (!wing.Revealed) continue;
            for (int i = 0; i < wing.Crew.Count; i++)
            {
                byte rogue = wing.Crew[i];
                var job = wing.Jobs[i];
                // Kurai has no equipment inventory or hiring fee, but still
                // travels. Adiyah's own contracts waive travel via the stat below.
                if (hired.Add(rogue)) travel += Charge(each, equipped(rogue, Stat.HeistContractTravelCostPlusPct));
                var npc = ClientTables.Table("HeistNPCs")[rogue];
                if (npc.IntOrNull("Inventory") is not { } inventory) continue;
                if (!HeistTables.TryFindRogueJobSlot(rogue, job.Row, out _, out byte skill))
                    throw new InvalidOperationException("Rogue missing the assigned job");
                var random = new AnimationVariantSelector.NativeRandom([seed, (uint)inventory]);
                float roll = random.Uniform(balance.Int("__col3"), balance.Int("__col4")) / 100f;
                float rate = 1 + (skill - 1) * perRank * (float)npc.Real("__col6");
                int modifier = StatOf(Stat.HeistContractNpcCostPlusPct) + equipped(rogue, Stat.HeistContractNpcCostPlusPct)
                    + equipped(rogue, Stat.HeistContractNpcLockpickingCostPlusPct + job.Row);
                hiring += Charge(rate * baseFee * roll, modifier);
                cut += equipped(rogue, Stat.HeistContractGangCostPlusPct);
            }
        }
        float group = hired.Count < 2 ? 1 : (float)balance.Real("__col19");
        travel = StatOf(Stat.HeistContractNoTravelCost) != 0 ? 0 : Charge(travel * group, StatOf(Stat.HeistContractTravelCostPlusPct));
        int ring = StatOf(Stat.HeistContractGangTakesNoCut) != 0 ? 0 : Charge(share, cut);
        return new(travel, hiring, ring, Charge(travel + hiring + ring, StatOf(Stat.HeistContractTotalCostPlusPctFinal)));
    }
}
