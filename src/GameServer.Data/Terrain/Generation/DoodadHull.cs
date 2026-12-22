using System.Globalization;
using GameServer.Core.World;

namespace GameServer.Data.Terrain.Generation;

/// <summary>One section of a doodad's collision (the .ao's <c>Hull</c> component, parser <c>0x141e05cf0</c>, 0x80-byte
/// records): per layer (0 walk, 1 projectiles) its triangles (x, y three times, in cells around the doodad) and circles
/// (x, y, radius). Shapes before any <c>section</c> line go into the first, unnamed section.</summary>
public sealed class HullSection(string name)
{
    public string Name { get; } = name;
    public List<float[]>[] Triangles { get; } = [[], []];
    public List<(float X, float Y, float R)>[] Circles { get; } = [[], []];
}

/// <summary>A doodad's collision: the <c>Hull</c> block of its .ao (or of the .ao it extends): <c>walk_tri</c> /
/// <c>proj_tri</c> = "x1 y1 x2 y2 x3 y3", <c>walk_circle</c> / <c>proj_circle</c> = "x y r", <c>section</c> = "name".
/// The height shapes (<c>height_tri</c>, …) do not touch the walkability grids.</summary>
public sealed class DoodadHull
{
    public List<HullSection> Sections { get; } = [new("")];
    public bool DisableRotation { get; set; }

    public List<float[]> HeightTriangles { get; } = [];
    public List<(float X, float Y, float Z, float Radius)> HeightCircles { get; } = [];
    public bool HasHeight => HeightTriangles.Count != 0 || HeightCircles.Count != 0;

    /// <summary>Rasterizes this hull's default section (<c>Sections[0]</c>, matching <c>0x141e06e40</c>) walk and
    /// projectile shapes at <paramref name="placed"/> into a compact <see cref="HullMask"/> matching the client's
    /// <c>0x141d8ad70</c> → <c>0x141d8b430</c> distance-field stamp.</summary>
    public HullMask? ToHullMask(PlacedDoodad placed)
    {
        if (!float.IsFinite(placed.Angle) || !float.IsFinite(placed.Scale) || placed.Scale <= 0f)
            return null;
        var s = Sections[0];
        if (s.Triangles[0].Count == 0 && s.Triangles[1].Count == 0
            && s.Circles[0].Count == 0 && s.Circles[1].Count == 0)
            return null;
        return HullMask.FromStampedCells(Walkability.DefaultSectionWalkCells(this, placed), placed.X, placed.Y);
    }

    /// <summary>Empty for walk and sight collision. A height-only platform leaves both grids open.</summary>
    public bool IsEmpty
    {
        get
        {
            for (int i = 0; i < Sections.Count; i++)
            {
                var s = Sections[i];
                if (s.Triangles[0].Count != 0 || s.Triangles[1].Count != 0
                    || s.Circles[0].Count != 0 || s.Circles[1].Count != 0)
                    return false;
            }
            return true;
        }
    }

    /// <summary>The Hull of an .ao, following <c>extends</c> while a file has none; null without one.</summary>
    public static DoodadHull? Load(Func<string, string?> text, string path)
    {
        for (int depth = 0; depth < 16 && path.Length > 0; depth++)
        {
            var source = text(path);
            if (source is null) return null;
            var lines = TerrainText.Lines(source);
            if (Parse(lines) is { } hull) return hull;
            string? parent = lines.Select(l => l.Trim()).Where(l => l.StartsWith("extends ", StringComparison.Ordinal))
                .Select(l => TerrainText.Tokenize(l).Skip(1).FirstOrDefault().Text).FirstOrDefault();
            if (parent is null || parent == "nothing") return null;
            path = parent.EndsWith(".ao", StringComparison.OrdinalIgnoreCase) ? parent : parent + ".ao";
        }
        return null;
    }

    internal static DoodadHull? Parse(string[] lines)
    {
        int at = Array.FindIndex(lines, l => l.Trim() == "Hull");
        if (at < 0) return null;
        var hull = new DoodadHull();
        int depth = 0;
        for (int i = at + 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line == "{") { depth++; continue; }
            if (line == "}") { if (--depth <= 0) break; continue; }
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim().Trim('"');
            if (key == "section") { hull.Sections.Add(new HullSection(value)); continue; }
            if (key == "disable_rotation") { hull.DisableRotation = value.Equals("true", StringComparison.OrdinalIgnoreCase); continue; }
            // Animated shapes contain bone names instead of fixed coordinates.
            if (key is not ("walk_tri" or "proj_tri" or "walk_circle" or "proj_circle" or "height_tri" or "height_circle")) continue;
            float[] n = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(v => float.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            var section = hull.Sections[^1];
            switch (key)
            {
                case "walk_tri" when n.Length >= 6: section.Triangles[0].Add(n[..6]); break;
                case "proj_tri" when n.Length >= 6: section.Triangles[1].Add(n[..6]); break;
                case "walk_circle" when n.Length >= 3: section.Circles[0].Add((n[0], n[1], n[2])); break;
                case "proj_circle" when n.Length >= 3: section.Circles[1].Add((n[0], n[1], n[2])); break;
                case "height_tri" when n.Length >= 9: hull.HeightTriangles.Add(n[..9]); break;
                case "height_circle" when n.Length >= 4: hull.HeightCircles.Add((n[0], n[1], n[2], n[3])); break;
            }
        }
        return hull;
    }
}

