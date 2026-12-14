using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>
/// Static Heist game-data catalog loaded from <c>data/client.db</c> at module load time (no lazy/deferred caches).
/// </summary>
public static class HeistTables
{
    public const string HeistCoinPath = "Metadata/Items/Heist/HeistCoin";
    public const string HeistHubId = "HeistHub";
    public const string HeistHubEndlessId = "HeistHubEndless";
    public const string HeistPluginId = "HeistPlugin";

    /// <summary>Player inventory rows from <c>Inventories.dat</c> (<see cref="InstanceInventories.PlayerDefaults"/>).</summary>
    public const byte ContractMissionRow = 44;
    public const byte FirstNpcEquipmentRow = 45;
    public const byte LastNpcEquipmentRow = 53;
    public const byte TrinketRow = 54;
    public const byte BlueprintMissionRow = 55;
    public const byte HeistLockerRow = 56;

    /// <summary>League quest flag id for visiting Rogue Harbour (<c>HeistVisitedHub</c>).</summary>
    public const int HeistVisitedHubFlag = 736;

    public sealed record RogueInfo(
        byte Row,
        int NpcRow,
        string Name,
        string AoFile,
        byte[] Jobs,
        byte[] MaxJobLevels,
        int? UnlockLeagueFlag,
        byte EquipmentInventoryRow)
    {
        public int? IntroducedBy { get; init; }
        public int IntroductionLevel { get; init; }
    }

    public sealed record RevealerInfo(byte Row, int NpcRow, int DiscountPct);
    public sealed record EquipmentRequirement(int BaseItemTypeRow, int? RequiredJob, int RequiredLevel);
    public sealed record BlueprintAreaInfo(int BaseRow, int[] Jobs);
    public sealed record BlueprintRewardRoomInfo(int Row, int MinLevel, int MaxLevel, int Weight, HashSet<int> Jobs, bool HardModeOnly);

    public static RogueInfo[] Rogues { get; private set; } = [];
    public static RevealerInfo[] Revealers { get; private set; } = [];
    public static Dictionary<(byte Job, byte Level), uint> XpThresholds { get; private set; } = [];
    public static Dictionary<int, EquipmentRequirement> EquipmentByBaseRow { get; private set; } = [];
    public static HashSet<string> MissionAreaIds { get; private set; } = new(StringComparer.Ordinal);
    public static HashSet<ushort> MissionAreaHashes { get; private set; } = [];
    public static byte EscapeRoomRow { get; private set; } = 0xff;
    public static BlueprintAreaInfo[] BlueprintAreas { get; private set; } = [];
    public static BlueprintRewardRoomInfo[] BlueprintRewardRooms { get; private set; } = [];
    public static int[] RogueUnlockFlags { get; private set; } = [];
    public static Dictionary<int, byte> RevealerByNpcRow { get; private set; } = [];

    public static bool IsRogueHarbour(string areaId) =>
        areaId is HeistHubId or HeistHubEndlessId;

    public static bool IsMissionArea(string areaId, ushort hash) =>
        MissionAreaIds.Contains(areaId) || MissionAreaHashes.Contains(hash);

    // Each wing area's WorldAreas.ModsKeys stats, by area hash: every wing lists MapRevealedMap (map_minimap_revealed),
    // so contract and blueprint wings start with the whole map revealed; the Rogue Harbour lists none.
    static Dictionary<ushort, Dictionary<uint, int>> wingAreaStats = [];

    /// <summary>The area stats a Heist wing area's own mods (WorldAreas.ModsKeys) give, or null for any other area.</summary>
    public static IReadOnlyDictionary<uint, int>? WingAreaStats(ushort hash) => wingAreaStats.GetValueOrDefault(hash);

