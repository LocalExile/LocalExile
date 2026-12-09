using System.Reflection;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Storage;
using Microsoft.Data.Sqlite;
using AccountLeague = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

sealed class LocalGameClientFactAttribute : FactAttribute
{
    public LocalGameClientFactAttribute()
    {
        if (!File.Exists(Path.Combine(TestEnvironment.Repository, "data", "client.db")))
            Skip = "needs data/client.db (extracted client data)";
        else if (!File.Exists(Path.Combine(TestEnvironment.Repository, "Modules", "Core", "Game", "bin", "game.dll")))
            Skip = "needs Modules/Core/Game/bin/game.dll built";
    }
}

[Collection("Gateway")]
public sealed class FxModifierTablesTests : IDisposable
{
    readonly List<string> _tempFiles = [];

    public void Dispose()
    {
        Program.ActingPlayer.Value = null;
        Program.ViewOf.Value = null;
        GameData.Close();
        foreach (string path in _tempFiles)
        {
            foreach (string suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(path + suffix); }
                catch (IOException) { }
            }
        }
    }

    string TempDbPath(string name)
    {
        string path = Path.Combine(Path.GetTempPath(), $"le-fxtests-{name}-{Guid.NewGuid():N}.db");
        _tempFiles.Add(path);
        return path;
    }

    // ---- Major #7: RecentEvents extraWindows validation, precomputed keys, Forget, Reload preservation, Dispose cleanup, dead IsWithinKey removal ----

    [Fact]
    public void RecentEvents_validates_windows_clears_derived_on_forget_and_removes_IsWithinKey()
    {
        Assert.Null(typeof(RecentEvents).GetMethod("IsWithinKey", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));

        Assert.Throws<ArgumentOutOfRangeException>(() => RecentEvents.AlsoWithin("crit", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecentEvents.AlsoWithin("crit", -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecentEvents.AlsoWithin("crit", double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecentEvents.AlsoWithin("crit", double.PositiveInfinity));

        string worldDb = TempDbPath("recent-events");
        GameData.Open(worldDb);

        string overlayDerived;
        using (StatConditions.AddOverlay([
            new GameDataStore.FxModifierRow("accuracy_rating_+%_if_have_crit_in_past_8_seconds", 0, 1,
                """[{"if":"recently","event":"hit_enemy","seconds":12}]""", "accuracy_rating_+%"),
        ]))
        {
            overlayDerived = RecentEvents.WithinKey("hit_enemy", 12);
            var recent = new RecentEvents();
            recent.Record("hit_enemy", 10.0);
            Assert.True(recent.Happened("hit_enemy", 12.0));
            Assert.True(recent.Happened(overlayDerived, 21.0));
            Assert.False(recent.Happened("hit_enemy", 15.0));

            // /reload must NOT wipe active overlay extra windows.
            GameData.Reload("test");
            recent.Record("hit_enemy", 30.0);
            Assert.True(recent.Happened(overlayDerived, 41.0));

            // Forget removes both the base key and any derived custom-window keys.
            recent.Forget("hit_enemy");
            Assert.False(recent.Happened("hit_enemy", 31.0));
            Assert.False(recent.Happened(overlayDerived, 31.0));
        }

        // After overlay disposal, future Record calls no longer populate the overlay's custom window.
        var afterDispose = new RecentEvents();
        afterDispose.Record("hit_enemy", 50.0);
        Assert.True(afterDispose.Happened("hit_enemy", 51.0));
        Assert.False(afterDispose.Happened(overlayDerived, 51.0));
    }

    // ---- Critical #3, Critical #4, Major #8, Major #9: Overlay league isolation, Close() cleanup, malformed overlay & atomic reload, defensive copy ----

    [Fact]
    public void League_isolation_defensive_copy_malformed_overlay_and_Close_reset()
    {
        string worldDb = TempDbPath("overlays");
        GameData.Open(worldDb);

        string tempRoot = Path.Combine(Path.GetTempPath(), "le-fxoverlay-host-" + Guid.NewGuid().ToString("N"));
        string leagueDir = Path.Combine(tempRoot, "Leagues", "LeagueA");
        Directory.CreateDirectory(Path.Combine(leagueDir, "Source"));
        File.WriteAllText(Path.Combine(leagueDir, "league.json"), "{}");
        File.WriteAllText(Path.Combine(leagueDir, "modules.json"), """{ "modules": [] }""");
        File.WriteAllText(Path.Combine(leagueDir, "Source", "LeagueALeague.cs"),
            "public sealed class LeagueALeague : League { }");
        using var leagueHost = new ModHost(Path.Combine(tempRoot, "Leagues"), _ => { }, modules: true, leagues: true);
        try
        {
            leagueHost.Start(watch: false);
            Assert.Equal(GameEventOwners.LeagueRank, GameEventOwners.RankOf("LeagueA"));

            var leagueA = new LeagueRuntime(new AccountLeague("LeagueA", "Standard", false, false), new HashSet<string>(["Game"]));
            var leagueB = new LeagueRuntime(new AccountLeague("LeagueB", "Standard", false, false), new HashSet<string>(["Game"]));

            // Register a LeagueRank alias & condition overlay for LeagueA using mutable caller lists.
            var aliasList = new List<GameDataStore.FxAliasRow>
            {
                new("virtual_test_stat_a", "virtual_test_stat_b", 2.0),
            };
            var condList = new List<GameDataStore.FxModifierRow>
            {
                new("accuracy_rating_+%_while_fortified_test", 0, 1.0, """[{"if":"state","is":"while_fortified"}]""", "accuracy_rating_+%"),
            };

            using var _1 = GameData.AddFxTableOverlay("LeagueA", aliases: aliasList);
            using var _2 = StatConditions.AddOverlay("LeagueA", condList);

            // Major #9: post-registration caller list mutation must not affect overlays.
            aliasList.Clear();
            condList.Clear();

            Assert.True(GameData.HasFxOverlays);
            Assert.True(StatConditions.HasOverlays);

            // Critical #3: LeagueRank owner visible in LeagueA, excluded in LeagueB AND excluded when league is null.
            Assert.Contains(GameData.FxAliasesFor(leagueA), r => r.Stat == "virtual_test_stat_a");
            Assert.DoesNotContain(GameData.FxAliasesFor(leagueB), r => r.Stat == "virtual_test_stat_a");
            Assert.DoesNotContain(GameData.FxAliasesFor(null), r => r.Stat == "virtual_test_stat_a");

            Assert.True(GameData.AppliesToOwner("LeagueA", leagueA));
            Assert.False(GameData.AppliesToOwner("LeagueA", leagueB));
            Assert.False(GameData.AppliesToOwner("LeagueA", null));

            // Also verify StatConditions league isolation when league is null vs LeagueA.
            Program.ViewOf.Value = null;
            Program.ActingPlayer.Value = null;
            Assert.Equal(StatConditions.State.NotModelled,
                StatConditions.Of("accuracy_rating_+%_while_fortified_test",
                    new StatConditions.Subject(Flags: new Dictionary<string, bool> { ["_while_fortified"] = true })));

            // ItemLeagueScope activates when FxOverlays or StatConditions overlays are active.
            var player = new Player(new AreaLayout(1, "LeagueTest", 64, 64, 0, 0, null, []), 1, 1)
            {
                LeagueModule = leagueA,
            };
            using (new GameEvents.ItemLeagueScope(player))
            {
                Assert.Same(player, Program.ActingPlayer.Value);
                Assert.Equal(StatConditions.State.Holds,
                    StatConditions.Of("accuracy_rating_+%_while_fortified_test",
                        new StatConditions.Subject(Flags: new Dictionary<string, bool> { ["_while_fortified"] = true })));
            }
            Assert.Null(Program.ActingPlayer.Value);

            // Major #8: Malformed overlay row preserves the valid base world.db entry instead of overwriting with null condition.
            var condBefore = StatConditions.Of("accuracy_rating_+%_if_enemy_not_killed_recently",
                new StatConditions.Subject(Recent: new HashSet<string>(StringComparer.Ordinal)));
            Assert.Equal(StatConditions.State.Holds, condBefore);

            using (StatConditions.AddOverlay([
                new GameDataStore.FxModifierRow("accuracy_rating_+%_if_enemy_not_killed_recently", 0, 1.0,
                    "{not-valid-json", "base_dexterity"),
                new GameDataStore.FxModifierRow("accuracy_rating_+%_if_enemy_not_killed_recently", 1, double.NaN,
                    """[{"if":"state","is":"while_fortified"}]""", "base_strength"),
            ]))
            {
                Assert.Equal(StatConditions.State.Holds, StatConditions.Of("accuracy_rating_+%_if_enemy_not_killed_recently",
                    new StatConditions.Subject(Recent: new HashSet<string>(StringComparer.Ordinal))));
                Assert.Equal(["accuracy_rating_+%"], StatConditions.FoldAll(
                    "accuracy_rating_+%_if_enemy_not_killed_recently", _ => true));
            }

            // Non-finite scale in AddFxTableOverlay is rejected immediately.
            Assert.Throws<ArgumentException>(() => GameData.AddFxTableOverlay(
                aliases: [new("a", "b", double.NaN)]));

            // Major #8: Bad world.db fx_modifiers row on /reload rolls back atomically, keeping previous valid snapshot intact.
            int revBeforeBadReload = GameData.Current.Revision;
            using (var raw = new SqliteConnection($"Data Source={worldDb}"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "INSERT INTO fx_modifiers (stat, ord, quantity, how, scale, conditions, target, enabled, checked, counts_as) VALUES ('bad_reload_stat', 0, 'x', 'flat', 1, '{bad_json', 'self', 1, 1, 'x');";
                cmd.ExecuteNonQuery();
            }
            Assert.ThrowsAny<Exception>(() => GameData.Reload("bad-test"));
            Assert.Equal(revBeforeBadReload, GameData.Current.Revision);

            // Critical #4: GameData.Close() clears both GameData and StatConditions overlays and resets HasOverlays flags.
            GameData.Close();
            Assert.False(GameData.HasFxOverlays);
            Assert.False(StatConditions.HasOverlays);
            Assert.Empty(GameData.FxAliasesFor(leagueA));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    // ---- Local Client + Game Module Integration Tests (Criticals #1-#5, Majors #6, #10, #11) ----

    [LocalGameClientFact]
    public void Game_module_parity_SQL_dedup_players_area_charges_local_rows_and_cache_invalidation()
    {
        EnsureLocalGameLoaded(out var gameAsm, out var gameType);

        // Critical #1, #5 & Major #6, #11: Verify pending SQL rows are cleanly deduplicated and absent.
        var snapshot = GameData.Current;
        Assert.DoesNotContain(snapshot.FxAuraEffects, r => r.Family == "TempestShield");
        Assert.DoesNotContain(snapshot.FxPerAttribute, r => r.Stat is "accuracy_rating_+_per_2_dexterity" or "area_damage_+%_per_12_strength");
        Assert.DoesNotContain(snapshot.FxModifiers, r => r.Stat is
            "armour_and_evasion_rating_+_while_fortified"
            or "energy_shield_delay_during_flask_effect_-%"
            or "stun_threshold_reduction_+%_while_using_flask"
            or "local_chance_to_bleed_%_while_you_do_not_have_avatar_of_fire"
            or "local_energy_shield_regeneration_per_minute_%_if_crit_recently"
            or "local_life_gain_per_target_while_leeching"
            or "you_and_nearby_allies_life_regeneration_rate_per_minute_%_if_have_blocked_recently");
        Assert.DoesNotContain(snapshot.FxModifiers, r => r.Stat.StartsWith("enchantment_boots_", StringComparison.Ordinal));
        Assert.DoesNotContain(snapshot.FxAreaPlayerStats, r => r.Stat == "map_players_movement_skills_cooldown_speed_+%");

        // Critical #1: TempestShield scaling uses decimal.Truncate once (not 2x, not AwayFromZero).
        var scaledTempest = gameType.GetMethod("ScaledTempestShieldSpellBlockPct",
            BindingFlags.Public | BindingFlags.Static, [typeof(int), typeof(IReadOnlyDictionary<uint, int>)])!;
        var tempestStats = new Dictionary<uint, int> { [Stat.TempestShieldBuffEffectPlusPct] = 15 };
        // 25 * 115 / 100 = 28.75 -> Truncate = 28 (AwayFromZero would be 29; 2x would be 32/33).
        Assert.Equal(28, (int)scaledTempest.Invoke(null, [25, tempestStats])!);

        // Critical #2: players_area map mods (Blood Magic keystone, resistances, Onslaught speeds, Chaos DoT degen).
        using var wire = new CaptureWire();
        var layout = new AreaLayout(AreaLayouts.LioneyesWatch, "1_1_town", 64, 64, 32, 32, (_, _) => true, []);
        var instance = new InstanceState();
        var player = new Player(layout, 1, 1)
        {
            Instance = instance,
            Connection = { Session = new("fx-area-test", wire.Stream, wire.ServerCiphers) },
            LeagueModule = new LeagueRuntime(new AccountLeague("fx-area-test", "Standard", false, false), new HashSet<string>(["Game"])),
        };
        player.Character.Experience = CharacterStats.ExperienceFor(80);
        player.Character.ClassRow = 0;

        var buildPools = gameType.GetMethod("BuildPoolsFor", BindingFlags.Public | BindingFlags.Static)!;
        var plainPools = (CharacterStats.Pools)buildPools.Invoke(null, [player, 80])!;
        Assert.True(plainPools.Mana > 0, "baseline character should have Mana before Blood Magic map mod");

        var mods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapPlayerHasBloodMagicKeystone] = 1,
            [Stat.MapPlayersResistAllPct] = -25,
            [Stat.MapPlayerBaseChaosDamageTakenPerMinute] = 6000,
        });
        instance.OpenedWith(new MapDevice.Run("fx-area-test", new MapDevice.MapArea(layout.Hash, layout.Id, "Fx Test Map", 16), mods));

        var bmPools = (CharacterStats.Pools)buildPools.Invoke(null, [player, 80])!;
        Assert.Equal(0u, bmPools.Mana);
        Assert.True(bmPools.Life > plainPools.Life, "map_player_has_blood_magic_keystone must apply +10% more Life during BuildPoolsFor");
        Assert.Equal(plainPools.FireResistance - 25, bmPools.FireResistance);
        Assert.Equal(plainPools.ColdResistance - 25, bmPools.ColdResistance);
        Assert.Equal(plainPools.LightningResistance - 25, bmPools.LightningResistance);
        Assert.Equal(plainPools.ChaosResistance - 25, bmPools.ChaosResistance);

        var fxAreaStat = gameType.GetMethod("FxAreaPlayerStat", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(6000, (int)fxAreaStat.Invoke(null, [mods, Stat.BaseChaosDamageTakenPerMinute, null])!);

        // Verify ApplyGroundDegenOverTime drains player life from map_player_base_chaos_damage_taken_per_minute.
        player.Pools = bmPools;
        player.PlayerLife = bmPools.Life;
        var applyGround = gameType.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .First(m => m.Name == "ApplyGroundDegenOverTime" && m.GetParameters().Length == 15);
        var windowType = applyGround.GetParameters()[5].ParameterType;
        object? zeroWindow = Activator.CreateInstance(windowType);
        object?[] args = [player, 0.0, 1.0, 1.0, 1.0, zeroWindow, false, new Func<uint, int>(_ => 0),
            0.0, 0.0, 0.0, 0.0, 0.0, new Dictionary<uint, int>(), zeroWindow];
        int lifeLost = (int)applyGround.Invoke(null, args)!;
        Assert.True(lifeLost > 0, "map_player_base_chaos_damage_taken_per_minute must deal Chaos DoT over time");

        // Verify map_player_attack_cast_and_movement_speed_+%_during_onslaught projects into pools when Onslaught is active.
        var onslaughtMods = new MapMods(new Dictionary<uint, int>
        {
            [Stat.MapPlayerAttackCastAndMovementSpeedPlusPctDuringOnslaught] = 35,
        });
        var onslaughtInstance = new InstanceState();
        var onslaughtPlayer = new Player(layout, 2, 1)
        {
            Instance = onslaughtInstance,
            Connection = { Session = new("fx-onslaught-test", wire.Stream, wire.ServerCiphers) },
            LeagueModule = player.LeagueModule,
        };
        onslaughtPlayer.Character.Experience = CharacterStats.ExperienceFor(80);
        onslaughtPlayer.PlayerLife = 1000;
        var killOnslaught = gameType.GetMethod("KillOnslaughtOf", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!;
        object? tracker = killOnslaught.Invoke(null, [onslaughtPlayer]);
        tracker!.GetType().GetMethod("Gain")!.Invoke(tracker, [0.0, 10.0]);
        var onslaughtNoMapPools = (CharacterStats.Pools)buildPools.Invoke(null, [onslaughtPlayer, 80])!;
        onslaughtInstance.OpenedWith(new MapDevice.Run("fx-onslaught-test", new MapDevice.MapArea(layout.Hash, layout.Id, "Fx Onslaught", 16), onslaughtMods));
        var onslaughtWithMapPools = (CharacterStats.Pools)buildPools.Invoke(null, [onslaughtPlayer, 80])!;
        Assert.Equal(onslaughtNoMapPools.MovementVelocityPct + 35, onslaughtWithMapPools.MovementVelocityPct);
        Assert.Equal((onslaughtNoMapPools.AttackSpeedIncreasedPct ?? 0) + 35, onslaughtWithMapPools.AttackSpeedIncreasedPct);

        // Major #10: ChargeConditionFlags.AtMinimum with countsAsMaximum (Ralakesh) and min > max.
        var setChargeFlags = gameType.GetMethod("SetChargeConditionFlags", BindingFlags.NonPublic | BindingFlags.Static)!;
        var chargeFlags = new Dictionary<string, bool>(StringComparer.Ordinal);
        // Ralakesh: effective=0, min=0, max=3, countsAsMaximum=true -> AtMaximum=true, AtMinimum=false.
        setChargeFlags.Invoke(null, [chargeFlags, ChargeType.Endurance, 0, 3, false, true, true, 0]);
        Assert.True(chargeFlags["_while_at_maximum_endurance_charges"]);
        Assert.False(chargeFlags["_while_at_minimum_endurance_charges"]);
        // min=4 > max=3, effective=3, countsAsMaximum=false -> clampedMin=3 -> AtMinimum=true.
        setChargeFlags.Invoke(null, [chargeFlags, ChargeType.Frenzy, 3, 3, false, true, false, 4]);
        Assert.True(chargeFlags["_while_at_minimum_frenzy_charges"]);
        // converted=true, countsAsMaximum=false -> AtMinimum=false.
        setChargeFlags.Invoke(null, [chargeFlags, ChargeType.Power, 0, 3, true, true, false, 0]);
        Assert.False(chargeFlags["_while_at_minimum_power_charges"]);

        // Major #11: ItemLocalRows matches worn items by ReferenceEquals (two value-equal rings where only one is active).
        var itemMods = Program.Items.Mods;
        var leftRingMod = itemMods.All.FirstOrDefault(m => m.Stats.Any(s => s.Name == "local_left_ring_slot_energy_shield"));
        Assert.NotNull(leftRingMod);
        uint ringType = Program.Items.Find("Iron Ring")?.Hash ?? 1u;
        var ringItemA = new Item(ringType, [], 0)
        {
            Mods = [new ItemMod(ModSection.Explicit, leftRingMod.Hash, [100])],
        };
        var ringItemB = ringItemA with { };
        Assert.Equal(ringItemA, ringItemB); // confirm record value equality!
        Assert.False(ReferenceEquals(ringItemA, ringItemB));

        var equipment = new List<(byte Row, InventoryItem Item)>
        {
            (PlayerInventories.Ring1, new(1, 0, 0, ringItemA)),
            (PlayerInventories.Ring2, new(2, 0, 0, ringItemB)),
        };
        var applyLocal = gameType.GetMethod("ApplyItemLocalRows", BindingFlags.NonPublic | BindingFlags.Static)!;
        var outStats = new Dictionary<uint, int>();
        // Only ringItemB is in active; ringItemA must NOT match via value equality.
        applyLocal.Invoke(null, [equipment, new HashSet<uint>(), new Item[] { ringItemB }, itemMods, outStats, null]);
        Assert.Equal(0, outStats.GetValueOrDefault(Stat.BaseMaximumEnergyShield));

        // Now include ringItemA (Ring1 = left ring) in active -> projects onto BaseMaximumEnergyShield.
        applyLocal.Invoke(null, [equipment, new HashSet<uint>(), new Item[] { ringItemA }, itemMods, outStats, null]);
        Assert.Equal(100, outStats.GetValueOrDefault(Stat.BaseMaximumEnergyShield));

        // Critical #4: StatSourcesCache invalidates when StatConditions.TableRevision changes.
        var charSources = gameType.GetMethod("CharacterStatSources", BindingFlags.Public | BindingFlags.Static)!;
        var getCache = gameAsm.GetTypes()
            .Select(t => t.GetMethod("get_StatSourcesCache", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(Player)]))
            .First(m => m is not null)!;
        _ = charSources.Invoke(null, [player, null, null]);
        object? cache1 = getCache.Invoke(null, [player]);
        Assert.NotNull(cache1);

        using (StatConditions.AddOverlay([
            new GameDataStore.FxModifierRow("accuracy_rating_+%_cache_invalidation_probe", 0, 1.0,
                """[{"if":"state","is":"while_fortified"}]""", "accuracy_rating_+%"),
        ]))
        {
            _ = charSources.Invoke(null, [player, null, null]);
            object? cache2 = getCache.Invoke(null, [player]);
            Assert.NotNull(cache2);
            Assert.False(ReferenceEquals(cache1, cache2), "StatSourcesCache must rebuild when StatConditions.TableRevision changes");
        }
    }

    static ModHost? _modulesHost;

    void EnsureLocalGameLoaded(out Assembly gameAsm, out Type gameType)
    {
        if (_modulesHost is null)
        {
            ClientTables.LoadAll();
            string worldDb = TempDbPath("local-game");
            GameData.Open(worldDb);
            WorldLoader.Load();
            _modulesHost = new ModHost(Path.Combine(TestEnvironment.Repository, "Modules"), _ => { }, modules: true)
            {
                Wanted = () => new HashSet<string>(["Game"]),
            };
            _modulesHost.Start(watch: false);
            Assert.True(_modulesHost.IsLoaded("Game"));
        }
        else if (GameData.Store is null)
        {
            GameData.Open(TempDbPath("local-game-reopen"));
        }

        gameType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("Game"))
            .FirstOrDefault(t => t is not null)
            ?? throw new InvalidOperationException("Game type not loaded");
        gameAsm = gameType.Assembly;
    }
}