/// <summary>One placed doodad as the walkability needs it: the .ao, its cell, angle (radians), scale and mirror.</summary>
public readonly record struct PlacedDoodad(string Model, int X, int Y, float Angle, float Scale = 1, bool Mirrored = false);

public sealed partial class Walkability
{
    /// <summary><c>0x141d8ad70</c>: a doodad's collision. The walk grid takes its walk shapes, then both grids its
    /// projectile shapes (<c>0x141d94790</c>: each point turned by the angle — x mirrored first when mirrored — and
    /// scaled; triangles rasterised at 1/16 cell, <c>0x141d9d430</c>; circles as the cells within the radius).</summary>
    public void Stamp(DoodadHull hull, PlacedDoodad d)
    {
        _walkCache = null;
        _projCache = null;
        float angle = hull.DisableRotation ? 0f : d.Angle;
        float c = MathF.Cos(angle) * d.Scale, s = MathF.Sin(angle) * d.Scale;
        float xx = d.Mirrored ? -c : c, yx = -s, xy = d.Mirrored ? -s : s, yy = c;
        int swap = d.Mirrored ? 1 : 0;
        var sections = hull.Sections;
        for (int pass = 0; pass < 3; pass++)
        {
            int grid = pass == 2 ? 1 : 0;
            int shapes = pass == 0 ? 0 : 1;
            for (int si = 0; si < sections.Count; si++)
            {
                var section = sections[si];
                var tris = section.Triangles[shapes];
                for (int ti = 0; ti < tris.Count; ti++)
                {
                    var t = tris[ti];
                    var a = (t[0] * xx + t[1] * yx, t[0] * xy + t[1] * yy);
                    int bi = 2 + 2 * swap, ei = 4 - 2 * swap;
                    var b = (t[bi] * xx + t[bi + 1] * yx, t[bi] * xy + t[bi + 1] * yy);
                    var e = (t[ei] * xx + t[ei + 1] * yx, t[ei] * xy + t[ei + 1] * yy);
                    TriangleBlock(a, b, e, grid, d.X, d.Y);
                }
                var circles = section.Circles[shapes];
                for (int ci = 0; ci < circles.Count; ci++)
                {
                    var (cx, cy, r) = circles[ci];
                    float px = cx * xx + cy * yx, py = cx * xy + cy * yy;
                    float radius = d.Scale * r;
                    int ox = (int)MathF.Floor(px + 0.5f), oy = (int)MathF.Floor(py + 0.5f);
                    int extent = (int)MathF.Floor(radius + 0.5f), squared = (int)MathF.Floor(radius * radius + 0.5f);
                    for (int dy = -extent; dy <= extent; dy++)
                        for (int dx = -extent; dx <= extent; dx++)
                            if (dx * dx + dy * dy < squared) Block(grid, d.X + ox + dx, d.Y + oy + dy);
                }
            }
        }
    }

    void TriangleBlock((float X, float Y) p1, (float X, float Y) p2, (float X, float Y) p3, int grid, int ox, int oy)
    {
        static int F(float v) => (int)MathF.Floor(v * 16 + 0.5f);
        int x1 = F(p1.X), y1 = F(p1.Y), x2 = F(p2.X), y2 = F(p2.Y), x3 = F(p3.X), y3 = F(p3.Y);
        if (p2.X * p3.Y + p1.X * p2.Y + p3.X * p1.Y <= p1.X * p3.Y + p2.X * p1.Y + p3.X * p2.Y)
            (x1, y1, x3, y3) = (x3, y3, x1, y1);
        int dx12 = x2 - x1, dx23 = x3 - x2, dx31 = x1 - x3;
        int dy23 = y3 - y2, dy12 = y2 - y1, dy31 = y1 - y3;
        int minX = (Math.Min(Math.Min(x1, x2), x3) + 15) >> 4, maxX = (Math.Max(Math.Max(x1, x2), x3) + 15) >> 4;
        int minY = (Math.Min(Math.Min(y1, y2), y3) + 15) >> 4, maxY = (Math.Max(Math.Max(y1, y2), y3) + 15) >> 4;
        if (maxY == minY || maxX == minX) return;
        int c1 = x3 * dy23 - y3 * dx23, c2 = x2 * dy12 - y2 * dx12, c3 = x1 * dy31 - y1 * dx31;
        if (dy23 < 0 || (dy23 == 0 && dx23 > 0)) c1++;
        if (dy12 < 0 || (dy12 == 0 && dx12 > 0)) c2++;
        if (dy31 < 0 || (dy31 == 0 && dx31 > 0)) c3++;
        c1 += minY * 16 * dx23 - minX * 16 * dy23;
        c2 += minY * 16 * dx12 - minX * 16 * dy12;
        c3 += minY * 16 * dx31 - minX * 16 * dy31;
        int stepX1 = dy23 * 16, stepX2 = dy12 * 16, stepX3 = dy31 * 16;
        int stepY1 = dx23 * 16, stepY2 = dx12 * 16, stepY3 = dx31 * 16;
        for (int y = minY; y <= maxY; y++)
        {
            int e1 = c1, e2 = c2, e3 = c3;
            for (int x = minX; x <= maxX; x++)
            {
                if (e1 >= 0 && e2 >= 0 && e3 >= 0) Block(grid, ox + x, oy + y);
                e1 -= stepX1;
                e2 -= stepX2;
                e3 -= stepX3;
            }
            c1 += stepY1;
            c2 += stepY2;
            c3 += stepY3;
        }
    }

