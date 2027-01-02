using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

static partial class VendorsRules
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadRulesNpcsData()
    {
        VendorSales = new(Items, "data", Game.Uniques, Game.Drops);
    }

    internal static VendorRecipes VendorSales = default!;

    static bool HasAvailableReward(Player player, NpcCatalog.Npc npc, int offer)
    {
        if (Program.LeagueFor(player).Rules.QuestRewardsAtAnyNpc) return true;
        var flags = Quests.Names(PlayerQuestFlags(player));
        if (!GameEvents.UsesNpcLeagueFlags(player, npc))
            return Npcs.HasAvailableReward(npc, offer, flags);
        HashSet<int> leagueFlags = player.Character.LeagueQuestFlagsSnapshot();
        return Npcs.HasAvailableReward(npc, offer, flags, leagueFlags);
    }

    // Every offer publishes a fresh dictionary. Keep its identity across sends so finishing a claim
    // cannot empty a replacement offer, even if the same NPC reopened the same row.
    sealed record RewardWindow(int Offer, uint Speaker, SpawnedNpc Npc, uint Revision, Dictionary<uint, Item> Items)
    {
        public static RewardWindow? ReadLocked(Player player) =>
            ActiveNpcReward(player) is int offer
            && player.Npcs.GetValueOrDefault(player.TalkingTo) is { } npc
                ? new(offer, player.TalkingTo, npc, player.NpcDialogueRevision, player.NpcRewardItems) : null;

        public bool CurrentLocked(Player player) => player.TalkingTo == Speaker
            && player.NpcDialogueRevision == Revision && ReferenceEquals(player.NpcRewardItems, Items)
            && ReferenceEquals(player.Npcs.GetValueOrDefault(Speaker), Npc);

        // Eligibility and placement callbacks can replace the offer. Serialize the final
        // check and save with dialogue replacement and promotion to player trade.
        public T? Commit<T>(Player player, Func<T> claim)
        {
            lock (player.Npcs)
                return CurrentLocked(player) && ActiveNpcReward(player) == Offer ? claim() : default;
        }

        public async Task<bool> Close(Player player)
        {
            uint[] ids;
            lock (player.Npcs)
            {
                if (!CurrentLocked(player) || player.NpcRewardOffer != Offer) return false;
                ids = [.. Items.Keys];
                // The client still needs the list or a close while the inventory and flags go out.
                player.NpcListReturn = new(Speaker, AreaTime(player), listShown: false);
                player.NpcRewardOffer = null;
                Items.Clear();
                player.InNpcTalk = false;
                player.NpcFinishFlag = null;
                player.NpcFinishLeagueFlag = null;
            }
            await Send(player, InstanceItems.InventoryChange(0x600, 1, ids, [], NpcShops.Manager),
                $"0x00bf quest reward offer {Offer}: all choices removed", still: () =>
                {
                    lock (player.Npcs) return CurrentLocked(player) && player.NpcRewardOffer is null;
                });
            return true;
        }
    }

    internal static bool IsGoldNpcReward(Player player, uint itemId)
    {
        Item? reward;
        lock (player.Npcs)
            if (player.NpcRewardOffer is null || !player.NpcRewardItems.TryGetValue(itemId, out reward)) return false;
        return ItemsFor(player).ByHash(reward.TypeHash) is { } rewardType
            && (rewardType.Class == ItemDrops.GoldClass || rewardType.Id == ItemDrops.GoldId);
    }

    internal static async Task ClaimNpcReward(Player player, uint itemId,
        byte row = PlayerInventories.MainInventory, byte? x = null, byte? y = null)
    {
        RewardWindow? window;
        Item? reward;
        lock (player.Npcs)
        {
            window = RewardWindow.ReadLocked(player);
            if (window is null || !window.Items.TryGetValue(itemId, out reward)) return;
        }
        int offer = window.Offer;
        if (!HasAvailableReward(player, window.Npc.Npc, offer)) return;
        var catalog = QuestRewardCatalog.Load(hardMode: LeagueFor(player).HardMode, supportGems: LeagueFor(player).Rules.SupportGemRewards);
        if (catalog.Find(offer) is not { } data) return;
        var items = ItemsOf(player);
        var rewardType = ItemsFor(player).ByHash(reward.TypeHash);
        var quest = rewardType?.Quest;
        bool expandedAllowed = ExpandedInventoryGranted(player);
        var leagueStash = data.TakenLeagueFlag is null ? null : PersonalStashOf(player);
        if (rewardType is not null && (rewardType.Class == ItemDrops.GoldClass || rewardType.Id == ItemDrops.GoldId))
        {
            uint amount = Math.Max(1u, reward.StackSize);
            var stash = PersonalStashOf(player);
            if (window.Commit(player, () => QuestRewardCatalog.ClaimGold(CharacterName(player), data.TakenFlag, quest,
                stash, amount, data.TakenLeagueFlag, leagueStash)) is not uint totalGold) return;
            await Send(player, InstanceEntities.Gold(totalGold), $"0x02aa gold quest reward: {totalGold} (+{amount})");
            await FinishClaimedNpcReward(player, window, data, quest);
            return;
        }
        if (x is byte px && y is byte py)
        {
            if (!await ClaimNpcItemAt(player, reward, row, px, py, () =>
                window.Commit(player, () => QuestRewardCatalog.ClaimAt(CharacterName(player), data.TakenFlag, quest, items,
                    reward, ShapeOf, row, px, py, expandedAllowed, data.TakenLeagueFlag, leagueStash, data.Reclaimable)))) return;
        }
        else
        {
            // A league quest flag taken flag is read and set in the account's stash inside the claim's transaction.
            var claimed = window.Commit(player, () => QuestRewardCatalog.Claim(CharacterName(player), data.TakenFlag, quest,
                items, reward, ShapeOf, row, expandedAllowed, data.TakenLeagueFlag, leagueStash, data.Reclaimable));
            if (claimed is null) return;
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                items.NextRevision(row), claimed.RemovedIds, claimed.AddedItems), "0x00bf claimed quest reward");
        }
        await FinishClaimedNpcReward(player, window, data, quest);
    }

    internal static async Task ClaimNpcRewardIntoSocket(Player player, InstanceNpcs.BuyAndSocket buy)
    {
        RewardWindow? window;
        Item? reward;
        lock (player.Npcs)
        {
            window = RewardWindow.ReadLocked(player);
            if (window is null || !window.Items.TryGetValue(buy.OfferItemId, out reward)) return;
        }
        int offer = window.Offer;
        if (!HasAvailableReward(player, window.Npc.Npc, offer)) return;
        var catalog = QuestRewardCatalog.Load(hardMode: LeagueFor(player).HardMode, supportGems: LeagueFor(player).Rules.SupportGemRewards);
        if (catalog.Find(offer) is not { } data) return;
        if (PlayerInventories.Row(buy.InventoryId) is not byte targetRow)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0089 quest reward socket {buy}: refused (unknown inventory)");
            return;
        }
        var items = ItemsOf(player);
        var rewardType = ItemsFor(player).ByHash(reward.TypeHash);
        if (rewardType is not null && (rewardType.Class == ItemDrops.GoldClass || rewardType.Id == ItemDrops.GoldId)) return;
        var quest = rewardType?.Quest;
        var leagueStash = data.TakenLeagueFlag is null ? null : PersonalStashOf(player);
        bool equipped = ItemModStats.EquipmentRows.Contains(targetRow);
        (InventoryItem Item, InventoryItem? Displaced)? result = null;
        string why = "";
        string? missing = null;
        using (ProjectileMutation(player, advance: false, phase: "quest reward gem socket"))
        {
            IReadOnlyList<PlayerSkillSource> displacedSources = [];
            var host = items.Items(targetRow).FirstOrDefault(i => i.Id == buy.TargetItemId);
            if (equipped && host is not null
                && buy.Socket < host.Item.Sockets.Count && host.Item.Sockets[(int)buy.Socket].Gem is { } oldGem)
                displacedSources = GemSourceRowsLocked(player, host.Id, (int)buy.Socket, oldGem);
            // The client checks a gem's requirements only for a worn host (0x141d6a850); a backpack or weapon-set-II
            // target takes any gem.
            if (Worn(new ItemMoves.Spot(null, targetRow, buy.TargetItemId))
                && GemRequirementsUnmetAt(player, reward, null, targetItemId: buy.TargetItemId,
                    targetSocket: GemTargetSocket(host, buy.Socket)) is { } unmet)
                missing = unmet;
            else
            {
                result = window.Commit(player, () => QuestRewardCatalog.ClaimIntoSocket(CharacterName(player), data.TakenFlag,
                    quest, items, reward, targetRow, buy.TargetItemId, (int)buy.Socket, ShapeOf, out why,
                    data.TakenLeagueFlag, leagueStash, data.Reclaimable));
                if (result is not null && equipped)
                {
                    if (result.Value.Displaced is { } displaced)
                    {
                        RetireDirectMinionSourcesLocked(player, displacedSources);
                        ForgetGemActivation(player, displaced.Item);
                    }
                    RecomputePoolsAndSpeed(player);
                    ReconcileBeastCompanionsLocked(player);
                }
            }
        }
        if (missing is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0089 quest reward socket {buy}: refused ({missing})");
            return;
        }
        if (result is not var (updatedHost, displacedGem))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0089 quest reward socket {buy}: refused ({why})");
            return;
        }
        if (displacedGem is not null)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [], [displacedGem]),
                $"0x00bf cursor: hold displaced gem {displacedGem.Id} from socket {buy.Socket}");
        await Send(player, InstanceItems.InventoryChange(buy.InventoryId, items.NextRevision(targetRow),
            [updatedHost.Id], [updatedHost]),
            $"0x00bf inventory {buy.InventoryId}: item {updatedHost.Id} with quest reward gem in socket {buy.Socket}");
        if (equipped) await SendEquipment(player, items);
        await FinishClaimedNpcReward(player, window, data, quest);
    }

    static async Task FinishClaimedNpcReward(Player player, RewardWindow window, QuestRewardCatalog.Offer data, QuestItemFlags? quest)
    {
        bool closed = await window.Close(player);
        // The taken flag (or, for a quest item, its pickup flags: an Act 1 book's HaveRewardBook), in memory and to the client.
        var takenFlags = new List<string>();
        if (data.TakenFlag is { } taken) takenFlags.Add(taken);
        if (quest is not null) takenFlags.AddRange(new[] { quest.Grant, quest.Extra, quest.Extra2 }.OfType<string>());
        if (takenFlags.Count > 0) await SetQuestFlags(player, takenFlags);
        // The claim saved the league flag already; this applies it in memory and sends it.
        if (data.TakenLeagueFlag is int league) await SetLeagueQuestFlags(player, [league]);
        lock (player.Npcs)
            if (!closed || !window.CurrentLocked(player) || player.InNpcTalk || player.NpcWindowOpen) return;
        if (await VendorsFeature.BeginLillyGemIntroduction(player, window.Speaker, window.Npc)) return;
        await ContinueAfterNpcReward(new NpcDialogue(player, window.Speaker, window.Revision));
    }

    internal static async Task ClaimAllNpcRewards(Player player)
    {
        RewardWindow? window;
        KeyValuePair<uint, Item>[] choices;
        lock (player.Npcs)
        {
            window = RewardWindow.ReadLocked(player);
            if (window is null) return;
            choices = [.. window.Items];
        }
        int offer = window.Offer;
        if (!HasAvailableReward(player, window.Npc.Npc, offer)) return;
        var catalog = QuestRewardCatalog.Load(hardMode: LeagueFor(player).HardMode, supportGems: LeagueFor(player).Rules.SupportGemRewards);
        if (catalog.Find(offer) is not { Reclaimable: true } data) return;
        var items = ItemsOf(player);
        var itemCatalog = ItemsFor(player);
        var rewards = choices
            .OrderBy(kv => kv.Key)
            .Select(kv => (kv.Key, kv.Value, itemCatalog.ByHash(kv.Value.TypeHash)?.Quest))
            .ToArray();
        bool expanded = ExpandedInventoryGranted(player);
        var stash = data.TakenLeagueFlag is null ? null : PersonalStashOf(player);
        var claimed = window.Commit(player, () => QuestRewardCatalog.ClaimAll(CharacterName(player), data.TakenFlag,
            items, rewards, ShapeOf, expanded, data.TakenLeagueFlag, stash, data.Reclaimable));
        if (claimed is null) return;
        if (claimed.AddedMain.Count > 0 || claimed.RemovedMainIds.Count > 0)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                items.NextRevision(PlayerInventories.MainInventory), claimed.RemovedMainIds, claimed.AddedMain),
                $"0x00bf claimed {claimed.AddedMain.Count} quest reward(s) (take all)");
        if (claimed.AddedExpanded.Count > 0 || claimed.RemovedExpandedIds.Count > 0)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.ExpandedInventory),
                items.NextRevision(PlayerInventories.ExpandedInventory), claimed.RemovedExpandedIds, claimed.AddedExpanded),
                $"0x00bf claimed {claimed.AddedExpanded.Count} quest reward(s) into expanded inventory (take all)");
        bool closed = await window.Close(player);
        if (claimed.GrantedFlags.Count > 0) await SetQuestFlags(player, claimed.GrantedFlags);
        if (claimed.LeagueFlagSet && data.TakenLeagueFlag is int league) await SetLeagueQuestFlags(player, [league]);
        lock (player.Npcs)
            if (!closed || !window.CurrentLocked(player) || player.InNpcTalk || player.NpcWindowOpen) return;
        await ContinueAfterNpcReward(new NpcDialogue(player, window.Speaker, window.Revision));
    }
}
