using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

// Solo and multi-player Bandit choices (S→C 0xbe / C→S 0xbd, 3.29.3c VoteDisplay 0x14026e170).
// Allegiance belongs to each character, while a vote session and fight challenge belong to the instance.
// The bandit table (the record, the three lords, All and AmuletId) is in BanditChoices.Table.cs.
public static partial class BanditChoices
{
    const string EramirReward = "a2q7-QuestRewardTaken";
    const string Delivered = "a2b-DeliveredAmulets";
    const string Fight = "QuestObjects.BanditFight";
    const int ChoiceRange = 16;
    const string AfterFight = "AfterBanditFight";
    // BanditLeaderDexInt.act has a second, relaxed dual-sword idle. The guards' stance2 changes Run only.
    internal const byte KraitynRelaxed = 1;
    /// <summary>Radius around a held bandit leader's camp anchor within which camp bandits stay non-hostile
    /// until the player chooses to fight (covers <c>broken_bridge.arm</c>, <c>intbanditfight.arm</c>, and
    /// <c>bandit_boss_dune_1a.arm</c>).</summary>
    public const int CampHoldRadius = 115;

    sealed class VoteParticipant(string characterName, Player? player, byte state, bool eligible)
    {
        public string CharacterName { get; } = characterName;
        public Player? Player { get; set; } = player;
        public byte State { get; set; } = state;
        public bool Eligible { get; set; } = eligible;
    }

    sealed class PartyVote(Bandit bandit, uint leaderId, bool isSolo)
    {
        public Bandit Bandit { get; } = bandit;
        public uint LeaderId { get; } = leaderId;
        public bool IsSolo { get; set; } = isSolo;
        public volatile bool Resolved;
        public List<VoteParticipant> Participants { get; } = [];
        public List<Player> Observers { get; } = [];
    }

    sealed record VoteBroadcast(Bandit Bandit, bool IsSolo, VoteParticipant[] Participants, Player[] Recipients);

    // VoteGate guards ActiveVotes and every PartyVote's fields; never nest it with QuestGate.
    static readonly object VoteGate = new();
    static readonly RuleTable<InstanceState, PartyVote> ActiveVotes = new();

    /// <summary>Registers a provider returning human party members for a player (including members outside the bandit
    /// area, who appear as <see cref="InstanceNpcs.VoteStateWaitingToEnterArea"/> until they enter). Dispose the
    /// returned handle when the registering module unloads.</summary>
    public static IDisposable RegisterPartyMembers(Func<Player, IReadOnlyList<Player>> provider) => Game.RegisterPartyMembers(provider);

    public static Bandit? In(Player player) => player.Layout.Id switch
    {
        "1_2_4" => Kraityn,
        "1_2_9" => Alira,
        "1_2_12" => Oak,
        _ => null,
    };

    static bool Finished(Func<string, bool> has) => has(Delivered) || has(EramirReward) || All.Any(b => has(b.Reward));

    public static bool HasCompleted(Player player) => Finished(player.Character.HasQuestFlag);

    /// <summary>The character's bandit choice for /passives, read from the reward flag (which a Book of Reform moves).</summary>
    public static string DescribeFavour(Player player) =>
        All.FirstOrDefault(b => player.Character.HasQuestFlag(b.Reward)) is { } helped ? $"Deal with the Bandits: helped {helped.Name}."
        : player.Character.HasQuestFlag(EramirReward) ? "Deal with the Bandits: killed all three bandit lords (Eramir's reward)."
        : HasCompleted(player) ? "Deal with the Bandits: no reward taken yet."
        : "Deal with the Bandits: not completed.";

    // Built in the static constructor, not in field initialisers: the bandit table (BanditChoices.Table.cs) is another file
    // of this partial class, and a field initialiser that reads it can run before it is assigned.
    static readonly Dictionary<string, (string Flag, string Name)> BookOfReformTargets = new(StringComparer.Ordinal);
    static readonly string[] AllRewardFlags;

    static BanditChoices()
    {
        BookOfReformTargets["Metadata/Items/QuestItems/SkillBooks/BanditRespecKraityn"] = (Kraityn.Reward, Kraityn.Name);
        BookOfReformTargets["Metadata/Items/QuestItems/SkillBooks/BanditRespecAlira"] = (Alira.Reward, Alira.Name);
        BookOfReformTargets["Metadata/Items/QuestItems/SkillBooks/BanditRespecOak"] = (Oak.Reward, Oak.Name);
        BookOfReformTargets["Metadata/Items/QuestItems/SkillBooks/BanditRespecEramir"] = (EramirReward, "Eramir");
        AllRewardFlags = [Kraityn.Reward, Alira.Reward, Oak.Reward, EramirReward];
    }

    public static bool IsBookOfReform(string itemId) => BookOfReformTargets.ContainsKey(itemId);

