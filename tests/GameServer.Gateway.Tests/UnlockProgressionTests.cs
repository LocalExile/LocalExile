using System.Reflection;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modules.Atlas;
using GameServer.Storage;
using Xunit;

namespace GameServer.Gateway.Tests;

/// <summary>
/// End-to-end verification of retail fresh-account progression locks and unlock paths:
/// Scion account unlock, global flag cleanup, Act 2 hideout claim &amp; account-wide hideout persistence,
/// clickable crafting recipe unlock coverage, 5th/6th Map Device slot milestones, Hideout NPC gating,
/// Act 6 per-league Currency Exchange gating, and legacy pre-PR save backfill.
/// </summary>
public sealed class UnlockProgressionTests : IDisposable
{
    readonly IGameLogic? _previousLogic = Program.GameLogicOrNull;

    public UnlockProgressionTests() => Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

    public void Dispose()
    {
        Program.SetGameLogic(_previousLogic!);
        TestEnvironment.ReleaseOwnSaves();
    }

    static Player MakePlayer(string account, string name, string league = "Standard", string areaId = "1_1_town")
    {
        ushort hash = AreaTransitionCatalog.HashOf(areaId) ?? AreaLayouts.LioneyesWatch;
        var layout = new AreaLayout(hash, areaId, 100, 100, 50, 50, null, []);
        return new Player(layout, 1, 1)
        {
            Character =
            {
                Account = account,
                Name = name,
                League = league,
            },
        };
    }

