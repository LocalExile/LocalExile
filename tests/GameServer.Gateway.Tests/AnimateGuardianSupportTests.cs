using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

// Supports linked to Animate Guardian of Smiting reach the guardian's Smite.
public sealed class AnimateGuardianSupportTests
{
    static async Task<(MinionUtilityTests.Fixture F, GolemState.Golem G)> Guardian(string? support)
    {
        var f = new MinionUtilityTests.Fixture();
        f.Equip(support is null ? [("Animate Guardian of Smiting", 20)] : [("Animate Guardian of Smiting", 20), (support, 20)]);
        if (support is not null)
        {
            uint host = Game.ItemsOf(f.Player).Items(PlayerInventories.Weapon1).Single().Id;
            Game.ItemsOf(f.Player).Change(PlayerInventories.Weapon1, host, item => item with { Links = [2] });
        }
        uint drop = f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!)));
        ushort ag = Game.GemSkillEffects(f.Player).Single(g => Program.Skills.EffectId(g.Effect) == "AnimateGuardianAltX").Id;
        uint id = await Game.SummonFighter(f.Player, ag, Game.SummonData.Find("AnimateGuardianAltX")!, (100, 100), drop);
        var guardian = f.Player.Summons.Fighters[id];
        f.Player.Walk.Teleport(100, 100, 0);
        guardian.Monster.Walk.Teleport(100, 100, 0);
        guardian.InputHash = 0;
        Game.GolemStepLocked(f.Player, guardian, 1);
        return (f, guardian);
    }

    static GolemState.Ability Smite(GolemState.Golem g) => g.Abilities.Single(a => a.Effect == 9638);

    [Fact]
    public async Task Concentrated_effect_shrinks_the_smite_area()
    {
        var (plain, g0) = await Guardian(null);
        using var _ = plain;
        var (concentrated, g1) = await Guardian("Concentrated Effect Support");
        using var __ = concentrated;
        Assert.True(Smite(g1).Radius < Smite(g0).Radius, $"{Smite(g1).Radius} vs {Smite(g0).Radius}");
    }

    [Fact]
    public async Task Melee_splash_spreads_the_smite_strike()
    {
        long Lost(MinionUtilityTests.Fixture f, GolemState.Golem g)
        {
            var target = new SpawnedMonster("target", new(105, 100, 0), 100, 3, 1_000_000) { Hostile = true, Level = 70 };
            var beside = new SpawnedMonster("beside", new(109, 100, 0), 100, 3, 1_000_000) { Hostile = true, Level = 70 };
            f.Player.Area.Monsters[900] = target;
            f.Player.Area.Monsters[901] = beside;
            for (int i = 0; i < 10; i++)
                Game.GolemAbilityContactLocked(f.Player, g, new(Smite(g), 900, target, (105, 100), 1, g.Monster.ActionGeneration), 1 + i);
            return 1_000_000 - beside.Life;
        }
        var (plain, g0) = await Guardian(null);
        using var _ = plain;
        var (splashed, g1) = await Guardian("Melee Splash Support");
        using var __ = splashed;
        Assert.True(Lost(splashed, g1) > Lost(plain, g0));
    }

    [Fact]
    public async Task Knockback_pushes_the_guardians_targets()
    {
        var (f, g) = await Guardian("Knockback Support");
        using var _ = f;
        var target = new SpawnedMonster("target", new(105, 100, 0), 100, 3, 10_000_000) { Hostile = true, Level = 70 };
        f.Player.Area.Monsters[900] = target;
        for (int i = 0; i < 30 && target.KnockbackPending is null && target.NativeKnockbackPending is null; i++)
            Game.GolemAbilityContactLocked(f.Player, g, new(Smite(g), 900, target, (105, 100), 1, g.Monster.ActionGeneration), 1 + i);
        Assert.True(target.KnockbackPending is not null || target.NativeKnockbackPending is not null);
    }
}
