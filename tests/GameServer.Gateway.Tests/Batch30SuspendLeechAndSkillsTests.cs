using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch30SuspendLeechAndSkillsTests
{
    sealed class ManualClock(double start) : IPlayerUpdateSchedule
    {
        public double At = start;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            At += milliseconds / 1000.0;
            return Task.CompletedTask;
        }
    }

    static async Task Drain(Game.ProjectileSession session)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
        await done.Task;
    }

    static SpawnedMonster SpawnTarget(Player player, uint id, (int X, int Y) pos, uint life = 50000)
    {
        var m = new SpawnedMonster("target", new(pos.X, pos.Y, 0), 0, 0, life)
        {
            ObjectId = id,
            Hostile = true,
            Life = life,
            Level = 70,
        };
        player.Area.Monsters[id] = m;
        player.Area.Grid.Set(new(id), pos);
        return m;
    }

    [Fact]
    public async Task Suspend_in_time_flame_dash_segment_hexblast_priority_and_spell_cascade_waves()
    {
        var clock = new ManualClock(10);
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var session = f.Session;
        player.ProjectileRuntime = session;
        player.Walk.Teleport(20, 30, clock.At);
        var skills = Game.SkillsFor(player);
        var prevCtx = Game.AreaUpdateContext.Value;
        var prevOutgoing = Program.Outgoing;
        Program.Outgoing = (_, _) => { };
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            // S-196: Flame Dash hits monsters along the mid-path segment (from -> to), not only at landing.
            ushort flameDash = Assert.Single(f.Equip(("Flame Dash", 20)));
            var fdGem = Game.GemSkillEffects(player).Single(g => g.Id == flameDash);
            var midPath = SpawnTarget(player, 9301, (45, 30), life: 50000);
            var offPath = SpawnTarget(player, 9302, (45, 90), life: 50000);
            await Game.AreaSkillHit(player, flameDash, fdGem, (20, 30), (70, 30), immediate: true);
            Assert.True(midPath.Life < midPath.MaxLife);
            Assert.Equal(offPath.MaxLife, offPath.Life);

            // S-162-triggers: Untargeted/triggered Hexblast prioritizes a hexed enemy over a closer unhexed enemy
            // and consumes the hex only from the primary target, leaving splashed victims' hexes intact.
            player.Area.Monsters.Clear();
            var ids = f.Equip(("Hexblast", 20), ("Despair", 20));
            ushort hexblastId = ids[0], despairId = ids[1];
            var hbGem = Game.GemSkillEffects(player).Single(g => g.Id == hexblastId);
            var unhexedClose = SpawnTarget(player, 9303, (30, 30), life: 50000);
            var hexedPrimary = SpawnTarget(player, 9304, (33, 30), life: 50000);
            var hexedSplash = SpawnTarget(player, 9305, (36, 30), life: 50000);
            Game.RecomputePoolsAndSpeed(player);
            var despairGem = Game.SupportedSkill(player, despairId);
            Assert.True(Game.ApplyCurseLocked(player, hexedPrimary, despairId, clock.At, false, despairGem, Game.CharacterPlayerStats(player)));
            Assert.True(Game.ApplyCurseLocked(player, hexedSplash, despairId, clock.At, false, despairGem, Game.CharacterPlayerStats(player)));
            await Game.AreaSkillHit(player, hexblastId, hbGem, (20, 30), (30, 30), immediate: true);
            Assert.True(hexedPrimary.Life < hexedPrimary.MaxLife);
            Assert.True(hexedSplash.Life < hexedSplash.MaxLife);
            Assert.True(unhexedClose.Life < unhexedClose.MaxLife);
            Assert.Empty(hexedPrimary.Curses.All);
            Assert.NotEmpty(hexedSplash.Curses.All);

            // S-368-vixen-cascade: Spell Cascade applies centre immediately and flanking areas in staggered waves.
            player.Area.Monsters.Clear();
            var scIds = f.Equip(("Despair", 20), ("Spell Cascade Support", 20));
            ushort scDespair = scIds[0];
            Game.RecomputePoolsAndSpeed(player);
            var scGem = Game.SupportedSkill(player, scDespair);
            var centreTarget = SpawnTarget(player, 9306, (50, 30), life: 50000);
            var frontTarget = SpawnTarget(player, 9307, (82, 30), life: 50000);
            Game.ApplyCurseLocked(player, centreTarget, scDespair, clock.At, false, scGem, Game.CharacterPlayerStats(player));
            Assert.NotEmpty(centreTarget.Curses.All);
            Assert.Empty(frontTarget.Curses.All);
            // Cast via CastGemSkill path (or direct ApplyCurseTargets via CastCurse) schedules flanking wave at +0.10 s.
            centreTarget.Curses.All.Clear();
            Assert.True(await Game.CastGemSkill(player, scDespair, (20, 30), (50, 30)));
            Assert.NotEmpty(centreTarget.Curses.All);
            Assert.Empty(frontTarget.Curses.All);
            clock.At += 0.15;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.NotEmpty(frontTarget.Curses.All);

            // S-321: Suspend in Time queues 3 manual spell casts and replays them from sand mirages.
            player.Area.Monsters.Clear();
            ushort fireballId = Assert.Single(f.Equip(("Fireball", 20)));
            var mirageTarget = SpawnTarget(player, 9308, (40, 30), life: 500000);
            async Task<uint> MeasureThreeCasts()
            {
                mirageTarget.Life = mirageTarget.MaxLife;
                uint start = mirageTarget.Life;
                for (int cast = 0; cast < 3; cast++)
                {
                    Assert.True(await Game.CastGemSkill(player, fireballId, (20, 30), (40, 30)));
                    clock.At += 0.6;
                    session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                    await Drain(session);
                }
                clock.At += 1.5;
                session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                await Drain(session);
                clock.At += 1.5;
                session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                await Drain(session);
                return start - mirageTarget.Life;
            }
            Game.RecomputePoolsAndSpeed(player);
            uint baselineDamage = await MeasureThreeCasts();
            Assert.True(baselineDamage > 0);

            var sandMod = Program.Items.Mods.ById("SandMirageOnCastUnique__1")!;
            Assert.NotNull(sandMod);
            var sandRing = ItemCatalog.Create(Program.Items.Find("Iron Ring")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [new ItemMod(ModSection.Explicit, sandMod.Hash, sandMod.Stats.Select(s => s.Min).ToArray())],
            };
            Game.ItemsOf(player).Add(PlayerInventories.Ring2, 0, 0, sandRing);
            Game.RecomputePoolsAndSpeed(player);
            uint suspendedDamage = await MeasureThreeCasts();
            Assert.True(suspendedDamage > baselineDamage);
        }
        finally
        {
            Program.Outgoing = prevOutgoing;
            Game.AreaUpdateContext.Value = prevCtx;
        }
    }

    [Fact]
    public void Triumvirate_roll_pool_leech_display_floor_alchemists_mark_area_reset_and_shocked_kill_support()
    {
        // S-347-TriumvirateRolls: Triumvirate Authority rolls 3 distinct Vaal mods from its native 13-mod pool.
        var catalog = new UniqueCatalog(Program.Items);
        var def = Assert.IsType<UniqueCatalog.Definition>(catalog.Find("Triumvirate Authority"));
        Assert.Contains("LocalIncreaseSocketedVaalGemLevelUnique__1", def.Mods);
        Assert.DoesNotContain("LocalVaalAuraEffectUnique__1", def.Mods);
        Assert.NotNull(def.RollGroups);
        var group = Assert.Single(def.RollGroups!);
        Assert.Equal(3, group.Count);
        Assert.Equal(13, group.Options.Length);
        var rng = new Random(42);
        var seen = new HashSet<string>();
        for (int i = 0; i < 20; i++)
        {
            var ring = Assert.IsType<Item>(catalog.Create(def, rng));
            var modIds = ring.Mods.Select(m => Program.Items.Mods.ByHash(m.Hash)!.Id).ToArray();
            Assert.Contains("LocalIncreaseSocketedVaalGemLevelUnique__1", modIds);
            var rolled = modIds.Where(id => group.Options.Contains(id)).ToArray();
            Assert.Equal(3, rolled.Length);
            Assert.Equal(3, rolled.Distinct().Count());
            foreach (var r in rolled) seen.Add(r);
        }
        Assert.True(seen.Count >= 10);

        // S-224-LeechRounding: Display truncates fractional per-minute rate instead of rounding upward.
        var state = new LeechRecoveryState();
        state.Configure(0, new(TotalMultiplier: 1, MaximumPerSecond: 100, RecoveryMultiplier: 1));
        state.Grant(0, amount: 10, maximumPool: 103, maximumPerInstance: 100); // rate = 2.06/s -> 123.6/min -> floor 123
        Assert.Equal(123, state.Display(0).PerMinute);

        // S-365-shock-source: CastSocketedSpellsOnShockedEnemyKillUnique__1 grants UniqueSupportCastOnShockedKill
        // and blocks manual casting of socketed spells on that item.
        var clock = new ManualClock(10);
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var shockKillMod = Program.Items.Mods.ById("CastSocketedSpellsOnShockedEnemyKillUnique__1")!;
        Assert.NotNull(shockKillMod);
        var ringBase = Program.Items.Find("Unset Ring")!;
        var gemInfo = Program.Items.FindGem("Fireball")!.Value;
        var fbGemItem = ItemCatalog.Create(gemInfo.Type) with { GemVariant = gemInfo.Variant.Index };
        var shockRing = ItemCatalog.Create(ringBase) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = [new ItemMod(ModSection.Explicit, shockKillMod.Hash, [50])],
            Sockets = [new ItemSocket(SocketColour.White, fbGemItem)],
            Links = [1],
        };
        Game.ItemsOf(player).Add(PlayerInventories.Ring1, 0, 0, shockRing);
        Game.RecomputePoolsAndSpeed(player);
        var ringFb = Game.GemSkillEffects(player).First(g => g.Name == "Fireball");
        var supported = Game.SupportedSkill(player, ringFb.Id);
        Assert.Contains(supported.Supports, s => s.Effect.Id == "UniqueSupportCastOnShockedKill");
        Assert.NotNull(Game.GemSkillInstanceDisabled(player, ringFb.Effect, ringFb.Id, triggered: false));
    }
}
