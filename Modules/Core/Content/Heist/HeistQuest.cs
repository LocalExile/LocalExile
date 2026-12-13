using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>Fixed contracts use their own job, objective, companion and chain of league flags.
/// Ordinary story contracts are quest items. The six repeatable finales are tradeable uniques.</summary>
static partial class HeistQuest
{
    const byte Bag = PlayerInventories.MainInventory;
    const int TutorialComplete = 738;

    static ClientRow? Quest(int baseRow)
    {
        foreach (var contract in ClientTables.Table("HeistContracts").By("BaseItemTypesKey")[baseRow])
            foreach (var quest in ClientTables.Table("HeistQuestContracts").By("HeistContractsKey")[contract.Index])
                return quest;
        return null;
    }

    public static bool IsContract(ItemCatalog.BaseType type) => Quest(type.Row) != null;

    public static bool NeedsCase(HeistContractPlan plan) => plan.Quest is null or { Index: 0 };

    public static bool GrantsItem(HeistContractPlan plan) =>
        NeedsCase(plan) || plan.Quest?.IntOrNull("HaveObjective") != null;

    static string Flag(ClientRow q, string name)
    {
        // The Twins repeats The Rescue's active row in HeistQuestContracts. QuestStates
        // 1534..1537 and QuestFlags both select HeistQuestActiveKurai4 for this contract.
        if (name == "QuestActive" && q.Index == 33) return "HeistQuestActiveKurai4";
        return ClientTables.Table("QuestFlags")[q.Int(name)].Text("Id")!;
    }

    static ClientRow Contract(ClientRow q) => ClientTables.Table("HeistContracts")[q.Int("HeistContractsKey")];

    // Words and UniqueStashLayout supply both the title and its native art.
    static ClientRow Title(ClientRow q) => ClientTables.Table("Words")[q.Index switch
    {
        17 => 1305, 20 => 1306, 23 => 1307, 26 => 1308, 29 => 1309, 33 => 1310,
        _ => throw new InvalidDataException($"Unknown unique Heist contract {q.Index}"),
    }];

    // This list limits the native picker. It does not hire anyone. The player
    // still selects a portrait and sends the chosen row in 0x0279.
    internal static byte[] Candidates(ClientRow quest) =>
        [.. quest.Ints("HeistNPCsKey").Select(row => checked((byte)row))];

    static Item Roll(ClientRow q, ItemCatalog.BaseType type, int level, Random random)
    {
        int fixedLevel = Contract(q).Int("AreaLevel");
        byte area = (byte)(fixedLevel > 0 ? fixedLevel : Math.Min(83, level));
        uint seed = (uint)random.NextInt64(1, 1L << 32);
        var candidates = Candidates(q);
        var bytes = new BlobWriter().U32(seed).U8(area).U8((byte)q.Int("HeistObjectivesKey"))
            .U8(1).U8((byte)candidates.Length).U8((byte)q.Int("HeistJobsKey")).U8((byte)q.Int("JobLevel"))
            .Bytes(candidates);
        var item = ItemCatalog.Create(type, random: random) with
        {
            ItemLevel = (byte)level,
            ContentData = new Dictionary<string, string> { [Item.HeistContractContentKey] = Convert.ToHexString(bytes.ToArray()) },
        };
        if (q.IntOrNull("WorldAreasKey") == null) return item;

        var word = Title(q);
        int visual = ClientTables.Table("UniqueStashLayout").By("WordsKey")[word.Index].First().Int("ItemVisualIdentityKey");
        return item with
        {
            Rarity = ItemRarity.Unique, Identified = true, NameWords = [word.UInt("HASH32")],
            VisualIdentity = (ushort)ClientTables.Table("ItemVisualIdentity")[visual].Int("HASH16"),
        };
    }

