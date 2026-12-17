using static Game;

public static partial class MapStrongboxes
{
    // The opening grants a fixed area-wide interval (estimated at five seconds of area time), independent of guard
    // deaths and player distance. Area time matches Delirium's clock so Escape-menu pauses do not consume the window.
    public static bool DeliriumPaused(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Boxes is not { } boxes) return false;
        double now = AreaTime(player);
        for (int i = 0; i < boxes.Count; i++)
            if (boxes[i].PauseUntilTime > now) return true;
        return false;
    }
}
