using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;

public static partial class Game
{
    /// <summary>Creates the hideout's map device (its template's, or the variant the owner placed) and its button. Called
    /// with the player as Program.ViewOf: the device is each player's own view.</summary>
    public static async Task SpawnHideoutDevice(Player player)
    {
        lock (ButtonsOf(player)) ButtonsOf(player).Clear();
        bool unlocked;
        lock (player.Character.LeagueQuestFlags)
            unlocked = player.Character.LeagueQuestFlags.Contains(Quests.League.UnlockedMapDevice);
        if (!unlocked) return;
        if (HideoutFurniture(player) is not { } scene) return;
        var d = scene.Device;
        if (HideoutCatalog.TypeOf(d.Type!) is not var (components, states) || !HideoutObject.CanSerialize(components))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} hideout doodad {d.Name} ({d.Type}): unknown type or unsupported components, not created");
            return;
        }
        uint id = player.TakeObjectId();
        // During Kirac's tutorial the first activation is still pending.
        bool active = ClientHasQuestFlag(player, "MapDeviceActive");
        var obj = new HideoutObject(d.X, d.Y, d.Rotation, components, new HideoutDoodad(d.Hash, (byte)d.Variation),
            [.. states.Select(s => s switch
            {
                "active" => active ? 1 : 0,
                "variation" => d.Variation,
                "max_open_portals" => MapDevice.AtEntrance(player.Layout.Hash, player.InstanceNumber)?.PortalsLeft ?? 0,
                _ => 0,
            })], Model: d.Model)
        {
            SharedTimers = HideoutCatalog.SharedTimers(d.Type!),
            Variables = MapDeviceAnimations(d.Type!),
            Mirrored = d.Mirrored,
        };
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(d.Type!), obj.Blob()),
            $"0x02bb create hideout doodad 0x{id:x} {d.Name} ({d.Type}) at ({d.X}, {d.Y}), components {string.Join(", ", components)}");
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), $"0x01a9 hideout doodad 0x{id:x} enters wake zone");
        player.SetHideoutDoodad(id, d);
        await RegisterStationaryCollision(player, id, d.Type!, d.X, d.Y, d.Rotation, MapDeviceKey, d.Model, d.Mirrored);
        ApplyMapDeviceFallbackCap(player, id, d);
        await SpawnMapDeviceButton(player, id, d);
    }

    /// <summary>Only when falling back to a circle around the model's whole hull (no exact HullMask): cap the circle
    /// short of the nearest button or portal place so both stay reachable.</summary>
    public static void ApplyMapDeviceFallbackCap(Player player, uint id, HideoutCatalog.Doodad d)
    {
        if (d.Type is null || StationaryCollision.ResolveHull(d.Type, d.X, d.Y, d.Rotation, d.Model, mirrored: d.Mirrored) is not null)
            return;
        var hullCandidates = DevicePortalSpawns(d);
        int hullCount = hullCandidates.Count > 0 ? hullCandidates.Count : MapDevice.PortalCount;
        double nearest = Enumerable.Range(0, hullCount).Select(i => HideoutPortalPlace(d, i, shuffleSeed: null))
            .Min(p => Math.Sqrt((p.X - d.X) * (p.X - d.X) + (p.Y - d.Y) * (p.Y - d.Y)));
        if (HideoutCatalog.MapDeviceButton(d.Hash, d.Variation) is var (_, bx, by))
            nearest = Math.Min(nearest, Math.Sqrt(bx * bx + by * by));
        if (StationaryCollision.Resolve(d.Type, d.Model) is (int size, double hull) && nearest - ReachClearance is var reach && reach < hull)
        {
            double capped = Math.Max(1, reach);
            player.SetBlocker(id, d.X, d.Y, size, capped);
            player.HideoutEditor.Register(id, MapDeviceKey, d.X, d.Y, d.Rotation, size, capped);
        }
    }

    // StrDexIntMappingDevice.ot reads these variables in create_state_active and
    // on_animated_object_added. The indices are the variation AO's rig.amd order.
    // Both template sizes use end, idle, start. Custom devices with their own
    // animation scripts opt out of the inherited default via the OT's switch.
    static IReadOnlyList<EntityVariable> MapDeviceAnimations(string type)
    {
        static EntityVariable[] Clips(int open, int idle, int close) =>
        [
            EntityVariable.Int("open_animation_index", open),
            EntityVariable.Int("idle_animation_index", idle),
            EntityVariable.Int("close_animation_index", close),
        ];
        return type[(type.LastIndexOf('/') + 1)..] switch
        {
            "StrDexIntMappingDevice" or "MiracleMapDevice" or "MiracleMapDevice1" or "MiracleMapDevice2"
                or "MiracleMapDevice3" or "SyntheticMapDevice" or "DemonicMapDevice" or "PauaMapDevice"
                or "SunMapDevice" or "BellTowerMapDevice" or "PetBlenderMapDevice" or "CauldronMapDevice" => Clips(2, 1, 0),
            "AstrolabeMapDevice" => Clips(6, 5, 1),
            "StopwatchMapDevice" or "StopwatchMapDeviceSilver" or "StopwatchMapDeviceGold" => Clips(4, 1, 0),
            "MarakethSlaveDriverMapDevice" => Clips(7, 0, 8), // walk_into, idle, walk_stop
            "VaalSerpentGodMapDevice" or "ZodiacDragonMapDevice" or "DjinnMapDevice01" or "DjinnMapDevice02"
                or "DjinnMapDevice03" or "DiseaseVectorMapDevice" => Clips(0, 2, 1),
            "EldritchMapDevice" => Clips(4, 2, 1),
            "HallowedLibraryMapDevice" or "PrecursorMapDevice" or "ExpeditionMapDevice" or "EdictRebirthMapDevice" => Clips(0, 3, 1),
            "FountainHallwayMapDevice" => Clips(2, 0, 1),
            "MonarchOfTrarthusMapDevice" => Clips(3, 2, 0),
            "DeliriumMapDevice" => Clips(0, 1, 3),
            "DivinityMapDevice" => Clips(5, 3, 2),
            "SchemersHandMapDevice" => Clips(0, 4, 2),
            "TreeMapDevice" or "TorGulMapDevice" => [], // CraftingBenchBase, no index lookups
            _ => [EntityVariable.Bool("suppress_default_animations", true)],
        };
    }

    const double ReachClearance = 4;

    /// <summary>Whether this server can stand the map device type up in a hideout. The Puzzle Cube's client script runs
    /// a native puzzle (InteractPuzzleCube, with its grabber objects and sub-cube state) on hover and drag; without
    /// them the client crashes (live 2026-11-22, the magma cube), so it is refused.</summary>
    public static bool ServableMapDevice(string type) =>
        !type.EndsWith("/PuzzleCubeMapDevice", StringComparison.Ordinal)
        && HideoutCatalog.TypeOf(type) is var (components, _) && HideoutObject.CanSerialize(components);

    // A device variant's separate button (HideoutCatalog.MapDeviceButton), at its offset turned with the device.
    static async Task SpawnMapDeviceButton(Player player, uint device, HideoutCatalog.Doodad d)
    {
        if (HideoutCatalog.MapDeviceButton(d.Hash, d.Variation) is not var (type, dx, dy)) return;
        if (HideoutCatalog.TypeOf(type) is not var (components, states) || !HideoutObject.CanSerialize(components))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} map device button {type}: unknown type or unsupported components, not created");
            return;
        }
        var (x, y) = DeviceCell(d, dx, dy);
        uint id = player.TakeObjectId();
        var obj = new HideoutObject(x, y, d.Rotation, components, null, [.. states.Select(_ => 0)]) { SharedTimers = HideoutCatalog.SharedTimers(type) };
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), obj.Blob()),
            $"0x02bb create map device button 0x{id:x} ({type}) at ({x}, {y}) for device 0x{device:x}");
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), $"0x01a9 map device button 0x{id:x} enters wake zone");
        lock (ButtonsOf(player)) ButtonsOf(player)[id] = (device, d with { X = x, Y = y });
    }

    /// <summary>Where hideout map device <paramref name="d"/>'s portal <paramref name="index"/> stands, turned with the
    /// device: the place its model sets (facing the model's given degrees on top of the device's turn), else on the ring of
    /// its variation's radius (HideoutCatalog.MapDevicePortalRadius; 16 without a MapDevices.dat row). A device that opens
    /// one portal at a time and sets no place stands it at that radius towards its button: Atzoatl's model has a round
    /// platform at the foot of its stairs there (21-hideouts.md). Rotation null: the portals' usual facing.</summary>
    public static (int X, int Y, float? Rotation) HideoutPortalPlace(HideoutCatalog.Doodad d, int index) =>
        HideoutPortalPlace(d, index, shuffleSeed: null);

    /// <summary>Same as <see cref="HideoutPortalPlace(HideoutCatalog.Doodad, int)"/>, applying the 3.29 client's
    /// <c>TinyMt</c> shuffle (<c>0x14218c9e0</c>) when a device variation defines more than six portal locations
    /// (e.g. Tree Map Device's 12 large or 12 small locations) so server placement matches client visuals.</summary>
    public static (int X, int Y, float? Rotation) HideoutPortalPlace(HideoutCatalog.Doodad d, int index, ushort? shuffleSeed)
    {
        // A device that opens one portal at a time stands each at the same place.
        bool single = HideoutNextPortalMs(d) is not null;
        if (single) index = 0;
        var spawns = DevicePortalSpawns(d);
        int spawnIndex = index;
        if (!single && spawns.Count > MapDevice.PortalCount && shuffleSeed is ushort seed && index >= 0 && index < MapDevice.PortalCount)
            spawnIndex = ShuffledPortalSlot(spawns.Count, seed, index);
        if (spawnIndex >= 0 && spawnIndex < spawns.Count)
        {
            var (dx, dy, degrees) = spawns[spawnIndex];
            var (x, y) = DeviceCell(d, dx, dy);
            return (x, y, degrees is double g ? d.Rotation + (float)(g * Math.PI / 180) : null);
        }
        int radius = HideoutCatalog.MapDevicePortalRadius(d.Hash, d.Variation) ?? 16;
        var (rx, ry) = MapDevice.PortalCell(0, 0, index, radius: radius);
        if (single && HideoutCatalog.MapDeviceButton(d.Hash, d.Variation) is var (_, bx, by) && (bx, by) != (0, 0))
        {
            double length = Math.Sqrt(bx * bx + by * by);
            (rx, ry) = ((int)Math.Round(bx * radius / length), (int)Math.Round(by * radius / length));
        }
        var cell = DeviceCell(d, rx, ry);
        return (cell.X, cell.Y, null);
    }

    static IReadOnlyList<(int Dx, int Dy, double? Degrees)> DevicePortalSpawns(HideoutCatalog.Doodad d)
    {
        var spawns = HideoutCatalog.PortalSpawns(d.Model);
        // TreeMapDevice .ot defines 12 large locations (0..11) and 12 small locations (12..23) extracted in order.
        if (spawns.Count == 24 && d.Model is { } model && model.Contains("TreeMapDevice", StringComparison.Ordinal))
        {
            int start = model.Contains("Smol", StringComparison.OrdinalIgnoreCase) ? 12 : 0;
            var slice = new (int, int, double?)[12];
            for (int i = 0; i < 12; i++) slice[i] = spawns[start + i];
            return slice;
        }
        return spawns;
    }

    // Matches 3.29.3d 0x14218c9e0: partial Fisher-Yates of [0..count-1] for 6 portal picks seeded with S→C 0x008f +0x2c.
    static int ShuffledPortalSlot(int count, ushort shuffleSeed, int logicalIndex)
    {
        Span<int> perm = count <= 32 ? stackalloc int[count] : new int[count];
        for (int i = 0; i < count; i++) perm[i] = i;
        var rng = new TinyMt(shuffleSeed);
        int picks = Math.Min(MapDevice.PortalCount, count);
        for (int i = 0; i < picks; i++)
        {
            int rem = count - i;
            int off = (int)rng.Pick((uint)rem);
            (perm[i], perm[i + off]) = (perm[i + off], perm[i]);
        }
        return perm[logicalIndex];
    }

    /// <summary>For a device that opens one portal at a time (HideoutCatalog.MapDeviceNextPortalMs), the delay in ms
    /// before the next stands after one is taken; null for a device that opens all of them at once.</summary>
    public static int? HideoutNextPortalMs(HideoutCatalog.Doodad d) => HideoutCatalog.MapDeviceNextPortalMs(d.Hash, d.Variation);

    static IReadOnlyList<(int X, int Y)> DeviceOffsets(HideoutCatalog.Doodad device)
    {
        var cells = new List<(int X, int Y)>(MapDevice.PortalCount + 1);
        var origin = device with { X = 0, Y = 0 };
        for (int i = 0; i < MapDevice.PortalCount; i++)
        {
            var (x, y, _) = HideoutPortalPlace(origin, i);
            cells.Add((x, y));
        }
        if (HideoutCatalog.MapDeviceButton(device.Hash, device.Variation) is var (_, dx, dy))
            cells.Add(DeviceCell(origin, dx, dy));
        return cells;
    }

    static (int X, int Y) DeviceCell(HideoutCatalog.Doodad d, int dx, int dy)
    {
        float c = MathF.Cos(d.Rotation), s = MathF.Sin(d.Rotation);
        return (d.X + (int)MathF.Round(dx * c - dy * s), d.Y + (int)MathF.Round(dx * s + dy * c));
    }

    /// <summary>Walkable arrival cell outside the placed hideout Map Device's collision hull, preferring the device's
    /// front (toward its button when present, otherwise local +Y rotated with the device). Falls back to
    /// <see cref="AreaLayout.Near"/> when no placed hideout doodad applies (e.g. campaign/town devices).</summary>
    public static (int X, int Y) HideoutDeviceArrivalCell(Player player, uint deviceId, int x, int y)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null)
            return player.Layout.Near((x, y));
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads)
            player.HideoutDoodads.TryGetValue(deviceId, out doodad);
        doodad ??= HideoutFurniture(player)?.Device;
        if (doodad is not { } d)
            return player.Layout.Near((x, y));
        return HideoutDeviceArrivalCell(player, d);
    }

    /// <summary>Walkable arrival cell outside <paramref name="d"/>'s collision hull (Large or Small Map Device,
    /// accounting for variation, rotation, and mirror state) without altering portal-ring geometry.</summary>
    public static (int X, int Y) HideoutDeviceArrivalCell(Player player, HideoutCatalog.Doodad d)
    {
        float rotation = float.IsFinite(d.Rotation) ? d.Rotation : 0f;
        var placed = rotation == d.Rotation ? d : d with { Rotation = rotation };
        var hull = placed.Type is null ? null
            : StationaryCollision.ResolveHull(placed.Type, placed.X, placed.Y, rotation, placed.Model,
                mirrored: placed.Mirrored);
        double fallbackRadius = hull is null && placed.Type is not null
            ? (StationaryCollision.Resolve(placed.Type, placed.Model).Hull ?? 0)
            : 0;
        double minFallbackDistSq = fallbackRadius > 0 ? (fallbackRadius + 2) * (fallbackRadius + 2) : 0;
        var bodies = player.PlayerStationaryBlockers;

        bool Clear(int cx, int cy)
        {
            if (!player.Layout.WalkableFor(cx, cy, 1)) return false;
            if (hull is not null && hull.Blocks(cx, cy, 2)) return false;
            if (minFallbackDistSq > 0)
            {
                double dx = cx - placed.X, dy = cy - placed.Y;
                if (dx * dx + dy * dy < minFallbackDistSq) return false;
            }
            if (bodies.Count > 0
                && ClientPathfinder.ObjectBlocks(bodies, cx, cy, LivingCollision.PlayerSize + 1,
                    LivingCollision.PlayerSize + 4))
                return false;
            return true;
        }

        // Front direction in world space: toward the device's button when present, otherwise local +Y rotated.
        double frontAngle;
        if (HideoutCatalog.MapDeviceButton(placed.Hash, placed.Variation) is var (_, bx, by) && (bx, by) != (0, 0))
        {
            var btn = DeviceCell(placed, bx, by);
            frontAngle = Math.Atan2(btn.Y - placed.Y, btn.X - placed.X);
        }
        else
        {
            frontAngle = rotation + Math.PI * 0.5;
        }

        int startRadius = hull is not null
            ? 6
            : Math.Max(6, (int)Math.Ceiling(fallbackRadius) + 2);
        int maxRadius = hull is not null
            ? Math.Max(hull.StampedExtent + 26, 30)
            : startRadius + 24;

        for (int r = startRadius; r <= maxRadius; r++)
        {
            for (int step = 0; step <= 12; step++)
            {
                if (step == 0)
                {
                    int cx = placed.X + (int)Math.Round(Math.Cos(frontAngle) * r);
                    int cy = placed.Y + (int)Math.Round(Math.Sin(frontAngle) * r);
                    if (Clear(cx, cy)) return (cx, cy);
                    continue;
                }
                double offset = step * (Math.PI / 12.0);
                int px = placed.X + (int)Math.Round(Math.Cos(frontAngle + offset) * r);
                int py = placed.Y + (int)Math.Round(Math.Sin(frontAngle + offset) * r);
                if (Clear(px, py)) return (px, py);
                if (step == 12) continue;
                int nx = placed.X + (int)Math.Round(Math.Cos(frontAngle - offset) * r);
                int ny = placed.Y + (int)Math.Round(Math.Sin(frontAngle - offset) * r);
                if (Clear(nx, ny)) return (nx, ny);
            }
        }
        return player.Layout.Near((placed.X, placed.Y));
    }

    /// <summary>Synchronizes the map device's button after a move, rotation, or variation change: removes it when the
    /// new variation has none, moves/rotates it when the button type is unchanged, or replaces it when the type
    /// changed.</summary>
    public static async Task SyncMapDeviceButton(Player player, uint device, HideoutCatalog.Doodad d)
    {
        var desired = HideoutCatalog.MapDeviceButton(d.Hash, d.Variation);
        (uint Id, string? Type)? existing = null;
        lock (ButtonsOf(player))
        {
            if (ButtonsOf(player).FirstOrDefault(b => b.Value.Device == device) is { Key: > 0 } button)
                existing = (button.Key,
                    HideoutCatalog.MapDeviceButton(button.Value.At.Hash, button.Value.At.Variation)?.Type);
        }
        if (desired is null)
        {
            if (existing is { } old)
                await RemoveMapDeviceButton(player, old.Id, old.Type, "variation has none");
            return;
        }
        if (existing is { } cur && cur.Type == desired.Value.Type)
        {
            await MoveMapDeviceButton(player, device, d);
            return;
        }
        if (existing is { } prev)
            await RemoveMapDeviceButton(player, prev.Id, prev.Type, "type changed");
        await SpawnMapDeviceButton(player, device, d);
    }

    static async Task RemoveMapDeviceButton(Player player, uint id, string? type, string reason)
    {
        lock (ButtonsOf(player)) ButtonsOf(player).Remove(id);
        if (type is not null && HideoutCatalog.TypeOf(type) is var (components, _)
            && components.ToList().IndexOf("MinimapIcon") is int miIdx and >= 0)
            await SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx),
                $"0x02bc hide map device button minimap icon 0x{id:x}");
        await SendWorldRemoval(player, id, $"0x02bd remove map device button 0x{id:x}: {reason}");
    }

    /// <summary>After the editor moved or turned a map device: its button follows.</summary>
    public static async Task MoveMapDeviceButton(Player player, uint device, HideoutCatalog.Doodad d)
    {
        if (HideoutCatalog.MapDeviceButton(d.Hash, d.Variation) is not var (_, dx, dy)) return;
        var (x, y) = DeviceCell(d, dx, dy);
        uint id;
        lock (ButtonsOf(player))
        {
            if (ButtonsOf(player).FirstOrDefault(b => b.Value.Device == device) is not { Key: > 0 } button) return;
            id = button.Key;
            ButtonsOf(player)[id] = (device, d with { X = x, Y = y });
        }
        await SendWorldRecord(player, id, InstanceProtocol.Teleport(id, x, y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
            $"map device button 0x{id:x} follows device 0x{device:x} to ({x},{y})");
        await SendWorldRecord(player, id, InstanceHideoutEditing.Rotation(id, d.Rotation),
            $"map device button rotation {d.Rotation:0.###}");
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Dictionary<uint, (uint Device, HideoutCatalog.Doodad At)>> MapDeviceButtons = new();
    static Dictionary<uint, (uint Device, HideoutCatalog.Doodad At)> ButtonsOf(Player player) => MapDeviceButtons.GetValue(player, _ => []);

    /// <summary>The map device a click on this object opens, with the button standing in for where to walk; null when
    /// the object is not a device's button.</summary>
    public static (uint Device, HideoutCatalog.Doodad At)? MapDeviceOfButton(Player player, uint id)
    {
        lock (ButtonsOf(player)) return ButtonsOf(player).TryGetValue(id, out var b) ? b : null;
    }

    /// <summary>Removes the hideout's map device and its button; returns the device as it stood.</summary>
    public static async Task<HideoutCatalog.Doodad?> RemoveHideoutDevice(Player player)
    {
        List<(uint Id, string? Type)> targets = [];
        HideoutCatalog.Doodad? last = null;
        lock (player.HideoutDoodads)
        {
            foreach (var (id, doodad) in player.HideoutDoodads.Where(e => HideoutCatalog.IsPlaced(e.Value)).ToArray())
            {
                last = doodad;
                targets.Add((id, doodad.Type));
                player.SetHideoutDoodad(id, null);
            }
        }
        lock (ButtonsOf(player))
        {
            foreach (var (id, (_, doodad)) in ButtonsOf(player))
                targets.Add((id, HideoutCatalog.MapDeviceButton(doodad.Hash, doodad.Variation)?.Type));
            ButtonsOf(player).Clear();
        }
        foreach (var (id, type) in targets)
        {
            player.RemoveBlocker(id);
            player.HideoutEditor.Unregister(id);
            if (type is not null && HideoutCatalog.TypeOf(type) is var (components, _)
                && components.ToList().IndexOf("MinimapIcon") is int miIdx and >= 0)
                await SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx),
                    $"0x02bc hide map device minimap icon 0x{id:x}");
            await SendWorldRemoval(player, id, $"0x02bd remove map device object 0x{id:x}: replaced");
        }
        return last;
    }
}
