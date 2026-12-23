using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Read-only catalog of client-defined hideout NPC unlocks (<c>HideoutNPCs.dat</c>), fixed hideout doodad unlocks
/// (<c>FixedHideoutDoodadTypes.dat</c>), and award banners (<c>AwardDisplay.dat</c>). All row lookups resolve by
/// <c>Id</c> from 3.29 <c>client.db</c> rather than hardcoded row indices.
/// </summary>
public static class HideoutUnlockCatalog
{
    public const int NoLeagueFlag = 1911;
    public const int NeverSetLeagueFlag = 1;
    public const int AlwaysUnlockedRaw9Bit = 66;
    const string HelenaHideoutId = "Metadata/NPC/Missions/Hideout/Helena";
    const string DannigClientDbId = "Metadata/NPC/League/Expedition/Saga";
    const string DannigHideoutDoodadId = "Metadata/NPC/League/Expedition/SagaHideout";

    public sealed record HideoutNpcUnlock(
        int Row,
        string HideoutNpcId,
        IReadOnlyList<string> HideoutNpcIds,
        IReadOnlyList<string> RegularNpcIds,
        int HideoutDoodadRow,
        int Raw9Bit,
        int? QuestFlagRow,
        int? LeagueFlag);

    public sealed record FixedDoodadUnlock(
        int Row,
        string Id,
        int BaseDoodadRow,
        int? LeagueFlag,
        int Raw9Bit,
        int? UnlockQuestRow,
        int? WorldAreaRow);

    public sealed record AwardEntry(
        byte Row,
        string Id,
        int? LeagueFlag,
        int? QuestFlagRow,
        string Text);

    sealed record Data(
        IReadOnlyList<HideoutNpcUnlock> Npcs,
        IReadOnlyDictionary<string, HideoutNpcUnlock> NpcsByHideoutId,
        IReadOnlyDictionary<string, HideoutNpcUnlock> NpcsByRegularId,
        IReadOnlyList<FixedDoodadUnlock> Doodads,
        IReadOnlyDictionary<string, FixedDoodadUnlock> DoodadsById,
        IReadOnlyList<AwardEntry> Awards,
        IReadOnlyDictionary<string, AwardEntry> AwardsById,
        IReadOnlyDictionary<int, IReadOnlyList<AwardEntry>> AwardsByLeagueFlag,
        IReadOnlyDictionary<int, IReadOnlyList<AwardEntry>> AwardsByQuestFlag,
        IReadOnlySet<int> HideoutLeagueFlags,
        IReadOnlySet<int> HideoutQuestFlags);

    // Maps AwardDisplay Ids whose AwardDisplay.__col3 is 1911 in 3.29 client.db to their FixedHideoutDoodadTypes unlock LQF.
    static readonly (string AwardId, string FixedDoodadId)[] AwardToFixedDoodad =
    [
        ("HarvestCraftingBenchUnlocked", "HarvestCraftingBench"),
        ("HeistStashUnlocked", "HeistLocker"),
        ("ExpeditionStashUnlocked", "ExpeditionLocker"),
    ];

    static readonly Lock Gate = new();
    static volatile Data? _data;
    static int _generation;

    public static int Generation => Volatile.Read(ref _generation);

    public static void LoadGameData()
    {
        lock (Gate)
        {
            _data = Load();
            Interlocked.Increment(ref _generation);
        }
    }

    static Data Current
    {
        get
        {
            if (_data is { } ready) return ready;
            lock (Gate) return _data ??= Load();
        }
    }

    public static bool AffectsHideoutUnlockByLeagueFlag(int leagueFlag) =>
        Current.HideoutLeagueFlags.Contains(leagueFlag);

    public static bool AffectsHideoutUnlockByQuestFlag(int questFlagRow) =>
        Current.HideoutQuestFlags.Contains(questFlagRow);

    public static IReadOnlyList<HideoutNpcUnlock> Npcs => Current.Npcs;
    public static IReadOnlyList<FixedDoodadUnlock> FixedDoodads => Current.Doodads;
    public static IReadOnlyList<AwardEntry> Awards => Current.Awards;

    public static HideoutNpcUnlock? HideoutNpcByHideoutId(string hideoutNpcId) =>
        Current.NpcsByHideoutId.GetValueOrDefault(hideoutNpcId);

    public static HideoutNpcUnlock? HideoutNpcByRegularId(string regularNpcId) =>
        Current.NpcsByRegularId.GetValueOrDefault(regularNpcId);

