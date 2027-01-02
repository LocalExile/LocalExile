using GameServer.Modding;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Incursion;

/// <summary>
/// Incursion: Alva's incursions in the maps whose Atlas passives or mods give her master mission, and the character's
/// Temple of Atzoatl plan they build. The encounter is <see cref="IncursionEncounter"/>, one per area instance; this file
/// hooks it: a new instance's population (the roll and the spots), a player's entry, the tick (the reveal and the
/// timer), Alva's dialogue option, a click on her portal or a cursed treasure, and the kills.
/// </summary>
public sealed class IncursionModule : IModule
{
    const string AlvaNpc = "Metadata/NPC/League/Incursion/TreasureHunter";
    internal const int LqfFirstIncursionComplete = 606;
    static readonly TownNpcs.Town BridgeEncampment = TownWith(0x2a6d, new TownNpcs.Line(AlvaNpc, 55, 399, 0.694289f));
    static readonly TownNpcs.Town Oriath = TownWith(0xf580, new TownNpcs.Line(AlvaNpc, 395, 404, -1.37492f));
    static readonly TownNpcs.Town KaruiShores = TownWith(0xb4e7, new TownNpcs.Line(AlvaNpc, 751, 646, -2.13623f));

    static TownNpcs.Town TownWith(ushort area, params TownNpcs.Line[] lines)
    {
        var town = TownNpcs.Of(area)!;
        return new(area, town.AreaId, town.Parts[0].Room, lines);
    }

    static IReadOnlyList<NpcCatalog.Placement> ExtraTownNpcs(Player player)
    {
        var town = player.Layout.Hash switch
        {
            0x2a6d => BridgeEncampment,
            0xf580 => Oriath,
            0xb4e7 => KaruiShores,
            _ => null,
        };
        if (town is null) return [];
        if (player.Layout.Hash != 0xb4e7
            && !player.Character.HasLeagueQuestFlag(LqfFirstIncursionComplete)
            && !player.Character.HasQuestFlag("AlvaFirstIncursionComplete"))
            return [];
        return town.Placements(player.Seed, rooms: player.Layout.Level?.Rooms);
    }

    readonly IncursionEncounter encounter = new();

    /// <summary>This module's game data, built once when it loads.</summary>
    public static void LoadData()
    {
        IncursionTables.LoadGameData();
        TempleRewards.LoadGameData();
        TemplePlants.Load();
        TempleSacrifice.Load();
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith("Metadata/NPC/League/Incursion/", StringComparison.Ordinal)));
        GameEvents.ExtraTownNpcs.Add(id, ExtraTownNpcs);
        GameEvents.MapOpening.Add(id, Opening);
        GameEvents.MapRewardRequirement.Add(id, (player, stat) =>
            stat == Stat.MapReliquaryMustCompleteIncursions && encounter.AllCompleted(player));
        InstanceEvents.TerrainPluginStates.Add(id, PlanTerrain);
        module.Lifetime.Own(new Cleanup(encounter.Clear));
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        GameEvents.AreaPopulated.Add(id, encounter.Populated);
        GameEvents.BeforeEnterMessages.Add(id, encounter.EntryMessages);
        GameEvents.PlayerEntered.Add(id, encounter.Entered);
        TempleDevices.Register(id);
        TempleSacrifice.Register(id);
        GameEvents.PlayerEntered.Add(id, Omnitect.Entered);
        GameEvents.AreaTick.Add(id, GameEvents.Always(Omnitect.Tick));
        GameEvents.PlayerEntered.Add(id, TempleRewards.Entered);
        GameEvents.AreaTick.Add(id, TemplePlants.ForArea);
        GameEvents.BreakablesHit.Add(id, TemplePlants.Hit);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) => encounter.Has(player) ? encounter.Advance(player, seconds) : Task.CompletedTask));
        GameEvents.PlayerLeaving.Add(id, (player, _) => encounter.Leaving(player));
        GameEvents.PlayerDeath.Add(id, encounter.OnDeath);
        GameEvents.NpcTalk.Add(id, encounter.OnAlvaTalk);
        GameEvents.Kill.Add(id, encounter.Killed);
        GameEvents.Drops.Add(id, encounter.Drops);
        // "Enter Incursion": NPCTalkCategory OpenIncursionPortal on Metadata/NPC/League/Incursion/TreasureHunterWild,
        // whose script ends the chat (FinishNPCChat) before the portal opens. Only the instance's own Alva.
        GameEvents.NpcOption.Add(id, async talk =>
        {
            // "View Temple" (ViewIncursionTemple) opens the character's temple plan; its script is a ruleset event, not a chat end.
            if (talk.Category is "ViewIncursionTemple" or "OpenIncursionTemple" or "ItemiseIncursionTemple")
            {
                uint id = talk.Player.TalkingTo;
                SpawnedNpc? npc;
                lock (talk.Player.Npcs) npc = talk.Player.Npcs.GetValueOrDefault(id);
                if (npc is null || !npc.Npc.Id.StartsWith(AlvaNpc, StringComparison.Ordinal)) return false;
                if (talk.Category == "ViewIncursionTemple") return await encounter.ViewTemple(talk.Player);
                await TempleRun.Redeem(talk.Player, talk.Category == "ItemiseIncursionTemple",
                    () => encounter.PlayTempleOpening(talk.Player, id, npc.Npc));
                return true;
            }
            if (talk.Category != "OpenIncursionPortal") return false;
            var player = talk.Player;
            uint alva = encounter.AlvaOf(player);
            if (alva == 0 || alva != player.TalkingTo) return false;
            await WorldOf(player).NpcClose($"0x0084 object 0: Alva's dialogue ends (NPCTalk {talk.Row} \"{talk.Option}\")");
            return await encounter.Talk(player, alva);
        });
        GameEvents.ObjectUse.Add(id, encounter.OnUse);
        GameEvents.ObjectUse.Add(id, TempleRewards.Use);
        GameEvents.GroundItemUse.Add(id, encounter.UsePassageStone);
        GameEvents.PlayerLeaving.Add(id, TempleRewards.DropKegs);
        GameEvents.AreaRuleset.Add(id, TempleRewards.Ruleset);
    }

    public static void Opening(MapOpening request)
    {
        if (TempleRun.Opening(request)) return;
        if (!request.Campaign && request.Opening is { } opening && MapDevices.IsMapArea(opening.Area.Hash16)
            && IncursionTables.RulesetRow is not null && IncursionTemple.TempleGraph is not null) request.HandledContent.Add("Incursion");
    }

    public static IReadOnlyList<(ushort Plugin, byte[] State)>? PlanTerrain(AreaStatsRequest request) =>
        IncursionTables.AreaId(request.Area)?.StartsWith("Incursion_Temple", StringComparison.Ordinal) == true
            ? TempleRun.PlanTerrain(request) : IncursionEncounter.PlanTerrain(request);

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
