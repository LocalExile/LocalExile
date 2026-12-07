using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

public sealed class SummonAuditTests
{
    [Fact]
    public async Task Lockstep_animation_holds_the_selected_item_or_blade()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        ushort skill = Assert.Single(f.Equip(("Animate Weapon", 20)));
        player.Connection.LockstepClient = true;
        var firstItem = player.Instance.Ground.Add(new(101, 100, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!)));
        var nextItem = player.Instance.Ground.Add(new(103, 100, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!)));
        var bladeSource = new BladefallTrarthusState(0, 0, 0) { Ended = true };
        const uint blade = 0x800abcf;
        bladeSource.Blades.Add((blade, (105, 100), 0, 30));
        player.LingeringBladeSources.Add(bladeSource);

        void Press(uint target)
        {
            byte[] packet = new LoginWriter().U16(InstanceProtocol.LockstepUseOnObjectId)
                .U32(target).U16(skill).U16(0x0409).U8(0).ToArray();
            Game.OnLockstepRequest(player, InstanceProtocol.LockstepUseOnObjectId, packet);
            Assert.True(player.LockstepSkill.KeepObjectTarget);
            Assert.Equal(target, player.LockstepSkill.Target);
        }

        Press(firstItem);
        await Game.RetargetAction(player, nextItem, System.Diagnostics.Stopwatch.GetTimestamp());
        Assert.Equal(nextItem, player.LockstepSkill.Target);
        Press(blade);
        Assert.Equal((105, 100), player.LockstepSkill.Aim);
    }

    [Fact]
    public async Task Invalid_explicit_sources_do_not_consume_a_nearby_corpse_or_weapon()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        f.Equip(("Raise Zombie", 20), ("Animate Weapon", 20));
        ushort raise = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "RaiseZombie").Id;
        ushort animate = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "AnimateWeapon").Id;
        var invalid = AddCorpse(player, 0x800abcd, 100);
        invalid.CorpseConsumed = true;
        var valid = AddCorpse(player, 0x800abce, 103);
        var sword = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!);
        uint oldItem = player.Instance.Ground.Add(new(100, 100, sword));
        Assert.NotNull(player.Instance.Ground.Take(oldItem));
        uint replacement = player.Instance.Ground.Add(new(103, 100, sword));

        uint mana = player.PlayerMana;
        var clock = new CastClock { Time = Game.AreaTime(player) };
        var previous = Game.AreaUpdateContext.Value;
        try
        {
            Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
            Assert.False(await Game.CastGemSkill(player, raise, (100, 100), (100, 100), invalid.ObjectId));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
        Assert.Equal(mana, player.PlayerMana);
        Assert.False(valid.CorpseConsumed);
        Assert.Equal(0u, await f.Summon("AnimateWeapon", oldItem));
        Assert.NotNull(player.Instance.Ground.Get(replacement));

        uint bow = player.Instance.Ground.Add(new(100, 100, ItemCatalog.Create(Program.Items.Find("Crude Bow")!)));
        int actions = player.ActionCount;
        await Game.OnUseObject(player, new(bow, animate, 0x8001, 0x0409), Game.AreaTime(player));
        Assert.Equal(actions, player.ActionCount);
        Assert.NotNull(player.Instance.Ground.Get(bow));
        Assert.Empty(player.Summons.Fighters);

        Assert.NotEqual(0u, await f.Summon("AnimateWeapon", player.Id));
        Assert.Null(player.Instance.Ground.Get(replacement));

        f.Equip(("Animate Guardian", 20));
        player.Summons.GuardianEquipment[2] = sword;
        Assert.NotEqual(0u, await f.Summon("AnimateGuardian", player.Id));
    }

    sealed class CastClock : IPlayerUpdateSchedule
    {
        internal double Time;
        public double Now(Player player) => Time;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            Time += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    static SpawnedMonster AddCorpse(Player player, uint id, int x)
    {
        var corpse = new SpawnedMonster("corpse", new(x, 100, 0), 0, 0, 1000)
        {
            Dead = true, Life = 0, Hostile = true, Level = 70, ObjectId = id,
            Variety = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")!,
        };
        player.Area.Monsters[id] = corpse;
        return corpse;
    }
}
