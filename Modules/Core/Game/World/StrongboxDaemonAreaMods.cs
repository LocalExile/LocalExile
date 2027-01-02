using GameServer.Core.World;
using static Game;

public static partial class MapStrongboxes
{
    /// <summary>What the map's monster modifiers give a box daemon's skill, or null when it has none: "area modifiers
    /// that affect monsters apply to skills used by strongboxes" (poewiki Strongbox, citing Mark_GGG), such as of
    /// Giants or more monster damage. The map tier's hidden more damage and life are no modifiers and stay
    /// out.</summary>
    static MonsterModEffects? DaemonAreaMods(Player player)
    {
        if (MapModsOf(player) is not { } map) return null;
        var effects = MapMonsterEffects(map, LeagueFor(player));
        effects.Remove(MonsterModCatalog.MapHiddenDamageStat);
        effects.Remove(MonsterModCatalog.MapHiddenLifeStat);
        return effects.Count == 0 ? null : new MonsterModEffects(effects);
    }
}
