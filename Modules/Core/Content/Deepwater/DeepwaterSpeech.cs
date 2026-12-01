using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Deepwater;

/// <summary>Valerie's tutorial and encounter voice lines (<c>S→C 0x01c7</c> <see cref="InstanceNpcs.TextAudio"/>),
/// resolved by <c>NPCTextAudio.Id</c> from <c>client.db</c> at load time so row numbers never drift across client builds.</summary>
internal static partial class DeepwaterSpeech
{
    sealed record Lines(
        ushort? IntroCallout,
        ushort? TutAfterChartOne,
        ushort? TutAfterChartTwo,
        ushort? TutAfterChartPlaced,
        ushort? TutEnterUnderseaOne,
        ushort? TutLanternPlaced,
        ushort? TutLanternLanded,
        ushort? TutSecondLanternLanded,
        ushort? TutThirdLanternLanded,
        ushort? TutLanternsShrinking,
        ushort? TutPlayerDrowns,
        ushort? EnterDrowningFirst,
        ushort[] ActivateChart,
        ushort[] ReachOceanFloor,
        ushort[] PlaceLantern,
        ushort[] LanternsShrinking);

    static Lines Data = new(null, null, null, null, null, null, null, null, null, null, null, null, [], [], [], []);

    public static void LoadGameData()
    {
        var byId = new Dictionary<string, ushort>(StringComparer.Ordinal);
        var activateChart = new List<ushort>();
        var reachOceanFloor = new List<ushort>();
        var placeLantern = new List<ushort>();
        var shrinking = new List<ushort>();

        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            if (r.Index < 0 || r.Index > ushort.MaxValue) continue;
            string? id = r.TextOrNull("Id");
            if (string.IsNullOrEmpty(id) || !id.StartsWith("Val_Wild_", StringComparison.Ordinal)) continue;
            ushort row = (ushort)r.Index;
            byId.TryAdd(id, row);
            if (id.StartsWith("Val_Wild_BathosphereActivateChart_", StringComparison.Ordinal)) activateChart.Add(row);
            else if (id.StartsWith("Val_Wild_ReachOceanFloorChart_", StringComparison.Ordinal)) reachOceanFloor.Add(row);
            else if (id.StartsWith("Val_Wild_PlaceLantern_", StringComparison.Ordinal)) placeLantern.Add(row);
            else if (id.StartsWith("Val_Wild_LanternsShrinking_", StringComparison.Ordinal)) shrinking.Add(row);
        }

