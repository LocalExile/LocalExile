using GameServer.Modding;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// The Forbidden Sanctum as a LocalExile module: a floor's room run, the Resolve it carries, and the afflictions and
/// boons its rooms grant. The run itself is <see cref="SanctumEncounter"/>; this file only hooks it: the area entry,
/// leaving the area, the character's stats, and the SanctumHub entry. Core content (Sanctum is in the main game since
/// 3.22.0), so this sits in Modules/Core/Content/Sanctum/ and the leagues that want it list "Core/Content/Sanctum" in
/// their modules.json.
/// <para>
/// The module is on when a league lists it: there is no per-module world setting (no module in
/// <c>SystemSettings</c> carries a <c>*_content</c> switch). The pacts and the deferred rewards live on as
/// module constants in <see cref="SanctumTables"/> (on, the game's behaviour).
/// </para>
/// <para>
/// NO NATURAL ENCOUNTER, by the client's own tables: Sanctum is one of the four league-only rows the shared league
/// roll closes by name (client.db CoreLeagues row 22 Sanctum carries no LeagueChanceStat, only a ForcedSpawnStat),
/// so no area ever gets a Sanctum from entry. The way in is the SanctumHub entry: <see cref="EnterFromHub"/> starts
/// a run on the floor the player chose; the hub entry device and its protocol are not built here.
/// </para>
/// <para>
/// NO AREA HEADER ROW: the 3.29.3c Rulesets table has SanctumRules (row 133), SanctumAirlockRules (134) and
/// SanctumHubRules (142), and none of them is listed. A Rulesets row in the 0x1d header where nothing of the league is
/// placed crashes the client (ExpeditionEncounter.HeaderFor), and this module places no Sanctum room,
/// airlock or hub -- only the monsters of a run. Essence is the same shape.
/// </para>
/// <para>
/// NO DEV COMMANDS: nothing in this module starts a run from chat.
/// </para>
/// </summary>
public sealed class SanctumModule : IModule
{
    readonly SanctumEncounter _encounter = new();

    /// <summary>This module's game data, built in a fixed order when it loads: before the Gateway listens, as the
    /// Gateway's own (WorldLoader). Tests that use the module call it once.</summary>
    public static void LoadData()
    {
        SanctumTables.LoadGameData();
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        if (!SanctumTables.ReadSwitch("sanctum_content")) return;
        LoadData();
        string id = module.Manifest.Id;

        GameEvents.AreaGenerated.Add(id, conn => _encounter.OnAreaGenerated(PlayerOf(conn)));
        GameEvents.PlayerLeaving.Add(id, (conn, _) => _encounter.End(PlayerOf(conn)));
        GameEvents.PlayerStatSources.Add(id, (conn, sources) => _encounter.PlayerStatSources(PlayerOf(conn), sources));
    }

    /// <summary>The SanctumHub-to-floor entry point: the hub entry device will call this with the floor the player
    /// chose. Until the device and its protocol exist it starts a run where the player stands; the transfer into
    /// the floor area is not built here.</summary>
    public Task EnterFromHub(IPlayer player, Action<string>? note, string? floor = null) =>
        _encounter.Start(player, note, floor);
}
