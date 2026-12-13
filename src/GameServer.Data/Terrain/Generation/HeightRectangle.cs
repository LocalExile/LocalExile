namespace GameServer.Data.Terrain.Generation;

/// <summary>0x141d880a0: one map +0x130 surface. Each cell holds a signed offset from the base in height steps.
/// A hole (-128) lets another surface or the underlying tile show through.</summary>
public sealed record HeightRectangle(int X, int Y, int Width, int Height, int BaseSteps, sbyte[] Offsets)
{
    public int? At(int x, int y)
    {
        int u = x - X, v = y - Y;
        if ((uint)u >= (uint)Width || (uint)v >= (uint)Height) return null;
        sbyte offset = Offsets[v * Width + u];
        return offset == sbyte.MinValue ? null : BaseSteps + offset;
    }

    /// <summary>Rasterise a fixed Hull in the same frame and at the same cell samples as walk collision.
    /// Height triangles store (x, y, steps) triples. Slopes interpolate before rounding to a signed offset.</summary>
    public static HeightRectangle? FromHull(DoodadHull hull, PlacedDoodad d, int baseSteps)
    {
        if (!hull.HasHeight) return null;
        float c = MathF.Cos(d.Angle) * d.Scale, s = MathF.Sin(d.Angle) * d.Scale;
        (float X, float Y) Turn(float x, float y)
        {
            if (d.Mirrored) x = -x;
            return (x * c - y * s, x * s + y * c);
        }

        var cells = new Dictionary<(int X, int Y), sbyte>();
        void Set(int x, int y, float z)
        {
            var value = (sbyte)Math.Clamp(MathF.Floor(z * d.Scale + .5f), -127, 127);
            if (!cells.TryGetValue((x, y), out var old) || old < value) cells[(x, y)] = value;
        }

        foreach (var t in hull.HeightTriangles)
        {
            var a = Turn(t[0], t[1]);
            var b = Turn(t[3], t[4]);
            var e = Turn(t[6], t[7]);
            float bx = b.X - a.X, by = b.Y - a.Y, ex = e.X - a.X, ey = e.Y - a.Y;
            float det = bx * ey - by * ex;
            if (det == 0) continue;
            float dzdx = ((t[5] - t[2]) * ey - (t[8] - t[2]) * by) / det;
            float dzdy = ((t[8] - t[2]) * bx - (t[5] - t[2]) * ex) / det;
            Walkability.Triangle(a, b, e, (x, y) => Set(x, y, t[2] + (x - a.X) * dzdx + (y - a.Y) * dzdy));
        }
        foreach (var (x, y, z, radius) in hull.HeightCircles)
        {
            var (cx, cy) = Turn(x, y);
            int ox = (int)MathF.Floor(cx + .5f), oy = (int)MathF.Floor(cy + .5f);
            float r = radius * d.Scale;
            int extent = (int)MathF.Floor(r + .5f), squared = (int)MathF.Floor(r * r + .5f);
            for (int dy = -extent; dy <= extent; dy++)
                for (int dx = -extent; dx <= extent; dx++)
                    if (dx * dx + dy * dy < squared) Set(ox + dx, oy + dy, z);
        }
        if (cells.Count == 0) return null;
        int left = cells.Keys.Min(p => p.X), top = cells.Keys.Min(p => p.Y);
        int width = cells.Keys.Max(p => p.X) - left + 1, height = cells.Keys.Max(p => p.Y) - top + 1;
        var offsets = new sbyte[width * height];
        Array.Fill(offsets, sbyte.MinValue);
        foreach (var ((x, y), offset) in cells) offsets[(y - top) * width + x - left] = offset;
        return new(d.X + left, d.Y + top, width, height, baseSteps, offsets);
    }
}
