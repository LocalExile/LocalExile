using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

/// <summary>The owner's hired rogues, including their equipment and job perks, travel
/// with the signed mission. Guests and a replacement instance runner see the same stats.</summary>
static class HeistCrew
{
    const string Key = "Heist.crew";
    static readonly JsonSerializerOptions Json = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
    static readonly ConditionalWeakTable<MapDevice.Run, Dictionary<byte, Dictionary<uint, int>>> Stats = new();

    // HeistNPCStats.__col4 selects wing effects. Resolve the referenced Stats.dat names
    // in this build, keeping player/ally combat effects out of the terrain lists.
    static readonly Lazy<HashSet<uint>> WingStats = new(() => ClientTables.Table("HeistNPCStats")
        .Where(r => r.Int("__col4") != 0)
        .Select(r => Stat.Of(ClientTables.Table("Stats")[r.Int("StatsKey")].Text("Id")!))
        .Where(key => key is > 0 and < StatCatalog.FirstServerId).ToHashSet());

    /// <param name="contract">The contract's own stats; "Rogue Perks are doubled" scales the perks.</param>
    public static HeistLayout.Rogue[] Capture(Player p, HeistContractPlan plan, Dictionary<string, string> ticket,
        IReadOnlyDictionary<uint, int>? contract = null)
    {
        var hired = plan.Wings.SelectMany(w => w.Wing.Crew).Distinct().ToArray();
        var crew = Capture(p, hired, ticket, contract);
        return hired.Select(row => new HeistLayout.Rogue(row, crew.TryGetValue(row, out var stats)
            ? stats.Where(s => s.Value != 0 && WingStats.Value.Contains(s.Key)).OrderBy(s => s.Key).ToDictionary()
            : new Dictionary<uint, int>())).ToArray();
    }

    public static Dictionary<byte, Dictionary<uint, int>> Capture(Player p, IEnumerable<byte> hired,
        Dictionary<string, string> ticket, IReadOnlyDictionary<uint, int>? contract = null)
    {
        var crew = new Dictionary<byte, Dictionary<uint, int>>();
        var perks = ClientTables.Table("HeistNPCStats");
        var progress = HeistProgress.Load(p);
        // As the client (0x141eb3ad0), in float: each perk is scaled, then cut to a whole number. Rogue gear is not.
        float effect = (contract?.GetValueOrDefault(Stat.MapHeistNpcPerksEffectPlusPctFinal) ?? 0) / 100f + 1f;
        foreach (byte rogue in hired)
        {
            if (rogue >= InstanceHeist.RogueCount) continue;
            var items = ItemsOf(p).Items((byte)(HeistTables.FirstNpcEquipmentRow + rogue));
            var bonus = ItemModStats.Sum(items.Select(i => i.Item), ItemsFor(p).Mods);
            var npc = ClientTables.Table("HeistNPCs")[rogue];
            int skill = PerkLevel(p, progress, rogue, npc.IntOrNull("HeistJobsKey"));
            var keys = npc.Ints("HeistNPCStatsKeys");
            var add = npc.Reals("StatValues");
            var perLevel = npc.Reals("StatValues2");
            for (int i = 0; i < keys.Length; i++)
            {
                uint stat = (uint)perks[keys[i]].Int("StatsKey") + 1;
                int perk = (int)((skill * (float)perLevel[i] + (float)add[i]) * effect);
                bonus[stat] = bonus.GetValueOrDefault(stat) + perk;
            }
            crew[rogue] = bonus;
        }
        ticket[Key] = JsonSerializer.Serialize(crew, Json);
        return crew;
    }

    // As the client (0x141eb3ad0): a rogue with a main job scales the perk with
    // that job's level; one without (Huck) uses the highest of its jobs, at least 1.
    static int PerkLevel(Player p, HeistProgress.ProgressData progress, byte rogue, int? mainJob)
    {
        if (mainJob is int job) return HeistProgress.EffectiveJobLevel(p, progress, rogue, (byte)job);
        int level = 1;
        foreach (byte j in HeistTables.Rogues[rogue].Jobs)
            level = Math.Max(level, HeistProgress.EffectiveJobLevel(p, progress, rogue, j));
        return level;
    }

