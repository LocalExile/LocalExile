using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>A signed, single-wing contract. The terrain plugin rolls the contract's reward rooms itself
/// (0x141f3da40). Supplying the blueprint's list of extra rooms here would place them twice.</summary>
sealed record HeistContractPlan(string Area, byte AreaLevel, uint Seed, int ContractRow, byte Objective, HeistWing Wing,
    int Intro, int Entrance, bool Flipped, int Goal)
{
    // Only cache contracts are supported. A quest or already signed component can still
    // survive a save round trip without being advertised to Adiyah for another signature.
    static (byte[] Data, ClientRow Area, int Contract)? ReadUnsigned(Item item, int baseRow)
    {
        if (item.ContractBytes() is not { } data || data[6] != 1 || data[7] != 0) return null;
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

    public static HeistContractPlan? Build(Item item, int baseRow, byte[] crew)
    {
        if (crew is not [< InstanceHeist.RogueCount] || ReadUnsigned(item, baseRow) is not { } contract) return null;
        var (data, area, contractRow) = contract;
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
        int intro = IntroFor(area.Index, level, seed);
        if (intro < 0 || Endpoints(area.Index, level, seed, wing) is not { } ends) return null;
        return new(destination, level, seed, contractRow, data[5], wing, intro, ends.Entrance, ends.Flipped, ends.Goal);
    }

    // The shared introduction uses the separate wing index 0xff. +0x18 is its minimum
    // level, +0x1c the reservoir weight, +0x31 the number of wings (0x141f44c40).
    static int IntroFor(int area, byte level, uint seed)
    {
        var random = new AnimationVariantSelector.NativeRandom([seed, 0xffu]);
        int intro = -1;
        uint total = 0;
        foreach (var room in ClientTables.Table("HeistIntroAreas").By("HeistAreasKey")[area])
        {
            int weight = room.Int("__col3");
            if (room.Int("__col2") > level || weight <= 0 || room.Int("__col8") != 1) continue;
            total += (uint)weight;
            if (random.Uniform(total) < weight) intro = room.Index;
        }
        return intro;
    }

    // Regular contract, wing zero. The factory at 0x141d92b30 defaults to generation format 1.
    // 0x1424c2700 selects the last matching level. 0x141f44270 seeds each wing separately.
    static (int Entrance, bool Flipped, int Goal)? Endpoints(int area, byte level, uint seed, HeistWing wing)
    {
        var generation = ClientTables.Table("HeistGeneration").Where(r => r.Int("__col1") == 1
            && r.Int("Level") <= level).ToArray();
        if (generation.Length == 0) return null;
        var row = generation[^1];
        var random = new AnimationVariantSelector.NativeRandom([seed, 0u]);
        // 0x141f3da40 draws the four job obstacle counts before choosing the entrance.
        // A fixed range consumes no draw. Later placement uses these counts for rooms and doors.
        foreach (int first in new[] { 6, 17, 8, 19 })
            random.Uniform(row.Int($"__col{first}"), row.Int($"__col{first + 1}"));

        // 0x141f40c90 indexes rooms by local id. +0x55 excludes quest overrides.
        var rooms = ClientTables.Table("HeistRooms").By("HeistAreasKey")[area]
            .Where(r => r.Int("__col11") == 0).OrderBy(r => r.Int("Id")).ToArray();
        var entrances = rooms.Where(r => r.Int("__col5") == 0).ToArray();
        if (entrances.Length == 0) return null;
        var entrance = entrances[random.Uniform(0, entrances.Length - 1)];
        bool flipped = (random.NextUInt() & 1) != 0;

        // The regular goal pool in 0x141f41fe0 uses a weight-100 reservoir over matching job rooms.
        int goal = -1;
        uint total = 0;
        foreach (var room in rooms)
        {
            if (room.Int("__col5") != 1 || room.Int("__col10") != 0
                || !wing.Jobs.Any(j => j.Row == room.IntOrNull("HeistJobsKey1"))) continue;
            total += 100;
            if (random.Uniform(total) < 100) goal = room.Index;
        }
        return goal >= 0 ? (entrance.Index, flipped, goal) : null;
    }
}
