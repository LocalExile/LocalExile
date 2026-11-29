using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Infused Channelling's less damage taken from hits while channelling.</summary>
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
}
