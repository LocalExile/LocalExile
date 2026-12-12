using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>The owner's hired rogues, including their equipment and job perks, travel
/// with the signed mission. Guests and a replacement instance runner see the same stats.</summary>
static class HeistCrew
{
    const string Key = "Heist.crew";
    static readonly JsonSerializerOptions Json = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
    static readonly ConditionalWeakTable<MapDevice.Run, Dictionary<byte, Dictionary<uint, int>>> Stats = new();

    public static void Capture(Player p, HeistContractPlan plan, Dictionary<string, string> ticket)
    {
        var crew = new Dictionary<byte, Dictionary<uint, int>>();
        var perks = ClientTables.Table("HeistNPCStats");
        foreach (byte rogue in plan.Wings.SelectMany(w => w.Wing.Crew).Distinct())
        {
            if (rogue >= InstanceHeist.RogueCount) continue;
            var items = ItemsOf(p).Items((byte)(HeistTables.FirstNpcEquipmentRow + rogue));
            var bonus = ItemModStats.Sum(items.Select(i => i.Item), ItemsFor(p).Mods);
            var npc = ClientTables.Table("HeistNPCs")[rogue];
            int skill = npc.IntOrNull("HeistJobsKey") is int job
                ? HeistProgress.EffectiveJobLevel(p, HeistProgress.Load(p), rogue, (byte)job) : 0;
            var keys = npc.Ints("HeistNPCStatsKeys");
            var add = npc.Reals("StatValues");
            var perLevel = npc.Reals("StatValues2");
            for (int i = 0; i < keys.Length; i++)
            {
                uint stat = (uint)perks[keys[i]].Int("StatsKey") + 1;
                bonus[stat] = bonus.GetValueOrDefault(stat) + (int)(add[i] + perLevel[i] * skill);
            }
            crew[rogue] = bonus;
        }
        ticket[Key] = JsonSerializer.Serialize(crew, Json);
    }

    public static int Bonus(Player p, HeistContractPlan plan, uint stat, byte? only = null)
    {
        if (MapRunOf(p) is not { } run) return 0;
        int total = run.Mods.Get(stat);
        var stats = Stats.GetValue(run, r => r.ContentData?.GetValueOrDefault(Key) is { } data
            ? JsonSerializer.Deserialize<Dictionary<byte, Dictionary<uint, int>>>(data, Json) ?? [] : []);
        // Blueprint slots name jobs. The same specialist may fill several
        // slots, but brings only one set of equipment and perks.
        int seen = 0;
        foreach (byte rogue in plan.Wing.Crew)
        {
            if (rogue >= InstanceHeist.RogueCount || only is not null && rogue != only || (seen & (1 << rogue)) != 0) continue;
            seen |= 1 << rogue;
            if (stats.TryGetValue(rogue, out var bonus)) total += bonus.GetValueOrDefault(stat);
        }
        return total;
    }

    public static int Slot(HeistContractPlan plan, int job)
    {
        for (int i = 0; i < plan.Wing.Jobs.Count; i++)
            if (plan.Wing.Jobs[i].Row == job) return i;
        return -1;
    }

    // HeistDoors has separate job columns for infiltration and escape. A room
    // can also contain a job (e.g. a demolition vault) without a keyed door.
    public static int Job(HeistContractPlan plan, int room, bool escaping = false)
    {
        var part = plan.Route.Rooms[room];
        string column = escaping ? "HeistJobsKey2" : "HeistJobsKey1";
        int? job = ClientTables.Table("HeistDoors")[part.Door].IntOrNull(column)
            ?? ClientTables.Table("HeistRooms")[part.Row].IntOrNull(column);
        return job is int key && Slot(plan, key) >= 0 ? key : -1;
    }

    public static float Lockdown(Player p, HeistContractPlan plan)
    {
        int Get(uint id) => Bonus(p, plan, id);
        if (Get(Stat.HeistLockdownIsInstant) != 0) return 0;
        float flat = Get(Stat.HeistContractLockdownTimerPlus) + Get(Stat.HeistContractLockdownTimerPlusHalved) / 2f;
        float pct = Get(Stat.HeistContractLockdownTimerPlusPct) + Get(Stat.HeistContractLockdownTimerPlusPctHalved) / 2f;
        return Math.Clamp((20 + flat) * (100 + pct) / 100f, 0, 300);
    }

    public static float ChestAlert(Player p, HeistContractPlan plan, bool minor, int job)
    {
        int Get(uint id) => Bonus(p, plan, id);
        int avoid = Get(Stat.HeistContractAvoidAlarmChancePctOnOpenChest);
        if (job >= 0)
        {
            var skill = ClientTables.Table("HeistJobs")[job];
            if (skill.IntOrNull("Alarm_StatsKey") is int alarm) avoid += Get((uint)alarm + 1);
        }
        if (avoid > 0 && AreaRng(p).Next(100) < avoid) return 0;
        float karst = Math.Max(0, 100 + Get(Stat.HeistNpcKarstAlertLevelFromChestsPlusPctFinal)) / 100f;
        return Alert(p, plan, (minor ? 0.08f : 0.35f) * karst, Get(Stat.HeistContractAlertLevelFromChestsPlusPct));
    }

    public static float Alert(Player p, HeistContractPlan plan, float amount, int extraPct = 0)
    {
        if (amount <= 0) return amount;
        int Get(uint id) => Bonus(p, plan, id);
        float More(uint id) => Math.Max(0, 100 + Get(id)) / 100f;
        return amount * Math.Max(0, 100 + Get(Stat.HeistContractAlertLevelPlusPct) + extraPct) / 100f
            * More(Stat.HeistContractAlertLevelPlusPctFinal) * More(Stat.HeistNpcNenetAlertLevelPlusPctFinal)
            * More(Stat.HeistNpcVinderiAlertLevelPlusPctFinal) * More(Stat.HeistNpcTullinaAlertLevelPlusPctFinal);
    }
}
