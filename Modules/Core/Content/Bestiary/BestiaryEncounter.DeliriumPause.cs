namespace GameServer.Modules.Bestiary;

public sealed partial class BestiaryEncounter
{
    /// <summary>How near (cells) the player must be to the red beast for the fight to pause the fog. ESTIMATED (poewiki
    /// gives no number): about an encounter's reach, as Abyss counts kills within 85 cells.</summary>
    const double DeliriumPauseRadius = 85;

    /// <summary>Delirium pause source: the fog timer stands still while a red beast of the instance's mission is being
    /// fought (alive and already hurt) until it is killed and captured. Follows poewiki (Delirium, list from 3.10.0e);
    /// the window is ESTIMATED, not an exact game number. Reads the loaded mission only (no restore, no await).</summary>
    public bool IsActivePause(Player player)
    {
        if (stopped || player.Instance is not { } instance || !lives.TryGetValue(instance, out var live) || live.Done) return false;
        return live.Run.RedBeastFought(player, AreaTime(player), DeliriumPauseRadius);
    }
}
