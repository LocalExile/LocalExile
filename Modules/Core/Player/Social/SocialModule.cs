using System.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Social;

/// <summary>Trades between players, parties and persistent account friendships.</summary>
public sealed class SocialModule : IModule
{
    /// <summary>This module's game data, built in a fixed order when it loads: before the Gateway listens, as the
    /// Gateway's own (WorldLoader). Tests that use the module call it once.</summary>
    public static void LoadData()
    {
        PartyTravel.LoadPartyTravelData();
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        GameEvents.BeforeEnterMessages.Add(module.Manifest.Id, player =>
        {
            GuildFeature.SyncGuildLeagueFlagsInMemory(player);
            return GuildFeature.BeforeEnter(player);
        });
        GameEvents.EnterMessages.Add(module.Manifest.Id, player => FriendsFeature.Enter(player).Concat(GuildFeature.Enter(player)));
        GameEvents.Packet(InstanceWaypoints.VisitGuildHideoutId).Add(module.Manifest.Id, async (player, _) =>
        {
            await GuildFeature.VisitGuildHideout(player, "World panel Guild Hideout pin");
            return true;
        });
        GameEvents.Packet(InstanceItems.CommandId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToGuildHideoutCommand) return false;
            await GuildFeature.VisitGuildHideout(player, "/guild");
            return true;
        });
        // The first tick after the entry: the party (after an area change) and the friends' presence as they are now.
        GameEvents.AreaTick.Add(module.Manifest.Id, _ =>
        {
            bool done = false;
            return async (c, _) =>
            {
                if (done || !c.Connection.PlayerSent) return;
                done = true;
                if (!SocialFeature.Rebound.TryAdd(c, null)) return;
                await PartyRoster.Rebind(c);
                await FriendsFeature.AfterEntry(c);
                await GuildFeature.AfterEntry(c);
            };
        });
        InstanceEvents.TransferInstance.Add(module.Manifest.Id, PartyRoster.SharedInstance);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, async (player, why) =>
        {
            await PartyRoster.DisconnectHuman(player, why);
            await FriendsFeature.Leaving(player);
            await GuildFeature.Leaving(player);
        });
        GameEvents.TransferFailed.Add(module.Manifest.Id, async player =>
        {
            await FriendsFeature.OnTransferFailed(player);
            await GuildFeature.OnTransferFailed(player);
        });
        GameEvents.TransferResolved.Add(module.Manifest.Id, async (player, _, response) =>
        {
            if (response.Ok) return;
            await FriendsFeature.OnTransferFailed(player);
            await GuildFeature.OnTransferFailed(player);
        });
        GameEvents.CharacterAtRest.Add(module.Manifest.Id, async player =>
        {
            await PartyRoster.CharacterAtRest(player);
            await FriendsFeature.CharacterAtRest(player);
            await GuildFeature.CharacterAtRest(player);
        });
        GameEvents.Packet(InstanceSocial.FriendAddId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await FriendsFeature.Change(player, InstanceSocial.ReadFriendAdd(bytes));
            return true;
        });
        GameEvents.Packet(InstanceSocial.SocialStatusId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await FriendsFeature.SetStatus(player, InstanceSocial.ReadSocialStatus(bytes));
            return true;
        });
        GameEvents.Packet(InstanceSocial.PartyOptionsId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            var (leader, mode, scaling) = InstanceSocial.ReadPartyOptions(bytes);
            await PartyRoster.SetPartyOptions(player, leader, mode, scaling);
            return true;
        });
        GameEvents.Packet(InstanceSocial.PublicPartyId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            var (desc, flag) = InstanceSocial.ReadPublicParty(bytes);
            await PartyRoster.SetPublicParty(player, desc, flag);
            return true;
        });
        GameEvents.Packet(InstanceSocial.PublicPartiesRefreshId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            byte filter = InstanceSocial.ReadPublicPartiesRefresh(bytes);
            await PartyRoster.SendPublicParties(player, filter);
            return true;
        });
        GameEvents.Packet(InstanceSocial.PublicPartyInspectId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            uint partyId = InstanceSocial.ReadPublicPartyInspect(bytes);
            await PartyRoster.InspectPublicParty(player, partyId);
            return true;
        });
        GameEvents.Packet(InstanceSocial.HideoutInviteId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await FriendsFeature.InviteToHideout(player, InstanceSocial.ReadHideoutInvite(bytes).Name);
            return true;
        });
        GameEvents.Packet(InstanceSocial.DuelChallengeId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await FriendsFeature.ChallengeDuel(player, InstanceSocial.ReadDuelChallenge(bytes));
            return true;
        });
        GameEvents.Packet(InstanceSocial.DuelResponseId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await PvpQueue.RespondToChallenge(player, InstanceSocial.ReadDuelResponse(bytes));
            return true;
        });
        GameEvents.PartyInvite.Add(module.Manifest.Id, PartyRoster.InviteHuman);
        GameEvents.PlayerIgnored.Add(module.Manifest.Id, (viewer, sender) => FriendsFeature.IsIgnoring(viewer.Character.Account, sender));
        GameEvents.HideoutVisitAllowed.Add(module.Manifest.Id, (visitor, owner) => FriendsFeature.CanVisitHideout(visitor, owner) || GuildFeature.SameGuild(visitor, owner));
        GameEvents.GuildChat.Add(module.Manifest.Id, GuildFeature.DeliverChat);
        GameEvents.GuildStorageKey.Add(module.Manifest.Id, GuildFeature.StorageKeyOf);
        GameEvents.GuildPeers.Add(module.Manifest.Id, GuildFeature.PeersOf);
        GameEvents.PartyMembers.Add(module.Manifest.Id, player => PartyRoster.Players(PartyRoster.PartyOf(player)));
        GameEvents.PartySnapshot.Add(module.Manifest.Id, PartyRoster.SnapshotFor);
        GameEvents.GuildHideoutSelected.Add(module.Manifest.Id, GuildFeature.SelectGuildHideout);
        GameEvents.GuildHideoutHash.Add(module.Manifest.Id, GuildFeature.HideoutHashOf);
        GameEvents.GuildTagQuery.Add(module.Manifest.Id, GuildFeature.TagOf);
        GameEvents.GuildCanManageStash.Add(module.Manifest.Id, GuildFeature.CanManageStash);
        module.Lifetime.Own(new GuildCleanup());
        if (Saves.IsOpen) GuildFeature.WarmOnline();
        GameEvents.Packet(InstanceGuilds.CreateId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.Create(player, InstanceGuilds.ReadText(bytes));
            return true;
        });
        GameEvents.Packet(InstanceGuilds.InviteId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.Invite(player, InstanceGuilds.ReadText(bytes));
            return true;
        });
        GameEvents.Packet(InstanceGuilds.AcceptInviteId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.AcceptInvite(player, InstanceGuilds.ReadInviteIndex(bytes));
            return true;
        });
        GameEvents.Packet(InstanceGuilds.DeclineInviteId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.DeclineInvite(player, InstanceGuilds.ReadInviteIndex(bytes));
            return true;
        });
        GameEvents.Packet(InstanceGuilds.SetMemberRankId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            var (target, rank) = InstanceGuilds.ReadSetMemberRank(bytes);
            await GuildFeature.SetMemberRank(player, target, rank);
            return true;
        });
        GameEvents.Packet(InstanceGuilds.RemoveMemberId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.LeaveOrKick(player, InstanceGuilds.ReadText(bytes));
            return true;
        });
        GameEvents.Packet(InstanceGuilds.SetStatusId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.SetStatus(player, InstanceGuilds.ReadText(bytes));
            return true;
        });
        GameEvents.Packet(InstanceGuilds.RenameId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.Rename(player, InstanceGuilds.ReadText(bytes));
            return true;
        });
        GameEvents.Packet(InstanceGuilds.SetTagId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await GuildFeature.SetTag(player, InstanceGuilds.ReadText(bytes));
            return true;
        });
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, why) => SocialFeature.CancelPlayerTrade(player, why));
        module.Lifetime.Own(GameEvents.InventoryChanged.Add(module.Manifest.Id, SocialFeature.OnInventoryChanged));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => PvpQueue.Leaving(player));
        GameEvents.Packet(InstancePvp.LeaveQueueId).Add(module.Manifest.Id, async (player, _) =>
        {
            await PvpQueue.Leave(player, withdraw: false);
            return true;
        });
        GameEvents.Packet(InstancePvp.WithdrawId).Add(module.Manifest.Id, async (player, _) =>
        {
            await PvpQueue.Leave(player, withdraw: true);
            return true;
        });
        GameEvents.Packet(InstanceNpcs.TradeOfferId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (player.Trade is not { } trade) return false;
            var offer = InstanceNpcs.ReadTradeOffer(bytes);
            await SocialFeature.PlayerTradeOffer(player, trade, offer.InventoryId, offer.ItemId, offer.X, offer.Y);
            return true;
        });
        foreach (ushort id in new[] { InstanceNpcs.TradeTakeBackId, InstanceNpcs.TradeMoveAllId })
            GameEvents.Packet(id).Add(module.Manifest.Id, async (player, bytes) =>
            {
                if (player.Trade is not { } trade) return false;
                var (item, inventory) = InstanceNpcs.ReadTradeMove(bytes);
                await SocialFeature.PlayerTradeOffer(player, trade, inventory, item);
                return true;
            });
        GameEvents.Packet(InstanceNpcs.TradeCtrlMoveId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (player.Trade is not { } trade) return false;
            var (item, inventory, _) = InstanceNpcs.ReadTradeCtrlMove(bytes);
            await SocialFeature.PlayerTradeMoveSameType(player, trade, inventory, item);
            return true;
        });
        GameEvents.Packet(InstanceNpcs.TradeAcceptId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (player.Trade is not { } trade) return false;
            await SocialFeature.PlayerTradeAccept(player, trade, InstanceNpcs.ReadTradeAccept(bytes));
            return true;
        });
        GameEvents.Packet(InstanceNpcs.TradeUnacceptId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            if (player.Trade is not { } trade) return false;
            await SocialFeature.PlayerTradeUnaccept(player, trade);
            return true;
        });
        GameEvents.Packet(InstanceNpcs.TradeAnswerId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            uint other = InstanceNpcs.ReadTradeAnswer(bytes).Other;
            // Promotion publishes Trade before clearing PendingTrade. Capture that same object
            // across the handoff and decide how to cancel it after acquiring both offer gates.
            var trade = player.PendingTrade ?? Volatile.Read(ref player.Trade);
            if (trade is null || other != trade.Other(player).Id) return false;
            await SocialFeature.CancelPlayerTrade(player, "cancelled", trade);
            return true;
        });
        GameEvents.Packet(InstanceSocial.TradeRequestAcceptId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await SocialFeature.AcceptTradeRequest(player, InstanceSocial.ReadTradeRequestAccept(bytes));
            return true;
        });
        GameEvents.Packet(InstanceSocial.TradeRequestId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await SocialFeature.RequestTrade(player, InstanceSocial.ReadTradeRequest(bytes));
            return true;
        });
        GameEvents.Packet(InstanceSocial.PartyInviteId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            // Other modules may resolve names that are not connected human characters.
            return await PartyRoster.InviteHuman(player, InstanceSocial.ReadPartyInvite(bytes));
        });
        GameEvents.Packet(InstanceSocial.PartyAcceptId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await PartyRoster.AcceptHuman(player, InstanceSocial.ReadPartyAccept(bytes));
            return true;
        });
        GameEvents.Packet(InstanceSocial.PartyKickId).Add(module.Manifest.Id, (player, bytes) =>
            PartyRoster.Kick(player, InstanceSocial.ReadPartyKick(bytes)));
        GameEvents.Packet(InstanceSocial.PartyPromoteId).Add(module.Manifest.Id, (player, bytes) =>
            PartyRoster.Promote(player, InstanceSocial.ReadPartyPromote(bytes)));
        GameEvents.Packet(InstanceSocial.PartyLeaveId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            return await PartyRoster.LeaveHuman(player, InstanceSocial.ReadPartyAccept(bytes));
        });
        // The panel's travel button: the member's row shows their area (0xa7 +0xa8), and this moves the player there.
        GameEvents.Packet(InstanceSocial.PartyTravelId).Add(module.Manifest.Id, (player, bytes) =>
            PartyTravel.Travel(player, InstanceSocial.ReadPartyTravel(bytes)));
        // A "%…" line: only this module knows the party, so it carries the line to the members.
        GameEvents.PartyChat.Add(module.Manifest.Id, PartyChat.Deliver);
        module.Lifetime.Own(global::Game.RegisterPartyMembers(player =>
        {
            uint party = PartyRoster.PartyOf(player);
            return party == 0 ? [] : PartyRoster.Players(party);
        }));
    }

    sealed class GuildCleanup : IDisposable
    {
        public void Dispose() => GuildFeature.ResetRuntime();
    }
}

