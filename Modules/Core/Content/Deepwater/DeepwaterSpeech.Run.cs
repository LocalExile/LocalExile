using GameServer.Core;

namespace GameServer.Modules.Deepwater;

// Valerie's lines of the run itself that DeepwaterSpeech did not send: a Voyage's arrival, and every later step into the
// dark (the first has its own line). Resolved by NPCTextAudio.Id like the rest.
internal static partial class DeepwaterSpeech
{
    static ushort[] ReachOceanFloorVoyage = [], EnterDrowningSubsequent = [];
    /// <summary>MiscCooldowns <c>Val_Drowning</c> (NPCTextAudio Cooldown 45 of both drowning lines), in seconds: the
    /// client gives these lines a cooldown, which a 0x1c7 from the server may not honour, so the server keeps it too.</summary>
    static double DrowningCooldown = 60;

    static void LoadRunLines()
    {
        var voyage = new List<ushort>();
        var drowning = new List<ushort>();
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            if (r.Index < 0 || r.Index > ushort.MaxValue || r.TextOrNull("Id") is not { } id) continue;
            if (id.StartsWith("Val_Wild_ReachOceanFloorVoyage_", StringComparison.Ordinal)) voyage.Add((ushort)r.Index);
            else if (id.StartsWith("Val_Wild_EnterDrowningAreaSubsequent_", StringComparison.Ordinal)) drowning.Add((ushort)r.Index);
        }
        (ReachOceanFloorVoyage, EnterDrowningSubsequent) = ([.. voyage], [.. drowning]);
        DrowningCooldown = 60;
        foreach (var r in ClientTables.TableOrEmpty("MiscCooldowns"))
            if (r.TextOrNull("Id") == "Val_Drowning" && r.IntOrNull("__col1") is int ms and > 0) DrowningCooldown = ms / 1000.0;
    }

    /// <summary>Valerie's greeting upon reaching the ocean floor in a Voyage (<c>Val_Wild_ReachOceanFloorVoyage_*</c>), as
    /// <see cref="EnterChart"/> does in a Chart; <paramref name="delayMs"/> holds it until the first lantern is in view.</summary>
    public static Task EnterVoyage(Player player, uint delayMs = 500) =>
        Say(player, Pick(player, ReachOceanFloorVoyage), "Val_Wild_ReachOceanFloorVoyage", delayMs: delayMs);

    /// <summary>The drowning lines' shared cooldown, in seconds (MiscCooldowns <c>Val_Drowning</c>, 60 s).</summary>
    public static double DrowningCooldownSeconds => DrowningCooldown;

    /// <summary>A later step out of the light (the first has <see cref="FirstDrowning"/>): a random
    /// <c>Val_Wild_EnterDrowningAreaSubsequent_*</c>. The caller keeps <see cref="DrowningCooldownSeconds"/>.</summary>
    public static Task EnterDrowningAgain(Player player) =>
        Say(player, Pick(player, EnterDrowningSubsequent), "Val_Wild_EnterDrowningAreaSubsequent");
}
