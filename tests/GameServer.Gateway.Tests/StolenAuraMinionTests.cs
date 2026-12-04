using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class StolenAuraMinionTests
{
    [Theory]
    [InlineData(110, 40)]
    [InlineData(200, 0)]
    public async Task A_stolen_speed_aura_reaches_nearby_minions(int guardianX, int expected)
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Animate Guardian of Smiting", 20));
        uint drop = f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!)));
        ushort ag = Game.GemSkillEffects(f.Player).Single(g => Program.Skills.EffectId(g.Effect) == "AnimateGuardianAltX").Id;
        uint id = await Game.SummonFighter(f.Player, ag, Game.SummonData.Find("AnimateGuardianAltX")!, (100, 100), drop);
        var guardian = f.Player.Summons.Fighters[id];
        guardian.Monster.Walk.Teleport(guardianX, 100, 0);
        f.Player.Walk.Teleport(100, 100, 0);
        // UniqueBelts shows a stolen of Haste as the player's aura-source Speed Aura buff (row 89).
        f.Player.Area.Buffs.Set(f.Player.Id, new(89, f.Player.Id, AuraSource: true));

        var stats = Game.MinionAuraStats(f.Player, guardian);

        Assert.Equal(expected, stats.GetValueOrDefault(Stat.AttackSpeedPlusPct));
    }
}
