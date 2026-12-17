namespace GameServer.Modules.Wildwood;

/// <summary>
/// Server-side simulation of the Viridian Wildwood's darkness bitmap, distance-based Sacred Wisp fuel,
/// <c>featureroom</c> clearing auto-reveals, and <c>azmeri_darkness_debuff</c> (Ebon Affliction) stacking.
/// Grid geometry and light-radius interpolation mirror client <c>ClientAzmeri</c> (4×4 sub-cells per tile,
/// 23 walk cells per tile, 5.75 walk cells per sub-cell).
/// </summary>
public sealed class WildwoodDarkness
{
    public const int CellsPerTile = 23;
    public const int SubCellsPerTile = 4;
    public const float SubCellSize = CellsPerTile / (float)SubCellsPerTile; // 5.75f
    public const float HalfSubCell = SubCellSize * 0.5f;                    // 2.875f
    public const float BaseMinRadius = 60f;
    public const float BaseMaxRadius = 90f;
    public const uint DefaultMaxFuel = 1000;
    public const int MaxDarknessStacks = 10;
    public const double SecondsPerDarknessStack = 0.6;
    public const double SecondsPerDarknessDecay = 1.0;

    // Newly revealed sub-cells per unit of fuel (~4500-5500 sub-cells across a 48x48 woods lets players explore 2-3 clearings).
    const double SubCellsPerFuelUnit = 4.5;

    public sealed class FeatureRoomMarker(int centerX, int centerY, int radius)
    {
        public int CenterX { get; } = centerX;
        public int CenterY { get; } = centerY;
        public int Radius { get; } = radius;
        public bool Revealed { get; set; }
    }

    public int SubTileX { get; }
    public int SubTileY { get; }
    public int SubTileW { get; }
    public int SubTileH { get; }
    public int GridW { get; }
    public int GridH { get; }
    public int MinCellX => SubTileX * CellsPerTile;
    public int MinCellY => SubTileY * CellsPerTile;
    public int MaxCellX => (SubTileX + SubTileW) * CellsPerTile;
    public int MaxCellY => (SubTileY + SubTileH) * CellsPerTile;

    public float MinRadius { get; }
    public float MaxRadius { get; }
    public uint MaxFuel { get; }
    public uint RemainingFuel { get; private set; }
    public int LastX { get; private set; }
    public int LastY { get; private set; }

    readonly byte[] _grid;
    readonly List<FeatureRoomMarker> _featureRooms;
    readonly List<AzmeriRuleset.LightBurst> _bursts = [];
    double _fuelBurnRemainder;

    public ReadOnlySpan<byte> Grid => _grid;
    public IReadOnlyList<FeatureRoomMarker> FeatureRooms => _featureRooms;
    public IReadOnlyList<AzmeriRuleset.LightBurst> Bursts => _bursts;

    public WildwoodDarkness(
        int subTileX,
        int subTileY,
        int subTileW,
        int subTileH,
        IReadOnlyList<FeatureRoomMarker>? featureRooms = null,
        uint maxFuel = DefaultMaxFuel,
        int minRadiusPlusPct = 0,
        int maxRadiusPlusPct = 0)
    {
        if (subTileW <= 0 || subTileH <= 0)
            throw new ArgumentOutOfRangeException(nameof(subTileW), "Wildwood sub-area tile dimensions must be positive.");
        SubTileX = subTileX;
        SubTileY = subTileY;
        SubTileW = subTileW;
        SubTileH = subTileH;
        GridW = subTileW * SubCellsPerTile;
        GridH = subTileH * SubCellsPerTile;
        _grid = new byte[GridW * GridH];
        _featureRooms = featureRooms is null ? [] : [.. featureRooms];
        MaxFuel = Math.Max(1u, maxFuel);
        RemainingFuel = MaxFuel;
        MinRadius = Math.Max(10f, BaseMinRadius * (1f + minRadiusPlusPct * 0.01f));
        MaxRadius = Math.Max(MinRadius, BaseMaxRadius * (1f + maxRadiusPlusPct * 0.01f));
    }

    /// <summary>Current illumination radius in walk cells, matching the client's linear fuel lerp.</summary>
    public int CurrentRadius =>
        RemainingFuel == 0 ? 0 : (int)(MinRadius + (MaxRadius - MinRadius) * ((float)RemainingFuel / MaxFuel));

    /// <summary>Whether walk cell <c>(x, y)</c> lies inside the Wildwood sub-area bounding box.</summary>
    public bool ContainsCell(int x, int y) =>
        x >= MinCellX && x < MaxCellX && y >= MinCellY && y < MaxCellY;

    /// <summary>Whether walk cell <c>(x, y)</c> is illuminated (cells outside the Wildwood bounds count as lit).</summary>
    public bool IsRevealed(int x, int y)
    {
        if (!ContainsCell(x, y)) return true;
        int gx = (int)((x - MinCellX) / SubCellSize);
        int gy = (int)((y - MinCellY) / SubCellSize);
        if ((uint)gx >= (uint)GridW || (uint)gy >= (uint)GridH) return false;
        return _grid[gy * GridW + gx] > 0;
    }

