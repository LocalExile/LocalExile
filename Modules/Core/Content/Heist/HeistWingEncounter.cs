using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

sealed class HeistWingEncounter(HeistMissionController missions, byte contractRules)
{
    sealed record Display(string Type, string? Model, IReadOnlyList<string> Components, StateMachineData Machine, int Kind, int Weight);
    sealed record Case(uint Id, int X, int Y, Display Display, string Reward, int Room, int Job, int Index, Item? Target, string Key);
    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<uint, Case> Cases = [];
        public volatile bool Shown;
        public bool Populated;
    }
    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<int, State>> States = new();

    static State Get(Player p, HeistContractPlan plan) =>
        States.GetOrCreateValue(p.Instance).GetOrAdd(plan.WingIndex, static _ => new());

    static readonly JsonSerializerOptions ItemJson = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
    static string TargetKey(HeistContractPlan plan, int index) => $"Heist.target.{plan.WingIndex}.{index}";

    // The choice remains claimable after a module reload, including a reload
    // between taking it and crossing the return gate with a full inventory.
    public static Item? Target(Player p, HeistContractPlan plan, int index) =>
        p.Instance.ContentState.TryGetValue(TargetKey(plan, index), out var data)
            && JsonSerializer.Deserialize<CharacterSaves.SavedItem>(data, ItemJson) is { } saved
                ? CharacterSaves.FromSaved(saved, ItemsFor(p)) : null;

    static readonly Lazy<Dictionary<int, List<Display>>> Displays = new(LoadDisplays);

    static Dictionary<int, List<Display>> LoadDisplays()
    {
        var shared = ObjectTypes.SharedStates();
        var types = ObjectTypes.All().Where(o => o.Type.StartsWith("Metadata/Chests/LeagueHeist/", StringComparison.Ordinal))
            .ToDictionary(o => o.Type, o => o.Row);
        var result = new Dictionary<int, List<Display>>();
        foreach (var row in ClientTables.Table("HeistChests"))
        {
            int reward = row.Int("HeistChestTypesKey");
            if (reward is not (0 or 1 or 2)) continue;
            if (ClientTables.Table("Chests").Row(row.Int("ChestsKey")) is not { } chest
                || !types.TryGetValue(chest.Text("InheritsFrom") ?? "", out var type)) continue;
            var parts = ObjectTypes.Components(type);
            if (!QuestObject.CanSerialize(parts, true) || parts.Contains("HeistRewardDisplay") != (reward == 0)) continue;
            var def = new Display(chest.Text("Id")!, chest.Texts("AOFiles").FirstOrDefault(), parts,
                ObjectTypes.StateMachine(type, shared) ?? new StateMachineData([], 0), reward, row.Int("Weight"));
            foreach (int area in row.Ints("HeistAreasKey"))
            {
                if (!result.TryGetValue(area, out var group)) result[area] = group = [];
                group.Add(def);
            }
        }
        return result;
    }

    // HeistChests.HeistChestTypesKey selects display / reward room / path, independently
    // of the route's HeistChestRewardTypes row. Choose the matching job and faction model.
    static Display? Resolve(int area, int job, int reward, bool hardMode, bool blueprint, bool generic = true)
    {
        if (!Displays.Value.TryGetValue(area, out var all)) return null;
        if (reward == 0) return all.FirstOrDefault(d => d.Components.Contains("HeistRewardDisplay"));
        var skill = ClientTables.Table("HeistJobs")[job].Text("Id");
        string? family = ClientTables.Table("HeistChestRewardTypes")[reward].Text("Id");
        if (hardMode)
        {
            // Ruthless contracts share one chest per job and faction. Each
            // Blueprint family has its own model with the family after the faction.
            if (!blueprint)
                return all.FirstOrDefault(d => d.Type.Contains($"HardModeHeistChestRewardRoom{skill}", StringComparison.OrdinalIgnoreCase));
            if (family?.StartsWith("HardMode", StringComparison.Ordinal) == true)
                return all.FirstOrDefault(d => d.Type.Contains($"HardModeHeistChestBlueprint{skill}", StringComparison.OrdinalIgnoreCase)
                    && d.Type.EndsWith(family["HardMode".Length..], StringComparison.Ordinal));
        }
        string? kind = family switch
        {
            "Weapon" => "Weapons", "DivinationCards" => "Divination", "Fossils" => "Delve",
            "Talismans" => "Talisman", "Prophecies" => "Prophecy", "Metamorphosis" => "Metamorph",
            var id => id,
        };
        Display? Match(string? name) => all.FirstOrDefault(d =>
            d.Type.Contains($"HeistChestRewardRoom{skill}{name}", StringComparison.OrdinalIgnoreCase));
        return Match(kind) ?? (generic ? Match("Generic") : null);
    }

    // The door and the revealed reward are independent rolls. Prefer the door job
    // when eligible, then a signed job with an exact model before using a generic.
    static (Display? Model, int Job) RewardChest(HeistContractPlan plan, int door, int reward, bool hardMode)
    {
        var allowed = ClientTables.Table("HeistChestRewardTypes")[reward].Ints("HeistJobsKey");
        int fallback = -1;
        foreach (var job in plan.Wing.Jobs.OrderByDescending(j => j.Row == door))
        {
            if (!allowed.Contains(job.Row)) continue;
            if (fallback < 0) fallback = job.Row;
            if (Resolve(plan.Biome, job.Row, reward, hardMode, plan.Blueprint, generic: false) is { } model)
                return (model, job.Row);
        }
        if (fallback < 0) fallback = door;
        return (Resolve(plan.Biome, fallback, reward, hardMode, plan.Blueprint), fallback);
    }

    public static void Register(IModuleContext module, HeistMissionController missions, byte contractRules)
    {
        var encounter = new HeistWingEncounter(missions, contractRules);
        string id = module.Manifest.Id;
        GameEvents.AreaQuestFlags.Add(id, p => HeistContractTracker.Flags(p, missions));
        GameEvents.PlayerEntered.Add(id, p => encounter.Enter(p, initial: true));
        GameEvents.LocalGateUsed.Add(id, p => encounter.Enter(p, initial: false));
        GameEvents.AreaTick.Add(id, start => HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash) ? HeistWingGuards.Follow : null);
        HeistWingGuards.Register(module);
        HeistBarriers.Register(module, missions);
        GameEvents.ObjectUse.Add(id, (p, use, at) => encounter.Use(p, use.TargetId, at));
        GameEvents.Packet(InstanceHeist.BeginJobId).Add(id, (p, bytes) =>
            InstanceHeist.TryReadBeginJob(bytes, out uint target)
                ? encounter.Use(p, target, AreaTime(p), jobRequest: true) : Task.FromResult(false));
        GameEvents.VendorRecipe.Add(id, HeistRewards.SellObjective);
        GameEvents.VendorSaleCompleted.Add(id, HeistRewards.Sold);
        GameEvents.PlayerDied.Add(id, (p, _) => Forfeit(p, missions, died: true));
        // A failed transfer keeps the same player in the wing. Only a real
        // disconnect or accepted transfer can forfeit an unsecured target.
        GameEvents.PlayerLeaving.Add(id, (p, reason) =>
            reason == "disconnected" ? Forfeit(p, missions) : Task.CompletedTask);
        GameEvents.TransferResolved.Add(id, (p, _, response) =>
            response.Ok || p.Closed || Volatile.Read(ref p.PendingCharacterSelectExit)
                ? Forfeit(p, missions) : Task.CompletedTask);

        static Task Forfeit(Player p, HeistMissionController missions, bool died = false)
        {
            // Take the death's lockdown list first, so none is left behind for a later death.
            var lockedDown = died ? HeistExtraction.LockedDownAtDeath(p, missions) : null;
            if (HeistTrip.Current(p) is not { } plan) return Task.CompletedTask;
            var prompt = died && plan.Quest != null ? HeistQuest.RestorePrompt(p) : Task.CompletedTask;
            // A party member's death keeps the old rule (leave the wing it stands in once its target is taken).
            bool lost = HeistExtraction.Forfeit(p, HeistTrip.IsOwner(p) ? lockedDown : null);
            return (died || lost) && plan.Quest is null
                ? HeistContractTracker.RefreshAll(p, plan, includeSelf: died) : prompt;
        }
    }

    public static bool Supported(Player p, HeistContractPlan plan) =>
        HeistTrip.Rooms(p, plan).Count == plan.Route.Rooms.Count && plan.Route.Rooms.Count > 1 && HeistQuest.Ready(p, plan)
        && (!HeistQuest.NeedsCase(plan)
            || Resolve(plan.Biome, plan.Wing.Jobs[0].Row, 0, LeagueFor(p).HardMode, plan.Blueprint) is not null
            && (plan.Blueprint || HeistRewards.Objective(p, plan) is { Supported: true }))
        && ItemsFor(p).Find(HeistTables.HeistCoinPath) is { Supported: true };

    async Task Enter(Player p, bool initial)
    {
        if (HeistTrip.Current(p) is not { } run || p.LeavingArea || p.Closed) return;
        var instance = p.Instance;
        if (initial) await HeistProgress.SendState(p, reason: "entered Heist");
        var plan = HeistTrip.WingAt(p);

        // Retail order: announce crew (mode 0), clear actor (mode 1 = 0), and send the 0x015f contract
        // tracker before creating companions/chests/barriers, then bind the player actor after creates.
        // A regular contract already has a crew at its entrance; a shared blueprint entrance clears the prior wing.
        var roster = plan ?? (!run.Blueprint && run.Quest is null ? run : null);
        var announcedCrew = roster is null ? [] : Crew(p, roster, reserve: true);
        await PlayerOf(p).Send(InstanceHeist.ContractCrew(contractRules, announcedCrew), $"Heist crew ({announcedCrew.Length})");
        await PlayerOf(p).Send(InstanceHeist.ContractActor(contractRules, 0), "Heist clear job controls");
        if (initial && !run.Blueprint && run.Quest is null && HeistRewards.Objective(p, run) is { } target)
            await PlayerOf(p).Send(HeistContractTracker.Packet(target.Row), "0x015f Heist contract tracker");
        if (p.Closed || p.LeavingArea || p.Instance != instance) return;

        if (plan is not null)
        {
            if (plan.Quest is not null) await HeistQuest.Enter(p, plan);
            await Activate(p, plan);
        }
        else if (!run.Blueprint && run.Quest is null) await HeistWingGuards.EntranceCrew(p, run);
        if (p.Closed || p.LeavingArea || p.Instance != instance) return;

        // If any pre-reserved companion failed admission, resync the live crew before binding controls.
        bool afterCreates = plan is not null;
        var liveCrew = roster is null ? [] : Crew(p, roster, reserve: false);
        if (liveCrew.Length != announcedCrew.Length || !liveCrew.Select(c => c.EntityId).SequenceEqual(announcedCrew.Select(c => c.EntityId)))
            await SendPostCreate(p, instance, afterCreates, InstanceHeist.ContractCrew(contractRules, liveCrew), $"Heist crew resync ({liveCrew.Length})");
        await HeistContractTracker.Refresh(p, run);
        if (p.Closed || p.LeavingArea || p.Instance != instance) return;
        await SendPostCreate(p, instance, afterCreates, InstanceHeist.ContractActor(contractRules, p.Id), "Heist job controls");
        await missions.OnPlayerEntered(p, afterCreates);
        if (plan is not null)
        {
            await HeistTrinket.Show(p, plan);
            // HeistEnterContract (0): the crew's first word on reaching the wing.
            if (p.Instance.SetState($"Heist.voice.enter.{plan.WingIndex}")) await HeistJobs.SayCrew(p, plan, HeistJobs.EnterLine);
        }
        else if (!await HeistExtraction.Collect(p, run))
            await PlayerOf(p).Tell("Make room in your inventory, then use the exit portal to collect your reward.");
    }

    // HeistEnterFinalRoom (8) plays once per wing when the player first stands
    // in the target room (the last room before the reward rooms, as Show's
    // goal). Estimated: the room's placed bounds stand for the trigger area.
    internal static Task FinalRoom(Player p, HeistContractPlan plan)
    {
        string key = $"Heist.voice.final.{plan.WingIndex}";
        // OnTick calls this every frame: stop before the room walk once it has played.
        if (p.Instance.HasState(key)) return Task.CompletedTask;
        int goal = plan.Route.Rooms.TakeWhile(r => r.Reward < 0).Count() - 1;
        if (goal < 0 || HeistTrip.Rooms(p, plan).ElementAtOrDefault(goal) is not { } room)
            return Task.CompletedTask;
        var (x, y) = p.Walk.Position(AreaTime(p));
        bool inside = x >= room.X * 23 && x < (room.X + room.Width) * 23 && y >= room.Y * 23 && y < (room.Y + room.Height) * 23;
        return inside && p.Instance.SetState(key) ? HeistJobs.SayCrew(p, plan, HeistJobs.FinalRoomLine) : Task.CompletedTask;
    }

    // Wing entry runs inside an area frame where doors/chests/guards queue into AreaDelta with WorldOrder.Last.
    // Route post-create control packets through the same frame tail so they never overtake queued 0x02bb creates.
    internal static Task SendPostCreate(Player p, InstanceState instance, bool afterCreates, byte[] bytes, string log)
    {
        if (afterCreates && p.Connection.WorldOutput.Started)
        {
            if (p.Area.Owned)
            {
                p.Area.Delta.Add(new(0, bytes, log, WorldOrder.Last, AreaDelta.Kind.Message, Only: p));
                return Task.CompletedTask;
            }
            if (p.Area.Driven)
            {
                p.Area.Defer(area =>
                {
                    if (!p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance))
                        area.Delta.Add(new(0, bytes, log, WorldOrder.Last, AreaDelta.Kind.Message, Only: p));
                });
                return Task.CompletedTask;
            }
        }
        return PlayerOf(p).Send(bytes, log);
    }

    static InstanceHeist.Companion[] Crew(Player p, HeistContractPlan plan, bool reserve = false) =>
        // The hired NPC is one companion even when the blueprint assigns several jobs.
        plan.Wing.Jobs.Select((job, slot) => (job.Row, Npc: plan.Wing.Crew[slot]))
            .GroupBy(j => j.Npc)
            .Select(g => new InstanceHeist.Companion(
                reserve ? HeistWingGuards.ReserveCompanionId(p, plan, g.Key) : HeistWingGuards.CompanionId(p, plan, g.Key),
                g.Key, 1, g.Select(j => j.Row).Distinct().ToArray()))
            .Where(c => c.EntityId != 0 && (reserve || p.Area.Monsters.TryGetValue(c.EntityId, out var ally) && !ally.Dead)).ToArray();

    async Task Activate(Player p, HeistContractPlan plan)
    {
        var state = Get(p, plan);
        var instance = p.Instance;
        await state.Gate.WaitAsync();
        try
        {
            if (instance != p.Instance || p.LeavingArea) return;
            var mission = missions.For(p, plan);
            bool locked = mission.LockdownFinished || HeistExtraction.Taken(p, plan);
            await HeistBarriers.Show(p, plan, locked);
            if (state.Populated) return;
            if (!state.Shown)
            {
                await Show(p, plan, state, locked ? 2 : mission.LockdownActive ? 1 : 0);
                state.Shown = true;
            }
            await HeistWingGuards.Populate(p, plan, false);
            if (locked) await HeistWingGuards.Populate(p, plan, true);
            state.Populated = !p.Closed && !p.LeavingArea && instance == p.Instance;
        }
        finally { state.Gate.Release(); }
    }

    static Display? PathChest(int area, Random rng, bool hard, bool blueprint)
    {
        if (!Displays.Value.TryGetValue(area, out var all)) return null;
        var pool = all.Where(d => d.Kind == 2 && d.Type.Contains("HardMode", StringComparison.Ordinal) == hard
            && (!hard || d.Type.EndsWith("Blueprint", StringComparison.Ordinal) == blueprint)).ToArray();
        int roll = rng.Next(pool.Sum(d => d.Weight));
        return pool.FirstOrDefault(d => (roll -= d.Weight) < 0);
    }

    static string PathKind(string path)
    {
        const string prefix = "HeistChestSecondary";
        string kind = path[(path.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length)..];
        foreach (string faction in new[] { "Military", "Science", "Robot", "Thug" })
            if (kind.EndsWith(faction, StringComparison.Ordinal))
                return kind.Length == faction.Length ? "Generic" : kind[..^faction.Length];
        return "Generic";
    }

    static async Task Show(Player p, HeistContractPlan plan, State state, int alarm)
    {
        var instance = p.Instance;
        var rooms = HeistTrip.Rooms(p, plan);
        int goal = plan.Route.Rooms.TakeWhile(r => r.Reward < 0).Count() - 1;
        int choice = 0;
        // A single random seed per instance and wing keeps a displayed choice fixed across reloads.
        string seedKey = $"Heist.displays.{plan.WingIndex}";
        int seed = int.Parse(instance.ContentState.GetOrAdd(seedKey, _ => AreaRng(p).Next().ToString()));
        var random = new Random(seed);
        bool hard = LeagueFor(p).HardMode;
        for (int i = 0; i < rooms.Count; i++)
        {
            var room = rooms[i];
            var route = plan.Route.Rooms[i];
            int door = HeistCrew.Job(plan, i);
            if (door < 0) door = plan.Wing.Jobs[0].Row;
            int n = 0;
            foreach (var point in room.Room.Points)
            {
                int job = door;
                Display? def;
                string reward;
                Item? target = null;
                int index = -1;
                if (i == goal && HeistQuest.NeedsCase(plan) && (point.Name.EndsWith("/HeistChestMarker", StringComparison.Ordinal)
                    || plan.Blueprint && point.Name == "blueprint_reward_chest"))
                {
                    def = Resolve(plan.Biome, job, 0, hard, plan.Blueprint);
                    index = choice++;
                    if (plan.Blueprint)
                    {
                        var offer = HeistRewards.RollCurioOffer(p, plan, index, random);
                        if (!instance.ContentState.ContainsKey(TargetKey(plan, index)) && GameEvents.HeistCurioRoll.Any)
                            GameEvents.RunHeistCurioRoll(new HeistCurioRollContext(p, plan.AreaLevel, new Random(unchecked(seed * 397 ^ index)), [offer]));
                        target = offer.Item;
                    }
                    else
                    {
                        target = HeistRewards.ContractTarget(p, plan);
                    }
                    // Advance the same RNG even on replay so the subsequent chest types stay fixed.
                    if (!instance.ContentState.TryAdd(TargetKey(plan, index),
                        JsonSerializer.Serialize(CharacterSaves.ToSaved(target, ItemsFor(p).Mods), ItemJson)))
                        target = Target(p, plan, index) ?? target;
                    reward = "Target";
                }
                else if (route.Reward > 0 && route.Revealed && (point.Name.EndsWith("/HeistChestMarkerRewardRoom", StringComparison.Ordinal)
                    || point.Name.EndsWith("/HeistChestMarkerRewardRoomBonus", StringComparison.Ordinal)))
                {
                    (def, job) = RewardChest(plan, door, route.Reward, hard);
                    reward = ClientTables.Table("HeistChestRewardTypes")[route.Reward].Text("Id") ?? "Generic";
                }
                else if (point.Name.EndsWith("/HeistChestMarkerSecondary", StringComparison.Ordinal))
                {
                    def = PathChest(plan.Biome, random, hard, plan.Blueprint);
                    reward = def is null ? "" : PathKind(def.Type);
                }
                else continue;
                if (def is null) continue;
                string key = $"Heist.chest.{plan.WingIndex}.{i}.{n++}";
                bool opened = instance.HasState(key);
                if (opened && (target is not null || !Stays(def))) continue;
                var (x, y, angle) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                string objectKey = key + ".object";
                if (!instance.ContentState.TryGetValue(objectKey, out var value) || !uint.TryParse(value, out uint id)
                    || !p.Area.Objects.Has(id))
                {
                    var obj = new QuestObject(x, y, def.Components, angle, Model: def.Model, Opened: opened)
                    {
                        StateMachine = ChestStates(p, plan, def, alarm, opened), InteractionFlags = opened ? (byte)0 : (byte)1,
                        RewardDisplay = target is null ? null : new RewardDisplayData(target,
                            OpenAttempts: instance.HasState(key + ".cracked") ? 1 : 0),
                    };
                    id = instance.World.TakeObjectId();
                    if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(def.Type), obj.Blob()),
                        $"Heist wing {plan.WingIndex} {def.Type} 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false)) continue;
                    instance.ContentState[objectKey] = id.ToString();
                }
                state.Cases[id] = new(id, x, y, def, reward, i, job, index, target, key);
            }
        }
    }

    // The two lockdown overrides are HeistLockType rows 9 and 10. They spend
    // the assigned rogue's per-wing allowance on completion, never on a request.
    readonly record struct Lock(int Type, int Job, int TimeMs, byte? Specialist = null, string? Charge = null);

    static Lock? ChestLock(Player p, HeistContractPlan plan, Display display, int alarm)
    {
        if (display.Kind == 0) return null;
        if (alarm == 2)
        {
            Lock? Override(byte rogue, int type, int job, uint count)
            {
                if (!plan.Wing.Crew.Contains(rogue)) return null;
                int limit = HeistCrew.Bonus(p, plan, count, rogue);
                for (int i = 0; i < limit; i++)
                {
                    string key = $"Heist.override.{plan.WingIndex}.{rogue}.{i}";
                    // Estimated: no client or retail source for the 2500 ms override time.
                    if (!p.Instance.HasState(key)) return new(type, job, 2500, rogue, key);
                }
                return null;
            }
            return Override(3, 9, 1, Stat.HeistContractMechanicalUnlockCount)
                ?? Override(1, 10, 4, Stat.HeistContractMagicalUnlockCount);
        }
        var states = display.Machine;
        if (!states.TryGet("heist_locked", out int locked) || locked != 2
            || !states.TryGet("heist_lock_type", out int type)) return null;
        int job = ClientTables.Table("HeistLockType")[type].Int("HeistJobsKey");
        return HeistCrew.Slot(plan, job) < 0 ? null
            : new(type, job, states.TryGet("heist_pick_time", out int time) ? time : 2500);
    }

    static StateMachineData ChestStates(Player p, HeistContractPlan plan, Display display, int alarm, bool opened = false)
    {
        var job = opened ? null : ChestLock(p, plan, display, alarm);
        var machine = display.Machine.Set("heist_alert", alarm).Set("perception_hidden", 0)
            .Set("door_opened", 1).Set("opened", opened ? 1 : 0).Set("pickable", job.HasValue ? 1 : 0);
        return job is { } work
            ? machine.Set("heist_lock_type", work.Type).Set("heist_pick_time", work.TimeMs).Set("heist_locked", 2)
            : machine.Set("heist_locked", alarm == 2 && !opened ? 1 : 0);
    }

    static async Task UpdateCase(Player player, HeistContractPlan plan, Case box, int alarm, bool opened)
    {
        var parts = box.Display.Components.ToList();
        int machine = parts.IndexOf("StateMachine");
        if (machine >= 0)
            await SendWorldRecord(player, box.Id, InstanceEntities.StateMachineUpdate(box.Id, (byte)machine,
                ChestStates(player, plan, box.Display, alarm, opened)), $"Heist case {box.Key} alert {alarm} opened {opened}");
        int display = parts.IndexOf("HeistRewardDisplay");
        if (opened && display >= 0)
            await SendWorldRecord(player, box.Id, InstanceEntities.RewardDisplayUpdate(box.Id, (byte)display,
                RewardDisplayData.Empty), "Heist emptied target display");
    }

    public static async Task Alert(Player p, HeistContractPlan plan, int alarm)
    {
        var state = Get(p, plan);
        if (alarm == 2) await HeistBarriers.Lockdown(p, plan);
        // Time and sentries can trip the alarm independently of a chest.
        // After a reload recover the existing ids before publishing their new state.
        if (!state.Shown)
        {
            await state.Gate.WaitAsync();
            try
            {
                if (!state.Shown) await Show(p, plan, state, alarm);
                state.Shown = true;
            }
            finally { state.Gate.Release(); }
        }
        foreach (var box in state.Cases.Values)
            if (!p.Instance.HasState(box.Key)) await UpdateCase(p, plan, box, alarm, false);
    }

    async Task<bool> Use(Player p, uint id, double at, bool jobRequest = false)
    {
        if (HeistTrip.WingAt(p) is not { } plan) return false;
        var state = Get(p, plan);
        if (!jobRequest && await HeistTrinket.Use(p, plan, id, at)) return true;
        if (!state.Shown) await Activate(p, plan);
        if (!state.Cases.TryGetValue(id, out var box)) return false;
        var instance = p.Instance;
        if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || instance.HasState(box.Key)) return true;
        if (box.Target is not null && !HeistTrip.IsOwner(p))
        {
            await PlayerOf(p).Tell("Only the Heist leader can take the target.");
            return true;
        }
        var mission = missions.For(p, plan);
        int Alarm() => mission.LockdownFinished || HeistExtraction.Taken(p, plan) ? 2 : mission.LockdownActive ? 1 : 0;
        bool Live() => instance == p.Instance && !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && !instance.HasState(box.Key);
        bool Current() => Live() && HeistTrip.WingAt(p)?.WingIndex == plan.WingIndex;
        if (jobRequest && ChestLock(p, plan, box.Display, Alarm()) is null) return true;
        if (!await WorldOf(p).WalkUpTo(box.X, box.Y, 5, at) || !Current()) return true;
        var job = ChestLock(p, plan, box.Display, Alarm());
        if (job is { } work)
            await HeistJobs.Begin(p, plan, work.Job, id, box.X, box.Y, work.TimeMs, mission.LockdownFinished, Complete, work.Specialist);
        else if (!jobRequest) await Complete(p);
        return true;

        async Task Complete(Player opener)
        {
            await state.Gate.WaitAsync();
            try
            {
                if (!Live()) return;
                int alarm = Alarm();
                if (alarm == 2 && job?.Charge is null || job != ChestLock(opener, plan, box.Display, alarm)) return;
                if (job?.Charge is { } charge && !instance.SetState(charge)) return;
                await Open(opener, plan, state, box, alarm);
            }
            finally { state.Gate.Release(); }
        }
    }

    // A chest (not a target display) opens in place and keeps standing opened.
    static bool Stays(Display display) => display.Components.Contains("Chest") && !display.Components.Contains("HeistRewardDisplay");

    // Loot appears at the drop_loot event of the chest model's "open" animation (e.g. ScienceChestTier2.ao 0.366 s,
    // HeistSafe.ao 2.309 s); models without one use the ordinary chest delay.
    static double DropDelay(Display display) => !Stays(display) ? 0
        : HeistAnimations.EventMs(display.Model, "open", "drop_loot") is { } ms ? ms / 1000.0 : ChestAnimations.ChestDropDelaySeconds;

    async Task Open(Player p, HeistContractPlan plan, State state, Case box, int alarm)
    {
        var instance = p.Instance;

        var openedIn = p.Area;
        async Task ShowOpened(HeistExtraction.Acquisition? taken = null)
        {
            bool removed = false;
            try
            {
                if (taken is { } claim)
                {
                    await claim.Present(p, plan);
                    // A target on the ground is acquired at its pickup (HeistQuest's area tick).
                    if (plan.Quest is not null && claim.Dropped is null) await HeistQuest.Acquired(p, plan);
                }
                await UpdateCase(p, plan, box, alarm, true);
                if (box.Target is null && Stays(box.Display))
                {
                    // Chest.ot: opening_destroys = false. The chest swings open in place (0x01bd, recorded for late
                    // joiners) and stays opened.
                    await ChestAnimations.Open(p, box.Id);
                    removed = true;
                }
                else removed = await SendWorldDestroy(p, box.Id, $"Heist opened {box.Display.Type}");
            }
            finally
            {
                // The chest was consumed before the first write. A reconnect must
                // not replay the old display if the opener missed the inventory update.
                if (!removed)
                {
                    if (openedIn.Driven && !openedIn.Owned) openedIn.Defer(Retire);
                    else Retire(openedIn);
                }
            }
        }

        void Retire(GameArea area)
        {
            if (!area.Objects.Has(box.Id)) return;
            area.Delta.Add(box.Id, InstanceProtocol.DestroyObject(box.Id, InstanceProtocol.WorldOrderKey(box.Id), 0x2000));
            area.Delta.Add(box.Id, InstanceProtocol.RemoveObject(box.Id), kind: AreaDelta.Kind.Remove);
        }

        if (box.Target is { } target)
        {
            // HeistChestRewardDisplay.ot requires two attempts. The first click cracks
            // the glass without selecting a reward or starting lockdown.
            if (instance.SetState(box.Key + ".cracked"))
            {
                int display = box.Display.Components.ToList().IndexOf("HeistRewardDisplay");
                await SendWorldRecord(p, box.Id, InstanceEntities.RewardDisplayUpdate(box.Id, (byte)display,
                    new RewardDisplayData(target, OpenAttempts: 1)), $"Heist display {box.Id} cracked");
                await HeistContractTracker.Found(p, plan);
                return;
            }
            bool avoided = false;
            if (plan.Blueprint)
            {
                int chance = HeistCrew.Bonus(p, plan, Stat.HeistBlueprintAvoidAlarmChancePct);
                avoided = chance > 0 && AreaRng(p).Next(100) < chance;
            }
            // The target falls beside its display, on the opener's side, as contraband to pick up.
            var (px, py) = p.Walk.Position(AreaTime(p));
            double dx = px - box.X, dy = py - box.Y, length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
            var drop = p.Layout.Near((box.X + (int)Math.Round(dx / length * 8), box.Y + (int)Math.Round(dy / length * 8)));
            if (await HeistExtraction.Take(p, plan, box.Index, avoided, drop) is not { } acquisition) return;
            instance.SetState(box.Key);
            try
            {
                await ShowOpened(acquisition);
                await HeistJobs.SayCrew(p, plan, HeistJobs.TargetLine);
            }
            finally
            {
                if (!avoided) await missions.RaiseAlert(p, plan, 1, target: true);
            }
            return;
        }

        if (!instance.SetState(box.Key)) return;
        // The claim, alert cost and ground roll belong to the chest, even if the
        // opening animation loses its sender. Keep successful packet order intact.
        float alert = alarm == 0 ? HeistCrew.ChestAlert(p, plan, box.Display.Weight, box.Display.Kind, box.Job) : 0;
        var placed = HeistRewards.PlaceChest(p, plan, box.Reward, box.X, box.Y, rewardRoom: box.Display.Kind == 1 ? box.Room : null,
            chestType: box.Display.Type);
        await PresentDrops(p, placed, DropDelay(box.Display), async () =>
        {
            try
            {
                await ShowOpened();
                // HeistPickUpSideObject (9), at its row's chance: any chest
                // but the target's display. Estimated: reward-room chests
                // count as side objects as well as the path's.
                await HeistJobs.SayCrew(p, plan, HeistJobs.SideObjectLine);
            }
            finally
            {
                if (alert > 0) await missions.RaiseAlert(p, plan, alert);
                else if (alarm == 1) await missions.ChestOpened(p, plan);
                else if (alarm == 2)
                    foreach (var other in state.Cases.Values)
                        if (!instance.HasState(other.Key)) await UpdateCase(p, plan, other, 2, false);
            }
        });
    }
}
