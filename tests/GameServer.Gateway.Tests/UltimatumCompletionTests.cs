using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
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
        var rewardPool = typeof(UltimatumModule).GetMethod("RewardPool",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        ItemCatalog.BaseType[] Pool(string category) => (ItemCatalog.BaseType[])rewardPool.Invoke(null, [p, (byte)83, category])!;
        var gems = Pool("gem");
        Assert.NotEmpty(gems);
        Assert.DoesNotContain(gems, gem => gem.Id == "Metadata/Items/Gems/SkillGemVaalPortal");
        var nativeGemRows = GemSources.DropPool(Program.Items);
        Assert.All(gems, gem =>
        {
            Assert.True(Program.Items.Gem(gem) is { Variants: [{ Creatable: true }, ..] });
            Assert.True(nativeGemRows.Contains(gem.Row) || gem.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal));
        });
        var overlay = Program.Items.All.First(t => t.Supported && t.DropLevel <= 83
            && !t.Id.StartsWith("Metadata/Items/Gems/SkillGemVaal", StringComparison.Ordinal)
            && !nativeGemRows.Contains(t.Row) && Program.Items.Gem(t) is { Variants: [{ Creatable: true }, ..] });
        using (GemSources.RegisterOverlay("ultimatum-reward-test", overlay.Id))
            Assert.Contains(overlay, Pool("gem"));
        Assert.DoesNotContain(overlay, Pool("gem"));
        Assert.DoesNotContain(Pool("abyss"), t => t.Id.EndsWith("/JewelAbyssConglomerate", StringComparison.Ordinal));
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
        double now = Game.AreaTime(p);
        var tickMinionBuffs = typeof(Game).GetMethod("TickMinionStatBuffs",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        // Establish the simulation boundary before measuring one second; setup time is not part of this interval.
        tickMinionBuffs.Invoke(null, [p, now]);
        uint minionLife = minion.Monster.Life;
        tickMinionBuffs.Invoke(null, [p, now + 1]);
        Assert.InRange(minionLife - minion.Monster.Life, 1u, minion.Monster.MaxLife / 10 + 1);
        Game.RemoveMinionStatBuffs(p, minion, totem);
        Assert.Equal(speed + 40, Game.GolemModifiers(p, minion, ownerStats).Effects[Stat.AttackCastMovementSpeedPlusPct]);
        Game.RemoveMinionStatBuffs(p, minion, secondTotem);
        Assert.Equal(speed, Game.GolemModifiers(p, minion, ownerStats).Effects[Stat.AttackCastMovementSpeedPlusPct]);
        minion.Monster.MaxLife = minion.Monster.Life = 10000;
        minion.ShieldPool.SetMaximum(0);
        int fireResistance = Game.MonsterHitResistance(minion.Monster, DamageType.Fire, default, now).Value;
        minion.Monster.SetTemporaryStats("trial fire resistance", new Dictionary<uint, int>
            { [Stat.BaseFireDamageResistancePct] = 50 - fireResistance });
        Game.AddMinionStatBuff(p, minion, totem, elemental.Enemies.Row, 910, elemental.Enemies.Stats, 7);
        typeof(Game).GetMethod("TickMinionStatBuffs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [p, now + 2]);
        Assert.InRange(10000u - minion.Monster.Life, 749u, 751u);
        minion.Monster.SetTemporaryStats("trial elemental healing", new Dictionary<uint, int> { [Stat.BaseElementalDamageHeals] = 1 });
        typeof(Game).GetMethod("TickMinionStatBuffs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [p, now + 3]);
        Assert.InRange(minion.Monster.Life, 9999u, 10000u);

        var kinds = new HashSet<byte>();
        for (int seed = 0; seed < 150 && kinds.Count < 4; seed++)
        {
            var inscribed = Assert.IsType<Item>(UltimatumModule.CreateInscribedReward(p, 83, new Random(seed)));
            var nativeTrial = Assert.IsType<UltimatumTrialData>(inscribed.UltimatumTrial);
            kinds.Add(nativeTrial.RewardType);
            Assert.Contains(UltimatumTables.Encounters, e => e.Hash == nativeTrial.Encounter);
            Assert.All(nativeTrial.Modifiers, hash => Assert.NotNull(UltimatumTables.Find(hash)));
            Assert.True(inscribed.Payload().Length > 0);
            var savedTrial = JsonSerializer.Deserialize<CharacterSaves.SavedItem>(JsonSerializer.Serialize(CharacterSaves.ToSaved(inscribed)))!;
            var restored = CharacterSaves.FromSaved(savedTrial, Program.Items);
            Assert.Equal(nativeTrial.Reward, restored.UltimatumTrial!.Reward);
            Assert.Equal(nativeTrial.Sacrifice, restored.UltimatumTrial.Sacrifice);
            Assert.Equal(nativeTrial.Result, restored.UltimatumTrial.Result);
            Assert.Equal(nativeTrial.Modifiers, restored.UltimatumTrial.Modifiers);
        }
        Assert.Equal(4, kinds.Count);
        var nativeWriter = new BlobWriter();
        new UltimatumTrialData(83, 0x1122, 0x3344, [0x5566], 2, 0x778899aa).Write(nativeWriter);
        Assert.Equal(new byte[] { 83, 0x22, 0x11, 0x44, 0x33, 1, 0x66, 0x55, 0xaa, 0x99, 0x88, 0x77 }, nativeWriter.ToArray());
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
            p.Immune = true; Program.InGame[p] = 0; instance.AddPlayer(p);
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
                .Where(m => m.Id is "PhysTotemDaemon" or "EleTotemDaemon" || UltimatumTables.Daemon(m.Hash) is { Rank: 1 })
                .Select(m => m.Hash)] }, Party = party.Save(), ChoiceSeconds = 0d,
        });
        try
        {
            using var context = new Context();
            new UltimatumModule().Load(context);
            var scarab = Program.Items.Find("Metadata/Items/Scarabs/ScarabUltimatum1")!;
            var slot = new MapDevice.Slot(scarab.Hash, scarab.Class, scarab.Name, scarab.Row, [], 0) { BaseId = scarab.Id };
            var opening = new MapOpening(owner.Player, [slot], false,
                new(new(owner.Player.Layout.Hash, "MapWorldsStrand", "Strand", 3) { Level = 70 }, MapMods.None), "");
            MapScarabContent.Describe(opening);
            GameEvents.ResolveMapOpening(opening);
            Assert.Contains("Ultimatum", opening.HandledContent);
            Assert.Empty(opening.UnhandledContent);
            opening.Opening = opening.Opening! with
            { Mods = new(new Dictionary<uint, int> { [Stat.Of("map_nuke_everything")] = 1 }) };
            GameEvents.ResolveMapOpening(opening);
            Assert.Contains(opening.UnhandledContent, text => text.Contains("map rules block the trial"));
            var unrelated = new MapOpening(owner.Player, [], false, opening.Opening, "");
            GameEvents.ResolveMapOpening(unrelated);
            Assert.Empty(unrelated.UnhandledContent);
            await GameEvents.RunPlayerEntered(owner.Player); await GameEvents.RunPlayerEntered(peer.Player);
            var npc = owner.Player.Npcs.Values.Single().Npc;
            Assert.Equal(2, npc.StateMachine!.SharedStates[npc.StateMachine.Names!.ToList().IndexOf("in_area")]);
            Assert.True(GameEvents.UsesNpcLeagueFlags(owner.Player, npc));
            owner.Player.Connection.WorldOutput.Begin(1); peer.Player.Connection.WorldOutput.Begin(1);
            var previousArea = GameArea.Own(owner.Player.Area);
            try
            {
                owner.Player.Area.Delta.Take();
                await GameEvents.RunPlayerEntered(owner.Player); await GameEvents.RunPlayerEntered(peer.Player);
                var altar = JsonDocument.Parse(instance.ContentState["Ultimatum/Trial"]).RootElement.GetProperty("Altar").GetUInt32();
                var creates = owner.Player.Area.Delta.Take().Where(r => r.Kind == AreaDelta.Kind.Create && r.Entity == altar).ToArray();
                Assert.Equal(2, creates.Length);
                Assert.Single(creates, r => ReferenceEquals(r.Only, owner.Player));
                Assert.Single(creates, r => ReferenceEquals(r.Only, peer.Player));
            }
            finally { GameArea.Own(previousArea); }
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
            Assert.True(saved.GetProperty("Daemons").GetArrayLength() >= 8);
            Assert.All(saved.GetProperty("Daemons").EnumerateArray(), daemon =>
                Assert.True(owner.Player.Area.Monsters[daemon.GetProperty("Id").GetUInt32()].DamageImmune));
            foreach (var p in new[] { owner.Player, peer.Player })
                p.EntryProtection.End(Game.AreaTime(p), p.Walk.Position(Game.AreaTime(p)), action: true);
            var shade = owner.Player.Area.Monsters.Values.Single(m => m.Variety?.Id == "Metadata/Monsters/LeagueUltimatum/Wraith/Revenant");
            Assert.NotEmpty(shade.Kit);
            var ruinAttack = shade.Kit.First().Attack with { Ailments = Game.IncomingAilmentSettings(
                key => key == Stat.ApplyUltimatumRuinOnHit ? 1 : 0) };
            foreach (var hit in GameEvents.HitReceived.For(owner.Player)) hit(owner.Player, shade, ruinAttack, true);
            Assert.Equal(0, JsonDocument.Parse(instance.ContentState["Ultimatum/Trial"]).RootElement
                .GetProperty("Party")[0].GetProperty("Ruin").GetInt32());
            for (int i = 0; i < 7; i++)
                foreach (var hit in GameEvents.HitReceived.For(owner.Player)) hit(owner.Player, shade, ruinAttack, false);
            await new GameEvents.AreaTickRunner(new[] { owner.Player, peer.Player }.MinBy(p => p.Id)!).Run(0);
            saved = JsonDocument.Parse(instance.ContentState["Ultimatum/Trial"]).RootElement;
            Assert.Equal((int)UltimatumRun.Stage.Fighting, saved.GetProperty("Run").GetProperty("Stage").GetInt32());
            Assert.Equal((int)UltimatumParty.Status.Failed, saved.GetProperty("Party")[0].GetProperty("Status").GetInt32());
            Assert.Equal((int)UltimatumParty.Status.Active, saved.GetProperty("Party")[1].GetProperty("Status").GetInt32());
            for (int i = 0; i < 7; i++)
                foreach (var hit in GameEvents.HitReceived.For(peer.Player)) hit(peer.Player, shade, ruinAttack, false);
            await new GameEvents.AreaTickRunner(peer.Player).Run(0);
            saved = JsonDocument.Parse(instance.ContentState["Ultimatum/Trial"]).RootElement;
            Assert.Equal((int)UltimatumRun.Stage.Failed, saved.GetProperty("Run").GetProperty("Stage").GetInt32());
            Assert.All(saved.GetProperty("Party").EnumerateArray(), member =>
                Assert.Equal((int)UltimatumParty.Status.Failed, member.GetProperty("Status").GetInt32()));
            Assert.Empty(saved.GetProperty("Daemons").EnumerateArray());
            Assert.Empty(saved.GetProperty("DaemonCasts").EnumerateArray());
        }
        finally
        {
            Program.InGame.TryRemove(owner.Player, out _); Program.InGame.TryRemove(peer.Player, out _);
        }
        await TrialmasterPhases(reward);
    }

    static async Task TrialmasterPhases(CharacterSaves.SavedItem reward)
    {
        var instance = new InstanceState();
        var strand = ClientTables.Table("WorldAreas").First(r => r.Text("Id") == "MapWorldsStrand");
        var layout = new AreaLayout((ushort)strand.Int("HASH16"), "MapWorldsStrand", 400, 400, 100, 100,
            (x, y) => x is > 0 and < 400 && y is > 0 and < 400, []);
        await using var wire = await ScarabEncounterTests.Wire.Open(instance, layout, 508);
        var p = wire.Player;
        p.LeagueModule = new(new League("ultimatum-boss", "Standard", false, false), new HashSet<string>(["Game", "Ultimatum"]));
        Program.InGame[p] = 0; instance.AddPlayer(p);
        var trial = new UltimatumRun(508, 1, boss: true); trial.Open();
        var party = new UltimatumParty(); party.Join(p.Character.Name!, reward);
        var choice = UltimatumTables.Choices.Single(m => m.Id == "PlayerDebuffCannotBlock");
        instance.ContentState["Ultimatum/Trial"] = JsonSerializer.Serialize(new
        {
            Owner = p.Character.Name, X = 100, Y = 100, Level = (byte)83, Encounter = (byte)0,
            Preview = reward, Run = trial.Save() with { Offered = [choice.Hash] }, Party = party.Save(),
        });
        Context? context = null;
        System.Text.Json.Nodes.JsonObject Read() => System.Text.Json.Nodes.JsonNode.Parse(instance.ContentState["Ultimatum/Trial"])!.AsObject();
        async Task Reload(Action<System.Text.Json.Nodes.JsonObject> change)
        {
            context?.Dispose();
            var data = Read(); change(data); instance.ContentState["Ultimatum/Trial"] = data.ToJsonString();
            context = new(); new UltimatumModule().Load(context); await GameEvents.RunPlayerEntered(p);
        }
        try
        {
            await Reload(_ => { });
            await GameEvents.AnyPacket(p, 0x16b, [1, 0x6b, 0, 1]);
            var id = Read()["Boss"]!["Id"]!.GetValue<uint>();
            var boss = p.Area.Monsters[id];
            Assert.True(boss.Scripted); Assert.Equal(30, boss.Kit.Count);
            Assert.NotNull(boss.LifePhases);
            p.EntryProtection.End(Game.AreaTime(p), p.Walk.Position(Game.AreaTime(p)), action: true);
            await Game.HitMonster(p, id, boss, int.MaxValue, "trial phase regression", log: false);
            Assert.Equal((uint)((ulong)boss.MaxLife * 75 / 100), boss.Life);
            await Reload(data => data["Boss"]!["Next"] = 0);
            await new GameEvents.AreaTickRunner(p).Run(0);
            Assert.True(p.Paused); Assert.True(boss.DamageImmune);
            Assert.True(Read()["Boss"]!["FreezeSeconds"]!.GetValue<double>() > 0);
            // A retained deadline already expiring exercises restoration without a real-time wait.
            await Reload(data => data["Boss"]!["FreezeSeconds"] = double.Epsilon);
            foreach (var tick in GameEvents.PausedTick.For(p)) await tick(p);
            Assert.False(p.Paused); Assert.False(boss.DamageImmune);
            Assert.Equal(1, Read()["Boss"]!["Phase"]!.GetValue<int>());
            Assert.Equal(3, Read()["Boss"]!["Casts"]!.AsArray().Count);
            Assert.Equal(50, boss.LifePhases!.NextPercent);
            await Game.HitMonster(p, id, boss, int.MaxValue, "trial phase regression", log: false);
            await Reload(data => data["Boss"]!["Next"] = 0);
            await new GameEvents.AreaTickRunner(p).Run(0);
            Assert.Equal(2, Read()["Boss"]!["Phase"]!.GetValue<int>());
            Assert.Equal(5, Read()["Boss"]!["Zones"]!.AsArray().Count);
            var zone = Read()["Boss"]!["Zones"]![0]!;
            p.Walk.Teleport(zone["X"]!.GetValue<int>(), zone["Y"]!.GetValue<int>(), Game.AreaTime(p));
            var use = new InstanceTransfer.UseSkillOnObject(zone["Id"]!.GetValue<uint>(), 0x2909, 1, 0);
            Assert.True(await GameEvents.AnyObjectUse(p, use, Game.AreaTime(p)));
            Assert.Equal(4, Read()["Boss"]!["Zones"]!.AsArray().Count);
            Assert.False(await GameEvents.AnyObjectUse(p, use, Game.AreaTime(p)));
            await Game.HitMonster(p, id, boss, int.MaxValue, "trial phase regression", log: false);
            await Reload(data => data["Boss"]!["Next"] = 0);
            await new GameEvents.AreaTickRunner(p).Run(0);
            Assert.True(p.Paused);
            await Reload(data => data["Boss"]!["FreezeSeconds"] = double.Epsilon);
            foreach (var tick in GameEvents.PausedTick.For(p)) await tick(p);
            Assert.False(p.Paused); Assert.Equal(0, boss.LifePhases!.NextPercent);
            await Game.HitMonster(p, id, boss, int.MaxValue, "trial phase regression", log: false);
            Assert.Equal((int)UltimatumRun.Stage.Complete, Read()["Run"]!["Stage"]!.GetValue<int>());
            Assert.Null(Read()["Boss"]);
            await GameEvents.AnyPacket(p, 0x16a, [1, 0x6a]);
            Assert.Equal((int)UltimatumRun.Stage.Claimed, Read()["Run"]!["Stage"]!.GetValue<int>());
        }
        finally { context?.Dispose(); Program.InGame.TryRemove(p, out _); }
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
