using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

static class HeistJobs
{
    static readonly uint[] Speed =
    [
        Stat.HeistJobLockpickingSpeedPlusPct, Stat.HeistJobBruteForceSpeedPlusPct,
        Stat.HeistJobPerceptionSpeedPlusPct, Stat.HeistJobDemolitionSpeedPlusPct,
        Stat.HeistJobCounterThaumaturgySpeedPlusPct, Stat.HeistJobTrapDisarmamentSpeedPlusPct,
        Stat.HeistJobAgilitySpeedPlusPct, Stat.HeistJobDeceptionSpeedPlusPct, Stat.HeistJobEngineeringSpeedPlusPct,
    ];

    sealed class Order(Player leader, int wing, int job, int level, uint target, double duration, Func<Player, Task> complete)
    {
        public readonly Player Leader = leader;
        public readonly int Wing = wing, Job = job, Tier = level;
        public readonly uint Target = target;
        public readonly double Duration = duration;
        public readonly Func<Player, Task> Complete = complete;
        public double Starts = double.PositiveInfinity;
        public double Ends => Starts + Duration;
        public bool Working;
    }
    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<uint, Order>> Orders = new();

    internal static double Seconds(int job, int timeMs, bool lockdown, Func<uint, int> get)
    {
        // Both the contract and equipment descriptions say job speed. They
        // modify the rate, including a negative roll on a slower contract.
        int speed = get(Stat.HeistContractObjectiveCompletionTimePlusPct) + get(Speed[job]);
        double seconds = timeMs / 1000d * 100 / Math.Max(10, 100 + speed);
        if (lockdown)
        {
            // Only the five timed jobs have an of Aplomb stat. The 0.25
            // coefficient in their job rows is our estimate of the penalty.
            var skill = ClientTables.Table("HeistJobs")[job];
            if (skill.IntOrNull("Alert_StatsKey") is int stat && get((uint)stat + 1) <= 0)
                seconds *= 1 + skill.Real("__col4");
        }
        return Math.Clamp(seconds, 0.1, 30);
    }

    public static async Task Begin(Player p, HeistContractPlan plan, int job, uint target, int x, int y, int timeMs,
        bool lockdown, Func<Player, Task> complete, byte? specialist = null)
    {
        int slot = specialist is byte npc ? plan.Wing.Crew.ToList().IndexOf(npc) : HeistCrew.Slot(plan, job);
        if (slot < 0 || (uint)job >= Speed.Length) return;
        byte hired = plan.Wing.Crew[slot];
        var instance = p.Instance;
        uint id = HeistWingGuards.CompanionId(p, plan, hired);
        if (id == 0 || !p.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead) return;
        var orders = Orders.GetOrCreateValue(instance);
        double seconds = Seconds(job, timeMs, lockdown, key => HeistCrew.Bonus(p, plan, key, hired));
        int tier = HeistTables.TryFindRogueJobSlot(hired, (byte)job, out _, out byte level) ? level : plan.Wing.Jobs[slot].Level;
        int bonus = HeistCrew.Bonus(p, plan, Stat.HeistJobLevelPlus, hired)
            + HeistCrew.Bonus(p, plan, HeistProgress.JobLevelStatFor((byte)job), hired);
        tier = Math.Clamp(tier + Math.Clamp(bonus, 0, 2), 1, 6);
        var order = new Order(p, plan.WingIndex, job, tier, target, seconds, complete);
        if (!orders.TryAdd(id, order)) return;
        bool sent = false;
        try
        {
            sent = await SendWorldRecord(p, id, () =>
            {
                if (p.Instance != instance || p.LeavingArea || p.Closed || p.PlayerLife == 0 || ally.Dead) return null;
                double now = AreaTime(p);
                var at = p.Walk.Position(now);
                var from = ally.Walk.Position(now);
                ally.LastTarget = null;
                ally.Aggro = false;
                var to = ally.Walk.Order(at.X, at.Y, now);
                bool jump = ally.Walk.ArrivesAt > now + 2 || Math.Abs(to.X - x) > 20 || Math.Abs(to.Y - y) > 20;
                order.Starts = jump ? now : Math.Max(now, ally.Walk.ArrivesAt);
                ally.BusyUntil = order.Ends;
                if (!jump) return InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, p.MonsterOrderFlags);
                ally.Walk.Teleport(at.X, at.Y, now);
                return InstanceProtocol.Teleport(id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ);
            }, $"Heist rogue {hired} takes job {job} at ({x}, {y}) for {seconds:0.###}s");
        }
        finally { if (!sent) orders.TryRemove(id, out _); }
    }

    // The player can fight or move while the rogue works. Never hold a packet
    // handler or world lock for the duration of the walk or the job.
    public static async Task Tick(Player runner)
    {
        if (!Orders.TryGetValue(runner.Instance, out var orders) || orders.IsEmpty) return;
        double now = AreaTime(runner);
        foreach (var (id, order) in orders)
        {
            if (now < order.Starts) continue;
            var p = order.Leader;
            bool live = p.Instance == runner.Instance && !p.Closed && !p.LeavingArea && p.PlayerLife != 0
                && HeistTrip.WingAt(p)?.WingIndex == order.Wing && p.Area.Objects.Has(order.Target);
            if (!runner.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead)
            {
                orders.TryRemove(id, out _);
                continue;
            }
            if (live && now < order.Ends)
            {
                if (!order.Working)
                {
                    order.Working = true;
                    await JobState(runner, id, ally, order.Job, order.Tier);
                    string? skill = ClientTables.Table("HeistJobs")[order.Job].Text("Name");
                    await PlayerOf(p).Tell($"{ally.Variety?.Name} is performing {skill}.");
                }
                continue;
            }
            if (!orders.TryRemove(id, out _)) continue;
            if (ally.BusyUntil == order.Ends)
            {
                ally.Aggro = true;
                ally.BusyUntil = 0;
            }
            if (order.Working) await JobState(runner, id, ally, -1, -1);
            if (live) await order.Complete(p);
        }
    }

    // A hot reload discards completion delegates. Release the job animation
    // and let the party retry the unopened target without spending a charge.
    public static Task Recover(Player p, uint id, SpawnedMonster ally)
    {
        if (ally.States is not { } states || !states.TryGet("current_job_level", out int tier) || tier <= 0
            || Orders.TryGetValue(p.Instance, out var orders) && orders.ContainsKey(id)) return Task.CompletedTask;
        ally.BusyUntil = 0;
        ally.Aggro = true;
        return JobState(p, id, ally, -1, -1);
    }

    static async Task JobState(Player p, uint id, SpawnedMonster ally, int job, int tier)
    {
        int index = ally.Variety?.ComponentsOrBase.ToList().IndexOf("StateMachine") ?? -1;
        if (index < 0 || (ally.States ?? ally.Variety?.StateMachine) is not { } states) return;
        states = states.Set("current_job_index", job).Set("current_job_level", tier);
        ally.States = states;
        if (p.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            p.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = states } };
        await SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, (byte)index, states), $"Heist rogue 0x{id:x} job {job} tier {tier}");
    }
}
