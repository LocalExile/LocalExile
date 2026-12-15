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

        // A single-clip skill that opens the object on its hit, swung at now and again every length (s): the job
        // ends on the hit nearest its own time (at least the first), so the object gives way under the rogue's blow.
        public void EndOnHit(double now, double impact, double length)
        {
            double left = Ends - now - impact;
            Ends = now + impact + (left <= 0 ? 0 : Math.Round(left / length, MidpointRounding.AwayFromZero) * length);
        }

        // A single clip without a known hit (Tullina's flip through a laser grid, a vent climb) must play out:
        // the job ends with the clip, never before it, or the rogue's next order cuts the clip short.
        public void EndAfter(double until) => Ends = Math.Max(Ends, until);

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
        public bool Complained;
        // The job is under way: the wing's hit observer (HeistWingGuards.Observe) sets it back.
        public bool Watch;
        // The rogue plays a HeistLockPick skill: the client shows the bar and sets it back on a hit.
        public bool Bar;
        public int Size, Tries;
        public (int X, int Y) Stand;
        // A chest's opening side: the cell before it that the rogue works from.
        public (int X, int Y)? Front;
        // A single-clip skill with a known hit (HeistAnimations.ImpactSeconds): its clip length, and when the
        // rogue swings it next while the job lasts.
        public double? Swing;
        public double NextSwing = double.PositiveInfinity;
        public double Retry = double.PositiveInfinity;
        // Demolition (job 3): the barrel the rogue sets down, when and where, and the stage after the arming
        // (0 arming, 1 stepping aside, 2 shielded until the blast, 3 blown).
        public uint Barrel;
        public (int X, int Y) BarrelAt;
        public double PlaceAt = double.PositiveInfinity, StageAt;
        public int Stage;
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
    // rogue owns at least one skill of that action. A few objects play one of
    // the rogue's own single-clip skills instead (OneShot): those run without
    // the client's bar and its hit setback.
    static bool Channel(int effect) => SkillCatalog.ActionTypeId(effect) == "HeistLockPick";

    // Tibbs' smash, Isla/Vinderi/Huck's bridge mortar, Tullina/Karst's climbs
    // into a vent and Tullina's run through a laser grid.
    // Detonator: Tibbs/Vinderi/Huck's shield before their barrel blows (Demolition).
    // DoorSmash: Tibbs/Huck's ram through a strength door.
    static readonly string[] OneShot = ["EAAHeistTibbsSmash", "MMSHeistEngineerBridgeMortar",
        "EASHeistAgilityClimbUp", "EASHeistAgilityClimbInFloor", "EASTullinaFlippyFlip", Detonator, DoorSmash];
    const string Detonator = "EGHeistDemolitionistBarrelDetonate";

    internal static bool IsJobSkill(int effect) =>
        Channel(effect) || ClientTables.TableOrNull("GrantedEffects")?.Row(effect)?.Text("Id") is { } id && OneShot.Contains(id);

    // Combat skills that a job plays as a single clip. The rogue already owns them in its combat kit
    // (HeistWingGuards.CombatKit), so they are not job skills to grant a second time.
    static readonly string[] KitArt = ["HeistTibbsMelee2"];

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

    // The skills an object's HeistLockType row (and, for Blowtorch, its drill
    // state) plays before its job's JobArt; the lock types missing here use
    // JobArt alone.
    // Estimated: no client column links a lock type to a skill. BruteForceSmash
    // (Strength_SmashMarker) takes Tibbs' ground slam, read from the name.
    // BruteForceCharge (Door_NPCStrength) takes HeistDoorSmash, the only
    // charge both Tibbs and Huck own (Ram); a rogue without it punches. Its
    // door is not pickable (Door_NPCStrength.ot extends Door_NPCBase, not
    // Door_NPCPickableBase), so HeistLockPick plays nothing on it.
    // Blowtorch's drill state: 0 (engineer door) the blowtorch, 1 (vault
    // dial) the drill, 2 (turret panel) the laser, the last one a guess.
    // A vent entrance (Agility, ventin_npccatburglar.ot) animates by its
    // wall_vent state; the rogue plays the matching climb from its .act:
    // climb_in_vent_01 (Hide) into a wall vent, submerge_vent_ground_01
    // (GlacialHammer) into a floor vent. An Agility door (Door_NPCCatburglar,
    // no ventrance state) is a wall vent too: its tiles are
    // thickwall_*catburglarin/out with npcdoorcatburglar.ao, so it takes the
    // wall climb. A laser grid (AgilityLaserGridMarker, laser_grid state) takes
    // Tullina's EASTullinaFlippyFlip (SpellProjectileChaos, lazer_ruckus_01).
    // Without these both fell back to HeistLockPickGround, whose art 1
    // (BarrageStart) Tullina's .act does not have, so nothing played.
    static string[]? LockArt(int type, int drill, int wallVent, bool laser, bool door) => type switch
    {
        6 when wallVent >= 0 => [wallVent == 0 ? "EASHeistAgilityClimbInFloor" : "EASHeistAgilityClimbUp"],
        6 when laser => ["EASTullinaFlippyFlip"],
        6 when door => ["EASHeistAgilityClimbUp"],
        8 => drill switch
        {
            1 => ["HeistEngineerDrill", "HeistEngineerDrillArt4"],
            2 => ["HeistEngineerLaser", "HeistEngineerLaserArt5"],
            _ => ["HeistEngineerBlowtorch"],
        },
        // Brute force on a strength door: the rogue rams through it (the user's retail check). Tibbs and Huck
        // both own HeistDoorSmash (MonsterVarieties), a NewNewShieldCharge whose charge_start_01/charge_01/
        // charge_end_01 clips are in both rigs. A rogue without it punches (Tibbs' HeistTibbsMelee2) or slams.
        1 => [DoorSmash, "HeistTibbsMelee2", "EAAHeistTibbsSmash"],
        11 => ["EAAHeistTibbsSmash"],
        12 => ["HeistLockPickSlideDoor", "HeistLockPickSlideDoorArt3"],
        13 => ["MMSHeistEngineerBridgeMortar"],
        _ => null,
    };

    static (ushort Id, bool Channel, int Effect) JobSkill(Player p, SpawnedMonster ally, int job, StateMachineData? target)
    {
        var skills = SkillsFor(p);
        int type = -1, drill = -1, wallVent = -1;
        bool laser = false, door = false;
        if (target is { } states)
        {
            if (!states.TryGet("heist_lock_type", out type)) type = -1;
            if (!states.TryGet("drill", out drill)) drill = -1;
            if (!states.TryGet("ventrance", out _) || !states.TryGet("wall_vent", out wallVent)) wallVent = -1;
            laser = states.TryGet("laser_grid", out _);
            door = states.TryGet("heist_door", out _);
        }
        // A chest (no states): retail's Tibbs slams his weapon down on it, not the lift of his HeistLockPick channel
        // (str_door_*). Only a rogue whose slam hit HeistAnimations knows takes it, so the chest opens on the blow.
        string[]? chest = target is null && job == 1
            && HeistAnimations.ImpactSeconds(ally.Variety?.AnimatedObject, "EAAHeistTibbsSmash", 0) is not null
            ? ["EAAHeistTibbsSmash"] : null;
        foreach (string[]? art in (string[]?[])[chest, LockArt(type, drill, wallVent, laser, door), JobArt[job]])
            foreach (string name in art ?? [])
                foreach (var (effect, id) in ally.SkillIds)
                    if (skills.EffectId(effect) == name && (IsJobSkill(effect) || KitArt.Contains(name))) return (id, Channel(effect), effect);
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
        CombatEndLine = 15, ExitLine = 19, TargetLine = 30, SelectedLine = 31;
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
                if (orders.TryRemove(id, out _) && order.Job == 4) await HeistBarriers.Working(runner, order.Target, false);
                if (order.Barrel != 0 && order.Stage < 3) await SendWorldRemoval(p, order.Barrel, $"Heist barrel 0x{order.Barrel:x} goes with its rogue");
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
                    if (order.Job == 3) order.PlaceAt = now + (HeistAnimations.EventSeconds(ally.Variety?.AnimatedObject,
                        HeistAnimations.PlaceClip, HeistAnimations.PlaceEvent, 0)?.At ?? PlaceFallback);
                    if (order.Job == 4) await HeistBarriers.Working(runner, order.Target, true);
                    await Say(p, order.Plan, order.Hired, id, JobEvent(p, order));
                }
                // The hit's 0x1af is what sets the client's action back, so the
                // timer loses the same 2 s only for a hit the client is shown:
                // the attacker must still be an Actor there. A rogue without a
                // job skill, or one playing a single-clip skill (no HeistLockPick
                // action), shows no action to set back: its hits are dropped.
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
                if (order.Job == 3 && order.Barrel == 0 && now >= order.PlaceAt) await PlaceBarrel(runner, ally, order);
                // A job longer than one swing gets the swing again, back to back. The last swing lands as the
                // job ends (Work.EndOnHit).
                if (order.Swing is double length && now >= order.NextSwing && order.NextSwing < order.Progress.Ends)
                {
                    order.NextSwing += length;
                    await Act(runner, id, ally, order, now);
                }
                continue;
            }
            if (order.Job == 3 && order.Watch && order.Stage < 3)
            {
                if (live && await Demolish(runner, id, ally, order, now)) continue;
                if (!live && order.Barrel != 0) await SendWorldRemoval(p, order.Barrel, $"Heist barrel 0x{order.Barrel:x} is left unblown");
            }
            if (!orders.TryRemove(id, out _)) continue;
            if (ally.BusyUntil == order.BusyUntil)
            {
                ally.Aggro = true;
                ally.BusyUntil = order.RunsUntil > now ? order.RunsUntil : 0;
            }
            // A single-clip skill ends by itself; ending it would cut a clip
            // longer than the job (Tibbs' 2170 ms smash on a 500 ms marker).
            if (order.Bar) await SendWorldRecord(runner, id, InstanceProtocol.ActionEnded(id), $"Heist rogue 0x{id:x} ends job {order.Job}");
            if (order.Watch) await JobState(runner, id, ally, -1, -1);
            if (live) await order.Complete(p);
            // No client text exists for a rogue that cannot reach its job
            // (Estimated wording).
            // The order is gone, so the same object can be ordered again.
            if (stuck && !order.Progress.Started && p.Instance == runner.Instance && !p.Closed && !p.LeavingArea && p.PlayerLife != 0)
                await PlayerOf(p).Tell($"{ally.Variety?.Name} cannot reach the job.");
            if (order.Job == 4 && order.Watch) await HeistBarriers.Working(runner, order.Target, false);
        }
    }

    // True when the rogue plays a HeistLockPick skill. A single-clip skill
    // (Tibbs' smash, the bridge mortar) plays once at the start;
    // the rogue then stands until the job's time is over, as the job keeps
    // its own length (the object's pick time, not the clip's). The exception is one
    // whose hit HeistAnimations knows (Tibbs' punch and slam): it swings again until
    // a hit lands at the job's end.
    static async Task<bool> Act(Player runner, uint id, SpawnedMonster ally, Order order, double now)
    {
        var (skill, channel, effect) = JobSkill(order.Leader, ally, order.Job, order.States);
        if (skill == 0) return false;
        // The granted record carries no skill_art_variation, so an Art skill
        // (HeistDemolitionistTrapDisarmArt3: art 3, the DoubleSlash keys of
        // Isla's .act) played art 0's ChannelUnleash/Channel keys, which her
        // .act does not have: nothing played. The art goes on the skill's own
        // stats before the action, as monster skills carry it (Monsters.Art).
        if (SkillsFor(order.Leader).ArtVariation(effect) is int art and > 0)
            await SendWorldRecord(runner, id, InstanceEntities.SkillStatsUpdate(id, skill, 0,
                [(Stat.SkillArtVariation, art)]), $"Heist rogue 0x{id:x} skill 0x{skill:x} art {art}");
        var pos = ally.Walk.Position(now);
        if (SkillsFor(order.Leader).EffectId(effect) == DoorSmash) return await Ram(runner, id, ally, order, skill, pos, now);
        bool sent = await SendWorldRecord(runner, id, () => InstanceProtocol.ActionStarted(id, pos.X, pos.Y,
            order.X, order.Y, skill, ally.NextSequence(), 0x0800, order.Target),
            $"Heist rogue 0x{id:x} works job {order.Job} with skill 0x{skill:x}");
        // The first swing of a single-clip skill with a known hit moves the job's end onto a hit.
        if (sent && !channel && order.Swing is null
            && HeistAnimations.ImpactSeconds(ally.Variety?.AnimatedObject, SkillsFor(order.Leader).EffectId(effect) ?? "",
                SkillsFor(order.Leader).CastTimeMs(effect)) is { } hit)
        {
            order.Swing = hit.Length;
            order.NextSwing = now + hit.Length;
            order.Progress.EndOnHit(now, hit.Impact, hit.Length);
        }
        else if (sent && !channel && order.Swing is null)
            order.Progress.EndAfter(now + SkillsFor(order.Leader).CastTimeMs(effect) / 1000d);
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
            Console.WriteLine($"[gateway] Heist rogue 0x{id:x} has no run to job {order.Job} from ({pos.X}, {pos.Y})");
            order.Progress.EndAt(now);
            return false;
        }
        double windUp = (HeistAnimations.ClipMs(ally.Variety?.AnimatedObject, "charge_start_01") ?? WindUpFallback * 1000) / 1000.0;
        bool sent = await SendWorldRecord(runner, id, () => InstanceProtocol.ActorAnimation(id, (float)windUp, ChargeStartAnimation),
            $"Heist rogue 0x{id:x} winds up job {order.Job} for {windUp:0.##}s");
        if (!sent) return false;
        windUp += WindUpSlack;
        SendAfter(runner, windUp, () => SendWorldRecord(runner, id, () => InstanceProtocol.ActionStarted(id, pos.X, pos.Y,
            stop.X, stop.Y, skill, ally.NextSequence(), 0x0800),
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

    // Demolition, in retail's order (the user's retail check): the rogue sets a barrel down (HeistSetupBarrel's
    // bomb_start_01 place_bomb), arms it for the job's time, steps aside, shields up (Detonator, place_cover_01 with
    // the .act's shield_barrier effect), and the barrel and the door blow as the cover lands. Only then does the job
    // complete, so the door or chest opens after the blast.
    const string BarrelType = "Metadata/MiscellaneousObjects/Heist/DemolitionistBarrel";
    // Estimated: cells the barrel stands before the rogue toward the target, and how far the rogue steps from it.
    const int BarrelAhead = 3, StepAside = 12;
    // Estimated: used only when the rogue's .ao lacks the event (s).
    const double PlaceFallback = 0.7, CoverFallback = 1.0;
    // DemolitionistBarrel.ot's Transitionable states: 1 arming (bomb_arming_01), 2 armed (idle_01, pulsing glow),
    // 3 blown (open).
    const byte BarrelArmed = 2, BarrelBlown = 3;

    static async Task PlaceBarrel(Player runner, SpawnedMonster ally, Order order)
    {
        order.PlaceAt = double.PositiveInfinity;
        if (QuestObjectTypes.Find(BarrelType) is not { } info || !QuestObject.CanSerialize(info.Components, true)) return;
        var pos = ally.Walk.Position(AreaTime(runner));
        int dx = order.X - pos.X, dy = order.Y - pos.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        double ahead = Math.Min(BarrelAhead, length / 2);
        (int X, int Y) at = length < 1 ? pos : ((int)Math.Round(pos.X + dx / length * ahead), (int)Math.Round(pos.Y + dy / length * ahead));
        // A Positioned object at rotation θ faces (sin θ, -cos θ): the barrel faces the target.
        var obj = new QuestObject(at.X, at.Y, info.Components, Rotation: length < 1 ? 0 : (float)Math.Atan2(dx, -dy));
        uint barrel = runner.Instance.World.TakeObjectId();
        if (await SendWorldCreate(runner, barrel, () => InstanceEntities.CreateObject(barrel, InstanceEntities.ObjectTypeHash(BarrelType), obj.Blob()),
                $"0x02bb Heist barrel 0x{barrel:x} at ({at.X}, {at.Y}) for job {order.Job}", wake: true, awaitBirth: false))
            (order.Barrel, order.BarrelAt) = (barrel, at);
    }

    static Task Barrel(Player runner, Order order, byte state) =>
        order.Barrel == 0 || QuestObjectTypes.Find(BarrelType) is not { } info ? Task.CompletedTask
            : SendWorldRecord(runner, order.Barrel, InstanceEntities.TransitionableUpdate(order.Barrel,
                (byte)QuestObject.TransitionableIndex(info.Components), state), $"Heist barrel 0x{order.Barrel:x} state {state}");

    // The stages after the arming. True while the rogue is still on it.
    static async Task<bool> Demolish(Player runner, uint id, SpawnedMonster ally, Order order, double now)
    {
        (int X, int Y) site = order.Barrel != 0 ? order.BarrelAt : (order.X, order.Y);
        switch (order.Stage)
        {
            case 0:
                if (order.Barrel == 0 && double.IsFinite(order.PlaceAt)) await PlaceBarrel(runner, ally, order);
                if (order.Bar) await SendWorldRecord(runner, id, InstanceProtocol.ActionEnded(id), $"Heist rogue 0x{id:x} has armed its barrel");
                order.Bar = false;
                await Barrel(runner, order, BarrelArmed);
                ally.BusyUntil = order.BusyUntil = double.PositiveInfinity;
                order.Stage = 1;
                order.StageAt = now;
                if (Aside(ally, site, now) is { } walk)
                {
                    order.StageAt = walk.Arrives;
                    await SendWorldRecord(runner, id, () => InstanceProtocol.ActionStarted(id, walk.From.X, walk.From.Y,
                        walk.To.X, walk.To.Y, 0x2909, 0xffff, order.Leader.MonsterOrderFlags), $"Heist rogue 0x{id:x} steps away from its barrel");
                }
                return true;
            case 1:
                if (now < order.StageAt) return true;
                order.Stage = 2;
                order.StageAt = now;
                foreach (var (effect, skill) in ally.SkillIds)
                {
                    if (SkillsFor(order.Leader).EffectId(effect) != Detonator) continue;
                    var pos = ally.Walk.Position(now);
                    if (await SendWorldRecord(runner, id, () => InstanceProtocol.ActionStarted(id, pos.X, pos.Y, site.X, site.Y,
                            skill, ally.NextSequence(), 0x0800, order.Barrel != 0 ? order.Barrel : order.Target),
                            $"Heist rogue 0x{id:x} shields from its barrel"))
                        order.StageAt = now + (HeistAnimations.EventSeconds(ally.Variety?.AnimatedObject, HeistAnimations.CoverClip,
                            HeistAnimations.CoverEvent, SkillsFor(order.Leader).CastTimeMs(effect))?.At ?? CoverFallback);
                    break;
                }
                return true;
            case 2:
                if (now < order.StageAt) return true;
                order.Stage = 3;
                await Barrel(runner, order, BarrelBlown);
                // A chest's work carries no states: its blast is the chest one.
                string ao = order.States is null ? HeistAnimations.ChestBlast : HeistAnimations.DoorBlast;
                uint blast = runner.Instance.World.TakeObjectId();
                var blob = new EffectObject(site.X, site.Y, ao) { Flags0 = EffectObject.FixedRotation }.Blob();
                if (await SendWorldCreate(runner, blast, () => InstanceEntities.CreateObject(blast, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
                        $"0x02bb Heist barrel blast 0x{blast:x} at ({site.X}, {site.Y})", wake: true, awaitBirth: false))
                {
                    var instance = runner.Instance;
                    SendAfter(runner, (HeistAnimations.ClipMs(ao, "animate") ?? 1000) / 1000.0 + HeistAnimations.BlastLinger, async () =>
                    {
                        if (runner.Instance == instance && !runner.Closed && !runner.LeavingArea) await SendWorldRemoval(runner, blast, null);
                    });
                }
                return false;
        }
        return false;
    }

    // A floor cell StepAside cells from the barrel, to the side of the rogue's line to it before straight back.
    static ((int X, int Y) From, (int X, int Y) To, double Arrives)? Aside(SpawnedMonster ally, (int X, int Y) site, double now)
    {
        var from = ally.Walk.Position(now);
        double ax = from.X - site.X, ay = from.Y - site.Y, length = Math.Sqrt(ax * ax + ay * ay);
        if (length < 1) (ax, ay, length) = (1, 0, 1);
        double away = Math.Atan2(ay / length, ax / length);
        foreach (double turn in (double[])[Math.PI / 3, -Math.PI / 3, Math.PI / 2, -Math.PI / 2, 0])
        {
            var goal = ((int)Math.Round(site.X + StepAside * Math.Cos(away + turn)), (int)Math.Round(site.Y + StepAside * Math.Sin(away + turn)));
            if (!ally.Walk.Floor(goal.Item1, goal.Item2)) continue;
            var (_, to, arrives) = ally.Walk.Approach(goal.Item1, goal.Item2, 1, now);
            if (ally.Walk.Floor(to.X, to.Y) && Math.Abs(to.X - goal.Item1) <= 2 && Math.Abs(to.Y - goal.Item2) <= 2) return (from, to, arrives);
        }
        // Every try above started a walk: the rogue stays put instead.
        ally.Walk.Cancel(now);
        return null;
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
