using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>
/// A small, deterministic harness for monster AI decisions. It builds the same kind of player and area the
/// lockstep tests use: no socket, no wall clock, no real client. Tests advance time explicitly through
/// <see cref="Plan"/> and inspect the returned <see cref="MonsterAiPlan"/>.
/// </summary>
internal sealed class MonsterAiHarness : IDisposable
{
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");

    public Player Player { get; }
    public AreaLayout Layout { get; }

    public MonsterAiHarness(bool lockstep = false, AreaLayout? layout = null, string character = "monster-ai",
        InstanceState? instance = null)
    {
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

        Layout = layout ?? new AreaLayout(1, character, 300, 300, 100, 100, (_, _) => true, []);
        Player = new Player(Layout, 1, 1)
        {
            // Below the monsters' ids, so it ticks first in a frame (the client ticks objects in ascending id).
            Id = 0x1000,
            Pools = new(1, 1000, 100, 2, 0),
            PlayerLife = 500,
            Connection = { PlayerSent = true, LockstepClient = lockstep },
            Character = { Name = character },
            Instance = instance!,
        };
        instance?.AddPlayer(Player);
    }

    public SpawnedMonster AddMonster(uint id, PlayerWalk walk, MonsterAttack? attack = null,
        int aggroRange = 60, bool aggroed = true, bool hostile = true, uint maxLife = 1000, int stopRange = 2)
    {
        var at = walk.Position(0);
        var monster = new SpawnedMonster($"monster-{id:x}", walk, aggroRange, stopRange, maxLife)
        {
            Attack = attack,
            Aggro = aggroed,
            Hostile = hostile,
            SpawnAnchor = at,
        };
        Player.Area.Monsters[id] = monster;
        return monster;
    }

    public Game.MonsterAiPlan Plan(double now, MonsterAiCadence? cadence = null) =>
        Game.PlanMonsterAi(Player, cadence ?? new MonsterAiCadence(), now);

    public static MonsterAttack Melee(ushort skillId = 0x3188, double seconds = 2, double range = 8) =>
        new(skillId, seconds, range, DamagePacket.Empty);

    public static MonsterAttack Ranged(ushort skillId = 0x1535, double seconds = 1, double range = 30) =>
        new(skillId, seconds, range, DamagePacket.Empty) { Ranged = true };

    public void Dispose()
    {
        Player.Closed = true;
        lifetime.Stop(ex => throw ex);
        Game.CombatLifetime = previousLifetime;
        if (previousLogic is not null) Program.SetGameLogic(previousLogic);
    }
}
