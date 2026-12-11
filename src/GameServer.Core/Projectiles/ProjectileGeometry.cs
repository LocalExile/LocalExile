using GameServer.Core.World;

namespace GameServer.Core.Projectiles;

public static class ProjectileGeometry
{
    /// <summary>Entry time into a swept relative circle, including overlap and tangency.</summary>
    public static double? Contact(ProjectileVector from, ProjectileVector to, double radius)
    {
        double c = from.Dot(from) - radius * radius;
        if (c <= 0) return 0;
        var delta = to - from;
        double a = delta.Dot(delta), b = from.Dot(delta);
        if (a <= 0 || b >= 0) return null;
        double discriminant = b * b - a * c;
        if (discriminant < 0) return null;
        double t = (-b - Math.Sqrt(discriminant)) / a;
        return t is >= 0 and <= 1 ? t : null;
    }

    /// <summary>Entry time into a swept relative square of half-width <paramref name="half"/>, including overlap and edges.</summary>
    public static double? SquareContact(ProjectileVector from, ProjectileVector to, double half)
    {
        double enter = 0, exit = 1;
        return Slab(from.X, to.X) && Slab(from.Y, to.Y) ? enter : null;

        bool Slab(double a, double b)
        {
            double d = b - a;
            if (d == 0) return Math.Abs(a) <= half;
            double t0 = (-half - a) / d, t1 = (half - a) / d;
            if (t0 > t1) (t0, t1) = (t1, t0);
            enter = Math.Max(enter, t0); exit = Math.Min(exit, t1);
            return enter <= exit;
        }
    }

    // The relative path is origin + linear * t + quadratic * t² for normalized step time t.
    internal static double? AcceleratedContact(ProjectileVector origin, ProjectileVector linear,
        ProjectileVector quadratic, double reach, bool square)
    {
        var end = origin + linear + quadratic;
        if (Outside(origin.X, end.X, linear.X, quadratic.X, reach)
            || Outside(origin.Y, end.Y, linear.Y, quadratic.Y, reach)) return null;

        if (!square)
        {
            Span<double> distance = stackalloc double[]
            {
                origin.Dot(origin) - reach * reach, 2 * origin.Dot(linear),
                linear.Dot(linear) + 2 * origin.Dot(quadratic), 2 * linear.Dot(quadratic),
                quadratic.Dot(quadratic),
            };
            if (distance[0] <= 0) return 0;
            Span<double> roots = stackalloc double[4];
            return UnitRoots(distance, roots) > 0 ? roots[0] : null;
        }

        bool Inside(ProjectileVector point) => Math.Abs(point.X) <= reach + 1e-9 && Math.Abs(point.Y) <= reach + 1e-9;
        if (Inside(origin)) return 0;
        double? first = null;
        Span<double> boundary = stackalloc double[3];
        Span<double> crossings = stackalloc double[2];
        for (int axis = 0; axis < 2; axis++)
        {
            boundary[1] = axis == 0 ? linear.X : linear.Y;
            boundary[2] = axis == 0 ? quadratic.X : quadratic.Y;
            for (int side = -1; side <= 1; side += 2)
            {
                boundary[0] = (axis == 0 ? origin.X : origin.Y) - side * reach;
                int count = UnitRoots(boundary, crossings);
                for (int i = 0; i < count; i++)
                {
                    double t = crossings[i];
                    if ((first is null || t < first) && Inside(origin + linear * t + quadratic * (t * t)))
                        first = t;
                }
            }
        }
        return first;
    }

    static bool Outside(double from, double to, double linear, double quadratic, double reach)
    {
        double low = Math.Min(from, to), high = Math.Max(from, to);
        if (quadratic != 0)
        {
            double t = -linear / (2 * quadratic);
            if (t > 0 && t < 1)
            {
                double vertex = from + t * (linear + t * quadratic);
                low = Math.Min(low, vertex);
                high = Math.Max(high, vertex);
            }
        }
        return low > reach || high < -reach;
    }

