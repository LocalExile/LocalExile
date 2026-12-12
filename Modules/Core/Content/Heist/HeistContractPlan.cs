using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

/// <summary>A signed, single-wing contract. The terrain plugin rolls the contract's reward rooms itself
/// (0x141f3da40). Supplying the blueprint's list of extra rooms here would place them twice.</summary>
sealed record HeistContractPlan(string Area, byte AreaLevel, uint Seed, int ContractRow, byte Objective, HeistWing Wing,
    HeistWingRoute Route)
{
    public int Intro => Route.Intro;
    public int Entrance => Route.Rooms[0].Row;
    public bool Flipped => Route.Flipped;
    public int Goal => Route.Rooms.Last(r => r.Reward < 0).Row;

    // Regular contracts carry a single revealed wing, one assignment and no explicit reward rooms.
    public byte[] State() => new BlobWriter().U32(Seed).U8(1).U8((byte)ContractRow).U8(Objective)
        .U8(1).U8(3).U8(Wing.Jobs[0].Row).U8(Wing.Jobs[0].Level).U8(1).U8(Wing.Crew[0])
        .U8(0).U8(1).U8(Wing.Crew[0]).U8(0).U8(0).ToArray();

    public static HeistContractPlan? Restore(string area, byte level, byte[] state)
    {
        if (!LevelGenerator.ProvidesLayout(HeistTables.HeistPluginId, state)) return null;
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(state);
        int biome = ClientTables.Table("HeistContracts")[state[5]].Int("HeistAreasKey");
        var route = HeistWingRoute.Build(biome, level, seed, state[9], includeBranches: true, quest: QuestRow(state[5]));
        return route is null ? null : new(area, level, seed, state[5], state[6],
            new(true, [new(state[9], state[10])], [state[12]], []), route);
    }

    // 0x141eb32c0 uses the rogue's inventory row as the second TinyMT key.
    // Round each participant's bill separately before the contract-wide multiplier.
    public int Cost(IReadOnlyDictionary<uint, int> stats)
    {
        var npc = ClientTables.Table("HeistNPCs")[Wing.Crew[0]];
        var balance = ClientTables.Table("HeistBalancePerLevel").First(r => r.Int("Level") == AreaLevel);
        var scale = ClientTables.Table("HeistValueScaling");
        float Pow(int index, float factor)
        {
            var row = scale[balance.Int("HeistValueScalingKey" + index)];
            return MathF.Pow(factor * (float)row.Real("__col1"), (float)row.Real("__col2"));
        }
        int S(uint stat) => stats.GetValueOrDefault(stat);
        static int Adjust(float amount, int pct) => (int)Math.Max(0, amount * (100 + pct) / 100);
        int travel = S(Stat.HeistContractNoTravelCost) != 0 ? 0 :
            Adjust(Pow(1, AreaLevel * (float)balance.Real("__col5")), S(Stat.HeistContractTravelCostPlusPct));
        int gang = S(Stat.HeistContractGangTakesNoCut) != 0 ? 0 :
            Adjust(Pow(1, AreaLevel * (float)balance.Real("__col6")), S(Stat.HeistContractGangCostPlusPct));
        var job = Wing.Jobs[0];
        var random = new AnimationVariantSelector.NativeRandom([Seed, (uint)(npc.IntOrNull("Inventory") ?? 0)]);
        float roll = random.Uniform(balance.Int("__col3"), balance.Int("__col4")) / 100f;
        // The native planner quotes the rogue’s listed skill for the job even on a tier-one contract.
        if (!HeistTables.TryFindRogueJobSlot(Wing.Crew[0], job.Row, out _, out byte skill))
            throw new InvalidOperationException("Rogue missing the assigned job");
        float rate = 1 + (skill - 1) * Pow(3, 1) * (float)npc.Real("__col6");
        int fee = Adjust(rate * (AreaLevel * Pow(2, 1) * (float)balance.Real("__col1")) * roll,
            S(Stat.HeistContractNpcCostPlusPct) + S(Stat.HeistContractNpcLockpickingCostPlusPct + job.Row));
        return Adjust(travel + gang + fee, S(Stat.HeistContractTotalCostPlusPctFinal));
    }

    /// <summary>The HeistQuestContracts row of a quest contract's HeistContracts row (a rogue's quest contract), or null.</summary>
    static ClientRow? QuestRow(int contractRow) =>
        ClientTables.TableOrEmpty("HeistQuestContracts").Where(q => q.IntOrNull("HeistContractsKey") == contractRow)
            .Select(q => (ClientRow?)q).FirstOrDefault();

    /// <summary>The league quest flag (HeistQuestContracts <c>__col4</c>) that marks a quest contract done when its heist is
    /// completed, or null. It hides the contract from its rogue's dialogue and unlocks the next one (whose <c>__col5</c> it
    /// is). A row with a HaveObjective flag is done when its target is handed in, and that rogue's NPCTalk row sets it.</summary>
    public static int? CompletionFlag(int contractRow) =>
        QuestRow(contractRow) is { } quest && quest.IsNull("HaveObjective") && quest.IntOrNull("__col4") is int flag and > 0
            ? flag : null;

    // A quest contract (HeistQuestContracts) carries its row's target and job, and at most the one rogue it names.
    static (byte[] Data, ClientRow Area, int Contract)? ReadQuest(byte[] data, int baseRow)
    {
        if (data[6] != 1 || data[7] > 1) return null;
        var areas = ClientTables.Table("HeistAreas");
        foreach (var row in ClientTables.Table("HeistContracts").By("BaseItemTypesKey")[baseRow])
            if (QuestRow(row.Index) is { } quest && areas.Row(row.Int("HeistAreasKey")) is { } area
                && quest.IntOrNull("HeistObjectivesKey") == data[5] && quest.IntOrNull("HeistJobsKey") == data[8]
                // Trial Run (the tutorial row) names no quest room and draws its goal like a regular contract.
                && (quest.IntOrNull("HeistRoomsKey1") is not int room || room < 0
                    || ClientTables.Table("HeistRooms")[room].Int("HeistAreasKey") == area.Index)
                && (data[7] == 0 || quest.Ints("HeistNPCsKey").Contains(data[10])))
                return (data, area, row.Index);
        return null;
    }

    // Cache contracts and quest contracts are supported. An already signed component can still
    // survive a save round trip without being advertised to Adiyah for another signature.
    static (byte[] Data, ClientRow Area, int Contract)? ReadUnsigned(Item item, int baseRow)
    {
        if (item.ContractBytes() is not { } data) return null;
        if (ReadQuest(data, baseRow) is { } quest) return quest;
        if (data[6] != 1 || data[7] != 0) return null;
        var objective = ClientTables.Table("HeistObjectives")[data[5]];
        if (objective.Real("ValueMulti") <= 0 || string.IsNullOrEmpty(objective.TextOrNull("Client"))) return null;
        int job = data[8], tier = data[9];
        if (!HeistJobTiers.At(data[4]).TryGetValue(job, out var tiers) || !tiers.Contains(tier)) return null;
        var areas = ClientTables.Table("HeistAreas");
        foreach (var row in ClientTables.Table("HeistContracts").By("BaseItemTypesKey")[baseRow])
            if (areas.Row(row.Int("HeistAreasKey")) is { } area
                && area.IntOrNull("Contract_BaseItemTypesKey") == baseRow && area.Ints("HeistJobsKeys").Contains(job))
                return (data, area, row.Index);
        return null;
    }

    public static bool CanSign(Item item, int baseRow) => ReadUnsigned(item, baseRow) is not null;

    /// <summary>The HeistNPCs row a quest contract must be signed with, or null when any qualified rogue may go.</summary>
    public static int? RequiredRogue(Item item, int baseRow) =>
        ReadUnsigned(item, baseRow) is { Data: var data } && data[7] == 1 ? data[10] : null;

    /// <summary>A rogue's final quest contract, which ends in a boss area (HeistQuestContracts WorldAreasKey).</summary>
    public static bool LeadsToBossArea(Item item, int baseRow) =>
        ReadUnsigned(item, baseRow) is { Contract: var row } && QuestRow(row)?.IntOrNull("WorldAreasKey") is not null;

    public static HeistContractPlan? Build(Item item, int baseRow, byte[] crew)
    {
        if (crew is not [var rogue] || ReadUnsigned(item, baseRow) is not { } contract) return null;
        var (data, area, contractRow) = contract;
        // A contract that names its rogue is signed with that rogue only. Only quest contracts name Adiyah or Kurai.
        if (data[7] == 1 ? rogue != data[10] : !HeistTables.IsHiredRogue(rogue)) return null;
        byte level = data[4];
        // 0x1424c2610 walks the area's *ordered* list. Some ids end in an underscore.
        string? destination = null;
        var world = ClientTables.Table("WorldAreas");
        foreach (int key in area.Ints("WorldAreasKeys"))
        {
            if (world.Row(key) is not { } candidate || candidate.Int("AreaLevel") > level) break;
            destination = candidate.TextOrNull("Id");
        }
        if (destination is null) return null;
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var wing = new HeistWing(true, [new(data[8], data[9])], crew, []);
        if (HeistWingRoute.Build(area.Index, level, seed, data[8], includeBranches: true, quest: QuestRow(contractRow)) is not { } route)
            return null;
        return new(destination, level, seed, contractRow, data[5], wing, route);
    }
}
