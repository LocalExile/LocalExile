using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Core.Projectiles;
using GameServer.Modding;
using Xunit;

namespace GameServer.Gateway.Tests;

public class LockstepMonsterTests : IDisposable
{
    // The planner only works under the Game module's own lifetime, with its logic installed (CurrentGameWork), as the
    // Behemoth tests set them.
    readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
    readonly IModuleLifetime? previousLifetime = Game.CombatLifetime;
    readonly ModuleLifetime lifetime = new("Game");
    public LockstepMonsterTests()
    {
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
    }
    public void Dispose()
    {
        lifetime.Stop(ex => throw ex);
        Game.CombatLifetime = previousLifetime;
        if (previousLogic is not null) Program.SetGameLogic(previousLogic);
    }

    static Player PlayerOf(bool lockstep, string? character = null) => new(new(1, "chase", 300, 300, 100, 100, null, []), 1, 1)
    {
        // Below the monsters' ids, so it ticks first in a frame (the client ticks objects in ascending id).
        Id = 0x1000,
        Pools = new(1, 1000, 100, 2, 0),
        PlayerLife = 500,
        Connection = { PlayerSent = true, LockstepClient = lockstep },
        Character = { Name = character }
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_straight_projectile_monster_approaches_a_wall_and_fires_through_an_opening(bool lockstep)
    {
        bool open = false;
        var layout = new AreaLayout(1, "chase", 300, 300, 100, 100, (_, _) => true, [])
            { Sight = (x, y) => x == 110 && y == 100 && !open ? 0 : 1 };
        var player = new Player(layout, 1, 1) { Pools = new(1, 1000, 100, 2, 0), PlayerLife = 500, Connection = { PlayerSent = true, LockstepClient = lockstep } };
        var shooter = new SpawnedMonster("archer", new PlayerWalk(120, 100, 8), 60, 2, 10)
        {
            Attack = new(1, 1, 30, DamagePacket.Empty) { Ranged = true, Projectile = new("arrow", 75, false, 1) },
        };
        player.Area.Monsters[0x3004] = shooter;
        var cadence = new MonsterAiCadence();
        var blocked = Game.PlanMonsterAi(player, cadence, 1);
        Assert.Empty(blocked.Swings);
        Assert.NotEmpty(blocked.MoveLegs);
        open = true;
        // Stand, then act: in reach mid-walk it gets no new walk and shoots once the walk has ended.
        Assert.Empty(Game.PlanMonsterAi(player, cadence, 1.25).Swings);
        Assert.Single(Game.PlanMonsterAi(player, cadence, shooter.Walk.ArrivesAt + 0.01).Swings);
    }

    static SpawnedMonster Drowned(PlayerWalk walk) => new("Drowned", walk, aggroRange: 60, stopRange: 2, maxLife: 23)
    {
        Attack = new(0x3188, 2.0, 8, DamagePacket.Empty), Aggro = true, LastTarget = (100, 100),
    };

    // A lockstep client's chase walk-up (the attack aimed at the player) swings by itself in the frame its own goal test
    // finds the player in reach (07 §5): where it stands when the order applies, after its steps in a frame against the
    // player's cell as his tick left it, or where a blocked step stopped it; out of reach at its path's end it searches
    // again toward the player. The server takes that swing from that frame's start with no order, and gives a standing
    // lockstep melee monster in reach the chase, not a swing order. A monster in a hit's recovery is ordered only from the
    // frame after the one its tick ends the recovery in. Only a chase the client runs is tested, not a Move that sets
    // LastTarget; an in-place attack, a monster that never walks and a predictive client keep their swing orders. A
    // lockstep in-place attack starts at the start of the frame its order goes out in, from the cell the steps before
    // that leave the monster on.
    [Fact]
    public void A_chase_walk_up_swings_in_the_frame_the_client_finds_the_player_in_reach()
    {
        static SpawnedMonster Chasing(SpawnedMonster m)
        {
            m.ClientChase = m.ActionGeneration;   // its chase order went out
            return m;
        }
        // Its own step: (108, 100) at 0.25 is 8 cells from the player, in the frame from 0.231; the stop waits for the next
        // tick's steps, and the next is due at 0.375, so it stands there.
        var player = PlayerOf(lockstep: true);
        player.Connection.LockstepFrame = (1.023, 1.056);
        var arrived = Chasing(Drowned(new PlayerWalk(110, 100, 8)));
        arrived.Walk.Order(104, 100, now: 0);   // a step every 0.125 s
        var walking = Drowned(new PlayerWalk(140, 100, 8));
        walking.Walk.Order(100, 100, now: 1);   // 40 cells from the player
        var blocked = Drowned(new PlayerWalk(130, 100, 8));
        blocked.Walk.Order(100, 100, now: 0);
        blocked.Walk.StopAt(0.5);   // a step found blocked half a second in, 27 cells from the player
        // Standing 4 cells off with no chase open: the chase, not a swing order. A walk-up whose first step, at 0.025,
        // runs into that body tests the goal where it stopped, 8 cells off: it swings, from the first frame.
        var standing = Drowned(new PlayerWalk(100, 104, 8));
        standing.LastTarget = null;
        var stopped = Chasing(Drowned(new PlayerWalk(100, 108, 8)));
        stopped.Walk.Order(100, 100, now: -0.1);
        // A melee monster that never walks (MovementSpeed 0, a vine) gets no chase: in reach it keeps the swing order.
        var vine = new SpawnedMonster("Vine", new PlayerWalk(105, 105, 8), aggroRange: 60, stopRange: 2, maxLife: 23)
        {
            Attack = new(0x3188, 2.0, 8, DamagePacket.Empty), Aggro = true,
            Variety = new MonsterCatalog.Variety(0, "Vine", "Vine", "Vine", null, null, MovementSpeed: 0),
        };
        player.Area.Monsters[0x3000] = arrived;
        player.Area.Monsters[0x3001] = walking;
        player.Area.Monsters[0x3005] = blocked;
        player.Area.Monsters[0x3006] = standing;
        player.Area.Monsters[0x3007] = stopped;
        player.Area.Monsters[0x3009] = vine;
        // Faster walkers (a step every 0.025 s straight on). Round a wall's corner, the waypoint (106, 95) at 0.275 is the
        // first cell in reach: it stands there at once, though its next step is due at 0.308, in the next frame. Straight
        // on, (94, 96) at 0.600 and (95, 96) at 0.625 come within reach in the frame from 0.594, mid-piece: the stop takes
        // the next frame's step at 0.650 to (96, 96) and keeps the 10 ms since it for the next walk.
        var cornering = Chasing(Drowned(new PlayerWalk(106, 84, 40, walkable: (x, y) => x is < 92 or > 105 || y is < 80 or > 95)));
        cornering.Walk.Order(99, 101, now: 0);
        var sprinter = Chasing(Drowned(new PlayerWalk(70, 96, 40)));
        sprinter.Walk.Order(99, 96, now: 0);
        player.Area.Monsters[0x300b] = cornering;
        player.Area.Monsters[0x300c] = sprinter;
        var plan = Game.PlanMonsterAi(player, new MonsterAiCadence(), now: 1.03);
        Assert.Equal([0x3000u, 0x3007u, 0x300bu, 0x300cu], plan.ArrivedSwings.Select(s => s.Id));
        Assert.Equal(0.264, plan.ArrivedSwings[2].BegunAt, 3);
        Assert.Equal((106, 95), cornering.Walk.Position(1.03));
        Assert.Equal(0.594, plan.ArrivedSwings[3].BegunAt, 3);
        Assert.Equal((96, 96), sprinter.Walk.Position(1.03));
        sprinter.Walk.Order(99, 96, now: 1.03);
        Assert.Equal(1.03 - 0.010 + 0.025, sprinter.Walk.Steps(1.03, 2)[0].At, 4);
        Assert.Equal(0.231, plan.ArrivedSwings[0].BegunAt, 3);
        Assert.Equal(0.231 + 2.0 + player.LockstepActionTail, arrived.BusyUntil, 3);
        Assert.Equal((108, 100), arrived.Walk.Position(1.03));
        Assert.False(arrived.Walk.Moving(1.03));
        Assert.Null(arrived.LastTarget);
        Assert.Equal(arrived.ActionGeneration, arrived.SwingGeneration);
        Assert.Equal(0.0, plan.ArrivedSwings[1].BegunAt, 3);
        Assert.Equal((100, 108), stopped.Walk.Position(1.03));
        Assert.Equal([0x3001u, 0x3005u], plan.Legs.Select(c => c.Id));   // far off: ordered again, in legs
        Assert.Equal([0x3006u], plan.Chases.Select(c => c.Id));
        Assert.Equal([0x3009u], plan.Swings.Select(s => s.Id));
        // The order's own apply: in reach where the monster stands, the swing starts in the order's frame and no walk-up
        // opens; out of reach, the walk-up opens for the step pass.
        var near = Drowned(new PlayerWalk(106, 100, 8));
        Assert.Equal(((106, 100), (100, 100)), Game.PlaceLockstepChase(player, near, 7, 1.023));
        Assert.Equal(1.023, near.ClientSwingAt);
        Assert.Equal(7, near.ClientSwingAction);
        Assert.Null(near.ClientChase);
        var far = Drowned(new PlayerWalk(130, 100, 8));
        Game.PlaceLockstepChase(player, far, 7, 1.023);
        Assert.Equal(7, far.ClientChase);
        Assert.Null(far.ClientSwingAt);
        Assert.Equal((100, 100), far.LastTarget);
        // A hit's recovery holds the client's monster (0x141e941a0): a chase that comes meanwhile waits, and the monster's
        // own tick starts it in the frame that ends the recovery, after the player's tick. A 1.0 s 0x1d1 written in the
        // frame from 1.023 ends in the frame 31 later, from 2.046: nothing is ordered in it, even with the clock past its
        // end before its 0x2b7 has gone out, and the chase in the next frame, from 2.079, starts at once and tests the
        // player's cell after his step in the frame from 2.046, 8.1 cells off (7.3 before it), so it walks up instead of
        // swinging.
        var hurtConn = PlayerOf(lockstep: true);
        hurtConn.Walk.Order(140, 140, now: 2.013);   // his first step, diagonal, at 2.051
        var hurt = new SpawnedMonster("Drowned", new PlayerWalk(93, 102, 8), aggroRange: 60, stopRange: 2, maxLife: 23)
        {
            Attack = new(0x3188, 2.0, 8, DamagePacket.Empty), Aggro = true, HitAnimations = [new(0, 1.0)],
        };
        hurtConn.Area.Monsters[0x3000] = hurt;
        hurtConn.Connection.LockstepFrame = (1.023, 1.056);
        // This scenario fixes the native recovery duration; the server's stun formula is tested separately.
        hurt.FlinchUntil = 2.024;
        Game.TakeHitPacket(hurtConn, 0x3000, hurt, hurt.FlinchUntil, 1.024);   // its send gate
        Assert.Equal(1.023 + 32 * 0.033, hurt.FlinchUntil, 9);
        hurtConn.Connection.LockstepFrame = (2.046, 2.079);
        Assert.Empty(Game.PlanMonsterAi(hurtConn, new MonsterAiCadence(), now: 2.08).Chases);
        hurtConn.Connection.LockstepFrame = (2.079, 2.112);
        var (_, _, recovered, _, _) = Assert.Single(Game.PlanMonsterAi(hurtConn, new MonsterAiCadence(), now: 2.083).Chases);
        Assert.Equal(((93, 102), (101, 101)), Game.PlaceLockstepChase(hurtConn, hurt, recovered, 2.079));
        Assert.Null(hurt.ClientSwingAt);
        Assert.Equal(recovered, hurt.ClientChase);
        // A type the client never walks (Pathfinding immobile: a unique Maven's orb, MovementSpeed 20) gets no chase and
        // no Move, like a variety with MovementSpeed 0; the small orb, whose type is not immobile, is chased with.
        var orbs = new MonsterCatalog();
        foreach (var (type, walks) in new[] { ("Metadata/Monsters/MavenBoss/TheMavenMapBeamOrb", false), ("Metadata/Monsters/MavenBoss/TheMavenMapBeamOrbSmall", true) })
        {
            var arena = PlayerOf(lockstep: true);
            arena.Connection.LockstepFrame = (1.023, 1.056);
            arena.Area.Monsters[0x3010] = new SpawnedMonster("orb", new PlayerWalk(130, 100, 20), aggroRange: 60, stopRange: 2, maxLife: 23)
            {
                Attack = new(0x3188, 2.0, 8, DamagePacket.Empty), Aggro = true, Variety = orbs.Find(type),
            };
            var orders = Game.PlanMonsterAi(arena, new MonsterAiCadence(), now: 1.03);
            Assert.Equal(walks, orders.Chases.Count + orders.Moves.Count + orders.MoveLegs.Count + orders.Legs.Count > 0);
        }
        // The recovery cancels the walk with the client's own stop, which waits for the tick (0x141e38420, 0x141e35a50):
        // a walker hit in the frame from 1.0 to 1.033 still takes its step due at 1.025 and stands a cell further on, with
        // the 8 ms since that step kept for its next walk. Without frames it stands where the hit finds it. The frame is
        // the one the 0x1d1 is written in: a hit committed a frame earlier (a projectile's, whose output follows its
        // commit) leaves the walker walking until then, as the client's does.
        foreach (bool frames in new[] { true, false })
        {
            (double Start, double End) sending = (0.967, 1.0);
            var walk = frames ? new PlayerWalk(100, 100, 8) { FrameOf = at => (Math.Min(at, sending.Start), sending.End) } : new PlayerWalk(100, 100, 8);
            walk.Order(110, 100, now: 0.9);
            var struck = new SpawnedMonster("Drowned", walk, aggroRange: 60, stopRange: 2, maxLife: 23) { HitAnimations = [new(0, 1.0)] };
            Assert.True(HitReaction.TryFlinch(struck, new(100), 0.999, new Random(1)));
            Assert.Equal(frames, walk.Moving(1.001));
            hurtConn.Connection.LockstepFrame = sending = (1.0, 1.033);
            Game.TakeHitPacket(hurtConn, 0x3002, struck, struck.FlinchUntil, 1.001);   // its send gate
            sending = (1.033, 1.066);
            Assert.Equal(frames ? (101, 100) : (100, 100), walk.Position(1.04));
            Assert.False(walk.Moving(1.04));
            walk.Order(110, 100, now: 1.04);
            Assert.Equal(frames ? 1.033 + 0.125 - 0.008 : 1.04 + 0.125, walk.Steps(1.04, 2)[0].At, 3);
        }
        // A Rampage stun's 0x1d1 is held in the same frames, and the stun's hold on the AI with it: 0.35 s from 10.0,
        // written at 10.001 in the frame from 9.990 with 0.349 s left, ends in the frame 11 later.
        var stunned = Drowned(new PlayerWalk(93, 102, 8));
        stunned.FlinchUntil = stunned.BusyUntil = 10.35;
        hurtConn.Connection.LockstepFrame = (9.990, 10.023);
        Assert.NotNull(Game.RampageStunPacket(hurtConn, new(0x3001, stunned, 1, stunned.ActionGeneration, 0, 0, 0, 10.35), 10.001));
        Assert.Equal(9.990 + 12 * 0.033, stunned.FlinchUntil, 9);
        Assert.Equal(stunned.FlinchUntil, stunned.BusyUntil);
        // A trial choice can pause the area between an accepted hit and its recovery presentation.
        hurtConn.Clock.Stop();
        var stillAlive = new SpawnedMonster("Drowned", new PlayerWalk(93, 102, 8), 60, 2, 23)
            { HitAnimations = [new(0, 1.0)] };
        hurtConn.Area.Monsters[0x3003] = stillAlive;
        var pausedHit = Game.CaptureQuestWorldOutput(hurtConn, new WorldAdmission(hurtConn.Connection.WorldOutput, []),
            () => Game.SendMonsterFlinch(hurtConn, 0x3003, stillAlive, new(100), log: false));
        Assert.Equal(GameServer.Core.Protocol.Instance.InstanceProtocol.ActorAnimationId,
            BinaryPrimitives.ReadUInt16BigEndian(Assert.Single(pausedHit.Records).CopyBytes()));
        Assert.True(hurtConn.Paused);
        // A frame end overtakes the next chase (the AI pass and the frame loop are separate tasks): in that frame the
        // client still runs the walk-up, which steps into reach at 0.25 and swings. The chase is not sent into the swing,
        // and the next pass takes it from that frame's start.
        var overtaken = PlayerOf(lockstep: true);
        overtaken.Connection.LockstepFrame = (0.231, 0.264);
        var racing = Chasing(Drowned(new PlayerWalk(110, 100, 8)));
        racing.Walk.Order(104, 100, now: 0);
        overtaken.Area.Monsters[0x300a] = racing;
        plan = Game.PlanMonsterAi(overtaken, new MonsterAiCadence(), now: 0.235);
        var (_, _, chase, chaseFrom, chaseTo) = Assert.Single(plan.Chases);
        overtaken.Connection.LockstepFrame = (0.264, 0.297);
        Assert.Null(Game.ChaseAtGate(overtaken, plan, 0x300a, racing, chase, chaseFrom, chaseTo));
        Assert.Equal((108, 100), racing.Walk.Position(0.3));
        plan = Game.PlanMonsterAi(overtaken, new MonsterAiCadence(), now: 0.27);
        Assert.Equal(0.231, Assert.Single(plan.ArrivedSwings).BegunAt, 3);

        // The player walks into its reach: his step to (105, 100) at 0.541 puts the Drowned at (100, 106) 7.8 cells off, in
        // the frame from 0.528, though outside the 2 cells inside the reach the server once kept for a walking player. It
        // swings, and its step due at 0.625 is not taken.
        var walkIn = PlayerOf(lockstep: true);
        walkIn.Connection.LockstepFrame = (0.561, 0.594);
        walkIn.Walk.Teleport(125, 100, 0);
        walkIn.Walk.Order(60, 100, 0);
        var crossing = Chasing(Drowned(new PlayerWalk(100, 110, 8)));
        crossing.Walk.Order(100, 90, now: 0);
        walkIn.Area.Monsters[0x3002] = crossing;
        plan = Game.PlanMonsterAi(walkIn, new MonsterAiCadence(), now: 0.57);
        Assert.Equal(0.528, Assert.Single(plan.ArrivedSwings).BegunAt, 3);
        Assert.Empty(plan.Swings);
        Assert.Equal((100, 106), crossing.Walk.Position(0.7));

        // At its path's end out of reach (the player went on to (100, 60)), the walk-up searches again toward his cell, in
        // the same frame. A Move that sets LastTarget (the King's, a Rampage chase) is no walk-up: it walks on past the
        // player within reach.
        var gone = PlayerOf(lockstep: true);
        gone.Connection.LockstepFrame = (3.003, 3.036);
        gone.Walk.Order(100, 60, 0);
        var late = Chasing(Drowned(new PlayerWalk(130, 100, 8)));
        var walkUp = late.Walk.Approach(100, 100, 7, 0, tolerance: 1);
        Assert.Equal(((108, 100), 2.75), (walkUp.Stop, walkUp.At));
        var mover = Drowned(new PlayerWalk(106, 75, 8));
        mover.Walk.Order(106, 40, now: 1.5);   // within reach of the player's cell from (106, 65) at 2.75
        mover.LastTarget = (106, 40);
        gone.Area.Monsters[0x3003] = late;
        gone.Area.Monsters[0x3008] = mover;
        Game.StepWalkers(gone, 3.01);
        Assert.True(late.Walk.Moving(3.003));
        Assert.InRange(Math.Sqrt(Math.Pow(late.Walk.Destination.X - 100, 2) + Math.Pow(late.Walk.Destination.Y - 60, 2)), 0, 8);
        Assert.Equal(late.ActionGeneration, late.ClientChase);
        Assert.Equal((106, 40), mover.Walk.Destination);
        Assert.True(mover.Walk.Moving(3.003));

        // Stand, then act: a ranged monster's in-place attack is not ordered while it walks (the client's leaves the Move
        // running, so the shot flew mid-walk and the next order put it back); in reach it walks on to its Move's end.
        SpawnedMonster Spitter(PlayerWalk walk) => new("Spitter", walk, aggroRange: 60, stopRange: 2, maxLife: 10)
        {
            Attack = new(0x1535, 1.0, 30, DamagePacket.Empty) { Ranged = true }, Aggro = true, LastTarget = (120, 100),
        };
        var ranged = PlayerOf(lockstep: true);
        var shooter = Spitter(new PlayerWalk(130, 100, 8));
        shooter.Walk.Order(120, 100, now: 6);
        ranged.Area.Monsters[0x3004] = shooter;
        plan = Game.PlanMonsterAi(ranged, new MonsterAiCadence(), now: 6.5);
        Assert.Empty(plan.Swings);
        Assert.True(shooter.Walk.Moving(6.6));
        Assert.Equal((120, 100), shooter.Walk.Destination);
        // Its order starts at the start of the frame it goes out in, from where the steps before it leave it. Written after
        // the 0x2b7 that ended the frame from 0.099 and before that frame's steps were replayed: the Drowned's step at
        // 0.105 blocks the Spitter's to (50, 55) at 0.100, so it shoots from (50, 56), busy from 0.132. A freeze sent
        // after the frame's start and before the order cancels it; a predictive client's starts when written.
        var shooting = PlayerOf(lockstep: true);
        shooting.Connection.LockstepFrame = (0.132, 0.165);
        shooting.WalkersSteppedTo = 0.099;
        var blocker = Drowned(new PlayerWalk(50, 50, 1 / 0.105, size: 2));
        blocker.Walk.Order(50, 70, now: 0);
        var spitter = Spitter(new PlayerWalk(50, 56, 10, size: 2));
        spitter.Walk.Order(50, 36, now: 0);
        shooting.Area.Monsters[0x3000] = blocker;
        shooting.Area.Monsters[0x3001] = spitter;
        spitter.Sequence = 0x8070;
        var shot = Game.MonsterSwingOrderLocked(shooting, spitter, spitter.Attack!, 7, generic: true, 0, 0.14);
        Assert.Equal(0x8071, spitter.Sequence);
        Assert.Equal(0x8071, shot!.Value.Sequence);
        Assert.Equal((0.132, 1.0, (50, 56)), (Math.Round(shot!.Value.StartedAt, 9), shot.Value.Seconds, shot.Value.From));
        Assert.Equal(0.132 + 1.0 + 0.066, spitter.BusyUntil, 9);
        Assert.NotNull(spitter.Ailments.Freeze(2, 0.15, _ => 0, _ => 0));
        Assert.Null(Game.MonsterSwingOrderLocked(shooting, spitter, spitter.Attack!, 8, generic: true, 0, 0.16));
        Assert.Equal(0x8071, spitter.Sequence);
        Assert.Equal(0.14, Game.LockstepOrderStart(PlayerOf(lockstep: false), 0.14));

        // Scripted dashes and ordinary casts belong to one actor. A cast chooses its sequence only at admission;
        // asking for a sequence before that must not spend one, or interleaved King actions go backwards or skip.
        var scripted = PlayerOf(lockstep: true);
        var king = Drowned(new PlayerWalk(100, 100, 8));
        king.Sequence = 0xfffd;
        Assert.Equal((ushort)0xfffe, KingInMists.SequenceForAction(scripted, king, swing: false));
        Assert.Null(KingInMists.SequenceForAction(scripted, king, swing: true));
        Assert.Equal((ushort)0xfffe, king.Sequence);
        var cast = Game.MonsterSwingOrderLocked(scripted, king, king.Attack!, 1, generic: false, 1, 0);
        Assert.Equal((ushort)0xffff, cast!.Value.Sequence);
        Assert.Equal((ushort)0x8000, KingInMists.SequenceForAction(scripted, king, swing: false));
        var scriptedPredictive = PlayerOf(lockstep: false);
        var predictiveKing = Drowned(new PlayerWalk(100, 100, 8));
        ushort predictiveSequence = predictiveKing.Sequence;
        ushort direct = KingInMists.SequenceForAction(scriptedPredictive, predictiveKing, swing: false)!.Value;
        ushort explicitCast = KingInMists.SequenceForAction(scriptedPredictive, predictiveKing, swing: true)!.Value;
        Assert.Equal((ushort)(direct + 1), explicitCast);
        Assert.Equal(predictiveSequence, predictiveKing.Sequence);

        // A scripted dash's first pair is the actor's origin, then its aim. The native action start places the actor
        // on that origin (always in lockstep; beyond the correction threshold in predictive), even with a target id.
        // Keep the object header, player target, skill and sequence while encoding the two distinct cells in order.
        Assert.Equal(new byte[]
        {
            0x01, 0xab, 0x08, 0, 0, 1, 0, 0, 0, 0, 0x70, 0x01, 0, 0x80, 0, 0, 0x10, 0,
            0x80, 0xf3, 0x82, 0x63, 0x80, 0xfd, 0x82, 0x72, 0x40, 0x0c, 0x80, 0x05,
        }, KingInMists.MovementAction(0x08000001, (243, 611), (253, 626), 0x400c, 0x8005, player.Id, 0x7001));

        var predictive = PlayerOf(lockstep: false);
        var monster = Drowned(new PlayerWalk(104, 100, 8));
        predictive.Area.Monsters[0x3000] = monster;
        var walker = Spitter(new PlayerWalk(130, 100, 8));
        walker.Walk.Order(120, 100, now: 0);
        predictive.Area.Monsters[0x3004] = walker;
        plan = Game.PlanMonsterAi(predictive, new MonsterAiCadence(), now: 1);
        Assert.Empty(plan.ArrivedSwings);
        Assert.Equal([0x3000u], plan.Swings.Select(s => s.Id));   // the walking Spitter shoots once it stands
        Assert.True(walker.Walk.Moving(1.1));
    }

    // A melee chase farther than a leg past the reach goes as a Move to the cell a leg along its walk-up, placed by the
    // plan (the client's one search budget per frame, 07 §5); within a leg of the reach the attack aimed at the player
    // walks up as before.
    [Fact]
    public void A_boss_can_acquire_a_nearby_golem_before_its_owner_enters_aggro_range()
    {
        var player = PlayerOf(lockstep: false);
        var boss = Drowned(new PlayerWalk(200, 100, 8));
        boss.Aggro = false;
        var guard = Drowned(new PlayerWalk(202, 100, 8));
        var definition = Assert.IsType<GolemCatalog.Definition>(new GolemCatalog().Find("SummonStoneGolem"));
        var golem = new GolemState.Golem(0x3010, guard, definition, 1);
        player.Golems.All[golem.Id] = golem;
        player.Area.Monsters[0x3000] = boss;
        Game.PlanMonsterAi(player, new MonsterAiCadence(), 1);
        Assert.Same(golem, Assert.Single(player.Golems.IncomingHits).Target);
        Assert.Same(player, boss.Target);

        guard.Life = 0;
        boss.Target = null;
        Assert.False(Game.MonsterTargetsLocked(player, 0x3000, boss, (200, 100), 100, 2));
    }

    [Fact]
    public void A_far_melee_chase_goes_in_legs_and_a_near_one_as_the_attack_walk_up()
    {
        var player = PlayerOf(lockstep: false);
        var far = Drowned(new PlayerWalk(160, 100, 8));    // 60 cells from the player, reach 8: beyond a leg of the reach
        var near = Drowned(new PlayerWalk(115, 100, 8));   // 15 cells: within it
        player.Area.Monsters[0x3000] = far;
        player.Area.Monsters[0x3001] = near;
        var plan = Game.PlanMonsterAi(player, new MonsterAiCadence(), now: 1);
        var leg = Assert.Single(plan.Legs);
        Assert.Equal(0x3000u, leg.Id);
        Assert.Equal((160, 100), leg.From);
        Assert.Equal((148, 100), leg.To);   // 12 cells along the walk-up, at 8 cells a second
        Assert.Equal((148, 100), far.Walk.Destination);
        Assert.True(far.Walk.Moving(1.5));
        Assert.Equal((1.125, (159, 100)), far.Walk.Steps(1, 2)[0]);   // from a stand, a whole step after the order
        Assert.Null(far.LastTarget);
        Assert.Equal([0x3001u], plan.Chases.Select(c => c.Id));
        Assert.DoesNotContain(0x3000u, plan.Chases.Select(c => c.Id));

        // A ranged chaser's Move to its surround slot is cut the same way while the slot is more than a leg away.
        var shooter = new SpawnedMonster("Spitter", new PlayerWalk(190, 100, 8), aggroRange: 60, stopRange: 2, maxLife: 10)
        {
            Attack = new(0x1535, 1.0, 30, DamagePacket.Empty) { Ranged = true }, Aggro = true,
        };
        player.Area.Monsters[0x3002] = shooter;
        plan = Game.PlanMonsterAi(player, new MonsterAiCadence(), now: 2);
        var moveLeg = Assert.Single(plan.MoveLegs);
        Assert.Equal(0x3002u, moveLeg.Id);
        Assert.Equal((190, 100), moveLeg.From);
        Assert.InRange(Math.Sqrt(Math.Pow(moveLeg.To.X - 190, 2) + Math.Pow(moveLeg.To.Y - 100, 2)), 11, 13);
        Assert.Equal(moveLeg.To, shooter.Walk.Destination);
        Assert.Equal(moveLeg.To, shooter.Leg);
        Assert.Empty(plan.Moves);

        // Out of the wake zone (asleep), a monster gets no order at all: the client's copy stands frozen out there.
        var asleep = Drowned(new PlayerWalk(170, 100, 8));
        asleep.Asleep = true;
        player.Area.Monsters[0x3003] = asleep;
        plan = Game.PlanMonsterAi(player, new MonsterAiCadence(), now: 3);
        Assert.DoesNotContain(0x3003u, plan.Legs.Select(l => l.Id).Concat(plan.Chases.Select(c => c.Id)).Concat(plan.MoveLegs.Select(l => l.Id)));
        Assert.False(asleep.Walk.Moving(3.5));

        // Predictive uses its continuous clock, not another connection's lockstep frame. Its stop still keeps elapsed
        // step time: 0x141e38420/0x141e35a50/0x141e50880 share this rule in both modes. The next leg starts with that
        // time unscaled, including when the temporary walk used to select the leg has a different step duration.
        var served = PlayerOf(lockstep: false);
        SpawnedMonster Spitter(uint id, int x, int y) => new("Spitter", served.NewMonsterWalk(id, x, y, 8, 2, false), aggroRange: 120,
            stopRange: 2, maxLife: 10)
        {
            Attack = new(0x1535, 1.0, 30, DamagePacket.Empty) { Ranged = true }, Aggro = true,
        };
        var walking = Spitter(0x3005, 190, 60);
        walking.Walk.Order(190, 20, now: 1.5);     // north, a step every 0.125 s: (190, 56) at 2.0
        var stopped = Spitter(0x3006, 190, 140);
        served.Connection.LockstepFrame = (1.947, 1.98);
        stopped.Walk.Order(230, 140, now: 1.5);    // east: (193, 140) at 1.875
        stopped.Walk.Order(193, 140, now: 1.96);   // stopped 0.085 s into its next step
        served.Area.Monsters[0x3005] = walking;
        served.Area.Monsters[0x3006] = stopped;
        served.Connection.LockstepFrame = (2.013, 2.046);
        var legs = Game.PlanMonsterAi(served, new MonsterAiCadence(), now: 2.03).MoveLegs;
        Assert.Equal([0x3005u, 0x3006u], legs.Select(l => l.Id));
        Assert.Equal(((190, 56), (193, 140)), (legs[0].From, legs[1].From));
        var steps = walking.Walk.Steps(2.03, 3);
        Assert.Equal(2.03 + (1 - 0.24) * (steps[1].At - steps[0].At), steps[0].At, 9);   // 0.03 s into a 0.125 s step
        steps = stopped.Walk.Steps(2.03, 3);
        Assert.Equal(2.03 - 0.085 + (steps[1].At - steps[0].At), steps[0].At, 9);   // predictive stop at1.96; not the lockstep frame end1.98
        Assert.Equal((193, 140), stopped.Walk.Position(2.03));
        Assert.Equal((legs[0].To, legs[1].To), (walking.Walk.Destination, stopped.Walk.Destination));

        // A diagonal stop can keep more time than the next horizontal step needs. Its due step belongs after the new
        // order, where the collision pass can see it, never retroactively before the order or in its reported origin.
        var due = new PlayerWalk(100, 100, 8);
        due.Order(120, 120, 0);
        due.Order(100, 100, 0.149);
        Assert.Equal((100, 100), due.Order(120, 100, 1));
        Assert.Equal((100, 100), due.Position(1));
        var resumed = due.Steps(1, 1.05);
        Assert.Single(resumed);
        Assert.Equal((101, 100), resumed[0].Cell);
        Assert.True(resumed[0].At > 1);
        Assert.Equal(1.101, due.Steps(1.05, 1.2).Single().At, 9);
    }

    // On a lockstep client a walker's position reads as of the current frame's start, so the leg's end must be read
    // along the walk itself: read as a position it was the walker's own cell, and every far melee chase went out as a
    // Move onto its own cell (live 2026-11-04: all 3 303 leg orders of two fights; the melee monsters stood). An
    // estimate that finds no way, standing or walking, keeps the attack aimed at the player, whose action then ends with
    // no walk-up.
    [Fact]
    public void A_lockstep_leg_placed_at_the_gate_goes_a_leg_along_or_keeps_the_attack()
    {
        var player = PlayerOf(lockstep: true);
        player.Connection.LockstepFrame = (1.0, 1.033);
        var far = Drowned(new PlayerWalk(160, 100, 8) { FrameOf = at => (Math.Min(at, 1.0), 1.033) });
        var (here, aim, attack) = Game.PlaceLockstepLeg(player, far, 1, 1.0);
        Assert.False(attack);
        Assert.Equal((160, 100), here);
        Assert.Equal((148, 100), aim);   // 12 cells along the walk-up, at 8 cells a second
        Assert.Equal((148, 100), far.Walk.Destination);
        Assert.Null(far.ClientChase);

        var walled = Drowned(new PlayerWalk(160, 100, 8, walkable: (x, y) => (x, y) == (160, 100)) { FrameOf = at => (Math.Min(at, 1.0), 1.033) });
        (here, aim, attack) = Game.PlaceLockstepLeg(player, walled, 1, 1.0);
        Assert.True(attack);
        Assert.Equal((160, 100), here);
        Assert.Equal((100, 100), aim);   // the player's cell
        Assert.Null(walled.LastTarget);
        Assert.Null(walled.ClientChase);
        // Walled in while it walks: the stop waits for the frame's steps, and the action ends all the same.
        bool walls = false;
        var cutOff = Drowned(new PlayerWalk(160, 100, 8, walkable: (x, y) => !walls || (x, y) == (160, 100)) { FrameOf = at => (Math.Min(at, 1.0), 1.033) });
        cutOff.Walk.Order(150, 100, now: 0.9);
        walls = true;
        Assert.True(Game.PlaceLockstepLeg(player, cutOff, 1, 1.0).Attack);
        Assert.Null(cutOff.LastTarget);
        Assert.Null(cutOff.ClientChase);

        // A monster a stop left 149 ms into a 177 ms diagonal step starts its leg from the stand with that time, as the
        // client does with the one order it gets: a step in the order's frame. The walk-up placed to find the leg, and the
        // Move a leg is cut from, never ran and must not spend it.
        double start = 1.0;
        SpawnedMonster Stood()
        {
            start = 1.0;
            var m = Drowned(new PlayerWalk(161, 101, 8) { FrameOf = at => (Math.Min(at, start), start + .033) });
            m.Walk.Order(150, 90, now: 0);
            m.Walk.Order(156, 96, now: 1.0);   // stands at (156, 96) after the frame
            start = 1.099;
            return m;
        }
        player.Connection.LockstepFrame = (1.099, 1.132);
        var stood = Stood();
        Assert.False(Game.PlaceLockstepLeg(player, stood, 1, 1.099).Attack);
        Assert.Single(stood.Walk.Steps(1.099, 1.132));
        stood = Stood();
        Assert.True(Game.PlaceLockstepMoveLeg(stood, (120, 96), 1.099).Taken);
        Assert.Single(stood.Walk.Steps(1.099, 1.132));
    }

    // A mortar attack is the client's own in both modes: its action fires only with a count on its skill record
    // (0x141ba7c30) and draws the MonsterMortar row skill_behaviour_variation names (0x141b6c390; none is row 0,
    // MortarMolten), as on GGG's Spitter records. The count is the skill's, the same on the record and in the server's
    // flight, which lands the hit but creates no object; a straight shot (the King's BugSoulrend) has no row, no count on
    // its record and keeps its object.
    [Fact]
    public async Task A_mortar_skill_record_carries_the_client_s_count_and_row_and_the_server_draws_no_mortar()
    {
        var skills = new SkillCatalog("data");
        foreach (bool lockstep in new[] { true, false })
        {
            var player = new Player(new(1, "mortar-goal", 300, 300, 100, 100, null, []), 1, 1)
            {
                Pools = new(1, 1000, 100, 2, 0),
                PlayerLife = 500,
                Connection = { PlayerSent = true, LockstepClient = lockstep },
                Instance = new()
            };
            // Exercise the real create path: the selected granted record and the AI must describe the same action.
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var writer = new TcpClient();
            var accepting = listener.AcceptTcpClientAsync();
            await writer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var reader = await accepting;
            var ciphers = new ConnectionCiphers(new byte[64], isClient: false);
            string database = Path.Combine(Path.GetTempPath(), $"localexile-mortar-goal-{Guid.NewGuid():N}.db");
            Saves.Open(database);
            try
            {
                player.Connection.Session = new("mortar-goal", writer.GetStream(), ciphers);
                var nativeVariety = new MonsterCatalog().Find("Metadata/Monsters/SandSpitters/SandSpitter")!;
                uint id = await Game.SpawnMonster(player, nativeVariety,
                    70, GameServer.Core.Protocol.Instance.MonsterRarity.Normal, 140, 100,
                    log: false, mods: MonsterModSet.None, unrisen: false);
                // Creates belong to the frame tail (0x14218a650), after established objects have ticked.
                int typeLength = GameServer.Core.Protocol.Instance.InstanceEntities.MonsterTypes([((ushort)nativeVariety.Row, (byte)70)]).Length;
                var createHeader = new byte[typeLength + 12];
                await reader.GetStream().ReadExactlyAsync(createHeader);
                new ConnectionCiphers(new byte[64], isClient: true).Receive.Process(createHeader);
                Assert.Equal(0x2bb, BinaryPrimitives.ReadUInt16BigEndian(createHeader.AsSpan(typeLength)));
                Assert.Equal(lockstep ? uint.MaxValue : 0u,
                    BinaryPrimitives.ReadUInt32BigEndian(createHeader.AsSpan(typeLength + 6)));
            }
            finally { TestEnvironment.ReleaseSaves(database); }
            foreach (var (effectId, row, count) in new[] { ("MMASandSpitterProjectile", 183, 1), ("MMASandSpitterProjectileLightning", 186, 1),
                ("ScavengerThrowFire", 55, 1), ("MMASandSpitterProjectileSideArea", 183, 3) })
            {
                int effect = skills.EffectRow(effectId);
                var mortar = skills.MonsterProjectile(effect);
                Assert.NotNull(mortar);
                Assert.Equal(row, mortar!.Variation);
                Assert.Equal(count, mortar.Count);
                var stats = Game.MonsterProjectileSkillStats(player, effect, 70,
                    new MonsterAttack(0x1535, 1.0, 30, DamagePacket.Empty) { Ranged = true, Projectile = mortar });
                int Stat(uint key) => Assert.Single(stats, s => s.Item1 == key).Item2;
                Assert.Equal(row, Stat(global::Stat.SkillBehaviourVariation));
                Assert.Equal(count, Stat(global::Stat.TotalNumberOfProjectilesToFire));
                Assert.Equal(count, Stat(global::Stat.VirtualTotalNumberOfProjectiles));
                Assert.Equal(count, Stat(global::Stat.VirtualTotalNumberOfArrows));
                var profile = Game.MonsterProjectileProfile(mortar, 5, 10, 30);
                Assert.True(profile.HideVisual, effectId);
                Assert.Equal(count, profile.Count);
            }
            // A spell mortar (monster_mortar, a different client action, not traced) keeps the server's object.
            int spellEffect = skills.EffectRow("LegionVaalViperSummonSnakeProjectile");
            var spell = skills.MonsterProjectile(spellEffect);
            Assert.NotNull(spell);
            Assert.Equal((0, 5), (spell!.Variation, spell.Count));
            Assert.DoesNotContain(Game.MonsterProjectileSkillStats(player, spellEffect, 70,
                    new MonsterAttack(0x1535, 1.0, 30, DamagePacket.Empty) { Ranged = true, Projectile = spell }),
                s => s.Item1 is Stat.SkillBehaviourVariation or Stat.VirtualTotalNumberOfProjectiles);
            Assert.False(Game.MonsterProjectileProfile(spell, 5, 10, 30).HideVisual);
            var bugs = new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/BugSoulrend", 200, Lobbed: false, 3) { Count = 6 };
            var straight = Game.MonsterProjectileSkillStats(player, skills.EffectRow("MMASandSpitterProjectile"), 70,
                new MonsterAttack(0x1535, 1.0, 30, DamagePacket.Empty) { Ranged = true, Projectile = bugs });
            Assert.DoesNotContain(straight, s => s.Item1 is Stat.SkillBehaviourVariation or Stat.VirtualTotalNumberOfProjectiles);
            Assert.False(Game.MonsterProjectileProfile(bugs, 5, 10, 30).HideVisual);
        }
        var spitter = skills.MonsterProjectile(skills.EffectRow("MMASandSpitterProjectile"))!;
        var variety = new MonsterCatalog().Find("Metadata/Monsters/SandSpitters/SandSpitter")!;
        var orderedSource = new SpawnedMonster("Spitter", new(100, 100, 20), 60, 2, 15) { Variety = variety, Level = 70 };
        var orderedAttack = new MonsterAttack(0x1535, 1, 30, DamagePacket.Empty)
            { Projectile = spitter, ReleaseEffect = skills.EffectRow("MMASandSpitterProjectile") };
        var selectedClips = new HashSet<string>();
        foreach (ushort sequence in new ushort[] { 0x8071, 0x8072, 0x8073, 0x8074 })
        {
            var clip = skills.MonsterContact(variety.Id, "SpellProjectile", sequence)!;
            var release = Game.MonsterReleaseFor(PlayerOf(true), variety,
                skills.EffectRow("MMASandSpitterProjectile"), 70, spitter, sequence)!;
            Assert.Equal(clip.Animation, release.Clip);
            Assert.Equal(clip.ContactFraction, release.Fraction);
            Assert.Equal(release, Game.MonsterAttackForSequence(PlayerOf(true), orderedSource, orderedAttack, sequence).Release);
            selectedClips.Add(release.Clip);
        }
        Assert.Equal(2, selectedClips.Count);
        Assert.Null(orderedAttack.Release); // Selecting an action never rewrites the reusable attack recipe.
        Assert.False(spitter.Lobbed);
        Assert.Equal((50, 3), (spitter.MinimumRange, spitter.SpreadRadius));
        // Spitter contact occurs on its twelfth 33 ms frame, not between frames at 0.371 s.
        Assert.Equal(10 + 12 * .033, Game.LockstepShotAt(10, .99 * .3745), 6);
        var direct = Game.MonsterProjectileProfile(spitter, 107.64, 11, 50) with { ContactCells = 2 };
        Assert.True(direct.DirectDamage);
        Assert.Null(direct.EndArea);
        // Native straight-path destinations for standing and moving targets (141b6c630).
        Assert.Equal(new ProjectileVector(848, 533), Game.MonsterMortarTarget(new(894, 554), new(890, 552),
            new(876, 546), 50, 3, 0xffff, 0x8000032, 0));
        Assert.Equal(new ProjectileVector(854, 583), Game.MonsterMortarTarget(new(894, 554), new(891, 557),
            new(877, 567), 50, 3, 0xffff, 0x8000032, 0));
        var aimed = PlayerOf(lockstep: true);
        aimed.Clock.Stop();
        aimed.Walk.Teleport(880, 548, 0);
        var source = new SpawnedMonster("Spitter", new(894, 554, 20), 60, 2, 15);
        var attack = new MonsterAttack(0x1535, 1, 30, DamagePacket.Empty) { Projectile = spitter };
        var session = new Game.ProjectileSession(aimed);
        try
        {
            var first = Game.MonsterProjectileUse(session, 0x8000032, source, attack, spitter, 0, orderedAim: (880, 548));
            aimed.Walk.Teleport(880, 564, 0);
            var dodged = Game.MonsterProjectileUse(session, 0x8000032, source, attack, spitter, 0, orderedAim: (880, 548));
            Assert.Equal(first.Origin, dodged.Origin);
            Assert.Equal(first.Aim, dodged.Aim);
            Assert.Equal(first.ProjectileTargets, dodged.ProjectileTargets);
            Assert.NotEqual(dodged.Aim, Game.MonsterProjectileUse(session, 0x8000032, source, attack, spitter, 0).Aim);
        }
        finally { session.Invalidate(); }
        foreach (bool dodge in new[] { false, true })
        {
            var world = new MortarContactWorld(dodge);
            var runtime = new ProjectileRuntime(world);
            runtime.Release(new(direct, new(2), new(2), 2, new(0, 0), new(20, 0))
                { ProjectileTargets = [new(50, 0)] });
            runtime.AdvanceTo(ProjectileRuntime.Time(1));
            Assert.Equal(dodge ? 0 : 1, world.Hits);
        }
    }

    [Fact]
    public void A_queued_boss_bar_cannot_reshow_a_corpse_a_hidden_phase_or_a_replaced_actor()
    {
        var player = PlayerOf(lockstep: true);
        var boss = new SpawnedMonster("Boss", new PlayerWalk(102, 100, 8), 60, 2, 10)
            { Variety = new(1, "boss", "Boss", "Monster", null, ["Positioned", "StateMachine"]) };
        boss.States = new([0, 0], 0, ["boss_life_bar", "aggro"]);
        boss.BossBarShown = true;
        const uint id = 0x3000;
        player.Area.Monsters[id] = boss;
        Assert.NotNull(Game.BossLifeBarRecord(player, id, boss));
        boss.States = boss.States.Set("boss_life_bar", 0);
        boss.Life = 0;
        Assert.Null(Game.BossLifeBarRecord(player, id, boss));
        Assert.Equal(0, boss.States.SharedStates[0]);
        boss.Life = 10;
        boss.BossBarShown = false;
        Assert.Null(Game.BossLifeBarRecord(player, id, boss));
        boss.BossBarShown = true;
        player.Area.Monsters.Remove(id);
        Assert.Null(Game.BossLifeBarRecord(player, id, boss));
    }

    [Fact]
    public async Task A_projectile_hit_keeps_its_action_sequence_after_the_monster_starts_another_action()
    {
        string saves = Path.Combine(Path.GetTempPath(), $"localexile-shot-sequence-{Guid.NewGuid():N}.db");
        Saves.Open(saves);
        try
        {
            foreach (bool lockstep in new[] { false, true })
            {
                var player = PlayerOf(lockstep, $"ShotSequence{lockstep}");
                player.Clock.Stop();
                player.Walk.Teleport(880, 548, 0);
                var source = new SpawnedMonster("Spitter", new(894, 554, 20), 60, 2, 15) { Sequence = 0x8071 };
                var skills = new SkillCatalog();
                var spitter = skills.MonsterProjectile(skills.EffectRow("MMASandSpitterProjectile"))!;
                var attack = new MonsterAttack(0x1535, 1, 30, DamagePacket.Empty) { Projectile = spitter, Spell = true };
                var session = new Game.ProjectileSession(player);
                try
                {
                    var use = Game.MonsterProjectileUse(session, 0x8000032, source, attack, spitter, 0, sequence: 0x8071);
                    var runtime = new ProjectileRuntime(new MortarContactWorld(false));
                    runtime.Release(use);
                    source.NextSequence();
                    var contact = new ProjectileDamage(Assert.Single(runtime.Projectiles), new(0x1000),
                        ProjectileRuntime.Time(1), "direct", new(880, 548));
                    var outcome = Game.CommitHostilePlayerHitLocked(session, contact,
                        Assert.IsType<HostileProjectileOffense>(use.Payload));
                    Assert.NotNull(outcome);
                    Assert.Equal(0x1af, BinaryPrimitives.ReadUInt16BigEndian(outcome.HitPacket));
                    Assert.Equal(0x8071, BinaryPrimitives.ReadUInt16BigEndian(outcome.HitPacket.AsSpan(12)));
                }
                finally { session.Invalidate(); await session.OutputCompleted; }
            }
        }
        finally
        {
            PlayerInventories.Forget("ShotSequenceFalse");
            PlayerInventories.Forget("ShotSequenceTrue");
            TestEnvironment.ReleaseSaves(saves);
        }
    }

    [Theory]
    [InlineData(2915)]
    [InlineData(2916)]
    public async Task Breaker_Toruul_spectral_throw_hits_a_player_who_steps_into_the_return_path(int effect)
    {
        var clock = new ToruulClock { At = 4 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var saved = Game.AreaUpdateContext.Value;
        try
        {
            Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
            player.ProjectileRuntimeState = fixture.Session;
            player.Walk.Teleport(113, 140, clock.At);
            var variety = Assert.IsType<MonsterCatalog.Variety>(Game.Monsters.Find("4191"));
            uint id = await Game.SpawnMonster(player, variety, 75, MonsterRarity.Unique, 100, 100,
                mods: MonsterModSet.None, placement: Game.MonsterPlacement.Established);
            var toruul = player.Area.Monsters[id];
            var attack = Assert.Single(toruul.Kit, entry => entry.Effect == effect).Attack;
            var projectile = Assert.IsType<SkillCatalog.MonsterProjectileInfo>(attack.Projectile);
            uint life = player.PlayerLife;
            Game.LaunchMonsterProjectile(player, id, toruul, attack, projectile, toruul.ActionGeneration,
                orderedAim: (130, 100), sequence: 0x8001, releasedFrom: (100, 100));
            var runtime = fixture.Session.Runtime;
            Step();
            var flight = Assert.Single(runtime.Projectiles);

            for (int frame = 0; frame < 120 && flight.Phase == 0 && runtime.Projectiles.Contains(flight); frame++)
                Step();

            Assert.Equal(1, flight.Phase);
            Assert.Contains(flight, runtime.Projectiles);
            Assert.Equal(life, player.PlayerLife);
            Assert.True(flight.Direction.X < 0);
            Assert.True(flight.Position.X > 105);

            var target = flight.Position + flight.Direction * ((flight.Position - new ProjectileVector(100, 100)).Length / 2);
            player.Walk.Teleport((int)Math.Round(target.X), (int)Math.Round(target.Y), clock.At);
            for (int frame = 0; frame < 120 && runtime.Projectiles.Contains(flight); frame++)
                Step();

            await DrainProjectileOutput(fixture.Session);
            Assert.InRange(player.PlayerLife, 1u, life - 1);
            Assert.DoesNotContain(flight, runtime.Projectiles);

            void Step()
            {
                clock.At += .033;
                fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            }
        }
        finally { Game.AreaUpdateContext.Value = saved; }
    }

    static async Task DrainProjectileOutput(Game.ProjectileSession session)
    {
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Enqueue(() => { drained.SetResult(); return Task.CompletedTask; });
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    sealed class ToruulClock : IPlayerUpdateSchedule
    {
        public double At;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) =>
            Task.Delay(Timeout.Infinite, stopping);
    }

    sealed class MortarContactWorld(bool dodge) : IProjectileWorld
    {
        public int Hits;
        public IReadOnlyList<ProjectileActor> Actors(long from, long until) =>
            [new(new(1), 1, t => new(20, dodge ? 40 * t / (double)ProjectileRuntime.QuantaPerSecond : 0), 0) { Size = 1 }];
        public TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to) => null;
        public ProjectileHitResult Hit(ProjectileDamage damage) { Hits++; return ProjectileHitResult.Hit; }
        public void Publish(ProjectileEvent value) { }
    }
}
