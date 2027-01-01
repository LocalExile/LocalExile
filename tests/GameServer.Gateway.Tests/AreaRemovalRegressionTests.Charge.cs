using System.Reflection;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// The Shield Charges of spectres and mercenaries, through the calls that hand their stun threshold reduction to a hit.
public sealed partial class AreaRemovalRegressionTests
{
    const int ChargeReductionPct = 60;

    static int ChargeDistance =>
        (int)ModuleType("MonsterSkills").GetField("ChargeDistance", Any)!.GetRawConstantValue()!;

    static void SetRolls(Player player, Random rolls) =>
        typeof(AreaFrames).GetProperty("Rng")!.SetValue(player.Frames, rolls);

    static void SetProperty(object owner, string name, object value) =>
        owner.GetType().GetProperty(name, Any)!.SetValue(owner, value);

    static SpawnedMonster ChargeTarget(uint maxLife, int blockPct = 0)
    {
        var enemy = new SpawnedMonster("zombie@1", new PlayerWalk(101, 100, 1), 40, 10, maxLife)
        {
            ObjectId = EnemyId,
            HitAnimations = [new(0, 0.5)],
        };
        if (blockPct > 0)
            enemy.Mods = MonsterModSet.None with
            {
                Effects = new MonsterModEffects(new Dictionary<uint, int> { [Stat.MonsterBaseBlockPct] = blockPct }),
            };
        return enemy;
    }

    // One step of a spectre's charge at a target beside it, which the step reaches on its path or where it ends.
    static bool StunsAfterSpectreCharge(bool arrival, int blockPct, bool longCharge)
    {
        using var scene = new Scene(second: false);
        var player = scene.First;
        player.PlayerLife = 1000;
        double now = (double)Method("Game", "AreaTime").Invoke(null, [player])!;
        var catalog = (MonsterCatalog)ModuleType("Game").GetField("Monsters", Any)!.GetValue(null)!;
        var body = new SpawnedMonster("spectre@1", new PlayerWalk(100, 100, 1), 40, 10, 1000)
        {
            ObjectId = AllyId,
            AlliedFighter = true,
            Hostile = false,
            Variety = catalog.Find("Metadata/Monsters/Axis/AxisEliteLunarisBoss_")!,
        };
        if (!arrival) body.Walk.Order(100 + ChargeDistance, 100, now); // still under way: only the path hits
        // 80 physical melee damage against 1000 life is under the 20% cutoff until the threshold is lowered.
        var enemy = ChargeTarget(1000, blockPct);
        player.Area.Monsters[AllyId] = body;
        player.Area.Monsters[EnemyId] = enemy;
        SetRolls(player, new LowRolls()); // after the area is set up, which seeds its own

        // A released nova is the one golem hit that needs no socketed gem behind it; the charge does not ask which
        // effect its ability is.
        const int released = 5026;
        var golem = new GolemState.Golem(AllyId, body,
            new GolemCatalog.Definition(released, "test", "Spectre", "test", 0, [], false, false, false), source: 1);
        var ability = new GolemState.Ability(released, 1, "test",
            new MonsterAttack(1, 1, 50, DamagePacket.Of(DamageType.Physical, 80, 80)),
            new Dictionary<uint, int>
            {
                [Stat.ShieldChargeScalingStunThresholdReductionPlusPctAtMaximumRange] = ChargeReductionPct,
            }, 0, 0, 0, 0.5);
        var gemType = ModuleType("Game+SupportedGem");
        var gem = InvokeWithDefaults(gemType.GetConstructors().Single(c => c.GetParameters().Length > 1),
            released, 1, 0, Array.CreateInstance(ModuleType("GemSupports+Applied"), 0), new Dictionary<uint, int>());
        var releases = ModuleType("Game").GetField("ShatteringReleases", Any)!.GetValue(null)!;
        releases.GetType().GetMethod("Add")!.Invoke(releases, [ability, gem]);

        var clockType = ModuleType("Game+GolemActionClock");
        var timing = Activator.CreateInstance(clockType, Any, null,
            [body.ActionGeneration, new ActionTimeClock(now, 1), 10d], null)!;
        var at = body.Walk.Position(now);
        var run = Activator.CreateInstance(ModuleType("Game+SpectreChargeRun"), Any, null,
            [ability, (at.X - (longCharge ? ChargeDistance : 0), at.Y), 1d], null)!;
        // At the end there is no path left to sweep; on the way the target lies on the stretch just covered.
        run.GetType().GetField("Previous")!.SetValue(run, arrival ? at : (at.X - 4, at.Y));
        var charge = clockType.GetMember("Charge", Any).Single();
        if (charge is FieldInfo field) field.SetValue(timing, run);
        else ((PropertyInfo)charge).SetValue(timing, run);
        var clocks = ModuleType("Game").GetField("GolemActionClocks", Any)!.GetValue(null)!;
        clocks.GetType().GetMethod("AddOrUpdate")!.Invoke(clocks, [golem, timing]);

        Method("Game", "UpdateGolemActionLocked").Invoke(null, [player, golem, now, 1d]);

        if (blockPct > 0) Assert.Equal(enemy.MaxLife, enemy.Life);
        else Assert.True(enemy.Life < enemy.MaxLife && enemy.Life > 0, "the charge must hit and leave it alive");
        return enemy.FlinchUntil > now;
    }