    // Right-click consumption of a Book of Reform (C→S 0x58): validates quest completion, differing choice, and at least
    // one unallocated passive point when leaving Eramir (QSR 8 grants +1 passive point dynamically via a2q7-QuestRewardTaken),
    // then atomically consumes the book, swaps the bandit reward quest flag, refreshes stats/passives, and persists the save.
    public static async Task<bool> UseBookOfReform(Player player, PlayerInventories items, byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        if (!BookOfReformTargets.TryGetValue(type.Id, out var target)) return false;
        await player.Character.QuestGate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || player.PlayerLife == 0 || HardcoreProgressBlocked(player)) return false;
            string character = CharacterName(player);
            var (taken, cleared, error) = Saves.Atomically<(PlayerInventories.Consumption? Taken, string[] Cleared, string? Error)>(() =>
            {
                var saved = (CharacterSaves.Load(character)?.QuestFlags ?? []).ToHashSet();
                if (!Finished(saved.Contains))
                    return (null, [], "You have not completed Deal with the Bandits.");
                if (saved.Contains(target.Flag))
                    return (null, [], $"You already have {target.Name}'s favour.");
                if (saved.Contains(EramirReward) && target.Flag != EramirReward)
                {
                    int budget = GameServer.Core.World.Progression.PassivePoints(player.Pools.Level)
                        + player.Character.ExtraPassivePoints
                        + QuestStaticRewards.Default.PassivePoints(saved)
                        + PassivesFor(player).PointsGranted(player.Character.Passives)
                        + AscendancyOrdinaryPoints(player);
                    int allocated = player.Character.Passives.Count + player.Character.ClusterPassives.Count;
                    if (budget - allocated < 1)
                        return (null, [], "You have insufficient unallocated Passive Skill Points to remove Eramir's favour.");
                }
                var consumption = items.ConsumeOne(row, item.Id);
                if (consumption is null)
                    return (null, [], null);
                string[] toClear = [.. AllRewardFlags.Where(f => f != target.Flag && saved.Contains(f))];
                if (toClear.Length > 0) CharacterSaves.ChangeQuestFlags(character, toClear, false);
                CharacterSaves.ChangeQuestFlags(character, [target.Flag], true);
                return (consumption, toClear, null);
            });
            if (taken is null)
            {
                if (error is not null)
                    await Send(player, InstanceChat.ChatLine(error), $"0x0017 Book of Reform refused: {error}");
                return false;
            }
            uint inventoryId = PlayerInventories.InventoryId(row);
            await Send(player, InstanceItems.InventoryChange(inventoryId, items.NextRevision(row), [item.Id], taken.Left is { } left ? [left] : []),
                $"0x00bf inventory {inventoryId}: {type.Name} used ({target.Name})");
            await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventoryId, item.Id), $"0x0263 {type.Name} used");
            await SendSkillBookUseEffect(player);
            // Flags are already persisted atomically above; apply in-memory state and publish once (0x02bc, stats, passives).
            lock (player.Character.QuestFlagsLock)
            {
                foreach (string flag in cleared) player.Character.QuestFlags.Remove(flag);
                player.Character.QuestFlags.Add(target.Flag);
                player.Character.UnearnedQuestFlags.Remove(target.Flag);
            }
            player.RefreshBlockers();
            List<string> changed = [.. cleared, target.Flag];
            if (ChangesQuestStats(changed))
            {
                player.Pools = PoolsFor(player, player.Pools.Level);
                player.ApplyMovementSpeed();
            }
            var commit = new QuestFlagCommit(changed, PlayerQuestFlags(player), changed, []);
            await PublishQuestFlags(player, commit, on: true);
            await Send(player, InstanceChat.ChatLine($"You have changed your bandit favour to {target.Name}."),
                $"0x0017 Book of Reform applied: {target.Name}");
            return true;
        }
        finally { player.Character.QuestGate.Release(); }
    }

    static bool Available(Player player, Bandit bandit) =>
        QuestsOf(player).OnMonsterKilled(bandit.Area, bandit.Variety).Contains(bandit.Killed);

    static bool CanHoldFor(Player player, Bandit bandit)
    {
        if (!Available(player, bandit)) return false;
        if (player.Character.HasQuestFlag(bandit.Killed)) return true;
        // A Book of Reform changes the reward without changing who survived the quest.
        return player.Character.HasQuestFlag(bandit.Ally)
            || player.Character.HasQuestFlag(bandit.Reward) || !Finished(player.Character.HasQuestFlag);
    }

    internal static bool FightStarted(InstanceState instance) => instance.HasState(Fight);

    static bool CanVote(Player player, Bandit bandit) =>
        player.HasClient && !player.Closed && !HardcoreProgressBlocked(player)
        && Available(player, bandit) && !player.Character.HasQuestFlag(bandit.Killed) && !Finished(player.Character.HasQuestFlag);

    static bool HasActiveVote(InstanceState? instance) =>
        instance is not null && ActiveVotes.TryGetValue(instance, out var session) && !session.Resolved;

    internal static bool IsProtectedLeader(Player player, SpawnedMonster monster) =>
        monster.EntranceGrace && In(player) is { } bandit && monster.Variety?.Id == bandit.Variety;

    public static bool Held(Player player, Bandit bandit)
    {
        if (Npcs.Find(bandit.Variety) is null) return false;
        var instance = player.Instance;
        if (instance?.HasState(Fight) == true) return false;
        if (HasActiveVote(instance)) return true;
        if (CanHoldFor(player, bandit)) return true;
        if (instance is null) return false;
        foreach (var other in instance.Presence.PlayersExcept(player.Id))
            if (other is { HasClient: true, Closed: false, LeavingArea: false }
                && ReferenceEquals(other.Instance, instance) && CanHoldFor(other, bandit))
                return true;
        return false;
    }

    // This session flag is needed by NPCTalk's hand-in rows. Project it only in the allied
    // leader's area so it does not suppress either rival's first conversation.
    public static void AddDialogueFlags(Player player, HashSet<string> flags)
    {
        if (In(player) is { } bandit && flags.Contains(bandit.Ally)) flags.Add(AfterFight);
    }

    static SpawnedMonster? Leader(Player player, Bandit bandit, uint id)
    {
        var leader = player.Area.Monsters.GetValueOrDefault(id);
        return leader is { Hostile: true, Dead: false, Life: > 0, Aggro: false } && leader.Variety?.Id == bandit.Variety
            && Npcs.Find(bandit.Variety) is not null && player.Instance?.HasState(Fight) != true
            && CanHoldFor(player, bandit) ? leader : null;
    }

    static SpawnedMonster? NearbyLeader(Player player, Bandit bandit, uint id)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.PlayerLife == 0 || HardcoreProgressBlocked(player))
            return null;
        double now = ProjectileWorldTime(player);
        var leader = Leader(player, bandit, id);
        return leader is not null && Dist(player.Walk.Position(now), leader.Walk.Position(now)) <= ChoiceRange + leader.Walk.Size
            ? leader : null;
    }

    public static SpawnedNpc? Speaker(Player player, uint id)
    {
        if (In(player) is not { } bandit || Npcs.Find(bandit.Variety) is not { } npc) return null;
        if (player.Instance is not { } instance || !instance.World.MonsterOrigins.TryGetValue(id, out var origin) || !origin.Object.HasDialogue) return null;
        if (Leader(player, bandit, id) is not { } leader) return null;
        var (x, y) = leader.Walk.Position(ProjectileWorldTime(player));
        if (!player.Npcs.TryGetValue(id, out var speaker)) player.Npcs[id] = speaker = new(npc, x, y);
        return speaker;
    }

    static bool CallsVote(NpcCatalog.Talk talk) => talk.Script.Contains("BanditCallVote", StringComparison.Ordinal);

    // Kraityn (NPCTalk 255), Alira (NPCTalk 295), and Oak (NPCTalk 219) each have a voiced rematch row requiring
    // their Killed flag and calling BanditCallVote. A returning killer has no new allegiance to choose.
    static bool Rematch(Bandit bandit, NpcCatalog.Talk talk) =>
        talk.RequiredFlags.Contains(bandit.Killed) && CallsVote(talk);

    static bool CanChoose(Player player, Bandit bandit, NpcCatalog.Talk talk) =>
        Rematch(bandit, talk) ? player.Character.HasQuestFlag(bandit.Killed)
            : !player.Character.HasQuestFlag(bandit.Killed) && !Finished(player.Character.HasQuestFlag);

    // Intercept these rows before the generic NPCTalk engine applies their flags. The amulets and reward
    // must be handled by one inventory transaction, and the vote's temporary flags must not enter the save.
    public static Task<bool> ChooseDialogue(Player player, uint id, SpawnedNpc npc, NpcCatalog.Talk talk) =>
        ChooseDialogue(NpcDialogue.Capture(player, id), npc, talk);

    internal static async Task<bool> ChooseDialogue(NpcDialogue dialogue, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        if (In(player) is not { } bandit || npc.Npc.Id != bandit.Variety || !(CallsVote(talk) || talk.Index == bandit.HandInIndex))
            return false;
        bool allowed = NearbyLeader(player, bandit, id) is not null && CanChoose(player, bandit, talk);
        if (!allowed || !talk.Available(Quests.Names(PlayerQuestFlags(player)))) return true;
        if (talk.Index == bandit.HandInIndex)
        {
            if (HasActiveVote(player.Instance)) return true;
            await HandIn(dialogue, bandit, talk);
            return true;
        }

        if (talk.TextAudio.Count == 0)
            return await OpenVote(dialogue, npc, talk);

        await dialogue.SendPage(talk.Index, talk.Row,
            $"0x0084 {bandit.Name}'s rivals (NPCTalk {talk.Row})", (null, null, talk));
        return true;
    }

    public static Task<bool> OpenVote(Player player, uint id, SpawnedNpc npc, NpcCatalog.Talk talk) =>
        OpenVote(NpcDialogue.Capture(player, id), npc, talk);

    internal static async Task<bool> OpenVote(NpcDialogue dialogue, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        var player = dialogue.Player;
        if (In(player) is not { } bandit || npc.Npc.Id != bandit.Variety || !CallsVote(talk)) return false;
        if (player.Instance is not { } instance) return true;
        if (instance.World.Area.Owned) return await OpenVoteOnFrame(instance, dialogue, bandit, talk);
        if (!instance.World.Frames.Running) return true;
        return await instance.World.Frames.Run(() => OpenVoteOnFrame(instance, dialogue, bandit, talk));
    }

    static async Task<bool> OpenVoteOnFrame(InstanceState instance, NpcDialogue dialogue,
        Bandit bandit, NpcCatalog.Talk talk)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        // A stopped driver drains queued work off-frame. Never close a dialogue from a later visit.
        bool Present() => instance.World.Area.Owned && ReferenceEquals(player.Instance, instance)
            && !player.Closed && !player.LeavingArea;
        bool Eligible() => CanChoose(player, bandit, talk) && talk.Available(Quests.Names(PlayerQuestFlags(player)));
        if (!Present() || !Eligible() || dialogue.TryClose() is not { } closed) return true;
        await closed.SendClose($"0x0084 close {bandit.Name}'s dialogue");
        if (!Present() || !closed.Current()
            || NearbyLeader(player, bandit, id) is not { } leader || !Eligible()) return true;

        var humans = InstanceHumans(instance, include: player);
        var eligibleHumans = humans.Select(h => (Player: h, Eligible: CanVote(h, bandit))).ToList();
        var inAreaNames = new HashSet<string>(humans.Select(CharacterName), StringComparer.OrdinalIgnoreCase);
        var waitingOutside = WaitingPartyMembers(player, instance, inAreaNames, bandit);
        bool callerEligible = eligibleHumans.FirstOrDefault(e => ReferenceEquals(e.Player, player)).Eligible;

        VoteBroadcast? broadcast = null;
        bool startFight = false;
        lock (player.Npcs)
        lock (VoteGate)
        {
            if (!closed.Current() || instance.HasState(Fight)) return true;
            if (ActiveVotes.TryGetValue(instance, out var existing) && !existing.Resolved)
            {
                EnsureObserverLocked(existing, player);
                if (FindParticipantLocked(existing, player) is { } existingParticipant)
                {
                    existingParticipant.Player = player;
                    if (existingParticipant.State == InstanceNpcs.VoteStateWaitingToEnterArea && callerEligible)
                        existingParticipant.State = InstanceNpcs.VoteStateWaitingForVote;
                }
                else if (callerEligible)
                {
                    existing.Participants.Add(new(CharacterName(player), player, InstanceNpcs.VoteStateWaitingForVote, eligible: true));
                    if (existing.Participants.Count > 1) existing.IsSolo = false;
                }
                broadcast = SnapshotBroadcastLocked(existing, instance, include: player);
            }
            else
            {
                bool solo = humans.Count <= 1 && waitingOutside.Count == 0;
                var session = new PartyVote(bandit, id, solo);
                foreach (var (human, eligible) in eligibleHumans)
                {
                    EnsureObserverLocked(session, human);
                    if (eligible)
                        session.Participants.Add(new(CharacterName(human), human, InstanceNpcs.VoteStateWaitingForVote, eligible: true));
                }
                foreach (var member in waitingOutside)
                    session.Participants.Add(new(CharacterName(member), member, InstanceNpcs.VoteStateWaitingToEnterArea, eligible: true));
                if (session.Participants.Count > 0)
                {
                    ActiveVotes.AddOrUpdate(instance, session);
                    broadcast = SnapshotBroadcastLocked(session, instance, include: player);
                }
                else if (Rematch(bandit, talk))
                {
                    // Continue starts combat only if nobody in the party still needs the original vote.
                    startFight = instance.SetState(Fight);
                }
            }
        }

        if (startFight)
        {
            var recipients = humans.ToArray();
            var fight = StartFight(instance, bandit, id, leader, recipients);
            await PublishFight(instance, bandit, id, recipients, fight, closeVote: false);
        }
        else if (broadcast is not null)
            await BroadcastVote(broadcast);
        return true;
    }

    public static async Task VoteAnswer(Player player, bool help)
    {
        if (!player.HasClient || In(player) is not { } bandit || player.Instance is not { } instance)
            return;

        VoteBroadcast? broadcast = null;
        (Bandit Bandit, uint LeaderId, bool IsSolo, VoteParticipant[] Participants, Player[] Recipients)? resolve = null;

        lock (VoteGate)
        {
            if (!ActiveVotes.TryGetValue(instance, out var session) || session.Resolved) return;
            var participant = FindParticipantLocked(session, player);
            if (participant is null || !participant.Eligible || participant.State != InstanceNpcs.VoteStateWaitingForVote)
                return;
            participant.Player = player;
            participant.State = help ? InstanceNpcs.VoteStateHelpBandit : InstanceNpcs.VoteStateKillBandit;
            PruneWaitingOutsideLocked(session, instance);

            if (AllEligibleVotedLocked(session))
            {
                session.Resolved = true;
                ActiveVotes.Remove(instance);
                resolve = (session.Bandit, session.LeaderId, session.IsSolo, [.. session.Participants],
                    CollectRecipientsLocked(session, instance, include: player));
            }
            else
            {
                broadcast = SnapshotBroadcastLocked(session, instance, include: player);
            }
        }

        if (broadcast is not null)
        {
            await BroadcastVote(broadcast);
            return;
        }
        if (resolve is { } r)
            await ResolveVote(instance, player, r.Bandit, r.LeaderId, r.IsSolo, r.Participants, r.Recipients);
    }

    /// <summary>Updates an active instance Bandit vote when a player finishes entering the bandit area.</summary>
    public static async Task OnAreaGenerated(Player player)
    {
        if (!player.HasClient || player.Closed || player.LeavingArea || player.Instance is not { } instance
            || In(player) is not { } bandit || !HasActiveVote(instance))
            return;

        bool eligible = CanVote(player, bandit);

        VoteBroadcast? broadcast = null;
        (Bandit Bandit, uint LeaderId, bool IsSolo, VoteParticipant[] Participants, Player[] Recipients)? resolve = null;
        Player[]? cancelRecipients = null;

        lock (VoteGate)
        {
            if (!ActiveVotes.TryGetValue(instance, out var session) || session.Resolved) return;
            EnsureObserverLocked(session, player);
            string name = CharacterName(player);
            var existing = FindParticipantLocked(session, name);
            if (existing is not null)
            {
                existing.Player = player;
                if (existing.State == InstanceNpcs.VoteStateWaitingToEnterArea)
                {
                    if (eligible)
                    {
                        existing.State = InstanceNpcs.VoteStateWaitingForVote;
                        existing.Eligible = true;
                    }
                    else
                    {
                        session.Participants.Remove(existing);
                    }
                }
            }
            else if (eligible)
            {
                session.Participants.Add(new(name, player, InstanceNpcs.VoteStateWaitingForVote, eligible: true));
            }

            if (CollectRecipientsLocked(session, instance, include: player).Length > 1 || session.Participants.Count > 1)
                session.IsSolo = false;

            PruneWaitingOutsideLocked(session, instance);

            if (!session.Participants.Any(p => p.Eligible))
            {
                session.Resolved = true;
                ActiveVotes.Remove(instance);
                cancelRecipients = CollectRecipientsLocked(session, instance, include: player);
            }
            else if (AllEligibleVotedLocked(session))
            {
                session.Resolved = true;
                ActiveVotes.Remove(instance);
                resolve = (session.Bandit, session.LeaderId, session.IsSolo, [.. session.Participants],
                    CollectRecipientsLocked(session, instance, include: player));
            }
            else
            {
                broadcast = SnapshotBroadcastLocked(session, instance, include: player);
            }
        }

        if (cancelRecipients is not null) await CloseVoteForAll(cancelRecipients, bandit);
        else if (resolve is { } r) await ResolveVote(instance, null, r.Bandit, r.LeaderId, r.IsSolo, r.Participants, r.Recipients);
        else if (broadcast is not null) await BroadcastVote(broadcast);
    }

    /// <summary>Updates or resolves an active Bandit vote when a participant leaves the area or disconnects.</summary>
    public static async Task OnPlayerLeaving(Player player, string why = "left the area")
    {
        if (!player.HasClient) return;
        string name = CharacterName(player);

        if (player.Instance is { } instance && HasActiveVote(instance))
            await RemoveFromSession(instance, player, name, leavingInstance: true);

        // A true disconnect from another area releases any WaitingToEnterArea slot in an open bandit vote.
        // An area transition closes the old socket with "disconnected" too, so never drop WaitingToEnterArea slots
        // while the player is transferring between areas.
        bool midTransfer = player.LeavingArea || player.PendingTransfer is not null
            || player.TransferAccepted || player.TransferredTo is not null;
        if (string.Equals(why, "disconnected", StringComparison.OrdinalIgnoreCase) && !midTransfer)
        {
            InstanceState[] otherInstances;
            lock (VoteGate)
                otherInstances = [.. ActiveVotes
                    .Where(e => !e.Value.Resolved && !ReferenceEquals(e.Key, player.Instance))
                    .Select(e => e.Key)];
            foreach (var otherInstance in otherInstances)
                await RemoveFromSession(otherInstance, player, name, leavingInstance: false);
        }
    }

    /// <summary>Prunes stale <see cref="InstanceNpcs.VoteStateWaitingToEnterArea"/> slots across active votes when a
    /// human leaves or is kicked from a party, broadcasting or resolving immediately so votes never deadlock.</summary>
    public static async Task OnPartyChanged(Player member)
    {
        if (!member.HasClient) return;
        InstanceState[] instances;
        lock (VoteGate)
            instances = [.. ActiveVotes.Where(e => !e.Value.Resolved).Select(e => e.Key)];
        foreach (var instance in instances)
            await PruneSessionAfterPartyChange(instance);
    }

    static async Task PruneSessionAfterPartyChange(InstanceState instance)
    {
        VoteBroadcast? broadcast = null;
        (Bandit Bandit, uint LeaderId, bool IsSolo, VoteParticipant[] Participants, Player[] Recipients)? resolve = null;
        Player[]? cancelRecipients = null;
        Bandit? bandit = null;

        lock (VoteGate)
        {
            if (!ActiveVotes.TryGetValue(instance, out var session) || session.Resolved) return;
            bandit = session.Bandit;
            int before = session.Participants.Count;
            PruneWaitingOutsideLocked(session, instance);
            if (session.Participants.Count == before) return;

            var remainingRecipients = CollectRecipientsLocked(session, instance);
            if (remainingRecipients.Length == 0 || !session.Participants.Any(p => p.Eligible))
            {
                session.Resolved = true;
                ActiveVotes.Remove(instance);
                cancelRecipients = remainingRecipients;
            }
            else if (AllEligibleVotedLocked(session))
            {
                session.Resolved = true;
                ActiveVotes.Remove(instance);
                resolve = (session.Bandit, session.LeaderId, session.IsSolo, [.. session.Participants], remainingRecipients);
            }
            else
            {
                broadcast = SnapshotBroadcastLocked(session, instance);
            }
        }

        if (cancelRecipients is not null && bandit is not null) await CloseVoteForAll(cancelRecipients, bandit);
        else if (resolve is { } r) await ResolveVote(instance, null, r.Bandit, r.LeaderId, r.IsSolo, r.Participants, r.Recipients);
        else if (broadcast is not null) await BroadcastVote(broadcast);
    }

    /// <summary>Filters kill-granted quest flags so a player who allied with a bandit (e.g., in a mixed party vote)
    /// does not also receive that bandit's conflicting <c>Killed</c> flag if another party member kills the bandit.</summary>
    public static IReadOnlyList<string> FilterKillFlags(Player player, IReadOnlyList<string> flags)
    {
        if (flags.Count == 0 || In(player) is not { } bandit || !player.Character.HasQuestFlag(bandit.Ally))
            return flags;
        bool hasConflict = false;
        for (int i = 0; i < flags.Count; i++)
            if (flags[i] == bandit.Killed) { hasConflict = true; break; }
        if (!hasConflict) return flags;
        return [.. flags.Where(f => f != bandit.Killed)];
    }

    /// <summary>Filters kill-granted quest drops so a player who allied with a bandit does not receive that allied
    /// bandit's own amulet when another party member kills the bandit in a mixed-vote fight.</summary>
    public static IReadOnlyList<string> FilterKillDrops(Player player, string varietyId, IReadOnlyList<string> drops)
    {
        if (drops.Count == 0 || In(player) is not { } bandit || varietyId != bandit.Variety
            || !player.Character.HasQuestFlag(bandit.Ally))
            return drops;
        string amulet = AmuletId(bandit);
        bool hasConflict = false;
        for (int i = 0; i < drops.Count; i++)
            if (drops[i] == amulet) { hasConflict = true; break; }
        if (!hasConflict) return drops;
        return [.. drops.Where(d => d != amulet)];
    }

    static async Task RemoveFromSession(InstanceState instance, Player leaving, string name, bool leavingInstance)
    {
        VoteBroadcast? broadcast = null;
        (Bandit Bandit, uint LeaderId, bool IsSolo, VoteParticipant[] Participants, Player[] Recipients)? resolve = null;
        Player[]? cancelRecipients = null;
        Bandit? bandit = null;
        bool closeLeaving = false;

        lock (VoteGate)
        {
            if (!ActiveVotes.TryGetValue(instance, out var session) || session.Resolved) return;
            bandit = session.Bandit;
            bool changed = false;
            if (leavingInstance)
            {
                changed |= session.Observers.RemoveAll(o => ReferenceEquals(o, leaving)
                    || string.Equals(CharacterName(o), name, StringComparison.OrdinalIgnoreCase)) > 0;
                changed |= session.Participants.RemoveAll(p => ReferenceEquals(p.Player, leaving)
                    || string.Equals(p.CharacterName, name, StringComparison.OrdinalIgnoreCase)) > 0;
                closeLeaving = !leaving.Closed;
            }
            else
            {
                changed |= session.Participants.RemoveAll(p => p.State == InstanceNpcs.VoteStateWaitingToEnterArea
                    && (ReferenceEquals(p.Player, leaving) || string.Equals(p.CharacterName, name, StringComparison.OrdinalIgnoreCase))) > 0;
            }

            if (!changed) return;

            PruneWaitingOutsideLocked(session, instance, exclude: leaving);
            var remainingRecipients = CollectRecipientsLocked(session, instance, exclude: leaving);

            if (remainingRecipients.Length == 0 || !session.Participants.Any(p => p.Eligible))
            {
                session.Resolved = true;
                ActiveVotes.Remove(instance);
                cancelRecipients = remainingRecipients;
            }
            else if (AllEligibleVotedLocked(session))
            {
                session.Resolved = true;
                ActiveVotes.Remove(instance);
                resolve = (session.Bandit, session.LeaderId, session.IsSolo, [.. session.Participants], remainingRecipients);
            }
            else
            {
                broadcast = SnapshotBroadcastLocked(session, instance, exclude: leaving);
            }
        }

        if (closeLeaving && bandit is not null)
            await SendTo(leaving, InstanceNpcs.CloseVote(), $"0x00be close {bandit.Name}'s choice (left area)");
        if (cancelRecipients is not null && bandit is not null) await CloseVoteForAll(cancelRecipients, bandit);
        else if (resolve is { } r) await ResolveVote(instance, null, r.Bandit, r.LeaderId, r.IsSolo, r.Participants, r.Recipients);
        else if (broadcast is not null) await BroadcastVote(broadcast);
    }

    static Task ResolveVote(InstanceState instance, Player? trigger, Bandit bandit, uint leaderId, bool isSolo,
        VoteParticipant[] participants, Player[] recipients)
    {
        // A party change or disconnect in another area can finish this vote. Hand off before taking quest gates.
        Task Resolve() => ResolveVoteOnFrame(instance, trigger, bandit, leaderId, isSolo, participants, recipients);
        if (instance.World.Area.Owned) return Resolve();
        return instance.World.Frames.Running ? instance.World.Frames.Run(Resolve) : Task.CompletedTask;
    }

    static async Task ResolveVoteOnFrame(InstanceState instance, Player? trigger, Bandit bandit, uint leaderId,
        bool isSolo, VoteParticipant[] participants, Player[] recipients)
    {
        if (!instance.World.Area.Owned) return;

        List<(Player Voter, byte State)> candidates = [];
        foreach (var p in participants)
        {
            if (!p.Eligible || p.State is not (InstanceNpcs.VoteStateHelpBandit or InstanceNpcs.VoteStateKillBandit))
                continue;
            if (p.Player is not { Closed: false, LeavingArea: false } voter || !ReferenceEquals(voter.Instance, instance))
                continue;
            candidates.Add((voter, p.State));
        }

        // Acquire every voter's QuestGate in deterministic CharacterName order across commit and publish to avoid
        // deadlocks and prevent concurrent quest updates from interleaving between commit and publish.
        List<SemaphoreSlim> gates = [];
        foreach (var (voter, _) in candidates.OrderBy(c => CharacterName(c.Voter), StringComparer.Ordinal).ThenBy(c => c.Voter.Id))
            if (!gates.Any(g => ReferenceEquals(g, voter.Character.QuestGate)))
                gates.Add(voter.Character.QuestGate);

        FightUpdate? fight = null;
        int acquired = 0;
        bool published = false;
        try
        {
            foreach (var gate in gates)
            {
                await gate.WaitAsync();
                acquired++;
                if (!instance.World.Area.Owned) return;
            }

            List<(Player Voter, QuestFlagCommit? Clear, QuestFlagCommit? Set)> commits = [];
            var leader = instance.World.Area.Monsters.GetValueOrDefault(leaderId);
            bool validLeader = isSolo && trigger is not null
                ? NearbyLeader(trigger, bandit, leaderId) is not null && !Finished(trigger.Character.HasQuestFlag)
                : leader is { Hostile: true, Dead: false, Life: > 0, Aggro: false } && leader.Variety?.Id == bandit.Variety
                    && Npcs.Find(bandit.Variety) is not null && !instance.HasState(Fight);

            if (validLeader)
            {
                List<(Player Voter, byte State)> resolved = [];
                foreach (var (voter, state) in candidates)
                {
                    if (voter.Closed || voter.LeavingArea || !ReferenceEquals(voter.Instance, instance))
                        continue;
                    if (HardcoreProgressBlocked(voter) || Finished(voter.Character.HasQuestFlag) || voter.Character.HasQuestFlag(bandit.Killed))
                        continue;
                    resolved.Add((voter, state));
                }

                if (resolved.Count > 0)
                {
                    bool anyKill = resolved.Any(r => r.State == InstanceNpcs.VoteStateKillBandit);
                    string[] previous = [.. All.Where(b => b != bandit).SelectMany(b => new[] { b.Ally, b.Started })];
                    string[] chosen = [bandit.Ally, bandit.Started];

                    Saves.Atomically(() =>
                    {
                        foreach (var (voter, state) in resolved)
                        {
                            if (state == InstanceNpcs.VoteStateHelpBandit)
                            {
                                var clear = CommitQuestFlags(voter, previous, on: false);
                                var set = CommitQuestFlags(voter, chosen);
                                commits.Add((voter, clear, set));
                            }
                            else
                            {
                                var clear = CommitQuestFlags(voter, chosen, on: false);
                                commits.Add((voter, clear, null));
                            }
                        }
                    });

                    if (anyKill && instance.SetState(Fight))
                        fight = StartFight(instance, bandit, leaderId, leader!, recipients);
                }
            }

            foreach (var (voter, clear, set) in commits)
            {
                if (voter.Closed || voter.LeavingArea || (clear is null && set is null)) continue;
                if (!voter.Connection.Connected) continue;
                if (clear is not null) await PublishQuestFlags(voter, clear, on: false);
                if (set is not null) await PublishQuestFlags(voter, set);
            }
            published = true;
        }
        finally
        {
            for (int i = acquired - 1; i >= 0; i--)
                gates[i].Release();

            // Notify observers after releasing all quest gates, even if publishing a voter's flags failed.
            if (instance.World.Area.Owned)
            {
                try
                {
                    if (fight is not null)
                        await PublishFight(instance, bandit, leaderId, recipients, fight, closeVote: true);
                    else
                        await CloseVoteForAll(recipients, bandit);
                }
                catch (Exception ex) when (!published)
                {
                    // Preserve the original vote failure if its cleanup also fails.
                    Console.WriteLine($"[gateway] {bandit.Name} vote cleanup failed: {ServerLog.Describe(ex)}");
                }
            }
        }
    }

    sealed record FightUpdate(bool DrawWeapons, int DialogueComponent, List<Player> CloseDialogue);

    // Both vote paths own the target area here. Release the whole camp before the first await after SetState.
    static FightUpdate StartFight(InstanceState instance, Bandit bandit, uint leaderId, SpawnedMonster leader,
        Player[] recipients)
    {
        bool drawWeapons = bandit == Kraityn && leader.ActorStance == KraitynRelaxed;
        if (drawWeapons) leader.ActorStance = 0;
        leader.EntranceGrace = false;
        // Release any camp bandits held around the leader so the hideout engages together.
        var campCenter = leader.SpawnAnchor;
        foreach (var campMob in instance.World.Area.Monsters.Values)
            if (!ReferenceEquals(campMob, leader) && campMob.Hostile && !campMob.Dead && campMob.Life > 0
                && campMob.EntranceGrace && IsBanditCampGuard(bandit, campMob, campCenter))
                campMob.EntranceGrace = false;

        int dialogueComponent = -1;
        if (instance.World.MonsterOrigins.TryGetValue(leaderId, out var origin))
        {
            dialogueComponent = origin.Object.Components.ToList().IndexOf("NPC");
            var fighting = origin.Object with
            {
                HasDialogue = false,
                ActorStance = drawWeapons ? (byte)0 : origin.Object.ActorStance,
            };
            instance.World.MonsterOrigins[leaderId] = origin with { Object = fighting };
        }

        List<Player> closeDialogue = [];
        foreach (var recipient in recipients)
        {
            if (!ReferenceEquals(recipient.Instance, instance)) continue;
            lock (recipient.Npcs)
            {
                recipient.Npcs.Remove(leaderId);
                if (recipient.TalkingTo != leaderId) continue;
                ClearNpcDialogueState(recipient);
            }
            closeDialogue.Add(recipient);
        }
        return new(drawWeapons, dialogueComponent, closeDialogue);
    }

    static async Task PublishFight(InstanceState instance, Bandit bandit, uint leaderId, Player[] recipients,
        FightUpdate fight, bool closeVote)
    {
        foreach (var recipient in fight.CloseDialogue)
            if (!recipient.LeavingArea && recipient.TalkingTo == 0 && ReferenceEquals(recipient.Instance, instance))
                await SendTo(recipient, InstanceNpcs.Talk(0), $"0x0084 close {bandit.Name}'s dialogue");
        if (closeVote) await CloseVoteForAll(recipients, bandit);

        // One area record reaches every observer in the frame. Outside it, send a fresh record per connection.
        bool Present(Player r) => !r.Closed && !r.LeavingArea && ReferenceEquals(r.Instance, instance)
            && !r.Connection.WorldOutput.Closed;
        bool AreaSender(Player r) => Present(r) && r.Area.Owned && r.Connection.WorldOutput.Started;
        async Task<bool> TryAreaPublish(Player sender, byte[] bytes, string log)
        {
            if (!AreaSender(sender)) return false;
            try
            {
                bool sent = await SendWorldRecord(sender, leaderId, () => bytes, log);
                return sent && !sender.Closed && !sender.LeavingArea && !sender.Connection.WorldOutput.Closed;
            }
            catch (Exception ex) when (ConnectionEnded(ex)) { return false; }
        }
        async Task PublishPerConnection(byte[] bytes, string log)
        {
            foreach (var recipient in recipients)
            {
                if (!Present(recipient)) continue;
                if (!recipient.Connection.Connected)
                {
                    await SendTo(recipient, bytes, log);
                    continue;
                }
                try { await SendWorldRecord(recipient, leaderId, bytes, log); }
                catch (Exception ex) when (ConnectionEnded(ex)) { }
            }
        }
        async Task Publish(byte[] bytes, string log)
        {
            foreach (var candidate in recipients)
            {
                if (!AreaSender(candidate)) continue;
                if (await TryAreaPublish(candidate, bytes, log)) return;
            }
            await PublishPerConnection(bytes, log);
        }

        if (fight.DrawWeapons)
            await Publish(InstanceProtocol.SetStance(leaderId, 0, InstanceProtocol.WorldOrderKey(leaderId), 0xa001),
                "0x01b5 Kraityn leaves his relaxed stance");
        if (fight.DialogueComponent >= 0)
            await Publish(InstanceNpcs.DialogueAvailability(leaderId, (byte)fight.DialogueComponent, false),
                $"0x02bc {bandit.Name} stops talking and fights");
    }

    static async Task BroadcastVote(VoteBroadcast broadcast)
    {
        if (broadcast.IsSolo && broadcast.Recipients.Length == 1)
        {
            await SendTo(broadcast.Recipients[0], InstanceNpcs.OpenVote(broadcast.Bandit.VoteType),
                $"0x00be {broadcast.Bandit.Name} choice");
            return;
        }

        InstanceNpcs.VoteEntry[] voters = [.. broadcast.Participants
            .Where(p => p.Eligible)
            .Select(p => new InstanceNpcs.VoteEntry(p.CharacterName, p.State))];

        foreach (var recipient in broadcast.Recipients)
        {
            if (recipient.Closed || recipient.LeavingArea) continue;
            string name = CharacterName(recipient);
            var own = broadcast.Participants.FirstOrDefault(p => ReferenceEquals(p.Player, recipient)
                || string.Equals(p.CharacterName, name, StringComparison.OrdinalIgnoreCase));
            bool localVoter = own is { Eligible: true };
            bool answered = own is { Eligible: true, State: InstanceNpcs.VoteStateKillBandit or InstanceNpcs.VoteStateHelpBandit };
            // Fresh packet per recipient: wire encryption mutates the array in place.
            await SendTo(recipient, InstanceNpcs.OpenVote(broadcast.Bandit.VoteType, answered, localVoter, voters),
                $"0x00be {broadcast.Bandit.Name} party vote ({voters.Length} voter(s))");
        }
    }

    static async Task CloseVoteForAll(Player[] recipients, Bandit bandit)
    {
        foreach (var recipient in recipients)
        {
            if (recipient.Closed) continue;
            await SendTo(recipient, InstanceNpcs.CloseVote(), $"0x00be close {bandit.Name}'s choice");
        }
    }

    static VoteBroadcast SnapshotBroadcastLocked(PartyVote session, InstanceState instance,
        Player? include = null, Player? exclude = null) =>
        new(session.Bandit, session.IsSolo,
            [.. session.Participants.Select(p => new VoteParticipant(p.CharacterName, p.Player, p.State, p.Eligible))],
            CollectRecipientsLocked(session, instance, include, exclude));

    static bool AllEligibleVotedLocked(PartyVote session) =>
        !session.Participants.Any(p => p.Eligible
            && p.State is InstanceNpcs.VoteStateWaitingForVote or InstanceNpcs.VoteStateWaitingToEnterArea);

    static VoteParticipant? FindParticipantLocked(PartyVote session, Player player)
    {
        string name = CharacterName(player);
        return session.Participants.FirstOrDefault(p => ReferenceEquals(p.Player, player))
            ?? FindParticipantLocked(session, name);
    }

    static VoteParticipant? FindParticipantLocked(PartyVote session, string characterName) =>
        session.Participants.FirstOrDefault(p => string.Equals(p.CharacterName, characterName, StringComparison.OrdinalIgnoreCase));

    static void EnsureObserverLocked(PartyVote session, Player player)
    {
        if (!player.HasClient || player.Closed || player.LeavingArea) return;
        string name = CharacterName(player);
        session.Observers.RemoveAll(o => o.Closed || o.LeavingArea
            || string.Equals(CharacterName(o), name, StringComparison.OrdinalIgnoreCase));
        session.Observers.Add(player);
    }

    static void PruneWaitingOutsideLocked(PartyVote session, InstanceState instance, Player? exclude = null)
    {
        if (!session.Participants.Any(p => p.State == InstanceNpcs.VoteStateWaitingToEnterArea)) return;
        var anchor = CollectRecipientsLocked(session, instance, exclude: exclude).FirstOrDefault();
        if (anchor is not null && HumanPartyMembers(anchor) is { } members)
        {
            var liveParty = new HashSet<string>(
                members.Where(m => m.HasClient && !m.Closed && !ReferenceEquals(m, exclude)).Select(CharacterName),
                StringComparer.OrdinalIgnoreCase);
            ulong instanceNumber = anchor.InstanceNumber;
            session.Participants.RemoveAll(p => p.State == InstanceNpcs.VoteStateWaitingToEnterArea
                && !liveParty.Contains(p.CharacterName)
                && !(instanceNumber != 0 && p.Player?.TransferredTo?.Instance == instanceNumber));
            return;
        }
        session.Participants.RemoveAll(p => p.State == InstanceNpcs.VoteStateWaitingToEnterArea
            && (p.Player is null || p.Player.Closed || ReferenceEquals(p.Player, exclude)));
    }

    static List<Player> InstanceHumans(InstanceState instance, Player? include = null, Player? exclude = null)
    {
        List<Player> result = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        void TryAdd(Player? candidate)
        {
            if (candidate is not { HasClient: true, Closed: false, LeavingArea: false }
                || ReferenceEquals(candidate, exclude) || !ReferenceEquals(candidate.Instance, instance))
                return;
            if (names.Add(CharacterName(candidate))) result.Add(candidate);
        }

        TryAdd(include);
        foreach (var peer in instance.Presence.PlayersExcept(include?.Id ?? 0)
            .OrderBy(CharacterName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Id))
            TryAdd(peer);
        return result;
    }

    static Player[] CollectRecipientsLocked(PartyVote session, InstanceState instance,
        Player? include = null, Player? exclude = null)
    {
        var list = InstanceHumans(instance, include, exclude);
        var names = new HashSet<string>(list.Select(CharacterName), StringComparer.OrdinalIgnoreCase);
        void TryAdd(Player? candidate)
        {
            if (candidate is not { HasClient: true, Closed: false, LeavingArea: false }
                || ReferenceEquals(candidate, exclude) || !ReferenceEquals(candidate.Instance, instance))
                return;
            if (names.Add(CharacterName(candidate))) list.Add(candidate);
        }
        foreach (var participant in session.Participants) TryAdd(participant.Player);
        foreach (var observer in session.Observers) TryAdd(observer);
        return [.. list];
    }

    static List<Player> WaitingPartyMembers(Player player, InstanceState instance, HashSet<string> inAreaNames, Bandit bandit)
    {
        if (HumanPartyMembers(player) is not { } members) return [];
        List<Player> waiting = [];
        foreach (var member in members
            .Where(m => m.HasClient && !m.Closed && !ReferenceEquals(m.Instance, instance))
            .OrderBy(CharacterName, StringComparer.OrdinalIgnoreCase))
        {
            if (!CanVote(member, bandit)) continue;
            if (inAreaNames.Add(CharacterName(member))) waiting.Add(member);
        }
        return waiting;
    }

    static bool ConnectionEnded(Exception ex) =>
        ex is IOException or ObjectDisposedException or SocketException or OperationCanceledException;

    static async Task SendTo(Player player, byte[] bytes, string? log)
    {
        if (player.Closed) return;
        try
        {
            if (player.Connection.Outbox is { } outbox) { await outbox(bytes, log); return; }
            if (player.Connection.Connected) await Send(player, bytes, log);
        }
        catch (Exception ex) when (ConnectionEnded(ex) || ex is InvalidOperationException) { }
    }

    static async Task HandIn(NpcDialogue dialogue, Bandit bandit, NpcCatalog.Talk talk)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        await player.Character.QuestGate.WaitAsync();
        try
        {
            QuestFlagCommit? set = null, clear = null;
            Claim? claimed;
            string reply;
            if (!dialogue.Current() || NearbyLeader(player, bandit, id) is null) return;
            (claimed, reply) = ClaimReward(player, bandit);
            if (claimed is not null)
            {
                set = CommitQuestFlags(player, claimed.Flags);
                clear = CommitQuestFlags(player, claimed.Consumed.Cleared, on: false);
            }
            if (claimed is null)
            {
                if (player.Commands is { } chat) await chat.Reply(reply);
                return;
            }
            var items = ItemsOf(player);
            foreach (var row in claimed.Consumed.Removed.GroupBy(r => r.Row))
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                    [.. row.Select(r => r.Item.Id)], []), "0x00bf bandit quest turn-in");
            if (clear is not null) await PublishQuestFlags(player, clear, on: false);
            if (set is not null) await PublishQuestFlags(player, set);
            await dialogue.SendPage(talk.Index, talk.Row,
                $"0x0084 {bandit.Name} accepts the amulets", (null, null, null));
        }
        finally { player.Character.QuestGate.Release(); }
    }

    internal sealed record Claim(QuestItems.Consumed Consumed, string[] Flags);

    // The amulets and the permanent reward are committed together. The Apex is the leader's own
    // "Get the Apex" row (NPCTalk, reward offer 17), as with Eramir, so a full inventory never blocks the hand-in.
    internal static (Claim? Result, string Reply) ClaimReward(Player player, Bandit bandit)
    {
        var character = CharacterName(player);
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        string[] rivals = [.. All.Where(b => b != bandit).Select(AmuletId)];
        return Saves.Atomically<(Claim?, string)>(() =>
        {
            var flags = (CharacterSaves.Load(character)?.QuestFlags ?? []).ToHashSet();
            if (Finished(flags.Contains)) return (null, "You have already completed the bandit quest.");
            if (!flags.Contains(bandit.Ally) || flags.Contains(bandit.Killed))
                return (null, $"Offer to help {bandit.Name} before handing in the amulets.");
            var carried = QuestItems.Carried(items)
                .Select(it => (it.Row, it.Item, Type: catalog.ByHash(it.Item.Item.TypeHash)))
                .Where(it => it.Type?.Quest?.Remove == Delivered)
                .DistinctBy(it => it.Type!.Quest).ToList();
            if (!rivals.All(id => carried.Any(it => it.Type!.Id == id)))
                return (null, "You need to be carrying both rivals' amulets.");
            string[] rewardFlags = [bandit.Reward, Delivered];
            var consumed = QuestItems.Consume(character, items, item => QuestFlagsOf(player, item), rewardFlags);
            if (consumed is null) return (null, "Take the amulets out of the trade window first.");
            return (new(consumed, rewardFlags), $"{bandit.Name} accepted both amulets.");
        });
    }
}