    /// <summary>Initializes the tracker at the Wildwood landing spot and reveals the entrance circle without spending fuel.</summary>
    public void SeedEntrance(int x, int y)
    {
        LastX = x;
        LastY = y;
        int radius = Math.Max(CurrentRadius, (int)MinRadius);
        BurnSegment(x, y, x, y, radius);
    }

    static readonly List<int> NoRooms = [];

    /// <summary>
    /// Advances a single shared tracker to <c>(x, y)</c> from its own last cell. Prefer the explicit
    /// <see cref="Advance(int, int, int, int)"/> overload for co-op, where each player has their own segment.
    /// </summary>
    public (bool FuelChanged, List<int> NewlyRevealedRooms) Advance(int x, int y)
    {
        if (!ContainsCell(x, y)) return (false, NoRooms);
        int prevX = LastX == 0 && LastY == 0 ? x : LastX;
        int prevY = LastX == 0 && LastY == 0 ? y : LastY;
        LastX = x;
        LastY = y;
        return Advance(prevX, prevY, x, y);
    }

    /// <summary>
    /// Advances the Sacred Wisp tracker from <c>(prevX, prevY)</c> to <c>(x, y)</c>: burns newly uncovered darkness
    /// along that player's movement segment, drains fuel only for newly cleared sub-cells (walking over already-lit
    /// ground spends zero fuel), and checks <c>featureroom</c> auto-reveals. Returns whether fuel changed and any
    /// newly revealed clearing indices.
    /// </summary>
    public (bool FuelChanged, List<int> NewlyRevealedRooms) Advance(int prevX, int prevY, int x, int y)
    {
        List<int>? newlyRevealed = null;
        if (!ContainsCell(x, y)) return (false, NoRooms);
        if (!ContainsCell(prevX, prevY)) { prevX = x; prevY = y; }

        uint beforeFuel = RemainingFuel;
        if (RemainingFuel > 0)
        {
            int radius = CurrentRadius;
            int newlyLit = BurnSegment(prevX, prevY, x, y, radius);
            if (newlyLit > 0)
            {
                _fuelBurnRemainder += newlyLit / SubCellsPerFuelUnit;
                uint spend = (uint)Math.Floor(_fuelBurnRemainder);
                if (spend > 0)
                {
                    _fuelBurnRemainder -= spend;
                    RemainingFuel = spend >= RemainingFuel ? 0 : RemainingFuel - spend;
                }
            }

            // Mirror FUN_141fb60f0: stepping within a feature room's radius triggers its 2s reveal burst.
            for (int i = 0; i < _featureRooms.Count; i++)
            {
                var room = _featureRooms[i];
                if (room.Revealed) continue;
                long dx = x - room.CenterX;
                long dy = y - room.CenterY;
                long r = room.Radius;
                if (dx * dx + dy * dy <= r * r)
                {
                    room.Revealed = true;
                    (newlyRevealed ??= []).Add(i);
                    var burst = new AzmeriRuleset.LightBurst(
                        Elapsed: 0f,
                        Duration: 2f,
                        X: x,
                        Y: y,
                        Radius: room.Radius * 2 + 60,
                        HasSecond: true,
                        X2: room.CenterX,
                        Y2: room.CenterY,
                        Radius2: room.Radius);
                    _bursts.Add(burst);
                    BurnCircle(room.CenterX, room.CenterY, room.Radius + 24);
                }
            }
        }

        return (RemainingFuel != beforeFuel, newlyRevealed ?? NoRooms);
    }

    /// <summary>Restores Sacred Wisp fuel (capped at <see cref="MaxFuel"/>) and returns true if fuel increased.</summary>
    public bool RefillFuel(uint amount)
    {
        if (amount == 0 || RemainingFuel >= MaxFuel) return false;
        RemainingFuel = Math.Min(MaxFuel, RemainingFuel + amount);
        return true;
    }

    /// <summary>Adds an active light burst (e.g. from <c>AzmeriLightBomb</c>) and reveals its footprint on the server grid.</summary>
    public AzmeriRuleset.LightBurst AddBurst(int x, int y, int radius, float duration = 2.0f)
    {
        var burst = new AzmeriRuleset.LightBurst(0f, duration, x, y, radius);
        _bursts.Add(burst);
        BurnCircle(x, y, radius);
        return burst;
    }

    /// <summary>Advances active light burst timers and removes completed bursts.</summary>
    public void TickBursts(float dt)
    {
        if (dt <= 0f || _bursts.Count == 0) return;
        for (int i = _bursts.Count - 1; i >= 0; i--)
        {
            float elapsed = _bursts[i].Elapsed + dt;
            if (elapsed >= _bursts[i].Duration) _bursts.RemoveAt(i);
            else _bursts[i] = _bursts[i] with { Elapsed = elapsed };
        }
    }

