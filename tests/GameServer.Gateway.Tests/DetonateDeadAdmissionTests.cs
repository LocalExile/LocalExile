using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

public sealed class DetonateDeadAdmissionTests
{
    static SpawnedMonster Corpse(uint id, (int X, int Y) at, bool createdAsCorpse = false) =>
        new("corpse", new(at.X, at.Y, 0), 0, 0, 1000)
        {
            Dead = true,
            Life = 0,
            Hostile = true,
            CreatedAsCorpse = createdAsCorpse,
            Variety = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")!,
            Level = 70,
            ObjectId = id,
        };

    static ushort EquipLinked(MinionUtilityTests.Fixture f, params (string Name, int Level)[] gems)
    {
        var ids = f.Equip(gems);
        if (gems.Length > 1)
        {
            uint id = Game.ItemsOf(f.Player).Items(PlayerInventories.Weapon1).Single().Id;
            Game.ItemsOf(f.Player).Change(PlayerInventories.Weapon1, id, item => item with { Links = [(byte)gems.Length] });
            ids = Game.GemSkillEffects(f.Player).Select(g => g.Id).ToArray();
        }
        return Assert.Single(ids);
    }

    static byte[] UseAtLocation(int x, int y, ushort skill, ushort slot = 1, ushort flags = 0x400) =>
        new LoginWriter().U16(InstanceProtocol.UseSkillAtLocationId).U32((uint)x).U32((uint)y)
            .U16(skill).U16(slot).U16(flags).ToArray();

    [Fact]
    public async Task Detonate_dead_refuses_without_usable_corpse_and_honors_scavenging_cascade_and_trap()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        var dd = Assert.Single(f.Equip(("Detonate Dead", 20)));
        uint mana = player.PlayerMana;

        // No corpse: refused before payment and without starting a ProjectileSession.
        Assert.False(await Game.CastGemSkill(player, dd, (100, 100), (100, 100)));
        Assert.Equal(mana, player.PlayerMana);
        Assert.Null(player.ProjectileRuntime);

        // Shattered corpse: refused unpaid.
        const uint shatteredId = 0x800a001;
        var shattered = Corpse(shatteredId, (100, 100));
        shattered.Ailments.Shatter();
        player.Area.Monsters[shatteredId] = shattered;
        Assert.False(await Game.CastGemSkill(player, dd, (100, 100), (100, 100)));
        Assert.Equal(mana, player.PlayerMana);
        player.Area.Monsters.Remove(shatteredId);

        // CreatedAsCorpse (Desecrate/Unearth): admitted for regular Detonate Dead, refused for Detonate Dead of Scavenging.
        const uint createdId = 0x800a002;
        var created = Corpse(createdId, (100, 100), createdAsCorpse: true);
        player.Area.Monsters[createdId] = created;
        Assert.True(await Game.CastGemSkill(player, dd, (100, 100), (100, 100)));
        Assert.True(player.PlayerMana < mana);

        var scavenging = Assert.Single(f.Equip(("Detonate Dead of Scavenging", 20)));
        mana = player.PlayerMana;
        Assert.False(await Game.CastGemSkill(player, scavenging, (100, 100), (100, 100)));
        Assert.Equal(mana, player.PlayerMana);
        player.Area.Monsters.Remove(createdId);

        // Spell Cascade: corpse out of primary aim reach (> 60 cells) but within a cascade area's reach is admitted.
        const uint farCorpseId = 0x800a003;
        player.Area.Monsters[farCorpseId] = Corpse(farCorpseId, (175, 100));
        dd = Assert.Single(f.Equip(("Detonate Dead", 20)));
        mana = player.PlayerMana;
        Assert.False(await Game.CastGemSkill(player, dd, (100, 100), (110, 100)));
        Assert.Equal(mana, player.PlayerMana);
        var cascadeDd = EquipLinked(f, ("Detonate Dead", 20), ("Spell Cascade Support", 20));
        Assert.True(await Game.CastGemSkill(player, cascadeDd, (100, 100), (110, 100)));
        Assert.True(player.PlayerMana < mana);
        player.Area.Monsters.Remove(farCorpseId);

        // Trap-supported Detonate Dead: throw is admitted with no corpse present.
        var trapDd = EquipLinked(f, ("Detonate Dead", 20), ("Trap Support", 20));
        mana = player.PlayerMana;
        Assert.True(await Game.CastGemSkill(player, trapDd, (100, 100), (100, 100)));
        Assert.True(player.PlayerMana < mana);
    }

    [Fact]
    public async Task Vaal_detonate_dead_refuses_before_spending_souls_and_casts_when_a_corpse_is_in_reach()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        player.God = true;
        f.Equip(("Vaal Detonate Dead", 20));
        var vaal = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "VaalDetonateDead");

        Game.RefreshVaalSouls(player);
        for (int i = 0; i < 60; i++) player.VaalSouls.Gain();
        uint soulsBefore = Assert.Single(player.VaalSouls.Read()).Current;
        Assert.True(soulsBefore > 0);
        int actionsBefore = player.ActionCount;

        // No corpse: refused before CommitVaalUse, action start, or soul gain prevention.
        await Game.OnClientMessages([(InstanceProtocol.UseSkillAtLocationId, UseAtLocation(100, 100, vaal.Id))], [], player);
        Assert.Equal(soulsBefore, Assert.Single(player.VaalSouls.Read()).Current);
        Assert.Equal(0, player.VaalPreventionUntil);
        Assert.Null(player.VaalUse);
        Assert.Equal(actionsBefore, player.ActionCount);

        // Corpse in reach: Vaal admission commits, pays souls, and executes without stranding player.VaalUse.
        const uint corpseId = 0x800a010;
        player.Area.Monsters[corpseId] = Corpse(corpseId, (100, 100));
        await Game.OnClientMessages([(InstanceProtocol.UseSkillAtLocationId, UseAtLocation(100, 100, vaal.Id))], [], player);
        Assert.True(Assert.Single(player.VaalSouls.Read()).Current < soulsBefore);
        Assert.True(player.VaalPreventionUntil > 0);
        Assert.NotNull(player.VaalUse);
        Assert.True(player.VaalUse!.Executed);
        Assert.Equal(actionsBefore + 1, player.ActionCount);
    }
}
