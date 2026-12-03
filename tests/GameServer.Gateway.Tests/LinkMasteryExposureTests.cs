using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class LinkMasteryExposureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enemies_near_a_linked_minion_have_exposure_only_with_the_mastery(bool mastery)
    {
        using var f = new MinionUtilityTests.Fixture();
        using var grant = GameEvents.PlayerStatSources.Add("Game", (_, s) =>
        {
            s[Stat.LinkSkillsCanTargetMinions] = 1;
            if (mastery) s[Stat.EnemiesNearLinkSkillTargetHaveExposure] = 1;
            return s;
        });
        f.Equip(("Animate Guardian of Smiting", 20), ("Flame Link", 20));
        uint drop = f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!)));
        ushort ag = Game.GemSkillEffects(f.Player).Single(g => Program.Skills.EffectId(g.Effect) == "AnimateGuardianAltX").Id;
        ushort fl = Game.GemSkillEffects(f.Player).Single(g => Program.Skills.EffectId(g.Effect) == "FlameLink").Id;
        uint guardian = await Game.SummonFighter(f.Player, ag, Game.SummonData.Find("AnimateGuardianAltX")!, (160, 100), drop);
        f.Player.Summons.Fighters[guardian].Monster.Walk.Teleport(160, 100, 0);
        f.Player.Walk.Teleport(100, 100, 0);
        Assert.True(await Game.StartLink(f.Player, fl, guardian));
        // Beyond the player's own nearby radius (30), within the linked guardian's.
        var enemy = new SpawnedMonster("target", new(165, 100, 0), 100, 3, 100000) { Hostile = true, Level = 70 };
        f.Player.Area.Monsters[900] = enemy;

        // Zones read the area grid's positions, refreshed between ticks.
        f.Player.Area.Grid.Set(new(f.Player.Id), (100, 100));
        f.Player.Area.Grid.Set(new(guardian), (160, 100));
        f.Player.Area.Grid.Set(new(900), (165, 100));
        double now = Game.AreaTime(f.Player);
        await Game.EnemyDebuffsTick(f.Player, now);
        f.Player.Area.Zones.Update(moved: true);
        await Game.EnemyDebuffsTick(f.Player, now);

        int exposure = Game.MonsterExposure(enemy, DamageType.Fire, now);
        if (mastery) Assert.True(exposure < 0, $"fire exposure {exposure}");
        else Assert.Equal(0, exposure);
    }
}
