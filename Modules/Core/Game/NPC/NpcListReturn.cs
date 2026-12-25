using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // How long a closed window waits before the option list comes back. A click on the ground or on an object closes the
    // window too: its walk (C→S 0x18e, 0x18f, 0x25, 0x24) arrives with the 0x85, and up to 0.1 s after a sale's 0xb1.
    const double NpcWindowCloseSeconds = .05, NpcSaleCloseSeconds = .15;
    // The list (0x84 with an NPC) goes out with the area's frame, behind the quest flags; a reward window (0xc0, 0x87) at
    // once. The next reward waits until the list is out, or the list would hide it.
    const double NextNpcRewardSeconds = .05;
    // A module reload drops the timer: after this, another 0x85 is answered as usual.
    const double NpcListReturnExpirySeconds = 1;
    // Recent walk or object click while an NPC window was open (covers moves arriving just before 0x85/0xb1).
    sealed class NpcWalkOffMark { public double At; }
    static readonly Store<Player, NpcWalkOffMark> NpcWalkOffAt = new();

    /// <summary>Clears all per-player NPC dialogue, window, reward, and pending list-return state.</summary>
    public static void ClearNpcDialogueState(Player player)
    {
        ClearPendingTalk534(player);
        player.TalkingTo = 0;
        player.InNpcTalk = false;
        player.NpcWindowOpen = false;
        player.NpcOptionPicked = false;
        player.NpcListReturn = null;
        lock (player.Npcs)
        {
            player.NpcFinishFlag = null;
            player.NpcFinishLeagueFlag = null;
        }
        player.NpcTalkScript = null;
        player.NpcRewardOffer = null;
        player.NpcRewardItems.Clear();
        NpcWalkOffAt.Remove(player);
    }

    static void ForgetNpcWalkOff(Player player) => NpcWalkOffAt.Remove(player);

    static bool HasCompetingPanelForNpcList(Player player, bool includeModuleWindow) =>
        player.Trade is not null || player.StashOpen || player.GuildStashOpen || player.TradeStashOpen
        || player.BenchOpen || (includeModuleWindow && player.ModuleWindow is not null);

    /// <summary>Ends any active NPC dialogue/shop/sale before opening an unrelated panel (stash, guild stash) so a
    /// client-side panel close (0x140dc2640) never bounces back to the NPC's option list over the new panel.</summary>
    public static async Task CloseNpcForOtherPanel(Player player, string log)
    {
        bool hadSale;
        bool hadDialogue;
        lock (player.Npcs)
        {
            hadSale = player.Sale is not null;
            hadDialogue = player.TalkingTo != 0 || player.Shop is not null || hadSale
                || player.InNpcTalk || player.NpcWindowOpen || player.NpcRewardOffer is not null
                || player.NpcListReturn is not null || player.NpcTalkScript is not null;
        }
        if (!hadDialogue) return;
        player.NpcWindowOpen = false;
        player.NpcOptionPicked = false;
        player.NpcListReturn = null;
        NpcWalkOffAt.Remove(player);
        await GameEvents.RunNpcDialogueClosing(player);
        await FlushPendingNpcFinishFlags(player);
        await FlushPendingTalk534OnTeardown(player);
        ClearNpcDialogueState(player);
        lock (player.Npcs) player.Shop = null;
        if (!hadSale) await Send(player, InstanceNpcs.Talk(0), log);
    }

    /// <summary>Whether closing the NPC window that is open now leads back to the NPC's option list: a quest's reward
    /// window, or one picked from that list (a shop, a sale). A window the click's shortcut opened never showed the list.</summary>
    public static bool NpcWindowHasList(Player player)
    {
        uint id = player.TalkingTo;
        if (id == 0 || player.InNpcTalk || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        if (HasCompetingPanelForNpcList(player, includeModuleWindow: false)) return false;
        if (player.NpcRewardOffer is null && !(player.NpcWindowOpen && player.NpcOptionPicked)) return false;
        if (NpcWalkOffAt.TryGetValue(player, out var walked)
            && AreaTime(player) - Volatile.Read(ref walked.At) is >= 0 and < NpcSaleCloseSeconds)
            return false;
        lock (player.Npcs)
            return player.Npcs.GetValueOrDefault(id) is { } npc && npc.Npc.Id != TutorialObjects.Exile;
    }

    static bool NpcListReturning(Player player)
    {
        if (player.NpcListReturn is not { ListShown: false } pending) return false;
        if (pending.Npc == player.TalkingTo && AreaTime(player) - pending.At < NpcListReturnExpirySeconds)
            return true;
        if (ReferenceEquals(player.NpcListReturn, pending)) player.NpcListReturn = null;
        return false;
    }

    // The client hides its NPC windows when 0x84 0xff comes (0x140dc9fb0) and shows the list without a new greeting, as
    // its dialogue is still open (0x142150700).
    static void ReturnToNpcList(Player player, uint id, double seconds)
    {
        var pending = new NpcListReturn(id, AreaTime(player), listShown: false);
        player.NpcListReturn = pending;
        AfterAsPlayer(player, seconds, async _ =>
        {
            if (!ReferenceEquals(player.NpcListReturn, pending)) return;
            player.NpcListReturn = null;
            if (player.Closed || player.LeavingArea) return;
            if (player.TalkingTo != id || player.InNpcTalk || player.NpcWindowOpen || player.NpcRewardOffer is not null
                || player.Shop is not null || player.Sale is not null) return;
            bool present;
            lock (player.Npcs) present = player.Npcs.ContainsKey(id);
            if (pending.WalkedOff || !present || player.PlayerLife == 0
                || HasCompetingPanelForNpcList(player, includeModuleWindow: true))
            {
                ClearNpcDialogueState(player);
                await Send(player, InstanceNpcs.Talk(0), "0x0084 object 0: npc window closed by walking off");
                return;
            }
            await Send(player, InstanceNpcs.Talk(id), $"0x0084 npc 0x{id:x}: back to the options (window closed)");
        });
    }

    /// <summary>The player cancelled a sale picked from the NPC's list: the list comes back. The caller has checked
    /// <see cref="NpcWindowHasList"/> before closing it.</summary>
    public static void ReturnToNpcListAfterSale(Player player)
    {
        player.NpcWindowOpen = false;
        ReturnToNpcList(player, player.TalkingTo, NpcSaleCloseSeconds);
    }

    // A walk or a click on an object: the window was closed by walking off, so the dialogue ends.
    static void WalkOffNpcList(Player player)
    {
        if (player.NpcListReturn is { } pending) pending.WalkedOff = true;
        if (player.NpcWindowOpen || player.NpcRewardOffer is not null)
            Volatile.Write(ref NpcWalkOffAt.GetOrCreateValue(player).At, AreaTime(player));
    }

    /// <summary>After a claimed quest reward: the NPC's option list, then its next pending talk or reward, as after a talk.</summary>
    public static async Task ContinueAfterNpcReward(Player player)
    {
        uint id = player.TalkingTo;
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(id);
        if (npc is null || npc.Npc.Id == TutorialObjects.Exile || player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            ClearNpcDialogueState(player);
            if (!player.Closed && !player.LeavingArea)
                await Send(player, InstanceNpcs.Talk(0), "0x0084 quest reward claimed: dialogue ended");
            return;
        }
        // First the list, always: it hides the reward window, which still listens to the old inventory 0x600. Another
        // reward's 0xc0 replaces that inventory.
        await Send(player, InstanceNpcs.Talk(id), $"0x0084 npc 0x{id:x}: back to the options (quest reward claimed)");
        var pending = new NpcListReturn(id, AreaTime(player), listShown: true);
        player.NpcListReturn = pending;
        AfterAsPlayer(player, NextNpcRewardSeconds, async _ =>
        {
            // Closed, or an option picked meanwhile.
            if (!ReferenceEquals(player.NpcListReturn, pending)) return;
            player.NpcListReturn = null;
            if (player.Closed || player.LeavingArea || player.TalkingTo != id || player.InNpcTalk
                || player.NpcWindowOpen || player.NpcRewardOffer is not null
                || player.Shop is not null || player.Sale is not null
                || HasCompetingPanelForNpcList(player, includeModuleWindow: true)
                || pending.WalkedOff || player.PlayerLife == 0) return;
            await ContinueQuestConversation(player, id);
        });
    }
}
