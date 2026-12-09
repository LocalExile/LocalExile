using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition Ancient Kalguuran Text lore (<c>Metadata/MiscellaneousObjects/Expedition/ExpeditionJournalEntry</c>) and
/// Dannig's 35 lore turn-ins / replay dialogues:
/// <list type="bullet">
/// <item>Spawns <c>ExpeditionJournalEntry</c> objects placed in subterranean <c>.arm</c> <c>RoomObjects</c> with model
/// <c>Metadata/Terrain/Doodads/RuinedCity/VictarioNotebook.ao</c> and <c>Transitionable</c> state <c>1</c> (uncollected)
/// or <c>2</c> (collected, hiding targetable/render/minimap icon per <c>expeditionjournalentry.ot</c>).</item>
/// <item>Tracks <c>ControlZone</c> proximity (<see cref="ControlZoneRadius"/> cells) to set/clear the transient
/// <c>ExpeditionNearAncientLore</c> (<c>QuestFlags[2536]</c>) via <c>GameEvents.AreaQuestFlags</c>.</item>
/// <item>On click: transitions the journal entry to state <c>2</c>, grants the next unfound <c>Saga*Found</c> flag
/// (<c>QuestFlags[2501..2535]</c>) and <c>ExpeditionPickedUpAncientLore</c> (<c>QuestFlags[2542]</c>).</item>
/// <item>Supports Dannig's 35 turn-in rows (<c>NPCTalk 2750..2784</c>: clears <c>QF 2542</c>, grants <c>DannigSaga*Seen</c>
/// <c>QF 2420..2454</c>, plays <c>NPCTextAudio 11933..11967</c>) and 35 replay rows (<c>NPCTalk 2715..2749</c>).</item>
/// </list>
/// </summary>
public static class ExpeditionLore
{
    public const string JournalObjectType = "Metadata/MiscellaneousObjects/Expedition/ExpeditionJournalEntry";
    public const string JournalModelPath = "Metadata/Terrain/Doodads/RuinedCity/VictarioNotebook.ao";
    public const string NearLoreFlag = "ExpeditionNearAncientLore";           // QuestFlags row 2536
    public const string PickedUpLoreFlag = "ExpeditionPickedUpAncientLore";   // QuestFlags row 2542

    public const int FirstFoundFlagRow = 2501;   // 2501..2535 (35 Saga*Found)
    public const int FirstSeenFlagRow = 2420;    // 2420..2454 (35 DannigSaga*Seen)
    public const int FirstReplayTalkRow = 2715;  // 2715..2749 (35 replay Gossip rows)
    public const int FirstTurnInTalkRow = 2750;  // 2750..2784 (35 turn-in Gossip rows)
    public const int FirstAudioRow = 11933;      // 11933..11967 (35 NPCTextAudio rows)
    public const int LoreCount = 35;

    public const double ControlZoneRadius = 25.0;
    const double ProximityPollSeconds = 0.35;
    const double PartyShareRadius = 140.0;
    const int JournalReach = 2;
    const string SaveKey = "Expedition.lore.v1";

    static readonly string[] NearFlagArray = [NearLoreFlag];
    static readonly uint JournalTypeHash = InstanceEntities.ObjectTypeHash(JournalObjectType);

    public sealed record LoreEntry(
        int Index,
        int FoundFlagRow,
        string FoundFlagId,
        int SeenFlagRow,
        string SeenFlagId,
        int TurnInTalkRow,
        int ReplayTalkRow,
        int AudioRow,
        string Title);