    /// <summary>Builds a Mode 0 wire snapshot for the shared tracker reflecting the current darkness bitmap, bursts, and revealed rooms.</summary>
    public byte[] BuildSnapshot(byte rulesetRow = AzmeriRuleset.RulesetRow) => BuildSnapshot(LastX, LastY, rulesetRow);

    /// <summary>Builds a Mode 0 wire snapshot for a player's tracker at <c>(trackerX, trackerY)</c>.</summary>
    public byte[] BuildSnapshot(int trackerX, int trackerY, byte rulesetRow = AzmeriRuleset.RulesetRow)
    {
        Span<bool> revealed = _featureRooms.Count <= 64
            ? stackalloc bool[_featureRooms.Count]
            : new bool[_featureRooms.Count];
        for (int i = 0; i < _featureRooms.Count; i++) revealed[i] = _featureRooms[i].Revealed;
        return AzmeriRuleset.Snapshot(trackerX, trackerY, RemainingFuel, MaxFuel, revealed, _bursts, _grid, rulesetRow);
    }

    int BurnCircle(int cx, int cy, int radius) => BurnSegment(cx, cy, cx, cy, radius);

    int BurnSegment(int x0, int y0, int x1, int y1, int radius)
    {
        if (radius <= 0) return 0;
        int minX = Math.Min(x0, x1) - radius - 1;
        int maxX = Math.Max(x0, x1) + radius + 1;
        int minY = Math.Min(y0, y1) - radius - 1;
        int maxY = Math.Max(y0, y1) + radius + 1;

        int gx0 = Math.Clamp((int)MathF.Floor((minX - MinCellX) / SubCellSize), 0, GridW - 1);
        int gx1 = Math.Clamp((int)MathF.Ceiling((maxX - MinCellX) / SubCellSize), 0, GridW - 1);
        int gy0 = Math.Clamp((int)MathF.Floor((minY - MinCellY) / SubCellSize), 0, GridH - 1);
        int gy1 = Math.Clamp((int)MathF.Ceiling((maxY - MinCellY) / SubCellSize), 0, GridH - 1);

        float segDx = x1 - x0;
        float segDy = y1 - y0;
        float segLenSq = segDx * segDx + segDy * segDy;
        float rF = radius;
        float rSq = rF * rF;
        int newlyLit = 0;

        for (int gy = gy0; gy <= gy1; gy++)
        {
            float py = MinCellY + gy * SubCellSize + HalfSubCell;
            int rowOffset = gy * GridW;
            for (int gx = gx0; gx <= gx1; gx++)
            {
                float px = MinCellX + gx * SubCellSize + HalfSubCell;
                float distSq;
                if (segLenSq <= 0.0001f)
                {
                    float dx = px - x0;
                    float dy = py - y0;
                    distSq = dx * dx + dy * dy;
                }
                else
                {
                    float t = Math.Clamp(((px - x0) * segDx + (py - y0) * segDy) / segLenSq, 0f, 1f);
                    float cx = x0 + t * segDx;
                    float cy = y0 + t * segDy;
                    float dx = px - cx;
                    float dy = py - cy;
                    distSq = dx * dx + dy * dy;
                }

                if (distSq > rSq) continue;
                float dist = MathF.Sqrt(distSq);
                int intensity = (int)((1f - dist / rF) * 255f);
                if (intensity <= 0) intensity = 1;
                if (intensity > 255) intensity = 255;

                int idx = rowOffset + gx;
                byte oldVal = _grid[idx];
                if (oldVal == 0) newlyLit++;
                if (intensity > oldVal) _grid[idx] = (byte)intensity;
            }
        }
        return newlyLit;
    }

    /// <summary>Per-player Ebon Affliction darkness exposure state.</summary>
    public sealed class Exposure
    {
        public int Stacks { get; private set; }
        double _accumulator;

        /// <summary>Advances darkness exposure by <paramref name="dt"/> seconds. Returns whether stack count changed and whether ejection (10 stacks) triggered.</summary>
        public (bool Changed, bool ShouldEject) Tick(bool inDarkness, double dt)
        {
            if (dt <= 0) return (false, false);
            int before = Stacks;
            if (inDarkness)
            {
                _accumulator += dt;
                while (_accumulator >= SecondsPerDarknessStack && Stacks < MaxDarknessStacks)
                {
                    _accumulator -= SecondsPerDarknessStack;
                    Stacks++;
                }
            }
            else if (Stacks > 0)
            {
                _accumulator += dt;
                while (_accumulator >= SecondsPerDarknessDecay && Stacks > 0)
                {
                    _accumulator -= SecondsPerDarknessDecay;
                    Stacks--;
                }
                if (Stacks == 0) _accumulator = 0;
            }
            else
            {
                _accumulator = 0;
            }

            return (Stacks != before, Stacks >= MaxDarknessStacks);
        }

        public void Reset()
        {
            Stacks = 0;
            _accumulator = 0;
        }
    }
}