static class SocialFeature
{
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, object?> Rebound = new();

    /// <summary>The two offer inventories of a player trade (manager 1): the NPC sale's (OpenNpcSale), as a player is never
    /// in both. The grid stayed empty with 0x7e0 / 0x7e1 although the item's 0xbf was the sale's (live 2026-10-28).</summary>

    /// <summary>0xb8 flags for a player (0x140dca680): bit 1 alone is the request notification for the other player, bit 0
    /// alone the requester's "Waiting for player to accept trade request..." box (with Cancel), both bits the trade window
    /// (and bit 0 the active trade for Ctrl + click, 0x140d60630); 0x10 lets Accept send 0xb6 without hovering each item.
    /// Neither bit shows nothing (live 2026-10-28).</summary>

    static readonly long TradeAcceptLockTicks = Stopwatch.Frequency * 3;

    static bool IsTradeAcceptLocked(PlayerTrade trade, out long remainingTicks)
    {
        remainingTicks = trade.AcceptLockUntilTicks - Stopwatch.GetTimestamp();
        return trade.AcceptLockUntilTicks != 0 && remainingTicks > 0;
    }

    internal static Task SendTo(Player c, byte[] bytes, string? log) => c.Connection.Outbox is { } outbox ? outbox(bytes, log) : Task.CompletedTask;

