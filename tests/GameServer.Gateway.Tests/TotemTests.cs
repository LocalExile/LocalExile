using System.Net;
using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>
/// Totems other than Rejuvenation Totem could not be summoned and did nothing when used: the gate asked
/// <c>TotemAuras.ContainsKey(effect)</c>, which held only RejuvenationTotem, and no use was ever converted into a hit.
/// The first fact covers the gate against the real data; the second drives a placed totem's use through the tick.
/// </summary>
public sealed class TotemTests
{
    // The GrantedEffects rows the data has behind the totem skills that were broken (their ActiveSkills ids:
    // shockwave_totem, holy_flame_totem, ancestor_totem_slash, totem_fire_spray, searing_bond). SkillTotemId cannot
    // name them: every ActiveSkills row carries one.
    static readonly string[] TotemEffects =
        ["ShockwaveTotem", "HolyFlameTotem", "AncestorTotemSlash", "SearingBond", "WbFlameTotem"];

    [Fact]
    public async Task Surveillance_counts_each_living_totem_at_its_own_position()
    {
        using var runtime = new PartyFollowerTests.Runtime();
        using var wire = new PartyFollowerTests.Wire();
        var player = runtime.PlayerOf(new(), wire);
        player.Clock.Stop();
        player.Walk.Teleport(118, 104, 0);
        using var stats = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
            ReferenceEquals(owner, player)
                ? new Dictionary<uint, int>(sources) { [Stat.TotemsNearbyEnemiesDamageTakenPlusPct] = 1 }
                : sources);
        const uint targetId = 10;
        var target = new SpawnedMonster("surveillance-test", new(100, 100, 0), 0, 0, 1000) { Hostile = true };
        player.Area.Monsters[targetId] = target;
        player.Area.Grid.Set(new(player.Id), (118, 104));
        player.Area.Grid.Set(new(targetId), (100, 100));
        double now = Game.AreaTime(player);

        async Task ExpectDamageTaken(double expected, bool moved = false)
        {
            await Game.EnemyDebuffsTick(player, now);
            player.Area.Zones.Update(moved);
            await Game.EnemyDebuffsTick(player, now);
            Assert.Equal(expected, Game.MonsterDamageTaken(target, spell: true, now, hit: true), precision: 6);
        }

        await ExpectDamageTaken(1);
        var first = new TotemState.Totem(0x04000001, 1, (92, 100), 100, now + 60, null);
        var second = new TotemState.Totem(0x04000002, 1, (108, 100), 100, now + 60, null);
        player.Totems.Place(first, 2, now);
        await ExpectDamageTaken(1.01);
        player.Totems.Place(second, 2, now);
        await ExpectDamageTaken(1.02);
        var far = new TotemState.Totem(0x04000003, 1, (136, 104), 100, now + 60, null);
        Assert.Same(first, Assert.Single(player.Totems.Place(far, 2, now)));
        await ExpectDamageTaken(1.01);

