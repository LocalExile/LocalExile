using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Data.Terrain.Generation;

/// <summary>State for a signed HeistPlugin. The contract row is absent on blueprints.
/// The biome then comes from the world area. Explicit room flags survive until after placement.</summary>
public sealed record HeistLayout(uint Seed, byte Contract, byte Objective, IReadOnlyList<HeistWing> Wings)
{
    public const byte Blueprint = byte.MaxValue;

    public byte[] State()
    {
        var writer = new BlobWriter().U32(Seed).U8(1).U8(Contract).U8(Objective).U8((byte)Wings.Count);
        foreach (var wing in Wings)
        {
            writer.U8((byte)(wing.Jobs.Count * 2 | (wing.Revealed ? 1 : 0)));
            foreach (var job in wing.Jobs) writer.U8(job.Row).U8(job.Level);
            writer.U8((byte)wing.Crew.Count);
            foreach (byte member in wing.Crew) writer.U8(member);
            writer.U8((byte)wing.Rooms.Count);
            foreach (var room in wing.Rooms) writer.U8((byte)(room.Row * 2 | (room.Revealed ? 1 : 0)));
        }
        var rogues = Wings.Where(w => w.Revealed).SelectMany(w => w.Crew).Distinct().ToArray();
        writer.U8((byte)rogues.Length);
        foreach (byte rogue in rogues) writer.U8(rogue).U8(0);
        return writer.U8(0).ToArray();
    }

    public static HeistLayout? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || data[4] != 1 || data[7] is < 1 or > 4) return null;
        bool blueprint = data[5] == Blueprint;
        if (blueprint)
        {
            if (data[6] != Blueprint) return null;
        }
        else if (data[7] != 1 || data[5] >= ClientTables.Table("HeistContracts").Count ||
                 data[6] >= ClientTables.Table("HeistObjectives").Count) return null;
        int rogueCount = !blueprint && ClientTables.Table("HeistQuestContracts").By("HeistContractsKey").Contains(data[5])
            ? ClientTables.Table("HeistNPCs").Count : InstanceHeist.RogueCount;
        var wings = new HeistWing[data[7]];
        int at = 8;
        for (int w = 0; w < wings.Length; w++)
        {
            if (at >= data.Length) return null;
            byte bits = data[at++];
            bool revealed = (bits & 1) != 0;
            int count = bits >> 1;
            if (!revealed && w == 0 || count is < 1 or > 3 || !blueprint && count != 1
                || at + 2 * count + 1 > data.Length) return null;
            var jobs = new HeistJob[count];
            for (int j = 0; j < count; j++)
            {
                byte row = data[at++], level = data[at++];
                if (row > 8 || level is < 1 or > 5) return null;
                jobs[j] = new(row, level);
            }
            int crewCount = data[at++];
            if (crewCount != count && (revealed || crewCount != 0) || at + crewCount + 1 > data.Length) return null;
            var crew = data.Slice(at, crewCount).ToArray();
            if (crew.Any(c => c >= rogueCount && (revealed || c != InstanceHeist.EmptyRogueSlot))) return null;
            at += crewCount;
            int rooms = data[at++];
            if (!blueprint && rooms != 0 || at + rooms > data.Length) return null;
            var branches = new HeistRoom[rooms];
            for (int i = 0; i < rooms; i++)
            {
                byte value = data[at++];
                if ((value >> 1) >= ClientTables.Table("HeistChestRewardTypes").Count) return null;
                branches[i] = new((byte)(value >> 1), (value & 1) != 0);
            }
            wings[w] = new(revealed, jobs, crew, branches);
        }
        var signed = new HeistLayout(BinaryPrimitives.ReadUInt32LittleEndian(data), data[5], data[6], wings);
        return data.SequenceEqual(signed.State()) ? signed : null;
    }

    public sealed record Wing(int Index, int Record, int EntryPad, int ReturnPad, int EscapePad, HeistWingRoute Route);
    public sealed record Introduction(int Row, int Pad, int Target, string? EntranceTag = null);
    public sealed record Map(IReadOnlyList<Introduction> Intros, IReadOnlyList<Wing> Wings, int? BossArea)
    {
        public int IntroRecord => BossArea == null ? 1 : 2;
    }

    public Map? Place(int biome, int level) => Place(biome, level, hardMode: false);

    public Map? Place(int biome, int level, bool hardMode)
    {
        bool blueprint = Contract == Blueprint;
        if (!blueprint && ClientTables.Table("HeistContracts")[Contract].Int("HeistAreasKey") != biome) return null;
        ClientRow? quest = blueprint ? null : ClientTables.Table("HeistQuestContracts")
            .By("HeistContractsKey")[Contract].Cast<ClientRow?>().FirstOrDefault();
        int intro = quest?.IntOrNull("HeistIntroAreasKey") ?? HeistWingRoute.IntroFor(biome, level, Seed, Wings.Count);
        if (intro < 0) return null;
        int revealed = Wings.Count(w => w.Revealed);
        var entries = new List<Introduction> { new(intro, 0, 0, quest?.TextOrNull("__col30")) };
        var routes = new List<Wing>();
        for (int i = 0; i < Wings.Count; i++)
        {
            var wing = Wings[i];
            if (!wing.Revealed) continue;
            int exit = routes.Count + 1, entry = exit + revealed, escape = exit;
            // 0x141f44270 places the bypass only when it can connect two adjacent visible wings.
            if (i + 1 < Wings.Count && Wings[i + 1].Revealed && wing.Rooms.Any(r => r is { Row: 0, Revealed: true }))
            {
                int hall = HeistWingRoute.IntroFor(biome, level, Seed, 1, i);
                if (hall < 0) return null;
                escape = 2 * revealed + entries.Count;
                entries.Add(new(hall, escape, entry + 1));
            }
            if (HeistWingRoute.Build(biome, level, Seed, i, wing, intro, blueprint, quest, hardMode: hardMode) is not { } route) return null;
            routes.Add(new Wing(i, routes.Count, entry, exit, escape, route));
        }
        int? boss = quest?.IntOrNull("WorldAreasKey");
        int first = 1 + entries.Count + (boss == null ? 0 : 1);
        return new(entries, routes.Select(w => w with { Record = first + w.Record }).ToArray(), boss);
    }
}