    public static FixedDoodadUnlock? FixedDoodadById(string id) =>
        Current.DoodadsById.GetValueOrDefault(id);

    public static AwardEntry? AwardById(string id) =>
        Current.AwardsById.GetValueOrDefault(id);

    public static IReadOnlyList<AwardEntry> AwardsForLeagueFlag(int leagueFlag) =>
        Current.AwardsByLeagueFlag.TryGetValue(leagueFlag, out var list) ? list : [];

    public static IReadOnlyList<AwardEntry> AwardsForQuestFlag(int questFlagRow) =>
        Current.AwardsByQuestFlag.TryGetValue(questFlagRow, out var list) ? list : [];

    /// <summary>
    /// Computes the 9-byte Player +0x1e8 hideout-unlock bitset (<c>0..65</c>) from the character's league flags,
    /// quest flags, and invited hideout NPC ids.
    /// </summary>
    public static byte[] ComputeRaw9(
        IReadOnlySet<int> leagueFlags,
        IReadOnlySet<int> questFlags,
        IReadOnlySet<string>? invitedHideoutNpcs = null)
    {
        var raw = new byte[PlayerObject.HideoutUnlockByteLength];
        var data = Current;
        foreach (var npc in data.Npcs)
        {
            if ((uint)npc.Raw9Bit > PlayerObject.MaxHideoutUnlockBit) continue;
            bool invited = false;
            if (invitedHideoutNpcs is not null)
                for (int i = 0; i < npc.HideoutNpcIds.Count; i++)
                    if (invitedHideoutNpcs.Contains(npc.HideoutNpcIds[i])) { invited = true; break; }
            bool unlocked =
                (npc.LeagueFlag is int lqf && leagueFlags.Contains(lqf))
                || (npc.QuestFlagRow is int qf && questFlags.Contains(qf))
                || invited
                // Match Npcs.cs: Helena (raw9 bit 3) is also available once the account/league owns a hideout (LQF 200).
                || (npc.HideoutNpcId == HelenaHideoutId && leagueFlags.Contains(Quests.League.HaveHideout));
            if (unlocked) SetBit(raw, npc.Raw9Bit);
        }
        foreach (var doodad in data.Doodads)
        {
            if ((uint)doodad.Raw9Bit > PlayerObject.MaxHideoutUnlockBit) continue;
            if (doodad.LeagueFlag is int lqf && leagueFlags.Contains(lqf))
                SetBit(raw, doodad.Raw9Bit);
        }
        return raw;
    }

    /// <summary>Computes the set of 0-based bit indices (<c>0..65</c>) for <see cref="PlayerObject.HideoutUnlockBits"/>.</summary>
    public static int[] ComputeRaw9Bits(
        IReadOnlySet<int> leagueFlags,
        IReadOnlySet<int> questFlags,
        IReadOnlySet<string>? invitedHideoutNpcs = null)
    {
        var raw = ComputeRaw9(leagueFlags, questFlags, invitedHideoutNpcs);
        var bits = new List<int>(24);
        for (int i = 0; i <= PlayerObject.MaxHideoutUnlockBit; i++)
            if ((raw[i >> 3] & (1 << (i & 7))) != 0)
                bits.Add(i);
        return [.. bits];
    }

    static void SetBit(byte[] buf, int bit) => buf[bit >> 3] |= (byte)(1 << (bit & 7));

    static int? RealLeagueFlag(int? raw) =>
        raw is int v && v > 0 && v != NoLeagueFlag && v != NeverSetLeagueFlag ? v : null;

