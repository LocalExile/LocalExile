using GameServer.Core.Protocol.Instance;
using GameServer.Core.Accounts;
using GameServer.Core.World;
using GameServer.Core.Projectiles;
using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;
public sealed class SpellTotemExecutionTests
{
    internal static Player PlayerOf(string name)
    {
        var player = new Player(new(1, name, 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Connection = { LockstepClient = false },
            Character = { Name = name, Experience = CharacterStats.ExperienceFor(100) },
            PlayerLife = 1000,
            PlayerMana = 1000,
            Instance = new(),
            Pools = new(100, 1000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"]))
        };
        TestRequirements.Waive(player);
        return player;
    }

    static Item Gem(string name) => ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/" + name)
        ?? Program.Items.FindGem(name)!.Value.Type);
    static ushort Equip(Player player, string active, string support, string? extraSupport = null)
    {
        var items = Game.ItemsOf(player);
        foreach (var previous in items.EquipmentSnapshot().Where(e => e.Row == PlayerInventories.Weapon1))
            items.Remove(PlayerInventories.Weapon1, previous.Item.Id);
        var sword = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1")!);
        items.Add(PlayerInventories.Weapon1, 0, 0, sword with
        {
            Sockets = [.. new[] { active, support, extraSupport }.OfType<string>().Select(n => new ItemSocket(SocketColour.White, Gem(n)))],
            Links = [(byte)(extraSupport is null ? 2 : 3)],
        });
        return Game.GemSkillEffects(player).Single().Id;
    }

    [Fact]
    public async Task Native_spell_totem_admits_projectiles_and_raging_spirits_and_rejects_unimplemented_payloads()
    {
        string path = Path.Combine(Path.GetTempPath(), $"spell-totem-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game"); Game.CombatLifetime = lifetime;
        Saves.Open(path); Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = PlayerOf("SpellTotem");
        try
        {
            await VerifySummonTotems();
            CheckArcTotemChaosGain();
            ushort skill = Equip(player, "SkillGemFireball", "SupportGemSpellTotem");
            var gem = Game.SupportedSkill(player, skill);
            Assert.NotNull(Game.TotemVariety(player, gem.Effect));
            Assert.True(Game.ProjectilePathAvailable(player, skill, gem.Effect));
            foreach (string active in new[] { "SkillGemFreezingPulse", "SkillGemSpark", "SkillGemIceSpear", "SkillGemFrostBolt" })
            {
                skill = Equip(player, active, "SupportGemSpellTotem");
                gem = Game.SupportedSkill(player, skill);
                Assert.NotNull(Game.TotemVariety(player, gem.Effect));
                Assert.True(Game.ProjectilePathAvailable(player, skill, gem.Effect));
            }
            skill = Equip(player, "SkillGemArc", "SupportGemSpellTotem");
            gem = Game.SupportedSkill(player, skill);
            Assert.True(Game.ProjectilePathAvailable(player, skill, gem.Effect));
            skill = Equip(player, "SkillGemShockwaveTotem", "SupportGemSpellTotem");
            Assert.True(Game.ProjectilePathAvailable(player, skill, Game.SupportedSkill(player, skill).Effect));
            skill = Equip(player, "SkillGemRejuvenationTotem", "SupportGemSpellTotem");
            Assert.NotNull(Game.TotemVariety(player, Game.SupportedSkill(player, skill).Effect));
            Assert.True(Game.ProjectilePathAvailable(player, skill, Game.SupportedSkill(player, skill).Effect));
            Assert.Equal(1000u, player.PlayerMana);
            skill = Equip(player, "SkillGemSummonRagingSpirit", "SupportGemSpellTotem");
            var spirit = Game.GemSkillEffects(player).Single();
            var spiritSource = Game.SupportedSkill(player, skill);
            Assert.NotNull(Game.TotemVariety(player, spirit.Effect));
            Assert.True(Game.TotemPathAvailable(player, skill, spirit.Effect));
            using (var spiritWire = new Wire())
            {
                player.Connection.Session = new("test", spiritWire.Stream, spiritWire.Ciphers);
                var spiritSession = Game.ProjectilesFor(player);
                var spiritTotem = new TotemState.Totem(778, skill, (100, 100), 100, 100, null)
                { Effect = spirit.Effect, SourceGem = spirit.Gem, SourceHost = spiritSource.Host, SourceItem = spiritSource.SourceGem };
                player.Totems.Place(spiritTotem, 1, 0);
                player.Area.Monsters[901] = new("spirit-target", new(110, 100, 0), 0, 0, 10000) { Hostile = true };
                Game.TickSpellTotemsLocked(player, new List<byte>());
                spiritSession.AdvanceTo(ProjectileRuntime.Time(spiritTotem.NextCast));
                var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                spiritSession.Enqueue(() => { released.SetResult(); return Task.CompletedTask; });
                await released.Task;
                Assert.Single(player.Summons.Fighters);
                Assert.Equal(1000u, player.PlayerMana);
                spiritSession.Invalidate();
            }
            foreach (var t in player.Totems.All) t.DiedAt = 0;
            player.Area.Monsters.Clear();
            skill = Equip(player, "SkillGemSpark", "SupportGemSpellTotem");
            player.Clock.Start();
            using var wire = new Wire();
            player.Connection.Session = new("test", wire.Stream, wire.Ciphers);
            var session = Game.ProjectilesFor(player);
            try
            {
                var spark = Game.GemSkillEffects(player).Single();
                var source = Game.SupportedSkill(player, skill);
                var totem = new TotemState.Totem(777, skill, (100, 20), 100, 100, null)
                { Effect = spark.Effect, SourceGem = spark.Gem, SourceHost = source.Host, SourceItem = source.SourceGem };
                player.Totems.Place(totem, 1, 0);
                player.Area.Monsters[900] = new("spark-target", new(120, 20, 0), 0, 0, 10000);
                var actions = new List<byte>();
                Game.TickSpellTotemsLocked(player, actions);
                // Inspect the release itself. By two seconds a random Spark can already have hit or expired.
                Assert.True(totem.NextCast > 0);
                session.AdvanceTo(ProjectileRuntime.Time(totem.NextCast));
                var emitted = session.Runtime.Projectiles.Where(p => p.Use.Emitter.Id == 777).ToArray();
                Assert.NotEmpty(emitted);
                Assert.All(emitted, p => { Assert.NotNull(p.Profile.Legs); Assert.Equal(150, p.Profile.LegLeash);
                    var shot = Assert.IsType<ProjectileOffense>(p.Use.Payload);
                    Assert.False(shot.ClientPredicted);
                    Assert.Equal(Game.SkillsFor(player).Clips(p.Profile.Id)!.Flight!.Index, shot.Presentation!.FlightClip);
                    Assert.Equal(100, p.Use.Origin.X); Assert.Equal(20, p.Use.Origin.Y); });
            }
            finally { session.Invalidate(); }
        }
        finally { player.Closed = true; lifetime.Stop(_ => { }); Game.CombatLifetime = previousLifetime;
            PlayerInventories.Forget(player.Character.Name!); Program.SetGameLogic(previous!); TestEnvironment.ReleaseSaves(path); }
    }

    static async Task VerifySummonTotems()
    {
        foreach (string active in new[] { "Summon Skeletons", "Summon Raging Spirit", "Raise Zombie", "Raise Spectre",
            "Animate Weapon", "Animate Guardian", "Summon Stone Golem", "Summon Holy Relic" })
        {
            var player = PlayerOf("SummonTotem" + Guid.NewGuid().ToString("N"));
            using var wire = new Wire();
            player.Connection.Session = new("test", wire.Stream, wire.Ciphers);
            var session = Game.ProjectilesFor(player);
            try
            {
                ushort skill = Equip(player, active, "SupportGemSpellTotem",
                    active == "Summon Raging Spirit" ? "Summon Phantasm Support" : null);
                var gem = Game.GemSkillEffects(player).Single(); var source = Game.SupportedSkill(player, skill);
                Assert.True(Game.IsTotemSkill(player, skill));
                Assert.True(Game.TotemPathAvailable(player, skill, gem.Effect));
                var summon = Game.SummonData.Find(Program.Skills.EffectId(gem.Effect));
                SpawnedMonster? corpse = null;
                if (summon?.Corpse == true)
                    player.Area.Monsters[901] = corpse = new("corpse", new(120, 100, 0), 0, 0, 1000)
                    { Hostile = true, Life = 0, Dead = true, Variety = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")!, Level = 20 };
                if (active == "Raise Spectre" && corpse is not null)
                    player.Area.Monsters[904] = new("unraisable corpse", new(101, 100, 0), 0, 0, 1000)
                    {
                        Hostile = true, Life = 0, Dead = true, Variety = corpse.Variety, Level = 20,
                        Mods = MonsterModSet.None with { Effects = new(new Dictionary<uint, int> { [Stat.CannotBeUsedAsMinion] = 1 }) },
                    };
                if (corpse is not null)
                {
                    corpse.Ignites.Add(0, 1, 1000);
                    corpse.Ignites.Clear();
                }
                uint ground = 0;
                if (summon?.Family is "AnimatedWeapon" or "AnimatedGuardian")
                    ground = player.Instance.Ground.Add(new(120, 100, ItemCatalog.Create(Program.Items.Find("Rusted Sword")!)));
                var totem = new TotemState.Totem(777, skill, (100, 100), 100, 100, null)
                { Effect = gem.Effect, SourceGem = gem.Gem, SourceHost = source.Host, SourceItem = source.SourceGem };
                player.Totems.Place(totem, 1, 0);
                Game.TickSpellTotemsLocked(player, new List<byte>());
                Assert.True(totem.NextCast > 0);
                session.AdvanceTo(ProjectileRuntime.Time(totem.NextCast));
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
                await done.Task;
                int expected = active == "Summon Skeletons" ? 2 : 1;
                Assert.Equal(expected, player.Summons.Fighters.Count + player.Golems.All.Count);
                if (active == "Summon Raging Spirit")
                {
                    var spirit = Assert.Single(player.Summons.Fighters.Values);
                    Assert.Equal(0, spirit.Monster.Effects[Stat.IsTotem]);
                    Assert.True(Game.SpellTotemCurrent(player, totem));
                }
                Assert.Equal(1000u, player.PlayerMana);
                if (corpse is not null)
                {
                    Assert.True(corpse.CorpseConsumed);
                    Assert.Equal(0, player.IgnitedCorpsesConsumed); // The totem consumed it, not the flask owner.
                    skill = Equip(player, active, "SupportGemMinionDamage");
                    foreach (bool triggered in new[] { false, true })
                    {
                        uint corpseId = triggered ? 903u : 902u;
                        var playerCorpse = new SpawnedMonster("player corpse", new(120, 100, 0), 0, 0, 1000)
                        { Hostile = true, Life = 0, Dead = true, Variety = corpse.Variety, Level = 20 };
                        playerCorpse.Ignites.Add(0, 1, 1000);
                        playerCorpse.Ignites.Clear();
                        player.Area.Monsters[corpseId] = playerCorpse;
                        Assert.NotEqual(0u, await Game.SummonFighter(player, skill, summon!, (120, 100), corpseId, triggered: triggered));
                        Assert.True(playerCorpse.CorpseConsumed);
                        Assert.Equal(triggered ? 2 : 1, player.IgnitedCorpsesConsumed);
                    }
                }
                if (ground != 0) Assert.Null(player.Instance.Ground.Get(ground));
                if (active == "Animate Weapon")
                {
                    var blade = new BladefallTrarthusState(0, 0, 0) { Ended = true };
                    blade.Blades.Add((905, (120, 100), 0, Game.AreaTime(player) + 20));
                    player.LingeringBladeSources.Add(blade);
                    totem.NextCast = 0;
                    Game.TickSpellTotemsLocked(player, new List<byte>());
                    Assert.True(totem.NextCast > 0);
                    session.AdvanceTo(ProjectileRuntime.Time(totem.NextCast));
                    var animated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    session.Enqueue(() => { animated.SetResult(); return Task.CompletedTask; });
                    await animated.Task;
                    Assert.Empty(blade.Blades);
                    Assert.Equal(2, player.Summons.Fighters.Count);
                }
                if (Program.Skills.CooldownMs(gem.Effect, gem.Level) > 0)
                {
                    ushort sequence = totem.Sequence;
                    totem.NextCast = 0;
                    Game.TickSpellTotemsLocked(player, new List<byte>());
                    Assert.Equal(sequence, totem.Sequence);
                    Assert.NotNull(totem.Cooldown);
                    Assert.True(totem.Cooldown.RemainingSeconds > 0);
                }
            }
            finally { session.Invalidate(); player.Closed = true; PlayerInventories.Forget(player.Character.Name!); }
        }
    }
    static void CheckArcTotemChaosGain()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Arc", "Spell Totem Support");
        var player = battle.Player;
        player.Clock.Start();
        battle.StatOverrides[Stat.PctChanceToGain100PctNonChaosDamageToAddAsChaosDamage] = 100;
        var gem = Assert.Single(Game.GemSkillEffects(player));
        var source = Game.SupportedSkill(player, gem.Id);
        var totem = new TotemState.Totem(777, gem.Id, (100, 100), 100, 100, null)
        { Effect = gem.Effect, SourceGem = gem.Gem, SourceHost = source.Host, SourceItem = source.SourceGem };
        player.Totems.Place(totem, 1, 0);
        DamagePacket? dealt = null;
        using var observe = GameEvents.OutgoingDamage.Add("Game", (owner, _, target, packet) =>
        {
            if (ReferenceEquals(owner, player) && ReferenceEquals(target, battle.Enemy)) dealt = packet;
            return packet;
        });
        Game.TickSpellTotemsLocked(player, new List<byte>());
        Assert.True(totem.Sequence > 0);
        battle.Session.AdvanceTo(ProjectileRuntime.Time(totem.NextCast) + 1);
        Assert.NotNull(dealt);
        Assert.True(dealt[DamageType.Lightning].Min > 0);
        Assert.True(dealt[DamageType.Chaos].Min > 0, "Arc totem must roll the owner's guaranteed extra chaos on contact");
    }

    // Artillery Ballista in a robe with a bow, with or without Focused Ballista (the only difference).
    static Player BallistaPlayer(string name, bool focused)
    {
        var player = PlayerOf(name);
        var sockets = new List<ItemSocket> { new(SocketColour.White, Gem("SkillGemArtilleryBallista")) };
        if (focused) sockets.Add(new(SocketColour.White, Gem("SupportGemFocusedBallista")));
        var items = Game.ItemsOf(player);
        items.Add(PlayerInventories.BodyArmour, 0, 0, ItemCatalog.Create(Program.Items.Find("Simple Robe")!)
            with { Sockets = [.. sockets], Links = [(byte)sockets.Count] });
        items.Add(PlayerInventories.Weapon1, 0, 0, ItemCatalog.Create(Program.Items.Find("Crude Bow")!));
        return player;
    }

    // 901 when the tick wrote an 0x01ab from the totem at (100, 20) aimed at the near monster at (110, 20), 902 for any
    // other volley, 0 when it wrote none. The aim is the four compact cells after the 14-byte head of ActionStarted.
    static uint VolleyTarget(List<byte> written)
    {
        if (written.Count == 0) return 0;
        var sample = InstanceProtocol.ActionStarted(0, 100, 20, 110, 20, 0, 0, 0);
        var aim = sample.AsSpan(14, sample.Length - 18);
        return written.ToArray().AsSpan().IndexOf(aim) >= 0 ? 901u : 902u;
    }

    // Places the ballista through CreateTotem (so its source is bound), two monsters in range, and runs the cases.
    static async Task BallistaVolleys(bool focused, Action<Player, TotemState.Totem, uint, List<byte>> cases)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ballista-focused-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var previousSettings = SystemSettings.Default.Values;
        var lifetime = new ModuleLifetime("Game"); Game.CombatLifetime = lifetime;
        Saves.Open(path); Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        SystemSettings.Default.Replace(new Dictionary<string, double>(previousSettings, StringComparer.OrdinalIgnoreCase)
            { ["artillery_ballista"] = 1 });
        var player = BallistaPlayer("Ballista" + Guid.NewGuid().ToString("N"), focused);
        player.Clock.Start();
        using var wire = new Wire();
        player.Connection.Session = new("test", wire.Stream, wire.Ciphers);
        var session = new Game.ProjectileSession(player);
        player.ProjectileRuntimeState = session;
        try
        {
            var skill = Game.GemSkillEffects(player).Single(s => s.Name == "Artillery Ballista");
            Assert.Equal(focused, Game.FocusedBallista(player, skill.Id));
            Assert.True(Game.BallistaPathAvailable(player, skill.Id));
            Assert.NotNull(await Game.CreateTotem(player, skill.Id, skill.Effect, skill.Level,
                Game.TotemVariety(player, skill.Effect)!, (100, 20)));
            var totem = Assert.Single(player.Totems.Living(player.Clock.Elapsed.TotalSeconds));
            double range = Game.TotemTargetRange(player, skill.Id);
            player.Area.Monsters[901] = new("near", new(110, 20, 0), 0, 0, 1_000_000) { Hostile = true };
            player.Area.Monsters[902] = new("far", new(100 + (int)(range - 5), 20, 0), 0, 0, 1_000_000) { Hostile = true };
            cases(player, totem, 901, new List<byte>());
        }
        finally
        {
            session.Invalidate(); player.Closed = true; lifetime.Stop(_ => { }); Game.CombatLifetime = previousLifetime;
            SystemSettings.Default.Replace(previousSettings);
            PlayerInventories.Forget(player.Character.Name!); Program.SetGameLogic(previous!); TestEnvironment.ReleaseSaves(path);
        }
    }

