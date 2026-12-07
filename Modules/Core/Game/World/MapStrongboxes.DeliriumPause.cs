using static Game;

public static partial class MapStrongboxes
{
    /// <summary>How near (cells) the player must be to an opened box for it to pause the fog. ESTIMATED (poewiki gives no
    /// number): about an encounter's reach, as Abyss counts kills within 85 cells.</summary>
    const double DeliriumPauseRadius = 85;

    /// <summary>Delirium pause source: the fog timer stands still while a strongbox of the player's instance is opened
    /// and not yet looted (Phase 1: its guards, daemon waves or pending spawns are still to be beaten). Follows poewiki
    /// (Delirium, list from 3.10.0e); the window is ESTIMATED, not an exact game number. Lock-free: reads the area's
    /// box list, whose slots are replaced whole.</summary>
    public static bool DeliriumPaused(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Boxes is not { } boxes) return false;
        var at = player.Walk.Position(AreaTime(player));
        for (int i = 0; i < boxes.Count; i++)
            if (boxes[i] is { Phase: 1 } box && double.Hypot(box.X - at.X, box.Y - at.Y) <= DeliriumPauseRadius) return true;
        return false;
    }
}