    static void Cache(Player p, string kind, string id, List<ItemDrops.Drop> drops)
    {
        if (kind != "heist_cache" || !p.Character.LeagueQuestFlags.Contains(TutorialComplete)) return;
        var flags = p.Character.LeagueQuestFlags;
        var items = ItemsFor(p);
        int level = Math.Clamp(MapRunOf(p) is { Area.Level: > 0 } run ? run.Area.Level : ServerLevels.AreaLevel(p.Layout.Id), 1, 100);
        var ground = p.Instance.Ground.All().Select(g => g.Item.Item.TypeHash).ToHashSet();
        var candidates = new List<(ClientRow Quest, ItemCatalog.BaseType Type, double Weight)>();
        foreach (var q in ClientTables.Table("HeistQuestContracts"))
        {
            if (q.Index == 0 || !flags.Contains(q.Int("__col5"))
                || items.Row(Contract(q).Int("BaseItemTypesKey")) is not { } type
                || type.DropLevel > level || !Item.CanSerializeContract(type.Components)) continue;
            bool unique = q.IntOrNull("WorldAreasKey") != null;
            if (!unique && (flags.Contains(q.Int("__col4"))
                || p.Character.HasQuestFlag(Flag(q, "HaveQuest"))
                || q.IntOrNull("HaveObjective") != null && p.Character.HasQuestFlag(Flag(q, "HaveObjective"))
                || ground.Contains(type.Hash))) continue;
            candidates.Add((q, type, unique ? DropsFor(p).UniqueWeight(Title(q).Text("Text")!) : 1));
        }
        // One eligible chain per cache, with the normal unique-weight miss when only
        // finales remain. Relative story weights aren't published in HeistQuestContracts.
        var random = AreaRng(p);
        double roll = random.NextDouble() * Math.Max(1, candidates.Sum(c => c.Weight));
        foreach (var candidate in candidates)
        {
            if ((roll -= candidate.Weight) >= 0) continue;
            drops.Add(new(Roll(candidate.Quest, candidate.Type, level, random), candidate.Type));
            break;
        }
    }

    // Estimated: retail's rate is unpublished. Each open finale is tried at a tenth of its Smuggler's Cache
    // weight per reward-room chest, since a wing holds several of those chests.
    const double RewardRoomShare = 0.1;

    /// <summary>A unique finale from a reward-room chest (poewiki, 3.12.4b: "Reward Room Chests in Heists and Grand
    /// Heists can now contain Unique Contracts", once that client's quest contracts are completed). The chains are
    /// linear, so the finale's own preceding flag (__col5) covers the whole chain. Finales are repeatable and
    /// tradeable: holding or having completed one doesn't stop another.</summary>
    internal static Item? RewardRoomFinale(Player p, int level, Random random)
    {
        var flags = p.Character.LeagueQuestFlags;
        if (!flags.Contains(TutorialComplete)) return null;
        var items = ItemsFor(p);
        double roll = random.NextDouble();
        foreach (var q in ClientTables.Table("HeistQuestContracts"))
        {
            if (q.IntOrNull("WorldAreasKey") == null || !flags.Contains(q.Int("__col5"))
                || items.Row(Contract(q).Int("BaseItemTypesKey")) is not { } type
                || type.DropLevel > level || !Item.CanSerializeContract(type.Components)) continue;
            if ((roll -= DropsFor(p).UniqueWeight(Title(q).Text("Text")!) * RewardRoomShare) < 0)
                return Roll(q, type, level, random);
        }
        return null;
    }

    static InventoryItem? Carried(Player p, int baseRow) =>
        ItemsFor(p).Row(baseRow) is { } type ? ItemsOf(p).Items(Bag).FirstOrDefault(i => i.Item.TypeHash == type.Hash) : null;

