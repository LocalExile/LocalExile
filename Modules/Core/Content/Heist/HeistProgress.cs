using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>
/// Account-scoped Heist rogue progression, Ally Equipment job bonuses, rogue unlock flags, and S→C <c>0x027c</c> state sync.
/// Persisted atomically in <see cref="AccountStash.ModuleData"/> under <c>Heist.Progress</c>.
/// </summary>
public static class HeistProgress
{
    const string ModuleDataKey = "Heist.Progress";
    const byte DefaultWhakanoReveals = 3;
    const byte DefaultGiannaReveals = 1;
    const byte DefaultNilesReveals = 1;

    static readonly JsonSerializerOptions Json = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };

    public sealed class ProgressData
    {
        public uint[] JobXp { get; set; } = new uint[InstanceHeist.RogueCount * InstanceHeist.JobSlotsPerRogue];
        public byte WhakanoReveals { get; set; } = DefaultWhakanoReveals;
        public byte GiannaReveals { get; set; } = DefaultGiannaReveals;
        public byte NilesReveals { get; set; } = DefaultNilesReveals;
        public int CompletedContracts { get; set; }

        public void Normalize()
        {
            const int expected = InstanceHeist.RogueCount * InstanceHeist.JobSlotsPerRogue;
            JobXp ??= [];
            if (JobXp.Length != expected)
            {
                var next = new uint[expected];
                Array.Copy(JobXp, next, Math.Min(JobXp.Length, expected));
                JobXp = next;
            }
            // Since 3.27 every rogue starts at max level; the client shows each job's level
            // from this XP. Lifting older saves to the max threshold migrates them.
            for (int rogue = 0; rogue < HeistTables.Rogues.Length && rogue < InstanceHeist.RogueCount; rogue++)
            {
                var info = HeistTables.Rogues[rogue];
                for (int slot = 0; slot < info.Jobs.Length && slot < InstanceHeist.JobSlotsPerRogue; slot++)
                {
                    byte max = slot < info.MaxJobLevels.Length ? info.MaxJobLevels[slot] : (byte)5;
                    if (HeistTables.XpThresholds.TryGetValue((info.Jobs[slot], max), out uint needed))
                    {
                        int index = rogue * InstanceHeist.JobSlotsPerRogue + slot;
                        JobXp[index] = Math.Max(JobXp[index], needed);
                    }
                }
            }
        }
    }

    public static ProgressData Load(Player player)
    {
        var stash = PersonalStashOf(player);
        var raw = stash.ModuleData(ModuleDataKey);
        ProgressData data;
        if (string.IsNullOrEmpty(raw)) data = new ProgressData();
        else
        {
            try { data = JsonSerializer.Deserialize<ProgressData>(raw, Json) ?? new ProgressData(); }
            catch (JsonException) { data = new ProgressData(); }
        }
        data.Normalize();
        return data;
    }

    public static ProgressData Update(Player player, Action<ProgressData> mutate)
    {
        ProgressData result = new();
        PersonalStashOf(player).ChangeModuleData(ModuleDataKey, raw =>
        {
            ProgressData data;
            if (string.IsNullOrEmpty(raw)) data = new ProgressData();
            else
            {
                try { data = JsonSerializer.Deserialize<ProgressData>(raw, Json) ?? new ProgressData(); }
                catch (JsonException) { data = new ProgressData(); }
            }
            data.Normalize();
            mutate(data);
            data.Normalize();
            result = data;
            return JsonSerializer.Serialize(data, Json);
        });
        return result;
    }

    // Karst, Tibbs and Isla have no league flag. The other six are introduced
    // by another rogue on a qualifying contract. Never revoke existing progress.
    public static Task EnsureRogueUnlocks(Player player) =>
        player.Character.LeagueQuestFlags.Contains(HeistTables.HeistVisitedHubFlag)
            ? Task.CompletedTask : SetLeagueQuestFlags(player, [HeistTables.HeistVisitedHubFlag]);

    internal static bool Available(Player player, byte row) => row < HeistTables.Rogues.Length
        && (HeistTables.Rogues[row].UnlockLeagueFlag is not int flag || player.Character.LeagueQuestFlags.Contains(flag));

    internal static HeistTables.RogueInfo? Introduction(Player player, int level, byte hired) =>
        Available(player, hired) ? HeistTables.Rogues.FirstOrDefault(r => r.IntroducedBy == hired
            && r.UnlockLeagueFlag != null && level >= r.IntroductionLevel && !Available(player, r.Row)) : null;

    const string Recruit = "Heist.introduction";

    // Only a paid contract introduces a rogue. Their companion follows the crew
    // but is not hired, paid, assigned a job or awarded XP for this contract.
    internal static async Task Admit(Player player, HeistContractPlan plan)
    {
        if (plan.Blueprint || plan.Quest != null || plan.Wing.Crew is not [var hired]
            || Introduction(player, plan.AreaLevel, hired) is not { UnlockLeagueFlag: int flag } rogue) return;
        player.Instance.ContentState[Recruit] = rogue.Row.ToString();
        await SetLeagueQuestFlags(player, [flag]);
        Console.WriteLine($"[heist] {HeistTables.Rogues[hired].Name} introduced {rogue.Name} at level {plan.AreaLevel}");
    }

    internal static byte? Accompanying(Player player) =>
        player.Instance.ContentState.TryGetValue(Recruit, out var stored) && byte.TryParse(stored, out byte row)
        && row < HeistTables.Rogues.Length ? row : null;

    /// <summary>The native 3.29 contract picker allows Karst to take Lockpicking 5 immediately,
    /// even below the XP threshold for tier 2. XP remains part of the saved state and 0x27c.
    /// The client's job level (0x141eb11f0) adds the gear bonus with no upper cap.</summary>
    public static int EffectiveJobLevel(Player player, ProgressData progress, byte rogueRow, byte jobRow)
    {
        if (!HeistTables.TryFindRogueJobSlot(rogueRow, jobRow, out _, out byte skill)) return 0;
        return skill + EquippedJobLevelBonus(player, rogueRow, jobRow);
    }

    /// <summary>Stat id for the job-specific +job-level bonus (<c>HeistJobs</c> rows 0..8).</summary>
    public static uint JobLevelStatFor(byte jobRow) => jobRow switch
    {
        0 => Stat.HeistJobLockpickingLevelPlus,
        1 => Stat.HeistJobBruteForceLevelPlus,
        2 => Stat.HeistJobPerceptionLevelPlus,
        3 => Stat.HeistJobDemolitionLevelPlus,
        4 => Stat.HeistJobCounterThaumaturgyLevelPlus,
        5 => Stat.HeistJobTrapDisarmamentLevelPlus,
        6 => Stat.HeistJobAgilityLevelPlus,
        7 => Stat.HeistJobDeceptionLevelPlus,
        8 => Stat.HeistJobEngineeringLevelPlus,
        _ => 0,
    };

    /// <summary>Inspects the rogue's Ally Equipment inventory (<c>HeistNpcEquipment1..9</c>, rows 45..53) for +job-level mods.
    /// As in the client (0x141eb11f0), each of the two stat totals counts from 0 up, with no cap.</summary>
    public static int EquippedJobLevelBonus(Player player, byte rogueRow, byte jobRow)
    {
        if (rogueRow >= InstanceHeist.RogueCount) return 0;
        byte invRow = (byte)(HeistTables.FirstNpcEquipmentRow + rogueRow);
        var items = ItemsOf(player).Items(invRow);
        if (items.Count == 0) return 0;
        uint specificStat = JobLevelStatFor(jobRow);
        var mods = ItemsFor(player).Mods;
        int general = 0, specific = 0;
        foreach (var entry in items)
            foreach (var mod in entry.Item.Mods)
            {
                if (mods.ByHash(mod.Hash) is not { } def) continue;
                for (int i = 0; i < def.Stats.Count && i < mod.Values.Count; i++)
                {
                    uint statId = def.Stats[i].Id;
                    if (statId == Stat.HeistJobLevelPlus) general += mod.Values[i];
                    else if (specificStat != 0 && statId == specificStat) specific += mod.Values[i];
                }
            }
        return Math.Max(0, general) + Math.Max(0, specific);
    }

    /// <summary>Whether the character currently has a runnable contract in <c>HeistContractMission</c> or MainInventory.</summary>
    public static bool HasRunnableContract(Player player)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        bool IsMission(InventoryItem entry) =>
            entry.Item.HeistBlueprint is { Confirmed: true } ||
            catalog.ByHash(entry.Item.TypeHash) is { } type && (type.Class == "HeistContract" || HeistQuest.IsContract(type))
            && HeistContractPlan.CanSign(entry.Item, type.Row);
        return items.Items(HeistTables.ContractMissionRow).Any(IsMission)
            || items.Items(HeistTables.BlueprintMissionRow).Any(IsMission)
            || items.Items(PlayerInventories.MainInventory).Any(IsMission);
    }

    public static byte[] BuildStatePacket(Player player, ProgressData? progress = null)
    {
        var data = progress ?? Load(player);
        data.Normalize();
        return InstanceHeist.HeistState(
            HasRunnableContract(player),
            data.JobXp,
            data.WhakanoReveals,
            data.GiannaReveals,
            data.NilesReveals);
    }

    public static Task SendState(Player player, ProgressData? progress = null, string reason = "sync") =>
        PlayerOf(player).Send(BuildStatePacket(player, progress), $"0x027c Heist state ({reason})");

    public static byte RevealsFor(ProgressData progress, byte revealerRow) => revealerRow switch
    {
        0 => progress.WhakanoReveals,
        1 => progress.GiannaReveals,
        2 => progress.NilesReveals,
        _ => 0,
    };

    public static void DecrementReveal(ProgressData progress, byte revealerRow)
    {
        switch (revealerRow)
        {
            case 0: if (progress.WhakanoReveals > 0) progress.WhakanoReveals--; break;
            case 1: if (progress.GiannaReveals > 0) progress.GiannaReveals--; break;
            case 2: if (progress.NilesReveals > 0) progress.NilesReveals--; break;
        }
    }
}
