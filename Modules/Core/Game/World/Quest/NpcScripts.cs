using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

// NPCTalk scripts (Agents/docs/protocol/17-npcs.md, campaign-quests.md E5): what a dialogue row's Script / Script2 does
// beyond its flags (those are NpcCatalog.Talk.ScriptSets / ScriptClears, set by OnQuestTalk). Parsed by NpcCatalog.Talk:
// - DirtyTransition() on the NPC itself, ForEachOfType / ForEachInRange+IfType Transition() on objects, DropQuestItem(),
//   and SetMavenRegionFlag() (world changes, run when the row is chosen);
// - DoNPCChat(n), FinishNPCChat(), SendOpenScreen(screen[, arg]), AreaTransitionTo(area, index, delay) (+ FadeToBlack in
//   Script2), SendMavenDialog(id), SendTextAudio(audioId, npcId, range), PlayAnimation(clip), and DispatchRulesetEvent(ev):
//   what happens when the row's talk ends (or at once for a row without text).
public static partial class Game
{
    // S→C 0x7b kinds of the screens the scripts open (the client's screen table at 0x142fd89f0, campaign/pantheon.md §3).
    public static readonly Dictionary<string, byte> ScriptScreens = new(StringComparer.Ordinal)
    {
        ["PantheonScreen"] = 0x14,
        ["AtlasPassiveTreeScreen"] = InstanceWaypoints.AtlasUi,
        ["DescendancyClassSelectorWindow"] = InstanceWaypoints.DescendancySelectUi,
        ["CharacterPassiveTreeScreen"] = InstanceNpcs.PassiveTreeUi,
        ["HideoutSelectionWindow"] = InstanceNpcs.HideoutSelectionUi,
        ["DelveMapScreen"] = 0x1c,
        // Einhar's "View Bestiary" (NPCTalk 1561, 1573, 1594, 1608, 1862): the Bestiary book; it asks for the beasts itself
        // (C→S 0x21e, answered by the Bestiary module).
        ["BestiaryScreen"] = 0x15,
        ["KalguurRecombinatorWindow"] = InstanceVillage.RecombinatorWindowUi,
        ["KalguurRecruitmentWindow"] = InstanceVillage.RecruitmentWindowUi,
        ["KalguurTownMapWindow"] = InstanceVillage.TownMapWindowUi,
        ["KalguurMineWindow"] = InstanceVillage.MineWindowUi,
        ["KalguurPortWindow"] = InstanceVillage.PortWindowUi,
        ["KalguurFarmWindow"] = InstanceVillage.FarmWindowUi,
        ["KalguurBlackSmithWindow"] = InstanceVillage.BlackSmithWindowUi,
        ["KalguurDisenchantingWindow"] = InstanceVillage.DisenchantingWindowUi,
        ["KalguurMapRunnersWindow"] = InstanceVillage.MapRunnersWindowUi,
        ["KalguurFishingWindow"] = InstanceVillage.FishingWindowUi,
    };

    static Dictionary<string, int>? _npcTextAudioRows;
    static Dictionary<string, int>? _mavenDialogAudioRows;

