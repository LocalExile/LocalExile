using System.Text.Json;
using GameServer.Core;
using League = GameServer.Core.Accounts.League;
using GameServer.Core.World;
using GameServer.Modules.Ultimatum;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class UltimatumCompletionTests
{
    [Fact]
    public async Task Stateful_choices_use_paid_costs_and_reflect_curses_without_affecting_the_monster()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var p = f.Player;
        var overrides = new Dictionary<uint, int>();
        using var source = GameEvents.PlayerStatSources.Add("Game", (peer, stats) =>
        {
            if (!ReferenceEquals(peer, p)) return stats;
            var merged = new Dictionary<uint, int>(stats);
            foreach (var (key, value) in overrides) merged[key] = value;
            return Game.PlayerDebuffStats(peer, merged);
        });
        overrides[Stat.SelfLightningDamageOnSkillUsePctManaSpentOnCost] = 1000;
        ushort fireball = f.Equip(("Fireball", 20)).First();
        uint before = p.PlayerLife;
        Assert.True(Game.PayMana(p, fireball, out uint paid, out _));
        Assert.True(paid > 0);
        Assert.Equal(before - paid * 10, p.PlayerLife);
        p.PlayerMana = 0; before = p.PlayerLife;
        Assert.False(Game.PayMana(p, fireball, out _, out _)); Assert.Equal(before, p.PlayerLife);
        overrides.Clear(); overrides[Stat.CursesReflectedToSelf] = 1;
        ushort curse = f.Equip(("Temporal Chains", 20)).First();
        Game.MarkPlayerStats(p, PlayerStatStep.Sources);
        Assert.Equal(1, Game.CharacterPlayerStats(p).GetValueOrDefault(Stat.CursesReflectedToSelf));
        p.PlayerMana = 10000;
        p.EntryProtection.End(Game.AreaTime(p), p.Walk.Position(Game.AreaTime(p)), action: true);
        var enemy = new SpawnedMonster("trial curse target", new(110, 100, 0), 100, 5, 100000) { Hostile = true };
        enemy.SetTemporaryStats("trial", new Dictionary<uint, int> { [Stat.UnaffectedByCurses] = 1 });
        p.Area.Monsters[900] = enemy;
        p.Connection.LockstepClient = false;
        await p.Frames.Join("trial test", f.Stream, f.Ciphers, p);
        try
        {
            await p.Frames.Run(async () =>
            {
                Assert.True(Game.ApplyCurseLocked(p, enemy, curse, Game.AreaTime(p), aura: false));
                await Task.Yield();
                Assert.True(Game.HasPlayerDebuff(p, CurseCatalog.All["TemporalChains"].Buff));
            });
        }
        finally { p.Frames.Detach(p); }
        Assert.NotEmpty(enemy.Curses.All);
        Assert.All(enemy.Curses.Stats, stat => Assert.Equal(0, stat.Value));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
        await done.Task;
        await p.Frames.Run(() => Task.CompletedTask);
        Assert.True(Game.HasPlayerDebuff(p, CurseCatalog.All["TemporalChains"].Buff));
        int movement = Game.CharacterPlayerStats(p).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
        object rareAura = new(), trialFlask = new();
        var weakHinder = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -30 };
        await Game.HoldPlayerDebuff(p, rareAura, 505, 900, weakHinder);
        await Game.HoldPlayerDebuff(p, trialFlask, 505, p.Id,
            new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -50 });
        Assert.Equal(movement - 50, Game.CharacterPlayerStats(p).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        await Game.HoldPlayerDebuff(p, rareAura, 505, 900, weakHinder);
        Assert.Equal(movement - 50, Game.CharacterPlayerStats(p).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        await Game.ReleasePlayerDebuff(p, trialFlask);
        Assert.Equal(movement - 30, Game.CharacterPlayerStats(p).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        await Game.ReleasePlayerDebuff(p, rareAura);
        Assert.Equal(movement, Game.CharacterPlayerStats(p).GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));

        UltimatumTables.LoadData();
        var physical = UltimatumTables.Totem(UltimatumTables.Choices.Single(m => m.Id == "PhysTotemDaemon").Hash)!;
        var elemental = UltimatumTables.Totem(UltimatumTables.Choices.Single(m => m.Id == "EleTotemDaemon").Hash)!;
        Assert.Equal(7, physical.Enemies.Seconds);
        Assert.Equal(600, physical.Enemies.Stats[Stat.BasePhysicalDamagePctOfMaximumLifeTakenPerMinute]);
        Assert.Equal(600, physical.Enemies.Stats[Stat.BasePhysicalDamagePctOfMaximumEnergyShieldTakenPerMinute]);
        Assert.Equal(900, elemental.Enemies.Stats[Stat.BaseFireDamagePctOfMaximumLifePlusMaximumESTakenPerMinute]);
        double baseline = p.Degens.Physical;
        object totem = new();
        await Game.HoldPlayerDebuff(p, totem, physical.Enemies.Row, 910, physical.Enemies.Stats);
        Assert.Equal(baseline + (p.PlayerMaxLife + p.EnergyShield.Maximum) / 10d, p.Degens.Physical, 5);
        await Game.ReleasePlayerDebuff(p, totem);
        Assert.Equal(baseline, p.Degens.Physical, 5);

        ushort skeleton = f.Equip(("Summon Skeletons", 20)).First();
        uint minionId = await Game.SummonFighter(p, skeleton, Game.SummonData.Find("SummonSkeletons")!, (100, 100));
        var minion = p.Summons.Fighters[minionId];
        var ownerStats = Game.PlayerStatValues(p);
        int speed = Game.GolemModifiers(p, minion, ownerStats).Effects[Stat.AttackCastMovementSpeedPlusPct];
        int movementSpeed = Game.GolemModifiers(p, minion, ownerStats).Effects.MovementPct;
        Game.AddMinionStatBuff(p, minion, totem, physical.Enemies.Row, 910, physical.Enemies.Stats, 7);
        Assert.Equal(speed + 40, Game.GolemModifiers(p, minion, ownerStats).Effects[Stat.AttackCastMovementSpeedPlusPct]);
        Assert.Equal(movementSpeed + 40, Game.GolemModifiers(p, minion, ownerStats).Effects.MovementPct);
        // Another source of the same non-stacking buff does not double either the benefit or the degeneration.
        object secondTotem = new();
        Game.AddMinionStatBuff(p, minion, secondTotem, physical.Enemies.Row, 911, physical.Enemies.Stats, 7);
        Assert.Equal(speed + 40, Game.GolemModifiers(p, minion, ownerStats).Effects[Stat.AttackCastMovementSpeedPlusPct]);
        uint minionLife = minion.Monster.Life;
        double now = Game.AreaTime(p);
        typeof(Game).GetMethod("TickMinionStatBuffs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [p, now + 1]);
        Assert.InRange(minionLife - minion.Monster.Life, 1u, minion.Monster.MaxLife / 10 + 1);
        Game.RemoveMinionStatBuffs(p, minion, totem);
        Assert.Equal(speed + 40, Game.GolemModifiers(p, minion, ownerStats).Effects[Stat.AttackCastMovementSpeedPlusPct]);
        Game.RemoveMinionStatBuffs(p, minion, secondTotem);
        Assert.Equal(speed, Game.GolemModifiers(p, minion, ownerStats).Effects[Stat.AttackCastMovementSpeedPlusPct]);
    }

    [Fact]
    public async Task A_restored_party_deadline_resolves_confirmed_votes_while_the_game_clock_is_stopped()
    {
        using var game = new TriggeredSummonTests.Fixture();
        UltimatumTables.LoadData();
        var instance = new InstanceState();
        var strand = ClientTables.Table("WorldAreas").First(r => r.Text("Id") == "MapWorldsStrand");
        var layout = new AreaLayout((ushort)strand.Int("HASH16"), "MapWorldsStrand", 400, 400, 100, 100,
            (x, y) => x is > 0 and < 400 && y is > 0 and < 400, []);
        await using var owner = await ScarabEncounterTests.Wire.Open(instance, layout, 506);
        await using var peer = await ScarabEncounterTests.Wire.Open(instance, layout, 507);
        foreach (var p in new[] { owner.Player, peer.Player })
        {
            p.LeagueModule = new(new League("ultimatum-deadline", "Standard", false, false), new HashSet<string>(["Game", "Ultimatum"]));
            Program.InGame[p] = 0; instance.AddPlayer(p);
        }
        var reward = CharacterSaves.ToSaved(ItemCatalog.Create(Program.Items.Find("Metadata/Items/Currency/CurrencyRerollRare")!));
        var trial = new UltimatumRun(506); trial.Open();
        var choice = UltimatumTables.Choices.Single(m => m.Id == "PlayerDebuffCannotBlock");
        var party = new UltimatumParty();
        party.Join(owner.Player.Character.Name!, reward); party.Join(peer.Player.Character.Name!, reward);
        party.Vote(owner.Player.Character.Name!, 0, true, 1);
        instance.ContentState["Ultimatum/Trial"] = JsonSerializer.Serialize(new
        {
            Owner = owner.Player.Character.Name, X = 100, Y = 100, Level = (byte)70, Encounter = (byte)0,
            Preview = reward, Run = trial.Save() with { Offered = [choice.Hash], Active = [.. UltimatumTables.Choices
                .Where(m => m.Id is "PhysTotemDaemon" or "EleTotemDaemon").Select(m => m.Hash)] }, Party = party.Save(), ChoiceSeconds = 0d,
        });
        try
        {
            using var context = new Context();
            new UltimatumModule().Load(context);
            await GameEvents.RunPlayerEntered(owner.Player); await GameEvents.RunPlayerEntered(peer.Player);
            Assert.True(owner.Player.Paused); Assert.True(peer.Player.Paused);
            foreach (var tick in GameEvents.PausedTick.For(owner.Player)) await tick(owner.Player);
            var saved = JsonDocument.Parse(instance.ContentState["Ultimatum/Trial"]).RootElement;
            Assert.Equal((int)UltimatumRun.Stage.Fighting, saved.GetProperty("Run").GetProperty("Stage").GetInt32());
            Assert.False(owner.Player.Paused); Assert.False(peer.Player.Paused);
            Assert.NotEmpty(saved.GetProperty("Run").GetProperty("Living").EnumerateArray());
            Assert.Contains(choice.Hash, saved.GetProperty("Run").GetProperty("Active").EnumerateArray().Select(e => e.GetUInt16()));
            Assert.Equal(2, saved.GetProperty("Totems").GetArrayLength());
            foreach (var totem in saved.GetProperty("Totems").EnumerateArray())
            {
                var body = owner.Player.Area.Monsters[totem.GetProperty("Id").GetUInt32()];
                Assert.True(body.DamageImmune);
                Assert.Equal(2, body.Kit.Count);
                Assert.All(body.Kit, k => { Assert.True(k.Attack.NoContact); Assert.True(k.Attack.Damage.IsZero); });
            }
        }
        finally
        {
            Program.InGame.TryRemove(owner.Player, out _); Program.InGame.TryRemove(peer.Player, out _);
        }
    }

    sealed class Context : IModuleContext, IDisposable
    {
        readonly ModuleLifetime lifetime = new("Ultimatum");
        public ModManifest Manifest => new("Ultimatum", "1.0.0", ModKind.Feature, ["Game"], "ultimatum.dll");
        public IModuleLifetime Lifetime => lifetime;
        public string Folder => "";
        public void Log(string message) { }
        public T Settings<T>() => throw new NotSupportedException();
        public void SaveSettings<T>(T settings) => throw new NotSupportedException();
        public void ProvideLeagueRules(Func<LeagueRules> rules) { }
        public void Dispose() { lifetime.Stop(e => throw e); GameEventOwners.Release("Ultimatum", GameEventOwners.ModuleRank); }
    }
}