    public static int Bonus(Player p, HeistContractPlan plan, uint stat, byte? only = null)
    {
        if (MapRunOf(p) is not { } run) return 0;
        int total = run.Mods.Get(stat);
        var stats = Snapshot(run);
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

    internal static Dictionary<byte, Dictionary<uint, int>> Snapshot(MapDevice.Run run) =>
        Stats.GetValue(run, r => r.ContentData?.GetValueOrDefault(Key) is { } data
            ? JsonSerializer.Deserialize<Dictionary<byte, Dictionary<uint, int>>>(data, Json) ?? [] : []);

    // The two recipient flags are inferred from HeistNPCStats: __col1 covers
    // flask charges and player/minion regeneration, __col3 covers the rogue's
    // weapon and level. Both include flat damage and the conditional affixes.
    static readonly Lazy<Dictionary<uint, (bool Player, bool Rogue)>> Recipients = new(() =>
        ClientTables.Table("HeistNPCStats").Where(r => r.Int("__col1") != 0 || r.Int("__col3") != 0)
            .ToDictionary(r => (uint)r.Int("StatsKey") + 1, r => (r.Int("__col1") != 0, r.Int("__col3") != 0)));

    // Project the signed equipment once on entry or lockdown. A player's
    // bonuses combine distinct hires. A rogue only gets their own equipment.
    public static Dictionary<uint, int> Combat(Player p, HeistContractPlan plan, bool escaping, byte? hired = null) =>
        MapRunOf(p) is { } run ? Combat(run, plan.Wing.Crew.Distinct(), escaping, hired) : [];

    // No infiltration or escape in an Atlas map. Keep both sets of Heist-only conditions off.
    public static Dictionary<uint, int> Combat(MapDevice.Run run, IEnumerable<byte> crew, bool? escaping, byte? hired = null)
    {
        var result = new Dictionary<uint, int>();
        var snapshot = Snapshot(run);
        foreach (byte rogue in crew)
        {
            if (hired.HasValue && rogue != hired || !snapshot.TryGetValue(rogue, out var source)) continue;
            foreach (var (key, amount) in source)
            {
                if (amount == 0 || !Recipients.Value.TryGetValue(key, out var scope)
                    || !(hired.HasValue ? scope.Rogue : scope.Player)) continue;
                void Add(uint id) => result[id] = result.GetValueOrDefault(id) + amount;
                void Both(uint player, uint minion)
                {
                    Add(player);
                    if (!hired.HasValue) Add(minion);
                }
                switch (key)
                {
                    case Stat.PlayerAndMinionGlobalMinimumAddedPhysicalDamage:
                        Both(Stat.GlobalMinimumAddedPhysicalDamage, Stat.MinionGlobalMinimumAddedPhysicalDamage); break;
                    case Stat.PlayerAndMinionGlobalMaximumAddedPhysicalDamage:
                        Both(Stat.GlobalMaximumAddedPhysicalDamage, Stat.MinionGlobalMaximumAddedPhysicalDamage); break;
                    case Stat.PlayerAndMinionGlobalMinimumAddedFireDamage:
                        Both(Stat.GlobalMinimumAddedFireDamage, Stat.MinionGlobalMinimumAddedFireDamage); break;
                    case Stat.PlayerAndMinionGlobalMaximumAddedFireDamage:
                        Both(Stat.GlobalMaximumAddedFireDamage, Stat.MinionGlobalMaximumAddedFireDamage); break;
                    case Stat.PlayerAndMinionGlobalMinimumAddedColdDamage:
                        Both(Stat.GlobalMinimumAddedColdDamage, Stat.MinionGlobalMinimumAddedColdDamage); break;
                    case Stat.PlayerAndMinionGlobalMaximumAddedColdDamage:
                        Both(Stat.GlobalMaximumAddedColdDamage, Stat.MinionGlobalMaximumAddedColdDamage); break;
                    case Stat.PlayerAndMinionGlobalMinimumAddedLightningDamage:
                        Both(Stat.GlobalMinimumAddedLightningDamage, Stat.MinionGlobalMinimumAddedLightningDamage); break;
                    case Stat.PlayerAndMinionGlobalMaximumAddedLightningDamage:
                        Both(Stat.GlobalMaximumAddedLightningDamage, Stat.MinionGlobalMaximumAddedLightningDamage); break;
                    case Stat.PlayerAndMinionLifeRegenerationRatePerMinutePct:
                        Both(Stat.LifeRegenerationRatePerMinutePct, Stat.MinionLifeRegenerationRatePerMinutePct); break;
                    case Stat.PlayerAndMinionManaRegenerationRatePlusPct: Add(Stat.ManaRegenerationRatePlusPct); break;
                    case Stat.DamagePlusPctWhileNotEscapingHeist when escaping == false: Add(Stat.DamagePlusPct); break;
                    case Stat.CriticalStrikeChancePlusPctWhileNotEscapingHeist when escaping == false: Add(Stat.CriticalStrikeChancePlusPct); break;
                    case Stat.CriticalStrikeMultiplierPlusWhileNotEscapingHeist when escaping == false: Add(Stat.BaseCriticalStrikeMultiplierPlus); break;
                    case Stat.MovementSpeedPlusPctWhileNotEscapingHeist when escaping == false: Add(Stat.BaseMovementVelocityPlusPct); break;
                    case Stat.DamagePlusPct or Stat.SpellDamagePlusPct or Stat.MeleeDamagePlusPct or Stat.ProjectileAttackDamagePlusPct
                        or Stat.ChargesGainedPlusPct or Stat.CriticalStrikeChancePlusPct or Stat.DamageVsEnemiesOnFullLifePlusPct:
                        Add(key);
                        break;
                }
            }
        }
        return result;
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

    public static float Lockdown(Player p, HeistContractPlan plan) => Countdown(id => Bonus(p, plan, id));

    // Estimated from poewiki ("Heist": "The default time before lockdown is 22
    // seconds"); HeistConstants holds XP and pricing only. Most contract modifiers
    // add 4 to 7% through heist_contract_lockdown_timer_+%; six at about 6% reach about 30 s.
    internal const float BaseLockdownSeconds = 22;

    internal static float Countdown(Func<uint, int> get)
    {
        if (get(Stat.HeistLockdownIsInstant) != 0) return 0;
        // Both flat stats use milliseconds. The equipment variants additionally
        // halve their stored value (milliseconds_to_seconds_halved).
        float flat = get(Stat.HeistContractLockdownTimerPlus) / 1000f + get(Stat.HeistContractLockdownTimerPlusHalved) / 2000f;
        float pct = get(Stat.HeistContractLockdownTimerPlusPct) + get(Stat.HeistContractLockdownTimerPlusPctHalved) / 2f;
        return Math.Clamp((BaseLockdownSeconds + flat) * (100 + pct) / 100f, 0, 300);
    }

    // Matches the client's hover preview (0x140c95ee0): HeistChests.Weight is the
    // alert in thousandths of the bar and Karst's bonus applies only to reward-room
    // chests (HeistChestTypesKey 1).
    public static float ChestAlert(Player p, HeistContractPlan plan, int weight, int kind, int job)
    {
        int Get(uint id) => Bonus(p, plan, id);
        int avoid = Get(Stat.HeistContractAvoidAlarmChancePctOnOpenChest);
        if (job >= 0)
        {
            var skill = ClientTables.Table("HeistJobs")[job];
            if (skill.IntOrNull("Alarm_StatsKey") is int alarm) avoid += Get((uint)alarm + 1);
        }
        if (avoid > 0 && AreaRng(p).Next(100) < avoid) return 0;
        float karst = kind == 1 ? Math.Max(0, 100 + Get(Stat.HeistNpcKarstAlertLevelFromChestsPlusPctFinal)) / 100f : 1;
        return Alert(p, plan, weight / 1000f * karst, Get(Stat.HeistContractAlertLevelFromChestsPlusPct));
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
