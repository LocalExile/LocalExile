using GameServer.Data.Terrain.Generation;

/// <summary>
/// Arena barriers: segments the player cannot walk through, raised by a fight (the Incarnation of Dread's,
/// <see cref="DreadFight"/>). Each segment becomes a chain of short invisible blockers (BossForceFieldDoor drawn with
/// Tools/invisible_blocker.ao, whose walk hull the client stamps). A segment either stands for good, falls with the boss,
/// or opens and closes with the arena's entrance (<see cref="Opens"/>).
/// </summary>
public static class ArenaBarriers
{
    public enum Opens
    {
        /// <summary>Stands for good: the hall's outer walls.</summary>
        Never,
        /// <summary>Falls when the boss dies: the hall's openings to the rest of the area.</summary>
        OnDeath,
        /// <summary>Closes and opens with the arena's entrance (DreadFight.SetArenaClosed): the doorway and the
        /// corridor, so a player who walks in, or comes back from a death, is never shut out.</summary>
        WithDoor,
    }

    public sealed record Barrier(int X1, int Y1, int X2, int Y2, Opens Opens);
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

    /// <summary>The room's own openings as barriers (the Moment of Reverence's rope openings, read from the room's
    /// PostGenerationBlocker lines), each falling with the boss.</summary>
    public static List<Barrier> RoomOpenings(IEnumerable<PlacedTileObject> roomObjects) =>
        [.. roomObjects.Where(o => o.Type == ReverenceOpeningType && o.X >= ReverenceCorridorEndX).Select(o =>
        {
            double half = OpeningHalfUnits * (o.Scale > 0 && !float.IsNaN(o.Scale) ? o.Scale : 1) * CellsPerUnit;
            double dx = Math.Cos(o.Rotation) * half, dy = Math.Sin(o.Rotation) * half;
            return new Barrier((int)Math.Round(o.X - dx), (int)Math.Round(o.Y - dy), (int)Math.Round(o.X + dx),
                (int)Math.Round(o.Y + dy), Opens.OnDeath);
        })];

    /// <summary>
    /// The Moment of Reverence's hall (metadata/terrain/endgame/mapatlasmemoryboss3/rooms/arena.arm), closed while the
    /// fight lasts. The room's rope openings (<see cref="RoomOpenings"/>) only stop projectiles: the player walked out
    /// through them mid-fight (live 2026-12-10), so these segments follow the hall's walls instead, placed and played
    /// live. The outer walls stand for good; the hall's openings to the rest of the area fall with the boss; the doorway
    /// (the BossForceFieldDoor at (151, 275), in the hall's wall gap from y=260 to y=291) and the corridor (walls at
    /// y=264 and y=285) follow the entrance.
    /// </summary>
    public static readonly Barrier[] ReverenceHall =
    [
        new(327, 268, 322, 191, Opens.OnDeath),
        new(161, 186, 323, 186, Opens.Never),
        new(322, 360, 328, 281, Opens.OnDeath),
        new(154, 366, 328, 366, Opens.Never),
        new(151, 291, 151, 365, Opens.Never),
        new(151, 260, 151, 195, Opens.Never),
        new(142, 285, 82, 285, Opens.Never),
        new(142, 264, 83, 264, Opens.Never),
        new(152, 288, 152, 259, Opens.WithDoor),
        new(131, 265, 131, 285, Opens.WithDoor),
    ];

    /// <summary>Whether the area is one of the Moment of Reverence's two layouts, which share its hall.</summary>
    public static bool UsesHallWalls(string area) =>
        area == MemoryScene.Reverence.Area || area == MemoryScene.Reverence.UberArea;

    /// <summary>The barriers a fight in <paramref name="area"/> raises: the hall's own (the Moment of Reverence), else the
    /// room's openings.</summary>
    public static List<Barrier> For(string area, IEnumerable<PlacedTileObject> roomObjects) =>
        UsesHallWalls(area) ? [.. ReverenceHall] : RoomOpenings(roomObjects);

