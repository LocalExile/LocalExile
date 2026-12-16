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

    /// <summary>Whether closing the NPC window that is open now leads back to the NPC's option list: a quest's reward
    /// window, or one picked from that list (a shop, a sale). A window the click's shortcut opened never showed the list.</summary>
    public static bool NpcWindowHasList(Player player)
    {
        uint id = player.TalkingTo;
        if (id == 0 || player.InNpcTalk) return false;
        if (player.NpcRewardOffer is null && !(player.NpcWindowOpen && player.NpcOptionPicked)) return false;
        lock (player.Npcs)
            return player.Npcs.GetValueOrDefault(id) is { } npc && npc.Npc.Id != TutorialObjects.Exile;
    }

    static bool NpcListReturning(Player player) => player.NpcListReturn is { ListShown: false } pending
        && pending.Npc == player.TalkingTo && AreaTime(player) - pending.At < NpcListReturnExpirySeconds;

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
            if (player.TalkingTo != id || player.InNpcTalk || player.NpcWindowOpen || player.NpcRewardOffer is not null) return;
            bool present;
            lock (player.Npcs) present = player.Npcs.ContainsKey(id);
            if (pending.WalkedOff || !present || player.PlayerLife == 0)
            {
                player.TalkingTo = 0;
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
    }

    /// <summary>After a claimed quest reward: the NPC's option list, then its next pending talk or reward, as after a talk.</summary>
    public static async Task ContinueAfterNpcReward(Player player)
    {
        uint id = player.TalkingTo;
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(id);
        if (npc is null || npc.Npc.Id == TutorialObjects.Exile)
        {
            player.TalkingTo = 0;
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
            if (player.TalkingTo != id || player.InNpcTalk || player.NpcWindowOpen || player.NpcRewardOffer is not null
                || pending.WalkedOff || player.PlayerLife == 0) return;
            await ContinueQuestConversation(player, id);
        });
    }
}