    static object? InvokeWithDefaults(ConstructorInfo constructor, params object?[] first) =>
        constructor.Invoke([.. first, .. constructor.GetParameters().Skip(first.Length)
            .Select(p => p.HasDefaultValue ? p.DefaultValue : null)]);

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 100)]
    [InlineData(true, 100)]
    public void Spectre_shield_charge_hit_uses_the_charges_stun_threshold_reduction(bool arrival, int blockPct)
    {
        Assert.False(StunsAfterSpectreCharge(arrival, blockPct, longCharge: false));
        Assert.True(StunsAfterSpectreCharge(arrival, blockPct, longCharge: true));
    }

    // One hit of a mercenary's Shield Charge, on its path or where it ends, charged from the given distance.
    static (uint Damage, bool Stunned) MercenaryCharge(bool arrival, uint targetLife, int distance)
    {
        using var scene = new Scene(second: false);
        var player = scene.First;
        player.PlayerLife = 1000;
        double now = (double)Method("Game", "AreaTime").Invoke(null, [player])!;
        var catalog = (MonsterCatalog)ModuleType("Game").GetField("Monsters", Any)!.GetValue(null)!;
        var body = new SpawnedMonster("merc@60", new PlayerWalk(100, 100, 1), 40, 10, 1000)
        {
            ObjectId = AllyId,
            AlliedFighter = true,
            Variety = catalog.Find("Metadata/Monsters/Axis/AxisEliteLunarisBoss_")!,
            Level = 60,
        };
        var enemy = ChargeTarget(targetLife);
        player.Area.Monsters[AllyId] = body;
        player.Area.Monsters[EnemyId] = enemy;
        SetRolls(player, new LowRolls()); // after the area is set up, which seeds its own

        var moduleType = ModuleType("GameServer.Modules.Mercenary.MercenaryModule");
        var tables = ModuleType("GameServer.Modules.Mercenary.MercenaryTables");
        object First(string list) =>
            ((System.Collections.IEnumerable)tables.GetProperty(list)!.GetValue(null)!).Cast<object>().First();
        var computedType = ModuleType("GameServer.Modules.Mercenary.MercenaryEquipment+ComputedStats");
        var computed = Activator.CreateInstance(computedType,
            [MonsterModSet.None, new Dictionary<uint, int>(), 1000u, 0u, 0, Array.Empty<(uint, int)>()])!;
        var comp = Activator.CreateInstance(moduleType.GetNestedType("CompanionRuntime", Any)!, nonPublic: true)!;
        var hiredType = ModuleType("GameServer.Modules.Mercenary.MercenaryModule+HiredMercenary");
        var hired = Activator.CreateInstance(hiredType)!;
        SetProperty(hired, "Level", (byte)60);
        SetProperty(comp, "EntityId", AllyId);
        SetProperty(comp, "Monster", body);
        SetProperty(comp, "Mercenary", hired);
        SetProperty(comp, "SkillLevel", (byte)20);
        SetProperty(comp, "Kind", First("Classes"));
        SetProperty(comp, "Build", First("Builds"));
        SetProperty(comp, "Computed", computed);

        const int shieldCharge = 214;
        var attack = new MonsterAttack(1, 1, 50, DamagePacket.Of(DamageType.Physical, 100, 100))
        {
            Effect = shieldCharge,
            Use = new MonsterSkillUse(MonsterSkillShape.Travel, 0, 0, new Dictionary<uint, int>()),
        };
        var here = body.Walk.Position(now);
        var chargeType = moduleType.GetNestedType("CompanionShieldCharge", Any)!;
        var charge = Activator.CreateInstance(chargeType, Any, null, [(here.X - 4, here.Y)], null)!;
        var pendingType = moduleType.GetNestedType("PendingCompanionAttack", Any)!;
        var pending = InvokeWithDefaults(pendingType.GetConstructors().Single(c => c.GetParameters().Length > 1),
            new MonsterKitSkill(shieldCharge, attack, 0), attack, EnemyId, enemy, (here.X - distance, here.Y),
            enemy.Walk.Position(now), now, body.ActionGeneration, false, here, (ushort)1, null, charge, 0u, false)!;

        if (arrival)
            moduleType.GetMethod("CommitCompanionSkillLocked", Any)!.Invoke(Activator.CreateInstance(moduleType),
                [player, comp, pending, now, null, null, null]);
        else
            moduleType.GetMethod("SweepCompanionShieldChargeLocked", Any)!
                .Invoke(null, [player, comp, pending, here, now]);

        return (enemy.MaxLife - enemy.Life, enemy.FlinchUntil > now);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mercenary_shield_charge_hit_uses_the_charges_stun_threshold_reduction(bool arrival)
    {
        uint damage = MercenaryCharge(arrival, 1_000_000, distance: 0).Damage;
        Assert.True(damage > 0, "the charge must hit");
        // About 7% of its life: a stun chance under the 20% cutoff until the threshold is lowered.
        uint life = damage * 100 / 7;

        Assert.False(MercenaryCharge(arrival, life, distance: 0).Stunned);
        Assert.True(MercenaryCharge(arrival, life, ChargeDistance).Stunned);
    }
}
