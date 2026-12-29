using System.Text.Json;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;

public static partial class Game
{
    // Sets or clears league quest flags (Quests.League ids, such as a Trial of Ascendancy's): saved with the account's stash
    // in the character's league, so every character of the league has them, then sent atomically with Player +0x1e8
    // hideout-unlock bits (raw9), AwardDisplay (0x01d5) banners on first 0 -> 1 transitions, and pushed to any other
    // online sessions on the same (account, league).
    const string HelenaHideoutNpcId = "Metadata/NPC/Missions/Hideout/Helena";

    static bool IsHelenaHideoutUnlocked(HideoutUnlockCatalog.HideoutNpcUnlock npc, IReadOnlySet<int> leagueFlags, IReadOnlySet<int> questFlags) =>
        npc.HideoutNpcId == HelenaHideoutNpcId && leagueFlags.Contains(Quests.League.HaveHideout);

    static bool AffectsPlayerRaw9ByLeagueFlag(int lqf) =>
        lqf == Quests.League.HaveHideout || HideoutUnlockCatalog.AffectsHideoutUnlockByLeagueFlag(lqf);

    /// <summary>Computes the merged 9-byte Player +0x1e8 bitset combining hideout unlocks (<c>HideoutNPCs</c> /
    /// <c>FixedHideoutDoodadTypes</c> + Helena <c>HaveHideout</c> rule) with account used-currency bits so
    /// <c>0x02bc</c> flag <c>0x0200</c> never wipes either subsystem.</summary>
    public static byte[] ComputePlayerRaw9(
        Player player,
        IReadOnlySet<int>? leagueFlags = null,
        IReadOnlySet<int>? questFlagRows = null,
        IReadOnlySet<string>? invitedHideoutNpcs = null,
        byte[]? usedCurrencies = null)
    {
        if (leagueFlags is null)
        {
            lock (player.Character.LeagueQuestFlags)
                leagueFlags = new HashSet<int>(player.Character.LeagueQuestFlags);
        }
        questFlagRows ??= PlayerQuestFlagRowsSet(player);
        invitedHideoutNpcs ??= Saves.IsOpen ? PersonalStashOf(player).InvitedHideoutNpcs() : null;
        byte[] raw = HideoutUnlockCatalog.ComputeRaw9(leagueFlags, questFlagRows, invitedHideoutNpcs, IsHelenaHideoutUnlocked);
        byte[] used = usedCurrencies ?? UsedCurrencyBits(player);
        for (int i = 0; i < raw.Length && i < used.Length; i++)
            raw[i] |= used[i];
        return raw;
    }

    /// <summary>Computes the 0-based bit indices (<c>0..71</c>) of the merged Player +0x1e8 bitset for spawn blobs.</summary>
    public static int[] ComputePlayerRaw9Bits(
        Player player,
        IReadOnlySet<int> leagueFlags,
        IReadOnlySet<int> questFlagRows,
        IReadOnlySet<string>? invitedHideoutNpcs)
    {
        byte[] raw = ComputePlayerRaw9(player, leagueFlags, questFlagRows, invitedHideoutNpcs);
        var bits = new List<int>(24);
        for (int i = 0; i < raw.Length * 8; i++)
            if ((raw[i >> 3] & (1 << (i & 7))) != 0)
                bits.Add(i);
        return [.. bits];
    }

    // Reconciles only persisted/touched flags against the committed AccountStash snapshot so purely in-memory
    // projected flags (HaveGuild, HaveGuildHideout, IsGuildLeader, CompletedMapFlag, Atlas active tree) are preserved.
    static (HashSet<int> Before, List<int> All, HashSet<int> After) ReconcileCharacterLeagueFlags(
        Player target, HashSet<int> currentStash, IEnumerable<int> touchedFlags)
    {
        lock (target.Character.LeagueQuestFlags)
        {
            var before = new HashSet<int>(target.Character.LeagueQuestFlags);
            target.Character.LeagueQuestFlags.UnionWith(currentStash);
            foreach (int f in touchedFlags)
                if (!currentStash.Contains(f))
                    target.Character.LeagueQuestFlags.Remove(f);
            var after = new HashSet<int>(target.Character.LeagueQuestFlags);
            return (before, [.. after.Order()], after);
        }
    }

    // Sets or clears league quest flags (Quests.League ids, such as a Trial of Ascendancy's): saved with the account's stash
    // in the character's league, so every character of the league has them, then sent atomically with Player +0x1e8
    // (hideout unlocks + used currencies), AwardDisplay (0x01d5) banners on first 0 -> 1 transitions, and pushed to any
    // other online sessions on the same (account, league).
    public static Task SetLeagueQuestFlags(Player player, IEnumerable<int> flags, bool on = true) =>
        SetLeagueQuestFlagsCore(player, flags, on, forceRaw9: false, priorRaw9Override: null);

    /// <summary>Commit league progress and retire its character objectives before either notification.
    /// Recheck the recipient once after any wait for the character's quest gate.</summary>
    public static async Task CompleteLeagueObjectives(Player player, IReadOnlyList<int> flags,
        IReadOnlyList<string> retire, Func<bool> eligible)
    {
        bool takeGate = QuestKillCommitOutput is null;
        if (takeGate) await player.Character.QuestGate.WaitAsync();
        try
        {
            if (!eligible()) return;
            if (flags.Count == 0)
                await SetQuestFlagsHeld(player, retire, on: false);
            else
                await SetLeagueQuestFlagsCore(player, flags, true, false, null, retire);
        }
        finally
        {
            if (takeGate) player.Character.QuestGate.Release();
        }
    }

    static async Task SetLeagueQuestFlagsCore(Player player, IEnumerable<int> flags, bool on, bool forceRaw9,
        byte[]? priorRaw9Override, IReadOnlyList<string>? retire = null)
    {
        List<int> wanted = [.. flags.Distinct()];
        if (wanted.Count == 0 || HardcoreProgressBlocked(player)) return;
        var stash = PersonalStashOf(player);
        var tx = stash.ApplyLeagueQuestFlags(wanted, on);
        var cleared = retire is null ? null : CommitQuestFlags(player, retire, on: false);
        // Re-read authoritative committed stash state right before reconciling each character so concurrent toggles
        // converge to the latest committed AccountStash truth instead of overwriting with an older snapshot.
        var currentStash = stash.LeagueQuestFlags.ToHashSet();
        var currentInvited = stash.InvitedHideoutNpcs();
        var (before, all, after) = ReconcileCharacterLeagueFlags(player, currentStash, wanted);
        bool anyHideoutFlag = forceRaw9 || wanted.Any(AffectsPlayerRaw9ByLeagueFlag);
        bool raw9Changed = false;
        byte[] newRaw9 = [];
        if (anyHideoutFlag)
        {
            var qfRows = PlayerQuestFlagRowsSet(player);
            byte[] used = UsedCurrencyBits(player);
            byte[] oldRaw9 = priorRaw9Override ?? ComputePlayerRaw9(player, before, qfRows, currentInvited, used);
            newRaw9 = ComputePlayerRaw9(player, after, qfRows, currentInvited, used);
            raw9Changed = !oldRaw9.AsSpan().SequenceEqual(newRaw9);
        }
        player.RefreshBlockers();
        Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}: league quest flag(s) {string.Join(", ", wanted)} {(on ? "set" : "cleared")}");
        // The stash has committed. A disconnect during the source send must not swallow sibling awards.
        try
        {
            if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                await SendWorldRecord(player, player.Id,
                    InstanceEntities.PlayerProgressUpdate(player.Id, leagueQuestFlags: Quests.League.Bits(all),
                        hideoutUnlocks: newRaw9, includeHideoutUnlocks: raw9Changed),
                    $"0x02bc player league quest flags: {string.Join(", ", all)}" + (raw9Changed ? " (+raw9)" : ""));
                if (tx.NewlySet.Count > 0)
                    await EmitLeagueAwards(player, tx.NewlySet);
                if (wanted.Contains(Quests.League.VillageFaustusMet)
                    && HideoutCatalog.ByArea(player.Layout.Hash) is not null
                    && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                {
                    RefreshAreaHideoutProjections(player);
                    await SendPlayerQuestFlags(player, "0x02bc player CanSeeFaustusInHideout refresh");
                }
                bool npcsUpdated = false;
                if (cleared is not null && !player.Closed && !player.LeavingArea)
                    npcsUpdated = await PublishQuestFlagsCore(player, cleared, on: false);
                if (!npcsUpdated && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                    await UpdateQuestNpcs(player,
                        $"league quest flag(s) {string.Join(", ", wanted)} {(on ? "set" : "cleared")}");
            }
        }
        finally
        {
            await PushLeagueFlagsToSiblings(player, stash, wanted, tx.NewlySet, anyHideoutFlag);
            if (wanted.Contains(Quests.League.VillageFaustusMet))
                await RefreshHideoutGuestsForFaustus(player);
        }
    }