    /// <summary>The cells <see cref="Stamp"/> closes to walking (the walk and projectile shapes), for an object the client
    /// stamps when it is created (a static one: 0x141d8bd20 calls <c>0x141d8ad70</c>), which the server's walk map must
    /// close too.</summary>
    public static HashSet<(int X, int Y)> WalkCells(DoodadHull hull, PlacedDoodad d) =>
        HullShapeCells(hull, d, includeWalk: true, includeProjectile: true);

    /// <summary>The cells stamped by the hull's default unnamed section (<c>Sections[0]</c>) only, matching
    /// <c>0x141e06e40</c> where named sections start disabled (<c>0</c>).</summary>
    public static HashSet<(int X, int Y)> DefaultSectionWalkCells(DoodadHull hull, PlacedDoodad d) =>
        HullShapeCells(hull, d, includeWalk: true, includeProjectile: true, defaultSectionOnly: true);

    /// <summary>The cells <see cref="Stamp"/> closes to sight/projectiles (layer 1: projectile shapes only, matching
    /// <c>0x141d8ad70</c>'s <c>(1, 1)</c> stamp). Walk-only doors such as prison grates return an empty set.</summary>
    public static HashSet<(int X, int Y)> SightCells(DoodadHull hull, PlacedDoodad d) =>
        HullShapeCells(hull, d, includeWalk: false, includeProjectile: true);

    static HashSet<(int X, int Y)> HullShapeCells(DoodadHull hull, PlacedDoodad d, bool includeWalk, bool includeProjectile,
        bool defaultSectionOnly = false)
    {
        var cells = new HashSet<(int X, int Y)>();
        float angle = hull.DisableRotation ? 0f : d.Angle;
        float c = MathF.Cos(angle) * d.Scale, s = MathF.Sin(angle) * d.Scale;
        float xx = d.Mirrored ? -c : c, yx = -s, xy = d.Mirrored ? -s : s, yy = c;
        (float, float) Turn(float x, float y) => (x * xx + y * yx, x * xy + y * yy);
        int swap = d.Mirrored ? 1 : 0;
        int sectionCount = defaultSectionOnly ? 1 : hull.Sections.Count;
        for (int shapes = 0; shapes <= 1; shapes++)
        {
            if (shapes == 0 && !includeWalk || shapes == 1 && !includeProjectile) continue;
            for (int si = 0; si < sectionCount; si++)
            {
                var section = hull.Sections[si];
                foreach (var t in section.Triangles[shapes])
                    Triangle(Turn(t[0], t[1]), Turn(t[2 + 2 * swap], t[3 + 2 * swap]), Turn(t[4 - 2 * swap], t[5 - 2 * swap]),
                        (x, y) => cells.Add((d.X + x, d.Y + y)));
                foreach (var (cx, cy, r) in section.Circles[shapes])
                {
                    var (px, py) = Turn(cx, cy);
                    float radius = d.Scale * r;
                    int ox = (int)MathF.Floor(px + 0.5f), oy = (int)MathF.Floor(py + 0.5f);
                    int extent = (int)MathF.Floor(radius + 0.5f), squared = (int)MathF.Floor(radius * radius + 0.5f);
                    for (int dy = -extent; dy <= extent; dy++)
                        for (int dx = -extent; dx <= extent; dx++)
                            if (dx * dx + dy * dy < squared) cells.Add((d.X + ox + dx, d.Y + oy + dy));
                }
            }
        }
        return cells;
    }

