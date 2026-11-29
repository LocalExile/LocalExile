using GameServer.Core;
using GameServer.Core.Projectiles;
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

        int synthetic = Synthetic();
        long monster = Monster();
        Assert.True(synthetic > 100 && monster > 100, $"synthetic {synthetic}, monster {monster}");

        int action = ++player.ActionCount;
        int generation = Game.BeginPaidChannel(player, blight.Id, blight.Effect, action, 1);
        Assert.InRange(Synthetic(), synthetic * 0.86 - 1, synthetic * 0.86 + 1);
        Assert.InRange(Monster(), monster * 0.86 - 1, monster * 0.86 + 1);

        // The reduction ends with the channel.
        Game.AbortStartedChannel(player, generation);
        Assert.Equal(synthetic, Synthetic());
        Assert.Equal(monster, Monster());
    }

    [Fact]
    public async Task Focused_Channelling_adds_20_percent_more_cost_per_whole_second_up_to_double()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        var clock = new Clock();
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        player.ProjectileRuntimeState = f.Session;
        try
        {
            f.Equip(("Blight", 20), ("Focused Channelling Support", 20));
            var blight = Game.GemSkillEffects(player).Single(g => g.Name == "Blight");
            Assert.Equal(20, Game.SupportedSkill(player, blight.Id).Stats
                .GetValueOrDefault(Stat.SupportFocusChannelCostPlusPctFinalPerSecondChannellingUpTo100Pct));
            int cost = Game.SupportedStats(player, blight.Id).GetValueOrDefault(Stat.ManaCost);
            Assert.True(cost > 0);

            player.PlayerMana = 10000;
            int action = ++player.ActionCount;
            Game.BeginPaidChannel(player, blight.Id, blight.Effect, action, 1);
            player.NextChannelHitAt = clock.At;
            double started = clock.At;
            var ticks = new List<(double Elapsed, uint Spent)>();
            uint before = player.PlayerMana;
            double elapsed = 0;
            void Close()
            {
                ticks.Add((elapsed, before - player.PlayerMana));
                before = player.PlayerMana;
            }
            // Each wait follows one tick's payment, so it closes that tick at the time it paid.
            clock.BeforeWait = () =>
            {
                Close();
                if (clock.At - started > 7) player.ChannelSkill = 0;
            };
            clock.AfterWait = () =>
            {
                elapsed = clock.At - started;
                player.LastChannelUpdateAt = clock.At;
            };
            await Game.RunChannel(player, blight.Id, blight, action, player.Walk.Position(clock.At));

            Assert.True(ticks.Count > 10, $"{ticks.Count} ticks");
            foreach (var (at, spent) in ticks)
            {
                int percent = 100 + (int)Math.Min(100, Math.Floor(at) * 20);
                Assert.True(spent == (uint)(cost * percent / 100), $"at {at:0.000}s paid {spent}, expected {cost} x {percent}%");
            }
            Assert.Equal((uint)cost, ticks[0].Spent);
            Assert.Contains(ticks, t => t.Elapsed >= 5 && t.Spent == (uint)(cost * 2));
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
