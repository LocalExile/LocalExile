using System.Net;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatAuditP0CoreTests
{
    [Fact]
    public async Task Stat_audit_p0_core_covers_placed_nova_hallow_consecrated_ground_and_iron_will()
    {
        await Placed_nova_hallow_magnitude_and_consecrated_ground_on_hit_respect_player_stats();
        Iron_will_scales_spells_dots_and_arcane_might_attacks_without_melee_double_counting();
    }

    async Task Placed_nova_hallow_magnitude_and_consecrated_ground_on_hit_respect_player_stats()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock();
        var previous = Game.AreaUpdateContext.Value;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);

        bool projectedNova = false;
        bool replicaHallow = false;
        int hallowMagnitude = 0;
        int consecrateVsRare = 0;
        using var stats = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.GlobalAlwaysHit] = 1;
            values[Stat.GlobalCannotCrit] = 1;
            if (projectedNova) values[Stat.NovaSpellsCastAtTargetLocation] = 1;
            if (replicaHallow) values[Stat.InflictHallowingFlameOnHitWhileOnConsecratedGround] = 1;
            if (hallowMagnitude != 0) values[Stat.HallowingFlameMagnitudePlusPct] = hallowMagnitude;
            if (consecrateVsRare != 0) values[Stat.CreateConsecratedGroundOnHitPctVsRareOrUniqueEnemy] = consecrateVsRare;
            return values;
        });

        try
        {
            // 1. nova_spells_cast_at_target_location applies to any Nova trap/mine (not just Wave of Conviction).
            ushort shockNovaTrap = Assert.Single(fixture.Equip(("Shock Nova", 1), ("Trap Support", 1)));
            byte[] encodedFlag = new BlobWriter()
                .CompactU(Stat.VirtualSelfTargetedSkillsTargetLocationInstead)
                .CompactI(1)
                .ToArray();

            byte[] withoutFlag = await CapturePacket(async () =>
                Assert.True(await Game.CastGemSkill(player, shockNovaTrap, (100, 100), (112, 100))));
            Assert.False(ContainsSubsequence(withoutFlag, encodedFlag));
            player.Placed.All.Clear();

            projectedNova = true;
            clock.At += 1;
            byte[] withFlag = await CapturePacket(async () =>
                Assert.True(await Game.CastGemSkill(player, shockNovaTrap, (100, 100), (112, 100))));
            Assert.True(ContainsSubsequence(withFlag, encodedFlag));
            player.Placed.All.Clear();
            projectedNova = false;

            // Restore test fixture stream on player before hit tests.
            player.Connection.Session = new("test", fixture.Stream, fixture.Ciphers);

            // 1b. Spell Totem proxy also emits VirtualSelfTargetedSkillsTargetLocationInstead for non-WoC Nova spells,
            //     and server-side Shock Nova mine detonation centres on the target when projected.
            ushort shockNovaTotem = Assert.Single(fixture.Equip(("Shock Nova", 1), ("Spell Totem Support", 1)));
            Assert.DoesNotContain(Game.TotemProxy(player, shockNovaTotem)!.Stats!,
                s => s.Key == Stat.VirtualSelfTargetedSkillsTargetLocationInstead);
            projectedNova = true;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
            Assert.Contains(Game.TotemProxy(player, shockNovaTotem)!.Stats!,
                s => s.Key == Stat.VirtualSelfTargetedSkillsTargetLocationInstead && s.Value == 1);

            ushort shockNovaMine = Assert.Single(fixture.Equip(("Shock Nova", 1), ("Blastchain Mine Support", 1)));
            foreach (bool projected in new[] { false, true })
            {
                projectedNova = projected;
                Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
                clock.At += 1;
                fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                Assert.True(await Game.CastGemSkill(player, shockNovaMine, (100, 100), (112, 100)));
                var mine = Assert.Single(player.Placed.All.Values);
                var distant = new SpawnedMonster("nova distant", new(mine.At.X + 40, mine.At.Y, 0), 0, 0, 100_000) { Hostile = true };
                player.Area.Monsters.Clear();
                player.Area.Monsters[800] = distant;
                clock.At = mine.Armed + 0.05;
                fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                Game.DetonateMinesLocked(player, clock.At);
                await Game.PlayerMinionsTick(player, clock.At);
                clock.At += 0.2;
                fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
                Assert.Equal(projected, distant.Life < distant.MaxLife);
                player.Area.Monsters.Clear();
            }
            projectedNova = false;
            Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);

            // 2. hallowing_flame_magnitude_+% from player stats (e.g. Guardian) scales Hallow Support on melee hits.
            ushort doubleStrikeId = Assert.Single(fixture.Equip(("Double Strike", 1), ("Hallow Support", 1)));
            var doubleStrike = Game.GemSkillEffects(player).Single(g => g.Id == doubleStrikeId);
            var normalTarget = new SpawnedMonster("hallow normal", new(104, 100, 0), 0, 0, 1_000_000)
            { Hostile = true, Rarity = MonsterRarity.Normal };
            player.Area.Monsters[801] = normalTarget;

            hallowMagnitude = 100;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, doubleStrikeId, doubleStrike, (100, 100), (104, 100), immediate: true);
            Assert.True(normalTarget.HallowingFlameUntil > clock.At);
            Assert.Equal(50.0, normalTarget.HallowingFlamePct, 6);

            // Preserve 4-arg HallowOnMeleeHit overload behavior for external callers.
            var supported = Game.SupportedSkill(player, doubleStrikeId);
            normalTarget.HallowingFlameUntil = double.NegativeInfinity;
            normalTarget.HallowingFlamePct = 0;
            Game.HallowOnMeleeHit(player, normalTarget, supported.Stats, clock.At);
            Assert.Equal(50.0, normalTarget.HallowingFlamePct, 6);

            // 3. create_consecrated_ground_on_hit_%_vs_rare_or_unique_enemy triggers without requiring Zealotry aura.
            Assert.Empty(player.Auras);
            consecrateVsRare = 100;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, doubleStrikeId, doubleStrike, (100, 100), (104, 100), immediate: true);
            Assert.DoesNotContain(player.FlaskGrounds.Grounds, g => g.Kind == FlaskGrounds.Kind.ConsecratedGround);

            replicaHallow = true;
            var replicaTarget = new SpawnedMonster("replica hallow", new(104, 100, 0), 0, 0, 100_000) { Hostile = true };
            Assert.NotNull(Game.ApplyMonsterHitLocked(player, replicaTarget, 1));
            Assert.Equal(0, replicaTarget.HallowingFlamePct);

            player.Area.Monsters.Clear();
            var rareTarget = new SpawnedMonster("consecrate rare", new(104, 100, 0), 0, 0, 1_000_000)
            { Hostile = true, Rarity = MonsterRarity.Rare };
            player.Area.Monsters[802] = rareTarget;
            clock.At += 1;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.AreaSkillHit(player, doubleStrikeId, doubleStrike, (100, 100), (104, 100), immediate: true);
            var ground = player.FlaskGrounds.Grounds.First(g => g.Kind == FlaskGrounds.Kind.ConsecratedGround);
            player.Walk.Teleport(ground.X, ground.Y, clock.At);
            Assert.NotNull(Game.ApplyMonsterHitLocked(player, replicaTarget, 1));
            Assert.Equal(50.0, replicaTarget.HallowingFlamePct, 6);
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }

        async Task<byte[]> CapturePacket(Func<Task> action)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var accept = listener.AcceptTcpClientAsync();
            using var writer = new TcpClient();
            await writer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var reader = await accept;
            var captured = new MemoryStream();
            var client = new ConnectionCiphers(new byte[64], true);
            var drain = Task.Run(async () =>
            {
                byte[] buffer = new byte[4096];
                try
                {
                    int n;
                    while ((n = await reader.GetStream().ReadAsync(buffer)) > 0)
                    {
                        client.Receive.Process(buffer.AsSpan(0, n));
                        lock (captured) captured.Write(buffer, 0, n);
                    }
                }
                catch (IOException) { }
            });
            player.Connection.Session = new("capture", writer.GetStream(), new ConnectionCiphers(new byte[64], false));
            await action();
            writer.Client.Shutdown(SocketShutdown.Send);
            await drain;
            lock (captured) return captured.ToArray();
        }
    }

    void Iron_will_scales_spells_dots_and_arcane_might_attacks_without_melee_double_counting()
    {
        static Func<uint, int> StatsOf(params (uint Key, int Value)[] entries)
        {
            var map = entries.ToDictionary(e => e.Key, e => e.Value);
            return key => map.GetValueOrDefault(key);
        }

        // 1. Spells & Spell DoT: 500 Strength -> +100% Spell Damage with StrongCasting; suppressed by GainNoInherentBonusFromStrength.
        var spellWithIronWill = StatsOf(
            (Stat.Strength, 500),
            (Stat.StrongCasting, 1),
            (Stat.SpellDamagePlusPct, 40),
            (Stat.SpellMinimumBaseFireDamage, 100),
            (Stat.SpellMaximumBaseFireDamage, 100));
        Assert.Equal(140, DamageStats.SpellIncrease(spellWithIronWill), 9);
        Assert.Equal((240, 240), SpellDamage.Hit(spellWithIronWill));

        var spellSuppressed = StatsOf(
            (Stat.Strength, 500),
            (Stat.StrongCasting, 1),
            (Stat.GainNoInherentBonusFromStrength, 1),
            (Stat.SpellDamagePlusPct, 40),
            (Stat.SpellMinimumBaseFireDamage, 100),
            (Stat.SpellMaximumBaseFireDamage, 100));
        Assert.Equal(40, DamageStats.SpellIncrease(spellSuppressed), 9);
        Assert.Equal((140, 140), SpellDamage.Hit(spellSuppressed));

        // 2. Attacks with ArcaneMight (150% Crown of Eyes & 100% Wand Mastery):
        //    - Non-melee / ranged / wand and melee non-physical receive Iron Will * ratio.
        //    - Melee physical (and phys converted to fire) already receives Strength directly via MeleePhysicalDamagePlusPct -> no double-counting.
        var strIronWillCoe = StatsOf(
            (Stat.Strength, 500),
            (Stat.StrongCasting, 1),
            (Stat.SpellDamagePlusPct, 40),
            (Stat.MeleePhysicalDamagePlusPct, 100),
            (Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue, 1));

        // Non-melee wand/projectile attack: (40 + 100) * 1.5 = 210%
        Assert.Equal(210, DamageStats.AttackIncrease(strIronWillCoe, DamageType.Physical, melee: false, wieldingWand: true), 9);
        Assert.Equal(210, DamageStats.AttackIncrease(strIronWillCoe, DamageType.Fire, melee: false, wieldingWand: true), 9);

        // Melee non-physical (e.g. Brutus' Lead Sprinkler / Replica Alberon's): (40 + 100) * 1.5 = 210%
        Assert.Equal(210, DamageStats.AttackIncrease(strIronWillCoe, DamageType.Fire, melee: true), 9);
        var meleeFire = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Fire, 100, 100), strIronWillCoe, new(), spell: false, melee: true);
        Assert.Equal(310, meleeFire[DamageType.Fire].Min, 6);

        // On melee physical, the larger transfer replaces the inherited 100% Strength bonus.
        Assert.Equal(210, DamageStats.AttackIncrease(strIronWillCoe, DamageType.Physical, melee: true), 9);
        var meleePhys = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100), strIronWillCoe, new(), spell: false, melee: true);
        Assert.Equal(310, meleePhys[DamageType.Physical].Min, 6);

        // Converted melee physical preserves the same Strength contribution.
        var conv = new DamageConversion();
        conv.AddGlobal(DamageType.Physical, DamageType.Fire, 100);
        var meleeConverted = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100), strIronWillCoe, conv, spell: false, melee: true);
        Assert.Equal(310, meleeConverted[DamageType.Fire].Min, 6);

        // Projectile physical with BOTH Iron Grip and Iron Will + Crown of Eyes (150%): max(100, 150) + 60 = 210% (no 250% double-count).
        var withIronGrip = StatsOf(
            (Stat.Strength, 500),
            (Stat.StrongCasting, 1),
            (Stat.KeystoneStrongBowman, 1),
            (Stat.SpellDamagePlusPct, 40),
            (Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue, 1));
        Assert.Equal(210, DamageStats.AttackIncrease(withIronGrip, DamageType.Physical, melee: false, projectile: true), 9);
        var projGripHit = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100), withIronGrip, new(),
            spell: false, melee: false, projectile: true);
        Assert.Equal(310, projGripHit[DamageType.Physical].Min, 6);

        // 3. Real Gateway SupportedHitFor path: Strength 1000 (+200% inherent) + StrongCasting + Crown of Eyes (150%)
        //    boosts Fireball (+200%), Kinetic Blast (+300%) and Heavy Strike (+100% over its existing increase).
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        bool ironWill = false;
        bool coe = false;
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            values[Stat.SpellDamagePlusPct] = 0;
            if (ironWill) values[Stat.StrongCasting] = 1;
            if (coe) values[Stat.AdditiveSpellDamageModifiersApplyToAttackDamageAt150PctValue] = 1;
            return values;
        });

        var items = Game.ItemsOf(player);
        var wand = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!);
        var wandId = items.Items(PlayerInventories.Weapon1).Single().Id;
        items.Remove(PlayerInventories.Weapon1, wandId);
        items.Add(PlayerInventories.Weapon1, 0, 0, wand);

        ushort[] wandSkills = fixture.Equip(("Fireball", 1), ("Kinetic Blast", 1));
        ushort fireball = Game.GemSkillEffects(player).Single(g => g.Id == wandSkills[0]).Id;
        ushort kineticBlast = Game.GemSkillEffects(player).Single(g => g.Id == wandSkills[1]).Id;

        double fbBase = Game.SupportedHitFor(player, fireball, suppress: false).MinTotal;
        double kbBase = Game.SupportedHitFor(player, kineticBlast, suppress: false).MinTotal;

        ironWill = true;
        Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
        double fbIronWill = Game.SupportedHitFor(player, fireball, suppress: false).MinTotal;
        double kbIronWill = Game.SupportedHitFor(player, kineticBlast, suppress: false).MinTotal;
        Assert.True(fbIronWill > fbBase * 2.5); // +200% (3x) from 1000 Str
        Assert.True(kbIronWill > kbBase * 3.5); // +300% (4x) from Kinetic Blast's 150% Arcane Might

        coe = true;
        ironWill = false;
        Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
        ushort heavyStrike = Assert.Single(fixture.Equip(("Heavy Strike", 1)));
        double hsBase = Game.SupportedHitFor(player, heavyStrike, suppress: false)[DamageType.Physical].Min;

        ironWill = true;
        Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
        double hsIronWillCoe = Game.SupportedHitFor(player, heavyStrike, suppress: false)[DamageType.Physical].Min;
        Assert.True(hsIronWillCoe > hsBase);

        // 4. Spell DoTs with implicit spell_damage_modifiers_apply_to_skill_dot (Essence Drain, Contagion) scale with Iron Will.
        coe = false;
        ironWill = false;
        Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
        ushort[] dotSkills = fixture.Equip(("Essence Drain", 1), ("Contagion", 1));
        var edEffect = Game.GemSkillEffects(player).Single(g => g.Id == dotSkills[0]).Effect;
        var contEffect = Game.GemSkillEffects(player).Single(g => g.Id == dotSkills[1]).Effect;
        double edBase = Game.EssenceDrainCast(player, dotSkills[0], edEffect)!.DamagePerSecond;
        double contBase = Game.ContagionCast(player, dotSkills[1], contEffect)!.DamagePerSecond;

        ironWill = true;
        Game.MarkPlayerStats(player, PlayerStatStep.Subscribers);
        double edIronWill = Game.EssenceDrainCast(player, dotSkills[0], edEffect)!.DamagePerSecond;
        double contIronWill = Game.ContagionCast(player, dotSkills[1], contEffect)!.DamagePerSecond;
        Assert.True(edIronWill > edBase * 2.5);
        Assert.True(contIronWill > contBase * 2.5);
    }

    static bool ContainsSubsequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return true;
        }
        return false;
    }

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }
}
