using GameServer.Core.Projectiles;

public static partial class Game
{
    public static ProjectileVector MonsterMortarTarget(ProjectileVector actor, ProjectileVector origin,
        ProjectileVector aim, int minimumRange, int spread, ushort sequence, uint owner, int index) =>
        MonsterMortarTarget(actor, origin, aim, minimumRange, spread, sequence, owner, index, distance: 0);

    // MonsterMortarAttack's target setup (3.29.3c, 141b6c630). Minimum range is measured from the
    // actor in cells; scatter follows it. The animation-speed draw is consumed even with zero variation.
    // A distance (mortar_projectile_distance_override, 141a11328) is the length of the flight from the origin, whatever the
    // aim's; it comes between the two. The client takes a random direction by its clock when the aim is the origin: here, +x.
    public static ProjectileVector MonsterMortarTarget(ProjectileVector actor, ProjectileVector origin,
        ProjectileVector aim, int minimumRange, int spread, ushort sequence, uint owner, int index, int distance)
    {
        var random = new AnimationVariantSelector.NativeRandom([sequence, (uint)(index + 2), owner, 0, 0, 0, 0, 0]);
        _ = random.Range(0, 2);
        int x = (int)aim.X, y = (int)aim.Y, ax = (int)actor.X, ay = (int)actor.Y;
        int Round(float value) => (int)MathF.Floor(value + .5f);
        int dx = x - ax, dy = y - ay;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < minimumRange)
        {
            if (length == 0)
            {
                float angle = random.Range(0, 6.2831855f);
                x = ax + Round(MathF.Sin(angle) * minimumRange);
                y = ay - Round(MathF.Cos(angle) * minimumRange);
            }
            else
            {
                float scale = minimumRange / length;
                x = ax + Round(dx * scale); y = ay + Round(dy * scale);
            }
        }
        int ox = (int)origin.X, oy = (int)origin.Y;
        if (distance > 0)
        {
            dx = x - ox; dy = y - oy;
            if (dx == 0 && dy == 0) dx = 1;
            float scale = distance / MathF.Sqrt(dx * dx + dy * dy);
            x = ox + Round(dx * scale); y = oy + Round(dy * scale);
        }
        if (spread <= 0) return new(x, y);
        dx = x - ox; dy = y - oy;
        if (dx * dx + dy * dy >= spread * spread)
        {
            float angle = random.Range(0, 6.2831855f);
            float radius = MathF.Sqrt(random.Range(0, spread * spread));
            return new(x + (int)(MathF.Sin(angle) * radius), y - (int)(MathF.Cos(angle) * radius));
        }
        // The close-target branch samples the two chords from the launch cell, rather than scattering behind it.
        if (dx == 0 && dy == 0) dx = 1;
        float factor = spread / MathF.Sqrt(dx * dx + dy * dy);
        int bx = ox + Round(dx * factor), by = oy + Round(dy * factor);
        if (bx == x && by == y)
        {
            if (Math.Abs(dx) > Math.Abs(dy)) bx += Math.Sign(dx);
            else by += Math.Sign(dy);
        }
        int ex = bx - x, ey = by - y;
        float chord = MathF.Sqrt(ex * ex + ey * ey), half = chord / 2;
        float height = MathF.Sqrt(Math.Max(0, spread * spread - half * half));
        int cx = (int)(ex * half / chord + x), cy = (int)(ey * half / chord + y);
        float px = ey * height / chord, py = ex * height / chord;
        int ux = (int)(cx + px) - ox, uy = (int)(cy - py) - oy;
        int vx = (int)(cx - px) - ox, vy = (int)(cy + py) - oy;
        float u = random.Range(0, 1), v = random.Range(0, 1);
        return new(ox + Round(ux * u) + Round(vx * v), oy + Round(uy * u) + Round(vy * v));
    }

    const int MostMortarForks = 6;

    /// <summary>A mortar that forks (<c>monster_mortar_number_of_forks</c>; client 3.29.3c, end of a flight 141a10bb0). Each
    /// landing sends two more, 45 degrees to each side of the FIRST flight's direction, as far as the flight that ended, and
    /// each of them is then placed as any mortar (minimum range, distance, scatter). So 3 forks are 1 + 2 + 4 + 8 landings.
    /// A wall that stops a flight ends it the same way; a flight of one cell or less sends none. The client draws all of
    /// them from the action alone, with one number for each in the order of the landings, so the server keeps that order.</summary>
    internal static ProjectileProfile MortarForks(ProjectileProfile mortar, int forks, ProjectileVector actor, int minimumRange,
        int spread, int distance, ushort sequence, uint owner)
    {
        if (forks <= 0) return mortar;
        var profile = mortar with { EndEmission = null };
        for (int left = Math.Min(forks, MostMortarForks); left > 0; left--)
            profile = profile with
            {
                EndEmission = new(profile with { Count = 2 })
                {
                    EndReasons = ForkEnds,
                    // A wall that stops a flight within a cell of its launch sends no children.
                    EmitIf = static parent => parent.FlightDistance > 1,
                    ChildTarget = (parent, child, number) =>
                    {
                        var first = parent.Use.FirstDirection ?? parent.Direction;
                        var from = new ProjectileVector(Math.Floor(parent.Position.X + .5), Math.Floor(parent.Position.Y + .5));
                        double length = (from - parent.Use.Origin).Length;
                        if (length <= 1) return from;
                        var step = first.Rotate((child == 0 ? -1 : 1) * Math.PI / 4) * length;
                        var aim = from + new ProjectileVector(Math.Floor(step.X + .5), Math.Floor(step.Y + .5));
                        return MonsterMortarTarget(actor, from, aim, minimumRange, spread, sequence, owner, number, distance);
                    },
                },
            };
        return profile with { Count = mortar.Count };
    }

    static readonly HashSet<ProjectileEndReason> ForkEnds = [ProjectileEndReason.Landing, ProjectileEndReason.Terrain];
}
