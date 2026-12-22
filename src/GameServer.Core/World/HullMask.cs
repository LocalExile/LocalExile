namespace GameServer.Core.World;

/// <summary>
/// Compact immutable distance-field mask of a static object's rasterized Hull (<c>0x141d8ad70</c> → <c>0x141d8b430</c>).
/// Each cell stores the client walk value cap stamped by the hull (0 on stamped cells, 1..4 by Chebyshev distance
/// within the 4-cell apron, 5 for unaffected cells). A mover with <c>threshold = moverSize + 1</c> is blocked iff the
/// stored value is strictly less than <paramref name="threshold"/>.
/// </summary>
public sealed class HullMask
{
    public const byte Unblocked = 5;

    public int MinX { get; }
    public int MinY { get; }
    public int Width { get; }
    public int Height { get; }
    public int OriginX { get; }
    public int OriginY { get; }
    /// <summary>Maximum Chebyshev distance from (<see cref="OriginX"/>, <see cref="OriginY"/>) to any stamped (0-value) cell.</summary>
    public int StampedExtent { get; }
    /// <summary>Maximum Chebyshev distance from (<see cref="OriginX"/>, <see cref="OriginY"/>) to any cell with value &lt; 5 (includes the 4-cell apron).</summary>
    public int MaxExtent { get; }
    /// <summary>Row-major array of size <see cref="Width"/> × <see cref="Height"/> holding values 0..5.</summary>
    public byte[] Values { get; }

    public HullMask(int minX, int minY, int width, int height, int originX, int originY, int stampedExtent, int maxExtent, byte[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (width <= 0 || height <= 0 || values.Length != width * height)
            throw new ArgumentException($"Invalid HullMask dimensions {width}x{height} for length {values.Length}.", nameof(values));
        MinX = minX;
        MinY = minY;
        Width = width;
        Height = height;
        OriginX = originX;
        OriginY = originY;
        StampedExtent = Math.Max(0, stampedExtent);
        MaxExtent = Math.Max(0, maxExtent);
        Values = values;
    }

    /// <summary>Whether a mover with <paramref name="threshold"/> (<c>moverSize + 1</c>) is blocked at world cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public bool Blocks(int x, int y, int threshold)
    {
        int lx = x - MinX, ly = y - MinY;
        if ((uint)lx >= (uint)Width || (uint)ly >= (uint)Height) return false;
        return Values[ly * Width + lx] < threshold;
    }

    /// <summary>Stamps each cell to 0 and its Chebyshev neighborhood [-4..+4] to <c>min(existing, max(|dx|, |dy|))</c>,
    /// matching <c>0x141d8b430</c>. Returns null when <paramref name="stamped"/> is empty.</summary>
    public static HullMask? FromStampedCells(IEnumerable<(int X, int Y)> stamped, int originX, int originY)
    {
        List<(int X, int Y)> cells = stamped is ICollection<(int X, int Y)> col
            ? new(col.Count)
            : [];
        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        foreach (var cell in stamped)
        {
            cells.Add(cell);
            if (cell.X < minX) minX = cell.X;
            if (cell.X > maxX) maxX = cell.X;
            if (cell.Y < minY) minY = cell.Y;
            if (cell.Y > maxY) maxY = cell.Y;
        }
        if (cells.Count == 0) return null;

        // 0x141d8b430 writes Chebyshev distances 0..4 around each stamped cell.
        const int Apron = 4;
        int gridMinX = minX - Apron;
        int gridMinY = minY - Apron;
        int width = (maxX + Apron) - gridMinX + 1;
        int height = (maxY + Apron) - gridMinY + 1;
        var values = new byte[width * height];
        Array.Fill(values, Unblocked);

        for (int i = 0; i < cells.Count; i++)
        {
            var (cx, cy) = cells[i];
            int lx0 = cx - gridMinX;
            int ly0 = cy - gridMinY;
            for (int dy = -Apron; dy <= Apron; dy++)
            {
                int row = (ly0 + dy) * width;
                int ady = dy < 0 ? -dy : dy;
                for (int dx = -Apron; dx <= Apron; dx++)
                {
                    int adx = dx < 0 ? -dx : dx;
                    byte dist = (byte)(adx > ady ? adx : ady);
                    int idx = row + lx0 + dx;
                    if (dist < values[idx]) values[idx] = dist;
                }
            }
        }

        int stampedExtent = Math.Max(
            Math.Max(Math.Abs(minX - originX), Math.Abs(maxX - originX)),
            Math.Max(Math.Abs(minY - originY), Math.Abs(maxY - originY)));
        int extX0 = Math.Abs(gridMinX - originX);
        int extX1 = Math.Abs((gridMinX + width - 1) - originX);
        int extY0 = Math.Abs(gridMinY - originY);
        int extY1 = Math.Abs((gridMinY + height - 1) - originY);
        int maxExtent = Math.Max(Math.Max(extX0, extX1), Math.Max(extY0, extY1));
        return new HullMask(gridMinX, gridMinY, width, height, originX, originY, stampedExtent, maxExtent, values);
    }
}
