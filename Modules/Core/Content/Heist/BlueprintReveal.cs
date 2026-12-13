using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

sealed record BlueprintReveal(HeistWing Wing, int Markers, int Reveals)
{
    static readonly string[] HeistRevealCostInputs = ["base_cost", "discount"];

    // 0x141eb3ad0 applies a rogue's per-job stat to their listed primary skill, including equipped bonuses.
    // 0x141eb1900 then combines it with the revealer's own discount. Whakano has no HeistNPCs row.
    public static int Discount(Player player, HeistTables.RevealerInfo revealer)
    {
        int discount = revealer.DiscountPct;
        var rogue = HeistTables.Rogues.FirstOrDefault(r => r.NpcRow == revealer.NpcRow);
        if (rogue is null) return discount;
        var npc = ClientTables.Table("HeistNPCs")[rogue.Row];
        var stats = ClientTables.Table("HeistNPCStats");
        int index = Array.FindIndex(npc.Ints("HeistNPCStatsKeys"), i =>
            stats[i].Int("StatsKey") + 1 == Stat.HeistNpcBlueprintRevealCostPlusPct);
        if (index < 0 || npc.IntOrNull("HeistJobsKey") is not int job
            || !HeistTables.TryFindRogueJobSlot(rogue.Row, (byte)job, out _, out byte level)) return discount;
        int skill = level + HeistProgress.EquippedJobLevelBonus(player, rogue.Row, (byte)job);
        return discount - (int)(npc.Reals("StatValues")[index] + skill * npc.Reals("StatValues2")[index]);
    }

    // 0x141eb1680 counts revealed rooms in visible wings and excludes the first visible wing itself.
    static float Weight(HeistBlueprintState bp)
    {
        float weight = 0;
        bool first = true;
        foreach (var wing in bp.Wings)
        {
            if (!wing.Revealed) continue;
            if (!first) weight += 10;
            first = false;
            foreach (var room in wing.Rooms)
                if (room.Revealed) weight += room.Row == HeistTables.EscapeRoomRow ? 1 : 2.5f;
        }
        return weight;
    }

    public static BlueprintReveal? Quote(HeistBlueprintState bp, byte wingIndex, byte target, int discount)
    {
        if (bp.Confirmed || wingIndex >= bp.Wings.Count || bp.AreaLevel == 0
            || ClientTables.Table("HeistBalancePerLevel").Row(bp.AreaLevel - 1) is not { } balance) return null;
        var wing = bp.Wings[wingIndex];
        bool all = target == InstanceHeist.RevealTargetEntireWing;
        bool wingOnly = target == InstanceHeist.RevealTargetWing;
        if (wingOnly && wing.Revealed) return null;
        if (!all && !wingOnly && (!wing.Revealed || target >= wing.Rooms.Count || wing.Rooms[target].Revealed))
            return null;

        var scaling = ClientTables.Table("HeistValueScaling");
        var levels = scaling[balance.Int("HeistValueScalingKey6")];
        var reveals = scaling[balance.Int("HeistValueScalingKey7")];
        float multiplier = (100 - Math.Clamp(discount, -100, 100)) / 100f;
        float weight = Weight(bp);
        long cost = 0;
        int count = 0;

        // 0x141eb1800. Even Reveal All (0x141eb1ed0) rolls and rounds each price separately, wing first.
        void Buy(uint index, string column, float added)
        {
            float amount = bp.AreaLevel * (float)balance.Real(column);
            float price = MathF.Pow(amount * (float)levels.Real("__col1"), (float)levels.Real("__col2"))
                * (1 + MathF.Pow(weight * (float)reveals.Real("__col1"), (float)reveals.Real("__col2")));
            var rng = new AnimationVariantSelector.NativeRandom([bp.Seed, wingIndex, index]);
            float roll = rng.Uniform(balance.Int("__col3"), balance.Int("__col4")) / 100f;
            float rolledPrice = roll * price;
            int itemCost = Math.Max(1, (int)(rolledPrice * multiplier + 0.5f));
            if (Quantities.HasOverrides)
                itemCost = (int)Math.Clamp(Quantities.OfDouble("heist_reveal_marker_cost", itemCost,
                    HeistRevealCostInputs, [rolledPrice, discount]), 1, int.MaxValue);
            cost += itemCost;
            count++;
            weight += added;
        }

        if (!wing.Revealed) Buy(InstanceHeist.RevealTargetWing, "__col13", 10);
        var rooms = wing.Rooms.ToArray();
        for (int i = 0; !wingOnly && i < rooms.Length; i++)
        {
            if ((!all && i != target) || rooms[i].Revealed) continue;
            bool escape = rooms[i].Row == HeistTables.EscapeRoomRow;
            Buy((uint)i, escape ? "__col15" : "__col14", escape ? 1 : 2.5f);
            rooms[i] = rooms[i] with { Revealed = true };
        }
        return count == 0 || cost > int.MaxValue ? null : new(wing with { Revealed = true, Rooms = rooms }, (int)cost, count);
    }
}
