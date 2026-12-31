using System.Reflection;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public sealed class LegacySoulCatcherRegressionTests
{
    static readonly object InitLock = new();
    static bool initialized;
    static Type? gameType;
    static ModHost? moduleHost;

    static Type EnsureGame()
    {
        lock (InitLock)
        {
            if (initialized && gameType is not null) return gameType;
            SqlUpdater.Update(ClientTables.DefaultPath, "client", log: _ => { });
            GameData.Open(Path.Combine(Path.GetTempPath(), $"localexile-soulcatcher-{Guid.NewGuid():N}.db"));
            ClientTables.LoadAll();
            WorldLoader.Load();
            moduleHost = new ModHost("Modules", _ => { }, modules: true)
            {
                Wanted = () => new HashSet<string>(["Game"])
            };
            moduleHost.Start(watch: false);
            var status = Assert.Single(moduleHost.Mods(), m => m.Id == "Game");
            Assert.True(status.Error is null, $"Game module failed to load: {status.Error}");
            gameType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("Game", throwOnError: false))
                .LastOrDefault(t => t is not null
                    && t.GetMethod("RefreshVaalSouls", BindingFlags.Public | BindingFlags.Static) is not null)
                ?? throw new InvalidOperationException("Loaded Game module type not found.");
            initialized = true;
            return gameType;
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
        var game = EnsureGame();
        var skillsFor = game.GetMethod("SkillsFor", BindingFlags.Public | BindingFlags.Static)!;
        var refresh = game.GetMethod("RefreshVaalSouls", BindingFlags.NonPublic | BindingFlags.Static,
            [typeof(Player), typeof(bool), typeof(bool)])!;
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

        // Give the character plenty of attributes so gem requirements are always met.
        player.Character.Passives.Clear();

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

        // 1. Fresh refresh sees the active Soul Catcher (-25%) despite stale graph.Values (0%).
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
    }

    [Fact]
    public void EndUtilityFlaskLocked_preserves_PendingVaalSoulsPublish_across_AdvanceUtilityFlaskVaalSoulsLocked()
    {
        var game = EnsureGame();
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
