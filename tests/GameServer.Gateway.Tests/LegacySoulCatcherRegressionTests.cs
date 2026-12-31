using System.Reflection;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class LegacySoulCatcherRegressionTests(LegacySoulCatcherRegressionTests.Fixture fixture)
    : IClassFixture<LegacySoulCatcherRegressionTests.Fixture>
{
    public sealed class Fixture : IDisposable
    {
        public readonly string DbPath;
        public readonly ModHost? ModuleHost;
        public readonly Type GameType;

        public Fixture()
        {
            SqlUpdater.Update(ClientTables.DefaultPath, "client", log: _ => { });
            DbPath = Path.Combine(Path.GetTempPath(), $"localexile-soulcatcher-{Guid.NewGuid():N}.db");
            try
            {
                GameData.Open(DbPath);
                ClientTables.LoadAll();
                if (Program.Stats is { Names.Count: 0 }) Program.Stats = new();
                WorldLoader.Load();
                ModuleHost = new ModHost("Modules", _ => { }, modules: true)
                {
                    Wanted = () => new HashSet<string>(["Game"])
                };
                ModuleHost.Start(watch: false);
                var status = Assert.Single(ModuleHost.Mods(), m => m.Id == "Game");
                Assert.True(status.Error is null, $"Game module failed to load: {status.Error}");
                GameType = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("Game", throwOnError: false))
                    .LastOrDefault(t => t is not null
                        && t.GetMethod("RefreshVaalSouls", BindingFlags.Public | BindingFlags.Static) is not null)
                    ?? throw new InvalidOperationException("Loaded Game module type not found.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                ModuleHost?.Dispose();
            }
            finally
            {
                GameData.Close();
                foreach (string suffix in new[] { "", "-wal", "-shm" })
                {
                    string path = DbPath + suffix;
                    if (!File.Exists(path)) continue;
                    try { File.Delete(path); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }

    static Player NewPlayer(string name)
    {
        var player = new Player(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1);
        player.Character.ClassRow = 1;
        player.Pools = player.Pools with { Level = 70 };
        return player;
    }

    [Fact]
    public void RefreshVaalSouls_freshStats_preserves_capacity_on_same_frame_onlyWhenChanged()
    {
        var game = fixture.GameType;
        var skillsFor = game.GetMethod("SkillsFor", BindingFlags.Public | BindingFlags.Static)!;
        var refresh = game.GetMethod("RefreshVaalSouls", BindingFlags.NonPublic | BindingFlags.Static,
            [typeof(Player), typeof(bool), typeof(bool)])!;
        var refreshPublic = game.GetMethod("RefreshVaalSouls", BindingFlags.Public | BindingFlags.Static,
            [typeof(Player)])!;
        var markStats = game.GetMethod("MarkPlayerStats", BindingFlags.Public | BindingFlags.Static)!;
        var stepEnum = game.GetNestedType("PlayerStatStep", BindingFlags.Public | BindingFlags.NonPublic)
            ?? game.Assembly.GetType("PlayerStatStep")!;
        var utilityFlasksStep = Enum.Parse(stepEnum, "UtilityFlasks");
        var frameStatsField = game.GetField("FrameStatsOf", BindingFlags.NonPublic | BindingFlags.Static)!;
        var frameStatsMap = frameStatsField.GetValue(null)!;
        var frameStatsType = game.GetNestedType("FrameStats", BindingFlags.NonPublic)!;

        var player = NewPlayer("SoulCatcherFresh");
        var skills = (SkillCatalog)skillsFor.Invoke(null, [player])!;
        int effectRow = skills.EffectRow("VaalFireball");
        Assert.True(effectRow >= 0, "Expected VaalFireball in SkillCatalog.");
        var budgetDef = skills.VaalBudget(effectRow, 1)
            ?? throw new InvalidOperationException("Expected VaalFireball budget definition.");

        // Attach a real frame graph whose Values dictionary has NO Soul Catcher reduction (0%).
        var frame = Activator.CreateInstance(frameStatsType)!;
        var graph = (StatGraph)game.GetMethod("PlayerStatGraph", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [player, frame])!;
        frameStatsType.GetField("ByFrame")!.SetValue(frame, true);
        frameStatsType.GetField("Graph")!.SetValue(frame, graph);
        frameStatsMap.GetType().GetMethod("AddOrUpdate")!.Invoke(frameStatsMap, [player, frame]);

        var itemsFor = game.GetMethod("ItemsFor", BindingFlags.Public | BindingFlags.Static)!;
        var itemsOf = game.GetMethod("ItemsOf", BindingFlags.Public | BindingFlags.Static)!;
        var itemCatalog = (ItemCatalog)itemsFor.Invoke(null, [player])!;
        var wandType = itemCatalog.ById("Metadata/Items/Weapons/OneHandWeapons/Wands/Wand1")
            ?? throw new InvalidOperationException("Expected Driftwood Wand base type.");
        var gemType = itemCatalog.ById("Metadata/Items/Gems/SkillGemVaalFireball")
            ?? throw new InvalidOperationException("Expected Vaal Fireball gem base type.");
        var gemItem = ItemCatalog.Create(gemType);
        var wandItem = ItemCatalog.Create(wandType, sockets: [new ItemSocket(SocketColour.Blue, gemItem)]);
        var inventory = (PlayerInventories)itemsOf.Invoke(null, [player])!;
        inventory.Add(PlayerInventories.Weapon1, 0, 0, wandItem);

        player.Character.Passives.Clear();

        // Step the graph once so RulePending starts false and graph.Values holds the 0% baseline.
        int utilityFlasksIndex = Convert.ToInt32(utilityFlasksStep);
        graph.Step();
        Assert.False(graph.RulePending(utilityFlasksIndex));

        // Start a legacy Soul Catcher effect reducing non-aura Vaal soul cost by 25%.
        var utility = new UtilityFlasks.Utility(0, 0, "unique_flask_soul_catcher", [], 4.0, 20, 40);
        var active = new UtilityFlasks.Active(
            ItemId: 9001,
            Slot: 0,
            Name: "Soul Catcher",
            Flask: utility,
            Buff: 1,
            ExtraBuff: null,
            Stats: [new UtilityFlasks.Source(
                "mod non_aura_vaal_skills_soul_requirement_+%",
                Stat.NonAuraVaalSkillsSoulRequirementPlusPct,
                -25)],
            Started: 0,
            Ends: 10)
        {
            LocalStats = new Dictionary<uint, int>
            {
                [Stat.LocalUniqueFlaskVaalSkillSoulCostPlusPctDuringFlaskEffect] = -25
            }
        };
        player.UtilityFlaskEffects.Start(active);

        // 1. Fresh refresh sees the active Soul Catcher (-25%) despite stale graph.Values (0%) and clean RulePending.
        Assert.False(graph.RulePending(utilityFlasksIndex));
        refresh.Invoke(null, [player, false, true]);
        var afterFresh = Assert.Single(player.VaalSouls.Read(),
            b => b.ActiveSkillsRow == budgetDef.ActiveSkillsRow);
        Assert.True(afterFresh.Capacity < (uint)(budgetDef.BaseCost * budgetDef.StoredUses),
            $"Expected reduced capacity (< {budgetDef.BaseCost * budgetDef.StoredUses}), got {afterFresh.Capacity}.");

        // 2. Same-frame onlyWhenChanged refresh must keep the fresh capacity, NOT revert to stale graph.Values.
        refresh.Invoke(null, [player, true, false]);
        var afterSameFrame = Assert.Single(player.VaalSouls.Read(),
            b => b.ActiveSkillsRow == budgetDef.ActiveSkillsRow);
        Assert.Equal(afterFresh.Capacity, afterSameFrame.Capacity);

        // 3. Same-frame RefreshVaalSouls(player) with UtilityFlasks pending must also keep the fresh capacity.
        Assert.False(graph.RulePending(utilityFlasksIndex));
        markStats.Invoke(null, [player, utilityFlasksStep]);
        Assert.True(graph.RulePending(utilityFlasksIndex));
        refreshPublic.Invoke(null, [player]);
        var afterPublic = Assert.Single(player.VaalSouls.Read(),
            b => b.ActiveSkillsRow == budgetDef.ActiveSkillsRow);
        Assert.Equal(afterFresh.Capacity, afterPublic.Capacity);
    }

    [Fact]
    public void EndUtilityFlaskLocked_preserves_PendingVaalSoulsPublish_across_AdvanceUtilityFlaskVaalSoulsLocked()
    {
        var game = fixture.GameType;
        var endLocked = game.GetMethod("EndUtilityFlaskLocked", BindingFlags.NonPublic | BindingFlags.Static)!;
        var advance = game.GetMethod("AdvanceUtilityFlaskVaalSoulsLocked",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var consume = game.GetMethod("ConsumePendingFlaskVaalSouls", BindingFlags.NonPublic | BindingFlags.Static)!;
        var automation = game.GetMethod("Automation", BindingFlags.NonPublic | BindingFlags.Static)!;

        var player = NewPlayer("SoulCatcherExpiry");
        var state = automation.Invoke(null, [player])!;
        var utility = new UtilityFlasks.Utility(0, 0, "unique_flask_soul_catcher", [], 4.0, 20, 40);
        var active = new UtilityFlasks.Active(
            ItemId: 9002,
            Slot: 0,
            Name: "Soul Catcher",
            Flask: utility,
            Buff: 1,
            ExtraBuff: null,
            Stats: [],
            Started: 0,
            Ends: 4)
        {
            LocalStats = new Dictionary<uint, int>
            {
                [Stat.LocalUniqueFlaskVaalSkillSoulCostPlusPctDuringFlaskEffect] = -25
            }
        };

        endLocked.Invoke(null, [player, state, active, 4.0, "Ward broke", false]);
        object?[] args = [player, 4.0, (Func<UtilityFlasks.Active, bool>)(_ => false), false];
        advance.Invoke(null, args);

        Assert.True((bool)consume.Invoke(null, [player])!,
            "Expected PendingVaalSoulsPublish to survive AdvanceUtilityFlaskVaalSoulsLocked.");
    }
}