    public static void LoadGameData()
    {
        var rogues = new List<RogueInfo>(InstanceHeist.RogueCount);
        var unlockFlags = new List<int>();
        foreach (var r in ClientTables.TableOrEmpty("HeistNPCs"))
        {
            if (r.Index >= InstanceHeist.RogueCount) break;
            var jobs = r.Ints("SkillLevel_HeistJobsKeys").Select(j => (byte)Math.Clamp(j, 0, 255)).ToArray();
            var maxLevels = r.Ints("SkillLevel_Values").Select(v => (byte)Math.Clamp(v, 1, 5)).ToArray();
            int rawFlag = r.IntOrNull("__col10") ?? Quests.League.Count + 1;
            int? unlock = rawFlag is > 0 and <= Quests.League.Count ? rawFlag : null;
            if (unlock is int f) unlockFlags.Add(f);
            byte invRow = (byte)(FirstNpcEquipmentRow + r.Index);
            rogues.Add(new(
                (byte)r.Index,
                r.IntOrNull("NPCsKey") ?? -1,
                r.Text("Name") ?? $"Rogue {r.Index}",
                r.Text("AOFile") ?? "",
                jobs,
                maxLevels,
                unlock,
                invRow)
            {
                IntroducedBy = r.IntOrNull("HeistNPCsKey"),
                IntroductionLevel = r.Int("__col11"),
            });
        }
        Rogues = [.. rogues];
        RogueUnlockFlags = [.. unlockFlags.Distinct()];

        var revealers = new List<RevealerInfo>();
        var revByNpc = new Dictionary<int, byte>();
        foreach (var r in ClientTables.TableOrEmpty("HeistRevealingNPCs"))
        {
            int npcRow = r.IntOrNull("NPCsKey") ?? -1;
            int discount = r.Int("__col3");
            revealers.Add(new((byte)r.Index, npcRow, discount));
            if (npcRow >= 0) revByNpc[npcRow] = (byte)r.Index;
        }
        Revealers = [.. revealers];
        RevealerByNpcRow = revByNpc;

        var xp = new Dictionary<(byte, byte), uint>();
        foreach (var r in ClientTables.TableOrEmpty("HeistJobsExperiencePerLevel"))
        {
            int job = r.IntOrNull("HeistJobsKey") ?? -1;
            int tier = r.IntOrNull("Tier") ?? 0;
            int exp = r.IntOrNull("Experience") ?? 0;
            if (job is >= 0 and <= 255 && tier is >= 1 and <= 5)
                xp[((byte)job, (byte)tier)] = (uint)Math.Max(0, exp);
        }
        XpThresholds = xp;

        var equip = new Dictionary<int, EquipmentRequirement>();
        foreach (var r in ClientTables.TableOrEmpty("HeistEquipment"))
        {
            int baseRow = r.IntOrNull("BaseItemTypesKey") ?? -1;
            if (baseRow < 0) continue;
            equip[baseRow] = new(baseRow, r.IntOrNull("RequiredJob_HeistJobsKey"), r.IntOrNull("RequiredLevel") ?? 0);
        }
        EquipmentByBaseRow = equip;

        byte escape = 0xff;
        var rewardRooms = new List<BlueprintRewardRoomInfo>();
        foreach (var r in ClientTables.TableOrEmpty("HeistChestRewardTypes"))
        {
            string rid = r.Text("Id") ?? "";
            if (rid == "EscapeRoom" && r.Index <= byte.MaxValue) { escape = (byte)r.Index; continue; }
            int weight = r.IntOrNull("Weight") ?? 0;
            if (weight <= 0 || r.Index >= 128) continue;
            rewardRooms.Add(new(r.Index, r.IntOrNull("MinLevel") ?? 0, r.IntOrNull("MaxLevel") ?? 100,
                weight, r.Ints("HeistJobsKey").ToHashSet(),
                r.Int("__col11") == 2));
        }
        EscapeRoomRow = escape;
        BlueprintRewardRooms = [.. rewardRooms];

        var areaIds = new HashSet<string>(StringComparer.Ordinal);
        var areaHashes = new HashSet<ushort>();
        var bpAreas = new List<BlueprintAreaInfo>();
        var seenBpBases = new HashSet<int>();
        var worldAreas = ClientTables.TableOrEmpty("WorldAreas");
        var mods = ClientTables.TableOrEmpty("Mods");
        var wingStats = new Dictionary<ushort, Dictionary<uint, int>>();
        foreach (var ha in ClientTables.TableOrEmpty("HeistAreas"))
        {
            int bpBase = ha.IntOrNull("Blueprint_BaseItemTypesKey") ?? -1;
            var bpJobs = ha.Ints("HeistJobsKeys").Where(j => j is >= 0 and < 255).ToArray();
            if (bpBase >= 0 && bpJobs.Length > 0 && seenBpBases.Add(bpBase))
                bpAreas.Add(new(bpBase, bpJobs));
            foreach (int waRow in ha.Ints("WorldAreasKeys"))
                if (waRow >= 0 && waRow < worldAreas.Count)
                {
                    var wa = worldAreas[waRow];
                    if (wa.Text("Id") is { Length: > 0 } id) areaIds.Add(id);
                    areaHashes.Add((ushort)wa.Int("HASH16"));
                    var stats = new Dictionary<uint, int>();
                    foreach (int modRow in wa.Ints("ModsKeys"))
                        if (modRow >= 0 && modRow < mods.Count)
                            for (int i = 1; i <= 6; i++)
                                if (mods[modRow].IntOrNull($"StatsKey{i}") is int stat && stat >= 0)
                                    stats[(uint)stat + 1] = stats.GetValueOrDefault((uint)stat + 1) + (mods[modRow].IntOrNull($"Stat{i}Min") ?? 0);
                    if (stats.Count > 0) wingStats[(ushort)wa.Int("HASH16")] = stats;
                }
        }
        BlueprintAreas = [.. bpAreas];
        MissionAreaIds = areaIds;
        MissionAreaHashes = areaHashes;
        wingAreaStats = wingStats;
        HeistLocker.LoadGameData();
    }

    public static byte JobLevelFromXp(byte jobRow, uint xp, byte maxLevel)
    {
        byte level = 1;
        for (byte tier = 2; tier <= maxLevel; tier++)
            if (XpThresholds.TryGetValue((jobRow, tier), out uint needed) && xp >= needed)
                level = tier;
        return level;
    }

    public static bool TryFindRogueJobSlot(byte rogueRow, byte jobRow, out int slotIndex, out byte maxLevel)
    {
        slotIndex = -1;
        maxLevel = 0;
        if (rogueRow >= Rogues.Length) return false;
        var rogue = Rogues[rogueRow];
        for (int i = 0; i < rogue.Jobs.Length && i < InstanceHeist.JobSlotsPerRogue; i++)
            if (rogue.Jobs[i] == jobRow)
            {
                slotIndex = i;
                maxLevel = i < rogue.MaxJobLevels.Length ? rogue.MaxJobLevels[i] : (byte)5;
                return true;
            }
        return false;
    }
}
