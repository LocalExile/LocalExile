/// <summary>
/// Where a town's Stash stands (Agents/docs/protocol/18-stash.md §1). In most towns the client files do not place it
/// (Stash.ot has only its model; the town tiles' .tmd records hold the waypoint and doodads), so the cells are ours, as
/// for the NPCs. The rooms that do name it as a server object line -- Lioneye's Watch in Acts 1 and 6, Oriath Docks,
/// Kingsmarch and the Monastery of the Keepers among them -- stand it at the room's own cell instead, through the room
/// placement in TownNpcs. A hideout's comes from its decoration (HideoutCatalog).
/// </summary>
public static class StashCatalog
{
    public sealed record Placement(int X, int Y, float Rotation);

    static readonly Dictionary<ushort, Placement> Towns = new()
    {
        // Lioneye's Watch: beach_town_unique_normal.arm's own Stash line (134, 313) 1.85272, at its room cell. beachtown.dgr
        // places the 414 x 690 room with code 3 (R270: (y, w - 1 - x), a quarter turn less) at (0, 0) (TownNpcs), so the
        // cell is (313, 279) and the angle 1.85272 + 3 pi / 2 - 2 pi; the guild stash is the room's line (135, 324) 1.31001.
        [AreaLayouts.LioneyesWatch] = new(313, 279, 1.85272f - MathF.PI / 2),
        // The Azurite Mine Encampment (Delve_Hub): hub.arm's own Stash line (395, 288) -0.680174 (version 29: no 0 before
        // the angle). The 621-cell room is placed with code 3 at (69, 69) (DelveModule's Generator), so the cell is (357, 294)
        // and the angle -0.680174 + 3 pi / 2; the guild stash is the room's line (397, 278) -1.49085.
        [DelveHub] = new(357, 294, -0.680174f + 3 * MathF.PI / 2),
        // The Sarn Encampment (1_3_town): city_town.arm's own Stash line (224, 353) 0.405527, placed with code 0 at (69, 69)
        // (TownNpcs), so the cell is (293, 422); the guild stash is the room's line (234, 359) 0.749202.
        [SarnEncampment] = new(293, 422, 0.405527f),
        // Act 6 Lioneye's Watch: part2_beach_town.arm has Act 1's Stash line (134, 313) 1.85272; its room is 552 x 690,
        // placed with code 3 at (0, 0) (TownNpcs), so the cell is (313, 417). The guild stash line is Act 1's too.
        [LioneyesWatchAct6] = new(313, 417, 1.85272f - MathF.PI / 2),
        // The Menagerie (Menagerie_Hub): entrance.arm's own Stash line (262, 255) -1.0472. The room stands turned 180
        // degrees, (717 - x, 739 - y), as its Einhar line (222, 254) gives his live-placed cell (495, 485) and its altar
        // line BestiaryAltar's: the cell (455, 484), the angle -1.0472 + pi. The room has no guild stash line.
        [MenagerieHub] = new(455, 484, -1.0472f + MathF.PI),
        // Oriath Docks (2_10_town): dock_town.arm's own object line, at its room cell. The room's placement code is 0 with
        // its origin at (0, 0) (TownNpcs), so a room cell is an area cell: the stash (532, 296), the guild stash (542,
        // 276) and the crafting bench (507, 300) stand as the client's room puts them, left to right on screen.
        [OriathDocks] = new(532, 296, -0.800368f),
        // The Forbidden Sanctum (SanctumFoyer_Fellshrine): church_intro.arm's own Stash line (67 143 0 0.279523),
        // placed with code 0 at origin (46, 46) -> (113, 189), beside the Relic Altar (128, 190) and entrance (90, 189).
        [SanctumHub] = new(113, 189, 0.279523f),
        // Kingsmarch: kingsmarch.arm's own object line, at its room cell. The room is placed with code 0 at (138, 138)
        // (TownNpcs), so its line (420, 611) -1.5708 is the cell (558, 749) and the angle 2 * MathF.PI - 1.5708 = 4.71239,
        // by the tavern with the guild stash. No capture of ours enters Kingsmarch, so the room file is the only source.
        // The room has a second Stash line, (214, 533) -1.5708 = the cell (352, 671) by Isla and the recombinator; the
        // server creates one stash per town (Stash.SpawnTownStash), so the pair by the tavern is the one placed.
        [Kingsmarch] = new(558, 749, 2 * MathF.PI - 1.5708f),
        // The Rogue Harbour: hub_1.arm's own object line (174, 298, -1.07947), placed at (92, 92) with code 0 (TownNpcs), so
        // the cell is (266, 390) and the angle 2 pi - 1.07947. The official server creates its stash at that cell and angle.
        [HeistHub] = new(266, 390, 2 * MathF.PI - 1.07947f),
        // The Monastery of the Keepers: hub.arm's own object line, at its room cell. The room is placed with code 0 at
        // (0, 0) (TownNpcs), so the line (341, 202) 1.95822 is the cell itself -- which is what the official capture
        // creates there, byte for byte (an official capture of the Monastery: the stash's body `55010000 ca000000
        // f4a6fa3f`, the guild stash's `5e010000 ba000000 ec690f40`).
        [ChayulaHub] = new(341, 202, 1.95822f),
        // The Sovereign (DeepwaterHub): hub.arm's own object line (306, 218, -0.261801), placed at (0, 276) with code 0 by
        // hub.dgr on every seed, so area cell = room cell + (0, 276). The guild stash is its line (293, 219, 0.0799581).
        [DeepwaterHub] = new(306, 494, -0.261801f),
        // Oriath (2_11_town): fountain.arm's own Stash line (297, 352) 2.83875, at its room cell. epilogue.dgr places the
        // node "fountain" with rotation I at (299, 299) (TownNpcs), so the cell is (596, 651); the guild stash is the
        // room's line (284, 354) -3.05725 = the cell (583, 653).
        [Oriath] = new(596, 651, 2.83875f),
        // The Karui Shores (2_11_endgame_town): camp.arm's own Stash line (743, 747) -0.785397, at its room cell. island_camp.dgr
        // places the single node "island_camp" with rotation I at (92, 92) (TownNpcs), so the cell is (835, 839) and the
        // angle 2 pi - 0.785397.
        [KaruiShores] = new(835, 839, 2 * MathF.PI - 0.785397f),
    };