    public sealed class JournalSpot
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public bool Collected { get; set; }
    }

    sealed class InstanceLoreState
    {
        [JsonIgnore] public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Built { get; set; }
        public List<JournalSpot> Spots { get; set; } = [];
    }

    sealed class PlayerLoreView
    {
        public readonly HashSet<uint> Shown = [];
        public bool NearLore;
        public double NextCheckAt;
    }

    static LoreEntry[] _entries = [];
    static Dictionary<int, LoreEntry> _byTurnInRow = [];
    static Dictionary<int, LoreEntry> _byReplayRow = [];
    static IReadOnlyList<string> _journalComponents = [];
    static int _journalTransitionIndex = -1;
    static volatile bool _dataLoaded;

    static readonly ConditionalWeakTable<InstanceState, InstanceLoreState> Instances = new();
    static readonly ConditionalWeakTable<Player, PlayerLoreView> Views = new();
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public static IReadOnlyList<LoreEntry> Entries => _entries;

    sealed class UnloadCleanup : IDisposable
    {
        public void Dispose()
        {
            Instances.Clear();
            Views.Clear();
        }
    }

    /// <summary>Loads the 35 Kalguuran saga flags, Dannig <c>NPCTalk</c> rows, and <c>ExpeditionJournalEntry</c> components from <c>client.db</c>.</summary>
    public static void LoadData()
    {
        var qfRows = ClientTables.TableOrEmpty("QuestFlags").ToArray();
        var talkRows = ClientTables.TableOrEmpty("NPCTalk").ToArray();

        var entries = new List<LoreEntry>(LoreCount);
        var byTurnIn = new Dictionary<int, LoreEntry>(LoreCount);
        var byReplay = new Dictionary<int, LoreEntry>(LoreCount);

        for (int i = 0; i < LoreCount; i++)
        {
            int foundRow = FirstFoundFlagRow + i;
            int seenRow = FirstSeenFlagRow + i;
            int turnInRow = FirstTurnInTalkRow + i;
            int replayRow = FirstReplayTalkRow + i;
            int audioRow = FirstAudioRow + i;

            string foundId = foundRow < qfRows.Length ? qfRows[foundRow].TextOrNull("Id") ?? "" : "";
            string seenId = seenRow < qfRows.Length ? qfRows[seenRow].TextOrNull("Id") ?? "" : "";
            string title = turnInRow < talkRows.Length
                ? talkRows[turnInRow].TextOrNull("DialogueOption") ?? $"Kalguuran Saga {i + 1}"
                : $"Kalguuran Saga {i + 1}";
            if (turnInRow < talkRows.Length && talkRows[turnInRow].Ints("NPCTextAudioKeys") is { Length: > 0 } audios)
                audioRow = audios[0];

            if (foundId.Length == 0 || seenId.Length == 0) continue;
            var entry = new LoreEntry(i, foundRow, foundId, seenRow, seenId, turnInRow, replayRow, audioRow, title);
            entries.Add(entry);
            byTurnIn[turnInRow] = entry;
            byReplay[replayRow] = entry;
        }

        IReadOnlyList<string> components = [];
        int transitionIdx = -1;
        foreach (var (type, row) in ObjectTypes.All())
        {
            if (!type.Equals(JournalObjectType, StringComparison.OrdinalIgnoreCase)) continue;
            components = ObjectTypes.Components(row);
            transitionIdx = QuestObject.TransitionableIndex(components);
            break;
        }

        _entries = [.. entries];
        _byTurnInRow = byTurnIn;
        _byReplayRow = byReplay;
        _journalComponents = components;
        _journalTransitionIndex = transitionIdx;
        _dataLoaded = true;
    }

    /// <summary>Registers Ancient Kalguuran Text spawning, proximity tracking, interaction, and Dannig turn-ins.</summary>
    public static void Register(IModuleContext module)
    {
        if (!_dataLoaded) LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new UnloadCleanup());
        GameEvents.AreaGenerated.Add(id, OnAreaGeneratedAsync);
        GameEvents.PlayerEntered.Add(id, OnPlayerEnteredAsync);
        GameEvents.PlayerLeaving.Add(id, OnPlayerLeavingAsync);
        GameEvents.AreaQuestFlags.Add(id, AreaQuestFlags);
        GameEvents.AreaTick.Add(id, TickFor);
        GameEvents.ObjectUse.Add(id, OnObjectUseAsync);
        GameEvents.NpcOption.Add(id, OnNpcOptionAsync);
    }

    /// <summary>Returns the next Kalguuran lore entry not yet found by the player, or null once all 35 are found.</summary>
    public static LoreEntry? NextUnfoundFor(Func<string, bool> hasFlag)
    {
        if (!_dataLoaded) LoadData();
        for (int i = 0; i < _entries.Length; i++)
            if (!hasFlag(_entries[i].FoundFlagId)) return _entries[i];
        return null;
    }

    /// <summary>Returns the lore entry matching a Dannig turn-in (<c>2750..2784</c>) or replay (<c>2715..2749</c>) <c>NPCTalk</c> row.</summary>
    public static bool TryResolveDannigTalk(int talkRow, out LoreEntry entry, out bool isTurnIn)
    {
        if (!_dataLoaded) LoadData();
        if (_byTurnInRow.TryGetValue(talkRow, out var turnIn))
        {
            entry = turnIn;
            isTurnIn = true;
            return true;
        }
        if (_byReplayRow.TryGetValue(talkRow, out var replay))
        {
            entry = replay;
            isTurnIn = false;
            return true;
        }
        entry = null!;
        isTurnIn = false;
        return false;
    }

    static bool IsLoreArea(Player player) =>
        ExpeditionLogbookRun.IsLogbookInstance(player)
        || player.Layout.Id.StartsWith("ExpeditionSubarea", StringComparison.OrdinalIgnoreCase);

    static InstanceLoreState? StateOf(Player player)
    {
        if (player.Instance is not { } instance || !IsLoreArea(player)) return null;
        if (Instances.TryGetValue(instance, out var existing)) return existing;
        return Instances.GetValue(instance, inst =>
        {
            if (inst.ContentState.TryGetValue(SaveKey, out string? saved))
            {
                try
                {
                    if (JsonSerializer.Deserialize<InstanceLoreState>(saved, Json) is { } restored)
                        return restored;
                }
                catch { }
            }
            return new InstanceLoreState();
        });
    }

    static void Save(Player player, InstanceLoreState state)
    {
        if (player.Instance is { } instance)
            instance.ContentState[SaveKey] = JsonSerializer.Serialize(state, Json);
    }

    static async Task OnAreaGeneratedAsync(Player player)
    {
        if (!IsLoreArea(player)) return;
        await EnsureBuiltAndPresentAsync(player);
    }

    static async Task OnPlayerEnteredAsync(Player player)
    {
        // Reset transient proximity on area entry without allocating per-player state outside lore areas.
        if (Views.TryGetValue(player, out var view))
        {
            view.Shown.Clear();
            view.NearLore = false;
            view.NextCheckAt = 0;
        }
        if (!IsLoreArea(player)) return;
        await EnsureBuiltAndPresentAsync(player);
    }

    static async Task OnPlayerLeavingAsync(Player player, string _)
    {
        if (Views.TryGetValue(player, out var view))
        {
            view.Shown.Clear();
            view.NearLore = false;
            view.NextCheckAt = 0;
        }
        if (!player.Closed && ClientHasQuestFlag(player, NearLoreFlag))
            await SetQuestFlags(player, NearFlagArray, on: false);
    }

    static async Task EnsureBuiltAndPresentAsync(Player player)
    {
        if (!_dataLoaded) LoadData();
        if (StateOf(player) is not { } state || player.Instance is not { } instance) return;
        if (_journalComponents.Count == 0 || !QuestObject.CanSerialize(_journalComponents)) return;

        JournalSpot[] snapshot;
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Built)
            {
                BuildSpotsLocked(player, instance, state);
                state.Built = true;
                Save(player, state);
            }
            snapshot = [.. state.Spots];
        }
        finally { state.Gate.Release(); }

        if (snapshot.Length == 0) return;
        await PresentSpotsAsync(player, snapshot);
    }

    static void BuildSpotsLocked(Player player, InstanceState instance, InstanceLoreState state)
    {
        var roomObjects = player.Layout.Level?.RoomObjects;
        if (roomObjects is null || roomObjects.Count == 0) return;

        var seenCoords = new HashSet<(int, int)>();
        foreach (var ro in roomObjects)
        {
            if (!ro.Type.Equals(JournalObjectType, StringComparison.OrdinalIgnoreCase)) continue;
            if (!seenCoords.Add((ro.X, ro.Y))) continue;
            state.Spots.Add(new JournalSpot
            {
                Id = instance.World.TakeObjectId(),
                X = ro.X,
                Y = ro.Y,
                Rotation = ro.Rotation,
                Collected = false,
            });
        }
        if (state.Spots.Count > 0)
            Console.WriteLine($"[expedition] lore: placed {state.Spots.Count} Ancient Kalguuran Text object(s) in {player.Layout.Id}");
    }

    static async Task PresentSpotsAsync(Player player, IReadOnlyList<JournalSpot> spots)
    {
        if (player.Closed || player.LeavingArea) return;
        var view = Views.GetOrCreateValue(player);
        foreach (var spot in spots)
        {
            if (spot.Id == 0 || !view.Shown.Add(spot.Id) || player.Area.Objects.Has(spot.Id)) continue;
            var obj = new QuestObject(spot.X, spot.Y, _journalComponents, spot.Rotation,
                Model: JournalModelPath,
                TransitionState: spot.Collected ? (byte)2 : (byte)1)
            {
                Awake = true,
                HideMinimapIcon = spot.Collected,
            };
            byte[] blob = InstanceEntities.CreateObject(spot.Id, JournalTypeHash, obj.Blob());
            await SendWorldCreate(player, spot.Id, () => blob,
                $"Ancient Kalguuran Text 0x{spot.Id:x} at ({spot.X}, {spot.Y})", wake: false, awaitBirth: false);
        }
    }

    /// <summary><c>GameEvents.AreaQuestFlags</c>: zero-allocation hot-path return of <c>ExpeditionNearAncientLore</c> while near an uncollected journal.</summary>
    static IReadOnlyList<string> AreaQuestFlags(Player player) =>
        IsLoreArea(player) && Views.TryGetValue(player, out var view) && view.NearLore ? NearFlagArray : [];

    static Func<Player, double, Task>? TickFor(Player player) =>
        IsLoreArea(player) ? StepProximityAsync : null;

    static async Task StepProximityAsync(Player player, double seconds)
    {
        if (player.Closed || player.LeavingArea || player.Paused) return;
        var view = Views.GetOrCreateValue(player);
        double now = AreaTime(player);
        if (now < view.NextCheckAt) return;
        view.NextCheckAt = now + ProximityPollSeconds;

        await UpdateProximityAsync(player, view, now);
    }

    static async Task UpdateProximityAsync(Player player, PlayerLoreView view, double now)
    {
        bool near = false;
        if (StateOf(player) is { } state && state.Spots.Count > 0)
        {
            var pos = player.Walk.Position(now);
            double r2 = ControlZoneRadius * ControlZoneRadius;
            for (int i = 0; i < state.Spots.Count; i++)
            {
                var spot = state.Spots[i];
                if (spot.Collected) continue;
                double dx = pos.X - spot.X, dy = pos.Y - spot.Y;
                if (dx * dx + dy * dy <= r2)
                {
                    near = true;
                    break;
                }
            }
        }
        if (near == view.NearLore) return;
        view.NearLore = near;
        await SendPlayerQuestFlags(player, $"0x02bc player quest flags ({NearLoreFlag}={(near ? 1 : 0)})");
    }

    static async Task<bool> OnObjectUseAsync(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!IsLoreArea(player) || StateOf(player) is not { } state) return false;
        JournalSpot? target = null;
        for (int i = 0; i < state.Spots.Count; i++)
            if (state.Spots[i].Id == use.TargetId) { target = state.Spots[i]; break; }
        if (target is null) return false;

        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, target.X, target.Y, JournalReach, out var walk))
            return true;

        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, target.X, target.Y,
                    use.SkillId, use.Sequence, use.Flags, targetObjectId: target.Id),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;

        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && PlayerWalk.InWalkUpRange(stop, (target.X, target.Y), JournalReach))
        {
            bool collectedNow = false;
            await state.Gate.WaitAsync();
            try
            {
                if (!target.Collected)
                {
                    target.Collected = true;
                    collectedNow = true;
                    Save(player, state);
                }
            }
            finally { state.Gate.Release(); }

            if (collectedNow)
                await CompleteLorePickupAsync(player, target);
        }

        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    static async Task CompleteLorePickupAsync(Player clicker, JournalSpot spot)
    {
        double now = AreaTime(clicker);
        var members = InGame.Keys.Where(c => ReferenceEquals(c.Instance, clicker.Instance)
            && !c.Closed && !c.LeavingArea && c.Connection.PlayerSent).ToArray();

        // Transitionable -> 2 triggers expeditionjournalentry.ot on_transition (disables targetable/render/minimap icon/highlight).
        if (_journalTransitionIndex >= 0)
        {
            byte[] update = InstanceEntities.TransitionableUpdate(spot.Id, (byte)_journalTransitionIndex, 2);
            await BroadcastWorldRecordAsync(clicker, members, spot.Id, update, $"Ancient Kalguuran Text 0x{spot.Id:x} collected");
        }

        foreach (var member in members)
        {
            if (member.Closed || member.LeavingArea) continue;
            if (!ReferenceEquals(member, clicker))
            {
                var mp = member.Walk.Position(now);
                double dx = mp.X - spot.X, dy = mp.Y - spot.Y;
                if (dx * dx + dy * dy > PartyShareRadius * PartyShareRadius) continue;
            }
            try
            {
                await GrantNextLoreToPlayerAsync(member);
                if (Views.TryGetValue(member, out var view))
                    await UpdateProximityAsync(member, view, now);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    static readonly ConditionalWeakTable<Player, SemaphoreSlim> GrantGates = new();

    /// <summary>Grants the next unfound Kalguuran saga flag (<c>2501..2535</c>) plus <c>ExpeditionPickedUpAncientLore</c> (<c>2542</c>).</summary>
    public static async Task<LoreEntry?> GrantNextLoreToPlayerAsync(Player player)
    {
        var gate = GrantGates.GetValue(player, static _ => new SemaphoreSlim(1, 1));
        LoreEntry? next;
        await gate.WaitAsync();
        try
        {
            next = NextUnfoundFor(f => ClientHasQuestFlag(player, f));
            if (next is not null)
                await SetQuestFlags(player, [next.FoundFlagId, PickedUpLoreFlag]);
        }
        finally { gate.Release(); }
        if (next is null)
        {
            await PlayerOf(player).Tell("You examine the Ancient Kalguuran Text. Dannig has already translated all of its passages.");
            return null;
        }
        await PlayerOf(player).Tell($"You recovered Ancient Kalguuran Text: \"{next.Title}\". Bring it to Dannig to translate.");
        Console.WriteLine($"[expedition] lore: {CharacterName(player)} found #{next.Index + 1}/35 ({next.FoundFlagId} - \"{next.Title}\")");
        return next;
    }

    /// <summary>Handles Dannig's 35 lore turn-ins (<c>NPCTalk 2750..2784</c>) and 35 replay rows (<c>NPCTalk 2715..2749</c>).</summary>
    static async Task<bool> OnNpcOptionAsync(NpcOption option)
    {
        if (!TryResolveDannigTalk(option.Row, out var entry, out bool isTurnIn)) return false;
        var player = option.Player;
        if (!ClientHasQuestFlag(player, entry.SeenFlagId))
            await SetQuestFlags(player, [entry.SeenFlagId]);
        if (isTurnIn && ClientHasQuestFlag(player, PickedUpLoreFlag))
            await SetQuestFlags(player, [PickedUpLoreFlag], on: false);
        await WorldOf(player).NpcSay(option.Npc, option.Option, option.Index, option.Row);
        return true;
    }

    static bool Framed(Player player) =>
        player.Area.Owned && player.Connection.WorldOutput.Started;

    static async Task BroadcastWorldRecordAsync(Player runner, Player[] members, uint objectId, byte[] packet, string note)
    {
        if (Framed(runner))
        {
            await SendWorldRecord(runner, objectId, packet, note);
            return;
        }
        foreach (var member in members)
            if (!member.Closed && !member.LeavingArea)
            {
                try { await SendWorldRecord(member, objectId, packet, note); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            }
    }
}
