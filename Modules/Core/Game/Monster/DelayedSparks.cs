using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // A delayed spark (the Plated Spider's 7809, its Atlas uber's 7810, the Vaal lightning champion's 7811) sets off
    // its monster's summon of a spark daemon where it was aimed (7813 / 7814 / 7815, cast_on_delayed_skill_trigger_%
    // 100), base_skill_effect_duration after the cast's contact (1500 / 1500 / 500 ms). The daemon (5721 / 5721 / 5722)
    // grants only the nova (7840 / 7840 / 7841). 7816 is the Architect's pair (5723, 7844), which his own cast places.
    internal static readonly (int Delayed, int Summon, int Daemon, int Spark)[] DelayedSparkPairs =
        [(7809, 7813, 5721, 7840), (7810, 7814, 5721, 7840), (7811, 7815, 5722, 7841), (7816, 7816, 5723, 7844)];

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

    // The targets HostileHit intercepts for a session that is not its player, mirrored from ProjectileHostile:
    // the player's golems (OwnedFighter), the live Companion, a DarkEffigy body and the player's Totems.
    internal static bool FlightIntercepts(Player player, uint id)
    {
        if (OwnedFighter(player, id) is not null) return true;
        if (player.Companion is { } comp && comp.EntityId == id && CompanionAliveInArea(player, comp)) return true;
        if (player.Area.Monsters.TryGetValue(id, out var body) && DarkEffigyBodies.TryGetValue(body, out _))
            return true;
        foreach (var totem in player.Totems.All)
            if (totem.Id == id) return true;
        return false;
    }

    // The summon a variety's delayed spark sets off, or null when it grants none.
    internal static int? SparkSummonOf(MonsterCatalog.Variety? variety, int delayed)
    {
        foreach (var pair in DelayedSparkPairs)
            if (pair.Delayed == delayed && pair.Summon != delayed
                && variety?.GrantedEffects?.Contains(pair.Summon) == true)
                return pair.Summon;
        return null;
    }

    static void LogSparkNovaFailure(Player player, uint id, Exception? error) =>
        Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} delayed spark nova failed: "
            + (error is null ? "none" : ServerLog.Describe(error)));

    // The daemon is placed by a marker on the aimed cell, timed to the spark's duration; no visible actor.
    internal static void DelayedSparkNova(Player player, uint id, SpawnedMonster monster, MonsterAttack cast,
        int summon, int action, ushort sequence, double contact, (int X, int Y) aim)
    {
        // The cast's own hit follows this call, so a failure here is logged and goes no further.
        try
        {
            if (cast.Effect is not int delayedEffect
                || NativeMonsterSkillStats(SkillsFor(player), delayedEffect, monster.Level) is not { } stats)
                return;
            double delay = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
            if (delay <= 0) return;

            // As the spirals: the area's clock holds the contact and another view of the area places it if the player
            // the cast was aimed at has left by then, also one who joined after the cast.
            var area = player.Area;
            var instance = player.Instance;
            monster.SharedActionGeneration = action;
            StagedAttack.After(player, Math.Max(0, contact - AreaTime(player)), async () =>
            {
                // The cast has gone on by now, so this release reports its own failure.
                try
                {
                    var viewer = HeldReleaseViewer(player, instance, area,
                        peer => MonsterActionCurrent(peer, id, monster, action));
                    if (viewer is not null)
                        await PlaceMonsterMarker(viewer, id, monster, cast with { Effect = summon },
                            new(delay, null, null, 0, false), aim, sequence: sequence);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { LogSparkNovaFailure(player, id, ex); }
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { LogSparkNovaFailure(player, id, ex); }
    }
}
