using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// Bestiary: Einhar's mission in campaign Act 2+ and map areas, plus Menagerie World panel pin &amp; <c>/menagerie</c>.
/// A new instance rolls it from the area's league/master-mission stats (<see cref="BestiaryEncounter.Rolled"/>); the area then
/// holds the EinharMissions row's red beast and yellow beasts, captured as they are killed (<see cref="BestiaryEncounter"/>).
/// Einhar arrives when a beast is first brought low and leaves after the last.
/// </summary>
public sealed class BestiaryModule : IModule
{
    const string NpcPrefix = "Metadata/NPC/League/Bestiary/";
    const string EinharNpc = NpcPrefix + "Einhar";
    static readonly TownNpcs.Town ForestEncampment = TownWith(0x2233, new TownNpcs.Line(EinharNpc, 236, 153, -2.04067f, Z: -15.625f));
    static readonly TownNpcs.Town Oriath = TownWith(0xf580, new TownNpcs.Line(EinharNpc, 389, 349, 0.0594198f));
    static readonly TownNpcs.Town KaruiShores = TownWith(0xb4e7, new TownNpcs.Line(EinharNpc, 618, 715, 0.380878f));

    static TownNpcs.Town TownWith(ushort area, params TownNpcs.Line[] lines)
    {
        var town = TownNpcs.Of(area)!;
        return new(area, town.AreaId, town.Parts[0].Room, lines);
    }

    static IReadOnlyList<NpcCatalog.Placement> ExtraTownNpcs(Player player)
    {
        var town = player.Layout.Hash switch
        {
            0x2233 => ForestEncampment,
            0xf580 => Oriath,
            0xb4e7 => KaruiShores,
            _ => null,
        };
        return town is null ? [] : town.Placements(player.Seed, rooms: player.Layout.Level?.Rooms);
    }

    readonly BestiaryEncounter encounter = new();

    /// <summary>This module's game data, built once when it loads.</summary>
    public static void LoadData() => BestiaryTables.LoadGameData();

    static bool Unlocked(Player player) =>
        player.Character.LeagueQuestFlags.Contains(Quests.League.MenagerieUnlocked);

    static async Task VisitMenagerie(Player player, string why)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
        if (!Unlocked(player))
        {
            await PlayerOf(player).Tell("You must complete Einhar's quests to unlock the Menagerie.");
            return;
        }
        if (AreaTransitionCatalog.HashOf(WaypointCatalog.MenagerieHub) is { } menagerie && player.Layout.Hash != menagerie)
            await ChangeArea(player, new PendingTransfer(menagerie, 0, false, AtSpawn: true)
            {
                TransitionType = InstanceTransfer.TransitionWaypoint,
            }, why);
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new Cleanup(encounter.Clear));
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith(NpcPrefix, StringComparison.Ordinal) || npc.Id == BestiaryEncounter.EinharType));
        GameEvents.ExtraTownNpcs.Add(id, ExtraTownNpcs);
        GameEvents.Packet(InstanceWaypoints.VisitMenagerieId).Add(id, async (player, bytes) =>
        {
            var visit = InstanceWaypoints.ReadVisitHideout(bytes);
            module.Log($"{PlayerOf(player).Character} <= 0x017b visit Menagerie of {visit.Character} (from object 0x{visit.Waypoint:x}, u8 {visit.Flag})");
            await VisitMenagerie(player, "World panel Menagerie pin");
            return true;
        });
        GameEvents.Packet(InstanceItems.CommandId).Add(id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToMenagerieCommand) return false;
            await VisitMenagerie(player, "/menagerie");
            return true;
        });
        GameEvents.MapOpening.Add(id, BestiaryTables.Opening);
        GameEvents.AreaPopulated.Add(id, encounter.Place);
        GameEvents.PlayerEntered.Add(id, encounter.Entered);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) => encounter.Has(player) ? encounter.Advance(player, seconds) : Task.CompletedTask));
        GameEvents.PlayerLeaving.Add(id, (player, _) => encounter.Leaving(player));
        GameEvents.Kill.Add(id, encounter.Killed);
        module.Lifetime.Own(GameEvents.StateBuilding.Add(id, encounter.Describe));
    }

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
