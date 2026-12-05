using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using League = GameServer.Core.Accounts.League;
namespace GameServer.Gateway.Tests;
public class DamageTakenTriggerTests
{
    [Fact]
    public async Task Triggered_shock_nova_draws_once_per_pulse_and_hand_cast_draws_none()
    {
        static async Task AdvanceAndDrain(Player player, Game.ProjectileSession session, double seconds)
        {
            long target = GameServer.Core.Projectiles.ProjectileRuntime.Time(Game.AreaTime(player) + seconds);
            session.AdvanceTo(target);
            session.AdvanceTo(target + GameServer.Core.Projectiles.ProjectileRuntime.Time(seconds));
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
            await done.Task;
        }
        static List<uint> CreatedObjects(Player player, uint fromExclusive, uint toExclusive) =>
            Enumerable.Range((int)fromExclusive + 1, (int)(toExclusive - fromExclusive - 1))
                .Select(i => (uint)i).Where(player.Area.Objects.Has).ToList();

        // 1. Hand-cast Shock Nova draws its own cast clip on the client: zero server EffectObjects.
        int handCastCount, cwdtCount, processionCount;
        using (var f = new TriggeredSummonTests.Fixture())
        {
            f.Player.ProjectileRuntime = f.Session;
            ushort snId = f.Equip(("Shock Nova", 1)).Single();
            var gem = Game.GemSkillEffects(f.Player).Single(g => g.Id == snId);
            uint before = f.Player.TakeObjectId();
            var sacrifice = new Game.SacrificeUse(f.Player, snId, gem.Effect, gem.Gem, triggered: false);
            f.Session.ScheduleSpatialSpell(gem, (100, 100), (105, 100), 0, () => true, sacrifice, null);
            await AdvanceAndDrain(f.Player, f.Session, 1.0);
            uint after = f.Player.TakeObjectId();
            handCastCount = CreatedObjects(f.Player, before, after).Count;
        }

        // 2. Triggered Shock Nova (CWDT) draws circle + donut once per pulse (2 effects, not 4).
        using (var f = new TriggeredSummonTests.Fixture())
        {
            f.Player.ProjectileRuntime = f.Session;
            ushort snId = f.Equip(("Shock Nova", 1), ("Cast when Damage Taken Support", 1)).First();
            int threshold = Game.SupportedSkill(f.Player, snId).Stats[Stat.CastOnDamageTakenThreshold];
            uint before = f.Player.TakeObjectId();
            Game.RecordDamageTakenTriggers(f.Player, threshold, 1000);
            Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            await AdvanceAndDrain(f.Player, f.Session, 1.0);
            uint after = f.Player.TakeObjectId();
            cwdtCount = CreatedObjects(f.Player, before, after).Count;
        }

        // 3. Triggered Shock Nova of Procession (ShockNovaAltX) draws once per offset pulse.
        using (var f = new TriggeredSummonTests.Fixture())
        {
            f.Player.ProjectileRuntime = f.Session;
            ushort snId = f.Equip(("Shock Nova of Procession", 1), ("Cast when Damage Taken Support", 1)).First();
            int threshold = Game.SupportedSkill(f.Player, snId).Stats[Stat.CastOnDamageTakenThreshold];
            uint before = f.Player.TakeObjectId();
            Game.RecordDamageTakenTriggers(f.Player, threshold, 1000);
            Game.ReleaseDamageTakenTriggers(f.Player, f.Session);
            await AdvanceAndDrain(f.Player, f.Session, 2.0);
            uint after = f.Player.TakeObjectId();
            processionCount = CreatedObjects(f.Player, before, after).Count;
        }

        Assert.Equal((0, 2, 6), (handCastCount, cwdtCount, processionCount));
    }

