using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
namespace GameServer.Gateway.Tests;
public sealed class MinionUtilityTests
{
    [Fact]
    public async Task Convocation_recalls_followers_and_regenerates_them_even_without_a_clear_position()
    {
        await VerifyConvocationRecall();
        await VerifyConvocationWithoutClearPosition();
    }

    static async Task VerifyConvocationRecall()
    {
        using var f = new Fixture();
        ushort source = f.Equip(("Summon Holy Relic",20)).Single();
        uint id = await Game.SummonFighter(f.Player,source,Game.SummonData.Find("SummonHolyRelic")!,(160,160));
        var relic=f.Player.Summons.Fighters[id];
        source=f.Equip(("Summon Skeletons",20)).Single();
        uint skeleton=await Game.SummonFighter(f.Player,source,Game.SummonData.Find("SummonSkeletons")!,(180,180));
        var stationary=f.Player.Summons.Fighters[skeleton].Monster.Walk.Position(0);
        source=f.Equip(("Convocation",20)).Single();
        var gem=Game.SupportedSkill(f.Player,source);
        relic.Monster.Life=relic.Monster.MaxLife/2;
        var large = new SpawnedMonster("large follower", new(160, 160, 0), 0, 0, 100)
        {
            Life = 100, Variety = relic.Monster.Variety! with { ObjectSize = 12 },
        };
        f.Player.Minions.Add(new(999, large, "RaiseSpectre", "Spectre"));
        Game.RecallMinionsLocked(f.Player,gem,10);
        Assert.True(Game.Dist(large.Walk.Position(10), f.Player.Walk.Position(10))
            > LivingCollision.Size(large) + LivingCollision.PlayerSize);
        Assert.True(Game.Dist(relic.Monster.Walk.Position(10),f.Player.Walk.Position(10))<20);
        Assert.Equal(stationary,f.Player.Summons.Fighters[skeleton].Monster.Walk.Position(10));
        Assert.Equal(12,relic.RecallUntil);Assert.Equal(99,relic.RecallRate);
        Assert.Null(relic.Pending);
        uint before = relic.Monster.Life;
        Game.GolemStepLocked(f.Player, relic, 13);
        Assert.InRange(relic.Monster.Life - before, (uint)(relic.Monster.MaxLife * .033) - 1, (uint)(relic.Monster.MaxLife * .033) + 1);
        uint healed = relic.Monster.Life;
        Game.GolemStepLocked(f.Player, relic, 14);
        Assert.Equal(healed, relic.Monster.Life);
        Assert.Contains(f.Player.Minions.OutputQueue,o=>o.Log=="Convocation recall"&&o.TargetId==id);
        Assert.DoesNotContain(f.Player.Minions.OutputQueue,o=>o.Log=="Convocation recall"&&o.TargetId==skeleton);
        Assert.Equal(3000,Program.Skills.CooldownMs(gem.Effect,gem.Level));
    }

    static async Task VerifyConvocationWithoutClearPosition()
    {
        using var f = new Fixture();
        ushort source = Assert.Single(f.Equip(("Summon Holy Relic", 20)));
        uint id = await Game.SummonFighter(f.Player, source, Game.SummonData.Find("SummonHolyRelic")!, (160, 160));
        var relic = f.Player.Summons.Fighters[id];
        int size = LivingCollision.Size(relic.Monster);
        var prior = relic.Monster.Walk.Position(10);
        f.Player.Use(f.Player.Layout with { GridW = 250, GridH = 250,
            Clearance = (x, y, body) => body < size || (x, y) == prior });

        ushort convocation = Assert.Single(f.Equip(("Convocation", 20)));
        Game.RecallMinionsLocked(f.Player, Game.SupportedSkill(f.Player, convocation), 10);

        Assert.Equal(prior, relic.Monster.Walk.Position(10));
        Assert.Equal(12, relic.RecallUntil);
        Assert.True(relic.RecallRate > 0);
        Assert.DoesNotContain(f.Player.Minions.OutputQueue, o => o.Log == "Convocation recall" && o.TargetId == id);
    }

    internal static async Task VerifyOfferingWithoutCorpse()
    {
        using var f = new Fixture();
        ushort source = Assert.Single(f.Equip(("Flesh Offering", 20)));
        uint mana = f.Player.PlayerMana;
        Assert.False(await Game.CastGemSkill(f.Player, source, (100, 100), (100, 100)));
        Assert.Equal(mana, f.Player.PlayerMana);
        Assert.Empty(f.Player.Summons.Offerings);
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
        internal ModuleLifetime Lifetime => lifetime;
        internal readonly ConnectionCiphers Ciphers = new(new byte[64], false);
        internal NetworkStream Stream => writer.GetStream();
        internal readonly Player Player;
        internal Fixture(Random? criticalRandom = null)
        {
            Player = new(new(1, "animate", 1000, 1000, 100, 100, null, []), 1, 1)
            {
                Character = { Name = "Animate" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(100) },
                Instance = new(),
                PlayerLife = 10000,
                PlayerMana = 10000,
                Connection = { PlayerSent = true },
                Pools = new(100, 10000, 10000, 2, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
                LeagueModule = new(new League("animate-test", "Standard", false, false), new HashSet<string>(["Game"])),
                CriticalRandom = criticalRandom ?? Random.Shared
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
        internal ushort[] Equip(params (string Name, int Level)[] gems)
        {
            Item Gem((string Name, int Level) gem)
            {
                var type = Program.Items.FindGem(gem.Name)!.Value;
                return ItemCatalog.Create(type.Type) with { GemVariant = type.Variant.Index,
                    GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(gem.Level) };
            }
            uint id = Game.ItemsOf(Player).Items(PlayerInventories.Weapon1).Single().Id;
            Game.ItemsOf(Player).Change(PlayerInventories.Weapon1, id, item => item with
            { Sockets = gems.Select(g => new ItemSocket(SocketColour.White, Gem(g))).ToArray(),
                Links = Enumerable.Repeat((byte)1, gems.Length).ToArray() });
            return Game.GemSkillEffects(Player).Select(g => g.Id).ToArray();
        }
        public void Dispose()
        {
            Player.Closed = true; lifetime.Stop(_ => { });
            PlayerInventories.Forget(Player.Character.Name!); Game.CombatLifetime = previousLifetime; Program.SetGameLogic(previous!);
            reader.Dispose(); writer.Dispose(); listener.Stop(); drain.GetAwaiter().GetResult(); TestEnvironment.ReleaseSaves(save);
        }
    }
}