    // Presence is shared even when SSF world state is private. Check the authoritative modes at each trade boundary.
    internal static bool PlayerTradeAllowed(Player a, Player b) =>
        !ReferenceEquals(a, b) && !a.Character.Ssf && !b.Character.Ssf
        && a.Character.Hardcore == b.Character.Hardcore && a.Character.LeagueForm == b.Character.LeagueForm
        && string.Equals(a.Character.League, b.Character.League, StringComparison.OrdinalIgnoreCase)
        && ReferenceEquals(a.Instance.Presence, b.Instance.Presence)
        && !a.Closed && !b.Closed && !a.LeavingArea && !b.LeavingArea
        && a.PlayerLife > 0 && b.PlayerLife > 0 && !a.Character.HardcoreDeathRecorded && !b.Character.HardcoreDeathRecorded;

    // Each side must know the other (0xa7) before 0xb8: the request is looked up by character name in that table. The
    // third field is the player's area as a WorldAreas HASH16 (+0xa8), not the character's level (#715).
    internal static Task Introduce(Player to, Player about) =>
        SendTo(to, KnownPlayer(about), $"0x00a7 known player {CharacterName(about)}");

    static byte[] KnownPlayer(Player about) =>
        InstanceSocial.KnownPlayer(about.Character.Account ?? CharacterName(about), CharacterName(about), about.Layout.Hash,
            PackedClass(about), about.Character.PortraitFrame, WornPortrait(about), FriendsFeature.StatusOf(about.Character.Account));

    // The request already binds both players' grids. Order their creation, acceptance and withdrawal
    // with vendor removals on each connection, always taking the gates in peer-id order.
    static async Task WithOfferWindows(PlayerTrade trade, Func<Task> body)
    {
        var first = trade.A.Id < trade.B.Id ? trade.A : trade.B;
        var second = trade.Other(first);
        await first.SaleWindowGate.WaitAsync();
        try
        {
            await second.SaleWindowGate.WaitAsync();
            try { await body(); }
            finally { second.SaleWindowGate.Release(); }
        }
        finally { first.SaleWindowGate.Release(); }
    }

    // 0xb8 builds the trade window's two offer grids at once, even for the request and the waiting notice: their
    // inventories must exist (inventory 0 crashed both clients at 0x1402d1029 through the grid 0x140317a44). A fresh
    // pair also empties what an earlier trade left in them.
    static async Task FreshOffers(Player c, Player other)
    {
        await SendImmediate(c, KnownPlayer(other), $"0x00a7 known player {CharacterName(other)}");
        foreach (var inv in new[] { PlayerTradeMine, PlayerTradeTheirs })
            await SendImmediate(c, InstanceInventories.AddInventory(inv, NpcShops.Offer, NpcShops.Manager), $"0x00c0 trade offer {inv}");
    }

