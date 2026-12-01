using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Infused Channelling's less damage taken from hits and Focused Channelling's more cost, both while channelling.</summary>
public sealed class ChannellingSupportTests
{
    static void SetQuality(Player player, string gem, byte quality)
    {
        var items = Game.ItemsOf(player);
        var host = Assert.Single(items.Items(PlayerInventories.Weapon1));
        var support = Program.Items.FindGem(gem)!.Value;
        items.Change(PlayerInventories.Weapon1, host.Id, item => item with
        {
            Sockets = [.. item.Sockets.Select(s => s.Gem is { } g && g.TypeHash == support.Type.Hash
                ? s with { Gem = g with { Quality = quality } } : s)],
        });
    }

    [Fact]
    public void Infused_Channelling_lowers_hit_damage_only_while_its_supported_skill_is_channelled()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        f.Equip(("Blight", 20), ("Fireball", 20), ("Infused Channelling Support", 20));
        var blight = Game.GemSkillEffects(player).Single(g => g.Name == "Blight");
        var fireball = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball");
        const uint taken = Stat.SupportStormBarrierDamageTakenWhenHitPlusPctFinalWhileChannelling;

        // -12 at every level; quality's -0.1% per 1% folds into the same stat. Fireball is not a channelling skill.
        Assert.Equal(-12, Game.SupportedSkill(player, blight.Id).Stats.GetValueOrDefault(taken));
        SetQuality(player, "Infused Channelling Support", 20);
        Assert.Equal(-14, Game.SupportedSkill(player, blight.Id).Stats.GetValueOrDefault(taken));
        Assert.Equal(0, Game.SupportedSkill(player, fireball.Id).Stats.GetValueOrDefault(taken));

