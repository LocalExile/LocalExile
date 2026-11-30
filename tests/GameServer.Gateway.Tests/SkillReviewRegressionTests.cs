using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class SkillReviewRegressionTests
{
    [Fact]
    public void Trigger_ailments_apply_generic_CwC_damage_but_not_CoC_spell_damage()
    {
        var raw = DamagePacket.Of(DamageType.Fire, 100, 200)
            .Add(DamageType.Physical, new(100, 200)).Add(DamageType.Chaos, new(100, 200));
        var baseline = AilmentPanelStats.Compute(new("spell", true), raw, new(), _ => 0).ToDictionary(p => p.Stat, p => p.Value);
        foreach (var (stat, percent, multiplier) in new[] {
            ("support_cast_on_crit_spell_damage_+%_final", -19, 1d),
            ("support_cast_while_channelling_triggered_skill_damage_+%_final", -20, .8) })
        {
            var rows = AilmentPanelStats.Compute(new("spell", true), raw, new(), name => name == Stat.Of(stat) ? percent : 0);
            Assert.Contains(rows, p => p.Value > 0 && Program.Stats.Name(p.Stat).Contains("ignite"));
            Assert.Contains(rows, p => p.Value > 0 && Program.Stats.Name(p.Stat).Contains("poison"));
            foreach (var row in rows) Assert.Equal((int)Math.Round(baseline[row.Stat] * multiplier), row.Value);
        }
    }

    [Fact]
    public void Crab_totem_support_scales_the_same_fireball_hit_and_ignite_once()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var player = battle.Player;
        var items = Game.ItemsOf(player);
        var starter = Assert.Single(items.EquipmentSnapshot());
        items.Remove(PlayerInventories.Weapon1, starter.Item.Id);
        var staff = Game.UniquesFor(player).Create("The Crustacean's Call", new Random(289))! with
        { Sockets = starter.Item.Item.Sockets, Links = starter.Item.Item.Links };
        var crabMod = Program.Items.Mods.ById("SupportedByCrabTotemSupportUnique__1")!;
        Assert.Contains(staff.Mods, mod => mod.Hash == crabMod.Hash);

        ProjectileOffense Capture(Item host, bool crab)
        {
            var equipped = items.Add(PlayerInventories.Weapon1, 0, 0, host)!;
            var gem = Assert.Single(Game.GemSkillEffects(player));
            var supported = Game.SupportedSkill(player, gem.Id);
            Assert.Equal(crab ? -50 : 0, supported.Stats.GetValueOrDefault(Stat.SupportCrabTotemDamagePlusPctFinal));
            var totem = new TotemState.Totem(777, gem.Id, (100, 100), 100, 100, null)
            { Effect = gem.Effect, SourceGem = gem.Gem, SourceHost = supported.Host, SourceItem = supported.SourceGem };
            var use = Game.CaptureGemProjectile(player, battle.Session, gem.Id, gem, (120, 100), new(0), totem: totem);
            var shot = Assert.IsType<ProjectileOffense>(use.Payload);
            Assert.Equal(totem.Id, use.Emitter.Id);
            items.Remove(PlayerInventories.Weapon1, equipped.Id);
            return shot;
        }

        var ordinary = Capture(staff with { Mods = [.. staff.Mods.Where(mod => mod.Hash != crabMod.Hash)] }, false);
        var crab = Capture(staff, true);
        var ordinaryFire = ordinary.Hit[DamageType.Fire];
        var crabFire = crab.Hit[DamageType.Fire];
        Assert.True(ordinaryFire.Min > 0);
        Assert.Equal(ordinaryFire.Min / 2, crabFire.Min, 8);
        Assert.Equal(ordinaryFire.Max / 2, crabFire.Max, 8);
        Assert.True(ordinary.Ignite.Min > 0);
        Assert.InRange(crab.Ignite.Min, ordinary.Ignite.Min / 2 - 1d / 60, ordinary.Ignite.Min / 2 + 1d / 60);
        Assert.InRange(crab.Ignite.Max, ordinary.Ignite.Max / 2 - 1d / 60, ordinary.Ignite.Max / 2 + 1d / 60);
    }

    [Fact]
    public void Persistent_gem_edits_can_reuse_an_already_identified_item_record()
    {
        var original = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/SkillGemFireball")!);
        var changed = original with { GemExperience = 1 };
        object identity = PlayerInventories.GemIdentity(original);
        Assert.NotSame(identity, PlayerInventories.GemIdentity(changed));
        Assert.Same(changed, PlayerInventories.PreserveGemIdentity(original, changed));
        Assert.Same(identity, PlayerInventories.GemIdentity(changed));
        PlayerInventories.PreserveGemIdentity(original, changed);
        PlayerInventories.PreserveGemIdentity(changed, original);
        Assert.Same(identity, PlayerInventories.GemIdentity(original));
        Assert.Same(identity, PlayerInventories.GemIdentity(changed));
    }
}
