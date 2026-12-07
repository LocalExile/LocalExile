using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Runtime selector behavior: the production planner consumes the utility selector, and the selector stays
/// allocation-free per tick. The copied legacy-oracle comparisons live in the parity test file.</summary>
[Trait("contract", "runtime")]
public sealed class MonsterAbilitySelectorRuntimeTests
{
    static MonsterAttack Melee(ushort id, double range = 8) =>
        new(id, 1.5, range, DamagePacket.Empty);

    static MonsterAttack Ranged(ushort id, double range = 45) =>
        new(id, 1.5, range, DamagePacket.Empty) { Ranged = true, Spell = true };

    static SpawnedMonster Monster(MonsterKitSkill[] kit)
    {
        var monster = new SpawnedMonster("ability", new PlayerWalk(0, 0, 8), 60, 2, 100)
        {
            Kit = kit,
            Attack = kit[0].Attack,
        };
        return monster;
    }

    [Fact]
    public void The_planner_uses_the_selector_seam_behind_the_flag()
    {
        using var harness = new MonsterAiHarness();
        var melee = Melee(0x4000, 8);
        var special = Ranged(0x4001, 40);
        var monster = new SpawnedMonster("kit", new PlayerWalk(100, 100, 8), 60, 2, 1000)
        {
            Attack = melee,
            Kit = [new MonsterKitSkill(100, melee, 0), new MonsterKitSkill(200, special, 5)],
            Aggro = true,
            SpawnAnchor = (100, 100),
        };
        harness.Player.Area.Monsters[0x5001] = monster;
        harness.Plan(0);
        Assert.Equal(special.SkillId, monster.Attack?.SkillId);
    }

    [Fact]
    [Trait("kind", "perf")]
    public void Select_does_not_allocate_per_tick()
    {
        MonsterKitSkill[] kit =
        [
            new(100, Melee(0x4000, 8), 0),
            new(200, Ranged(0x4001, 40), 12),
        ];
        var monster = Monster(kit);
        var context = new MonsterAbilityContext(null, 0, monster, 0, 5);
        for (int i = 0; i < 16; i++) UtilityAbilitySelector.Default.Select(context);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) UtilityAbilitySelector.Default.Select(context);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(before, after);
    }
}
