using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed partial class ReservationCurseSummonTests
{
    [Fact]
    public async Task Caustic_ground_respects_pacify_and_applies_player_damage_modifiers_once()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Caustic Arrow");
        var player = battle.Player;
        var enemy = battle.Enemy;
        var ground = new MonsterGroundSpec("CausticCloud", 0, new Dictionary<uint, int>
        {
            [Stat.BaseChaosDamageTakenPerMinute] = 6000,
            [Stat.IsInCausticCloud] = 1,
        }, 10, 4);
        var attack = new MonsterAttack(1, 1, 10, DamagePacket.Empty) { Ground = ground };
        await Game.LeaveSkillGround(player, 200, attack, (100, 100));
        var normal = Assert.Single(Game.HostileGroundsIn(player.Area));

        var skills = Game.SkillsFor(player);
        int effect = skills.EffectRow("Pacify");
        var pacify = new Game.SupportedGem(effect, 1, 0, [], skills.EffectStats(effect, 1).ToDictionary(s => s.Item1, s => s.Item2));
        Assert.True(Game.ApplyCurseLocked(player, enemy, 1, Game.AreaTime(player) - 7, false, captured: pacify));
        await Game.LeaveSkillGround(player, 200, attack, (110, 100));
        var suppressed = Assert.Single(Game.HostileGroundsIn(player.Area), g => g.Id != normal.Id);
        Assert.Equal(0, suppressed.Stats.GetValueOrDefault(Stat.BaseChaosDamageTakenPerMinute));
        Assert.Equal(1, suppressed.Stats[Stat.IsInCausticCloud]);
        Assert.Equal(6000, normal.Stats[Stat.BaseChaosDamageTakenPerMinute]);

        player.InCausticCloud = true;
        battle.StatOverrides[Stat.ChaosDamageTakenOverTimePlusPctWhileInCausticCloud] = 50;
        battle.StatOverrides[Stat.ChaosDamageTakenOverTimePlusPct] = 30;
        await Game.AddPlayerDebuff(player, 207, 0, new Dictionary<uint, int>
        {
            [Stat.BaseChaosDamageTakenPerMinute] = normal.Stats[Stat.BaseChaosDamageTakenPerMinute],
        }, 30);

        var stats = Game.PlayerStatValues(player);
        Assert.Equal(50, stats.GetValueOrDefault(Stat.ChaosDamageTakenOverTimePlusPctWhileInCausticCloud));
        Assert.Equal(100, player.Degens.Other, 6);
        double trapCarry = 0, physicalCarry = 0;
        int loss = Game.ApplyGroundDegenOverTime(player, 0, 1, 1, 1, default, false, stats.GetValueOrDefault,
            ref trapCarry, ref physicalCarry, out _, stats);
        Assert.Equal(180, loss);
    }

    [Fact]
    public void Limit_free_aura_keeps_its_slot_when_regular_hexes_are_replaced()
    {
        var curses = new MonsterCurses();
        MonsterCurses.Curse Hex(uint caster, string effect, ushort instance) =>
            new(caster, effect, 0, CurseCatalog.All[effect].Buff, instance, instance, 20, false, false,
                new Dictionary<uint, int>());

        curses.Put(Hex(1, "Flammability", 1), 1);
        curses.Put(Hex(2, "Enfeeble", 2) with { Aura = true, IgnoresLimit = true, Until = 10 }, 0);
        Assert.Equal(2, curses.All.Count);
        curses.Put(Hex(1, "ElementalWeakness", 3), 1);
        Assert.Equal(new[] { (1u, "ElementalWeakness"), (2u, "Enfeeble") }, curses.All.Keys.OrderBy(key => key.Caster));
        curses.Expire(10);
        Assert.Equal((1u, "ElementalWeakness"), Assert.Single(curses.All.Keys));
    }

    [Fact]
    public void LifeReservationIsSeparateCappedAndCursesReplaceWithoutMutatingMods()
    {
        var pools = new CharacterStats.Pools(90, 1200, 800, 2, 0, LifeReservationEfficiencyPct: 100);
        var life = new AuraCatalog.Aura(1, 0, "Vitality", "Vitality", 1, 153, 200, 0, ReservesLife: true);
        var mana = life with { SkillId = 2, ReservesLife = false, ManaFlat = 0, ManaPercent = 5000 };
        Assert.Equal(100, AuraCatalog.RequiredLife(pools, [life, mana]));
        Assert.Equal(400, AuraCatalog.RequiredMana(pools, [life, mana]));
        Assert.Equal(67, AuraCatalog.RequiredLife(pools, [life with { ReservationEfficiencyPct = 100 }]));
        var player = new Player(new(1, "reserve-test", 100, 100, 10, 10, null, []), 1, 1) { Pools = pools, PlayerLife = 1200 };
        player.Auras[1] = life;
        Assert.Equal(1100u, player.PlayerUnreservedLife);
        double carry = 0;
        Assert.Equal(1100u, PetrifiedBlood.RecoverLife(player, 1000, 500, ref carry));
        Assert.Empty(AuraCatalog.Restore(["Vitality"], [life with { ManaFlat = 2400 }], pools));
        var curses = new MonsterCurses();
        var original = new MonsterModEffects(new Dictionary<uint, int> { [Stat.BaseFireDamageResistancePct] = 20 });
        MonsterCurses.Curse Curse(uint caster, string effect, int value, double at) => new(caster, effect, 1, 71, (ushort)at, at, 20, false, false,
            new Dictionary<uint, int> { [Stat.BaseFireDamageResistancePct] = value });
        curses.Put(Curse(1, "Flammability", -36, 1), 1);
        Assert.Equal(-16, original.Combine(curses.Stats).Resistance(DamageType.Fire));
        curses.Put(Curse(2, "Flammability", -20, 2), 1);
        Assert.Equal(-16, original.Combine(curses.Stats).Resistance(DamageType.Fire));
        curses.Put(Curse(1, "ElementalWeakness", -30, 3), 1);
        Assert.DoesNotContain((1u, "Flammability"), curses.All.Keys);
        Assert.Equal(-30, curses[Stat.BaseFireDamageResistancePct]);
        Assert.Single(curses.All);
        curses.Put(Curse(2, "Flammability", -20, 4), 2);
        Assert.Equal(-50, curses[Stat.BaseFireDamageResistancePct]);
        Assert.Equal(20, original.Resistance(DamageType.Fire));
        curses.Expire(20);
        Assert.Empty(curses.All); Assert.Empty(curses.Stats);
        curses.Put(Curse(3, "TemporalChains", -10, 21) with { Aura = true, ExpandedCapacity = 6, Until = 60 }, 1);
        curses.Put(Curse(1, "Flammability", -20, 22) with { Until = 60 }, 1);
        curses.Put(Curse(1, "ElementalWeakness", -30, 23) with { Until = 60 }, 1);
        Assert.Equal(2, curses.All.Count);
        Assert.Contains((3u, "TemporalChains"), curses.All.Keys);
        Assert.Contains((1u, "ElementalWeakness"), curses.All.Keys);
        Assert.DoesNotContain((1u, "Flammability"), curses.All.Keys);
        curses.Clear();
        curses.Put(Curse(1, "Flammability", -20, 22) with { Until = 60 }, 2);
        curses.Put(Curse(1, "ElementalWeakness", -30, 23) with { Until = 60 }, 2);
        curses.Put(Curse(3, "TemporalChains", -10, 24) with { Aura = true, ExpandedCapacity = 6, Until = 60 }, 1);
        Assert.Equal(3, curses.All.Count);
        Assert.Equal(16, CurseCatalog.All.Values.Count(curse => curse.Family is null));
        Assert.False(CurseCatalog.Hex("AssassinsMark"));
        var skitter = new GolemState.Golem(1, null!, new(10825, "SummonSkitterbots", "SkitterCold", "", 0, [], false, false, false), 1)
            { Own = Program.Skills.EffectStats(10825, 20).ToDictionary(p => p.Item1, p => p.Item2) };
        var ailments = new MonsterElementalAilments();
        ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 1, 0, n => Game.SkitterAilmentStat(skitter, n), _ => 0);
        ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 1, 0, n => Game.SkitterAilmentStat(skitter, n), _ => 0);
        Assert.Equal(11, ailments.Magnitude(MonsterElementalAilments.Kind.Chill, 0));
        Assert.Equal(17, ailments.Magnitude(MonsterElementalAilments.Kind.Shock, 0));
    }

    [Fact]
    public async Task Equipment_reservation_efficiency_updates_reserved_mana_immediately_during_frame_updates()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        ushort id = f.Equip(("Determination", 20)).Single();
        var det = Game.SupportedSkill(player, id);
        var updates = new PlayerUpdatesState(f.Lifetime, new FixedSchedule());
        player.PlayerUpdatesState = updates;
        Assert.True(player.PlayerUpdatesWorker.TryStart(player, updates.Rules, null, updates, out updates.Generation));
        await Program.BeginWorldFrames(player, Program.FrameMs / 1000d);
        player.Area.Systems.Add("stats", AreaPhase.Stats, _ => Game.StepPlayerStats(player), source: f.Lifetime);
        Assert.True(await Game.ToggleAura(player, id, det.Effect, "Determination",
            Game.SupportedReservationCost(player, id)!.Value, det.Level, det.Quality));
        player.Clock.Stop();
        await player.Frames.EndPausedFrame(player);
        int reservedWithoutBelt = Game.ReservedMana(player);

        var mod = Program.Items.Mods.ById("V2ManaReservationEfficiencyDeterminationCorrupted")!;
        var belt = ItemCatalog.Create(Program.Items.Find("Leather Belt")!) with
        {
            Mods = [new ItemMod(ModSection.Implicit, mod.Hash, [30])],
        };
        Game.ItemsOf(player).Put(PlayerInventories.Belt, new(310, 0, 0, belt));
        Game.ReconcileOwnAuras(player);
        int reservedWithBelt = Game.ReservedMana(player);
        Assert.True(reservedWithBelt < reservedWithoutBelt);
        Game.StepPlayerStats(player);
        Assert.Equal(reservedWithBelt, Game.ReservedMana(player));

        Game.ItemsOf(player).Remove(PlayerInventories.Belt, 310);
        Game.ReconcileOwnAuras(player);
        Assert.Equal(reservedWithoutBelt, Game.ReservedMana(player));
        Assert.Equal(0, Game.StatSourceValues(player).GetValueOrDefault(Stat.Of("determination_mana_reservation_efficiency_+%")));
    }

    [Fact]
    public async Task Socketed_curse_reflection_and_self_curse_auras_follow_proxy_and_limit_rules()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        player.Connection.LockstepClient = false;
        await player.Frames.Join("test", f.Stream, f.Ciphers, player);
        try
        {
            await player.Frames.Run(async () =>
            {
                player.EntryProtection.End(Game.AreaTime(player), player.Walk.Position(Game.AreaTime(player)), action: true);
                var session = Game.ProjectilesFor(player);
                var shacklesMod = new ItemMod(ModSection.Explicit,
                    Program.Items.Mods.ById("SocketedCursesAreReflectedUniqueGlovesStrInt1")!.Hash, []);
                var glovesBase = Program.Items.Find("Metadata/Items/Armours/Gloves/GlovesStrInt1")!;
                static Item GemItem(string name) => ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/" + name)
                    ?? Program.Items.FindGem(name)!.Value.Type);

                // Spell Totem + Temporal Chains in Shackles of the Wretched curses the enemy without reflecting onto the player.
                var gloves = ItemCatalog.Create(glovesBase) with
                {
                    Sockets = [new(SocketColour.White, GemItem("SkillGemTemporalChains")), new(SocketColour.White, GemItem("SupportGemSpellTotem"))],
                    Links = [2],
                    Mods = [shacklesMod],
                };
                Game.ItemsOf(player).Put(PlayerInventories.Gloves, new(410, 0, 0, gloves));
                var tcGem = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "TemporalChains");
                var tcSource = Game.SupportedSkill(player, tcGem.Id);
                Assert.NotEqual(0, tcSource.Stats.GetValueOrDefault(Stat.CursesReflectedToSelf));

                var enemy = new SpawnedMonster("curse-target", new(110, 100, 0), 0, 0, 100_000) { Hostile = true };
                player.Area.Monsters[950] = enemy;
                double now = Game.AreaTime(player);
                var totem = new TotemState.Totem(790u, tcGem.Id, (100, 100), 100, now + 60, null)
                { Effect = tcSource.Effect, SourceGem = tcGem.Gem, SourceHost = tcSource.Host, SourceItem = tcSource.SourceGem, NextCast = now };
                player.Totems.Place(totem, 1, now);
                Game.TickSpellTotemsLocked(player, new List<byte>());
                Assert.True(totem.NextCast > now);
                session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(totem.NextCast) + 1);
                await Task.Yield();
                Assert.Contains((player.Id, "TemporalChains"), enemy.Curses.All.Keys);
                Assert.False(Game.HasPlayerDebuff(player, CurseCatalog.All["TemporalChains"].Buff));

                // A Blasphemy hex in Shackles does not reflect, while a direct socketed hex does reflect onto the player.
                Game.ItemsOf(player).Remove(PlayerInventories.Gloves, 410);
                Game.ItemsOf(player).Put(PlayerInventories.Gloves, new(411, 0, 0, ItemCatalog.Create(glovesBase) with
                {
                    Sockets = [new(SocketColour.White, GemItem("SkillGemFlammability")), new(SocketColour.White, GemItem("SkillGemTemporalChains"))],
                    Links = [2],
                    Mods = [shacklesMod],
                }));
                var flamGem = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "Flammability");
                var tcDirect = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "TemporalChains");
                Assert.True(Game.ApplyCurseLocked(player, enemy, flamGem.Id, now + 1, aura: true));
                await Task.Yield();
                Assert.False(Game.HasPlayerDebuff(player, CurseCatalog.All["Flammability"].Buff));
                enemy.Curses.Clear();
                Assert.True(Game.ApplyCurseLocked(player, enemy, tcDirect.Id, now + 2, aura: false));
                await Task.Yield();
                Assert.True(Game.HasPlayerDebuff(player, CurseCatalog.All["TemporalChains"].Buff));

                // Rotblood Promise keeps its self-curse aura active with no enemies nearby even when a second
                // Blasphemy curse aura exceeds the enemy curse limit of 1, and clears when deactivated.
                player.Area.Monsters.Clear();
                var rotbloodMod = new ItemMod(ModSection.Explicit, Program.Items.Mods.ById("CurseAurasAffectYouUnique__1")!.Hash, []);
                var ringBase = Program.Items.Find("Metadata/Items/Rings/Ring1")!;
                var helmetBase = Program.Items.Find("Metadata/Items/Armours/Helmets/HelmetInt1")!;
                Game.ItemsOf(player).Put(PlayerInventories.Ring1, new(412, 0, 0, ItemCatalog.Create(ringBase) with
                {
                    Sockets = [new(SocketColour.White, GemItem("SkillGemEnfeeble")), new(SocketColour.White, GemItem("SupportGemBlasphemy"))],
                    Links = [2],
                    Mods = [rotbloodMod],
                }));
                Game.ItemsOf(player).Put(PlayerInventories.Helmet, new(413, 0, 0, ItemCatalog.Create(helmetBase) with
                {
                    Sockets = [new(SocketColour.White, GemItem("SkillGemVulnerability")), new(SocketColour.White, GemItem("SupportGemBlasphemy"))],
                    Links = [2],
                }));
                var enfeebleGem = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "Enfeeble");
                var despairGem = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "Despair");
                player.Auras[enfeebleGem.Id] = new(enfeebleGem.Id, 0, "Enfeeble", "Enfeeble", 1, CurseCatalog.All["Enfeeble"].Buff, 0, 0);
                player.Auras[despairGem.Id] = new(despairGem.Id, 0, "Despair", "Despair", 1, CurseCatalog.All["Despair"].Buff, 0, 0);
                await Game.PlayerDebuffsTick(player);
                Assert.True(Game.HasPlayerDebuff(player, CurseCatalog.All["Enfeeble"].Buff));
                Assert.False(Game.HasPlayerDebuff(player, CurseCatalog.All["Despair"].Buff));
                player.Auras.Remove(enfeebleGem.Id);
                await Game.PlayerDebuffsTick(player);
                Assert.False(Game.HasPlayerDebuff(player, CurseCatalog.All["Enfeeble"].Buff));
            });
        }
        finally
        {
            player.Frames.Detach(player);
        }
    }

    sealed class FixedSchedule : IPlayerUpdateSchedule
    {
        public double Now(Player player) => 1;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    }

    sealed class Wire : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0); readonly TcpClient writer = new(); readonly TcpClient reader; readonly Task drain;
        public readonly ConnectionCiphers Ciphers = new(new byte[64], false); public NetworkStream Stream => writer.GetStream();
        public Wire()
        {
            listener.Start(); var accepting = listener.AcceptTcpClientAsync(); writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            reader = accepting.GetAwaiter().GetResult(); drain = Task.Run(async () => { try { var b = new byte[65536]; while (await reader.GetStream().ReadAsync(b) > 0) { } } catch (Exception e) when (e is IOException or ObjectDisposedException) { } });
        }
        public void Dispose() { reader.Dispose(); writer.Dispose(); listener.Stop(); drain.GetAwaiter().GetResult(); }
    }

    sealed class CatClockSchedule : IPlayerUpdateSchedule
    {
        public double At;
        public bool AdvanceOnWait = false;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            if (AdvanceOnWait) At += milliseconds / 1000.0;
            return Task.CompletedTask;
        }
    }

}
