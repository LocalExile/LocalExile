using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Deepwater;

/// <summary>How a league monster the server spawns makes its entrance, and playing it. No Deepwater type has the
/// Transitionable the framework's buried/lurking rise needs (MonsterEmerge.Kind is None for them; only Brinecrack, a
/// NessaCrab, has one), so the server plays what the client data names: the <c>Emerge</c> basic action
/// (DeepwaterBase.ot) where the variety's .act has an Emerge clip (client.db <c>monster_takehit.emerge_*</c>; its
/// sounds and Captainsbane's Valerie line hang off that clip), or the shared state the variety's .ot animates
/// (<c>reviving</c> for the Coral Nest golem, <c>free</c> for the barrel pirates, <c>spawn</c> for the pillar starfish
/// and the bathysphere octopus). Each holds the monster busy for its clip so the AI neither moves nor attacks with it
/// meanwhile. The TableMonsterSpawners rows 2858-2889 run the same: <c>triggerer.DoAction( Emerge )</c>, the golem
/// spawner's <c>DoAction( Revive )</c>. Per spawn, never per hit: one cached lookup and one record.
/// <para>Clip lengths not in client.db are read from the rigs' .amd files (scripts/re/ggdump): StoneGolem
/// <c>revive_01</c> 2500 ms; GiantStarfish <c>pillar_fall_01/02</c> 2333 ms; OctopusParasite <c>emerge_02</c> 2200 ms;
/// the Brinerot rigs' <c>barrel_emerge_01</c> 1400 (2h spear), 1566 (1h spear) and 1266 ms (1h sword); LumberjackZombies
/// <c>emerge_01</c> 1500 ms (the drowned barrel pirates' <c>free</c>).</para></summary>
internal static class DeepwaterEntrances
{
    public enum Entrance : byte
    {
        /// <summary>Nothing to play: the monster simply appears.</summary>
        None,
        /// <summary>The framework's own rise (a Transitionable type: SpawnMonster creates it waiting and it rises near a player).</summary>
        Framework,
        /// <summary>The Emerge action (the .act's Emerge clip).</summary>
        Emerge,
        /// <summary><c>reviving</c> 0→1: <c>revive_01</c> (DeepwaterCoralGolemEncounter.ot).</summary>
        Revive,
        /// <summary><c>free</c> 0→1: the barrel pirate climbs out (DeepwaterBrinerotEncounterBase.ot,
        /// DeepwaterDrownedBarrelEncounterBase.ot); created in its barrel pose.</summary>
        Free,
        /// <summary><c>spawn</c> 1→2: the pillar starfish drops from its column (created at 1, the pillar idle).</summary>
        PillarFall,
        /// <summary><c>spawn</c> 0→2→3: the bathysphere octopus, invisible until it emerges (created at 0).</summary>
        Bathysphere,
    }

    const string Monsters_ = "Metadata/Monsters/DeepwaterLeague/";
    static readonly ConcurrentDictionary<int, Entrance> Kinds = new();

    /// <summary>The entrance the client data gives this variety (cached per variety row once the framework's emerge data
    /// is loaded: Game.Emerges comes with the first monster the server spawns).</summary>
    public static Entrance Of(MonsterCatalog.Variety variety) =>
        Kinds.TryGetValue(variety.Row, out var known) ? known
        : global::Game.Emerges is null ? Find(variety) : Kinds.GetOrAdd(variety.Row, static (_, v) => Find(v), variety);

    static Entrance Find(MonsterCatalog.Variety v)
    {
        string id = v.Id;
        if (id == Monsters_ + "CoralGolemEncounter") return Entrance.Revive;
        if (id.EndsWith("EncounterBarrel", StringComparison.Ordinal) || id.EndsWith("EncounterBarrel_", StringComparison.Ordinal)
            || id.EndsWith("BarrelEncounter", StringComparison.Ordinal)) return Entrance.Free;
        if (id.StartsWith(Monsters_ + "GiantStarfishPillar", StringComparison.Ordinal)) return Entrance.PillarFall;
        if (id == Monsters_ + "OctopusParasiteBathysphere") return Entrance.Bathysphere;
        var emerges = global::Game.Emerges;
        if (emerges is null) return Entrance.None;
        if (emerges.Kind(v) != EmergeKind.None) return Entrance.Framework;
        return emerges.SkillId is not null && emerges.ClipIndex(v) is not null ? Entrance.Emerge : Entrance.None;
    }

    /// <summary>How long the entrance holds the monster, in seconds (0 for none).</summary>
    public static double Seconds(MonsterCatalog.Variety v, Entrance e) => e switch
    {
        Entrance.Emerge => global::Game.Emerges?.Seconds(v) ?? MonsterEmerge.DefaultSeconds,
        Entrance.Revive => 2.5,
        Entrance.Free => v.Id.Contains("Spearman", StringComparison.Ordinal) ? 1.4
            : v.Id.Contains("Javelineer", StringComparison.Ordinal) ? 1.566
            : v.Id.Contains("Swordsman", StringComparison.Ordinal) ? 1.266 : 1.5,
        Entrance.PillarFall => 2.333,
        Entrance.Bathysphere => 2.2,
        _ => 0,
    };

