using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    const string Controller = "Heist.quest.negotiation";
    const string Vox = "Heist.quest.vox";
    const string ConversationKey = "Heist.quest.dialogue";
    sealed record Conversation(int Next, double At);

    // NPCTextAudio in script order. Durations are the supplied English Vorbis
    // granule counts divided by sample rate, rounded up to the next millisecond.
    // The two contracts share Kurai (NPC 476). Only the negotiation has a visible Vox.
    readonly record struct Cue(ushort Npc, ushort Length, byte Progress = 0);
    const ushort Kurai = 476, MeetingVic = 477, VicVoice = 468, VinnyVoice = 469;
    const int NegotiationStart = 6084, RescueStart = 6105, Hana = 6117;
    static readonly Cue[] Negotiation =
    [
        new(MeetingVic, 8711, 2), new(Kurai, 2049, 3), new(MeetingVic, 4901, 4), new(Kurai, 3846),
        new(MeetingVic, 2865), new(Kurai, 2573), new(MeetingVic, 24293), new(Kurai, 1338),
        new(MeetingVic, 11499, 5), new(Kurai, 1295), new(MeetingVic, 6486, 6), new(Kurai, 2954, 7),
        new(MeetingVic, 4974, 8), new(Kurai, 1715), new(MeetingVic, 6400, 9), new(Kurai, 8634),
        new(MeetingVic, 6059), new(Kurai, 3534), new(MeetingVic, 5451),
    ];
    static readonly Cue[] Rescue =
    [
        new(Kurai, 1812), new(VinnyVoice, 8000), new(VicVoice, 5500), new(VinnyVoice, 8793),
        new(Kurai, 1776), new(VinnyVoice, 12500), new(VicVoice, 7000), new(VinnyVoice, 11000),
        new(VicVoice, 10500), new(VinnyVoice, 8500), new(VicVoice, 3439), new(VinnyVoice, 6245),
        new(Kurai, 17808, 5), new(VicVoice, 21000), new(Kurai, 1819, 6), new(VinnyVoice, 16414),
        new(Kurai, 19264), new(VicVoice, 6000), new(VinnyVoice, 5131),
    ];

    static StateMachineData MeetingState(int value) => new([value], 0, ["meetingprogress"]);

    // Kurai2MeetingController owns the two speakers' gestures. The rescue
    // has no visible twins. Their taunts start en route, then wait for Hana.
    static async Task MeetingTick(Player p, Tracker tracker, HeistContractPlan plan, (int X, int Y) marker,
        bool close, bool alarm, HeistMissionController missions)
    {
        var instance = p.Instance;
        bool negotiating = plan.Quest?.Index == 31;
        var script = negotiating ? Negotiation : Rescue;
        int start = negotiating ? NegotiationStart : RescueStart;
        int arrival = negotiating ? start : Hana;
        double now = AreaTime(p);
        var scene = tracker.Dialogue;
        if (scene == null && instance.ContentState.TryGetValue(ConversationKey, out var saved))
            scene = tracker.Dialogue = JsonSerializer.Deserialize<Conversation>(saved);
        int row = scene?.Next ?? start;
        if (row == arrival && !close) return;
        if (close && row < arrival) row = arrival;

        uint id = HeistWingGuards.CompanionId(p, plan, 10);
        p.Area.Monsters.TryGetValue(id, out var kurai);
        uint controller = ObjectId(instance, Controller);
        Task Progress(int value) => controller == 0 ? Task.CompletedTask :
            SendWorldRecord(p, controller, InstanceEntities.StateMachineUpdate(controller, 2, MeetingState(value)),
                $"Heist meetingprogress={value}");
        Task Pose(int value) => kurai is not { Dead: false } ? Task.CompletedTask :
            SetMonsterStateAsync(p, id, kurai, negotiating ? "kurai2progress" : "kurai3progress", value);

        // The marker is still the objective. Listening to all the dialogue
        // must not trap a player in lockdown or force them to stand still.
        bool leaving = row > arrival && !PlayerWalk.InWalkUpRange(p.Walk.Position(now), marker, 36);
        bool finish = row >= arrival && (alarm || leaving);
        if (!finish && row != arrival && scene != null && now < scene.At) return;
        if (finish || row >= start + script.Length)
        {
            await Pose(negotiating ? 2 : 7);
            if (negotiating) await Progress(11);
            if (instance == p.Instance && !p.Closed && !p.LeavingArea && p.PlayerLife > 0)
                await Take(p, plan, missions);
            return;
        }

        var cue = script[row - start];
        // Save the next line before any sends. Re-entry and module reload
        // resume this instance's performance without replaying a prior cue.
        tracker.Dialogue = new(row + 1, now + cue.Length / 1000d);
        instance.ContentState[ConversationKey] = JsonSerializer.Serialize(tracker.Dialogue);
        if (row == arrival) await Pose(negotiating ? 1 : 4);
        if (cue.Progress != 0)
        {
            if (negotiating) await Progress(cue.Progress);
            else await Pose(cue.Progress);
        }
        uint speaker = cue.Npc switch { Kurai => id, MeetingVic => ObjectId(instance, Vox), _ => 0 };
        var packet = InstanceNpcs.TextAudio(speaker, cue.Npc, (ushort)row);
        foreach (var peer in p.Frames.Players())
            if (peer.Instance == instance && !peer.Closed && !peer.LeavingArea && peer.Connection.PlayerSent
                && HeistTrip.WingAt(peer)?.WingIndex == plan.WingIndex)
                await PlayerOf(peer).Send(packet, $"0x01c7 Kurai contract {plan.Quest?.Index} NPC {cue.Npc}, audio {row}");
    }
}