    [Fact]
    public void Cwdt_is_trigger_only_and_native_level_limit_preserves_manual_high_level_spell()
    {
        WithCharacter(player =>
        {
            Equip(player, "SupportGemCastOnDamageTaken");
            var gem = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball");
            Assert.Contains("trigger", Game.GemSkillInstanceDisabled(player, gem.Effect, gem.Id) ?? "");
            player.Clock.Start();
            int action = player.ActionCount; bool sideEffects = false;
            Assert.False(Game.TryBeginSkillCooldownUse(player, gem.Id, gem.Effect, null, false,
                () => sideEffects = true, out _));
            Assert.False(sideEffects); Assert.Equal(action, player.ActionCount);
            var support = Game.SupportedSkill(player, gem.Id).Supports.Single();
            Assert.Empty(Game.Supports.Resolve(gem.Effect, [support.Gem], Game.SkillsFor(player), activeLevel: 20));
            Assert.NotEmpty(Game.Supports.Resolve(gem.Effect, [support.Gem with { Level = 20 }], Game.SkillsFor(player), activeLevel: 20));
            foreach (string triggerId in new[] { "SupportCastOnCritTriggered", "SupportCastWhileChannellingTriggered" })
            {
                var effect = Game.Supports.Effects.Single(e => e.Id == triggerId);
                var applied = Game.Supports.Resolve(gem.Effect, [new(effect.Row, 1, 0, 1)], Game.SkillsFor(player));
                Assert.Contains("trigger", Game.TriggerOnlyReason(Game.SupportedSkill(player, gem.Id) with { Supports = applied }) ?? "");
            }
            Item Levelled(string name, int level)
            {
                var item = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/" + name)!);
                return item with { GemExperience = Program.Items.Gem(Program.Items.ByHash(item.TypeHash)!)!.ExperienceFor(level) };
            }
            var host = Game.ItemsOf(player).Items(PlayerInventories.Weapon1).Single();
            Game.ItemsOf(player).Change(PlayerInventories.Weapon1, host.Id, item => item with
            { Sockets = [new(SocketColour.White, Levelled("SkillGemImmortalCall", 3)),
                new(SocketColour.White, Levelled("SupportGemCastOnDamageTaken", 1)),
                new(SocketColour.White, Levelled("SupportGemAdditionalLevel", 2))], Links = [3] });
            var call = Game.GemSkillEffects(player).Single();
            Assert.Equal(4, Game.SupportedSkill(player, call.Id).Level);
            Assert.Contains("damage is taken", Game.TriggerOnlyReason(Game.SupportedSkill(player, call.Id))!);
            // Bonus levels change the spell, not its gem's required player level. A real level-up does change it.
            Game.ItemsOf(player).Change(PlayerInventories.Weapon1, host.Id, item => item with
            { Sockets = [item.Sockets[0] with { Gem = Levelled("SkillGemImmortalCall", 4) }, .. item.Sockets.Skip(1)] });
            Assert.Null(Game.TriggerOnlyReason(Game.SupportedSkill(player, call.Id)));
        });
    }
    static void VerifyNonProjectile(Player player, Game.ProjectileSession session)
    {
        foreach (var item in Game.ItemsOf(player).Items(PlayerInventories.Weapon1).ToArray())
            Game.ItemsOf(player).Remove(PlayerInventories.Weapon1, item.Id);
        Equip(player, "SupportGemCastOnDamageTaken", "SkillGemIceNova");
        var nova = Game.GemSkillEffects(player).Single(g => g.Name == "Ice Nova");
        Assert.True(Game.TriggerPayloadAvailable(player, Game.SupportedSkill(player, nova.Id)));
        Assert.Null(Game.GemSkillInstanceDisabled(player, nova.Effect, nova.Id, triggered: true));
        var origin = player.Walk.Position(0);
        var victim = new SpawnedMonster("trigger-target", new(origin.X + 1, origin.Y, 0), 0, 0, 100000)
            { Hostile = true };
        var friendly = new SpawnedMonster("friendly", new(origin.X, origin.Y, 0), 0, 0, 100000) { Hostile = false };
        player.Area.Monsters[0x800abcd] = victim; player.Area.Monsters[0x800abce] = friendly;
        int action = player.ActionCount;
        Game.ReleaseTriggeredNonProjectile(player, session, nova.Id, (1000, 1000), () => false).GetAwaiter().GetResult();
        Assert.Equal(100000u, victim.Life);
        Game.ReleaseTriggeredNonProjectile(player, session, nova.Id, (1000, 1000), () => true).GetAwaiter().GetResult();
        Assert.True(victim.Life < 100000); // Self-centred nova ignores the remote aim.
        Assert.Equal(100000u, friendly.Life);
        Assert.Equal(action, player.ActionCount);
        foreach (var item in Game.ItemsOf(player).Items(PlayerInventories.Weapon1).ToArray())
            Game.ItemsOf(player).Remove(PlayerInventories.Weapon1, item.Id);
        Equip(player, "SupportGemCastOnDamageTaken", "SkillGemFlammability");
        var curse = Game.GemSkillEffects(player).Single(g => g.Name == "Flammability");
        Assert.True(Game.TriggerPayloadAvailable(player, Game.SupportedSkill(player, curse.Id)));
        Game.ReleaseTriggeredNonProjectile(player, session, curse.Id, origin, () => true).GetAwaiter().GetResult();
        Assert.Single(victim.Curses.All);
        Assert.Empty(friendly.Curses.All);
        Assert.True(victim.Effects[Stat.BaseFireDamageResistancePct] < 0);
        Assert.Equal(action, player.ActionCount);
    }
    static void VerifyAwakenedCriticalTrigger()
    {
        WithCharacter(player =>
        {
            player.Clock.Start(); EquipLinkedSpells(player, awakened: true);
            var attack = Game.GemSkillEffects(player).Single(s => s.Name == "Kinetic Blast");
            var spell = Game.GemSkillEffects(player).Single(s => s.Name == "Fireball");
            Assert.Equal(10, Game.SupportedSkill(player, spell.Id).Stats[Stat.BaseSpellCooldownSpeedPlusPct]);
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start();
            using var writer = new System.Net.Sockets.TcpClient(); writer.Connect((System.Net.IPEndPoint)listener.LocalEndpoint);
            using var reader = listener.AcceptTcpClient();
            player.Connection.Session = new("coc-test", writer.GetStream(), new ConnectionCiphers(new byte[64], false));
            var session = new Game.ProjectileSession(player);
            try
            {
                var source = Game.CaptureCriticalTriggerSource(player, attack.Id);
                Assert.NotNull(source);
                Assert.True(Game.ReleaseCriticalTrigger(player, session, source, true, true, (20, 0), 10));
                Assert.True(Game.ReleaseCriticalTrigger(player, session, source, true, true, (20, 0), 10));
                Assert.False(Game.ReleaseCriticalTrigger(player, session, source, true, true, (20, 0), 10.135));
                Assert.True(Game.ReleaseCriticalTrigger(player, session, source, true, true, (20, 0), 10.137));
            }
            finally { session.Invalidate(); player.Connection.WorldOutput.Close(); }
        });
    }
    [Fact]
    public void Cast_on_crit_keeps_socket_order_when_alternating_attacks()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var clock = new FixedAreaClock(f.Lifetime);
        f.Equip(("Heavy Strike", 1), ("Glacial Hammer", 1), ("Fireball", 1), ("Freezing Pulse", 1),
            ("Cast On Critical Strike Support", 1));
        var gems = Game.GemSkillEffects(f.Player).ToDictionary(gem => gem.Name, gem => gem.Id);
        var heavy = Assert.IsType<Game.LinkedTriggerSource>(Game.CaptureCriticalTriggerSource(f.Player, gems["Heavy Strike"]));
        var glacial = Assert.IsType<Game.LinkedTriggerSource>(Game.CaptureCriticalTriggerSource(f.Player, gems["Glacial Hammer"]));
        ushort fireball = gems["Fireball"], pulse = gems["Freezing Pulse"];
        Assert.Equal(new[] { fireball, pulse }, heavy.Spells.Select(spell => spell.Skill));
        Assert.Equal(new[] { fireball, pulse }, glacial.Spells.Select(spell => spell.Skill));