    internal static async Task RequestTrade(Player player, uint target)
    {
        if (player.Instance.Player(target) is not { Connection.Outbox: not null } other || !PlayerTradeAllowed(player, other)
            || other.Trade is not null || player.Trade is not null
            || Volatile.Read(ref other.Sale) is not null || Volatile.Read(ref player.Sale) is not null
            || FriendsFeature.IsIgnoring(other.Character.Account, player.Character.Account ?? CharacterName(player)))
            return;

        if (player.PendingTrade is { } outgoing) await CancelTradeRequest(outgoing);
        if (other.PendingTrade is { } incoming) await CancelTradeRequest(incoming);
        var trade = new PlayerTrade(player, other);
        await WithOfferWindows(trade, async () =>
        {
            // A sale can reserve its next window before the old one finishes sending its removals.
            var first = player.Id < other.Id ? player : other;
            lock (first.Npcs)
            lock (trade.Other(first).Npcs)
            {
                if (player.Trade is not null || other.Trade is not null
                    || player.PendingTrade is not null || other.PendingTrade is not null
                    || player.Sale is not null || other.Sale is not null || !PlayerTradeAllowed(player, other)) return;
                player.PendingTrade = other.PendingTrade = trade;
                player.TradeRequestTo = other.Id;
            }
            try
            {
                await FreshOffers(player, other);
                await FreshOffers(other, player);
                await SendImmediate(player, InstanceNpcs.TradeOpen(other.Id, PlayerTradeMine, PlayerTradeTheirs,
                    PlayerTradeWaitingFlags, CharacterName(other), -1), $"0x00b8 trade request to {CharacterName(other)}: waiting");
                await SendImmediate(other, InstanceNpcs.TradeOpen(player.Id, PlayerTradeMine, PlayerTradeTheirs,
                    InstanceSocial.TradeRequestFlag, CharacterName(player), -1), $"0x00b8 trade request from {CharacterName(player)}");
            }
            catch
            {
                await WithdrawRequest(trade);
                throw;
            }
        });
    }

    internal static Task CancelTradeRequest(PlayerTrade trade) =>
        WithOfferWindows(trade, () => WithdrawRequest(trade));

