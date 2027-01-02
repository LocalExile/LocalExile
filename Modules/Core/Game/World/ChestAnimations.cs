using GameServer.Core.Protocol.Instance;

public static class ChestAnimations
{
    /// <summary>Delay between starting a breakable container's shatter animation (0x01bd) and popping its loot onto
    /// the ground: the next server frame.</summary>
    public const double BreakableDropDelaySeconds = NextFrame;

    /// <summary>Delay between starting a chest's opening animation (0x01bd) and popping its loot onto the ground: the
    /// next server frame, as the lid starts to open.</summary>
    public const double ChestDropDelaySeconds = NextFrame;

    /// <summary>Per-item fountain interval matching retail PoE 3.30 captures (60–100 ms across Strongboxes, Vaal
    /// Vessels, Expedition chests, and Heist caches).</summary>
    public const double ChestFountainIntervalSeconds = 0.08;

    /// <summary>Per-item fountain interval for breakable containers (barrels, pots, urns).</summary>
    public const double BreakableFountainIntervalSeconds = 0.05;

    /// <summary>Caps total spread for large multi-item bursts by batching items across steps.</summary>
    public const double MaxFountainSpreadSeconds = 2.4;

    /// <summary>Delay after sending Allflame <c>PirateChest03</c> <c>0x01b2</c> <c>"open"</c> (1,866 ms clip) before
    /// its loot begins fountaining so items never appear before the lid begins opening.</summary>
    public const double AllflameOpenDropDelaySeconds = 0.35;

    /// <summary>Computes the batch size and step interval to fountain <paramref name="count"/> items at
    /// <paramref name="staggerSeconds"/> per step, bounded by <paramref name="maxSpreadSeconds"/>.</summary>
    public static (int BatchSize, double StepSeconds) FountainStep(int count, double staggerSeconds,
        double maxSpreadSeconds = MaxFountainSpreadSeconds)
    {
        if (count <= 1 || !double.IsFinite(staggerSeconds) || staggerSeconds <= 0
            || double.IsNaN(maxSpreadSeconds) || maxSpreadSeconds <= 0 || maxSpreadSeconds < staggerSeconds)
            return (Math.Max(count, 0), 0);
        if (double.IsPositiveInfinity(maxSpreadSeconds) || maxSpreadSeconds / staggerSeconds >= count - 1) return (1, staggerSeconds);
        int maxSteps = Math.Max(1, (int)Math.Floor(maxSpreadSeconds / staggerSeconds + 1e-9));
        int batchSize = Math.Max(1, (int)Math.Ceiling((double)count / (maxSteps + 1)));
        return (batchSize, staggerSeconds);
    }

    // The shortest scheduled delay (an area delay lasts at least one frame). Not 0, which presents inside the caller:
    // no personal view and no guard against a viewer who disconnects (DropAfterOpen).
    const double NextFrame = 0.001;

    /// <summary>Opens an existing <c>Chest</c> entity in place via S→C 0x01bd (<see cref="InstanceProtocol.ChestUpdate"/>):
    /// no entity removal or recreation (no flash), plays the client's native directional open animation and SoundEvents
    /// from frame 0, clears the closed glow and plays <c>ChestEffects</c> <c>*_Open_AOFile</c>, and hides nameplate/minimap
    /// icon. Recorded by <see cref="AreaObjectRecords"/> for late joiners.</summary>
    public static Task Open(Player player, uint id, uint? openerId = null, bool locked = false, byte stage = 0)
    {
        uint opener = openerId ?? player.Id;
        return Game.SendWorldRecord(player, id, InstanceProtocol.ChestUpdate(id, opened: true, locked: locked, stage: stage, openerId: opener),
            $"0x01bd chest 0x{id:x} opened by 0x{opener:x}");
    }

    /// <summary>Locks an existing <c>Chest</c> entity in place via S→C 0x01bd (<c>opened=false, locked=true</c>):
    /// keeps the lid closed (no open animation yet), hides the nameplate, blocks currency use, and triggers a strongbox's
    /// trap warning sound (<c>0x1415d8720</c>) while its ambush guards spawn and fight.</summary>
    public static Task Lock(Player player, uint id, uint? openerId = null, byte stage = 0)
    {
        uint opener = openerId ?? player.Id;
        return Game.SendWorldRecord(player, id, InstanceProtocol.ChestUpdate(id, opened: false, locked: true, stage: stage, openerId: opener),
            $"0x01bd chest 0x{id:x} locked by 0x{opener:x}");
    }

    /// <summary>Runs <paramref name="present"/> after <paramref name="delaySeconds"/> on live clients so already-committed
    /// ground loot appears after the opening animation has started; runs immediately for headless
    /// callers/tests. Callers must roll and commit items into <c>instance.Ground</c> before calling this method so leaving,
    /// disconnecting, or hot-reloading during the clip never loses loot. When <paramref name="personal"/> is true, wire
    /// presentation targets only the original opener (never another party member).</summary>
    public static Task DropAfterOpen(Player player, double delaySeconds, Func<Player, Task> present, bool personal = false)
    {
        if (!player.HasClient || !player.Frames.Running || delaySeconds <= 0)
            return present(player);
        var instance = player.Instance;
        Game.SendAfter(player, delaySeconds, async () =>
        {
            if (instance is null) return;
            var viewer = personal
                ? (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance) && player.Connection.PlayerSent ? player : null)
                : instance.PlayersExcept(player.Id).Prepend(player)
                    .FirstOrDefault(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance) && p.Connection.PlayerSent);
            if (viewer is null) return;
            if (personal)
            {
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = viewer;
                try { await present(viewer); }
                finally { Program.ViewOf.Value = previousView; }
            }
            else await present(viewer);
        });
        return Task.CompletedTask;
    }

    // The opened creation is durable. The opening clip belongs only to the clients present for this click.
    public static async Task PlayOpen(Player player, uint id, uint clip)
    {
        if (!player.HasClient || player.Closed || player.LeavingArea) return;
        var bytes = InstanceProtocol.AnimationUpdate(id, 0, clip);
        string log = $"0x01b2 chest 0x{id:x} plays open clip {clip}";
        var previousView = Program.ViewOf.Value;
        var area = player.Area;
        if (area.Owned && player.Connection.WorldOutput.Started)
        {
            if ((previousView ?? area.Delta.ViewerOf(id, player)) is { } only)
                area.Delta.Add(id, bytes, log, only: only);
            else
            {
                area.Delta.Add(id, bytes, log, only: player);
                foreach (var peer in player.Instance.PlayersExcept(player.Id))
                    if (peer.HasClient && peer.Connection.WorldOutput.Started && ReferenceEquals(peer.Area, area))
                        area.Delta.Add(id, bytes, log, only: peer);
            }
            return;
        }
        Program.ViewOf.Value = player;
        try { await Game.SendWorldRecord(player, id, bytes, log); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            // A departing viewer may lose its last animation.
        }
        finally { Program.ViewOf.Value = previousView; }
    }
}
