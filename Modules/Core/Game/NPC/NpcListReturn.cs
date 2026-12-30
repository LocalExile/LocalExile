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
    // Recent walk, object click or answered close (covers moves arriving just before 0x85/0xb1).
    sealed class NpcWalkOffMark
    {
        public double At;
        public uint? ClosedRevision;
        // A station handoff whose speaker close already went out; a companion 0x85 cancels it.
        public NpcDialogue? Answered;
    }
    static readonly Store<Player, NpcWalkOffMark> NpcWalkOffAt = new();

    // A single volatile flag can be sampled on its own. Publish related fields and inspect the
    // mutable reward choices under the same lock as the speaker and the open shop.
    internal static bool HasActiveNpcPanel(Player player)
    {
        lock (player.Npcs)
            return player.Sale is not null || player.Shop is not null || player.TalkingTo != 0
                || player.InNpcTalk || player.NpcWindowOpen || player.NpcListReturn is not null
                || player.NpcRewardOffer is not null || player.NpcTalkScript is not null;
    }

    internal static NpcSale? ActiveNpcSale(Player player)
    {
        lock (player.Npcs) return player.Sale;
    }

    internal static OpenShop? ActiveNpcShop(Player player)
    {
        lock (player.Npcs)
            return player.Shop is { } shop && player.TalkingTo != 0
                && ReferenceEquals(player.Npcs.GetValueOrDefault(player.TalkingTo), shop.Npc)
                && !player.Closed && !player.LeavingArea && player.PendingTransfer is null && player.PlayerLife > 0
                && !player.InNpcTalk && player.Sale is null && player.NpcRewardOffer is null
                && !HasCompetingPanelForNpcList(player, includeModuleWindow: true)
                ? shop : null;
    }

    static bool CanShowNpcReward(Player player) =>
        player.TalkingTo != 0 && player.Npcs.ContainsKey(player.TalkingTo)
        && !player.Closed && !player.LeavingArea && player.PendingTransfer is null && player.PlayerLife > 0
        && player.Shop is null && player.Sale is null && !HasCompetingPanelForNpcList(player, includeModuleWindow: true);

    internal static int? ActiveNpcReward(Player player)
    {
        lock (player.Npcs)
            return player.NpcRewardOffer is int offer && player.NpcRewardItems.Count > 0
                && !player.InNpcTalk && CanShowNpcReward(player) ? offer : null;
    }

    // An NPC leaving the area must not end a conversation with its replacement.
    public static bool EndNpcTalk(Player player, uint? speaker = null)
    {
        lock (player.Npcs)
        {
            if (speaker is not null && player.TalkingTo != speaker) return false;
            bool talking = player.TalkingTo != 0;
            player.TalkingTo = 0;
            player.PendingNpcPage = null;
            player.NpcListReturn = null;
            player.InNpcTalk = false;
            return talking;
        }
    }

    /// <summary>Clears all per-player NPC dialogue, window, reward, and pending list-return state.</summary>
    public static void ClearNpcDialogueState(Player player)
    {
        lock (player.Npcs)
        {
            ClearPendingTalk534(player);
            player.NpcClosedRevision = ++player.NpcDialogueRevision;
            player.Shop = null;
            player.TalkingTo = 0;
            player.PendingNpcPage = null;
            player.InNpcTalk = false;
            player.NpcWindowOpen = false;
            player.NpcOptionPicked = false;
            player.NpcListReturn = null;
            player.NpcFinishFlag = null;
            player.NpcFinishLeagueFlag = null;
            player.NpcTalkScript = null;
            player.NpcRewardOffer = null;
            player.NpcRewardItems.Clear();
            NpcWalkOffAt.Remove(player);
        }
    }

    static void ForgetNpcWalkOff(Player player) => NpcWalkOffAt.Remove(player);

    static bool HasCompetingPanelForNpcList(Player player, bool includeModuleWindow) =>
        player.Trade is not null || player.StashOpen || player.GuildStashOpen || player.TradeStashOpen
        || Volatile.Read(ref player.BenchOpen) || (includeModuleWindow && player.ModuleWindow is not null);

    /// <summary>Ends any active NPC dialogue/shop/sale before opening an unrelated panel (stash, guild stash) so a
    /// client-side panel close (0x140dc2640) never bounces back to the NPC's option list over the new panel.</summary>
    public static Task CloseNpcForOtherPanel(Player player, string log) =>
        CloseNpcForOtherPanel(player, log, null);

    internal static async Task<NpcDialogue?> CloseNpcForOtherPanel(Player player, string log, int? action,
        NpcDialogue? expected = null)
    {
        NpcDialogue dialogue;
        NpcSale? sale;
        NpcListReturn? closing;
        lock (player.Npcs)
        {
            dialogue = expected ?? new(player, player.TalkingTo, player.NpcDialogueRevision);
            action ??= dialogue.Action;
            if (!dialogue.Current() || player.PendingTransfer is not null
                || action is int walk && (!PlayerActionCurrent(player, walk) || player.Trade is not null)) return null;
            if (!HasActiveNpcPanel(player))
            {
                // A service can close its dialogue before loading its screen. An unrelated
                // panel also supersedes that pending continuation when no speaker remains.
                return AdvanceNpcDialogue(player, 0, action);
            }
            // Once the grids start closing, a short walk can cancel the incoming panel but
            // cannot undo the close. Only a replacement dialogue or option may supersede it.
            dialogue = new(player, dialogue.Id, dialogue.Revision);
            player.Shop = null;
            sale = player.Sale;
            player.NpcWindowOpen = false;
            // The speaker still needs a terminal response if a trade takes over during
            // closing hooks or finish effects, before the station can reserve its UI.
            closing = action is not null && dialogue.Id != 0
                ? new(dialogue.Id, AreaTime(player), listShown: false) : null;
            player.NpcListReturn = closing;
            player.NpcOptionPicked = false;
            NpcWalkOffAt.Remove(player);
        }
        await GameEvents.RunNpcDialogueClosing(player, Closing);
        lock (player.Npcs)
        {
            // A closing subscriber may have ended the sale and sent Talk(0) itself.
            if (sale?.ClosedDialogueRevision == player.NpcClosedRevision
                && player.NpcDialogueRevision == player.NpcClosedRevision && !HasActiveNpcPanel(player))
            {
                var closed = AdvanceNpcDialogue(player, 0, action);
                if (closing?.CloseRequested == true || !closed.Current()) return null;
                MarkAnsweredNpcDeparture(player, closed);
                return closed;
            }
            if (!Closing() || player.Sale is not null) return null;
        }
        await FlushPendingNpcFinishFlags(dialogue);
        await FlushPendingTalk534OnTeardown(dialogue);
        NpcDialogue terminal;
        NpcDialogue? successor;
        lock (player.Npcs)
        {
            if (!Closing() || player.Sale is not null) return null;
            // A trailing close cancels the incoming panel, but the speaker still needs Talk(0).
            // Trade can also supersede the station while that terminal response waits for output.
            terminal = NpcDialogue.Close(player);
            successor = closing?.CloseRequested == true ? null : AdvanceNpcDialogue(player, 0, action);
            if (successor is not null) MarkAnsweredNpcDeparture(player, successor);
        }
        await terminal.SendClose(log);
        if (successor is { } pending && pending.Current()) return pending;
        return null;

        // An option can replace the original window without starting another walk or changing speakers.
        bool Closing()
        {
            lock (player.Npcs)
                return dialogue.Current() && !player.NpcOptionPicked && !player.NpcWindowOpen
                    && (player.Sale is null || player.Sale == sale) && player.Shop is null;
        }
    }

    /// <summary>Whether closing the NPC window that is open now leads back to the NPC's option list: a quest's reward
    /// window, or one picked from that list (a shop, a sale). A window the click's shortcut opened never showed the list.</summary>
    public static bool NpcWindowHasList(Player player)
    {
        lock (player.Npcs)
        {
            uint id = player.TalkingTo;
            if (id == 0 || player.InNpcTalk || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
            if (HasCompetingPanelForNpcList(player, includeModuleWindow: false)) return false;
            if (player.NpcRewardOffer is null && !(player.NpcWindowOpen && player.NpcOptionPicked)) return false;
            if (RecentNpcWalk(player) is not null) return false;
            return player.Npcs.GetValueOrDefault(id) is { } npc && npc.Npc.Id != TutorialObjects.Exile;
        }
    }

    static NpcWalkOffMark? RecentNpcWalk(Player player) => NpcWalkOffAt.TryGetValue(player, out var walked)
        && AreaTime(player) - walked.At is >= 0 and < NpcSaleCloseSeconds ? walked : null;

    // Under Npcs. A station successor needs its speaker's answered departure until it opens or is replaced.
    static void MarkAnsweredNpcDeparture(Player player, NpcDialogue successor)
    {
        var mark = NpcWalkOffAt.GetOrCreateValue(player);
        mark.At = AreaTime(player);
        mark.Answered = successor;
    }

    // Under Npcs. Reserves the next dialogue revision; an answered station departure follows its successor.
    static NpcDialogue AdvanceNpcDialogue(Player player, uint id, int? action)
    {
        lock (player.Npcs)
        {
            uint previous = player.NpcDialogueRevision;
            var next = new NpcDialogue(player, id, ++player.NpcDialogueRevision, action);
            if (NpcWalkOffAt.TryGetValue(player, out var mark) && mark.Answered?.Revision == previous)
                mark.Answered = next;
            return next;
        }
    }

    /// <summary>Cancels a still-closed station successor after its terminal response already went out.</summary>
    public static void CancelAnsweredNpcDeparture(Player player)
    {
        lock (player.Npcs)
        {
            uint previous = player.NpcDialogueRevision;
            uint revision = ++player.NpcDialogueRevision;
            if (NpcWalkOffAt.TryGetValue(player, out var mark) && mark.Answered?.Revision == previous)
            {
                mark.Answered = null;
                mark.At = AreaTime(player);
                mark.ClosedRevision = revision;
            }
        }
    }

    // An admitted station keeps the closed-revision guard so a trailing companion 0x85 is still suppressed.
    static void AdmitAnsweredNpcDeparture(Player player, uint revision)
    {
        lock (player.Npcs)
        {
            if (NpcWalkOffAt.TryGetValue(player, out var mark) && mark.Answered?.Revision == revision)
            {
                mark.Answered = null;
                mark.At = AreaTime(player);
                mark.ClosedRevision = revision;
            }
        }
    }

    // Under Npcs. Movement or a station handoff may already have sent the terminal response for this departure.
    static bool DuplicateNpcClose(Player player)
    {
        if (player.TalkingTo == 0 && RecentNpcWalk(player)?.ClosedRevision == player.NpcDialogueRevision) return true;
        if (player.TalkingTo == 0 && NpcWalkOffAt.TryGetValue(player, out var walk)
            && walk.Answered is { } answered && answered.Revision == player.NpcDialogueRevision)
        {
            // The companion close cancels the pending station without another hook or Talk(0).
            // The terminal already went out even if the old action is no longer current.
            walk.Answered = null;
            walk.At = AreaTime(player);
            walk.ClosedRevision = ++player.NpcDialogueRevision;
            return true;
        }
        if (player.NpcListReturn is not { } pending) return false;
        if (!pending.WalkedOff && pending.Npc == player.TalkingTo
            && AreaTime(player) - pending.At < NpcListReturnExpirySeconds)
        {
            if (!pending.ListShown)
            {
                pending.CloseRequested = true;
                return true;
            }
            if (pending.ExpectRewardClose)
            {
                pending.ExpectRewardClose = false;
                return true;
            }
        }
        player.NpcListReturn = null;
        return false;
    }

    // The client hides its NPC windows when 0x84 0xff comes (0x140dc9fb0) and shows the list without a new greeting, as
    // its dialogue is still open (0x142150700).
    static void ReturnToNpcList(NpcDialogue dialogue, double seconds)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        var pending = new NpcListReturn(id, AreaTime(player), listShown: false);
        lock (player.Npcs)
        {
            if (id == 0 || !dialogue.Current() || player.InNpcTalk || player.NpcRewardOffer is not null
                || player.Sale is not null || player.Shop is not null) return;
            player.NpcWindowOpen = false;
            player.NpcListReturn = pending;
        }
        AfterAsPlayer(player, seconds, async _ =>
        {
            NpcDialogue? closed = null;
            lock (player.Npcs)
            {
                if (!ReferenceEquals(player.NpcListReturn, pending)) return;
                if (player.Closed || player.LeavingArea || !dialogue.Current() || player.InNpcTalk
                    || player.NpcWindowOpen || player.NpcRewardOffer is not null
                    || player.Shop is not null || player.Sale is not null)
                {
                    player.NpcListReturn = null;
                    return;
                }
                if (pending.WalkedOff) closed = CloseWalkedOffWindow(player);
                else if (!player.Npcs.ContainsKey(id) || player.PlayerLife == 0
                    || HasCompetingPanelForNpcList(player, includeModuleWindow: true))
                    closed = NpcDialogue.Close(player);
                else pending.CloseRequested = true;
            }
            if (closed is not null)
            {
                await closed.SendClose("0x0084 object 0: npc window closed by walking off");
                return;
            }
            await SendReturningList(dialogue, pending, "window closed");
        });
    }

    /// <summary>The player cancelled a sale picked from the NPC's list: the list comes back. The caller has checked
    /// <see cref="NpcWindowHasList"/> before closing it.</summary>
    public static void ReturnToNpcListAfterSale(Player player) =>
        ReturnToNpcListAfterSale(NpcDialogue.Capture(player, player.TalkingTo));

    internal static void ReturnToNpcListAfterSale(NpcDialogue dialogue) => ReturnToNpcList(dialogue, NpcSaleCloseSeconds);

    // Movement and timer walk-offs share the closed-revision marker recorded by NpcDialogue.Close.
    static NpcDialogue CloseWalkedOffWindow(Player player) => NpcDialogue.Close(player);

    // Once the window timer has queued a list, the walk itself must retire it. A claimed
    // reward still needs its list to hide the old grid unless a close came with the walk.
    static Task WalkOffNpcList(Player player)
    {
        NpcDialogue? closed = null;
        lock (player.Npcs)
        {
            if (player.NpcListReturn is { } pending)
            {
                pending.WalkedOff = true;
                if (!pending.ListShown && pending.CloseRequested && pending.Npc == player.TalkingTo
                    && !player.InNpcTalk && player.Trade is null && player.Sale is null
                    && player.NpcRewardOffer is null)
                    closed = CloseWalkedOffWindow(player);
            }
            if (player.NpcWindowOpen || player.NpcRewardOffer is not null)
                NpcWalkOffAt.GetOrCreateValue(player).At = AreaTime(player);
        }
        return closed?.SendClose("0x0084 object 0: npc window closed by walking off") ?? Task.CompletedTask;
    }

    /// <summary>After a claimed quest reward: the NPC's option list, then its next pending talk or reward, as after a talk.</summary>
    public static Task ContinueAfterNpcReward(Player player) =>
        ContinueAfterNpcReward(NpcDialogue.Capture(player, player.TalkingTo));

    internal static Task ContinueAfterNpcReward(NpcDialogue dialogue) => ReturnToOptions(dialogue, afterReward: true);

    static async Task ReturnToOptions(NpcDialogue dialogue, bool afterReward)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        NpcDialogue? closed = null;
        var pending = new NpcListReturn(id, AreaTime(player), listShown: false);
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.InNpcTalk || player.NpcRewardOffer is not null
                || player.NpcWindowOpen || player.Shop is not null || player.Sale is not null) return;
            var npc = player.Npcs.GetValueOrDefault(id);
            if (npc is null || npc.Npc.Id == TutorialObjects.Exile || player.Closed || player.LeavingArea
                || player.PlayerLife == 0 || player.Trade is not null)
                closed = NpcDialogue.Close(player);
            else
            {
                if (player.NpcListReturn is { ListShown: false } previous && previous.Npc == id)
                {
                    pending.WalkedOff = previous.WalkedOff;
                    pending.CloseRequested = previous.CloseRequested;
                }
                if (afterReward && RecentNpcWalk(player) is not null) pending.WalkedOff = true;
                player.NpcListReturn = pending;
            }
        }
        if (closed is not null)
        {
            if (!player.Closed && !player.LeavingArea)
                await closed.SendClose("0x0084 object 0: npc dialogue ended instead of returning to options");
            return;
        }
        // First the list, always: it hides the reward window, which still listens to the old inventory 0x600. Another
        // reward's 0xc0 replaces that inventory.
        await SendReturningList(dialogue, pending, afterReward ? "quest reward claimed" : "0x85 after a talk",
            afterReward);
    }

    // Trade acceptance must still close the dialogue after the delay expires but before
    // the frame actually takes the list. A visible list can stay open through the trade.
    static Task SendReturningList(NpcDialogue dialogue, NpcListReturn pending, string reason, bool afterReward = false)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        return Program.SendTalk(player, InstanceNpcs.Talk(id), $"0x0084 npc 0x{id:x}: back to the options ({reason})",
            Admit);

        bool Admit()
        {
            NpcListReturn shown;
            lock (player.Npcs)
            {
                if (player.NpcListReturn != pending) return false;
                player.NpcListReturn = null;
                if (!dialogue.CanList()) return false;
                if (!afterReward) return true;
                shown = new(id, AreaTime(player), listShown: true)
                {
                    WalkedOff = pending.WalkedOff,
                    // Swallow the single expected 0x0085 from closing reward inventory 0x600 if it has not arrived yet.
                    ExpectRewardClose = !pending.CloseRequested,
                };
                player.NpcListReturn = shown;
            }
            ContinueAfterList(dialogue, shown);
            return true;
        }
    }

    static void ContinueAfterList(NpcDialogue dialogue, NpcListReturn pending)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        AfterAsPlayer(player, NextNpcRewardSeconds, async _ =>
        {
            // Closed, or an option picked meanwhile.
            lock (player.Npcs)
            {
                if (!ReferenceEquals(player.NpcListReturn, pending)) return;
                player.NpcListReturn = null;
                if (player.Closed || player.LeavingArea || player.TalkingTo != id || player.InNpcTalk
                    || player.NpcWindowOpen || player.NpcRewardOffer is not null
                    || player.Shop is not null || player.Sale is not null
                    || HasCompetingPanelForNpcList(player, includeModuleWindow: true)
                    || pending.WalkedOff || player.PlayerLife == 0) return;
            }
            await ContinueQuestConversation(dialogue, onClick: false);
        });
    }
}
