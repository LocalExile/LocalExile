using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class SkillExecutionRegressionTests
{
    [Fact]
    public async Task Focus_increases_maximum_fortification_while_active()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.ProjectileRuntime = fixture.Session;
        var mod = Program.Items.Mods.ById("JunMaster2FortifyEffectWhileFocused2")!;
        var helmet = ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = [new ItemMod(ModSection.Explicit, mod.Hash, mod.Stats.Select(s => s.Min).ToArray())],
        };
        Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, helmet);
        Game.RecomputePoolsAndSpeed(player);
        var skill = Game.GemSkillEffects(player).Single(g => g.Name == "Focus");
        double now = Game.AreaTime(player);
        var beforeStats = Game.CharacterPlayerStats(player);
        Game.FortificationOf(player).Observe(now, k => beforeStats.GetValueOrDefault(k));
        int before = Game.FortificationOf(player).AddedMaximum;
        await Game.UseInstantSkill(player, skill.Id, 0, (100, 100));
        player.Area.Step(1, now);
        Game.RecomputePoolsAndSpeed(player);
        var afterStats = Game.CharacterPlayerStats(player);
        Game.FortificationOf(player).Observe(now, k => afterStats.GetValueOrDefault(k));
        Assert.Equal(before + 6, Game.FortificationOf(player).AddedMaximum);
    }

    [Fact]
    public void Scorching_ray_totems_track_stages_independently()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var session = fixture.Session;
        player.ProjectileRuntime = session;
        ushort skillId = fixture.Equip(("Scorching Ray", 20), ("Spell Totem Support", 20)).First();
        var skill = Game.SupportedSkill(player, skillId);
        var gem = Game.GemSkillEffects(player).Single(g => g.Id == skillId);
        double now = Game.AreaTime(player);
        var origin = player.Walk.Position(now);
        var target = (X: origin.X + 12, origin.Y);
        const uint targetId = 9602;
        player.Area.Monsters[targetId] = new SpawnedMonster("ray-target", new(target.X, target.Y, 0), 0, 0, 50_000)
        {
            ObjectId = targetId, Hostile = true, Life = 50_000,
        };

        TotemState.Totem Place(uint id)
        {
            var totem = new TotemState.Totem(id, skillId, origin, 100, now + 100, null)
            {
                Effect = skill.Effect, SourceGem = gem.Gem, SourceHost = skill.Host, SourceItem = skill.SourceGem,
                NextCast = now,
            };
            player.Totems.Place(totem, 2, now);
            return totem;
        }
        var first = Place(8101);
        var second = Place(8102);
        Game.TickSpellTotemsLocked(player, []);
        Assert.True(first.NextCast > now && second.NextCast > now);
        session.AdvanceTo(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(Math.Max(first.NextCast, second.NextCast))) + 1);
        Assert.Equal((ushort)1, player.Area.Buffs.Get(targetId, 762, player.Id)?.Stacks);
    }
}
