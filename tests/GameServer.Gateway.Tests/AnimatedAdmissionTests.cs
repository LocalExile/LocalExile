using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

public sealed class AnimatedAdmissionTests
{
    [Fact]
    public void Equipment_admission_keeps_guardians_melee_and_weapon_variants_disjoint()
    {
        var player = new Player(new(1, "admission", 1000, 1000, 100, 100, null, []), 1, 1);
        var gem = new Game.SupportedGem(0, 20, 0, [], new Dictionary<uint, int>()
            { [Stat.AnimateItemMaximumLevelRequirement] = 100 });
        var catalog = new SummonCatalog();
        Item Make(string name) => ItemCatalog.Create(Program.Items.Find(name)!);
        var sword = Make("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1");
        var bow = Make("Crude Bow"); var wand = Make("Driftwood Wand");
        byte Slot(string effect, Item item) => Game.AnimatedItemSlot(player, catalog.Find(effect)!, gem, item);
        Assert.Equal(2, Slot("AnimateGuardian", sword));
        Assert.Equal(1, Slot("AnimateGuardian", Make("Plate Vest")));
        Assert.Equal(0, Slot("AnimateGuardian", bow)); Assert.Equal(0, Slot("AnimateGuardian", wand));
        Assert.Equal(2, Slot("AnimateWeapon", sword)); Assert.Equal(0, Slot("AnimateWeapon", bow));
        Assert.Equal(0, Slot("AnimateWeaponAltY", sword));
        Assert.Equal(2, Slot("AnimateWeaponAltY", bow)); Assert.Equal(2, Slot("AnimateWeaponAltY", wand));
        var six = Enumerable.Repeat(new ItemSocket(SocketColour.White, null), 6).ToArray();
        Assert.Equal(0, Slot("AnimateWeapon", sword with { Sockets = six }));
        Assert.Equal(0, Slot("AnimateWeaponAltY", bow with { Sockets = six }));
        Assert.Equal(0, Slot("AnimateWeapon", sword with { Identified = false }));
        Assert.Equal(0, Slot("AnimateGuardian", sword with { Identified = false }));
        var limited = gem with { Stats = new Dictionary<uint, int>() { [Stat.AnimateItemMaximumLevelRequirement] = 1 } };
        Assert.Equal(0, Game.AnimatedItemSlot(player, catalog.Find("AnimateWeapon")!, limited, Make("Jewelled Foil")));
    }

    [Fact]
    public async Task Rejected_or_private_equipment_stays_on_the_ground_and_valid_equipment_is_taken_once()
    {
        using var f = new Fixture();
        Item Make(string name) => ItemCatalog.Create(Program.Items.Find(name)!);
        var sword = Make("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1");
        var bow = Make("Crude Bow");
        var six = Enumerable.Repeat(new ItemSocket(SocketColour.White, null), 6).ToArray();
        foreach (var (effect, item) in new[] { ("AnimateGuardian", bow), ("AnimateWeaponAltY", sword),
            ("AnimateWeapon", bow), ("AnimateWeapon", sword with { Sockets = six }),
            ("AnimateWeaponAltY", bow with { Sockets = six }), ("AnimateWeapon", sword with { Identified = false }) })
        {
            var drop = new WorldItemObject(100, 100, item); uint id = f.Player.Instance.Ground.Add(drop);
            Assert.Equal(0u, await f.Summon(effect, id));
            Assert.Same(drop, f.Player.Instance.Ground.Get(id)); Assert.Empty(f.Player.Summons.Fighters);
            f.Player.Instance.Ground.Take(id);
        }
        var hidden = new WorldItemObject(100, 100, sword);
        uint hiddenId = f.Player.Instance.Ground.Add(hidden, new object(), shared: false);
        Assert.Equal(0u, await f.Summon("AnimateWeapon", hiddenId));
        Assert.Equal(0u, await f.Summon("AnimateWeapon", 0));
        Assert.Same(hidden, f.Player.Instance.Ground.Get(hiddenId));
        var valid = new WorldItemObject(100, 100, sword); uint ground = f.Player.Instance.Ground.Add(valid);
        uint animated = await f.Summon("AnimateWeapon", ground);
        Assert.NotEqual(0u, animated); Assert.Null(f.Player.Instance.Ground.Get(ground));
        Assert.Equal(0u, await f.Summon("AnimateWeapon", ground));
        Assert.Single(f.Player.Summons.Fighters);
    }

