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
    public async Task Convocation_recalls_followers_clears_actions_and_limits_regeneration_to_its_duration()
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
        Game.RecallMinionsLocked(f.Player,gem,10);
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
    [Fact]
    public async Task Queued_minion_gem_experience_never_lands_on_top_of_a_full_weapon_row()
    {
        using var f = new Fixture();
        var player = f.Player;
        f.Equip(("Raise Zombie", 5));
        var weapon = Game.ItemsOf(player).Items(PlayerInventories.Weapon1).Single();
        var sent = new List<ushort>();
        var previous = Program.Outgoing;
        Program.Outgoing = (to, bytes) =>
        {
            previous?.Invoke(to, bytes);
            if (ReferenceEquals(to, player) && bytes.Length >= 2) lock (sent) sent.Add((ushort)(bytes[0] << 8 | bytes[1]));
        };
        try
        {
            var at = player.Walk.Position(1);
            var ally = new SpawnedMonster("ally", new(at.X, at.Y, 10, (_, _) => true, 1000, 1000), 20, 5, 1000)
                { Hostile = false, AlliedMinion = true, OwnerId = player.Id, Level = 1 };
            player.Area.Monsters[0x7080] = ally;
            uint next = 0x7081;
            // A minion kill commits its gem experience and queues the 0x00c3; `between` runs before the queue drains.
            async Task<ushort[]> KillThen(Func<Task> between)
            {
                uint id = next++;
                var victim = new SpawnedMonster("victim", new(at.X + 2, at.Y, 10, (_, _) => true, 1000, 1000), 20, 5, 1)
                    { Life = 1, Variety = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie"), Level = 83 };
                player.Area.Monsters[id] = victim;
                player.Area.Grid.Set(new(id), (at.X + 2, at.Y));
                using (Game.ProjectileMutation(player))
                    Assert.True(Game.ScriptedAllyHitLocked(player, 0x7080, ally, id, victim,
                        new MonsterAttack(0x0102, 0.2, 5, DamagePacket.Of(DamageType.Physical, 1000, 1000)) { Spell = true }, 1, new Random(1)));
                Assert.Contains(player.Minions.OutputQueue, o => o.Kind == PlayerMinions.OutputKind.GemInventory);
                await between();
                lock (sent) sent.Clear();
                await Game.PublishMinionOutcomes(player);
                lock (sent) return [.. sent.Where(op => op is InstanceItems.GemExperienceId or InstanceItems.InventoryChangeId)];
            }
            Assert.Equal(new[] { InstanceItems.GemExperienceId }, await KillThen(() => Task.CompletedTask));
            // The resent weapon row already holds the kill's experience: the queued kill goes out as that row, not 0x00c3.
            Assert.Equal(new[] { InstanceItems.InventoryChangeId }, await KillThen(() =>
                Game.NativeReclaimSkin(player, new(PlayerInventories.InventoryId(PlayerInventories.Weapon1), weapon.Id))));
            Assert.Equal(new[] { InstanceItems.InventoryChangeId }, await KillThen(() => (Task)typeof(Game)
                .GetMethod("SendEnergyBladeInventories", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, [player])!));
        }
        finally { Program.Outgoing = previous; }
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
