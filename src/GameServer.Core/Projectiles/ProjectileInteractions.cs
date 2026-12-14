namespace GameServer.Core.Projectiles;

public enum ProjectileInteractionKind { Augment, Solid, ForceWall }

/// <summary>Dynamic projectile surface, separate from actor walkability and damage targets.
/// The host owns lifetime and owner filters; capacity is consumed atomically in event order.</summary>
public sealed record ProjectileInteraction(long Id, ProjectileInteractionKind Kind, ProjectileVector Start, ProjectileVector End)
{
    public int? Team { get; init; }
    public int Capacity { get; set; } = int.MaxValue;
    public double DamageMultiplier { get; init; } = 1;
    public long StartsAt { get; init; }
    public long EndsAt { get; init; } = long.MaxValue;
    public Action? Depleted { get; init; }
    public Action<ProjectileEntity>? OnAugment { get; init; }
}

public sealed partial class ProjectileRuntime
{
    public List<ProjectileInteraction> Interactions { get; } = [];

    static double? Crossing(ProjectileVector from, ProjectileVector to, ProjectileInteraction wall)
    {
        static double Cross(ProjectileVector a, ProjectileVector b) => a.X * b.Y - a.Y * b.X;
        var r = to - from; var s = wall.End - wall.Start;
        double denominator = Cross(r, s);
        if (Math.Abs(denominator) < 1e-12) return null;
        double t = Cross(wall.Start - from, s) / denominator;
        double u = Cross(wall.Start - from, r) / denominator;
        return t is >= 0 and <= 1 && u is >= 0 and <= 1 ? t : null;
    }

    void Interact(ProjectileEntity p, ProjectileInteraction wall, IReadOnlyList<ProjectileActor> actors)
    {
        p.Interactions.Add(wall.Id);
        if (wall.Capacity <= 0) return;
        wall.Capacity--;
        if (wall.Capacity == 0) wall.Depleted?.Invoke();
        // Ordinary contact precedes the Wall of Force's modifier for the continuing flight.
        if (wall.Kind == ProjectileInteractionKind.ForceWall && p.Profile.ContactAreaOnForceWall
            && AllowsTerminalArea(p) && (p.Phase == 0 || p.Profile.ContactAreaOnReturn)
            && p.Profile.ContactArea is { RequiresEnemyHit: false } area)
            Area(p, area);
        p.DamageMultiplier *= wall.DamageMultiplier;
        if (wall.Kind == ProjectileInteractionKind.Augment) wall.OnAugment?.Invoke(p);
        if (wall.Kind == ProjectileInteractionKind.Solid) End(p, ProjectileEndReason.Terrain);
        if (wall.Kind != ProjectileInteractionKind.ForceWall) return;

        p.ContactedForceWall = true;
        var along = wall.End - wall.Start;
        var normal = new ProjectileVector(-along.Y, along.X).Unit;
        double incoming = p.Direction.Dot(normal);
        var face = p.Position - normal * (0.001 * Math.Sign(incoming));
        var target = p.Profile.CannotChain ? null : Nearby(p, actors).FirstOrDefault(a =>
            a.CanBeChainTarget && (a.Position(Now) - p.Position).Dot(normal) * incoming < 0
            && world.TraceTerrain(face, a.Position(Now)) is null);
        if (target is null)
        {
            End(p, ProjectileEndReason.Terrain);
            return;
        }

        // The wall supplies this jump without spending a chain that belongs to the projectile.
        p.CompletedChains++;
        p.TerrainLeg = null;
        p.Direction = (target.Position(Now) - p.Position).Unit;
        p.Remaining = p.Profile.Range;
        Publish(ProjectileEventKind.Redirect, p);
    }
}
