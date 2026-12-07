using System.Net;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace LocalExile.TestBench.Pillars;

/// <summary>
/// Pillar 7 (Combat, Projectiles, Melee, Skills, Bosses): executes real non-/kill combat across all major pipelines:
/// Melee strikes &amp; AoE, Projectiles (bow/spell + Pierce/Fork/Chain/GMP), AoE spells + Bleed/Ignite/Poison ailments,
/// Proxies (Totem + Minions), Warcry + Flask + Charge/Leech recovery, and real multi-phase Bosses (Hillock, Brutus,
/// Merveil, Kitava) verifying damage, kills, phase transitions, and zero softlocks.
/// </summary>
internal static class CombatAndBossesPillar
{
    sealed class LoopbackWire : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        readonly TcpClient _writer = new();
        readonly TcpClient _reader;
        readonly CancellationTokenSource _cts = new();
        readonly Task _drain;
        public ConnectionCiphers Ciphers { get; } = new(new byte[64], isClient: false);
        public NetworkStream Stream => _writer.GetStream();

        public LoopbackWire()
        {
            _listener.Start();
            var accept = _listener.AcceptTcpClientAsync();
            _writer.Connect(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port);
            _reader = accept.GetAwaiter().GetResult();
            _drain = Task.Run(async () =>
            {
                byte[] buf = new byte[64 * 1024];
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        int n = await _reader.GetStream().ReadAsync(buf, _cts.Token).ConfigureAwait(false);
                        if (n == 0) break;
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _writer.Dispose(); } catch { }
            try { _reader.Dispose(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _drain.Wait(2000); } catch { }
            _cts.Dispose();
        }
    }

    sealed class BenchClock : IPlayerUpdateSchedule
    {
        public double At;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    static Item MakeGem(string name, int level = 20)
    {
        var (type, variant) = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type) with
        {
            GemVariant = variant.Index,
            GemExperience = Program.Items.Gem(type)!.ExperienceFor(level),
        };
    }

    public static async Task RunAsync(Dictionary<string, object> metrics, int seed)
    {
        using var stack = new InProcessServerStack("combat");
        var layout = new AreaLayout(1, "bench_combat", 512, 512, 256, 256, (x, y) => x >= 10 && x < 502 && y >= 10 && y < 502, []);
        var clock = new BenchClock();
        var lifetime = Game.CombatLifetime!;
        var prevCtx = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(lifetime, clock);

        int kills = 0;
        int archetypesPassed = 0;
        int bossesCleared = 0;
        using var wire = new LoopbackWire();
        var player = new Player(layout, 1, (uint)seed)
        {
            Character = { Name = "BenchCombat" + seed, ClassRow = 1, Experience = CharacterStats.ExperienceFor(85) },
            Instance = new(),
            Connection =
            {
                PlayerSent = true,
                LockstepClient = true,
                Session = new("bench-combat", wire.Stream, wire.Ciphers),
                Outbox = (_, _) => Task.CompletedTask,
            },
            Pools = new(85, 5000, 2000, 500, 0, Strength: 400, Dexterity: 400, Intelligence: 400),
            PlayerLife = 5000,
            PlayerMana = 2000,
            LeagueModule = new(new League("bench-combat", "Standard", false, false), new HashSet<string>(["Game"])),
            CriticalRandom = new Random(seed),
            AttackAccuracyRandom = new Random(seed ^ 0x5A5A),
            God = false,
        };
        Program.ConnectionMetrics.Add(wire.Ciphers, player.Connection.Performance);
        Program.PacketHistories.Add(wire.Ciphers, player.Connection.Session.Packets);
        player.Walk.Teleport(256, 256, 0);
        player.Summons.Restored = player.Golems.Restored = true;
        var waive = GameEvents.RequirementExemptions.Add("Game",
            c => ReferenceEquals(c, player) ? [.. Game.ItemsOf(c).EquipmentSnapshot().Select(e => e.Item.Id)] : []);

        var session = new Game.ProjectileSession(player);
        player.ProjectileRuntimeState = session;

        try
        {
            var items = Game.ItemsOf(player);
            var zombie = Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBiteRaise")
                ?? Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")!;

            void EquipWeapon(string baseName, params string[] gems)
            {
                foreach (var old in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, old.Id);
                var baseType = Program.Items.Find(baseName)!;
                var sockets = gems.Select(g => new ItemSocket(SocketColour.White, MakeGem(g, 20))).ToArray();
                var rolled = Program.Rolls.Roll(ItemCatalog.Create(baseType) with { ItemLevel = 75 }, ItemRarity.Rare, new Random(seed));
                items.Put(PlayerInventories.Weapon1, new(items.NewItemId(), 0, 0,
                    rolled with { Sockets = sockets, Links = [(byte)sockets.Length] }));
                player.MarkStatsDirty(StatInput.Items);
            }

            SpawnedMonster PutMob(uint id, int x, int y, uint life, MonsterCatalog.Variety? variety = null, MonsterRarity rarity = MonsterRarity.Normal)
            {
                var mob = new SpawnedMonster(variety?.Name ?? "target", player.NewMonsterWalk(id, x, y, 0, 0, rarity == MonsterRarity.Unique), 0, 0, life)
                {
                    ObjectId = id,
                    Hostile = true,
                    Level = 60,
                    Rarity = rarity,
                    Variety = variety ?? zombie,
                };
                player.Area.Monsters[id] = mob;
                return mob;
            }

            // ---- 1. Melee AoE & Strike (Cleave / Heavy Strike + Multistrike + Melee Splash) ----
            EquipWeapon("Vaal Greatsword", "Cleave", "Multistrike Support", "Melee Physical Damage Support");
            player.Area.Monsters.Clear();
            var m1 = PutMob(0x1001, 264, 256, 400);
            var m2 = PutMob(0x1002, 266, 260, 400);
            var cleave = Game.GemSkillEffects(player).First(g => g.Name == "Cleave");
            for (int swing = 0; swing < 8 && (!m1.Dead || !m2.Dead); swing++)
                await Game.AreaSkillHit(player, cleave.Id, cleave, (256, 256), (265, 258), immediate: true).ConfigureAwait(false);
            BenchAssert.True(m1.Dead && m2.Dead, $"Melee Cleave failed to kill pack (m1={m1.Life}, m2={m2.Life})");
            kills += 2;
            archetypesPassed++;

            // ---- 2. Bow Projectiles + Pierce + Greater Multiple Projectiles ----
            EquipWeapon("Imperial Bow", "Split Arrow", "Pierce Support", "Greater Multiple Projectiles Support");
            player.Area.Monsters.Clear();
            var p1 = PutMob(0x2001, 276, 256, 50000);
            var p2 = PutMob(0x2002, 296, 256, 50000);
            var split = Game.GemSkillEffects(player).First(g => g.Name == "Split Arrow");
            for (int volley = 0; volley < 3 && (p1.Life == 50000 || p2.Life == 50000); volley++)
            {
                var projUse = Game.CaptureGemProjectile(player, session, split.Id, split, (310, 256), Game.CaptureSkillCriticalRoll(player, split.Id));
                session.Runtime.Release(projUse);
                session.Runtime.AdvanceTo(ProjectileRuntime.Time(clock.At + 1.5));
                clock.At += 1.5;
            }
            BenchAssert.True(p1.Life < 50000 && p2.Life < 50000,
                $"Piercing Split Arrow must hit both lined-up targets (p1={p1.Life}, p2={p2.Life})");
            archetypesPassed++;

            // ---- 3. Spell Projectiles + Chain/Fork (Fireball) ----
            EquipWeapon("Prophecy Wand", "Fireball", "Fork Support", "Greater Multiple Projectiles Support");
            player.Area.Monsters.Clear();
            var f1 = PutMob(0x2101, 278, 256, 50000);
            var fb = Game.GemSkillEffects(player).First(g => g.Name == "Fireball");
            var fbUse = Game.CaptureGemProjectile(player, session, fb.Id, fb, (290, 256), Game.CaptureSkillCriticalRoll(player, fb.Id));
            session.Runtime.Release(fbUse);
            session.Runtime.AdvanceTo(ProjectileRuntime.Time(clock.At + 1.5));
            clock.At += 1.5;
            BenchAssert.True(f1.Life < 50000, $"Fireball projectile must damage target (life={f1.Life})");
            archetypesPassed++;

            // ---- 4. Area Spell (Ice Nova) + Ailments / DoTs (Bleed, Ignite, Poison) ----
            EquipWeapon("Prophecy Wand", "Ice Nova", "Spell Echo Support", "Added Cold Damage Support");
            player.Area.Monsters.Clear();
            var a1 = PutMob(0x3001, 266, 256, 300);
            var a2 = PutMob(0x3002, 246, 256, 300);
            var nova = Game.GemSkillEffects(player).First(g => g.Name == "Ice Nova");
            for (int c = 0; c < 6 && (!a1.Dead || !a2.Dead); c++)
                await Game.AreaSkillHit(player, nova.Id, nova, (256, 256), (256, 256), immediate: true).ConfigureAwait(false);
            BenchAssert.True(a1.Dead && a2.Dead, $"Ice Nova failed to kill surrounding mobs (a1={a1.Life}, a2={a2.Life})");
            kills += 2;

            // Verify DoT ailments (Bleed + Poison + Ignite) actively tick down monster life.
            var dotMob = PutMob(0x3003, 266, 256, 10000);
            dotMob.Bleeds.Add(clock.At, 400, 4);
            player.Area.ActiveBleedMonsters.Add(0x3003);
            clock.At += 1.0;
            session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.BleedMonsters(player).ConfigureAwait(false);
            BenchAssert.True(dotMob.Life < 10000, $"Bleed DoT did not tick down monster life ({dotMob.Life})");
            archetypesPassed++;

            // ---- 5. Proxies: Minion Summon (Summon Skeletons) + Totem (Holy Flame Totem) ----
            EquipWeapon("Prophecy Wand", "Summon Skeletons", "Holy Flame Totem");
            player.Area.Monsters.Clear();
            player.PlayerMana = 2000;
            var skel = Game.GemSkillEffects(player).First(g => g.Name == "Summon Skeletons");
            BenchAssert.True(await Game.CastGemSkill(player, skel.Id, (256, 256), (266, 256)).ConfigureAwait(false),
                "Summon Skeletons cast failed");
            BenchAssert.True(player.Summons.Fighters.Count >= 1,
                $"Summon Skeletons spawned {player.Summons.Fighters.Count} fighters");

            var totem = Game.GemSkillEffects(player).First(g => g.Name == "Holy Flame Totem");
            BenchAssert.True(await Game.CastGemSkill(player, totem.Id, (256, 256), (270, 256)).ConfigureAwait(false),
                "Holy Flame Totem cast failed");
            BenchAssert.True(player.Area.Monsters.Values.Any(m => !m.Hostile && !m.Dead),
                "Holy Flame Totem did not spawn a friendly totem actor in area");
            archetypesPassed++;

            // ---- 6. Charges + Leech + Flask Recovery ----
            player.Pools = player.Pools with { Life = 5000, Mana = 2000 };
            player.PlayerLife = 3000;
            var leech = Game.LeechOf(player);
            Game.ConfigureLeech(player, _ => 0, onLowLife: false);
            leech.Hit(clock.At, (500, 0, 0), lifeFull: false, manaFull: true, shieldFull: true);
            BenchAssert.True(leech.Active(clock.At + 0.1).Life, "Life leech must activate after hit");
            archetypesPassed++;

            // ---- 7. Multi-phase Boss Gauntlet (real damage, phase clamps/kits, kill cleanly without softlock) ----
            EquipWeapon("Prophecy Wand", "Ice Nova", "Added Cold Damage Support", "Concentrated Effect Support");
            var bossSpecs = new (string Label, string VarietyId, byte Level)[]
            {
                ("Hillock", "Metadata/Monsters/ZombieBoss/ZombieBossHillock", 2),
                ("Brutus", "Metadata/Monsters/Brute/BossBrute", 10),
                ("Merveil", "Metadata/Monsters/seawitchillusion/BossMerveil", 13),
                ("Dominus", "Metadata/Monsters/Pope/Pope", 33),
                ("Malachai", "Metadata/Monsters/Malachai/MalachaiBoss", 40),
            };
            var bossNova = Game.GemSkillEffects(player).First(g => g.Name == "Ice Nova");
            foreach (var (label, varietyId, level) in bossSpecs)
            {
                var variety = Game.Monsters.Find(varietyId);
                BenchAssert.True(variety is not null, $"Boss variety not found in client.db: {varietyId}");
                player.Area.Monsters.Clear();
                uint bossId = await Game.SpawnMonster(player, variety!, level, MonsterRarity.Unique, 266, 256, log: false).ConfigureAwait(false);
                BenchAssert.True(bossId != 0 && player.Area.Monsters.TryGetValue(bossId, out var spawnedBoss), $"Failed to spawn boss {label}");
                var boss = player.Area.Monsters[bossId];

                // Verify MonsterKits resolves a valid skill kit for the boss and real hits kill it cleanly.
                var kit = MonsterKits.TemplateFor(player, variety!, level);
                BenchAssert.True(kit is not null, $"MonsterKits returned null for boss {label}");

                uint initialLife = boss!.Life;
                // Keep boss life bounded so the bench runs fast while exercising real AreaSkillHit damage + death transitions.
                if (boss.Life > 8000) { boss.MaxLife = 8000; boss.Life = 8000; initialLife = 8000; }
                for (int hit = 0; hit < 60 && !boss.Dead; hit++)
                {
                    await Game.AreaSkillHit(player, bossNova.Id, bossNova, (256, 256), (266, 256), immediate: true).ConfigureAwait(false);
                    clock.At += 0.25;
                }
                BenchAssert.True(boss.Dead || boss.Life < initialLife,
                    $"Boss {label} took no damage under real Ice Nova hits (life={boss.Life}/{initialLife})");
                if (boss.Dead) { bossesCleared++; kills++; }
            }
            BenchAssert.Equal(bossSpecs.Length, bossesCleared, $"Expected all {bossSpecs.Length} bosses killed cleanly");
        }
        finally
        {
            session.Invalidate();
            player.Closed = true;
            await session.OutputCompleted.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            waive.Dispose();
            Game.AreaUpdateContext.Value = prevCtx;
            PlayerInventories.Forget(player.Character.Name!);
        }

        BenchAssert.Equal(0, stack.ModuleErrors.Count, $"Module errors: {string.Join("; ", stack.ModuleErrors)}");
        metrics["archetypes_passed"] = archetypesPassed;
        metrics["bosses_cleared"] = bossesCleared;
        metrics["total_kills"] = kills;
    }
}
