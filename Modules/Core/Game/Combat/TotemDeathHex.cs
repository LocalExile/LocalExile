using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] RandomItemHexes =
    [
        "TemporalChains", "ElementalWeakness", "Flammability", "Frostbite", "Conductivity",
        "Enfeeble", "Vulnerability", "Punishment", "Despair",
    ];

    static void InflictRandomTotemDeathHexLocked(Player player, int level, IReadOnlyDictionary<uint, int> recipient)
    {
        string effect = RandomItemHexes[AreaRng(player).Next(RandomItemHexes.Length)];
        if (!CurseCatalog.All.TryGetValue(effect, out var definition)) return;
        var curse = ItemCurseStats(SkillsFor(player), effect, level);
        double seconds = Math.Max(0, curse.GetValueOrDefault(Stat.BaseSkillEffectDuration)) / 1000d
            * Math.Max(0, 1 + recipient.GetValueOrDefault(Stat.SelfCurseDurationPlusPct) / 100d);
        if (seconds <= 0) return;
        var stats = PlayerHexStats(effect, curse, 1);
        double multiplier = Math.Max(0, 1 + curse.GetValueOrDefault(Stat.CurseEffectPlusPctFinalVsPlayers) / 100d);
        var area = player.Area;
        var lifetime = CombatLifetime;
        int epoch = player.IncomingHitEpoch;
        _ = player.Frames.Run(() => CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
            && ReferenceEquals(area, player.Area) && epoch == player.IncomingHitEpoch
            ? AddPlayerDebuff(player, definition.Buff, player.Id, stats, seconds, endsOnDeath: true, casterMore: multiplier)
            : Task.CompletedTask);
    }
}
