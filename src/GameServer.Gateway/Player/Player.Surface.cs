using GameServer.Data.Terrain.Generation;

public sealed partial class Player
{
    sealed record CachedHeights(TerrainHeights.Area? Area, AreaLayout Layout, int Revision);

    volatile CachedHeights? cachedHeights;
    Dictionary<uint, HeightRectangle>? modelSurfaces;
    volatile HeightRectangle[] surfaces = [];

    // Keep the per-cell projectile path free of locks and lookups by area name.
    int? BaseSurface(int x, int y)
    {
        int revision = TerrainHeights.Forgotten;
        var current = cachedHeights;
        if (current is null || current.Revision != revision || !ReferenceEquals(current.Layout, Layout))
        {
            current = new(TerrainHeights.AreaOf(Layout, Seed), Layout, revision);
            cachedHeights = current;
        }
        return current.Area?.At(x, y);
    }

    /// <summary>Surface under a cell in this view, including movable platforms. Positive steps are up.</summary>
    public int? SurfaceSteps(int x, int y)
    {
        int? top = null;
        foreach (var r in surfaces)
            if (r.At(x, y) is int z && (top is null || z > top)) top = z;
        if (top is null) return BaseSurface(x, y);
        if ((uint)x >= (uint)Layout.GridW || (uint)y >= (uint)Layout.GridH) return null;
        if (Layout.Level is { } level)
            foreach (var r in level.Surfaces)
                if (r.At(x, y) is int z && z > top) top = z;
        return top;
    }

    /// <summary>World Z at the estimated foot position. The wire's positive direction is down.</summary>
    public float? WorldZ(double now)
    {
        var (x, y) = Walk.Position(now);
        return -SurfaceSteps(x, y) * 7.8125f;
    }

    // A hideout's generated layout can be shared by multiple accounts. Only the player's view changes on an edit.
    public void SetHideoutDoodad(uint id, HideoutCatalog.Doodad? doodad)
    {
        lock (HideoutDoodads)
        {
            if (doodad is null) HideoutDoodads.Remove(id);
            else HideoutDoodads[id] = doodad;
            if (doodad?.Model is { Length: > 0 } model && BaseSurface(doodad.X, doodad.Y) is int steps
                && ServerLevels.ModelSurface(new(model, doodad.X, doodad.Y, doodad.Rotation, Mirrored: doodad.Mirrored), steps) is { } surface)
                (modelSurfaces ??= [])[id] = surface;
            else if (modelSurfaces?.Remove(id) != true) return;
            surfaces = [.. modelSurfaces.Values];
        }
    }
}