    static async Task WithdrawRequest(PlayerTrade trade)
    {
        if (trade.A.PendingTrade != trade || trade.B.PendingTrade != trade) return;
        trade.A.TradeRequestTo = 0;
        trade.A.PendingTrade = trade.B.PendingTrade = null;
        foreach (var c in new[] { trade.A, trade.B })
        {
            if (c.Closed) continue;
            try { await SendImmediate(c, InstanceNpcs.TradeClose(trade.Other(c).Id, false), "0x00b9 trade request cancelled"); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    // Acceptance reuses the request's panel and both inventories. Replacing them here leaves its grids
    // pointing at the old ones, hiding every subsequent item (0x140c38ef0, live 2026-10-28).
    internal static async Task AcceptTradeRequest(Player player, uint requester)
    {
        if (player.PendingTrade is not { } trade || trade.B != player || trade.A.Id != requester) return;
        var other = trade.A;
        await WithOfferWindows(trade, async () =>
        {
            if (player.PendingTrade != trade || other.PendingTrade != trade || other.TradeRequestTo != player.Id) return;
            if (!PlayerTradeAllowed(player, other))
            {
                await WithdrawRequest(trade);
                return;
            }
            // A service can keep its stock outside the ordinary shop. If it is still
            // loading, retire its continuation without closing the speaker's option list.
            static NpcDialogue? OfferedWindow(Player c)
            {
                // Stop a Continue from advancing to another page while the peer's output waits.
                if (c.NpcListReturn is { ListShown: false } pending && pending.Npc == c.TalkingTo)
                    return new(c, c.TalkingTo, ++c.NpcDialogueRevision);
                if (c.NpcWindowOpen || c.Shop is not null || c.NpcRewardOffer is not null)
                    return NpcDialogue.Capture(c, c.TalkingTo);
                // A station reserves a new revision after closing the speaker. Retire
                // that request through trade cancellation, preserving a terminal close.
                if (!c.InNpcTalk && (c.TalkingTo != 0 || c.NpcDialogueRevision != c.NpcClosedRevision))
                    CancelAnsweredNpcDeparture(c);
                return null;
            }
            var first = player.Id < other.Id ? player : other;
            NpcDialogue? playerWindow, otherWindow;
            lock (first.Npcs)
            lock (trade.Other(first).Npcs)
            {
                playerWindow = OfferedWindow(player);
                otherWindow = OfferedWindow(other);
                Volatile.Write(ref other.Trade, trade);
                Volatile.Write(ref player.Trade, trade);
            }
            // Full barrier pairs with KingsmarchHubWorld.TryUseRecombinatorCoreAsync.
            Interlocked.MemoryBarrier();
            other.TradeRequestTo = 0;
            other.PendingTrade = player.PendingTrade = null;
            GuildFeature.ClearRecombinatorModuleWindow(other);
            GuildFeature.ClearRecombinatorModuleWindow(player);
            // Each captured dialogue still needs an answer if the peer's close or trade open fails.
            // Keep the trade published until both sides have retired their pending responses.
            string? failure = null;
            foreach (var c in new[] { other, player })
            {
                var them = trade.Other(c);
                try
                {
                    if ((c == player ? playerWindow : otherWindow) is { } dialogue)
                        await CloseNpcForOtherPanel(c, "0x0084 close NPC offer for player trade", null, dialogue);
                    if (failure is not null) continue;
                    await SendImmediate(c, InstanceNpcs.TradeOpen(them.Id, PlayerTradeMine, PlayerTradeTheirs,
                        PlayerTradeOpenFlags, CharacterName(them), -1), $"0x00b8 trade with {CharacterName(them)} open",
                        still: () => IsLatestState(trade, c, 0));
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
                {
                    failure ??= $"trade open failed: {ex.Message}";
                }
            }
            if (failure is not null) await CancelActiveTrade(trade, failure);
        });
    }

    static bool Current(PlayerTrade trade)
    {
        lock (trade.Lock) return !trade.Over && trade.A.Trade == trade && trade.B.Trade == trade;
    }

    // C→S 0xb4 (Ctrl + right-click): move every item of the clicked item's base type between inventory and trade offer.
    internal static async Task PlayerTradeMoveSameType(Player player, PlayerTrade trade, uint inventory, uint itemId)
    {
        if (!PlayerTradeAllowed(player, trade.Other(player)))
        {
            await CancelPlayerTrade(player, "player or game mode no longer permits trading", trade);
            return;
        }
        var items = ItemsOf(player);
        if (items.Offered().FirstOrDefault(i => i.Id == itemId) is { } offeredTarget)
        {
            uint type = offeredTarget.Item.TypeHash;
            uint[] ids = [itemId, .. items.Offered().Where(i => i.Id != itemId && i.Item.TypeHash == type)
                .OrderBy(i => i.Y).ThenBy(i => i.X).Select(i => i.Id)];
            bool moved = false;
            foreach (uint id in ids)
            {
                if (player.Trade != trade || trade.Over) break;
                int before = items.Offered().Count;
                await PlayerTradeTakeBack(player, trade, id, sendState: false);
                if (items.Offered().Count != before) moved = true;
            }
            if (moved && player.Trade == trade && !trade.Over) await SendTradeState(trade);
            return;
        }
        byte? row = PlayerInventories.Row(inventory);
        var clicked = row is byte r ? items.Items(r).FirstOrDefault(i => i.Id == itemId) : null;
        if (clicked is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00b4 trade ctrl-move: item {itemId} not in inventory {inventory}");
            return;
        }
        uint matchType = clicked.Item.TypeHash;
        uint[] toOffer = [itemId, .. items.Items(row!.Value).Where(i => i.Id != itemId && i.Item.TypeHash == matchType)
            .OrderBy(i => i.Y).ThenBy(i => i.X).Select(i => i.Id)];
        bool offeredAny = false;
        foreach (uint id in toOffer)
        {
            if (player.Trade != trade || trade.Over) break;
            int before = items.Offered().Count;
            await PlayerTradeOffer(player, trade, inventory, id, sendState: false);
            if (items.Offered().Count == before) break;
            offeredAny = true;
        }
        if (offeredAny && player.Trade == trade && !trade.Over) await SendTradeState(trade);
    }

    // C→S 0xb2 / 0xb3 / 0xb5 while a player trade is open: an item into the offer (a drop at x, y, or Ctrl / Shift
    // click into the first free cell), or an offered item taken back.
    internal static async Task PlayerTradeOffer(Player player, PlayerTrade trade, uint inventory, uint itemId, byte? x = null, byte? y = null, bool sendState = true)
    {
        // Only the paired sentinel requests automatic placement on the wire.
        if (x.HasValue != y.HasValue || (x == 0xff) != (y == 0xff)) return;
        if (!PlayerTradeAllowed(player, trade.Other(player)))
        {
            await CancelPlayerTrade(player, "player or game mode no longer permits trading", trade);
            return;
        }
        var items = ItemsOf(player);
        if (items.Offered().Any(i => i.Id == itemId)) { await PlayerTradeTakeBack(player, trade, itemId, sendState); return; }
        byte? row = PlayerInventories.Row(inventory);
        var it = row is byte r ? items.Items(r).FirstOrDefault(i => i.Id == itemId) : null;
        if (it is null || ShapeOf(it.Item) is not { } shape) { Console.WriteLine($"[gateway] {player.Connection.Remote} trade offer: item {itemId} not in inventory {inventory}"); return; }
        // A socketed passive jewel leaves only through the pick-up or a swap (Items.cs: PickUpItem, HeldOntoItem,
        // PlaceItem), which check the tree it holds up.
        if (row == PlayerInventories.PassiveJewels) { Console.WriteLine($"[gateway] {player.Connection.Remote} trade offer refused: item {itemId} is socketed in the passive tree"); return; }
        if (row is byte heldRow && GameEvents.HoldsItems(player, heldRow)) { Console.WriteLine($"[gateway] {player.Connection.Remote} trade offer refused: row {heldRow} keeps item {itemId}"); return; }
        (byte X, byte Y)? cell = x is byte cx && y is byte cy && cx != 0xff ? (cx, cy) : null;
        if (cell is null)
        {
            var offered = items.Offered().Select(o => (o, ShapeOf(o.Item))).ToList();
            for (int fx = 0; fx + shape.Width <= NpcShops.Offer.Width && cell is null; fx++)
                for (int fy = 0; fy + shape.Height <= NpcShops.Offer.Height && cell is null; fy++)
                    if (!offered.Any(o => o.Item2 is { } s && o.o.X < fx + shape.Width && fx < o.o.X + s.Width && o.o.Y < fy + shape.Height && fy < o.o.Y + s.Height))
                        cell = ((byte)fx, (byte)fy);
        }
        var other = trade.Other(player);
        InventoryItem shown;
        uint mine, theirs, view;
        // A held item moves permanently to a waiting cell. Order its cursor removal
        // before cancellation can expose that cell, even inside a queued tick batch.
        bool held = row == PlayerInventories.Cursor;
        if (held) await player.SaleWindowGate.WaitAsync();
        try
        {
            lock (trade.Lock)
            {
                if (!Current(trade) || cell is not { } at
                    || items.Offer(row!.Value, itemId, at.X, at.Y, ShapeOf) is not var (_, waiting)) return;
                shown = waiting with { X = at.X, Y = at.Y };
                view = ItemsOf(other).NewItemId();
                trade.Views[player][itemId] = view;
                if (held) trade.Hidden[player].Add(itemId);
                (mine, theirs) = OfferChanged(trade, player, other);
            }
            if (held)
                await SendImmediate(player, InstanceItems.InventoryChange(inventory, items.NextRevision(PlayerInventories.Cursor), [itemId], []),
                    $"0x00bf cursor: clear traded item {itemId}");
        }
        finally { if (held) player.SaleWindowGate.Release(); }
        bool StillOffered()
        {
            lock (trade.Lock) return Current(trade) && trade.Views[player].GetValueOrDefault(itemId) == view;
        }
        bool Hide()
        {
            // Record admission under the same lock as cancellation, including for a queued batch.
            lock (trade.Lock) return StillOffered() && trade.Hidden[player].Add(itemId);
        }
        if (!held)
            await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(row.Value), [itemId], []),
                $"0x00bf inventory {inventory}: hide traded item {itemId}", still: Hide);
        await Send(player, InstanceItems.InventoryChange(PlayerTradeMine, mine, [], [shown], NpcShops.Manager),
            $"0x00bf trade offer: item {itemId} at ({shown.X}, {shown.Y})", still: StillOffered);
        await Send(other, InstanceItems.InventoryChange(PlayerTradeTheirs, theirs, [], [shown with { Id = view }], NpcShops.Manager),
            $"0x00bf {CharacterName(player)}'s offer: item {view} at ({shown.X}, {shown.Y})", still: StillOffered);
        if (sendState) await SendTradeState(trade);
    }

    static (uint Mine, uint Theirs) OfferChanged(PlayerTrade trade, Player player, Player other)
    {
        uint mine = trade.Revisions[player].Mine + 1;
        trade.Revisions[player] = (mine, trade.Revisions[player].Theirs);
        uint theirs = trade.Revisions[other].Theirs + 1;
        trade.Revisions[other] = (trade.Revisions[other].Mine, theirs);
        trade.Accepted[player] = trade.Accepted[other] = null;
        trade.AcceptLockUntilTicks = Stopwatch.GetTimestamp() + TradeAcceptLockTicks;
        return (mine, theirs);
    }

    internal static async Task PlayerTradeTakeBack(Player player, PlayerTrade trade, uint itemId, bool sendState = true)
    {
        var items = ItemsOf(player);
        var other = trade.Other(player);
        uint mine, theirs, view;
        byte row;
        InventoryItem back;
        bool hidden;
        lock (trade.Lock)
        {
            if (!Current(trade) || !trade.Views[player].TryGetValue(itemId, out view)
                || items.TakeBack(itemId) is not { } returned) return;
            (row, back) = returned;
            trade.Views[player].Remove(itemId);
            hidden = trade.Hidden[player].Remove(itemId);
            (mine, theirs) = OfferChanged(trade, player, other);
        }
        var promoted = PromoteReturnedOffhand(player, row, back);
        await Send(player, InstanceItems.InventoryChange(PlayerTradeMine, mine, [itemId], [], NpcShops.Manager),
            $"0x00bf trade offer: remove item {itemId}", still: () => Current(trade));
        if (promoted is not null) await SendOffhandPromotion(player, row, promoted, hidden);
        else if (hidden)
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [], [back]),
                $"0x00bf return item {itemId} to inventory {PlayerInventories.InventoryId(row)}",
                still: () => !items.IsOffered(itemId) && items.Items(row).Contains(back));
        await Send(other, InstanceItems.InventoryChange(PlayerTradeTheirs, theirs, [view], [], NpcShops.Manager),
            $"0x00bf {CharacterName(player)}'s offer: remove item {view}", still: () => Current(trade));
        if (sendState) await SendTradeState(trade);
    }

