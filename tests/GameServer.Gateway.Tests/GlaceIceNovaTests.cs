using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GlaceIceNovaTests
{
    [Theory]
    [InlineData(1000, false, 900, true)]
    [InlineData(1, false, 0, true)]
    [InlineData(1000, true, 900, false)]
    public async Task Successful_Glace_attacks_trigger_nova_even_on_a_lethal_hit(
        uint startingLife, bool spell, uint remainingLife, bool triggers)
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var player = fixture.Player;
        player.PlayerLife = startingLife;
        player.EvasionEntropy = 100;
        var variety = Game.Monsters.All.Single(row => row.Row == 2467);
        var nonCritical = MonsterModSet.None with { Effects = MonsterModEffects.None.Plus(Stat.GlobalCannotCrit, 1) };
        var id = await Game.SpawnMonster(player, variety, 73, GameServer.Core.Protocol.Instance.MonsterRarity.Unique,
            100, 100, log: false, extraMods: nonCritical);
        var glace = player.Area.Monsters[id];
        var attack = new MonsterAttack(0, 1, 10, DamagePacket.Of(DamageType.Physical, 100, 100)) { Spell = spell };

        var hit = Game.CommitMonsterHitLocked(player, id, glace, attack, Game.AreaTime(player),
            (100, 100), (100, 100), checkRange: false);

        Assert.NotNull(hit);
        Assert.False(hit.Blocked);
        Assert.Equal(remainingLife, hit.Life);
        Assert.Same(triggers ? glace : null, hit.GlaceNovaSource);
    }
}
