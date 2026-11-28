using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;

/// <summary>
/// Spark's wander, as the client draws its own sparks (3.29.3c, Spark action vtable 0x1435172b0). Each spark seeds the
/// client's small generator (0x14146fcd0, TinyMT32's key initializer) from [use sequence, 2 + its index in the volley,
/// the cast's repeats left (+0x2d0, SpellRepeats), owner id] (Frida 2026-10-31: 524 sparks). Its first leg (0x141b384a0) draws its life, a 15–25-cell length toward
/// its aim point and a 0.8–1.2 speed factor; each later leg (0x141b38350) draws a turn of ±45°, or of 0–360° after
/// terrain stopped it (0x141b38910), a length (0x141b38b80) and a speed factor (0x141b38b10). Every draw is the
/// client's float range (0x1404ce9b0), all in single precision as the client computes it.
/// </summary>
public sealed class SparkLegs : IProjectileLegs
{
    AnimationVariantSelector.NativeRandom random;
    readonly double baseSpeed;
    readonly bool unpredictable;
    readonly ushort sequence;
    readonly int index;
    readonly uint repeatsLeft;
    readonly uint owner;
    double effectiveBaseSpeed;
    bool started;
    float heading;

    public SparkLegs(ushort sequence, int index, uint owner, double lifeSeconds, int randomDurationPercent, double baseSpeed,
        uint repeatsLeft = 0) : this(sequence, index, owner, lifeSeconds, randomDurationPercent, baseSpeed, repeatsLeft, false) { }

    public SparkLegs(ushort sequence, int index, uint owner, double lifeSeconds, int randomDurationPercent, double baseSpeed,
        uint repeatsLeft, bool unpredictable)
    {
        random = new([sequence, (uint)(index + 2), repeatsLeft, owner]);
        this.sequence = sequence; this.index = index;
        this.repeatsLeft = repeatsLeft; this.owner = owner;
        this.baseSpeed = baseSpeed;
        effectiveBaseSpeed = baseSpeed;
        this.unpredictable = unpredictable;
        float life = (float)lifeSeconds, spread = life * Math.Min(randomDurationPercent, 100) / 100f;
        Lifetime = Draw(life - spread, life + spread);
    }

    public double Lifetime { get; }

    public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double launchSpeed)
    {
        // On return (after the first leg has already begun), retail Spark::FirstLeg (0x141b384a0) re-seeds TinyMT32
        // without re-drawing Lifetime and steers its next wander leg toward the return target at the return base speed.
        if (started)
            random = new([sequence, (uint)(index + 2), repeatsLeft, owner]);
        effectiveBaseSpeed = launchSpeed > 0 ? launchSpeed : baseSpeed;
        return First(from, aim);
    }

    public ProjectileLeg First(ProjectileVector from, ProjectileVector aim)
    {
        started = true;
        float length = Length();
        var (x, y) = Cell(from);
        int dx = (int)Math.Floor(aim.X) - x, dy = (int)Math.Floor(aim.Y) - y;
        if (dx == 0 && dy == 0) dx = 1;
        float scale = length / MathF.Sqrt(dx * dx + dy * dy);
        heading = MathF.Atan2(dy, dx);
        var leg = new ProjectileLeg(new(x + (int)MathF.Round(dx * scale), y + (int)MathF.Round(dy * scale)), Speed());
        if (ServerTrace.Projectiles)
            Console.WriteLine($"[gateway] spark seq={sequence} index={index} at=({x}, {y}) aim=({x + dx}, {y + dy}) first={leg.Target}");
        return leg;
    }

    public ProjectileLeg Next(ProjectileVector from, bool blocked)
    {
        const float Turn = 45 * 0.017453292f, Tau = 6.2831855f;
        heading += blocked ? Draw(0, Tau) : Draw(-Turn, Turn);
        while (heading < 0) heading += Tau;
        while (heading > Tau) heading -= Tau;
        float length = Length();
        var (x, y) = Cell(from);
        return new(new(x + (int)(MathF.Cos(heading) * length), y + (int)(MathF.Sin(heading) * length)), Speed());
    }

    // Both leg constructors read these ranges for native behaviour 6, preserving their draw order.
    float Length() => unpredictable ? Draw(10, 40) : Draw(15, 25);

    double Speed()
    {
        float variation = unpredictable ? .9f : .2f;
        return Draw(1 - variation, 1 + variation) * (float)effectiveBaseSpeed;
    }

    // The client's cell is its integer position; a leg that arrived sits exactly on its target.
    static (int X, int Y) Cell(ProjectileVector p) => ((int)Math.Floor(p.X + 1e-6), (int)Math.Floor(p.Y + 1e-6));

    float Draw(float lo, float hi) => random.Range(lo, hi);
}
