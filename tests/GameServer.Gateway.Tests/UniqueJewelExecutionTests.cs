using GameServer.Core.Protocol.Instance;

using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public class UniqueJewelExecutionTests
{
    [Fact]
    public void Ordinary_unique_rolls_produce_readable_timeless_jewels_for_each_faction()
    {
        var items = Program.Items;
        var uniques = new UniqueCatalog(items);
        var random = new Random(318);
        Assert.NotEmpty(TimelessJewelCatalog.All);
        foreach (var family in TimelessJewelCatalog.All)
        {
            var conquerors = new HashSet<int>();
            for (var i = 0; i < 64; i++)
            {
                var jewel = Assert.IsType<Item>(uniques.Create(family.Name, random));
                var spec = Assert.IsType<TimelessSpec>(TimelessJewelCatalog.Read(jewel, items.Mods));
                Assert.Equal(family.Name, spec.Name);
                Assert.InRange(spec.Seed, family.MinSeed, family.MaxSeed);
                Assert.Equal(spec.Seed * family.DisplayMultiplier, spec.DisplayedSeed);
                conquerors.Add(spec.ConquerorIndex);
                Assert.Equal(family.Name == "Militant Faith" ? 3 : 1, jewel.Mods.Count);
            }
            Assert.True(conquerors.SetEquals(family.Conquerors.Select(c => c.Index)));
        }
    }

    [Fact]
    public void Forbidden_pair_rolls_class_notables_and_grants_only_a_matching_unallocated_pair()
    {
        var items = Program.Items;
        var uniques = new UniqueCatalog(items);
        var random = new Random(791);
        // Every class variant rolls a notable of that class; the pair grants it only when both halves match it.
        foreach (var (cls, row) in new[] { ("Marauder", 0), ("Witch", 1), ("Scion", 2), ("Ranger", 3), ("Duelist", 4), ("Shadow", 5), ("Templar", 6) })
        {
            var flame = Assert.IsType<Item>(uniques.Create($"Forbidden Flame ({cls})", random));
            var read = Assert.IsType<(bool Flame, int Graph)>(ForbiddenJewels.Read(flame, items.Mods));
            Assert.True(read.Flame);
            Assert.Equal(row, ForbiddenJewels.ClassRowOf(read.Graph));
            var flesh = Assert.IsType<Item>(uniques.Create("Forbidden Flesh", random));
            var fleshRead = Assert.IsType<(bool Flame, int Graph)>(ForbiddenJewels.Read(flesh, items.Mods));
            Assert.False(fleshRead.Flame);
            var matching = flesh with { Mods = [.. flesh.Mods.Select(m => m with { Values = [read.Graph] })] };
            Assert.Equal((ushort)read.Graph, ForbiddenJewels.Granted([flame, matching], items.Mods, row, new HashSet<ushort>()));
            Assert.Null(ForbiddenJewels.Granted([flame], items.Mods, row, new HashSet<ushort>()));
            Assert.Null(ForbiddenJewels.Granted([flame, matching], items.Mods, (row + 1) % 7, new HashSet<ushort>()));
            Assert.Null(ForbiddenJewels.Granted([flame, matching], items.Mods, row, new HashSet<ushort> { (ushort)read.Graph }));
        }
    }

    [Fact]
    public void Impossible_escape_depends_on_its_socket_and_excludes_its_named_keystone()
    {
        var path = Path.Combine(Path.GetTempPath(), $"escape-{Guid.NewGuid():N}.db");
        Saves.Open(path);
        try
        {
            var player = new Player(new(1, "escape", 100, 100, 100, 100, null, []), 1, 1)
                { Character = { Name = $"Escape{Guid.NewGuid():N}" } };
            var tree = Game.PassivesFor(player);
            var socket = tree.JewelNodeForSlot(2)!.Value;
            var inventory = Game.ItemsOf(player);
            Assert.NotEmpty(ImpossibleEscapeCatalogue.All);
            foreach (var target in ImpossibleEscapeCatalogue.All)
            {
                var jewel = Assert.IsType<Item>(ImpossibleEscapeCatalogue.Create(Program.Items, target.Name));
                inventory.Put(PlayerInventories.PassiveJewels, new(2, 2, 0, jewel));
                var available = Game.AllocationBypassNodes(player, [socket]);
                Assert.NotEmpty(available);
                Assert.DoesNotContain(target.GraphId, available.Keys);
                Assert.All(available, pair => Assert.Contains(socket, pair.Value));
                Assert.All(available.Keys, node => Assert.False(tree.Find(node)!.IsJewelSocket)); // Passage: no sockets.
                Assert.Empty(Game.AllocationBypassNodes(player, [socket], skipItemId: 2));
                Assert.Empty(Game.AllocationBypassNodes(player, [target.GraphId]));
                if (target.Name == "Supreme Ego") Assert.Contains((ushort)9015, available.Keys);
                inventory.Remove(PlayerInventories.PassiveJewels, 2);
            }

            // A socket a cluster jewel adds takes the jewel, but its radius does nothing there (the client only warns).
            const byte largeSlot = 20;
            ushort largeSocket = tree.JewelNodeForSlot(largeSlot)!.Value;
            player.Character.Passives.Add(largeSocket);
            var largeType = Program.Items.Find("Large Cluster Jewel")!;
            var cluster = ClusterJewels.Create(largeType, ClusterJewels.FindTheme(largeType.Cluster!, "Fire Damage"), 8, 2)!;
            inventory.Put(PlayerInventories.PassiveJewels, new(3, largeSlot, 0, cluster));
            byte child = (byte)ClusterJewelLayout.For(largeSlot, cluster)!.ChildSockets.Keys.First();
            var inCluster = ImpossibleEscapeCatalogue.Create(Program.Items, ImpossibleEscapeCatalogue.All.First().Name)!;
            player.Pools = Game.PoolsFor(player, 20);
            Assert.Null(Game.PassiveJewelRefusal(player, child, 0, inCluster));
            inventory.Put(PlayerInventories.PassiveJewels, new(4, child, 0, inCluster));
            Assert.Empty(Game.AllocationBypassNodes(player, [largeSocket]));

            // Blight's anoint-only passives sit in a hidden group, not on the drawn tree: no position, so no radius
            // effect or bypass reaches them.
            var anointOnly = GameServer.Core.ClientTables.TableOrEmpty("PassiveSkills").Where(r => r.BoolOrNull("IsAnointmentOnly") == true)
                .Select(r => (ushort)r.Int("PassiveSkillGraphId")).ToList();
            Assert.NotEmpty(anointOnly);
            Assert.All(anointOnly, id => Assert.Null(tree.Position(id)));

            // A save from before no Passage jewel enabled a jewel socket: Supreme Ego's Impossible Escape held socket
            // 33989 (303 units from the keystone) without a path. Loading leaves that socket out instead of failing.
            inventory.Remove(PlayerInventories.PassiveJewels, 4);
            inventory.Remove(PlayerInventories.PassiveJewels, 3);
            inventory.Put(PlayerInventories.PassiveJewels, new(5, 3, 0, ImpossibleEscapeCatalogue.Create(Program.Items, "Supreme Ego")!));
            const ushort heldSocket = 33989;
            ushort egoSocket = tree.JewelNodeForSlot(3)!.Value;
            Assert.NotEqual(heldSocket, egoSocket);
            byte baseClass = (byte)Game.SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
            List<ushort> PathTo(ushort target)
            {
                var prev = new Dictionary<ushort, ushort>();
                var queue = new Queue<ushort>();
                foreach (ushort seed in Game.OrdinaryPassives.Frontier(baseClass, AscendancyFamily.Normal, []))
                    if (seed != heldSocket && prev.TryAdd(seed, 0)) queue.Enqueue(seed);
                while (!prev.ContainsKey(target) && queue.TryDequeue(out ushort cur))
                    foreach (ushort next in Game.OrdinaryPassives.Adjacent(cur, AscendancyFamily.Normal))
                        if (next != heldSocket && tree.Find(next) is { IsStart: false, IsAscendancy: false, IsMastery: false,
                            IsProxy: false, IsExpansion: false } && prev.TryAdd(next, cur))
                            queue.Enqueue(next);
                var route = new List<ushort>();
                for (ushort at = target; at != 0; at = prev[at]) route.Add(at);
                return route;
            }
            var connected = PathTo(egoSocket).Union(PathTo(49639)).ToList();
            Assert.DoesNotContain(Game.OrdinaryPassives.Adjacent(heldSocket, AscendancyFamily.Normal), connected.Contains);
            List<ushort> legacy = [.. connected, heldSocket];
            Assert.Throws<AscendancyRuleException>(() => Game.ValidateOrdinaryPassives(player, legacy, new()));
            var loaded = Game.SavedOrdinaryPassives(player, legacy, new(), log: false);
            Assert.Equal(connected.Order(), loaded.Order());
            Game.ValidateOrdinaryPassives(player, loaded, new());
        }
        finally
        {
            TestEnvironment.ReleaseSaves(path);
        }
    }

    [Fact]
    public void Thread_of_hope_creation_variants_divine_and_gulf_preserve_ring_and_omit_base_radius()
    {
        var items = Program.Items;
        var uniques = new UniqueCatalog(items);
        var rolls = new ItemRolls(items);
        var rng = new Random(1337);

        // Normal UniqueCatalog creation (Sirus / /unique) rolls Variable rings 1..4 with donut mod, no base radius, no implicits.
        var rolledRings = new HashSet<int>();
        for (int i = 0; i < 48; i++)
        {
            var jewel = Assert.IsType<Item>(uniques.Create("Thread of Hope", rng));
            Assert.DoesNotContain(jewel.Mods, m => m.Section == ModSection.Implicit);
            var ids = jewel.Mods.Select(m => items.Mods.ByHash(m.Hash)?.Id).ToArray();
            Assert.Contains("JewelRingRadiusValuesUnique__1", ids);
            Assert.Contains("AllocateDisconnectedPassivesDonutUnique__1", ids);
            Assert.Contains("AllResistancesUnique__6", ids);
            Assert.DoesNotContain("JewelUniqueAllocateDisconnectedPassives", ids);
            Assert.False(ItemModStats.Local(jewel, items.Mods).ContainsKey(Stat.LocalJewelEffectBaseRadius));
            var conv = Assert.IsType<RadiusJewelCatalogue.Conversion>(RadiusJewelCatalogue.ReadConversion(jewel, items.Mods));
            Assert.True(conv.AllocateDisconnected);
            Assert.Equal(0, conv.Radius);
            Assert.InRange(conv.Ring, 1, 4);
            Assert.Equal("Thread of Hope", RadiusJewelCatalogue.EntryOf(jewel, items.Mods)?.Name);
            rolledRings.Add(conv.Ring);
        }
        Assert.Equal([1, 2, 3, 4], rolledRings.OrderBy(r => r).ToArray());

        // Massive variant rolls ring 5 via JewelRingRadiusValuesUnique__2 and keeps ring 5 across Divine Orbs.
        var massive = Assert.IsType<Item>(uniques.Create("Thread of Hope (Massive)", rng));
        Assert.DoesNotContain(massive.Mods, m => m.Section == ModSection.Implicit);
        Assert.Equal(5, RadiusJewelCatalogue.ReadConversion(massive, items.Mods)?.Ring);
        Assert.Null(rolls.Bless(massive, rng, uniques.RollsOf(massive)));
        var divinedMassive = Assert.IsType<Item>(rolls.Reforge(massive, rng, uniques.RollsOf(massive)));
        Assert.Equal(5, RadiusJewelCatalogue.ReadConversion(divinedMassive, items.Mods)?.Ring);
        Assert.False(ItemModStats.Local(divinedMassive, items.Mods).ContainsKey(Stat.LocalJewelEffectBaseRadius));

        // RadiusJewelCatalogue.Create creates all 5 rings cleanly with explicit ring + donut mod, and Divine rerolls Variable rings.
        foreach (var (variant, expectedRing) in new[]
        {
            ("Small Ring", 1), ("Medium Ring", 2), ("Large Ring", 3), ("Very Large Ring", 4), ("Massive Ring", 5),
        })
        {
            var created = Assert.IsType<Item>(RadiusJewelCatalogue.Create(items, "Thread of Hope", variant: variant));
            Assert.DoesNotContain(created.Mods, m => m.Section == ModSection.Implicit);
            Assert.False(ItemModStats.Local(created, items.Mods).ContainsKey(Stat.LocalJewelEffectBaseRadius));
            var conv = Assert.IsType<RadiusJewelCatalogue.Conversion>(RadiusJewelCatalogue.ReadConversion(created, items.Mods));
            Assert.True(conv.AllocateDisconnected);
            Assert.Equal(expectedRing, conv.Ring);
            Assert.Equal("Thread of Hope", RadiusJewelCatalogue.EntryOf(created, items.Mods)?.Name);
        }

        var variable = Assert.IsType<Item>(RadiusJewelCatalogue.Create(items, "Thread of Hope", variant: "Small Ring"));
        var divinedRings = new HashSet<int>();
        for (int i = 0; i < 48; i++)
        {
            variable = Assert.IsType<Item>(rolls.Reforge(variable, rng, uniques.RollsOf(variable)));
            Assert.False(ItemModStats.Local(variable, items.Mods).ContainsKey(Stat.LocalJewelEffectBaseRadius));
            var conv = Assert.IsType<RadiusJewelCatalogue.Conversion>(RadiusJewelCatalogue.ReadConversion(variable, items.Mods));
            Assert.InRange(conv.Ring, 1, 4);
            divinedRings.Add(conv.Ring);
        }
        Assert.Equal([1, 2, 3, 4], divinedRings.OrderBy(r => r).ToArray());

        // The Gulf (Two-Implicit Corrupted Thread of Hope) adds two corrupted implicits while keeping the explicit ring and donut mod.
        var gulf = Assert.IsType<Item>(DivinationRewards.Create(
            DivinationRewards.Find("Metadata/Items/DivinationCards/DivinationCardTheGulf")!,
            items, uniques, rolls, new Random(77)));
        Assert.True(gulf.Corrupted);
        Assert.Equal(2, gulf.Mods.Count(m => m.Section == ModSection.Implicit));
        Assert.All(gulf.Mods.Where(m => m.Section == ModSection.Implicit), m => Assert.Equal(5, items.Mods.ByHash(m.Hash)?.GenerationType));
        Assert.False(ItemModStats.Local(gulf, items.Mods).ContainsKey(Stat.LocalJewelEffectBaseRadius));
        var gulfConv = Assert.IsType<RadiusJewelCatalogue.Conversion>(RadiusJewelCatalogue.ReadConversion(gulf, items.Mods));
        Assert.True(gulfConv.AllocateDisconnected);
        Assert.InRange(gulfConv.Ring, 1, 4);
    }

    [Fact]
    public void Thread_of_hope_ring_allocation_removal_refusal_and_legacy_migration()
    {
        var path = Path.Combine(Path.GetTempPath(), $"toh-{Guid.NewGuid():N}.db");
        Saves.Open(path);
        try
        {
            var items = Program.Items;
            var rolls = new ItemRolls(items);
            var uniques = new UniqueCatalog(items);
            var player = new Player(new(1, "toh", 100, 100, 100, 100, null, []), 1, 1)
                { Character = { Name = $"Toh{Guid.NewGuid():N}" } };
            var tree = Game.PassivesFor(player);
            byte slot = 3;
            ushort socket = tree.JewelNodeForSlot(slot)!.Value;
            var inventory = Game.ItemsOf(player);

            var large = Assert.IsType<Item>(RadiusJewelCatalogue.Create(items, "Thread of Hope", variant: "Large Ring"));
            var placed = new InventoryItem(10, slot, 0, large);
            inventory.Put(PlayerInventories.PassiveJewels, placed);

            var (inner, outer) = RadiusJewelCatalogue.RingRadii(3);
            var ringNodes = tree.NodesInRing(socket, inner, outer)
                .Where(n => tree.Find(n) is { IsAscendancy: false, IsStart: false, IsMastery: false,
                    IsProxy: false, IsExpansion: false, IsJewelSocket: false })
                .ToArray();
            Assert.NotEmpty(ringNodes);

            var bypass = Game.AllocationBypassNodes(player, [socket]);
            Assert.Equal(ringNodes.OrderBy(n => n), bypass.Keys.OrderBy(n => n));
            Assert.All(bypass.Keys, n => Assert.False(tree.Find(n)!.IsJewelSocket));
            // A node strictly inside the inner hole of the Large ring must not be bypassed.
            var holeNode = tree.NodesInRadius(socket, inner - 1)
                .First(n => tree.Find(n) is { IsAscendancy: false, IsStart: false, IsMastery: false,
                    IsProxy: false, IsExpansion: false, IsJewelSocket: false });
            Assert.DoesNotContain(holeNode, bypass.Keys);

            // Allocating a path to the socket plus a disconnected ring node passes validation and blocks jewel removal.
            byte baseClass = (byte)Game.SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;
            var prev = new Dictionary<ushort, ushort>();
            var queue = new Queue<ushort>();
            foreach (ushort seed in Game.OrdinaryPassives.Frontier(baseClass, AscendancyFamily.Normal, []))
                if (prev.TryAdd(seed, 0)) queue.Enqueue(seed);
            while (queue.Count > 0 && !prev.ContainsKey(socket))
            {
                ushort cur = queue.Dequeue();
                foreach (ushort next in Game.OrdinaryPassives.Adjacent(cur, AscendancyFamily.Normal))
                    if (tree.Find(next) is { IsStart: false, IsAscendancy: false, IsMastery: false, IsProxy: false, IsExpansion: false }
                        && prev.TryAdd(next, cur))
                        queue.Enqueue(next);
            }
            Assert.True(prev.ContainsKey(socket));
            var connectedToSocket = new List<ushort>();
            for (ushort cur = socket; cur != 0; cur = prev[cur]) connectedToSocket.Add(cur);
            ushort disconnectedRingNode = ringNodes.First(n => !connectedToSocket.Contains(n)
                && !Game.OrdinaryPassives.Adjacent(n, AscendancyFamily.Normal).Any(connectedToSocket.Contains));
            player.Character.Passives = [.. connectedToSocket, disconnectedRingNode];
            Game.ValidateOrdinaryPassives(player, player.Character.Passives, player.Character.MainAscendancy);
            Assert.NotNull(Game.AllocationBypassRemovalRefusal(player, placed));

            // A disconnected node inside the ring's inner hole must be refused by validation.
            ushort disconnectedHoleNode = tree.NodesInRadius(socket, inner - 1)
                .First(n => tree.Find(n) is { IsAscendancy: false, IsStart: false, IsMastery: false,
                    IsProxy: false, IsExpansion: false, IsJewelSocket: false }
                    && !connectedToSocket.Contains(n)
                    && !Game.OrdinaryPassives.Adjacent(n, AscendancyFamily.Normal).Any(connectedToSocket.Contains));
            Assert.Throws<AscendancyRuleException>(() =>
                Game.ValidateOrdinaryPassives(player, [.. connectedToSocket, disconnectedHoleNode], player.Character.MainAscendancy));

            // Refunding the disconnected node allows removing the jewel.
            player.Character.Passives = [.. connectedToSocket];
            Assert.Null(Game.AllocationBypassRemovalRefusal(player, placed));

            // Legacy saved unique Thread of Hope (Explicit Massive + Intuitive Leap 800 mod) migrates cleanly on load.
            var legacyUnique = large with
            {
                Mods =
                [
                    new ItemMod(ModSection.Explicit, items.Mods.ById("JewelRingRadiusValuesUnique__2")!.Hash, [5]),
                    new ItemMod(ModSection.Explicit, items.Mods.ById("JewelUniqueAllocateDisconnectedPassives")!.Hash, [1, 800]),
                    new ItemMod(ModSection.Explicit, items.Mods.ById("AllResistancesUnique__6")!.Hash, [-15]),
                ],
            };
            var migratedUnique = CharacterSaves.FromSaved(CharacterSaves.ToSaved(legacyUnique, items.Mods), items);
            Assert.DoesNotContain(migratedUnique.Mods, m => m.Section == ModSection.Implicit);
            Assert.Contains(migratedUnique.Mods, m => items.Mods.ByHash(m.Hash)?.Id == "AllocateDisconnectedPassivesDonutUnique__1");
            Assert.DoesNotContain(migratedUnique.Mods, m => items.Mods.ByHash(m.Hash)?.Id == "JewelUniqueAllocateDisconnectedPassives");
            Assert.False(ItemModStats.Local(migratedUnique, items.Mods).ContainsKey(Stat.LocalJewelEffectBaseRadius));
            Assert.Equal(5, RadiusJewelCatalogue.ReadConversion(migratedUnique, items.Mods)?.Ring);
            Assert.Equal(-15, ItemModStats.Global([migratedUnique], items.Mods, Program.Stats)[Stat.BaseResistAllElementsPct]);

            // Legacy /radius_jewel Thread of Hope (Implicit ring + zeroed Intuitive Leap mod) migrates to explicit ring + donut mod.
            var legacyRadius = large with
            {
                Mods =
                [
                    new ItemMod(ModSection.Implicit, items.Mods.ById("JewelRingRadiusValuesUnique__1")!.Hash, [3]),
                    new ItemMod(ModSection.Explicit, items.Mods.ById("JewelUniqueAllocateDisconnectedPassives")!.Hash, [1, 0]),
                    new ItemMod(ModSection.Explicit, items.Mods.ById("AllResistancesUnique__6")!.Hash, [-10]),
                ],
            };
            var migratedRadius = CharacterSaves.FromSaved(CharacterSaves.ToSaved(legacyRadius, items.Mods), items);
            Assert.DoesNotContain(migratedRadius.Mods, m => m.Section == ModSection.Implicit);
            Assert.Equal(3, RadiusJewelCatalogue.ReadConversion(migratedRadius, items.Mods)?.Ring);
            var divinedAfterMigration = Assert.IsType<Item>(rolls.Reforge(migratedRadius, new Random(9), uniques.RollsOf(migratedRadius)));
            Assert.False(ItemModStats.Local(divinedAfterMigration, items.Mods).ContainsKey(Stat.LocalJewelEffectBaseRadius));

            // Intuitive Leap (no ring mod) must NOT be rewritten by Thread of Hope migration.
            var intuitiveLeap = Assert.IsType<Item>(uniques.Create("Intuitive Leap", new Random(5)));
            var reloadedLeap = CharacterSaves.FromSaved(CharacterSaves.ToSaved(intuitiveLeap, items.Mods), items);
            Assert.Contains(reloadedLeap.Mods, m => items.Mods.ByHash(m.Hash)?.Id == "JewelUniqueAllocateDisconnectedPassives");
            Assert.Equal(800, ItemModStats.Local(reloadedLeap, items.Mods)[Stat.LocalJewelEffectBaseRadius]);
        }
        finally
        {
            TestEnvironment.ReleaseSaves(path);
        }
    }

    [Fact]
    public async Task Forbidden_flame_and_flesh_grant_skills_attributes_auras_cluster_and_uber_eldritch_notables()
    {
        using var ascendancyEventRules = Game.InstallAscendancyEventRules();
        var items = Program.Items;
        var tree = Program.Passives;
        var uniques = new UniqueCatalog(items);

        // 1. Removed legacy nodes are excluded from normal Forbidden Flame/Flesh pool; Soul Drinker (graph=0) stays in normal pool,
        //    and Uber Eldritch variants resolve & roll the 7 hidden Uber Eldritch notables with matching class ownership.
        foreach (int removed in new[] { 21455, 64588, 51391, 50356 })
            Assert.Null(ForbiddenJewels.ClassRowOf(removed));
        Assert.Equal(5, ForbiddenJewels.ClassRowOf(48999)); // Soul Drinker (Shadow)

        var shadowFlame = Assert.IsType<UniqueCatalog.Definition>(uniques.Find("Forbidden Flame (Shadow)"));
        for (int seed = 0; seed < 200; seed++)
        {
            var rolled = Assert.IsType<Item>(uniques.Create(shadowFlame, new Random(seed)));
            var read = Assert.IsType<(bool Flame, int Graph)>(ForbiddenJewels.Read(rolled, items.Mods));
            Assert.DoesNotContain(read.Graph, new[] { 21455, 64588, 51391, 50356 });
        }

        Assert.NotNull(uniques.Find("Forbidden Flame (Uber)"));
        var uberShadow = Assert.IsType<UniqueCatalog.Definition>(uniques.Find("Forbidden Flesh (Uber Shadow)"));
        var rolledUberShadow = Assert.IsType<Item>(uniques.Create(uberShadow, new Random(1)));
        var uberRead = Assert.IsType<(bool Flame, int Graph)>(ForbiddenJewels.Read(rolledUberShadow, items.Mods));
        Assert.False(uberRead.Flame);
        Assert.Equal(57331, uberRead.Graph); // Harness the Void

        Assert.Equal(0, ForbiddenJewels.ClassRowOf(52435)); // Indomitable Resolve (Marauder)
        Assert.Equal(3, ForbiddenJewels.ClassRowOf(18054)); // Fury of Nature (Ranger)
        Assert.Equal(4, ForbiddenJewels.ClassRowOf(42469)); // Fatal Flourish (Duelist)
        Assert.Equal(5, ForbiddenJewels.ClassRowOf(57331)); // Harness the Void (Shadow)
        Assert.Equal(1, ForbiddenJewels.ClassRowOf(27602)); // Nine Lives (Witch)
        Assert.Equal(6, ForbiddenJewels.ClassRowOf(57568)); // Searing Purity (Templar)
        Assert.Equal(2, ForbiddenJewels.ClassRowOf(19355)); // Unleashed Potential (Scion)

        (Item Flame, Item Flesh) MakePair(int notable, int seed)
        {
            Item Stamp(string baseUnique)
            {
                var created = Assert.IsType<Item>(uniques.Create(baseUnique, new Random(seed)));
                var stamped = new List<ItemMod>(created.Mods.Count);
                foreach (var m in created.Mods)
                {
                    if (items.Mods.ByHash(m.Hash) is { Stats.Count: > 0 } row
                        && row.Stats[0].Id is Stat.UniqueJewelGrantsNotableHashPart1 or Stat.UniqueJewelGrantsNotableHashPart2)
                        stamped.Add(m with { Values = [notable, .. m.Values.Skip(1)] });
                    else
                        stamped.Add(m);
                }
                return created with { Mods = stamped };
            }
            return (Stamp("Forbidden Flame"), Stamp("Forbidden Flesh"));
        }

        var clock = new ForbiddenTestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        using var ascendancyBuffsHook = Game.InstallAscendancyBuffs();
        var player = fixture.Player;
        var previousAreaContext = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
        player.PlayerLife = 1000;
        player.Walk.Teleport(100, 100, 0);
        player.Area.Grid.Set(new(player.Id), (100, 100));
        player.Area.Zones.Update(moved: true);

        var inv = Game.ItemsOf(player);
        byte slotA = 2;
        byte slotB = 3;
        ushort socketA = tree.JewelNodeForSlot(slotA)!.Value;
        ushort socketB = tree.JewelNodeForSlot(slotB)!.Value;
        player.Character.Passives.Add(socketA);
        player.Character.Passives.Add(socketB);

        void EquipPair(int classRow, int notable, byte firstSlot, byte secondSlot)
        {
            inv.Remove(PlayerInventories.PassiveJewels, 2001);
            inv.Remove(PlayerInventories.PassiveJewels, 2002);
            player.Character.ClassRow = classRow;
            player.Character.MainAscendancy = new(null, []);
            var (flame, flesh) = MakePair(notable, notable);
            inv.Put(PlayerInventories.PassiveJewels, new(2001, firstSlot, 0, flame));
            inv.Put(PlayerInventories.PassiveJewels, new(2002, secondSlot, 0, flesh));
            player.MarkStatsDirty(StatInput.Passives);
        }

        // 2. Raw attributes: Righteous Providence (53884, Templar) grants +50 Str & +50 Int in PoolsFor.
        player.Character.ClassRow = 6;
        player.Character.MainAscendancy = new(null, []);
        player.MarkStatsDirty(StatInput.Passives);
        var baselinePools = Game.PoolsFor(player, 80);
        EquipPair(6, 53884, slotA, slotB);
        var stolenAttrPools = Game.PoolsFor(player, 80);
        Assert.Equal(baselinePools.Strength + 50, stolenAttrPools.Strength);
        Assert.Equal(baselinePools.Intelligence + 50, stolenAttrPools.Intelligence);
        // The stolen notable is kept while its inputs are unchanged (no allocation per lookup), and either half leaving
        // its socket removes it.
        Assert.Equal((ushort)53884, ForbiddenPassives.GrantedFor(player));
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) _ = ForbiddenPassives.GrantedFor(player);
        // Under 1 byte per lookup (it was 96): a margin for test instrumentation, not for a per-call allocation.
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocatedBefore < 1000);
        inv.Remove(PlayerInventories.PassiveJewels, 2002);
        Assert.Null(ForbiddenPassives.GrantedFor(player));
        EquipPair(6, 53884, slotA, slotB);
        Assert.Equal((ushort)53884, ForbiddenPassives.GrantedFor(player));
        inv.Remove(PlayerInventories.PassiveJewels, 2001);
        Assert.Null(ForbiddenPassives.GrantedFor(player));
        EquipPair(6, 53884, slotA, slotB);

        // 3. Passive-granted enemy debuff aura: Augury of Penitence (40059, Templar).
        using (var auraRuntime = new PartyFollowerTests.Runtime())
        using (var auraWire = new PartyFollowerTests.Wire())
        {
            var auraPlayer = auraRuntime.PlayerOf(new(), auraWire, "ForbiddenAura" + Guid.NewGuid().ToString("N"));
            auraPlayer.PlayerLife = 1000;
            auraPlayer.Clock.Stop();
            auraPlayer.Walk.Teleport(100, 100, 0);
            auraPlayer.Character.ClassRow = 6;
            auraPlayer.Character.Passives.Add(socketA);
            auraPlayer.Character.Passives.Add(socketB);
            var (auraFlame, auraFlesh) = MakePair(40059, 40059);
            var auraInv = Game.ItemsOf(auraPlayer);
            auraInv.Put(PlayerInventories.PassiveJewels, new(2011, slotA, 0, auraFlame));
            auraInv.Put(PlayerInventories.PassiveJewels, new(2012, slotB, 0, auraFlesh));
            auraPlayer.MarkStatsDirty(StatInput.Passives);
            var auraTarget = new SpawnedMonster("forbidden aura target", new(120, 100, 0), 60, 4, 1000)
            {
                ObjectId = 901,
                Hostile = true,
                Life = 1000,
            };
            auraPlayer.Area.Monsters[901] = auraTarget;
            auraPlayer.Area.Grid.Set(new(auraPlayer.Id), (100, 100));
            auraPlayer.Area.Grid.Set(new(901), (120, 100));
            auraPlayer.Area.Zones.Update(moved: true);
            await Game.EnemyDebuffsTick(auraPlayer, 5);
            auraPlayer.Area.Zones.Update(moved: true);
            await Game.EnemyDebuffsTick(auraPlayer, 5);
            Assert.Equal(16, auraTarget.TakenFromPlayer.Elemental);
            Assert.Equal(0.92, Game.EnemyAuraElementalDamageFactorLocked(auraPlayer, auraTarget, (100, 100), 5), 6);
        }

        // 4. Passive-granted self buff: Gathering Winds (24848, Ranger) grants Tailwind + Gale Force.
        EquipPair(3, 24848, slotA, slotB);
        _ = Game.CharacterStatSources(player);
        Game.RecordGaleForceSkillUse(player, 5.0);
        var gwStats = Game.CharacterStatSources(player).Stats;
        Assert.Equal(1, gwStats.GetValueOrDefault(Stat.HasTailwind));
        Assert.True(gwStats.GetValueOrDefault(Stat.GaleForceStacks) >= 1);

        // 5. Passive-granted skill + open Cluster Jewel socket: Bastion of Elements (4917, Witch).
        byte largeSlot = 20;
        player.Character.Passives.Add(tree.JewelNodeForSlot(largeSlot)!.Value);
        var largeType = items.Find("Large Cluster Jewel")!;
        var largeTheme = ClusterJewels.FindTheme(largeType.Cluster!, "affliction_dagger_and_claw_damage")!;
        var fanMod = items.Mods.ById("AfflictionNotableFanofBlades_")!;
        var cluster = ClusterJewels.Create(largeType, largeTheme, 8, 2, [fanMod])!;
        inv.Remove(PlayerInventories.PassiveJewels, 2002);
        inv.Put(PlayerInventories.PassiveJewels, new(2003, largeSlot, 0, cluster));
        var layout = ClusterJewelLayout.For(largeSlot, cluster)!;
        byte clusterChildSlot = (byte)layout.ChildSockets.Keys.First();
        Assert.True(Game.ClusterSlotOpen(player, clusterChildSlot));
        EquipPair(1, 4917, slotA, clusterChildSlot);
        Assert.Equal((ushort)4917, ForbiddenPassives.GrantedFor(player));
        Assert.True(Game.PrimalAegisStatus(player, 6.0).Maximum > 0);
        inv.Remove(PlayerInventories.PassiveJewels, 2002);
        inv.Remove(PlayerInventories.PassiveJewels, 2003);

        // 6. All 4 newly wired Uber Eldritch notables work end-to-end when stolen.
        // Indomitable Resolve (52435, Marauder): -25% taken, -10% dealt.
        EquipPair(0, 52435, slotA, slotB);
        var indomitableStats = Game.CharacterStatSources(player).Stats;
        Assert.Equal(-25, indomitableStats[Stat.MarauderHiddenAscendancyDamageTakenPlusPctFinal]);
        Assert.Equal(-10, indomitableStats[Stat.MarauderHiddenAscendancyDamagePlusPctFinal]);
        Assert.Equal(750, IncomingResourceDefences.Taken(1000, indomitableStats.GetValueOrDefault));
        Assert.Equal(90.0, HitRollModifiers.From(indomitableStats.GetValueOrDefault)
            .RollOutgoingHit(DamagePacket.Of(DamageType.Physical, 100, 100), new Random(1))[DamageType.Physical].Min, 6);

        // Fury of Nature (18054, Ranger): +100% more non-damaging elemental ailment effect.
        EquipPair(3, 18054, slotA, slotB);
        var furyStats = Game.CharacterStatSources(player).Stats;
        Assert.Equal(100, furyStats[Stat.RangerHiddenAscendancyNonDamagingElementalAilmentEffectPlusPctFinal]);
        // The module turns it into the generic final multiplier the shared ailment calculations read.
        var furyPlayerStats = Game.CharacterPlayerStats(player);
        Assert.Equal(100, furyPlayerStats.GetValueOrDefault(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal));
        var shockedTarget = new SpawnedMonster("fury target", new(120, 100, 0), 60, 4, 1000);
        shockedTarget.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 10, 5.0,
            k => furyPlayerStats.GetValueOrDefault(k), _ => 0);
        Assert.Equal(30.0, shockedTarget.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, 5.0), 6);

        // Fatal Flourish (42469, Duelist): +1 melee repeat & +60% more final repeat damage.
        EquipPair(4, 42469, slotA, slotB);
        ushort doubleStrike = Assert.Single(fixture.Equip(("Double Strike", 20)));
        Assert.Equal(1, Game.MeleeAttackRepeats(player, doubleStrike));
        Assert.Equal(1.6, Game.MeleeRepeatDamageMore(player, doubleStrike, 1), 6);

        // Harness the Void (57331, Shadow): chance to gain 25/50/100% of non-chaos as extra chaos.
        EquipPair(5, 57331, slotA, slotB);
        var harnessStats = Game.CharacterStatSources(player).Stats;
        var harnessRolls = HitRollModifiers.From(harnessStats.GetValueOrDefault);
        Assert.True(harnessRolls.ExtraChaos25Chance > 0);
        Assert.True(harnessRolls.ExtraChaos50Chance > 0);
        Assert.True(harnessRolls.ExtraChaos100Chance > 0);
        bool sawExtraChaos = false;
        var rng = new Random(123);
        var harnessHit = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100), harnessStats.GetValueOrDefault,
            DamageStats.Conversion(harnessStats, Program.Stats, attack: false), spell: true);
        for (int i = 0; i < 64 && !sawExtraChaos; i++)
            sawExtraChaos = harnessRolls.RollOutgoingHit(harnessHit, rng)[DamageType.Chaos].Min > 0;
        Assert.True(sawExtraChaos);
        // The gained chaos goes through conversion: it takes chaos and fire modifiers (100 × (1 + 20% + 50%)), and
        // Avatar of Fire's "Deal no Non-Fire Damage" removes it.
        var certainGain = new Dictionary<uint, int>
        {
            [Stat.PctChanceToGain100PctNonChaosDamageToAddAsChaosDamage] = 100,
            [Stat.FireDamagePlusPct] = 20,
            [Stat.ChaosDamagePlusPct] = 50,
        };
        DamagePacket CertainGainPacket() => PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Fire, 100, 100),
            certainGain.GetValueOrDefault, DamageStats.Conversion(certainGain, Program.Stats, attack: false), spell: true);
        HitRollModifiers CertainGainRolls() =>
            HitRollModifiers.From(certainGain.GetValueOrDefault).ForSkill(_ => 0, spell: true, area: true);
        DamagePacket CertainGainHit() => CertainGainRolls().RollOutgoingHit(CertainGainPacket(), new Random(1));
        // Brands (and their placed area hits) and reservation skill hits roll before their damage multiplier.
        DamagePacket CertainGainBrandHit() => CertainGainRolls().RollBeforeDamageMultiplier(CertainGainPacket(), new Random(1));
        // Placed area skills (traps, mines) and spell totems roll with their own extra rolls after the same chances.
        DamagePacket CertainGainPlacedHit()
        {
            var random = new Random(1);
            return CertainGainRolls().WithPerHitChances(CertainGainPacket(), random).Roll(random);
        }
        foreach (var gainedHit in new[] { CertainGainHit(), CertainGainBrandHit(), CertainGainPlacedHit() })
        {
            Assert.Equal(120, gainedHit[DamageType.Fire].Min);
            Assert.Equal(170, gainedHit[DamageType.Chaos].Min);
        }
        // Bomb Specialist's 50% more area damage applies on both paths too.
        certainGain[Stat.PctChanceToDeal150PctAreaDamagePlusPctFinal] = 100;
        foreach (var areaHit in new[] { CertainGainHit(), CertainGainBrandHit(), CertainGainPlacedHit() })
        {
            Assert.Equal(180, areaHit[DamageType.Fire].Min);
            Assert.Equal(255, areaHit[DamageType.Chaos].Min);
        }
        certainGain[Stat.DealNoNonFireDamage] = 1;
        foreach (var avatarHit in new[] { CertainGainHit(), CertainGainBrandHit(), CertainGainPlacedHit() })
        {
            Assert.Equal(180, avatarHit[DamageType.Fire].Min);
            Assert.True(avatarHit[DamageType.Chaos].IsZero);
        }
        }
        finally
        {
            Game.AreaUpdateContext.Value = previousAreaContext;
        }
    }

    sealed class ForbiddenTestClock : IPlayerUpdateSchedule
    {
        public double At = 5;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }
}