    // The contract panel (3.29.3c, 0x1404bea40) folds quest adjustments into
    // the item's stats before adding equipment and rounding each fee separately.
    internal static void ApplyModifiers(HeistContractPlan plan, Dictionary<uint, int> stats)
    {
        if (plan.Quest is not { } q) return;
        void Add(uint stat, int amount) => stats[stat] = stats.GetValueOrDefault(stat) + amount;
        if (q.Index == 0)
        {
            Add(Stat.HeistContractNpcCostPlusPct, -95);
            Add(Stat.HeistContractTravelCostPlusPct, -95);
            Add(Stat.HeistContractGangCostPlusPct, -95);
        }
        if (q.Int("__col21") != 0) Add(Stat.HeistContractNpcCostPlusPct, -1000);
        if (q.Int("__col22") != 0) Add(Stat.HeistContractNoTravelCost, 1);
        // Only the first byte of the packed field is read for the peaceful Vox meeting.
        if ((q.Int("__col13") & 255) != 0) Add(Stat.MapMonstrousTreasureNoMonsters, 1);
    }

    public static string? Refusal(Player p, HeistContractPlan plan)
    {
        if (plan.Quest is not { } q) return null;
        var flags = p.Character.LeagueQuestFlags;
        // The preceding contract (__col5) only gates the drop (Cache). The client's own checks are
        // the briefing and the plant (ItemErrorHeistQuestNotStarted, ItemErrorHeistQuestMissingItem),
        // and a briefing row needs only the carried contract, so a held contract runs once briefed.
        bool done = flags.Contains(q.Int("__col4"));
        if (done && q.IntOrNull("WorldAreasKey") == null) return "You have already completed this contract.";
        if (!done && (!flags.Contains(q.Int("__col12")) || q.Index == 0 && !flags.Contains(866)))
            return "Speak to the client about this contract first.";
        if (q.IntOrNull("BaseItemTypesKey") is int plant && Carried(p, plant) is null)
            return $"Bring {ItemsFor(p).Row(plant)?.Name} with you.";
        return null;
    }

    // Older drops omitted the candidate list. Repair the mission slot when
    // Adiyah sees one, including contracts brought from a locker or stash.
    static Item? WithCandidates(Item item, int baseRow)
    {
        if (item.ContractBytes() is not { Length: 10 } data || Quest(baseRow) is not { } quest
            || Candidates(quest) is not { Length: > 0 } candidates || !HeistContractPlan.CanSign(item, baseRow)) return null;
        data[7] = (byte)candidates.Length;
        var content = new Dictionary<string, string>(item.ContentData!)
        {
            [Item.HeistContractContentKey] = Convert.ToHexString([.. data, .. candidates]),
        };
        return item with { ContentData = content };
    }

