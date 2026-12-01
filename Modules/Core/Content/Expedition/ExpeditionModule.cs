using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Expedition;

/// <summary>
/// Expedition: an area that rolls the encounter (WorldAreaLeagueChances, CoreLeagues row 21) is played with the
/// ExpeditionPlugin terrain plugin, so the client's generation and the Gateway's place the encounter room; its detonator,
/// the faction's markers and remnants, the explosives the map owner places, the chain of blasts that digs the markers up,
/// the dug monsters and the faction's chests follow the official captures (<see cref="ExpeditionEncounter"/>). The encounter
/// belongs to the area instance.
/// </summary>
public sealed class ExpeditionModule : IModule
{
    /// <summary>This module's game data, built when it loads.</summary>
    public static void LoadData() { ExpeditionTables.LoadGameData(); ExpeditionLogbooks.LoadData(); }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        var encounter = new ExpeditionEncounter();
        module.Lifetime.Own(encounter);
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        string id = module.Manifest.Id;
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith("Metadata/NPC/League/Expedition/", StringComparison.Ordinal)
            || npc.Id.StartsWith("Metadata/Monsters/LeagueExpedition/NPC/", StringComparison.Ordinal)));
        GameEvents.MapOpening.Add(id, Opening);
        InstanceEvents.TerrainPluginStates.Add(id, PlanTerrain);
        // ExpeditionRules in the area header (0x1d), as the official lists it, so the client has it on area entry.
        GameEvents.AreaRuleset.Add(id, encounter.HeaderRuleset);
        // The entry records go out with the area entry list, before 0x21, as the official entry sends its first four row-116 records (00 state, 04 dirt, 03 summary, 08 box).
        GameEvents.BeforeEnterMessages.Add(id, encounter.EntryRecords);
        // The client places explosives only with IsMapOwner: the owner of the instance has it in this area.
        GameEvents.AreaQuestFlags.Add(id, encounter.QuestFlags);
        GameEvents.AreaGenerated.Add(id, player => encounter.OnAreaGenerated(module.Log, player));
        GameEvents.PlayerEntered.Add(id, player => encounter.OnPlayerEntered(module.Log, player));
        GameEvents.PlayerLeaving.Add(id, (player, why) => encounter.OnPlayerLeaving(module.Log, player, why));
        GameEvents.AreaTick.Add(id, encounter.TickFor);
        GameEvents.Kill.Add(id, encounter.OnKill);
        GameEvents.Drops.Add(id, encounter.Drops);
        GameEvents.GroundItemPreparing.Add(id, ExpeditionLogbooks.Prepare);
        GameEvents.ObjectUse.Add(id, encounter.OnUse);
        GameEvents.ChestsOpened.Add(id, encounter.OpenNear);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, encounter.RulesetAction);
    }

    public static void Opening(MapOpening request)
    {
        if (!request.Campaign && request.Opening is { } opening && opening.Area.UsesAtlas
            && MapDevices.IsRandomLeagueMapArea(opening.Area.Hash16)
            && ExpeditionTables.PluginId is not null && ExpeditionTables.RulesetRow is not null && ExpeditionLogbooks.Ready) request.HandledContent.Add("Expedition");
    }

    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request) =>
        ExpeditionTables.AreaId(request.Area) is { } area
            && AllowsRandomLeagueEncounters(request.Area, area, request.Map)
            ? ExpeditionEncounter.PluginStates(area, Random.Shared, request.AreaStats, request.HardMode) : null;
}
