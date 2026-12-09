using System.Reflection;
using System.Runtime.Loader;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

sealed class LocalClientDataFactAttribute : FactAttribute
{
    public LocalClientDataFactAttribute()
    {
        if (!File.Exists(GameServer.Core.ClientTables.DefaultPath))
            Skip = "needs data/client.db";
    }
}

public sealed class AuditedGameplayFixesTests
{
    static readonly Lazy<Assembly> GameAsm = new(() => LoadModuleAssembly("Core/Game/bin/game.dll"));
    static readonly Lazy<Assembly> SanctumAsm = new(() =>
    {
        LoadModuleAssembly("Core/World/Shrines/bin/shrines.dll");
        return LoadModuleAssembly("Core/Content/Sanctum/bin/sanctum.dll");
    });

    static bool _worldInitialized;

    static Assembly LoadModuleAssembly(string relativePath)
    {
        string fullPath = Path.GetFullPath(Path.Combine(TestEnvironment.Repository, "Modules", relativePath));
        string name = Path.GetFileNameWithoutExtension(fullPath);
        foreach (var loaded in AssemblyLoadContext.Default.Assemblies)
            if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                return loaded;
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
    }

    static Type GameType => GameAsm.Value.GetType("Game", throwOnError: true)!;

    static object? InvokeStatic(Type type, string method, params object?[] args)
    {
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == method && m.GetParameters().Length == args.Length)
            .ToArray();
        foreach (var m in methods)
        {
            var ps = m.GetParameters();
            bool match = true;
            for (int i = 0; i < ps.Length; i++)
            {
                if (args[i] is null)
                {
                    if (ps[i].ParameterType.IsValueType && Nullable.GetUnderlyingType(ps[i].ParameterType) is null)
                    {
                        match = false;
                        break;
                    }
                }
                else if (!ps[i].ParameterType.IsInstanceOfType(args[i]))
                {
                    match = false;
                    break;
                }
            }
            if (match)
                return m.Invoke(null, args);
        }
        throw new MissingMethodException(type.FullName, method);
    }

    static void EnsureLocalWorldData()
    {
        _ = GameAsm.Value;
        _ = SanctumAsm.Value;
        if (_worldInitialized) return;
        GameServer.Storage.SqlUpdater.Update(GameServer.Core.ClientTables.DefaultPath, "client", log: _ => { });
        string worldPath = Path.Combine(Path.GetTempPath(), $"localexile-pr1989-world-{Guid.NewGuid():N}.db");
        GameData.Open(worldPath);
        GameServer.Core.ClientTables.LoadAll();
        WorldLoader.Load();
        var gameModuleType = GameAsm.Value.GetType("GameServer.Modules.Game.GameModule", throwOnError: true)!;
        gameModuleType.GetMethod("LoadData", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
        var lifetime = new ModuleLifetime("Game");
        GameType.GetField("CombatLifetime", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, lifetime);
        var logicType = GameAsm.Value.GetType("GameServer.Modules.Game.GameLogic", throwOnError: true)!;
        Program.SetGameLogic((IGameLogic)Activator.CreateInstance(logicType, lifetime)!);
        _worldInitialized = true;
    }

    static Player NewPlayer(MapMods? mapMods = null)
    {
        var layout = new AreaLayout(0x4101, "TestMap", 128, 128, 64, 64, (_, _) => true, []);
        var area = new MapDevice.MapArea(layout.Hash, layout.Id, "TestMap", Tier: 16) { Level = 83, IsMapArea = true };
        var instance = new InstanceState();
        if (mapMods is not null)
            instance.OpenedWith(new MapDevice.Run("Pr1989Tester", area, mapMods));
        return new Player(layout, 1, 1234)
        {
            Character = { Name = "Pr1989Tester", ClassRow = 1 },
            Connection = { PlayerSent = true },
            Instance = instance,
            Pools = new CharacterStats.Pools(80, 1000, 1000, 100, 0),
            PlayerLife = 1000,
            PlayerMana = 1000,
        };
    }

    [LocalClientDataFact]
    public void MapGroundPatchSpecs_uses_real_ground_ailment_stats_and_emits_all_five_kinds()
    {
        EnsureLocalWorldData();
        var mods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapGroundEffectRadius] = 16,
            [Stat.MapGroundEffectPatchesPer100Tiles] = 20,
            [Stat.MapBaseGroundFireDamageToDealPerMinute] = 12000,
            [Stat.MapBaseGroundDesecrationDamageToDealPerMinute] = 9000,
            [Stat.MapGroundIceBaseMagnitude] = 20,
            [Stat.MapGroundLightning] = 1,
            [Stat.MapGroundConsecrated] = 1,
        });

        dynamic specs = InvokeStatic(GameType, "MapGroundPatchSpecs", mods)!;
        Assert.Equal(5, specs.Count);

        Assert.Equal("Ice", (string)specs[2].Kind);
        var iceStats = (IReadOnlyDictionary<uint, int>)specs[2].Stats;
        Assert.Equal(20, iceStats[Stat.ActionSpeedMinusPctFromChill]);
        Assert.False(iceStats.ContainsKey(Stat.MapGroundIceBaseMagnitude));

        Assert.Equal("Lightning", (string)specs[3].Kind);
        var shockStats = (IReadOnlyDictionary<uint, int>)specs[3].Stats;
        Assert.Equal(15, shockStats[Stat.BaseDamageTakenPlusPctFromShock]);
        Assert.False(shockStats.ContainsKey(Stat.MapGroundLightningBaseMagnitude));

        Assert.Equal("Consecration", (string)specs[4].Kind);
        var consStats = (IReadOnlyDictionary<uint, int>)specs[4].Stats;
        Assert.Equal(300, consStats[Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct]);
    }

    [LocalClientDataFact]
    public void StepConsecratedGroundRegen_heals_hostile_monsters_and_respects_CannotRecoverLife()
    {
        EnsureLocalWorldData();
        var area = new GameArea(1234UL);
        var normal = new SpawnedMonster("test_monster", new PlayerWalk(20, 20, 0), 0, 0, 1000) { Hostile = true, Life = 400 };
        var blocked = new SpawnedMonster("test_monster_blocked", new PlayerWalk(21, 21, 0), 0, 0, 1000)
        {
            Hostile = true,
            Life = 400,
            EncounterStats = new Dictionary<uint, int> { [Stat.CannotRecoverLife] = 1 },
        };
        area.Monsters[1u] = normal;
        area.Monsters[2u] = blocked;

        var grounds = new List<MonsterPlacedObjects.Ground>
        {
            new(100u, 0u, 208, new Dictionary<uint, int> { [Stat.MapGroundConsecratedLifeRegenerationRatePerMinutePct] = 600 },
                (20, 20), 14, 1000, false)
        };
        var lifeUpdates = new List<(uint Id, uint Life)>();
        InvokeStatic(GameType, "StepConsecratedGroundRegen", area, grounds, 10.0,
            new Action<uint, uint>((id, life) => lifeUpdates.Add((id, life))));
        InvokeStatic(GameType, "StepConsecratedGroundRegen", area, grounds, 11.0,
            new Action<uint, uint>((id, life) => lifeUpdates.Add((id, life))));

        Assert.Equal(500u, normal.Life);
        Assert.Equal(400u, blocked.Life);
        Assert.Single(lifeUpdates);
        Assert.Equal((1u, 500u), lifeUpdates[0]);
    }

    [LocalClientDataFact]
    public void MapPlayersGainOnslaughtDuringFlaskEffect_uses_ChargeOnslaught_without_suppressing_presentation()
    {
        EnsureLocalWorldData();
        var mapMods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapPlayersGainOnslaughtDuringFlaskEffect] = 1,
        });
        var player = NewPlayer(mapMods);

        Assert.False((bool)InvokeStatic(GameType, "HasIndependentOnslaught", player)!);

        IReadOnlyDictionary<string, bool> activeCaptured = new Dictionary<string, bool>
        {
            [StatConditions.DuringAnyFlaskEffect] = true,
        };
        IReadOnlyDictionary<uint, int> emptySources = new Dictionary<uint, int>();

        var result = (IReadOnlyDictionary<string, bool>)InvokeStatic(GameType, "RequalifyChargeOnslaught",
            player, activeCaptured, emptySources)!;
        Assert.True(result["source_onslaught"]);
        Assert.True(result["_while_have_onslaught"]);
        Assert.True(result["_while_onslaught_is_active"]);
        Assert.True(result["_during_onslaught"]);

        IReadOnlyDictionary<string, bool> inactiveCaptured = new Dictionary<string, bool>
        {
            [StatConditions.DuringAnyFlaskEffect] = false,
        };
        var offResult = (IReadOnlyDictionary<string, bool>)InvokeStatic(GameType, "RequalifyChargeOnslaught",
            player, inactiveCaptured, emptySources)!;
        Assert.False(offResult["source_onslaught"]);
        Assert.False(offResult["_while_have_onslaught"]);
    }

    [LocalClientDataFact]
    public void MagebloodBounds_explicit_sources_computes_left_and_right_union_clamped()
    {
        EnsureLocalWorldData();
        var player = NewPlayer();
        IReadOnlyDictionary<uint, int> sources = new Dictionary<uint, int>
        {
            [Stat.NumMagicUtilityFlasksAlwaysApply] = 3,
            [Stat.NumMagicUtilityFlasksAlwaysApplyRightmost] = 9,
        };
        var bounds = ((int Left, int Right))InvokeStatic(GameType, "MagebloodBounds", player, sources)!;
        Assert.Equal((3, 5), bounds);
    }

    [LocalClientDataFact]
    public void Mageblood_ignores_stale_StatSourcesCache_and_preserves_WithFlaskSlotEffect()
    {
        EnsureLocalWorldData();
        var items = Program.Items;
        var player = NewPlayer();
        player.Character.Name = "Pr1989Mb-" + Guid.NewGuid().ToString("N");
        var inv = PlayerInventories.For(player.Character.Name, items);

        // Equip Mageblood so CharacterStatSources caches NumMagicUtilityFlasksAlwaysApply = 4, then unequip it
        // leaving StatSourcesCache stale while CurrentFrameStatSources is null.
        var beltBase = items.Find("Metadata/Items/Belts/Belt6") ?? throw new InvalidOperationException("Belt6 missing");
        var mbMod = items.Mods.ById("MagicUtilityFlasksAlwaysApplyUnique__1") ?? throw new InvalidOperationException("Mageblood mod missing");
        var mageblood = ItemCatalog.Create(beltBase) with
        {
            ItemLevel = 84, Rarity = ItemRarity.Unique, Identified = true,
            Mods = [new(ModSection.Explicit, mbMod.Hash, [4])],
        };
        var wornBelt = inv.Add(PlayerInventories.Belt, 0, 0, mageblood);
        InvokeStatic(GameType, "StatSourceValues", player);
        Assert.Equal((4, 0), ((int Left, int Right))InvokeStatic(GameType, "MagebloodBounds", player)!);

        inv.Remove(PlayerInventories.Belt, wornBelt.Id);
        Assert.Equal((0, 0), ((int Left, int Right))InvokeStatic(GameType, "MagebloodBounds", player)!);

        // Re-equip Mageblood, clear starter flasks so slot 0 is truly isolated, and place one magic Granite Flask at slot 0.
        inv.Add(PlayerInventories.Belt, 0, 0, mageblood);
        foreach (var starter in inv.Items(PlayerInventories.Flask))
            inv.Remove(PlayerInventories.Flask, starter.Id);
        var graniteBase = items.Find("Metadata/Items/Flasks/FlaskUtility5") ?? throw new InvalidOperationException("Granite missing");
        var granite = ItemCatalog.Create(graniteBase) with
        {
            ItemLevel = 84, Charges = 60, Rarity = ItemRarity.Magic, Identified = true, Mods = [],
        };
        inv.Add(PlayerInventories.Flask, 0, 0, granite);

        var sourcesIsolated = (IReadOnlyList<UtilityFlasks.Source>)InvokeStatic(GameType, "MagebloodSources",
            player, (Func<uint, int>)(stat => stat switch
            {
                Stat.NumMagicUtilityFlasksAlwaysApply => 4,
                Stat.MagicFlaskEffectPlusPctIfNoFlasksAdjacent => 50,
                _ => 0,
            }), 80)!;
        Assert.NotEmpty(sourcesIsolated);
        int armourWithIsolated = sourcesIsolated.Where(s => s.Stat == Stat.BasePhysicalDamageReductionRating).Sum(s => s.Value);
        Assert.Equal(2250, armourWithIsolated); // 1500 * 1.50 = 2250
    }

    [LocalClientDataFact]
    public void MinionSocketConversions_applies_Doomsower_and_Malachais_Artifice_locally()
    {
        EnsureLocalWorldData();
        var items = Program.Items;
        var gemBase = items.Find("Metadata/Items/Gems/SupportGem/AddedFireDamage")
            ?? items.All.First(b => items.Gem(b) is { Colour: (int)SocketColour.Red });
        var greenGemBase = items.All.First(b => items.Gem(b) is { Colour: (int)SocketColour.Green });
        var redGem = ItemCatalog.Create(gemBase) with { ItemLevel = 20, Identified = true };
        var greenGem = ItemCatalog.Create(greenGemBase) with { ItemLevel = 20, Identified = true };

        var vpMod = items.Mods.All.First(m => m.Stats.Any(s => s.Id == Stat.LocalGainVaalPactIfAllSocketedGemsRed));
        var firePerRedMod = items.Mods.All.First(m => m.Stats.Any(s => s.Id == Stat.AttackSkillsPctPhysicalAsExtraFireDamagePerSocketedRedGem));
        var swordBase = items.Find("Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSword15")
            ?? items.All.First(b => b.Class == "Two Hand Sword");
        var doomsowerAllRed = ItemCatalog.Create(swordBase) with
        {
            ItemLevel = 70, Rarity = ItemRarity.Unique, Identified = true,
            Sockets = [new(SocketColour.Red, redGem), new(SocketColour.Red, redGem)],
            Links = [2],
            Mods =
            [
                new(ModSection.Explicit, vpMod.Hash, [1]),
                new(ModSection.Explicit, firePerRedMod.Hash, [5]),
            ],
        };

        var stats = new Dictionary<uint, int>
        {
            [Stat.AttackSkillsPctPhysicalAsExtraFireDamagePerSocketedRedGem] = 5,
        };
        InvokeStatic(GameType, "ApplyMinionSocketConversions", (IReadOnlyList<Item>)[doomsowerAllRed], items, stats);
        Assert.Equal(1, stats.GetValueOrDefault(Stat.KeystoneVaalPact));
        Assert.Equal(10, stats.GetValueOrDefault(Stat.AttackPhysicalDamagePctToAddAsFire));

        var greenResMod = items.Mods.ById("ColdResistanceWhenSocketedWithGreenGemUniqueRing25")!;
        var ringBase = items.Find("Metadata/Items/Rings/Ring1") ?? items.All.First(b => b.Class == "Ring");
        var artifice = ItemCatalog.Create(ringBase) with
        {
            ItemLevel = 70, Rarity = ItemRarity.Unique, Identified = true,
            Sockets = [new(SocketColour.Green, greenGem)],
            Mods = [new(ModSection.Explicit, greenResMod.Hash, [-20])],
        };
        var artificeStats = new Dictionary<uint, int>();
        InvokeStatic(GameType, "ApplyMinionSocketConversions", (IReadOnlyList<Item>)[artifice], items, artificeStats);
        Assert.Equal(-20, artificeStats.GetValueOrDefault(Stat.BaseColdDamageResistancePct));
    }

    [LocalClientDataFact]
    public void Sanctum_UniqueRelic_cache_invalidates_on_UniqueCatalog_overlay_and_hides_rooms()
    {
        EnsureLocalWorldData();
        var relicsType = SanctumAsm.Value.GetType("GameServer.Modules.Sanctum.SanctumRelics", throwOnError: true)!;
        var combatType = SanctumAsm.Value.GetType("GameServer.Modules.Sanctum.SanctumCombat", throwOnError: true)!;
        var runType = SanctumAsm.Value.GetType("GameServer.Modules.Sanctum.SanctumRun", throwOnError: true)!;
        var encType = SanctumAsm.Value.GetType("GameServer.Modules.Sanctum.SanctumEncounter", throwOnError: true)!;

        // 1. HideRoomAll hides rooms both on combat RoomsAheadVisible and RevealAhead.
        dynamic bonuses = Activator.CreateInstance(runType.GetNestedType("RelicBonuses")!)!;
        dynamic run = InvokeStatic(runType, "CreateNew", 75, bonuses, "The Broken Censer", new Random(42))!;
        Assert.True((bool)run.HasHideRoomAll);
        Assert.Equal(0, (int)InvokeStatic(combatType, "RoomsAheadVisible", (object)run)!);

        InvokeStatic(encType, "RevealAhead", (object)run, 0, 0, 5);
        Assert.False((bool)run.Floors[0].Stages[2][0].Revealed);

        // 2. Cache invalidates across UniqueCatalog overlay revision without changing Uniques reference.
        const string overlayUnique = "Pr1989 Synthetic Overlay Relic";
        Assert.Equal(0, (int)InvokeStatic(relicsType, "UniqueRelicStat", overlayUnique, Stat.SanctumHideRoomAll)!);
        var overlayDef = new UniqueCatalog.Definition(
            overlayUnique,
            "Metadata/Items/Relics/SanctumRelic1x3",
            ["SanctumUniqueRelicMapIsHidden"]);
        using var registration = UniqueCatalog.RegisterOverlay("pr1989-test", overlayDef);
        Assert.Equal(1, (int)InvokeStatic(relicsType, "UniqueRelicStat", overlayUnique, Stat.SanctumHideRoomAll)!);
    }

    [LocalClientDataFact]
    public async Task SanctumHub_rejects_underleveled_tome_at_altar_without_consuming_unique_relic()
    {
        EnsureLocalWorldData();
        var hubType = SanctumAsm.Value.GetType("GameServer.Modules.Sanctum.SanctumHub", throwOnError: true)!;
        var encType = SanctumAsm.Value.GetType("GameServer.Modules.Sanctum.SanctumEncounter", throwOnError: true)!;
        var relicsType = SanctumAsm.Value.GetType("GameServer.Modules.Sanctum.SanctumRelics", throwOnError: true)!;

        var enc = Activator.CreateInstance(encType)!;
        dynamic hub = Activator.CreateInstance(hubType, enc)!;

        var player = NewPlayer();
        player.Character.Name = "Pr1989Sanctum-" + Guid.NewGuid().ToString("N");
        var items = Program.Items;
        var inv = PlayerInventories.For(player.Character.Name, items);

        var tomeBase = items.Find("Metadata/Items/Sanctum/SanctumKey") ?? throw new InvalidOperationException("SanctumKey missing");
        var lowTome = ItemCatalog.Create(tomeBase) with { ItemLevel = 70, Identified = true };
        byte tomeRow = (byte)relicsType.GetField("CurrentRunInventoryId")!.GetValue(null)!;
        inv.Add(tomeRow, 0, 0, lowTome);

        Item censer = (Item?)InvokeStatic(relicsType, "CreateNamedUnique", "The Broken Censer", new Random(7))
            ?? throw new InvalidOperationException("The Broken Censer unique missing");
        byte specialRelicRow = (byte)relicsType.GetField("SpecialRelicInventoryId")!.GetValue(null)!;
        inv.Add(specialRelicRow, 0, 0, censer);

        object? started = await InvokeTaskCompat(hubType, hub, "TryStartNewRunFromHub", player);
        Assert.Null(started);
        Assert.Single(inv.Items(tomeRow));
        Assert.Single(inv.Items(specialRelicRow));
    }

    static async Task<object?> InvokeTaskCompat(Type type, object instance, string method, params object?[] args)
    {
        var task = (Task)type.GetMethod(method, BindingFlags.Public | BindingFlags.Instance)!.Invoke(instance, args)!;
        await task;
        return task.GetType().GetProperty("Result")?.GetValue(task);
    }
}