    static Data Load()
    {
        var npcs = new List<HideoutNpcUnlock>();
        var byHideoutId = new Dictionary<string, HideoutNpcUnlock>(StringComparer.Ordinal);
        var byRegularId = new Dictionary<string, HideoutNpcUnlock>(StringComparer.Ordinal);
        var doodads = new List<FixedDoodadUnlock>();
        var doodadsById = new Dictionary<string, FixedDoodadUnlock>(StringComparer.Ordinal);
        var awards = new List<AwardEntry>();
        var awardsById = new Dictionary<string, AwardEntry>(StringComparer.Ordinal);
        var awardsByLqf = new Dictionary<int, List<AwardEntry>>();
        var awardsByQf = new Dictionary<int, List<AwardEntry>>();
        var hideoutLqfs = new HashSet<int> { Quests.League.HaveHideout };
        var hideoutQfs = new HashSet<int>();

        if (ClientTables.Has("HideoutNPCs") && ClientTables.Has("NPCs"))
        {
            var npcTable = ClientTables.Table("NPCs");
            string? NpcId(int row) => row >= 0 && row < npcTable.Count ? npcTable[row].TextOrNull("Id") : null;
            foreach (var r in ClientTables.Table("HideoutNPCs"))
            {
                if (r.IntOrNull("Hideout_NPCsKey") is not int hoRow || NpcId(hoRow) is not { Length: > 0 } hoId) continue;
                var regs = new List<string>();
                foreach (int regRow in r.Ints("Regular_NPCsKeys"))
                    if (NpcId(regRow) is { Length: > 0 } regId) regs.Add(regId);
                // client.db HideoutNPCs[7] points at Expedition/Saga (511, which holds the NPCTalk rows) while
                // HideoutDoodads[1394] places Expedition/SagaHideout (519). Include both ids so invite checks match.
                IReadOnlyList<string> hoIds = hoId == DannigClientDbId
                    ? [DannigClientDbId, DannigHideoutDoodadId]
                    : [hoId];
                var entry = new HideoutNpcUnlock(
                    r.Index,
                    hoId,
                    hoIds,
                    regs,
                    r.IntOrNull("HideoutDoodadsKey") ?? -1,
                    r.IntOrNull("NPCMasterKey") ?? AlwaysUnlockedRaw9Bit,
                    r.IntOrNull("QuestFlag"),
                    RealLeagueFlag(r.IntOrNull("__col6")));
                npcs.Add(entry);
                if (entry.LeagueFlag is int npcLqf) hideoutLqfs.Add(npcLqf);
                if (entry.QuestFlagRow is int npcQf) hideoutQfs.Add(npcQf);
                byHideoutId.TryAdd(hoId, entry);
                foreach (var regId in regs) byRegularId.TryAdd(regId, entry);
            }
            if (byHideoutId.TryGetValue(DannigClientDbId, out var dannig))
                byHideoutId.TryAdd(DannigHideoutDoodadId, dannig);
        }

        if (ClientTables.Has("FixedHideoutDoodadTypes"))
        {
            foreach (var r in ClientTables.Table("FixedHideoutDoodadTypes"))
            {
                if (r.TextOrNull("Id") is not { Length: > 0 } id) continue;
                var entry = new FixedDoodadUnlock(
                    r.Index,
                    id,
                    r.IntOrNull("BaseTypeHideoutDoodadsKey") ?? -1,
                    RealLeagueFlag(r.IntOrNull("__col3")),
                    r.IntOrNull("__col4") ?? AlwaysUnlockedRaw9Bit,
                    r.IntOrNull("UnlockQuest"),
                    r.IntOrNull("WorldArea"));
                doodads.Add(entry);
                if (entry.LeagueFlag is int dLqf) hideoutLqfs.Add(dLqf);
                doodadsById.TryAdd(id, entry);
            }
        }

        if (ClientTables.Has("AwardDisplay"))
        {
            var extraDoodadLqf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (awardId, doodadId) in AwardToFixedDoodad)
                if (doodadsById.TryGetValue(doodadId, out var d) && d.LeagueFlag is int lqf)
                    extraDoodadLqf[awardId] = lqf;

            foreach (var r in ClientTables.Table("AwardDisplay"))
            {
                if (r.Index < 0 || r.Index > byte.MaxValue) continue;
                if (r.TextOrNull("Id") is not { Length: > 0 } id) continue;
                int? lqf = RealLeagueFlag(r.IntOrNull("__col3")) ?? (extraDoodadLqf.TryGetValue(id, out int mapped) ? mapped : null);
                int? qf = r.IntOrNull("QuestFlag");
                var entry = new AwardEntry((byte)r.Index, id, lqf, qf, r.TextOrNull("Text") ?? "");
                awards.Add(entry);
                awardsById.TryAdd(id, entry);
                if (lqf is int lqfVal)
                {
                    if (!awardsByLqf.TryGetValue(lqfVal, out var list)) awardsByLqf[lqfVal] = list = [];
                    list.Add(entry);
                }
                if (qf is int qfVal)
                {
                    if (!awardsByQf.TryGetValue(qfVal, out var list)) awardsByQf[qfVal] = list = [];
                    list.Add(entry);
                }
            }
        }

        return new Data(
            npcs,
            byHideoutId,
            byRegularId,
            doodads,
            doodadsById,
            awards,
            awardsById,
            awardsByLqf.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<AwardEntry>)kv.Value),
            awardsByQf.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<AwardEntry>)kv.Value),
            hideoutLqfs,
            hideoutQfs);
    }
}
