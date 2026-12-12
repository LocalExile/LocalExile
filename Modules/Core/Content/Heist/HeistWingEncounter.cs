using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

sealed class HeistWingEncounter(HeistMissionController missions)
{
    // The target remains contraband until extraction. Its Marker payout and progression share one claim.
    const string Taken = "Heist.target", Lost = "Heist.failed", Paid = "Heist.paid";
    const byte Bag = PlayerInventories.MainInventory;
    sealed record Display(string Type, string? Model, IReadOnlyList<string> Components, StateMachineData Machine);
    sealed record Case(uint Id, int Room, int X, int Y, Display Display, Item? Target)
    {
        public string Key => Target is null ? $"Heist.chest.{Room}" : Taken;
    }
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
            if (reward is not (0 or 1)) continue;
            if (ClientTables.Table("Chests").Row(row.Int("ChestsKey")) is not { } chest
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

    // HeistChests.HeistChestTypesKey selects display / reward room / path, independently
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
                    var obj = new QuestObject(x, y, def.Components, angle, Model: def.Model)
                    {
                        StateMachine = ChestStates(def, instance.HasState(Taken) || mission.LockdownFinished ? 2
                            : mission.LockdownActive ? 1 : 0),
                        InteractionFlags = 1,
                        RewardDisplay = target is null ? null : new RewardDisplayData(target),
                    };
                    uint id = instance.World.TakeObjectId();
                    var box = new Case(id, i, x, y, def, target);
                    state.Cases[id] = box;
                    await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(def.Type), obj.Blob()),
                        $"Heist {def.Type} 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false);
                }
                state.Shown = true;
            }
        }
        finally { state.Gate.Release(); }
        await HeistWingGuards.Populate(p, plan, instance.HasState(Taken) || missions.For(p).LockdownFinished);
    }

    // An admitted crew has already met this room's job requirement. The actual
    // opening action still checks that crew, the player's position and the alarm.
    static StateMachineData ChestStates(Display display, int alarm, bool opened = false) =>
        display.Machine.Set("heist_alert", alarm).Set("perception_hidden", 0)
            .Set("heist_locked", alarm == 2 && !opened ? 2 : 0).Set("opened", opened ? 1 : 0);

    static async Task UpdateCase(Player player, Case box, int alarm, bool opened)
    {
        var parts = box.Display.Components.ToList();
        int machine = parts.IndexOf("StateMachine");
        if (machine >= 0)
            await SendWorldRecord(player, box.Id, InstanceEntities.StateMachineUpdate(box.Id, (byte)machine,
                ChestStates(box.Display, alarm, opened)), $"Heist case {box.Room} alert {alarm} opened {opened}");
        int display = parts.IndexOf("HeistRewardDisplay");
        if (opened && display >= 0)
            await SendWorldRecord(player, box.Id, InstanceEntities.RewardDisplayUpdate(box.Id, (byte)display,
                RewardDisplayData.Empty), "Heist emptied target display");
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
        await state.Gate.WaitAsync();
        try
        {
            bool Ready() => !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && p.Instance == instance
                && PlayerActionCurrent(p, action) && PlayerWalk.InWalkUpRange(p.Walk.Position(AreaTime(p)), (box.X, box.Y), 3);
            if (!Ready() || instance.HasState(Taken) || missions.For(p).LockdownFinished || instance.HasState(box.Key)) return true;
            var job = plan.Wing.Jobs[0];
            byte crew = plan.Wing.Crew[0];
            if (HeistProgress.EffectiveJobLevel(p, HeistProgress.Load(p), crew, job.Row) < job.Level) return true;
            // Guard the job with the same action as the walk. Moving or dying interrupts it.
            await PlayerOf(p).Send(InstanceChat.ChatLine($"{HeistTables.Rogues[crew].Name} is opening the display."), "Heist job");
            await AreaDelay(p, Math.Clamp(1 + Bonus(p, plan, Stat.HeistContractObjectiveCompletionTimePlusPct) / 100.0, 0.1, 10));
            if (!Ready() || missions.For(p).LockdownFinished || !instance.SetState(box.Key)) return true;
            await UpdateCase(p, box, missions.For(p).LockdownActive ? 1 : 0, true);
            await SendWorldDestroy(p, box.Id, $"Heist opened {box.Display.Type}");
            if (box.Target is not null)
            {
                await missions.RaiseAlert(p, 1);
                await Alarm(p, state, 2);
                await PlayerOf(p).Send(InstanceChat.ChatLine($"You have taken {Objective(p, plan)!.Name}. Escape to the Rogue Harbour."), "Heist target taken");
                await HeistWingGuards.Populate(p, plan, true);
            }
            else
            {
                float alert = 0.35f * Math.Max(0, 100 + Bonus(p, plan, Stat.HeistContractAlertLevelPlusPct)
                    + Bonus(p, plan, Stat.HeistContractAlertLevelFromChestsPlusPct)) / 100;
                await missions.RaiseAlert(p, alert);
                if (missions.For(p).LockdownActive) await Alarm(p, state, 1);
                await Reward(p, plan, box);
            }
        }
        finally
        {
            state.Gate.Release();
            await SendWorldRecord(p, p.Id, InstanceProtocol.ActionEnded(p.Id), null, still: () => PlayerActionCurrent(p, action));
        }
        return true;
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
        if (kind is "Armour" or "Weapon" or "Trinkets") return RollsFor(p).Alchemy(item, rng) ?? item;
        return item;
    }

    static async Task Reward(Player p, HeistContractPlan plan, Case box)
    {
        var kind = ClientTables.Table("HeistChestRewardTypes")[plan.Route.Rooms[box.Room].Reward].Text("Id");
        var item = RollReward(p, plan.AreaLevel, kind, AreaRng(p));
        var ground = new WorldItemObject(box.X, box.Y, item);
        var id = p.Instance.Ground.Add(ground, p);
        await SendGroundItem(p, id, ground, $"Heist {kind} chest drops {ItemsFor(p).ByHash(item.TypeHash)?.Name}", justDropped: true);
    }

    // Rogue equipment contributes only for the hired crew member, never every unlocked rogue.
    static int Bonus(Player p, HeistContractPlan plan, uint stat)
    {
        int total = MapRunOf(p)?.Mods.Get(stat) ?? 0;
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

    static Item Markers(Player p, HeistContractPlan plan)
    {
        float scale = (float)ClientTables.Table("HeistConstants")[5].Real("Value");
        float value = (float)ClientTables.Table("HeistObjectives")[plan.Objective].Real("ValueMulti");
        float baseValue = (float)ClientTables.Table("HeistBalancePerLevel")[plan.AreaLevel - 1].Real("__col18");
        int quantity = (int)((1 + (plan.Wing.Jobs[0].Level - 1) * scale) * value * baseValue
            * (100 + Bonus(p, plan, Stat.MapHeistContractPrimaryTargetValuePlusPctFinal)) / 100f);
        return ItemCatalog.Create(ItemsFor(p).Find(HeistTables.HeistCoinPath)!) with { StackSize = (ushort)Math.Clamp(quantity, 1, ushort.MaxValue) };
    }

    static bool Earned(Player p) => HeistTrip.IsOwner(p) && p.Instance.HasState(Taken)
        && !p.Instance.HasState(Lost) && !p.Instance.HasState(Paid);

    public static bool CanReturn(Player p) => !Earned(p) || HeistTrip.Current(p) is { } plan
        && ItemsOf(p).Fits(Bag, Markers(p, plan), ShapeOf);

    public static async Task Leave(Player p)
    {
        if (HeistTrip.Current(p) is not { } plan || p.PlayerLife == 0) return;
        if (!Earned(p))
        {
            if (HeistTrip.IsOwner(p) && !p.Instance.HasState(Paid)) await HeistWingGuards.Alert(p, abandoned: true);
            return;
        }
        var job = plan.Wing.Jobs[0];
        var crew = plan.Wing.Crew[0];
        if (!HeistTables.TryFindRogueJobSlot(crew, job.Row, out int slot, out _)) return;
        var constants = ClientTables.Table("HeistConstants");
        double xp = constants[0].Real("Value") * Math.Pow(constants[1].Real("Value"), plan.AreaLevel - 1)
            + Math.Max(0, plan.AreaLevel - 67) * constants[2].Real("Value");
        // These nine XP stat rows are in HeistJobs order.
        xp *= Math.Max(0, 100 + Bonus(p, plan, Stat.HeistContractNpcExperienceGainPlusPct)
            + Bonus(p, plan, Stat.HeistContractNpcLockpickingExperienceGainPlusPct + job.Row)) / 100.0;
        int reveals = 1 + Bonus(p, plan, Stat.MapHeistContractAdditionalRevealsGranted);
        var markers = Markers(p, plan);
        var items = ItemsOf(p);
        if (!items.Fits(Bag, markers, ShapeOf) || !p.Instance.SetState(Paid)) return;
        var change = items.AddStacked(Bag, markers, ShapeOf);
        var progress = HeistProgress.Update(p, data =>
        {
            data.CompletedContracts++;
            int index = crew * InstanceHeist.JobSlotsPerRogue + slot;
            data.JobXp[index] = (uint)Math.Min(uint.MaxValue, data.JobXp[index] + Math.Floor(xp));
            if (plan.AreaLevel < RevealLevel(Progression.LevelFor(p.Character.Experience, CharacterStats.LevelStarts))) return;
            byte Grant(byte old) => (byte)Math.Clamp(old + reveals, 0, byte.MaxValue);
            data.WhakanoReveals = Grant(data.WhakanoReveals);
            if (crew == 1) data.NilesReveals = Grant(data.NilesReveals);
            if (crew == 7) data.GiannaReveals = Grant(data.GiannaReveals);
        });
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(Bag), items.NextRevision(Bag),
            change.RemovedIds, change.AddedItems), $"Heist extracted {markers.StackSize} markers");
        await HeistProgress.SendState(p, progress, "contract complete");
    }
}
