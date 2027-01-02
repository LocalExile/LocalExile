using System.Collections;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

// The Vault pile's and Beyond's card sources, and a shared box daemon whose opener leaves.
public sealed partial class AreaRemovalRegressionTests
{
    // A run under The Paths Not Taken, and every card of the area both of its paths lead to.
    static (MapDevice.Run Map, string Source, HashSet<string> Cards) TwoPathsMap(Dictionary<uint, int> stats)
    {
        // Strand's own cards are the largest share of the draws among the areas, so a few hundred draws show one.
        const string source = "MapWorldsStrand";
        var cards = DropDataProvider.Default.Current.CardSources.Values
            .Where(r => r.SourceKind == "area" && r.SourceId == source).Select(r => r.CardId).ToHashSet();
        stats[Stat.MapDivinationCardsInAreaAreFromTwoDifferentAreas] = 1;
        var area = new MapDevice.MapArea(1, "RemovalCheck", "RemovalCheck", 16) { Level = 83 };
        return (new("first", area, new MapMods(stats)), source, cards);
    }

    // The two areas are rolled once per instance: both are set to the source here.
    static void SetPaths(InstanceState instance, string source)
    {
        var mechanics = ModuleType("AtlasKeystoneMechanics");
        var pair = Activator.CreateInstance(mechanics.GetNestedType("PathsNotTakenPair", Any)!, Any, null,
            [source, source], null)!;
        var table = mechanics.GetField("PathsNotTakenByInstance", Any)!.GetValue(null)!;
        table.GetType().GetMethod("AddOrUpdate")!.Invoke(table, [instance, pair]);
    }

    [Fact]
    public async Task Vault_treasure_pile_cards_come_from_the_paths_not_taken()
    {
        var (map, source, cards) = TwoPathsMap([]);
        using var scene = new Scene(second: false, map: map);
        SetPaths(scene.Instance, source);
        scene.FirstWire.Drain(); // many piles' items are shown: the socket must be read
        var items = (ItemCatalog)Method("Game", "ItemsFor").Invoke(null, [scene.First])!;
        var type = ModuleType("MapVaultMechanism").GetNestedType("PlacedObj", Any)!;
        var pile = Activator.CreateInstance(type, nonPublic: true)!;
        type.GetField("X")!.SetValue(pile, 100);
        type.GetField("Y")!.SetValue(pile, 100);
        var drop = Method("MapVaultMechanism", "DropTreasurePileLoot");
        var ground = (IDictionary)Field(scene.Instance.Ground, "_items");
        var seen = new HashSet<object>();
        bool found = false;

        for (int i = 0; i < 60_000 && !found; i++)
        {
            await (Task)drop.Invoke(null, [scene.First, pile])!;
            foreach (object id in ground.Keys)
            {
                if (!seen.Add(id)) continue;
                var shown = items.ByHash(((WorldItemObject)ground[id]!).Item.TypeHash)!;
                found |= cards.Contains(shown.Id) || cards.Contains(shown.Name);
            }
        }

        Assert.True(found);
    }

    [Fact]
    public void Beyond_demon_cards_come_from_the_paths_not_taken()
    {
        var (map, source, cards) = TwoPathsMap(new()
        {
            [Stat.MapBeyondDivinationCardQuantityPlusPctFinalFromDemonFaction] = 1_000_000,
        });
        using var scene = new Scene(second: false, map: map);
        SetPaths(scene.Instance, source);
        var catalog = (MonsterCatalog)ModuleType("Game").GetField("Monsters", Any)!.GetValue(null)!;
        var prefix = (string)ModuleType("BeyondCatalog").GetField("MonsterPrefix", Any)!.GetValue(null)!;
        string demon = ClientTables.Table("MonsterVarieties").Select(row => row.TextOrNull("Id"))
            .First(id => id is not null && id.StartsWith(prefix, StringComparison.Ordinal)
                && id.Contains("/DemonFaction/", StringComparison.Ordinal) && catalog.Find(id) is not null)!;
        var drops = Method("MapBeyond", "Drops");

        var items = (ItemCatalog)Method("Game", "ItemsFor").Invoke(null, [scene.First])!;

        Assert.Contains(Enumerable.Range(0, 20_000), _ =>
        {
            var roll = new DropRoll(scene.First,
                new(demon, "demon", 83, MonsterRarity.Rare, 100, 100));
            drops.Invoke(null, [roll]);
            return roll.Made.Select(item => items.ByHash(item.TypeHash)!)
                .Any(shown => cards.Contains(shown.Id) || cards.Contains(shown.Name));
        });
    }

    [Fact]
    public async Task Shared_corpse_explosion_is_registered_when_the_opener_leaves_as_its_cast_ends()
    {
        var clock = new System.Diagnostics.Stopwatch();
        Scene? made = null;
        // The daemon's show starts the cast; the write that ends it comes a second later, and the opener leaves in it.
        using var scene = made = new Scene(second: false, beforeWrite: () =>
        {
            if (!clock.IsRunning) clock.Start();
            else if (clock.ElapsedMilliseconds > 500) made!.First.LeavingArea = true;
            return Task.CompletedTask;
        });
        var player = scene.First;
        var corpse = Body(EnemyId, 101);
        corpse.Dead = true;
        player.Area.Monsters[EnemyId] = corpse;

        var strongboxes = ModuleType("MapStrongboxes");
        var boxType = strongboxes.GetNestedType("Box", Any)!;
        var box = InvokeWithDefaults(boxType.GetConstructors().Single(c => c.GetParameters().Length > 1),
            AllyId, 0, 100, 100, "test", 1, 0)!;
        var area = Activator.CreateInstance(strongboxes.GetNestedType("Area", Any)!, nonPublic: true)!;
        var boxes = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(boxType))!;
        boxes.Add(box);
        area.GetType().GetField("Boxes")!.SetValue(area, boxes);

        var run = (Task)strongboxes.GetMethod("Run", Any)!.Invoke(null,
            [player, area, box, "test", "Metadata/Monsters/Daemon/DaemonElderUnstableDoomCirclesSmall",
                "StrongboxCorpseExplode", 1, null])!;
        await run.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(player.LeavingArea, "the opener must have left as the cast ended");
        Assert.True(((IDictionary)Field(area, "Explosions")).Contains(0));
        Assert.False(corpse.CorpseConsumed); // nobody is there to explode it for
    }
}
