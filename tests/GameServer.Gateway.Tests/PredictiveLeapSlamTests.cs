using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

public sealed class PredictiveLeapSlamTests
{
    [Fact]
    public void Only_the_predictive_owners_positive_sequence_leap_omits_the_corrective_start_echo()
    {
        var player = PlayerOf(new());
        foreach (bool lockstep in new[] { false, true })
        foreach (string? effect in new[] { "LeapSlam", "LeapSlamAltX", "ShieldCharge", "HeavyStrike", null })
        foreach (ushort sequence in new ushort[] { 0, 0x1038, 0x7fff, 0x8000, 0xfffe, 0xffff })
        {
            player.Connection.LockstepClient = lockstep;
            Assert.Equal(!lockstep && effect == "LeapSlam" && sequence < 0x8000,
                Game.PredictsLeapSlam(player, effect, sequence));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_attack_can_start_at_landing_for_ground_and_monster_leaps(bool targetMonster)
    {
        const double start = 1000;
        var clock = new AutomationTests.ManualClock(start);
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var (leap, slam, _, land) = EquipAttacks(fixture);
            player.Connection.LockstepClient = false;
            const uint target = 0x80000101;
            player.Area.Monsters[target] = new("leap target", new(105, 100, 0), 0, 0, 10000) { Hostile = true };
            if (targetMonster)
                await Game.OnUseObject(player, new(target, leap, 1, 1), start);
            else
                await AtGround(player, leap, 1);
            Assert.Equal(1, player.ActionCount);

            // Inside ordinary input jitter tolerance, but the leap is still airborne.
            clock.At = start + land - .020;
            await AtGround(player, slam, 2);
            Assert.Equal(1, player.ActionCount);
            clock.At = start + land + .001;
            await AtGround(player, slam, 3);
            Assert.Equal(2, player.ActionCount);
        }
        finally
        {
            player.Closed = true;
            clock.Release();
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_buffered_leap_tap_and_held_repeats_wait_for_each_full_swing_in_lockstep(bool tap)
    {
        const double start = 1000;
        var clock = new AutomationTests.ManualClock(start);
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var (leap, _, duration, land) = EquipAttacks(fixture);
            player.Connection.LockstepClient = true;
            using var started = new SemaphoreSlim(0);
            using var observe = GameEvents.SkillCastAt.Add("Game", (owner, effect, skill, aim, current) =>
            {
                if (owner == player && skill == leap) started.Release();
                return null;
            });
            async Task Frame(double at)
            {
                clock.At = at;
                player.Connection.LockstepFrame = (at, at + Program.FrameMs / 1000d);
                await Game.StartLockstepActions(player, at);
            }
            async Task StartAt(double at, int count)
            {
                await Frame(at);
                Assert.Equal(count, player.LockstepSequence);
                // The skill handler runs beside the frame. Observe admission before advancing its clock.
                Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.Equal(count, player.ActionCount);
            }

            player.LockstepSkill.Press((105, 100), null, leap, 1, repeats: true);
            await StartAt(start, 1);
            if (tap)
            {
                player.LockstepSkill.Press((105, 100), null, leap, 1, repeats: true);
                player.LockstepSkill.Release();
                await Frame(start + land + .040);
                Assert.True(player.LockstepSkill.Pending);
            }

            int expectedStarts = tap ? 2 : 4;
            for (int count = 2; count <= expectedStarts; count++)
            {
                double due = start + (count - 1) * duration;
                await Frame(due - duration * .15);
                Assert.Equal(count - 1, player.LockstepSequence);
                // The next swing falls inside this frame. Its start must retain the leftover frame time.
                await StartAt(due - .010, count);
                Assert.Equal(due, player.LockstepActionStartedAt, 5);
            }
        }
        finally
        {
            player.Closed = true;
            clock.Release();
            Game.AreaUpdateContext.Value = previous;
        }
    }

    static (ushort Leap, ushort Slam, double Duration, double Land) EquipAttacks(TriggeredSummonTests.Fixture fixture)
    {
        var player = fixture.Player;
        player.ProjectileRuntimeState = fixture.Session;
        var items = Game.ItemsOf(player);
        items.Change(PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1).Single().Id,
            _ => ItemCatalog.Create(Program.Items.Find("Driftwood Club")!));
        var ids = fixture.Equip(("Leap Slam", 1), ("Ground Slam", 1));
        double duration = Game.SupportedAttackSeconds(player, ids[0]);
        var gem = Game.GemSkillEffects(player).Single(g => g.Id == ids[0]);
        return (ids[0], ids[1], duration, Game.LeapSlamTiming(player, ids[0], gem.Effect, duration).Land);
    }

    static Task AtGround(Player player, ushort skill, ushort sequence)
    {
        var packet = new LoginWriter().U16(InstanceProtocol.UseSkillAtLocationId).U32(105).U32(100)
            .U16(skill).U16(sequence).U16(1).ToArray();
        return Game.OnClientMessages([(InstanceProtocol.UseSkillAtLocationId, packet)], [], player);
    }

    static Player PlayerOf(InstanceState instance) =>
        new(new(0, "Delve_Main", 2048, 2048, 1041, 651, null, []), 0, 1) { Connection = { LockstepClient = false }, Instance = instance, PlayerLife = 50 };
}