        var hitter = new SpawnedMonster("hitter", new(0, 0, 0), 0, 0, 1000) { Level = 1 };
        var spell = new MonsterAttack(0, 1, 50, DamagePacket.Of(DamageType.Fire, 1000, 1000)) { Spell = true };
        int Synthetic()
        {
            player.PlayerLife = player.PlayerMaxLife;
            Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Fire, 1000, block: false, spell: true, suppress: false,
                out var hit));
            return hit.Damage;
        }
        long Monster()
        {
            player.PlayerLife = player.PlayerMaxLife;
            var hit = Game.CommitMonsterHitLocked(player, 1, hitter, spell, Game.AreaTime(player), (0, 0), (0, 0), checkRange: false);
            Assert.NotNull(hit);
            return (long)player.PlayerMaxLife - hit!.Life;
        }

        long SelfHit()
        {
            player.PlayerLife = player.PlayerMaxLife;
            Game.ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Physical, 350, 350), Game.AreaTime(player));
            return (long)player.PlayerMaxLife - player.PlayerLife;
        }
        long Trap()
        {
            player.PlayerLife = player.PlayerMaxLife;
            return (long)player.PlayerMaxLife - QuestobjectsRules.TrapHitLocked(player, 350, Game.AreaTime(player))!.Value;
        }

        int synthetic = Synthetic();
        long selfHit = SelfHit(), trap = Trap();
        long monster = Monster();
        Assert.True(synthetic > 100 && monster > 100, $"synthetic {synthetic}, monster {monster}");

        int action = ++player.ActionCount;
        int generation = Game.BeginPaidChannel(player, blight.Id, blight.Effect, action, 1);
        Assert.InRange(Synthetic(), synthetic * 0.86 - 1, synthetic * 0.86 + 1);
        Assert.InRange(Monster(), monster * 0.86 - 1, monster * 0.86 + 1);
        Assert.InRange(SelfHit(), selfHit * 0.86 - 1, selfHit * 0.86 + 1);
        Assert.InRange(Trap(), trap * 0.86 - 1, trap * 0.86 + 1);
        SetQuality(player, "Infused Channelling Support", 0);
        Assert.InRange(SelfHit(), selfHit * 0.88 - 1, selfHit * 0.88 + 1);

        // The reduction ends with the channel.
        Game.AbortStartedChannel(player, generation);
        Assert.Equal(synthetic, Synthetic());
        Assert.Equal(monster, Monster());
        Assert.Equal(selfHit, SelfHit());
        Assert.Equal(trap, Trap());
    }

    [Fact]
    public async Task Focused_Channelling_restarts_cost_each_hold_and_Winter_Orb_retains_damage()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var clock = new Clock();
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        player.ProjectileRuntimeState = f.Session;
        try
        {
            f.Equip(("Blight", 20), ("Winter Orb", 20), ("Focused Channelling Support", 20));
            var blight = Game.GemSkillEffects(player).Single(g => g.Name == "Blight");
            var winterOrb = Game.GemSkillEffects(player).Single(g => g.Name == "Winter Orb");
            var orbStats = Game.SupportedSkill(player, winterOrb.Id).Stats;
            Assert.Equal(20, orbStats.GetValueOrDefault(Stat.SupportFocusChannelCostPlusPctFinalPerSecondChannellingUpTo100Pct));
            Assert.Equal(24, orbStats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));

            // One channel of a skill for a while; each tick's payment with the seconds since this channel began.
            async Task<List<(double Elapsed, uint Spent)>> Channel((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
                double seconds, bool releaseByInput = false)
            {
                player.PlayerMana = 500;
                int action = ++player.ActionCount;
                Game.BeginPaidChannel(player, gem.Id, gem.Effect, action, 1);
                player.NextChannelHitAt = clock.At;
                double started = clock.At, elapsed = 0;
                var ticks = new List<(double Elapsed, uint Spent)>();
                uint before = player.PlayerMana;
                // Each wait follows one tick's payment, so it closes that tick at the time it paid.
                clock.BeforeWait = () =>
                {
                    ticks.Add((elapsed, before - player.PlayerMana));
                    before = player.PlayerMana;
                    if (clock.At - started > seconds)
                    {
                        if (releaseByInput) Game.ChannelReleased(player, started + seconds);
                        else player.ChannelSkill = 0;
                    }
                };
                clock.AfterWait = () =>
                {
                    elapsed = clock.At - started;
                    player.LastChannelUpdateAt = clock.At;
                };
                await Game.RunChannel(player, gem.Id, gem, action, player.Walk.Position(clock.At));
                clock.BeforeWait = clock.AfterWait = null;
                Assert.True(ticks.Count > 1, $"{gem.Name}: {ticks.Count} ticks");
                return ticks;
            }
            static uint Paid(int cost, double seconds) => (uint)(cost * (100 + (int)Math.Min(100, Math.Floor(seconds) * 20)) / 100);

            // An ordinary channel: 20% more per whole second of this channel, up to double.
            int cost = Game.SupportedStats(player, blight.Id).GetValueOrDefault(Stat.ManaCost);
            Assert.True(cost > 0);
            var ticks = await Channel(blight, 7);
            Assert.True(ticks.Count > 10, $"{ticks.Count} ticks");
            foreach (var (at, spent) in ticks)
                Assert.True(spent == Paid(cost, at), $"at {at:0.000}s paid {spent}, expected {Paid(cost, at)}");
            Assert.Equal((uint)cost, ticks[0].Spent);
            Assert.Contains(ticks, t => t.Elapsed >= 5 && t.Spent == (uint)(cost * 2));
            // A second channel starts again at 100%.
            Assert.Equal((uint)cost, (await Channel(blight, 1))[0].Spent);

            // A ring's flat reduction to total channel cost applies after Focused's more multiplier.
            var items = Game.ItemsOf(player);
            var flat = Program.Items.Mods.ById("JunMaster2ReduceGlobalFlatManaCostChannelling3")!;
            var ring = items.Add(PlayerInventories.Ring1, 0, 0, ItemCatalog.Create(Program.Items.Find("Iron Ring")!) with
            { Mods = [new(ModSection.Explicit, flat.Hash, [-3])] })!;
            Assert.Equal(cost - 3, Game.SupportedStats(player, blight.Id).GetValueOrDefault(Stat.ManaCost));
            var reduced = await Channel(blight, 6);
            Assert.Contains(reduced, t => t.Elapsed >= 5 && t.Spent == (uint)(cost * 2 - 3));
            items.Remove(PlayerInventories.Ring1, ring.Id);

            // Winter Orb's damage count belongs to the orb. An existing orb is reused by the channel, so no firing
            // loop runs here; the volley's damage factor is read directly.
            int orbCost = Game.SupportedStats(player, winterOrb.Id).GetValueOrDefault(Stat.ManaCost);
            var orb = new Game.WinterOrbRuntime { ObjectId = player.TakeObjectId(), Generation = -1 };
            player.WinterOrbState = orb;
            Assert.Equal(1, Game.WinterOrbFocusedMore(orb, orbStats, clock.At));
            foreach (var (at, spent) in await Channel(winterOrb, 2.5))
                Assert.True(spent == Paid(orbCost, at), $"orb at {at:0.000}s paid {spent}");
            Assert.False(orb.Channelling);
            double held = Game.WinterOrbChannelledSeconds(orb, clock.At);
            Assert.InRange(held, 2.5, 3.5);
            Assert.Equal(1 + Math.Min(60, Math.Floor(held) * 24) / 100, Game.WinterOrbFocusedMore(orb, orbStats, clock.At), 9);

            // Released, the orb keeps firing with the count it holds; idle time adds nothing.
            clock.At += 3;
            Assert.Equal(held, Game.WinterOrbChannelledSeconds(orb, clock.At));
            Assert.Equal(1 + Math.Min(60, Math.Floor(held) * 24) / 100, Game.WinterOrbFocusedMore(orb, orbStats, clock.At), 9);

            // Resuming a living orb starts its cost ramp again and adds held time to its projectile damage.
            var again = await Channel(winterOrb, 6);
            foreach (var (at, spent) in again)
                Assert.True(spent == Paid(orbCost, at), $"re-channel at {at:0.000}s paid {spent}");
            Assert.Equal((uint)orbCost, again[0].Spent);
            Assert.Contains(again, t => t.Spent == (uint)(orbCost * 2));
            Assert.InRange(Game.WinterOrbChannelledSeconds(orb, clock.At) - held, 6, 7);
            Assert.Equal(1.6, Game.WinterOrbFocusedMore(orb, orbStats, clock.At), 9);

            // After a capped hold the opening cast can still be paid with exactly the fresh price.
            player.PlayerMana = (uint)orbCost - 1;
            Assert.False(Game.CanPaySkillCost(player, winterOrb.Id));
            Assert.False(await Game.CastGemSkill(player, winterOrb.Id, (100, 100), (100, 100)));
            Assert.Equal((uint)orbCost - 1, player.PlayerMana);
            Assert.False(orb.Channelling);
            player.PlayerMana = (uint)orbCost;
            Assert.True(Game.CanPaySkillCost(player, winterOrb.Id));
            Assert.True(Game.PayMana(player, winterOrb.Id, out uint opening, out _));
            Assert.Equal((uint)orbCost, opening);
            Assert.Equal(0u, player.PlayerMana);

            // When the orb ends, the next one starts from zero.
            Game.WinterOrbRetire(player);
            var fresh = new Game.WinterOrbRuntime { ObjectId = player.TakeObjectId(), Generation = -2 };
            player.WinterOrbState = fresh;
            Assert.Equal(0, Game.WinterOrbChannelledSeconds(fresh, clock.At));
            Assert.Equal((uint)orbCost, (await Channel(winterOrb, .99, releaseByInput: true))[0].Spent);
            double freshCount = Game.WinterOrbChannelledSeconds(fresh, clock.At);
            Assert.Equal(.99, freshCount, 9);
            Assert.Equal(1 + Math.Floor(freshCount) * 24 / 100, Game.WinterOrbFocusedMore(fresh, orbStats, clock.At), 9);

            // The server may receive a new cast on the expiry frame before the old firing loop wakes.
            clock.At = fresh.ExpiresAt;
            player.PlayerMana = (uint)orbCost;
            Assert.True(Game.CanPaySkillCost(player, winterOrb.Id));
            await Game.WinterOrbStart(player, winterOrb.Id, winterOrb, ++player.ActionCount);
            var resumed = Assert.IsType<Game.WinterOrbRuntime>(player.WinterOrbState);
            Assert.NotSame(fresh, resumed);
            Assert.Equal(0, Game.WinterOrbChannelledSeconds(resumed, clock.At));
            Game.WinterOrbRetire(player);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }
    }

    sealed class Clock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public Action? BeforeWait;
        public Action? AfterWait;
        public double Now(Player player) => At;
        public async Task Wait(int milliseconds, CancellationToken stopping)
        {
            await Task.Yield();
            stopping.ThrowIfCancellationRequested();
            BeforeWait?.Invoke();
            At += milliseconds / 1000d;
            AfterWait?.Invoke();
        }
    }
}