    /// <summary>The cells closed to a mover of <paramref name="moverSize"/> (Positioned object_size − 1; the player is 1)
    /// by these stamped cells: <see cref="Block"/> gives the cells round a stamped one their Chebyshev distance, and a
    /// mover stands only on a value ≥ size + 1 (<c>ClientPathfinder</c>), so the cells within <paramref name="moverSize"/>
    /// of a stamped cell are closed to it as well.</summary>
    public static HashSet<(int X, int Y)> ClosedTo(IEnumerable<(int X, int Y)> stamped, int moverSize = 1)
    {
        var closed = new HashSet<(int X, int Y)>();
        foreach (var (x, y) in stamped)
            for (int dy = -moverSize; dy <= moverSize; dy++)
                for (int dx = -moverSize; dx <= moverSize; dx++)
                    closed.Add((x + dx, y + dy));
        return closed;
    }

    /// <summary><c>0x141d9d430</c>: the cells a triangle covers, in 1/16 cells with a top-left rule (cell (x, y) is the
    /// sample at 16·x, 16·y), the corners put in counter-clockwise order first.</summary>
    internal static void Triangle((float X, float Y) p1, (float X, float Y) p2, (float X, float Y) p3, Action<int, int> cell)
    {
        static int F(float v) => (int)MathF.Floor(v * 16 + 0.5f);
        int x1 = F(p1.X), y1 = F(p1.Y), x2 = F(p2.X), y2 = F(p2.Y), x3 = F(p3.X), y3 = F(p3.Y);
        if (p2.X * p3.Y + p1.X * p2.Y + p3.X * p1.Y <= p1.X * p3.Y + p2.X * p1.Y + p3.X * p2.Y)
            (x1, y1, x3, y3) = (x3, y3, x1, y1);
        int dx12 = x2 - x1, dx23 = x3 - x2, dx31 = x1 - x3;
        int dy23 = y3 - y2, dy12 = y2 - y1, dy31 = y1 - y3;
        int minX = (Math.Min(Math.Min(x1, x2), x3) + 15) >> 4, maxX = (Math.Max(Math.Max(x1, x2), x3) + 15) >> 4;
        int minY = (Math.Min(Math.Min(y1, y2), y3) + 15) >> 4, maxY = (Math.Max(Math.Max(y1, y2), y3) + 15) >> 4;
        if (maxY == minY || maxX == minX) return;
        int c1 = x3 * dy23 - y3 * dx23, c2 = x2 * dy12 - y2 * dx12, c3 = x1 * dy31 - y1 * dx31;
        if (dy23 < 0 || (dy23 == 0 && dx23 > 0)) c1++;
        if (dy12 < 0 || (dy12 == 0 && dx12 > 0)) c2++;
        if (dy31 < 0 || (dy31 == 0 && dx31 > 0)) c3++;
        c1 += minY * 16 * dx23 - minX * 16 * dy23;
        c2 += minY * 16 * dx12 - minX * 16 * dy12;
        c3 += minY * 16 * dx31 - minX * 16 * dy31;
        for (int y = minY; y <= maxY; y++)
        {
            int e1 = c1, e2 = c2, e3 = c3;
            for (int x = minX; x <= maxX; x++)
            {
                if (e1 >= 0 && e2 >= 0 && e3 >= 0) cell(x, y);
                e1 -= dy23 * 16;
                e2 -= dy12 * 16;
                e3 -= dy31 * 16;
            }
            c1 += dx23 * 16;
            c2 += dx12 * 16;
            c3 += dx31 * 16;
        }
    }

    /// <summary><c>0x141d8b430</c>: a cell of grid 0 (walk) or 1 (projectiles) that is not blocked yet becomes 0, and
    /// the cells within 4 of it (Chebyshev) take their distance when lower.</summary>
    void Block(int grid, int x, int y)
    {
        var g = Grid;
        if ((uint)x >= (uint)g.Width || (uint)y >= (uint)g.Height) return;
        byte raw = g.RawAt(x, y);
        if (grid == 0 ? (raw & 0x0f) == 0 : (raw >> 4) == 0) return;
        int y0 = Math.Max(0, y - 4), y1 = Math.Min(g.Height, y + 5);
        int x0 = Math.Max(0, x - 4), x1 = Math.Min(g.Width, x + 5);
        if (grid == 0)
        {
            for (int ny = y0; ny < y1; ny++)
            {
                int dy = Math.Abs(ny - y);
                for (int nx = x0; nx < x1; nx++)
                    g.MinWalk(nx, ny, (byte)Math.Max(Math.Abs(nx - x), dy));
            }
        }
        else
        {
            for (int ny = y0; ny < y1; ny++)
            {
                int dy = Math.Abs(ny - y);
                for (int nx = x0; nx < x1; nx++)
                    g.MinProjectile(nx, ny, (byte)Math.Max(Math.Abs(nx - x), dy));
            }
        }
    }
}