    /// <summary>Synchronizes <paramref name="player"/> and online siblings from the committed <see cref="AccountStash"/>
    /// without mutating the stash (used after an atomic save transaction has already cleared or updated a flag).
    /// Requires explicit <paramref name="affectedFlags"/> so purely in-memory projected flags are always preserved.</summary>
    public static async Task SyncLeagueQuestFlagsFromStash(Player player, IEnumerable<int> affectedFlags)
    {
        if (!Saves.IsOpen) return;
        List<int> touched = [.. affectedFlags.Distinct()];
        if (touched.Count == 0) return;
        var stash = PersonalStashOf(player);
        var currentStash = stash.LeagueQuestFlags.ToHashSet();
        var invited = stash.InvitedHideoutNpcs();
        var (before, all, after) = ReconcileCharacterLeagueFlags(player, currentStash, touched);
        bool anyHideoutFlag = touched.Any(AffectsPlayerRaw9ByLeagueFlag)
            || before.Any(f => !after.Contains(f) && AffectsPlayerRaw9ByLeagueFlag(f))
            || after.Any(f => !before.Contains(f) && AffectsPlayerRaw9ByLeagueFlag(f));
        bool raw9Changed = false;
        byte[] newRaw9 = [];
        if (anyHideoutFlag)
        {
            var qfRows = PlayerQuestFlagRowsSet(player);
            byte[] used = UsedCurrencyBits(player);
            byte[] oldRaw9 = ComputePlayerRaw9(player, before, qfRows, invited, used);
            newRaw9 = ComputePlayerRaw9(player, after, qfRows, invited, used);
            raw9Changed = !oldRaw9.AsSpan().SequenceEqual(newRaw9);
        }
        player.RefreshBlockers();
        if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
        {
            await SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerProgressUpdate(player.Id, leagueQuestFlags: Quests.League.Bits(all),
                    hideoutUnlocks: newRaw9, includeHideoutUnlocks: raw9Changed),
                "0x02bc player league quest flags synced from stash" + (raw9Changed ? " (+raw9)" : ""));
            if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
                await UpdateQuestNpcs(player, "league quest flags synced from stash");
        }
        await PushLeagueFlagsToSiblings(player, stash, touched, [], anyHideoutFlag);
    }

    /// <summary>Persists a hideout NPC invitation for the account &amp; league, optionally sets its unlock league flag(s),
    /// and syncs merged Player +0x1e8 (<c>raw9</c>) to the caller and online siblings in one update.</summary>
    public static Task<bool> InviteHideoutNpcAsync(Player player, string hideoutNpcId, int? alsoSetLeagueFlag = null) =>
        InviteHideoutNpcAsync(player, hideoutNpcId, alsoSetLeagueFlag is int f ? [f] : null);

    /// <summary>Persists a hideout NPC invitation for the account &amp; league, optionally sets unlock league flags,
    /// and syncs merged Player +0x1e8 (<c>raw9</c>) to the caller and online siblings in one update.</summary>
    public static async Task<bool> InviteHideoutNpcAsync(Player player, string hideoutNpcId, IEnumerable<int>? alsoSetLeagueFlags)
    {
        if (HardcoreProgressBlocked(player) || !Saves.IsOpen || string.IsNullOrEmpty(hideoutNpcId)) return false;
        var stash = PersonalStashOf(player);
        var qfRows = PlayerQuestFlagRowsSet(player);
        byte[] used = UsedCurrencyBits(player);
        var beforeLqfs = stash.LeagueQuestFlags.ToHashSet();
        var beforeInvited = stash.InvitedHideoutNpcs();
        byte[] oldRaw9 = ComputePlayerRaw9(player, beforeLqfs, qfRows, beforeInvited, used);

        bool added = stash.InviteHideoutNpc(hideoutNpcId);
        List<int>? flags = alsoSetLeagueFlags?.Distinct().ToList();
        if (flags is { Count: > 0 })
        {
            await SetLeagueQuestFlagsCore(player, flags, on: true, forceRaw9: added, priorRaw9Override: added ? oldRaw9 : null);
            return added;
        }
        if (added)
        {
            var afterLqfs = stash.LeagueQuestFlags.ToHashSet();
            var afterInvited = stash.InvitedHideoutNpcs();
            byte[] newRaw9 = ComputePlayerRaw9(player, afterLqfs, qfRows, afterInvited, used);
            if (!oldRaw9.AsSpan().SequenceEqual(newRaw9))
                await SendHideoutUnlocks(player, $"0x02bc hideout unlocks after inviting {hideoutNpcId}");
            await PushHideoutUnlocksToSiblings(player, afterLqfs, afterInvited);
        }
        return added;
    }

    static async Task RefreshHideoutGuestsForFaustus(Player owner)
    {
        if (owner.Character.Account is not { Length: > 0 } ownerAccount) return;
        string ownerLeague = owner.Character.League ?? "";
        foreach (var peer in InGame.Keys)
        {
            if (ReferenceEquals(peer, owner) || peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent) continue;
            // Same-(account, league) siblings are refreshed once inside PushLeagueFlagsToSiblings.
            if (string.Equals(peer.Character.Account, ownerAccount, StringComparison.OrdinalIgnoreCase)
                && string.Equals(peer.Character.League, ownerLeague, StringComparison.OrdinalIgnoreCase)) continue;
            if (HideoutCatalog.ByArea(peer.Layout.Hash) is null) continue;
            try
            {
                if (HideoutOwnerIdentity(peer) is not { Account: var peerOwnerAcc, League: var peerOwnerLeague })
                    continue;
                if (!string.Equals(peerOwnerAcc, ownerAccount, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(peerOwnerLeague, ownerLeague, StringComparison.OrdinalIgnoreCase))
                    continue;
                RefreshAreaHideoutProjections(peer);
                await SendPlayerQuestFlags(peer, "0x02bc guest CanSeeFaustusInHideout refresh");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.WriteLine($"[gateway] {peer.Connection.Remote} guest CanSeeFaustusInHideout refresh failed: {ex.Message}");
            }
        }
    }

    static HashSet<int> PlayerQuestFlagRowsSet(Player player) =>
        [.. Quests.Rows(player.Character.QuestFlagsSnapshot())];

    static async Task EmitLeagueAwards(Player player, IEnumerable<int> newlySetLqfs)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        HashSet<byte>? sent = null;
        foreach (int lqf in newlySetLqfs)
            foreach (var award in HideoutUnlockCatalog.AwardsForLeagueFlag(lqf))
                if ((sent ??= []).Add(award.Row))
                    await Send(player, InstanceProtocol.AwardDisplay(award.Row),
                        $"0x01d5 award display: {award.Id} (row {award.Row}, LQF {lqf})");
    }

    static async Task EmitQuestAwards(Player player, IEnumerable<int> changedQuestFlagRows)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        HashSet<byte>? sent = null;
        foreach (int qfRow in changedQuestFlagRows)
            foreach (var award in HideoutUnlockCatalog.AwardsForQuestFlag(qfRow))
                if ((sent ??= []).Add(award.Row))
                    await Send(player, InstanceProtocol.AwardDisplay(award.Row),
                        $"0x01d5 award display: {award.Id} (row {award.Row}, QF row {qfRow})");
    }

    static async Task PushLeagueFlagsToSiblings(Player source, AccountStash stash, IReadOnlyCollection<int> touchedFlags,
        IReadOnlyList<int> newlySet, bool anyHideoutFlag)
    {
        if (source.Character.Account is not { Length: > 0 } account) return;
        string? league = source.Character.League;
        bool faustusTouched = touchedFlags.Contains(Quests.League.VillageFaustusMet);
        foreach (var peer in InGame.Keys)
        {
            if (ReferenceEquals(peer, source) || peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent
                || HardcoreProgressBlocked(peer)) continue;
            if (!string.Equals(peer.Character.Account, account, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(peer.Character.League, league, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                // Read committed stash freshly for each sibling so concurrent toggles never overwrite newer state.
                var committed = stash.LeagueQuestFlags.ToHashSet();
                var invited = stash.InvitedHideoutNpcs();
                var (peerBefore, peerAll, peerAfter) = ReconcileCharacterLeagueFlags(peer, committed, touchedFlags);
                bool peerRaw9Changed = false;
                byte[] peerRaw9 = [];
                if (anyHideoutFlag)
                {
                    var peerQfRows = PlayerQuestFlagRowsSet(peer);
                    byte[] used = UsedCurrencyBits(peer);
                    byte[] oldRaw9 = ComputePlayerRaw9(peer, peerBefore, peerQfRows, invited, used);
                    peerRaw9 = ComputePlayerRaw9(peer, peerAfter, peerQfRows, invited, used);
                    peerRaw9Changed = !oldRaw9.AsSpan().SequenceEqual(peerRaw9);
                }
                peer.RefreshBlockers();
                await SendWorldRecord(peer, peer.Id,
                    InstanceEntities.PlayerProgressUpdate(peer.Id, leagueQuestFlags: Quests.League.Bits(peerAll),
                        hideoutUnlocks: peerRaw9, includeHideoutUnlocks: peerRaw9Changed),
                    "0x02bc sibling league quest flags sync" + (peerRaw9Changed ? " (+raw9)" : ""));
                if (newlySet.Count > 0)
                    await EmitLeagueAwards(peer, newlySet);
                if (faustusTouched && HideoutCatalog.ByArea(peer.Layout.Hash) is not null && !peer.Closed && !peer.LeavingArea)
                {
                    RefreshAreaHideoutProjections(peer);
                    await SendPlayerQuestFlags(peer, "0x02bc sibling CanSeeFaustusInHideout refresh");
                }
                if (!peer.Closed && !peer.LeavingArea && peer.Connection.PlayerSent)
                    await UpdateQuestNpcs(peer, "sibling league quest flags sync");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.WriteLine($"[gateway] {peer.Connection.Remote} sibling league quest flags sync failed: {ex.Message}");
            }
        }
    }

    static async Task PushHideoutUnlocksToSiblings(Player source, HashSet<int> committed, HashSet<string> invited)
    {
        if (source.Character.Account is not { Length: > 0 } account) return;
        string? league = source.Character.League;
        foreach (var peer in InGame.Keys)
        {
            if (ReferenceEquals(peer, source) || peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent
                || HardcoreProgressBlocked(peer)) continue;
            if (!string.Equals(peer.Character.Account, account, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(peer.Character.League, league, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                byte[] peerRaw9 = ComputePlayerRaw9(peer, committed, PlayerQuestFlagRowsSet(peer), invited);
                await SendWorldRecord(peer, peer.Id, InstanceEntities.PlayerHideoutUnlocksUpdate(peer.Id, peerRaw9),
                    "0x02bc sibling hideout unlocks sync (raw9)");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.WriteLine($"[gateway] {peer.Connection.Remote} sibling hideout unlocks sync failed: {ex.Message}");
            }
        }
    }

    /// <summary>Sends the player's merged Player +0x1e8 bitset (0x02bc flag 0x0200: hideout unlocks + used currencies).</summary>
    public static Task SendHideoutUnlocks(Player player, string log = "0x02bc player hideout unlocks (raw9)")
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || !Saves.IsOpen) return Task.CompletedTask;
        byte[] raw9 = ComputePlayerRaw9(player);
        return SendWorldRecord(player, player.Id, InstanceEntities.PlayerHideoutUnlocksUpdate(player.Id, raw9), log);
    }

    // Sets or clears quest flags for the character (saved at once) and sends the player's flag set again; one change at a
    // time per connection (QuestGate), so a background sync never interleaves with another change.
    public static async Task SetQuestFlags(Player player, IEnumerable<string> flags, bool on = true)
    {
        if (flags is ICollection<string> { Count: 0 }) return;
        if (QuestKillCommitOutput is not null)
        {
            await SetQuestFlagsHeld(player, flags, on);
            return;
        }
        await player.Character.QuestGate.WaitAsync();
        try { await SetQuestFlagsHeld(player, flags, on); }
        finally { player.Character.QuestGate.Release(); }
    }

    public sealed record QuestFlagCommit(List<string> Changed, List<int> All,
        List<string> Effective, List<uint> Removed)
    {
        public IReadOnlyDictionary<uint, string>? RemovedFlags { get; init; }
    }

    // Gameplay and persistence commit before any notification. Caller holds the combat lock when used by simulation.
    public static QuestFlagCommit? CommitQuestFlags(Player player, IEnumerable<string> flags, bool on = true)
    {
        if (flags is ICollection<string> { Count: 0 }) return null;
        List<string>? wanted = null;
        foreach (string flag in flags)
        {
            wanted ??= [];
            if (!wanted.Contains(flag)) wanted.Add(flag);
        }
        if (wanted is null) return null;
        // Queued work cannot mutate progress after a committed Hardcore death.
        if (HardcoreProgressBlocked(player)) return null;
        var clientBefore = PlayerQuestFlags(player);
        var ownBefore = player.Character.QuestFlagsSnapshot();
        bool InstanceHas(string flag) => player.Instance?.HasState(flag) == true;
        var had = wanted.ToDictionary(f => f, f => Quests.IsInstanceFlag(f)
            ? InstanceHas(f) : Quests.ClientHas(f, ownBefore, clientBefore));
        var changed = new List<string>();
        List<string>? instanceChanges = null;
        lock (player.Character.QuestFlagsLock)
        {
            foreach (string flag in wanted)
            {
                if (Quests.IsInstanceFlag(flag)) continue;
                // A flag every character is given (Quests.EveryCharacter) but has not earned yet is earned now: saved, though
                // the client may have had it (Kitava's death sets EndGameAvailable, which a hideout and the maps had).
                if (on ? player.Character.QuestFlags.Add(flag) | player.Character.UnearnedQuestFlags.Remove(flag) : player.Character.QuestFlags.Remove(flag)) changed.Add(flag);
            }
        }
        foreach (string flag in wanted)
        {
            if (Quests.IsInstanceFlag(flag) && player.Instance is { } instance && (on ? instance.SetState(flag) : instance.ClearState(flag)))
                (instanceChanges ??= []).Add(flag);
        }
        if (changed.Count == 0 && instanceChanges is null) return null;
        if (changed.Count > 0) CharacterSaves.ChangeQuestFlags(CharacterName(player), changed, on);
        List<string>? autoCleared = null;
        if (on && changed.Count > 0)
        {
            var retiredFlags = QuestsOf(player).ClearedWhenSet(changed);
            // An entered instance flag with an Until is the character's mark of the instance where they first set the
            // Until (Quests.MarkedWhenSet, OwnInstanceFlag): set here, in this area's instance, rather than on entry.
            if (player.Instance is { } markInstance)
                foreach (string mark in QuestsOf(player).MarkedWhenSet(player.Layout.Id, changed))
                    markInstance.SetState(OwnInstanceFlag(player, mark));
            lock (player.Character.QuestFlagsLock)
            {
                foreach (string retired in retiredFlags)
                    if (player.Character.QuestFlags.Remove(retired))
                        (autoCleared ??= []).Add(retired);
            }
            if (autoCleared is not null)
                CharacterSaves.ChangeQuestFlags(CharacterName(player), autoCleared, on: false);
        }
        // A flag with refund points (QuestStaticRewards) was credited by the save: the balance follows it.
        if (on && changed.Any(f => QuestStaticRewards.Default.Find(f) is { RefundPoints: > 0 }))
        {
            player.Character.RefundPoints = CharacterSaves.Load(CharacterName(player))?.RefundPoints ?? player.Character.RefundPoints;
            player.Character.SavedPassiveProgress = new(player.Character.MainAscendancy, player.Character.Passives, player.Character.MasteryEffects, player.Character.RefundPoints);
        }
        if (ChangesResistancePenalty(changed) || ChangesQuestStats(changed))
        {
            player.Pools = PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
        }
        var all = PlayerQuestFlags(player);
        var own = player.Character.QuestFlagsSnapshot();
        bool Has(string flag) => Quests.IsInstanceFlag(flag) ? InstanceHas(flag) : Quests.ClientHas(flag, own, all);
        if (instanceChanges is not null) changed.AddRange(instanceChanges);
        var effective = Quests.EffectiveChanges(changed, f => had[f], Has);
        if (autoCleared is not null)
            foreach (string retired in autoCleared)
                if (!effective.Contains(retired)) effective.Add(retired);
        // Resolve flags outside the room lock. No send or quest callbacks run while it is held.
        var opened = effective.Where(Has).ToHashSet();
        List<uint> gone = [];
        Dictionary<uint, string>? goneFlags = null;
        lock (player.QuestRoomObjects)
        {
            foreach (var (id, room) in player.QuestRoomObjects)
                if (opened.Contains(room.Flag))
                {
                    gone.Add(id);
                    (goneFlags ??= [])[id] = room.Flag;
                }
            foreach (uint id in gone) player.QuestRoomObjects.Remove(id);
        }
        player.UpdateBarrier();
        player.RefreshBlockers();
        if (player.QuestBlockers.Any(b => effective.Contains(b.Rule.UnblockedBy))) UpdateQuestBlockers(player);
        return new(changed, all, effective, gone) { RemovedFlags = goneFlags };
    }

    /// <summary>Sets or clears quest flags while holding <c>QuestGate</c> (ABI-stable <c>Task</c> signature).</summary>
    public static Task SetQuestFlagsHeld(Player player, IEnumerable<string> flags, bool on = true) =>
        SetQuestFlagsHeldWithResult(player, flags, on);

    /// <summary>Sets or clears quest flags while holding <c>QuestGate</c>, returning the commit record when any flag changed.</summary>
    public static async Task<QuestFlagCommit?> SetQuestFlagsHeldWithResult(Player player, IEnumerable<string> flags, bool on = true)
    {
        QuestFlagCommit? committed = CommitQuestFlags(player, flags, on);
        if (committed is not null) await PublishQuestFlags(player, committed, on);
        return committed;
    }

    public static Task PublishQuestFlags(Player player, QuestFlagCommit change, bool on = true) =>
        PublishQuestFlagsCore(player, change, on);

    static async Task<bool> PublishQuestFlagsCore(Player player, QuestFlagCommit change, bool on = true)
    {
        foreach (string flag in change.Changed) Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}: quest flag {flag} {(on ? "set" : "cleared")}");
        if (player.Closed || !player.Connection.PlayerSent) return false;
        if (QuestKillCommitOutput is { } output)
            output.Add(new([], "current quest flags", Kind: PlayerMinions.OutputKind.QuestFlags));
        else
            await SendWorldRecord(player, player.Id, [], "0x02bc player quest flags (current)",
                atGate: () => QuestFlagPresentation(player));
        return await PublishQuestFlagsAfterRecordCore(player, change.Changed, change.Effective, on, change.Removed,
            change.RemovedFlags);
    }

    // What a quest flag change publishes after the player's flag record: stats, messages, passives, the newly
    // effective flags' world changes, voice lines, achievements, awards and hideout unlocks. PublishQuestFlags runs it,
    // and so does a minion's or a projectile's kill (QueueKillQuestFlagsLocked, then PublishMinionOutcomesFor under
    // QuestGate), whose own outputs carry the record and remove the room objects.
    internal static Task PublishQuestFlagsAfterRecord(Player player, List<string> changed, List<string> effective,
        bool on = true, IReadOnlyList<uint>? removed = null, IReadOnlyDictionary<uint, string>? removedFlags = null) =>
        PublishQuestFlagsAfterRecordCore(player, changed, effective, on, removed, removedFlags);

    static async Task<bool> PublishQuestFlagsAfterRecordCore(Player player, List<string> changed,
        List<string> effective, bool on = true, IReadOnlyList<uint>? removed = null,
        IReadOnlyDictionary<uint, string>? removedFlags = null)
    {
        bool npcsUpdated = false;
        if (ChangesResistancePenalty(changed) || ChangesQuestStats(changed))
            await SendCharacterStats(player, PlayerStatChange.Build);
        // A flag's QuestStaticRewards message (Kitava's "permanently weakened"): the client does not show it from the flag.
        if (on)
            foreach (string flag in changed)
                if (QuestStaticRewards.Default.Find(flag)?.Message is ushort text)
                    await Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.ClientString, (ushort)(text + 1)),
                        $"0x0018 {flag} message (ClientStrings {text})");
        // Quest passive and refund points (QuestStaticRewards) are in the tree's numbers.
        if (ChangesStaticRewards(changed))
            await SendPassives(player);
        List<string> immediateEffective = effective;
        if (TryDeferTalk534Flags(player, effective, out var remainingEffective, out var staleDeferredFlags))
            immediateEffective = remainingEffective;
        else if (staleDeferredFlags is { Length: > 0 })
            immediateEffective = [.. immediateEffective, .. staleDeferredFlags.Where(f => !immediateEffective.Contains(f))];
        if (immediateEffective.Count > 0)
        {
            await SyncCampaignTransitionsForFlags(player, immediateEffective);
            await UpdateShownTransitions(player, $"quest flags {string.Join(", ", immediateEffective)}");
            // An instance flag changes every peer's view too (the peer's own commit of it changes nothing).
            if (immediateEffective.Any(Quests.IsInstanceFlag))
            {
                var instanceFlags = immediateEffective.Where(Quests.IsInstanceFlag).ToArray();
                foreach (var other in player.Instance.Presence.PlayersExcept(player.Id))
                    QueueDoorRefresh(other, instanceFlags);
            }
            await UpdateQuestNpcs(player, $"quest flags {string.Join(", ", immediateEffective)}");
            npcsUpdated = true;
            if (immediateEffective.Contains(GlyphQuest.PlacedGlyphs))
                await ChangeSubmergedPassage(player, ClientHasQuestFlag(player, GlyphQuest.PlacedGlyphs));
            // The quest engine's objects and chests whose state follows a flag (World/Quest/QuestEngine.cs).
            await UpdateQuestObjectStates(player, immediateEffective);
        }
        foreach (uint id in removed ?? [])
            await ReleaseQuestRoomObject(player, id, removedFlags?.GetValueOrDefault(id));
        var changedRows = Quests.Rows(changed);
        if (on)
        {
            await CharacterVoiceLines.OnQuestFlagsPublishedHeld(player, effective);
            await CheckQuestFlagAchievements(player, changed);
            await EmitQuestAwards(player, changedRows);
        }
        // Refresh Player +0x1e8 whenever a HideoutNPCs.QuestFlag (e.g. Helena QF 242) is set or cleared.
        if (changedRows.Any(HideoutUnlockCatalog.AffectsHideoutUnlockByQuestFlag))
            await SendHideoutUnlocks(player, "0x02bc hideout unlocks after quest flag");
        return npcsUpdated;
    }

    // SpawnQuestRoomObjects creates private BlockerObjects. Transitionable dissolves the wall, but the
    // client's TriggerableBlockage keeps its footprint until explicitly opened alongside the animation.
    public static Task ReleaseQuestRoomObject(Player player, uint id, string? flag) =>
        ReleaseQuestRoomObject(player, id, flag, null);

    static Task ReleaseQuestRoomObject(Player player, uint id, string? flag, Func<bool>? tryConsume,
        WorldObject? incarnation = null) => Private(player, async () =>
    {
        var output = player.Connection.WorldOutput;
        var target = incarnation ?? output.ActiveObject(id, allowUntracked: !player.Connection.LockstepClient);
        // Recheck the original without creating a placeholder on retry. A pending real birth is still valid.
        bool Obsolete() => target is null || (target.Placeholder
            ? !target.IsReady : !ReferenceEquals(output.ActiveObject(id), target));
        bool projected = false;
        bool HasRoomObject()
        {
            lock (player.QuestRoomObjects) return player.QuestRoomObjects.ContainsKey(id);
        }
        bool Release()
        {
            projected = true;
            return (tryConsume is null || tryConsume()) && !player.Closed && !player.LeavingArea
                && !HasRoomObject() && !Obsolete()
                && target is not null && QuestKillCommitOutput?.Removing(target) != true;
        }

        // A sibling removal can invalidate the birth before the projection runs. Claim only this stale
        // receipt, under the same ownership and send-gate checks, so the rest of the queue can drain now.
        Task DiscardStale() => tryConsume is null || projected || !Obsolete() ? Task.CompletedTask
            : SendWorldBatch(player, [], _ => { tryConsume(); return null; });
        if (Obsolete())
        {
            await DiscardStale();
            return;
        }
        string? type = flag is null ? null : QuestsOf(player).RoomObjectTypeForFlag(player.Layout.Id, flag);
        // Admit the icon and the release together. Two publishers can both pass a separate peek before either consumes.
        byte[]? hide = null;
        if (type is not null && QuestObjectTypes.Find(type) is { } info)
        {
            if (info.Components.ToList().IndexOf("MinimapIcon") is int miIdx and >= 0)
                hide = InstanceEntities.HideMinimapIcon(id, (byte)miIdx);
            if (QuestObject.TransitionableIndex(info.Components) is int tr and >= 0)
            {
                bool blockage = info.Components.Contains("TriggerableBlockage");
                string opcodes = blockage ? "0x02bc/0x01c6" : "0x02bc";
                await SendWorldRecordsResult(player, id, () =>
                {
                    if (!Release()) return null;
                    var dissolve = InstanceEntities.TransitionableUpdate(id, (byte)tr, 2);
                    if (hide is null)
                        return blockage ? [dissolve, InstanceEntities.BlockageUpdate(id, false)] : [dissolve];
                    return blockage ? [hide, dissolve, InstanceEntities.BlockageUpdate(id, false)] : [hide, dissolve];
                }, $"{opcodes} open room object 0x{id:x} {type.Split('/')[^1]}",
                    incarnation: target, still: null, sync: null);
                await DiscardStale();
                return;
            }
        }
        await RemoveWorldObject(player, id, $"0x02bd remove room object 0x{id:x} (quest flag set)",
            still: null, atGate: () => Release() ? InstanceProtocol.RemoveObject(id) : null, finalUpdate: hide,
            incarnation: target);
        await DiscardStale();
    });

    // Whole flag sets are projections, not snapshots: combat can commit while a normal setter awaits the cipher gate.
    // These pure projections never take QuestGate, so QuestGate -> cipher -> Monsters keeps its existing lock order.
    static byte[]? QuestFlagPresentation(Player player)
    {
        return player.Closed || player.LeavingArea || !player.Connection.PlayerSent ? null
            : InstanceEntities.PlayerQuestFlagsUpdate(player.Id, PlayerQuestFlags(player));
    }

    /// <summary>Sends the player's current effective quest flags (including transient <c>GameEvents.AreaQuestFlags</c>)
    /// without mutating saved character flags.</summary>
    public static Task SendPlayerQuestFlags(Player player, string log = "0x02bc player quest flags (current)") =>
        player.Closed || !player.Connection.PlayerSent ? Task.CompletedTask
            : SendWorldRecord(player, player.Id, [], log, atGate: () => QuestFlagPresentation(player));

    static OutputBatch? QuestTransitionRecords(Player player, WorldAdmission admission, uint id, AreaTransitionObject transition)
    {
        if (player.Closed || player.LeavingArea || !player.Layout.AreaTransitions.Any(e => e.Id == id && ReferenceEquals(e.Transition, transition))) return null;
        var records = new WorldRecordBuilder(player, admission);
        if (TransitionShown(player, id, transition))
        {
            records.Create(id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(transition.Type), global::VaalSideAreas.TransitionBlob(player, transition)));
            // A scripted open exit already carries the wake bit in its create.
            if (!transition.Wake && AreaTransitionCreateAwake(transition))
                records.Presentation(id, InstanceProtocol.EnterWakeZone(id));
        }
        else
        {
            if (QuestObjectTypes.Find(transition.Type)?.Components.ToList().IndexOf("MinimapIcon") is int mi and >= 0)
                records.World(id, InstanceEntities.HideMinimapIcon(id, (byte)mi));
            records.Remove(id);
        }
        return records.Build();
    }

    // The quest flag an area transition needs (Quests.FlagToEnter), or null. Such an exit is created only once the character
    // has the flag: The Twilight Strand's gate into Lioneye's Watch appears when Hillock dies (a1q1, 12-quests.md §6).
    public static string? TransitionFlag(Player player, AreaTransitionObject transition) =>
        // The plaza's way into the Labyrinth leads to the day's first room: shown once its door is open (ChooseLabyrinth).
        player.Layout.Id == LabyrinthDay.Plaza && transition.SourceType == LabyrinthDay.Entrance ? LabyrinthDay.PlazaDoorOpen
        // Izaro's arena's ways out (the layout's disabled ones): shown once his trial in this instance is won; the way in
        // once the corridor's gate is open.
        : transition.LayoutDisabled && LabyrinthDay.IzaroRoom(player.Layout.Id, player.Seed) is not null ? IzaroFights.Beaten
        : transition.SourceType == IzaroFights.ArenaTransition && LabyrinthDay.IzaroRoom(player.Layout.Id, player.Seed) is not null ? IzaroFights.GateOpen
        : transition.LayoutDisabled && transition.TeleportTo.HasValue && QuestsOf(player).DisabledTeleportFlag(player.Layout.Id) is { } locked ? locked
        : AreaTransitionCatalog.IdOf(transition.DestinationHash16) is { } dest
            && QuestsOf(player).ExitOf(player.Layout.Id, dest, transition.Entrance) is { } gate ? gate.Flag : null;

    // Whether a Labyrinth tier's trials are done (Labyrinths RequiredTrials: Normal's six, …; the character's flag or the
    // league's, LabyrinthTrials).
    public static bool LabyrinthTrialsDone(Player player, int tier, out int done, out int count)
    {
        var trials = LabyrinthTrials.Trials.Where(t => LabyrinthTrials.Tier(t) == tier).ToList();
        lock (player.Character.LeagueQuestFlags)
            done = trials.Count(t => player.Character.HasQuestFlag(t.Flag) || player.Character.LeagueQuestFlags.Contains(t.LeagueFlag));
        count = trials.Count;
        return count > 0 && done == count;
    }

    const string OfferingToTheGoddessId = "Metadata/Items/MapFragments/CurrencyOfferingToTheGoddess";
    const string LegacyOfferingToTheGoddessId = "Metadata/Items/Labyrinth/OfferingToTheGoddess";

    sealed record LabyrinthBonusCache(object Key, (string Id, string Name, int Level)[] Rows);
    static int[]? _labyrinthMinLevels;
    static LabyrinthBonusCache? _labyrinthBonusItems;

    // The select window's option for a LabyrinthBonusItems row (Tribute, Gift, Dedication to the Goddess): its 1-based row in
    // C→S 0x212's high nibble, over the Eternal tier in the low one (0x140bd2390 numbers the rows from 1; 0 is the Offering).
    static (string Id, string Name, int Level)? LabyrinthBonusItem(int bonus)
    {
        object key = GameServer.Core.ClientTables.CacheKey;
        var cached = Volatile.Read(ref _labyrinthBonusItems);
        if (cached is null || !Equals(cached.Key, key))
        {
            if (!GameServer.Core.ClientTables.Has("LabyrinthBonusItems") || !GameServer.Core.ClientTables.Has("BaseItemTypes"))
                return null;
            var list = new List<(string, string, int)>();
            var baseItems = GameServer.Core.ClientTables.Table("BaseItemTypes");
            foreach (var row in GameServer.Core.ClientTables.Table("LabyrinthBonusItems"))
                list.Add(row.IntOrNull("BaseItemType") is int b && b >= 0 && b < baseItems.Count
                    ? (baseItems[b].Text("Id") ?? "", baseItems[b].Text("Name") ?? "", row.IntOrNull("AreaLevel") ?? 0) : ("", "", 0));
            cached = new LabyrinthBonusCache(key, [.. list]);
            Volatile.Write(ref _labyrinthBonusItems, cached);
        }
        var rows = cached.Rows;
        return bonus >= 1 && bonus <= rows.Length && rows[bonus - 1].Id.Length > 0
            ? rows[bonus - 1] : null;
    }

    public static string MapTrialOffering(Player player) =>
        RollTrialOffering(MapTrialOrigin(player)?.TrialUpgradeChance ?? 0, AreaRng(player));

    static string RollTrialOffering(int upgradeChance, Random rng)
    {
        const string normal = "Metadata/Items/MapFragments/CurrencyOfferingToTheGoddess";
        if (upgradeChance <= 0 || rng.Next(100) >= upgradeChance) return normal;
        int count = GameServer.Core.ClientTables.TableOrEmpty("LabyrinthBonusItems").Count;
        return count > 0 && LabyrinthBonusItem(rng.Next(count) + 1) is { } bonus ? bonus.Id : normal;
    }

    static int LabyrinthMinLevel(int tier)
    {
        if (_labyrinthMinLevels is null)
        {
            int[] levels = [0, 0, 40, 50, 68];
            if (GameServer.Core.ClientTables.Has("Labyrinths"))
                foreach (var row in GameServer.Core.ClientTables.Table("Labyrinths"))
                    if (row.IntOrNull("Tier") is int t and >= 1 and <= 4 && row.IntOrNull("MinLevel") is int min)
                        levels[t] = min;
            _labyrinthMinLevels = levels;
        }
        return tier is >= 1 and <= 4 ? _labyrinthMinLevels[tier] : 0;
    }

    // The Eternal Labyrinth's key: an Offering to the Goddess (bonusId null) or the chosen bonus item.
    static bool IsLabyrinthKey(ItemCatalog catalog, Item item, string? bonusId) =>
        catalog.ByHash(item.TypeHash)?.Id is { } id
        && (bonusId is null ? id is OfferingToTheGoddessId or LegacyOfferingToTheGoddessId : id == bonusId);

    static (byte Row, InventoryItem Item)? FindLabyrinthOffering(Player player, string? bonusId)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        byte[] rows = ExpandedInventoryGranted(player)
            ? [PlayerInventories.MapDevice, PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
            : [PlayerInventories.MapDevice, PlayerInventories.MainInventory];
        foreach (byte row in rows)
            foreach (var entry in items.Items(row))
                if (IsLabyrinthKey(catalog, entry.Item, bonusId))
                    return (row, entry);
        return null;
    }

    static (AccountStash Stash, int Tab, InventoryItem Item)? FindLabyrinthOfferingInStash(Player player, string? bonusId)
    {
        var catalog = ItemsFor(player);
        var stash = PersonalStashOf(player);
        for (int tab = 0; tab < stash.Count; tab++)
        {
            if (!stash.IsShownTab(tab) || stash.IsPublic(tab)
                || stash.TabType(tab) is StashRules.Trade or StashRules.Folder) continue;
            foreach (var entry in stash.Inventory(tab).Items)
                if (IsLabyrinthKey(catalog, entry.Item, bonusId))
                    return (stash, tab, entry);
        }
        return null;
    }

    /// <summary>Atomically consumes one Offering to the Goddess (or the bonus item <paramref name="bonusId"/>) from the
    /// Labyrinth altar (MapDevice row 13) or inventory.</summary>
    public static (byte Row, uint ItemId, InventoryItem? Left)? ConsumeLabyrinthOffering(Player player, string? bonusId = null)
    {
        var items = ItemsOf(player);
        return Saves.Atomically<(byte Row, uint ItemId, InventoryItem? Left)?>(() =>
        {
            if (FindLabyrinthOffering(player, bonusId) is not var (row, entry)) return null;
            if (items.ConsumeOne(row, entry.Id) is not { } taken) return null;
            return (row, entry.Id, taken.Left);
        });
    }

    /// <summary>Atomically consumes one Offering to the Goddess (or the bonus item <paramref name="bonusId"/>) from a
    /// non-public personal stash tab.</summary>
    public static (AccountStash Stash, AccountStash.Payment Payment)? ConsumeLabyrinthOfferingFromStash(Player player, string? bonusId = null) =>
        Saves.Atomically<(AccountStash Stash, AccountStash.Payment Payment)?>(() =>
        {
            if (FindLabyrinthOfferingInStash(player, bonusId) is not var (stash, tab, entry)) return null;
            if (stash.PayOne(tab, entry, allowPublic: false) is not { } payment) return null;
            return (stash, payment);
        });

    public static string? LabyrinthAdmissionFailure(Player player, int tier, int bonus = 0)
    {
        if (tier is < 1 or > 4) return "this difficulty is not supported";
        (string Id, string Name, int Level)? bonusItem = null;
        if (bonus != 0 && (tier != 4 || (bonusItem = LabyrinthBonusItem(bonus)) is null)) return "this Labyrinth is not supported";
        int minLevel = LabyrinthMinLevel(tier);
        if (minLevel > 0 && player.Pools.Level < minLevel) return $"requires level {minLevel}";
        if (tier >= 2)
        {
            string prevFlag = tier switch { 2 => "LabyrinthComplete1", 3 => "LabyrinthComplete2", _ => "LabyrinthComplete3" };
            string prevName = tier switch { 2 => "Normal", 3 => "Cruel", _ => "Merciless" };
            if (!player.Character.HasQuestFlag(prevFlag)
                && !player.Character.MainAscendancy.EarnedAwards.Contains(global::AscendancyRules.AwardKeys[tier - 2]))
                return $"requires completing the {prevName} Labyrinth";
        }
        // Eternal Labyrinth (tier 4) requires an Offering to the Goddess, or the bonus item the option names (since 3.16,
        // map trials are not required).
        if (tier == 4)
            return FindLabyrinthOffering(player, bonusItem?.Id) is not null || FindLabyrinthOfferingInStash(player, bonusItem?.Id) is not null
                ? null : $"requires {(bonusItem is { } b ? b.Name : "an Offering to the Goddess")}";
        return LabyrinthTrialsDone(player, tier, out int done, out int count)
            ? null : $"requires all {count} trials ({done} completed)";
    }

    public static string? OpenLabyrinthEntrance(Player player, int tier, uint day)
    {
        if (player.Layout.Id != LabyrinthDay.Plaza || player.LabyrinthEntry is not null || player.Closed || player.LeavingArea)
            return "the plaza entrance cannot be changed";
        if (LabyrinthAdmissionFailure(player, tier) is { } failure) return failure;

        var (id, portal) = player.Layout.AreaTransitions.FirstOrDefault(t => t.Transition.SourceType == LabyrinthDay.Entrance);
        if (portal is null || LabyrinthDay.EntryFor(day, tier) is not { } entry) return "the first room is unavailable";
        player.ReplaceAreaTransition(id, portal with { DestinationHash16 = entry.Destination });
        player.LabyrinthEntry = entry;
        return null;
    }

    // C→S 0x212: the plaza's choice opens a door and shows the selected day's first room for this player. The byte is the
    // tier (low nibble) and the LabyrinthBonusItems option (high nibble, 1-based; 0 for an Offering to the Goddess).
    public static async Task ChooseLabyrinth(Player player, byte choice)
    {
        if (player.Layout.Id != LabyrinthDay.Plaza) return;
        int tier = choice & 0x0f, bonus = choice >> 4;
        string? bonusId = bonus != 0 ? LabyrinthBonusItem(bonus)?.Id : null;
        string keyName = bonus != 0 ? LabyrinthBonusItem(bonus)?.Name ?? "a Labyrinth offering" : "an Offering to the Goddess";
        string? failure;
        (byte Row, uint ItemId, InventoryItem? Left)? spentOffering = null;
        (AccountStash Stash, AccountStash.Payment Payment)? spentStashOffering = null;
        try
        {
            failure = LabyrinthAdmissionFailure(player, tier, bonus);
            if (failure is null)
            {
                if (tier == 4)
                {
                    // Validate day layout before consuming the Offering so a missing day never eats the player's key.
                    var (_, portal) = player.Layout.AreaTransitions.FirstOrDefault(t => t.Transition.SourceType == LabyrinthDay.Entrance);
                    if (portal is null || LabyrinthDay.EntryFor(LabyrinthDay.Seed, tier) is null)
                        failure = "the first room is unavailable";
                    else if (player.LabyrinthEntry is not null || player.Closed || player.LeavingArea)
                        failure = "the plaza entrance cannot be changed";
                    else
                    {
                        spentOffering = ConsumeLabyrinthOffering(player, bonusId);
                        if (spentOffering is null)
                            spentStashOffering = ConsumeLabyrinthOfferingFromStash(player, bonusId);
                        if (spentOffering is null && spentStashOffering is null)
                            failure = $"requires {keyName}";
                        else
                        {
                            var (id, p) = player.Layout.AreaTransitions.FirstOrDefault(t => t.Transition.SourceType == LabyrinthDay.Entrance);
                            // A bonus option's run is played at its LabyrinthBonusItems AreaLevel (83) and keeps the option
                            // for the font and Izaro's Treasure (QuestObjects).
                            var entry = LabyrinthDay.EntryFor(LabyrinthDay.Seed, tier)! with
                            {
                                Option = bonusId is not null ? bonus : 0,
                                Level = bonusId is not null ? LabyrinthBonusItem(bonus)?.Level ?? 0 : 0,
                            };
                            player.ReplaceAreaTransition(id, p with { DestinationHash16 = entry.Destination });
                            player.LabyrinthEntry = entry;
                        }
                    }
                }
                else
                {
                    failure = OpenLabyrinthEntrance(player, tier, LabyrinthDay.Seed);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException)
        { failure = ex.Message; }
        if (failure is not null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0212 Labyrinth {tier} (option 0x{choice:x2}) refused: {failure}");
            await Send(player, InstanceChat.ChatLine($"Cannot open the Labyrinth: {failure}."),
                $"0x0017 Labyrinth {tier} refused: {failure}");
            return;
        }
        if (spentOffering is var (row, itemId, left))
        {
            var items = ItemsOf(player);
            uint invId = PlayerInventories.InventoryId(row);
            await Send(player, InstanceItems.InventoryChange(invId, items.NextRevision(row), [itemId], left is not null ? [left] : []),
                $"0x00bf inventory {invId}: {keyName} consumed for Eternal Labyrinth");
        }
        else if (spentStashOffering is var (stash, paid))
        {
            await SendStashPayment(player, stash, paid);
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0212 Labyrinth {tier} (option 0x{choice:x2}) chosen");
        await UpdateQuestObjectStates(player, [LabyrinthDay.PlazaDoorOpen]);
        await UpdateShownTransitions(player, "the Labyrinth's door opens");
    }

    // The quest tables that run for this player: those of the modules its league lists (Quests.For; empty without
    // QuestObjects). The area's layout is the same for every league, so what the tables add or change there is decided
    // here, per player (TransitionShown).
    public static Quests.RuleSet QuestsOf(Player player) => Quests.For(ModulesFor(player));

    /// <summary>Quest flags granted when <paramref name="varietyId"/> dies in <paramref name="player"/>'s area,
    /// excluding conflicting bandit kill flags when the player already allied with that bandit.</summary>
    public static IReadOnlyList<string> QuestFlagsOnKill(Player player, string varietyId) =>
        BanditChoices.FilterKillFlags(player, QuestsOf(player).OnMonsterKilled(player.Layout.Id, varietyId));

    /// <summary>Quest item drops granted when <paramref name="varietyId"/> dies in <paramref name="player"/>'s area,
    /// excluding an allied bandit's own amulet during a mixed-vote fight.</summary>
    public static IReadOnlyList<string> QuestDropsOnKill(Player player, string varietyId) =>
        BanditChoices.FilterKillDrops(player, varietyId, QuestsOf(player).DropsOnKill(player.Layout.Id, varietyId));

    // The flag a dialogue row sets when chosen: its QuestFlag4, unless the player's tables say only an event sets it.
    public static string? TalkStartFlag(Player player, NpcCatalog.Talk talk) => QuestsOf(player).TalkStartFlag(talk);

    // Shown: its tile type exists for the character (Quests.ExistsRule: the Control Blocks' exit to Oriath Square before
    // Avarius, the one to The Ruined Square after), and its quest flag is set or a script opened it on this instance.
    // An exit a quest added to the shared layout (a gated disabled entrance, a quest portal, a swapped exit's version:
    // AreaTransitionObject.QuestSource) stands only where that source's tables run; one a quest replaced
    // (QuestReplaced: the exit without a model a portal stands in for, a swapped exit's unchanged version) only where
    // they do not, so a league without them has the layout as generated.
    public static bool TransitionShown(Player player, uint id, AreaTransitionObject transition)
    {
        if (LeagueFor(player).Modules.Contains("QuestObjects")
            && player.Layout.Id == "1_5_1" && transition.Model?.EndsWith(TowerTransitionModel, StringComparison.OrdinalIgnoreCase) == true
            && !Game.SlavePensTowerExitReady(player)) return false;
        if (player.Layout.Id == LabyrinthDay.Plaza && transition.SourceType == LabyrinthDay.Entrance)
            return player.LabyrinthEntry?.Destination == transition.DestinationHash16;
        // A Mirage copies its map's layout but holds no way into another area: no Labyrinth trial, Vaal side area or other
        // door (poewiki Mirage, "Not duplicated"); a gate within the area (the boss arena's) stays.
        if (transition.TeleportTo is null && transition.DestinationHash16 != player.Layout.Hash && IsRecreatedArea(player)) return false;
        if (transition.SourceType is LabyrinthTrials.MapTrialGate or LabyrinthTrials.MapTrialReturnGate)
        {
            if (!ModulesFor(player).Contains("QuestObjects")) return false;
            if (IsMapTrialReturn(player, transition))
                return MapTrialOrigin(player) is not null
                    && (transition.SourceType != LabyrinthTrials.MapTrialReturnGate || player.Instance.HasState(MapTrialComplete));
        }
        // A gate into an ExtraTerrainFeatures sub-area stands only where a module of the league fills it.
        if (transition.Feature is { } feature && !GameEvents.FillsFeature(player, feature)) return false;
        if (Sirus.GateShown(player, transition) is bool sirusShown) return sirusShown;
        if (UniqueMapFloors.GateShown(player, id) is bool floorShown) return floorShown;
        if (TwilightTemple.GateShown(player, transition) is bool twilightShown) return twilightShown;
        if (DepravedTrinity.GateShown(player, id, transition) is bool shown) return shown;
        if (KitavaActFive.GateShown(player, transition) is bool kitavaShown) return kitavaShown;
        if (KitavaActTen.GateShown(player, transition) is bool finalKitavaShown) return finalKitavaShown;
        if (MalachaiEncounter.GateShown(player, transition) is bool coreShown) return coreShown;
        if (ShaperNexus.GateShown(player, transition) is bool nexusShown) return nexusShown;
        if (OlmecsSanctum.GateShown(player, transition) is bool olmecsShown) return olmecsShown;
        if (DaressoKaomEncounters.GateShown(player, transition) is bool daressoShown) return daressoShown;
        if (DreadFight.GateShown(player, transition) is false) return false;
        // The Reverie Device's six consumable portals replace the old permanent quest exit.
        if (QuestsOf(player).Includes("QuestObjects") && player.Layout.Id == MapDevice.CampaignDeviceArea
            && transition.DestinationHash16 == AreaTransitionCatalog.HashOf(MapDevice.CampaignMapArea)) return false;
        var quests = QuestsOf(player);
        if (transition.QuestSource is { } source && quests.Includes(source) == transition.QuestReplaced) return false;
        if (!quests.Exists(player.Layout.Id, transition.SourceType, f => ClientHasQuestFlag(player, f))) return false;
        // The Harvest's MalachaiDeathPortal appears ~18 s after Malachai P2 dies (MalachaiEncounter schedules the
        // instance state) even though a4q1-QuestComplete was set on the kill.
        if (transition.SourceType == MalachaiEncounter.MalachaiDeathPortalType && player.Layout.Id == MalachaiEncounter.Area
            && player.Instance?.HasState(MalachaiEncounter.DeathPortalReadyFlag) != true) return false;
        if (FindCampaignTransitionSpec(CampaignTransitionType(transition), player.Layout.Id) is { ScriptedOnEntry: true }) return true;
        return player.Connection.ScriptShownTransitions.Contains(id) || TransitionFlag(player, transition) is not { } flag || ClientHasQuestFlag(player, flag);
    }

    /// <summary>Whether the client shows this exit disabled: it keeps its model but has no label and no map icon and
    /// cannot be clicked (AreaTransition flags bit 4). The server still refuses a disabled exit in Travel.</summary>
    public static bool TransitionDisabled(Player player, AreaTransitionObject transition) =>
        BrineKing.ArenaGateLocked(player, transition);

    /// <summary>Sends the player's client the current <see cref="TransitionDisabled"/> state of each exit it has and
    /// <paramref name="match"/> selects (a live AreaTransition update; a later create carries it in its
    /// flags).</summary>
    public static Task UpdateDisabledTransitions(
        Player player, Func<AreaTransitionObject, bool> match, string why) =>
        TryUpdateDisabledTransitions(player, match, why);

    /// <summary>Sends the player's client the current <see cref="TransitionDisabled"/> state of each created exit
    /// <paramref name="match"/> selects; returns true only when at least one matching exit was created and every send
    /// was admitted.</summary>
    internal static async Task<bool> TryUpdateDisabledTransitions(
        Player player, Func<AreaTransitionObject, bool> match, string why)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return false;
        bool any = false;
        bool allSent = true;
        foreach (var (id, transition) in player.Layout.AreaTransitions.Select(t => (t.Id, t.Transition))
            .Where(t => match(t.Transition)).ToList())
        {
            bool created;
            lock (player.Connection.ShownTransitions) created = player.Connection.ShownTransitions.Contains(id);
            int index = QuestObjectTypes.Find(transition.Type)?.Components.ToList().IndexOf("AreaTransition") ?? -1;
            if (!created || index < 0) continue;
            any = true;
            bool disabled = TransitionDisabled(player, transition);
            bool sent = false;
            await Private(player, async () =>
                sent = await SendWorldRecord(player, id,
                    () => InstanceEntities.AreaTransitionDisabled(id, (byte)index, disabled),
                    $"0x02bc area transition 0x{id:x} {(disabled ? "disabled" : "enabled")} ({why})"));
            allSent &= sent;
        }
        return any && allSent;
    }

    // The area transitions whose shown state changed (a quest flag, an NPC script): created on the client or removed.
    public static async Task UpdateShownTransitions(Player player, string why)
    {
        if (!player.Connection.PlayerSent) return;
        // Whether each should stand now (outside the lock: it reads the flags), then, under one lock, the ones whose state
        // the client has differently, recorded as sent: of two updates at once only one creates or removes an exit.
        var want = player.Layout.AreaTransitions.Select(t => (t.Id, t.Transition, Shown: TransitionShown(player, t.Id, t.Transition))).ToList();
        List<(uint Id, AreaTransitionObject Transition, bool Shown)> changed;
        lock (player.Connection.ShownTransitions)
        {
            changed = [.. want.Where(t => t.Shown != player.Connection.ShownTransitions.Contains(t.Id))];
            foreach (var (id, _, shown) in changed) { if (shown) player.Connection.ShownTransitions.Add(id); else player.Connection.ShownTransitions.Remove(id); }
        }
        void RollbackShown(uint transitionId, bool attemptedShown)
        {
            lock (player.Connection.ShownTransitions)
            {
                if (attemptedShown) player.Connection.ShownTransitions.Remove(transitionId);
                else player.Connection.ShownTransitions.Add(transitionId);
            }
        }
        int processed = 0;
        try
        {
            for (; processed < changed.Count; processed++)
            {
                var (id, transition, shown) = changed[processed];
                if (QuestKillCommitOutput is { } output)
                {
                    output.Add(new([], "current quest transition", TargetId: id,
                        Kind: PlayerMinions.OutputKind.QuestTransition, Transition: transition));
                    continue;
                }
                // Whether an exit stands is decided here, per player (TransitionShown), so its create and removal are that
                // player's alone (Private): a shared record would be replayed to every later entrant as a second 0x02bb.
                bool delivered = false;
                try
                {
                    if (shown)
                    {
                        await Private(player, async () =>
                        {
                            delivered = await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(transition.Type), global::VaalSideAreas.TransitionBlob(player, transition)),
                                $"0x02bb create area transition 0x{id:x} {transition} ({why})", wake: AreaTransitionCreateAwake(transition), awaitBirth: false);
                        });
                    }
                    else
                    {
                        await Private(player, async () =>
                        {
                            // A sticky MinimapIcon (__col3 == 0) is detached and pinned when its object is only removed: hide it first.
                            if (QuestObjectTypes.Find(transition.Type)?.Components.ToList().IndexOf("MinimapIcon") is int mi and >= 0)
                                await SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)mi), null);
                            delivered = await Game.TrySendWorldRemoval(player, id, $"0x02bd remove area transition 0x{id:x} ({why})");
                        });
                    }
                }
                finally
                {
                    if (!delivered) RollbackShown(id, shown);
                }
            }
        }
        finally
        {
            for (int i = processed + 1; i < changed.Count; i++)
                RollbackShown(changed[i].Id, changed[i].Shown);
        }
    }

    // An instance flag of an area's Quests.EnteredRule with an Until belongs to one character in that instance, keyed
    // like DelveRoutes' DestinationFlag. It marks the instance where the character first set the Until while in the
    // rule's area (CommitQuestFlags), not their entry: the Reef's BrineKingFirstKill stands only where the character's
    // first kill fell, so an instance entered earlier and left gives no Sin, and neither does a peer's kill to a repeat
    // killer.
    public static string OwnInstanceFlag(Player player, string flag) => $"{flag}.{CharacterName(player)}";

    // A quest flag as the client has it: the character's own, or one the World panel's access flags carry (an activated
    // waypoint's area, 16-waypoints.md §4: the Submerged Passage's waypoint brings a1q4-PlacedGlyphs). The client opens
    // its ways by these, so the server's checks follow them.
    public static bool ClientHasQuestFlag(Player player, string flag)
    {
        if (Quests.IsInstanceFlag(flag))
            return flag == LabyrinthDay.PlazaDoorOpen ? player.LabyrinthEntry is not null
                : player.Instance.HasState(flag)
                    || QuestsOf(player).IsMark(flag) && player.Instance.HasState(OwnInstanceFlag(player, flag));
        if (player.Character.HasQuestFlag(flag)) return true;
        if (GameEvents.HasAreaQuestFlag(player, flag)) return true;
        if (Quests.Rows([flag]) is not [int row]) return false;
        bool inHideout = HideoutCatalog.ByArea(player.Layout.Hash) is not null || player.Layout.Hash == StashCatalog.DelveHub;
        if (player.Character.HasUnearnedQuestFlag(flag) && Quests.EndgameOnly.Contains(flag)
            && (inHideout || MapDevices.IsMapArea(player.Layout.Hash))) return true;
        // Combat reads individual flags for every Pantheon/stat calculation. Keep the World panel's access and visit
        // semantics without rebuilding, sorting and allocating its complete flag list for each membership test.
        lock (player.Character.Waypoints)
        {
            var world = WorldQuestFlagLookups.GetOrCreateValue(player);
            if (!world.Waypoints.SetEquals(player.Character.Waypoints) || !world.Visited.SetEquals(player.Character.Visited))
            {
                world.Waypoints = [.. player.Character.Waypoints];
                world.Visited = [.. player.Character.Visited];
                world.Rows.Clear();
                foreach (var area in WaypointCatalog.Areas.Entries)
                    if (player.Character.Waypoints.Contains(area.Id)) world.Rows.UnionWith(area.AccessFlags ?? []);
                foreach (string area in player.Character.Visited) world.Rows.UnionWith(WaypointCatalog.Visits.For(area));
                foreach (string area in player.Character.Waypoints) world.Rows.UnionWith(WaypointCatalog.Visits.For(area));
            }
            return world.Rows.Contains(row);
        }
    }

    // Only the World panel's derived flags are cached. Own/session/instance flags above remain live; adding or
    // removing a visit or waypoint rebuilds these rows, including replacements that leave the set's count unchanged.
    sealed class WorldQuestFlagLookup
    {
        public HashSet<string> Waypoints = [], Visited = [];
        public readonly HashSet<int> Rows = [];
    }
    static readonly Store<Player, WorldQuestFlagLookup> WorldQuestFlagLookups = new();

    // The first ground click in WashedUp sends this action instead of Move, and any other request to move gets it from the
    // server (0x141e9b860). It plays getup in place; treating a target as a walk would move only the server's position estimate.
    public static async Task WakeUpOnBeach(Player player,
        (int X, int Y)? target, ushort sequence, ushort flags, double requestedAt)
    {
        int action;
        (int X, int Y) here;
        double getupSeconds = 0;
        string ao = PlayerAnimatedObject(player);
        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || !LyingOnBeach(player)
                || PlayerActionBlocked(player, requestedAt, now)) return;
            requestedAt = Math.Max(requestedAt, player.ProjectileRuntime?.Runtime.Now / 120000d ?? requestedAt);
            player.TutorialGettingUp = true;
            action = BumpPlayerAction(player);
            // The client plays its class's getup clip in place (0x141c6fd70, speed 1) and takes nothing else until it
            // ends (0x141c6fe10): hold provisionally here and anchor to the send frame's countdown in atGate so a Move
            // sent during getup never arrives before the client finishes getting up (which would discard its path).
            if (Animations.ClipLengthMs(ao, "getup") is int getup)
            {
                getupSeconds = getup / 1000.0;
                player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, AreaTime(player) + getupSeconds + player.LockstepActionTail);
            }
            here = player.Walk.Position(requestedAt);
            player.Walk.Order(here.X, here.Y, requestedAt);
            player.ChannelSkill = 0;
        }
        var (x, y) = target ?? here;
        await SendWorldRecord(player, player.Id, [],
            $"0x01ab player gets up on the beach at ({here.X}, {here.Y})",
            still: () =>
            {
                if (PlayerActionCurrent(player, action)) return true;
                // Dropped: the client is still down, so its next request tries again.
                player.TutorialGettingUp = false;
                return false;
            },
            atGate: () =>
            {
                if (getupSeconds > 0 && player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame
                    && LockstepCountdownFrames((float)getupSeconds) is { } frames)
                    player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, frame.Start + (frames + 1) * (frame.End - frame.Start));
                return InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, x, y, TutorialObjects.WashedUpSkillId, sequence, flags);
            });
        await CharacterVoiceLines.OnWakeUpOnBeach(player);
    }

    public static bool LyingOnBeach(Player player) => player.PeerTemplate is { WashedUp: true } && !player.TutorialGettingUp;

    // C→S 0x020a: a tutorial step or Help Panel article completed or dismissed (u8 Tutorial.dat row).
    // Row 17 (AllTutorials, from "Skip All Tutorials" or Options → "Disable Tutorials") sets every Tutorial.dat
    // QuestFlagComplete flag (rows 0..18, Help Panel ArticleRead* rows 23..76, and TutorialPanelHideArticlePopups row 77);
    // every other row sets its own QuestFlagComplete.
    public static async Task CompleteTutorial(Player player, byte row)
    {
        if (Quests.TutorialFlag(row) is not { } flag)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x020a tutorial row {row}: no completion flag, ignored");
            return;
        }
        IReadOnlyList<string> flags = flag == Quests.CompletedAllTutorials ? Quests.AllTutorialFlags : [flag];
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x020a tutorial row {row} -> {(flags.Count == 1 ? flag : $"{flag} ({flags.Count} flags)")}");
        await SetQuestFlags(player, flags);
    }

    // Ids of the invisible SunkenPassageBlockers on the server's walk estimate (blockers only: the client spawns them).
    public const uint PassageBlockerFirstId = 0xff000000;
    // a1q4's objects have ids of their own, between the quest room objects (QuestRoomObjectFirstId) and the waypoint, so
    // they never meet the ids other code takes from NextObjectId: the nests (+ their index), the wall, the waterfall and
    // the opened nests (+ 0x20 + their index).
    public const uint GlyphObjectFirstId = 0x2e80, GlyphWallObjectId = GlyphObjectFirstId + 0x10, GlyphWaterObjectId = GlyphObjectFirstId + 0x11,
        OpenedNestFirstId = GlyphObjectFirstId + 0x20;

    // Which glyph (0–2) an item is, or null.
    public static int? GlyphIndex(Item item) => GlyphQuest.GlyphOf(Items.ByHash(item.TypeHash)?.Id);

    public static void SetPassageBlockers(Player player, bool on)
    {
        if (player.Glyphs is not { } layout) return;
        for (int i = 0; i < layout.Blockers.Count; i++)
            if (on) player.SetBlocker(PassageBlockerFirstId + (uint)i, layout.Blockers[i].X, layout.Blockers[i].Y, GlyphQuest.BlockerSize);
            else player.RemoveBlocker(PassageBlockerFirstId + (uint)i);
    }

    // PlacedGlyphs as the client has it changed: the wall and the waterfall play their transition (0x2bc to
    // Transitionable), and the invisible blockers leave the server's walk estimate (the client drops its own when it gets
    // the flag). Cleared (dev): the other way.
    public static async Task ChangeSubmergedPassage(Player player, bool open)
    {
        if (HardcoreProgressBlocked(player) || player.Glyphs is null) return;
        SetPassageBlockers(player, !open);
        byte state = open ? GlyphQuest.Transitioned : GlyphQuest.Untransitioned;
        foreach (var (id, what) in new[] { (player.GlyphWallId, "Glyph Wall"), (player.GlyphWaterId, "waterfall") })
            if (id != 0)
                await Private(player, () => SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, GlyphQuest.TransitionableIndex, state),
                    $"0x02bc {what} 0x{id:x} Transitionable → {state}"));
    }
}
