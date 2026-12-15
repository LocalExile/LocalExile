using static Game;

public static partial class MapEssences
{
    /// <summary>How near (cells) the player must be to the released monster or its monolith for the fight to pause the fog.
    /// ESTIMATED (poewiki gives no number): about an encounter's reach, as Abyss counts kills within 85 cells.</summary>
    const double DeliriumPauseRadius = 85;

    /// <summary>Delirium pause source: the fog timer stands still while a monster the player released from a monolith
    /// (Stage 4) or one of its pack is alive, that is, during the Essence fight. Follows poewiki (Delirium, list from
    /// 3.10.0e); the window is ESTIMATED, not an exact game number. Lock-free: reads the area's monolith list.</summary>
    public static bool DeliriumPaused(Player player)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var area) || area.Monoliths is not { } list) return false;
        var monsters = player.Area.Monsters;
        double now = AreaTime(player);
        var at = player.Walk.Position(now);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is not { Stage: 4 } m || double.Hypot(m.X - at.X, m.Y - at.Y) > DeliriumPauseRadius) continue;
            if (m.Monster != 0 && monsters.TryGetValue(m.Monster, out var body) && !body.Dead && body.Life > 0) return true;
            var minis = m.Minis;
            for (int j = 0; j < minis.Count; j++)
                if (minis[j] is { Monster: not 0 } mini && monsters.TryGetValue(mini.Monster, out var pack) && !pack.Dead && pack.Life > 0) return true;
        }
        return false;
    }
}
