using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // Creates one NPC (0x2bb, its NPCs.dat Id is an .ot type) and puts it in the wake zone; kept for clicks and /npcs.
    public static async Task<uint> SpawnNpc(Player player, NpcCatalog.Npc npc,
        int x, int y, float rotation)
    {
        uint id = player.TakeObjectId();
        var obj = new NpcObject(x, y, npc.Components!, rotation, npc.StateMachine, npc.TransitionState, npc.Model, npc.Height);
        uint type = InstanceEntities.ObjectTypeHash(npc.Id);
        string log = $"0x02bb create npc 0x{id:x} {npc} type=0x{type:x8} at ({x}, {y}) rotation {rotation:0.##}, components {string.Join(", ", npc.Components!)}";
        // Collision first, and taken back if the create throws: a failure leaves no collision and no player.Npcs entry,
        // and the caller's id stays 0.
        string? editorKey = HideoutCatalog.ByArea(player.Layout.Hash) is not null ? "npc:" + npc.Id : null;
        await RegisterPlayerCollision(player, id, npc.Id, x, y, rotation, editorKey, npc.Model);
        var area = player.Area;
        bool created = false;
        try
        {
            // An NPC is the player's quest view: their quest state chose it, so it is theirs alone to see (AreaDelta's
            // private entities).
            if (InAreaFrame(player))
            {
                player.Area.Delta.Add(id, InstanceEntities.CreateObject(id, type, obj.Blob(), headerU32: uint.MaxValue),
                    log, AreaDelta.Kind.Create, only: player);
                player.Area.Delta.Add(id, InstanceProtocol.EnterWakeZone(id), null, only: player);
            }
            else
            {
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    created = await SendWorldCreate(player, id,
                        () => InstanceEntities.CreateObject(id, type, obj.Blob()), log);
                    await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
                        $"0x01a9 npc 0x{id:x} enters wake zone");
                }
                finally { Program.ViewOf.Value = previousView; }
            }
        }
        catch
        {
            player.RemoveBlocker(id);
            if (editorKey is not null) player.HideoutEditor.Unregister(id);
            if (created && !player.Closed && !player.LeavingArea && !player.Connection.WorldOutput.Closed
                && ReferenceEquals(player.Area, area))
            {
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = player;
                try
                {
                    await TrySendWorldRemoval(player, id, $"0x02bd remove orphaned npc 0x{id:x}",
                        still: () => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area));
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException
                    or OperationCanceledException or InvalidOperationException) { }
                finally { Program.ViewOf.Value = previousView; }
            }
            throw;
        }
        lock (player.Npcs) player.Npcs[id] = new SpawnedNpc(npc, x, y);
        return id;
    }

    // The town's NPCs (NpcCatalog.In) at their cells.
    public static async Task SpawnTownNpcs(Player player)
    {
        var notes = new List<string>();
        var furniture = HideoutFurniture(player);
        var placements = furniture?.Npcs ?? NpcCatalog.In(player.Layout.Hash, player.Seed, notes, player.Layout.Level?.Rooms);
        if (furniture is null)
        {
            var extra = GameEvents.CollectExtraTownNpcs(player);
            if (extra.Count > 0) placements = [.. placements, .. extra];
        }
        foreach (var note in notes) Console.WriteLine($"[gateway] {player.Connection.Remote} npcs: {note}");
        if (placements.Count == 0 || Environment.GetEnvironmentVariable("Game_NPCS") == "0") return;
        if (Npcs.Error is { } error) { Console.WriteLine($"[gateway] {player.Connection.Remote} npcs: {error}"); return; }
        if (StashCatalog.FromArrival(player.Layout.Hash))
            placements = [.. placements.Select(p => p with { X = player.Layout.SpawnX + p.X, Y = player.Layout.SpawnY + p.Y })];
        var quests = QuestsOf(player);
        const string helenaHideoutId = "Metadata/NPC/Missions/Hideout/Helena";
        bool isGuildHideout = furniture is not null && IsGuildHideoutInstance(player);
        bool inOwnHideout = furniture is not null && !isGuildHideout && OwnHideout(player);
        bool sameOwnerLeague = inOwnHideout;
        HashSet<string>? invitedSet = null;
        HashSet<int>? ownerLqfs = null;
        HashSet<int>? ownerQfRows = null;
        if (furniture is not null && !isGuildHideout)
        {
            var owner = HideoutOwnerIdentity(player);
            bool virtualEmptyOwner = owner is null && string.IsNullOrEmpty(player.InstanceOwner);
            if (Saves.IsOpen
                && owner is { Account: var ownerAccount, League: { Length: > 0 } ownerLeague,
                    CharacterName: var ownerChar })
            {
                sameOwnerLeague = string.Equals(
                        ownerAccount, player.Character.Account, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        ownerLeague, player.Character.League, StringComparison.OrdinalIgnoreCase);
                var ownerStash = sameOwnerLeague
                    ? PersonalStashOf(player)
                    : AccountStash.For(
                        AccountStash.Key(ownerAccount, ownerLeague), ItemsForLeague(ownerLeague));
                invitedSet = ownerStash.InvitedHideoutNpcs();
                if (!sameOwnerLeague)
                {
                    ownerLqfs = ownerStash.LeagueQuestFlags.ToHashSet();
                    if (CharacterSaves.Load(ownerChar)?.QuestFlags is { } savedQfs)
                        ownerQfRows = [.. Quests.Rows(savedQfs)];
                }
            }
            else if (virtualEmptyOwner)
            {
                // Virtual/local non-guild hideout with no owning character: fall back to the visitor's
                // unlocked hideout NPCs and quest/league flags while failing closed for unresolved
                // non-empty foreign owners (deleted/renamed/missing saves).
                invitedSet = Saves.IsOpen ? PersonalStashOf(player).InvitedHideoutNpcs() : null;
            }
            if (sameOwnerLeague || virtualEmptyOwner)
            {
                lock (player.Character.LeagueQuestFlags)
                    ownerLqfs = new HashSet<int>(player.Character.LeagueQuestFlags);
                ownerQfRows = [.. Quests.Rows(player.Character.QuestFlagsSnapshot())];
            }
        }
        foreach (var p in placements)
        {
            // A town NPC a quest stages (DiallaTown / DiallaTownWithered, Lilly shipside / sitting …) comes with the quest NPCs (World/Quest/QuestNpcs.cs).
            if (quests.ManagesNpc(player.Layout.Id, p.Id) || p.ShownBy is not null || p.GoneWith is not null) continue;
            bool invited = false;
            if (invitedSet is not null)
            {
                if (HideoutUnlockCatalog.HideoutNpcByHideoutId(p.Id) is { } unlock)
                {
                    for (int i = 0; i < unlock.HideoutNpcIds.Count; i++)
                        if (invitedSet.Contains(unlock.HideoutNpcIds[i])) { invited = true; break; }
                }
                else
                {
                    invited = invitedSet.Contains(p.Id);
                }
            }
            // Note: 3.29 client FUN_14091aec0 checks raw9 AND ((lqf in 1..1910 && hasLqf(lqf-1)) || hasQf(qf)); server-side
            // hideout spawning still honours explicit invitations and Helena's HaveHideout fallback below.
            if (furniture is not null && isGuildHideout)
            {
                // Guild hideouts do not inherit a visitor's personal league unlocks: only Helena stands by default.
                if (p.Id != helenaHideoutId) continue;
            }
            else if (furniture is not null)
            {
                if (p.RequiresInvite && !invited) continue;
                if (p.RequiredLeagueFlag is int reqLqf && !invited && ownerLqfs?.Contains(reqLqf) != true)
                    continue;
                if (p.RequiredQuestFlag is int reqQf && !invited)
                {
                    bool helenaFallback = p.Id == helenaHideoutId && ownerLqfs?.Contains(Quests.League.HaveHideout) == true;
                    if (!helenaFallback && ownerQfRows?.Contains(reqQf) != true) continue;
                }
            }
            else
            {
                if (p.RequiresInvite) continue;
                if (p.RequiredLeagueFlag is int reqLqf && !player.Character.HasLeagueQuestFlag(reqLqf)) continue;
            }
            if (Npcs.Place(p) is not { Supported: true } npc) { Console.WriteLine($"[gateway] {player.Connection.Remote} npc {p.Id}: unknown or unsupported components"); continue; }
            var at = furniture is null ? TownNpcCell(player.Layout, p) : (p.X, p.Y);
            if (at != (p.X, p.Y))
                Console.WriteLine($"[gateway] {player.Connection.Remote} npc {npc.Name}: blocked cell ({p.X}, {p.Y}), placed at {at}");
            await SpawnNpc(player, npc, at.Item1, at.Item2, p.Rotation);
        }
    }

    /// <summary>The account that owns the hideout instance <paramref name="player"/> is currently standing in, or null
    /// when not in a personal hideout.</summary>
    public static string? HideoutOwnerAccount(Player player) => HideoutAccount(player, instanceOwner: true);

    // Keep the client's room placements, which can intentionally stand on an unwalkable platform.
    public static (int X, int Y) TownNpcCell(AreaLayout layout, NpcCatalog.Placement placement)
    {
        var at = (placement.X, placement.Y);
        return !placement.FromRoom && layout.Walkable?.Invoke(at.X, at.Y) == false ? layout.Near(at) : at;
    }

    public static int NpcInteractionSize(SpawnedNpc npc) =>
        npc.MonsterBodySize ?? Math.Max(0, StationaryCollision.Resolve(npc.Npc.Id, npc.Npc.Model).Size);

    // A speaker id can be reused on an immediate reopen. A click can also be superseded while the
    // next player action is still walking up, before that action has changed the dialogue revision.
    internal sealed record NpcDialogue(Player Player, uint Id, uint Revision, int? Action = null)
    {
        Func<bool>? OptionGuard { get; init; }

        public static NpcDialogue ForOption(Player player)
        {
            lock (player.Npcs) return new(player, player.TalkingTo, player.NpcDialogueRevision)
            {
                OptionGuard = GameEvents.NpcOptionGuard(player),
            };
        }

        public static NpcDialogue Capture(Player player, uint id)
        {
            lock (player.Npcs) return new(player, id, player.NpcDialogueRevision);
        }

        // A close can wait at the send gate while another click opens a fresh dialogue.
        public static NpcDialogue Close(Player player)
        {
            lock (player.Npcs)
            {
                ClearNpcDialogueState(player);
                var closed = new NpcDialogue(player, 0, player.NpcDialogueRevision);
                var mark = NpcWalkOffAt.GetOrCreateValue(player);
                mark.At = AreaTime(player);
                mark.ClosedRevision = closed.Revision;
                mark.Answered = null;
                return closed;
            }
        }

        // Only the handler that closed the speaker may continue into its follow-up window.
        public NpcDialogue? TryClose()
        {
            lock (Player.Npcs)
            {
                if (!Current() || Player.Sale is not null) return null;
                var closed = Close(Player) with { Action = Action ?? Player.ActionCount };
                if (OptionGuard is not null) GameEvents.ContinueNpcOption(Player, closed.Current);
                return closed;
            }
        }

        // A panel taking over after teardown invalidates the continuation, but still needs the
        // preceding Talk(0). A new conversation (including a reopen of this speaker) retires both.
        public Task SendClose(string log) => SendImmediate(Player, InstanceNpcs.Talk(0), log, still: () =>
        {
            lock (Player.Npcs)
                return Player.NpcClosedRevision == Revision && !HasActiveNpcPanel(Player);
        });

        // A closed dialogue reserves its successor by revision. Keep inventories inaccessible
        // during preparation, even when the UI packet waits for a later batch flush.
        public bool TryOpenPanel(Func<bool>? still, Action? open = null)
        {
            lock (Player.Npcs)
            {
                if (!Current() || HasActiveNpcPanel(Player)
                    || HasCompetingPanelForNpcList(Player, includeModuleWindow: true)
                    || still is not null && !still()) return false;
                open?.Invoke();
                if (open is not null) AdmitAnsweredNpcDeparture(Player, Revision);
                return true;
            }
        }

        // Reserve before running any start effects. Only the exact page selected for delivery
        // can publish a finish flag or a script for Continue, even on a same-speaker reopen.
        public async Task SendPage(int index, int row, string log,
            (string? Flag, int? LeagueFlag, NpcCatalog.Talk? Script)? finish = null, Func<Task>? start = null)
        {
            var page = InstanceNpcs.Talk(Id, (byte)index);
            lock (Player.Npcs)
            {
                if (Id == 0 || !Current()) return;
                finish ??= (Player.NpcFinishFlag, Player.NpcFinishLeagueFlag, Player.NpcTalkScript);
                Player.NpcFinishFlag = null;
                Player.NpcFinishLeagueFlag = null;
                Player.NpcTalkScript = null;
                Player.NpcListReturn = null;
                Player.PendingNpcPage = page;
                Player.InNpcTalk = true;
            }
            if (start is not null) await start();
            await Program.SendTalk(Player, page, log, Admit);

            bool Admit()
            {
                lock (Player.Npcs)
                {
                    if (Player.PendingNpcPage != page) return false;
                    Player.PendingNpcPage = null;
                    if (Player.TalkingTo != Id || Player.NpcDialogueRevision != Revision || !Player.InNpcTalk)
                        return false;
                    if (!Current() || Player.Closed || Player.LeavingArea || Player.PendingTransfer is not null
                        || Player.PlayerLife == 0)
                    {
                        Player.InNpcTalk = false;
                        if (row == 534) ClearPendingTalk534(Player);
                        return false;
                    }
                    (Player.NpcFinishFlag, Player.NpcFinishLeagueFlag, Player.NpcTalkScript) = finish.Value;
                    return true;
                }
            }
        }

        public bool CanList()
        {
            lock (Player.Npcs)
                return Id != 0 && Current() && !Player.Closed && !Player.LeavingArea && Player.PendingTransfer is null
                    && !Player.InNpcTalk && !Player.NpcWindowOpen && Player.Shop is null
                    && Player.Sale is null && Player.NpcRewardOffer is null
                    && !HasCompetingPanelForNpcList(Player, includeModuleWindow: true);
        }

        public bool Current()
        {
            lock (Player.Npcs)
                return Player.TalkingTo == Id && Player.NpcDialogueRevision == Revision
                    && (Action is not int action || Player.PendingTransfer is null && PlayerActionCurrent(Player, action))
                    && (OptionGuard is null || OptionGuard());
        }
    }

    // A module may await its own start effects before speaking, with a different finish flag from the row.
    public static Task SendNpcPage(Player player, uint speaker, uint revision, NpcCatalog.Talk talk,
        string? finishFlag)
    {
        var dialogue = NpcDialogue.ForOption(player);
        string name;
        lock (player.Npcs)
        {
            if (dialogue.Id != speaker || dialogue.Revision != revision || !dialogue.Current()
                || !player.Npcs.TryGetValue(speaker, out var npc)) return Task.CompletedTask;
            if (talk.TextAudio.Count == 0)
            {
                player.NpcFinishFlag = finishFlag;
                player.NpcFinishLeagueFlag = null;
                player.NpcTalkScript = talk;
                return Task.CompletedTask;
            }
            name = npc.Npc.Name;
        }
        return dialogue.SendPage(talk.Index, talk.Row,
            $"0x0084 npc 0x{speaker:x} {name} talks: NPCTalk row {talk.Row} \"{talk.Option}\" (index {talk.Index})",
            (finishFlag, null, talk));
    }

    // A click on an NPC (C→S 0x24 on its object): the client walks to it first; follow it and answer once the player is there.
    public static async Task TalkToNpc(Player player,
        InstanceTransfer.UseSkillOnObject use, SpawnedNpc npc, double requestedAt)
    {
        if (!use.InitialPress && RepeatedInteraction(player, use.TargetId)) return;
        uint id;
        lock (player.Npcs)
        {
            id = player.Npcs.FirstOrDefault(n => ReferenceEquals(n.Value, npc)).Key;
            if (id == 0 && use.TargetId != 0 && player.Npcs.ContainsKey(use.TargetId)) id = use.TargetId;
        }
        if (!TryBeginObjectWalk(player, requestedAt, npc.X, npc.Y, NpcInteractionSize(npc), out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        using var interaction = new ObjectInteraction(player, use.TargetId, action);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 npc {npc.Npc} ({use}) from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s");
        if (arrive > now) await AreaDelay(player, arrive - now);
        NpcDialogue previous;
        lock (player.Npcs) previous = new(player, player.TalkingTo, player.NpcDialogueRevision, action);
        if (!previous.Current()) return;
        if (LeagueFor(player).Rules.RefillsVitalsAt(npc.Npc.Id))
        {
            if (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
            player.PlayerLife = LifeCap(player);
            player.PlayerMana = (uint)UnreservedMana(player);
            await GainFlaskCharges(player, int.MaxValue, "vendor refill");
            PersistVitals(player);
            if (!previous.Current()) return;
            Note("vendor restores life");
            await SendPlayerMana(player, "vendor restores mana");
        }
        bool closingSale;
        lock (player.Npcs)
        {
            if (!previous.Current()) return;
            if (id != 0 && player.Npcs.TryGetValue(id, out var latest)) npc = latest;
            else
            {
                uint resolved = player.Npcs.FirstOrDefault(n => ReferenceEquals(n.Value, npc)).Key;
                if (resolved != 0) id = resolved;
                else if (use.TargetId != 0 && player.Npcs.TryGetValue(use.TargetId, out var byTarget))
                {
                    id = use.TargetId;
                    npc = byTarget;
                }
            }
            player.StashOpen = false;
            player.GuildStashOpen = false;
            player.TradeStashOpen = false;
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
            closingSale = player.Sale is not null;
        }
        long closeGen = await CloseBenchStateOnSendGate(player);
        await RefreshBenchBalance(player, clear: true,
            still: () => previous.Current() && NoBenchOpenSince(player, closeGen));
        if (!previous.Current()) return;
        if (closingSale)
        {
            if (await CloseNpcForOtherPanel(player, "0x0084 close sale before talking to another NPC",
                action, previous) is not { } closed) return;
            previous = closed;
        }
        else
        {
            await GameEvents.RunNpcDialogueClosing(player, previous.Current);
            await FlushPendingNpcFinishFlags(previous);
            await FlushPendingTalk534OnTeardown(previous);
        }
        NpcDialogue dialogue;
        lock (player.Npcs)
        {
            if (!previous.Current()) return;
            ClearNpcDialogueState(player);
            player.AutomaticNpcTalkRows.Clear();
            if (!player.Npcs.TryGetValue(id, out var current)) return;
            npc = current;
            player.TalkingTo = id;
            dialogue = new(player, id, player.NpcDialogueRevision, action);
        }
        await CharacterVoiceLines.OnNpcTalked(player, npc.Npc.Id);
        if (!dialogue.Current() || await GameEvents.AnyNpcTalk(player, id, npc, dialogue.Current)) return;
        if (!dialogue.Current() || await ContinueQuestConversation(dialogue, onClick: true)) return;
        if (!dialogue.Current()) return;
        // Ctrl, Alt or both held on the click (0x24 flags 0x0004, 0x0200): the NPC's option with that shortcut, as if it
        // was picked from the list: Nessa's Sell Items, Purchase Items and Identify Items, Faustus' Currency Exchange.
        // A talk the NPC still has for the player came first, above. An NPC without that shortcut, or an option nothing
        // answers (a league without its module), lists the options as a plain click does.
        var keys = NpcCatalog.ShortcutFor(use.Ctrl, use.Alt);
        if (keys != NpcCatalog.Shortcut.None)
        {
            bool usesLeagueFlags = GameEvents.UsesNpcLeagueFlags(player, npc.Npc);
            var shortcut = Npcs.ShortcutOf(npc.Npc, keys, Quests.Names(PlayerQuestFlags(player)),
                usesLeagueFlags ? player.Character.LeagueQuestFlagsSnapshot() : null);
            if (shortcut is not null)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} npc {npc.Npc.Name} {(use.Ctrl ? "Ctrl + " : "")}{(use.Alt ? "Alt + " : "")}click: NPCTalk row {shortcut.Row} \"{shortcut.Option}\" ({shortcut.Category})");
                if (await RunNpcOption(dialogue, npc, shortcut, usesLeagueFlags, onClick: true)) return;
            }
        }
        await Send(player, InstanceNpcs.Talk(id), $"0x0084 talk to npc 0x{id:x} {npc.Npc.Name}",
            still: dialogue.CanList);
    }

    // Under Npcs. A close before the page arrives cannot mean Continue for that page.
    static void CancelPendingNpcPage(Player player)
    {
        if (player.PendingNpcPage is null) return;
        player.PendingNpcPage = null;
        player.InNpcTalk = false;
    }

    // C→S 0x85: the dialogue window was closed or, while a talk plays, Continue was pressed. The client stays in its dialogue
    // state (and the player cannot move) until the server answers: back to the option list (0x84 0xff) after a talk or a
    // window picked from that list, else 0x84 with object 0, which ends the dialogue.
    public static async Task CloseNpcDialogue(Player player)
    {
        if (await GameEvents.AnyRewardClosing(player)) return;
        uint id;
        NpcDialogue dialogue;
        NpcListReturn? continuation = null;
        bool hasList;
        lock (player.Npcs)
        {
            if (DuplicateNpcClose(player)) return;
            CancelPendingNpcPage(player);
            hasList = player.Sale is null && NpcWindowHasList(player);
            id = player.TalkingTo;
            dialogue = new(player, id, player.NpcDialogueRevision);
            // Continue owes a response through closing hooks and finish effects. The next page,
            // reward, list or terminal close replaces this reservation when it takes over.
            if (id != 0 && player.InNpcTalk && player.Npcs.GetValueOrDefault(id)?.Npc.Id != TutorialObjects.Exile)
                player.NpcListReturn = continuation = new(id, AreaTime(player), listShown: false);
        }
        await GameEvents.RunNpcDialogueClosing(player, dialogue.Current);
        bool finishTalk;
        NpcCatalog.Talk? script = null;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            finishTalk = id != 0 && player.InNpcTalk && player.Npcs.GetValueOrDefault(id)?.Npc.Id != TutorialObjects.Exile;
            if (finishTalk)
            {
                player.InNpcTalk = false;
                script = player.NpcTalkScript;
                player.NpcTalkScript = null;
            }
        }
        if (finishTalk)
        {
            await FlushPendingNpcFinishFlags(dialogue);
            if (!dialogue.Current()) return;
            // NPCTalk 534's world transitions (DiallaRapture -> 3, RaptureDevice/BeastSkinDoor* -> 2) run on this close
            // only for the original speaker NPC.
            await RunPendingTalk534(player, id);
            // The row's script decides what follows its talk: the next page, or the end of the dialogue.
            bool handled = false;
            if (script is not null)
            {
                SpawnedNpc? speaker;
                lock (player.Npcs)
                {
                    if (!dialogue.Current() || player.InNpcTalk) return;
                    speaker = player.Npcs.GetValueOrDefault(id);
                }
                handled = speaker is not null && await EndTalkScript(dialogue, speaker, script);
            }
            if (!handled && dialogue.Current() && !await ContinueQuestConversation(dialogue, onClick: false))
                await ReturnToOptions(dialogue, afterReward: false);
            // A module can handle the script without sending a page. Leave any successor's token alone.
            lock (player.Npcs)
                if (player.NpcListReturn == continuation) player.NpcListReturn = null;
            return;
        }
        await FlushPendingNpcFinishFlags(dialogue);
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            player.NpcWindowOpen = false;
            player.InNpcTalk = false;
            player.NpcFinishFlag = null;
            player.NpcFinishLeagueFlag = null;
            player.NpcTalkScript = null;
            player.NpcRewardOffer = null;
            player.NpcRewardItems.Clear();
        }
        if (hasList && id != 0 && !player.Closed && !player.LeavingArea && player.PlayerLife > 0)
        {
            ReturnToNpcList(dialogue, NpcWindowCloseSeconds);
            return;
        }
        await FlushPendingTalk534OnTeardown(dialogue);
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            dialogue = NpcDialogue.Close(player);
        }
        await dialogue.SendClose("0x0084 object 0: npc dialogue closed (0x85)");
    }

    // The NPC's pending talk (the "!" over it) after a talk.
    public static Task<bool> ContinueQuestConversation(Player player, uint id) => ContinueQuestConversation(player, id, false);

    // The NPC's pending talk (the "!" over it), on the click itself (onClick: no talk is open yet) or after a talk.
    public static Task<bool> ContinueQuestConversation(Player player, uint id, bool onClick) =>
        ContinueQuestConversation(NpcDialogue.Capture(player, id), onClick);

    static async Task<bool> ContinueQuestConversation(NpcDialogue dialogue, bool onClick)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        SpawnedNpc? npc;
        lock (player.Npcs)
        {
            npc = player.Npcs.GetValueOrDefault(id);
            if (npc is null || !dialogue.Current()) return false;
        }
        if (await GameEvents.ResolveNpcQuestConversation(player, id, npc, dialogue.Current) is bool handled) return handled;
        if (!dialogue.Current()) return true;
        var flags = Quests.Names(PlayerQuestFlags(player));
        var leagueFlags = GameEvents.UsesNpcLeagueFlags(player, npc.Npc) ? player.Character.LeagueQuestFlagsSnapshot() : null;
        NpcCatalog.Talk? next;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return true;
            next = Npcs.NextConversationOf(npc.Npc, flags, player.AutomaticNpcTalkRows, leagueFlags, player.Pools.Level,
                item => Carries(player, item));
            if (next is null) return false;
            player.AutomaticNpcTalkRows.Add(next.Row);
        }
        await ExecuteQuestConversation(dialogue, npc, next, onClick);
        lock (player.Npcs) return player.InNpcTalk || player.NpcRewardOffer is not null || !dialogue.Current();
    }

    // An NPCTalk row's BaseItemTypes: the client looks for it in the main and the expanded inventory (0x141e7cf60).
    static bool Carries(Player player, int itemRow)
    {
        if (ItemsFor(player).Row(itemRow) is not { } type) return false;
        var items = ItemsOf(player);
        return items.Items(PlayerInventories.MainInventory).Any(i => i.Item.TypeHash == type.Hash)
            || items.Items(PlayerInventories.ExpandedInventory).Any(i => i.Item.TypeHash == type.Hash);
    }

    // C→S 0x82: an option picked in the NPC dialogue window (an NPCTalk row of the NPC talked to).
    public static async Task ChooseNpcOption(Player player, byte index)
    {
        uint id;
        NpcDialogue dialogue;
        SpawnedNpc? npc;
        lock (player.Npcs)
        {
            id = player.TalkingTo;
            dialogue = new(player, id, player.NpcDialogueRevision);
            npc = player.Npcs.GetValueOrDefault(id);
        }
        if (npc is null) { Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0082 npc option {index}: no NPC dialogue open"); return; }
        if (npc.Npc.Id == TutorialObjects.Exile) return;
        var talk = Npcs.TalkOf(npc.Npc, index);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0082 npc {npc.Npc.Name} option {index}: " +
            (talk is null ? "no NPCTalk row" : $"NPCTalk row {talk.Row} \"{talk.Option}\" ({talk.Category}), text audio [{string.Join(", ", talk.TextAudio)}]"));
        if (talk is null) return;
        // A queued option may no longer be offered. Leave the current window and its
        // continuations intact in that case. Bandit votes have their own eligibility rules.
        if (BanditChoices.In(player)?.Variety != npc.Npc.Id && !OptionAvailable(player, npc, talk, out _)) return;
        bool replacing;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            // Picking another option can replace a pending callback without changing the speaker.
            CancelPendingNpcPage(player);
            dialogue = new(player, id, ++player.NpcDialogueRevision);
            replacing = player.NpcWindowOpen || player.Shop is not null || player.Sale is not null
                || player.NpcRewardOffer is not null;
            player.NpcListReturn = null;
            player.NpcWindowOpen = false;
            player.NpcOptionPicked = true;
            player.NpcRewardOffer = null;
            player.NpcRewardItems.Clear();
            player.Shop = null;
            ForgetNpcWalkOff(player);
        }
        if (replacing)
        {
            await GameEvents.RunNpcDialogueClosing(player, dialogue.Current);
            lock (player.Npcs)
                if (!dialogue.Current() || player.Sale is not null) return;
        }
        await ExecuteQuestConversation(dialogue, npc, talk, onClick: false);
    }

    public static Task ExecuteQuestConversation(Player player, uint id, SpawnedNpc npc, NpcCatalog.Talk talk) =>
        ExecuteQuestConversation(player, id, npc, talk, false);

    public static Task ExecuteQuestConversation(Player player, uint id, SpawnedNpc npc, NpcCatalog.Talk talk,
        bool onClick) => ExecuteQuestConversation(NpcDialogue.Capture(player, id), npc, talk, onClick);

    static async Task ExecuteQuestConversation(NpcDialogue dialogue, SpawnedNpc npc, NpcCatalog.Talk talk, bool onClick)
    {
        var player = dialogue.Player;
        if (!dialogue.Current() || await BanditChoices.ChooseDialogue(dialogue, npc, talk)) return;
        if (!dialogue.Current()) return;
        if (OptionAvailable(player, npc, talk, out bool usesLeagueFlags))
            await RunNpcOption(dialogue, npc, talk, usesLeagueFlags, onClick);
    }

    static bool OptionAvailable(Player player, SpawnedNpc npc, NpcCatalog.Talk talk, out bool usesLeagueFlags)
    {
        var flags = Quests.Names(PlayerQuestFlags(player));
        usesLeagueFlags = GameEvents.UsesNpcLeagueFlags(player, npc.Npc);
        return usesLeagueFlags ? talk.Available(flags, player.Character.LeagueQuestFlagsSnapshot()) : talk.Available(flags);
    }

    // Commits any pending QuestFlag5 / FinishLeagueFlag before overwriting or tearing down an active talk so it is never dropped.
    static async Task FlushPendingNpcFinishFlags(NpcDialogue dialogue)
    {
        var player = dialogue.Player;
        string? finish;
        int? finishLeague;
        lock (player.Npcs)
        {
            if (!dialogue.Current() || player.NpcFinishFlag is null && player.NpcFinishLeagueFlag is null) return;
            uint talkingTo = player.TalkingTo;
            if (talkingTo != 0 && player.Npcs.GetValueOrDefault(talkingTo)?.Npc.Id == TutorialObjects.Exile) return;
            finish = player.NpcFinishFlag;
            finishLeague = player.NpcFinishLeagueFlag;
            player.NpcFinishFlag = null;
            player.NpcFinishLeagueFlag = null;
        }
        if (finish is not null)
            await SetQuestFlags(player, [finish]);
        if (finishLeague is int fl && !player.Character.HasLeagueQuestFlag(fl))
            await SetLeagueQuestFlags(player, [fl]);
    }

    // An available NPCTalk row takes effect: picked from the list (0x82), next in a quest's talk, or the click's
    // shortcut (onClick: no talk is open). False when the option is refused or nothing answers it.
    static async Task<bool> RunNpcOption(NpcDialogue dialogue, SpawnedNpc npc, NpcCatalog.Talk talk,
        bool usesLeagueFlags, bool onClick = false)
    {
        var player = dialogue.Player;
        uint id = dialogue.Id;
        // A module can veto the generic script after handling the shortcut itself (Valerie opens the chart device).
        if (!await GameEvents.AllowNpcOption(player, talk, dialogue.Current)) return !dialogue.Current() || player.InNpcTalk;
        if (!dialogue.Current()) return true;
        // A row that sets a quest item's remove_flag takes the item (Nessa's Medicine Chest, Fairgraves' Allflame).
        if (!await HandInQuestItems(player, talk, npc.Npc.Id)) return false;
        await FlushPendingNpcFinishFlags(dialogue);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        lock (player.Npcs)
            if (!dialogue.Current() || !player.Npcs.ContainsKey(id)) return false;
        if (usesLeagueFlags)
        {
            var toSet = talk.LeagueFlagsSet.Where(f => f is > 1 and <= Quests.League.Count).ToList();
            if (talk.StartLeagueFlag is int slf && !toSet.Contains(slf)) toSet.Add(slf);
            if (toSet.Count > 0)
            {
                await SetLeagueQuestFlags(player, toSet);
                foreach (var complete in GameEvents.NpcLeagueFlagsApplied.For(player)) await complete(player, talk);
            }
            if (!dialogue.Current()) return true;
        }
        if (talk.RewardOffer is null && talk.Category != "QuestReward")
        {
            var heardQuest = talk.HeardFlags.Where(f => !string.IsNullOrEmpty(f) && f != "NEVER_SET" && !ClientHasQuestFlag(player, f)).ToList();
            if (heardQuest.Count > 0) await SetQuestFlags(player, heardQuest);
            if (!dialogue.Current()) return true;
        }
        await ApplyQuestConversationStart(player, id, npc, talk, applyRowRules: true);
        bool scripted = EndsWithScript(talk)
            && (talk.Category is "Gossip" or "Quests" or "QuestReward"
                || talk.OpenDescendancyScreen is not null
                || (talk.OpensScreen is { } openScreen && ScriptScreens.ContainsKey(openScreen)))
            && talk.RewardOffer is null;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return true;
            player.NpcFinishFlag = talk.FinishFlag;
            player.NpcFinishLeagueFlag = usesLeagueFlags ? talk.FinishLeagueFlag : null;
            player.NpcTalkScript = scripted && talk.TextAudio.Count > 0 ? talk : null;
        }
        var option = new NpcOption(player, npc.Npc.Name, talk.Category, talk.Option,
            talk.Script, talk.TextAudio.Count > 0, talk.Index, talk.Row, talk.OpensGuildHideouts, talk.RewardOffer);
        // A scripted row's end (FinishNPCChat, DoNPCChat, a screen, a move): after its talk, or now when it has none.
        if (scripted && talk.TextAudio.Count == 0)
        {
            await FlushPendingNpcFinishFlags(dialogue);
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
            lock (player.Npcs)
                if (!dialogue.Current() || !player.Npcs.ContainsKey(id)) return false;
            // Let the owning module execute its no-audio script before generic FinishNPCChat consumes it.
            if (await GameEvents.AnyNpcOption(option, dialogue.Current) || !dialogue.Current()) return true;
            if (onClick && talk.NextChat is null && talk.AreaTransition is null && !talk.GoToKingsmarch
                && !(talk.OpensScreen is { } screen && ScriptScreens.ContainsKey(screen))
                && talk.OpenDescendancyScreen is null
                && talk.ScriptTextAudios.Count == 0 && talk.PlayAnimations.Count == 0)
            {
                var events = talk.RulesetEvents;
                var dialogs = talk.MavenDialogs;
                if (events.Count == 0 && dialogs.Count == 0)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} npc option {talk.Category} \"{talk.Option}\": its script shows nothing here ({talk.Script.Trim()})");
                    return false;
                }
                if (!talk.UnlocksHideout && !talk.CreatesHideout && !events.Contains("create_hideout", StringComparer.OrdinalIgnoreCase))
                    return await RunShortcutEvents(dialogue, npc, talk, events, dialogs);
            }
            return await EndTalkScript(dialogue, npc, talk);
        }
        // What an option does is a module's (Modules/Core/npcdialogue); one nothing answers does nothing.
        if (await GameEvents.AnyNpcOption(option, dialogue.Current) || !dialogue.Current()) return true;
        Console.WriteLine($"[gateway] {player.Connection.Remote} npc option category {talk.Category}: no module answers it");
        return false;
    }

    /// <summary>For an offer with a league quest flag taken flag, whether the league holds it; null for any other offer.</summary>
    public static bool? LeagueRewardTaken(Player player, QuestRewardCatalog.Offer offer)
    {
        if (offer.TakenLeagueFlag is not int flag) return null;
        return player.Character.HasLeagueQuestFlag(flag);
    }

    // A quest's reward window (0xc0 and 0x87). False when the offer has nothing for this character, or was taken.
    public static async Task<bool> OfferNpcReward(Player player, int offer)
    {
        var dialogue = NpcDialogue.ForOption(player);
        if (!dialogue.Current()) return true;
        var rewardCatalog = QuestRewardCatalog.Load(hardMode: LeagueFor(player).HardMode, supportGems: LeagueFor(player).Rules.SupportGemRewards);
        if (rewardCatalog.Find(offer) is not { } rewardOffer) return false;
        HashSet<int> leagueFlags = player.Character.LeagueQuestFlagsSnapshot();
        var allChoices = rewardCatalog.Choices(offer, player.Character.ClassRow);
        var unlockedChoices = allChoices
            .Where(c => c.RequiredLeagueFlag is not int req || leagueFlags.Contains(req))
            .ToArray();
        if (allChoices.Count > 0 && unlockedChoices.Length == 0) return false;
        Item? Build(QuestRewardCatalog.Choice choice)
        {
            var catalog = ItemsFor(player);
            if (catalog.Row(choice.ItemRow) is not { } type) return null;
            if (QuestRewardCatalog.Create(choice, catalog, RollsFor(player)) is { } item)
                return GameEvents.ResolveRewardItem(player, offer, item, type);

            // Some scripted quest items have no serializable bare form. Give the owning
            // module a chance to supply their component, preserving the actual choice.
            if (type.Supported || choice.Stack != 1 || choice.Level != 1 || !GameEvents.RewardItem.Any) return null;
            var blank = ItemCatalog.Create(type);
            var result = GameEvents.ResolveRewardItem(player, offer, blank, type);
            if (result == blank || result.TypeHash != type.Hash || !result.Components.SequenceEqual(type.Components)) return null;
            try { result.Payload(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { return null; }
            return result;
        }
        var rewardItems = unlockedChoices
            .Select(c => (Choice: c, Item: Build(c)))
            .Where(c => c.Item is not null)
            .ToArray();
        if (rewardOffer.Reclaimable)
        {
            var carriedTypes = QuestItems.Carried(ItemsOf(player)).Select(x => x.Item.Item.TypeHash).ToHashSet();
            rewardItems = [.. rewardItems.Where(c => !carriedTypes.Contains(c.Item!.TypeHash))];
            if (rewardItems.Length == 0) return false;
        }
        // An offer none of whose choices can be built yet (unique gear, jewels) still counts as taken, so its quest completes
        // (campaign-quests.md E10): its taken flag is set without an item, and the options come back.
        if (rewardItems.Length == 0)
        {
            if (rewardOffer.TakenFlag is not { } taken || ClientHasQuestFlag(player, taken)) return false;
            Console.WriteLine($"[gateway] {player.Connection.Remote} offer {offer}: no choice can be built yet; {taken} set without an item");
            await SetQuestFlags(player, [taken]);
            await Send(player, InstanceNpcs.Talk(dialogue.Id), $"0x0084 npc 0x{dialogue.Id:x}: options again (offer {offer} taken without an item)",
                still: dialogue.Current);
            return true;
        }
        var rewardQuest = ItemsFor(player).ByHash(rewardItems[0].Item!.TypeHash)?.Quest;
        // An offer with a league flag is taken by it or by its own flags (an offer with only a league flag has none).
        // Reclaimable offers skip the single-item taken check (already filtered against carried items above).
        if (LeagueRewardTaken(player, rewardOffer) == true
            || !rewardOffer.Reclaimable
            && (rewardOffer.TakenLeagueFlag is null || rewardOffer.TakenFlag is not null || rewardQuest is not null)
            && QuestRewardCatalog.Taken(rewardOffer.TakenFlag, rewardQuest, f => ClientHasQuestFlag(player, f))) return false;
        await PublishNpcReward(dialogue, offer, rewardItems.Select(c => (c.Choice.Id, c.Item!)));
        return true;
    }

    // Special quest choices share the same inventory and window as ordinary rewards.
    // A second offer from the same speaker can replace either packet while it is queued.
    internal static async Task PublishNpcReward(NpcDialogue dialogue, int offer, IEnumerable<(uint Id, Item Item)> choices)
    {
        var player = dialogue.Player;
        var arranged = QuestRewardCatalog.Arrange(choices, ItemsFor(player));
        // Reserve the row so the conversation does not fall back to its list while the
        // packets are queued. Only an admitted reward window has claimable choices.
        Dictionary<uint, Item> pending = [];
        lock (player.Npcs)
        {
            if (!dialogue.Current() || !CanShowNpcReward(player)) return;
            player.InNpcTalk = false;
            player.NpcListReturn = null;
            player.NpcRewardOffer = offer;
            player.NpcRewardItems = pending;
        }
        bool Current(bool open)
        {
            lock (player.Npcs)
            {
                if (player.NpcRewardOffer != offer || player.NpcRewardItems != pending) return false;
                if (!dialogue.Current() || player.InNpcTalk || !CanShowNpcReward(player))
                {
                    player.NpcRewardOffer = null;
                    return false;
                }
                if (open) player.NpcRewardItems = arranged.ToDictionary(c => c.Id, c => c.Item);
                return true;
            }
        }
        await Send(player, InstanceInventories.AddInventory(0x600, NpcShops.Tab, NpcShops.Manager, arranged),
            $"0x00c0 quest reward inventory: offer {offer}, {arranged.Count} choices",
            still: () => Current(open: false));
        await Send(player, InstanceNpcs.OpenQuestReward(0x600, checked((ushort)offer)),
            $"0x0087 reward inventory 0x600: quest reward offer {offer}", still: () => Current(open: true));
    }

    static ushort? SoundEffectRow(string id)
    {
        if (ClientTables.TableOrNull("SoundEffects") is not { } table) return null;
        foreach (var row in table)
            if (string.Equals(row.TextOrNull("Id"), id, StringComparison.Ordinal))
                return (ushort)row.Index;
        return null;
    }

    // An NPC's Identify Items: every unidentified item in the main inventory (and expanded inventory when granted)
    // becomes identified in one transaction. Removing and adding the same ids in one 0xbf per inventory replaces them
    // on the client (see UseItemOn).
    public static async Task IdentifyInventory(Player player, SpawnedNpc npc)
    {
        var dialogue = NpcDialogue.ForOption(player);
        bool expanded = ExpandedInventoryGranted(player);
        var items = ItemsOf(player);
        IReadOnlyList<InventoryItem> mainIdentified = [];
        IReadOnlyList<InventoryItem> expandedIdentified = [];
        bool Current()
        {
            lock (player.Npcs)
                return dialogue.CanList() && ReferenceEquals(player.Npcs.GetValueOrDefault(dialogue.Id), npc);
        }
        lock (player.Npcs)
        {
            if (!Current()) return;
            Saves.Atomically(() =>
            {
                mainIdentified = items.IdentifyAll(PlayerInventories.MainInventory);
                if (expanded) expandedIdentified = items.IdentifyAll(PlayerInventories.ExpandedInventory);
            });
        }
        int total = mainIdentified.Count + expandedIdentified.Count;
        if (total == 0)
        {
            // The list grays the option itself, so this is the click's shortcut (Ctrl + Alt): list the options, where the
            // client says why ("No items in your inventory can be identified").
            Console.WriteLine($"[gateway] {player.Connection.Remote} npc {npc.Npc.Name} identify items: nothing unidentified");
            await Send(player, InstanceNpcs.Talk(dialogue.Id), $"0x0084 npc 0x{dialogue.Id:x}: options (nothing to identify)", still: Current);
            return;
        }
        // NPCTalk IdentifyItems scripts emit SendSoundEffect(IdentifyAll) on the talking NPC before the inventory
        // delta: resolve the local SoundEffects row by name (never the 3.30 capture's row number).
        if (SoundEffectRow("IdentifyAll") is { } identifySound)
            await Send(player, InstanceProtocol.PlaySoundEffect(dialogue.Id, identifySound),
                $"0x01c9 sound IdentifyAll (row {identifySound}) on npc 0x{dialogue.Id:x}", still: Current);
        else
            Console.WriteLine($"[gateway] {player.Connection.Remote} npc {npc.Npc.Name} identify items: SoundEffects IdentifyAll row missing");
        if (mainIdentified.Count > 0)
        {
            uint inventory = PlayerInventories.InventoryId(PlayerInventories.MainInventory);
            await SendInventoryDelta(player, PlayerInventories.MainInventory,
                [.. mainIdentified.Select(i => i.Id)], mainIdentified,
                $"0x00bf inventory {inventory}: {npc.Npc.Name} identified {mainIdentified.Count} item(s)");
        }
        if (expandedIdentified.Count > 0)
        {
            uint inventory = PlayerInventories.InventoryId(PlayerInventories.ExpandedInventory);
            await SendInventoryDelta(player, PlayerInventories.ExpandedInventory,
                [.. expandedIdentified.Select(i => i.Id)], expandedIdentified,
                $"0x00bf inventory {inventory}: {npc.Npc.Name} identified {expandedIdentified.Count} expanded item(s)");
        }
        foreach (var i in mainIdentified.Concat(expandedIdentified))
            Console.WriteLine($"[gateway] {player.Connection.Remote} npc {npc.Npc.Name} identified item {i.Id}: {string.Join("; ", i.Item.Mods.Select(Items.Mods.Describe))}");
        // ClientStrings IdentifyItemsChatMessage / IdentifyItemsChatMessageSingle, as a chat line (S→C 0x17).
        string text = total == 1 ? "1 Item identified" : $"{total} Items identified";
        await Send(player, InstanceChat.ChatLine(text), $"0x0017 chat line \"{text}\"");
        // The client decides itself whether the option is usable (NPCTalkCategory IdentifyItems, 0x141e7bb90: gray with
        // "No items in your inventory can be identified" when nothing is unidentified), but only when the options are
        // listed: list them again.
        await Send(player, InstanceNpcs.Talk(dialogue.Id), $"0x0084 npc 0x{dialogue.Id:x}: options again", still: Current);
    }

    // What a price took from the stash (ItemMoves.Price.Stash), to the client: one 0xbf per tab this connection has the
    // contents of (the others come whole when it asks, 0xc7).
    public static async Task SendStashPayment(Player player, AccountStash stash, AccountStash.Payment? paid)
    {
        foreach (var (tab, (removed, changed)) in paid?.Tabs ?? new Dictionary<int, (List<uint>, List<InventoryItem>)>())
            if (HasTabSent(player, stash, tab))
                await Send(player, InstanceItems.InventoryChange(stash.InventoryOf(tab), stash.NextRevision(tab), [.. removed, .. changed.Select(c => c.Id)], changed, stash.IsGuild ? InstanceStash.GuildManager : (byte)0),
                    $"0x00bf stash tab {tab}: paid (stacks emptied [{string.Join(", ", removed)}], changed [{string.Join(", ", changed.Select(c => $"{c.Id}={c.Item.StackSize}"))}])");
    }
}
