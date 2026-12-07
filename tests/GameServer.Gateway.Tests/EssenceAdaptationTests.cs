using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class EssenceAdaptationTests
{
    [GameFilesFact]
    public async Task Paid_adaptation_enhances_current_essences_once_and_retains_transfers_and_reward_identity()
    {
        TestEnvironment.OpenOwnSaves("essence-adaptation");
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
        try
        {
            var essence = MapEssenceCatalog.All.Single(e => e.Type == 0 && e.Tier == 6);
            foreach (bool enabled in new[] { false, true })
            {
                var scarab = Program.Items.Find("Metadata/Items/Scarabs/ScarabEssence5")!;
                MapDevice.Slot[] slots = enabled
                    ? [new(scarab.Hash, scarab.Class, scarab.Name, scarab.Row, [], 0) { BaseId = scarab.Id }] : [];
                var mods = MapRunCatalog.Load("data").Of(slots, Program.Items.Mods);
                Assert.Equal(enabled ? 1 : 0, mods.Get(Stat.MapEssenceImprisonedMonstersEnhancedForEachEssence));
                var instance = new InstanceState();
                var world = AreaInfo.Load(GamePack.Default.TryRead, "MapWorldsStrand", 70);
                var stats = instance.AreaStats(() => Game.ComposeMapAreaStats(mods, 3, new Dictionary<uint, int>(), new HashSet<string>(), -1));
                uint seed = ServerLevels.PlayableSeed(world.Id, 0x505, 70, stats);
                ServerLevels.For(world.Id, seed, 70);
                var layout = AreaLayouts.For(world.Hash16, seed);
                instance.OpenedWith(new("AdaptationOwner", new(layout.Hash, world.Id, "Strand", 3) { Level = 70 }, mods));
                await using var owner = await ScarabEncounterTests.Wire.Open(instance, layout, seed, "AdaptationOwner");
                await using var peer = await ScarabEncounterTests.Wire.Open(instance, layout, seed, "AdaptationVisitor");
                try
                {
                    var request = new MapOpening(owner.Player, slots, false,
                        new(new(layout.Hash, world.Id, "Strand", 3) { Level = 70 }, mods), "");
                    MapEssences.Opening(request);
                    Assert.Contains(MapEssences.Adaptation, request.HandledContent);
                    Assert.DoesNotContain(request.UnhandledContent, s => s.Contains("not implemented"));
                    var cells = MapStrongboxes.Positions(layout, seed ^ 0x45535345, 2, preferAmbushPoints: false).ToArray();
                    Assert.Equal(2, cells.Length);
                    // Cells already taken stay 30 cells clear; an empty avoid list leaves the positions as they were.
                    Assert.Equal(cells, MapStrongboxes.Positions(layout, seed ^ 0x45535345, 2, preferAmbushPoints: false, []));
                    Assert.All(MapStrongboxes.Positions(layout, seed ^ 0x45535345, 2, preferAmbushPoints: false, cells),
                        c => Assert.All(cells, taken => Assert.True(MapSulphite.Distance(c, taken) >= 30)));
                    // Crystal Resonance can repeat an essence. Its common bonuses repeat; its daemon does not.
                    Assert.True(await MapEssences.SpawnAt(owner.Player, cells[0].X, cells[0].Y, [essence.Row, essence.Row]));
                    var anger = MapEssenceCatalog.All.Single(e => e.Type == 5 && e.Tier == 5);
                    Assert.True(await MapEssences.SpawnAt(owner.Player, cells[1].X, cells[1].Y, [anger.Row]));
                    await MapEssences.Enter(peer.Player);
                    MapEssences.Monolith[] Read() => JsonSerializer.Deserialize<MapEssences.Monolith[]>(instance.ContentState["Essence/monoliths"])!;
                    var source = Read()[0];
                    Assert.DoesNotContain(owner.Player.Area.Monsters[source.Preview].Mods.Mods,
                        m => Program.Items.Mods.ByHash(m.Hash)?.Id.StartsWith("EssenceDaemonModLifeAndDamage") == true);
                    async Task<SpawnedMonster> Release(MapEssences.Monolith monolith)
                    {
                        peer.Player.Walk.Teleport(monolith.X + 8, monolith.Y, 0);
                        for (ushort click = 0; click < 3; click++) await MapEssences.Use(peer.Player, new(monolith.Id, 0, click, 0), 0);
                        return owner.Player.Area.Monsters[Read()[monolith.Index].Monster];
                    }
                    var monster = await Release(source);
                    void CommonStats(SpawnedMonster body, int damage, int toughness, int quantity, int rarity)
                    {
                        bool Common(ItemMod m) => Program.Items.Mods.ByHash(m.Hash)!.Id is var id
                            && (id.StartsWith("EssenceDaemonModLifeAndDamage") || id.StartsWith("EssenceDaemonModRarityAndQuantity"));
                        var ordinary = Game.MonsterModRolls.Create(body.Mods.Mods.Where(m => !Common(m)).ToArray(),
                            body.Mods.NameWords, body.Rarity, body.Level).Effects;
                        foreach (var (key, value) in new[] { (Stat.DamagePlusPct, damage), (Game.MonsterToughness, toughness),
                            (Stat.FromLeagueItemQuantityPlusPctPermyriad, quantity), (Stat.FromLeagueItemRarityPlusPctPermyriad, rarity) })
                            Assert.Equal(ordinary[key] + value, body.Mods.Effects[key]);
                    }
                    // Mods.dat Level6: damage 25, toughness 245, quantity 250, rarity 750 per essence.
                    int scale = enabled ? 2 : 1;
                    CommonStats(monster, 50 * scale, 490 * scale, 500 * scale, 1500 * scale);
                    if (enabled)
                    {
                        var enhanced = monster.Mods;
                        var ordinary = enhanced.Effects.Combine(new Dictionary<uint, int>
                        {
                            [Stat.DamagePlusPct] = -50, [Game.MonsterToughness] = -490,
                            [Stat.FromLeagueItemQuantityPlusPctPermyriad] = -500,
                            [Stat.FromLeagueItemRarityPlusPctPermyriad] = -1500,
                        });
                        monster.Mods = enhanced with { Effects = ordinary };
                        double quantity = Game.LootModifiersOf(owner.Player, monster).MonsterQuantityFactor;
                        int rarity = Game.LootModifiersOf(owner.Player, monster).MonsterIncreasedRarityPct;
                        monster.Mods = enhanced;
                        Assert.True(Game.LootModifiersOf(owner.Player, monster).MonsterQuantityFactor > quantity);
                        Assert.True(Game.LootModifiersOf(owner.Player, monster).MonsterIncreasedRarityPct > rarity);
                        Assert.True(Game.MonsterToughnessFactor(enhanced.Effects) < Game.MonsterToughnessFactor(ordinary));
                    }
                    var target = Read()[1];
                    Assert.Equal(enabled ? 2 : 1, target.Essences.Count);
                    if (enabled) Assert.Contains(essence.Row, target.Essences);
                    var inherited = await Release(target);
                    // Level5 contributes damage 21, toughness 184, quantity 0, rarity 500.
                    CommonStats(inherited, (enabled ? 46 : 21) * scale, (enabled ? 429 : 184) * scale,
                        (enabled ? 250 : 0) * scale, (enabled ? 1250 : 500) * scale);
                    var retained = monster.Mods;
                    MapEssences.Leave(owner.Player);
                    await MapEssences.Enter(owner.Player);
                    await MapEssences.Tick(peer.Player, 0);
                    Assert.Same(retained, monster.Mods);
                    var saved = Assert.Single(SavedMonster.Save([monster], 0));
                    uint restoredId = await Game.RestoreMonster(peer.Player, monster.Variety!, saved);
                    CommonStats(peer.Player.Area.Monsters[restoredId], 50 * scale, 490 * scale, 500 * scale, 1500 * scale);
                    var rewards = new DropRoll(peer.Player, Game.ModMonster(monster, (source.X, source.Y)));
                    MapEssences.Drops(rewards);
                    Assert.Equal(new[] { essence.Item, essence.Item }, rewards.Items);
                    var repeated = new DropRoll(owner.Player, Game.ModMonster(monster, (source.X, source.Y)));
                    MapEssences.Drops(repeated);
                    Assert.Empty(repeated.Items);
                }
                finally
                {
                    PlayerInventories.Forget(owner.Player.Character.Name!);
                    PlayerInventories.Forget(peer.Player.Character.Name!);
                }
            }
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
            TestEnvironment.ReleaseOwnSaves();
        }
    }
}
