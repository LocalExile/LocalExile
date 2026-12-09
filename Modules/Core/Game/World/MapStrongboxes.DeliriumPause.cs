using static Game;

public static partial class MapStrongboxes
{
    /// <summary>How near (cells) the player must be to an opened box for it to pause the fog. ESTIMATED (poewiki gives no
    /// number): about an encounter's reach, as Abyss counts kills within 85 cells.</summary>
    const double DeliriumPauseRadius = 85;

    /// <summary>Delirium pause source: the fog timer stands still while a strongbox of the player's instance is opened
    /// and its fight is still on (Phase 1 with a daemon wave or pending spawn still to come, or a guard alive: the same
    /// gate <see cref="Tick"/> holds the drop on). A Phase 1 box whose guards are all dead no longer pauses, so a box
    /// waiting on its drop floor or its instance state does not hold the fog. Follows poewiki (Delirium, list from
    /// 3.10.0e); the window is ESTIMATED, not an exact game number. Lock-free: reads the area's box list, whose slots are
    /// replaced whole.</summary>
    public static bool DeliriumPaused(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Boxes is not { } boxes) return false;
        var monsters = player.Area.Monsters;
        var at = player.Walk.Position(AreaTime(player));
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i] is not { Phase: 1 } box || double.Hypot(box.X - at.X, box.Y - at.Y) > DeliriumPauseRadius) continue;
            if (box.Pending.Count > 0 || box.Waves.Count > 0) return true;
            // Index loop, not foreach: Tick and the daemons add guards under the area gate while this reads unlocked.
            var guards = box.Guards;
            for (int j = 0; j < guards.Count; j++)
                if (monsters.TryGetValue(guards[j], out var guard) && !guard.Dead && guard.Life > 0) return true;
        }
        return false;
    }
}