    /// <summary>The pieces a segment is drawn with: as few as cover it, evenly along it, each turned along it (the
    /// rotation the room lines use: atan2 of the direction in cells).</summary>
    public static List<Piece> Pieces(Barrier b)
    {
        double dx = b.X2 - b.X1, dy = b.Y2 - b.Y1, length = Math.Sqrt(dx * dx + dy * dy);
        float angle = (float)(Math.Atan2(dy, dx) + PieceTurn);
        int count = Math.Max(1, (int)Math.Ceiling(length / PieceLength));
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            double t = (i + 0.5) / count;
            return new Piece((int)Math.Round(b.X1 + dx * t), (int)Math.Round(b.Y1 + dy * t), angle, PieceScale);
        })];
    }

    /// <summary>The cells a piece closes to the player (its walk hull, as the server and client stamp it).</summary>
    public static HashSet<(int X, int Y)> Cells(Piece p) => ServerLevels.ModelWalkCells(PieceModel, p.X, p.Y, p.Angle, p.Scale);

    /// <summary>
    /// The instance's standing walls (<see cref="Opens.Never"/>), kept by the instance (it outlives the fight and a
    /// module reload): the key their cells go under in <c>Player.DoorBarriers</c> (the first standing piece's object
    /// id), written by the fight when it raises them. <see cref="Tick"/> gives them to every player in the area, the fight
    /// over or not: a player who joins after the kill gets the cells of the walls the client stamps.
    /// </summary>
    public const string StandingKey = "ArenaBarriers.Standing";

    static readonly Dictionary<string, IReadOnlySet<(int X, int Y)>> standing = [];

    /// <summary>The standing walls' cells in <paramref name="area"/> (the same pieces the fight draws).</summary>
    public static IReadOnlySet<(int X, int Y)> StandingCells(string area, IEnumerable<PlacedTileObject> roomObjects)
    {
        lock (standing)
        {
            if (standing.TryGetValue(area, out var cells)) return cells;
            var all = new HashSet<(int X, int Y)>();
            foreach (var barrier in For(area, roomObjects).Where(b => b.Opens == Opens.Never))
                foreach (var piece in Pieces(barrier)) all.UnionWith(Cells(piece));
            return standing[area] = all;
        }
    }

    /// <summary>Every frame in the Moment of Reverence (both its layouts): the player has the standing walls' cells once
    /// the fight raised them.</summary>
    public static Task Tick(Player player)
    {
        if (!player.Instance.ContentState.TryGetValue(StandingKey, out var text) || !uint.TryParse(text, out uint key)
            || player.DoorBarriers.ContainsKey(key)) return Task.CompletedTask;
        var cells = StandingCells(player.Layout.Id, player.Layout.Level?.RoomObjects ?? []);
        if (cells.Count == 0) return Task.CompletedTask;
        player.DoorBarriers[key] = cells;
        Give(player, key, cells);
        player.UpdateBarrier();
        return Task.CompletedTask;
    }

    /// <summary>The barrier cells given to each player (<see cref="Give"/>): <c>Player.DoorBarriers</c> is not cleared on
    /// an area change, so they are taken back when the player leaves (<see cref="Leaving"/>) and when the module unloads
    /// (<see cref="CleanupOnUnload"/>).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Dictionary<uint, IReadOnlySet<(int X, int Y)>>> Given = new();

    public static void Give(Player player, uint id, IReadOnlySet<(int X, int Y)> cells)
    {
        lock (Given) Given.GetOrCreateValue(player)[id] = cells;
    }

    public static void TakeBack(Player player, uint id)
    {
        lock (Given) if (Given.TryGetValue(player, out var given)) given.Remove(id);
    }

    /// <summary>Takes the cells of retired pieces back from every player given them (a fight stopped by a reload or the
    /// instance closing): their <c>DoorBarriers</c> entries go with the pieces.</summary>
    public static void Retire(IReadOnlyCollection<uint> ids)
    {
        if (ids.Count == 0) return;
        KeyValuePair<Player, Dictionary<uint, IReadOnlySet<(int X, int Y)>>>[] all;
        lock (Given) all = [.. Given];
        foreach (var (player, given) in all)
        {
            bool dirty = false;
            lock (Given)
                foreach (uint id in ids)
                    if (given.TryGetValue(id, out var cells))
                    {
                        given.Remove(id);
                        if (player.DoorBarriers.TryGetValue(id, out var current) && ReferenceEquals(current, cells)
                            && player.DoorBarriers.Remove(id)) dirty = true;
                    }
            if (dirty) player.UpdateBarrier();
        }
    }

    /// <summary>Takes back every cell this player was given (they are still the ones given).</summary>
    static void Strip(Player player, Dictionary<uint, IReadOnlySet<(int X, int Y)>> given)
    {
        bool dirty = false;
        foreach (var (id, cells) in given)
            if (player.DoorBarriers.TryGetValue(id, out var current) && ReferenceEquals(current, cells))
                dirty |= player.DoorBarriers.Remove(id);
        given.Clear();
        if (dirty) player.UpdateBarrier();
    }

    public static Task Leaving(Player player, string why)
    {
        lock (Given)
            if (Given.TryGetValue(player, out var given) && given.Count > 0) Strip(player, given);
        return Task.CompletedTask;
    }

    /// <summary>The module unloads: every player gives back the cells (a reloaded module's table starts empty, and the
    /// cells would follow the player into the next area). <see cref="Tick"/> gives the standing walls again.</summary>
    public static IDisposable CleanupOnUnload() => new Cleanup();

    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            KeyValuePair<Player, Dictionary<uint, IReadOnlySet<(int X, int Y)>>>[] all;
            lock (Given) all = [.. Given];
            foreach (var (player, given) in all)
            {
                void Run(GameArea _) { lock (Given) Strip(player, given); }
                var area = player.Area;
                if (area is null || area.Owned || !area.Driven) Run(area!);
                else area.Defer(Run);
            }
            lock (standing) standing.Clear();
        }
    }
}
