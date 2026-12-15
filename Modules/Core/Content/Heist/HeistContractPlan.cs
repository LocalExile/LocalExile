using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

/// <summary>A signed wing. The terrain plugin rolls a regular contract's reward rooms itself
/// (0x141f3da40). Supplying the blueprint's list of extra rooms here would place them twice.</summary>
sealed record HeistContractPlan(string Area, byte AreaLevel, uint Seed, int ContractRow, byte Objective, HeistWing Wing,
    HeistWingRoute Route)
{
    public int Intro => Route.Intro;
    public int Entrance => Route.Rooms[0].Row;
    public bool Flipped => Route.Flipped;
    public int Goal => Route.Rooms.Last(r => r.Reward < 0).Row;

    public int Biome { get; private init; }
    public bool Blueprint => ContractRow == HeistLayout.Blueprint;
    public ClientRow? Quest => Blueprint ? null : ClientTables.Table("HeistQuestContracts")
        .By("HeistContractsKey")[ContractRow].Cast<ClientRow?>().FirstOrDefault();
    public int WingIndex { get; private init; }
    public int Record { get; private init; }
    public int BossRecord { get; private init; }
    public int BossPad => BossRecord == 0 ? 0 : AreaExits.LinkNumbers;
    public int EntryPad { get; private init; }
    public int ReturnPad { get; private init; }
    public int EscapePad { get; private init; }
    public IReadOnlyList<HeistContractPlan> Wings { get; private init; } = [];
    public required HeistLayout Layout { get; init; }

    // The compact groups index generated records, including the entrance and any bypasses.
    // A rogue hired in several wings contributes once to each of those wings.
    public IReadOnlyDictionary<uint, int>[]? WingStats()
    {
        if (Wings.Count == 0 || Layout.Rogues is not { } rogues || !rogues.Any(r => r.Stats.Count > 0)) return null;
        var groups = Enumerable.Range(0, Wings.Max(w => w.Record) + 1).Select(_ => new Dictionary<uint, int>()).ToArray();
        foreach (var wing in Wings)
        {
            var group = groups[wing.Record];
            foreach (var rogue in rogues)
                if (wing.Wing.Crew.Contains(rogue.Row))
                    foreach (var (key, value) in rogue.Stats)
                    {
                        int next = group.GetValueOrDefault(key) + value;
                        if (next == 0) group.Remove(key);
                        else group[key] = next;
                    }
        }
        return groups;
    }

    public static HeistContractPlan? Restore(string area, byte level, byte[] state, bool hardMode)
    {
        if (HeistLayout.Read(state) is not { } layout) return null;
        foreach (var biome in ClientTables.Table("HeistAreas"))
            if (Destination(biome, level) == area) return Create(biome, level, layout, hardMode);
        return null;
    }

    internal static HeistContractPlan? Create(ClientRow biome, byte level, HeistLayout layout, bool hardMode = false)
    {
        if (layout.Seed == 0 || Destination(biome, level) is not { } area
            || layout.Place(biome.Index, level, hardMode) is not { } map) return null;
        var result = new HeistContractPlan[map.Wings.Count];
        for (int i = 0; i < result.Length; i++)
        {
            var wing = map.Wings[i];
            result[i] = new(area, level, layout.Seed, layout.Contract, layout.Objective, layout.Wings[wing.Index], wing.Route)
            {
                Biome = biome.Index, WingIndex = wing.Index, Record = wing.Record, Layout = layout,
                BossRecord = map.BossArea == null ? 0 : 1,
                EntryPad = wing.EntryPad, ReturnPad = wing.ReturnPad, EscapePad = wing.EscapePad, Wings = result,
            };
        }
        return result.FirstOrDefault();
    }

    static string? Destination(ClientRow biome, byte level)
    {
        // 0x1424c2610 walks the area's *ordered* list. Some ids end in an underscore.
        string? destination = null;
        var world = ClientTables.Table("WorldAreas");
        foreach (int key in biome.Ints("WorldAreasKeys"))
        {
            if (world.Row(key) is not { } candidate || candidate.Int("AreaLevel") > level) break;
            destination = candidate.TextOrNull("Id");
        }
        return destination;
    }

    static (byte[] Data, ClientRow Area, int Contract)? ReadUnsigned(Item item, int baseRow)
    {
        if (item.ContractBytes() is not { } data || data[4] > 83 || data[6] != 1) return null;
        foreach (var contract in ClientTables.Table("HeistContracts").By("BaseItemTypesKey")[baseRow])
            foreach (var quest in ClientTables.Table("HeistQuestContracts").By("HeistContractsKey")[contract.Index])
                if (quest.Int("HeistObjectivesKey") == data[5] && quest.Int("HeistJobsKey") == data[8]
                    && quest.Int("JobLevel") == data[9]
                    && (data[7] == 0 || data.AsSpan(10).SequenceEqual(HeistQuest.Candidates(quest))))
                    return (data, ClientTables.Table("HeistAreas")[contract.Int("HeistAreasKey")], contract.Index);
        if (data[7] != 0) return null;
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

    public static HeistContractPlan? Build(Item item, int baseRow, byte[] crew, bool hardMode)
    {
        if (crew is not [_] || ReadUnsigned(item, baseRow) is not { } contract) return null;
        var (data, area, contractRow) = contract;
        byte level = data[4];
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var wing = new HeistWing(true, [new(data[8], data[9])], crew, []);
        var layout = new HeistLayout(seed, (byte)contractRow, data[5], [wing]);
        if (HeistLayout.Read(layout.State()) is null) return null;
        return Create(area, level, layout, hardMode);
    }
}
