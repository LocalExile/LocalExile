using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>The functional furniture and NPCs of a hideout, placed on its own floor rather than Lush's coordinates.</summary>
public sealed record HideoutScene(HideoutCatalog.Doodad Stash, (int X, int Y) Guild,
    HideoutCatalog.Doodad Bench, (int X, int Y) LargeStation, HideoutCatalog.Doodad Device, IReadOnlyList<NpcCatalog.Placement> Npcs)
{
    /// <summary>A reserved spot, for a module's furniture.</summary>
    public (int X, int Y) SmallStation { get; init; }

    /// <summary>A second reserved spot, separate from <see cref="SmallStation"/>, for another module's furniture.</summary>
    public (int X, int Y) SmallStation2 { get; init; }

    /// <summary>A third reserved spot for league lockers (Expedition Locker).</summary>
    public (int X, int Y) SmallStation3 { get; init; }

    /// <summary>A fourth reserved spot for league lockers (Sentinel Locker).</summary>
    public (int X, int Y) SmallStation4 { get; init; }

    /// <summary>Where the character has moved things, by editor key.</summary>
    public IReadOnlyDictionary<string, HideoutPlacement>? Saved { get; init; }

    /// <summary>Where a module's station stands: moved by the character, else its reserved spot.</summary>
    public (int X, int Y, float Rotation) Station(HideoutSlot slot, string editorKey)
    {
        if (Saved?.TryGetValue(editorKey, out var moved) == true) return (moved.X, moved.Y, moved.Rotation);
        var (x, y) = slot switch
        {
            HideoutSlot.Large => LargeStation,
            HideoutSlot.Small2 => SmallStation2,
            HideoutSlot.Small3 => SmallStation3,
            HideoutSlot.Small4 => SmallStation4,
            _ => SmallStation,
        };
        return (x, y, 0);
    }

    public static HideoutScene Build(HideoutCatalog.Hideout hideout, HideoutCatalog.Hideout fallback, Func<int, int, bool>? walkable) =>
        Build(hideout, fallback, walkable, null);

    public static HideoutScene Build(HideoutCatalog.Hideout hideout, HideoutCatalog.Hideout fallback,
        Func<int, int, bool>? walkable, Func<HideoutCatalog.Doodad, IReadOnlyList<(int X, int Y)>>? deviceOffsets)
    {
        var waypoint = hideout.First(WaypointObject.MetadataPath) ?? fallback.First(WaypointObject.MetadataPath)!;
        var origin = fallback.First(WaypointObject.MetadataPath)!;
        var occupied = new List<(int X, int Y, int Size)> { (waypoint.X, waypoint.Y, 4) };

        (int X, int Y)? Find(int x, int y, int radius, IReadOnlyList<(int X, int Y)>? offsets = null)
        {
            bool Clear(int px, int py, int size)
            {
                if (px < size || py < size || occupied.Any(o => Math.Abs(o.X - px) < o.Size + size + 3
                    && Math.Abs(o.Y - py) < o.Size + size + 3)) return false;
                for (int dx = -size; dx <= size; dx++)
                    for (int dy = -size; dy <= size; dy++)
                        if (walkable?.Invoke(px + dx, py + dy) == false) return false;
                return true;
            }
            bool Fits(int px, int py)
            {
                if (!Clear(px, py, radius)) return false;
                if (offsets is not null)
                    foreach (var (dx, dy) in offsets)
                        if (!Clear(px + dx, py + dy, 0)) return false;
                return true;
            }
            for (int r = 0; r <= 128; r++)
                for (int dy = -r; dy <= r; dy++)
                    foreach (int dx in r == 0 ? new[] { 0 } : new[] { -r, r })
                    {
                        if (Fits(x + dx, y + dy)) return (x + dx, y + dy);
                        if (Fits(x + dy, y + dx)) return (x + dy, y + dx);
                    }
            return null;
        }

        (int X, int Y) Place(int x, int y, int size)
        {
            var at = Find(x, y, size) ?? throw new InvalidOperationException($"No clear hideout floor near ({x},{y}) in {hideout.AreaId}");
            occupied.Add((at.X, at.Y, size));
            return at;
        }

        HideoutCatalog.Doodad Template(string type) => hideout.First(type) ?? fallback.First(type)!;
        var stash = Template(StashObject.MetadataPath);
        var (sx, sy) = Place(stash.X, stash.Y, 2);
        stash = stash with { X = sx, Y = sy };
        var guild = Place(sx - 6, sy - 6, 2);
        var bench = Template(HideoutCatalog.CraftingBenchType);
        var (bx, by) = Place(guild.X - 12, guild.Y + 12, 2);
        bench = bench with { X = bx, Y = by };
        // Reserved whatever the modules are, so taking one away moves nothing else.
        var large = Place(bx - 18, by + 18, 8);
        var device = hideout.Doodads.FirstOrDefault(HideoutCatalog.IsPlaced) ?? fallback.Doodads.First(HideoutCatalog.IsPlaced);
        // Prefer the established Lush placement and the spot beside the waypoint in other templates.
        var (mx, my) = Place(hideout.AreaId == HideoutCatalog.DefaultArea ? device.X : waypoint.X + 20,
            hideout.AreaId == HideoutCatalog.DefaultArea ? device.Y : waypoint.Y + 20, 4);
        var npcs = new List<NpcCatalog.Placement>();
        foreach (var npc in NpcCatalog.HideoutNpcs)
        {
            var (x, y) = Place(waypoint.X + npc.X - origin.X, waypoint.Y + npc.Y - origin.Y, 4);
            npcs.Add(npc with { X = x, Y = y });
        }
        var small = Place(sx + 16, sy + 16, 4);
        var small2 = Place(small.X + 12, small.Y, 4);
        var small3 = Place(small.X, small.Y + 12, 4);
        var small4 = Place(small2.X, small2.Y + 12, 4);
        // A clear centre beside the waypoint can still put a portal or button in a wall. Try the
        // authored position after placing everything else, so only the unedited device moves.
        if (walkable is not null && deviceOffsets is not null)
        {
            var offsets = deviceOffsets(device);
            if (offsets.Any(p => !walkable(mx + p.X, my + p.Y)))
            {
                occupied.Remove((mx, my, 4));
                (mx, my) = Find(device.X, device.Y, 4, offsets) ?? (mx, my);
            }
        }
        device = device with { X = mx, Y = my };
        return new(stash, guild, bench, large, device, npcs)
        {
            SmallStation = small,
            SmallStation2 = small2,
            SmallStation3 = small3,
            SmallStation4 = small4,
        };
    }
}
