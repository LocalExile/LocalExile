using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// Monster, loot and skill rules: minion stuns, Shield Charge, area card sources, drop order and mercenary entry.
public sealed partial class AreaRemovalRegressionTests
{
    const uint AllyId = 0x04000201, EnemyId = 0x04000202;

    // Every roll takes its lowest value: any stun chance above zero succeeds, and any accuracy hits.
    sealed class LowRolls : Random
    {
        public override double NextDouble() => 0;
        public override int Next() => 0;
        public override int Next(int maxValue) => 0;
        public override int Next(int minValue, int maxValue) => minValue;
    }

    static SpawnedMonster Body(uint id, int x) => new("zombie@1", new PlayerWalk(x, 100, 1), 40, 10, 1000)
    {
        ObjectId = id,
        HitAnimations = [new(0, 0.5)],
    };

    static object Field(object owner, string name) =>
        owner.GetType().GetField(name, Any)!.GetValue(owner)!;

    // Every parameter the call leaves out keeps its declared default.
    static object? InvokeWithDefaults(MethodInfo method, params object?[] first)
    {
        var arguments = method.GetParameters().Skip(first.Length)
            .Select(p => p.HasDefaultValue ? p.DefaultValue : null);
        return method.Invoke(null, [.. first, .. arguments]);
    }