        ushort? Get(string id) => byId.TryGetValue(id, out ushort row) ? row : null;
        Data = new(
            IntroCallout: Get("Val_Wild_IntroCallout"),
            TutAfterChartOne: Get("Val_Wild_Tut_AfterChartOne"),
            TutAfterChartTwo: Get("Val_Wild_Tut_AfterChartTwo"),
            TutAfterChartPlaced: Get("Val_Wild_Tut_AfterChartPlaced"),
            TutEnterUnderseaOne: Get("Val_Wild_Tut_EnterUnderseaFirstOne"),
            TutLanternPlaced: Get("Val_Wild_Tut_LanternPlaced"),
            TutLanternLanded: Get("Val_Wild_Tut_LanternLanded"),
            TutSecondLanternLanded: Get("Val_Wild_Tut_SecondLanternLanded"),
            TutThirdLanternLanded: Get("Val_Wild_Tut_ThirdLanternLanded"),
            TutLanternsShrinking: Get("Val_Wild_Tut_LanternsShrinking"),
            TutPlayerDrowns: Get("Val_Wild_Tut_PlayerDrowns"),
            EnterDrowningFirst: Get("Val_Wild_EnterDrowningAreaFirst"),
            ActivateChart: [.. activateChart],
            ReachOceanFloor: [.. reachOceanFloor],
            PlaceLantern: [.. placeLantern],
            LanternsShrinking: [.. shrinking]);
        LoadHubLines();
        LoadRunLines();
    }

    static bool Tutorial(Player player) =>
        !player.Character.LeagueQuestFlags.Contains(DeepwaterConstants.FirstChartLeagueFlag);

    static Task Say(Player player, ushort? row, string label, uint objectId = 0, uint delayMs = 0)
    {
        if (row is not ushort r || player.Closed || player.LeavingArea) return Task.CompletedTask;
        return PlayerOf(player).Send(
            InstanceNpcs.TextAudio(objectId, DeepwaterProgression.ValerieTutorialRow, r, delayMs),
            $"0x01c7 Valerie {label} (NPCTextAudio {r}{(delayMs > 0 ? $", +{delayMs}ms" : "")})");
    }

    static ushort? Pick(Player player, ushort[] pool) =>
        pool.Length == 0 ? null : pool[AreaRng(player).Next(pool.Length)];

    /// <summary>Coast proximity greeting: ValerieTutorial.ot's client Function <c>FirstWildCallout</c> on the Coast's
    /// Valerie with the player as <c>arg1</c> (it turns her to the player and plays Val_Wild_IntroCallout); without it the
    /// server's facing and line.</summary>
    public static async Task CoastIntro(Player player, uint valerieId)
    {
        if (await DeepwaterClientCalls.CallPrivately(player, valerieId, DeepwaterProgression.ValerieTutorial, "FirstWildCallout",
                "Valerie", FunctionArg.Objects(player.Id))) return;
        await DeepwaterProgression.FacePlayer(player, valerieId);
        await Say(player, Data.IntroCallout, "Val_Wild_IntroCallout", valerieId);
    }

    /// <summary>Valerie's <c>NPCTalk#3930</c> <c>CallOnClient( ChartCallout, triggerer )</c> after handing over the tutorial
    /// chart, on the deck's Valerie (the function plays Val_Wild_Tut_AfterChartOne; without it the server's line), then
    /// Val_Wild_Tut_AfterChartTwo 4.5 s later, which nothing in the client plays (G: the module's reading).</summary>
    public static async Task ChartCallout(Player player)
    {
        var (valerie, type) = DeepwaterProgression.DeckValerie(player);
        if (type is null || !await DeepwaterClientCalls.CallPrivately(player, valerie, type, "ChartCallout", "Valerie",
                FunctionArg.Objects(player.Id)))
            await Say(player, Data.TutAfterChartOne, "Val_Wild_Tut_AfterChartOne");
        await Say(player, Data.TutAfterChartTwo, "Val_Wild_Tut_AfterChartTwo", delayMs: 4500);
    }

    /// <summary>Valerie's <c>ClimbInCallout</c> when a Chart's Bathysphere activates: the client Function on the deck's
    /// ValerieTutorial or Valerie (it picks Val_Wild_Tut_AfterChartPlaced before DeepwaterFirstChartCharted, a random
    /// Val_Wild_BathosphereActivateChart line after, as <see cref="Tutorial"/> does); the server's line for the other
    /// variants.</summary>
    public static async Task ClimbInCallout(Player player)
    {
        var (valerie, type) = DeepwaterProgression.DeckValerie(player);
        if (type is DeepwaterProgression.ValerieTutorial or DeepwaterProgression.Valerie
            && await DeepwaterClientCalls.CallPrivately(player, valerie, type, "ClimbInCallout", "Valerie")) return;
        await (Tutorial(player)
            ? Say(player, Data.TutAfterChartPlaced, "Val_Wild_Tut_AfterChartPlaced")
            : Say(player, Pick(player, Data.ActivateChart), "Val_Wild_BathosphereActivateChart"));
    }

    /// <summary>Valerie's greeting upon reaching the ocean floor in a Chart.</summary>
    public static Task EnterChart(Player player, uint delayMs = 500) => Tutorial(player)
        ? Say(player, Data.TutEnterUnderseaOne, "Val_Wild_Tut_EnterUnderseaFirstOne", delayMs: delayMs)
        : Say(player, Pick(player, Data.ReachOceanFloor), "Val_Wild_ReachOceanFloorChart", delayMs: delayMs);

    /// <summary>Valerie's callouts when lanterns are placed during a Chart or Voyage: lantern.ot's client Functions on the
    /// lantern just placed (<c>LanternDialogueFirst</c> / <c>Second</c> / <c>Third</c> in the tutorial,
    /// <c>LanternDialogueSubsequent</c>, which picks its line itself, after it, for the first and one in four of the
    /// others, G); without them the same lines with lantern.ot's delays from the server.</summary>
    public static async Task LanternPlaced(Player player, int placed, uint lanternId)
    {
        bool tutorial = Tutorial(player);
        string? function = tutorial
            ? placed switch { 1 => "LanternDialogueFirst", 2 => "LanternDialogueSecond", 3 => "LanternDialogueThird", _ => null }
            : placed == 1 || AreaRng(player).Next(4) == 0 ? "LanternDialogueSubsequent" : null;
        if (function is null
            || await DeepwaterClientCalls.CallPrivately(player, lanternId, DeepwaterConstants.Lantern, function, "Allflame lantern")) return;
        if (tutorial)
        {
            switch (placed)
            {
                case 1:
                    await Say(player, Data.TutLanternPlaced, "Val_Wild_Tut_LanternPlaced");
                    await Say(player, Data.TutLanternLanded, "Val_Wild_Tut_LanternLanded", delayMs: 2500);
                    break;
                case 2:
                    await Say(player, Data.TutSecondLanternLanded, "Val_Wild_Tut_SecondLanternLanded", delayMs: 800);
                    break;
                case 3:
                    await Say(player, Data.TutThirdLanternLanded, "Val_Wild_Tut_ThirdLanternLanded", delayMs: 800);
                    break;
            }
            return;
        }
        await Say(player, Pick(player, Data.PlaceLantern), "Val_Wild_PlaceLantern");
    }

    /// <summary>Valerie's warning when the lanterns start collapsing (a Chart's last lantern, a Voyage's Bathysphere
    /// call): lantern.ot's client Function <c>LanternShrinkDialogue</c> (tutorial) or <c>LanternShrinkDialogueSubsequent</c>
    /// (random line, picked by the client) on one of the run's lanterns, both 0.5 s later; without them the same lines from
    /// the server with that delay.</summary>
    public static async Task LanternsShrinking(Player player, DeepwaterRun run)
    {
        bool tutorial = Tutorial(player);
        uint lantern;
        lock (run.Gate) lantern = run.Lanterns.Count > 0 ? run.Lanterns[^1].Id : 0;
        if (await DeepwaterClientCalls.CallPrivately(player, lantern, DeepwaterConstants.Lantern,
                tutorial ? "LanternShrinkDialogue" : "LanternShrinkDialogueSubsequent", "Allflame lantern")) return;
        await (tutorial
            ? Say(player, Data.TutLanternsShrinking, "Val_Wild_Tut_LanternsShrinking", delayMs: 500)
            : Say(player, Pick(player, Data.LanternsShrinking), "Val_Wild_LanternsShrinking", delayMs: 500));
    }

    /// <summary>Valerie's first-time warning when stepping out of lantern light.</summary>
    public static Task FirstDrowning(Player player) =>
        Say(player, Data.EnterDrowningFirst, "Val_Wild_EnterDrowningAreaFirst");

    /// <summary>Valerie's tutorial line when the player drowns.</summary>
    public static Task PlayerDrowned(Player player) => Tutorial(player)
        ? Say(player, Data.TutPlayerDrowns, "Val_Wild_Tut_PlayerDrowns")
        : Task.CompletedTask;
}