    // The waiting states the creation carries (with the server's flag, so the client keeps them).
    static readonly Func<MonsterObject, MonsterObject> PillarShape = o => o with { StateMachine = o.StateMachine?.Set("spawn", 1) };
    static readonly Func<MonsterObject, MonsterObject> BathysphereShape = o => o with { StateMachine = o.StateMachine?.Set("spawn", 0) };
    static readonly Func<MonsterObject, MonsterObject> FreeShape = o => o with { StateMachine = o.StateMachine?.Set("free", 0) };

    /// <summary>The creation's shape for an entrance that starts from a waiting state, or null (no allocation).</summary>
    public static Func<MonsterObject, MonsterObject>? Shape(Entrance e) => e switch
    {
        Entrance.PillarFall => PillarShape,
        Entrance.Bathysphere => BathysphereShape,
        Entrance.Free => FreeShape,
        _ => null,
    };

    /// <summary>The <c>unrisen</c> argument SpawnMonster takes for this entrance: only the framework's own rise waits.</summary>
    public static bool Unrisen(Entrance e) => e == Entrance.Framework;

    /// <summary>Whether this entrance waits for a trigger (a player coming near) after the spawn, held until then: the
    /// set-piece monsters of the special rooms.</summary>
    public static bool Waits(Entrance e) => e is Entrance.PillarFall or Entrance.Bathysphere;

    /// <summary>The delay of the <paramref name="order"/>-th member of a pack (0 first) after the pack's own start, as
    /// MonsterEmerge.SchedulePackEmergeLocked staggers a buried pack: 0.15-0.3 s apart, at most 1.8 s.</summary>
    public static double Stagger(int order, Random random) => order <= 0 ? 0 : Math.Min(1.8, order * (0.15 + random.NextDouble() * 0.15));

    /// <summary>Holds a monster just spawned until its trigger (a waiting entrance): busy for good, not aggressive.</summary>
    public static void Hold(Player player, uint id)
    {
        if (player.Area.Monsters.TryGetValue(id, out var m))
        {
            m.BusyUntil = double.PositiveInfinity;
            m.Aggro = false;
        }
    }

    /// <summary>Plays <paramref name="e"/> now on a monster the caller has just spawned (or held): the action or state
    /// change every client in the area gets, and the monster busy for the clip. Returns the seconds it is held (0 when
    /// nothing was played: no entrance, the monster gone, or the Emerge action unknown). <paramref name="log"/> names it
    /// in the server log; null keeps a pack's spawns quiet.</summary>
    public static async Task<double> Play(Player player, uint id, Entrance e, string? log = null)
    {
        if (e is Entrance.None or Entrance.Framework || player.Closed || !player.Area.Monsters.TryGetValue(id, out var m)
            || m.Dead || m.Variety is not { } v) return 0;
        double seconds = Seconds(v, e);
        switch (e)
        {
            case Entrance.Emerge:
                if (global::Game.Emerges?.SkillId is not ushort skill) return 0;
                bool sent = false;
                // As the opening's zombie bite (Rules.Quests): 0x1ab + 0x1ac in place, aimed at itself, in the area's frame.
                await global::Game.SendWorldRecord(player, id, [], log is null ? null : $"0x01ab {log} 0x{id:x} emerges ({seconds:0.00} s)", atGate: () =>
                {
                    if (player.Closed || m.Dead || player.Area.Monsters.GetValueOrDefault(id) != m) return null;
                    var at = m.Walk.Position(AreaTime(player));
                    m.BusyUntil = Math.Max(m.BusyUntil is double.PositiveInfinity ? 0 : m.BusyUntil, AreaTime(player) + seconds);
                    global::Game.EmergeStartsLocked(player, m, seconds);
                    sent = true;
                    return InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, skill, m.NextSequence(), 0x0800, id);
                });
                return sent ? seconds : 0;
            case Entrance.Revive:
                await Change(player, id, m, "reviving", 1, seconds, log);
                return seconds;
            case Entrance.Free:
                await Change(player, id, m, "free", 1, seconds, log);
                return seconds;
            case Entrance.PillarFall:
                await Change(player, id, m, "spawn", 2, seconds, log);
                return seconds;
            case Entrance.Bathysphere:
                await Change(player, id, m, "spawn", 2, seconds, log);
                // spawn 3 runs EnableRendering (client): whatever the emerge's "show" event did, the octopus is visible
                // after its clip, and a client that joins later creates it visible.
                global::Game.SendAfter(player, seconds, () => player.Area.Monsters.TryGetValue(id, out var still) && ReferenceEquals(still, m) && !m.Dead
                    ? global::Game.SetMonsterStateAsync(player, id, m, "spawn", 3, log is null ? null : $"0x02bc {log} 0x{id:x} spawn=3 (shown)")
                    : Task.CompletedTask);
                return seconds;
        }
        return 0;
    }

    // A state change the .ot animates (a change, after the creation), the monster busy for the clip and its AI free after.
    static async Task Change(Player player, uint id, SpawnedMonster m, string state, int value, double seconds, string? log)
    {
        m.BusyUntil = AreaTime(player) + seconds;
        if (m.Hostile) m.Aggro = true;
        await global::Game.SetMonsterStateAsync(player, id, m, state, value, log is null ? null : $"0x02bc {log} 0x{id:x} {state}={value} ({seconds:0.00} s)");
    }
}