    // Whether one hit of an ally stuns the enemy.
    static bool StunsAfterAllyHit(bool scripted, double damage, int reduction, bool cannotStun)
    {
        using var scene = new Scene(second: false);
        var ally = Body(AllyId, 100);
        ally.AlliedFighter = true;
        var enemy = Body(EnemyId, 101);
        scene.First.PlayerLife = 1000;
        scene.First.Area.Monsters[AllyId] = ally;
        scene.First.Area.Monsters[EnemyId] = enemy;
        var attack = new MonsterAttack(1, 1, 50, DamagePacket.Of(DamageType.Physical, damage, damage))
        {
            StunThresholdReductionPct = reduction,
            CannotStun = cannotStun,
        };
        double now = (double)Method("Game", "AreaTime").Invoke(null, [scene.First])!;
        if (scripted)
        {
            var hit = ModuleType("Game").GetMethods(Any).Single(m => m.Name == "ScriptedAllyHitLocked"
                && m.GetParameters().Length == 9 && m.GetParameters()[^1].ParameterType == typeof(bool));
            Assert.True((bool)hit.Invoke(null,
                [scene.First, AllyId, ally, EnemyId, enemy, attack, now, new LowRolls(), false])!);
        }
        else
        {
            // The swing returns its stun; its caller rolls it.
            var contact = InvokeWithDefaults(Method("Game", "MinionHitTargetLocked"),
                scene.First, AllyId, ally, EnemyId, enemy, now, new LowRolls(), true, attack)!;
            var stun = contact.GetType().GetProperty("Stun")!.GetValue(contact)!;
            ModuleType("HitReaction").GetMethods(Any)
                .Single(m => m.Name == "TryFlinch" && m.GetParameters().Length == 4)
                .Invoke(null, [enemy, stun, now, new LowRolls()]);
        }
        Assert.True(enemy.Life < enemy.MaxLife, "the hit must land and leave the enemy alive");
        Assert.True(enemy.Life > 0);
        return enemy.FlinchUntil > now;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Minion_hit_uses_the_attacks_stun_threshold_reduction(bool scripted)
    {
        // 40 physical melee damage against 1000 life is under the 20% cutoff until the threshold is lowered.
        Assert.False(StunsAfterAllyHit(scripted, 40, reduction: 0, cannotStun: false));
        Assert.True(StunsAfterAllyHit(scripted, 40, reduction: 60, cannotStun: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Minion_hit_keeps_the_attacks_stun_denial(bool scripted)
    {
        Assert.True(StunsAfterAllyHit(scripted, 400, reduction: 0, cannotStun: false));
        Assert.False(StunsAfterAllyHit(scripted, 400, reduction: 0, cannotStun: true));
    }

    [Fact]
    public void Hit_on_a_minion_uses_the_attacks_stun_threshold_reduction()
    {
        var attack = new MonsterAttack(1, 1, 50, DamagePacket.Of(DamageType.Physical, 40, 40))
        { StunThresholdReductionPct = 25 };

        object stun = Method("Game", "MinionIncomingStun").Invoke(null,
            [Body(EnemyId, 100), attack, 40L, attack.Damage, false, null])!;

        Assert.Equal(25, (int)stun.GetType().GetProperty("ThresholdReductionPct")!.GetValue(stun)!);
    }

    [Fact]
    public async Task Lucius_shield_charge_queues_a_hit_with_its_stun_threshold_reduction()
    {
        const string lucius = "Metadata/Monsters/Axis/AxisEliteLunarisBoss_";
        using var scene = new Scene(second: false, layout: "2_8_6");
        var catalog = (MonsterCatalog)ModuleType("Game").GetField("Monsters", Any)!.GetValue(null)!;
        var variety = catalog.Find(lucius)!;
        Assert.Equal(lucius, variety.Id);
        var boss = new SpawnedMonster("lucius@60", new PlayerWalk(70, 100, 1), 40, 10, 100_000)
        { ObjectId = EnemyId, Variety = variety, Level = 60 };
        scene.First.PlayerLife = 1000;
        scene.First.Area.Monsters[EnemyId] = boss;
        // The encounter picks its target among the players the area frames write to.
        var frames = scene.First.Frames;
        frames.GetType().GetMethod("AddFramedMemberForTest", Any)!.Invoke(frames, [scene.First, 0d]);

        static object New(string type) => RuntimeHelpers.GetUninitializedObject(ModuleType(type));
        var context = New("EncounterContext");
        void Set(string name, object value) => context.GetType().GetProperty(name)!.SetValue(context, value);
        Set("Area", scene.First.Area);
        Set("Instance", scene.Instance);
        Set("Rng", Activator.CreateInstance(ModuleType("EncounterRng"), Any, null, [new Random(1)], null)!);
        Set("Output", New("EncounterOutput"));
        Set("Formulas", New("EncounterMath"));
        Set("Combat", New("BossCombat"));
        var encounter = Activator.CreateInstance(ModuleType("Act6To8SideBossPolish"), Any, null,
            [context, "2_8_6"], null)!;
        var step = encounter.GetType().GetMethod("Step", Any)!;
        double now = (double)Method("Game", "AreaTime").Invoke(null, [scene.First])!;

        // The first step arms the timers, the second fires the beam, the third the charge.
        foreach (double at in new[] { now, now + 5, now + 9 })
        {
            scene.First.PlayerLife = 1000; // the beam hit would leave the charge no living target
            await (Task)step.Invoke(encounter, [scene.First, at])!;
        }

        var hits = (IEnumerable)Field(Field(encounter, "state"), "hits");
        var charge = hits.Cast<object>()
            .Select(h => (MonsterAttack)h.GetType().GetProperty("Attack")!.GetValue(h)!)
            .Where(a => !a.Spell).ToList();
        Assert.NotEmpty(charge);
        Assert.True(charge[^1].StunThresholdReductionPct > 0);
    }

    // A run of a map whose card pool is another area's, and every card that area alone gives.
    static (MapDevice.Run Map, HashSet<string> Cards) ScriedMap()
    {
        var source = DropDataProvider.Default.Current.CardSources.Values
            .Where(r => r.SourceKind == "area")
            .GroupBy(r => r.SourceId)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .First();
        var area = new MapDevice.MapArea(1, "RemovalCheck", "RemovalCheck", 16)
        { Level = 83, DivinationCardArea = source.Key };
        return (new("first", area, MapMods.None), source.Select(r => r.CardId).ToHashSet());
    }

    static bool IsOneOf(HashSet<string> cards, ItemDrops.Drop drop) =>
        cards.Contains(drop.Type.Id) || cards.Contains(drop.Type.Name);

    [Fact]
    public void Memory_petal_cards_come_from_the_maps_card_area()
    {
        var (map, cards) = ScriedMap();
        using var scene = new Scene(second: false, map: map);
        var drops = Method("Game", "DropsFor").Invoke(null, [scene.First])!;
        var draw = Method("GameServer.Modules.Atlas.MemoryAltarPetals", "AreaCard");
        var random = new Random(1);

        Assert.Contains(Enumerable.Range(0, 200_000), _ =>
            draw.Invoke(null, [drops, scene.First, 83, null, random]) is ItemDrops.Drop drop && IsOneOf(cards, drop));
    }

    [Fact]
    public void Diviners_strongbox_cards_come_from_the_maps_card_area()
    {
        var (map, cards) = ScriedMap();
        using var scene = new Scene(second: false, map: map);
        var type = ModuleType("StrongboxCatalog+Definition");
        var box = Activator.CreateInstance(type,
            [0, "card", "card", 1, 1, 1, 100, false, null, "", Array.Empty<string>(), null,
                Array.CreateInstance(type.GetConstructors()[0].GetParameters()[^1].ParameterType
                    .GetGenericArguments()[0], 0)])!;
        var kind = type.GetProperty("Kind")!;
        kind.SetValue(box, Enum.Parse(kind.PropertyType, "Card"));
        Func<string, int> noStats = _ => 0;
        var roll = Method("StrongboxLoot", "Roll");
        var random = new Random(1);

        Assert.Contains(Enumerable.Range(0, 40_000), _ =>
            ((List<ItemDrops.Drop>)InvokeWithDefaults(roll, scene.First, box, noStats, 83, MapMods.None, random)!)
                .Any(drop => IsOneOf(cards, drop)));
    }

    static int GroundItems(InstanceState instance) => ((ICollection)Field(instance.Ground, "_items")).Count;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Izaro_loot_is_all_on_the_ground_before_the_first_is_shown(bool keys)
    {
        int atFirstWrite = -1;
        Scene? made = null;
        // An area of some level, so that the chest holds gems beside its gold.
        using var scene = made = new Scene(second: false, layout: "2_8_6", beforeWrite: () =>
        {
            if (atFirstWrite < 0) atFirstWrite = GroundItems(made!.Instance);
            return Task.CompletedTask;
        });
        if (keys)
            await (Task)Method("QuestobjectsRules", "DropTreasureKeysAt")
                .Invoke(null, [scene.First, (100, 100), 3, "test key"])!;
        else
        {
            var chestType = ModuleType("QuestobjectsRules+IzaroChest");
            var chest = Activator.CreateInstance(chestType, nonPublic: true)!;
            // A chest of skill gems: two gems beside its gold, whatever the rolls.
            var prefix = ModuleType("QuestobjectsRules").GetField("SilverPrefix", Any)!.GetValue(null);
            chestType.GetField("Type")!.SetValue(chest, prefix + "SkillGems");
            chestType.GetField("X")!.SetValue(chest, 100);
            chestType.GetField("Y")!.SetValue(chest, 100);
            await (Task)Method("QuestobjectsRules", "DropIzaroChestLoot").Invoke(null, [scene.First, chest])!;
        }

        Assert.True(GroundItems(scene.Instance) >= 2);
        Assert.Equal(GroundItems(scene.Instance), atFirstWrite);
    }

    [Fact]
    public async Task Mercenary_second_entry_waits_for_the_visuals_still_being_sent()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scene = new Scene(second: false, beforeWrite: () =>
        {
            held.TrySetResult();
            return release.Task;
        });
        var type = ModuleType("GameServer.Modules.Mercenary.MercenaryModule");
        var module = Activator.CreateInstance(type)!;
        var tables = ModuleType("GameServer.Modules.Mercenary.MercenaryTables");
        object First(string list) =>
            ((IEnumerable)tables.GetProperty(list)!.GetValue(null)!).Cast<object>().First();
        var send = type.GetMethod("SendEncounterVisuals", Any)!;
        object?[] arguments = [scene.First, null, First("Classes"), First("Builds"),
            Array.CreateInstance(send.GetParameters()[4].ParameterType.GetGenericArguments()[0], 0)];
        Task Enter() => Task.Run(() => (Task)send.Invoke(module, arguments)!);

        var first = Enter();
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = Enter();
        await Task.Delay(300);
        bool returnedEarly = second.IsCompleted;
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(returnedEarly);
    }
}
