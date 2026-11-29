using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class SplittingSteelCatalogTests
{
    sealed class SplittingWorld : IProjectileWorld
    {
        public List<ProjectileActor> LiveActors { get; } = [];
        public List<(long Id, string Stage, uint Target)> Hits { get; } = [];
        public List<ProjectileEvent> Events { get; } = [];

        public IReadOnlyList<ProjectileActor> Actors(long from, long until) => LiveActors;
        public TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to) => null;
        public ProjectileHitResult Hit(ProjectileDamage damage)
        {
            Hits.Add((damage.Projectile.Id, damage.Stage, damage.Target.Id));
            return ProjectileHitResult.Hit;
        }
        public void Publish(ProjectileEvent value) => Events.Add(value);
    }

    // 3.29 Projectiles.dat has no Metadata/Projectiles/SplittingSteel row; the skill's only steel-family row is
    // ImpactingSteelProjectile (the name its art still carries: ImpactingSteelSkill.dds / ImpactingSteelGem.dds).
    [Fact]
    public async Task SplittingSteelResolvesItsProjectileDefinition()
    {
        var skills = new SkillCatalog();
        int splittingSteel = skills.EffectRow("SplittingSteel");
        Assert.True(splittingSteel >= 0);
        var projectile = skills.ProjectileFor(splittingSteel);
        Assert.NotNull(projectile);
        Assert.Equal("Metadata/Projectiles/ImpactingSteelProjectile", projectile!.Value.Id);
        Assert.Equal(5000, projectile.Value.Speed);

        // Self-cast suppresses duplicate primary bolt and split shard server visuals while proxy casts keep them.
        var clock = new TestClock();
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        player.Use(new(1, "splitting-test", 400, 400, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Connection.PlayerSent = player.Connection.PlayerObjectCreated = true;
        player.ProjectileRuntimeState = f.Session;
        f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        var sword = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!) with
        {
            Sockets =
            [
                new(SocketColour.Green, ItemCatalog.Create(Program.Items.Find("Splitting Steel")!)),
                new(SocketColour.Green, ItemCatalog.Create(Program.Items.Find("Greater Multiple Projectiles Support")!)),
                new(SocketColour.Red, ItemCatalog.Create(Program.Items.Find("Molten Strike")!)),
            ],
            Links = [2, 1],
        };
        uint hostId = Game.ItemsOf(player).Items(PlayerInventories.Weapon1).Single().Id;
        Game.ItemsOf(player).Change(PlayerInventories.Weapon1, hostId, _ => sword);
        using var alwaysHit = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, player)) values[Stat.GlobalAlwaysHit] = 1;
            return values;
        });
        using var waive = TestRequirements.Waive(player);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            player.Walk.Teleport(100, 100, clock.At);
            var gems = Game.GemSkillEffects(player).ToArray();
            var splitting = gems.Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "SplittingSteel");
            var molten = gems.Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "MoltenStrike");

            var handUse = Game.CaptureGemProjectile(player, f.Session, splitting.Id, splitting, (130, 100), new(0));
            Assert.True(Assert.IsType<ProjectileOffense>(handUse.Payload).ClientPredicted);
            Assert.NotNull(handUse.Profile.SplitForm);
            Assert.True(handUse.Profile.SplitForm!.HidePredictedVisual);

            var proxyUse = Game.CaptureGemProjectile(player, f.Session, splitting.Id, splitting, (130, 100), new(0), from: (100, 100));
            Assert.False(Assert.IsType<ProjectileOffense>(proxyUse.Payload).ClientPredicted);
            Assert.False(proxyUse.Profile.HidePredictedVisual);
            Assert.NotNull(proxyUse.Profile.SplitForm);
            Assert.True(proxyUse.Profile.SplitForm!.HidePredictedVisual);

            var world = new SplittingWorld();
            var runtime = new ProjectileRuntime(world);
            world.LiveActors.Add(new(new(200), 2, _ => new(130, 100), 1));
            runtime.Release(handUse with { Emitter = new(1), Owner = new(1) });
            runtime.AdvanceTo(ProjectileRuntime.Time(1.0));
            var shardSpawns = world.Events.Where(e => e.Kind == ProjectileEventKind.Spawn && e.Projectile.ParentId != 0).ToArray();
            Assert.True(shardSpawns.Length >= 5);
            Assert.All(shardSpawns, e =>
            {
                Assert.Equal("Metadata/Projectiles/ImpactingSteelProjectileSecondary", e.Projectile.Profile.Id);
                Assert.True(e.Projectile.Profile.HidePredictedVisual);
            });
            Assert.Contains(world.Hits, h => h.Stage == "splitting-steel-split");

            // LockstepGroundAttack determines whether the client approach range check runs (flags=0 runs, flags=1 attacks in place).
            Assert.True(Game.LockstepGroundAttack(player, splitting.Id, flags: 0));
            Assert.False(Game.LockstepGroundAttack(player, splitting.Id, flags: 1));
            Assert.True(Game.LockstepGroundAttack(player, molten.Id, flags: 0));

            // Attack in Place off: Splitting Steel fires without moving from 40 cells and approaches from 90 cells (Predictive & Lockstep).
            foreach (bool lockstep in new[] { false, true })
            {
                clock.At += 2.0;
                player.LockstepAttack?.Fails();
                player.Connection.LockstepClient = lockstep;
                player.Connection.LockstepFrame = lockstep ? (clock.At, clock.At + .033) : null;
                player.Walk.Teleport(100, 100, clock.At);

                var nearMonster = new SpawnedMonster("near", new(140, 100, 0), 0, 0, 100000) { Hostile = true, ObjectId = 900, Life = 100000 };
                player.Area.Monsters[900] = nearMonster;
                player.Area.Grid.Set(new(900), (140, 100));
                await Game.OnUseObject(player, new(900, splitting.Id, 1, Flags: 0), clock.At);
                Assert.Equal((100, 100), player.Walk.Destination);
                for (int step = 0; step < 30 && nearMonster.Life == 100000; step++)
                {
                    if (step > 0) await Task.Yield();
                    clock.At += 0.1;
                    f.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                    var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    f.Session.Enqueue(() => { drained.TrySetResult(); return Task.CompletedTask; });
                    await drained.Task;
                }
                Assert.True(nearMonster.Life < 100000);

                clock.At += 2.0;
                player.Connection.LockstepFrame = lockstep ? (clock.At, clock.At + .033) : null;
                player.Walk.Teleport(100, 100, clock.At);
                Task use90;
                if (lockstep)
                    use90 = Game.StartLockstepGroundAttack(player, (190, 100), splitting.Id, 2, flags: 0);
                else
                {
                    var packet = new GameServer.Core.Protocol.Login.LoginWriter()
                        .U16(InstanceProtocol.UseSkillAtLocationId).U32(190).U32(100).U16(splitting.Id).U16(2).U16(0).ToArray();
                    use90 = Game.OnClientMessages([(InstanceProtocol.UseSkillAtLocationId, packet)], [], player);
                }
                if (lockstep)
                {
                    for (int frame = 1; frame <= 150 && player.LockstepAttack is null; frame++)
                        await Task.Yield();
                    var approach = Assert.IsType<LockstepAttack>(player.LockstepAttack);
                    Assert.True(approach.Open);
                    for (int frame = 1; frame <= 120 && approach.Open; frame++)
                    {
                        double at = clock.At + frame * .033;
                        player.Connection.LockstepFrame = (at, at + .033);
                        Game.StepWalkers(player, at);
                    }
                    Assert.False(approach.Open);
                }
                await use90.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.InRange(player.Walk.Destination.X, 145, 148);
            }
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public async Task Wait(int milliseconds, CancellationToken stopping)
        {
            await Task.Yield();
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
        }
    }

    // Its two transfigured versions grant their own effects; each has its own entry in the fallback table, so neither
    // depends on the base effect's row being reached first.
    [Theory]
    [InlineData("SplittingSteelAltX")]
    [InlineData("SplittingSteelAltY")]
    public void SplittingSteelTransfiguredResolvesItsProjectileDefinition(string effect)
    {
        var skills = new SkillCatalog();
        int row = skills.EffectRow(effect);
        Assert.True(row >= 0);
        var projectile = skills.ProjectileFor(row);
        Assert.NotNull(projectile);
        Assert.Equal("Metadata/Projectiles/ImpactingSteelProjectile", projectile!.Value.Id);
    }
}
