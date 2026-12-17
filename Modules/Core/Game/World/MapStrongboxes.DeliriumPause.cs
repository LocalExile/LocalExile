using static Game;

public static partial class MapStrongboxes
{
    // The opening grants a fixed interval (estimated at five seconds), independent of guard deaths.
    public static bool DeliriumPaused(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Boxes is not { } boxes) return false;
        long now = DateTime.UtcNow.Ticks;
        for (int i = 0; i < boxes.Count; i++)
            if (boxes[i].PauseUntilTicks > now) return true;
        return false;
    }
}
