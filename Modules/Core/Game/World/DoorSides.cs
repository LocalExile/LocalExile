using System.Runtime.CompilerServices;

/// <summary>Which cells a closed door shuts away from the player: a flood fill from the player's cell over walkable
/// floor that stops at the player's sight barrier (closed doors, quest walls; a walk-only grate is not in it) marks the
/// player's side, and a second fill on from the barrier marks what lies behind it. A monster behind a closed door does
/// not notice the player and takes no hit from them until the door opens. Worked out again only when the barrier set
/// or the layout changes (<see cref="Player.UpdateBarrier"/> makes a new set) or the player turns up somewhere the fill
/// did not reach, so a query is one array read; with no barrier it costs nothing.</summary>
static class DoorSides
{
    const byte Unreached = 0, Near = 1, Behind = 2;
    const int StartSearch = 4;

    sealed record Snapshot(IReadOnlySet<(int X, int Y)> Barrier, AreaLayout Layout, byte[]? Sides)
    {
        public byte Side((int X, int Y) at) =>
            Sides is { } s && (uint)at.X < (uint)Layout.GridW && (uint)at.Y < (uint)Layout.GridH
                ? s[at.Y * Layout.GridW + at.X] : Unreached;
    }

    static readonly ConditionalWeakTable<Player, Snapshot> Cache = new();

    /// <summary>Whether a closed door stands between the player at <paramref name="playerAt"/> and the cell
    /// <paramref name="at"/>: reachable on foot with the doors open, not with them closed.</summary>
    public static bool Separated(Player player, (int X, int Y) playerAt, (int X, int Y) at) =>
        Sides(player, playerAt) is { } snap && snap.Side(at) == Behind;

    /// <summary>Whether a closed door stands between the cells <paramref name="a"/> and <paramref name="b"/> as the
    /// player at <paramref name="playerAt"/> sees them: one on the player's side, the other behind the door (a monster
    /// and the player's ally, such as a rogue working at the door).</summary>
    public static bool Apart(Player player, (int X, int Y) playerAt, (int X, int Y) a, (int X, int Y) b)
    {
        if (Sides(player, playerAt) is not { } snap) return false;
        byte sa = snap.Side(a), sb = snap.Side(b);
        return sa != sb && sa != Unreached && sb != Unreached;
    }

    static Snapshot? Sides(Player player, (int X, int Y) playerAt)
    {
        var barrier = player.SightBarrier;
        if (barrier.Count == 0 || player.Layout is not { } layout) return null;
        if (!Cache.TryGetValue(player, out var snap) || !ReferenceEquals(snap.Barrier, barrier) || !ReferenceEquals(snap.Layout, layout)
            || snap.Side(playerAt) != Near && Open(layout, barrier, playerAt))
        {
            snap = Fill(layout, barrier, playerAt);
            Cache.AddOrUpdate(player, snap);
        }
        return snap;
    }

    static bool Open(AreaLayout layout, IReadOnlySet<(int X, int Y)> barrier, (int X, int Y) at) =>
        (uint)at.X < (uint)layout.GridW && (uint)at.Y < (uint)layout.GridH
        && layout.WalkableFor(at.X, at.Y, 0) && !barrier.Contains(at);

    static Snapshot Fill(AreaLayout layout, IReadOnlySet<(int X, int Y)> barrier, (int X, int Y) playerAt)
    {
        (int X, int Y)? start = null;
        for (int r = 0; r <= StartSearch && start is null; r++)
            for (int dy = -r; dy <= r && start is null; dy++)
                for (int dx = -r; dx <= r; dx++)
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && Open(layout, barrier, (playerAt.X + dx, playerAt.Y + dy)))
                    {
                        start = (playerAt.X + dx, playerAt.Y + dy);
                        break;
                    }
        if (start is not { } from) return new(barrier, layout, null);
        int w = layout.GridW, h = layout.GridH;
        var sides = new byte[w * h];
        var wall = new bool[w * h];
        foreach (var (bx, by) in barrier)
            if ((uint)bx < (uint)w && (uint)by < (uint)h) wall[by * w + bx] = true;
        var queue = new Queue<int>();
        var behind = new Queue<int>();
        sides[from.Y * w + from.X] = Near;
        queue.Enqueue(from.Y * w + from.X);
        // Four neighbours: a door's cells are a drawn line, closed to a four-way fill even where it steps diagonally.
        void Spread(Queue<int> q, byte mark, Queue<int>? deferred)
        {
            while (q.TryDequeue(out int i))
            {
                int x = i % w, y = i / w;
                for (int n = 0; n < 4; n++)
                {
                    int nx = x + (n == 0 ? 1 : n == 1 ? -1 : 0), ny = y + (n == 2 ? 1 : n == 3 ? -1 : 0);
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int j = ny * w + nx;
                    if (sides[j] != Unreached) continue;
                    bool closed = wall[j];
                    if (!closed && !layout.WalkableFor(nx, ny, 0)) continue;
                    if (closed && deferred is not null)
                    {
                        sides[j] = Behind;
                        deferred.Enqueue(j);
                        continue;
                    }
                    sides[j] = mark;
                    q.Enqueue(j);
                }
            }
        }
        Spread(queue, Near, behind);
        Spread(behind, Behind, null);
        return new(barrier, layout, sides);
    }
}
