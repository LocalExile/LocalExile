using System.Text.Json;
using GameServer.Data.Terrain.Generation;

/// <summary>
/// Arena barriers: segments the player cannot walk through, raised by a fight (the Incarnation of Dread's,
/// <see cref="DreadFight"/>). Each segment becomes a chain of short invisible blockers (BossForceFieldDoor drawn with
/// Tools/invisible_blocker.ao, whose walk hull the client stamps); the ones marked <see cref="Barrier.RemoveOnDeath"/>
/// open when the boss dies, the others stay. The Moment of Reverence's hall has its own (<see cref="ReverenceHall"/>);
/// a developer can override them with <c>data/arenalab/&lt;area&gt;.json</c> (a local placement tool writes it).
/// </summary>
public static class ArenaLab
{
    public sealed record Barrier(int X1, int Y1, int X2, int Y2, bool RemoveOnDeath = true, string Name = "");
    public sealed record Layout(List<Barrier> Barriers);
    public sealed record Piece(int X, int Y, float Angle, float Scale);

    /// <summary>The model each piece is drawn with: Tools/invisible_blocker.ao, an invisible mesh with a walk hull of
    /// 7.2 x 11 units (the Blocker_Walk tool models are drawn on the ground).</summary>
    public const string PieceModel = "Metadata/Terrain/Doodads/Tools/invisible_blocker.ao";
    /// <summary>Cells per hull unit along a hull (the server's DoodadHull reading: Blocker_Walk_4_1, −92..92 units, closes
    /// 95 cells at scale 1).</summary>
    const double CellsPerUnit = 0.5;
    /// <summary>A piece's scale, and its step along its barrier (cells): the hull's long side (11 units) turned along it,
    /// overlapping; at 0.6 the wall is about 4 cells thick with the player's ring (9 at scale 1).</summary>
    const float PieceScale = 0.6f;
    public const double PieceLength = 3;
    /// <summary>The hull's long side is its y: a piece is turned a quarter more than its barrier.</summary>
    const double PieceTurn = Math.PI / 2;
    /// <summary>The Moment of Reverence's rope openings: server-only PostGenerationBlocker lines (projectile hulls only).</summary>
    public const string ReverenceOpeningType = "Metadata/Terrain/EndGame/MapAtlasMemoryBoss3/Objects/PostGenerationBlocker";
    /// <summary>Its two lines in the arrival corridor are not openings of the hall.</summary>
    const int ReverenceCorridorEndX = 140;
    /// <summary>Their hull's half length at scale 1 (Blocker_Proj_8_1_01: −92..92 units).</summary>
    const double OpeningHalfUnits = 92;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string PathFor(string area) => Path.GetFullPath(Path.Combine("data", "arenalab", area + ".json"));

    /// <summary>The saved barriers of <paramref name="area"/>, or null when none were saved (or the file is unreadable).</summary>
    public static List<Barrier>? Saved(string area)
    {
        try
        {
            string path = PathFor(area);
            return File.Exists(path) ? JsonSerializer.Deserialize<Layout>(File.ReadAllText(path), Json)?.Barriers : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[arenalab] {area}: barriers unreadable, the defaults stand: {e.Message}");
            return null;
        }
    }

    /// <summary>The room's own openings as barriers (the Moment of Reverence's rope openings), each removed on death.</summary>
    public static List<Barrier> Defaults(IEnumerable<PlacedTileObject> roomObjects) =>
        [.. roomObjects.Where(o => o.Type == ReverenceOpeningType && o.X >= ReverenceCorridorEndX).Select(o =>
        {
            double half = OpeningHalfUnits * (o.Scale > 0 && !float.IsNaN(o.Scale) ? o.Scale : 1) * CellsPerUnit;
            double dx = Math.Cos(o.Rotation) * half, dy = Math.Sin(o.Rotation) * half;
            return new Barrier((int)Math.Round(o.X - dx), (int)Math.Round(o.Y - dy), (int)Math.Round(o.X + dx),
                (int)Math.Round(o.Y + dy), true, "rope opening");
        })];

    /// <summary>The Moment of Reverence's hall, closed while the fight lasts (placed and played live, 2026-12-10): the
    /// outer walls stand for good, the openings to the corridor and the rest of the area (true) fall with the boss.</summary>
    static readonly Barrier[] ReverenceHall =
    [
        new(327, 268, 322, 191, true),
        new(161, 186, 323, 186, false),
        new(322, 360, 328, 281, true),
        new(154, 366, 328, 366, false),
        new(151, 291, 151, 365, false),
        new(151, 260, 151, 195, false),
        new(142, 285, 82, 285, false),
        new(142, 264, 83, 264, false),
        new(152, 288, 152, 259, true),
        new(131, 265, 131, 285, true),
    ];

    /// <summary>The barriers a fight in <paramref name="area"/> raises: the arenalab page's saved ones, else the hall's
    /// own (the Moment of Reverence), else the room's openings.</summary>
    public static List<Barrier> For(string area, IEnumerable<PlacedTileObject> roomObjects) =>
        Saved(area) ?? (area == "MapWorldsMemoryBoss3" ? [.. ReverenceHall] : Defaults(roomObjects));

    /// <summary>The pieces a segment is drawn with: as few as cover it, evenly along it, each turned along it (the
    /// rotation the room lines use: atan2 of the direction in cells).</summary>
    public static List<Piece> Pieces(Barrier b)
    {
        double dx = b.X2 - b.X1, dy = b.Y2 - b.Y1, length = Math.Sqrt(dx * dx + dy * dy);
        float angle = (float)(Math.Atan2(dy, dx) + PieceTurn);
        int count = Math.Max(1, (int)Math.Ceiling(length / PieceLength));
        float scale = PieceScale;
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            double t = (i + 0.5) / count;
            return new Piece((int)Math.Round(b.X1 + dx * t), (int)Math.Round(b.Y1 + dy * t), angle, scale);
        })];
    }

    /// <summary>The cells a segment closes to the player (the pieces' walk hulls, as the server and client stamp them).</summary>
    public static HashSet<(int X, int Y)> Cells(Barrier b)
    {
        var cells = new HashSet<(int X, int Y)>();
        foreach (var p in Pieces(b)) cells.UnionWith(ServerLevels.ModelWalkCells(PieceModel, p.X, p.Y, p.Angle, p.Scale));
        return cells;
    }

    /// <summary>The barrier cells given to each player (<see cref="Give"/>): <c>Player.DoorBarriers</c> is not cleared on
    /// an area change, so they are taken back when the player leaves (<see cref="Leaving"/>, GameEvents.PlayerLeaving).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Dictionary<uint, IReadOnlySet<(int X, int Y)>>> Given = new();

    public static void Give(Player player, uint id, IReadOnlySet<(int X, int Y)> cells)
    {
        lock (Given) Given.GetOrCreateValue(player)[id] = cells;
    }

    public static void TakeBack(Player player, uint id)
    {
        lock (Given) if (Given.TryGetValue(player, out var given)) given.Remove(id);
    }

    public static Task Leaving(Player player, string why)
    {
        lock (Given)
        {
            if (!Given.TryGetValue(player, out var given) || given.Count == 0) return Task.CompletedTask;
            bool dirty = false;
            foreach (var (id, cells) in given)
                if (player.DoorBarriers.TryGetValue(id, out var current) && ReferenceEquals(current, cells))
                    dirty |= player.DoorBarriers.Remove(id);
            given.Clear();
            if (dirty) player.UpdateBarrier();
        }
        return Task.CompletedTask;
    }
}