    [Fact]
    public async Task Focused_ballista_fires_one_volley_per_owner_attack_at_its_own_nearest_target() =>
        await BallistaVolleys(focused: true, (player, totem, near, written) =>
        {
            void Tick() { written.Clear(); totem.NextCast = player.Clock.Elapsed.TotalSeconds; Game.TickSpellTotemsLocked(player, written); }
            Tick();
            Assert.Equal(0u, VolleyTarget(written));          // the owner has not attacked: no volley
            Game.NotePlayerAttack(player);
            Tick();
            Assert.Equal(near, VolleyTarget(written));        // one attack: one volley, at the nearest, not the far one
            Tick();
            Assert.Equal(0u, VolleyTarget(written));          // spent
            Game.NotePlayerAttack(player); Game.NotePlayerAttack(player);
            Tick();
            Assert.Equal(near, VolleyTarget(written));        // two presses in one cooldown buy one volley
            Tick();
            Assert.Equal(0u, VolleyTarget(written));
            var monsters = player.Area.Monsters.ToArray();    // an attack with no target in range is spent, not banked
            player.Area.Monsters.Clear();
            Game.NotePlayerAttack(player);
            Tick();
            foreach (var (id, monster) in monsters) player.Area.Monsters[id] = monster;
            Tick();
            Assert.Equal(0u, VolleyTarget(written));
            Game.NotePlayerAttack(player);
            Game.ClearOwnerAttacks(player);                   // death, revival or leaving the area
            Tick();
            Assert.Equal(0u, VolleyTarget(written));
            Game.NotePlayerAttack(player);                    // an attack after the clear fires
            Tick();
            Assert.Equal(near, VolleyTarget(written));
        });

