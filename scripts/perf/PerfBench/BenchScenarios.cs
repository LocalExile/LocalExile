using System.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

static class BenchScenarios
{
    static AreaLayout FlatArena(string id = "bench_arena") =>
        new(1, id, 512, 512, 256, 256, (x, y) => x >= 8 && x < 504 && y >= 8 && y < 504, []);

    static Item MakeGem(string name, int level = 20)
    {
        var (type, variant) = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type) with
        {
            GemVariant = variant.Index,
            GemExperience = Program.Items.Gem(type)!.ExperienceFor(level),
        };
    }

    static Player MakePlayer(AreaLayout layout, InstanceState instance, string name, uint ticket = 1) =>
        new(layout, ticket, 1)
        {
            Character = { Name = name, ClassRow = 1, Experience = CharacterStats.ExperienceFor(90) },
            Instance = instance,
            Connection = { PlayerSent = true, Outbox = (_, _) => Task.CompletedTask },
            Pools = new(90, 5000, 2000, 1000, 0, Strength: 500, Dexterity: 500, Intelligence: 500),
            PlayerLife = 5000,
            PlayerMana = 2000,
            God = true,
        };

    // Rapid equipment equip/unequip, weapon-set swap I/II, gem socket swap, and stat/skill rebuild cost.
    public static void EquipChurn()
    {
        PerfBench.EnsureSaves();
        var layout = FlatArena("equip_churn");
        var instance = new InstanceState();
        var player = MakePlayer(layout, instance, "PerfEquip" + Guid.NewGuid().ToString("N"));
        Saves.PinSession(player.Character.Name!, null, "Standard");
        try
        {
            var items = Game.ItemsOf(player);
            var sword = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!) with
            {
                Rarity = ItemRarity.Rare,
                Sockets = [new ItemSocket(SocketColour.Red, MakeGem("Heavy Strike")), new ItemSocket(SocketColour.Red, MakeGem("Melee Splash Support"))],
                Links = [2],
            };
            var bow = ItemCatalog.Create(Program.Items.Find("Crude Bow")!) with
            {
                Rarity = ItemRarity.Rare,
                Sockets = [new ItemSocket(SocketColour.Green, MakeGem("Split Arrow")), new ItemSocket(SocketColour.Green, MakeGem("Pierce Support"))],
                Links = [2],
            };
            var robe = ItemCatalog.Create(Program.Items.Find("Simple Robe")!) with
            {
                Sockets = [new ItemSocket(SocketColour.Blue, MakeGem("Ice Nova")), new ItemSocket(SocketColour.Blue, MakeGem("Spell Echo Support"))],
                Links = [2],
            };
            var ringA = Program.Rolls.Roll(ItemCatalog.Create(Program.Items.Find("Iron Ring")!) with { ItemLevel = 75 }, ItemRarity.Rare, new Random(11));
            var ringB = Program.Rolls.Roll(ItemCatalog.Create(Program.Items.Find("Ruby Ring")!) with { ItemLevel = 75 }, ItemRarity.Rare, new Random(22));

            foreach (var existing in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, existing.Id);
            items.Put(PlayerInventories.Weapon1, new(items.NewItemId(), 0, 0, sword));
            items.Put(PlayerInventories.Weapon2, new(items.NewItemId(), 0, 0, bow));
            uint robeId = items.Put(PlayerInventories.BodyArmour, new(items.NewItemId(), 0, 0, robe)).Id;
            uint ringId = items.Put(PlayerInventories.Ring1, new(items.NewItemId(), 0, 0, ringA)).Id;

            void Cycle(int i)
            {
                items.Remove(PlayerInventories.Ring1, ringId);
                ringId = items.Put(PlayerInventories.Ring1, new(items.NewItemId(), 0, 0, (i & 1) == 0 ? ringB : ringA)).Id;
                items.SwapWeaponSets((byte)(i & 1));
                player.MarkStatsDirty(StatInput.Items);
                _ = Game.CharacterPlayerStats(player);
                _ = Game.PlayerSkills(player);
                if ((i & 3) == 0)
                {
                    items.Change(PlayerInventories.BodyArmour, robeId, item => item with
                    {
                        Sockets = [item.Sockets[0] with { Gem = MakeGem((i & 4) == 0 ? "Fireball" : "Ice Nova") }, item.Sockets[1]],
                    });
                    player.MarkStatsDirty(StatInput.Items);
                    _ = Game.PlayerSkills(player);
                }
            }

            // Warm-up
            for (int i = 0; i < 20; i++) Cycle(i);

            const int Cycles = 200;
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < Cycles; i++) Cycle(i);
            double elapsedMs = sw.Elapsed.TotalMilliseconds;
            long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

            PerfBench.Record("equip-churn", "cycle us", elapsedMs * 1000.0 / Cycles, "us");
            PerfBench.Record("equip-churn", "allocated KB per cycle", allocBytes / 1024.0 / Cycles, "KB");
        }
        finally
        {
            Saves.UnpinAndFlushSession(player.Character.Name!, null, "Standard");
            PlayerInventories.Forget(player.Character.Name!);
            player.Closed = true;
        }
    }

    // SQLite save-flush latency, allocation, and zero-write check on clean/idle sessions.
    public static void SaveFlush()
    {
        PerfBench.EnsureSaves();
        string charName = "PerfSave" + Guid.NewGuid().ToString("N");
        string account = "PerfAcc" + Guid.NewGuid().ToString("N")[..8];
        var layout = FlatArena("save_flush");
        var instance = new InstanceState();
        var player = MakePlayer(layout, instance, charName);
        player.Character.Account = account;
        player.Character.League = "Standard";
        Saves.PinSession(charName, account, "Standard");
        try
        {
            var items = Game.ItemsOf(player);
            var rng = new Random(77);
            var ringType = Program.Items.Find("Iron Ring")!;
            for (byte x = 0; x < 6; x++)
                items.Add(PlayerInventories.MainInventory, x, 0,
                    Program.Rolls.Roll(ItemCatalog.Create(ringType) with { ItemLevel = 75 }, ItemRarity.Rare, rng));
            var stash = AccountStash.For(AccountStash.Key(account, "Standard"), Program.Items);
            stash.Place(0, 0, 0, new(1, 0, 0, Program.Rolls.Roll(ItemCatalog.Create(ringType) with { ItemLevel = 75 }, ItemRarity.Rare, rng)),
                i => Program.Items.ByHash(i.TypeHash) is { } bt ? new PlayerInventories.Shape(bt.Width, bt.Height, bt.Class) : null, out _);
            stash.AddGold(12345);
            Saves.FlushSession(charName, account, "Standard");

            // 1. Clean/idle session must issue zero SQLite flushes.
            int cleanFlushes = 0;
            for (int i = 0; i < 100; i++) cleanFlushes += Saves.FlushDirty();
            PerfBench.Record("save-flush", "idle dirty flushes", cleanFlushes, "");
            if (cleanFlushes != 0)
                throw new InvalidOperationException($"Expected 0 idle SQLite flushes, observed {cleanFlushes}");

            // 2. Dirty inventory flush latency + allocation.
            const int Flushes = 60;
            uint firstId = items.Items(PlayerInventories.MainInventory)[0].Id;
            for (int i = 0; i < 5; i++)
            {
                items.Change(PlayerInventories.MainInventory, firstId, item => item with { Quality = (byte)(i % 20) });
                Saves.FlushSession(charName, account, "Standard");
            }

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < Flushes; i++)
            {
                items.Change(PlayerInventories.MainInventory, firstId, item => item with { Quality = (byte)((i + 1) % 21) });
                Saves.FlushSession(charName, account, "Standard");
            }
            double flushMs = sw.Elapsed.TotalMilliseconds;
            long flushAlloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

            PerfBench.Record("save-flush", "dirty inventory flush us", flushMs * 1000.0 / Flushes, "us");
            PerfBench.Record("save-flush", "dirty inventory flush KB", flushAlloc / 1024.0 / Flushes, "KB");

            // 3. Verify persisted state reloads identically from SQLite.
            var loaded = CharacterSaves.Load(charName) ?? throw new InvalidOperationException("Character save missing after flush");
            if (!loaded.Inventories.TryGetValue(PlayerInventories.MainInventory, out var bag) || bag.Count < 6)
                throw new InvalidOperationException("Reloaded save lost main inventory items");
        }
        finally
        {
            Saves.UnpinAndFlushSession(charName, account, "Standard");
            PlayerInventories.Forget(charName);
            player.Closed = true;
        }
    }

    // Four concurrent players in one combat instance with 60 chasing + 140 idle monsters.
    public static void CoopFourPlayers()
    {
        PerfBench.EnsureSaves();
        var layout = FlatArena("coop_4p");
        var instance = new InstanceState();
        var players = new Player[4];
        var offsets = new (int X, int Y)[] { (240, 240), (272, 240), (240, 272), (272, 272) };
        for (int p = 0; p < 4; p++)
        {
            players[p] = MakePlayer(layout, instance, $"PerfCoop{p}_{Guid.NewGuid():N}", (uint)(p + 1));
            players[p].Walk.Teleport(offsets[p].X, offsets[p].Y, 0);
            instance.AddPlayer(players[p]);
        }

        try
        {
            var variety = Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBiteRaise")
                ?? Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")
                ?? throw new InvalidOperationException("Zombie variety missing");
            var rng = new Random(1337);
            const int Active = 60, Idle = 140;
            for (int i = 0; i < Active + Idle; i++)
            {
                int spread = i < Active ? 36 : 220;
                int x = 256 + rng.Next(-spread, spread + 1);
                int y = 256 + rng.Next(-spread, spread + 1);
                if (i >= Active && Math.Max(Math.Abs(x - 256), Math.Abs(y - 256)) < 140) x = 440;
                uint id = (uint)(0x3000 + i);
                var walk = players[0].NewMonsterWalk(id, x, y, 0, 0, unique: false);
                players[0].Area.Monsters[id] = new SpawnedMonster(variety.Name, walk, 0, 0, 1000)
                {
                    ObjectId = id,
                    Hostile = true,
                    Level = 10,
                    Variety = variety,
                };
            }

            var cadence = new MonsterAiCadence();
            double now = 0;
            // Warm-up
            for (int i = 0; i < 40; i++)
            {
                now += 0.05;
                var plan = Game.PlanMonsterAi(players[0], cadence, now);
                foreach (var (_, m, action) in plan.Swings) cadence.CompleteSwing(m, action);
            }

            const int Steps = 500;
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < Steps; i++)
            {
                now += 0.05;
                if (i % 10 == 0)
                    for (int p = 0; p < 4; p++)
                        players[p].Walk.Order(offsets[p].X + ((i / 10) % 2 == 0 ? 10 : -10), offsets[p].Y, now);
                var plan = Game.PlanMonsterAi(players[0], cadence, now);
                foreach (var (_, m, action) in plan.Swings) cadence.CompleteSwing(m, action);
            }
            double elapsedMs = sw.Elapsed.TotalMilliseconds;
            long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

            PerfBench.Record("coop-4p", "PlanMonsterAi 4p us per step", elapsedMs * 1000.0 / Steps, "us");
            PerfBench.Record("coop-4p", "PlanMonsterAi 4p KB per step", allocBytes / 1024.0 / Steps, "KB");
        }
        finally
        {
            foreach (var p in players)
            {
                p.Closed = true;
                instance.RemovePlayer(p.Id);
                PlayerInventories.Forget(p.Character.Name!);
            }
        }
    }
}
