using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // A delayed spark (the Plated Spider's 7809, the Vaal lightning champion's 7811) sets off its monster's summon of
    // a spark daemon where it was aimed (7813 / 7815, cast_on_delayed_skill_trigger_% 100), base_skill_effect_duration
    // after the cast's contact (1500 / 500 ms). The daemon (5721 / 5722) grants only the nova (7840 / 7841). 7816 is the
    // Architect's pair (5723, 7844), which his own cast places.
    internal static readonly (int Delayed, int Summon, int Daemon, int Spark)[] DelayedSparkPairs =
        [(7809, 7813, 5721, 7840), (7811, 7815, 5722, 7841), (7816, 7816, 5723, 7844)];

    internal static (int Daemon, int Spark)? SparkPair(int summon)
    {
        foreach (var pair in DelayedSparkPairs)
            if (pair.Summon == summon) return (pair.Daemon, pair.Spark);
        return null;
    }

    internal static bool IsSparkNova(int? effect)
    {
        foreach (var pair in DelayedSparkPairs)
            if (pair.Spark == effect) return true;
        return false;
    }

    // The summon a variety's delayed spark sets off, or null when it grants none.
    internal static int? SparkSummonOf(MonsterCatalog.Variety? variety, int delayed)
    {
        foreach (var pair in DelayedSparkPairs)
            if (pair.Delayed == delayed && pair.Summon != delayed && variety?.GrantedEffects?.Contains(pair.Summon) == true)
                return pair.Summon;
        return null;
    }

    static void LogSparkNovaFailure(Player player, uint id, Exception? error) =>
        Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} delayed spark nova failed: {error}");

    // The daemon is placed by a marker on the aimed cell, timed to the spark's duration; no visible actor.
    internal static async Task DelayedSparkNova(Player player, uint id, SpawnedMonster monster, MonsterAttack cast,
        int summon, int action, ushort sequence, double contact, (int X, int Y) aim)
    {
        if (cast.Effect is not int delayedEffect
            || NativeMonsterSkillStats(SkillsFor(player), delayedEffect, monster.Level) is not { } stats) return;
        double delay = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (delay <= 0) return;

        Task Place(Player viewer) => PlaceMonsterMarker(viewer, id, monster, cast with { Effect = summon },
            new(delay, null, null, 0, false), aim, sequence: sequence);

        if (player.Instance is not { } instance || instance.PlayersSnapshot.Length < 2)
        {
            if (await WaitMonsterActionTime(player, id, monster, action, contact)) await Place(player);
            return;
        }
        // As ScheduleStagedShot: in a party the toucher may leave before the contact, so another view of the area places it.
        var area = player.Area;
        monster.SharedActionGeneration = action;
        StagedAttack.After(player, Math.Max(0, contact - AreaTime(player)), async () =>
        {
            bool CanPlace(Player peer) => StagedAttack.Eligible(peer, instance) && ReferenceEquals(peer.Area, area)
                && MonsterActionCurrent(peer, id, monster, action);
            var viewer = CanPlace(player) ? player : Array.Find(instance.PlayersSnapshot, CanPlace);
            // The caller's task has already completed here, so this release reports its own failure.
            try { if (viewer is not null) await Place(viewer); }
            catch (Exception ex) when (ex is not OperationCanceledException) { LogSparkNovaFailure(player, id, ex); }
        });
    }
}
