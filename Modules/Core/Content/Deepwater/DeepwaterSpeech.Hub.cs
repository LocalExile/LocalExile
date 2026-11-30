using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Deepwater;

// The Sovereign's voice lines the server sends (S→C 0x01c7): Valerie's Voyage start, Vesper's craft, embarking and
// below-deck lines, and the crafting tutorial's callout. Who plays what (settled from the data, 2026-11-29):
// - NPCTalk Script2 runs in the client: it holds only client script calls (PlayInterlude, SetGlobalAudioParam, MakeBeam,
//   FadeToBlack, PlayTextAudio with an NPC path, the forms .ot client blocks use), and the Gateway's AreaTransitionTo rows
//   already leave Script2's FadeToBlack to the client. So the WildEnd lines (3926, 3932, 3935, 3964, 3972),
//   Vesper_OpenCraftMenu (3910), Vesper_PostOnVelkaFound_Wild and its beam (3911) and the interludes are not sent here.
// - The client executable names Val_Wild_PlaceChart_Random, Val_Wild_PlaceChartBoss_Random,
//   Val_AllflameQuest_Wild_PickCraft, Val_Wild_ChartSuccess/ChartFail/VoyageSuccess_Random and Val_Wild_Tut_PlayerReturns:
//   it picks those itself, so they are never sent.
// - VesperCallout_Full, ValVesperCallout and weak_dialogue are client Functions the server calls (0x285, as
//   FirstWildCallout, ChartCallout, ClimbInCallout and the lantern's: DeepwaterClientCalls); the client picks their lines.
//   The server sends their lines itself only when a call cannot go out. The rest below are named nowhere in the client,
//   so the server sends them. Their moments are the module's reading (G).
// A "_Random" row is one of its pool (it has a recording of its own); the server picks among the pool's rows, as the client
// does for the calls above.
internal static partial class DeepwaterSpeech
{
    sealed record HubLines(
        Dictionary<int, ushort[]> Pools,
        ushort[] ActivateVoyage,
        ushort[] VesperEmbarking,
        ushort[] VesperEnterBelow,
        ushort[] VesperWeakEnterBelow,
        ushort[] VesperWeakCraft,
        ushort[] VesperGenericCraft,
        ushort? TutApproachVesper,
        Dictionary<int, (int Row, int Weight)[]> CraftByClass);

    static HubLines Hub = new([], [], [], [], [], [], [], null, []);

    /// <summary>The pool a row belongs to: "X_Random" and "X_&lt;n&gt;" share the base "X_"; null for a single line.</summary>
    static string? PoolBase(string id)
    {
        int i = id.LastIndexOf('_');
        if (i <= 0 || i == id.Length - 1) return null;
        var tail = id.AsSpan(i + 1);
        if (tail.SequenceEqual("Random")) return id[..(i + 1)];
        foreach (char c in tail) if (!char.IsAsciiDigit(c)) return null;
        return id[..(i + 1)];
    }

