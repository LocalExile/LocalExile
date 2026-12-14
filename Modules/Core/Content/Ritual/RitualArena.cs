namespace GameServer.Modules.Ritual;

// The altar itself can be solid. Start on the activator's side of the walls and
// do not count paths which leave the ring and re-enter it on the other side.
internal sealed class RitualArena((int X, int Y) centre, int radius)
{
    bool[]? connected;
    readonly HashSet<uint> suspects = [];
    double nextCheck;
    double? emptySince;

    internal bool Inside((int X, int Y) at, int margin = 0)
    {
        double dx = at.X - centre.X, dy = at.Y - centre.Y, r = radius + (double)margin;
        return dx * dx + dy * dy <= r * r;
    }

    int Index((int X, int Y) at) => (at.Y - centre.Y + radius) * (2 * radius + 1) + at.X - centre.X + radius;

    internal void Map(AreaLayout layout, (int X, int Y) start)
    {
        // Fall back to the radius alone for unknown terrain or oversized custom arenas.
        if (radius is < 1 or > 256 || layout.Walkable is null || !Inside(start) || !Open(start)) return;
        int width = 2 * radius + 1;
        connected = new bool[width * width];
        Queue<(int X, int Y)> queue = new();
        connected[Index(start)] = true;
        queue.Enqueue(start);
        while (queue.TryDequeue(out var p))
        {
            for (int y = p.Y - 1; y <= p.Y + 1; y++)
                for (int x = p.X - 1; x <= p.X + 1; x++)
                {
                    if (!Inside((x, y))) continue;
                    int i = Index((x, y));
                    if (connected[i] || !Open((x, y))) continue;
                    connected[i] = true;
                    queue.Enqueue((x, y));
                }
        }

        bool Open((int X, int Y) p) => (uint)p.X < layout.GridW && (uint)p.Y < layout.GridH
            && layout.WalkableFor(p.X, p.Y, 0);
    }

    internal bool Allows((int X, int Y) at) => Inside(at) && (connected is null || connected[Index(at)]);

    // Give knockback and rounding at a wall or the edge of the ring some slack.
    internal bool Near((int X, int Y) at)
    {
        for (int y = -2; y <= 2; y++)
            for (int x = -2; x <= 2; x++)
                if (Allows((at.X + x, at.Y + y))) return true;
        return false;
    }

    internal bool Abandoned(double now, bool occupied)
    {
        if (occupied) emptySince = null;
        else emptySince ??= now;
        return emptySince is double since && now - since >= 2;
    }

    internal bool CheckSurvivors(double now, bool progress)
    {
        if (progress)
        {
            nextCheck = now + 12;
            suspects.Clear();
        }
        if (now < nextCheck) return false;
        nextCheck = now + 4;
        return true;
    }

    internal bool Stranded(uint id, (int X, int Y) at)
    {
        if (!Near(at)) return !suspects.Add(id);
        suspects.Remove(id);
        return false;
    }
}