    /// <summary>A town's guild stash where it has a place of its own (else next to the stash): its room's GuildStash line
    /// through the same placement as the stash's, except the Menagerie's, placed live with /guild_stash_place 440 480 0
    /// (2026-10-30), whose room has none.</summary>
    public static Placement? GuildIn(ushort areaHash) => areaHash switch
    {
        DelveHub => new(347, 292, -1.49085f + 3 * MathF.PI / 2),
        MenagerieHub => new(440, 480, 0),
        SanctumHub => new(105, 193, 0.279523f),
        // Kingsmarch: kingsmarch.arm's guild stash line (420, 641) -1.5708, the room cell (558, 779).
        Kingsmarch => new(558, 779, 2 * MathF.PI - 1.5708f),
        // The Rogue Harbour: hub_1.arm's guild stash line (174, 287, -1.56009), the cell (266, 379).
        HeistHub => new(266, 379, 2 * MathF.PI - 1.56009f),
        // The Monastery of the Keepers: hub.arm's guild stash line (350, 186) 2.24084, the room cell itself.
        ChayulaHub => new(350, 186, 2.24084f),
        // Lioneye's Watch: the room's guild stash line (135, 324) 1.31001, the cell (324, 278) in Act 1, (324, 416) in Act 6.
        AreaLayouts.LioneyesWatch => new(324, 278, 1.31001f + 3 * MathF.PI / 2),
        OriathDocks => new(542, 276, -MathF.PI),
        SarnEncampment => new(303, 428, 0.749202f),
        LioneyesWatchAct6 => new(324, 416, 1.31001f + 3 * MathF.PI / 2),
        DeepwaterHub => new(293, 495, 0.0799581f),
        // Oriath: fountain.arm's guild stash line (284, 354) -3.05725, the room cell (583, 653), angle 2 pi - 3.05725.
        Oriath => new(583, 653, 2 * MathF.PI - 3.05725f),
        // The Karui Shores: camp.arm's guild stash line (724, 766) -0.785397, the room cell (816, 858).
        KaruiShores => new(816, 858, 2 * MathF.PI - 0.785397f),
        _ => null,
    };

    /// <summary>HASH16 of Act 6 Lioneye's Watch (WorldAreas 2_6_town).</summary>
    public const ushort LioneyesWatchAct6 = 0xb0fb;

    /// <summary>HASH16 of Oriath Docks (WorldAreas 2_10_town).</summary>
    public const ushort OriathDocks = 0x95b0;

    /// <summary>HASH16 of Oriath (WorldAreas 2_11_town).</summary>
    public const ushort Oriath = 0xf580;

    /// <summary>HASH16 of the Karui Shores (WorldAreas 2_11_endgame_town).</summary>
    public const ushort KaruiShores = 0xb4e7;

    /// <summary>HASH16 of the Sarn Encampment (WorldAreas 1_3_town).</summary>
    public const ushort SarnEncampment = 0x0431;

    /// <summary>HASH16 of the Azurite Mine Encampment (WorldAreas Delve_Hub).</summary>
    public const ushort DelveHub = 0x8b9b;

    /// <summary>HASH16 of the Menagerie (WorldAreas Menagerie_Hub).</summary>
    public const ushort MenagerieHub = 0xf3f4;

    /// <summary>HASH16 of the Forbidden Sanctum (WorldAreas SanctumFoyer_Fellshrine).</summary>
    public const ushort SanctumHub = 0xe217;

    /// <summary>HASH16 of Kingsmarch (WorldAreas KalguuranSettlersLeague).</summary>
    public const ushort Kingsmarch = 0x8f53;

    /// <summary>Areas whose stash, guild stash and NPC places are offsets from the arrival cell: not placed live yet.
    /// No town is on it now: Kingsmarch, the Rogue Harbour and the Monastery of the Keepers are placed from their
    /// rooms' lines (TownNpcs).</summary>
    public static bool FromArrival(ushort areaHash) => false;

    /// <summary>HASH16 of the Monastery of the Keepers (WorldAreas ChayulaLeague).</summary>
    public const ushort ChayulaHub = 0xcb44;

    /// <summary>HASH16 of The Sovereign (WorldAreas DeepwaterHub).</summary>
    public const ushort DeepwaterHub = 0x5844;

    /// <summary>HASH16 of the Rogue Harbour (WorldAreas HeistHub).</summary>
    public const ushort HeistHub = 0xb5be;

    public static Placement? In(ushort areaHash) =>
        Towns.GetValueOrDefault(areaHash)
        ?? (HideoutCatalog.ByArea(areaHash)?.First(GameServer.Core.Protocol.Instance.StashObject.MetadataPath) is { } d ? new(d.X, d.Y, d.Rotation) : null);
}