    [Fact]
    public async Task Ballista_without_focused_ballista_fires_at_the_nearest_without_an_owner_attack() =>
        await BallistaVolleys(focused: false, (player, totem, near, written) =>
        {
            totem.NextCast = player.Clock.Elapsed.TotalSeconds;
            Game.TickSpellTotemsLocked(player, written);
            Assert.Equal(near, VolleyTarget(written));
        });

    [Fact]
    public async Task Crab_totem_support_scales_hits_ailments_skill_dots_and_decay_once()
    {
        CheckCrabTotemFireballHitAndIgnite();
        await CheckCrabTotemSkillDotsAndDecay();
    }

    static async Task CheckCrabTotemSkillDotsAndDecay()
    {
        string path = Path.Combine(Path.GetTempPath(), $"crab-totem-dot-{Guid.NewGuid():N}.db");
        var previous = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game"); Game.CombatLifetime = lifetime;
        Saves.Open(path); Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = PlayerOf("CrabTotemDot");
        using var wire = new Wire();
        player.Connection.Session = new("test", wire.Stream, wire.Ciphers);
        var session = new Game.ProjectileSession(player);
        player.ProjectileRuntimeState = session;
        var clock = new FixedClock();
        var previousAreaContext = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(lifetime, clock);
        var crabMod = new ItemMod(ModSection.Explicit, Program.Items.Mods.ById("SupportedByCrabTotemSupportUnique__1")!.Hash, []);
        try
        {
            ushort EquipWith(string active, bool crab, string? support = null)
            {
                var items = Game.ItemsOf(player);
                foreach (var old in items.EquipmentSnapshot().Where(e => e.Row == PlayerInventories.Weapon1))
                    items.Remove(PlayerInventories.Weapon1, old.Item.Id);
                var sword = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1")!);
                var gems = new[] { active, support }.OfType<string>().Select(n => new ItemSocket(SocketColour.White, Gem(n))).ToList();
                items.Add(PlayerInventories.Weapon1, 0, 0, sword with
                {
                    Sockets = gems,
                    Links = [(byte)gems.Count],
                    Mods = crab ? [crabMod] : [],
                });
                return Game.GemSkillEffects(player).Single().Id;
            }

            // Essence Drain direct chaos DoT scales by Crab Totem's -50% damage penalty.
            ushort drainBase = EquipWith("SkillGemEssenceDrain", crab: false);
            double edBase = Assert.IsType<MonsterEssenceDrain.Cast>(Game.EssenceDrainCast(player, drainBase, Game.SupportedSkill(player, drainBase).Effect)).DamagePerSecond;
            ushort drainCrab = EquipWith("SkillGemEssenceDrain", crab: true);
            double edCrab = Assert.IsType<MonsterEssenceDrain.Cast>(Game.EssenceDrainCast(player, drainCrab, Game.SupportedSkill(player, drainCrab).Effect)).DamagePerSecond;
            Assert.Equal(edBase * 0.5, edCrab, 6);

            // Flame Wall ground burn and Vortex chilling ground DoT each scale by Crab Totem's -50% penalty.
            long MeasureGround(Action<Game.SupportedGem, IReadOnlyDictionary<uint, int>> place, string gemId, bool crab)
            {
                player.Area.Monsters.Clear();
                var target = new SpawnedMonster("dot-target", new(110, 100, 0), 0, 0, 1_000_000) { Hostile = true };
                player.Area.Monsters[910] = target;
                ushort skill = EquipWith(gemId, crab);
                var supported = Game.SupportedSkill(player, skill);
                var caster = Game.TotemCasterStats(Game.CharacterPlayerStats(player));
                long start = session.Runtime.Now;
                place(supported, caster);
                session.AdvanceTo(start + ProjectileRuntime.QuantaPerSecond);
                long dealt = 1_000_000L - target.Life;
                session.AdvanceTo(start + 30 * ProjectileRuntime.QuantaPerSecond);
                return dealt;
            }

            long fwBase = MeasureGround((s, c) => session.ReleaseFlameWall(700, s.Effect, s.Stats, c, (100, 100), (110, 100), 1), "SkillGemFlameWall", crab: false);
            long fwCrab = MeasureGround((s, c) => session.ReleaseFlameWall(700, s.Effect, s.Stats, c, (100, 100), (110, 100), 1), "SkillGemFlameWall", crab: true);
            Assert.True(fwBase > 0);
            Assert.InRange(fwCrab, fwBase / 2 - 2, fwBase / 2 + 2);

            long vxBase = MeasureGround((s, c) => session.PlaceVortexTotemGround(s.Effect, s.Stats, c, (110, 100), 1), "SkillGemFrostBoltNova", crab: false);
            long vxCrab = MeasureGround((s, c) => session.PlaceVortexTotemGround(s.Effect, s.Stats, c, (110, 100), 1), "SkillGemFrostBoltNova", crab: true);
            Assert.True(vxBase > 0);
            Assert.InRange(vxCrab, vxBase / 2 - 2, vxBase / 2 + 2);

            // Exsanguinate DoT and Decay Support cast by a Crab Totem both apply Crab Totem's -50% penalty.
            async Task<(long BloodDot, double DecayDps, int SpellTotemPenalty)> CastExsanguinateTotem(bool crab)
            {
                foreach (var old in player.Totems.All) old.DiedAt = 0;
                player.Area.Monsters.Clear();
                var target = new SpawnedMonster("blood-target", new(110, 100, 0), 0, 0, 1_000_000) { Hostile = true };
                player.Area.Monsters[920] = target;
                ushort skill = EquipWith("SkillGemExsanguinate", crab, crab ? "SupportGemDecay" : "SupportGemSpellTotem");
                if (!crab)
                {
                    var items = Game.ItemsOf(player);
                    var equipped = items.EquipmentSnapshot().Single(e => e.Row == PlayerInventories.Weapon1);
                    items.Remove(PlayerInventories.Weapon1, equipped.Item.Id);
                    var sockets = equipped.Item.Item.Sockets.Append(new ItemSocket(SocketColour.White, Gem("SupportGemDecay"))).ToList();
                    items.Add(PlayerInventories.Weapon1, 0, 0, equipped.Item.Item with { Sockets = sockets, Links = [(byte)sockets.Count] });
                    skill = Game.GemSkillEffects(player).Single().Id;
                }
                var gemInfo = Game.GemSkillEffects(player).Single();
                var source = Game.SupportedSkill(player, skill);
                int penalty = source.Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal);
                double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                clock.At = now;
                var totem = new TotemState.Totem(crab ? 781u : 780u, skill, (100, 100), 100, now + 1000, null)
                { Effect = source.Effect, SourceGem = gemInfo.Gem, SourceHost = source.Host, SourceItem = source.SourceGem, NextCast = now };
                player.Totems.Place(totem, 1, now);
                Game.TickSpellTotemsLocked(player, new List<byte>());
                Assert.True(totem.NextCast > now);
                long releaseAt = ProjectileRuntime.Time(totem.NextCast);
                clock.At = totem.NextCast;
                session.AdvanceTo(releaseAt + 1);
                double afterHit = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                long lifeAfterHit = target.Life;
                double decayDps = target.Decay.StrongestDamagePerSecond(afterHit);
                clock.At = afterHit + 0.5;
                await Game.TickContagions(player);
                return (lifeAfterHit - target.Life, decayDps, penalty);
            }

            var (bloodSpellTotem, decaySpellTotem, spellTotemPct) = await CastExsanguinateTotem(crab: false);
            var (bloodCrab, decayCrab, _) = await CastExsanguinateTotem(crab: true);
            double expectedRatio = 0.5 / (1 + spellTotemPct / 100d);
            Assert.True(decaySpellTotem > 0 && bloodSpellTotem > 0);
            Assert.Equal(decaySpellTotem * expectedRatio, decayCrab, 6);
            Assert.InRange(bloodCrab, Math.Floor(bloodSpellTotem * expectedRatio) - 2, Math.Ceiling(bloodSpellTotem * expectedRatio) + 2);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previousAreaContext;
            session.Invalidate(); player.Closed = true; lifetime.Stop(_ => { }); Game.CombatLifetime = previousLifetime;
            PlayerInventories.Forget(player.Character.Name!); Program.SetGameLogic(previous!); TestEnvironment.ReleaseSaves(path);
        }
    }

    static void CheckCrabTotemFireballHitAndIgnite()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var player = battle.Player;
        var items = Game.ItemsOf(player);
        var starter = Assert.Single(items.EquipmentSnapshot());
        items.Remove(PlayerInventories.Weapon1, starter.Item.Id);
        var staff = Game.UniquesFor(player).Create("The Crustacean's Call", new Random(289))! with
        { Sockets = starter.Item.Item.Sockets, Links = starter.Item.Item.Links };
        var crabMod = Program.Items.Mods.ById("SupportedByCrabTotemSupportUnique__1")!;
        Assert.Contains(staff.Mods, mod => mod.Hash == crabMod.Hash);

        ProjectileOffense Capture(Item host, bool crab)
        {
            var equipped = items.Add(PlayerInventories.Weapon1, 0, 0, host)!;
            var gem = Assert.Single(Game.GemSkillEffects(player));
            var supported = Game.SupportedSkill(player, gem.Id);
            Assert.Equal(crab ? -50 : 0, supported.Stats.GetValueOrDefault(Stat.SupportCrabTotemDamagePlusPctFinal));
            var totem = new TotemState.Totem(777, gem.Id, (100, 100), 100, 100, null)
            { Effect = gem.Effect, SourceGem = gem.Gem, SourceHost = supported.Host, SourceItem = supported.SourceGem };
            var use = Game.CaptureGemProjectile(player, battle.Session, gem.Id, gem, (120, 100), new(0), totem: totem);
            var shot = Assert.IsType<ProjectileOffense>(use.Payload);
            Assert.Equal(totem.Id, use.Emitter.Id);
            items.Remove(PlayerInventories.Weapon1, equipped.Id);
            return shot;
        }

        var ordinary = Capture(staff with { Mods = [.. staff.Mods.Where(mod => mod.Hash != crabMod.Hash)] }, false);
        var crab = Capture(staff, true);
        var ordinaryFire = ordinary.Hit[DamageType.Fire];
        var crabFire = crab.Hit[DamageType.Fire];
        Assert.True(ordinaryFire.Min > 0);
        Assert.Equal(ordinaryFire.Min / 2, crabFire.Min, 8);
        Assert.Equal(ordinaryFire.Max / 2, crabFire.Max, 8);
        Assert.True(ordinary.Ignite.Min > 0);
        Assert.InRange(crab.Ignite.Min, ordinary.Ignite.Min / 2 - 1d / 60, ordinary.Ignite.Min / 2 + 1d / 60);
        Assert.InRange(crab.Ignite.Max, ordinary.Ignite.Max / 2 - 1d / 60, ordinary.Ignite.Max / 2 + 1d / 60);
    }

    sealed class FixedClock : IPlayerUpdateSchedule
    {
        public double At;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    }

    internal sealed class Wire : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly TcpClient writer = new(); readonly TcpClient reader;
        readonly Task drain;
        public readonly ConnectionCiphers Ciphers = new(new byte[64], false);
        public NetworkStream Stream => writer.GetStream();
        public Wire()
        {
            listener.Start(); var accepting = listener.AcceptTcpClientAsync();
            writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            reader = accepting.GetAwaiter().GetResult();
            var peerStream = reader.GetStream();
            drain = Task.Run(async () =>
            {
                try { var buffer = new byte[65536]; while (await peerStream.ReadAsync(buffer) > 0) { } }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            });
        }
        public void Dispose() { reader.Dispose(); writer.Dispose(); listener.Stop(); drain.GetAwaiter().GetResult(); }
    }
}



