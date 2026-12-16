using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// Uses the production SQL catalogues and a private world and save database. Gateway collections run serially.
public sealed class ModCastIntegrationTests
{
    const string Owner = "skill-integration";

    [Fact]
    public Task Registered_skills_enter_all_three_native_cast_paths() =>
        WithCastWorld(async () =>
        {
            SocketCrafts();
            ReentrantGrantScope();
            foreach (bool legacy in new[] { false, true })
                foreach (string route in new[] { "ground", "monster", "placeable" })
                    await Cast(legacy, route);
            await Cast(false, "lockstep");
            await Cast(false, "trigger");
            await Cast(false, "unload");
            await Cast(false, "release");
            await Cast(false, "cancel");
        });

    internal static async Task WithCastWorld(Func<Task> run)
    {
        var directory = Directory.CreateTempSubdirectory();
        Action? restore = null;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            GameServer.Storage.SqlUpdater.Update(ClientTables.DefaultPath, "client", log: _ => { });
            ClientTables.LoadAll();
            // A sibling can resolve server-only stats before a clean checkout has its first client database.
            // WorldLoader preserves the catalogue used by GameData.Open, so refresh an empty one first.
            if (Program.Stats is { Names.Count: 0 }) Program.Stats = new();
            GameData.Open(Path.Combine(directory.FullName, "world.db"));
            WorldLoader.Load();
            GameServer.Modules.Game.GameModule.LoadData();
            // Accessing Game initializes the projectile profiles and requires a loaded skill catalogue.
            var previousLifetime = Game.CombatLifetime;
            var previousLogic = Program.GameLogicOrNull;
            restore = () =>
            {
                Game.CombatLifetime = previousLifetime;
                Program.SetGameLogic(previousLogic!);
            };
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(lifetime));
            TestEnvironment.OpenOwnSaves("mod-cast");
            await run();
        }
        finally
        {
            GameEventOwners.Release(Owner, GameEventOwners.ModuleRank);
            restore?.Invoke();
            lifetime.Stop(e => throw e);
            GameData.Close();
            TestEnvironment.ReleaseOwnSaves();
            directory.Delete(true);
        }
    }

    static void SocketCrafts()
    {
        var catalog = Program.Items;
        var tabula = Game.Uniques.Find("Tabula Rasa")!;
        var type = catalog.ById(tabula.BaseTypeId)!;
        var missing = new CharacterSaves.SavedItem(0xabcdef01, Quality: 17, GemExperience: 12345, GemVariant: 1);
        var host = CharacterSaves.FromSaved(new(type.Hash, ItemLevel: 86, Identified: true,
            Sockets: [new(SocketColour.White), new(SocketColour.White, missing)]), catalog);
        var rng = new Random(123);
        void Preserved(Item? item)
        {
            Assert.NotNull(item);
            Assert.True(item.Sockets[1].HasUnavailableGem);
            Assert.Equal(missing, CharacterSaves.ToSaved(item).Sockets![1].Gem);
        }
        Preserved(CurrencyEffects.Chromatic(host, default, rng));
        Assert.Null(CurrencyEffects.Jewellers(host, type, rng));
        Assert.Null(CurrencyEffects.Fusing(host, type, rng));
        Assert.Null(SocketLayout.Apply(host, type, [SocketColour.Blue], [1], out _));
        Preserved(SocketLayout.Apply(host, type, [SocketColour.Green, SocketColour.Red], [2], out _));
        var recipe = Program.Bench.All.First(r => r.Sockets == 3 && r.Classes.Contains(type.ClassRow));
        Assert.Null(Program.Bench.Apply(recipe.Row, host, rng));
        var empty = host with { Sockets = [new(SocketColour.White), new(SocketColour.White)] };
        Assert.NotNull(Program.Bench.Apply(recipe.Row, empty, rng));
        Assert.NotNull(CurrencyEffects.Jewellers(empty, type, rng));
        Preserved(OrbOfChanceUnique.TryBuildChancedUnique(catalog, Game.Uniques, type, host, tabula, rng));
        for (int i = 0; i < 24; i++)
            Preserved(VaalCorruption.Apply(catalog, Program.Rolls, Game.Uniques, null, null, host, rng));
        Assert.False(Program.Rolls.Mirror(host)!.Sockets[1].HasAnyGem);
        Preserved(host);
    }

    static void ReentrantGrantScope()
    {
        string charName = Guid.NewGuid().ToString("N");
        CharacterSaves.SetInventories(charName, []);
        var p = new Player(new(1, "ReentrantTest", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Character = { Name = charName, ClassRow = 1 },
            LeagueModule = new(new League("cast", "Standard", false, false), new HashSet<string>(["Game", Owner])),
            Instance = new(),
            Pools = new(90, 10000, 10000, 2, 0, Strength: 1000, Intelligence: 1000, Dexterity: 1000),
            PlayerLife = 10000, PlayerMana = 10000,
        };
        try
        {
            using var grants = GameEvents.RegisterSkillGrants(Owner, who =>
            {
                _ = Game.GemSkillEffects(who).ToList();
                _ = Game.SupportedSkill(who, 0x103);
                return [new(Owner, "reentrant", "Fireball")];
            });
            using var scope = new Game.PlayerStatScope(p);
            var gem = Assert.Single(Game.GemSkillEffects(p));
            Assert.Equal("Fireball", gem.Name);
            Assert.Equal("reentrant", Game.SupportedSkill(p, gem.Id).ModGrant?.SourceKey);
        }
        finally
        {
            Game.GemSkillIdsOf.TryRemove(charName, out _);
            PlayerInventories.Forget(charName);
        }
    }

    internal static (Player, Game.ProjectileSession) CreatePlayer(CaptureWire wire, string owner, bool lockstep = false)
    {
        var player = new Player(new(1, "CastTest", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Character = { Name = Guid.NewGuid().ToString("N"), ClassRow = 1 },
            Connection = { PlayerSent = true, LockstepClient = lockstep, Session = new("test", wire.Stream, wire.ServerCiphers) },
            LeagueModule = new(new League("cast", "Standard", false, false), new HashSet<string>(["Game", owner])),
            Instance = new(),
            Pools = new(90, 10000, 10000, 2, 0, Strength: 1000, Intelligence: 1000, Dexterity: 1000),
            PlayerLife = 10000, PlayerMana = 10000,
        };
        player.Clock.Start();
        player.Walk.Teleport(100, 100, 0);
        var session = new Game.ProjectileSession(player);
        player.ProjectileRuntimeState = session;
        session.AdvanceTo(0);
        return (player, session);
    }

    static async Task Cast(bool legacy, string route)
    {
        using var wire = new CaptureWire();
        var (player, session) = CreatePlayer(wire, Owner, route == "lockstep");
        Assert.NotNull(player.Character.Name);
        bool channel = route is "release" or "cancel";
        string effect = channel ? "Wither" : "IceNova";
        var stages = new List<(string Stage, SkillCastEvent Event)>();
        using var start = GameEvents.SkillCastStarted.Add(Owner, e => stages.Add(("start", e)));
        using var complete = GameEvents.SkillCastCompleted.Add(Owner, e => stages.Add(("complete", e)));
        using var cancel = GameEvents.SkillCastCancelled.Add(Owner, e => stages.Add(("cancel", e)));
        var uses = new List<SkillExecution>();
        var staged = new TaskCompletionSource<SkillExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = GameHooks.RegisterSkillHandler(Owner, effect, new SkillHandler(uses.Add)
        {
            GroundPlaceable = true, MaxStages = 1,
            OnChannelStart = uses.Add,
            OnChannelTick = uses.Add,
            OnChannelStage = use => staged.TrySetResult(use),
            OnChannelRelease = _ => ended.TrySetResult("release"),
            OnChannelCancel = _ => ended.TrySetResult("cancel"),
        });
        ushort wireId = Game.GemSkillIdPool.First(id => id > 0x200);
        using var grant = legacy
            ? GameEvents.GrantedSkills.Add(Owner, _ => [Program.Skills.Find(wireId, effect, 1)!])
            : GameEvents.SkillGrants.Add(Owner, _ => [new(Owner, "cast", effect, ManaCostOverride: 7, SlotHint: 3,
                LinkedSupportEffectIds: route == "trigger" ? ["SupportCastWhenDamageTaken"] : null,
                CooldownMs: channel || route == "trigger" ? null : 1500)]);
        if (route == "ground" && !legacy)
        {
            ushort unknown = Game.GemSkillIdPool[^1];
            Assert.False(Game.IsExecutableSkillId(player, unknown));
            var actions = player.ActionCount;
            await Game.OnUseObject(player, new(player.Id, unknown, 1, 1), Game.AreaTime(player));
            await Game.OnClientMessages([(InstanceProtocol.UseSkillAtLocationId,
                Convert.FromHexString($"00250000006900000069{unknown:X4}00010001"))], [], player);
            Game.OnLockstepRequest(player, InstanceProtocol.LockstepMoveStartId,
                Convert.FromHexString($"018E0000000500000005{unknown:X4}000100"));
            Assert.False(player.LockstepSkill.Active);
            Assert.Equal(actions, player.ActionCount);
            Assert.Empty(player.SingleUseCooldowns);
            Assert.Empty(uses);
            GrantRules(player);
        }
        var skill = Assert.Single(Game.GemSkillEffects(player));
        Assert.Equal(effect, Program.Skills.EffectId(skill.Effect));
        var record = Assert.Single(Game.PlayerSkills(player), g => g.Id == skill.Id);
        if (!legacy && !channel && route != "trigger")
        {
            Assert.Equal(1500u, record.CooldownMs);
            Assert.NotNull(Game.CooldownForSkill(player, skill.Id));
        }
        Assert.NotNull(Game.SupportedSkill(player, skill.Id).ModGrant);
        if (legacy) SkillBarLayout.Bind(player.Character.Name, 4, effect);
        Game.FillSkillBar(player);
        var bar = Game.SkillBarIds(player, CharacterSaves.SkillBarForSet(CharacterSaves.Load(player.Character.Name), 0));
        if (legacy) Assert.Single(bar, id => id == wireId);
        else Assert.Equal(skill.Id, bar[3]);
        var monster = new SpawnedMonster("target", new PlayerWalk(105, 105, 1), 40, 10, 500) { ObjectId = 42 };
        player.Area.Monsters.Add(42, monster);
        if (route == "lockstep")
        {
            var request = Convert.FromHexString($"018E0000000500000005{skill.Id:X4}000100");
            Game.OnLockstepRequest(player, InstanceProtocol.LockstepMoveStartId, request);
            await Game.StartLockstepActions(player, Game.AreaTime(player));
            // The frame queues the cast on AreaFrames. Drive the contact clock while that action completes.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (uses.Count == 0)
            {
                await Task.Delay(16, deadline.Token);
                using (Game.ProjectileMutation(player)) session.Advance();
            }
        }
        else if (route == "trigger")
        {
            Assert.Single(Game.SupportedSkill(player, skill.Id).Supports);
            Game.RecordDamageTakenTriggers(player, 5000, Game.AreaTime(player));
            Assert.True(Game.IncomingHitTriggersPending(player));
            Game.ReleaseDamageTakenTriggers(player, session);
        }
        else if (route is "ground" or "unload" || channel)
        {
            var packet = Convert.FromHexString($"00250000006900000069{skill.Id:X4}00010001");
            await Game.OnClientMessages([(InstanceProtocol.UseSkillAtLocationId, packet)], [], player);
        }
        else
            await Game.OnUseObject(player, new(route == "monster" ? 42u : player.Id, skill.Id, 1, 1), Game.AreaTime(player));
        if (route == "unload")
        {
            grant.Dispose();
            using (Game.ProjectileMutation(player, advance: false)) session.AdvanceTo(ProjectileRuntime.Time(Game.AreaTime(player) + 2));
            Assert.Empty(uses);
        }
        else if (channel)
        {
            Game.ChannelAimedAt(player, 106, 107, Game.AreaTime(player));
            var tick = await staged.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(1, tick.Stage);
            Assert.Equal((106, 107), tick.Aim);
            Assert.Equal(0, uses[0].Stage);
            Assert.Equal(tick, uses[1]);
            if (route == "release") Game.ChannelReleased(player, Game.AreaTime(player));
            else Interlocked.Increment(ref player.ActionCount);
            Assert.Equal(route, await ended.Task.WaitAsync(TimeSpan.FromSeconds(4)));
        }
        else
        {
            using (Game.ProjectileMutation(player, advance: false)) session.AdvanceTo(ProjectileRuntime.Time(Game.AreaTime(player) + 2));
            Assert.True(uses.Count == 1, $"{route} legacy={legacy} actions={player.ActionCount} mana={player.PlayerMana} uses={uses.Count}");
            if (route != "trigger") Assert.Equal(route == "monster" ? 42u : 0u, uses[0].TargetId);
            Assert.Equal(route == "trigger" ? SkillDelivery.Trigger : SkillDelivery.Direct, uses[0].Delivery);
            if (!legacy && route != "trigger") Assert.Equal(9993u, player.PlayerMana);
            if (!legacy && route == "monster")
            {
                var use = uses[0];
                var initial = monster.Life;
                await SkillModHelpers.DealSkillHit(use, 42);
                Assert.True(monster.Life < initial, "native skill hit did not damage its target");
                await ProxyHit(use, monster);
                var hit = monster.Life;
                var peer = new Player(player.Layout, 2, 1)
                {
                    Instance = player.Instance, LeagueModule = player.LeagueModule, PlayerLife = 100,
                    Character = { Name = Guid.NewGuid().ToString("N") },
                };
                var peerSession = new Game.ProjectileSession(peer);
                peer.ProjectileRuntimeState = peerSession;
                peerSession.AdvanceTo(session.Runtime.Now);
                Assert.Same(player.Area, peer.Area);
                Assert.True(SkillModHelpers.ApplySkillDoT(use, 42, new(DamageType.Cold, 20, 1)));
                Assert.True(SkillModHelpers.ApplySkillDoT(use with { Player = peer }, 42, new(DamageType.Cold, 20, 1)));
                using (Game.ProjectileMutation(player, advance: false))
                    session.AdvanceTo(session.Runtime.Now + ProjectileRuntime.Time(.5));
                await Game.TickSkillDots(player);
                Assert.True(hit - monster.Life >= 18, $"two players dealt only {hit - monster.Life} damage over time");
                const string path = "Metadata/Projectiles/TestSkill";
                using var definition = GameHooks.RegisterProjectileSkill(Owner, effect,
                    new(path, new((_, speed, _) => new(path) { Count = 3, Speed = speed }))
                    { ObjectTypeHash = 12345, ClientDrawsPrimaryProjectile = false });
                Assert.True(SkillModHelpers.SpawnSkillProjectile(use) > 0);
                Assert.Equal(3, session.Runtime.Projectiles.Count);
                Assert.All(session.Runtime.Projectiles, p => Assert.Equal(path, p.Profile.Id));
            }
        }
        string terminal = route is "cancel" or "unload" ? "cancel" : "complete";
        Assert.Equal(["start", terminal], stages.Select(s => s.Stage));
        Assert.True(stages[0].Event.Source.ExecutionId > 0);
        Assert.Equal(stages[0].Event.Source, stages[1].Event.Source);
        Assert.Equal(channel, stages[0].Event.IsChannel);
        if (terminal == "cancel") Assert.NotNull(stages[1].Event.Reason);
        if (uses.Count > 0) Assert.Equal(stages[0].Event.Source.ExecutionId, uses[0].Source.ExecutionId);
        GameEventOwners.Release(Owner, GameEventOwners.ModuleRank);
        Assert.Empty(Game.GemSkillEffects(player));
        PlayerInventories.Forget(player.Character.Name);
        Game.GemSkillIdsOf.TryRemove(player.Character.Name, out _);
    }

    static void GrantRules(Player player)
    {
        bool available = true;
        bool waive = false;
        using var extra = GameEvents.RegisterSkillGrants(Owner, _ => available
            ? [new(Owner, "dynamic", "IceNova", Level: 20, CooldownMs: 1250, ExtraStats: new Dictionary<uint, int>
                { [Stat.SkillCooldownTimeOverrideMs] = 9600, [Stat.BaseCooldownSpeedPlusPct] = 25 }) { IgnoreRequirements = waive }]
            : []);
        using var scope = new Game.PlayerStatScope(player, fresh: true);
        int calls = 0;
        using var types = GameHooks.SkillTypes.Add(Owner, (_, _) => { calls |= 1; return []; });
        using var supports = GameHooks.Supports.Add(Owner, (_, _, resolved) => { calls |= 2; return resolved; });
        using var stats = GameHooks.SkillStats.Add(Owner, (_, _, _, _, _, _, _, own) => own[42] = 77);
        var dynamic = Game.GemSkillEffects(player).Single(s => s.Level == 20);
        var skill = Game.SupportedSkill(player, dynamic.Id);
        Assert.Equal(3, calls);
        Assert.Equal(77, skill.Stats[42]);
        var cooldown = Game.CooldownForSkill(player, dynamic.Id)!.Value;
        Assert.Equal(1250, cooldown.BaseMilliseconds);
        Assert.True(cooldown.RecoveryPercent >= 25);
        var pools = player.Pools;
        player.Pools = new(1, 100, 100, 2, 0, Strength: 1, Intelligence: 1, Dexterity: 1);
        GameHooks.InvalidateSkillGrants();
        Assert.False(Game.SupportedSkill(player, dynamic.Id).RequirementsMet);
        Assert.Equal("the skill requirements are unmet", Game.GemSkillInstanceDisabled(player, dynamic.Effect, dynamic.Id));
        player.Pools = new(90, 100, 100, 2, 0, Strength: 1, Intelligence: 1, Dexterity: 1);
        GameHooks.InvalidateSkillGrants();
        Assert.False(Game.SupportedSkill(player, dynamic.Id).RequirementsMet);
        waive = true;
        GameHooks.InvalidateSkillGrants();
        Assert.True(Game.SupportedSkill(player, dynamic.Id).RequirementsMet);
        player.Pools = pools;
        available = false;
        GameHooks.InvalidateSkillGrants();
        Assert.Single(Game.GemSkillEffects(player));
        Assert.False(Game.IsExecutableSkillId(player, dynamic.Id));
        var high = Program.Skills.Find(0x1234, "IceNova", 20)!;
        var wire = Program.Skills.Find(0x1234, "IceNova", 1)! with { StatSetsPerLevelRow = high.StatSetsPerLevelRow };
        using var old = GameEvents.GrantedSkills.Add(Owner, _ => [wire]);
        var fromWire = Game.SupportedSkill(player, wire.Id);
        Assert.Equal(Program.Skills.EffectStats(dynamic.Effect, 20).ToDictionary()[Stat.SpellMinimumBaseColdDamage],
            fromWire.Stats[Stat.SpellMinimumBaseColdDamage]);
    }

    static async Task ProxyHit(SkillExecution use, SpawnedMonster target)
    {
        var player = use.Player;
        using var convert = GameHooks.SkillStats.Add(Owner, (_, id, _, _, _, _, _, own) =>
        {
            if (id != use.SkillId) return;
            own[Stat.IsTotem] = 1;
            own[Stat.SupportTotemDamagePlusPctFinal] = -100;
        });
        var totem = new TotemState.Totem(61, use.SkillId, use.From, 100, 60, null) { Effect = use.Skill.Effect };
        Game.BindTotemSource(player, totem);
        player.Totems.Place(totem, 1, 0);
        Assert.True(Game.SpellTotemCurrent(player, totem));
        Task? damage = null;
        using var custom = GameHooks.RegisterSkillHandler(Owner, "IceNova", context =>
        {
            damage = SkillModHelpers.DealSkillHit(context, target.ObjectId);
        });
        var entry = SkillExecutionRegistry.Find(player, "IceNova")!;
        var proxy = use with { Skill = Game.SupportedSkill(player, use.SkillId), Emitter = totem.Id, Delivery = SkillDelivery.Totem };
        var life = target.Life;
        using (Game.ProjectileMutation(player, advance: false))
        {
            Game.TickSpellTotemsLocked(player, []);
            var session = Game.ProjectilesFor(player);
            session.AdvanceTo(session.Runtime.Now + ProjectileRuntime.Time(2));
        }
        Assert.NotNull(damage);
        await damage;
        Assert.Equal(life, target.Life);
        Assert.True(entry.Invoke(proxy with { Delivery = SkillDelivery.Direct, Emitter = player.Id }, entry.Handler.Execute));
        await damage!;
        Assert.True(target.Life < life);
    }
}
