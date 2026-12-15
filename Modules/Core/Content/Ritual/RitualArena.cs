namespace GameServer.Modules.Ritual;

// The altar itself can be solid. Start on the activator's side of the walls and
// do not count paths which leave the ring and re-enter it on the other side.
internal sealed class RitualArena((int X, int Y) centre, int radius)
{
    int[]? components;
    int startComponent;
    readonly HashSet<int> liveComponents = [];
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
        var found = new int[width * width];
        Queue<(int X, int Y)> queue = new();
        int next = 0;
        for (int y = centre.Y - radius; y <= centre.Y + radius; y++)
            for (int x = centre.X - radius; x <= centre.X + radius; x++)
            {
                var p = (X: x, Y: y);
                if (!Inside(p)) continue;
                int i = Index(p);
                if (found[i] != 0 || !Open(p)) continue;
                next++;
                found[i] = next;
                queue.Enqueue(p);
                while (queue.TryDequeue(out var q))
                {
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            var n = (X: q.X + dx, Y: q.Y + dy);
                            if (!Inside(n)) continue;
                            int j = Index(n);
                            if (found[j] != 0 || !Open(n)) continue;
                            found[j] = next;
                            queue.Enqueue(n);
                        }
                }
            }
        if (found[Index(start)] == 0) return;
        components = found;
        startComponent = found[Index(start)];

        bool Open((int X, int Y) p) => (uint)p.X < layout.GridW && (uint)p.Y < layout.GridH
            && layout.WalkableFor(p.X, p.Y, 0);
    }

    int ComponentAt((int X, int Y) at)
    {
        if (components is null || !Inside(at)) return 0;
        return components[Index(at)];
    }

    internal bool Allows((int X, int Y) at) => Inside(at) && (components is null || ComponentAt(at) == startComponent);

    internal void BeginTick() => liveComponents.Clear();

    // The living participants' pockets are the reachable ones; a round or knockback can leave a body on an
    // unwalkable neighbour of its pocket, so that still counts.
    internal void AddParticipant((int X, int Y) at)
    {
        if (components is null) return;
        int own = ComponentAt(at);
        if (own > 0) { liveComponents.Add(own); return; }
        for (int y = -2; y <= 2; y++)
            for (int x = -2; x <= 2; x++)
                if (ComponentAt((at.X + x, at.Y + y)) is > 0 and var near) liveComponents.Add(near);
    }

    // A walkable cell in another pocket is unreachable, unlike a cell merely round a wall or the ring's edge:
    // give unwalkable and outside cells the same two-cell knockback and rounding slack as before.
    internal bool Reachable((int X, int Y) at)
    {
        if (components is not null)
        {
            int own = ComponentAt(at);
            if (own > 0) return liveComponents.Contains(own);
            for (int y = -2; y <= 2; y++)
                for (int x = -2; x <= 2; x++)
                    if (ComponentAt((at.X + x, at.Y + y)) is > 0 and var near && liveComponents.Contains(near)) return true;
            return false;
        }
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
        if (!Reachable(at)) return !suspects.Add(id);
        suspects.Remove(id);
        return false;
    }
}
