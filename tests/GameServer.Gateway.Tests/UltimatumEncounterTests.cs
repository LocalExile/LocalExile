using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Ultimatum;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class UltimatumEncounterTests
{
    [Fact]
    public async Task A_trial_requires_confirmed_choices_and_pays_only_completed_rounds_once()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        UltimatumTables.LoadData();
        Assert.NotEmpty(UltimatumTables.Monsters);
        Assert.True(UltimatumTables.MonsterChoices.Count >= 3);
        Assert.Contains(UltimatumTables.Choices, m => m.Id == "MonsterBuffAcceleratingSpeed");
        var runes = UltimatumTables.Choices.Where(m => UltimatumTables.LightningRune(m.Hash) is not null)
            .OrderBy(m => m.Row).ToArray();
        var offers = Enumerable.Range(0, 1000).Select(seed => UltimatumTables.Offers([runes[2].Hash], seed, wave: 3))
            .First(offered => offered.Contains(runes[3].Hash));
        Assert.DoesNotContain(runes[0].Hash, offers);
        Assert.DoesNotContain(runes[1].Hash, offers);
        Assert.Contains(runes[3].Hash, offers);
        var reward = CharacterSaves.ToSaved(ItemCatalog.Create(Program.Items.Find("Metadata/Items/Currency/CurrencyRerollRare")!));
        var capture = UltimatumTables.Encounters.Single(e => e.Id == "CaptureVaal");
        var impurity = UltimatumTables.Choices.Single(m => m.Id == "PlayerDebuffMinusMaxElementalResistances");
        var circleChoices = UltimatumTables.EligibleChoices(capture.Row, faridun: false).ToHashSet();
        Assert.True(circleChoices.Count(m => m.Previous is null) >= 10);
        Assert.DoesNotContain(impurity, circleChoices);
        Assert.DoesNotContain(runes[0], circleChoices);
        Assert.Contains(impurity, UltimatumTables.EligibleChoices(capture.Row, faridun: true));
        Assert.Contains(runes[0], UltimatumTables.EligibleChoices(0, faridun: false));
        var captureTrial = new UltimatumRun(58);
        captureTrial.Open(capture.Row);
        Assert.All(captureTrial.Offered, hash => Assert.Contains(UltimatumTables.Find(hash)!, circleChoices));
        captureTrial.Accept(0, true); captureTrial.Spawned([1]);
        var resumedCapture = Assert.IsType<UltimatumRun>(UltimatumRun.Restore(captureTrial.Save()));
        Assert.True(resumedCapture.Killed(1));
        Assert.True(resumedCapture.Finish(reward, capture.Row));
        Assert.All(resumedCapture.Offered, hash => Assert.Contains(UltimatumTables.Find(hash)!, circleChoices));
        var party = new UltimatumParty();
        Assert.True(party.Join("Alice", reward)); Assert.True(party.Join("Bob", reward)); Assert.True(party.Join("Cara", reward));
        Assert.False(party.Join("Alice", reward));
        Assert.True(party.Vote("Alice", 1, true, 3)); Assert.True(party.Vote("Bob", 2, true, 3));
        Assert.Null(party.Resolve(505, 3));
        Assert.True(party.Vote("Cara", 1, false, 3)); Assert.Null(party.Resolve(505, 3));
        Assert.True(party.Vote("Cara", 1, true, 3)); Assert.Equal((byte)1, party.Resolve(505, 3));
        party.Bank(); Assert.All(party.Members, m => Assert.Single(m.Rewards));
        Assert.All(party.Members, m => Assert.Null(m.Vote));
        Assert.Single(party.Withdraw("Alice")!); Assert.Null(party.Withdraw("Alice"));
        Assert.True(party.Fail("Bob")); Assert.Null(party.Withdraw("Bob"));
        Assert.True(party.Any); Assert.Single(party.Active);
        var restoredParty = UltimatumParty.Restore(JsonSerializer.Deserialize<UltimatumParty.Member[]>(JsonSerializer.Serialize(party.Save()))!)!;
        Assert.True(restoredParty.Vote("Cara", 2, true, 3)); Assert.Equal((byte)2, restoredParty.Resolve(505, 3));
        restoredParty.Bank(); Assert.Equal(2, restoredParty.Withdraw("Cara")!.Length); Assert.False(restoredParty.Any);
        Assert.Null(UltimatumParty.Restore([party.Save()[0], party.Save()[0]]));
        Assert.Null(UltimatumParty.Restore([party.Save()[0] with { Status = UltimatumParty.Status.Failed, Rewards = [reward] }]));
        var deadline = new UltimatumDecisionClock();
        deadline.Advance(12, everyonePresent: false); Assert.Equal(30, deadline.Remaining);
        deadline.Advance(12, everyonePresent: true);
        var resumedDeadline = new UltimatumDecisionClock(deadline.Remaining);
        resumedDeadline.Advance(18, everyonePresent: true); Assert.True(resumedDeadline.Expired);
        var overdue = new UltimatumParty();
        overdue.Join("Alice", reward); overdue.Join("Bob", reward);
        overdue.Vote("Alice", 2, true, 3); overdue.Vote("Bob", 0, false, 3);
        Assert.Null(overdue.Resolve(505, 3)); Assert.Equal((byte)2, overdue.Resolve(505, 3, expired: true));
        Assert.Equal(1, overdue.TakeChargeLosses("Alice", 1.2));
        var resumedLoss = UltimatumParty.Restore(overdue.Save())!;
        Assert.Equal(0, resumedLoss.TakeChargeLosses("Alice", 1.9));
        Assert.Equal(3, resumedLoss.TakeChargeLosses("Alice", 4.1));
        Assert.Equal(0, resumedLoss.TakeChargeLosses("Bob", .9));
        var circles = new UltimatumObjective(UltimatumObjective.Kind.Conquer, 5, circleRadius: 8, circles: [new(10, 10), new(40, 40)]);
        circles.Advance(3, [(10, 10), (10, 10), (40, 40)]);
        Assert.All(circles.State.Circles, c => Assert.Equal(3, c.Seconds));
        circles.Advance(2, [(10, 10), (40, 40)]); Assert.True(circles.Ready);
        await Game.SetModulePause(fixture.Player, "test/ultimatum", true);
        Assert.True(fixture.Player.Paused);
        await Game.SetPaused(fixture.Player, false); Assert.True(fixture.Player.Paused);
        await Game.SetModulePause(fixture.Player, "test/other", true);
        await Game.SetModulePause(fixture.Player, "test/ultimatum", false); Assert.True(fixture.Player.Paused);
        await Game.SetModulePause(fixture.Player, "test/other", false); Assert.False(fixture.Player.Paused);
        var trial = new UltimatumRun(505, 2, boss: true);
        Assert.Null(trial.Claim());
        Assert.True(trial.Open());
        Assert.False(trial.Open());
        Assert.Equal(3, trial.Offered.Count);
        Assert.Null(trial.Accept(0, false));
        Assert.Null(trial.Accept(3, true));
        Assert.NotNull(trial.Accept(0, true));
        Assert.Null(trial.Accept(0, true));
        Assert.Null(trial.Claim());
        trial.Spawned([41, 42]);
        Assert.False(trial.Killed(99));
        Assert.False(trial.Killed(41));
        Assert.False(trial.Finish(reward));
        var restored = UltimatumRun.Restore(JsonSerializer.Deserialize<UltimatumRun.Snapshot>(JsonSerializer.Serialize(trial.Save()))!)!;
        Assert.Single(restored.Living);
        Assert.True(restored.Killed(42));
        Assert.True(restored.Finish(reward));
        Assert.False(restored.Finish(reward));
        Assert.True(restored.BossRound);
        Assert.Single(restored.Rewards);
        Assert.Single(restored.Claim()!);
        Assert.Null(restored.Claim());
        Assert.Empty(restored.Rewards);
        var failed = new UltimatumRun(505);
        failed.Open(); failed.Accept(0, true); failed.Spawned([51]);
        failed.Killed(51); failed.Finish(reward); failed.Accept(0, true); failed.Spawned([52]);
        failed.Fail();
        Assert.Empty(failed.Rewards);
        Assert.Empty(failed.Living);
        Assert.Null(failed.Claim());
        Assert.Null(UltimatumRun.Restore(trial.Save() with { Living = [0] }));
        Assert.Null(UltimatumRun.Restore(trial.Save() with { Living = [42, 42] }));
        var full = new UltimatumRun(505);
        full.Open();
        for (int i = 0; i < 10; i++)
        {
            Assert.NotEmpty(full.Offered);
            Assert.NotNull(full.Accept(0, true));
            full.Spawned([(uint)(100 + i)]);
            Assert.True(full.Killed((uint)(100 + i)));
            Assert.True(full.Finish(reward));
        }
        Assert.Equal(UltimatumRun.Stage.Complete, full.Current);
        Assert.Equal(10, full.Claim()!.Count);
        Game.LoadMonsterModsData();
        for (int seed = 0; seed < 8; seed++)
        {
            var rare = UltimatumModule.LethalRareModifiers(UltimatumTables.Monsters[0], 83, seed);
            Assert.InRange(rare.Affixes.Count(), 4, 6);
            Assert.All(rare.Affixes, mod => Assert.NotNull(Program.Items.Mods.ByHash(mod.Hash)));
        }

        foreach (var kind in new[] { UltimatumObjective.Kind.Survival, UltimatumObjective.Kind.Conquer })
        {
            var timed = new UltimatumRun(505, 1);
            timed.Open(); timed.Accept(0, true);
            var objective = kind == UltimatumObjective.Kind.Survival ? new UltimatumObjective(kind, 15)
                : new UltimatumObjective(kind, 5, circleRadius: 8, circles: [new(10, 10), new(40, 40)]);
            timed.Spawned([81], objective);
            objective.Advance(2, 10, 10);
            Assert.False(timed.Killed(81));
            Assert.False(timed.Finish(reward));
            var resumed = UltimatumRun.Restore(JsonSerializer.Deserialize<UltimatumRun.Snapshot>(JsonSerializer.Serialize(timed.Save()))!)!;
            Assert.Empty(resumed.Living);
            resumed.Replenished([82, 83]);
            Assert.Null(resumed.Claim());
            if (kind == UltimatumObjective.Kind.Conquer)
            {
                resumed.Objective!.Advance(10, 100, 100);
                Assert.Equal(2, resumed.Objective.State.Circles[0].Seconds);
                resumed.Objective.Advance(3, 10, 10);
                Assert.Equal(1, resumed.Objective.Captured);
                Assert.False(resumed.Finish(reward));
                resumed.Objective.Advance(5, 40, 40);
            }
            else resumed.Objective!.Advance(13, 100, 100);
            Assert.True(resumed.Ready);
            Assert.True(resumed.Finish(reward));
            Assert.Empty(resumed.Living);
            Assert.Single(resumed.Claim()!);
            Assert.Null(resumed.Claim());
        }

        var defence = new UltimatumRun(505, 1);
        defence.Open(); defence.Accept(0, true);
        var altar = new UltimatumObjective(UltimatumObjective.Kind.Defense, 2, altarLife: 100);
        defence.Spawned([91, 92], altar);
        altar.Advance(500, 0, 0);
        Assert.Equal(100u, altar.State.AltarLife);
        var enemy = new SpawnedMonster("attacker", new(0, 0, 1, width: 20, height: 20), 60, 5, 100) { Life = 100 };
        var hit = new MonsterAttack(0x4000, 1, 8, DamagePacket.Of(DamageType.Physical, 20, 20));
        Assert.InRange(UltimatumModule.AltarHit(enemy, hit, altar, 0, new Random(505)), 20u, 26u);
        enemy.SetTemporaryStats("altar immunity", new Dictionary<uint, int> { [Stat.CannotDamageUltimatumAltar] = 1 });
        Assert.Equal(0u, UltimatumModule.AltarHit(enemy, hit, altar, 0, new Random(505)));
        enemy.RemoveTemporaryStats("altar immunity");
        enemy.Dead = true;
        Assert.Equal(0u, UltimatumModule.AltarHit(enemy, hit, altar, 0, new Random(505)));
        Assert.False(defence.Killed(91));
        altar.Damage(1000);
        Assert.True(altar.Destroyed);
        Assert.False(defence.Killed(92));
        Assert.False(defence.Finish(reward));
        defence.Fail(); Assert.Null(defence.Claim());
        Assert.Null(UltimatumObjective.Restore(altar.State with { Target = double.NaN }));
        Assert.Null(UltimatumObjective.Restore(altar.State with { AltarLife = 101 }));

        string[] objectives = ["exterminate", "survival", "defense", "conquer"];
        for (int kind = 0; kind < objectives.Length; kind++)
        {
            int selected = kind;
            var picked = UltimatumTables.PickEncounter(new Random(505), id =>
                id == $"map_ultimatum_{objectives[selected]}_encounter_chance_+%" ? 0 : -100);
            Assert.Equal(kind, picked!.Kind);
        }
        await SharedTrial(reward);
    }

    static async Task SharedTrial(CharacterSaves.SavedItem reward)
    {
        var instance = new InstanceState();
        var strand = ClientTables.Table("WorldAreas").First(r => r.Text("Id") == "MapWorldsStrand");
        var layout = new AreaLayout((ushort)strand.Int("HASH16"), "MapWorldsStrand", 400, 400, 100, 100,
            (x, y) => x is > 0 and < 400 && y is > 0 and < 400, []);
        instance.AreaStats(() => new Dictionary<uint, int> { [Stat.MapAreaContainsUltimatum] = 1, [Stat.MapUltimatumRewardsAreCatalysts] = 1 });
        await using var owner = await ScarabEncounterTests.Wire.Open(instance, layout, 505);
        await using var peer = await ScarabEncounterTests.Wire.Open(instance, layout, 505);
        foreach (var p in new[] { owner.Player, peer.Player })
        {
            p.LeagueModule = new(new GameServer.Core.Accounts.League("ultimatum-test", "Standard", false, false),
                new HashSet<string>(["Game", "Ultimatum"]));
            Program.InGame[p] = 0; instance.AddPlayer(p);
        }
        var trial = new UltimatumRun(505, 3);
        trial.Open(); trial.Accept(0, true); trial.Spawned([100]); trial.Killed(100); trial.Finish(reward);
        var party = new UltimatumParty();
        party.Join(owner.Player.Character.Name!, reward, [reward]); party.Join(peer.Player.Character.Name!, reward, [reward]);
        string choosing = JsonSerializer.Serialize(new
        {
            Owner = owner.Player.Character.Name, X = 100, Y = 100, Level = (byte)70, Encounter = (byte)0, Total = 1,
            Preview = reward, Run = trial.Save(), Party = party.Save(),
        });
        string Stage() => JsonDocument.Parse(instance.ContentState["Ultimatum/Trial"]).RootElement.GetProperty("Run").GetProperty("Stage").GetInt32().ToString();
        try
        {
            using (var placement = new Context())
            {
                new UltimatumModule().Load(placement);
                await GameEvents.RunAreaPopulated(new(owner.Player, 70, 13, []));
                using var placed = JsonDocument.Parse(instance.ContentState["Ultimatum/Trial"]);
                var preview = placed.RootElement.GetProperty("Preview").GetProperty("Type").GetUInt32();
                var quality = Program.Items.AlternateQualityOf(Program.Items.ByHash(preview)!);
                Assert.True(quality.HasValue && ClientTables.Table("AlternateQualityTypes")[quality.Value].Bool("IsCatalyst"));
            }
            instance.ContentState.TryRemove("Ultimatum/Trial", out _);
            using (var context = new Context())
            {
                new UltimatumModule().Load(context);
                var runner = new GameEvents.AreaTickRunner(owner.Player);
                instance.World.Clock.Start();
                await runner.Run(0);
                Assert.False(owner.Player.Paused);
                instance.ContentState["Ultimatum/Trial"] = choosing;
                await runner.Run(0);
                Assert.True(owner.Player.Paused);
                await GameEvents.RunPlayerEntered(owner.Player); await GameEvents.RunPlayerEntered(peer.Player);
                Assert.True(owner.Player.Paused); Assert.True(peer.Player.Paused);
                await Game.SetPaused(peer.Player, false); Assert.True(peer.Player.Paused);
            }
            Assert.False(owner.Player.Paused);
            using (var context = new Context())
            {
                new UltimatumModule().Load(context);
                await new GameEvents.AreaTickRunner(owner.Player).Run(0);
                Assert.True(owner.Player.Paused);
                await GameEvents.RunPlayerDied(owner.Player, 0);
                Assert.Equal(((int)UltimatumRun.Stage.Choosing).ToString(), Stage());
                Assert.True(peer.Player.Paused);
                Assert.True(await GameEvents.AnyPacket(owner.Player, InstanceUltimatum.WithdrawId, [1, 0x6a]));
                Assert.Empty(instance.Ground.All());
                Assert.True(await GameEvents.AnyPacket(peer.Player, InstanceUltimatum.WithdrawId, [1, 0x6a]));
                Assert.Single(instance.Ground.All());
                Assert.Equal(((int)UltimatumRun.Stage.Claimed).ToString(), Stage());
                Assert.False(peer.Player.Paused);
                await GameEvents.AnyPacket(peer.Player, InstanceUltimatum.WithdrawId, [1, 0x6a]);
                Assert.Single(instance.Ground.All());
                Assert.Equal(new TrialmasterHistory(-1, 0), TrialmasterHistory.For(owner.Player.Character.Name!));
                var withdrawn = TrialmasterHistory.For(peer.Player.Character.Name!);
                var greeting = UltimatumTables.PickTrialmasterAudio("ApproachShout", withdrawn.Streak, withdrawn.WithdrawnRound);
                Assert.Equal("TrialmasterPlayerTookRewardLastTimeRoundOneRandom", ClientTables.Table("NPCTextAudio")[greeting!.Value.AudioRow].Text("Id"));
            }
            var next = new UltimatumRun(505, 1);
            next.Open();
            var noBlock = UltimatumTables.Choices.Single(m => m.Id == "PlayerDebuffCannotBlock");
            ushort buffRow = Assert.Single(UltimatumTables.PlayerBuffs(noBlock.Hash)).Row;
            bool HasNoBlock() => peer.Player.Area.Buffs.Has(peer.Player.Id, buffRow, peer.Player.Id);
            var remaining = new UltimatumParty();
            remaining.Join(owner.Player.Character.Name!, reward); remaining.Join(peer.Player.Character.Name!, reward);
            remaining.Vote(peer.Player.Character.Name!, 0, true, next.Offered.Count);
            instance.ContentState["Ultimatum/Trial"] = JsonSerializer.Serialize(new
            {
                Owner = owner.Player.Character.Name, X = 100, Y = 100, Level = (byte)70, Encounter = (byte)0,
                Preview = reward, Run = next.Save() with { Offered = [noBlock.Hash] }, Party = remaining.Save(),
            });
            await owner.DisposeAsync();
            using (var context = new Context())
            {
                new UltimatumModule().Load(context);
                await GameEvents.RunPlayerDied(owner.Player, 0);
                Assert.Equal(((int)UltimatumRun.Stage.Fighting).ToString(), Stage());
                Assert.Contains(peer.Player.Area.Monsters.Values, m => !m.Dead);
                Assert.True(HasNoBlock());
            }
            Assert.False(HasNoBlock());
            using (var context = new Context())
            {
                new UltimatumModule().Load(context);
                await new GameEvents.AreaTickRunner(peer.Player).Run(0);
                Assert.Equal(((int)UltimatumRun.Stage.Fighting).ToString(), Stage());
                Assert.True(HasNoBlock());
                await GameEvents.RunPlayerDied(peer.Player, 0);
                Assert.False(HasNoBlock());
                Assert.Equal(((int)UltimatumRun.Stage.Failed).ToString(), Stage());
                Assert.False(peer.Player.Paused);
                Assert.Equal(new TrialmasterHistory(-1, 0), TrialmasterHistory.For(peer.Player.Character.Name!));
            }
        }
        finally
        {
            foreach (var p in new[] { owner.Player, peer.Player })
            { Program.InGame.TryRemove(p, out _); instance.RemovePlayer(p.Id); PlayerInventories.Forget(p.Character.Name!); }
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

    [Fact]
    public void The_native_codec_keeps_choice_confirmation_and_mixed_row_endianness()
    {
        Assert.True(InstanceUltimatum.TryReadChoice([1, 0x6b, 2, 0], out var hover));
        Assert.Equal(new InstanceUltimatum.Choice(2, false), hover);
        Assert.False(InstanceUltimatum.TryReadChoice([1, 0x6b, 255, 1], out _));
        Assert.True(InstanceUltimatum.IsWithdraw([1, 0x6a]));
        Assert.False(InstanceUltimatum.IsWithdraw([1, 0x6a, 1]));
        Assert.False(InstanceUltimatum.TryReadChoice([1, 0x6b, 0, 2], out _));
        Assert.False(InstanceUltimatum.TryReadChoice([1, 0x6b, 0, 1, 0], out _));
        Assert.Equal("016F000000013FC0000002000001FF0001341200027856BC9A",
            Convert.ToHexString(InstanceUltimatum.Choices(1, 1.5f, 2, 0, 0, true, 255, [0x1234], [0x5678, 0x9abc])));
        Assert.Equal("016D0000000100000002", Convert.ToHexString(InstanceUltimatum.Progress(1, 2)));
        Assert.Equal("016E00", Convert.ToHexString(InstanceUltimatum.Encounter(0)));
        Assert.Equal("01700178563412FF000000", Convert.ToHexString(InstanceUltimatum.Votes([(0x12345678, 255)])));
        using var fixture = new TriggeredSummonTests.Fixture();
        UltimatumTables.LoadData();
        var precise = UltimatumTables.Modifiers.Single(m => m.Id == "MonsterHitsCantBeEvaded");
        foreach (string id in new[] { "PlayerDebuffRecoveryReduction1", "PlayerDebuffRecoveryReduction2",
            "PlayerDebuffAreaAndProjectileSpeed", "PlayerDebuffBuffsExpireFaster", "PlayerDebuffCooldownSpeed",
            "PlayerDebuffExtraCriticalRolls", "PlayerDebuffCancelFlaskEffectOnFlaskUse",
            "PlayerDebuffMinusMaxElementalResistances", "PlayerDebuffReducedNonCurseAuraEffect", "PlayerDebuffCannotBlock",
            "PlayerDebuffIncreasingVulnerability", "PlayerDebuffHinderedMsOnFlaskUse",
            "PlayerDebuffCursesandNonDamagingAilmentsReflectedToSelf", "PlayerDebuffSelfLightningDamageOnSkillUseManaSpentOnCostHigh",
            "PlayerDebuffRandomProjectileDirection", "PlayerDebuffAurasAffectAllies",
            "PlayerDebuffUltimatumDealNoDamageFor2SecondEvery8Seconds", "PlayerDebuffUltimatumLoseChargesEverySecond" })
        {
            var choice = UltimatumTables.Modifiers.Single(m => m.Id == id);
            Assert.Contains(choice, UltimatumTables.Choices);
            Assert.NotEmpty(UltimatumTables.PlayerBuffs(choice.Hash));
        }
        var small = UltimatumTables.Modifiers.Single(m => m.Id == "PlayerDebuffAreaAndProjectileSpeed");
        Assert.Equal(0, UltimatumModule.Vulnerability(.9));
        Assert.Equal(2, UltimatumModule.Vulnerability(1)); Assert.Equal(50, UltimatumModule.Vulnerability(1000));
        Assert.False(UltimatumModule.DamageDisabled(7.9)); Assert.True(UltimatumModule.DamageDisabled(8));
        Assert.True(UltimatumModule.DamageDisabled(9.9)); Assert.False(UltimatumModule.DamageDisabled(10));
        Assert.True(UltimatumModule.DamageDisabled(16));
        var areaStats = Assert.Single(UltimatumTables.PlayerBuffs(small.Hash)).Stats;
        var charging = new UltimatumModule.Rune(42, 0).Charge(10, true, 1, out bool armed);
        Assert.False(armed);
        charging = charging.Charge(10.9, true, 1, out armed); Assert.False(armed);
        charging = charging.Charge(11, false, 1, out armed); Assert.False(armed); Assert.Null(charging.ChargeStarted);
        charging = charging.Charge(12, true, 1, out armed);
        charging = charging.Charge(13, true, 1, out armed); Assert.True(armed);
        var reloadedCharge = JsonSerializer.Deserialize<UltimatumModule.Rune>(JsonSerializer.Serialize(charging))!;
        reloadedCharge.Charge(13, true, 1, out armed); Assert.True(armed);
        Assert.Equal(.4, SkillArea.Modifier(k => areaStats.GetValueOrDefault(k), true), 8);
        Assert.Equal(40, ProjectileSpeed.CellsPerSecond(1087, k => areaStats.GetValueOrDefault(k), _ => 0), 0);
        foreach (string id in new[] { "LightningRuneDaemon1", "LightningRuneDaemon2", "LightningRuneDaemon3", "LightningRuneDaemon4" })
        {
            var choice = UltimatumTables.Modifiers.Single(m => m.Id == id);
            Assert.Contains(choice, UltimatumTables.Choices);
            var rune = UltimatumTables.LightningRune(choice.Hash)!;
            Assert.InRange(rune.Count, 3, 5);
            var attack = UltimatumModule.RuneAttack(fixture.Player, rune.Variety, 83);
            Assert.False(attack.Damage.IsZero); Assert.NotNull(attack.Storm);
            Assert.InRange(attack.Storm!.Falls, 20, 30);
            Assert.Equal(2.5, attack.Storm.FirstDamageFactor);
            Assert.Equal((20, 30), Game.StormFalls(attack.Storm, 10, (20, 30), 42, 1)[0].Cell);
            Assert.All(Game.StormFalls(attack.Storm, 10, (20, 30), 42, 1), fall => Assert.InRange(fall.At, 10, 13));
        }
        Assert.Equal(75, precise.Row);
        Assert.Equal(new ushort[] { 75 }, UltimatumTables.WireRows([precise.Hash]));
        Assert.Equal("016F000000020000000000000000FF00014B000000",
            Convert.ToHexString(InstanceUltimatum.Choices(2, 0, 0, 0, 0, false, 255, UltimatumTables.WireRows([precise.Hash]), [])));
        var states = ObjectTypes.SharedStates();
        foreach (string type in new[] { "UltimatumChallengeInteractable", "CaptureRune" })
        {
            var row = ObjectTypes.All().Single(e => e.Type == "Metadata/Terrain/Leagues/Ultimatum/Objects/" + type).Row;
            var components = ObjectTypes.Components(row);
            var sm = ObjectTypes.StateMachine(row, states)!;
            byte[] blob = type == "CaptureRune" ? new QuestObject(10, 20, components) { StateMachine = sm }.Blob()
                : new MonsterObject(10, 20, 100, components, StateMachine: sm, Team: 0).Blob();
            Assert.NotEmpty(blob);
        }
    }
}