    [Fact]
    public async Task Guardian_death_keeps_saved_equipment_and_blocks_both_variants_for_that_character_in_the_instance()
    {
        using var f = new Fixture();
        var sword = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!);
        uint drop = f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, sword));
        uint id = await f.Summon("AnimateGuardian", drop);
        var guardian = f.Player.Summons.Fighters[id];
        Game.GolemDieLocked(f.Player, guardian, 1);
        await Game.SummonsTick(f.Player, 1);
        Assert.False(f.Player.Summons.Fighters.ContainsKey(id));
        Assert.Same(sword, f.Player.Summons.GuardianEquipment[2]);
        Assert.NotNull(CharacterSaves.ModuleData(f.Player.Character.Name!, "Game.AnimatedGuardianEquipment"));

        var nextDrop = new WorldItemObject(100, 100, sword);
        uint next = f.Player.Instance.Ground.Add(nextDrop);
        Assert.Equal(0u, await f.Summon("AnimateGuardian", next));
        Assert.Same(nextDrop, f.Player.Instance.Ground.Get(next));

        Player Arrive(InstanceState instance, string character) => new(f.Player.Layout, 1, 1)
            { Instance = instance, Character = { Name = character } };
        foreach (string effect in new[] { "AnimateGuardian", "AnimateGuardianAltX" })
        {
            int row = Program.Skills.EffectRow(effect);
            Assert.NotNull(Game.ActorSkillDisabledCore(Arrive(f.Player.Instance, f.Player.Character.Name!), row, null));
            Assert.Null(Game.ActorSkillDisabledCore(Arrive(new(), f.Player.Character.Name!), row, null));
            Assert.Null(Game.ActorSkillDisabledCore(Arrive(f.Player.Instance, "OtherGuardianOwner"), row, null));
        }
    }

    [Fact]
    public async Task Guardian_can_use_its_retained_equipment_after_dying_in_a_hideout()
    {
        var hideout = HideoutCatalog.Default!;
        using var f = new Fixture(new(hideout.AreaHash16, hideout.AreaId, 1000, 1000, 100, 100, null, []));
        var sword = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!);
        uint drop = f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, sword));
        uint id = await f.Summon("AnimateGuardian", drop);
        Game.GolemDieLocked(f.Player, f.Player.Summons.Fighters[id], 1);
        await Game.SummonsTick(f.Player, 1);
        uint returned = await f.Summon("AnimateGuardian", 0);
        Assert.NotEqual(0u, returned);
        Assert.Same(sword, f.Player.Summons.Fighters[returned].Equipment[2]);
    }

    [Fact]
    public async Task Guardian_unique_auras_and_divinity_work()
    {
        await Guardian_with_Garb_of_the_Ephemeral_gains_Divine_Charges_and_Divinity_with_size_and_buffs();
        await Guardian_unique_ally_and_enemy_auras_reach_player_guardian_and_nearby_enemies();
    }

    static async Task Guardian_with_Garb_of_the_Ephemeral_gains_Divine_Charges_and_Divinity_with_size_and_buffs()
    {
        using var f = new Fixture();
        var garb = Game.Uniques.Create("Garb of the Ephemeral", new Random(1))! with { Identified = true };
        uint drop = f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, garb));
        uint id = await f.Summon("AnimateGuardian", drop);
        Assert.NotEqual(0u, id);
        var guardian = f.Player.Summons.Fighters[id];
        Assert.Equal(100, guardian.Gear.GetValueOrDefault(Stat.GainDivineChargeOnHitPct));
        Assert.Equal(10, guardian.Gear.GetValueOrDefault(Stat.MaximumDivineCharges));

        // Spawn a target monster and have the AG hit it 10 times (1s apart).
        var target = new SpawnedMonster("divinity-target", new(100, 100, 0), 0, 0, 100_000) { Hostile = true };
        f.Player.Area.Monsters[999u] = target;
        var ability = guardian.Abilities[0];
        for (int i = 1; i <= 9; i++)
        {
            Assert.True(Game.GolemHitLocked(f.Player, guardian, ability, 999u, target, i * 1.1));
            f.Player.Area.Stats.Publish();
            Assert.Equal(i, f.Player.Area.Stats.WrittenValue(id, Stat.CurrentDivineCharges));
            Assert.True(f.Player.Area.Buffs.Has(id, 34, id));
            Assert.False(f.Player.Area.Buffs.Has(id, 1292, id));
        }

        // 10th hit consumes all 10 Divine Charges and grants Divinity (+20% actor scale, 75% more ele dmg, 25% less ele taken, curse immune).
        Assert.True(Game.GolemHitLocked(f.Player, guardian, ability, 999u, target, 11.0));
        f.Player.Area.Stats.Publish();
        Assert.Equal(0, f.Player.Area.Stats.WrittenValue(id, Stat.CurrentDivineCharges));
        Assert.False(f.Player.Area.Buffs.Has(id, 34, id));
        Assert.True(f.Player.Area.Buffs.Has(id, 1292, id));
        Assert.Equal(20, guardian.Monster.Effects.ActorScalePct);
        Assert.Equal(20, f.Player.Area.Stats.WrittenValue(id, Stat.ActorScalePlusPct));
        Assert.Equal(75, guardian.Monster.Effects[Stat.DivinityElementalDamagePlusPctFinal]);
        Assert.Equal(-25, guardian.Monster.Effects[Stat.DivinityElementalDamageTakenPlusPctFinal]);
        Assert.Equal(1, guardian.Monster.Effects[Stat.ImmuneToCurses]);

        // After 10s Divinity expires and scale returns to 0.
        await Game.SummonsTick(f.Player, 22.0);
        f.Player.Area.Stats.Publish();
        Assert.False(f.Player.Area.Buffs.Has(id, 1292, id));
        Assert.Equal(0, guardian.Monster.Effects.ActorScalePct);
        Assert.Equal(0, f.Player.Area.Stats.WrittenValue(id, Stat.ActorScalePlusPct));
    }

    static async Task Guardian_unique_ally_and_enemy_auras_reach_player_guardian_and_nearby_enemies()
    {
        using var f = new Fixture(playerId: 0x20000001u);
        using var reading = new CancellationTokenSource();
        var inbox = new ClientInbox();
        f.Player.Frames.Attach(f.Player, inbox, reading);
        try
        {
            await f.Player.Frames.Run(async () =>
            {
                var garb = Game.Uniques.Create("Garb of the Ephemeral", new Random(1))! with { Identified = true };
                var crown = Game.Uniques.Create("Crown of the Tyrant", new Random(1))! with
                {
                    Identified = true,
                    Sockets = [new(SocketColour.Red)],
                };
                var legacy = Game.Uniques.Create("Legacy of Fury", new Random(1))! with { Identified = true };

                uint id = await f.Summon("AnimateGuardian", f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, garb)));
                id = await f.Summon("AnimateGuardian", f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, crown)));
                id = await f.Summon("AnimateGuardian", f.Player.Instance.Ground.Add(new WorldItemObject(100, 100, legacy)));
                Assert.NotEqual(0u, id);
                var guardian = f.Player.Summons.Fighters[id];

                // Place a hostile enemy within 20 cells of the AG and sync auras.
                var at = guardian.Monster.Walk.Position(1.0);
                var enemy = new SpawnedMonster("ag-aura-target", new(at.X + 10, at.Y, 0), 0, 0, 10_000) { Hostile = true };
                f.Player.Area.Monsters[888u] = enemy;
                await Game.PlayerMinionsTick(f.Player, 1.0);
                Game.PlaceWalkers([f.Player], 1.0, f.Player.Area.Grid);
                f.Player.Area.Zones.Update(true);
                await Game.SummonsTick(f.Player, 2.0);

                // Player receives Garb's action-speed floor and Crown of the Tyrant's Red-socket flat Fire damage.
                var playerStats = Game.CharacterPlayerStats(f.Player);
                Assert.Equal(1, playerStats.GetValueOrDefault(Stat.ActionSpeedCannotBeReducedBelowBase));
                Assert.Equal(64, playerStats.GetValueOrDefault(Stat.GlobalMinimumAddedFireDamage));
                Assert.Equal(96, playerStats.GetValueOrDefault(Stat.GlobalMaximumAddedFireDamage));

                // AG itself receives Crown of the Tyrant's flat Fire damage (AffectsSource = true), but NOT Garb's "Nearby Allies" no-slow.
                var agAuras = Game.MinionAuraStats(f.Player, guardian);
                Assert.Equal(64, agAuras.GetValueOrDefault(Stat.GlobalMinimumAddedFireDamage));
                Assert.Equal(96, agAuras.GetValueOrDefault(Stat.GlobalMaximumAddedFireDamage));
                Assert.Equal(0, agAuras.GetValueOrDefault(Stat.ActionSpeedCannotBeReducedBelowBase));

                // Nearby enemy receives Garb cannot-crit, Crown -10% all resist, and Legacy of Fury Scorch.
                Assert.True(f.Player.Area.Buffs.Has(888u, 1290, id)); // high_templar_unique_aura_cannot_crit
                Assert.True(f.Player.Area.Buffs.Has(888u, 1202, id)); // unique_reduced_enemy_all_resistance
                Assert.True(f.Player.Area.Buffs.Has(888u, 2090, id)); // unique_legacy_of_fury_scorched
                var fireRes = Game.MonsterHitResistance(enemy, GameServer.Core.World.DamageType.Fire, default, 1.0);
                Assert.True(fireRes.Value <= -29, $"Expected Crown (-10) + Legacy of Fury Scorch (-19..-22), got {fireRes.Value}");
                var chaosRes = Game.MonsterHitResistance(enemy, GameServer.Core.World.DamageType.Chaos, default, 1.0);
                Assert.Equal(-10, chaosRes.Value);
            });
        }
        finally
        {
            inbox.Complete();
            f.Player.Frames.Detach(f.Player);
        }
    }

    internal sealed class Fixture : IDisposable
    {
        readonly string save = Path.Combine(Path.GetTempPath(), $"animated-admission-{Guid.NewGuid():N}.db");
        readonly IGameLogic? previous = Program.GameLogicOrNull;
        readonly GameServer.Modding.IModuleLifetime? previousLifetime = Game.CombatLifetime;
        readonly ModuleLifetime lifetime = new("Game");
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly TcpClient writer = new(), reader;
        readonly Task drain;
        internal readonly ConnectionCiphers Ciphers = new(new byte[64], false);
        internal NetworkStream Stream => writer.GetStream();
        internal readonly Player Player;
        internal Fixture(AreaLayout? layout = null, uint playerId = 1)
        {
            Player = new(layout ?? new(1, "animate", 1000, 1000, 100, 100, null, []), playerId, 1)
            {
                Character = { Name = "Animate" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(100) },
                Instance = new(),
                PlayerLife = 10000,
                PlayerMana = 10000,
                Connection = { PlayerSent = true },
                Pools = new(100, 10000, 10000, 2, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
                LeagueModule = new(new League("animate-test", "Standard", false, false), new HashSet<string>(["Game"]))
            };
            Saves.Open(save); Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
            Player.Clock.Start(); Player.Summons.Restored = Player.Golems.Restored = true;
            TestRequirements.Waive(Player);
            Item Gem(string name)
            {
                var type = Program.Items.FindGem(name)!.Value;
                return ItemCatalog.Create(type.Type) with { GemVariant = type.Variant.Index,
                    GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(20) };
            }
            var host = ItemCatalog.Create(Program.Items.Find("Gnarled Branch")!) with
            {
                Sockets = new[] { "Animate Weapon", "Animate Guardian", "Animate Weapon of Ranged Arms" }
                    .Select(n => new ItemSocket(SocketColour.White, Gem(n))).ToArray(), Links = [1, 1, 1]
            };
            Game.ItemsOf(Player).Put(PlayerInventories.Weapon1, new(1, 0, 0, host));
            listener.Start(); var accept = listener.AcceptTcpClientAsync();
            writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            reader = accept.GetAwaiter().GetResult();
            Player.Connection.Session = new("test", Stream, Ciphers);
            drain = Task.Run(async () => { try { var bytes = new byte[65536]; while (await reader.GetStream().ReadAsync(bytes) > 0) { } }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } });
        }
        internal Task<uint> Summon(string effect, uint target)
        {
            ushort source = Game.GemSkillEffects(Player).Single(g => Program.Skills.EffectId(g.Effect) == effect).Id;
            return Game.SummonFighter(Player, source, Game.SummonData.Find(effect)!, (100, 100), target);
        }
        public void Dispose()
        {
            Player.Closed = true; lifetime.Stop(_ => { });
            PlayerInventories.Forget(Player.Character.Name!); Game.CombatLifetime = previousLifetime; Program.SetGameLogic(previous!);
            reader.Dispose(); writer.Dispose(); listener.Stop(); drain.GetAwaiter().GetResult(); TestEnvironment.ReleaseSaves(save);
        }
    }
}