    // The unique contracts have Mods instead of Quest. Their briefing still depends on
    // HaveQuest, so keep that flag in step with the carried item while in the Harbour.
    static async Task SyncContracts(Player p)
    {
        if (!HeistTables.IsRogueHarbour(p.Layout.Id)) return;
        var bag = ItemsOf(p);
        const byte row = HeistTables.ContractMissionRow;
        var contract = bag.Items(row).FirstOrDefault();
        if (contract != null && ItemsFor(p).ByHash(contract.Item.TypeHash) is { } typeInSlot
            && WithCandidates(contract.Item, typeInSlot.Row) is { } fixedItem
            && bag.Change(row, contract.Id, current => current == contract.Item ? fixedItem : current) is { } updated)
            await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), bag.NextRevision(row),
                [contract.Id], [updated]), "0x00bf restore story contract candidates");
        var carried = bag.Items(Bag).Concat(bag.Items(row)).Select(i => i.Item.TypeHash).ToHashSet();
        foreach (var q in ClientTables.Table("HeistQuestContracts"))
        {
            if (q.IntOrNull("WorldAreasKey") == null || ItemsFor(p).Row(Contract(q).Int("BaseItemTypesKey")) is not { } type) continue;
            string flag = Flag(q, "HaveQuest");
            bool held = carried.Contains(type.Hash);
            if (held != p.Character.HasQuestFlag(flag)) await SetQuestFlags(p, [flag], held);
        }
    }

    static async Task<bool> HandIn(Player p, NpcCatalog.Talk talk)
    {
        if (talk.StartLeagueFlag is not (>= 800 and <= 832) || !HeistTables.IsRogueHarbour(p.Layout.Id)) return true;
        foreach (var q in ClientTables.Table("HeistQuestContracts"))
        {
            if (q.Int("__col4") != talk.StartLeagueFlag || q.IntOrNull("HaveObjective") == null) continue;
            var objective = ClientTables.Table("HeistObjectives")[q.Int("HeistObjectivesKey")];
            if (Carried(p, objective.Int("BaseItemType")) is not { } item || ItemsOf(p).Remove(Bag, item.Id) == null) return false;
            await Removed(p, item, Flag(q, "HaveObjective"));
            break;
        }
        // RunNpcOption sets the completion flag. The subsequent reward row owns the
        // actual marker stack and its once-per-league claim.
        return true;
    }

    static async Task Removed(Player p, InventoryItem item, string flag)
    {
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(Bag), ItemsOf(p).NextRevision(Bag),
            [item.Id], []), $"Heist turned in {item.Id}");
        await SetQuestFlags(p, [flag], false);
    }

    public static void Register(IModuleContext module, HeistMissionController missions)
    {
        string id = module.Manifest.Id;
        GameEvents.RewardItem.Add(id, (_, offer, item, type) => offer == 71 && Quest(type.Row) is { Index: 0 } tutorial
            ? Roll(tutorial, type, type.DropLevel, Random.Shared) : item);
        GameEvents.ChestDrops.Add(id, Cache);
        GameEvents.NpcOptionPicked.Add(id, HandIn);
        GameEvents.InventoryChanged.Add(id, (p, row) => row is Bag or HeistTables.ContractMissionRow
            ? SyncContracts(p) : Task.CompletedTask);
        GameEvents.MessagesHandled.Add(id, (p, ids) => ids.Contains(InstanceHeist.LockerMoveId)
            || ids.Contains(InstanceItems.MissionSlotMoveId) ? SyncContracts(p) : Task.CompletedTask);
        GameEvents.PlayerEntered.Add(id, SyncContracts);
        GameEvents.AreaQuestFlags.Add(id, p => p.Instance is { } instance && Active(instance) is { } tracker
            && HeistTrip.IsOwner(p) ? tracker.Flags : []);
        RegisterTargets(id, missions);
    }

    // Keep the mission and contraband flags on the instance. A relog to the
    // Harbour after a failed run must not leave the character in an active heist.
    const string Phase = "Heist.quest.phase";

    sealed class Tracker(InstanceState instance)
    {
        public volatile string[] Flags = instance.ContentState.TryGetValue(Phase, out var text) ? text.Split(',') : [];
        public HeistContractPlan? Plan;
        public (int X, int Y)? Goal;
        public int Alarm;
        public Conversation? Dialogue;
        public bool ShowingEscape;

        public bool Add(string[] flags)
        {
            lock (this)
            {
                var next = Flags.Union(flags).ToArray();
                if (next.Length == Flags.Length) return false;
                instance.ContentState[Phase] = string.Join(',', next);
                Flags = next;
                return true;
            }
        }
    }
    static readonly ConditionalWeakTable<InstanceState, Tracker> Tracks = new();

    static Tracker Get(InstanceState instance) => Tracks.GetValue(instance, static state => new(state));

    static Tracker? Active(InstanceState instance) => Tracks.TryGetValue(instance, out var tracker) ? tracker
        : instance.ContentState.ContainsKey(Phase) ? Get(instance) : null;

    public static void Clear(InstanceState instance)
    {
        instance.ContentState.TryRemove(Phase, out _);
        instance.ContentState.TryRemove(ConversationKey, out _);
        Tracks.Remove(instance);
    }

    static Task Track(Player p, params string[] flags) => Get(p.Instance).Add(flags)
        ? SendPlayerQuestFlags(p, $"Heist phase {string.Join(", ", flags)}") : Task.CompletedTask;

    public static async Task Start(Player p, HeistContractPlan plan)
    {
        if (plan.Quest is not { } q) return;
        await SetQuestFlags(p, [Flag(q, "HaveQuest")], false);
        await Track(p, Flag(q, "QuestActive"), "HeistMissionInArea");
    }

    // Module reload drops references to the previous code's plan and level objects.
    // Rebuild geometry only. The instance still owns the actors and objective claim.
    static void EnteredWing(Player p, Tracker tracker, HeistContractPlan plan)
    {
        if (tracker.Plan != null) return;
        if (!tracker.Flags.Contains("HeistMissionReachedObjective"))
        {
            if (plan.Quest is { Index: 0 }) tracker.Goal = TutorialGoal(p.Layout.Level!, plan);
            else if (Target(p.Layout.Level) is { } target) tracker.Goal = (target.X, target.Y);
        }
        tracker.Plan = plan;
    }

    public static async Task Enter(Player p, HeistContractPlan plan)
    {
        if (plan.Quest is not { } q || HeistExtraction.Taken(p, plan)) return;
        if (HeistTrip.IsOwner(p))
        {
            EnteredWing(p, Get(p.Instance), plan);
            await Track(p, Flag(q, "QuestActive"), "HeistMissionInArea", "HeistMissionEnteredWing");
        }
        if (plan.BossRecord != 0) await Arena(p, plan, q);
        else if (q.Index != 0) await PlaceTarget(p, plan);
    }

    public static Task Acquired(Player p, HeistContractPlan plan) =>
        plan.Quest is { } q && q.IntOrNull("HaveObjective") != null
            ? Track(p, Flag(q, "HaveObjective"), "HeistMissionAcquiredObjective")
            : Track(p, "HeistMissionAcquiredObjective");

    // QuestStates use a league flag for the in-wing escape prompts (e.g.
    // 1514) and for the next NPC after each boss (e.g. 1533). Only the
    // owner's client sees the provisional flag until extraction commits it.
    static Task ShowEscape(Player p, Tracker tracker, HeistContractPlan plan)
    {
        if (tracker.ShowingEscape || plan.Quest is not { } q
            || plan.BossRecord == 0 && q.Index is not (2 or 3 or 5 or 13 or 31 or 32)
            || !tracker.Flags.Contains("HeistMissionAcquiredObjective")) return Task.CompletedTask;
        tracker.ShowingEscape = true;
        return PlayerOf(p).Send(InstanceEntities.PlayerLeagueQuestFlagsUpdate(p.Id,
            Quests.League.Bits(p.Character.LeagueQuestFlags.Append(q.Int("__col4")))), "Heist escape prompt");
    }

    public static Task RestorePrompt(Player p) => HeistTrip.IsOwner(p) && Active(p.Instance) is { ShowingEscape: true }
        ? PlayerOf(p).Send(InstanceEntities.PlayerLeagueQuestFlagsUpdate(p.Id,
            Quests.League.Bits(p.Character.LeagueQuestFlags)), "Heist clear escape prompt")
        : Task.CompletedTask;

    public static async Task Complete(Player p, HeistContractPlan plan)
    {
        if (plan.Quest is not { } q) return;
        Clear(p.Instance);
        if (q.IntOrNull("HaveObjective") != null)
        {
            // QuestStates 1441, 1452, 1471 and 1482 track safe delivery to
            // Whakano or Faustus separately from handing them the item.
            int delivered = q.Index switch { 24 => 890, 25 => 891, 27 => 893, 28 => 894, _ => 0 };
            try { await SetQuestFlags(p, [Flag(q, "HaveObjective")]); }
            finally { if (delivered > 0) await SetLeagueQuestFlags(p, [delivered]); }
        }
        else await SetLeagueQuestFlags(p, [q.Int("__col4")]);
        await SendPlayerQuestFlags(p, "Heist mission completed");
    }
}