    // C→S 0xb6: Accept, with the revision of the other's offer this client saw. Both accepted on the current offers
    // completes the trade; any later change clears both acceptances.
    internal static async Task PlayerTradeAccept(Player player, PlayerTrade trade, uint revision)
    {
        if (!PlayerTradeAllowed(player, trade.Other(player)))
        {
            await CancelPlayerTrade(player, "player or game mode no longer permits trading", trade);
            return;
        }
        bool complete = false, locked = false;
        int remainingMs = 0;
        lock (trade.Lock)
        {
            if (!Current(trade)) return;
            if (IsTradeAcceptLocked(trade, out long remainingTicks))
            {
                locked = true;
                remainingMs = (int)Math.Ceiling(remainingTicks * 1000.0 / Stopwatch.Frequency);
            }
            else
            {
                var other = trade.Other(player);
                trade.Accepted[player] = revision == trade.Revisions[player].Theirs ? revision : null;
                complete = trade.Accepted[player] is not null
                    && trade.Accepted[other] == trade.Revisions[other].Theirs;
            }
        }
        if (locked)
        {
            Console.WriteLine(
                $"[gateway] {player.Connection.Remote} <= 0x00b6 trade accept ignored (lock active, {remainingMs}ms)");
            await SendTradeState(trade, only: player);
            return;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x00b6 trade accept (their offer revision {revision}){(complete ? ": both accepted" : "")}");
        if (complete) await CompletePlayerTrade(trade);
        else await SendTradeState(trade);
    }

    // C→S 0xb7: Cancel Accept.
    internal static async Task PlayerTradeUnaccept(Player player, PlayerTrade trade)
    {
        lock (trade.Lock) trade.Accepted[player] = null;
        await SendTradeState(trade);
    }

    /// <summary>0xb8 flags bit 2 (0x04): this player accepted, its own offer grid is greyed and Accept turns into Cancel
    /// Accept (C→S 0xb7); bit 3 (0x08): the other player accepted, their offer grid is greyed. The trade window copies
    /// the struct (0x140c32980) and sets the grids' +0x33b from +0x378 bits 2 and 3 (0x140c372c0).</summary>

    static bool IsOutputFailure(Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException;

    static (int Limit, int FullLimit)[]? ResolveOfferLimits(IReadOnlyList<Item> items) =>
        items.Count > 0
            ? [.. items.Select(item => PlayerInventories.ResolveStackLimits(item, ShapeOf))]
            : null;

    static byte TradeStateFlags(PlayerTrade trade, Player c, Player them, bool hasRoom)
    {
        byte baseFlags = hasRoom
            ? PlayerTradeOpenFlags
            : (byte)(PlayerTradeOpenFlags & ~InstanceNpcs.TradeHasRoom);
        return (byte)(baseFlags | (trade.Accepted[c] is not null ? TradeMineAccepted : 0)
            | (trade.Accepted[them] is not null ? TradeTheirsAccepted : 0));
    }

    internal static Task OnInventoryChanged(Player player, byte row) =>
        row == PlayerInventories.MainInventory && Volatile.Read(ref player.Trade) is { } trade && Current(trade)
            ? SendTradeState(trade, only: player, skipIfEmptyOffer: true)
            : Task.CompletedTask;

    static bool IsLatestState(PlayerTrade trade, Player c, long seq)
    {
        lock (trade.Lock) return Current(trade) && seq == trade.StateSeq[c];
    }

    // The open window again with each side's acceptance: 0xb8 for the same other party updates the existing window
    // (found by that id, 0x140c38ef0) and keeps its grids.
    internal static async Task SendTradeState(PlayerTrade trade, Player? only = null, bool skipIfEmptyOffer = false)
    {
        foreach (var c in only is null ? new[] { trade.A, trade.B } : [only])
        {
            var them = trade.Other(c);
            byte flags = 0;
            long seq = 0;
            bool skip = false;
            while (true)
            {
                List<Item>? fromThem = null;
                uint offerRevision = 0;
                lock (trade.Lock)
                {
                    if (!Current(trade)) return;
                    var offered = ItemsOf(them).Offered();
                    if (offered.Count == 0)
                    {
                        if (skipIfEmptyOffer) { skip = true; break; }
                        flags = TradeStateFlags(trade, c, them, hasRoom: true);
                        seq = ++trade.StateSeq[c];
                        break;
                    }
                    if (!GameEvents.ItemStackLimit.Any)
                    {
                        bool hasRoom = ItemsOf(c).CanExchange(
                            [.. offered.Select(i => i.Item)], ShapeOf, limits: null);
                        flags = TradeStateFlags(trade, c, them, hasRoom);
                        seq = ++trade.StateSeq[c];
                        break;
                    }
                    offerRevision = trade.Revisions[c].Theirs;
                    fromThem = [.. offered.Select(i => i.Item)];
                }
                var fromThemLimits = ResolveOfferLimits(fromThem);
                lock (trade.Lock)
                {
                    if (!Current(trade)) return;
                    if (trade.Revisions[c].Theirs != offerRevision) continue;
                    bool hasRoom = ItemsOf(c).CanExchange(fromThem, ShapeOf, fromThemLimits);
                    flags = TradeStateFlags(trade, c, them, hasRoom);
                    seq = ++trade.StateSeq[c];
                    break;
                }
            }
            if (skip) continue;
            try
            {
                await Send(c,
                    InstanceNpcs.TradeOpen(
                        them.Id, PlayerTradeMine, PlayerTradeTheirs, flags, CharacterName(them), -1),
                    $"0x00b8 trade with {CharacterName(them)}: flags 0x{flags:x2}",
                    still: () => IsLatestState(trade, c, seq));
            }
            catch (Exception ex) when (IsOutputFailure(ex)) { }
        }
    }

    // Both accepted: eligibility and both saves commit before either player can die or leave during the exchange.
    internal static async Task CompletePlayerTrade(PlayerTrade trade)
    {
        PlayerInventories.Stacking? gotA = null, gotB = null;
        bool prohibited = false, noRoom = false, noRoomA = false, noRoomB = false;
        int countA = 0, countB = 0;
        bool MatchesView(Player c, IReadOnlyList<InventoryItem> offered) =>
            offered.Count == trade.Views[c].Count && offered.All(i => trade.Views[c].ContainsKey(i.Id));
        (int Limit, int FullLimit)[]? fromALimits = null, fromBLimits = null;
        uint resolvedRevA = 0, resolvedRevB = 0;
        bool hasResolvedLimits = false;
        while (true)
        {
            List<Item>? snapA = null, snapB = null;
            lock (trade.Lock)
            {
                if (!Current(trade) || IsTradeAcceptLocked(trade, out _)
                    || trade.Accepted[trade.A] != trade.Revisions[trade.A].Theirs
                    || trade.Accepted[trade.B] != trade.Revisions[trade.B].Theirs) return;
                prohibited = !PlayerTradeAllowed(trade.A, trade.B);
                if (prohibited) break;
                var a = ItemsOf(trade.A);
                var b = ItemsOf(trade.B);
                // A reservation alone is not consent to transfer. Both accepted views must
                // describe exactly the items about to leave the inventories.
                var offeredA = a.Offered();
                var offeredB = b.Offered();
                if (!MatchesView(trade.A, offeredA) || !MatchesView(trade.B, offeredB))
                {
                    prohibited = true;
                    break;
                }
                List<Item> fromA = [.. offeredA.Select(i => i.Item)], fromB = [.. offeredB.Select(i => i.Item)];
                uint curRevA = trade.Revisions[trade.A].Theirs, curRevB = trade.Revisions[trade.B].Theirs;
                bool limitsStale = !hasResolvedLimits || resolvedRevA != curRevA || resolvedRevB != curRevB;
                if (GameEvents.ItemStackLimit.Any && (fromA.Count > 0 || fromB.Count > 0) && limitsStale)
                {
                    snapA = fromA;
                    snapB = fromB;
                    resolvedRevA = curRevA;
                    resolvedRevB = curRevB;
                }
                else
                {
                    var limitsA = limitsStale ? null : fromALimits;
                    var limitsB = limitsStale ? null : fromBLimits;
                    noRoomA = fromB.Count > 0 && !a.CanExchange(fromB, ShapeOf, limitsB);
                    noRoomB = fromA.Count > 0 && !b.CanExchange(fromA, ShapeOf, limitsA);
                    noRoom = noRoomA || noRoomB;
                    if (noRoom) trade.Accepted[trade.A] = trade.Accepted[trade.B] = null;
                    else
                    {
                        Saves.Atomically(() =>
                        {
                            gotA = a.Exchange(fromB, ShapeOf, limitsB)
                                ?? throw new InvalidOperationException(
                                    "First trade inventory changed during exchange");
                            gotB = b.Exchange(fromA, ShapeOf, limitsA)
                                ?? throw new InvalidOperationException(
                                    "Second trade inventory changed during exchange");
                        });
                        trade.Over = true;
                        (countA, countB) = (fromA.Count, fromB.Count);
                    }
                    break;
                }
            }
            fromALimits = ResolveOfferLimits(snapA!);
            fromBLimits = ResolveOfferLimits(snapB!);
            hasResolvedLimits = true;
        }
        if (prohibited)
        {
            await CancelPlayerTrade(trade.A, "trade participants or offered items changed", trade);
            return;
        }
        if (noRoom)
        {
            foreach (var (c, lacking) in new[] { (trade.A, noRoomA), (trade.B, noRoomB) })
            {
                if (!lacking || c.Closed || c.LeavingArea) continue;
                try
                {
                    await Send(c, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                        InstanceProtocol.BackendErrorId.NotEnoughRoomForItem),
                        "0x0018 player trade: not enough room for item", still: () => Current(trade));
                }
                catch (Exception ex) when (IsOutputFailure(ex)) { }
            }
            await SendTradeState(trade);
            return;
        }
        Console.WriteLine($"[gateway] trade completed: {CharacterName(trade.A)} gave {countA}, {CharacterName(trade.B)} gave {countB}");
        foreach (var (c, got) in new[] { (trade.A, gotA), (trade.B, gotB) })
        try
        {
            if (got is { Any: true })
                await SendInventoryDelta(c, PlayerInventories.MainInventory, got.RemovedIds, got.AddedItems,
                    $"0x00bf inventory 1: traded items in ({got.Added.Count} new, {got.Changed.Count} stack(s) grown)");
            await EndTradeView(c, trade.Other(c), accepted: true);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        finally { Volatile.Write(ref c.Trade, null); }
    }

    // C→S 0xb1 (cancel), a disconnect or leaving the area: every offered item is in its cell again on both sides, and
    // a request still waiting is closed on both sides too.
    internal static Task CancelPlayerTrade(Player player, string why, PlayerTrade? expected = null)
    {
        var trade = expected ?? player.PendingTrade ?? Volatile.Read(ref player.Trade);
        if (trade is null) return Task.CompletedTask;
        return WithOfferWindows(trade, () => player.PendingTrade == trade
            ? WithdrawRequest(trade) : CancelActiveTrade(trade, why));
    }

    static async Task CancelActiveTrade(PlayerTrade trade, string why)
    {
        lock (trade.Lock)
        {
            if (!Current(trade)) return;
            trade.Over = true;
        }
        Console.WriteLine($"[gateway] trade {CharacterName(trade.A)} <-> {CharacterName(trade.B)} cancelled: {why}");
        // Each side releases its own cells even if its peer's connection stalls or fails.
        await Task.WhenAll(Restore(trade.A), Restore(trade.B));

        async Task Restore(Player c)
        {
            try
            {
                try
                {
                    if (c.Closed) return;
                    await RestoreOfferView(c, trade.Hidden[c]);
                    await EndTradeView(c, trade.Other(c), accepted: false);
                }
                finally { await ReleaseOffers(c); }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
            finally { Volatile.Write(ref c.Trade, null); }
        }
    }

    internal static async Task EndTradeView(Player c, Player other, bool accepted)
    {
        await SendImmediate(c, InstanceNpcs.TradeClose(other.Id, accepted), $"0x00b9 trade with {CharacterName(other)} {(accepted ? "completed" : "closed")}");
        if (!c.Closed && !c.LeavingArea)
            await SendImmediate(c, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                accepted ? InstanceProtocol.BackendErrorId.TradeAccepted : InstanceProtocol.BackendErrorId.TradeCancelled),
                $"0x0018 player trade {(accepted ? "accepted" : "cancelled")}");
    }
}