        player.Walk.Teleport(150, 100, now);
        player.Area.Grid.Set(new(player.Id), (150, 100));
        await ExpectDamageTaken(1.01, moved: true);
        second.Relocate((135, 100));
        await ExpectDamageTaken(1);
    }

    [Fact]
    public async Task Holy_flame_placement_does_not_start_a_paid_player_channel()
    {
        using var f = new AnimatedAdmissionTests.Fixture();
        var conn = f.Player;
        var clock = new PlacementClock();
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(Game.CombatLifetime!, clock);
        try
        {
            var gem = ItemCatalog.Create(Program.Items.Find("Holy Flame Totem")!);
            var host = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!, [new(SocketColour.White, gem)], [1]);
            var items = Game.ItemsOf(conn);
            items.Remove(PlayerInventories.Weapon1, Assert.Single(items.Items(PlayerInventories.Weapon1)).Id);
            items.Add(PlayerInventories.Weapon1, 0, 0, host);
            // Prepare the area and its stat stores before the cast queues asynchronous stat refreshes.
            _ = conn.Area;
            _ = Game.CharacterPlayerStats(conn);
            var source = Assert.Single(Game.GemSkillEffects(conn));

            uint mana = conn.PlayerMana;
            Assert.True(await Game.CastGemSkill(conn, source.Id,
                (100, 100), (108, 100), actionToken: conn.ActionCount));
            Assert.True(conn.PlayerMana < mana);
            Assert.Null(conn.PaidChannel);
            Assert.True(clock.Waited);
        }
        finally
        {
            conn.Closed = true;
            clock.Release.TrySetResult();
            Game.AreaUpdateContext.Value = previous;
        }
    }

    sealed class PlacementClock : IPlayerUpdateSchedule
    {
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Waited { get; private set; }
        public double Now(Player conn) => 0;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            Waited = true;
            return Release.Task;
        }
    }

    [Fact]
    public void EveryTotemSkillCarriesSummonsTotemAndResolvesToASupportedVariety()
    {
        var skills = new SkillCatalog(); var monsters = new MonsterCatalog();
        var player = new Player(new(1, "totem-catalog", 1000, 1000, 100, 100, null, []), 1, 1);
        int rejuvenation = skills.EffectRow("RejuvenationTotem");
        Assert.True(rejuvenation >= 0);
        // The old gate's only key: TotemAuras held RejuvenationTotem and nothing else.
        Assert.DoesNotContain(rejuvenation, TotemEffects.Select(skills.EffectRow));
        foreach (string effectId in TotemEffects)
        {
            int row = skills.EffectRow(effectId);
            Assert.True(row >= 0, $"missing GrantedEffects row: {effectId}");
            Assert.True(skills.HasType(row, Game.TotemSkillType), $"{effectId} (row {row}) is not {Game.TotemSkillType}");
            var variety = Game.TotemVariety(player, row);
            Assert.True(variety is not null, $"{effectId} (row {row}) summons no totem variety");
            Assert.True(variety!.Supported, $"{effectId} variety {variety.Id} ({variety.Row}) is not supported");
            Assert.NotNull(monsters.Find(variety.Row.ToString()));
        }
        // Rejuvenation Totem keeps working, so the fix is a widening of the gate rather than a replacement.
        Assert.NotNull(Game.TotemVariety(player, rejuvenation));
    }

    [Fact]
    public async Task AShockwaveTotemCastsForHostilesInRangeAndHitsAroundItself()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"localexile-totems-{Guid.NewGuid():N}.db");
        var previousLogic = Program.GameLogicOrNull; var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        using var wire = new Wire();
        Saves.Open(path); Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        var player = new Player(new(1, "totem-runtime", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Character = { Name = "TotemRuntime", Experience = CharacterStats.ExperienceFor(100) },
            Connection = { Session = new("totem-test", wire.Stream, wire.Ciphers), PlayerSent = true },
            Instance = new(),
            PlayerLife = 10000,
            PlayerMana = 10000,
            Pools = new(100, 10000, 10000, 2, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("totem-test", "Standard", false, false), new HashSet<string>(["Game"]))
        };
        try
        {
            var gem = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/SkillGemShockwaveTotem")!);
            var weapon = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1")!) with
            { Sockets = [new(SocketColour.White, gem)] };
            Game.ItemsOf(player).Add(PlayerInventories.Weapon1, 0, 0, weapon);
            var source = Game.GemSkillEffects(player).Single(g => g.Name == "Shockwave Totem");
            var variety = Game.TotemVariety(player, source.Effect);
            Assert.NotNull(variety);
            uint? placed = await Game.CreateTotem(player, source.Id, source.Effect,
                source.Level, variety!, (50, 50));
            Assert.NotNull(placed);
            var totem = player.Totems.All.Single();
            // The hybrid boundary: this is a dedicated totem skill, not an adopted projectile spell, so it keeps the
            // local contact path (a Strike) and is never ticked by the spell executor (Effect stays -1). The lab reads
            // the effect row it was summoned from through EffectRow, which is the deliberately different fact.
            Assert.True(totem.Effect < 0, "a dedicated totem skill must not be an adopted projectile spell totem");
            Assert.Equal(source.Effect, totem.EffectRow);
            // Shockwave Totem is a nova (ActiveSkillType Nova, radius 24): it casts around itself, not at a target.
            Assert.NotNull(totem.Strike);

            // A hostile outside its totem range (base_totem_range 80) starts no cast.
            player.Area.Monsters[0x08000002] = new SpawnedMonster("far", new(50, 140, 0), 100, 8, 1000);
            Game.TickTotemUses(player);
            Assert.Equal(0, totem.Strike!.NextCast);

            // One inside the range starts it; at the contact only what stands within the radius of the totem is hit.
            var target = new SpawnedMonster("near", new(55, 50, 0), 100, 8, 100000);
            var outside = new SpawnedMonster("outside", new(50, 90, 0), 100, 8, 100000);
            player.Area.Monsters[0x08000001] = target; player.Area.Monsters[0x08000003] = outside;
            uint before = target.Life, outsideBefore = outside.Life;
            Game.TickTotemUses(player);
            Assert.True(totem.Strike.NextCast > 0);

            // The contact is on the projectile runtime (a kill takes the XP gate before the area's frame): advance it to
            // the end of the cast instead of waiting on real time.
            var session = Game.ProjectilesFor(player);
            using (Game.ProjectileMutation(player, advance: false))
                session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(totem.Strike.NextCast));
            Assert.True(target.Life < before, $"the nova dealt no damage: {target.Life} of {target.MaxLife}");
            Assert.Equal(outsideBefore, outside.Life);

            // /totems reads the same collection through the same call the command makes, so the listing carries the
            // fields the task needs — a totem the lab can see at all. (The Monsters array of /state cannot list one:
            // a totem never enters Player.Monsters.)
            string listing = Game.TotemsListing(player);
            Assert.Contains("0x", listing);
            Assert.Contains(variety!.Id, listing);
            Assert.Contains($"life {totem.Life}/{totem.MaxLife}", listing);
            Assert.Contains($"at ({totem.At.X},{totem.At.Y})", listing);
            Assert.Contains($"skill {totem.SkillId}", listing);
            Assert.Contains("ShockwaveTotem", listing);
            Assert.EndsWith("1 totem(s).", listing);
        }
        finally
        {
            player.Closed = true; PlayerInventories.Forget(player.Character.Name!);
            lifetime.Stop(ex => throw ex); Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!); TestEnvironment.ReleaseSaves(path);
        }
    }

    [Fact]
    public async Task Authority_hits_around_its_owners_position_when_the_nova_releases()
    {
        var clock = new ViperStrikeMambaTests.AttackClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Walk.Teleport(100, 100, clock.At);
        player.ProjectileRuntimeState = fixture.Session;
        ushort skillId = Assert.Single(fixture.Equip(("Shockwave Totem of Authority", 1)));
        var skill = Game.SupportedSkill(player, skillId);
        var variety = Game.TotemVariety(player, skill.Effect)!;
        var nearTotem = new SpawnedMonster("near the totem", new(61, 100, 0), 0, 0, 1000);
        var nearCast = new SpawnedMonster("near the player at cast start", new(100, 100, 0), 0, 0, 1000);
        var nearRelease = new SpawnedMonster("near the player at release", new(146, 100, 0), 0, 0, 1000);
        player.Area.Monsters.Add(901, nearTotem);
        player.Area.Monsters.Add(902, nearCast);
        player.Area.Monsters.Add(903, nearRelease);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var placed = await Game.CreateTotem(player, skillId, skill.Effect, skill.Level, variety, (57, 100));
            Assert.NotNull(placed);
            var strike = Assert.Single(player.Totems.All).Strike!;
            Game.TickTotemUses(player);
            Assert.True(strike.NextCast > clock.At);
            player.Walk.Teleport(140, 100, clock.At + .1);
            clock.At = strike.NextCast;
            using (Game.ProjectileMutation(player, advance: false))
                fixture.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
            Assert.Equal(nearTotem.MaxLife, nearTotem.Life);
            Assert.Equal(nearCast.MaxLife, nearCast.Life);
            Assert.True(nearRelease.Life < nearRelease.MaxLife);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    [Fact]
    public async Task Decoy_totem_is_a_monster_target_until_it_dies()
    {
        using var f = new AnimatedAdmissionTests.Fixture();
        var conn = f.Player;
        var gem = ItemCatalog.Create(Program.Items.Find("Decoy Totem")!);
        var host = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!, [new(SocketColour.White, gem)], [1]);
        var items = Game.ItemsOf(conn);
        items.Remove(PlayerInventories.Weapon1, Assert.Single(items.Items(PlayerInventories.Weapon1)).Id);
        items.Put(PlayerInventories.Weapon1, new(1, 0, 0, host));
        var source = Game.GemSkillEffects(conn).Single(g => g.Name == "Decoy Totem");
        var variety = Game.TotemVariety(conn, source.Effect);
        Assert.NotNull(variety);
        Assert.True(Game.TotemPathAvailable(conn, source.Id, source.Effect));
        Assert.NotNull(await Game.CreateTotem(conn, source.Id, source.Effect,
            source.Level, variety, (110, 100)));
        var totem = Assert.Single(conn.Totems.All);
        Assert.Equal(60, totem.DecoyRadius);
        Assert.NotEqual(0, totem.GrantedId);

        var attack = new MonsterAttack(0x3188, 1, 8, DamagePacket.Of(DamageType.Physical, 100, 100));
        SpawnedMonster Enemy(int x) => new("enemy", new(x, 100, 8), 100, 2, 100) { Attack = attack, Target = conn };
        var near = Enemy(116);
        var far = Enemy(171);
        // Two out of reach on the same side: each gets its own cell around the totem, not one on the line to it.
        var packA = Enemy(150);
        var packB = new SpawnedMonster("enemy", new(150, 102, 8), 100, 2, 100) { Attack = attack, Target = conn };
        conn.Area.Monsters[0x3100] = near;
        conn.Area.Monsters[0x3101] = far;
        conn.Area.Monsters[0x3102] = packA;
        conn.Area.Monsters[0x3103] = packB;
        Game.TickTotemUses(conn);
        Assert.NotNull(totem.TauntAt);
        double now = totem.TauntAt.Value;
        Game.ApplyDecoyTauntLocked(conn, totem, now);
        Assert.Same(totem, Game.DecoyTarget(near, now)?.Source);
        Assert.Null(Game.DecoyTarget(far, now));
        var plan = Game.PlanMonsterAi(conn, new(), now);
        var swing = Assert.Single(plan.DecoySwings);
        Assert.Same(totem, swing.Totem);
        Assert.Same(near, swing.Monster);
        var chases = plan.Moves.Where(m => m.Monster == packA || m.Monster == packB).Select(m => m.To).ToArray();
        Assert.Equal(2, chases.Length);
        Assert.NotEqual(chases[0], chases[1]);

        uint life = conn.PlayerLife;
        Assert.True(Game.DecoyTakeHitLocked(conn, totem, near, attack, now, 100));
        Assert.Equal(0u, totem.Life);
        Assert.Equal(life, conn.PlayerLife);
        Assert.Null(Game.DecoyTarget(near, now));

        CheckDecoyIncomingCriticalHits(conn);
        CheckOrdinaryTotemMeleeTargeting();
    }

    static void CheckOrdinaryTotemMeleeTargeting()
    {
        var player = new Player(new AreaLayout(1, "ordinary_totem_arena", 300, 300, 100, 100, (_, _) => true, []), 10, 1)
        {
            Character = { Name = "OrdinaryTotemTester", League = "Standard", ClassRow = 0 },
            Instance = new(),
            Connection = { PlayerSent = true, LockstepClient = false },
            PlayerLife = 1000,
            PlayerMana = 500,
        };
        player.Walk.Teleport(10, 100, 0);

        // Place an ordinary (non-Decoy) totem within notice range of a monster while the player stands beyond notice range.
        var totem = new TotemState.Totem(0x5001, 0x0103, (112, 100), maxLife: 200, until: 1000, aura: null)
        {
            DecoyRadius = 0,
            BodySize = 2,
        };
        player.Totems.Place(totem, 2, 10);

        var meleeAttack = new MonsterAttack(0x3188, 1.0, 8, DamagePacket.Of(DamageType.Physical, 50, 50))
        {
            CooldownSeconds = 5.0,
        };
        var enemy = new SpawnedMonster("zombie", new(118, 100, 8), 40, 2, 100)
        {
            Attack = meleeAttack,
            Hostile = true,
            Aggro = false,
            Target = null,
        };
        player.Area.Monsters[0x6001] = enemy;

        // 1. MonsterTargetsLocked + aggro acquisition notices the closer ordinary totem even with the player out of notice range.
        var cadence = new MonsterAiCadence();
        var plan = Game.PlanMonsterAi(player, cadence, now: 10);
        Assert.True(enemy.Aggro);
        Assert.Same(player, enemy.Target);
        Assert.Empty(plan.DecoySwings);
        var swing = Assert.Single(plan.Swings);
        Assert.Same(enemy, swing.Monster);

        // 2. Predictive client does not cancel an active ordinary-totem swing when the player is beyond ordered.Range.
        enemy.SwingOrderedAt = 10;
        int genBefore = enemy.ActionGeneration;
        _ = Game.PlanMonsterAi(player, cadence, now: 10.05);
        Assert.Equal(genBefore, enemy.ActionGeneration);
        Assert.Equal(genBefore, enemy.SwingGeneration);

        // 3. Cooldown-gated melee skill waits on CooldownReadyAt instead of spamming ordinary totems.
        cadence.CompleteSwing(enemy, swing.Action);
        enemy.BusyUntil = 11.0;
        enemy.CooldownReadyAt = 15.0;
        var cooldownPlan = Game.PlanMonsterAi(player, cadence, now: 12.0);
        Assert.Empty(cooldownPlan.Swings);

        // 4. Totem absorbs the melee hit without touching player life.
        Game.RecomputePoolsAndSpeed(player);
        uint lifeBefore = player.PlayerLife;
        Assert.True(Game.DecoyTakeHitLocked(player, totem, enemy, meleeAttack, 10, 1));
        Assert.True(totem.Life < totem.MaxLife);
        Assert.Equal(lifeBefore, player.PlayerLife);
    }

    static void CheckDecoyIncomingCriticalHits(Player player)
    {
        const int rhoaShieldCharge = 222;
        var attacker = new SpawnedMonster("rhoa", new(110, 100, 8), 100, 2, 100)
        {
            Level = 10,
            Hostile = true,
        };
        var attack = new MonsterAttack(0x3188, 1, 8, DamagePacket.Of(DamageType.Physical, 100, 100));

        uint DamageFrom(MonsterAttack hit, bool forceCriticalRoll)
        {
            player.IncomingHitRandom = new CriticalRoll(forceCriticalRoll);
            var totem = new TotemState.Totem(0x3000, 1, (100, 100), 100, double.PositiveInfinity, null);
            Assert.True(Game.DecoyTakeHitLocked(player, totem, attacker, hit, Game.AreaTime(player), 1));
            return totem.MaxLife - totem.Life;
        }

        uint ordinaryDamage = DamageFrom(attack, forceCriticalRoll: false);
        Assert.True(ordinaryDamage > 0);
        Assert.True(DamageFrom(attack, forceCriticalRoll: true) > ordinaryDamage);
        Assert.Equal(ordinaryDamage, DamageFrom(attack with { Effect = rhoaShieldCharge }, forceCriticalRoll: true));
    }

    sealed class CriticalRoll(bool forceCriticalRoll) : Random
    {
        public override int Next(int maxValue) => forceCriticalRoll ? 0 : maxValue - 1;
    }

    [Fact]
    public async Task A_placed_totem_is_listed_in_the_owners_minion_roster_until_it_dies()
    {
        using var f = new AnimatedAdmissionTests.Fixture();
        using var wire = new CaptureWire();
        var conn = f.Player;
        conn.Connection.Session = new("totem-roster", wire.Stream, wire.ServerCiphers);
        var gem = ItemCatalog.Create(Program.Items.Find("Decoy Totem")!);
        var host = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!, [new(SocketColour.White, gem)], [1]);
        var items = Game.ItemsOf(conn);
        items.Remove(PlayerInventories.Weapon1, Assert.Single(items.Items(PlayerInventories.Weapon1)).Id);
        items.Put(PlayerInventories.Weapon1, new(1, 0, 0, host));
        var source = Game.GemSkillEffects(conn).Single(g => g.Name == "Decoy Totem");
        var variety = Game.TotemVariety(conn, source.Effect);
        Assert.NotNull(variety);
        uint id = Assert.IsType<uint>(await Game.CreateTotem(conn, source.Id, source.Effect, source.Level, variety, (110, 100)));
        // A second one past the limit replaces the first: its removal rides in the batch that lists the successor.
        uint next = Assert.IsType<uint>(await Game.CreateTotem(conn, source.Id, source.Effect, source.Level, variety, (130, 100)));
        Assert.NotNull(conn.Totems.All.Single(t => t.Id == id).DiedAt);
        byte[] Roster(uint who, ushort skill) =>
            InstanceEntities.PlayerMinionsChange(conn.Id, [new(who, skill, 5)], Game.CanDetonateMines(conn));
        bool Has(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

        // Source 0 is the same entry taking it off the roster; it is written once, with the death.
        conn.Totems.KillAll(Game.AreaTime(conn));
        byte[]? death = Game.TotemPresentation(conn);
        Assert.NotNull(death);
        Assert.True(Has(death, Roster(next, 0)), "the death carries no roster removal");
        Assert.False(Has(death, Roster(id, 0)), "the replaced totem's removal was sent again");
        byte[]? again = Game.TotemPresentation(conn);
        Assert.False(again is not null && Has(again, Roster(next, 0)), "the removal was sent every frame");

        byte[] sent = wire.FinishAndDecrypt();
        Assert.True(Has(sent, Roster(id, source.Id)) && Has(sent, Roster(next, source.Id)), "a placement never listed its totem");
        Assert.True(Has(sent, Roster(id, 0)), "the replaced totem stayed listed");
    }

    [Fact]
    public void Player_totems_and_allied_minions_carry_minion_flag_and_pass_players_while_blocking_hostiles()
    {
        var minionBlob = new MonsterObject(10, 20, 100, MonsterObject.BaseComponents, Team: 0) { IsMinion = true }.Blob();
        var hostileBlob = new MonsterObject(10, 20, 100, MonsterObject.BaseComponents, Team: 1).Blob();
        // ObjectFlags (1) + BaseData count (1) + GridX (4) + GridY (4) + Rotation (4) = team u16 at offset 14.
        Assert.Equal((ushort)0x8000, BitConverter.ToUInt16(minionBlob, 14));
        Assert.Equal((ushort)0x0001, BitConverter.ToUInt16(hostileBlob, 14));

        var player = new Player(new(1, "totem-collision", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            PlayerLife = 1000,
            Connection = { PlayerSent = true },
        };
        player.Walk.Teleport(5, 5, 0);
        player.SetObjectBlocker(100, 10, 10, 2, actorOrChest: true, collisionRadius: null, blocksPlayer: false);
        player.SetObjectBlocker(101, 20, 20, 2, actorOrChest: true);
        player.Area.Monsters[200] = new("allied-minion", new(30, 30, 0), 0, 0, 100) { Hostile = false, AlliedMinion = true };
        player.Area.Monsters[201] = new("hostile", new(40, 40, 0), 0, 0, 100) { Hostile = true };

        Assert.Contains(player.StationaryBlockers, b => b.X == 10 && b.Y == 10);
        Assert.Contains(player.StationaryBlockers, b => b.X == 20 && b.Y == 20);
        Assert.DoesNotContain(player.PlayerStationaryBlockers, b => b.X == 10 && b.Y == 10);
        Assert.Contains(player.PlayerStationaryBlockers, b => b.X == 20 && b.Y == 20);

        var correction = player.CorrectionBlockers();
        Assert.DoesNotContain(correction, b => b.X == 10 && b.Y == 10);
        Assert.Contains(correction, b => b.X == 20 && b.Y == 20);

        var playerBlockers = player.Blockers;
        Assert.DoesNotContain(playerBlockers, b => b.X == 10 && b.Y == 10);
        Assert.DoesNotContain(playerBlockers, b => b.X == 30 && b.Y == 30);
        Assert.Contains(playerBlockers, b => b.X == 20 && b.Y == 20);
        Assert.Contains(playerBlockers, b => b.X == 40 && b.Y == 40);

        var previousOwner = GameArea.Own(player.Area);
        try
        {
            using var frame = player.BeginMonsterBlockerFrame(0);
            Assert.DoesNotContain(frame.ForPlayer, b => b.X == 10 && b.Y == 10);
            Assert.DoesNotContain(frame.ForPlayer, b => b.X == 30 && b.Y == 30);
            Assert.Contains(frame.ForPlayer, b => b.X == 20 && b.Y == 20);
            Assert.Contains(frame.ForPlayer, b => b.X == 40 && b.Y == 40);

            var enemyView = frame.For(201);
            Assert.Contains(enemyView, b => b.X == 10 && b.Y == 10);
            Assert.Contains(enemyView, b => b.X == 30 && b.Y == 30);
            Assert.Contains(enemyView, b => b.X == 20 && b.Y == 20);
        }
        finally { GameArea.Own(previousOwner); }

        player.RemoveBlocker(100);
        Assert.DoesNotContain(player.StationaryBlockers, b => b.X == 10 && b.Y == 10);
        Assert.Same(player.StationaryBlockers, player.PlayerStationaryBlockers);
    }

    [Fact]
    public void Totem_variety_follows_native_ballista_and_attribute_spell_totem_selection()
    {
        var skills = new SkillCatalog();
        var player = new Player(new(1, "totem-models", 1000, 1000, 100, 100, null, []), 1, 1);
        var spellStats = new Dictionary<uint, int> { [Stat.IsTotem] = 1 };
        var ballistaStats = new Dictionary<uint, int> { [Stat.IsTotem] = 1, [Stat.IsRangedAttackTotem] = 1 };
        var arrowNovaBallistaStats = new Dictionary<uint, int>
            { [Stat.IsTotem] = 1, [Stat.IsRangedAttackTotem] = 1, [Stat.ProjectilesRain] = 1 };
        var slamStats = new Dictionary<uint, int>
            { [Stat.IsTotem] = 1, [Stat.SupportTotemTypeOverrideToSupportSlamAncestor] = 1 };

        string VarietyId(string effectId, IReadOnlyDictionary<uint, int> stats)
        {
            int row = skills.EffectRow(effectId);
            Assert.True(row >= 0, $"missing GrantedEffects row: {effectId}");
            var variety = Game.TotemVariety(player, row, stats);
            Assert.NotNull(variety);
            return variety!.Id;
        }

        // Ballista Totem Support: projectile -> ShotgunTotem (18), rain/Arrow Nova -> MortarTotem (19), channel -> SnipeTotem (12).
        Assert.Equal("Metadata/Monsters/Totems/ShotgunTotem", VarietyId("SplitArrow", ballistaStats));
        Assert.Equal("Metadata/Monsters/Totems/MortarTotem", VarietyId("RainOfArrows", ballistaStats));
        Assert.True(Game.BallistaEffect(player, skills.EffectRow("RainOfArrows")));
        Assert.True(Game.BallistaEffect(player, skills.EffectRow("RainOfArrowsAltX")));
        Assert.True(Game.BallistaEffect(player, skills.EffectRow("RainOfArrowsAltY")));
        Assert.Equal("Metadata/Monsters/Totems/MortarTotem", VarietyId("BlastRain", ballistaStats));
        Assert.Equal("Metadata/Monsters/Totems/MortarTotem", VarietyId("SplitArrow", arrowNovaBallistaStats));
        Assert.Equal("Metadata/Monsters/Totems/SnipeTotem", VarietyId("ScourgeArrow", ballistaStats));
        Assert.Equal("Metadata/Monsters/Totems/SnipeTotem", VarietyId("SiegeBallista", ballistaStats));
        Assert.Equal("Metadata/Monsters/Totems/MortarTotem", VarietyId("SiegeBallista", arrowNovaBallistaStats));

        // Spell Totem Support: generic SkillTotemId 22 picks Str/Dex/Int totem by GrantedEffects.Attribute (1/2/3).
        Assert.Equal("Metadata/Monsters/Totems/StrengthTotem", VarietyId("WarlordsMark", spellStats));
        Assert.Equal("Metadata/Monsters/Totems/DexterityTotem", VarietyId("EtherealKnives", spellStats));
        Assert.Equal("Metadata/Monsters/Totems/IntelligenceTotem", VarietyId("Fireball", spellStats));

        // Earthbreaker slam override -> SupportAncestorSlamTotem (20).
        Assert.Equal("Metadata/Monsters/Totems/SupportAncestorSlamTotem", VarietyId("Earthshatter", slamStats));
    }

    sealed class Wire : IDisposable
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
            drain = Task.Run(async () =>
            {
                try { var buffer = new byte[65536]; while (await reader.GetStream().ReadAsync(buffer) > 0) { } }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            });
        }
        public void Dispose() { reader.Dispose(); writer.Dispose(); listener.Stop(); drain.GetAwaiter().GetResult(); }
    }
}