    [Fact]
    public void Fresh_account_locks_hubs_hideouts_recipes_map_slots_exchange_npcs_and_scion_until_earned()
    {
        TestEnvironment.OpenOwnSaves("unlock-prog-fresh");

        // 1. Fresh account: Scion locked in AccountService and LoginResult Flags0 bit 0; freeing unlocks account-wide.
        var accounts = new AccountService(new JsonAccountStore());
        var acc = accounts.Register("freshprog", "secret").Value!;
        Assert.False(accounts.IsScionUnlocked(acc.Id));
        Assert.Equal(AuthError.InvalidClass, accounts.CreateCharacter(acc.Id, "BlockedScion", CharacterClass.Scion).Error);

        var loginReq = new AccountLogin(2, "freshprog", new byte[32], AccountService.ClientPasswordDigest("secret"), new byte[32], false, false, 0x40, 0);
        var sessionBefore = new LoginServerSession(accounts);
        var resultBefore = Assert.Single(sessionBefore.Handle(loginReq).OfType<LoginResult>());
        Assert.Equal(0, resultBefore.Flags0 & 0x01);

        Assert.True(accounts.UnlockScion(acc.Id));
        Assert.True(accounts.IsScionUnlocked(acc.Id));
        Assert.True(accounts.CreateCharacter(acc.Id, "FreedScion", CharacterClass.Scion).Ok);

        var sessionAfter = new LoginServerSession(accounts);
        var resultAfter = Assert.Single(sessionAfter.Handle(loginReq).OfType<LoginResult>());
        Assert.NotEqual(0, resultAfter.Flags0 & 0x01);

        // 2. Fresh character starts with zero QuestFlags and zero LeagueQuestFlags (no World Panel pins, recipes, or map slots).
        var player = MakePlayer("FreshAcc", "FreshChar", "Standard", "1_1_town");
        Assert.Empty(Quests.EveryCharacter);
        Assert.Empty(Quests.League.WorldPanelPins);
        Assert.Empty(Quests.League.EveryCharacter);
        Assert.Empty(player.Character.QuestFlags);
        Assert.Empty(player.Character.LeagueQuestFlags);

        // 3. Hideout locked on fresh account; unlocking Forest Hideout unlocks account-wide across leagues while keeping other gameplay hideouts locked.
        Assert.False(Game.HasPersonalHideout(player));
        Assert.Null(Game.HomeHideout(player));
        Assert.Empty(Game.AccountCampaignHideoutRows(player));
        Assert.Empty(Game.AccountSelectableHideoutRows(player));

        var forest = HideoutCatalog.ByAreaId("HideoutForest")!;
        var otherGameplay = HideoutCatalog.Hideouts.First(h => !HideoutCatalog.IsMtx(h.Row) && h.AreaId != forest.AreaId);
        Assert.False(Game.AccountCanSelectHideout(player, forest));
        Assert.False(Game.AccountCanSelectHideout(player, otherGameplay));

        Assert.True(Game.UnlockAccountHideout(player, forest.AreaId));
        Assert.Equal(forest.AreaId, Game.CreateAccountHideout(player, forest.AreaId));
        Assert.True(Game.HasPersonalHideout(player));
        Assert.Equal(forest.AreaId, Game.HomeHideout(player)?.AreaId);
        Assert.Contains(forest.Row, Game.AccountCampaignHideoutRows(player));
        Assert.Contains((byte)forest.Row, Game.AccountSelectableHideoutRows(player));
        Assert.DoesNotContain((byte)otherGameplay.Row, Game.AccountSelectableHideoutRows(player));
        Assert.True(Game.AccountCanSelectHideout(player, forest));
        Assert.False(Game.AccountCanSelectHideout(player, otherGameplay));

        // A fresh character in a DIFFERENT league on the same account inherits the account-wide hideout unlock.
        var altLeagueChar = MakePlayer("FreshAcc", "AltLeagueChar", "SSF Standard", "1_1_town");
        Game.SyncAccountUnlocksAndBackfill(altLeagueChar, null);
        Assert.True(Game.HasPersonalHideout(altLeagueChar));
        Assert.Contains(Quests.League.HaveHideout, altLeagueChar.Character.LeagueQuestFlags);
        Assert.Contains(forest.Row, Game.AccountCampaignHideoutRows(altLeagueChar));

        // 4. Crafting recipes: all 130 distinct gated RecipeIds are covered by RecipeUnlockObjects (139 rows).
        var allGatedIds = Program.Bench.UnlockFlags.ToHashSet();
        var plaqueIds = Program.Bench.UnlockObjects.Select(o => o.RecipeId).ToHashSet();
        Assert.True(Program.Bench.UnlockObjects.Count >= 139);
        Assert.True(allGatedIds.IsSubsetOf(plaqueIds), "Every gated CraftingBenchOptions RecipeId must have a clickable RecipeUnlockObjects plaque.");

        // 5. Map Device 5th & 6th slots: 4 slots initially -> 5 slots after T17 Nightmare map -> 6 slots after Maven 10-way (LQF 983).
        AtlasFeature.ApplyTreeFlags(player);
        Assert.DoesNotContain(Quests.League.Unlocked5thMapDeviceSlot, player.Character.LeagueQuestFlags);
        Assert.DoesNotContain(Quests.League.Unlocked6thMapDeviceSlot, player.Character.LeagueQuestFlags);

        var inventories = Game.ItemsOf(player);
        var beachMapType = Program.Items.Find("Metadata/Items/Maps/MapKeyTier1")!;
        for (int i = 0; i < 6; i++)
            inventories.Put(PlayerInventories.MainInventory, new InventoryItem(inventories.NewItemId(), (byte)i, 0, ItemCatalog.Create(beachMapType)));
        var mainMaps = inventories.Items(PlayerInventories.MainInventory).ToList();
        for (int i = 0; i < 4; i++)
            Assert.NotNull(ItemMoves.MoveToMapDevice(inventories, mainMaps[i].Id, Game.ShapeOf, player));
        Assert.Null(ItemMoves.MoveToMapDevice(inventories, mainMaps[4].Id, Game.ShapeOf, player));

        var t17Node = AtlasProgress.Maps.First(m => m.IsNightmareMap);
        var atlasData = Program.WorldOf(Program.PlayerOf(player)).AccountData;
        Assert.True(AtlasProgress.Complete(atlasData, [t17Node]));
        AtlasFeature.ApplyTreeFlags(player);
        Assert.Contains(Quests.League.Unlocked5thMapDeviceSlot, player.Character.LeagueQuestFlags);
        Assert.DoesNotContain(Quests.League.Unlocked6thMapDeviceSlot, player.Character.LeagueQuestFlags);
        Assert.NotNull(ItemMoves.MoveToMapDevice(inventories, mainMaps[4].Id, Game.ShapeOf, player));
        Assert.Null(ItemMoves.MoveToMapDevice(inventories, mainMaps[5].Id, Game.ShapeOf, player));

        player.Character.LeagueQuestFlags.Add(983); // AtlasMavenFightComplete5 (Maven's Invitation: The Atlas)
        AtlasFeature.ApplyTreeFlags(player);
        Assert.Contains(Quests.League.Unlocked6thMapDeviceSlot, player.Character.LeagueQuestFlags);
        Assert.NotNull(ItemMoves.MoveToMapDevice(inventories, mainMaps[5].Id, Game.ShapeOf, player));

        // 6. Currency Exchange: locked in Act 1, unlocked per-league once Act 6 is reached.
        string exchDll = Path.GetFullPath(Path.Combine("Modules", "Core", "NPC", "CurrencyExchange", "bin", "currencyexchange.dll"));
        var exchAsm = Assembly.LoadFrom(exchDll);
        var isExchangeUnlocked = exchAsm.GetType("GameServer.Modules.CurrencyExchange.CurrencyExchangeModule")!
            .GetMethod("IsUnlocked", BindingFlags.Public | BindingFlags.Static)!;
        bool ExchangeUnlocked(Player p) => (bool)isExchangeUnlocked.Invoke(null, [p])!;

        var exchChar1 = MakePlayer("ExchAcc", "Act1Char", "Standard", "1_1_town");
        Assert.False(ExchangeUnlocked(exchChar1));
        var exchCharAct6 = MakePlayer("ExchAcc", "Act6Char", "Standard", "2_6_town");
        Assert.True(ExchangeUnlocked(exchCharAct6));
        // Same league alt now has Exchange unlocked; other league stays locked.
        Assert.True(ExchangeUnlocked(exchChar1));
        var exchOtherLeague = MakePlayer("ExchAcc", "OtherLeagueChar", "SSF Standard", "1_1_town");
        Assert.False(ExchangeUnlocked(exchOtherLeague));

        // 7. Hideout NPCs: Nessa removed; masters & utility NPCs require their retail LQFs.
        Assert.DoesNotContain(NpcCatalog.HideoutNpcs, p => p.Id.Contains("/Nessa", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Quests.League.DelveEncounterComplete, NpcCatalog.HideoutNpcs.Single(p => p.Id.EndsWith("/DelveMinerHideout")).RequiredLeagueFlag);
        Assert.Equal(Quests.League.KiracUnlocked, NpcCatalog.HideoutNpcs.Single(p => p.Id.EndsWith("/KiracHideout")).RequiredLeagueFlag);
        Assert.Equal(Quests.League.LillyHideoutUnlocked, NpcCatalog.HideoutNpcs.Single(p => p.Id.EndsWith("/LillyHideout")).RequiredLeagueFlag);
        Assert.Equal(Quests.League.EinharMissionComplete, NpcCatalog.HideoutNpcs.Single(p => p.Id.EndsWith("/EinharHideout")).RequiredLeagueFlag);
        Assert.Equal(Quests.League.VillageFaustusMet, NpcCatalog.HideoutNpcs.Single(p => p.Id.EndsWith("/VillageFaustusHideout")).RequiredLeagueFlag);
    }

    [Fact]
    public void Legacy_save_backfill_preserves_existing_progress_without_granting_fresh_accounts()
    {
        TestEnvironment.OpenOwnSaves("unlock-prog-backfill");

        // Fresh save: backfill grants zero hideouts and zero LQFs.
        var fresh = MakePlayer("BrandNewAcc", "BrandNewChar", "Standard", "1_1_town");
        Game.SyncAccountUnlocksAndBackfill(fresh, new CharacterSaves.Save([]));
        Assert.False(Game.HasPersonalHideout(fresh));
        Assert.Empty(fresh.Character.LeagueQuestFlags);

        // Legacy pre-PR save with SelectedHideout + a6q4-AreaCleared + Visited Menagerie/Delve + EndGameAvailable & Atlas points:
        // backfill restores the hideout unlock, LillyHideoutUnlocked, hub flags, and Map Device access.
        var legacy = MakePlayer("LegacyAcc", "LegacyChar", "Standard", "2_11_endgame_town");
        legacy.Character.QuestFlags.UnionWith(["a6q4-AreaCleared", Quests.EndGameAvailable]);
        legacy.Character.Visited.UnionWith([WaypointCatalog.MenagerieHub, WaypointCatalog.DelveHub]);
        var legacySave = new CharacterSaves.Save([])
        {
            SelectedHideout = "HideoutForest",
            AtlasPassivePoints = 5,
            QuestFlags = ["a6q4-AreaCleared", Quests.EndGameAvailable],
        };
        CharacterSaves.Write("LegacyChar", legacySave);
        Game.SyncAccountUnlocksAndBackfill(legacy, legacySave);
        Assert.True(Game.HasPersonalHideout(legacy));
        Assert.Contains(Quests.League.HaveHideout, legacy.Character.LeagueQuestFlags);
        Assert.Contains(Quests.League.LillyHideoutUnlocked, legacy.Character.LeagueQuestFlags);
        Assert.Contains(Quests.League.MenagerieUnlocked, legacy.Character.LeagueQuestFlags);
        Assert.Contains(Quests.League.NikoHaveMinedSulphite, legacy.Character.LeagueQuestFlags);
        Assert.Contains(Quests.League.UnlockedMapDevice, legacy.Character.LeagueQuestFlags);

        // Legacy progressed save that used default Lush Hideout without ever persisting SelectedHideout (null):
        // endgame + atlas points still backfills default HideoutForest and HaveHideout/UnlockedHideouts,
        // and preserves any legacy character-scoped HideoutPlacements and MonsterStatues.
        var defaultLegacy = MakePlayer("LegacyDefaultAcc", "LegacyDefaultChar", "Standard", "HideoutForest");
        defaultLegacy.Character.QuestFlags.Add(Quests.EndGameAvailable);
        var savedPlacement = new HideoutPlacement(240, 260, 1.5f);
        var savedStatue = new CharacterSaves.SavedMonsterStatue(250, 270, 0.5f, 1234);
        var defaultLegacySave = new CharacterSaves.Save([])
        {
            SelectedHideout = null,
            AtlasPassivePoints = 5,
            QuestFlags = [Quests.EndGameAvailable],
            HideoutPlacements = new() { ["HideoutForest"] = new() { ["waypoint"] = savedPlacement } },
            MonsterStatues = new() { ["HideoutForest"] = [savedStatue] },
        };
        CharacterSaves.Write("LegacyDefaultChar", defaultLegacySave);
        Game.SyncAccountUnlocksAndBackfill(defaultLegacy, defaultLegacySave);
        Assert.True(Game.HasPersonalHideout(defaultLegacy));
        Assert.Equal("HideoutForest", Game.HomeHideout(defaultLegacy)?.AreaId);
        Assert.Contains(Quests.League.UnlockedHideouts, defaultLegacy.Character.LeagueQuestFlags);
        Assert.Contains(Quests.League.HaveHideout, defaultLegacy.Character.LeagueQuestFlags);
        Assert.Contains(Quests.League.UnlockedHideouts, Game.PersonalStashOf(defaultLegacy).LeagueQuestFlags);
        Assert.Contains(Quests.League.HaveHideout, Game.PersonalStashOf(defaultLegacy).LeagueQuestFlags);
        Assert.Equal(savedPlacement, Game.SavedHideoutPlacements(defaultLegacy)?.GetValueOrDefault("waypoint"));
        Assert.Equal([savedStatue], Game.AccountMonsterStatues(defaultLegacy));
    }

    [GameFilesFact]
    public void Karui_Shores_recipe_plaque_uses_authored_CraftRecipeUnlockMarker_instead_of_waypoint_fallback()
    {
        var layout = AreaLayouts.For(AreaTransitionCatalog.HashOf("2_11_endgame_town")!.Value, 1);
        var entry = Assert.Single(Program.Bench.UnlockObjectsForArea("2_11_endgame_town"));
        var marker = Assert.Single(layout.Level!.RoomObjects,
            o => o.Type == "Metadata/MiscellaneousObjects/CraftRecipeUnlockMarker");
        string benchDll = Path.GetFullPath(Path.Combine("Modules", "Core", "Item", "Bench", "bin", "bench.dll"));
        var benchAsm = Assembly.LoadFrom(benchDll);
        var resolve = benchAsm.GetType("GameServer.Modules.CraftingBench.BenchFeature")!
            .GetMethod("ResolvePlaquePlacement", BindingFlags.NonPublic | BindingFlags.Static)!;
        var authored = layout.Level.RoomObjects
            .Where(o => o.Type.StartsWith("Metadata/Terrain/Missions/CraftingUnlocks/", StringComparison.OrdinalIgnoreCase)
                || o.Type == "Metadata/MiscellaneousObjects/CraftRecipeUnlockMarker")
            .ToList();
        var used = new HashSet<int>();
        var result = ((int X, int Y, float Rotation))resolve.Invoke(null,
            [layout, null, true, 0, entry.ObjectType, 3, authored, used])!;

        Assert.Equal((marker.X, marker.Y), (result.X, result.Y));
        Assert.NotEqual((layout.SpawnX + 8, layout.SpawnY), (result.X, result.Y));
    }
}