        Assert.True(Game.ReleaseCriticalTrigger(f.Player, f.Session, heavy, true, true, (120, 100), 10));
        f.Session.AdvanceTo(0);
        Assert.Equal(fireball, Assert.IsType<ProjectileOffense>(Assert.Single(f.Session.Runtime.Projectiles).Use.Payload).SourceSkill);

        Assert.False(Game.ReleaseCriticalTrigger(f.Player, f.Session, glacial, false, true, (120, 100), 11));
        Assert.True(Game.ReleaseCriticalTrigger(f.Player, f.Session, glacial, true, true, (120, 100), 11));
        f.Session.AdvanceTo(0);
        Assert.Equal(new[] { fireball, pulse }, f.Session.Runtime.Projectiles
            .Select(projectile => Assert.IsType<ProjectileOffense>(projectile.Use.Payload).SourceSkill));

        Assert.True(Game.ReleaseCriticalTrigger(f.Player, f.Session, heavy, true, true, (120, 100), 12));
        f.Session.AdvanceTo(0);
        Assert.Equal(new[] { fireball, pulse, fireball }, f.Session.Runtime.Projectiles
            .Select(projectile => Assert.IsType<ProjectileOffense>(projectile.Use.Payload).SourceSkill));
    }

    // Cast on Melee Kill: only a hostile kill by the linked melee attack releases the next linked spell.
    [Fact]
    public void Cast_on_melee_kill_releases_linked_spells_only_on_hostile_melee_kills()
    {
        WithCharacter(player =>
        {
            player.Clock.Start();
            var names = new[] { "SkillGemCleave", "SkillGemFireball", "SkillGemFreezingPulse", "SupportGemCastOnKill" };
            var robe = ItemCatalog.Create(Program.Items.Find("Simple Robe")!) with
            { Sockets = [.. names.Select(n => new ItemSocket(SocketColour.White,
                ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/" + n)!)))], Links = [4] };
            Game.ItemsOf(player).Add(PlayerInventories.BodyArmour, 0, 0, robe);
            Game.ItemsOf(player).Add(PlayerInventories.Weapon1, 0, 0, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!));
            var attack = Game.GemSkillEffects(player).Single(s => s.Name == "Cleave");
            var fireball = Game.GemSkillEffects(player).Single(s => s.Name == "Fireball");
            var pulse = Game.GemSkillEffects(player).Single(s => s.Name == "Freezing Pulse");
            Assert.Null(Game.CaptureCriticalTriggerSource(player, attack.Id));
            var source = Assert.IsType<Game.LinkedTriggerSource>(Game.CaptureMeleeKillTriggerSource(player, attack.Id));
            Assert.Equal(new[] { fireball.Id, pulse.Id }, source.Spells.Select(s => s.Skill));
            Assert.Contains("melee attack's kill", Game.TriggerOnlyReason(Game.SupportedSkill(player, fireball.Id))!);
            Assert.Null(Game.TriggerOnlyReason(Game.SupportedSkill(player, attack.Id)));
            Assert.Equal(1.2, GemSupportDamage.Multipliers(GameServer.Core.World.DamageTypeHistory.Fire,
                [(Stat.SupportCastOnMeleeKillSpellDamagePlusPctFinal, 20)], new HashSet<int> { 1 }).GeneralOrPhysical, 9);
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start();
            using var writer = new System.Net.Sockets.TcpClient(); writer.Connect((System.Net.IPEndPoint)listener.LocalEndpoint);
            using var reader = listener.AcceptTcpClient();
            player.Connection.Session = new("comk-test", writer.GetStream(), new ConnectionCiphers(new byte[64], false));
            var session = new Game.ProjectileSession(player);
            try
            {
                int action = player.ActionCount; uint mana = player.PlayerMana;
                Assert.False(Game.ReleaseMeleeKillTrigger(player, session, source, false, true, (20, 0), 10));
                Assert.False(Game.ReleaseMeleeKillTrigger(player, session, source, true, false, (20, 0), 10));
                Assert.Equal(mana, player.PlayerMana);
                Assert.True(Game.ReleaseMeleeKillTrigger(player, session, source, true, true, (20, 0), 10));
                session.AdvanceTo(0);
                var first = Assert.IsType<ProjectileOffense>(Assert.Single(session.Runtime.Projectiles).Use.Payload);
                Assert.Equal(fireball.Id, first.SourceSkill); Assert.False(first.ClientPredicted);
                Assert.True(player.PlayerMana < mana);
                Assert.True(Game.ReleaseMeleeKillTrigger(player, session, source, true, true, (20, 0), 10));
                session.AdvanceTo(0);
                Assert.Contains(session.Runtime.Projectiles, p => ((ProjectileOffense)p.Use.Payload!).SourceSkill == pulse.Id);
                Assert.Equal(action, player.ActionCount);
            }
            finally { session.Invalidate(); player.Connection.WorldOutput.Close(); }
        });
    }
    static void EquipLinkedSpells(Player player, bool channel = false, bool awakened = false)
    {
        var names = channel
            ? new[] { "SkillGemCyclone", "SkillGemFireball", "SkillGemFreezingPulse", "SupportGemCastWhileChannelling" }
            : new[] { "SkillGemKineticBlast", "SkillGemFireball", "SkillGemFreezingPulse", awakened ? "SupportGemCastOnCritPlus" : "SupportGemCastOnCrit" };
        var robe = ItemCatalog.Create(Program.Items.Find("Simple Robe")!) with
        { Sockets = [.. names.Select(n => new ItemSocket(SocketColour.White,
            ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/" + n)!)))], Links = [4] };
        Game.ItemsOf(player).Add(PlayerInventories.BodyArmour, 0, 0, robe);
        Game.ItemsOf(player).Add(PlayerInventories.Weapon1, 0, 0, ItemCatalog.Create(Program.Items.Find(channel ? "Rusted Sword" : "Driftwood Wand")!));
    }
    static void Equip(Player player, string support, string active = "SkillGemFireball")
    {
        var fireball = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/" + active)!);
        var trigger = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/" + support)!);
        var wand = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!) with
        { Sockets = [new(SocketColour.White, fireball), new(SocketColour.White, trigger)], Links = [2] };
        Game.ItemsOf(player).Add(PlayerInventories.Weapon1, 0, 0, wand);
    }
    sealed class ZeroCritical : Random { public override int Next(int maxValue) => 0; }
    static void WithCharacter(Action<Player> run)
    {
        string path = Path.Combine(Path.GetTempPath(), $"cwdt-{Guid.NewGuid():N}.db");
        var old = Program.GameLogicOrNull; var oldLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game"); Game.CombatLifetime = lifetime; Saves.Open(path);
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = new Player(new(1, "cwdt", 1000, 1000, 100, 100, null, []), 1, 1)
        {
          CriticalRandom = new ZeroCritical(),
          Character = { Name = "Cwdt" + Guid.NewGuid().ToString("N") },
          PlayerLife = 1000,
          PlayerMana = 1000,
          Instance = new(),
          Pools = new(100, 1000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
          LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"]))
      };
        using var waived = TestRequirements.Waive(player);
        player.Clock.Stop();
        try { using (Game.ProjectileMutation(player, advance: false)) run(player); }
        finally { PlayerInventories.Forget(player.Character.Name!); lifetime.Stop(_ => { }); Game.CombatLifetime = oldLifetime; Program.SetGameLogic(old!); TestEnvironment.ReleaseSaves(path); }
    }
}