    static int? FindNpcTextAudioRow(string audioId)
    {
        if (_npcTextAudioRows is null)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (ClientTables.Has("NPCTextAudio"))
            {
                int i = 0;
                foreach (var row in ClientTables.Table("NPCTextAudio"))
                {
                    if (row.Text("Id") is { Length: > 0 } id) map.TryAdd(id, i);
                    i++;
                }
            }
            _npcTextAudioRows = map;
        }
        return _npcTextAudioRows.TryGetValue(audioId, out int found) ? found : null;
    }

    static int? FindMavenDialogAudioRow(string dialogId)
    {
        if (_mavenDialogAudioRows is null)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (ClientTables.Has("MavenDialog"))
            {
                foreach (var row in ClientTables.Table("MavenDialog"))
                {
                    if (row.Text("Id") is { Length: > 0 } id && row.IntOrNull("TextAudioT1") is int audio and >= 0)
                        map.TryAdd(id, audio);
                }
            }
            _mavenDialogAudioRows = map;
        }
        return _mavenDialogAudioRows.TryGetValue(dialogId, out int found) ? found : null;
    }

    /// <summary>Whether the row does something when its talk ends (or at once without a talk).</summary>
    public static bool EndsWithScript(NpcCatalog.Talk talk) =>
        talk.NextChat is not null || talk.FinishesChat || talk.AreaTransition is not null || talk.OpenScreenRequest is not null
        || talk.OpenDescendancyScreen is not null || talk.GoToKingsmarch || talk.UnlocksHideout || talk.CreatesHideout
        || talk.RulesetEvents.Count > 0 || talk.MavenDialogs.Count > 0 || talk.ScriptTextAudios.Count > 0 || talk.PlayAnimations.Count > 0;

    // The row's world changes, when it is chosen: the NPC's own Transitionable steps on (Dialla withers, NPCTalk 534),
    // the objects of the named types transition (Quests.OnScriptTransition), DropQuestItem drops the named quest item
    // at the NPC, and SetMavenRegionFlag dispatches the general "set_maven_region_flag" ruleset event.
    internal sealed class PendingTalkScript(uint npcId, NpcCatalog.Talk? talk, int talkRow, InstanceState? instance, string area, HashSet<string> deferrableFlags)
    {
        public uint NpcId { get; } = npcId;
        public NpcCatalog.Talk? Talk { get; set; } = talk;
        public int TalkRow { get; } = talkRow;
        public InstanceState? Instance { get; } = instance;
        public string Area { get; } = area;
        public HashSet<string> DeferrableFlags { get; } = deferrableFlags;
        public readonly HashSet<string> DeferredEffective = [];
    }
    sealed record PersistedTalk534State(uint NpcId, int TalkRow, string Area, string[] DeferrableFlags, string[] DeferredEffective);

    static readonly RuleTable<Player, PendingTalkScript> PendingTalk534 = new();
    static readonly RuleTable<Player, string> PendingTalk534Keys = new();

    static string PendingTalk534Key(Player player) =>
        PendingTalk534Keys.GetValue(player, static p => $"PendingTalk534/{p.Id}");

    static void PersistPendingTalk534(Player player, PendingTalkScript pending)
    {
        if (pending.Instance is not { } instance) return;
        var saved = new PersistedTalk534State(
            pending.NpcId,
            pending.TalkRow,
            pending.Area,
            [.. pending.DeferrableFlags],
            [.. pending.DeferredEffective]);
        instance.ContentState[PendingTalk534Key(player)] = System.Text.Json.JsonSerializer.Serialize(saved);
    }

    static void RemovePersistedPendingTalk534(Player player, InstanceState? instance = null)
    {
        string key = PendingTalk534Key(player);
        (instance ?? player.Instance)?.ContentState.TryRemove(key, out _);
        if (instance is not null && !ReferenceEquals(instance, player.Instance))
            player.Instance?.ContentState.TryRemove(key, out _);
    }

    static NpcCatalog.Talk? ResolveTalkRowForNpc(Player player, uint npcId, int talkRow)
    {
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(npcId);
        return npc is null ? null : Npcs.TalksOf(npc.Npc).FirstOrDefault(t => t.Row == talkRow);
    }

    internal static PendingTalkScript? GetOrRestorePendingTalk534(Player player)
    {
        if (PendingTalk534.TryGetValue(player, out var existing)) return existing;
        if (player.Instance is not { } instance) return null;
        if (!instance.ContentState.TryGetValue(PendingTalk534Key(player), out var raw)) return null;
        PersistedTalk534State? saved;
        try { saved = System.Text.Json.JsonSerializer.Deserialize<PersistedTalk534State>(raw); }
        catch (System.Text.Json.JsonException)
        {
            instance.ContentState.TryRemove(PendingTalk534Key(player), out _);
            return null;
        }
        if (saved is null)
        {
            instance.ContentState.TryRemove(PendingTalk534Key(player), out _);
            return null;
        }
        var talk = ResolveTalkRowForNpc(player, saved.NpcId, saved.TalkRow);
        var restored = new PendingTalkScript(
            saved.NpcId,
            talk,
            saved.TalkRow,
            instance,
            saved.Area,
            new HashSet<string>(saved.DeferrableFlags, StringComparer.Ordinal));
        restored.DeferredEffective.UnionWith(saved.DeferredEffective);
        PendingTalk534.AddOrUpdate(player, restored);
        return restored;
    }

    internal static bool HasPersistedTalk534NeedingReconcile(Player player, InstanceState instance)
    {
        if (!PendingTalk534.TryGetValue(player, out var pending))
        {
            if (!instance.ContentState.ContainsKey(PendingTalk534Key(player))) return false;
            pending = GetOrRestorePendingTalk534(player);
            if (pending is null) return false;
        }
        bool stillActive = !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Instance, pending.Instance)
            && player.Layout.Id == pending.Area
            && player.TalkingTo == pending.NpcId;
        return !stillActive;
    }

    internal static async Task ReconcileStalePendingTalk534(Player player)
    {
        var pending = GetOrRestorePendingTalk534(player);
        if (pending is null) return;
        bool stillActive = !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Instance, pending.Instance)
            && player.Layout.Id == pending.Area
            && player.TalkingTo == pending.NpcId;
        if (stillActive) return;
        PendingTalk534.Remove(player);
        RemovePersistedPendingTalk534(player, pending.Instance);
        if (pending.DeferredEffective.Count == 0
            || player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || !ReferenceEquals(player.Instance, pending.Instance) || player.Layout.Id != pending.Area)
            return;
        await ReconcileDeferredTalk534Flags(player, [.. pending.DeferredEffective]);
    }

    static HashSet<string> TalkDeferrableFlags(Player player, NpcCatalog.Talk talk)
    {
        HashSet<string> flags = new(StringComparer.Ordinal);
        if (TalkStartFlag(player, talk) is { Length: > 0 } start) flags.Add(start);
        if (QuestsOf(player).OnTalkRow(talk.Row) is { Count: > 0 } byRow) flags.UnionWith(byRow);
        if (talk.ScriptSets is { Count: > 0 } sets) flags.UnionWith(sets);
        if (talk.ScriptClears is { Count: > 0 } clears) flags.UnionWith(clears);
        return flags;
    }

    // Only defer the row 534 talk's own flags while that talk is open in the same area/instance; unrelated quest
    // updates proceed immediately, and area transfer or interrupted dialogue clears stale deferral state while
    // reconciling any already-committed deferred flags so a committed gate is never left closed.
    internal static bool TryDeferTalk534Flags(Player player, List<string> effective, out List<string> remaining,
        out string[]? staleDeferredFlags)
    {
        remaining = effective;
        staleDeferredFlags = null;
        var pending = GetOrRestorePendingTalk534(player);
        if (pending is null) return false;
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, pending.Instance)
            || player.Layout.Id != pending.Area || player.TalkingTo != pending.NpcId)
        {
            PendingTalk534.Remove(player);
            RemovePersistedPendingTalk534(player, pending.Instance);
            if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, pending.Instance)
                && player.Layout.Id == pending.Area && pending.DeferredEffective.Count > 0)
                staleDeferredFlags = [.. pending.DeferredEffective];
            return false;
        }
        List<string>? immediate = null;
        bool deferredAny = false;
        foreach (string flag in effective)
        {
            if (pending.DeferrableFlags.Contains(flag))
            {
                pending.DeferredEffective.Add(flag);
                deferredAny = true;
            }
            else (immediate ??= []).Add(flag);
        }
        if (!deferredAny) return false;
        PersistPendingTalk534(player, pending);
        remaining = immediate ?? [];
        return true;
    }

    static async Task ReconcileDeferredTalk534Flags(Player player, string[] deferredFlags)
    {
        if (deferredFlags.Length == 0 || player.Closed || player.LeavingArea
            || !player.Connection.PlayerSent || player.Instance is null)
            return;
        string why = "quest flags " + string.Join(", ", deferredFlags);
        await SyncCampaignTransitionsForFlags(player, deferredFlags);
        await UpdateShownTransitions(player, why);
        await UpdateQuestNpcs(player, why);
        await UpdateQuestObjectStates(player, deferredFlags);
    }

    /// <summary>Clears any pending row 534 deferral on dialogue close, interruption, or area transfer, reconciling any
    /// already-committed flags (such as <c>a4q1-RaptureActivated</c>) when the player is still in the same area.</summary>
    internal static void ClearPendingTalk534(Player player, bool reconcile = true)
    {
        var pending = GetOrRestorePendingTalk534(player);
        if (pending is null) return;
        PendingTalk534.Remove(player);
        RemovePersistedPendingTalk534(player, pending.Instance);
        if (!reconcile || pending.DeferredEffective.Count == 0
            || player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || !ReferenceEquals(player.Instance, pending.Instance) || player.Layout.Id != pending.Area)
            return;
        string[] deferredFlags = [.. pending.DeferredEffective];
        var instance = pending.Instance;
        string area = pending.Area;
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                    || !ReferenceEquals(player.Instance, instance) || player.Layout.Id != area)
                    return;
                await ReconcileDeferredTalk534Flags(player, deferredFlags);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
    }

    internal sealed record PendingTalk534Reconcile(InstanceState? Instance, string Area, string[] Flags);

    internal static PendingTalk534Reconcile? TakePendingTalk534ForTeardown(Player player)
    {
        var pending = GetOrRestorePendingTalk534(player);
        if (pending is null) return null;
        PendingTalk534.Remove(player);
        RemovePersistedPendingTalk534(player, pending.Instance);
        if (pending.DeferredEffective.Count == 0) return null;
        return new(pending.Instance, pending.Area, [.. pending.DeferredEffective]);
    }

    internal static async Task ReconcilePendingTalk534(Player player, PendingTalk534Reconcile pending)
    {
        if (pending.Flags.Length == 0
            || player.Closed || player.LeavingArea || !player.Connection.PlayerSent
            || !ReferenceEquals(player.Instance, pending.Instance) || player.Layout.Id != pending.Area)
            return;
        await ReconcileDeferredTalk534Flags(player, pending.Flags);
    }

    static async Task FlushPendingTalk534OnTeardown(NpcDialogue dialogue)
    {
        var player = dialogue.Player;
        PendingTalk534Reconcile? pending;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            pending = TakePendingTalk534ForTeardown(player);
        }
        if (pending is not null) await ReconcilePendingTalk534(player, pending);
    }

    // NPCTalk 534 (DiallaRapture at the Rapture Device): the row's world transitions run on the dialogue close (C→S
    // 0x85 / retail 0x8b) rather than at the choice, matching retail seq 674525..674542. The row's quest flag
    // a4q1-RaptureActivated is set on the choice as usual (TalkStartFlag / ScriptSets); the self transition jumps
    // DiallaRapture to state 3 (hides/disables her permanently) and the doors/devices step to 2 on close.
    public static void DeferTalkWorldScript(Player player, uint npcId, NpcCatalog.Talk talk)
    {
        var existing = GetOrRestorePendingTalk534(player);
        if (existing is null
            || existing.NpcId != npcId || existing.TalkRow != talk.Row
            || !ReferenceEquals(existing.Instance, player.Instance) || existing.Area != player.Layout.Id)
        {
            var created = new PendingTalkScript(npcId, talk, talk.Row, player.Instance, player.Layout.Id, TalkDeferrableFlags(player, talk));
            PendingTalk534.AddOrUpdate(player, created);
            PersistPendingTalk534(player, created);
        }
        else if (existing.Talk is null)
        {
            existing.Talk = talk;
        }
    }

    public static async Task RunPendingTalk534(Player player, uint speakerNpcId)
    {
        var pending = GetOrRestorePendingTalk534(player);
        if (pending is null || pending.NpcId != speakerNpcId) return;
        PendingTalk534.Remove(player);
        RemovePersistedPendingTalk534(player, pending.Instance);
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, pending.Instance)
            || player.Layout.Id != pending.Area)
            return;
        await ReconcileDeferredTalk534Flags(player, [.. pending.DeferredEffective]);
        uint npcId = pending.NpcId;
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.GetValueOrDefault(npcId);
        var talk = pending.Talk ?? ResolveTalkRowForNpc(player, npcId, pending.TalkRow);
        if (npc is not null && talk is not null)
            await RunTalkWorldScript(player, npcId, npc, talk, deferred: true);
    }

    public static Task RunTalkWorldScript(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk) =>
        RunTalkWorldScript(player, npcId, npc, talk, deferred: false);

    public static async Task RunTalkWorldScript(Player player, uint npcId,
        SpawnedNpc npc, NpcCatalog.Talk talk, bool deferred)
    {
        if (!deferred && talk.Row == 534)
        {
            DeferTalkWorldScript(player, npcId, talk);
            return;
        }
        // Row 534's flag-driven transitions were applied together in RunPendingTalk534; do not send them twice.
        bool flagDriven534 = deferred && talk.Row == 534;
        if (!flagDriven534 && (talk.TransitionsSelf || talk.IncrementsCounter))
            await StepNpcTransition(player, npcId, npc, $"{talk.Option} (NPCTalk {talk.Row})");
        if (talk.StartsTimer && npc.Npc.Id == "Metadata/NPC/Act3/Fairgraves" && !ClientHasQuestFlag(player, "AudioEventFairgraves2Dead"))
        {
            // Fairgraves.ot Timer fires IncrementCounter(2) after 23.3 s if the player stays in The Docks without clicking Farewell.
            var instance = player.Instance;
            _ = Task.Run(async () =>
            {
                try
                {
                    await AreaDelay(player, 23.3);
                    if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)
                        || ClientHasQuestFlag(player, "AudioEventFairgraves2Dead")) return;
                    await SetQuestFlags(player, ["AudioEventFairgraves2Dead"]);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
        if (!flagDriven534)
            foreach (string type in talk.TransitionsTypes)
                await TransitionObjectsOfType(player, type, $"{npc.Npc.Name}: {talk.Option} (NPCTalk {talk.Row})");
        foreach (string itemId in talk.DropQuestItems)
            await DropQuestItem(player, itemId, (npc.X, npc.Y), $"{npc.Npc.Name} (NPCTalk {talk.Row})");
        if (talk.SetsMavenRegionFlag)
            await GameEvents.DispatchRulesetEvent(player, npcId, npc, talk, "set_maven_region_flag");
    }

    // An NPC's Transitionable one state further (no further than its last state).
    public static async Task StepNpcTransition(Player player, uint npcId, SpawnedNpc npc, string why)
    {
        int component = npc.Npc.Components?.ToList().IndexOf("Transitionable") ?? -1;
        if (component < 0) return;
        byte last = NpcTransitionStates(npc.Npc);
        if (npc.State >= last) return;
        npc.State++;
        await Private(player, () => SendWorldRecord(player, npcId, InstanceEntities.TransitionableUpdate(npcId, (byte)component, npc.State),
            $"0x02bc npc 0x{npcId:x} {npc.Npc.Name} transitions to state {npc.State} ({why})"));
    }

    // The NPC type's Transitionable num_states (object-types.json; 2 when the type does not say).
    public static byte NpcTransitionStates(NpcCatalog.Npc npc) => npc.TransitionStates is > 1 and var n ? n : (byte)2;

    // Every object of the type in this instance steps on: NPCs (their Transitionable), and what the quests manage
    // (QuestScriptObjects: quest transitions shown, quest objects' states).
    public static async Task TransitionObjectsOfType(Player player, string type, string why)
    {
        List<(uint Id, SpawnedNpc Npc)> npcs;
        lock (player.Npcs) npcs = [.. player.Npcs.Where(n => n.Value.Npc.Id == type).Select(n => (n.Key, n.Value))];
        foreach (var (id, npc) in npcs) await StepNpcTransition(player, id, npc, why);
        await TransitionQuestObjects(player, type, why);
    }

    // A script's Transition of a quest type: an area transition of that tile type that its quest flag still hides opens on
    // this instance (Dialla's 521 → AscentTransition, 535 → RaptureTransition; the row's own flag opens it for good,
    // Quests.ExitRule), and the quest objects the engine created of that type step on (QuestObjectTransition).
    public static async Task TransitionQuestObjects(Player player, string type, string why)
    {
        bool opened = false;
        foreach (var (id, transition) in player.Layout.AreaTransitions.Where(t => t.Transition.SourceType == type))
            opened |= player.Connection.ScriptShownTransitions.Add(id);
        if (opened) await UpdateShownTransitions(player, why);
        await QuestObjectTransition(player, type, why);
    }

    public static async Task ApplyQuestConversationStart(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk, bool applyRowRules)
    {
        if (talk.Row == 534) DeferTalkWorldScript(player, npcId, talk);
        if (TalkStartFlag(player, talk) is { } start) await SetQuestFlags(player, [start]);
        if (!applyRowRules && talk.StartLeagueFlag is int startLeague && GameEvents.UsesNpcLeagueFlags(player, npc.Npc))
        {
            bool has = player.Character.LeagueQuestFlags.Contains(startLeague);
            if (!has) await SetLeagueQuestFlags(player, [startLeague]);
        }
        if (applyRowRules && QuestsOf(player).OnTalkRow(talk.Row) is { Count: > 0 } byRow)
            await SetQuestFlags(player, byRow);
        await OnQuestTalk(player, npcId, npc, talk);
    }

    // A shortcut has no open talk to close. Let subscribers claim event-only rows before deciding
    // whether the caller should show the options. A handled event may open its own screen.
    static async Task<bool> RunShortcutEvents(NpcDialogue dialogue, SpawnedNpc npc, NpcCatalog.Talk talk,
        IReadOnlyList<string> events, IReadOnlyList<string> dialogs)
    {
        var player = dialogue.Player;
        uint npcId = dialogue.Id;
        bool handled = false;
        foreach (string ev in events)
        {
            if (!dialogue.Current()) return true;
            handled |= await GameEvents.DispatchRulesetEvent(player, npcId, npc, talk, ev);
        }

        List<string>? unhandledDialogs = null;
        foreach (string dialog in dialogs)
        {
            if (!dialogue.Current()) return true;
            if (await GameEvents.DispatchRulesetEvent(player, npcId, npc, talk, "maven_dialog:" + dialog))
                handled = true;
            else (unhandledDialogs ??= []).Add(dialog);
        }
        if (!handled) return false;
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return true;
            if (!player.InNpcTalk) player.TalkingTo = 0;
        }
        if (!await GameEvents.RunNpcTalkScript(player, npcId, npc, talk) && unhandledDialogs is not null)
            foreach (string dialog in unhandledDialogs)
                await SendMavenDialogAudio(player, npcId, npc, talk, dialog);
        return true;
    }

    static Task SendMavenDialogAudio(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk, string dialogId)
    {
        if (FindMavenDialogAudioRow(dialogId) is not int audioRow) return Task.CompletedTask;
        int speakerRow = Npcs.Find("Metadata/NPC/Epilogue/Maven")?.Row ?? npc.Npc.Row;
        return Send(player, InstanceNpcs.TextAudio(npcId, (ushort)speakerRow, (ushort)audioRow),
            $"0x01c7 SendMavenDialog({dialogId}) -> NPCTextAudio {audioRow} (NPCTalk {talk.Row})");
    }

    /// <summary>When a row's talk ends (C→S 0x85 after it, or at once for a row without text): its next page
    /// (DoNPCChat), or the end of the dialogue (FinishNPCChat) with the screen it opens or the area it moves to. True when
    /// the script decided what comes next (the option list does not come back).</summary>
    public static Task<bool> EndTalkScript(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk) =>
        EndTalkScript(NpcDialogue.Capture(player, npcId), npc, talk);

    static async Task<bool> EndTalkScript(NpcDialogue dialogue, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        var player = dialogue.Player;
        uint npcId = dialogue.Id;
        if (!dialogue.Current() || await BanditChoices.OpenVote(dialogue, npc, talk)) return true;
        if (!dialogue.Current()) return true;
        if (talk.NextChat is int next && Npcs.TalkOf(npc.Npc, next) is { } page)
        {
            int? leagueFlag = GameEvents.UsesNpcLeagueFlags(player, npc.Npc) ? page.FinishLeagueFlag : null;
            await dialogue.SendPage(page.Index, page.Row,
                $"0x0084 npc 0x{npcId:x} {npc.Npc.Name} talks on: NPCTalk row {page.Row} " +
                $"(index {page.Index}, DoNPCChat)",
                (page.FinishFlag, leagueFlag, EndsWithScript(page) ? page : null),
                start: () => ApplyQuestConversationStart(player, npcId, npc, page, applyRowRules: false));
            return true;
        }
        bool closes = talk.FinishesChat || talk.AreaTransition is not null || talk.OpenScreenRequest is not null
            || talk.OpenDescendancyScreen is not null || talk.GoToKingsmarch || talk.CreatesHideout;
        bool hasPostActions = talk.UnlocksHideout || talk.RulesetEvents.Count > 0 || talk.MavenDialogs.Count > 0
            || talk.ScriptTextAudios.Count > 0 || talk.PlayAnimations.Count > 0;
        if (!closes && !hasPostActions) return false;
        if (closes)
        {
            if (dialogue.TryClose() is not { } closed) return true;
            dialogue = closed;
            await closed.SendClose($"0x0084 object 0: {npc.Npc.Name}'s dialogue ends (FinishNPCChat, NPCTalk {talk.Row})");
            if (player.Closed || player.LeavingArea || player.PendingTransfer is not null) return true;
        }
        // Hand-ins finish work committed when the row began, even if another interaction has
        // taken the screen during the close. Travel and presentation still belong to the row.
        if (talk.GoToKingsmarch && !dialogue.Current()) return true;
        if (await GameEvents.RunNpcTalkScript(player, npcId, npc, talk)) return true;
        if (!dialogue.Current()) return true;
        if (talk.UnlocksHideout)
        {
            string claimArea = HideoutCatalog.ClaimForSpawnArea(player.Layout.Id)?.AreaId
                ?? HideoutCatalog.ClaimForClaimArea(player.Layout.Id)?.AreaId
                ?? HideoutCatalog.DefaultArea;
            await UnlockHideoutForPlayer(player, claimArea, $"{npc.Npc.Name}: {talk.Option}");
        }
        if (talk.CreatesHideout)
        {
            string? preferred = HideoutCatalog.ClaimForSpawnArea(player.Layout.Id)?.AreaId
                ?? HideoutCatalog.ClaimForClaimArea(player.Layout.Id)?.AreaId;
            await CreateHideoutForPlayer(player, preferred, $"{npc.Npc.Name}: {talk.Option}");
            return true;
        }
        foreach (string ev in talk.RulesetEvents)
        {
            if (string.Equals(ev, "create_hideout", StringComparison.OrdinalIgnoreCase))
            {
                string? preferred = HideoutCatalog.ClaimForSpawnArea(player.Layout.Id)?.AreaId
                    ?? HideoutCatalog.ClaimForClaimArea(player.Layout.Id)?.AreaId;
                await CreateHideoutForPlayer(player, preferred, $"{npc.Npc.Name}: {talk.Option}");
                return true;
            }
            await GameEvents.DispatchRulesetEvent(player, npcId, npc, talk, ev);
        }
        foreach (string dialogId in talk.MavenDialogs)
        {
            if (!await GameEvents.DispatchRulesetEvent(player, npcId, npc, talk, "maven_dialog:" + dialogId))
                await SendMavenDialogAudio(player, npcId, npc, talk, dialogId);
        }
        foreach (var (audioId, npcTypeId, _) in talk.ScriptTextAudios)
        {
            if (FindNpcTextAudioRow(audioId) is int audioRow)
            {
                int speakerRow = Npcs.Find(npcTypeId)?.Row ?? npc.Npc.Row;
                await Send(player, InstanceNpcs.TextAudio(npcId, (ushort)speakerRow, (ushort)audioRow),
                    $"0x01c7 SendTextAudio({audioId}, {npcTypeId}) -> NPCTextAudio {audioRow} (NPCTalk {talk.Row})");
            }
        }
        foreach (string clip in talk.PlayAnimations)
        {
            if (!await GameEvents.DispatchRulesetEvent(player, npcId, npc, talk, "play_animation:" + clip)
                && string.Equals(clip, "portal_out_01", StringComparison.OrdinalIgnoreCase))
                await StepNpcTransition(player, npcId, npc, $"PlayAnimation({clip}) (NPCTalk {talk.Row})");
        }
        if (talk.GoToKingsmarch)
        {
            // SettlersModule intercepts GoToKingsmarch via GameEvents.NpcTalkScript; if not loaded, do nothing.
            return true;
        }
        if (talk.OpenScreenRequest is var (screen, screenArg))
        {
            if (ScriptScreens.TryGetValue(screen, out byte kind))
            {
                if (kind == InstanceWaypoints.DescendancySelectUi)
                {
                    // The argument is a Descendancy.dat row: a Bloodline one opens only through its altar's unlock.
                    if (screenArg is > 0 and <= byte.MaxValue && Descendancies.Rows.Any(r => r.Index == screenArg))
                    {
                        if (DescendancyCatalog.IsBloodline((byte)screenArg)) await TryOpenBloodlineAltar(player, (byte)screenArg);
                        else await OpenDescendancySelector(player, (byte)screenArg);
                    }
                    else Console.WriteLine($"[gateway] {player.Connection.Remote} NPCTalk {talk.Row}: SendOpenScreen({screen}, {screenArg}) is not a Descendancy.dat row");
                }
                else
                    await Send(player, InstanceWaypoints.OpenUi(kind, screenArg),
                        $"0x007b open {screen} (arg {screenArg}, NPCTalk {talk.Row})", still: dialogue.Current);
            }
            else Console.WriteLine($"[gateway] {player.Connection.Remote} NPCTalk {talk.Row}: SendOpenScreen({screen}) is not mapped");
        }
        if (talk.OpenDescendancyScreen is { Length: > 0 } descId)
        {
            if (Descendancies.Find(descId) is { } desc)
            {
                if (DescendancyCatalog.IsBloodline(desc.Index))
                    await TryOpenBloodlineAltar(player, desc.Index);
                else
                    await OpenDescendancySelector(player, desc.Index);
            }
            else Console.WriteLine($"[gateway] {player.Connection.Remote} NPCTalk {talk.Row}: SendOpenDescendancySelectScreen({descId}) is not in Descendancy.dat");
        }
        if (talk.Script.Contains("GoToSanctumEntrance(", StringComparison.OrdinalIgnoreCase)
            && AreaTransitionCatalog.HashOf(WaypointCatalog.SanctumHub) is { } sanctumHash
            && player.Layout.Hash != sanctumHash)
        {
            await ChangeArea(player, new PendingTransfer(sanctumHash, 0, false, AtSpawn: true) { TransitionType = InstanceTransfer.TransitionWaypoint },
                $"{npc.Npc.Name}: {talk.Option} (GoToSanctumEntrance)");
            return true;
        }
        if (talk.AreaTransition is var (area, index, delay))
        {
            if (AreaTransitionCatalog.HashOf(area) is not { } hash)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} NPCTalk {talk.Row}: AreaTransitionTo({area}) is not in client.db's area_transitions");
                return true;
            }
            // The fade (Script2 FadeToBlack) is the client's; the move follows after the script's delay.
            if (delay > 0) await AreaDelay(player, Math.Min(delay, 5));
            bool useShoreEntrance = player.Layout.Id == KitavaActTen.Docks && area == KitavaActTen.Epilogue;
            await ChangeArea(player, new PendingTransfer(hash, 0, false, AtSpawn: !useShoreEntrance),
                $"{npc.Npc.Name}: {talk.Option} (AreaTransitionTo {area}, {index})");
        }
        return closes;
    }

    /// <summary>Unlocks a discoverable hideout template account-wide, sets <c>UnlockedHideouts</c> (LQF 3), and refreshes S→C 0x01f6.</summary>
    public static async Task<bool> UnlockHideoutForPlayer(Player player, string hideoutAreaId, string why)
    {
        if (HardcoreProgressBlocked(player) || HideoutCatalog.ByAreaId(hideoutAreaId) is not { } hideout) return false;
        bool hadUnlockedFlag = player.Character.LeagueQuestFlags.Contains(Quests.League.UnlockedHideouts);
        bool newlyUnlocked = UnlockAccountHideout(player, hideout.AreaId);
        if (!hadUnlockedFlag)
            await SetLeagueQuestFlags(player, [Quests.League.UnlockedHideouts]);
        if (player.Connection.PlayerSent && !player.Closed && !player.LeavingArea)
            await Send(player, InstanceMicrotransactions.HideoutUnlocks(AccountCampaignHideoutRows(player)),
                $"0x01f6 campaign hideout unlocked: {hideout.Name} ({why})");
        if (newlyUnlocked && player.Commands is not null)
            await player.Commands.Reply($"You have unlocked the {hideout.Name}!");
        Console.WriteLine($"[gateway] {CharacterName(player)} unlocked hideout {hideout.AreaId} ({why}, newly={newlyUnlocked})");
        return newlyUnlocked;
    }

    /// <summary>Creates the account's personal hideout (Helena <c>CreateHideout()</c> / <c>create_hideout</c>), sets LQF 3 &amp; 200,
    /// pushes the hideout key, and warps the player into their new hideout.</summary>
    public static async Task CreateHideoutForPlayer(Player player, string? preferredArea, string why,
        byte transitionType = InstanceTransfer.TransitionExit)
    {
        if (HardcoreProgressBlocked(player)) return;
        if (!string.IsNullOrWhiteSpace(preferredArea) && HideoutCatalog.ByAreaId(preferredArea) is not null)
            UnlockAccountHideout(player, preferredArea);
        string? area = CreateAccountHideout(player, preferredArea);
        if (area is null || HideoutCatalog.ByAreaId(area) is not { } hideout)
        {
            if (player.Commands is not null)
                await player.Commands.Reply("You have not unlocked a Hideout yet. Clear the Hideout in The Dread Thicket first.");
            return;
        }
        await SetLeagueQuestFlags(player, [Quests.League.UnlockedHideouts, Quests.League.HaveHideout]);
        if (player.Connection.PlayerSent && !player.Closed && !player.LeavingArea)
        {
            await Send(player, InstanceMicrotransactions.HideoutUnlocks(AccountCampaignHideoutRows(player)),
                $"0x01f6 campaign hideout unlocks ({why})");
            await SendWorldRecord(player, player.Id,
                InstanceEntities.PlayerHideoutsUpdate(player.Id, hideout.Hash16, GameEvents.ResolveGuildHideoutHash(player) ?? 0),
                $"0x02bc created personal hideout: {hideout.Name}");
        }
        Console.WriteLine($"[gateway] {CharacterName(player)} created hideout {hideout.AreaId} ({why})");
        await WarpToHideout(player, why, transitionType, allowAutoCreate: false);
    }

    // The quest objects the engine created of this type (Quests.ObjectRule) go to their last Transitionable state on this
    // instance (the Rapture Device, NPCTalk 534); their rule's own flag keeps that state on later visits.
    public static async Task QuestObjectTransition(Player player, string type, string why)
    {
        List<(uint Id, Quests.ObjectRule Rule, QuestObjectTypes.Info Info)> objects;
        lock (player.QuestObjects)
            objects = [.. player.QuestObjects.Where(o => o.Value.Rule.ObjectType == type)
                .Select(o => (o.Key, o.Value.Rule, o.Value.Info))];
        foreach (var (id, rule, info) in objects)
        {
            byte target = (byte)info.States;
            // Skip script-driven transitions when the flag pass already transitioned the object to its final state
            // (e.g. NPCTalk 1042 setting a7q7-DeliveredItems before ArakaaliTempleEntranceBlock DirtyTransition).
            if (QuestObjectTransitioned(player, rule)
                && (rule.TransitionedTo is null || rule.TransitionedTo >= target || rule.ThenFinalState))
                continue;
            if (GameServer.Core.Protocol.Instance.QuestObject.TransitionableIndex(info.Components) is int index and >= 0)
            {
                var trPacket = InstanceEntities.TransitionableUpdate(id, (byte)index, target);
                await Private(player, () => SendWorldRecord(player, id, trPacket,
                    $"0x02bc quest object 0x{id:x} {type.Split('/')[^1]} Transitionable → {target} ({why})"));
            }
        }
    }
}