    // Derivative roots divide the step into monotone intervals. Include a zero at an extremum for tangency.
    static int UnitRoots(ReadOnlySpan<double> coefficients, Span<double> roots)
    {
        while (coefficients.Length > 1 && coefficients[^1] == 0) coefficients = coefficients[..^1];
        int degree = coefficients.Length - 1;
        if (degree == 0) return 0;

        Span<double> derivative = stackalloc double[4];
        Span<double> extrema = stackalloc double[3];
        double scale = Math.Abs(coefficients[0]);
        for (int i = 1; i <= degree; i++)
        {
            derivative[i - 1] = i * coefficients[i];
            scale += Math.Abs(coefficients[i]);
        }
        int extremaCount = degree == 1 ? 0 : UnitRoots(derivative[..degree], extrema);
        double tolerance = scale * 1e-13;
        double left = 0, leftValue = coefficients[0];
        int count = 0;
        if (Math.Abs(leftValue) <= tolerance) roots[count++] = left;
        for (int i = 0; i <= extremaCount && count < degree; i++)
        {
            double right = i == extremaCount ? 1 : extrema[i];
            if (right <= left) continue;
            double rightValue = Evaluate(coefficients, right);
            if (Math.Abs(rightValue) <= tolerance) roots[count++] = right;
            else if (Math.Abs(leftValue) > tolerance && (leftValue < 0) != (rightValue < 0))
            {
                double a = left, b = right;
                for (int step = 0; step < 48; step++)
                {
                    double mid = (a + b) / 2;
                    if ((Evaluate(coefficients, mid) < 0) == (leftValue < 0)) a = mid;
                    else b = mid;
                }
                roots[count++] = (a + b) / 2;
            }
            left = right;
            leftValue = rightValue;
        }
        return count;
    }

    static double Evaluate(ReadOnlySpan<double> coefficients, double t)
    {
        double value = coefficients[^1];
        for (int i = coefficients.Length - 2; i >= 0; i--) value = value * t + coefficients[i];
        return value;
    }

    /// <summary>Supercover grid traversal. Cells are centered on integer coordinates.</summary>
    public static TerrainContact? TraceGrid(ProjectileVector from, ProjectileVector to, Func<int, int, bool> blocked)
    {
        int x = (int)Math.Floor(from.X + .5), y = (int)Math.Floor(from.Y + .5);
        var delta = to - from;
        int sx = Math.Sign(delta.X), sy = Math.Sign(delta.Y);
        if (blocked(x, y)) return new(0, delta.Unit * -1);
        double tx = sx == 0 ? double.PositiveInfinity : (x + .5 * sx - from.X) / delta.X;
        double ty = sy == 0 ? double.PositiveInfinity : (y + .5 * sy - from.Y) / delta.Y;
        double stepX = sx == 0 ? double.PositiveInfinity : 1 / Math.Abs(delta.X);
        double stepY = sy == 0 ? double.PositiveInfinity : 1 / Math.Abs(delta.Y);
        while (Math.Min(tx, ty) <= 1)
        {
            bool cx = tx <= ty + 1e-12, cy = ty <= tx + 1e-12;
            if ((cx && blocked(x + sx, y)) || (cy && blocked(x, y + sy))
                || (cx && cy && blocked(x + sx, y + sy)))
                return new(Math.Max(0, Math.Min(tx, ty)), new ProjectileVector(cx ? -sx : 0, cy ? -sy : 0).Unit);
            if (cx) { x += sx; tx += stepX; }
            if (cy) { y += sy; ty += stepY; }
        }
        return null;
    }

    // The client's Positioned walk checks Bresenham cells at equally spaced times along each whole leg.
    // Keep the original endpoints when advancing a leg across multiple simulation ticks.
    public static TerrainContact? TraceTerrainSteps(ProjectileVector start, ProjectileVector target,
        ProjectileVector from, ProjectileVector to, Func<int, int, bool> blocked)
    {
        var a = ((int)Math.Round(start.X), (int)Math.Round(start.Y));
        var b = ((int)Math.Round(target.X), (int)Math.Round(target.Y));
        int count = Math.Max(Math.Abs(b.Item1 - a.Item1), Math.Abs(b.Item2 - a.Item2));
        var delta = target - start;
        double lengthSquared = delta.Dot(delta);
        if (count == 0 || lengthSquared == 0) return null;
        double first = (from - start).Dot(delta) / lengthSquared * count;
        double last = (to - start).Dot(delta) / lengthSquared * count;
        if (last <= first) return null;

        var cells = new ClientPathfinder.LineCells(a, b);
        cells.Next(out int previousX, out int previousY);
        for (int i = 1; i <= count && i <= last + 1e-9 && cells.Next(out int x, out int y); i++)
        {
            if (i > first + 1e-9 && blocked(x, y))
                return new TerrainContact(Math.Clamp((i - first) / (last - first), 0, 1),
                    new ProjectileVector(previousX - x, previousY - y).Unit)
                { StopPosition = new(previousX, previousY) };
            (previousX, previousY) = (x, y);
        }
        return null;
    }
}
