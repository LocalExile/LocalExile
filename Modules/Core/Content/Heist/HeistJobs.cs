using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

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

    // The rogue need not be damageable. Only a real hit while working can
    // cost progress. The original order remains active so clearing the guards
    // lets the same hire finish without a second request or charge.
    // The rogue keeps working when hit. The client's HeistLockPick action adds
    // 2 s to its remaining time for each hit on the rogue, up to the full
    // time (0x141af5d10, on the rogue's Actor hit list +0x3e8, which S→C 0x1af
    // with hit data fires at 0x141e98098), and the bar falls with it
    // (0x1404cbeb0). heist_interruption_resistance_% is the chance that a hit
    // costs nothing (the same callback).
    internal sealed class Work(double duration, int avoid, Random random)
    {
        public const double Setback = 2;
        readonly ConcurrentQueue<uint> hits = new();
        public bool Started { get; private set; }
        public double Starts { get; private set; } = double.PositiveInfinity;
        public double Ends { get; private set; } = double.PositiveInfinity;

        public void Start(double now)
        {
            Starts = now;
            Ends = now + duration;
            Started = true;
        }

        // The roll is made here and a resisted hit is never shown, so the
        // client's rogue must not carry the stat (it would roll again).
        public void Contact(uint attacker, double at)
        {
            if (Started && at < Ends && (avoid <= 0 || random.Next(100) >= avoid)) hits.Enqueue(attacker);
        }

        // A one-off blow that opens the object (a ram): the job ends on it, whatever its own time.
        public void EndAt(double at) => Ends = at;

        public bool Next(out uint attacker) => hits.TryDequeue(out attacker);

        public void Lose(double now) => Ends = Math.Min(Ends + Setback, now + duration);
    }

    sealed class Order(Player leader, HeistContractPlan plan, byte hired, int job, int level, uint target,
        StateMachineData? states, int x, int y, Work work, Func<Player, Task> complete)
    {
        public readonly Player Leader = leader;
        public readonly HeistContractPlan Plan = plan;
        public readonly byte Hired = hired;
        public readonly int Job = job, Tier = level;
        public readonly uint Target = target;
        // The target's lock states (heist_lock_type, drill), for its animation.
        public readonly StateMachineData? States = states;
        public readonly int X = x, Y = y;
        public readonly Work Progress = work;
        public readonly Func<Player, Task> Complete = complete;
        public double BusyUntil;
        // A ram's run, which goes on past the job's end (Ram).
        public double RunsUntil;
        // Front is a ram's run-up spot (RunUp): the rogue walks only there, never up to the door.
        public bool RunUp;
        // Ram freed the closed door's blockage early so the charge could cross it; restore on abort.
        public bool FreedDoorway;
        public bool Complained;
        // The job is under way: the wing's hit observer (HeistWingGuards.Observe) sets it back.
        public bool Watch;
        // The rogue plays a HeistLockPick skill: the client shows the bar and sets it back on a hit.
        public bool Bar;
        public int Size, Tries;
        public (int X, int Y) Stand;
        // A chest's opening side: the cell before it that the rogue works from.
        public (int X, int Y)? Front;
        public double Retry = double.PositiveInfinity;
    }

    // Walk retry pacing for a rogue on its way to a job (Estimated, our own
    // choice): a new path every half second, a placement beside the player's
    // spot on the third walk, and the job dropped after the eighth.
    const double RetrySeconds = 0.5;
    const int PlaceOnTry = 3, MaxTries = 8;
    // Cells beyond the object's reach a rogue may still work it from when no
    // floor cell is in the reach itself (Estimated: about a player's arm).
    const int NearSlack = 3;

    // The client's HeistLockPick action (ActionTypes, 0x141af41c0) drives every
    // timed job: it reads the target's heist_lock_type, takes the job from that
    // HeistLockType row and times the work and the progress bar from it
    // (0x141af4920), so the skill only picks the rogue's animation. Every
    // rogue owns at least one skill of that action. The ram through a strength
    // door (OneShot) runs without the client's bar and its hit setback.
    static bool Channel(int effect) => SkillCatalog.ActionTypeId(effect) == "HeistLockPick";

    // DoorSmash: Tibbs/Huck's ram through a strength door.
    static readonly string[] OneShot = [DoorSmash];

    internal static bool IsJobSkill(int effect) =>
        Channel(effect) || ClientTables.TableOrNull("GrantedEffects")?.Row(effect)?.Text("Id") is { } id && OneShot.Contains(id);

    // The rogue's skills for each job, by exact GrantedEffects Id (Estimated:
    // HeistJobs has no skill column; the Art variants are the same job on
    // another rogue's rig). A rogue owning none of them plays any of its
    // HeistLockPick skills.
    static readonly string[][] JobArt =
    [
        ["HeistLockPick"], ["HeistLockPickSlideDoor", "HeistLockPickSlideDoorArt3"],
        ["HeistFindDoor", "HeistFindDoorArt2"], ["HeistSetupBarrel", "HeistSetupBarrelArt2"], ["HeistDisableMagic"],
        ["HeistDemolitionistTrapDisarm", "HeistDemolitionistTrapDisarmArt3"], ["HeistLockPickGround"], ["HeistDisableMagic"],
        ["HeistEngineerBlowtorch"],
    ];

    // Brute force on a strength door (lock type 1): the rogue rams through it (the user's retail check). Tibbs and
    // Huck both own HeistDoorSmash (MonsterVarieties), a NewNewShieldCharge whose charge_start_01/charge_01/
    // charge_end_01 clips are in both rigs. Every other object plays the job's plain HeistLockPick skill (JobArt).
    static string[]? LockArt(int type) => type == 1 ? [DoorSmash] : null;

    static (ushort Id, bool Channel, int Effect) JobSkill(Player p, SpawnedMonster ally, int job, StateMachineData? target)
    {
        var skills = SkillsFor(p);
        int type = target is { } states && states.TryGet("heist_lock_type", out int t) ? t : -1;
        foreach (string[]? art in (string[]?[])[LockArt(type), JobArt[job]])
            foreach (string name in art ?? [])
                foreach (var (effect, id) in ally.SkillIds)
                    if (skills.EffectId(effect) == name && IsJobSkill(effect)) return (id, Channel(effect), effect);
        foreach (var (effect, id) in ally.SkillIds)
            if (Channel(effect)) return (id, true, effect);
        return (0, false, -1);
    }
    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<uint, Order>> Orders = new();

    // The rogue's voice lines: HeistNPCDialogue rows by DialogueEvent and
    // HeistNPCs row, AudioNormal before the wing's alarm and AudioLoud after
    // it (the louder takes; an empty list falls back to the other), with the
    // row's chance (__col4) and the event's Timer as the rogue's cooldown for
    // it. The speaker is the rogue's ally NPCs row (NPCTextAudio.NPCs).
    // Estimated: which moment each event belongs to is read from its name and
    // lines. The JobLine order is the HeistJobs rows (Speed above).
    static readonly int[] JobLine = [20, 21, 24, 22, 28, 27, 23, 25, 29];
    internal const int EnterLine = 0, HitLine = 2, Alert65Line = 5, Alert90Line = 6, FinalRoomLine = 8,
        SideObjectLine = 9, AlarmLine = 10, AlarmEarlyLine = 11, BusyLine = 13, CombatStartLine = 14,
        CombatEndLine = 15, TargetLine = 30, SelectedLine = 31;
    const int VaultLine = 26, KarstRow = 0, GiannaRow = 7;
    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<(byte, int), double>> Spoken = new();

    internal static Task Say(Player p, HeistContractPlan plan, byte hired, uint id, int line) =>
        id == 0 ? Task.CompletedTask : Speak(p, hired, id, line, HeistWingGuards.Alarmed(p, plan));

    // A line from one of the wing's rogues, picked at random among those
    // standing with a row for the event (a contract has one; a Blueprint wing
    // can have several).
    internal static Task SayCrew(Player p, HeistContractPlan plan, int line, uint delayMs = 0)
    {
        var speakers = plan.Wing.Crew.Distinct().Where(hired => Has(hired, line))
            .Select(hired => (hired, Id: HeistWingGuards.CompanionId(p, plan, hired)))
            .Where(r => r.Id != 0 && p.Area.Monsters.TryGetValue(r.Id, out var ally) && !ally.Dead).ToArray();
        if (speakers.Length == 0) return Task.CompletedTask;
        var (who, id) = speakers[AreaRng(p).Next(speakers.Length)];
        return Speak(p, who, id, line, HeistWingGuards.Alarmed(p, plan), delayMs);
    }

    static bool Has(byte hired, int line) => Row(hired, line) is not null;

    static ClientRow? Row(byte hired, int line) => ClientTables.TableOrNull("HeistNPCDialogue")?.Cast<ClientRow?>()
        .FirstOrDefault(r => r!.Value.IntOrNull("DialogueEventKey") == line && r.Value.IntOrNull("HeistNPCsKey") == hired);

    // Object id 0 plays the line at no entity (the planning screen in the
    // Rogue Harbour, where the rogue is no companion).
    internal static async Task Speak(Player p, byte hired, uint id, int line, bool loud, uint delayMs = 0)
    {
        if (p.Closed || p.LeavingArea || Row(hired, line) is not { } row
            || ClientTables.TableOrNull("HeistNPCs")?.Row(hired)?.IntOrNull("Ally_NPCsKey") is not int npc) return;
        int[] normal = row.Ints("AudioNormal"), louder = row.Ints("AudioLoud");
        int[] takes = loud && louder.Length > 0 || normal.Length == 0 ? louder : normal;
        if (takes.Length == 0) return;
        var random = AreaRng(p);
        if (random.Next(100) >= (row.IntOrNull("__col4") ?? 100)) return;
        double now = AreaTime(p);
        var spoken = Spoken.GetOrCreateValue(p.Instance);
        if (spoken.TryGetValue((hired, line), out double until) && now < until) return;
        double timer = (ClientTables.TableOrNull("DialogueEvent")?.Row(line)?.IntOrNull("Timer") ?? 0) / 1000d;
        spoken[(hired, line)] = now + timer;
        int take = takes[random.Next(takes.Length)];
        await PlayerOf(p).Send(InstanceNpcs.TextAudio(id, (ushort)npc, (ushort)take, delayMs, mode: 1),
            $"Heist rogue {hired} says NPCTextAudio {take} (event {line}{(loud ? ", loud" : "")})");
    }

    // The job's line. Karst cracking a vault dial (a lock with no heist_door
    // state: HeistBarriers' VaultLockpicking) says VaultBreaking (26). Gianna
    // has no Deception (25) row; she says the Deception (35-37) or
    // Infiltration (39-41) lines of the wing's guards: Templar, Smuggler or
    // Cultist. Estimated: the area to guard mapping follows HeistWingGuards'
    // Faction (Military, Thug, Science); a Robot wing has no line of hers;
    // which of Deception and Infiltration plays is not known, so either.
    static int JobEvent(Player p, Order order)
    {
        if (order.Hired == KarstRow && order.Job == 0 && order.States is { } states
            && states.TryGet("heist_lock_type", out _) && !states.TryGet("heist_door", out _))
            return VaultLine;
        if (order.Hired == GiannaRow && order.Job == 7)
        {
            int? faction = ClientTables.Table("HeistAreas")[order.Plan.Biome].Text("Id") switch
            {
                "Bunker" or "Courts" or "Mansion" => 0,
                "Mines" or "Sewers" => 1,
                "Dungeon" or "Library" => 2,
                _ => null,
            };
            if (faction is int f) return (AreaRng(p).Next(2) == 0 ? 35 : 39) + f;
        }
        return JobLine[order.Job];
    }

    // The wing's hit observer reports every hostile hit on the rogue; only a
    // job under way loses time to it. A hit outside a job does nothing.
    // Runs under the combat lock: no allocation.
    internal static void Contact(InstanceState instance, uint id, uint attacker, double now)
    {
        if (Orders.TryGetValue(instance, out var orders) && orders.TryGetValue(id, out var order) && order.Watch)
            order.Progress.Contact(attacker, now);
    }

    public static void Clear()
    {
        HeistWingGuards.ReleaseObservers();
        Orders.Clear();
        Spoken.Clear();
    }

    internal static int NominalMs(int job, int timeMs, bool lockdown, Func<uint, int> get, bool securityDoor)
    {
        if (!lockdown) return timeMs;
        var skill = ClientTables.Table("HeistJobs")[job];
        if (skill.IntOrNull("Alert_StatsKey") is not int stat || get((uint)stat + 1) > 0) return timeMs;
        // Only outgoing Lockpicking doors have a measured 2.5x multiplier.
        // Retain the job table estimate for other timed tasks.
        double factor = securityDoor && job == 0 ? 2.5 : 1 + skill.Real("__col4");
        return (int)Math.Round(timeMs * factor);
    }

    // The client times the job bar itself (0x141eb0ee0): the job's speed stat,
    // then the rogue's job level against the HeistJobs row's coefficient, then
    // the contract's objective completion time, 0.1 s at least. Speeds divide
    // the time and negative ones multiply it. The base is the lockdown-adjusted
    // pick time (NominalMs). The client also scales by the target's level with a
    // coefficient that is 0 for every job, and reads the completion stat a second
    // time around the target, which we have no source for.
    internal static double Seconds(int job, int level, int timeMs, bool lockdown, Func<uint, int> get, bool securityDoor = false)
    {
        double seconds = Rate(NominalMs(job, timeMs, lockdown, get, securityDoor) / 1000d, get(Speed[job]));
        seconds /= 1 + (level - 1) * ClientTables.Table("HeistJobs")[job].Real("__col4");
        seconds = Rate(seconds, get(Stat.HeistContractObjectiveCompletionTimePlusPct));
        return Math.Clamp(seconds, 0.1, 30);
    }

    static double Rate(double seconds, int pct) => pct >= 0 ? seconds / (1 + pct / 100d) : seconds * (1 - pct / 100d);

    public static async Task Begin(Player p, HeistContractPlan plan, int job, uint target, int x, int y, int timeMs,
        bool lockdown, Func<Player, Task> complete, byte? specialist = null, StateMachineData? states = null,
        bool securityDoor = false)
    {
        int slot = specialist is byte npc ? plan.Wing.Crew.ToList().IndexOf(npc) : HeistCrew.Slot(plan, job);
        if (slot < 0 || (uint)job >= Speed.Length) return;
        byte hired = plan.Wing.Crew[slot];
        var instance = p.Instance;
        uint id = HeistWingGuards.CompanionId(p, plan, hired);
        if (id == 0 || !p.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead) return;
        var orders = Orders.GetOrCreateValue(instance);
        int tier = HeistTables.TryFindRogueJobSlot(hired, (byte)job, out _, out byte level) ? level : plan.Wing.Jobs[slot].Level;
        // The client's job level (0x141eb11f0): each stat counts from 0 up, and the sum has no cap.
        tier += Math.Max(0, HeistCrew.Bonus(p, plan, Stat.HeistJobLevelPlus, hired))
            + Math.Max(0, HeistCrew.Bonus(p, plan, HeistProgress.JobLevelStatFor((byte)job), hired));
        double seconds = Seconds(job, tier, timeMs, lockdown, key => HeistCrew.Bonus(p, plan, key, hired), securityDoor);
        int avoid = HeistCrew.Bonus(p, plan, Stat.HeistInterruptionResistancePct, hired);
        var order = new Order(p, plan, hired, job, tier, target, states, x, y, new Work(seconds, avoid, AreaRng(p)), complete);
        if (!orders.TryAdd(id, order))
        {
            await Say(p, plan, hired, id, BusyLine);
            return;
        }
        bool sent = false;
        try
        {
            sent = await SendWorldRecord(p, id, () =>
            {
                if (p.Instance != instance || p.LeavingArea || p.Closed || p.PlayerLife == 0 || ally.Dead) return null;
                double now = AreaTime(p);
                ally.LastTarget = null;
                ally.Aggro = false;
                order.Size = p.StationaryInteractionSize(target);
                order.Stand = p.Walk.Position(now);
                order.Front = states is null ? Front(p, target, order.Size) : null;
                if (SkillsFor(p).EffectId(JobSkill(p, ally, job, states).Effect) == DoorSmash)
                    order.RunUp = (order.Front = RunUp(p, ally, target, order) ?? order.Front) is not null;
                return Approach(p, id, ally, order, now);
            }, $"Heist rogue {hired} takes job {job} at ({x}, {y}) for {seconds:0.###}s");
        }
        finally { if (!sent) orders.TryRemove(id, out _); }
    }

    // The rogue walks up to the job's object and the timer starts on arrival,
    // at a floor cell in the object's reach. When the object's own body leaves
    // no cell in its reach, it stands where the player used the object from.
    // A search cut short walks part of the way and the next tick paths again
    // from there. A rogue on a blocked cell is first put on the nearest floor
    // cell; one beyond the follow's catch-up range (CatchUpRange), or still short
    // after the third walk, is put once beside the spot the player used the object
    // from, as the follow puts a far rogue beside the player.
    static byte[] Approach(Player p, uint id, SpawnedMonster ally, Order order, double now)
    {
        var from = ally.Walk.Position(now);
        ally.BusyUntil = order.BusyUntil = double.PositiveInfinity;
        order.Retry = now + RetrySeconds;
        int dx = from.X - order.Stand.X, dy = from.Y - order.Stand.Y;
        var place = HeistWingGuards.Unstick(p, ally, from)
            ?? (dx * dx + dy * dy > HeistWingGuards.CatchUpRange * HeistWingGuards.CatchUpRange || order.Tries == PlaceOnTry ? HeistWingGuards.RogueStand(p, ally, order.Stand) : null);
        if (place is { } cell && cell != from) return HeistWingGuards.PlaceRecord(id, ally, cell, now);
        (int X, int Y) to = from;
        double arrives = now;
        bool there = false;
        if (order.RunUp && order.Front is { } spot && Behind(ally, spot, (order.X, order.Y)) is { } back)
        {
            // Retail's rogue walks past his run-up spot and steps back onto it, so he stands facing the door
            // for the charge's wind-up (the user's retail video). The step back is the last walk he is sent.
            (_, to, arrives) = ally.Walk.Approach(back.X, back.Y, 0, now);
            if (to == back && Math.Abs(from.X - back.X) <= 1 && Math.Abs(from.Y - back.Y) <= 1)
            {
                (_, to, arrives) = ally.Walk.Approach(spot.X, spot.Y, 0, now);
                if (to == spot)
                {
                    order.Progress.Start(Math.Max(now, arrives));
                    ally.BusyUntil = order.BusyUntil = order.Progress.Ends;
                    return InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, p.MonsterOrderFlags);
                }
            }
            order.Retry = Math.Max(arrives, now + RetrySeconds);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, p.MonsterOrderFlags);
        }
        if (order.Front is { } front)
        {
            (_, to, arrives) = ally.Walk.Approach(front.X, front.Y, 1, now);
            there = ally.Walk.Floor(to.X, to.Y) && Math.Abs(to.X - front.X) <= 1 && Math.Abs(to.Y - front.Y) <= 1;
            // A walk to the run-up cut short goes on from where it ends at the next try. Falling back to the door
            // walked the server's rogue elsewhere than the walk the client was sent, so the client put him there
            // (the user's live check: he teleported to the run-up).
            if (!there && order.RunUp)
            {
                order.Retry = Math.Max(arrives, now + RetrySeconds);
                return InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, p.MonsterOrderFlags);
            }
        }
        if (!there)
        {
            (_, to, arrives) = ally.Walk.WalkUpTo(order.X, order.Y, order.Size, now);
            there = ally.Walk.Floor(to.X, to.Y) && PlayerWalk.InReach(to, (order.X, order.Y), order.Size, ally.Walk.Floor);
        }
        if (!there)
        {
            // An object with no floor cell in its exact reach (a chest or
            // door against a wall, a marker with no blocker) is still worked
            // from close by: the rogue walks as near as the floor allows
            // before it falls back to the player's spot, which left it
            // standing where it was.
            int near = order.Size + NearSlack;
            (_, to, arrives) = ally.Walk.Approach(order.X, order.Y, near, now);
            there = ally.Walk.Floor(to.X, to.Y) && Math.Abs(to.X - order.X) <= near && Math.Abs(to.Y - order.Y) <= near;
        }
        if (!there)
        {
            (_, to, arrives) = ally.Walk.Approach(order.Stand.X, order.Stand.Y, 2, now);
            there = ally.Walk.Floor(to.X, to.Y) && Math.Abs(to.X - order.Stand.X) <= 4 && Math.Abs(to.Y - order.Stand.Y) <= 4;
        }
        if (there) order.Progress.Start(Math.Max(now, arrives));
        else order.Retry = Math.Max(arrives, now + RetrySeconds);
        if (there) ally.BusyUntil = order.BusyUntil = order.Progress.Ends;
        return InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, p.MonsterOrderFlags);
    }

    // A chest opens on its front, the side its placement's rotation faces.
    // The rotation is the one the area sent the chest with: the Positioned
    // component of its create (x, y, rotation after the awake byte and an
    // empty var list). A Positioned object at rotation θ faces (sin θ, -cos θ),
    // the convention the rogue and monster facings use. The rogue stands
    // FrontGap cells beyond the chest's body on that side; a front off the
    // floor leaves the old walk up to any side.
    const int FrontGap = 2;

    static (int X, int Y)? Front(Player p, uint target, int size)
    {
        foreach (var (id, _, blob) in p.Area.Objects.SnapshotCreates())
        {
            if (id != target) continue;
            if (blob.Length < 14 || blob[1] != 0) return null;
            int x = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(2)), y = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(6));
            float rotation = BinaryPrimitives.ReadSingleLittleEndian(blob.AsSpan(10));
            if (!float.IsFinite(rotation)) return null;
            int reach = Math.Max(size, 1) + FrontGap;
            var front = ((int)Math.Round(x + reach * Math.Sin(rotation)), (int)Math.Round(y - reach * Math.Cos(rotation)));
            return p.Walk.Floor(front.Item1, front.Item2) ? front : null;
        }
        return null;
    }

    // Estimated: the ram starts from a run-up (the user's retail video: about 20 steps in front of the door, then the rogue
    // charges through it): RunUp cells beyond the door's body on the player's side, along the door's facing
    // ((sin θ, -cos θ) as Front), with floor all the way to the door. Shorter when the room has no such floor.
    const int RunUpCells = 20, RunUpLeast = 6;

    static (int X, int Y)? RunUp(Player p, SpawnedMonster ally, uint target, Order order)
    {
        (double X, double Y) axis = (order.Stand.X - order.X, order.Stand.Y - order.Y);
        foreach (var (id, _, blob) in p.Area.Objects.SnapshotCreates())
        {
            if (id != target || blob.Length < 14 || blob[1] != 0) continue;
            float rotation = BinaryPrimitives.ReadSingleLittleEndian(blob.AsSpan(10));
            if (!float.IsFinite(rotation)) break;
            (double X, double Y) facing = (Math.Sin(rotation), -Math.Cos(rotation));
            double side = facing.X * axis.X + facing.Y * axis.Y;
            if (Math.Abs(side) > 1e-6) axis = side > 0 ? facing : (-facing.X, -facing.Y);
            break;
        }
        double length = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y);
        if (length < 1e-6) return null;
        axis = (axis.X / length, axis.Y / length);
        int body = Math.Max(order.Size, 1);
        for (int run = RunUpCells; run >= RunUpLeast; run -= 2)
        {
            (int X, int Y) cell = ((int)Math.Round(order.X + axis.X * (body + run)), (int)Math.Round(order.Y + axis.Y * (body + run)));
            if (!ally.Walk.Floor(cell.X, cell.Y)) continue;
            int clear = 0;
            foreach (var step in ClientPathfinder.Line(cell, (order.X, order.Y)))
            {
                if (p.Barrier.Contains(step) || !ally.Walk.Floor(step.X, step.Y)) break;
                clear++;
            }
            if (clear >= run) return cell;
        }
        return null;
    }

    // The player can fight or move while the rogue works. Never hold a packet
    // handler or world lock for the duration of the walk or the job.
    public static async Task Tick(Player runner)
    {
        if (!Orders.TryGetValue(runner.Instance, out var orders) || orders.IsEmpty) return;
        double now = AreaTime(runner);
        foreach (var (id, order) in orders)
        {
            var p = order.Leader;
            bool stuck = false;
            if (!order.Progress.Started)
            {
                if (now < order.Retry) continue;
                stuck = ++order.Tries > MaxTries || p.Instance != runner.Instance || p.Closed || p.LeavingArea || p.PlayerLife == 0;
                if (!stuck && runner.Area.Monsters.TryGetValue(id, out var walker) && !walker.Dead)
                {
                    order.Retry = now + RetrySeconds;
                    await SendWorldRecord(runner, id, () => Approach(p, id, walker, order, AreaTime(runner)),
                        $"Heist rogue 0x{id:x} walks on to job {order.Job}");
                    continue;
                }
            }
            else if (!order.Watch && now < order.Progress.Starts) continue;
            // The rogue keeps working while the player fights or walks elsewhere in the
            // instance, as long as the player stays in the run (Estimated: retail rogues
            // finish a job without the player beside them).
            bool live = !stuck && p.Instance == runner.Instance && !p.Closed && !p.LeavingArea && p.PlayerLife != 0
                && p.Area.Objects.Has(order.Target);
            if (!runner.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead)
            {
                if (orders.TryRemove(id, out _))
                {
                    if (order.FreedDoorway) await HeistBarriers.RestoreDoorway(runner, order.Target);
                    if (order.Job == 4) await HeistBarriers.Working(runner, order.Target, false);
                }
                continue;
            }
            if (live && now < order.Progress.Ends)
            {
                if (!order.Watch)
                {
                    order.Watch = true;
                    HeistWingGuards.Observe(p, order.Plan, id, ally);
                    await JobState(runner, id, ally, order.Job, order.Tier);
                    order.Bar = await Act(runner, id, ally, order, now);
                    if (order.Job == 4) await HeistBarriers.Working(runner, order.Target, true);
                    await Say(p, order.Plan, order.Hired, id, JobEvent(p, order));
                }
                // The hit's 0x1af is what sets the client's action back, so the
                // timer loses the same 2 s only for a hit the client is shown:
                // the attacker must still be an Actor there. A rogue without a
                // job skill, or one ramming a door (no HeistLockPick action),
                // shows no action to set back: its hits are dropped.
                else
                    while (order.Progress.Next(out uint attacker))
                    {
                        if (!order.Bar || !runner.Area.Monsters.TryGetValue(attacker, out var source) || source.Dead) continue;
                        order.Progress.Lose(now);
                        // Estimated: once per job; the event has no Timer and a
                        // line per hit would talk over itself.
                        if (!order.Complained)
                        {
                            order.Complained = true;
                            await Say(p, order.Plan, order.Hired, id, HitLine);
                        }
                        var from = source.Walk.Position(now);
                        var to = ally.Walk.Position(now);
                        await SendWorldRecord(runner, attacker, InstanceProtocol.ActionHit(attacker, 0xffff, id,
                            flags: MonsterHitFlags(blocked: false, critical: false), angle: HitAngle(to.X - from.X, to.Y - from.Y)),
                            $"Heist rogue 0x{id:x} is hit: job {order.Job} ends in {order.Progress.Ends - now:0.00}s");
                    }
                // Synced after the hits, so a setback reaches the rogue's busy time
                // in the same tick and the follow cannot take it off the job.
                if (ally.BusyUntil == order.BusyUntil && order.BusyUntil != Math.Max(order.Progress.Ends, order.RunsUntil))
                    ally.BusyUntil = order.BusyUntil = Math.Max(order.Progress.Ends, order.RunsUntil);
                continue;
            }
            if (!orders.TryRemove(id, out _)) continue;
            if (ally.BusyUntil == order.BusyUntil)
            {
                ally.Aggro = true;
                ally.BusyUntil = order.RunsUntil > now ? order.RunsUntil : 0;
            }
            // The ram ends by itself.
            if (order.Bar) await SendWorldRecord(runner, id, InstanceProtocol.ActionEnded(id), $"Heist rogue 0x{id:x} ends job {order.Job}");
            if (order.Watch) await JobState(runner, id, ally, -1, -1);
            if (live) await order.Complete(p);
            if (order.FreedDoorway) await HeistBarriers.RestoreDoorway(runner, order.Target);
            // No client text exists for a rogue that cannot reach its job
            // (Estimated wording).
            // The order is gone, so the same object can be ordered again.
            if (stuck && !order.Progress.Started && p.Instance == runner.Instance && !p.Closed && !p.LeavingArea && p.PlayerLife != 0)
                await PlayerOf(p).Tell($"{ally.Variety?.Name} cannot reach the job.");
            if (order.Job == 4 && order.Watch) await HeistBarriers.Working(runner, order.Target, false);
        }
    }

    // True when the rogue plays a HeistLockPick skill (the client's bar); the ram returns false.
    static async Task<bool> Act(Player runner, uint id, SpawnedMonster ally, Order order, double now)
    {
        var (skill, channel, effect) = JobSkill(order.Leader, ally, order.Job, order.States);
        if (skill == 0) return false;
        var pos = ally.Walk.Position(now);
        if (SkillsFor(order.Leader).EffectId(effect) == DoorSmash) return await Ram(runner, id, ally, order, skill, pos, now);
        bool sent = await SendWorldRecord(runner, id, () => InstanceProtocol.ActionStarted(id, pos.X, pos.Y,
            order.X, order.Y, skill, ally.NextSequence(), 0x0800, order.Target),
            $"Heist rogue 0x{id:x} works job {order.Job} with skill 0x{skill:x}");
        return sent && channel;
    }

    const string DoorSmash = "HeistDoorSmash";
    // A lockstep client starts a monster's charge this much after its order (s; MonsterSkills.ChargeStartDelay).
    const double RamStartDelay = .085;

    // How far the ram runs on past the door's centre (cells; the user's retail check: the rogue runs through it).
    const int RamThrough = 8;

    // The ram (NewNewShieldCharge): the client runs the charge as a walk at the rogue's movement speed and drops a
    // charge whose straight line meets terrain or a closed door (MonsterSkills.Charge). So the doorway frees as the
    // charge starts and the rogue runs through it; the job ends, and the door breaks, as he reaches the door.
    // Without a free doorway (or floor past it) he stops at its face.
    // Cells the rogue walks past his run-up spot before stepping back onto it facing the door (Estimated).
    const int StepBack = 3;

    static (int X, int Y)? Behind(SpawnedMonster ally, (int X, int Y) spot, (int X, int Y) door)
    {
        double dx = spot.X - door.X, dy = spot.Y - door.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-6) return null;
        (int X, int Y) back = ((int)Math.Round(spot.X + dx / length * StepBack), (int)Math.Round(spot.Y + dy / length * StepBack));
        foreach (var cell in ClientPathfinder.Line(spot, back))
            if (!ally.Walk.Floor(cell.X, cell.Y)) return null;
        return back;
    }

    // The charge's wind-up (the .act's ChargeStart, charge_start_01) plays standing before the run, as in retail;
    // NewNewShieldCharge alone starts running at once. Animation.dat row 111 is ChargeStart.
    const byte ChargeStartAnimation = 111;
    const double WindUpFallback = 2.0, WindUpSlack = .05;

    static async Task<bool> Ram(Player runner, uint id, SpawnedMonster ally, Order order, ushort skill, (int X, int Y) pos, double now)
    {
        (int X, int Y) door = (order.X, order.Y);
        double toDoor = Math.Sqrt((door.X - pos.X) * (door.X - pos.X) + (door.Y - pos.Y) * (door.Y - pos.Y));
        bool through = toDoor >= 1 && await HeistBarriers.FreeDoorway(runner, order.Target);
        order.FreedDoorway = through;
        (int X, int Y) aim = door;
        if (through)
        {
            double scale = (toDoor + RamThrough) / toDoor;
            aim = ((int)Math.Round(pos.X + (door.X - pos.X) * scale), (int)Math.Round(pos.Y + (door.Y - pos.Y) * scale));
        }
        var stop = pos;
        foreach (var cell in ClientPathfinder.Line(pos, aim))
        {
            if (cell == pos) continue;
            if (runner.Barrier.Contains(cell) || !ally.Walk.Floor(cell.X, cell.Y)) break;
            stop = cell;
        }
        if (stop == pos)
        {
            if (through)
            {
                await HeistBarriers.RestoreDoorway(runner, order.Target);
                order.FreedDoorway = false;
            }
            Console.WriteLine($"[gateway] Heist rogue 0x{id:x} has no run to job {order.Job} from ({pos.X}, {pos.Y})");
            order.Progress.EndAt(now);
            return false;
        }
        double windUp = (HeistAnimations.ClipMs(ally.Variety?.AnimatedObject, "charge_start_01") ?? WindUpFallback * 1000) / 1000.0;
        bool sent = await SendWorldRecord(runner, id, () => InstanceProtocol.ActorAnimation(id, (float)windUp, ChargeStartAnimation),
            $"Heist rogue 0x{id:x} winds up job {order.Job} for {windUp:0.##}s");
        if (!sent)
        {
            if (through)
            {
                await HeistBarriers.RestoreDoorway(runner, order.Target);
                order.FreedDoorway = false;
            }
            return false;
        }
        windUp += WindUpSlack;
        var instance = runner.Instance;
        SendAfter(runner, windUp, () => SendWorldRecord(runner, id, () =>
            runner.Instance != instance || runner.LeavingArea || runner.Closed || ally.Dead
            || !Orders.TryGetValue(instance, out var active) || !active.TryGetValue(id, out var cur) || !ReferenceEquals(cur, order)
                ? null
                : InstanceProtocol.ActionStarted(id, pos.X, pos.Y, stop.X, stop.Y, skill, ally.NextSequence(), 0x0800),
            $"Heist rogue 0x{id:x} rams job {order.Job} with skill 0x{skill:x} from ({pos.X}, {pos.Y}) to ({stop.X}, {stop.Y})"
            + (through ? ", through the doorway" : "")));
        double runsFrom = now + windUp + (runner.Connection.LockstepClient ? RamStartDelay : 0);
        ally.Walk.Charge(stop.X, stop.Y, Math.Max(Math.Abs(stop.X - pos.X), Math.Abs(stop.Y - pos.Y)) + 1, runsFrom);
        ally.Walk.ChargesThrough = true;
        double arrives = Math.Max(ally.Walk.ArrivesAt, runsFrom);
        double run = Math.Sqrt((stop.X - pos.X) * (stop.X - pos.X) + (stop.Y - pos.Y) * (stop.Y - pos.Y));
        // The door breaks as the run reaches its face (its body's half-size before the centre), not at the run's end.
        double hits = Math.Clamp((toDoor - Math.Max(order.Size, 1) / 2.0) / Math.Max(run, 1), 0, 1);
        order.Progress.EndAt(runsFrom + (arrives - runsFrom) * hits);
        // The job ends mid-run: the rogue stays busy (no follow walk cutting the charge) until the run is over.
        order.RunsUntil = arrives;
        return false;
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