    static void LoadHubLines()
    {
        var byBase = new Dictionary<string, List<ushort>>(StringComparer.Ordinal);
        var baseOf = new Dictionary<int, string>();
        var byId = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            if (r.Index < 0 || r.Index > ushort.MaxValue) continue;
            string? id = r.TextOrNull("Id");
            if (string.IsNullOrEmpty(id) || !(id.StartsWith("Vesper_", StringComparison.Ordinal) || id.StartsWith("Val_", StringComparison.Ordinal))) continue;
            ushort row = (ushort)r.Index;
            byId.TryAdd(id, row);
            if (PoolBase(id) is not { } b) continue;
            if (!byBase.TryGetValue(b, out var list)) byBase[b] = list = [];
            list.Add(row);
            baseOf[row] = b;
        }
        var pools = new Dictionary<int, ushort[]>();
        var arrays = byBase.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal);
        foreach (var (row, b) in baseOf) pools[row] = arrays[b];
        ushort[] Pool(string b) => arrays.GetValueOrDefault(b) ?? [];

        var byClass = new Dictionary<int, (int Row, int Weight)[]>();
        foreach (var r in ClientTables.TableOrEmpty("DeepwaterCraftingDialogueByClass"))
        {
            if (r.IntOrNull("ItemClass") is not int cls || r.IsNull("NPCDialogue")) continue;
            var rows = r.Ints("NPCDialogue").ToArray();
            var weights = r.IsNull("DialogueWeighting") ? [] : r.Ints("DialogueWeighting").ToArray();
            byClass[cls] = [.. rows.Select((row, i) => (row, i < weights.Length ? Math.Max(0, weights[i]) : 100))];
        }

        Hub = new(
            pools,
            ActivateVoyage: Pool("Val_Wild_BathosphereActivateVoyage_"),
            VesperEmbarking: Pool("Vesper_OnEmbarkingChart_"),
            VesperEnterBelow: Pool("Vesper_EnterBelowDecks_"),
            VesperWeakEnterBelow: Pool("Vesper_Weak_EnterBelowdecks_"),
            VesperWeakCraft: Pool("Vesper_Weak_CraftingGeneric_"),
            VesperGenericCraft: Pool("Vesper_GenericCrafting_"),
            TutApproachVesper: byId.TryGetValue("Val_Wild_Tut_ApproachVesper", out ushort approach) ? approach : null,
            CraftByClass: byClass);
    }

    static Task SayAs(Player player, int npcRow, ushort? row, string label, uint objectId = 0, uint delayMs = 0)
    {
        if (row is not ushort r || player.Closed || player.LeavingArea) return Task.CompletedTask;
        return PlayerOf(player).Send(
            InstanceNpcs.TextAudio(objectId, (ushort)npcRow, r, delayMs),
            $"0x01c7 {label} (NPCTextAudio {r}{(delayMs > 0 ? $", +{delayMs}ms" : "")})");
    }

    /// <summary>One row of the pool <paramref name="row"/> belongs to (the row itself for a single line).</summary>
    static ushort? PickPoolOf(Player player, int row) =>
        Hub.Pools.TryGetValue(row, out var pool) ? Pick(player, pool) : row is >= 0 and <= ushort.MaxValue ? (ushort)row : null;

    /// <summary>Valerie as a Voyage's Bathysphere opens ("Vesper? Load 'em up!"), as ClimbInCallout is for a Chart.</summary>
    public static Task VoyageActivate(Player player) =>
        Say(player, Pick(player, Hub.ActivateVoyage), "Val_Wild_BathosphereActivateVoyage");

    /// <summary>Vesper's word as a run is embarked on, once he is awake ("Good luck down there."), after Valerie's line.</summary>
    public static Task VesperEmbarking(Player player, uint vesperId, uint delayMs) =>
        SayAs(player, DeepwaterProgression.VesperCraftingRow, Pick(player, Hub.VesperEmbarking), "Vesper Vesper_OnEmbarkingChart", vesperId, delayMs);

    /// <summary>Vesper's greeting below deck once awake: VesperCrafting.ot's client Function <c>VesperCallout_Full</c> (a
    /// random Vesper_EnterBelowDecks line), else the server's pick.</summary>
    public static async Task VesperEnterBelowDecks(Player player, uint vesperId)
    {
        if (await DeepwaterClientCalls.CallPrivately(player, vesperId, DeepwaterProgression.VesperCrafting, "VesperCallout_Full", "Vesper")) return;
        await SayAs(player, DeepwaterProgression.VesperCraftingRow, Pick(player, Hub.VesperEnterBelow), "Vesper Vesper_EnterBelowDecks", vesperId);
    }

    /// <summary>The crafting tutorial's callout below deck: ValerieBelowDeckCraftingTutorial.ot's client Function
    /// <c>ValVesperCallout</c> on her (the dormant Vesper's weak line through globals.vespercrafting, and Valerie's answer
    /// queued 2 s later), else the same from the server.</summary>
    public static async Task ValVesperCallout(Player player, uint vesperId, uint valerieId)
    {
        if (await DeepwaterClientCalls.CallPrivately(player, valerieId, DeepwaterProgression.ValerieCraftingTutorial, "ValVesperCallout", "Valerie")) return;
        await SayAs(player, DeepwaterProgression.VesperCraftingRow, Pick(player, Hub.VesperWeakEnterBelow), "Vesper Vesper_Weak_EnterBelowdecks", vesperId);
        await Say(player, Hub.TutApproachVesper, "Val_Wild_Tut_ApproachVesper", valerieId, delayMs: 2000);
    }

    /// <summary>Vesper's line on a craft: the currency's own (DeepwaterCraftingCurrencies.NPCAudio), else a weighted pick
    /// of the target's item class lines (DeepwaterCraftingDialogueByClass: the generic and the class's own), else the
    /// generic ones; before he is awake his weak line (VesperCrafting.ot's client Function <c>weak_dialogue</c>, called
    /// after <paramref name="delayMs"/>). G: the selection rule.</summary>
    public static Task VesperCraft(Player player, uint vesperId, int? currencyLine, int? itemClass, bool awake, uint delayMs)
    {
        if (!awake) return VesperWeakCraft(player, vesperId, delayMs);
        ushort? row = null;
        if (currencyLine is int own and >= 0) row = PickPoolOf(player, own);
        else if (itemClass is int cls && Hub.CraftByClass.TryGetValue(cls, out var lines) && lines.Length > 0)
        {
            int total = 0;
            foreach (var (_, w) in lines) total += w;
            int roll = total > 0 ? AreaRng(player).Next(total) : 0;
            foreach (var (line, w) in lines)
            {
                if (roll < w || total == 0) { row = PickPoolOf(player, line); break; }
                roll -= w;
            }
        }
        row ??= Pick(player, Hub.VesperGenericCraft);
        return SayAs(player, DeepwaterProgression.VesperCraftingRow, row, "Vesper's craft line", vesperId, delayMs);
    }

    // The dormant Vesper's craft line: weak_dialogue once the delay has passed (the call has none of its own), off the
    // caller's path; the server's pick, delayed by the client, when the function cannot be called.
    static Task VesperWeakCraft(Player player, uint vesperId, uint delayMs)
    {
        if (!DeepwaterClientCalls.Has(DeepwaterProgression.VesperCrafting, "weak_dialogue") || vesperId == 0)
            return SayAs(player, DeepwaterProgression.VesperCraftingRow, Pick(player, Hub.VesperWeakCraft), "Vesper Vesper_Weak_CraftingGeneric", vesperId, delayMs);
        var instance = player.Instance;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await AreaDelay(player, delayMs / 1000.0);
                if (player.Closed || player.LeavingArea || player.Instance != instance) return;
                await DeepwaterClientCalls.CallPrivately(player, vesperId, DeepwaterProgression.VesperCrafting, "weak_dialogue", "Vesper");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
        return Task.CompletedTask;
    }
}
