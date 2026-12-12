using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

sealed class HeistWingEncounter(HeistMissionController missions)
{
    // The target falls from its display and is carried out; escaping completes the contract (job XP, reveals) once.
    const string Taken = "Heist.target", Cracked = "Heist.target.cracked", Lost = "Heist.failed", Completed = "Heist.paid";
    sealed record Display(string Type, string? Model, IReadOnlyList<string> Components, StateMachineData Machine);
    // Slot: the index of a loose chest among its room's HeistChestMarkerSecondary points; -1 for the reward room's case.
    // Sealable: a reward room case, which lockdown seals until the crew spends an unlock on it.
    sealed record Case(uint Id, int Room, int X, int Y, Display Display, Item? Target, int Slot = -1, bool Sealable = false)
    {
        public bool Loose => Slot >= 0;
        public string Key => Target is not null ? Taken : Loose ? LooseKey(Room, Slot) : $"Heist.chest.{Room}";
    }
    static string LooseKey(int room, int slot) => $"Heist.loose.{room}.{slot}";
    const string SecondaryMarker = "Metadata/Terrain/Leagues/Heist/Objects/HeistChestMarkerSecondary";
    const string SecondaryPrefix = "Metadata/Chests/LeagueHeist/HeistChestSecondary";
    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<uint, Case> Cases = [];
        public volatile bool Shown;
    }
    static readonly ConditionalWeakTable<InstanceState, State> States = new();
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
                || reward == 2 && chest.Text("Id")?.StartsWith(SecondaryPrefix, StringComparison.Ordinal) != true
                || !types.TryGetValue(chest.Text("InheritsFrom") ?? "", out var type)) continue;
            var parts = ObjectTypes.Components(type);
            if (!QuestObject.CanSerialize(parts, true) || parts.Contains("HeistRewardDisplay") != (reward == 0)) continue;
            var def = new Display(chest.Text("Id")!, chest.Texts("AOFiles").FirstOrDefault(), parts,
                ObjectTypes.StateMachine(type, shared) ?? new StateMachineData([], 0));
            foreach (int area in row.Ints("HeistAreasKey"))
            {
                if (!result.TryGetValue(area, out var group)) result[area] = group = [];
                group.Add(def);
            }
        }
        return result;
    }

    // HeistChests.HeistChestTypesKey selects display / reward room / loose (secondary) chest, independently
    // of the route's HeistChestRewardTypes row. Choose the matching job and faction model.
    static Display? Resolve(int area, int job, int reward)
    {
        if (!Displays.Value.TryGetValue(area, out var all)) return null;
        if (reward == 0) return all.FirstOrDefault(d => d.Components.Contains("HeistRewardDisplay"));
        var skill = ClientTables.Table("HeistJobs")[job].Text("Id");
        string? kind = ClientTables.Table("HeistChestRewardTypes")[reward].Text("Id") switch
        {
            "Weapon" => "Weapons", "DivinationCards" => "Divination", "Fossils" => "Delve",
            "Talismans" => "Talisman", "Prophecies" => "Prophecy", "Metamorphosis" => "Metamorph",
            var id => id,
        };
        Display? Match(string? name) => all.FirstOrDefault(d =>
            d.Type.Contains($"HeistChestRewardRoom{skill}{name}", StringComparison.OrdinalIgnoreCase));
        return Match(kind) ?? Match("Generic");
    }

    public static void Register(IModuleContext module, HeistMissionController missions)
    {
        var encounter = new HeistWingEncounter(missions);
        string id = module.Manifest.Id;
        GameEvents.PlayerEntered.Add(id, encounter.Enter);
        GameEvents.AreaTick.Add(id, start => HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash) ? HeistWingGuards.Follow : null);
        GameEvents.ObjectUse.Add(id, encounter.Use);
        GameEvents.PlayerDied.Add(id, (p, _) =>
        {
            if (HeistTrip.Current(p) is not null && HeistTrip.IsOwner(p) && p.Instance.HasState(Taken))
                p.Instance.SetState(Lost);
            return Task.CompletedTask;
        });
    }

    static int Area(HeistContractPlan plan) => ClientTables.Table("HeistContracts")[plan.ContractRow].Int("HeistAreasKey");
    static ItemCatalog.BaseType? Objective(Player p, HeistContractPlan plan) =>
        ItemsFor(p).Row(ClientTables.Table("HeistObjectives")[plan.Objective].Int("BaseItemType"));

    public static bool Supported(Player p, HeistContractPlan plan) =>
        HeistTrip.Rooms(p).Count == plan.Route.Rooms.Count && plan.Route.Rooms.Count > 1
        && Resolve(Area(plan), plan.Wing.Jobs[0].Row, 0) is not null && Objective(p, plan) is { Supported: true }
        && ItemsFor(p).Find(HeistTables.HeistCoinPath) is { Supported: true };

    async Task Enter(Player p)
    {
        if (HeistTrip.Current(p) is not { } plan || !Supported(p, plan)) return;
        var instance = p.Instance;
        var state = States.GetOrCreateValue(instance);
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Shown)
            {
                var rooms = HeistTrip.Rooms(p);
                var mission = missions.For(p);
                int goal = plan.Route.Rooms.TakeWhile(r => r.Reward < 0).Count() - 1;
                for (int i = goal; i < rooms.Count; i++)
                {
                    int reward = i == goal ? 0 : plan.Route.Rooms[i].Reward;
                    if ((i != goal && reward <= 0) || Resolve(Area(plan), plan.Wing.Jobs[0].Row, reward) is not { } def) continue;
                    if (instance.HasState(i == goal ? Taken : $"Heist.chest.{i}")) continue;
                    var room = rooms[i];
                    string marker = i == goal ? "Metadata/Terrain/Leagues/Heist/Objects/HeistChestMarker"
                        : "Metadata/Terrain/Leagues/Heist/Objects/HeistChestMarkerRewardRoom";
                    var point = room.Room.Points.FirstOrDefault(pt => pt.Name == marker);
                    var (x, y, angle) = point is not null ? AreaObjects.Place(room, point.X, point.Y, point.Angle)
                        : ((room.X * 2 + room.Width) * 23 / 2, (room.Y * 2 + room.Height) * 23 / 2, 0f);
                    if (point is null) (x, y) = p.Layout.Near((x, y));
                    var target = i == goal ? ItemCatalog.Create(Objective(p, plan)!) with { ItemLevel = plan.AreaLevel } : null;
                    await Show(new Case(0, i, x, y, def, target, Sealable: target is null), angle);
                }
                // Loose chests stand at every room's HeistChestMarkerSecondary points, of the area's faction, drawn
                // from the contract's seed so a new instance of the wing places the same ones.
                var loose = Displays.Value.GetValueOrDefault(Area(plan))?
                    .Where(d => d.Type.StartsWith(SecondaryPrefix, StringComparison.Ordinal)).ToArray() ?? [];
                var draw = new Random(unchecked((int)plan.Seed));
                for (int i = 0; i < rooms.Count && loose.Length > 0; i++)
                {
                    int slot = 0;
                    foreach (var point in rooms[i].Room.Points.Where(pt => pt.Name == SecondaryMarker))
                    {
                        var def = loose[draw.Next(loose.Length)];
                        int n = slot++;
                        if (instance.HasState(LooseKey(i, n))) continue;
                        var (x, y, angle) = AreaObjects.Place(rooms[i], point.X, point.Y, point.Angle);
                        await Show(new Case(0, i, x, y, def, null, n), angle);
                    }
                }
                state.Shown = true;

                async Task Show(Case box, float angle)
                {
                    var obj = new QuestObject(box.X, box.Y, box.Display.Components, angle, Model: box.Display.Model)
                    {
                        StateMachine = ChestStates(box, SealKind(p, box), instance.HasState(Taken) || mission.LockdownFinished ? 2
                            : mission.LockdownActive ? 1 : 0),
                        InteractionFlags = 1,
                        RewardDisplay = box.Target is null ? null
                            : new RewardDisplayData(box.Target, OpenAttempts: instance.HasState(Cracked) ? 1 : 0),
                    };
                    uint id = instance.World.TakeObjectId();
                    state.Cases[id] = box with { Id = id };
                    await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(box.Display.Type), obj.Blob()),
                        $"Heist {box.Display.Type} 0x{id:x} at ({box.X}, {box.Y})", wake: true, awaitBirth: false);
                }
            }
        }
        finally { state.Gate.Release(); }
        await HeistWingGuards.Populate(p, plan, instance.HasState(Taken) || missions.For(p).LockdownFinished);
    }

    // An admitted crew has already met this room's job requirement. The actual
    // opening action still checks that crew, the player's position and the alarm.
    // While the rogue works a case it shows heist_locked 1 and being_opened 1 (HeistChestBase.ot shared states).
    // A sealed reward case (lockdown) shows its unlock kind's rig: heist_lock_type 9/10 play tibbs_explode/niles_explode.
    static StateMachineData ChestStates(Case box, int seal, int alarm, bool opened = false, bool picking = false)
    {
        var machine = box.Display.Machine.Set("heist_alert", alarm).Set("perception_hidden", 0)
            .Set("heist_locked", picking ? 1 : alarm == 2 && !opened ? 2 : 0).Set("opened", opened ? 1 : 0)
            .Set("being_opened", picking ? 1 : 0);
        return seal > 0 && alarm == 2 ? machine.Set("heist_lock_type", seal) : machine;
    }

    static async Task UpdateCase(Player player, Case box, int alarm, bool opened, bool picking = false)
    {
        var parts = box.Display.Components.ToList();
        int machine = parts.IndexOf("StateMachine");
        if (machine >= 0)
            await SendWorldRecord(player, box.Id, InstanceEntities.StateMachineUpdate(box.Id, (byte)machine,
                ChestStates(box, SealKind(player, box), alarm, opened, picking)), $"Heist case {box.Room} alert {alarm} opened {opened} picking {picking}");
        if (opened) await UpdateDisplay(player, box, RewardDisplayData.Empty, "Heist emptied target display");
    }

    static async Task UpdateDisplay(Player player, Case box, RewardDisplayData data, string log)
    {
        int display = box.Display.Components.ToList().IndexOf("HeistRewardDisplay");
        if (display >= 0)
            await SendWorldRecord(player, box.Id, InstanceEntities.RewardDisplayUpdate(box.Id, (byte)display, data), log);
    }

    // Cases are immutable once Shown is published. The timeout runs on the area tick
    // and must never wait on a job that is itself awaiting area time.
    static async Task Alarm(Player player, State state, int stage)
    {
        foreach (var box in state.Cases.Values)
            if (!player.Instance.HasState(box.Key)) await UpdateCase(player, box, stage, false);
    }

    public static Task Timeout(Player player) =>
        States.TryGetValue(player.Instance, out var state) && state.Shown && !player.Instance.HasState(Taken)
            ? Alarm(player, state, 2) : Task.CompletedTask;

    // The target display and a loose chest, which the player opens; under the wing's gate.
    async Task OpenByPlayer(Player p, HeistContractPlan plan, State state, Case box)
    {
        var instance = p.Instance;
        // The target display takes two attempts (HeistRewardDisplay required_open_attempts = 2): the first cracks
        // its glass, the second smashes it open and the target falls out. Lockdown follows at once.
        if (box.Target is not null && instance.SetState(Cracked))
        {
            await UpdateDisplay(p, box, new RewardDisplayData(box.Target, OpenAttempts: 1), "Heist cracked target display");
            return;
        }
        if (!instance.SetState(box.Key)) return;
        if (box.Target is not null)
        {
            await UpdateCase(p, box, Stage(p), true);
            await ChestAnimations.Open(p, box.Id, openerId: p.Id);
            await missions.Lockdown(p);
            await Alarm(p, state, 2);
            await DropTarget(p, plan, box);
            await HeistWingGuards.Populate(p, plan, true);
        }
        else await Opened(p, plan, state, box);
    }

    async Task<bool> Use(Player p, InstanceTransfer.UseSkillOnObject use, double at)
    {
        if (p.Instance is not { } instance || !States.TryGetValue(instance, out var state)
            || !state.Cases.TryGetValue(use.TargetId, out var box) || HeistTrip.Current(p) is not { } plan) return false;
        if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || !HeistTrip.IsOwner(p) || instance.HasState(box.Key)) return true;
        if (!TryBeginObjectWalk(p, at, box.X, box.Y, 3, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(p, p.Id, InstanceProtocol.ActionStarted(p.Id, here.X, here.Y, box.X, box.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: box.Id), null, still: () => PlayerActionCurrent(p, action));
        if (arrive > now) await AreaDelay(p, arrive - now);
        bool job = false;
        await state.Gate.WaitAsync();
        try
        {
            bool Ready() => !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && p.Instance == instance
                && PlayerActionCurrent(p, action) && PlayerWalk.InWalkUpRange(p.Walk.Position(AreaTime(p)), (box.X, box.Y), 3);
            if (!Ready() || instance.HasState(box.Key)) return true;
            // The target only before lockdown; every chest stays open to the crew after it.
            if (box.Target is not null && (instance.HasState(Taken) || missions.For(p).LockdownFinished)) return true;
            // The player opens the target display and a loose chest; a reward room's case is the rogue's job.
            if (box.Target is null && !box.Loose) job = true;
            else await OpenByPlayer(p, plan, state, box);
        }
        finally
        {
            state.Gate.Release();
            await SendWorldRecord(p, p.Id, InstanceProtocol.ActionEnded(p.Id), null, still: () => PlayerActionCurrent(p, action));
        }
        if (job) await RogueJob(p, plan, state, box);
        return true;
    }

    int Stage(Player p) => p.Instance.HasState(Taken) || missions.For(p).LockdownFinished ? 2 : missions.For(p).LockdownActive ? 1 : 0;
    internal static bool LockedDown(Player p, HeistMissionController missions) =>
        p.Instance.HasState(Taken) || missions.For(p).LockdownFinished;

    // Called under the gate once the case's key is set: the chest empties, the alert rises and its reward drops.
    async Task Opened(Player p, HeistContractPlan plan, State state, Case box)
    {
        await UpdateCase(p, box, Stage(p), true);
        await SendWorldDestroy(p, box.Id, $"Heist opened {box.Display.Type}");
        // A loose chest raises the alert far less than a reward room's (both estimates). No alert after lockdown.
        float alert = (box.Loose ? 0.05f : 0.35f) * Math.Max(0, 100 + Bonus(p, plan, Stat.HeistContractAlertLevelPlusPct)
            + Bonus(p, plan, Stat.HeistContractAlertLevelFromChestsPlusPct)) / 100;
        await missions.RaiseAlert(p, alert);
        if (missions.For(p).LockdownActive && !missions.For(p).LockdownFinished) await Alarm(p, state, 1);
        await Reward(p, plan, box);
    }

    // The wing's rogue opens a reward room's case with the wing's job (HeistChestRewardRoom<Job>): it walks over and
    // works the lock for the chest's heist_pick_time (HeistChestRewardRoomLocked.ot 5000 ms), scaled by the contract's
    // objective completion time. The player may walk away meanwhile. A crew below the job's level cannot open it.
    // After lockdown a case is sealed: it opens only while the crew has an unlock of its kind left this wing
    // (heist_contract_mechanical/magical_unlock_count: "Can unlock {} Mechanical Chest after Lockdown per Wing"), in
    // HeistChestBase.ot's 2500 ms pick time.
    async Task RogueJob(Player p, HeistContractPlan plan, State state, Case box)
    {
        var instance = p.Instance;
        var job = plan.Wing.Jobs[0];
        byte crew = plan.Wing.Crew[0];
        if (HeistProgress.EffectiveJobLevel(p, HeistProgress.Load(p), crew, job.Row) < job.Level)
        {
            await PlayerOf(p).Send(InstanceChat.ChatLine(JobRequirement(box, job.Row, job.Level)), "Heist job requirement");
            return;
        }
        bool sealedCase = box.Sealable && Stage(p) == 2;
        if (sealedCase && SealKind(p, box) == 0)
        {
            await PlayerOf(p).Send(InstanceChat.ChatLine(NoUnlocks(crew)), "Heist no unlocks left");
            return;
        }
        int ms = sealedCase ? 2500 : box.Display.Machine.TryGet("heist_pick_time", out int pick) && pick > 0 ? pick : 5000;
        double seconds = Math.Clamp(ms / 1000.0 * Math.Max(0, 100 + Bonus(p, plan, Stat.HeistContractObjectiveCompletionTimePlusPct)) / 100,
            0.1, 30);
        bool picking = false;
        var outcome = await HeistRogueJob.Run(p, job.Row, box.Id, (box.X, box.Y), 3, seconds,
            still: () => !instance.HasState(box.Key),
            begun: async () => { picking = true; await UpdateCase(p, box, Stage(p), false, picking: true); });
        await state.Gate.WaitAsync();
        try
        {
            // Lockdown may have sealed the case while the rogue worked it: it then takes an unlock too.
            int seal = box.Sealable && Stage(p) == 2 ? SealKind(p, box) : 0;
            if (outcome != HeistRogueJob.Outcome.Done || !ReferenceEquals(p.Instance, instance)
                || box.Sealable && Stage(p) == 2 && seal == 0 || !instance.SetState(box.Key))
            {
                if (picking && ReferenceEquals(p.Instance, instance) && !instance.HasState(box.Key))
                    await UpdateCase(p, box, Stage(p), false);
                return;
            }
            await Opened(p, plan, state, box);
            if (seal > 0)
            {
                instance.ContentState.AddOrUpdate(UnlockKey(seal), "1", (_, used) => (int.Parse(used) + 1).ToString());
                await Alarm(p, state, 2); // the other sealed cases show the kind still left, or none
            }
        }
        finally { state.Gate.Release(); }
    }

    // Estimated: the client names no chest's unlock kind, so a sealed case takes either: a mechanical unlock first
    // (HeistLockType 9 SuperUnlockMechanical, Tibbs's tibbs_explode rig), else a magical one (10, Niles's niles_explode).
    // Each kind's count is spent separately; 0 = none left, and the case stays sealed with its guarded rig.
    static int SealKind(Player p, Case box) =>
        !box.Sealable || HeistTrip.Current(p) is not { } plan ? 0
        : UnlocksLeft(p, plan, 9) > 0 ? 9 : UnlocksLeft(p, plan, 10) > 0 ? 10 : 0;
    static string UnlockKey(int seal) => seal == 9 ? "Heist.unlocks.mechanical" : "Heist.unlocks.magical";

    // The crew's unlocks of a kind this wing: the rogue's own HeistNPCStats value (plus StatValues2 per level of its job;
    // Tibbs 1 + 0.2/level, Niles 1), the contract's and the rogue's gear's, less those already used in this instance.
    static int UnlocksLeft(Player p, HeistContractPlan plan, int seal)
    {
        uint stat = seal == 9 ? Stat.HeistContractMechanicalUnlockCount : Stat.HeistContractMagicalUnlockCount;
        int total = Bonus(p, plan, stat);
        byte crew = plan.Wing.Crew[0];
        if (HeistTables.IsHiredRogue(crew))
        {
            var npc = ClientTables.Table("HeistNPCs")[crew];
            var stats = ClientTables.Table("HeistNPCStats");
            int index = Array.FindIndex(npc.Ints("HeistNPCStatsKeys"), i => stats[i].Int("StatsKey") + 1 == stat);
            if (index >= 0)
            {
                int level = npc.IntOrNull("HeistJobsKey") is int job
                    ? HeistProgress.EffectiveJobLevel(p, HeistProgress.Load(p), crew, (byte)job) : 0;
                total += (int)(npc.Reals("StatValues")[index] + level * npc.Reals("StatValues2")[index]);
            }
        }
        int used = p.Instance.ContentState.TryGetValue(UnlockKey(seal), out var text) && int.TryParse(text, out int n) ? n : 0;
        return total - used;
    }

    // The client has no message for it; the stat's own text names the rule.
    static string NoUnlocks(byte crew) =>
        $"{ClientTables.Table("HeistNPCs")[crew].Text("Name")} can unlock no more Chests after Lockdown in this Wing.";

    // HeistElementRequiresJob: "{0} Requires {1}" with the chest's name and ItemDisplayHeistJobRequirement "Level {0} in {1}".
    static string JobRequirement(Case box, int job, int level)
    {
        string Text(string id, string fallback) => ClientTables.TableOrEmpty("ClientStrings")
            .FirstOrDefault(r => r.Text("Id") == id) is { Table: not null } row && row.Text("Text") is { } text ? text : fallback;
        string name = ClientTables.TableOrEmpty("Chests").FirstOrDefault(r => r.Text("Id") == box.Display.Type) is { Table: not null } chest
            && chest.Text("Name") is { Length: > 0 } n ? n : "Chest";
        string jobName = ClientTables.Table("HeistJobs")[job].Text("Name") ?? "";
        string requirement = string.Format(Text("ItemDisplayHeistJobRequirement", "Level {0} in {1}"), level, jobName);
        return string.Format(Text("HeistElementRequiresJob", "{0} Requires {1}"), name, requirement);
    }

    static Item RollReward(Player p, int level, string? kind, Random rng)
    {
        var catalog = ItemsFor(p);
        var drops = DropsFor(p);
        if (kind == "Uniques")
        {
            var eligible = UniquesFor(p).All.Where(u => !u.EncounterOnly && drops.IsDropEligibleUnique(u, level)
                && catalog.Find(u.BaseTypeId) is { Supported: true }).ToArray();
            if (eligible.Length > 0 && drops.PickUnique(eligible, rng) is { } selected
                && UniquesFor(p).Create(selected, rng) is { } unique) return unique with { ItemLevel = (byte)level };
        }
        if (kind == "DivinationCards" && drops.Card(rng, level) is { } card) return card.Item;
        if (kind == "Currency" && drops.CurrencyDrop(level, rng, excludeScrolls: true) is { } currency) return currency.Item;
        // The area limits the base and affix pools. Relative weights within a reward family are estimates.
        string map = $"Metadata/Items/Maps/MapKeyTier{Math.Clamp(level - 67, 1, 16)}";
        var types = catalog.All.Where(t => t.Supported && t.DropLevel <= level && (kind switch
        {
            "Gems" => t.Id.StartsWith("Metadata/Items/Gems/SkillGem", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            "Maps" => t.Id == map,
            "Gold" => t.Id == "Metadata/Items/Currency/GoldCoin",
            "Trinkets" => t.Id == "Metadata/Items/Trinkets/Trinket1",
            "Weapon" => t.Id.StartsWith("Metadata/Items/Weapons/", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            "Armour" => t.Id.StartsWith("Metadata/Items/Armours/", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            "Jewellery" => (t.Id.StartsWith("Metadata/Items/Rings/", StringComparison.Ordinal)
                || t.Id.StartsWith("Metadata/Items/Amulets/", StringComparison.Ordinal)
                || t.Id.StartsWith("Metadata/Items/Belts/", StringComparison.Ordinal)) && ItemDrops.Droppable(t),
            "Jewels" => t.Id.StartsWith("Metadata/Items/Jewels/Jewel", StringComparison.Ordinal) && ItemDrops.Droppable(t),
            "StackedDecks" => t.Id == "Metadata/Items/DivinationCards/DivinationCardDeck",
            "QualityCurrency" => t.Id is "Metadata/Items/Currency/CurrencyArmourQuality" or "Metadata/Items/Currency/CurrencyWeaponQuality"
                or "Metadata/Items/Currency/CurrencyFlaskQuality" or "Metadata/Items/Currency/CurrencyGemQuality"
                or "Metadata/Items/Currency/CurrencyMapQuality",
            "Essences" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal),
            "Fragments" => t.Id.StartsWith("Metadata/Items/MapFragments/CurrencyVaalFragment1_", StringComparison.Ordinal),
            "Blight" => t.Id.StartsWith("Metadata/Items/Currency/Mushrune", StringComparison.Ordinal),
            "Delirium" => t.Id.StartsWith("Metadata/Items/Currency/CurrencyAfflictionOrb", StringComparison.Ordinal)
                && ItemDrops.Droppable(t),
            _ => false,
        })).ToArray();
        var type = types.Length > 0 ? types[rng.Next(types.Length)] : catalog.Find(HeistTables.HeistCoinPath)!;
        var item = ItemCatalog.Create(type) with { ItemLevel = (byte)level };
        if (type.MaxStack > 1 && (type.Id == HeistTables.HeistCoinPath || kind == "Gold"))
            return item with { StackSize = (ushort)Math.Clamp(level, 1, (int)type.MaxStack) };
        if (kind is "Armour" or "Weapon" or "Trinkets" or "Jewellery" or "Jewels") return RollsFor(p).Alchemy(item, rng) ?? item;
        return item;
    }

    static async Task Reward(Player p, HeistContractPlan plan, Case box)
    {
        var kind = box.Loose ? LooseKind(box.Display.Type)
            : ClientTables.Table("HeistChestRewardTypes")[plan.Route.Rooms[box.Room].Reward].Text("Id");
        var item = RollReward(p, plan.AreaLevel, kind, AreaRng(p));
        var ground = new WorldItemObject(box.X, box.Y, item);
        var id = p.Instance.Ground.Add(ground, p);
        await SendGroundItem(p, id, ground, $"Heist {kind} chest drops {ItemsFor(p).ByHash(item.TypeHash)?.Name}", justDropped: true);
    }

    // HeistChestSecondary{Kind}{Faction}: the reward family RollReward knows it by (others pay Rogue's Markers).
    static string LooseKind(string type)
    {
        string kind = type[SecondaryPrefix.Length..];
        foreach (string faction in new[] { "Thug", "Military", "Science", "Robot" })
            if (kind.EndsWith(faction, StringComparison.Ordinal)) kind = kind[..^faction.Length];
        return kind == "Weapons" ? "Weapon" : kind;
    }

    // Rogue equipment contributes only for the hired crew member, never every unlocked rogue.
    internal static int Bonus(Player p, HeistContractPlan plan, uint stat)
    {
        int total = MapRunOf(p)?.Mods.Get(stat) ?? 0;
        if (!HeistTables.IsHiredRogue(plan.Wing.Crew[0])) return total;
        var equipment = (byte)(HeistTables.FirstNpcEquipmentRow + plan.Wing.Crew[0]);
        var mods = ItemsFor(p).Mods;
        foreach (var item in ItemsOf(p).Items(equipment))
            foreach (var affix in item.Item.Mods)
                if (mods.ByHash(affix.Hash) is { } def)
                    for (int i = 0; i < def.Stats.Count && i < affix.Values.Count; i++)
                        if (def.Stats[i].Id == stat) total += affix.Values[i];
        return total;
    }

    // The contract UI compares the wing level with this threshold (3.29.3d, 0x1404bea40).
    static int RevealLevel(int playerLevel) => Math.Clamp((int)(playerLevel * 1.142f - 12.9f), 0, 68);

    // The target falls on the ground beside its display, on the opener's side, and is picked up like any item. A regular
    // target carries its worth in Rogue's Markers, which Faustus pays for it (HeistModule.SellTargets); a quest target has
    // none, is the opener's alone and sets its quest item's grant flag when picked up.
    static async Task DropTarget(Player p, HeistContractPlan plan, Case box)
    {
        var target = box.Target!;
        if (MarkerValue(p, plan) is int value and > 0)
            target = target with { ContentData = new Dictionary<string, string>(target.ContentData ?? new Dictionary<string, string>(), StringComparer.Ordinal)
                { [HeistTables.TargetValueKey] = value.ToString(System.Globalization.CultureInfo.InvariantCulture) } };
        var (px, py) = p.Walk.Position(AreaTime(p));
        double dx = px - box.X, dy = py - box.Y, length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        var (x, y) = p.Layout.Near((box.X + (int)Math.Round(dx / length * 8), box.Y + (int)Math.Round(dy / length * 8)));
        var ground = new WorldItemObject(x, y, target);
        uint id = p.Instance.Ground.Add(ground, p, shared: QuestFlagsOf(p, target) is null);
        await ChestAnimations.DropAfterOpen(p, ChestAnimations.ChestDropDelaySeconds,
            viewer => SendGroundItem(viewer, id, ground, $"Heist target {ItemsFor(p).ByHash(target.TypeHash)?.Name} falls from its display", justDropped: true),
            personal: QuestFlagsOf(p, target) is not null);
    }

    static int MarkerValue(Player p, HeistContractPlan plan)
    {
        float scale = (float)ClientTables.Table("HeistConstants")[5].Real("Value");
        float value = (float)ClientTables.Table("HeistObjectives")[plan.Objective].Real("ValueMulti");
        float baseValue = (float)ClientTables.Table("HeistBalancePerLevel")[plan.AreaLevel - 1].Real("__col18");
        int quantity = (int)((1 + (plan.Wing.Jobs[0].Level - 1) * scale) * value * baseValue
            * (100 + Bonus(p, plan, Stat.MapHeistContractPrimaryTargetValuePlusPctFinal)) / 100f);
        return value > 0 ? Math.Clamp(quantity, 1, ushort.MaxValue) : 0;
    }

    /// <summary>The owner left this heist with its target (Leave paid it out): the run is over.</summary>
    public static bool Escaped(InstanceState? instance) => instance is not null && instance.HasState(Completed);

    static bool Earned(Player p) => HeistTrip.IsOwner(p) && p.Instance.HasState(Taken)
        && !p.Instance.HasState(Lost) && !p.Instance.HasState(Completed);

    public static async Task Leave(Player p)
    {
        if (HeistTrip.Current(p) is not { } plan || p.PlayerLife == 0) return;
        if (!Earned(p))
        {
            if (HeistTrip.IsOwner(p) && !p.Instance.HasState(Completed)) await HeistWingGuards.Alert(p, abandoned: true);
            return;
        }
        var job = plan.Wing.Jobs[0];
        var crew = plan.Wing.Crew[0];
        if (!HeistTables.TryFindRogueJobSlot(crew, job.Row, out int slot, out _)) return;
        bool earnsXp = HeistTables.IsHiredRogue(crew);
        var constants = ClientTables.Table("HeistConstants");
        double xp = constants[0].Real("Value") * Math.Pow(constants[1].Real("Value"), plan.AreaLevel - 1)
            + Math.Max(0, plan.AreaLevel - 67) * constants[2].Real("Value");
        // These nine XP stat rows are in HeistJobs order.
        xp *= Math.Max(0, 100 + Bonus(p, plan, Stat.HeistContractNpcExperienceGainPlusPct)
            + Bonus(p, plan, Stat.HeistContractNpcLockpickingExperienceGainPlusPct + job.Row)) / 100.0;
        int reveals = 1 + Bonus(p, plan, Stat.MapHeistContractAdditionalRevealsGranted);
        if (!p.Instance.SetState(Completed)) return;
        var progress = HeistProgress.Update(p, data =>
        {
            data.CompletedContracts++;
            int index = crew * InstanceHeist.JobSlotsPerRogue + slot;
            if (earnsXp) data.JobXp[index] = (uint)Math.Min(uint.MaxValue, data.JobXp[index] + Math.Floor(xp));
            if (plan.AreaLevel < RevealLevel(Progression.LevelFor(p.Character.Experience, CharacterStats.LevelStarts))) return;
            byte Grant(byte old) => (byte)Math.Clamp(old + reveals, 0, byte.MaxValue);
            data.WhakanoReveals = Grant(data.WhakanoReveals);
            if (crew == 1) data.NilesReveals = Grant(data.NilesReveals);
            if (crew == 7) data.GiannaReveals = Grant(data.GiannaReveals);
        });
        await HeistProgress.SendState(p, progress, "contract complete");
        if (HeistContractPlan.CompletionFlag(plan.ContractRow) is int done && !p.Character.LeagueQuestFlags.Contains(done))
            await SetLeagueQuestFlags(p, [done]);
    }
}
