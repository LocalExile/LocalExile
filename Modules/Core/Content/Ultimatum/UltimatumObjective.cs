namespace GameServer.Modules.Ultimatum;

/// <summary>Round progress on the instance clock; leaving a circle pauses rather than erases its capture.</summary>
public sealed class UltimatumObjective
{
    public enum Kind { Exterminate, Survival, Defense, Conquer }
    public sealed record Circle(int X, int Y, double Seconds = 0);
    public sealed record Snapshot(Kind Kind, double Target, double Elapsed, int Kills,
        uint AltarLife, uint AltarMaximum, double CircleRadius, Circle[] Circles);
    public Snapshot State { get; private set; }
    public bool Ready => State.Kind switch
    {
        Kind.Survival => State.Elapsed >= State.Target,
        Kind.Conquer => State.Circles.Length > 0 && State.Circles.All(c => c.Seconds >= State.Target),
        Kind.Defense => State.AltarLife > 0 && State.Kills >= State.Target,
        _ => State.Kills >= State.Target,
    };
    public int Captured => State.Circles.Count(c => c.Seconds >= State.Target);
    public bool Destroyed => State.Kind == Kind.Defense && State.AltarLife == 0;
    public bool Replenishes => State.Kind is Kind.Survival or Kind.Conquer;
    /// <summary>The HUD bar's fraction. Every circle adds the seconds held in it, not only a finished one.</summary>
    public float Progress
    {
        get
        {
            double ratio = State.Kind switch
            {
                Kind.Survival => State.Elapsed / State.Target,
                Kind.Conquer => State.Circles.Length == 0 ? 0
                    : State.Circles.Sum(c => c.Seconds) / (State.Target * State.Circles.Length),
                _ => State.Kills / State.Target, // Attackers Slain and Monsters Slain
            };
            return double.IsFinite(ratio) ? (float)Math.Clamp(ratio, 0, 1) : 0;
        }
    }

    public UltimatumObjective(Kind kind, double target, uint altarLife = 0, double circleRadius = 0, Circle[]? circles = null)
        => State = new(kind, double.IsFinite(target) ? Math.Max(1, target) : 1, 0, 0, altarLife, altarLife,
            double.IsFinite(circleRadius) ? circleRadius : 0,
            circles is null ? [] : [.. circles.Where(c => c is not null && double.IsFinite(c.Seconds))
                .Select(c => c with { Seconds = Math.Clamp(c.Seconds, 0, double.IsFinite(target) ? Math.Max(1, target) : 1) })]);

    public void Kill() => State = State with { Kills = State.Kills + 1 };

    public void Advance(double seconds, int x, int y) => Advance(seconds, [(x, y)]);

    public void Advance(double seconds, IEnumerable<(int X, int Y)> positions)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return;
        if (State.Kind == Kind.Survival)
        {
            double elapsed = Math.Min(State.Target, State.Elapsed + seconds);
            if (elapsed != State.Elapsed) State = State with { Elapsed = elapsed };
            return;
        }
        if (State.Kind != Kind.Conquer) return;
        var present = positions as IReadOnlyList<(int X, int Y)> ?? positions.ToArray();
        if (present.Count == 0) return;
        var state = State;
        Circle[]? circles = null;
        for (int i = 0; i < state.Circles.Length; i++)
        {
            var c = state.Circles[i];
            if (!double.IsFinite(c.Seconds) || c.Seconds >= state.Target) continue;
            if (!double.IsFinite(state.CircleRadius) || state.CircleRadius <= 0) continue;
            bool inside = false;
            for (int j = 0; j < present.Count; j++)
            {
                var (x, y) = present[j];
                double dx = x - (double)c.X, dy = y - (double)c.Y;
                if (dx * dx + dy * dy <= state.CircleRadius * state.CircleRadius)
                { inside = true; break; }
            }
            if (!inside) continue;
            double next = Math.Min(state.Target, c.Seconds + seconds);
            if (next == c.Seconds) continue;
            circles ??= state.Circles.ToArray();
            circles[i] = c with { Seconds = next };
        }
        if (circles is not null) State = state with { Circles = circles };
    }

    public void Damage(uint damage) => State = State with { AltarLife = State.AltarLife - Math.Min(damage, State.AltarLife) };

    public static UltimatumObjective? Restore(Snapshot s)
    {
        if (!Enum.IsDefined(s.Kind) || !double.IsFinite(s.Target) || s.Target is < 1 or > 3600
            || !double.IsFinite(s.Elapsed) || s.Elapsed < 0 || s.Elapsed > s.Target || s.Kills < 0
            || s.AltarLife > s.AltarMaximum || s.Circles is null || s.Circles.Length > 8
            || !double.IsFinite(s.CircleRadius) || s.CircleRadius is < 0 or > 100
            || s.Kind == Kind.Defense && s.AltarMaximum == 0
            || s.Kind == Kind.Conquer && (s.Circles.Length == 0 || s.CircleRadius <= 0)
            || s.Circles.Any(c => c is null || !double.IsFinite(c.Seconds) || c.Seconds < 0 || c.Seconds > s.Target)) return null;
        return new(s.Kind, s.Target) { State = s with { Circles = s.Circles.ToArray() } };
    }
}
